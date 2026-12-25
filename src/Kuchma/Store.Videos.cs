using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Kuchma;

internal sealed record VideoDetails(VideoFingerprint Fingerprint, byte[] PreviewSha256, string? OriginalPath);

internal sealed partial class Store
{
    private void SaveVideo(long id, VideoDetails video, SqliteTransaction transaction)
    {
        using var insert = Command("""
            INSERT INTO videos(image_id, duration, frames, preview_sha256, original_path, is_repeat)
            VALUES ($id, $duration, $frames, $preview, $path, 0)
            """, ("$id", id), ("$duration", video.Fingerprint.DurationSeconds),
            ("$frames", JsonSerializer.Serialize(video.Fingerprint.Frames)), ("$preview", video.PreviewSha256),
            ("$path", video.OriginalPath));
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
}
