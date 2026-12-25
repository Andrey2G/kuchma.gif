using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Kuchma;

internal sealed record Settings
{
    public TelegramSettings Telegram { get; init; } = new();
    public MatchingSettings Matching { get; init; } = new();
    public VideoSettings Video { get; init; } = new();
    public ReplySettings Reply { get; init; } = new();
    public OllamaSettings Ollama { get; init; } = new();
    public StorageSettings Storage { get; init; } = new();
    public LoggingSettings Logging { get; init; } = new();

    public static Settings Read(string file)
    {
        var options = new JsonSerializerOptions
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectNullableAnnotations = true
        };
        return JsonSerializer.Deserialize<Settings>(File.ReadAllText(file), options)
            ?? throw new InvalidDataException("Empty configuration.");
    }

    public void Validate()
    {
        Logging.Validate();
        Telegram.ValidateDeviceModel();
        if (Telegram.Chats.Length == 0 || Telegram.Chats.Any(id => id >= 0 || id == long.MinValue)
            || Telegram.Chats.Distinct().Count() != Telegram.Chats.Length)
            throw new InvalidDataException("Telegram.Chats requires unique negative group or channel IDs.");
        if (Telegram.PollingIntervalSeconds is < 1 or > 86400 || Telegram.InitialHistoryLimit < 0)
            throw new InvalidDataException("Invalid Telegram polling interval or history limit.");
        if (!double.IsFinite(Matching.SimilarityThreshold) || Matching.SimilarityThreshold is <= 0 or > 100
            || Matching.MinimumQuality is < 0 or > 100)
            throw new InvalidDataException("Invalid matching threshold or minimum quality.");
        if (!double.IsFinite(Matching.TextSimilarityThreshold) || Matching.TextSimilarityThreshold is < 0 or > 100)
            throw new InvalidDataException("Matching.TextSimilarityThreshold must be between 0 and 100.");
        if (Storage.RetentionDays is < 0 or > 365000 || string.IsNullOrWhiteSpace(Storage.Database)
            || string.IsNullOrWhiteSpace(Storage.Images))
            throw new InvalidDataException("Check storage paths and retention.");
        if (Video.Enabled) Video.Validate();
        if (Reply.Enabled) Reply.Validate();
        Ollama.Validate();
    }
}

internal sealed record TelegramSettings
{
    public string DeviceModel { get; init; } = "kuchma.gif";
    public long[] Chats { get; init; } = [];
    public bool IncludeOwnMessages { get; init; } = true;
    public int PollingIntervalSeconds { get; init; } = 60;
    // Only used to resume an interrupted history import from an older release.
    public int InitialHistoryLimit { get; init; } = 1000;

    public void ValidateDeviceModel()
    {
        if (string.IsNullOrWhiteSpace(DeviceModel))
            throw new InvalidDataException("Telegram.DeviceModel cannot be blank.");
    }
}

internal sealed record MatchingSettings
{
    public double SimilarityThreshold { get; init; } = 95;
    public int MinimumQuality { get; init; } = 50;
    public double TextSimilarityThreshold { get; init; } = TextMatcher.Threshold;
}

internal sealed record VideoSettings
{
    public bool Enabled { get; init; }
    public string FfmpegPath { get; init; } = "ffmpeg";
    public string FfprobePath { get; init; } = "ffprobe";
    public int MaxFileSizeMB { get; init; } = 100;
    public int MaxDurationSeconds { get; init; } = 300;
    public int SampleFrames { get; init; } = 10;
    public double SimilarityThreshold { get; init; } = 90;
    public bool AnalyzeWithOllama { get; init; } = true;
    public bool KeepOriginal { get; init; }

    public void Validate()
    {
        if (MaxFileSizeMB < 1 || MaxDurationSeconds < 1 || SampleFrames is < 3 or > 30 ||
            !double.IsFinite(SimilarityThreshold) || SimilarityThreshold is <= 0 or > 100)
            throw new InvalidDataException("Check Video size, duration, SampleFrames (3–30) and similarity threshold.");
        CheckTool(FfmpegPath, nameof(FfmpegPath));
        CheckTool(FfprobePath, nameof(FfprobePath));
    }

    private static void CheckTool(string path, string setting)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            var directories = Path.GetDirectoryName(path) is { Length: > 0 }
                ? new[] { "" }
                : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
            foreach (var directory in directories)
            {
                var file = Path.Combine(directory, path);
                if (OperatingSystem.IsWindows() && !Path.HasExtension(file)) file += ".exe";
                if (File.Exists(file) && (OperatingSystem.IsWindows() || (File.GetUnixFileMode(file) &
                    (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0))
                    return;
            }
        }
        throw new InvalidDataException($"Video.{setting} must name an executable on PATH or point to its location.");
    }
}

internal sealed record OllamaSettings
{
    public bool Enabled { get; init; }
    public string Endpoint { get; init; } = "http://localhost:11434";
    public string Model { get; init; } = "qwen3-vl:2b-instruct";
    public int ContextLength { get; init; } = 4096;
    public double Temperature { get; init; } = 0;
    public double RepeatPenalty { get; init; } = 1.15;
    public int MaxTokens { get; init; } = 1024;
    public int MaxRetries { get; init; } = 3;
    public bool LogSuccessfulResponses { get; init; } = true;
    public bool LogFailedResponses { get; init; }
    public int MaxImageDimension { get; init; } = 1024;
    public string KeepAlive { get; init; } = "5m";
    public bool UnloadAfterProcessing { get; init; } = true;

    public void Validate()
    {
        if (MaxRetries < 0)
            throw new InvalidDataException("Ollama.MaxRetries cannot be negative.");
        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https"))
            throw new InvalidDataException("Ollama.Endpoint must be an absolute HTTP or HTTPS URL.");
        if (string.IsNullOrWhiteSpace(Model))
            throw new InvalidDataException("Ollama.Model cannot be blank.");
        if (MaxTokens <= 0)
            throw new InvalidDataException("Ollama.MaxTokens must be greater than zero.");
        if (ContextLength <= MaxTokens)
            throw new InvalidDataException(
                $"Ollama.ContextLength ({ContextLength}) must be greater than Ollama.MaxTokens ({MaxTokens}).");
        if (MaxImageDimension is < 1 or > 8192)
            throw new InvalidDataException("Ollama.MaxImageDimension must be between 1 and 8192 pixels.");
        if (Temperature < 0)
            throw new InvalidDataException("Ollama.Temperature cannot be negative.");
        if (!double.IsFinite(RepeatPenalty) || RepeatPenalty <= 0)
            throw new InvalidDataException("Ollama.RepeatPenalty must be a finite number greater than zero.");
        if (!Regex.IsMatch(KeepAlive, @"^[1-9][0-9]{0,4}[smh]\z"))
            throw new InvalidDataException("Ollama.KeepAlive must be 1 to 99999 followed by s, m or h, for example 5m.");
    }
}

internal sealed record StorageSettings
{
    public string Database { get; init; } = "data/kuchma.db";
    public string Images { get; init; } = "data/images";
    public int RetentionDays { get; init; } = 30;
}
