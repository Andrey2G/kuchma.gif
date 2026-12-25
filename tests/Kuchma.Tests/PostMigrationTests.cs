using System.Data;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Kuchma.Tests;

public sealed class PostMigrationTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("kuchma-migration-");
    private string Database => Path.Combine(folder.FullName, "legacy.db");
    private const string Caption = "the new riverside museum will open its doors to visitors on saturday morning after two years of repairs";
    private const string Second = "visitors can explore the restored exhibition hall and join a guided tour through the sculpture garden";
    private static byte[] Bytes(int marker) => Enumerable.Repeat((byte)marker, 32).ToArray();
    private static PostMedia Photo(int marker) => new(new Fingerprint(Bytes(marker), Bytes(marker), 100));
    private static VideoFingerprint Clip => new(30, Enumerable.Repeat(new VideoFrame(Bytes(4), 100), 3).ToArray());

    private SqliteConnection OpenDatabase()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Database, Pooling = false, ForeignKeys = true
        }.ToString());
        db.Open();
        return db;
    }

    public PostMigrationTests()
    {
        using (var store = new Store(Database))
        {
            store.BeginChat(-1, "Test group", 9, false);
            store.Advance(-1, 60);
        }

        // Recreate the previous schema in this test's private database.
        using var db = OpenDatabase();
        using var seed = db.CreateCommand();
        seed.CommandText = """
            DROP TABLE post_items;
            DROP TABLE posts;
            INSERT INTO images(id,chat_id,message_id,media_id,album_id,posted_at,sha256,pdq_hash,pdq_quality)
            VALUES (1,-1,10,101,NULL,$date,$h1,$h1,100),
                   (2,-1,11,102,NULL,$date,$h1,$h1,100),
                   (3,-1,20,103,NULL,$date,$h2,$h2,100),
                   (4,-1,30,104,77,$date,$h3,$h3,100),
                   (5,-1,31,105,77,$date,$h4,$h5,100),
                   (6,-1,40,106,88,$date,$h6,$h6,100),
                   (7,-1,50,107,99,$date,$h7,$h7,100);
            UPDATE images SET analysis_status='done', description='Museum entrance', extracted_text='Open'
                WHERE id=1;
            UPDATE images SET matched_image_id=1, similarity=100, reply_status='sent', random_id=123, sent_message_id=12
                WHERE id=2;
            INSERT INTO reply_activity(chat_id,message_id,sender_id,posted_at,content_key)
            VALUES (-1,11,42,100000000,'image:10');
            INSERT INTO videos(image_id,duration,frames,preview_sha256,is_repeat)
            VALUES (5,30,$frames,$h5,0);
            INSERT INTO texts(chat_id,message_id,album_id,posted_at,normalized_text,word_count,forwarded,
                              source_chat_id,source_message_id,is_repeat)
            VALUES (-1,20,NULL,$date,$caption,$words,1,-2,200,0),
                   (-1,31,77,$date,$second,$secondWords,0,NULL,NULL,0),
                   (-1,30,77,$date,$caption,$words,1,-2,300,0),
                   (-1,60,NULL,$date,$second,$secondWords,0,NULL,NULL,0);
            INSERT INTO links(chat_id,message_id,url,album_id,posted_at,is_repeat)
            VALUES (-1,30,'https://example.org/museum',77,$date,0),
                   (-1,30,'https://example.org/tickets',77,$date,0),
                   (-1,51,'https://example.org/garden',99,$date,0);
            """;
        for (int i = 1; i <= 7; i++) seed.Parameters.AddWithValue($"$h{i}", Bytes(i));
        seed.Parameters.AddWithValue("$date", DateTime.UnixEpoch);
        seed.Parameters.AddWithValue("$frames", JsonSerializer.Serialize(Clip.Frames));
        seed.Parameters.AddWithValue("$caption", Caption);
        seed.Parameters.AddWithValue("$words", new TextMatcher(Caption).WordCount);
        seed.Parameters.AddWithValue("$second", Second);
        seed.Parameters.AddWithValue("$secondWords", new TextMatcher(Second).WordCount);
        seed.ExecuteNonQuery();
    }

    public void Dispose() => folder.Delete(true);

    private string[] Snapshot(params string[] tables)
    {
        using var db = OpenDatabase();
        var rows = new List<string>();
        foreach (string table in tables)
        {
            using var query = db.CreateCommand();
            query.CommandText = $"SELECT * FROM {table} ORDER BY rowid";
            using var reader = query.ExecuteReader();
            while (reader.Read())
            {
                var fields = new object[reader.FieldCount];
                reader.GetValues(fields);
                rows.Add(table + JsonSerializer.Serialize(fields));
            }
        }
        return rows.ToArray();
    }

    [Fact]
    public void UpgradeOnlyAddsThePostIndexAndReopeningLeavesHistoryUnchanged()
    {
        string[] legacy = ["chats", "images", "videos", "texts", "links", "reply_activity"];
        var history = Snapshot(legacy);
        using (var upgraded = new Store(Database))
        {
            Assert.Equal(new Checkpoint(60, 9), upgraded.ReadCheckpoint(-1));
            Assert.Empty(upgraded.PendingReplies(-1));
        }
        Assert.Equal(history, Snapshot(legacy));
        var index = Snapshot("posts", "post_items");
        using (var reopened = new Store(Database))
            Assert.Empty(reopened.PendingReplies(-1));
        Assert.Equal(index, Snapshot("posts", "post_items"));
        Assert.Equal(history, Snapshot(legacy));
    }

    [Fact]
    public void OldPendingRepliesAreRecheckedAsWholePostsBeforeSending()
    {
        using (var db = OpenDatabase())
        using (var seed = db.CreateCommand())
        {
            seed.CommandText = """
                UPDATE images SET reply_status='pending',sent_message_id=NULL WHERE id=2;
                UPDATE images SET reply_status='pending',matched_image_id=1,similarity=100,random_id=999 WHERE id=4;
                """;
            seed.ExecuteNonQuery();
        }
        using var store = new Store(Database);
        var settings = new Settings { Video = new() { Enabled = true } };
        store.RecheckPendingPosts(-1, settings);
        store.RecheckPendingPosts(-1, settings);
        var reply = Assert.Single(store.PendingReplies(-1));
        Assert.Equal((11, 10, 123L), (reply.MessageId, reply.FirstSeenId, reply.RandomId));
        store.CompleteReply(reply, 71);
        Assert.Empty(store.PendingReplies(-1));
    }

    [Fact]
    public void BackfillGroupsMixedMediaOnceAndDisablesOrphanAndMissingAlbumMembers()
    {
        using var store = new Store(Database);
        using var db = OpenDatabase();
        using var query = db.CreateCommand();
        query.CommandText = """
            SELECT p.message_id, image_count, video_count, complete, COUNT(m.message_id) AS member_count
            FROM posts p JOIN post_items m ON p.chat_id=m.chat_id AND p.message_id=m.post_id
            GROUP BY p.message_id ORDER BY p.message_id
            """;
        using var reader = query.ExecuteReader();
        var posts = new List<(int Id, int Images, int Videos, bool Complete, int Members)>();
        while (reader.Read())
            posts.Add((reader.GetInt32("message_id"), reader.GetInt32("image_count"), reader.GetInt32("video_count"),
                reader.GetBoolean("complete"), reader.GetInt32("member_count")));
        Assert.Equal([(10,1,0,true,1), (11,1,0,true,1), (20,1,0,true,1), (30,1,1,true,2),
            (40,1,0,false,1), (50,1,0,false,2)], posts);
    }

    [Fact]
    public void MatchesOnlyWholeHistoricalPostsAndKeepsStandaloneTextSeparate()
    {
        using var store = new Store(Database);
        var next = new Post(-1, 61, null, DateTime.UtcNow);
        var settings = new Settings { Video = new() { Enabled = true } };
        PostMatch? Find(PostMedia[] media, string caption = "") =>
            store.FindPost(next, new PostContext(media, caption), settings);
        static void CheckMatch(PostMatch? match, int firstSeen, bool repeated)
        {
            Assert.NotNull(match);
            Assert.Equal((firstSeen, 100d, repeated), (match.FirstSeenId, match.Score, match.IsRepeat));
        }

        CheckMatch(Find([Photo(1)]), 10, true);
        CheckMatch(Find([Photo(2)], Caption), 20, false);
        Assert.Null(Find([Photo(2)]));
        var reencoded = new PostMedia(Photo(8).Hash, Clip);
        CheckMatch(Find([reencoded, Photo(3)], Caption + " " + Second), 30, false);
        Assert.Null(Find([Photo(3)], Caption));
        Assert.Null(Find([Photo(6)]));
        Assert.Null(Find([Photo(7)]));
        Assert.Null(store.FindText(next, new TextMatcher(Caption), TextMatcher.Threshold));
        CheckMatch(store.FindText(next, new TextMatcher(Second), TextMatcher.Threshold), 60, false);
    }
}
