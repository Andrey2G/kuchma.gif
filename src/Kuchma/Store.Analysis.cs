using System.Data;

namespace Kuchma;

internal sealed partial class Store
{
    private const string RepetitionMarker = "issue=" + OllamaText.RepetitionIssue;

    public List<AnalysisItem> PendingAnalysis(Settings settings)
    {
        var pending = new List<AnalysisItem>();
        if (!settings.Ollama.Enabled) return pending;
        bool videos = settings.Video.Enabled && settings.Video.AnalyzeWithOllama;

        foreach (var chat in settings.Telegram.Chats)
        {
            // Reuse completed text within this chat only, including after the original file expired.
            using var reuse = Command("""
                UPDATE images AS target
                SET (description, extracted_text, analysis_status, analysis_failures, analysis_last_error) = (
                    SELECT description, extracted_text, 'done', 0, NULL FROM images old
                    WHERE old.chat_id=target.chat_id AND old.sha256=target.sha256
                      AND old.analysis_status='done' LIMIT 1
                )
                WHERE target.chat_id=$chat AND target.analysis_status='pending'
                  AND ($videos OR NOT EXISTS (SELECT 1 FROM videos WHERE image_id=target.id))
                  AND EXISTS (SELECT 1 FROM images old WHERE old.chat_id=target.chat_id
                    AND old.sha256=target.sha256 AND old.analysis_status='done')
                """, ("$chat", chat), ("$videos", videos));
            reuse.ExecuteNonQuery();

            // Send identical bytes once. Completing the item updates every pending copy.
            using var select = Command("""
                SELECT id, file_path, sha256, message_id, analysis_failures, image_id IS NOT NULL AS is_video,
                       instr(COALESCE(analysis_last_error, ''), $repetition) > 0 AS after_repetition
                FROM images LEFT JOIN videos ON image_id=images.id
                WHERE chat_id=$chat AND analysis_status='pending' AND file_path IS NOT NULL
                  AND ($videos OR image_id IS NULL)
                ORDER BY id
                """, ("$chat", chat), ("$videos", videos), ("$repetition", RepetitionMarker));
            using var rows = select.ExecuteReader();
            var queued = new HashSet<string>();
            while (rows.Read())
            {
                var path = ImagePath(settings.Storage.Images, chat, rows.GetInt32("message_id"), rows.GetString("file_path"));
                var sha = rows.GetFieldValue<byte[]>("sha256");
                if (File.Exists(path) && queued.Add(Convert.ToHexString(sha)))
                    pending.Add(new(rows.GetInt64("id"), chat, path, sha, rows.GetInt64("analysis_failures"),
                        rows.GetBoolean("is_video"), rows.GetBoolean("after_repetition")));
            }
        }
        return pending;
    }

    public void CompleteAnalysis(AnalysisItem item, ImageDescription result)
    {
        using var update = Command("""
            UPDATE images SET analysis_status='done', analysis_failures=0, analysis_last_error=NULL,
                description=$caption, extracted_text=$text
            WHERE chat_id=$chat AND sha256=$sha AND analysis_status='pending'
            """, ("$chat", item.ChatId), ("$sha", item.Sha256), ("$caption", result.Description),
            ("$text", result.ExtractedText));
        update.ExecuteNonQuery();
    }

    public void FailAnalysis(AnalysisItem item, string reason, int maxRetries)
    {
        // One request can cover multiple copies, each with its own retry history.
        using var update = Command("""
            UPDATE images SET analysis_failures=analysis_failures+1, analysis_last_error=$reason,
                analysis_status=CASE WHEN analysis_failures >= $retries THEN 'failed' ELSE 'pending' END
            WHERE chat_id=$chat AND sha256=$sha AND analysis_status='pending'
            """, ("$chat", item.ChatId), ("$sha", item.Sha256), ("$reason", reason), ("$retries", maxRetries));
        update.ExecuteNonQuery();
    }

    public (int Queued, int Missing) RetryFailed(Settings settings, long? imageId = null)
    {
        int queued = 0, missing = 0;
        using var transaction = connection.BeginTransaction();
        foreach (var chat in settings.Telegram.Chats)
        {
            using var query = Command("""
                SELECT id, message_id, file_path FROM images
                WHERE chat_id=$chat AND analysis_status='failed' AND ($id IS NULL OR id=$id)
                """, ("$chat", chat), ("$id", imageId));
            query.Transaction = transaction;
            var ids = new List<long>();
            using (var rows = query.ExecuteReader())
                while (rows.Read())
                {
                    if (rows.IsDBNull("file_path") || !File.Exists(ImagePath(settings.Storage.Images, chat,
                            rows.GetInt32("message_id"), rows.GetString("file_path"))))
                        missing++;
                    else
                        ids.Add(rows.GetInt64("id"));
                }

            foreach (var id in ids)
            {
                // Reset the attempt budget but remember when the detailed prompt caused a loop.
                using var update = Command("""
                    UPDATE images SET analysis_status='pending', analysis_failures=0,
                        analysis_last_error=CASE WHEN instr(analysis_last_error, $repetition) > 0 THEN $repetition END
                    WHERE id=$id AND analysis_status='failed'
                    """, ("$id", id), ("$repetition", RepetitionMarker));
                update.Transaction = transaction;
                queued += update.ExecuteNonQuery();
            }
        }
        transaction.Commit();
        return (queued, missing);
    }
}
