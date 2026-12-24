using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SkiaSharp;
using Xunit;

namespace Kuchma.Tests;

public sealed class OllamaClientTests : IDisposable
{
    private readonly FakeServer server = new();
    private readonly HttpClient http;
    private readonly string file = Path.GetTempFileName();
    private readonly OllamaSettings settings = new()
    {
        Enabled = true,
        Endpoint = "http://localhost:11434/",
        ContextLength = 2048,
        MaxTokens = 100,
        MaxImageDimension = 32,
        KeepAlive = "3m",
        UnloadAfterProcessing = true
    };

    public OllamaClientTests()
    {
        http = new HttpClient(server);
        using var source = new SKBitmap(128, 64);
        source.Erase(SKColors.Blue);
        using var png = source.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(file, png.ToArray());
    }

    public void Dispose()
    {
        http.Dispose();
        File.Delete(file);
    }

    private AnalysisItem Item(int id) => new(id, -100, file, BitConverter.GetBytes(id));

    private static void UnexpectedFailure(AnalysisItem item, string details, int _) =>
        Assert.Fail($"Unexpected failure for image {item.Id}. {details}");

    [Fact]
    public async Task DisabledOrEmptyBatchesMakeNoRequests()
    {
        var client = new OllamaClient(http, settings);
        await client.ProcessBatchAsync([], (_, _) => Assert.Fail(), UnexpectedFailure, default);
        var disabled = new OllamaClient(http, settings with { Enabled = false });
        await disabled.ProcessBatchAsync([Item(1)], (_, _) => Assert.Fail(), UnexpectedFailure, default);
        Assert.Empty(server.Requests);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    public async Task LoadsOnceThenSavesEachDescriptionBeforeUnloading(int count)
    {
        var batch = Enumerable.Range(1, count).Select(Item).ToArray();
        var saved = new List<long>();
        await new OllamaClient(http, settings).ProcessBatchAsync(batch, (item, description) =>
        {
            Assert.Equal(saved.Count + 2, server.Requests.Count);
            Assert.Equal("A blue rectangle.", description.Description);
            Assert.Equal("Київ", description.ExtractedText);
            saved.Add(item.Id);
        }, UnexpectedFailure, default);

        Assert.Equal(batch.Select(x => x.Id), saved);
        Assert.Equal(count + 2, server.Requests.Count);
        var first = server.Requests[0];
        Assert.Equal("/api/generate", first.Path);
        Assert.Equal(settings.KeepAlive, first.Body.GetProperty("keep_alive").GetString());
        Assert.Equal(settings.ContextLength, first.Body.GetProperty("options").GetProperty("num_ctx").GetInt32());
        Assert.All(server.Requests, request => Assert.Equal(settings.Model, request.Body.GetProperty("model").GetString()));
        Assert.All(server.Requests.Skip(1).Take(count), request =>
        {
            Assert.Equal("/api/chat", request.Path);
            var body = request.Body;
            Assert.False(body.GetProperty("stream").GetBoolean());
            Assert.Equal(settings.KeepAlive, body.GetProperty("keep_alive").GetString());
            Assert.Equal(settings.MaxTokens, body.GetProperty("options").GetProperty("num_predict").GetInt32());
            Assert.Equal("object", body.GetProperty("format").GetProperty("type").GetString());
            var image = body.GetProperty("messages")[0].GetProperty("images")[0].GetBytesFromBase64();
            using var bitmap = SKBitmap.Decode(image);
            Assert.Equal((32, 16), (bitmap.Width, bitmap.Height));
        });
        AssertUnloaded();
    }

    [Fact]
    public async Task SendsOneChronologicalPreviewPerVideo()
    {
        await new OllamaClient(http, settings).ProcessBatchAsync(
            [Item(1) with { IsVideo = true }], (_, _) => { }, UnexpectedFailure, default);
        var message = Assert.Single(server.Requests, r => r.Path == "/api/chat").Body.GetProperty("messages")[0];
        Assert.Contains("video frames in time order", message.GetProperty("content").GetString());
        Assert.Equal(1, message.GetProperty("images").GetArrayLength());
        AssertUnloaded();
    }

    [Fact]
    public async Task ReportsEachFailureOnceWithSafeDiagnosticsAndContinues()
    {
        server.Respond = n => n switch
        {
            2 => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    message = new { content = "{\"description\":\"SECRET" },
                    done_reason = "length", eval_count = 100
                })
            },
            3 => FakeServer.Chat("""{"description":"SECRET"}"""),
            4 => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            5 => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("SECRET") },
            _ => FakeServer.Success()
        };
        var saved = new List<long>();
        var failures = new Dictionary<long, string>();
        var client = new OllamaClient(http, settings with { MaxRetries = 2 });
        await client.ProcessBatchAsync([Item(1), Item(2), Item(3), Item(4), Item(5)],
            (item, _) => saved.Add(item.Id), (item, details, maxRetries) =>
            {
                Assert.Equal(2, maxRetries);
                Assert.DoesNotContain("SECRET", details);
                failures.Add(item.Id, details);
            }, default);

        Assert.Equal(5, Assert.Single(saved));
        Assert.Contains("stage=model-json", failures[1]);
        Assert.Contains("doneReason=length", failures[1]);
        Assert.Contains("tokens=100", failures[1]);
        Assert.Contains("maxTokens=100", failures[1]);
        Assert.Contains("stage=validation", failures[2]);
        Assert.Contains("500", failures[3]);
        Assert.Contains("stage=response-json", failures[4]);
        Assert.Equal(7, server.Requests.Count);
        AssertUnloaded();
    }

    [Fact]
    public async Task FailedPreloadSkipsChat()
    {
        server.Respond = _ => throw new HttpRequestException();
        await new OllamaClient(http, settings).ProcessBatchAsync([Item(1)], (_, _) => Assert.Fail(), UnexpectedFailure, default);
        Assert.NotEmpty(server.Requests);
        Assert.All(server.Requests, request => Assert.Equal("/api/generate", request.Path));
    }

    [Fact]
    public async Task PersistenceFailureStillUnloadsAndPropagates()
    {
        await Assert.ThrowsAsync<IOException>(() =>
            new OllamaClient(http, settings).ProcessBatchAsync(
                [Item(1)], (_, _) => throw new IOException(), UnexpectedFailure, default));
        AssertUnloaded();
    }

    [Fact]
    public async Task FailureRecordingErrorStillUnloadsAndPropagates()
    {
        server.Respond = n => n == 2 ? FakeServer.Chat("broken") : FakeServer.Success();
        await Assert.ThrowsAsync<IOException>(() =>
            new OllamaClient(http, settings).ProcessBatchAsync(
                [Item(1)], (_, _) => Assert.Fail(), (_, _, _) => throw new IOException(), default));
        AssertUnloaded();
    }

    [Fact]
    public async Task SharedModelProcessesBothChatsAndExpiresNaturally()
    {
        var client = new OllamaClient(http, settings with { UnloadAfterProcessing = false });
        var saved = new List<long>();
        await client.ProcessBatchAsync([Item(1) with { ChatId = -200 }, Item(2)],
            (item, _) => saved.Add(item.ChatId), UnexpectedFailure, default);
        Assert.Equal([-200L, -100L], saved);
        Assert.Equal(3, server.Requests.Count);
        Assert.Equal("/api/chat", server.Requests[^1].Path);
    }

    [Fact]
    public async Task CancellationStillUnloadsAndStopsSubsequentRequests()
    {
        using var stop = new CancellationTokenSource();
        server.Respond = n =>
        {
            if (n == 2) stop.Cancel();
            return FakeServer.Success();
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new OllamaClient(http, settings).ProcessBatchAsync([Item(1), Item(2)], (_, _) => { }, UnexpectedFailure, stop.Token));
        Assert.Equal(3, server.Requests.Count);
        AssertUnloaded();
    }

    private void AssertUnloaded()
    {
        var last = server.Requests[^1];
        Assert.Equal("/api/generate", last.Path);
        Assert.Equal(0, last.Body.GetProperty("keep_alive").GetInt32());
    }

    internal sealed class FakeServer : HttpMessageHandler
    {
        public List<(string Path, JsonElement Body)> Requests { get; } = [];
        public Func<int, HttpResponseMessage> Respond { get; set; } = _ => Success();

        public static HttpResponseMessage Success() =>
            Chat("""{"description":"A blue rectangle.","extracted_text":"Київ"}""");

        public static HttpResponseMessage Chat(string content) =>
            new(HttpStatusCode.OK) { Content = JsonContent.Create(new { message = new { content } }) };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
            Requests.Add((request.RequestUri!.AbsolutePath, body));
            return Respond(Requests.Count);
        }
    }
}
