using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Serilog;
using TL;

namespace Kuchma.Tests;

// Serilog's process logger and the terminal are shared across tests.
[CollectionDefinition("Logging", DisableParallelization = true)]
public sealed class LoggingCollection { }

[Collection("Logging")]
public sealed class LoggingTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("kuchma-log-");
    private string PathToLog => Path.Combine(folder.FullName, "logs", "kuchma.log");
    private LoggingSettings Options => new() { File = PathToLog, Console = false };

    public void Dispose() => folder.Delete(true);

    [Fact]
    public void DefaultsLogToBothDestinationsAtInformationLevel()
    {
        var settings = new Settings().Logging;
        Assert.True(settings.Console);
        Assert.Equal("Information", settings.Level);
        Assert.Equal("logs/kuchma.log", settings.File);
        Assert.Equal(10, settings.MaxFileSizeMB);
        Assert.Equal(5, settings.MaxArchiveFiles);
    }

    [Fact]
    public void RejectsInvalidLogSettings()
    {
        Assert.Throws<InvalidDataException>((Options with { Level = "unknown" }).Validate);
        Assert.Throws<InvalidDataException>((Options with { File = "data/kuchma.db" }).Validate);
        Assert.Throws<InvalidDataException>((Options with { MaxFileSizeMB = 0 }).Validate);
        Assert.Throws<InvalidDataException>((Options with { MaxArchiveFiles = -1 }).Validate);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FileIsLiveAndConsoleIsOptional(bool console)
    {
        var original = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);
            using var logger = (Options with { Console = console }).CreateLogger();
            logger.Debug("Filtered");
            logger.Information("Test message={MessageId}", 42);
            var line = Assert.Single(File.ReadAllLines(PathToLog));
            Assert.Contains("[INF] Test message=42", line);
            Assert.Equal(console ? line : "", output.ToString().TrimEnd());
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    [Fact]
    public void RotationKeepsTheActivePathAndLimitsArchivesAcrossRestarts()
    {
        var options = Options with { MaxFileSizeMB = 1, MaxArchiveFiles = 2 };
        var payload = new string('x', 1024 * 1024);
        using (var logger = options.CreateLogger())
        {
            for (int i = 1; i <= 3; i++) logger.Information("block={Index} {Text}", i, payload);
        }
        using (var logger = options.CreateLogger())
            logger.Information("Current file");

        var archive = Path.Combine(folder.FullName, "logs", "archive");
        Assert.Equal(2, Directory.GetFiles(archive).Length);
        Assert.Contains("block=2", File.ReadAllText(Path.Combine(archive, "kuchma.2.log")));
        Assert.Contains("block=3", File.ReadAllText(Path.Combine(archive, "kuchma.1.log")));
        Assert.Contains("Current file", Assert.Single(File.ReadAllLines(PathToLog)));
    }

    [Fact]
    public async Task FirstSeenLinksToTheOriginalChannelPostInMatchAndReplyLogs()
    {
        const long chat = -1001234567890L;
        const string url = "https://example.org/secret";
        var settings = new Settings
        {
            Telegram = new() { Chats = [chat] },
            Reply = new() { Enabled = true, Animations = folder.FullName },
            Storage = new() { Images = folder.FullName }
        };
        File.WriteAllBytes(Path.Combine(folder.FullName, "test.gif"), []);
        using var store = new Store(Path.Combine(folder.FullName, "database.db"));
        store.BeginChat(chat, "A", 41, false);
        var source = new WorkerTests.Source();
        source.Posts[chat] = [
            new Message { id = 42, message = url },
            new Message { id = 58, message = url },
            new Message { id = 91, message = url }
        ];
        var original = Log.Logger;
        using var logger = Options.CreateLogger();
        Log.Logger = logger;
        try
        {
            var worker = new Worker(settings, store, source);
            Assert.True(await worker.RunOnceAsync(new Dictionary<long, string> { [chat] = "A" }, default));
        }
        finally
        {
            Log.Logger = original;
        }

        var lines = File.ReadAllLines(PathToLog);
        var entries = lines.Where(line => line.Contains("firstSeen=")).ToList();
        Assert.Equal(4, entries.Count);
        Assert.All(entries, line => Assert.Contains("firstSeen=https://t.me/c/1234567890/42 ", line));
        Assert.DoesNotContain(lines, line => line.Contains(url));
    }

    [Fact]
    public async Task WorkerAndOllamaReportActivityWithoutLeakingContent()
    {
        var original = Log.Logger;
        using var logger = (Options with { Level = "Debug" }).CreateLogger();
        Log.Logger = logger;
        try
        {
            var settings = new Settings
            {
                Telegram = new() { Chats = [-1, -2] },
                Reply = new() { Enabled = true, Animations = folder.FullName },
                Ollama = new() { Enabled = true, Endpoint = "https://private.example", LogSuccessfulResponses = false },
                Storage = new() { Images = folder.FullName }
            };
            File.WriteAllBytes(Path.Combine(folder.FullName, "test.gif"), []);
            using var store = new Store(Path.Combine(folder.FullName, "database.db"));
            var source = new WorkerTests.Source();
            source.Chats[-1] = "private title";
            var worker = new Worker(settings, store, source);
            Assert.True(await worker.RunOnceAsync(source.Chats, default));
            Message Post(int id) => new()
            {
                id = id, message = "A private caption with enough words to be indexed locally should never be printed " +
                    "in the worker log for text matches. https://private.example/post?token=SECRET",
                from_id = new PeerUser { user_id = 123456789 }, date = DateTime.UtcNow,
                media = new MessageMediaPhoto { photo = new Photo { id = id } }
            };
            source.Posts[-1].AddRange([Post(1), Post(2)]);
            Assert.True(await worker.RunOnceAsync(source.Chats, default));
            source.Posts[-1].AddRange([Post(3), Post(4)]);
            Assert.True(await worker.RunOnceAsync(source.Chats, default));
            var server = new OllamaClientTests.FakeServer();
            using var http = new HttpClient(server);
            var client = new OllamaClient(http, settings.Ollama);
            var batch = store.PendingAnalysis(settings);
            await client.ProcessBatchAsync(batch, store.CompleteAnalysis, store.FailAnalysis, default);
            server.Respond = _ => throw new HttpRequestException("private exception SECRET");
            await client.ProcessBatchAsync(batch, store.CompleteAnalysis, store.FailAnalysis, default);
        }
        finally
        {
            Log.Logger = original;
        }
        var text = File.ReadAllText(PathToLog);
        Assert.Contains("Poll completed chats=2 messages=0", text);
        Assert.Contains("messages=2 images=2 links=2 replies=1", text);
        Assert.Contains("checkpoint=2", text);
        Assert.Contains("Link chat=-1 message=2 match=True firstSeen=1 ", text);
        Assert.Contains("Text chat=-1 message=2 match=True similarity=100% firstSeen=1 queued=False", text);
        Assert.Contains("texts=2", text);
        Assert.Contains("Image saved chat=-1 message=2 match=True similarity=100%", text);
        Assert.Contains("Reply sent chat=-1 message=2", text);
        Assert.Contains("firstSeen=1 action=Normal", text);
        Assert.Contains("action=Shame", text);
        Assert.Contains("Reply suppressed by cooldown chat=-1 message=4", text);
        Assert.DoesNotContain("123456789", text);
        Assert.Contains("Ollama load request succeeded", text);
        Assert.Contains("Ollama unload request succeeded", text);
        Assert.Contains("Ollama batch ended saved=1 pending=0", text);
        Assert.Contains("HttpRequestException", text);
        Assert.DoesNotContain("private", text);
        Assert.DoesNotContain("SECRET", text);
        Assert.DoesNotContain("successfulJson=", text);
        Assert.DoesNotContain("A blue rectangle", text);
        Assert.DoesNotContain("Київ", text);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task SuccessfulJsonDefaultsToOriginalModelTextOnOneInformationLine(int failures)
    {
        var path = Path.Combine(folder.FullName, "image.jpg");
        await using (var output = File.Create(path))
            await new WorkerTests.Source().DownloadAsync(new Message(), output, default);
        const string content = """
            {
              "description": "Київ",
              "extracted_text": "12V\n1N5822\n1N5822"
            }
            """;
        var server = new OllamaClientTests.FakeServer
        {
            Respond = _ => new HttpResponseMessage
            {
                Content = JsonContent.Create(new { message = new { content }, done_reason = "stop", eval_count = 32 })
            }
        };
        using var http = new HttpClient(server);
        var client = new OllamaClient(http, new() { Enabled = true });
        var original = Log.Logger;
        using var logger = Options.CreateLogger();
        Log.Logger = logger;
        try
        {
            await client.ProcessBatchAsync([new AnalysisItem(17, -1, path, [], failures)],
                (_, result) => Assert.Equal("12V\n1N5822", result.ExtractedText),
                (_, details, _) => Assert.Fail(details), default);
        }
        finally
        {
            Log.Logger = original;
        }

        var line = Assert.Single(File.ReadAllLines(PathToLog), entry => entry.Contains(" successfulJson="));
        Assert.Contains($"[INF] Ollama analysis saved for image=17 attempt={failures + 1} ", line);
        Assert.Contains("doneReason=stop tokens=32 ", line);
        Assert.Contains($"contentBytes={Encoding.UTF8.GetByteCount(content)} ", line);
        Assert.Contains("Київ", line);
        Assert.Equal(content, JsonSerializer.Deserialize<string>(line.Split(" successfulJson=", 2)[1]));
    }

    [Fact]
    public async Task InvalidModelJsonLogsProgressStopsLoadingAndCanBeRetriedLater()
    {
        var settings = new Settings
        {
            Telegram = new() { Chats = [-1] },
            Ollama = new() { Enabled = true, MaxTokens = 256, MaxRetries = 1 },
            Storage = new() { Images = folder.FullName }
        };
        using var store = new Store(Path.Combine(folder.FullName, "retry.db"));
        var source = new WorkerTests.Source();
        store.BeginChat(-1, "A", 0, false);
        source.Posts[-1].Add(new Message { id = 42, media = new MessageMediaPhoto { photo = new Photo { id = 1 } } });
        Assert.True(await new Worker(settings, store, source).RunOnceAsync(source.Chats, default));

        var server = new OllamaClientTests.FakeServer
        {
            Respond = n => n is 2 or 5
                ? new HttpResponseMessage
                {
                    Content = JsonContent.Create(new
                    {
                        message = new { content = "{\"description\":\"SECRET" },
                        done_reason = "length", eval_count = 256
                    })
                }
                : OllamaClientTests.FakeServer.Success()
        };
        using var http = new HttpClient(server);
        var client = new OllamaClient(http, settings.Ollama);
        Task Poll() => client.ProcessBatchAsync(store.PendingAnalysis(settings),
            store.CompleteAnalysis, store.FailAnalysis, default);

        var original = Log.Logger;
        using var logger = Options.CreateLogger();
        Log.Logger = logger;
        try
        {
            await Poll();
            await Poll();
            await Poll();
            Assert.Equal(6, server.Requests.Count);
            Assert.Empty(store.PendingAnalysis(settings));
            Assert.Equal((1, 0), store.RetryFailed(settings, 1));
            await Poll();
            Assert.Equal(9, server.Requests.Count);
            Assert.Empty(store.PendingAnalysis(settings));
            Assert.Equal((0, 0), store.RetryFailed(settings));
            Assert.Equal(42, store.ReadCheckpoint(-1)?.LastId);
        }
        finally
        {
            Log.Logger = original;
        }

        var text = File.ReadAllText(PathToLog);
        Assert.Contains("[WRN] Ollama analysis pending for image=1 attempt=1/2", text);
        Assert.Contains("[ERR] Ollama analysis failed for image=1 attempt=2/2", text);
        Assert.Contains("stage=model-json reason=JsonException http=200 jsonLine=0 jsonByte=", text);
        Assert.Contains("doneReason=length tokens=256 maxTokens=256", text);
        Assert.Contains("Ollama batch ended saved=0 pending=0 failed=1", text);
        Assert.Contains("Ollama batch ended saved=1 pending=0 failed=0", text);
        Assert.False(settings.Ollama.LogFailedResponses);
        Assert.DoesNotContain("failedJson=", text);
        Assert.DoesNotContain("SECRET", text);
    }

    [Fact]
    public async Task OptInLogsExactFailedJsonOnOneLineWithoutSavingItToRetryDetails()
    {
        var path = Path.Combine(folder.FullName, "image.jpg");
        await using (var output = File.Create(path))
            await new WorkerTests.Source().DownloadAsync(new Message(), output, default);
        string content = "{\r\n\"description\":\"SECRET Київ\t\u001b[31m" + new string('Ї', 2300);
        string envelope = JsonSerializer.Serialize(new { message = new { content }, prompt_eval_count = 321 });
        const string invalid = """{"description":"SECRET missing text"}""";
        const string broken = "{\n\"message\":\"SECRET Україна";
        var server = new OllamaClientTests.FakeServer
        {
            Respond = n => n switch
            {
                2 => new HttpResponseMessage { Content = new StringContent(envelope) },
                3 => OllamaClientTests.FakeServer.Chat(invalid),
                4 => new HttpResponseMessage { Content = new StringContent(broken) },
                5 => new HttpResponseMessage(System.Net.HttpStatusCode.BadGateway) { Content = new StringContent("PRIVATE HTTP") },
                _ => OllamaClientTests.FakeServer.Success()
            }
        };
        using var http = new HttpClient(server);
        var client = new OllamaClient(http, new() { Enabled = true, LogFailedResponses = true, LogSuccessfulResponses = false });
        var items = Enumerable.Range(1, 5).Select(id => new AnalysisItem(id, -1, path, [])).ToList();
        items[^1] = items[^1] with { Failures = 1 };
        var original = Log.Logger;
        using var logger = Options.CreateLogger();
        Log.Logger = logger;
        try
        {
            await client.ProcessBatchAsync(items, (item, _) => Assert.Equal(5, item.Id), (_, details, _) =>
            {
                Assert.DoesNotContain("failedJson=", details);
                Assert.DoesNotContain("SECRET", details);
            }, default);
        }
        finally
        {
            Log.Logger = original;
        }

        var lines = File.ReadAllLines(PathToLog);
        var failures = lines.Where(line => line.Contains(" failedJson=")).ToArray();
        Assert.Equal(3, failures.Length);
        Assert.Contains($"responseBytes={Encoding.UTF8.GetByteCount(envelope)} ", failures[0]);
        Assert.Contains($"contentBytes={Encoding.UTF8.GetByteCount(content)} ", failures[0]);
        Assert.Contains($"contentChars={content.Length} ", failures[0]);
        Assert.Contains("promptTokens=321 ", failures[0]);
        Assert.Contains("SECRET Київ", failures[0]);
        Assert.DoesNotContain('\u001b', failures[0]);
        Assert.Contains($"responseBytes={Encoding.UTF8.GetByteCount(broken)} ", failures[2]);
        Assert.Equal([content, invalid, broken], failures.Select(line =>
            JsonSerializer.Deserialize<string>(line.Split(" failedJson=", 2)[1])));
        Assert.Contains(lines, line => line.Contains("[INF] Ollama analysis saved for image=5 attempt=2 "));
        Assert.DoesNotContain(lines, line => line.Contains("successfulJson="));
        Assert.DoesNotContain(lines, line => line.Contains("PRIVATE HTTP") || line.Contains("A blue rectangle"));
    }

    [Fact]
    public void ConcurrentWorkersAppendCompleteLines()
    {
        var options = Options with { Level = "Debug" };
        using (var logger = options.CreateLogger())
            logger.Information("First start");
        using (var logger = options.CreateLogger())
            Parallel.For(0, 200, id => logger.Debug("worker={Id}", id));
        var lines = File.ReadAllLines(PathToLog);
        Assert.Contains("First start", lines[0]);
        Assert.Equal(201, lines.Length);
        Assert.Equal(Enumerable.Range(0, 200), lines.Skip(1).Select(line => int.Parse(line.Split("worker=")[1])).Order());
    }
}
