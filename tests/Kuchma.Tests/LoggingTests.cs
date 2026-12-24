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
                Ollama = new() { Enabled = true, Endpoint = "https://private.example" },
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
                id = id, message = "private caption https://private.example/post?token=SECRET",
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
            await client.ProcessBatchAsync(batch, store.CompleteAnalysis, default);
            server.Respond = _ => throw new HttpRequestException("private exception SECRET");
            await client.ProcessBatchAsync(batch, store.CompleteAnalysis, default);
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
        Assert.DoesNotContain("A blue rectangle", text);
        Assert.DoesNotContain("Київ", text);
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
