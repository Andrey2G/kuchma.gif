using System.Globalization;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace Kuchma;

internal sealed record LoggingSettings
{
    public string Level { get; init; } = "Information";
    public bool Console { get; init; } = true;
    public string File { get; init; } = "logs/kuchma.log";
    public int MaxFileSizeMB { get; init; } = 10;
    public int MaxArchiveFiles { get; init; } = 5;

    private LogEventLevel MinimumLevel => Level.ToUpperInvariant() switch
    {
        "VERBOSE" => LogEventLevel.Verbose,
        "DEBUG" => LogEventLevel.Debug,
        "INFORMATION" => LogEventLevel.Information,
        "WARNING" => LogEventLevel.Warning,
        "ERROR" => LogEventLevel.Error,
        "FATAL" or "CRITICAL" => LogEventLevel.Fatal,
        _ => throw new InvalidDataException("Invalid Logging.Level.")
    };

    public void Validate()
    {
        _ = MinimumLevel;
        if (string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(File)) ||
            !File.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Logging.File must name a .log file.");
        if (MaxFileSizeMB < 1 || MaxArchiveFiles is < 1 or > 1000)
            throw new InvalidDataException("Logging requires a positive MaxFileSizeMB and 1 to 1000 archive files.");
    }

    public Logger CreateLogger()
    {
        Validate();
        const string format = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:l}{NewLine}";
        var formatter = new MessageTemplateTextFormatter(format, CultureInfo.InvariantCulture);
        var config = new LoggerConfiguration().MinimumLevel.Is(MinimumLevel)
            .WriteTo.Sink(new RollingLogFile(Path.GetFullPath(File), MaxFileSizeMB * 1024L * 1024, MaxArchiveFiles, formatter));
        if (Console)
            config.WriteTo.Console(formatter);
        return config.CreateLogger();
    }
}

// Keep the active filename stable for tail -F, even when the worker and Ollama log concurrently.
internal sealed class RollingLogFile : ILogEventSink
{
    private readonly Lock gate = new();
    private readonly string path;
    private readonly long limit;
    private readonly int keep;
    private readonly MessageTemplateTextFormatter formatter;

    public RollingLogFile(string path, long limit, int keep, MessageTemplateTextFormatter formatter)
    {
        this.path = path;
        this.limit = limit;
        this.keep = keep;
        this.formatter = formatter;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Surface an invalid destination at startup, before the worker connects to Telegram.
        using var file = File.Open(path, FileMode.Append, FileAccess.Write, FileShare.Read);
    }

    public void Emit(LogEvent logEvent)
    {
        lock (gate)
        {
            try
            {
                var file = new FileInfo(path);
                if (file.Exists && file.Length >= limit) Rotate();
                // Release the handle between events so normal file readers can open it on Windows.
                using var writer = new StreamWriter(path, append: true);
                formatter.Format(logEvent, writer);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Could not write the log ({error.GetType().Name}).");
            }
        }
    }

    private void Rotate()
    {
        string archive = Path.Combine(Path.GetDirectoryName(path)!, "archive");
        string stem = Path.GetFileNameWithoutExtension(path);
        string Archive(int n) => Path.Combine(archive, $"{stem}.{n}.log");

        try
        {
            Directory.CreateDirectory(archive);
            for (int i = keep - 1; i > 0; i--)
                if (File.Exists(Archive(i))) File.Move(Archive(i), Archive(i + 1), overwrite: true);
            File.Move(path, Archive(1), overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not rotate the log ({error.GetType().Name}).");
        }
    }
}
