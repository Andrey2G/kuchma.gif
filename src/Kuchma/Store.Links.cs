using Microsoft.Data.Sqlite;
using Serilog;

namespace Kuchma;

internal sealed partial class Store
{
    public void RecordLinks(Post post, string[] links, bool allowReply)
    {
        using var transaction = connection.BeginTransaction();
        SaveLinks(post, links, allowReply, transaction);
        Advance(post.ChatId, post.MessageId, transaction);
        transaction.Commit();
    }

    // Image captions use the image transaction so the checkpoint covers the entire message.
    private void SaveLinks(Post post, string[] links, bool allowReply, SqliteTransaction transaction)
    {
        foreach (string url in links)
        {
            var (first, repeat) = PreviousLinkPosts(post, url, transaction);
            long? randomId = allowReply && first.HasValue ? NewReplyId(post, transaction) : null;
            if (randomId.HasValue) allowReply = false;

            using var insert = Command("""
                INSERT INTO links (chat_id, message_id, url, album_id, posted_at, first_seen_id,
                                   is_repeat, reply_status, random_id)
                VALUES ($chat, $message, $url, $album, $posted, $first, $repeat, $status, $random)
                ON CONFLICT(chat_id, url, message_id) DO NOTHING
                """, ("$chat", post.ChatId), ("$message", post.MessageId), ("$url", url),
                ("$album", post.AlbumId), ("$posted", post.PostedAt), ("$first", first), ("$repeat", repeat),
                ("$status", randomId.HasValue ? "pending" : "skipped"), ("$random", randomId));
            insert.Transaction = transaction;
            insert.ExecuteNonQuery();
            if (first.HasValue)
                Log.Information("Link chat={ChatId} message={MessageId} match={Match} firstSeen={FirstSeen:l} queued={Queued}",
                    post.ChatId, post.MessageId, true, TelegramClient.FirstSeenReference(post.ChatId, first.Value), randomId.HasValue);
            else
                Log.Debug("New link chat={ChatId} message={MessageId}", post.ChatId, post.MessageId);
        }
    }

    private (int? FirstSeenId, bool IsRepeat) PreviousLinkPosts(Post post, string url, SqliteTransaction transaction)
    {
        using var query = Command("""
            SELECT message_id, album_id FROM links
            WHERE chat_id=$chat AND url=$url AND message_id < $message
              AND ($album IS NULL OR album_id IS NOT $album)
            ORDER BY message_id
            """, ("$chat", post.ChatId), ("$url", url), ("$message", post.MessageId), ("$album", post.AlbumId));
        query.Transaction = transaction;
        using var rows = query.ExecuteReader();
        if (!rows.Read()) return (null, false);

        int first = rows.GetInt32(0);
        long? firstAlbum = rows.IsDBNull(1) ? null : rows.GetInt64(1);
        while (rows.Read())
            if (firstAlbum is null || rows.IsDBNull(1) || rows.GetInt64(1) != firstAlbum)
                return (first, true);
        return (first, false);
    }
}
