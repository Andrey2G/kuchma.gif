using Serilog;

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
