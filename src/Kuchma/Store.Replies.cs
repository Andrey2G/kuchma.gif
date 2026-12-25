using Microsoft.Data.Sqlite;

namespace Kuchma;

internal sealed record PendingReply(long ChatId, int MessageId, long RandomId, double Score, int FirstSeenId,
    bool IsRepeat, string? Url = null, bool IsVideo = false, bool IsText = false, bool IsAlbum = false)
{
    public bool IsLink => Url != null;
    public string Kind => IsAlbum ? "album" : IsLink ? "link" : IsText ? "text" : IsVideo ? "video" : "image";
    public string ContentKey => IsLink ? $"link:{Url}" : $"{Kind}:{FirstSeenId}";
}

internal enum ReplyAction { Normal, Shame, Suppress }

internal sealed partial class Store
{
    private long? NewReplyId(Post post, SqliteTransaction transaction)
    {
        using var query = Command("""
            SELECT 1 FROM posts WHERE chat_id=$chat AND random_id IS NOT NULL
                AND (message_id=$message OR album_id=$album)
            UNION ALL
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

    // An earlier album may have grown since a failed send. Recheck pending media
    // against complete posts, including replies queued by the old per-file matcher.
    public void RecheckPendingPosts(long chatId, Settings settings)
    {
        using var query = Command("""
            WITH queued(origin,message_id,random_id,earlier) AS (
                SELECT 'posts',message_id,random_id,first_seen_id FROM posts WHERE chat_id=$chat AND reply_status='pending'
                UNION ALL
                SELECT 'images',message_id,random_id,NULL FROM images WHERE chat_id=$chat AND reply_status='pending'
                UNION ALL
                SELECT 'texts',message_id,random_id,first_seen_id FROM texts WHERE chat_id=$chat AND reply_status='pending'
                UNION ALL
                SELECT 'links',message_id,random_id,first_seen_id FROM links WHERE chat_id=$chat AND reply_status='pending'
            )
            SELECT q.origin,q.message_id,q.random_id,m.post_id
            FROM queued q LEFT JOIN post_items m ON m.chat_id=$chat AND m.message_id=q.message_id
            WHERE m.post_id IS NOT NULL OR EXISTS
                (SELECT 1 FROM post_items e WHERE e.chat_id=$chat AND e.message_id=q.earlier)
            """, ("$chat", chatId));
        var pending = new List<(string Origin, int Message, long Random, int? Root)>();
        using (var rows = query.ExecuteReader())
            while (rows.Read())
                pending.Add((rows.GetString(0), rows.GetInt32(1), rows.GetInt64(2),
                    rows.IsDBNull(3) ? null : rows.GetInt32(3)));
        foreach (var item in pending)
        {
            PostMatch? match = null;
            if (item.Root is int rootId)
            {
                var media = new List<PostMedia>();
                var (root, caption, members, _, sent) = ReadPost(new Post(chatId, rootId, null, default), media);
                if (!sent && media.Count == members && (root.AlbumId == null || members > 1) &&
                    (settings.Video.Enabled || media.All(m => m.Video == null)))
                    match = FindPost(root, new(media.ToArray(), caption), settings);
            }

            using var transaction = connection.BeginTransaction();
            if (item.Origin != "posts")
            {
                // Origin comes only from the literals above. Keep the old row as history.
                using var retire = Command($"""
                    UPDATE {item.Origin} SET reply_status='skipped'
                    WHERE chat_id=$chat AND message_id=$message AND random_id=$random
                    """, ("$chat", chatId), ("$message", item.Message), ("$random", item.Random));
                retire.Transaction = transaction;
                retire.ExecuteNonQuery();
            }
            if (item.Root != null)
            {
                using var update = Command("""
                    UPDATE posts SET first_seen_id=$first, similarity=$score, is_repeat=$repeat,
                        reply_status=$status,random_id=$random
                    WHERE chat_id=$chat AND message_id=$root AND reply_status<>'sent'
                    """, ("$first", match?.FirstSeenId), ("$score", match?.Score), ("$repeat", match?.IsRepeat ?? false),
                    ("$status", match == null ? "skipped" : "pending"), ("$random", item.Random),
                    ("$chat", chatId), ("$root", item.Root));
                update.Transaction = transaction;
                update.ExecuteNonQuery();
            }
            using var activity = Command(match == null
                ? "DELETE FROM reply_activity WHERE chat_id=$chat AND message_id=$message AND content_key IS NULL"
                : "UPDATE reply_activity SET message_id=$root WHERE chat_id=$chat AND message_id=$message AND content_key IS NULL",
                ("$root", item.Root), ("$chat", chatId), ("$message", item.Message));
            activity.Transaction = transaction;
            activity.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public IReadOnlyList<PendingReply> PendingReplies(long chatId)
    {
        using var query = Command("""
            SELECT message_id, random_id, similarity, first_seen_id, is_repeat, NULL AS url,
                video_count>0, 0, album_id IS NOT NULL
            FROM posts WHERE chat_id=$chat AND reply_status='pending' AND complete=1
            UNION ALL
            SELECT message_id, random_id, 100.0, first_seen_id, is_repeat, url, 0, 0, 0 FROM links
            WHERE chat_id=$chat AND reply_status='pending'
              AND NOT EXISTS (SELECT 1 FROM post_items i WHERE i.chat_id=$chat AND i.message_id=links.message_id)
            UNION ALL
            SELECT message_id, random_id, similarity, first_seen_id, is_repeat, NULL, 0, 1, 0 FROM texts
            WHERE chat_id=$chat AND reply_status='pending'
              AND NOT EXISTS (SELECT 1 FROM post_items i WHERE i.chat_id=$chat AND i.message_id=texts.message_id)
            ORDER BY message_id
            """, ("$chat", chatId));
        using var rows = query.ExecuteReader();
        var replies = new List<PendingReply>();
        while (rows.Read())
            replies.Add(new(chatId, rows.GetInt32(0), rows.GetInt64(1), rows.GetDouble(2), rows.GetInt32(3),
                rows.GetBoolean(4), rows.IsDBNull(5) ? null : rows.GetString(5), rows.GetBoolean(6),
                rows.GetBoolean(7), rows.GetBoolean(8)));
        return replies;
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
        string table = reply.IsLink ? "links" : reply.IsText ? "texts" : "posts";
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
