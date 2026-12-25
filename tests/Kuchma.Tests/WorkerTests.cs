using TL;

namespace Kuchma.Tests;

public class WorkerTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("kuchma-");
    private string Database => Path.Combine(folder.FullName, "worker.db");
    private Settings Options => new()
    {
        Telegram = new() { Chats = [-1, -2] },
        Storage = new() { Database = Database, Images = folder.FullName }
    };
    public void Dispose() => folder.Delete(true);

    internal sealed class Source : ITelegram
    {
        public long UserId => 100;
        public bool FailDownload;
        public int? FailDownloadAt;
        public bool FailReply;
        public List<(long Chat, int Id, long Random, string Caption, string Media)> Attempts { get; } = [];

        public Task<int?> ReplyAsync(PendingReply post, string mediaPath, string template, CancellationToken ct)
        {
            var caption = TelegramClient.ReplyCaption(new Chat { id = -post.ChatId }, post, template);
            Attempts.Add((post.ChatId, post.MessageId, post.RandomId, caption.Text, mediaPath));
            if (FailReply) throw new IOException();
            return Task.FromResult<int?>(42);
        }
        public Dictionary<long, string> Chats { get; } = new() { [-1] = "A", [-2] = "B" };
        public Dictionary<long, List<Message>> Posts { get; } = new() { [-1] = [], [-2] = [] };

        public Task<IReadOnlyList<MessageBase>> GetHistoryAsync(long chatId, int offsetId, int minId, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<MessageBase>>(Posts[chatId].Where(m => m.id > minId && (offsetId == 0 || m.id < offsetId))
                .OrderByDescending(m => m.id).Take(limit).ToArray());

        public async Task DownloadAsync(Message message, Stream output, CancellationToken ct)
        {
            using var bitmap = new SkiaSharp.SKBitmap(128, 128);
            bitmap.Erase(message.media is MessageMediaPhoto { photo: Photo { id: 456 } }
                ? SkiaSharp.SKColors.Red : SkiaSharp.SKColors.Blue);
            using var image = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
            await output.WriteAsync(image.ToArray(), ct);
            if (FailDownload || message.id == FailDownloadAt) throw new IOException();
        }
    }

    [Fact]
    public void MatchingIsLimitedToEarlierEligibleImagesInTheSameChat()
    {
        using var store = new Store(Database);
        store.BeginChat(-1, "A", 0, false);
        var first = new ImagePost(-1, 1, 5, null, DateTime.UtcNow, "one");
        var hash = new Fingerprint(new byte[32], new byte[32], 70);
        store.SavePhoto(first, hash);
        PostMatch? Find(Post post, Fingerprint fingerprint, int quality = 50) =>
            store.FindPost(post, new([new(fingerprint)], ""), Options with { Matching = new() { MinimumQuality = quality } });
        var next = first with { MessageId = 2, AlbumId = null };
        Assert.Null(Find(next with { ChatId = -2 }, hash, 50));
        Assert.Null(Find(first with { AlbumId = null }, hash, 50));
        Assert.Equal(100, Find(next, hash with { Quality = 0 })?.Score);
        var changed = new Fingerprint([1], new byte[32], 75);
        changed.Pdq[0] = 255;
        changed.Pdq[1] = 15;
        Assert.Equal(95.3125, Find(next, changed, 50)?.Score);
        Assert.Null(Find(next, changed with { Quality = 49 }, 50));
        Assert.Null(Find(next, changed, 71));
        store.SavePhoto(next, changed);
        changed.Pdq[1] = 255;
        var third = next with { MessageId = 3 };
        Assert.Equal(2, Find(third, changed with { Sha256 = [2] }, 50)?.FirstSeenId);
    }

    [Fact]
    public void FirstSeenAndScoreUseTheEarliestQualifyingPostEvenWhenALaterCopyIsExact()
    {
        using var store = new Store(Database);
        store.BeginChat(-1, "A", 0, false);
        store.BeginChat(-2, "B", 0, false);
        var post = new ImagePost(-1, 10, 1, null, DateTime.UtcNow, "image.jpg");
        var hash = new Fingerprint([1], new byte[32], 80);
        var similar = new Fingerprint([2], new byte[32], 80);
        similar.Pdq[0] = 255;
        store.SavePhoto(post with { ChatId = -2, MessageId = 1 }, hash);
        store.SavePhoto(post with { MessageId = 3, AlbumId = null }, similar with { Quality = 20 });
        var unrelated = new Fingerprint([3], Enumerable.Repeat(byte.MaxValue, 32).ToArray(), 80);
        store.SavePhoto(post with { MessageId = 4, AlbumId = null }, unrelated);
        store.SavePhoto(post with { MessageId = 5, AlbumId = null }, similar);
        store.SavePhoto(post with { MessageId = 6, AlbumId = null }, hash);
        store.SavePhoto(post, hash, allowReply: true);
        var reply = Assert.Single(store.PendingReplies(-1));
        Assert.Equal(5, reply.FirstSeenId);
        Assert.Equal(96.875, reply.Score);
        Assert.True(reply.IsRepeat);
    }

    [Fact]
    public async Task FirstRepostUsesAGifThenVideoFromTheThirdPostWithinEachChat()
    {
        var source = new Source { FailReply = true };
        var settings = Options with { Reply = new() { Enabled = true, Animations = folder.FullName } };
        var gif = Path.Combine(folder.FullName, "first.gif");
        File.WriteAllBytes(gif, []);
        using (var store = new Store(Database))
        {
            var worker = new Worker(settings, store, source);
            await worker.RunOnceAsync(source.Chats, default);
            // An album cannot count as a previous single-photo post.
            source.Posts[-1].AddRange([PhotoPost(1, 7), PhotoPost(2, 7), PhotoPost(3), PhotoPost(4)]);
            source.Posts[-2].Add(PhotoPost(1));
            Assert.False(await worker.RunOnceAsync(source.Chats, default));
            var first = Assert.Single(source.Attempts);
            Assert.Equal(4, first.Id);
            Assert.Equal(gif, first.Media);
        }
        source.FailReply = false;
        source.Posts[-1].Add(PhotoPost(5));
        source.Posts[-2].Add(PhotoPost(2));
        using var reopened = new Store(Database);
        Assert.True(await new Worker(settings, reopened, source).RunOnceAsync(source.Chats, default));
        Assert.Equal(4, source.Attempts.Count);
        Assert.Equal(source.Attempts[0], source.Attempts[1]);
        Assert.Equal((5, settings.Reply.RepeatVideo), (source.Attempts[2].Id, source.Attempts[2].Media));
        Assert.Equal((-2L, 2, gif), (source.Attempts[3].Chat, source.Attempts[3].Id, source.Attempts[3].Media));
        Assert.All(source.Attempts, attempt => Assert.EndsWith(attempt.Chat == -1 ? "#3" : "#1", attempt.Caption));
    }

    [Fact]
    public async Task HistoryDryRunsAndAlbumsNeverCauseRepeatedReplies()
    {
        var source = new Source();
        source.Posts[-1].AddRange([PhotoPost(1), PhotoPost(2)]);
        var gif = Path.Combine(folder.FullName, "first.gif");
        File.WriteAllBytes(gif, []);
        var live = Options with
        {
            Telegram = new() { Chats = [-1, -2], InitialHistoryLimit = 5 },
            Reply = new() { Enabled = true, Animations = folder.FullName }
        };
        using (var store = new Store(Database))
        {
            Assert.True(await new Worker(live, store, source).RunOnceAsync(source.Chats, default));
            Assert.Equal(2, store.ReadCheckpoint(-1)?.LastId);
            Assert.False(Directory.Exists(Path.Combine(folder.FullName, "-1")));
            Assert.Empty(source.Attempts);
            source.Posts[-1].AddRange([PhotoPost(3, 6), PhotoPost(4, 6)]);
            Assert.True(await new Worker(Options, store, source).RunOnceAsync(source.Chats, default));
            Assert.Empty(store.PendingReplies(-1));
            source.Posts[-1].AddRange([PhotoPost(5, 7), PhotoPost(6, 7)]);
            source.Posts[-2].Add(PhotoPost(4));
            source.FailReply = true;
            Assert.False(await new Worker(live, store, source).RunOnceAsync(source.Chats, default));
            var pending = Assert.Single(store.PendingReplies(-1));
            Assert.Equal(5, pending.MessageId);
            Assert.Equal(3, pending.FirstSeenId);
            Assert.Empty(store.PendingReplies(-2));
        }
        source.FailReply = false;
        using var reopened = new Store(Database);
        var worker = new Worker(live, reopened, source);
        Assert.True(await worker.RunOnceAsync(source.Chats, default));
        Assert.True(await worker.RunOnceAsync(source.Chats, default));
        Assert.Equal(2, source.Attempts.Count);
        Assert.Equal(source.Attempts[0], source.Attempts[1]);
        Assert.Equal((-1L, 5, source.Attempts[0].Random, "Це ж було вже! Перше згадування — #3", gif),
            source.Attempts[0]);
        Assert.Empty(reopened.PendingReplies(-1));
    }

    private Worker WorkerWithReplies(Store store, Source source, bool? includeOwn = null)
    {
        var options = Options with { Reply = new() { Enabled = true, Animations = folder.FullName } };
        if (includeOwn.HasValue)
            options = options with { Telegram = options.Telegram with { IncludeOwnMessages = includeOwn.Value } };
        File.WriteAllBytes(Path.Combine(folder.FullName, "first.gif"), []);
        return new Worker(options, store, source);
    }

    [Fact]
    public async Task MatchesTheSecondOfTwoOwnLinksInOnePollByDefault()
    {
        const string url = "https://google.com";
        var source = new Source();
        using var store = new Store(Database);
        var worker = WorkerWithReplies(store, source);
        await worker.RunOnceAsync(source.Chats, default);
        foreach (string text in new[] { "test", url, "test", "test 2", url })
            source.Posts[-1].Add(new Message
            {
                id = source.Posts[-1].Count + 1, flags = Message.Flags.out_, message = text,
                entities = text == url ? [new MessageEntityUrl { length = url.Length }] : []
            });

        Assert.True(await worker.RunOnceAsync(source.Chats, default));
        var reply = Assert.Single(source.Attempts);
        Assert.Equal(5, reply.Id);
        Assert.EndsWith("#2", reply.Caption);
        Assert.EndsWith(".gif", reply.Media);
        Assert.Equal(5, store.ReadCheckpoint(-1)?.LastId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OwnPhotoAndCaptionFollowTheSameSwitchAndCheckpoint(bool includeOwn)
    {
        const string url = "https://example.org/news";
        var source = new Source();
        using var store = new Store(Database);
        var worker = WorkerWithReplies(store, source, includeOwn);
        await worker.RunOnceAsync(source.Chats, default);
        var own = PhotoPost(1);
        own.flags = Message.Flags.out_;
        own.message = url;
        source.Posts[-1].Add(own);
        Assert.True(await worker.RunOnceAsync(source.Chats, default));
        Assert.Equal(1, store.ReadCheckpoint(-1)?.LastId);
        Assert.Equal(includeOwn, File.Exists(Path.Combine(folder.FullName, "-1", "1.jpg")));

        source.Posts[-1].AddRange([
            new Message { id = 2, message = url }, PhotoPost(3),
            new Message { id = 4, message = url }, PhotoPost(5)
        ]);
        Assert.True(await worker.RunOnceAsync(source.Chats, default));
        int[] expected = includeOwn ? [3, 4, 5] : [4, 5];
        Assert.Equal(expected, source.Attempts.Select(a => a.Id));
        Assert.Equal(5, store.ReadCheckpoint(-1)?.LastId);
    }

    [Fact]
    public async Task SkipsReactionCaptionsButMatchesStandaloneTextReplies()
    {
        const string url = "https://t.me/News/42";
        static Message Reaction(int id, string mime) => new()
        {
            id = id, flags = Message.Flags.out_, reply_to = new MessageReplyHeader { reply_to_msg_id = 1 },
            media = new MessageMediaDocument { document = new Document { mime_type = mime } },
            message = "тут", entities = [new MessageEntityTextUrl { length = 3, url = url }]
        };

        var source = new Source();
        using var store = new Store(Database);
        var worker = WorkerWithReplies(store, source);
        await worker.RunOnceAsync(source.Chats, default);
        var incoming = Reaction(5, "image/gif");
        incoming.flags = 0;
        source.Posts[-1].AddRange([
            Reaction(2, "image/gif"), Reaction(3, "video/mp4"),
            new Message { id = 4, flags = Message.Flags.out_, reply_to = new MessageReplyHeader { reply_to_msg_id = 1 }, message = url },
            incoming, new Message { id = 6, message = url }
        ]);
        Assert.True(await worker.RunOnceAsync(source.Chats, default));
        var reply = Assert.Single(source.Attempts);
        Assert.Equal(6, reply.Id);
        Assert.EndsWith("#4", reply.Caption);
    }

    [Fact]
    public async Task ExactLinksUseTheSameReplyMediaAndSurviveRestartWithoutDownloadingAnything()
    {
        const string url = "https://news.example/Story?edition=1#top";
        var gif = Path.Combine(folder.FullName, "first.gif");
        File.WriteAllBytes(gif, []);
        var options = Options with
        {
            Reply = new() { Enabled = true, Animations = folder.FullName, ExactTemplate = "Вже було — {first_seen}" },
            Ollama = new() { Enabled = true }
        };
        var source = new Source { FailDownload = true, FailReply = true };
        source.Posts[-1].Add(new Message { id = 1, message = url });
        using (var store = new Store(Database))
        {
            var worker = new Worker(options, store, source);
            Assert.True(await worker.RunOnceAsync(source.Chats, default));
            source.Posts[-1].AddRange([
                new Message { id = 2, message = $"{url} {url}" },
                new Message { id = 3, message = url.Replace("Story", "story") },
                new Message { id = 4, message = url.Replace("edition=1", "edition=2") },
                new Message { id = 5, message = url.Replace("#top", "#bottom") }
            ]);
            source.Posts[-2].Add(new Message { id = 1, message = url });
            Assert.True(await worker.RunOnceAsync(source.Chats, default));
            Assert.Empty(source.Attempts);
            source.Posts[-1].Add(new Message
            {
                id = 6, message = "news",
                entities = [new MessageEntityTextUrl { offset = 0, length = 4, url = url }]
            });
            Assert.False(await worker.RunOnceAsync(source.Chats, default));
            var first = Assert.Single(source.Attempts);
            Assert.Equal((-1L, 6, "Вже було — #2", gif), (first.Chat, first.Id, first.Caption, first.Media));
            Assert.Equal(6, store.ReadCheckpoint(-1)?.LastId);
            Assert.Empty(store.PendingAnalysis(options));
        }
        source.FailReply = false;
        source.Posts[-1].Add(new Message { id = 7, message = url });
        using var reopened = new Store(Database);
        var resumed = new Worker(options, reopened, source);
        Assert.True(await resumed.RunOnceAsync(source.Chats, default));
        Assert.True(await resumed.RunOnceAsync(source.Chats, default));
        Assert.Equal(3, source.Attempts.Count);
        Assert.Equal(source.Attempts[0], source.Attempts[1]);
        var third = source.Attempts[2];
        Assert.Equal((7, "Вже було — #2", options.Reply.RepeatVideo), (third.Id, third.Caption, third.Media));
        Assert.Empty(reopened.PendingReplies(-1));
    }

    [Fact]
    public async Task IgnoresOldInviteMatchesAndRequiresAStandaloneArticleToRepeat()
    {
        const string invite = "https://t.me/+-Example_123";
        const string article = "https://news.example/article";
        var source = new Source();
        using var store = new Store(Database);
        var worker = WorkerWithReplies(store, source);
        await worker.RunOnceAsync(source.Chats, default);

        // Simulate an invite stored and queued by an earlier version.
        var post = new Post(-1, 1, null, DateTime.UtcNow);
        store.RecordMessage(post, [invite], allowReply: false);
        store.RecordMessage(post with { MessageId = 2 }, [invite], allowReply: true);
        Assert.Single(store.PendingReplies(-1));

        var photo = PhotoPost(4);
        photo.message = $"Join {article}";
        photo.entities = [new MessageEntityTextUrl { length = 4, url = invite }];
        source.Posts[-1].AddRange([new Message { id = 3, message = article }, photo,
            new Message { id = 5, message = invite }, new Message { id = 6, message = article }]);
        Assert.True(await worker.RunOnceAsync(source.Chats, default));
        var reply = Assert.Single(source.Attempts);
        Assert.Equal(6, reply.Id);
        Assert.EndsWith("#3", reply.Caption);
        Assert.Empty(store.PendingReplies(-1));
        Assert.Equal(6, store.ReadCheckpoint(-1)?.LastId);
    }

    [Fact]
    public async Task ImageAndCaptionLinksShareOneCheckpointAndOneReplyPerMessage()
    {
        const string news = "https://news.example/article";
        const string channel = "https://t.me/News/42";
        var source = new Source { FailDownload = true, FailReply = true };
        var options = Options with { Reply = new() { Enabled = true, Animations = folder.FullName } };
        File.WriteAllBytes(Path.Combine(folder.FullName, "a.gif"), []);
        using var store = new Store(Database);
        var worker = new Worker(options, store, source);
        await worker.RunOnceAsync(source.Chats, default);
        source.Posts[-1].Add(new Message { id = 1, message = news });
        var photo = PhotoPost(2);
        photo.message = news;
        source.Posts[-1].Add(photo);
        Assert.False(await worker.RunOnceAsync(source.Chats, default));
        Assert.Equal(1, store.ReadCheckpoint(-1)?.LastId);
        Assert.Empty(store.PendingReplies(-1));

        source.FailDownload = false;
        var duplicate = PhotoPost(3);
        duplicate.message = $"{news} {channel}";
        source.Posts[-1].AddRange([duplicate, new Message { id = 4, message = $"{channel} {news}" }]);
        Assert.False(await worker.RunOnceAsync(source.Chats, default));
        var pending = store.PendingReplies(-1);
        Assert.Equal([(3, 2, false), (4, 1, true)],
            pending.Select(p => (p.MessageId, p.FirstSeenId, p.IsLink)));
        Assert.All(pending, reply => Assert.False(reply.IsRepeat));
        source.FailReply = false;
        Assert.True(await worker.RunOnceAsync(source.Chats, default));
        Assert.Empty(store.PendingReplies(-1));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task SinglePhotoCannotTriggerAReplyForAnAlbumSharingPhotoCaptionAndLink(int count)
    {
        const string caption = "The local fire department released new aerial photographs of the snowy forest " +
            "near the northern border early this morning. https://example.org/story";
        var source = new Source();
        using var store = new Store(Database);
        var worker = WorkerWithReplies(store, source);
        await worker.RunOnceAsync(source.Chats, default);
        var single = PhotoPost(1);
        single.message = caption;
        source.Posts[-1].Add(single);
        void AddAlbum(int firstId, int sharedIndex)
        {
            for (int i = 0; i < count; i++)
            {
                var member = PhotoPost(firstId + i, firstId);
                if (i == sharedIndex) member.message = caption;
                else member.media = new MessageMediaPhoto { photo = new Photo { id = 456 } };
                source.Posts[-1].Add(member);
            }
        }
        AddAlbum(2, 0);
        source.Posts[-1].Add(new Message { id = 8, message = caption });
        Assert.True(await worker.RunOnceAsync(source.Chats, default));
        Assert.Empty(source.Attempts);
        Assert.Empty(store.PendingReplies(-1));
        Assert.Equal(8, store.ReadCheckpoint(-1)?.LastId);

        // A fully matching album in reverse order should link to the album, never the single.
        AddAlbum(9, count - 1);
        Assert.True(await worker.RunOnceAsync(source.Chats, default));
        var reply = Assert.Single(source.Attempts);
        Assert.Equal(9, reply.Id);
        Assert.EndsWith("#2", reply.Caption);
        Assert.EndsWith(".gif", reply.Media);
    }

    [Fact]
    public async Task FailedSecondDownloadDoesNotCommitOrReplyToTheFirstMember()
    {
        var source = new Source { FailDownloadAt = 4 };
        using var store = new Store(Database);
        var worker = WorkerWithReplies(store, source);
        await worker.RunOnceAsync(source.Chats, default);
        source.Posts[-1].AddRange([PhotoPost(1, 10), PhotoPost(2, 10), PhotoPost(3, 20), PhotoPost(4, 20)]);
        Assert.False(await worker.RunOnceAsync(source.Chats, default));
        Assert.Equal(2, store.ReadCheckpoint(-1)?.LastId);
        Assert.False(store.HasAlbumItem(-1, 20, 3));
        Assert.False(File.Exists(Path.Combine(folder.FullName, "-1", "3.jpg")));
        Assert.True(File.Exists(Path.Combine(folder.FullName, "-1", "1.jpg")));
        Assert.Empty(source.Attempts);
        source.FailDownloadAt = null;
        Assert.True(await worker.RunOnceAsync(source.Chats, default));
        Assert.Equal(4, store.ReadCheckpoint(-1)?.LastId);
        Assert.EndsWith("#1", Assert.Single(source.Attempts).Caption);
    }

    [Fact]
    public async Task APartialAlbumSurvivesRestartAndOnlyMatchesAfterItsSecondMemberArrives()
    {
        var source = new Source();
        using (var store = new Store(Database))
        {
            var worker = WorkerWithReplies(store, source);
            await worker.RunOnceAsync(source.Chats, default);
            source.Posts[-1].AddRange([PhotoPost(1), PhotoPost(2, 11), PhotoPost(3, 11), PhotoPost(4, 22)]);
            Assert.True(await worker.RunOnceAsync(source.Chats, default));
            Assert.Empty(source.Attempts);
            Assert.True(store.HasAlbumItem(-1, 22, 4));
        }
        using var reopened = new Store(Database);
        source.Posts[-1].Add(PhotoPost(5, 22));
        Assert.True(await WorkerWithReplies(reopened, source).RunOnceAsync(source.Chats, default));
        var reply = Assert.Single(source.Attempts);
        Assert.Equal(4, reply.Id);
        Assert.EndsWith("#2", reply.Caption);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(20)]
    public async Task LateMembersInvalidatePendingRepliesForEitherAlbum(long changedAlbum)
    {
        var source = new Source { FailReply = true };
        using var store = new Store(Database);
        var worker = WorkerWithReplies(store, source);
        await worker.RunOnceAsync(source.Chats, default);
        source.Posts[-1].AddRange([PhotoPost(1, 10), PhotoPost(2, 10), PhotoPost(3, 20), PhotoPost(4, 20),
            new Message { id = 5 }]);
        Assert.False(await worker.RunOnceAsync(source.Chats, default));
        Assert.Single(store.PendingReplies(-1));
        source.FailReply = false;
        source.FailDownloadAt = 6;
        source.Posts[-1].AddRange([PhotoPost(6, changedAlbum), new Message { id = 7 }]);
        Assert.False(await worker.RunOnceAsync(source.Chats, default));
        Assert.Single(source.Attempts);
        source.FailDownloadAt = null;
        Assert.True(await worker.RunOnceAsync(source.Chats, default));
        Assert.Empty(store.PendingReplies(-1));
        Assert.Single(source.Attempts);
    }

    [Fact]
    public void DiscussionUsesTheForwardedPostAndResolvesThePersistedSendId()
    {
        var group = new Channel { id = 200, flags = Channel.Flags.megagroup };
        var discussion = new Messages_DiscussionMessage
        {
            messages = [new Message { id = 101, peer_id = new PeerChannel { channel_id = 200 } },
                        new Message { id = 100, peer_id = new PeerChannel { channel_id = 200 } }],
            chats = new() { { 200, group } }
        };
        var target = TelegramClient.DiscussionTarget(discussion);
        Assert.Equal(group, target?.Chat);
        Assert.Equal(100, target?.MessageId);
        Assert.Null(TelegramClient.DiscussionTarget(new() { messages = [] }));
        var result = new Updates { updates = [new UpdateMessageID { id = 5, random_id = 123 }] };
        Assert.Equal(5, TelegramClient.SentMessageId(result, 123));
        Assert.Equal(0, TelegramClient.SentMessageId(result, 456));
    }

    [Fact]
    public async Task AllConfiguredChatsUseOllamaAndReuseCaptionsOnlyWithinTheSameChat()
    {
        var options = Options with { Ollama = new() { Enabled = true } };
        using var store = new Store(Database);
        var source = new Source();
        var worker = new Worker(options, store, source);
        await worker.RunOnceAsync(source.Chats, default);
        source.Posts[-1].AddRange([PhotoPost(1), PhotoPost(2)]);
        source.Posts[-2].Add(PhotoPost(1));
        await worker.RunOnceAsync(source.Chats, default);
        Assert.Empty(store.PendingAnalysis(Options));
        Assert.Equal([-1L, -2L], store.PendingAnalysis(options).Select(item => item.ChatId));
        var firstChat = options with { Telegram = options.Telegram with { Chats = [-1] } };
        var one = Assert.Single(store.PendingAnalysis(firstChat));
        Assert.Equal(-1, one.ChatId);
        store.CompleteAnalysis(one, new("A blue square", ""));
        source.Posts[-1].Add(PhotoPost(3));
        await worker.RunOnceAsync(source.Chats, default);
        Assert.Empty(store.PendingAnalysis(firstChat));
        Assert.Equal(-2, Assert.Single(store.PendingAnalysis(options)).ChatId);
        var different = new ImagePost(-1, 4, 77, null, DateTime.UtcNow, "-1/4.jpg");
        var sameVisual = ImageMatcher.Compute(one.Path) with { Sha256 = [2] };
        store.SavePhoto(different, sameVisual, analyze: true);
        Assert.Empty(store.PendingAnalysis(firstChat));
        File.Copy(one.Path, Path.Combine(folder.FullName, "-1", "4.jpg"));
        Assert.Single(store.PendingAnalysis(firstChat));
    }

    [Fact]
    public async Task RetentionKeepsPendingFilesAndMatchingHistory()
    {
        var source = new Source();
        using var store = new Store(Database);
        var worker = new Worker(Options, store, source);
        await worker.RunOnceAsync(source.Chats, default);
        source.Posts[-1].Add(PhotoPost(1));
        await worker.RunOnceAsync(source.Chats, default);
        var enabled = Options with { Ollama = new() { Enabled = true } };
        Assert.Empty(store.PendingAnalysis(enabled));
        source.Posts[-1].Add(PhotoPost(2));
        await new Worker(enabled, store, source).RunOnceAsync(source.Chats, default);
        var pending = Assert.Single(store.PendingAnalysis(enabled));
        var first = Path.Combine(folder.FullName, "-1", "1.jpg");
        store.RemoveExpired(Options.Storage, DateTime.UtcNow);
        Assert.True(File.Exists(first));
        store.RemoveExpired(Options.Storage, DateTime.UtcNow.AddDays(31));
        Assert.False(File.Exists(first));
        Assert.True(File.Exists(pending.Path));
        var third = new ImagePost(-1, 3, 42, null, DateTime.UtcNow, "-1/3.jpg");
        Assert.Equal(1, store.FindPost(third, new([new(ImageMatcher.Compute(pending.Path))], ""), Options)?.FirstSeenId);
        Assert.Throws<InvalidDataException>(() => Store.ImagePath(folder.FullName, -1, 1, "../unexpected.jpg"));
    }

    [Fact]
    public async Task MigratedFilesVerifyWithoutTelegramAndChangedBytesAreRejected()
    {
        var source = new Source();
        using (var store = new Store(Database))
        {
            var worker = new Worker(Options, store, source);
            await worker.RunOnceAsync(source.Chats, default);
            source.Posts[-1].Add(PhotoPost(1));
            Assert.True(await worker.RunOnceAsync(source.Chats, default));
        }
        string destination = Path.Combine(folder.FullName, "migrated");
        Directory.CreateDirectory(Path.Combine(destination, "-1"));
        var target = new StorageSettings { Database = Path.Combine(destination, "copy.db"), Images = destination };
        File.Copy(Database, target.Database);
        var copy = Path.Combine(destination, "-1", "1.jpg");
        File.Copy(Path.Combine(folder.FullName, "-1", "1.jpg"), copy);
        var before = File.ReadAllBytes(target.Database);
        Assert.Equal(1, Store.Verify(target));
        Assert.Equal(before, File.ReadAllBytes(target.Database));
        File.WriteAllText(copy, "broken");
        Assert.Throws<InvalidDataException>(() => Store.Verify(target));
    }

    private static Message PhotoPost(int id, long album = 0) => new()
    {
        id = id, grouped_id = album, date = DateTime.UtcNow,
        media = new MessageMediaPhoto { photo = new Photo { id = 123 } }
    };

    [Fact]
    public async Task FailedTransferDoesNotSkipTheMessageOrBlockOtherChats()
    {
        var source = new Source();
        using var store = new Store(Database);
        var worker = new Worker(Options, store, source);
        await worker.RunOnceAsync(source.Chats, default);
        source.Posts[-1].AddRange([new Message { id = 1 }, PhotoPost(3), new Message { id = 4 }]);
        source.Posts[-2].Add(new Message { id = 5 });
        source.FailDownload = true;
        Assert.False(await worker.RunOnceAsync(source.Chats, default));
        Assert.Equal(1, store.ReadCheckpoint(-1)?.LastId);
        Assert.Equal(5, store.ReadCheckpoint(-2)?.LastId);
        Assert.Empty(folder.GetFiles("*.part", SearchOption.AllDirectories));

        source.FailDownload = false;
        Assert.True(await worker.RunOnceAsync(source.Chats, default));
        Assert.Equal(4, store.ReadCheckpoint(-1)?.LastId);
        Assert.True(File.Exists(Path.Combine(folder.FullName, "-1", "3.jpg")));
    }

    [Fact]
    public void DownloadsOnlyUnprotectedPersistentStillImages()
    {
        var photo = PhotoPost(1);
        Assert.True(TelegramClient.IsImage(photo));
        photo.flags = Message.Flags.out_;
        Assert.True(TelegramClient.IsImage(photo));
        photo.flags |= Message.Flags.noforwards;
        Assert.False(TelegramClient.IsImage(photo));
        photo.flags = 0;
        ((MessageMediaPhoto)photo.media).ttl_seconds = 30;
        Assert.False(TelegramClient.IsImage(photo));
        var doc = new Document { mime_type = "image/webp" };
        var file = new Message { media = new MessageMediaDocument { document = doc } };
        Assert.True(TelegramClient.IsImage(file));
        doc.attributes = [new DocumentAttributeSticker()];
        Assert.False(TelegramClient.IsImage(file));
        doc.attributes = [new DocumentAttributeAnimated()];
        Assert.False(TelegramClient.IsImage(file));
    }
}


internal static class TestMedia
{
    internal static void SavePhoto(this Store store, ImagePost post, Fingerprint hash,
        bool allowReply = false, bool analyze = false, MatchingSettings? matching = null)
    {
        store.RecordPost([new PostPart(post, "", [], new MediaFile(post, hash, analyze))], post.MessageId,
            new Settings { Matching = matching ?? new() }, allowReply);
    }
}
