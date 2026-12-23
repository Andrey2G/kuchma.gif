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

        public Task<IReadOnlyList<MessageBase>> GetHistoryAsync(long chatId, int offsetId, int limit, CancellationToken ct)
        {
            var messages = Enumerable.Range(1, Count).Reverse().Where(i => offsetId == 0 || i < offsetId)
                .Take(Math.Min(37, limit)).Select(i => new Message { id = i }).ToArray();
            return Task.FromResult<IReadOnlyList<MessageBase>>(messages);
        }
    }

    [Fact]
    public async Task InterruptedBackfillDoesNotChangeTheBoundaryOrLoseNewMessages()
    {
        var source = new History();
        var options = new TelegramSettings { InitialHistoryLimit = 80 };
        var seen = new List<int>();
        using (var store = new Store(Database))
        {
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

    [Fact]
    public async Task ZeroHistoryOnlyReadsNewPosts()
    {
        var source = new History();
        using var store = new Store(Database);
        var poller = new Poller(store, source, new() { InitialHistoryLimit = 0 });
        await poller.PollAsync(-1, "group", (_, _) => throw new Exception(), default);
        Assert.Equal(250, store.ReadCheckpoint(-1)?.LastId);
        source.Count++;
        await poller.PollAsync(-1, "group", (message, old) =>
        {
            Assert.False(old);
            store.Advance(-1, message.ID);
            return Task.CompletedTask;
        }, default);
        Assert.Equal(251, store.ReadCheckpoint(-1)?.LastId);
    }
}
