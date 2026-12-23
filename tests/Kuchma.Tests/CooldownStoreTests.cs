namespace Kuchma.Tests;

public class CooldownStoreTests : IDisposable
{
    private readonly string database = Path.GetTempFileName();
    public void Dispose() => File.Delete(database);

    private static ImagePost Image(int id) =>
        new(-1, id, id, null, DateTime.UnixEpoch.AddMinutes(id), $"{id}.jpg") { SenderId = 42 };

    [Fact]
    public void CooldownFollowsTheFirstQualifyingImageEvenWhenALaterCopyMatchesExactly()
    {
        using var store = new Store(database);
        store.BeginChat(-1, "A", 0, false);
        var matching = new MatchingSettings { SimilarityThreshold = 96.875 };
        var original = new Fingerprint([1], new byte[32], 80);
        var similar = new Fingerprint([2], new byte[32], 80);
        similar.Pdq[0] = 255; // Eight differing bits out of 256, exactly at the threshold.
        var unrelated = new Fingerprint([3], Enumerable.Repeat(byte.MaxValue, 32).ToArray(), 80);
        store.Record(Image(1), original, null);
        store.Record(Image(2), unrelated, null);

        void Repost(int id, Fingerprint hash, int bestId, int firstSeen, ReplyAction expected)
        {
            var image = Image(id);
            var best = store.FindBest(image, hash, matching.MinimumQuality);
            Assert.Equal(bestId, best?.MessageId);
            store.Record(image, hash, best, allowReply: true);
            var reply = Assert.Single(store.PendingReplies(-1, matching));
            Assert.Equal(firstSeen, reply.FirstSeenId);
            var action = store.PrepareReply(reply, 60);
            Assert.Equal(expected, action);
            store.CompleteReply(reply, action == ReplyAction.Suppress ? null : id + 100, action);
        }

        Repost(3, similar, 1, 1, ReplyAction.Normal);
        Repost(4, similar, 3, 1, ReplyAction.Shame);
        Repost(5, unrelated, 2, 2, ReplyAction.Normal);
        Repost(6, original, 1, 1, ReplyAction.Suppress);
        Assert.Equal(6, store.ReadCheckpoint(-1)?.LastId);
        Assert.Empty(store.PendingReplies(-1, matching));
    }

    [Fact]
    public void UnavailableRepliesDoNotAdvanceCooldownButSuccessfulSendsWithUnknownIdsDo()
    {
        using var store = new Store(database);
        store.BeginChat(-1, "A", 0, false);
        var hash = new Fingerprint([1], new byte[32], 80);
        store.Record(Image(1), hash, null);

        void Attempt(int id, ReplyAction expected, int? sentId)
        {
            var image = Image(id);
            store.Record(image, hash, store.FindBest(image, hash, 50), allowReply: true);
            var reply = Assert.Single(store.PendingReplies(-1, new MatchingSettings()));
            var action = store.PrepareReply(reply, 60);
            Assert.Equal(expected, action);
            store.CompleteReply(reply, sentId, action);
        }

        Attempt(2, ReplyAction.Normal, null);
        Attempt(3, ReplyAction.Normal, 0);
        Attempt(4, ReplyAction.Shame, null);
        Attempt(5, ReplyAction.Shame, 0);
        Attempt(6, ReplyAction.Suppress, null);
    }
}
