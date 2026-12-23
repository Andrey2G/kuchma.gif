using System.Text.RegularExpressions;
using Serilog;

namespace Kuchma;

internal sealed partial class Store
{
    internal static string ImagePath(string root, long chat, int message, string relative)
    {
        if (!Regex.IsMatch(relative, $@"\A{chat}/{message}\.(jpg|jpeg|png|webp|bmp)\z"))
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
            SELECT id, chat_id, message_id, file_path FROM images
            WHERE file_path IS NOT NULL AND downloaded_at < $cutoff
                AND analysis_status <> 'pending' AND reply_status <> 'pending'
            """, ("$cutoff", now.AddDays(-settings.RetentionDays).ToString("yyyy-MM-dd HH:mm:ss",
                System.Globalization.CultureInfo.InvariantCulture)));
        var expired = new List<(long Id, string Path)>();
        using (var rows = query.ExecuteReader())
        {
            while (rows.Read())
            {
                var path = ImagePath(settings.Images, rows.GetInt64(1), rows.GetInt32(2), rows.GetString(3));
                expired.Add((rows.GetInt64(0), path));
            }
        }
        int removed = 0;
        foreach (var item in expired)
        {
            try
            {
                File.Delete(item.Path);
                using var update = Command("UPDATE images SET file_path=NULL WHERE id=$id", ("$id", item.Id));
                update.ExecuteNonQuery();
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
