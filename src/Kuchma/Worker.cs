using TL;

namespace Kuchma;

internal interface ITelegram : IHistory
{
    Task DownloadAsync(Message message, Stream output, CancellationToken ct);
}

internal sealed class Worker(Settings settings, Store store, ITelegram telegram)
{
    private readonly Poller poller = new(store, telegram, settings.Telegram);

    public async Task<bool> RunOnceAsync(IReadOnlyDictionary<long, string> chats, CancellationToken ct)
    {
        bool success = true;
        foreach (var (chatId, title) in chats)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await poller.PollAsync(chatId, title,
                    (message, history) => ProcessAsync(chatId, message, history, ct), ct);
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                Console.Error.WriteLine($"Chat {chatId} paused at its checkpoint ({error.GetType().Name}).");
                success = false;
            }
        }
        return success;
    }

    private async Task ProcessAsync(long chatId, MessageBase record, bool history, CancellationToken ct)
    {
        if (record is not Message message || !TelegramClient.IsImage(message))
        {
            store.Advance(chatId, record.ID);
            return;
        }

        var (mediaId, extension) = message.media switch
        {
            MessageMediaPhoto { photo: Photo photo } => (photo.id, "jpg"),
            MessageMediaDocument { document: Document doc } => (doc.id, doc.mime_type[6..].ToLowerInvariant()),
            _ => throw new InvalidDataException("Unexpected Telegram media.")
        };
        string relative = $"{chatId}/{message.id}.{extension}";
        string path = Path.Combine(settings.Storage.Images, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".part";
        try
        {
            await using (var output = File.Create(temp))
                await telegram.DownloadAsync(message, output, ct);

            ct.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: true);
            var image = new ImagePost(chatId, message.id, mediaId, message.grouped_id == 0 ? null : message.grouped_id,
                message.date, relative);
            store.Record(image);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
