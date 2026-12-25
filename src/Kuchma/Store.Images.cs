using Microsoft.Data.Sqlite;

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
internal sealed record MediaFile(ImagePost Image, Fingerprint Hash, bool Analyze, VideoDetails? Video = null);

internal sealed partial class Store
{
    // The enclosing post owns matching and replies. Individual files still own their analysis.
    private void SaveMedia(MediaFile file, SqliteTransaction transaction)
    {
        var image = file.Image;
        var hash = file.Hash;
        using var insert = Command("""
            INSERT INTO images (chat_id, message_id, media_id, album_id, posted_at, file_path,
                sha256, pdq_hash, pdq_quality, analysis_status)
            VALUES ($chat, $message, $media, $album, $posted, $path, $sha, $pdq, $quality, $analysis)
            RETURNING id
            """, ("$chat", image.ChatId), ("$message", image.MessageId), ("$media", image.MediaId),
            ("$album", image.AlbumId), ("$posted", image.PostedAt), ("$path", image.RelativePath),
            ("$sha", hash.Sha256), ("$pdq", hash.Pdq), ("$quality", hash.Quality),
            ("$analysis", file.Analyze ? "pending" : "skipped"));
        insert.Transaction = transaction;
        if (insert.ExecuteScalar() is long id && file.Video != null)
            SaveVideo(id, file.Video, transaction);
    }
}
