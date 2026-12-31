using System.Data;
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
        var hash = new Fingerprint(row.GetFieldValue<byte[]>("sha256"), row.GetFieldValue<byte[]>("pdq_hash"),
            row.GetInt32("pdq_quality"));
        VideoFingerprint? video = row.IsDBNull("duration") ? null :
            new(row.GetDouble("duration"), JsonSerializer.Deserialize<VideoFrame[]>(row.GetString("frames"))!);
        return new(hash, video, row.GetInt32("member_message_id"),
            row.IsDBNull("file_path") ? null : row.GetString("file_path"));
    }

    // Members arriving after a quiet poll extend the same post, even after a restart.
    private (Post Root, string Caption, int Members, long? RandomId, bool Sent) ReadPost(Post root, List<PostMedia> media)
    {
        using var query = Command("""
            SELECT p.message_id AS post_message_id, p.caption, p.posted_at, p.random_id, p.reply_status, p.album_id,
                   m.message_id AS member_message_id, i.sha256, i.pdq_hash, i.pdq_quality, i.file_path, v.duration, v.frames
            FROM posts p JOIN post_items m ON m.chat_id=p.chat_id AND m.post_id=p.message_id
            LEFT JOIN images i ON i.chat_id=m.chat_id AND i.message_id=m.message_id
            LEFT JOIN videos v ON v.image_id=i.id
            WHERE p.chat_id=$chat AND (p.album_id=$album OR ($album IS NULL AND p.message_id=$id))
            ORDER BY m.message_id
            """, ("$chat", root.ChatId), ("$album", root.AlbumId), ("$id", root.MessageId));
        using var rows = query.ExecuteReader();
        if (!rows.Read()) return (root, "", 0, null, false);
        root = root with
        {
            MessageId = rows.GetInt32("post_message_id"),
            PostedAt = rows.GetDateTime("posted_at"),
            AlbumId = rows.IsDBNull("album_id") ? null : rows.GetInt64("album_id")
        };
        string caption = rows.GetString("caption");
        long? random = rows.IsDBNull("random_id") ? null : rows.GetInt64("random_id");
        bool sent = rows.GetString("reply_status") == "sent";
        int members = 0;
        do
        {
            members++;
            if (!rows.IsDBNull("sha256") && rows["pdq_hash"] is byte[] { Length: 32 } && !rows.IsDBNull("pdq_quality"))
                media.Add(ReadMedia(rows));
        } while (rows.Read());
        return (root, caption, members, random, sent);
    }

    public PostMatch? FindPost(Post post, PostContext context, Settings settings)
    {
        double? AlignPhotos(PostMedia current, PostMedia earlier)
        {
            if (current.RelativePath == null || earlier.RelativePath == null) return null;
            try
            {
                string root = settings.Storage.Images;
                var a = ImagePath(root, post.ChatId, current.MessageId, current.RelativePath);
                var b = ImagePath(root, post.ChatId, earlier.MessageId, earlier.RelativePath);
                if (new FileInfo(a).LinkTarget != null || new FileInfo(b).LinkTarget != null) return null;
                return PhotoAlignment.Similarity(a, current.Hash.Sha256, b, earlier.Hash.Sha256);
            }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                // Retention or damage to an old file must not prevent processing a new post.
                Log.Debug("Photo alignment unavailable chat={ChatId} message={MessageId} previousMessage={PreviousMessageId} ({Reason})",
                    post.ChatId, current.MessageId, earlier.MessageId, error.GetType().Name);
                return null;
            }
        }

        int videos = context.Media.Count(m => m.Video != null);
        using var query = Command("""
            SELECT p.message_id AS post_message_id, p.caption, m.message_id AS member_message_id,
                   i.sha256, i.pdq_hash, i.pdq_quality, i.file_path, v.duration, v.frames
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
            int id = rows.GetInt32("post_message_id");
            string caption = rows.GetString("caption");
            var media = new List<PostMedia>(context.Media.Length);
            do
            {
                media.Add(ReadMedia(rows));
                more = rows.Read();
            } while (more && rows.GetInt32("post_message_id") == id);

            var earlier = new PostContext(media.ToArray(), caption);
            var comparison = PostMatcher.Compare(context, earlier, settings.Matching, settings.Video, AlignPhotos);
            if (comparison == null)
                continue;
            if (first != null) return first with { IsRepeat = true };
            first = new PostMatch(id, comparison.Score, false, DescribeMatch(context, earlier, comparison, settings));
        }
        return first;
    }

    private static string DescribeMatch(PostContext current, PostContext earlier, PostComparison comparison, Settings settings)
    {
        string caption = settings.Matching.TextSimilarityThreshold == 0 ? "disabled"
            : current.Caption.Length == 0 ? "both-empty"
            : current.Caption == earlier.Caption ? "identical-normalized-text"
            : FormattableString.Invariant($"{comparison.CaptionScore:0.##}% (three-word phrases, min {settings.Matching.TextSimilarityThreshold:0.##}%)");

        string DescribePair(MediaPair pair)
        {
            bool video = pair.Current.Video != null;
            string type = video ? "video" : "image";
            string ids = $"{pair.Current.MessageId}->{pair.Earlier.MessageId}";
            if (pair.Current.Hash.Sha256.AsSpan().SequenceEqual(pair.Earlier.Hash.Sha256))
                return $"{type} {ids} identical SHA-256 100%";
            if (pair.OriginalPdq is double pdq)
                return FormattableString.Invariant($"image {ids} aligned pixels {pair.Score:0.##}% (min {PhotoAlignment.Threshold(settings.Matching):0.##}%, PDQ {pdq:0.###}%)");
            string method = video ? "sampled frame PDQ" : "PDQ";
            double threshold = video ? settings.Video.SimilarityThreshold : settings.Matching.SimilarityThreshold;
            return FormattableString.Invariant($"{type} {ids} {method} {pair.Score:0.##}% (min {threshold:0.##}%)");
        }
        return $"whole-post caption={caption} pairs=[{string.Join(", ", comparison.Pairs.Select(DescribePair))}]";
    }

    public void RecordPost(IReadOnlyList<PostPart> parts, int checkpoint, Settings settings, bool allowReply)
    {
        var media = new List<PostMedia>(parts.Count);
        var first = parts[0].Message;
        var (root, previousCaption, previousCount, previousRandom, sent) = first.AlbumId == null
            ? (first, "", 0, (long?)null, false) : ReadPost(first, media);
        foreach (var part in parts)
            if (part.File is { } file)
                media.Add(new(file.Hash, file.Video?.Fingerprint, part.Message.MessageId, file.Image.RelativePath));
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
            Log.Information("Post saved chat={ChatId} message={MessageId} images={Images} videos={Videos} match=True similarity={Similarity:0.##}% firstSeen={FirstSeen:l} queued={Queued} previousMessage={PreviousMessageId} current={Current:l} reason={Reason:l}",
                root.ChatId, root.MessageId, images, videos, match.Score,
                TelegramClient.FirstSeenReference(root.ChatId, match.FirstSeenId), randomId.HasValue,
                match.FirstSeenId, TelegramClient.FirstSeenReference(root.ChatId, root.MessageId), match.Reason);
    }
}
