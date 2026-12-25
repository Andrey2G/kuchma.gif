using System.Data;
using Microsoft.Data.Sqlite;

namespace Kuchma;

internal sealed partial class Store
{
    // Open only an existing backup. This command never connects to Telegram or writes data.
    public static int Verify(StorageSettings settings)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = settings.Database, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        db.Open();
        using var query = db.CreateCommand();
        query.CommandText = "PRAGMA quick_check";
        if (query.ExecuteScalar() as string != "ok")
            throw new InvalidDataException("SQLite integrity check failed.");

        query.CommandText = "SELECT chat_id, last_message_id, history_boundary FROM chats ORDER BY chat_id";
        using (var chats = query.ExecuteReader())
            while (chats.Read())
                Console.WriteLine($"Chat {chats.GetInt64("chat_id")}: checkpoint={chats.GetInt32("last_message_id")} " +
                    $"boundary={chats.GetInt32("history_boundary")}");

        // --verify also supports read-only backups created before video processing.
        query.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='videos'";
        var videos = query.ExecuteScalar() != null ? "videos" :
            "(SELECT NULL AS image_id, NULL AS preview_sha256, NULL AS original_path)";
        query.CommandText = $"""
            SELECT chat_id, message_id, file_path, COALESCE(preview_sha256, sha256) AS file_sha256,
                   pdq_hash, pdq_quality, original_path, sha256 AS original_sha256
            FROM images LEFT JOIN {videos} ON image_id=images.id WHERE file_path IS NOT NULL ORDER BY id
            """;
        using var images = query.ExecuteReader();
        int checkedFiles = 0;
        while (images.Read())
        {
            long chatId = images.GetInt64("chat_id");
            int messageId = images.GetInt32("message_id");
            string filePath = images.GetString("file_path");
            var path = ImagePath(settings.Images, chatId, messageId, filePath);
            var actual = ImageMatcher.Compute(path);
            if (!actual.Sha256.SequenceEqual(images.GetFieldValue<byte[]>("file_sha256")) ||
                !actual.Pdq.SequenceEqual(images.GetFieldValue<byte[]>("pdq_hash")) ||
                actual.Quality != images.GetInt32("pdq_quality"))
                throw new InvalidDataException($"Fingerprint mismatch for {filePath}.");
            if (!images.IsDBNull("original_path"))
            {
                string originalPath = images.GetString("original_path");
                var original = ImagePath(settings.Images, chatId, messageId, originalPath, video: true);
                using var input = File.OpenRead(original);
                if (!System.Security.Cryptography.SHA256.HashData(input).SequenceEqual(images.GetFieldValue<byte[]>("original_sha256")))
                    throw new InvalidDataException($"Fingerprint mismatch for {originalPath}.");
            }
            checkedFiles++;
        }
        Console.WriteLine($"SQLite OK. Verified {checkedFiles} retained images and video previews.");
        return checkedFiles;
    }
}
