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
        public List<(int Offset, int MinId, int Limit)> Requests { get; } = [];

        public Task<IReadOnlyList<MessageBase>> GetHistoryAsync(long chatId, int offsetId, int minId, int limit, CancellationToken ct)
        {
            Requests.Add((offsetId, minId, limit));
            var messages = Enumerable.Range(1, Count).Reverse().Where(i => i > minId && (offsetId == 0 || i < offsetId))
                .Take(Math.Min(37, limit)).Select(i => new Message { id = i }).ToArray();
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
                .PollAsync(-1, "group", (message, historical) =>
                {
                    Assert.True(historical);
                    if (message.ID == 190) throw new IOException();
                    seen.Add(message.ID);
                    store.Advance(-1, message.ID);
                    return Task.CompletedTask;
                }, default));
        }

        source.Count = 500;
        using var reopened = new Store(Database);
        Assert.Equal(new Checkpoint(189, 250), reopened.ReadCheckpoint(-1));
        var poller = new Poller(reopened, source, options);
        for (int i = 0; i < 2; i++)
            await poller.PollAsync(-1, "group", (message, historical) =>
            {
                Assert.Equal(message.ID <= 250, historical);
                seen.Add(message.ID);
                reopened.Advance(-1, message.ID);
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
            await new Poller(store, source, new()).PollAsync(-1, "group", (_, _) => throw new Exception(), default);
            Assert.Equal((0, 0, 1), Assert.Single(source.Requests));
            Assert.Equal(new Checkpoint(count, count), store.ReadCheckpoint(-1));
        }

        source.Requests.Clear();
        source.Count += 120;
        var seen = new List<int>();
        using var reopened = new Store(Database);
        var poller = new Poller(reopened, source, new());
        await poller.PollAsync(-1, "group", (message, old) =>
        {
            Assert.False(old);
            seen.Add(message.ID);
            reopened.Advance(-1, message.ID);
            return Task.CompletedTask;
        }, default);
        Assert.All(source.Requests, request => Assert.Equal(count, request.MinId));
        Assert.Equal(Enumerable.Range(count + 1, 120), seen);
        Assert.Equal(source.Count, reopened.ReadCheckpoint(-1)?.LastId);

        source.Requests.Clear();
        await poller.PollAsync(-1, "group", (_, _) => throw new Exception(), default);
        Assert.Equal((0, source.Count, 100), Assert.Single(source.Requests));
    }
}
