namespace Kuchma.Tests;

public sealed class VideoMatcherTests
{
    private static VideoFrame Frame(byte fill, int quality = 100) =>
        new(Enumerable.Repeat(fill, 32).ToArray(), quality);

    [Fact]
    public void ComparesInOrderAndRequiresEnoughClearFrames()
    {
        var a = Frame(0x55);
        var b = Frame(0xaa);
        var blank = Frame(0, 49);
        VideoFrame[] video = [a, b, a, b];
        Assert.Equal(0, VideoMatcher.Distance(video, [a, a, b, b, a, a, b, b], 50));
        Assert.Equal(256, VideoMatcher.Distance(video, [b, a, b, a], 50));
        Assert.Equal(0, VideoMatcher.Distance(video, [a, blank, a, b], 50));
        Assert.Null(VideoMatcher.Distance(video, [a, blank, blank, b], 50));
        Assert.Null(VideoMatcher.Distance([a, b, a, b, a, b, a], [a, b, a, blank, blank, blank, blank], 50));
    }

    [Fact]
    public void ChecksDurationAndThresholdForVisualMatchesOnly()
    {
        using var db = new Store(":memory:");
        db.BeginChat(-1, "test", 0, false);
        var post = new ImagePost(-1, 1, 1, null, DateTime.UtcNow, "-1/1.jpg");
        var a = Frame(0x55);
        var b = Frame(0xaa);
        var similar = Frame(0x55);
        similar.Pdq[0] = 0xaa;
        var clip = new VideoFingerprint(100, [a, b, a]);
        var settings = new Settings { Video = new() { Enabled = true } };
        var file = new MediaFile(post, new([1], a.Pdq, 100), false, new(clip, [2], null));
        db.RecordPost([new PostPart(post, "", [], file)], post.MessageId, settings, false);
        var next = post with { MessageId = 2 };
        PostMatch? Find(byte hash, VideoFingerprint video, double threshold) =>
            db.FindPost(next, new PostContext([new PostMedia(new([hash], a.Pdq, 100), video)], ""),
                settings with { Video = settings.Video with { SimilarityThreshold = threshold } });

        var copy = new VideoFingerprint(95, [similar, b, similar]);
        Assert.NotNull(Find(3, copy, 90));
        Assert.Null(Find(3, copy, 99));
        Assert.Null(Find(3, clip with { DurationSeconds = 94 }, 90));
        Assert.Null(Find(3, clip with { Frames = [b, a, b] }, 90));
        var dark = Frame(0, 0);
        Assert.Equal(100, Find(1, new(100, [dark, dark, dark]), 100)?.Score);
    }

    [Fact]
    public void VideoToolsAreOnlyRequiredWhenEnabled()
    {
        var settings = new Settings { Telegram = new() { Chats = [-1] }, Video = new() { FfmpegPath = "" } };
        settings.Validate();
        var enabled = settings.Video with { Enabled = true };
        Assert.Contains("Video.FfmpegPath", Assert.Throws<InvalidDataException>(enabled.Validate).Message);
        Assert.Contains("Video.FfprobePath", Assert.Throws<InvalidDataException>(
            (enabled with { FfmpegPath = Environment.ProcessPath!, FfprobePath = "" }).Validate).Message);
        Assert.Contains("SampleFrames", Assert.Throws<InvalidDataException>(
            (enabled with { SampleFrames = 2 }).Validate).Message);
    }
}
