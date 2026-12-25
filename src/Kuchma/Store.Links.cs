using System.Data;
using Microsoft.Data.Sqlite;
using Serilog;

namespace Kuchma;

internal sealed partial class Store
{
    private void SaveLinks(Post post, string[] links, bool allowReply, SqliteTransaction transaction, bool media)
    {
        for (int index = 0; index < links.Length; index++)
        {
            string url = links[index];
            var (first, repeat) = media
                ? (null, false) : PreviousLinkPosts(post, url, transaction);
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
                Log.Information("Link chat={ChatId} message={MessageId} match={Match} firstSeen={FirstSeen:l} queued={Queued} previousMessage={PreviousMessageId} current={Current:l} reason=exact-url linkIndex={LinkIndex}",
                    post.ChatId, post.MessageId, true, TelegramClient.FirstSeenReference(post.ChatId, first.Value),
                    randomId.HasValue, first.Value, TelegramClient.FirstSeenReference(post.ChatId, post.MessageId), index + 1);
            else
                Log.Debug("New link chat={ChatId} message={MessageId}", post.ChatId, post.MessageId);
        }
    }

    private (int? FirstSeenId, bool IsRepeat) PreviousLinkPosts(Post post, string url, SqliteTransaction transaction)
    {
        using var query = Command("""
            SELECT message_id, album_id FROM links
            WHERE chat_id=$chat AND url=$url AND message_id < $message
              AND NOT EXISTS (SELECT 1 FROM post_items i WHERE i.chat_id=links.chat_id AND i.message_id=links.message_id)
              AND ($album IS NULL OR album_id IS NOT $album)
            ORDER BY message_id
            """, ("$chat", post.ChatId), ("$url", url), ("$message", post.MessageId), ("$album", post.AlbumId));
        query.Transaction = transaction;
        using var rows = query.ExecuteReader();
        if (!rows.Read()) return (null, false);

        int first = rows.GetInt32("message_id");
        long? firstAlbum = rows.IsDBNull("album_id") ? null : rows.GetInt64("album_id");
        while (rows.Read())
            if (firstAlbum is null || rows.IsDBNull("album_id") || rows.GetInt64("album_id") != firstAlbum)
                return (first, true);
        return (first, false);
    }
}
