using System.Text.RegularExpressions;
using TL;

namespace Kuchma;

internal sealed partial class TelegramClient
{
    public async Task<int?> ReplyAsync(PendingReply pending, string mediaPath, string template, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var target = chats[pending.ChatId];
            var (caption, entities) = ReplyCaption(target, pending, template);
            int messageId = pending.MessageId;
            if (target.IsChannel)
            {
                var discussion = await AwaitTelegram(client.Messages_GetDiscussionMessage(target, messageId), ct);
                if (DiscussionTarget(discussion) is not { } root)
                    return null;
                (target, messageId) = root;
            }

            var reply = new InputReplyToMessage { reply_to_msg_id = messageId };
            if (target is Channel group && group.flags.HasFlag(Channel.Flags.forum))
            {
                var page = await AwaitTelegram(client.Channels_GetMessages(group,
                    [new InputMessageID { id = messageId }]), ct);
                if (page.Messages.FirstOrDefault() is not Message post) return null;
                reply = ForumReply(post);
            }

            var file = await AwaitTelegram(client.UploadFileAsync(mediaPath), ct);
            var media = ReplyMedia(file, mediaPath);
            ct.ThrowIfCancellationRequested();
            var updates = await AwaitTelegram(client.Messages_SendMedia(target, media, caption, pending.RandomId, reply,
                entities: entities), ct);
            return SentMessageId(updates, pending.RandomId);
        }
        catch (RpcException ex) when (ex.Message == "RANDOM_ID_DUPLICATE")
        {
            // A previous attempt used this persisted random ID. Never resend it under a new ID.
            return 0;
        }
        catch (RpcException ex) when (ex.Code == 403 || ex.Message is "MSG_ID_INVALID" or
            "REPLY_MESSAGE_ID_INVALID" or "CHAT_RESTRICTED" or "CHAT_GUEST_SEND_FORBIDDEN" or
            "USER_BANNED_IN_CHANNEL" or "CHANNEL_PRIVATE" or "TOPIC_CLOSED" or "TOPIC_DELETED")
        {
            return null;
        }
    }

    internal static InputMediaUploadedDocument ReplyMedia(InputFileBase file, string path)
    {
        var name = new DocumentAttributeFilename { file_name = Path.GetFileName(path) };
        if (!path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
            return new InputMediaUploadedDocument(file, "image/gif", new DocumentAttributeAnimated(), name);

        var video = VideoAttribute(path);
        var media = new InputMediaUploadedDocument(file, "video/mp4", video, name);
        // Keep silent MP4s as videos instead of letting Telegram convert them to animations.
        if (video.flags.HasFlag(DocumentAttributeVideo.Flags.nosound))
            media.flags |= InputMediaUploadedDocument.Flags.nosound_video;
        return media;
    }

    internal static DocumentAttributeVideo VideoAttribute(string path)
    {
        try
        {
            using var video = TagLib.File.Create(path);
            var info = video.Properties;
            if (info.VideoWidth <= 0 || info.VideoHeight <= 0 || info.Duration <= TimeSpan.Zero)
                throw new InvalidDataException($"Reply video {path} must contain a video track.");
            return new DocumentAttributeVideo
            {
                w = info.VideoWidth, h = info.VideoHeight, duration = info.Duration.TotalSeconds,
                flags = info.AudioChannels > 0 ? 0 : DocumentAttributeVideo.Flags.nosound
            };
        }
        catch (Exception ex) when (ex is TagLib.CorruptFileException or TagLib.UnsupportedFormatException)
        {
            throw new InvalidDataException($"Cannot read reply video {path}.", ex);
        }
    }

    [GeneratedRegex(@"\[(?<label>[^\[\]\r\n]*)\]\(\{first_seen\}\)|\{first_seen\}")]
    private static partial Regex FirstSeenLink();

    internal static (string Text, MessageEntity[]? Entities) ReplyCaption(ChatBase source, PendingReply post, string template)
    {
        var score = post.Score.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        var text = template.Replace("{similarity}", score);
        // Basic groups have no Telegram message links.
        if (source is not Channel channel)
            return (FirstSeenLink().Replace(text, $"#{post.FirstSeenId}"), null);

        string path = string.IsNullOrEmpty(channel.username) ? $"c/{channel.ID}" : channel.username;
        string link = $"https://t.me/{path}/{post.FirstSeenId}";
        var entities = new List<MessageEntity>();
        int shift = 0;
        string caption = FirstSeenLink().Replace(text, match =>
        {
            string label = match.Groups["label"].Value;
            bool custom = !string.IsNullOrWhiteSpace(label);
            string visible = custom ? label : link;
            MessageEntity entity = custom ? new MessageEntityTextUrl { url = link } : new MessageEntityUrl();
            // Telegram counts UTF-16 units in the rendered caption, just like string.Length.
            entity.offset = match.Index + shift;
            entity.length = visible.Length;
            entities.Add(entity);
            shift += visible.Length - match.Length;
            return visible;
        });
        return (caption, entities.Count == 0 ? null : [.. entities]);
    }

    internal static InputReplyToMessage ForumReply(Message message)
    {
        var reply = new InputReplyToMessage { reply_to_msg_id = message.id };
        if (message.reply_to is MessageReplyHeader header && header.flags.HasFlag(MessageReplyHeader.Flags.forum_topic))
        {
            int topic = header.reply_to_top_id != 0 ? header.reply_to_top_id : header.reply_to_msg_id;
            if (topic > 1 && topic != message.id)
            {
                reply.flags |= InputReplyToMessage.Flags.has_top_msg_id;
                reply.top_msg_id = topic;
            }
        }
        return reply;
    }

    internal static (ChatBase Chat, int MessageId)? DiscussionTarget(Messages_DiscussionMessage discussion)
    {
        // Telegram returns the auto-forwarded root last, in reverse chronological order.
        if (discussion.messages.LastOrDefault() is Message { peer_id: PeerChannel peer } root &&
            discussion.chats.TryGetValue(peer.ID, out var chat) && chat.IsGroup)
            return (chat, root.id);
        return null;
    }

    internal static int SentMessageId(UpdatesBase updates, long randomId)
    {
        if (updates is UpdateShortSentMessage sent)
            return sent.id;
        // A successful RPC can omit the mapping. Treat it as sent with unknown ID.
        return updates.UpdateList?.OfType<UpdateMessageID>().FirstOrDefault(u => u.random_id == randomId)?.id ?? 0;
    }
}
