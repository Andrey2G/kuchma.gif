namespace Kuchma.Tests;

public class SettingsTests
{
    private static readonly Settings Valid = new() { Telegram = new() { Chats = [-123] } };

    [Fact]
    public void DefaultsAreDryAndLocal()
    {
        Valid.Validate();
        Assert.False(Valid.Reply.Enabled);
        Assert.False(Valid.Ollama.Enabled);
        Assert.Equal(1.15, Valid.Ollama.RepeatPenalty);
        Assert.Equal(1024, Valid.Ollama.MaxTokens);
        Assert.Equal(3, Valid.Ollama.MaxRetries);
        Assert.Equal("kuchma.gif", Valid.Telegram.DeviceModel);
        Assert.True(Valid.Telegram.IncludeOwnMessages);
        Assert.Equal(60, Valid.Telegram.PollingIntervalSeconds);
        Assert.Equal(95, Valid.Matching.SimilarityThreshold);
        Assert.Equal(95, Valid.Matching.TextSimilarityThreshold);
    }

    [Fact]
    public void LoadsCustomTelegramSettings()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, """{"Telegram":{"Chats":[-123],"DeviceModel":"Kuchma SER8","IncludeOwnMessages":false,"PollingIntervalSeconds":120}}""");
            var settings = Settings.Read(file);
            settings.Validate();
            var telegram = settings.Telegram;
            Assert.Equal("Kuchma SER8", telegram.DeviceModel);
            Assert.False(telegram.IncludeOwnMessages);
            Assert.Equal(120, telegram.PollingIntervalSeconds);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("""{"LinkTemplate":"Old {similarity}%"}""", "Old {similarity}%")]
    [InlineData("""{"LinkTemplate":"Old","ExactTemplate":"New"}""", "New")]
    [InlineData("""{"ExactTemplate":"New","LinkTemplate":"Old"}""", "New")]
    public void ExactTemplateTakesPrecedenceOverLegacySettings(string replyJson, string expected)
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, $$"""{"Telegram":{"Chats":[-123]},"Reply":{{replyJson}}}""");
            var settings = Settings.Read(file);
            Assert.Equal(expected, settings.Reply.ExactTemplate);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void RejectsBlankDeviceModel(string model) =>
        Assert.Throws<InvalidDataException>(() =>
            (Valid with { Telegram = Valid.Telegram with { DeviceModel = model } }).Validate());

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(101)]
    public void RejectsInvalidThreshold(double threshold) =>
        Assert.Throws<InvalidDataException>(() =>
            (Valid with { Matching = new() { SimilarityThreshold = threshold } }).Validate());

    [Fact]
    public void ValidatesTextThresholdAndAllowsDisablingIt()
    {
        (Valid with { Matching = new() { TextSimilarityThreshold = 0 } }).Validate();
        (Valid with { Matching = new() { TextSimilarityThreshold = 100 } }).Validate();
        foreach (double threshold in new[] { -1, double.NaN, 100.01 })
            Assert.Throws<InvalidDataException>(() =>
                (Valid with { Matching = new() { TextSimilarityThreshold = threshold } }).Validate());
    }

    [Fact]
    public void RequiresDistinctGroupsOrChannels()
    {
        foreach (var chats in new long[][] { [], [0], [1], [-1, -1] })
            Assert.Throws<InvalidDataException>(() =>
                (Valid with { Telegram = new() { Chats = chats } }).Validate());
    }

    [Theory]
    [InlineData(2048)]
    [InlineData(4096)]
    public void OllamaReportsBothValuesWhenContextIsTooSmall(int contextLength)
    {
        var settings = Valid with { Ollama = new() { ContextLength = contextLength, MaxTokens = 4096 } };
        var error = Assert.Throws<InvalidDataException>(settings.Validate);
        Assert.Equal($"Ollama.ContextLength ({contextLength}) must be greater than Ollama.MaxTokens (4096).", error.Message);
    }

    [Fact]
    public void OllamaAllowsLargerContextAndZeroRetries() =>
        (Valid with { Ollama = new() { ContextLength = 8192, MaxTokens = 4096, MaxRetries = 0 } }).Validate();

    [Theory]
    [InlineData("""{"Endpoint":"ftp://private.example"}""", "Endpoint")]
    [InlineData("""{"Endpoint":"private.example"}""", "Endpoint")]
    [InlineData("""{"Model":" "}""", "Model")]
    [InlineData("""{"MaxTokens":0}""", "MaxTokens")]
    [InlineData("""{"MaxRetries":-1}""", "MaxRetries")]
    [InlineData("""{"MaxImageDimension":0}""", "MaxImageDimension")]
    [InlineData("""{"MaxImageDimension":8193}""", "MaxImageDimension")]
    [InlineData("""{"Temperature":-1}""", "Temperature")]
    [InlineData("""{"RepeatPenalty":0}""", "RepeatPenalty")]
    [InlineData("""{"RepeatPenalty":-1}""", "RepeatPenalty")]
    [InlineData("""{"KeepAlive":"0m"}""", "KeepAlive")]
    public void OllamaNamesTheInvalidSetting(string json, string setting)
    {
        var settings = Valid with { Ollama = System.Text.Json.JsonSerializer.Deserialize<OllamaSettings>(json)! };
        var error = Assert.Throws<InvalidDataException>(settings.Validate);
        Assert.Contains($"Ollama.{setting}", error.Message);
        Assert.DoesNotContain("private.example", error.Message);
        if (setting != "KeepAlive") Assert.DoesNotContain("5m", error.Message);
    }

    [Fact]
    public void EnablingOllamaRequiresOnlyTelegramChats() =>
        (Valid with { Ollama = new() { Enabled = true } }).Validate();
}
