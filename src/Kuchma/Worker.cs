using TL;

namespace Kuchma;

internal interface ITelegram : IHistory
{
    Task<int?> ReplyAsync(long chatId, int messageId, long randomId,
        string animationPath, string caption, CancellationToken ct);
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
        if (settings.Reply.Enabled)
        {
            foreach (long chatId in chats.Keys)
            {
                foreach (var reply in store.PendingReplies(chatId))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        string score = reply.Score.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                        string caption = settings.Reply.Template.Replace("{similarity}", score);
                        var sentId = await telegram.ReplyAsync(chatId, reply.MessageId, reply.RandomId,
                            settings.Reply.Animation, caption, ct);
                        store.CompleteReply(reply, sentId);
                    }
                    catch (Exception error) when (!ct.IsCancellationRequested)
                    {
                        Console.Error.WriteLine($"Reply pending for {chatId}/{reply.MessageId} ({error.GetType().Name}).");
                        success = false;
                        break;
                    }
                }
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
            Fingerprint hash;
            try
            {
                hash = ImageMatcher.Compute(temp);
            }
            catch (InvalidDataException)
            {
                Console.Error.WriteLine($"Skipping invalid or unsupported image {chatId}/{message.id}.");
                store.Advance(chatId, message.id);
                return;
            }
            File.Move(temp, path, overwrite: true);
            var image = new ImagePost(chatId, message.id, mediaId, message.grouped_id == 0 ? null : message.grouped_id,
                message.date, relative);
            var best = store.FindBest(image, hash, settings.Matching.MinimumQuality);
            var match = best?.Score >= settings.Matching.SimilarityThreshold ? best : null;
            Console.WriteLine($"{chatId}/{message.id} quality={hash.Quality} earlier={best?.MessageId} " +
                $"distance={best?.Distance} similarity={best?.Score:F2} match={match != null} history={history}");
            bool analyze = settings.Ollama.Enabled && settings.Ollama.AllowedChatIds.Contains(chatId);
            store.Record(image, hash, match, settings.Reply.Enabled && !history, analyze);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
