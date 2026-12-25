using System.Data;
using Microsoft.Data.Sqlite;
using Serilog;

namespace Kuchma;

internal sealed record PostMatch(int FirstSeenId, double Score, bool IsRepeat, string Reason);
internal sealed record PostText(string Body, int WordCount, bool Forwarded, long? SourceChatId,
    int? SourceMessageId, PostMatch? Match);

internal sealed partial class Store
{
    public PostMatch? FindText(Post post, TextMatcher text, double threshold)
    {
        // With n and m three-word phrases the Dice score cannot exceed 200 * min(n,m) / (n+m).
        // Round outwards so the index never drops a candidate exactly at the threshold.
        int phrases = text.WordCount - 2;
        double ratio = threshold / (200 - threshold);
        using var query = Command("""
            SELECT message_id, album_id, normalized_text FROM texts
            WHERE chat_id=$chat AND message_id < $message
              AND NOT EXISTS (SELECT 1 FROM post_items i WHERE i.chat_id=texts.chat_id AND i.message_id=texts.message_id)
              AND ($album IS NULL OR album_id IS NOT $album)
              AND word_count BETWEEN $min AND $max
            ORDER BY message_id
            """, ("$chat", post.ChatId), ("$message", post.MessageId), ("$album", post.AlbumId),
            ("$min", Math.Floor(phrases * ratio) + 2), ("$max", Math.Ceiling(phrases / ratio) + 2));
        using var rows = query.ExecuteReader();
        PostMatch? first = null;
        long? firstAlbum = null;
        while (rows.Read())
        {
            long? album = rows.IsDBNull("album_id") ? null : rows.GetInt64("album_id");
            if (album != null && album == firstAlbum) continue;
            string earlier = rows.GetString("normalized_text");
            double score = text.Similarity(earlier, out int shared, out int previousPhrases);
            if (score < threshold) continue;
            // Keep the score of the actual post linked in the reply.
            if (first != null) return first with { IsRepeat = true };
            string reason = text.Body == earlier
                ? $"identical-normalized-text words={text.WordCount}"
                : FormattableString.Invariant($"three-word-phrases shared={shared} currentPhrases={text.WordCount - 2} previousPhrases={previousPhrases} threshold={threshold:0.##}%");
            first = new PostMatch(rows.GetInt32("message_id"), score, false, reason);
            firstAlbum = album;
        }
        return first;
    }

    private void SaveText(Post post, PostText text, bool allowReply, SqliteTransaction transaction)
    {
        var match = text.Match;
        long? randomId = allowReply && match != null ? NewReplyId(post, transaction) : null;
        using var insert = Command("""
            INSERT INTO texts (chat_id, message_id, album_id, posted_at, normalized_text, word_count,
                forwarded, source_chat_id, source_message_id, first_seen_id, similarity, is_repeat, reply_status, random_id)
            VALUES ($chat, $message, $album, $posted, $text, $count, $forwarded, $source, $original,
                $first, $score, $repeat, $status, $random)
            ON CONFLICT(chat_id, message_id) DO NOTHING
            """, ("$chat", post.ChatId), ("$message", post.MessageId), ("$album", post.AlbumId),
            ("$posted", post.PostedAt), ("$text", text.Body), ("$count", text.WordCount),
            ("$forwarded", text.Forwarded), ("$source", text.SourceChatId), ("$original", text.SourceMessageId),
            ("$first", match?.FirstSeenId), ("$score", match?.Score), ("$repeat", match?.IsRepeat ?? false),
            ("$status", randomId == null ? "skipped" : "pending"), ("$random", randomId));
        insert.Transaction = transaction;
        insert.ExecuteNonQuery();
        if (match != null)
            Log.Information("Text chat={ChatId} message={MessageId} match=True similarity={Similarity:0.##}% firstSeen={FirstSeen:l} queued={Queued} previousMessage={PreviousMessageId} current={Current:l} reason={Reason:l}",
                post.ChatId, post.MessageId, match.Score, TelegramClient.FirstSeenReference(post.ChatId, match.FirstSeenId),
                randomId.HasValue, match.FirstSeenId, TelegramClient.FirstSeenReference(post.ChatId, post.MessageId), match.Reason);
        else
            Log.Debug("New text chat={ChatId} message={MessageId} words={Words}", post.ChatId, post.MessageId, text.WordCount);
    }
}
