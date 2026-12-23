using TL;

namespace Kuchma;

internal sealed partial class TelegramClient
{
    public async Task<int?> ReplyAsync(long chatId, int messageId, long randomId,
        string animationPath, string caption, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var target = chats[chatId];
            if (target.IsChannel)
            {
                var discussion = await AwaitTelegram(client.Messages_GetDiscussionMessage(target, messageId), ct);
                if (DiscussionTarget(discussion) is not { } root)
                    return null;
                (target, messageId) = root;
            }

            var file = await AwaitTelegram(client.UploadFileAsync(animationPath), ct);
            var gif = new InputMediaUploadedDocument(file, "image/gif", new DocumentAttributeAnimated(),
                new DocumentAttributeFilename { file_name = Path.GetFileName(animationPath) });
            var reply = new InputReplyToMessage { reply_to_msg_id = messageId };
            ct.ThrowIfCancellationRequested();
            var updates = await AwaitTelegram(client.Messages_SendMedia(target, gif, caption, randomId, reply), ct);
            return SentMessageId(updates, randomId);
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
