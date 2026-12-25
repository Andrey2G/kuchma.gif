using System.Data;
using Microsoft.Data.Sqlite;

namespace Kuchma.Tests;

public sealed class AnalysisRetryStoreTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("kuchma-retry-");
    private string Database => Path.Combine(folder.FullName, "test.db");
    private Settings Options => new()
    {
        Telegram = new() { Chats = [-1, -2] },
        Ollama = new() { Enabled = true },
        Storage = new() { Database = Database, Images = folder.FullName }
    };

    public void Dispose() => folder.Delete(true);

    private void Add(Store store, long chat, int message, byte content = 1)
    {
        if (store.ReadCheckpoint(chat) == null) store.BeginChat(chat, "A", 0, false);
        var relative = $"{chat}/{message}.jpg";
        Directory.CreateDirectory(Path.Combine(folder.FullName, chat.ToString()));
        File.WriteAllBytes(Path.Combine(folder.FullName, relative), [content]);
        var post = new ImagePost(chat, message, message, null, DateTime.UtcNow, relative);
        store.SavePhoto(post, new Fingerprint([content], new byte[32], 80), analyze: true);
    }

    private SqliteConnection OpenDatabase()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private (string Status, long Failures, string? Error) State(long id)
    {
        using var connection = OpenDatabase();
        using var query = connection.CreateCommand();
        query.CommandText = "SELECT analysis_status, analysis_failures, analysis_last_error FROM images WHERE id=$id";
        query.Parameters.AddWithValue("$id", id);
        using var row = query.ExecuteReader();
        Assert.True(row.Read());
        return (row.GetString("analysis_status"), row.GetInt64("analysis_failures"),
            row.IsDBNull("analysis_last_error") ? null : row.GetString("analysis_last_error"));
    }

    [Fact]
    public void ExistingDatabaseGetsOneInitialAttemptAndThreeRetriesAcrossRestarts()
    {
        using (var store = new Store(Database)) Add(store, -1, 42);
        // Recreate the image schema from before retry tracking.
        using (var db = OpenDatabase())
        using (var sql = db.CreateCommand())
        {
            sql.CommandText = """
                ALTER TABLE images DROP COLUMN analysis_failures;
                ALTER TABLE images DROP COLUMN analysis_last_error;
                PRAGMA user_version=0;
                """;
            sql.ExecuteNonQuery();
        }

        for (int attempt = 1; attempt <= 4; attempt++)
        {
            using var store = new Store(Database);
            var image = Assert.Single(store.PendingAnalysis(Options));
            Assert.Equal(attempt - 1L, image.Failures);
            store.FailAnalysis(image, "invalid JSON", 3);
            Assert.Equal((attempt == 4 ? "failed" : "pending", (long)attempt, "invalid JSON"), State(image.Id));
        }
        using var reopened = new Store(Database);
        Assert.Empty(reopened.PendingAnalysis(Options));
        Assert.Equal(42, reopened.ReadCheckpoint(-1)?.LastId);
    }

    [Fact]
    public void OnlyRepetitiveOutputUsesTheShortPromptAcrossRestartsAndManualRetries()
    {
        const string loop = "stage=model-json reason=JsonException issue=repetitive-output doneReason=length";
        using (var store = new Store(Database))
        {
            Add(store, -1, 42);
            Add(store, -1, 43, 2);
            var batch = store.PendingAnalysis(Options);
            Assert.All(batch, item => Assert.False(item.AfterRepetition));
            store.FailAnalysis(batch[0], loop, 1);
            store.FailAnalysis(batch[1], "stage=request reason=HttpRequestException", 1);
        }

        using (var store = new Store(Database))
        {
            var batch = store.PendingAnalysis(Options);
            Assert.True(batch[0].AfterRepetition);
            Assert.False(batch[1].AfterRepetition);
            store.FailAnalysis(batch[0], loop, 1);
            Assert.Equal((1, 0), store.RetryFailed(Options, batch[0].Id));
        }

        using var reopened = new Store(Database);
        var retry = reopened.PendingAnalysis(Options);
        Assert.Equal(0, retry[0].Failures);
        Assert.True(retry[0].AfterRepetition);
        Assert.False(retry[1].AfterRepetition);
        reopened.CompleteAnalysis(retry[0], new("A banknote.", "500 EURO"));
        Assert.Equal(("done", 0L, (string?)null), State(retry[0].Id));
    }

    [Fact]
    public void SharedRequestCountsEachCopySeparatelyAndRetryByIdResetsOnlyThatRow()
    {
        using var store = new Store(Database);
        Add(store, -1, 42);
        var first = Assert.Single(store.PendingAnalysis(Options));
        store.FailAnalysis(first, "timeout", 1);
        Add(store, -1, 43);
        Add(store, -2, 42);

        var batch = store.PendingAnalysis(Options);
        var sameChat = Assert.Single(batch, item => item.ChatId == -1);
        var otherChat = Assert.Single(batch, item => item.ChatId == -2);
        store.FailAnalysis(sameChat, "invalid JSON", 1);
        Assert.Equal(("failed", 2L, "invalid JSON"), State(first.Id));
        var copy = Assert.Single(store.PendingAnalysis(Options), item => item.ChatId == -1);
        Assert.Equal(1L, copy.Failures);
        Assert.Equal(("pending", 0L, (string?)null), State(otherChat.Id));
        store.FailAnalysis(copy, "timeout", 1);

        Assert.Equal((1, 0), store.RetryFailed(Options, first.Id));
        Assert.Equal(("pending", 0L, (string?)null), State(first.Id));
        Assert.Equal(("failed", 2L, "timeout"), State(copy.Id));
        var retry = Assert.Single(store.PendingAnalysis(Options), item => item.ChatId == -1);
        store.FailAnalysis(retry, "timeout", 1);
        store.CompleteAnalysis(Assert.Single(store.PendingAnalysis(Options), item => item.ChatId == -1), new("OK", ""));
        Assert.Equal(("done", 0L, (string?)null), State(first.Id));
        Assert.Equal(43, store.ReadCheckpoint(-1)?.LastId);
    }

    [Fact]
    public void RetentionPreservesRequeuedFilesButExpiredFailuresCannotBeRetried()
    {
        using var store = new Store(Database);
        Add(store, -1, 1);
        Add(store, -1, 2, 2);
        var batch = store.PendingAnalysis(Options);
        foreach (var item in batch) store.FailAnalysis(item, "timeout", 0);
        Assert.Equal((1, 0), store.RetryFailed(Options, batch[0].Id));
        store.RemoveExpired(Options.Storage, DateTime.UtcNow.AddDays(31));
        Assert.True(File.Exists(batch[0].Path));
        Assert.False(File.Exists(batch[1].Path));
        Assert.Equal((0, 1), store.RetryFailed(Options));
        Assert.Equal("failed", State(batch[1].Id).Status);
    }

    [Fact]
    public void BulkRetrySkipsMissingFilesAndUnconfiguredChats()
    {
        using var store = new Store(Database);
        Add(store, -1, 1);
        Add(store, -1, 2, 2);
        Add(store, -2, 1);
        var batch = store.PendingAnalysis(Options);
        foreach (var item in batch) store.FailAnalysis(item, "timeout", 0);
        Assert.Empty(store.PendingAnalysis(Options));
        var missing = batch.First(item => item.ChatId == -1);
        File.Delete(missing.Path);

        var selected = Options with { Telegram = new() { Chats = [-1] } };
        Assert.Equal((1, 1), store.RetryFailed(selected));
        Assert.Equal(-1, Assert.Single(store.PendingAnalysis(Options)).ChatId);
        Assert.Equal("failed", State(missing.Id).Status);
        Assert.Equal("failed", State(batch.Single(item => item.ChatId == -2).Id).Status);
    }
}
