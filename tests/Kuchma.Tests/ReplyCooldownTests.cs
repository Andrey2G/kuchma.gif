using TL;

namespace Kuchma.Tests;

public class ReplyCooldownTests : IDisposable
{
    private const string Url = "https://news.example/A";
    private static readonly DateTime Start = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("kuchma-cooldown-");
    private readonly WorkerTests.Source source = new();
    private readonly Settings options;

    public ReplyCooldownTests()
    {
        File.WriteAllBytes(Path.Combine(folder.FullName, "first.gif"), []);
        options = new()
        {
            Telegram = new() { Chats = [-1, -2] },
            Storage = new() { Database = Path.Combine(folder.FullName, "test.db"), Images = folder.FullName },
            Reply = new() { Enabled = true, Animations = folder.FullName }
        };
        using var store = new Store(options.Storage.Database);
        foreach (var (id, title) in source.Chats) store.BeginChat(id, title, 0, false);
    }

    public void Dispose() => folder.Delete(true);

    private static Message Link(int id, string url = Url, long sender = 10, int minute = 0) => new()
    {
        id = id, message = url, date = Start.AddMinutes(minute), from_id = new PeerUser { user_id = sender }
    };

    private async Task<bool> Poll(ReplySettings? reply = null)
    {
        using var store = new Store(options.Storage.Database);
        var worker = new Worker(options with { Reply = reply ?? options.Reply }, store, source);
        return await worker.RunOnceAsync(source.Chats, default);
    }

    [Fact]
    public async Task InterleavedLinksHaveIndependentWindowsPerSenderAndChatEvenWithTheSameFirstPost()
    {
        const string other = "https://news.example/a";
        source.Posts[-1].AddRange([
            Link(1, $"{Url} {other}"), Link(2), Link(3), Link(4),
            Link(5, other), Link(6, sender: 20), Link(7, other), Link(8), Link(9, other),
            Link(10, sender: 20), Link(11, sender: 20)
        ]);
        source.Posts[-2].AddRange([Link(1), Link(2)]);
        Assert.True(await Poll());
        Assert.Equal([2, 3, 5, 6, 7, 10], source.Attempts.Where(a => a.Chat == -1).Select(a => a.Id));
        Assert.Equal([3, 7, 10], source.Attempts.Where(a => a.Caption == "no-no-no").Select(a => a.Id));
        Assert.EndsWith(".gif", source.Attempts[0].Media);
        Assert.Equal(options.Reply.RepeatVideo, source.Attempts.Single(a => a.Id == 6).Media);
        Assert.EndsWith(".gif", Assert.Single(source.Attempts, a => a.Chat == -2).Media);

        using var store = new Store(options.Storage.Database);
        Assert.Equal(11, store.ReadCheckpoint(-1)?.LastId);
        Assert.Empty(store.PendingReplies(-1));
    }

    [Fact]
    public async Task MissingSendersAreNotGroupedAndSendAsChannelsHaveTheirOwnIdentity()
    {
        var hidden = new Message { id = 2, flags = Message.Flags.post, date = Start, message = Url };
        var hiddenAgain = new Message { id = 3, flags = Message.Flags.post, date = Start, message = Url };
        var channel = new PeerChannel { channel_id = 10 };
        source.Posts[-1].AddRange([
            Link(1), hidden, hiddenAgain, Link(4, sender: 10),
            new Message { id = 5, from_id = channel, date = Start, message = Url },
            new Message { id = 6, from_id = channel, date = Start, message = Url }
        ]);
        Assert.True(await Poll());
        Assert.Equal([2, 3, 4, 5, 6], source.Attempts.Select(a => a.Id));
        Assert.Equal(6, Assert.Single(source.Attempts, a => a.Caption == "no-no-no").Id);
    }

    [Fact]
    public async Task CaptionLinksAndStandaloneLinksNeverMatchEachOtherAndHaveIndependentCooldowns()
    {
        const string earlier = "https://news.example/earlier";
        source.Posts[-1].Add(Link(1, earlier, source.UserId));
        for (int id = 2; id <= 5; id++)
            source.Posts[-1].Add(new Message
            {
                id = id, date = Start, flags = Message.Flags.out_, message = id == 2 ? $"{earlier} {Url}" : "",
                media = new MessageMediaPhoto { photo = new Photo { id = id } }
            });
        for (int id = 6; id <= 9; id++) source.Posts[-1].Add(Link(id, sender: source.UserId));
        Assert.True(await Poll());
        Assert.Equal([3, 4, 7, 8], source.Attempts.Select(a => a.Id));
        Assert.EndsWith("#2", source.Attempts[0].Caption);
        Assert.EndsWith("#6", source.Attempts[2].Caption);
        Assert.Equal([4, 8], source.Attempts.Where(a => a.Media == options.Reply.ShameVideo).Select(a => a.Id));
        Assert.True(File.Exists(Path.Combine(folder.FullName, "-1", "5.jpg")));
    }

    [Fact]
    public async Task WarningSurvivesRetryAndRestartAndSilenceExpiresOneHourAfterWarning()
    {
        source.Posts[-1].AddRange([Link(1), Link(2)]);
        Assert.True(await Poll());
        source.FailReply = true;
        source.Posts[-1].AddRange([Link(3, minute: 59), Link(4, minute: 60)]);
        Assert.False(await Poll());
        Assert.Equal(("no-no-no", "assets/repeat/shame.mp4"), (source.Attempts[1].Caption, source.Attempts[1].Media));
        source.FailReply = false;
        Assert.True(await Poll());
        Assert.Equal(source.Attempts[1], source.Attempts[2]);
        source.Posts[-1].AddRange([Link(5, minute: 118), Link(6, minute: 119), Link(7, minute: 179)]);
        Assert.True(await Poll());
        Assert.Equal([2, 3, 3, 6, 7], source.Attempts.Select(a => a.Id));
        Assert.All(source.Attempts.Skip(3), a => Assert.Equal(options.Reply.RepeatVideo, a.Media));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public async Task CooldownCanBeCustomizedOrDisabled(int minutes)
    {
        var settings = options.Reply with { CooldownMinutes = minutes, ShameTemplate = "Stop", ShameVideo = "custom.mp4" };
        source.Posts[-1].AddRange([Link(1), Link(2), Link(3, minute: 1), Link(4, minute: 5), Link(5, minute: 6)]);
        Assert.True(await Poll(settings));
        int[] expected = minutes == 0 ? [2, 3, 4, 5] : [2, 3, 5];
        Assert.Equal(expected, source.Attempts.Select(a => a.Id));
        if (minutes == 0)
            Assert.DoesNotContain(source.Attempts, a => a.Caption == "Stop");
        else
            Assert.Equal("custom.mp4", Assert.Single(source.Attempts, a => a.Caption == "Stop").Media);
    }
}
