using TL;

namespace Kuchma.Tests;

public class PollerTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("kuchma-");
    private string Database => Path.Combine(folder.FullName, "test.db");
    public void Dispose() => folder.Delete(true);

    private sealed class History : IHistory
    {
        public int Count { get; set; } = 250;
        public int? CountAfterFirstPage { get; init; }
        public Dictionary<int, long> Albums { get; } = [];
        public List<(int Offset, int MinId, int Limit)> Requests { get; } = [];

        public Task<IReadOnlyList<MessageBase>> GetHistoryAsync(long chatId, int offsetId, int minId, int limit, CancellationToken ct)
        {
            Requests.Add((offsetId, minId, limit));
            var messages = Enumerable.Range(1, Count).Reverse().Where(i => i > minId && (offsetId == 0 || i < offsetId))
                .Take(Math.Min(37, limit)).Select(i => new Message { id = i, grouped_id = Albums.GetValueOrDefault(i) }).ToArray();
            if (Requests.Count == 1 && CountAfterFirstPage is int count) Count = count;
            return Task.FromResult<IReadOnlyList<MessageBase>>(messages);
        }
    }

    [Fact]
    public async Task InterruptedLegacyBackfillDoesNotChangeTheBoundaryOrLoseNewMessages()
    {
        var source = new History();
        var options = new TelegramSettings { InitialHistoryLimit = 80 };
        var seen = new List<int>();
        using (var store = new Store(Database))
        {
            store.BeginChat(-1, "group", 250, backfill: true);
            await Assert.ThrowsAsync<IOException>(() => new Poller(store, source, options)
                .PollAsync(-1, "group", (post, historical, checkpoint) =>
                {
                    var message = Assert.Single(post);
                    Assert.True(historical);
                    if (message.ID == 190) throw new IOException();
                    seen.Add(message.ID);
                    store.Advance(-1, checkpoint);
                    return Task.CompletedTask;
                }, default));
        }

        source.Count = 500;
        using var reopened = new Store(Database);
        Assert.Equal(new Checkpoint(189, 250), reopened.ReadCheckpoint(-1));
        var poller = new Poller(reopened, source, options);
        for (int i = 0; i < 2; i++)
            await poller.PollAsync(-1, "group", (post, historical, checkpoint) =>
            {
                var message = Assert.Single(post);
                Assert.Equal(message.ID <= 250, historical);
                seen.Add(message.ID);
                reopened.Advance(-1, checkpoint);
                return Task.CompletedTask;
            }, default);
        Assert.Equal(Enumerable.Range(171, 330), seen);
        Assert.Null(reopened.ReadCheckpoint(-2));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(250)]
    [InlineData(10000)]
    public async Task NewChatRequestsOneMessageThenResumesAfterThatId(int count)
    {
        var source = new History { Count = count };
        using (var store = new Store(Database))
        {
            await new Poller(store, source, new()).PollAsync(-1, "group", (_, _, _) => throw new Exception(), default);
            Assert.Equal((0, 0, 1), Assert.Single(source.Requests));
            Assert.Equal(new Checkpoint(count, count), store.ReadCheckpoint(-1));
        }

        source.Requests.Clear();
        source.Count += 120;
        var seen = new List<int>();
        using var reopened = new Store(Database);
        var poller = new Poller(reopened, source, new());
        await poller.PollAsync(-1, "group", (post, old, checkpoint) =>
        {
            Assert.False(old);
            seen.Add(Assert.Single(post).ID);
            reopened.Advance(-1, checkpoint);
            return Task.CompletedTask;
        }, default);
        Assert.All(source.Requests, request => Assert.Equal(count, request.MinId));
        Assert.Equal(Enumerable.Range(count + 1, 120), seen);
        Assert.Equal(source.Count, reopened.ReadCheckpoint(-1)?.LastId);

        source.Requests.Clear();
        await poller.PollAsync(-1, "group", (_, _, _) => throw new Exception(), default);
        Assert.Equal((0, source.Count, 100), Assert.Single(source.Requests));
    }

    [Fact]
    public async Task GroupsAcrossPagesAndOnlyCommitsThroughTheLastCompletedPost()
    {
        // Page one ends at 6. Album 2 spans both pages and wraps standalone 6.
        var source = new History { Count = 42, Albums = { [5] = 2, [7] = 2, [8] = -9, [9] = -9 } };
        using var store = new Store(Database);
        store.BeginChat(-1, "group", 0, false);
        var seen = new List<int>();
        await new Poller(store, source, new()).PollAsync(-1, "group", (post, old, checkpoint) =>
        {
            Assert.False(old);
            int first = post[0].ID;
            seen.Add(first);
            int[] expected = first switch { 5 => [5, 7], 8 => [8, 9], _ => [first] };
            Assert.Equal(expected, post.Select(m => m.ID));
            if (first == 6) Assert.Equal(5, store.ReadCheckpoint(-1)?.LastId);
            Assert.Equal(first switch { 5 => 5, 6 => 7, _ => post[^1].ID }, checkpoint);
            store.Advance(-1, checkpoint);
            return Task.CompletedTask;
        }, default);
        Assert.Equal(Enumerable.Range(1, 42).Except([7, 9]), seen);
        Assert.Equal(42, store.ReadCheckpoint(-1)?.LastId);
    }

    [Fact]
    public async Task RetryPreservesInterleavedPostAndOnlyDeliversNewAlbumMembers()
    {
        var source = new History { Count = 4, Albums = { [1] = 123, [3] = 123 } };
        using (var store = new Store(Database))
        {
            store.BeginChat(-1, "group", 0, false);
            await Assert.ThrowsAsync<IOException>(() => new Poller(store, source, new())
                .PollAsync(-1, "group", (post, _, checkpoint) =>
                {
                    if (post[0].ID == 2) throw new IOException();
                    var parts = post.Select(item =>
                        new PostPart(new Post(-1, item.ID, 123, DateTime.UtcNow), "", [], null)).ToArray();
                    store.RecordPost(parts, checkpoint, new Settings(), false);
                    return Task.CompletedTask;
                }, default));
            Assert.Equal(1, store.ReadCheckpoint(-1)?.LastId);
        }

        source.Count = 6;
        source.Albums[5] = 123;
        using var reopened = new Store(Database);
        var seen = new List<int>();
        await new Poller(reopened, source, new()).PollAsync(-1, "group", (post, _, checkpoint) =>
        {
            seen.Add(Assert.Single(post).ID);
            reopened.Advance(-1, checkpoint);
            return Task.CompletedTask;
        }, default);
        Assert.Equal([2, 4, 5, 6], seen);
        Assert.Equal(6, reopened.ReadCheckpoint(-1)?.LastId);
    }

    [Fact]
    public async Task TrailingAlbumPicksUpNewMembersBeforeDeliveryWithoutLosingTheNextPost()
    {
        var source = new History { Count = 1, CountAfterFirstPage = 4, Albums = { [1] = 5, [2] = 5, [3] = 5 } };
        using var store = new Store(Database);
        store.BeginChat(-1, "group", 0, false);
        var poller = new Poller(store, source, new());
        var posts = new List<int[]>();
        for (int i = 0; i < 2; i++)
            await poller.PollAsync(-1, "group", (post, old, checkpoint) =>
            {
                Assert.False(old);
                posts.Add(post.Select(m => m.ID).ToArray());
                store.Advance(-1, checkpoint);
                return Task.CompletedTask;
            }, default);
        Assert.Collection(posts, p => Assert.Equal(new[] { 1, 2, 3 }, p), p => Assert.Equal(4, Assert.Single(p)));
        Assert.Equal(4, store.ReadCheckpoint(-1)?.LastId);
    }

    [Fact]
    public async Task SkipsAnAlbumAlreadyInProgressAtInitializationEvenAfterRestart()
    {
        var source = new History { Count = 2, Albums = { [2] = 8, [3] = 8, [4] = 8 } };
        using (var store = new Store(Database))
            await new Poller(store, source, new()).PollAsync(-1, "group", (_, _, _) => throw new Exception(), default);
        source.Count = 5;
        using var reopened = new Store(Database);
        await new Poller(reopened, source, new()).PollAsync(-1, "group", (post, old, checkpoint) =>
        {
            Assert.Equal(5, Assert.Single(post).ID);
            Assert.False(old);
            reopened.Advance(-1, checkpoint);
            return Task.CompletedTask;
        }, default);
        Assert.Equal(5, reopened.ReadCheckpoint(-1)?.LastId);
    }

    [Fact]
    public async Task LimitedHistorySkipsACutAlbumAndTreatsAnAlbumSpanningTheBoundaryAsHistory()
    {
        var source = new History { Count = 9, Albums = { [2] = 10, [3] = 10, [4] = 10, [6] = 20, [7] = 20, [8] = 20 } };
        using var store = new Store(Database);
        store.BeginChat(-1, "group", 6, true);
        var poller = new Poller(store, source, new() { InitialHistoryLimit = 4 });
        var seen = new List<(int First, int Last, bool Historical)>();
        await poller.PollAsync(-1, "group", (post, old, checkpoint) =>
        {
            seen.Add((post[0].ID, post[^1].ID, old));
            store.Advance(-1, checkpoint);
            return Task.CompletedTask;
        }, default);
        Assert.Equal([(5, 5, true), (6, 8, true), (9, 9, false)], seen);
        Assert.Equal(new Checkpoint(9, 6), store.ReadCheckpoint(-1));
    }
}
