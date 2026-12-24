namespace Kuchma;

internal sealed record VideoFrame(byte[] Pdq, int Quality);
internal sealed record VideoFingerprint(double DurationSeconds, VideoFrame[] Frames);

internal static class VideoMatcher
{
    // Compare the same relative moments even if the sampling setting changed.
    public static double? Distance(VideoFrame[] left, VideoFrame[] right, int minimumQuality)
    {
        int samples = Math.Min(left.Length, right.Length);
        int total = 0, usable = 0;
        for (int i = 0; i < samples; i++)
        {
            var a = left[(2 * i + 1) * left.Length / (2 * samples)];
            var b = right[(2 * i + 1) * right.Length / (2 * samples)];
            if (a.Quality < minimumQuality || b.Quality < minimumQuality) continue;
            total += ImageMatcher.Distance(a.Pdq, b.Pdq);
            usable++;
        }
        // A single shared title card or a mostly blank clip isn't enough evidence.
        return usable >= 3 && usable * 2 >= samples ? (double)total / usable : null;
    }
}
