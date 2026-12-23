namespace Kuchma;

internal sealed record ImagePost(long ChatId, int MessageId, long MediaId, long? AlbumId, DateTime PostedAt, string RelativePath);

internal sealed partial class Store
{
    public void Record(ImagePost image)
    {
        using var transaction = connection.BeginTransaction();
        using var insert = Command("""
            INSERT INTO images (chat_id, message_id, media_id, album_id, posted_at, file_path)
            VALUES ($chat, $message, $media, $album, $posted, $path)
            ON CONFLICT(chat_id, message_id) DO NOTHING
            """, ("$chat", image.ChatId), ("$message", image.MessageId), ("$media", image.MediaId),
            ("$album", image.AlbumId), ("$posted", image.PostedAt), ("$path", image.RelativePath));
        insert.Transaction = transaction;
        insert.ExecuteNonQuery();
        Advance(image.ChatId, image.MessageId, transaction);
        transaction.Commit();
    }
}
