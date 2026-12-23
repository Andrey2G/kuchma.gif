using TL;

namespace Kuchma.Tests;

public class ReplyMediaTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("kuchma-gifs-");
    private static string Video => Path.Combine(AppContext.BaseDirectory, "assets", "repeat", "kuchma.mp4");
    private static string Shame => Path.Combine(AppContext.BaseDirectory, "assets", "repeat", "shame.mp4");
    private ReplySettings Settings => new()
    {
        Enabled = true, Animations = folder.FullName, RepeatVideo = Video, ShameVideo = Shame
    };
    private static readonly PendingReply FirstRepost = new(-1, 2, 101, 100, 1, false);

    public void Dispose() => folder.Delete(true);

    [Fact]
    public void SavedRandomIdPicksFromAllGifsAndExcludesOtherAssets()
    {
        string a = Path.Combine(folder.FullName, "a.GIF");
        string b = Path.Combine(folder.FullName, "b.gif");
        File.WriteAllBytes(b, []);
        File.WriteAllBytes(a, []);
        File.Copy(Video, Path.Combine(folder.FullName, "kuchma.mp4"));
        File.WriteAllText(Path.Combine(folder.FullName, "readme.txt"), "ignored");
        var settings = Settings with { Animation = a };
        settings.Validate();
        var picks = Enumerable.Range(1, 10)
            .Select(id => settings.MediaFor(FirstRepost with { RandomId = id })).ToHashSet();
        Assert.True(picks.SetEquals([a, b]));
        Assert.Equal(settings.MediaFor(FirstRepost), Settings.MediaFor(FirstRepost));
        Assert.Equal(Video, settings.MediaFor(FirstRepost with { IsRepeat = true }));
        Assert.Equal(a, (settings with { Animations = null }).MediaFor(FirstRepost));
    }

    [Fact]
    public void EnabledRepliesRequireGifsAndTheConfiguredVideo()
    {
        Assert.Throws<InvalidDataException>(Settings.Validate);
        File.WriteAllBytes(Path.Combine(folder.FullName, "a.gif"), []);
        Assert.Throws<InvalidDataException>((Settings with { RepeatVideo = "missing.mp4" }).Validate);
        Assert.Throws<InvalidDataException>((Settings with { Template = "{first_seen}" }).Validate);
        Assert.Throws<InvalidDataException>((Settings with { ExactTemplate = " " }).Validate);
        (Settings with { ExactTemplate = "{similarity}% {first_seen}" }).Validate();
        (Settings with { ExactTemplate = "{first_seen}" }).Validate();
    }

    [Fact]
    public void CooldownRequiresItsOwnVideoAndCaptionAndRepeatVideoStillRequiresAudio()
    {
        File.WriteAllBytes(Path.Combine(folder.FullName, "a.gif"), []);
        Assert.Equal(60, Settings.CooldownMinutes);
        Assert.Throws<InvalidDataException>((Settings with { RepeatVideo = Shame }).Validate);
        Assert.Throws<InvalidDataException>((Settings with { ShameVideo = "missing.mp4" }).Validate);
        Assert.Throws<InvalidDataException>((Settings with { ShameTemplate = " " }).Validate);
        Assert.Throws<InvalidDataException>((Settings with { CooldownMinutes = -1 }).Validate);
        (Settings with { CooldownMinutes = 0, ShameVideo = "missing.mp4" }).Validate();
    }

    [Fact]
    public void RejectsInvalidMp4()
    {
        var path = Path.Combine(folder.FullName, "invalid.mp4");
        File.WriteAllBytes(path, []);
        Assert.Throws<InvalidDataException>(() => TelegramClient.VideoAttribute(path));
    }

    [Fact]
    public void VoicedMp4CarriesVideoMetadataWithoutAnimationOrSilentFlags()
    {
        var media = TelegramClient.ReplyMedia(new InputFile(), Video);
        Assert.Equal("video/mp4", media.mime_type);
        var video = Assert.Single(media.attributes.OfType<DocumentAttributeVideo>());
        Assert.Equal((854, 480), (video.w, video.h));
        Assert.Equal(5.968, video.duration, 3);
        Assert.False(video.flags.HasFlag(DocumentAttributeVideo.Flags.nosound));
        Assert.False(media.flags.HasFlag(InputMediaUploadedDocument.Flags.nosound_video));
        Assert.Empty(media.attributes.OfType<DocumentAttributeAnimated>());
        Assert.Equal("kuchma.mp4", Assert.Single(media.attributes.OfType<DocumentAttributeFilename>()).file_name);
    }

    [Fact]
    public void SilentShameMp4IsSentAsAVideoWithoutAudio()
    {
        var media = TelegramClient.ReplyMedia(new InputFile(), Shame);
        Assert.Equal("video/mp4", media.mime_type);
        var video = Assert.Single(media.attributes.OfType<DocumentAttributeVideo>());
        Assert.Equal((320, 180), (video.w, video.h));
        Assert.Equal(1.267, video.duration, 3);
        Assert.True(video.flags.HasFlag(DocumentAttributeVideo.Flags.nosound));
        Assert.True(media.flags.HasFlag(InputMediaUploadedDocument.Flags.nosound_video));
        Assert.Empty(media.attributes.OfType<DocumentAttributeAnimated>());
        Assert.Equal("shame.mp4", Assert.Single(media.attributes.OfType<DocumentAttributeFilename>()).file_name);
    }

    [Fact]
    public void GifRemainsAnAnimation()
    {
        var media = TelegramClient.ReplyMedia(new InputFile(), "assets/first.GIF");
        Assert.Equal("image/gif", media.mime_type);
        Assert.Single(media.attributes.OfType<DocumentAttributeAnimated>());
        Assert.Empty(media.attributes.OfType<DocumentAttributeVideo>());
    }
}
