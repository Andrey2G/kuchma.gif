using Serilog;
using TL;

namespace Kuchma;

internal interface IHistory
{
    Task<IReadOnlyList<MessageBase>> GetHistoryAsync(long chatId, int offsetId, int minId, int limit, CancellationToken ct);
}

internal sealed class Poller(Store store, IHistory source, TelegramSettings settings)
{
    public async Task PollAsync(long chatId, string title,
        Func<IReadOnlyList<MessageBase>, bool, int, Task> process, CancellationToken ct)
    {
        var checkpoint = store.ReadCheckpoint(chatId);
        if (checkpoint is null)
        {
            var latest = await source.GetHistoryAsync(chatId, offsetId: 0, minId: 0, limit: 1, ct);
            int lastId = latest.FirstOrDefault()?.ID ?? 0;
            store.BeginChat(chatId, title, lastId, backfill: false);
            Log.Information("Chat {ChatId} initialized at message {MessageId}", chatId, lastId);
            return;
        }

        Log.Debug("Polling chat={ChatId} checkpoint={Checkpoint}", chatId, checkpoint.LastId);
        // Only older databases can have a history import in progress. An album can
        // span pages or even the history boundary, so assemble posts after reading both.
        var messages = checkpoint.LastId < checkpoint.Boundary
            ? await ReadAsync(chatId, checkpoint.LastId, checkpoint.Boundary + 1, settings.InitialHistoryLimit, ct)
            : new List<MessageBase>();
        messages.AddRange(await ReadAsync(chatId, Math.Max(checkpoint.LastId, checkpoint.Boundary),
            0, int.MaxValue, ct));
        if (messages.Count > 0)
            await ProcessPostsAsync(chatId, checkpoint, messages, process, ct);
        if (checkpoint.LastId < checkpoint.Boundary)
            store.Advance(chatId, checkpoint.Boundary);
    }

    private async Task ProcessPostsAsync(long chatId, Checkpoint checkpoint, List<MessageBase> messages,
        Func<IReadOnlyList<MessageBase>, bool, int, Task> process, CancellationToken ct)
    {
        // A new chat or a limited history import can start halfway through an album.
        // Look back one page for IDs only, without indexing the skipped messages.
        HashSet<long> skippedAlbums = [];
        if (messages[0].ID > 1 && messages.Any(m => Album(m) != 0))
        {
            var earlier = await source.GetHistoryAsync(chatId, messages[0].ID, 0, 100, ct);
            foreach (var item in earlier)
            {
                long album = Album(item);
                if (album != 0 && !store.HasAlbumItem(chatId, album, item.ID))
                    skippedAlbums.Add(album);
            }
        }

        // Telegram doesn't send a member count. Give the trailing album a quiet
        // second. Unrelated posts arriving during the recheck belong to the next poll.
        int count = messages.Count;
        long tail = Album(messages[^1]);
        while (tail != 0 && Album(messages[^1]) == tail)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
            var arrivals = await ReadAsync(chatId, messages[^1].ID, 0, int.MaxValue, ct);
            if (arrivals.Count == 0) break;
            messages.AddRange(arrivals);
        }
        while (count < messages.Count && Album(messages[count]) == tail) count++;
        int batchEnd = messages[count - 1].ID;

        // A replay may mix saved members with a late arrival. Filter first so
        // GroupBy orders posts by their first unseen member.
        bool Pending(MessageBase item)
        {
            long album = Album(item);
            return album == 0 || (!skippedAlbums.Contains(album) && !store.HasAlbumItem(chatId, album, item.ID));
        }
        var posts = messages.Where(Pending)
            .GroupBy(m => m is Message { grouped_id: not 0 } item ? (item.grouped_id, 0) : (0L, m.ID))
            .Select(group => group.ToArray()).ToArray();
        int through = 0;
        for (int i = 0; i < posts.Length && posts[i][0].ID <= batchEnd; i++)
        {
            ct.ThrowIfCancellationRequested();
            var post = posts[i];
            // With album 1,3 and standalone 2, commit only through 1 until 2
            // succeeds. On retry the stored album prevents replaying its tail.
            through = Math.Max(through, post[^1].ID);
            int next = i + 1 < posts.Length ? Math.Min(through, posts[i + 1][0].ID - 1) : through;
            await process(post, post[0].ID <= checkpoint.Boundary, next);
        }
        // Even a batch ending entirely in skipped members needs a checkpoint.
        if (through < batchEnd) store.Advance(chatId, batchEnd);
    }

    private static long Album(MessageBase message) => (message as Message)?.grouped_id ?? 0;

    private async Task<List<MessageBase>> ReadAsync(long chatId, int after, int offset, int limit,
        CancellationToken ct)
    {
        var messages = new List<MessageBase>();
        while (messages.Count < limit)
        {
            var page = await source.GetHistoryAsync(chatId, offset, after, Math.Min(100, limit - messages.Count), ct);
            if (page.Count == 0) break;
            int oldest = page.Min(m => m.ID);
            if (offset != 0 && oldest >= offset)
                throw new InvalidDataException("Telegram history did not advance.");
            messages.AddRange(page.Where(m => m.ID > after && (offset == 0 || m.ID < offset)));
            if (oldest <= after + 1) break;
            offset = oldest;
        }
        return messages.DistinctBy(m => m.ID).OrderBy(m => m.ID).ToList();
    }
}
