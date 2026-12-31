using System.Numerics;
using SkiaSharp;

namespace Kuchma;

// Small border changes during resizing can flip many PDQ bits. Estimate the framing
// from row and column brightness, then verify the actual colours across the overlap.
internal static class PhotoAlignment
{
    private const int Grid = 64;
    private const int MaxTrim = 10; // thousandths of each edge

    public static double Threshold(MatchingSettings matching) => Math.Max(99, matching.SimilarityThreshold);

    public static double? Similarity(string pathA, byte[] hashA, string pathB, byte[] hashB)
    {
        // Resolve ties on symmetric patterns in the same order for both directions.
        if (hashA.AsSpan().SequenceCompareTo(hashB) > 0)
            (pathA, hashA, pathB, hashB) = (pathB, hashB, pathA, hashA);
        using var a = ImageMatcher.Decode(pathA, out var actualA);
        if (!actualA.AsSpan().SequenceEqual(hashA)) return null;
        using var b = ImageMatcher.Decode(pathB, out var actualB);
        if (!actualB.AsSpan().SequenceEqual(hashB)) return null;
        double aspectA = (double)a.Width / a.Height, aspectB = (double)b.Width / b.Height;
        if (Math.Min(aspectA, aspectB) < 0.98 * Math.Max(aspectA, aspectB)) return null;
        if (Profiles(a) is not { } first || Profiles(b) is not { } second) return null;

        var (ax, bx) = Align(first.Columns, second.Columns);
        var (ay, by) = Align(first.Rows, second.Rows);
        var pixelsA = a.GetPixelSpan();
        var pixelsB = b.GetPixelSpan();
        int strideA = a.RowBytes, strideB = b.RowBytes;
        double error = 0;
        for (int y = 0; y < Grid; y++)
        for (int x = 0; x < Grid; x++)
        {
            var delta = Vector3.Abs(Mean(pixelsA, strideA, ax, ay, x, y) - Mean(pixelsB, strideB, bx, by, x, y));
            // A local edit (e.g. a word on a meme) can vanish in the global average.
            if (Math.Max(delta.X, Math.Max(delta.Y, delta.Z)) > 32) return null;
            error += delta.X + delta.Y + delta.Z;
        }
        return 100 * (1 - error / (Grid * Grid * 3 * 255));
    }

    private static (double[] Columns, double[] Rows)? Profiles(SKBitmap image)
    {
        if (image.Width < 256 || image.Height < 256) return null;
        var columns = new double[image.Width + 1];
        var rows = new double[image.Height + 1];
        var pixels = image.GetPixelSpan();
        int width = image.Width, height = image.Height, stride = image.RowBytes;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int index = y * stride + x * 4;
            if (pixels[index + 3] != 255) return null;
            int value = pixels[index] + pixels[index + 1] + pixels[index + 2];
            columns[x + 1] += value;
            rows[y + 1] += value;
        }
        // Prefix sums allow constant-time comparisons of strips at different scales.
        for (int x = 1; x < columns.Length; x++) columns[x] = columns[x - 1] + columns[x] / height;
        for (int y = 1; y < rows.Length; y++) rows[y] = rows[y - 1] + rows[y] / width;
        return (columns, rows);
    }

    private readonly record struct Range(int Start, int Length)
    {
        public int At(int i, int count) => Start + (int)Math.Round((double)Length * i / count);

        public static Range Trim(int size, int left, int right)
        {
            int start = (int)Math.Round(size * Math.Max(0, left) / 1000.0);
            int end = (int)Math.Round(size * Math.Max(0, right) / 1000.0);
            return new(start, size - start - end);
        }
    }

    private static (Range, Range) Align(double[] a, double[] b)
    {
        // Positive offsets trim the first photo and negative offsets trim the second.
        const int strips = 128;
        double best = double.PositiveInfinity;
        int leastTrim = int.MaxValue;
        (Range, Range) result = default;
        for (int left = -MaxTrim; left <= MaxTrim; left++)
        for (int right = -MaxTrim; right <= MaxTrim; right++)
        {
            var first = Range.Trim(a.Length - 1, left, right);
            var second = Range.Trim(b.Length - 1, -left, -right);
            double error = 0;
            int x = first.Start, y = second.Start;
            for (int i = 1; i <= strips; i++)
            {
                int nextX = first.At(i, strips), nextY = second.At(i, strips);
                error += Math.Abs((a[nextX] - a[x]) / (nextX - x) - (b[nextY] - b[y]) / (nextY - y));
                x = nextX;
                y = nextY;
            }
            int trim = Math.Abs(left) + Math.Abs(right);
            if (error > best || (error == best && trim >= leastTrim)) continue;
            best = error;
            leastTrim = trim;
            result = (first, second);
        }
        return result;
    }

    private static Vector3 Mean(ReadOnlySpan<byte> pixels, int stride, Range columns, Range rows, int x, int y)
    {
        int left = columns.At(x, Grid), right = columns.At(x + 1, Grid);
        int top = rows.At(y, Grid), bottom = rows.At(y + 1, Grid);
        var sum = Vector3.Zero;
        for (int row = top; row < bottom; row++)
        for (int column = left; column < right; column++)
        {
            int index = row * stride + column * 4;
            sum += new Vector3(pixels[index], pixels[index + 1], pixels[index + 2]);
        }
        return sum / ((right - left) * (bottom - top));
    }
}
