namespace Kuchma.Tests;

public class PostMatcherTests
{
    private static PostMedia Image(byte id, int bits = 0, int quality = 100)
    {
        var pdq = new byte[32];
        pdq[0] = (byte)bits;
        pdq[1] = (byte)(bits >> 8);
        return new(new Fingerprint([id], pdq, quality));
    }

    private static PostMedia Clip(byte id, double duration = 100, int bits = 0, int quality = 100)
    {
        var frame = new VideoFrame(Image(id, bits).Hash.Pdq, quality);
        // All previews are identical and low quality. Only the sampled frames matter.
        return new(Image(id, quality: 0).Hash, new VideoFingerprint(duration, [frame, frame, frame]));
    }

    private static double? Compare(PostContext current, PostContext earlier,
        MatchingSettings? matching = null, VideoSettings? video = null) =>
        PostMatcher.Similarity(current, earlier, matching ?? new(), video ?? new());

    [Fact]
    public void OneSharedImageDoesNotMatchAnAlbumInEitherDirection()
    {
        var one = new PostContext([Image(1)], "breaking news");
        var two = new PostContext([Image(1), Image(2)], one.Caption);
        var three = new PostContext([Image(1), Image(2), Image(3)], one.Caption);
        Assert.Null(Compare(one, two));
        Assert.Null(Compare(two, one));
        Assert.Null(Compare(one, three));
        Assert.Null(Compare(three, one));
        Assert.Null(Compare(two, three));
    }

    [Fact]
    public void OnlyEligibleNearMissesUsePixelsAndEveryAlbumMemberMustStillMatch()
    {
        var original = Image(1);
        var resized = Image(2);
        Array.Fill(resized.Hash.Pdq, (byte)255, 0, 3); // 24 bits apart, 90.625% PDQ.
        var other = Image(3);
        Array.Fill(other.Hash.Pdq, (byte)255);
        var first = new PostContext([original], "");
        var next = new PostContext([resized], "");
        int calls = 0;
        double? pixels = 99.7;
        PostComparison? Check(PostContext a, PostContext b) =>
            PostMatcher.Compare(a, b, new(), new() { SimilarityThreshold = 99 }, (_, _) => { calls++; return pixels; });

        Assert.Null(Check(next, first with { Caption = "another message" }));
        Assert.Null(Check(next, new([original, other], "")));
        Assert.Null(Check(next, new([other], "")));
        Assert.Null(Check(next, new([Image(1, quality: 49)], "")));
        Assert.Null(Check(new([Clip(1)], ""), new([Clip(2, bits: 0xffff)], "")));
        Assert.Equal(100, Check(first, first)!.Score);
        Assert.Equal(0, calls);

        var album = Check(new([resized, other], ""), new([other, original], ""))!;
        Assert.Equal(99.7, album.Score);
        Assert.Equal(90.625, album.Pairs[0].OriginalPdq);
        Assert.Null(album.Pairs[1].OriginalPdq);
        Assert.Null(Check(new([resized, resized], ""), new([other, original], "")));
        pixels = 98.99;
        Assert.Null(Check(next, first));
        pixels = 99;
        Assert.Equal(99, Check(next, first)!.Score);
    }

    [Fact]
    public void DistinctItemsCannotReuseTheOnlyEligibleImage()
    {
        var current = new PostContext([Image(1), Image(2)], "");
        var earlier = new PostContext([Image(3), Image(4, 0xffff)], "");
        Assert.Null(Compare(current, earlier));
        Assert.Null(Compare(earlier, current));
    }

    [Fact]
    public void ReassignsTheExactPairToMaximizeTheWeakestScoreInEitherOrder()
    {
        // Matching the first item exactly leaves a 12-bit difference. Swapping gives two 6-bit differences.
        var current = new PostContext([Image(1), Image(2, 0x003f)], "");
        var earlier = new PostContext([Image(1), Image(3, 0x0fc0)], "");
        double best = ImageMatcher.Similarity(6);
        Assert.Equal(best, Compare(current, earlier));
        Assert.Equal(best, Compare(current, earlier with { Media = [.. earlier.Media.Reverse()] }));
        Assert.Equal(best, Compare(earlier, current, new() { SimilarityThreshold = best }));
        Assert.Null(Compare(current, earlier, new() { SimilarityThreshold = 98 }));
    }

    [Fact]
    public void MatchesMixedAlbumsByTypeAndNeverUsesVideoPreviewsAsImages()
    {
        var mixed = new PostContext([Image(1), Clip(2)], "");
        Assert.Equal(100, Compare(mixed, new([Clip(2), Image(1)], "")));
        Assert.Null(Compare(mixed, new([Image(1), Image(2)], "")));
        Assert.Null(Compare(mixed, new([Clip(1), Clip(2)], "")));
        Assert.Null(Compare(new([Clip(1)], ""), new([Image(1)], "")));
    }

    [Fact]
    public void OnlyExactFilesBypassQualityAndVideoDurationChecks()
    {
        var photo = new PostContext([Image(1, quality: 49)], "");
        Assert.Equal(100, Compare(photo, new([Image(1)], "")));
        Assert.Null(Compare(photo, new([Image(2)], "")));
        var original = new PostContext([Clip(1)], "");
        Assert.Equal(100, Compare(original, new([Clip(1, 80, quality: 0)], "")));
        Assert.Null(Compare(original, new([Clip(2, 94)], "")));
        Assert.Null(Compare(original, new([Clip(2, quality: 49)], "")));
        var reencoded = new PostContext([Clip(2, 95, 0xffff)], "");
        Assert.Equal(ImageMatcher.Similarity(16), Compare(original, reencoded));
        Assert.Null(Compare(original, reencoded, video: new() { SimilarityThreshold = 95 }));
    }

    [Fact]
    public void MissingOrDifferentShortCaptionsFailEvenWhenMediaMatches()
    {
        var post = new PostContext([Image(1)], "the meeting starts today at 10");
        var bare = post with { Caption = "" };
        var edited = post with { Caption = "the meeting starts today at 11" };
        Assert.Equal(100, Compare(post, post));
        Assert.Null(Compare(post, bare));
        Assert.Null(Compare(bare, post));
        Assert.Null(Compare(post, edited, new() { TextSimilarityThreshold = 1 }));
        Assert.Equal(100, Compare(post, bare, new() { TextSimilarityThreshold = 0 }));
        Assert.Equal(100, Compare(post, edited, new() { TextSimilarityThreshold = 0 }));
    }

    [Fact]
    public void BothLongCaptionAndMediaMustQualifyAndTheLowerScoreWins()
    {
        // Changing the first word preserves 19 of the 20 three-word phrases.
        string body = string.Join(' ', Enumerable.Range(1, 21).Select(i => $"detail{i}"));
        var current = new PostContext([Image(1)], "latest " + body);
        var earlier = new PostContext([Image(1)], "previous " + body);
        Assert.Equal(95, Compare(current, earlier));
        Assert.Null(Compare(current, earlier, new() { TextSimilarityThreshold = 96 }));
        var clip = new PostContext([Clip(1)], current.Caption);
        Assert.Equal(ImageMatcher.Similarity(16), Compare(clip, new([Clip(2, bits: 0xffff)], earlier.Caption)));
        Assert.Null(Compare(current, earlier with { Media = [Image(2, 0xffff)] }));
    }
}
