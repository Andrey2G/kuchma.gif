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
        store.SavePhoto(Image(1), original, matching: matching);
        store.SavePhoto(Image(2), unrelated, matching: matching);

        void Repost(int id, Fingerprint hash, int firstSeen, double score, ReplyAction expected)
        {
            store.SavePhoto(Image(id), hash, allowReply: true, matching: matching);
            var reply = Assert.Single(store.PendingReplies(-1));
            Assert.Equal(firstSeen, reply.FirstSeenId);
            Assert.Equal(score, reply.Score);
            var action = store.PrepareReply(reply, 60);
            Assert.Equal(expected, action);
            store.CompleteReply(reply, action == ReplyAction.Suppress ? null : id + 100, action);
        }

        Repost(3, similar, 1, 96.875, ReplyAction.Normal);
        Repost(4, similar, 1, 96.875, ReplyAction.Shame);
        Repost(5, unrelated, 2, 100, ReplyAction.Normal);
        Repost(6, original, 1, 100, ReplyAction.Suppress);
        Assert.Equal(6, store.ReadCheckpoint(-1)?.LastId);
        Assert.Empty(store.PendingReplies(-1));
    }

    [Fact]
    public void UnavailableRepliesDoNotAdvanceCooldownButSuccessfulSendsWithUnknownIdsDo()
    {
        using var store = new Store(database);
        store.BeginChat(-1, "A", 0, false);
        var hash = new Fingerprint([1], new byte[32], 80);
        store.SavePhoto(Image(1), hash);

        void Attempt(int id, ReplyAction expected, int? sentId)
        {
            store.SavePhoto(Image(id), hash, allowReply: true);
            var reply = Assert.Single(store.PendingReplies(-1));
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
