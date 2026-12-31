using System.Numerics;
using System.Security.Cryptography;
using PdqHash.Hashing;
using SkiaSharp;

namespace Kuchma;

internal sealed record Fingerprint(byte[] Sha256, byte[] Pdq, int Quality);

internal static class ImageMatcher
{
    private const int PdqBits = 256;
    private const int MaxPixels = 32_000_000;
    private const int MaxFileBytes = 64 * 1024 * 1024;

    public static Fingerprint Compute(string path)
    {
        using var bitmap = Decode(path, out var sha256);
        using var hasher = new PdqHasher();
        var result = hasher.FromBitmap(bitmap, path);
        return new Fingerprint(sha256, Convert.FromHexString(result.Hash.toHexString()), result.Quality);
    }

    internal static SKBitmap Decode(string path, out byte[] sha256)
    {
        using var file = File.OpenRead(path);
        if (file.Length is 0 or > MaxFileBytes)
            throw new InvalidDataException("Empty or oversized image.");

        sha256 = SHA256.HashData(file);
        file.Position = 0;
        using var codec = SKCodec.Create(file) ?? throw new InvalidDataException("Unsupported image.");
        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > MaxPixels)
            throw new InvalidDataException("Invalid or oversized image dimensions.");
        if (codec.FrameCount > 1)
            throw new InvalidDataException("Animated images are excluded.");

        // Request the same pixel layout on Windows and Linux. Reject partial decodes.
        var bitmap = new SKBitmap(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) == SKCodecResult.Success)
            return bitmap;
        bitmap.Dispose();
        throw new InvalidDataException("Incomplete or damaged image.");
    }

    public static int Distance(byte[] left, byte[] right)
    {
        if (left.Length != PdqBits / 8 || right.Length != PdqBits / 8)
            throw new ArgumentException("PDQ fingerprints must be exactly 32 bytes.");

        int distance = 0;
        for (int i = 0; i < left.Length; i += sizeof(ulong))
            distance += BitOperations.PopCount(BitConverter.ToUInt64(left, i) ^ BitConverter.ToUInt64(right, i));
        return distance;
    }

    public static double Similarity(double distance) => 100.0 * (PdqBits - distance) / PdqBits;
}
