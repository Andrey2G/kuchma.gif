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
        Assert.Equal(60, Valid.Telegram.PollingIntervalSeconds);
        Assert.Equal(95, Valid.Matching.SimilarityThreshold);
    }

    [Fact]
    public void LoadsCustomPollingInterval()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, """{"Telegram":{"Chats":[-123],"PollingIntervalSeconds":120}}""");
            Assert.Equal(120, Settings.Load(file).Telegram.PollingIntervalSeconds);
        }
        finally
        {
            File.Delete(file);
        }
    }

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
    public void AnalysisIsExplicitlyAllowedPerChat()
    {
        foreach (var ids in new long[][] { [], [-999] })
            Assert.Throws<InvalidDataException>(() =>
                (Valid with { Ollama = new() { Enabled = true, AllowedChatIds = ids } }).Validate());
    }
}
