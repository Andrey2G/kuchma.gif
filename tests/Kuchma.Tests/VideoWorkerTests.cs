using System.Diagnostics;
using TL;

namespace Kuchma.Tests;

public sealed class VideoWorkerTests : IDisposable
{
    private const string Url = "https://example.org/video";
    private static string Clip(string name) => Path.Combine(AppContext.BaseDirectory, "assets", "repeat", name);
    private static VideoSettings VideoOptions => new()
    {
        Enabled = true,
        FfmpegPath = Environment.GetEnvironmentVariable("FFMPEG_PATH") ?? "ffmpeg",
        FfprobePath = Environment.GetEnvironmentVariable("FFPROBE_PATH") ?? "ffprobe"
    };

    private sealed class FfmpegFactAttribute : FactAttribute
    {
        public FfmpegFactAttribute()
        {
            try { VideoOptions.Validate(); }
            catch (InvalidDataException error) { Skip = error.Message; }
        }
    }

    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("kuchma video-");
    private readonly Source source = new();
    private readonly Settings settings;

    public VideoWorkerTests()
    {
        File.WriteAllBytes(Path.Combine(folder.FullName, "first.gif"), []);
        settings = new()
        {
            Telegram = new() { Chats = [-1, -2] },
            Storage = new() { Database = Path.Combine(folder.FullName, "worker.db"), Images = folder.FullName },
            Video = VideoOptions,
            Reply = new()
            {
                Enabled = true, Animations = folder.FullName,
                RepeatVideo = Clip("kuchma.mp4"), ShameVideo = Clip("shame.mp4")
            }
        };
        using var store = new Store(settings.Storage.Database);
        foreach (var (chat, title) in source.Chats)
            store.BeginChat(chat, title, 0, false);
    }

    public void Dispose() => folder.Delete(true);

    private sealed class Source : ITelegram
    {
        public long UserId => 100;
        public bool FailDownload { get; set; }
        public string FilePath { get; set; } = Clip("kuchma.mp4");
        public Dictionary<long, string> Chats { get; } = new() { [-1] = "A", [-2] = "B" };
        public Dictionary<long, List<Message>> Posts { get; } = new() { [-1] = [], [-2] = [] };
        public List<int> Downloads { get; } = [];
        public List<(PendingReply Post, string Media, string Template)> Replies { get; } = [];

        public Task<IReadOnlyList<MessageBase>> GetHistoryAsync(long chatId, int offsetId, int minId, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<MessageBase>>(Posts[chatId].Where(m => m.id > minId && (offsetId == 0 || m.id < offsetId))
                .OrderByDescending(m => m.id).Take(limit).ToArray());

        public async Task DownloadAsync(Message message, Stream output, CancellationToken ct)
        {
            Downloads.Add(message.id);
            if (FailDownload) throw new InvalidDataException("Download interrupted.");
            await using var file = File.OpenRead(FilePath);
            await file.CopyToAsync(output, ct);
        }

        public Task<int?> ReplyAsync(PendingReply post, string mediaPath, string template, CancellationToken ct)
        {
            Replies.Add((post, mediaPath, template));
            return Task.FromResult<int?>(post.MessageId + 1000);
        }
    }

    private Message Video(int id, long album = 0, long sender = 10, string caption = "") => new()
    {
        id = id, grouped_id = album, from_id = new PeerUser { user_id = sender },
        message = caption, date = DateTime.UnixEpoch.AddSeconds(id),
        media = new MessageMediaDocument
        {
            document = new Document
            {
                id = id, size = new FileInfo(source.FilePath).Length, mime_type = "video/mp4",
                attributes = [TelegramClient.VideoAttribute(source.FilePath)]
            }
        }
    };

    private static Document DocumentOf(Message post) => (Document)((MessageMediaDocument)post.media).document;

    private async Task Poll(Settings? options = null)
    {
        using var store = new Store(settings.Storage.Database);
        Assert.True(await new Worker(options ?? settings, store, source).RunOnceAsync(source.Chats, default));
    }

    [FfmpegFact]
    public async Task OnlyTheSameVideoWithTheSameCaptionMatches()
    {
        const string report = "The community center will host the first public exhibition of the new railway " +
            "models on Sunday morning in the main hall.";
        source.Posts[-1].AddRange([new Message { id = 1, message = report }, Video(2, caption: report),
            Video(3, caption: "A different event"), Video(4, caption: report)]);
        await Poll();
        var reply = Assert.Single(source.Replies).Post;
        Assert.Equal(("video", 4, 2), (reply.Kind, reply.MessageId, reply.FirstSeenId));
        Assert.False(reply.IsRepeat);
    }

