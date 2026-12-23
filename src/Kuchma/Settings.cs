using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Kuchma;

internal sealed record Settings
{
    public TelegramSettings Telegram { get; init; } = new();
    public MatchingSettings Matching { get; init; } = new();
    public ReplySettings Reply { get; init; } = new();
    public OllamaSettings Ollama { get; init; } = new();
    public StorageSettings Storage { get; init; } = new();

    public static Settings Load(string file)
    {
        var options = new JsonSerializerOptions
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectNullableAnnotations = true
        };
        var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(file), options)
            ?? throw new InvalidDataException("Empty configuration.");
        settings.Validate();
        return settings;
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Telegram.DeviceModel))
            throw new InvalidDataException("Telegram.DeviceModel cannot be blank.");
        if (Telegram.Chats.Length == 0 || Telegram.Chats.Any(id => id >= 0 || id == long.MinValue)
            || Telegram.Chats.Distinct().Count() != Telegram.Chats.Length)
            throw new InvalidDataException("Telegram.Chats requires unique negative group or channel IDs.");
        if (Telegram.PollingIntervalSeconds is < 1 or > 86400 || Telegram.InitialHistoryLimit < 0)
            throw new InvalidDataException("Invalid Telegram polling interval or history limit.");
        if (!double.IsFinite(Matching.SimilarityThreshold) || Matching.SimilarityThreshold is <= 0 or > 100
            || Matching.MinimumQuality is < 0 or > 100)
            throw new InvalidDataException("Invalid matching threshold or minimum quality.");
        if (Storage.RetentionDays is < 0 or > 365000 || string.IsNullOrWhiteSpace(Storage.Database)
            || string.IsNullOrWhiteSpace(Storage.Images))
            throw new InvalidDataException("Check storage paths and retention.");
        if (Reply.Enabled && (!Reply.Template.Contains("{similarity}") || !File.Exists(Reply.Animation)))
            throw new InvalidDataException("Replies need an existing animation and {similarity} in the template.");
        if (Ollama.AllowedChatIds.Except(Telegram.Chats).Any()
            || (Ollama.Enabled && Ollama.AllowedChatIds.Length == 0))
            throw new InvalidDataException("Enabled analysis requires an explicit subset of Telegram.Chats.");
        if (!Uri.TryCreate(Ollama.Endpoint, UriKind.Absolute, out var endpoint)
            || endpoint.Scheme is not ("http" or "https") || string.IsNullOrWhiteSpace(Ollama.Model)
            || Ollama.MaxTokens <= 0 || Ollama.ContextLength <= Ollama.MaxTokens
            || Ollama.MaxImageDimension is < 1 or > 8192 || Ollama.Temperature < 0
            || !Regex.IsMatch(Ollama.KeepAlive, @"^[1-9][0-9]{0,4}[smh]\z"))
            throw new InvalidDataException("Check Ollama settings. Use a finite timeout such as 5m.");
    }
}

internal sealed record TelegramSettings
{
    public string DeviceModel { get; init; } = "kuchma.gif";
    public long[] Chats { get; init; } = [];
    public int PollingIntervalSeconds { get; init; } = 60;
    public int InitialHistoryLimit { get; init; } = 1000;
}

internal sealed record MatchingSettings
{
    public double SimilarityThreshold { get; init; } = 95;
    public int MinimumQuality { get; init; } = 50;
}

internal sealed record ReplySettings
{
    public bool Enabled { get; init; }
    public string Animation { get; init; } = "assets/kuchma.gif";
    public string Template { get; init; } = "Баян! Збіг — {similarity}%";
}

internal sealed record OllamaSettings
{
    public bool Enabled { get; init; }
    public long[] AllowedChatIds { get; init; } = [];
    public string Endpoint { get; init; } = "http://localhost:11434";
    public string Model { get; init; } = "qwen3-vl:2b-instruct";
    public int ContextLength { get; init; } = 4096;
    public double Temperature { get; init; } = 0;
    public int MaxTokens { get; init; } = 256;
    public int MaxImageDimension { get; init; } = 1024;
    public string KeepAlive { get; init; } = "5m";
    public bool UnloadAfterProcessing { get; init; } = true;
}

internal sealed record StorageSettings
{
    public string Database { get; init; } = "data/kuchma.db";
    public string Images { get; init; } = "data/images";
    public int RetentionDays { get; init; } = 30;
}
