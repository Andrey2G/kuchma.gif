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
        Assert.Equal(3, Valid.Ollama.MaxRetries);
        Assert.Equal("kuchma.gif", Valid.Telegram.DeviceModel);
        Assert.True(Valid.Telegram.IncludeOwnMessages);
        Assert.Equal(60, Valid.Telegram.PollingIntervalSeconds);
        Assert.Equal(95, Valid.Matching.SimilarityThreshold);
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
    public void RequiresDistinctGroupsOrChannels()
    {
        foreach (var chats in new long[][] { [], [0], [1], [-1, -1] })
            Assert.Throws<InvalidDataException>(() =>
                (Valid with { Telegram = new() { Chats = chats } }).Validate());
    }

    [Fact]
    public void OllamaAllowsZeroRetriesButRejectsNegativeValues()
    {
        (Valid with { Ollama = new() { MaxRetries = 0 } }).Validate();
        Assert.Throws<InvalidDataException>(() =>
            (Valid with { Ollama = new() { MaxRetries = -1 } }).Validate());
    }

    [Fact]
    public void EnablingOllamaRequiresOnlyTelegramChats() =>
        (Valid with { Ollama = new() { Enabled = true } }).Validate();
}
