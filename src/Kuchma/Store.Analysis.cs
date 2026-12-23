namespace Kuchma;

internal sealed partial class Store
{
    public List<AnalysisItem> PendingAnalysis(OllamaSettings settings, string root)
    {
        var pending = new List<AnalysisItem>();
        if (!settings.Enabled) return pending;

        foreach (var chat in settings.AllowedChatIds.Distinct())
        {
            // Reuse completed text within this chat only, including after the original file expired.
            using var reuse = Command("""
                UPDATE images AS target
                SET (description, extracted_text, analysis_status) = (
                    SELECT description, extracted_text, 'done' FROM images old
                    WHERE old.chat_id=target.chat_id AND old.sha256=target.sha256
                      AND old.analysis_status='done' LIMIT 1
                )
                WHERE target.chat_id=$chat AND target.analysis_status='pending'
                  AND EXISTS (SELECT 1 FROM images old WHERE old.chat_id=target.chat_id
                    AND old.sha256=target.sha256 AND old.analysis_status='done')
                """, ("$chat", chat));
            reuse.ExecuteNonQuery();

            // Send identical bytes once. Completing the item updates every pending copy.
            using var select = Command("""
                SELECT id, file_path, sha256, message_id FROM images
                WHERE chat_id=$chat AND analysis_status='pending' AND file_path IS NOT NULL
                ORDER BY id
                """, ("$chat", chat));
            using var rows = select.ExecuteReader();
            var queued = new HashSet<string>();
            while (rows.Read())
            {
                var path = ImagePath(root, chat, rows.GetInt32(3), rows.GetString(1));
                var sha = (byte[])rows[2];
                if (File.Exists(path) && queued.Add(Convert.ToHexString(sha)))
                    pending.Add(new(rows.GetInt64(0), chat, path, sha));
            }
        }
        return pending;
    }

    public void CompleteAnalysis(AnalysisItem item, ImageDescription result)
    {
        using var update = Command("""
            UPDATE images SET analysis_status='done', description=$caption, extracted_text=$text
            WHERE chat_id=$chat AND sha256=$sha AND analysis_status='pending'
            """, ("$chat", item.ChatId), ("$sha", item.Sha256), ("$caption", result.Description),
            ("$text", result.ExtractedText));
        update.ExecuteNonQuery();
    }
}
