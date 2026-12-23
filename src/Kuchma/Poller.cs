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
        Func<MessageBase, bool, Task> process, CancellationToken ct)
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
        // Only older databases can have a history import in progress.
        if (checkpoint.LastId < checkpoint.Boundary)
        {
            var history = await ReadAsync(chatId, checkpoint.LastId, checkpoint.Boundary + 1,
                settings.InitialHistoryLimit, ct);
            foreach (var message in history)
            {
                ct.ThrowIfCancellationRequested();
                await process(message, true);
            }
            store.Advance(chatId, checkpoint.Boundary);
        }

        var recent = await ReadAsync(chatId, Math.Max(checkpoint.LastId, checkpoint.Boundary),
            0, int.MaxValue, ct);
        foreach (var message in recent)
        {
            ct.ThrowIfCancellationRequested();
            await process(message, false);
        }
    }

    private async Task<IEnumerable<MessageBase>> ReadAsync(long chatId, int after, int offset, int limit,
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
        return messages.DistinctBy(m => m.ID).OrderBy(m => m.ID);
    }
}
