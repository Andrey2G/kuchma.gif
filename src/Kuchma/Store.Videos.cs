using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Kuchma;

internal sealed record VideoDetails(VideoFingerprint Fingerprint, byte[] PreviewSha256, string? OriginalPath,
    int? FirstSeenId, bool IsRepeat);

internal sealed partial class Store
{
    private void SaveVideo(long id, VideoDetails video, SqliteTransaction transaction)
    {
        using var insert = Command("""
            INSERT INTO videos(image_id, duration, frames, preview_sha256, original_path, first_seen_id, is_repeat)
            VALUES ($id, $duration, $frames, $preview, $path, $first, $repeat)
            """, ("$id", id), ("$duration", video.Fingerprint.DurationSeconds),
            ("$frames", JsonSerializer.Serialize(video.Fingerprint.Frames)), ("$preview", video.PreviewSha256),
            ("$path", video.OriginalPath), ("$first", video.FirstSeenId), ("$repeat", video.IsRepeat));
        insert.Transaction = transaction;
        insert.ExecuteNonQuery();
    }

    // Identical uploads can reuse their preview and frame hashes without running FFmpeg.
    public VideoFingerprint? CopyVideoPreview(ImagePost post, byte[] sha, string root, string destination)
    {
        using var query = Command("""
            SELECT message_id, file_path, duration, frames, preview_sha256 FROM images JOIN videos ON image_id=images.id
            WHERE chat_id=$chat AND sha256=$sha AND message_id < $message AND file_path IS NOT NULL
            ORDER BY message_id DESC LIMIT 1
            """, ("$chat", post.ChatId), ("$sha", sha), ("$message", post.MessageId));
        using var row = query.ExecuteReader();
        if (!row.Read()) return null;
        var path = ImagePath(root, post.ChatId, row.GetInt32(0), row.GetString(1));
        if (!File.Exists(path)) return null;
        using var preview = File.OpenRead(path);
        if (!SHA256.HashData(preview).AsSpan().SequenceEqual((byte[])row[4])) return null;
        preview.Position = 0;
        using var output = File.Create(destination);
        preview.CopyTo(output);
        return new(row.GetDouble(2), JsonSerializer.Deserialize<VideoFrame[]>(row.GetString(3))!);
    }

    public (Match? Best, int? FirstSeenId, bool IsRepeat) FindVideo(
        ImagePost post, byte[] sha, VideoFingerprint video, double threshold, int minimumQuality)
    {
        using var query = Command("""
            SELECT id, message_id, album_id, sha256=$sha, frames
            FROM images JOIN videos ON image_id=images.id
            WHERE chat_id=$chat AND message_id < $message AND ($album IS NULL OR album_id IS NOT $album)
                AND (sha256=$sha OR duration BETWEEN $duration * 0.95 AND $duration / 0.95)
            ORDER BY message_id
            """, ("$chat", post.ChatId), ("$message", post.MessageId), ("$album", post.AlbumId),
            ("$sha", sha), ("$duration", video.DurationSeconds));
        using var rows = query.ExecuteReader();
        Match? best = null;
        int? first = null;
        long? firstAlbum = null;
        bool repeat = false;
        while (rows.Read())
        {
            bool exact = rows.GetBoolean(3);
            double? distance = exact ? 0 : VideoMatcher.Distance(video.Frames,
                JsonSerializer.Deserialize<VideoFrame[]>(rows.GetString(4))!, minimumQuality);
            if (distance is null || ImageMatcher.Similarity(distance.Value) < threshold) continue;
            int message = rows.GetInt32(1);
            long? album = rows.IsDBNull(2) ? null : rows.GetInt64(2);
            if (first == null)
            {
                first = message;
                firstAlbum = album;
            }
            else if (album == null || album != firstAlbum) repeat = true;

            if (best == null || distance < best.Distance || (exact && !best.Exact))
                best = new(rows.GetInt64(0), message, distance.Value, exact);
            if (repeat && best.Exact) break;
        }
        return (best, first, repeat);
    }
}
