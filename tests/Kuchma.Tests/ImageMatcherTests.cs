using System.Security.Cryptography;
using SkiaSharp;
using Xunit;

namespace Kuchma.Tests;

public class ImageMatcherTests
{
    [Theory]
    [InlineData(0, 100.0)]
    [InlineData(12, 95.3125)]
    [InlineData(16, 93.75)]
    [InlineData(256, 0.0)]
    public void CountsDifferingBitsWithoutRounding(int changedBits, double expected)
    {
        var first = new byte[32];
        var second = new byte[32];
        for (var bit = 0; bit < changedBits; bit++)
            second[bit % 32] |= (byte)(1 << (bit / 32));

        int distance = ImageMatcher.Distance(first, second);

        Assert.Equal(changedBits, distance);
        Assert.Equal(expected, ImageMatcher.Similarity(distance));
    }

    [Fact]
    public void ReencodedAndResizedPictureHasDifferentBytesButMatchesVisually()
    {
        var original = FingerprintPicture(800, SKEncodedImageFormat.Png);
        var smaller = FingerprintPicture(400, SKEncodedImageFormat.Jpeg);

        Assert.NotEqual(original.Sha256, smaller.Sha256);
        Assert.InRange(original.Quality, 50, 100);
        Assert.InRange(smaller.Quality, 50, 100);
        Assert.InRange(ImageMatcher.Distance(original.Pdq, smaller.Pdq), 0, 12);
    }

    [Fact]
    public void BlankImagesHaveLowQualityButStillHaveExactFingerprints()
    {
        var first = FingerprintPicture(128, SKEncodedImageFormat.Png, blank: true);
        var second = FingerprintPicture(128, SKEncodedImageFormat.Png, blank: true);
        Assert.InRange(first.Quality, 0, 49);
        Assert.Equal(first.Sha256, second.Sha256);
        Assert.Equal(first.Pdq, second.Pdq);
    }

    [Fact]
    public void InvalidContentsAreRejected()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "damaged");
            Assert.Throws<InvalidDataException>(() => ImageMatcher.Compute(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static Fingerprint FingerprintPicture(int size, SKEncodedImageFormat format, bool blank = false)
    {
        using var bitmap = new SKBitmap(size, size);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        if (!blank)
        {
            canvas.Scale(size / 100f);
            using var paint = new SKPaint { Color = SKColors.DarkBlue, IsAntialias = true };
            canvas.DrawCircle(33, 30, 23, paint);
            canvas.DrawRect(47, 40, 45, 28, paint);
            canvas.DrawRect(14, 72, 19, 20, paint);
        }

        using var data = bitmap.Encode(format, 80);
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, data.AsSpan());
            var result = ImageMatcher.Compute(path);
            Assert.Equal(SHA256.HashData(data.AsSpan()), result.Sha256);
            Assert.Equal(32, result.Pdq.Length);
            return result;
        }
        finally
        {
            File.Delete(path);
        }
    }
}
