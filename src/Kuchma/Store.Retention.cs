using System.Data;
using System.Text.RegularExpressions;
using Serilog;

namespace Kuchma;

internal sealed partial class Store
{
    internal static string ImagePath(string root, long chat, int message, string relative, bool video = false)
    {
        string formats = video ? "mp4|mov|mkv|webm|avi" : "jpg|jpeg|png|webp|bmp";
        if (!Regex.IsMatch(relative, $@"\A{chat}/{message}\.({formats})\z"))
            throw new InvalidDataException("Unexpected image path in database.");

        string directory = Path.Combine(root, chat.ToString());
        if (new DirectoryInfo(directory).LinkTarget is not null)
            throw new InvalidDataException("Unexpected link in image directory.");
        return Path.Combine(root, relative);
    }

    public void RemoveExpired(StorageSettings settings, DateTime now)
    {
        if (settings.RetentionDays == 0) return;
        using var query = Command("""
            SELECT id, chat_id, message_id, file_path, original_path FROM images LEFT JOIN videos ON image_id=images.id
            WHERE file_path IS NOT NULL AND downloaded_at < $cutoff
                AND analysis_status <> 'pending' AND reply_status <> 'pending'
                  AND NOT EXISTS (SELECT 1 FROM post_items m JOIN posts p ON p.chat_id=m.chat_id AND p.message_id=m.post_id
                      WHERE m.chat_id=images.chat_id AND m.message_id=images.message_id AND p.reply_status='pending')
            """, ("$cutoff", now.AddDays(-settings.RetentionDays).ToString("yyyy-MM-dd HH:mm:ss",
                System.Globalization.CultureInfo.InvariantCulture)));
        var expired = new List<(long Id, string Path, string? Original)>();
        using (var rows = query.ExecuteReader())
        {
            while (rows.Read())
            {
                long chatId = rows.GetInt64("chat_id");
                int messageId = rows.GetInt32("message_id");
                var path = ImagePath(settings.Images, chatId, messageId, rows.GetString("file_path"));
                var original = rows.IsDBNull("original_path") ? null :
                    ImagePath(settings.Images, chatId, messageId, rows.GetString("original_path"), video: true);
                expired.Add((rows.GetInt64("id"), path, original));
            }
        }
        int removed = 0;
        foreach (var item in expired)
        {
            try
            {
                // A concurrent --retry-failed may have requeued the image since the scan.
                using var transaction = connection.BeginTransaction();
                using var update = Command("""
                    UPDATE images SET file_path=NULL WHERE id=$id AND file_path IS NOT NULL
                        AND analysis_status <> 'pending' AND reply_status <> 'pending'
                        AND NOT EXISTS (SELECT 1 FROM post_items m JOIN posts p ON p.chat_id=m.chat_id AND p.message_id=m.post_id
                            WHERE m.chat_id=images.chat_id AND m.message_id=images.message_id AND p.reply_status='pending')
                    """, ("$id", item.Id));
                update.Transaction = transaction;
                if (update.ExecuteNonQuery() == 0) continue;
                if (item.Original != null)
                {
                    File.Delete(item.Original);
                    using var clear = Command("UPDATE videos SET original_path=NULL WHERE image_id=$id", ("$id", item.Id));
                    clear.Transaction = transaction;
                    clear.ExecuteNonQuery();
                }
                File.Delete(item.Path);
                transaction.Commit();
                removed++;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Log.Warning("Could not remove expired image={ImageId} ({ErrorType})", item.Id, error.GetType().Name);
            }
        }
        if (removed > 0)
            Log.Information("Removed {ImageCount} expired images", removed);
    }
}
