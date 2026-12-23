namespace Kuchma;

internal sealed record PendingReply(long ChatId, int MessageId, long RandomId, double Score);

internal sealed partial class Store
{
    private bool AlreadyQueued(ImagePost image)
    {
        if (image.AlbumId is null) return false;
        using var query = Command("""
            SELECT 1 FROM images WHERE chat_id=$chat AND album_id=$album AND random_id IS NOT NULL LIMIT 1
            """, ("$chat", image.ChatId), ("$album", image.AlbumId));
        return query.ExecuteScalar() is not null;
    }

    public IReadOnlyList<PendingReply> PendingReplies(long chatId)
    {
        using var query = Command("""
            SELECT message_id, random_id, similarity FROM images
            WHERE chat_id=$chat AND reply_status='pending' ORDER BY message_id
            """, ("$chat", chatId));
        using var rows = query.ExecuteReader();
        var replies = new List<PendingReply>();
        while (rows.Read())
            replies.Add(new(chatId, rows.GetInt32(0), rows.GetInt64(1), rows.GetDouble(2)));
        return replies;
    }

    public void CompleteReply(PendingReply reply, int? sentId)
    {
        // A successful response may omit the assigned message ID. Only null means posting was forbidden.
        using var update = Command("""
            UPDATE images SET reply_status=$status, sent_message_id=$sent
            WHERE chat_id=$chat AND message_id=$message AND random_id=$random
            """, ("$status", sentId is null ? "skipped" : "sent"), ("$sent", sentId is > 0 ? sentId : null),
            ("$chat", reply.ChatId), ("$message", reply.MessageId), ("$random", reply.RandomId));
        update.ExecuteNonQuery();
    }
}
