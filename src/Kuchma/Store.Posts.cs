using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serilog;

namespace Kuchma;

internal sealed record PostPart(Post Message, string Caption, string[] Links, MediaFile? File);

internal sealed partial class Store
{
    private void EnsurePosts()
    {
        using var check = Command("SELECT 1 FROM sqlite_master WHERE type='table' AND name='posts'");
        if (check.ExecuteScalar() != null) return;
        using var transaction = connection.BeginTransaction();
        check.Transaction = transaction;
        if (check.ExecuteScalar() == null)
        {
            // Build an index over existing media without rewriting history or requeuing old replies.
            // A video preview is an image row but contributes only to video_count.
            using var upgrade = Command("""
                CREATE TABLE posts (
                    chat_id INTEGER NOT NULL REFERENCES chats(chat_id),
                    message_id INTEGER NOT NULL,
                    album_id INTEGER,
                    posted_at TEXT NOT NULL,
                    image_count INTEGER NOT NULL,
                    video_count INTEGER NOT NULL,
                    caption TEXT NOT NULL,
                    complete INTEGER NOT NULL,
                    first_seen_id INTEGER,
                    similarity REAL,
                    is_repeat INTEGER NOT NULL DEFAULT 0,
                    reply_status TEXT NOT NULL DEFAULT 'skipped',
                    random_id INTEGER,
                    sent_message_id INTEGER,
                    PRIMARY KEY(chat_id, message_id)
                );
                CREATE UNIQUE INDEX ix_post_album ON posts(chat_id, album_id) WHERE album_id IS NOT NULL;
                CREATE INDEX ix_post_counts ON posts(chat_id, image_count, video_count, message_id) WHERE complete=1;
                CREATE INDEX ix_pending_posts ON posts(chat_id, message_id) WHERE reply_status='pending';
                CREATE TABLE post_items (
                    chat_id INTEGER NOT NULL,
                    message_id INTEGER NOT NULL,
                    post_id INTEGER NOT NULL,
                    PRIMARY KEY(chat_id, message_id),
                    FOREIGN KEY(chat_id, post_id) REFERENCES posts(chat_id, message_id) DEFERRABLE INITIALLY DEFERRED
                );
                CREATE INDEX ix_post_items ON post_items(chat_id, post_id, message_id);

                WITH members AS (
                    SELECT chat_id, message_id, album_id FROM images
                    UNION SELECT chat_id, message_id, album_id FROM texts WHERE album_id IS NOT NULL
                    UNION SELECT chat_id, message_id, album_id FROM links WHERE album_id IS NOT NULL
                )
                INSERT INTO post_items(chat_id, message_id, post_id)
                SELECT chat_id, message_id, CASE WHEN album_id IS NULL THEN message_id
                    ELSE MIN(message_id) OVER (PARTITION BY chat_id, album_id) END
                FROM members;

                INSERT INTO posts(chat_id, message_id, album_id, posted_at, image_count, video_count, caption, complete)
                SELECT m.chat_id, m.post_id, MAX(COALESCE(i.album_id,t.album_id,l.album_id)),
                       MIN(COALESCE(i.posted_at,t.posted_at,l.posted_at)),
                       COUNT(i.id)-COUNT(v.image_id), COUNT(v.image_id),
                       COALESCE(group_concat(t.normalized_text,' ' ORDER BY m.message_id),''),
                       COUNT(*)=COUNT(i.id) AND COUNT(i.sha256)=COUNT(*) AND COUNT(i.pdq_quality)=COUNT(*)
                           AND MIN(length(i.pdq_hash)=32)=1 AND COUNT(i.pdq_hash)=COUNT(*)
                           AND (MAX(i.album_id) IS NULL OR COUNT(*)>1)
                FROM post_items m
                LEFT JOIN images i ON i.chat_id=m.chat_id AND i.message_id=m.message_id
                LEFT JOIN videos v ON v.image_id=i.id
                LEFT JOIN texts t ON t.chat_id=m.chat_id AND t.message_id=m.message_id
                LEFT JOIN (SELECT chat_id,message_id,album_id,posted_at FROM links
                           WHERE album_id IS NOT NULL GROUP BY chat_id,message_id) l
                    ON l.chat_id=m.chat_id AND l.message_id=m.message_id
                GROUP BY m.chat_id,m.post_id;
                """);
            upgrade.Transaction = transaction;
            upgrade.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public bool HasAlbumItem(long chatId, long albumId, int messageId)
    {
        using var query = Command("""
            SELECT 1 FROM post_items m JOIN posts p ON p.chat_id=m.chat_id AND p.message_id=m.post_id
            WHERE m.chat_id=$chat AND m.message_id=$message AND p.album_id=$album
            """, ("$chat", chatId), ("$album", albumId), ("$message", messageId));
        return query.ExecuteScalar() != null;
    }

    private static PostMedia ReadMedia(SqliteDataReader row)
    {
        var hash = new Fingerprint((byte[])row[2], (byte[])row[3], row.GetInt32(4));
        VideoFingerprint? video = row.IsDBNull(5) ? null :
            new(row.GetDouble(5), JsonSerializer.Deserialize<VideoFrame[]>(row.GetString(6))!);
        return new(hash, video);
    }

    // Members arriving after a quiet poll extend the same post, even after a restart.
    private (Post Root, string Caption, int Members, long? RandomId, bool Sent) ReadPost(Post root, List<PostMedia> media)
    {
        using var query = Command("""
            SELECT p.message_id,p.caption,i.sha256,i.pdq_hash,i.pdq_quality,v.duration,v.frames,
                   p.posted_at,p.random_id,p.reply_status,p.album_id
            FROM posts p JOIN post_items m ON m.chat_id=p.chat_id AND m.post_id=p.message_id
            LEFT JOIN images i ON i.chat_id=m.chat_id AND i.message_id=m.message_id
            LEFT JOIN videos v ON v.image_id=i.id
            WHERE p.chat_id=$chat AND (p.album_id=$album OR ($album IS NULL AND p.message_id=$id))
            ORDER BY m.message_id
            """, ("$chat", root.ChatId), ("$album", root.AlbumId), ("$id", root.MessageId));
        using var rows = query.ExecuteReader();
        if (!rows.Read()) return (root, "", 0, null, false);
        root = root with { MessageId = rows.GetInt32(0), PostedAt = rows.GetDateTime(7),
            AlbumId = rows.IsDBNull(10) ? null : rows.GetInt64(10) };
        string caption = rows.GetString(1);
        long? random = rows.IsDBNull(8) ? null : rows.GetInt64(8);
        bool sent = rows.GetString(9) == "sent";
        int members = 0;
        do
        {
            members++;
            if (!rows.IsDBNull(2) && rows[3] is byte[] { Length: 32 } && !rows.IsDBNull(4)) media.Add(ReadMedia(rows));
        } while (rows.Read());
        return (root, caption, members, random, sent);
    }

    public PostMatch? FindPost(Post post, PostContext context, Settings settings)
    {
        int videos = context.Media.Count(m => m.Video != null);
        using var query = Command("""
            SELECT p.message_id, p.caption, i.sha256, i.pdq_hash, i.pdq_quality, v.duration, v.frames
            FROM posts p
            JOIN post_items m ON m.chat_id=p.chat_id AND m.post_id=p.message_id
            JOIN images i ON i.chat_id=m.chat_id AND i.message_id=m.message_id
            LEFT JOIN videos v ON v.image_id=i.id
            WHERE p.chat_id=$chat AND p.message_id<$message AND p.complete=1
              AND p.image_count=$photos AND p.video_count=$videos
              AND ($album IS NULL OR p.album_id IS NOT $album)
            ORDER BY p.message_id, m.message_id
            """, ("$chat", post.ChatId), ("$message", post.MessageId), ("$album", post.AlbumId),
            ("$photos", context.Media.Length - videos), ("$videos", videos));
        using var rows = query.ExecuteReader();
        PostMatch? first = null;
        bool more = rows.Read();
        while (more)
        {
            int id = rows.GetInt32(0);
            string caption = rows.GetString(1);
            var media = new List<PostMedia>(context.Media.Length);
            do
            {
                media.Add(ReadMedia(rows));
                more = rows.Read();
            } while (more && rows.GetInt32(0) == id);

            var earlier = new PostContext(media.ToArray(), caption);
            if (PostMatcher.Similarity(context, earlier, settings.Matching, settings.Video) is not double score)
                continue;
            if (first != null) return first with { IsRepeat = true };
            first = new PostMatch(id, score, false);
        }
        return first;
    }

    public void RecordPost(IReadOnlyList<PostPart> parts, int checkpoint, Settings settings, bool allowReply)
    {
        var media = new List<PostMedia>(parts.Count);
        var first = parts[0].Message;
        var (root, previousCaption, previousCount, previousRandom, sent) = first.AlbumId == null
            ? (first, "", 0, (long?)null, false) : ReadPost(first, media);
        foreach (var part in parts)
            if (part.File is { } file) media.Add(new(file.Hash, file.Video?.Fingerprint));
        int videos = media.Count(m => m.Video != null), images = media.Count - videos;
        bool complete = media.Count == previousCount + parts.Count && (root.AlbumId == null || media.Count > 1);
        string caption = string.Join(' ', parts.Select(p => p.Caption).Prepend(previousCaption).Where(s => s.Length > 0));
        var match = complete ? FindPost(root, new(media.ToArray(), caption), settings) : null;
        using var transaction = connection.BeginTransaction();
        long? randomId = !sent && allowReply && match != null ? previousRandom ?? NewReplyId(root, transaction) : null;
        if (!sent && previousRandom != null && randomId == null)
        {
            using var clear = Command("DELETE FROM reply_activity WHERE chat_id=$chat AND message_id=$message AND content_key IS NULL",
                ("$chat", root.ChatId), ("$message", root.MessageId));
            clear.Transaction = transaction;
            clear.ExecuteNonQuery();
        }
        using var insert = Command("""
            INSERT INTO posts(chat_id, message_id, album_id, posted_at, image_count, video_count, caption,
                complete, first_seen_id, similarity, is_repeat, reply_status, random_id)
            VALUES ($chat,$message,$album,$posted,$images,$videos,$caption,$complete,$first,$score,$repeat,$status,$random)
            ON CONFLICT(chat_id,message_id) DO UPDATE SET
                image_count=$images, video_count=$videos, caption=$caption, complete=$complete,
                first_seen_id=$first, similarity=$score, is_repeat=$repeat, reply_status=$status, random_id=$random
            """, ("$chat", root.ChatId), ("$message", root.MessageId), ("$album", root.AlbumId),
            ("$posted", root.PostedAt), ("$images", images), ("$videos", videos), ("$caption", caption),
            ("$complete", complete), ("$first", match?.FirstSeenId), ("$score", match?.Score),
            ("$repeat", match?.IsRepeat ?? false), ("$status", sent ? "sent" : randomId == null ? "skipped" : "pending"),
            ("$random", sent ? previousRandom : randomId));
        insert.Transaction = transaction;
        insert.ExecuteNonQuery();
        foreach (var part in parts)
        {
            using var member = Command("INSERT INTO post_items(chat_id,message_id,post_id) VALUES ($chat,$id,$post)",
                ("$chat", root.ChatId), ("$id", part.Message.MessageId), ("$post", root.MessageId));
            member.Transaction = transaction;
            member.ExecuteNonQuery();
            if (part.File != null) SaveMedia(part.File, transaction);
            SaveContent(part.Message, part.Links, false, transaction, media: true);
        }
        Advance(root.ChatId, checkpoint, transaction);
        transaction.Commit();
        if (match == null)
            Log.Information("Post saved chat={ChatId} message={MessageId} images={Images} videos={Videos} match=False complete={Complete}",
                root.ChatId, root.MessageId, images, videos, complete);
        else
            Log.Information("Post saved chat={ChatId} message={MessageId} images={Images} videos={Videos} match=True similarity={Similarity:0.##}% firstSeen={FirstSeen:l} queued={Queued}",
                root.ChatId, root.MessageId, images, videos, match.Score,
                TelegramClient.FirstSeenReference(root.ChatId, match.FirstSeenId), randomId.HasValue);
    }
}