    [FfmpegFact]
    public async Task WholeVideoAlbumsMatchOnceAndStandaloneCooldownSurvivesRestart()
    {
        var original = Video(1, sender: source.UserId, caption: Url);
        original.flags = Message.Flags.out_;
        source.Posts[-1].AddRange([original, Video(2, 42, caption: Url), Video(3, 42, caption: Url),
            Video(4, caption: Url)]);
        source.Posts[-2].Add(Video(10, caption: Url));
        await Poll();

        var first = Assert.Single(source.Replies);
        Assert.True(first.Post.IsVideo);
        Assert.Equal("video:1", first.Post.ContentKey);
        Assert.Equal(-1, first.Post.ChatId);
        Assert.Equal(4, first.Post.MessageId);
        Assert.False(first.Post.IsRepeat);
        Assert.Equal(100, first.Post.Score);
        Assert.EndsWith(".gif", first.Media);
        Assert.Equal(settings.Reply.ExactTemplate, first.Template);

        source.Posts[-1].AddRange([Video(5, caption: Url), Video(6, caption: Url), Video(7, sender: 20, caption: Url),
            new Message { id = 8, message = Url }, Video(9, 43, caption: Url), Video(10, 43, caption: Url),
            new Message { id = 11, message = Url }]);
        await Poll();
        Assert.Equal([4, 5, 7, 9, 11], source.Replies.Select(r => r.Post.MessageId));
        Assert.Equal(settings.Reply.ShameVideo, source.Replies[1].Media);
        Assert.Equal(settings.Reply.ShameTemplate, source.Replies[1].Template);
        Assert.Equal(settings.Reply.RepeatVideo, source.Replies[2].Media);
        Assert.Equal(2, source.Replies[3].Post.FirstSeenId);
        Assert.False(source.Replies[3].Post.IsRepeat);
        Assert.EndsWith(".gif", source.Replies[3].Media);
        Assert.True(source.Replies[4].Post.IsLink);
        Assert.Equal(8, source.Replies[4].Post.FirstSeenId);
        Assert.Empty(folder.GetFiles("*.mp4", SearchOption.AllDirectories));
        Assert.Empty(folder.GetFiles("*.part", SearchOption.AllDirectories));
    }

    [FfmpegFact]
    public async Task ReencodedVideoKeepsTheFirstQualifyingScoreAndCooldownKeyOnExactRepost()
    {
        source.Posts[-1].Add(Video(1));
        await Poll();
        var resized = Path.Combine(folder.FullName, "resized.mp4");
        using var ffmpeg = Process.Start(new ProcessStartInfo(settings.Video.FfmpegPath)
        {
            UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "-nostdin", "-v", "error", "-i", source.FilePath, "-an", "-vf", "scale=480:-2",
                "-c:v", "mpeg4", "-q:v", "4", resized }
        })!;
        await ffmpeg.WaitForExitAsync();
        Assert.Equal(0, ffmpeg.ExitCode);

        source.FilePath = resized;
        source.Posts[-1].AddRange([Video(2), Video(3)]);
        await Poll();
        Assert.Equal(2, source.Replies.Count);
        var partial = source.Replies[0];
        Assert.InRange(partial.Post.Score, settings.Video.SimilarityThreshold, 99.9999);
        Assert.Equal(settings.Reply.Template, partial.Template);
        var exact = source.Replies[1];
        Assert.Equal(partial.Post.Score, exact.Post.Score);
        Assert.Equal(1, exact.Post.FirstSeenId);
        Assert.True(exact.Post.IsRepeat);
        Assert.Equal(settings.Reply.ShameTemplate, exact.Template);
    }

    [FfmpegFact]
    public async Task DryRunQueuesOnePreviewForOllamaAndKeepsMatchesAfterFilesExpire()
    {
        source.FilePath = Clip("shame.mp4");
        var enabled = settings with { Ollama = new() { Enabled = true }, Video = settings.Video with { KeepOriginal = true } };
        source.Posts[-1].AddRange([Video(1), Video(2)]);
        await Poll(enabled with { Reply = enabled.Reply with { Enabled = false } });
        Assert.Empty(source.Replies);

        using (var store = new Store(settings.Storage.Database))
        {
            Assert.Empty(store.PendingAnalysis(enabled with { Video = enabled.Video with { AnalyzeWithOllama = false } }));
            var item = Assert.Single(store.PendingAnalysis(enabled));
            Assert.True(item.IsVideo);
            Assert.Equal(Path.Combine(folder.FullName, "-1", "1.jpg"), Path.GetFullPath(item.Path));
            using var preview = SkiaSharp.SKBitmap.Decode(item.Path);
            Assert.NotNull(preview);
            string original = Path.ChangeExtension(item.Path, ".mp4");
            Assert.True(File.Exists(original));
            Assert.Equal(2, Store.Verify(settings.Storage));
            var photo = new ImagePost(-1, 3, 3, null, DateTime.UtcNow, "-1/3.jpg");
            Assert.Null(store.FindPost(photo, new PostContext([new PostMedia(ImageMatcher.Compute(item.Path))], ""), settings));

            store.FailAnalysis(item, "test", 0);
            Assert.Empty(store.PendingAnalysis(enabled));
            Assert.Equal((2, 0), store.RetryFailed(enabled));
            var retry = Assert.Single(store.PendingAnalysis(enabled));
            var later = DateTime.UtcNow.AddDays(settings.Storage.RetentionDays + 1);
            store.RemoveExpired(settings.Storage, later);
            Assert.True(File.Exists(retry.Path));
            store.CompleteAnalysis(retry, new("A video", ""));
            store.RemoveExpired(settings.Storage, later);
            Assert.False(File.Exists(item.Path));
            Assert.False(File.Exists(original));
        }

        source.Posts[-1].Add(Video(3));
        await Poll(enabled);
        var reply = Assert.Single(source.Replies);
        Assert.True(reply.Post.IsRepeat);
        Assert.Equal(1, reply.Post.FirstSeenId);
        using var reopened = new Store(settings.Storage.Database);
        Assert.Empty(reopened.PendingAnalysis(enabled));
    }

