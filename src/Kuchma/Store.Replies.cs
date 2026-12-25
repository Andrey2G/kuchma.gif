using Microsoft.Data.Sqlite;

namespace Kuchma;

internal sealed record PendingReply(long ChatId, int MessageId, long RandomId, double Score, int FirstSeenId,
    bool IsRepeat, string? Url = null, bool IsVideo = false, bool IsText = false)
{
    public bool IsLink => Url != null;
    public string Kind => IsLink ? "link" : IsText ? "text" : IsVideo ? "video" : "image";
    public string ContentKey => IsLink ? $"link:{Url}" : $"{Kind}:{FirstSeenId}";
}

internal enum ReplyAction { Normal, Shame, Suppress }

internal sealed partial class Store
{
    private long? NewReplyId(Post post, SqliteTransaction transaction)
    {
        using var query = Command("""
            SELECT 1 FROM images WHERE chat_id=$chat AND random_id IS NOT NULL
                AND (message_id=$message OR album_id=$album)
            UNION ALL
            SELECT 1 FROM links WHERE chat_id=$chat AND random_id IS NOT NULL
                AND (message_id=$message OR album_id=$album)
            UNION ALL
            SELECT 1 FROM texts WHERE chat_id=$chat AND random_id IS NOT NULL
                AND (message_id=$message OR album_id=$album)
            LIMIT 1
            """, ("$chat", post.ChatId), ("$message", post.MessageId), ("$album", post.AlbumId));
        query.Transaction = transaction;
        if (query.ExecuteScalar() != null) return null;

        // Only queued replies need a sender. NULL keys let several pending posts share a sender.
        if (post.SenderId is long sender)
        {
            using var insert = Command("""
                INSERT INTO reply_activity (chat_id, message_id, sender_id, posted_at)
                VALUES ($chat, $message, $sender, $posted)
                """, ("$chat", post.ChatId), ("$message", post.MessageId),
                ("$sender", sender), ("$posted", post.PostedAt.Ticks));
            insert.Transaction = transaction;
            insert.ExecuteNonQuery();
        }
        return Random.Shared.NextInt64(1, long.MaxValue);
    }

    public IReadOnlyList<PendingReply> PendingReplies(long chatId, MatchingSettings matching)
    {
        using var query = Command("""
            SELECT id, message_id, random_id, similarity, first_seen_id, is_repeat, NULL
            FROM images LEFT JOIN videos ON videos.image_id=images.id
            WHERE chat_id=$chat AND reply_status='pending'
            UNION ALL
            SELECT NULL, message_id, random_id, 100.0, first_seen_id, is_repeat, url FROM links
            WHERE chat_id=$chat AND reply_status='pending'
            UNION ALL
            SELECT NULL, message_id, random_id, similarity, first_seen_id, is_repeat, NULL FROM texts
            WHERE chat_id=$chat AND reply_status='pending'
            ORDER BY message_id
            """, ("$chat", chatId));
        using var rows = query.ExecuteReader();
        var replies = new List<PendingReply>();
        while (rows.Read())
        {
            bool isMedia = !rows.IsDBNull(0);
            string? url = rows.IsDBNull(6) ? null : rows.GetString(6);
            bool isVideo = isMedia && !rows.IsDBNull(4);
            var (first, repeat) = isMedia && !isVideo
                ? PreviousPosts(rows.GetInt64(0), matching)
                : (rows.GetInt32(4), rows.GetBoolean(5));
            replies.Add(new(chatId, rows.GetInt32(1), rows.GetInt64(2), rows.GetDouble(3), first, repeat,
                url, isVideo, IsText: !isMedia && url == null));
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
              AND NOT EXISTS (SELECT 1 FROM videos WHERE image_id=earlier.id)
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

    // Decide just before sending so earlier replies in the same poll count. Use Telegram's
    // post times, so retries and restarts don't restart the window.
    public ReplyAction PrepareReply(PendingReply reply, int cooldownMinutes)
    {
        if (cooldownMinutes == 0) return ReplyAction.Normal;
        using var query = Command("""
            DELETE FROM reply_activity
            WHERE chat_id=$chat AND content_key IS NOT NULL AND posted_at <= (
                SELECT posted_at - $window FROM reply_activity WHERE chat_id=$chat AND message_id=$message
            );
            SELECT previous.warned FROM reply_activity pending
            JOIN reply_activity previous ON previous.chat_id=pending.chat_id
                AND previous.sender_id=pending.sender_id AND previous.content_key=$key
            WHERE pending.chat_id=$chat AND pending.message_id=$message
            """, ("$chat", reply.ChatId), ("$message", reply.MessageId), ("$key", reply.ContentKey),
            ("$window", TimeSpan.FromMinutes(cooldownMinutes).Ticks));
        return query.ExecuteScalar() switch
        {
            null => ReplyAction.Normal,
            0L => ReplyAction.Shame,
            _ => ReplyAction.Suppress
        };
    }

    public void CompleteReply(PendingReply reply, int? sentId, ReplyAction action = ReplyAction.Normal)
    {
        // Zero means Telegram accepted the send without an ID. Null means no reply was sent.
        using var transaction = connection.BeginTransaction();
        string table = reply.IsLink ? "links" : reply.IsText ? "texts" : "images";
        using var update = Command($"""
            UPDATE {table} SET reply_status=$status, sent_message_id=$sent
            WHERE chat_id=$chat AND message_id=$message AND random_id=$random
            """, ("$status", sentId is null ? "skipped" : "sent"), ("$sent", sentId is > 0 ? sentId : null),
            ("$chat", reply.ChatId), ("$message", reply.MessageId), ("$random", reply.RandomId));
        update.Transaction = transaction;
        update.ExecuteNonQuery();

        // A successful send replaces just this sender's last reply for this content.
        // Discard skipped rows without moving the start of an existing cooldown.
        using var activity = Command(sentId.HasValue ? """
            UPDATE OR REPLACE reply_activity SET content_key=$key, warned=$warned
            WHERE chat_id=$chat AND message_id=$message AND content_key IS NULL
            """ : """
            DELETE FROM reply_activity WHERE chat_id=$chat AND message_id=$message AND content_key IS NULL
            """, ("$chat", reply.ChatId), ("$message", reply.MessageId),
            ("$key", reply.ContentKey), ("$warned", action == ReplyAction.Shame));
        activity.Transaction = transaction;
        activity.ExecuteNonQuery();
        transaction.Commit();
    }
}
