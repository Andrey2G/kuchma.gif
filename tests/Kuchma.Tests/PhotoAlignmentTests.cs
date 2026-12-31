using SkiaSharp;

namespace Kuchma.Tests;

public sealed class PhotoAlignmentTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("kuchma-alignment-");
    private Settings Options => new()
    {
        Storage = new() { Images = folder.FullName, Database = Path.Combine(folder.FullName, "posts.db") },
        Matching = new() { SimilarityThreshold = 99 }
    };

    public void Dispose() => folder.Delete(true);

    [Fact]
    public void BothForwardsPointToTheFirstResizedPhotoEvenAfterRecheckingTheQueue()
    {
        var original = Photo(1, cropped: true);
        var forward = Photo(2);
        var copy = Photo(3);
        Assert.Equal(forward.Hash.Sha256, copy.Hash.Sha256);
        Assert.NotEqual(original.Hash.Sha256, forward.Hash.Sha256);
        Assert.InRange(ImageMatcher.Distance(original.Hash.Pdq, forward.Hash.Pdq), 3, 25);
        var settings = Options;
        using (var store = new Store(settings.Storage.Database))
        {
            store.BeginChat(-1, "Test", 0, false);
            foreach (var file in new[] { original, forward, copy })
                store.RecordPost([new(file.Image, "", [], file)], file.Image.MessageId, settings, true);
            Assert.Equal([2, 3], store.PendingReplies(-1).Select(r => r.MessageId));
        }

        using var reopened = new Store(settings.Storage.Database);
        reopened.RecheckPendingPosts(-1, settings);
        var replies = reopened.PendingReplies(-1);
        Assert.Equal([2, 3], replies.Select(r => r.MessageId));
        Assert.Equal([false, true], replies.Select(r => r.IsRepeat));
        Assert.All(replies, reply =>
        {
            Assert.Equal(1, reply.FirstSeenId);
            Assert.InRange(reply.Score, 99, 99.999);
        });
        var match = reopened.FindPost(forward.Image, Context(forward), settings);
        Assert.Contains("image 2->1 aligned pixels", match!.Reason);
        Assert.Contains("PDQ", match.Reason);
        Assert.Null(reopened.FindPost(forward.Image, Context(forward),
            settings with { Matching = new() { SimilarityThreshold = 100 } }));
    }

    [Fact]
    public void LocalEditMissingFileAndReplacedContentsCannotSupplyEvidence()
    {
        var original = Photo(1, cropped: true);
        var forward = Photo(2);
        var edited = Photo(3, edited: true);
        Assert.Equal(Align(original, forward), Align(forward, original));
        Assert.InRange(Align(original, forward)!.Value, 99, 100);
        Assert.Null(Align(original, edited));

        using var store = new Store(Options.Storage.Database);
        store.BeginChat(-1, "Test", 0, false);
        store.RecordPost([new(original.Image, "", [], original)], 1, Options, false);
        Assert.Null(store.FindPost(edited.Image, Context(edited), Options));
        File.Copy(PathOf(forward), PathOf(original), overwrite: true);
        Assert.Null(store.FindPost(forward.Image, Context(forward), Options));
        File.Delete(PathOf(original));
        Assert.Null(store.FindPost(forward.Image, Context(forward), Options));
    }

    private static PostContext Context(MediaFile file) =>
        new([new(file.Hash, null, file.Image.MessageId, file.Image.RelativePath)], "");

    private string PathOf(MediaFile file) => Path.Combine(folder.FullName, file.Image.RelativePath);

    private double? Align(MediaFile a, MediaFile b) =>
        PhotoAlignment.Similarity(PathOf(a), a.Hash.Sha256, PathOf(b), b.Hash.Sha256);

    // Make two JPEG renditions of the same artwork without storing private Telegram files.
    private MediaFile Photo(int id, bool cropped = false, bool edited = false)
    {
        using var bitmap = new SKBitmap(1024, 1024);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        using var brush = new SKPaint { IsAntialias = true };
        var random = new Random(17);
        for (int i = 0; i < 120; i++)
        {
            brush.Color = new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
            canvas.DrawCircle(random.Next(1024), random.Next(1024), random.Next(8, 50), brush);
        }
        brush.Color = SKColors.Black;
        canvas.DrawRect(0, 880, 1024, 144, brush);
        if (edited)
        {
            brush.Color = SKColors.White;
            canvas.DrawRect(410, 900, 22, 40, brush);
        }
        using var subset = new SKBitmap();
        Assert.True(bitmap.ExtractSubset(subset, cropped ? new SKRectI(8, 2, 1024, 1022) : bitmap.Info.Rect));
        using var resized = subset.Resize(cropped ? new SKSizeI(700, 703) : bitmap.Info.Size,
            new SKSamplingOptions(SKFilterMode.Linear));
        using var encoded = resized.Encode(SKEncodedImageFormat.Jpeg, cropped ? 81 : 90);
        var image = new ImagePost(-1, id, id, null, DateTime.UtcNow, $"-1/{id}.jpg");
        Directory.CreateDirectory(Path.Combine(folder.FullName, "-1"));
        string path = Path.Combine(folder.FullName, image.RelativePath);
        File.WriteAllBytes(path, encoded.AsSpan());
        return new(image, ImageMatcher.Compute(path), false);
    }
}