    [FfmpegFact]
    public async Task CorruptPreviewIsRebuiltAndInvalidClipDoesNotBlockLaterPosts()
    {
        source.Posts[-1].Add(Video(1));
        await Poll();
        var first = Path.Combine(folder.FullName, "-1", "1.jpg");
        File.WriteAllBytes(first, [1, 2, 3]);
        var clip = source.FilePath;
        source.Posts[-1].Add(Video(2));
        source.FilePath = first;
        await Poll();
        source.FilePath = clip;
        source.Posts[-1].Add(Video(3));
        await Poll();

        var reply = Assert.Single(source.Replies);
        Assert.Equal(3, reply.Post.MessageId);
        Assert.Equal(1, reply.Post.FirstSeenId);
        using var sheet = SkiaSharp.SKBitmap.Decode(Path.Combine(folder.FullName, "-1", "3.jpg"));
        Assert.NotNull(sheet);
        Assert.Empty(folder.GetFiles("*.part", SearchOption.AllDirectories));
    }

    [FfmpegFact]
    public async Task ProbeRejectsLongerVideoThanAdvertisedWithoutMatchingItsCaption()
    {
        var video = Video(1, caption: Url);
        ((DocumentAttributeVideo)DocumentOf(video).attributes[0]).duration = 1;
        source.Posts[-1].AddRange([video, new Message { id = 2, message = Url }]);
        await Poll(settings with { Video = settings.Video with { MaxDurationSeconds = 2 } });
        Assert.Equal([1], source.Downloads);
        Assert.Empty(source.Replies);
        Assert.DoesNotContain(folder.GetFiles("*", SearchOption.AllDirectories), f => f.DirectoryName != folder.FullName);
        Assert.Equal(0, Store.Verify(settings.Storage));
    }

    [Fact]
    public async Task FailedDownloadLeavesCheckpointForRetry()
    {
        source.FailDownload = true;
        source.Posts[-1].Add(Video(1, caption: Url));
        using var store = new Store(settings.Storage.Database);
        Assert.False(await new Worker(settings, store, source).RunOnceAsync(source.Chats, default));
        Assert.Equal(0, store.ReadCheckpoint(-1)?.LastId);
        Assert.Empty(folder.GetFiles("*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task RejectsUnsupportedVideosBeforeDownloadingWithoutMatchingTheirCaptions()
    {
        var large = Video(1, caption: Url);
        DocumentOf(large).size = 101 * 1024 * 1024;
        var longClip = Video(2, caption: Url);
        ((DocumentAttributeVideo)DocumentOf(longClip).attributes[0]).duration = 301;
        var restricted = Video(3, caption: Url);
        restricted.flags = Message.Flags.noforwards;
        var temporary = Video(4, caption: Url);
        ((MessageMediaDocument)temporary.media).ttl_seconds = 5;
        var gif = Video(5, caption: Url);
        DocumentOf(gif).attributes = [new DocumentAttributeAnimated()];
        var round = Video(6, caption: Url);
        ((DocumentAttributeVideo)DocumentOf(round).attributes[0]).flags |= DocumentAttributeVideo.Flags.round_message;
        var ownReply = Video(7, sender: source.UserId, caption: Url);
        ownReply.flags = Message.Flags.out_;
        ownReply.reply_to = new MessageReplyHeader { reply_to_msg_id = 2 };
        source.Posts[-1].AddRange([large, longClip, restricted, temporary, gif, round, ownReply]);
        await Poll();
        source.Posts[-1].AddRange([Video(8, caption: Url), new Message { id = 9, message = Url }]);
        await Poll(settings with { Video = settings.Video with { Enabled = false } });
        Assert.Empty(source.Downloads);
        Assert.Empty(source.Replies);
        using var store = new Store(settings.Storage.Database);
        Assert.Equal(9, store.ReadCheckpoint(-1)?.LastId);
    }
}
