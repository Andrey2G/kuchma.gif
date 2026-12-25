using Microsoft.Data.Sqlite;
using TL;

namespace Kuchma.Tests;

public sealed class TextWorkerTests : IDisposable
{
    // 22 words, so replacing the first word leaves 19 of 20 three-word phrases unchanged.
    private const string Story = "The city library opens its renovated reading room on Monday " +
        "and invites local families to explore the new science collection this weekend.";
    private static readonly string Edited = Story.Replace("The city", "Our city");
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("kuchma-text-");
    private readonly WorkerTests.Source source = new();
    private readonly Settings settings;

    public TextWorkerTests()
    {
        File.WriteAllBytes(Path.Combine(folder.FullName, "first.gif"), []);
        settings = new()
        {
            Telegram = new() { Chats = [-1, -2] },
            Storage = new() { Database = Path.Combine(folder.FullName, "test.db"), Images = folder.FullName },
            Reply = new() { Enabled = true, Animations = folder.FullName }
        };
        using var store = new Store(settings.Storage.Database);
        foreach (var (chat, title) in source.Chats) store.BeginChat(chat, title, 0, false);
    }

    public void Dispose() => folder.Delete(true);

    private static Message Post(int id, string body, long? channel = null, int? sender = null) => new()
    {
        id = id, message = body, date = DateTime.UnixEpoch.AddSeconds(id),
        from_id = new PeerUser { user_id = sender ?? id },
        fwd_from = channel is long origin ? new MessageFwdHeader
        {
            from_id = new PeerChannel { channel_id = origin }, channel_post = 789
        } : null
    };

    private async Task<bool> Poll(Settings? options = null)
    {
        using var store = new Store(settings.Storage.Database);
        return await new Worker(options ?? settings, store, source).RunOnceAsync(source.Chats, default);
    }

    private object? Scalar(string sql)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = settings.Storage.Database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        using var query = db.CreateCommand();
        query.CommandText = sql;
        return query.ExecuteScalar();
    }

    [Fact]
    public async Task DifferentChannelsAndPasteMatchTheFirstGroupPostAcrossRestarts()
    {
        source.Posts[-1].Add(Post(10, Story + " t.me/FirstNews", 101));
        Assert.True(await Poll(settings with { Reply = new() }));
        source.Posts[-1].AddRange([Post(11, Edited + " https://t.me/SecondNews", 202),
            Post(12, Edited.ToUpperInvariant() + " https://t.me/NewsBot?start=123")]);
        source.Posts[-2].Add(Post(20, Story, 101));
        source.FailReply = true;
        Assert.False(await Poll());
        using (var store = new Store(settings.Storage.Database))
        {
            var pending = store.PendingReplies(-1, settings.Matching);
            Assert.Equal([11, 12], pending.Select(p => p.MessageId));
            Assert.All(pending, p =>
            {
                Assert.Equal("text:10", p.ContentKey);
                Assert.Equal(95, p.Score);
                Assert.Equal(10, p.FirstSeenId);
            });
            Assert.False(pending[0].IsRepeat);
            Assert.True(pending[1].IsRepeat);
            Assert.Empty(store.PendingReplies(-2, settings.Matching));
        }
        Assert.Equal(2L, Scalar("SELECT count(*) FROM texts WHERE chat_id=-1 AND forwarded=1 AND source_message_id=789"));
        Assert.Equal(-1000000000202L, Scalar("SELECT source_chat_id FROM texts WHERE message_id=11"));
        Assert.Equal(1L, Scalar("SELECT count(*) FROM texts WHERE message_id=12 AND forwarded=0 AND source_chat_id IS NULL"));
        Assert.Equal(0L, Scalar("SELECT count(*) FROM links"));
        source.FailReply = false;
        Assert.True(await Poll());
        Assert.Equal(source.Attempts[0], source.Attempts[1]);
        Assert.Contains("95%", source.Attempts[1].Caption);
        Assert.EndsWith("#10", source.Attempts[1].Caption);
        Assert.EndsWith(".gif", source.Attempts[1].Media);
        Assert.Equal(settings.Reply.RepeatVideo, source.Attempts[2].Media);

        source.Posts[-1].AddRange([Post(13, Story, sender: 11), Post(14, Story, sender: 11)]);
        Assert.True(await Poll());
        Assert.Equal([11, 11, 12, 13], source.Attempts.Select(a => a.Id));
        Assert.Equal(settings.Reply.ShameVideo, source.Attempts.Last().Media);
        Assert.Equal(0L, Scalar("SELECT count(*) FROM texts WHERE reply_status='pending'"));
    }

    [Fact]
    public async Task CaptionMatchesPastedTextAndPreservesMediaPriorityAndAlbumBoundaries()
    {
        const string link = "https://t.me/News/42";
        source.Posts[-1].Add(Post(1, link));
        var original = Post(2, Story);
        var sameAlbum = Post(3, Story);
        original.grouped_id = sameAlbum.grouped_id = 77;
        var caption = Post(4, Story + " " + link, 100);
        caption.media = new MessageMediaPhoto { photo = new Photo { id = 4 } };
        var linkOnly = Post(5, link);
        caption.grouped_id = linkOnly.grouped_id = 88;
        var duplicate = Post(6, Story + " " + link);
        duplicate.media = new MessageMediaPhoto { photo = new Photo { id = 6 } };
        source.Posts[-1].AddRange([original, sameAlbum, caption, linkOnly, duplicate]);
        source.FailReply = true;
        Assert.False(await Poll());
        using var store = new Store(settings.Storage.Database);
        var replies = store.PendingReplies(-1, settings.Matching);
        Assert.Equal([(4, "text", 2), (6, "image", 4)], replies.Select(r => (r.MessageId, r.Kind, r.FirstSeenId)));
        Assert.All(replies, r => Assert.False(r.IsRepeat));
        Assert.Equal(100, replies[0].Score);
        Assert.Equal(2L, Scalar("SELECT first_seen_id FROM texts WHERE message_id=6"));
        Assert.Equal(1L, Scalar("SELECT first_seen_id FROM links WHERE message_id=4"));
    }

    [Fact]
    public async Task DisabledOrProtectedTextDoesNotEnterHistoryAndThresholdControlsNearCopies()
    {
        var disabled = settings with { Matching = new() { TextSimilarityThreshold = 0 } };
        source.Posts[-1].Add(Post(1, Story, 100));
        Assert.True(await Poll(disabled));
        var restricted = Post(2, Story);
        restricted.flags = Message.Flags.noforwards;
        var temporary = Post(3, Story);
        temporary.ttl_period = 10;
        source.Posts[-1].AddRange([restricted, temporary, Post(4, "good morning"), Post(5, Story), Post(6, Edited)]);
        Assert.True(await Poll(settings with { Matching = new() { TextSimilarityThreshold = 95.1 } }));
        Assert.Empty(source.Attempts);
        Assert.Equal(2L, Scalar("SELECT count(*) FROM texts"));
        source.Posts[-1].Add(Post(7, Story, 100));
        Assert.True(await Poll());
        Assert.EndsWith("#5", Assert.Single(source.Attempts).Caption);
        Assert.Equal(7L, Scalar("SELECT last_message_id FROM chats WHERE chat_id=-1"));
    }
}
