using System.Diagnostics;
using Serilog;
using TL;

namespace Kuchma;

internal interface ITelegram : IHistory
{
    long UserId { get; }
    Task<int?> ReplyAsync(PendingReply post, string mediaPath, string template, CancellationToken ct);
    Task DownloadAsync(Message message, Stream output, CancellationToken ct);
}

internal sealed class Worker(Settings settings, Store store, ITelegram telegram)
{
    private readonly Poller poller = new(store, telegram, settings.Telegram);

    public async Task<bool> RunOnceAsync(IReadOnlyDictionary<long, string> chats, CancellationToken ct)
    {
        var timer = Stopwatch.StartNew();
        int messages = 0, images = 0, links = 0, replies = 0;
        bool success = true;
        foreach (var (chatId, title) in chats)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await poller.PollAsync(chatId, title, async (message, history) =>
                {
                    var counts = await ProcessAsync(chatId, message, history, ct);
                    messages++;
                    images += counts.Images;
                    links += counts.Links;
                    Log.Debug("Processed chat={ChatId} checkpoint={MessageId} history={History}", chatId, message.ID, history);
                }, ct);
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                Log.Error("Chat {ChatId} paused at its checkpoint until the next poll ({ErrorType})", chatId, error.GetType().Name);
                success = false;
            }
        }
        if (settings.Reply.Enabled)
        {
            foreach (long chatId in chats.Keys)
            {
                foreach (var reply in store.PendingReplies(chatId, settings.Matching))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var action = store.PrepareReply(reply, settings.Reply.CooldownMinutes);
                        if (action == ReplyAction.Suppress)
                        {
                            store.CompleteReply(reply, null, action);
                            Log.Information("Reply suppressed by cooldown chat={ChatId} message={MessageId}", chatId, reply.MessageId);
                            continue;
                        }
                        var (media, template) = action == ReplyAction.Shame
                            ? (settings.Reply.ShameVideo, settings.Reply.ShameTemplate)
                            : (settings.Reply.MediaFor(reply), settings.Reply.TemplateFor(reply));
                        var sentId = await telegram.ReplyAsync(reply, media, template, ct);
                        store.CompleteReply(reply, sentId, action);
                        if (sentId is null)
                        {
                            Log.Warning("Reply unavailable chat={ChatId} message={MessageId}", chatId, reply.MessageId);
                            continue;
                        }
                        replies++;
                        Log.Information("Reply sent chat={ChatId} message={MessageId} type={Type} media={Media} firstSeen={FirstSeen:l} action={Action}",
                            chatId, reply.MessageId, reply.IsLink ? "link" : "image", Path.GetFileName(media),
                            TelegramClient.FirstSeenReference(chatId, reply.FirstSeenId), action);
                    }
                    catch (Exception error) when (!ct.IsCancellationRequested)
                    {
                        Log.Warning("Reply pending chat={ChatId} message={MessageId}. Retrying next poll ({ErrorType})",
                            chatId, reply.MessageId, error.GetType().Name);
                        success = false;
                        break;
                    }
                }
            }
        }
        Log.Information("Poll {Outcome} chats={Chats} messages={Messages} images={Images} links={Links} replies={Replies} elapsed={ElapsedMs} ms",
            success ? "completed" : "completed with errors", chats.Count, messages, images, links, replies, timer.ElapsedMilliseconds);
        return success;
    }

    private bool SkipOwnMessage(Message message)
    {
        if ((message.flags & Message.Flags.out_) == 0) return false;
        if (!settings.Telegram.IncludeOwnMessages) return true;

        // Our GIF and MP4 replies can contain a first-seen link. Never match it on the next poll.
        return message.reply_to != null && message.media is MessageMediaDocument
            { document: Document { mime_type: "image/gif" or "video/mp4" } };
    }

    // A send-as channel has its own identity. Never group unknown senders under the chat ID.
    private long? SenderId(Message message) => message.from_id switch
    {
        PeerUser { user_id: > 0 } user => user.user_id,
        PeerChannel { channel_id: > 0 } channel => -TelegramClient.ChannelIdOffset - channel.channel_id,
        PeerChat { chat_id: > 0 } chat => -chat.chat_id,
        null when (message.flags & (Message.Flags.out_ | Message.Flags.post)) == Message.Flags.out_
            && telegram.UserId > 0 => telegram.UserId,
        _ => null
    };

    private async Task<(int Images, int Links)> ProcessAsync(long chatId, MessageBase record, bool history, CancellationToken ct)
    {
        if (record is not Message message || SkipOwnMessage(message))
        {
            store.Advance(chatId, record.ID);
            return default;
        }

        var links = TelegramClient.ExtractLinks(message);
        long? albumId = message.grouped_id == 0 ? null : message.grouped_id;
        bool allowReply = settings.Reply.Enabled && !history;
        long? sender = allowReply && settings.Reply.CooldownMinutes > 0 ? SenderId(message) : null;
        void SaveText()
        {
            if (links.Length == 0)
                store.Advance(chatId, message.id);
            else
                store.RecordLinks(new Post(chatId, message.id, albumId, message.date) { SenderId = sender }, links, allowReply);
        }

        if (!TelegramClient.IsImage(message))
        {
            SaveText();
            return (0, links.Length);
        }

        var timer = Stopwatch.StartNew();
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
                Log.Warning("Skipping invalid or unsupported image chat={ChatId} message={MessageId}", chatId, message.id);
                SaveText();
                return (0, links.Length);
            }
            File.Move(temp, path, overwrite: true);
            var image = new ImagePost(chatId, message.id, mediaId, albumId, message.date, relative) { SenderId = sender };
            var best = store.FindBest(image, hash, settings.Matching.MinimumQuality);
            var match = best?.Score >= settings.Matching.SimilarityThreshold ? best : null;
            store.Record(image, hash, match, allowReply, settings.Ollama.Enabled, links);
            Log.Debug("PDQ chat={ChatId} message={MessageId} quality={Quality} earlier={Earlier} distance={Distance}",
                chatId, message.id, hash.Quality, best?.MessageId, best?.Distance);
            if (best is null)
                Log.Information("Image saved chat={ChatId} message={MessageId} match={Match} elapsed={ElapsedMs} ms",
                    chatId, message.id, false, timer.ElapsedMilliseconds);
            else
                Log.Information("Image saved chat={ChatId} message={MessageId} match={Match} similarity={Similarity:0.##}% earlier={Earlier} elapsed={ElapsedMs} ms",
                    chatId, message.id, match != null, best.Score, best.MessageId, timer.ElapsedMilliseconds);
            return (1, links.Length);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
