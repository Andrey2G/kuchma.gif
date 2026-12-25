namespace Kuchma;

internal sealed record ImagePost(long ChatId, int MessageId, long MediaId, long? AlbumId,
    DateTime PostedAt, string RelativePath) : Post(ChatId, MessageId, AlbumId, PostedAt)
{
    public ImagePost(Post post, long mediaId, string relativePath)
        : this(post.ChatId, post.MessageId, mediaId, post.AlbumId, post.PostedAt, relativePath)
    {
        SenderId = post.SenderId;
        Text = post.Text;
    }
}
internal sealed record Match(long Id, int MessageId, double Distance, bool Exact)
{
    public double Score => ImageMatcher.Similarity(Distance);
}

internal sealed partial class Store
{
    public Match? FindBest(ImagePost image, Fingerprint hash, int minimumQuality)
    {
        const string earlier = """
            FROM images WHERE chat_id=$chat AND message_id < $message
            AND ($album IS NULL OR album_id IS NOT $album)
            AND NOT EXISTS (SELECT 1 FROM videos WHERE image_id=images.id)
            """;
        using var exact = Command("SELECT id, message_id " + earlier + " AND sha256=$sha ORDER BY message_id LIMIT 1",
            ("$chat", image.ChatId), ("$message", image.MessageId), ("$album", image.AlbumId), ("$sha", hash.Sha256));
        using (var hit = exact.ExecuteReader())
        {
            if (hit.Read()) return new Match(hit.GetInt64(0), hit.GetInt32(1), 0, true);
        }
        if (hash.Quality < minimumQuality) return null;

        using var candidates = Command("SELECT id, message_id, pdq_hash " + earlier +
            " AND pdq_quality >= $quality ORDER BY message_id", ("$chat", image.ChatId),
            ("$message", image.MessageId), ("$album", image.AlbumId), ("$quality", minimumQuality));
        using var rows = candidates.ExecuteReader();
        Match? best = null;
        while (rows.Read())
        {
            int distance = ImageMatcher.Distance(hash.Pdq, (byte[])rows[2]);
            if (best is null || distance < best.Distance)
                best = new Match(rows.GetInt64(0), rows.GetInt32(1), distance, false);
            if (distance == 0) break;
        }
        return best;
    }

    public void Record(ImagePost image, Fingerprint hash, Match? match, bool allowReply = false, bool analyze = false,
        string[]? links = null, VideoDetails? video = null)
    {
        using var transaction = connection.BeginTransaction();
        long? randomId = allowReply && match != null ? NewReplyId(image, transaction) : null;
        using var insert = Command("""
            INSERT INTO images (chat_id, message_id, media_id, album_id, posted_at, file_path,
                sha256, pdq_hash, pdq_quality, matched_image_id, similarity, reply_status, random_id, analysis_status)
            VALUES ($chat, $message, $media, $album, $posted, $path, $sha, $pdq, $quality, $match, $score, $reply, $random, $analysis)
            ON CONFLICT(chat_id, message_id) DO NOTHING RETURNING id
            """, ("$chat", image.ChatId), ("$message", image.MessageId), ("$media", image.MediaId),
            ("$album", image.AlbumId), ("$posted", image.PostedAt), ("$path", image.RelativePath),
            ("$sha", hash.Sha256), ("$pdq", hash.Pdq), ("$quality", hash.Quality),
            ("$match", match?.Id), ("$score", match?.Score),
            ("$reply", randomId is null ? "skipped" : "pending"), ("$random", randomId),
            ("$analysis", analyze ? "pending" : "skipped"));
        insert.Transaction = transaction;
        if (insert.ExecuteScalar() is long id && video != null)
            SaveVideo(id, video, transaction);
        SaveMessage(image, links, allowReply && match == null, transaction);
        transaction.Commit();
    }
}
