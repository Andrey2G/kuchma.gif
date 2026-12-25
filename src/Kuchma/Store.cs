using System.Data;
using Microsoft.Data.Sqlite;

namespace Kuchma;

internal sealed record Checkpoint(int LastId, int Boundary);
internal record Post(long ChatId, int MessageId, long? AlbumId, DateTime PostedAt)
{
    public long? SenderId { get; init; }
    public PostText? Text { get; init; }
}

internal sealed partial class Store : IDisposable
{
    private readonly SqliteConnection connection;

    public Store(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false, ForeignKeys = true
        }.ToString());
        connection.Open();
        using var schema = Command("""
            CREATE TABLE IF NOT EXISTS chats (
                chat_id INTEGER PRIMARY KEY,
                title TEXT NOT NULL,
                last_message_id INTEGER NOT NULL,
                history_boundary INTEGER NOT NULL,
                updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
            );
            CREATE TABLE IF NOT EXISTS images (
                id INTEGER PRIMARY KEY,
                chat_id INTEGER NOT NULL REFERENCES chats(chat_id),
                message_id INTEGER NOT NULL,
                media_id INTEGER NOT NULL,
                album_id INTEGER,
                posted_at TEXT NOT NULL,
                downloaded_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
                file_path TEXT,
                sha256 BLOB,
                pdq_hash BLOB,
                pdq_quality INTEGER,
                matched_image_id INTEGER REFERENCES images(id),
                similarity REAL,
                reply_status TEXT NOT NULL DEFAULT 'skipped',
                random_id INTEGER,
                sent_message_id INTEGER,
                analysis_status TEXT NOT NULL DEFAULT 'skipped',
                analysis_failures INTEGER NOT NULL DEFAULT 0,
                analysis_last_error TEXT,
                description TEXT,
                extracted_text TEXT,
                UNIQUE(chat_id, message_id)
            );
            CREATE INDEX IF NOT EXISTS ix_hash ON images(chat_id, sha256);
            CREATE UNIQUE INDEX IF NOT EXISTS ix_album_reply
                ON images(chat_id, album_id) WHERE random_id IS NOT NULL AND album_id IS NOT NULL;
            -- A video uses its JPEG preview as the image row for analysis, replies and retention.
            CREATE TABLE IF NOT EXISTS videos (
                image_id INTEGER PRIMARY KEY REFERENCES images(id),
                duration REAL NOT NULL,
                frames TEXT NOT NULL,
                preview_sha256 BLOB NOT NULL,
                original_path TEXT,
                first_seen_id INTEGER,
                is_repeat INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS links (
                chat_id INTEGER NOT NULL REFERENCES chats(chat_id),
                message_id INTEGER NOT NULL,
                url TEXT NOT NULL COLLATE BINARY,
                album_id INTEGER,
                posted_at TEXT NOT NULL,
                first_seen_id INTEGER,
                is_repeat INTEGER NOT NULL,
                reply_status TEXT NOT NULL DEFAULT 'skipped',
                random_id INTEGER,
                sent_message_id INTEGER,
                PRIMARY KEY(chat_id, url, message_id)
            );
            CREATE UNIQUE INDEX IF NOT EXISTS ix_link_reply
                ON links(chat_id, message_id) WHERE random_id IS NOT NULL;
            CREATE UNIQUE INDEX IF NOT EXISTS ix_link_album_reply
                ON links(chat_id, album_id) WHERE random_id IS NOT NULL AND album_id IS NOT NULL;
            CREATE INDEX IF NOT EXISTS ix_pending_links
                ON links(chat_id, message_id) WHERE reply_status='pending';
            CREATE TABLE IF NOT EXISTS texts (
                chat_id INTEGER NOT NULL REFERENCES chats(chat_id),
                message_id INTEGER NOT NULL,
                album_id INTEGER,
                posted_at TEXT NOT NULL,
                normalized_text TEXT NOT NULL,
                word_count INTEGER NOT NULL,
                forwarded INTEGER NOT NULL,
                source_chat_id INTEGER,
                source_message_id INTEGER,
                first_seen_id INTEGER,
                similarity REAL,
                is_repeat INTEGER NOT NULL,
                reply_status TEXT NOT NULL DEFAULT 'skipped',
                random_id INTEGER,
                sent_message_id INTEGER,
                PRIMARY KEY(chat_id, message_id)
            );
            CREATE INDEX IF NOT EXISTS ix_text_length ON texts(chat_id, word_count);
            CREATE UNIQUE INDEX IF NOT EXISTS ix_text_album_reply
                ON texts(chat_id, album_id) WHERE random_id IS NOT NULL AND album_id IS NOT NULL;
            CREATE INDEX IF NOT EXISTS ix_pending_texts
                ON texts(chat_id, message_id) WHERE reply_status='pending';
            CREATE TABLE IF NOT EXISTS reply_activity (
                chat_id INTEGER NOT NULL REFERENCES chats(chat_id),
                message_id INTEGER NOT NULL,
                sender_id INTEGER NOT NULL,
                posted_at INTEGER NOT NULL,
                content_key TEXT,
                warned INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY(chat_id, message_id),
                UNIQUE(chat_id, sender_id, content_key)
            );
            CREATE INDEX IF NOT EXISTS ix_activity_expiry
                ON reply_activity(chat_id, posted_at) WHERE content_key IS NOT NULL;
            """);
        schema.ExecuteNonQuery();
        EnsureAnalysisColumns();
        EnsurePosts();
    }

    private void EnsureAnalysisColumns()
    {
        // Older databases have a status but no retry history. Upgrade them in place.
        using var check = Command("SELECT 1 FROM pragma_table_info('images') WHERE name='analysis_failures'");
        if (check.ExecuteScalar() != null) return;

        using var transaction = connection.BeginTransaction();
        check.Transaction = transaction;
        if (check.ExecuteScalar() is null)
        {
            using var upgrade = Command("""
                ALTER TABLE images ADD COLUMN analysis_failures INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE images ADD COLUMN analysis_last_error TEXT;
                """);
            upgrade.Transaction = transaction;
            upgrade.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private SqliteCommand Command(string sql, params (string, object?)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    public Checkpoint? ReadCheckpoint(long chatId)
    {
        using var query = Command("SELECT last_message_id, history_boundary FROM chats WHERE chat_id=$chat",
            ("$chat", chatId));
        using var reader = query.ExecuteReader();
        return reader.Read() ? new(reader.GetInt32("last_message_id"), reader.GetInt32("history_boundary")) : null;
    }

    public Checkpoint BeginChat(long chatId, string title, int boundary, bool backfill)
    {
        int start = backfill ? 0 : boundary;
        using var insert = Command("""
            INSERT INTO chats (chat_id, title, last_message_id, history_boundary)
            VALUES ($chat, $title, $start, $boundary)
            """, ("$chat", chatId), ("$title", title), ("$start", start), ("$boundary", boundary));
        insert.ExecuteNonQuery();
        return new(start, boundary);
    }

    public void RecordMessage(Post post, string[] links, bool allowReply, int? checkpoint = null)
    {
        using var transaction = connection.BeginTransaction();
        SaveContent(post, links, allowReply, transaction);
        Advance(post.ChatId, checkpoint ?? post.MessageId, transaction);
        transaction.Commit();
    }

    private void SaveContent(Post post, string[] links, bool allowReply, SqliteTransaction transaction, bool media = false)
    {
        if (post.Text is { } text)
            SaveText(post, text, allowReply, transaction);
        if (links.Length > 0)
            SaveLinks(post, links, allowReply && post.Text?.Match == null, transaction, media);
    }

    public void Advance(long chatId, int id, SqliteTransaction? transaction = null)
    {
        using var update = Command("""
            UPDATE chats SET last_message_id=$id, updated_at=CURRENT_TIMESTAMP
            WHERE chat_id=$chat AND last_message_id < $id
            """, ("$chat", chatId), ("$id", id));
        update.Transaction = transaction;
        update.ExecuteNonQuery();
    }

    public void Dispose() => connection.Dispose();
}
