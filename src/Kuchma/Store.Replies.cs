namespace Kuchma;

internal sealed record PendingReply(long ChatId, int MessageId, long RandomId, double Score, int FirstSeenId);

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

    public IReadOnlyList<PendingReply> PendingReplies(long chatId, MatchingSettings matching)
    {
        using var query = Command("""
            SELECT id, message_id, random_id, similarity FROM images
            WHERE chat_id=$chat AND reply_status='pending' ORDER BY message_id
            """, ("$chat", chatId));
        using var rows = query.ExecuteReader();
        var replies = new List<PendingReply>();
        while (rows.Read())
        {
            var first = FirstSeen(rows.GetInt64(0), matching);
            replies.Add(new(chatId, rows.GetInt32(1), rows.GetInt64(2), rows.GetDouble(3), first));
        }
        return replies;
    }

    // The best match can be a later, byte-identical copy. Look back only for queued replies.
    private int FirstSeen(long imageId, MatchingSettings matching)
    {
        using var query = Command("""
            SELECT earlier.message_id, earlier.id = post.matched_image_id OR earlier.sha256 = post.sha256,
                   earlier.pdq_hash, post.pdq_hash
            FROM images post JOIN images earlier ON earlier.chat_id = post.chat_id
            WHERE post.id = $id AND earlier.message_id < post.message_id
              AND (post.album_id IS NULL OR earlier.album_id IS NOT post.album_id)
              AND (earlier.id = post.matched_image_id OR earlier.sha256 = post.sha256
                   OR (earlier.pdq_quality >= $quality AND post.pdq_quality >= $quality))
            ORDER BY earlier.message_id
            """, ("$id", imageId), ("$quality", matching.MinimumQuality));
        using var rows = query.ExecuteReader();
        while (rows.Read())
        {
            if (rows.GetBoolean(1) ||
                ImageMatcher.Similarity(ImageMatcher.Distance((byte[])rows[2], (byte[])rows[3])) >= matching.SimilarityThreshold)
                return rows.GetInt32(0);
        }
        throw new InvalidDataException("Pending reply has no earlier match.");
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
