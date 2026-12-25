using System.Diagnostics;
using System.Security.Cryptography;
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
        int messages = 0, images = 0, videos = 0, links = 0, texts = 0, replies = 0;
        bool success = true;
        var ready = new List<long>();
        foreach (var (chatId, title) in chats)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await poller.PollAsync(chatId, title, async (messagesInPost, history, checkpoint) =>
                {
                    var counts = await ProcessAsync(chatId, messagesInPost, history, checkpoint, ct);
                    messages += messagesInPost.Count;
                    images += counts.Images;
                    videos += counts.Videos;
                    links += counts.Links;
                    texts += counts.Texts;
                    Log.Debug("Processed chat={ChatId} checkpoint={MessageId} history={History}", chatId, checkpoint, history);
                }, ct);
                if (settings.Reply.Enabled)
                {
                    store.RecheckPendingPosts(chatId, settings);
                    ready.Add(chatId);
                }
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                Log.Error("Chat {ChatId} paused at its checkpoint until the next poll ({ErrorType})", chatId, error.GetType().Name);
                success = false;
            }
        }
        if (settings.Reply.Enabled)
        {
            // A failed download could be a new member of an album with a queued reply.
            foreach (long chatId in ready)
            {
                foreach (var reply in store.PendingReplies(chatId))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        // Recheck queued replies when the filters change between runs.
                        if ((reply.Url != null && !TelegramClient.IsMatchableLink(reply.Url)) ||
                            (reply.IsText && (settings.Matching.TextSimilarityThreshold == 0 ||
                                              reply.Score < settings.Matching.TextSimilarityThreshold)))
                        {
                            store.CompleteReply(reply, null);
                            continue;
                        }
                        var action = store.PrepareReply(reply, settings.Reply.CooldownMinutes);
                        if (action == ReplyAction.Suppress)
                        {
                            store.CompleteReply(reply, null, action);
                            Log.Information("Reply suppressed by cooldown chat={ChatId} message={MessageId} type={Type} previousMessage={PreviousMessageId} firstSeen={FirstSeen:l}",
                                chatId, reply.MessageId, reply.Kind, reply.FirstSeenId, TelegramClient.FirstSeenReference(chatId, reply.FirstSeenId));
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
                        Log.Information("Reply sent chat={ChatId} message={MessageId} type={Type} media={Media} firstSeen={FirstSeen:l} action={Action} previousMessage={PreviousMessageId} current={Current:l} similarity={Similarity:0.##}%",
                            chatId, reply.MessageId, reply.Kind, Path.GetFileName(media),
                            TelegramClient.FirstSeenReference(chatId, reply.FirstSeenId), action, reply.FirstSeenId,
                            TelegramClient.FirstSeenReference(chatId, reply.MessageId), reply.Score);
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
        Log.Information("Poll {Outcome} chats={Chats} messages={Messages} images={Images} links={Links} replies={Replies} videos={Videos} texts={Texts} elapsed={ElapsedMs} ms",
            success ? "completed" : "completed with errors", chats.Count, messages, images, links, replies, videos, texts, timer.ElapsedMilliseconds);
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

    private PostText? GetText(Post post, Message message, string body, bool standalone)
    {
        if (!TextMatcher.IsSubstantial(body)) return null;
        var forward = message.fwd_from;
        long? source = forward?.from_id switch
        {
            PeerChannel { channel_id: > 0 } channel => -TelegramClient.ChannelIdOffset - channel.channel_id,
            PeerChat { chat_id: > 0 } chat => -chat.chat_id,
            _ => null
        };
        var match = standalone ? store.FindText(post, new TextMatcher(body), settings.Matching.TextSimilarityThreshold) : null;
        return new PostText(body, body.AsSpan().Count(' ') + 1, forward != null, source,
            forward?.channel_post > 0 ? forward.channel_post : null, match);
    }

    private async Task<(int Images, int Links, int Videos, int Texts)> ProcessAsync(long chatId,
        IReadOnlyList<MessageBase> records, bool history, int checkpoint, CancellationToken ct)
    {
        // Never compare just the accessible portion of an album.
        if (records.Any(r => r is not Message m || SkipOwnMessage(m) || !TelegramClient.CanIndexContent(m)))
        {
            store.Advance(chatId, checkpoint);
            return default;
        }

        bool allowReply = settings.Reply.Enabled && !history;
        int links = 0, texts = 0, images = 0, videos = 0;
        var parts = new List<PostPart>(records.Count);
        var created = new List<string>();
        try
        {
            foreach (Message message in records)
            {
                long? albumId = message.grouped_id == 0 ? null : message.grouped_id;
                long? sender = allowReply && settings.Reply.CooldownMinutes > 0 ? SenderId(message) : null;
                var post = new Post(chatId, message.id, albumId, message.date) { SenderId = sender };
                var urls = TelegramClient.ExtractLinks(message);
                links += urls.Length;
                string caption = settings.Matching.TextSimilarityThreshold > 0 ? TextMatcher.NormalizeCaption(message) : "";
                bool photo = TelegramClient.IsImage(message);
                string? extension = TelegramClient.VideoExtension(message);
                // A skipped attachment must never become a standalone caption or link.
                bool standalone = albumId == null && message.media is not (MessageMediaPhoto or MessageMediaDocument);
                if (GetText(post, message, caption, standalone) is { } text)
                {
                    post = post with { Text = text };
                    texts++;
                }

                if (standalone)
                {
                    if (links == 0 && texts == 0) store.Advance(chatId, checkpoint);
                    else store.RecordMessage(post, urls, allowReply, checkpoint);
                    return (0, links, 0, texts);
                }

                MediaFile? file = null;
                if (photo)
                    file = await DownloadImageAsync(post, message, created, ct);
                else if (settings.Video.Enabled && extension != null)
                    file = await DownloadVideoAsync(post, message, extension, created, ct);
                if (file?.Video != null) videos++;
                else if (file != null) images++;
                parts.Add(new PostPart(post, caption, urls, file));
            }
            ct.ThrowIfCancellationRequested();
            store.RecordPost(parts, checkpoint, settings, allowReply);
        }
        catch
        {
            // Only remove files created by this attempt. Previous history belongs to retention.
            foreach (string path in created) File.Delete(path);
            throw;
        }
        return (images, links, videos, texts);
    }

    private static void SaveFile(string temp, string path, List<string> created)
    {
        bool existed = File.Exists(path);
        File.Move(temp, path, overwrite: true);
        if (!existed) created.Add(path);
    }

    private async Task<MediaFile?> DownloadImageAsync(Post post, Message message, List<string> created, CancellationToken ct)
    {
        var (mediaId, extension) = message.media switch
        {
            MessageMediaPhoto { photo: Photo photo } => (photo.id, "jpg"),
            MessageMediaDocument { document: Document doc } => (doc.id, doc.mime_type[6..].ToLowerInvariant()),
            _ => throw new InvalidDataException("Unexpected Telegram media.")
        };
        string relative = $"{post.ChatId}/{message.id}.{extension}";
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
                Log.Warning("Skipping invalid or unsupported image chat={ChatId} message={MessageId}", post.ChatId, message.id);
                return null;
            }
            SaveFile(temp, path, created);
            return new MediaFile(new ImagePost(post, mediaId, relative), hash, settings.Ollama.Enabled);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private async Task<MediaFile?> DownloadVideoAsync(Post post, Message message, string extension,
        List<string> created, CancellationToken ct)
    {
        var options = settings.Video;
        var doc = (Document)((MessageMediaDocument)message.media).document;
        long limit = options.MaxFileSizeMB * 1024L * 1024;
        var metadata = doc.attributes?.OfType<DocumentAttributeVideo>().FirstOrDefault();
        MediaFile? Skip(string reason)
        {
            Log.Warning("Skipping video chat={ChatId} message={MessageId} ({Reason:l})",
                post.ChatId, post.MessageId, reason);
            return null;
        }
        if (doc.size > limit || metadata?.duration > options.MaxDurationSeconds)
            return Skip("Video exceeds the size or duration limit.");

        string stem = $"{post.ChatId}/{post.MessageId}";
        var preview = new ImagePost(post, doc.id, stem + ".jpg");
        string root = settings.Storage.Images;
        string path = Path.Combine(root, preview.RelativePath);
        string original = $"{stem}.{extension}";
        string temp = Path.Combine(root, original) + ".part";
        string sheet = path + ".part";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            await using (var output = File.Create(temp))
                await telegram.DownloadAsync(message, output, ct);
            ct.ThrowIfCancellationRequested();
            if (new FileInfo(temp).Length > limit) return Skip("Video exceeds the size limit.");

            byte[] sha;
            await using (var file = File.OpenRead(temp))
                sha = await SHA256.HashDataAsync(file, ct);
            var video = store.CopyVideoPreview(preview, sha, root, sheet);
            Fingerprint previewHash;
            try
            {
                video ??= await VideoProcessor.ExtractAsync(temp, sheet, options, ct);
                if (video.DurationSeconds > options.MaxDurationSeconds) return Skip("Video exceeds the duration limit.");
                previewHash = ImageMatcher.Compute(sheet);
            }
            catch (InvalidDataException error)
            {
                return Skip(error.Message);
            }
            ct.ThrowIfCancellationRequested();
            SaveFile(sheet, path, created);
            if (options.KeepOriginal) SaveFile(temp, Path.Combine(root, original), created);
            var details = new VideoDetails(video, previewHash.Sha256, options.KeepOriginal ? original : null);
            return new MediaFile(preview, previewHash with { Sha256 = sha },
                settings.Ollama.Enabled && options.AnalyzeWithOllama, details);
        }
        finally
        {
            File.Delete(temp);
            File.Delete(sheet);
        }
    }
}
