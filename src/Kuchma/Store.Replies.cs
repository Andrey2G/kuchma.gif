namespace Kuchma;

internal sealed record PendingReply(long ChatId, int MessageId, long RandomId, double Score, int FirstSeenId,
    bool IsRepeat);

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
            var (first, repeat) = PreviousPosts(rows.GetInt64(0), matching);
            replies.Add(new(chatId, rows.GetInt32(1), rows.GetInt64(2), rows.GetDouble(3), first, repeat));
        }
        return replies;
    }

    // The best match can be a later, byte-identical copy. Look back only for queued replies.
    private (int FirstSeenId, bool IsRepeat) PreviousPosts(long imageId, MatchingSettings matching)
    {
        using var query = Command("""
            SELECT earlier.message_id, earlier.id = post.matched_image_id OR earlier.sha256 = post.sha256,
                   earlier.pdq_hash, post.pdq_hash, earlier.album_id
            FROM images post JOIN images earlier ON earlier.chat_id = post.chat_id
            WHERE post.id = $id AND earlier.message_id < post.message_id
              AND (post.album_id IS NULL OR earlier.album_id IS NOT post.album_id)
              AND (earlier.id = post.matched_image_id OR earlier.sha256 = post.sha256
                   OR (earlier.pdq_quality >= $quality AND post.pdq_quality >= $quality))
            ORDER BY earlier.message_id
            """, ("$id", imageId), ("$quality", matching.MinimumQuality));
        using var rows = query.ExecuteReader();
        int? first = null;
        long? firstAlbum = null;
        while (rows.Read())
        {
            long? album = rows.IsDBNull(4) ? null : rows.GetInt64(4);
            if (album != null && album == firstAlbum) continue;
            if (!rows.GetBoolean(1))
            {
                int distance = ImageMatcher.Distance((byte[])rows[2], (byte[])rows[3]);
                if (ImageMatcher.Similarity(distance) < matching.SimilarityThreshold) continue;
            }
            // A second distinct post is enough to select the repeat video.
            if (first.HasValue) return (first.Value, true);
            first = rows.GetInt32(0);
            firstAlbum = album;
        }
        return (first ?? throw new InvalidDataException("Pending reply has no earlier match."), false);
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
