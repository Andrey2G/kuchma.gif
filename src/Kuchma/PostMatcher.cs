namespace Kuchma;

internal sealed record PostMedia(Fingerprint Hash, VideoFingerprint? Video = null, int MessageId = 0);
internal sealed record PostContext(PostMedia[] Media, string Caption);
internal readonly record struct MediaPair(PostMedia Current, PostMedia Earlier, double Score);
internal sealed record PostComparison(double Score, double CaptionScore, MediaPair[] Pairs);

internal static class PostMatcher
{
    public static double? Similarity(PostContext current, PostContext earlier, MatchingSettings matching, VideoSettings video) =>
        Compare(current, earlier, matching, video)?.Score;

    public static PostComparison? Compare(PostContext current, PostContext earlier, MatchingSettings matching, VideoSettings video)
    {
        int count = current.Media.Length;
        if (count != earlier.Media.Length ||
            current.Media.Count(m => m.Video != null) != earlier.Media.Count(m => m.Video != null))
            return null;

        double caption = 100;
        if (matching.TextSimilarityThreshold > 0 && current.Caption != earlier.Caption)
        {
            // Short captions must agree exactly. Missing text on just one side also fails.
            if (!TextMatcher.IsSubstantial(current.Caption) || !TextMatcher.IsSubstantial(earlier.Caption))
                return null;
            caption = new TextMatcher(current.Caption).Similarity(earlier.Caption);
            if (caption < matching.TextSimilarityThreshold) return null;
        }
        if (count == 0)
            return matching.TextSimilarityThreshold > 0 && TextMatcher.IsSubstantial(current.Caption)
                ? new(caption, caption, []) : null;
        if (count == 1)
            return Pair(current.Media[0], earlier.Media[0], matching, video) is double score
                ? new(Math.Min(caption, score), caption, [new(current.Media[0], earlier.Media[0], score)]) : null;

        // The strongest possible minimum is one of the pair scores capped by the caption score.
        var scores = new double[count, count];
        var cutoffs = new SortedSet<double>();
        for (int i = 0; i < count; i++)
        for (int j = 0; j < count; j++)
        {
            if (Pair(current.Media[i], earlier.Media[j], matching, video) is not double pair) continue;
            scores[i, j] = pair;
            cutoffs.Add(Math.Min(pair, caption));
        }
        foreach (double cutoff in cutoffs.Reverse())
        {
            if (PairAll(scores, cutoff) is not { } owner) continue;
            // Report the winning assignment in current message order, before capping by the caption.
            var pairs = new MediaPair[count];
            for (int j = 0; j < count; j++)
            {
                int i = owner[j];
                pairs[i] = new(current.Media[i], earlier.Media[j], scores[i, j]);
            }
            return new(cutoff, caption, pairs);
        }
        return null;
    }

    private static double? Pair(PostMedia a, PostMedia b, MatchingSettings matching, VideoSettings video)
    {
        if ((a.Video == null) != (b.Video == null)) return null;
        if (a.Hash.Sha256.AsSpan().SequenceEqual(b.Hash.Sha256)) return 100;

        if (a.Video is { } left && b.Video is { } right)
        {
            if (Math.Min(left.DurationSeconds, right.DurationSeconds) <
                Math.Max(left.DurationSeconds, right.DurationSeconds) * 0.95) return null;
            if (VideoMatcher.Distance(left.Frames, right.Frames, matching.MinimumQuality) is not double distance)
                return null;
            double score = ImageMatcher.Similarity(distance);
            return score >= video.SimilarityThreshold ? score : null;
        }
        if (a.Hash.Quality < matching.MinimumQuality || b.Hash.Quality < matching.MinimumQuality) return null;
        double similarity = ImageMatcher.Similarity(ImageMatcher.Distance(a.Hash.Pdq, b.Hash.Pdq));
        return similarity >= matching.SimilarityThreshold ? similarity : null;
    }

    // Augmenting paths let a later item displace an earlier choice only if it can be reassigned.
    private static int[]? PairAll(double[,] scores, double cutoff)
    {
        int count = scores.GetLength(0);
        var owner = new int[count];
        Array.Fill(owner, -1);
        var visited = new bool[count];
        for (int i = 0; i < count; i++)
        {
            Array.Clear(visited);
            if (!Assign(i)) return null;
        }
        return owner;

        bool Assign(int i)
        {
            for (int j = 0; j < count; j++)
            {
                if (visited[j] || scores[i, j] < cutoff) continue;
                visited[j] = true;
                if (owner[j] >= 0 && !Assign(owner[j])) continue;
                owner[j] = i;
                return true;
            }
            return false;
        }
    }
}
