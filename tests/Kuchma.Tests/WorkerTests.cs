using TL;

namespace Kuchma.Tests;

public class WorkerTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("kuchma-");
    private string Database => Path.Combine(folder.FullName, "worker.db");
    private Settings Options => new()
    {
        Telegram = new() { Chats = [-1, -2], InitialHistoryLimit = 0 },
        Storage = new() { Database = Database, Images = folder.FullName }
    };
    public void Dispose() => folder.Delete(true);

    private sealed class Source : ITelegram
    {
        public bool FailDownload;
        public Dictionary<long, string> Chats { get; } = new() { [-1] = "A", [-2] = "B" };
        public Dictionary<long, List<Message>> Posts { get; } = new() { [-1] = [], [-2] = [] };

        public Task<IReadOnlyList<MessageBase>> GetHistoryAsync(long chatId, int offsetId, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<MessageBase>>(Posts[chatId].Where(m => offsetId == 0 || m.id < offsetId)
                .OrderByDescending(m => m.id).Take(limit).ToArray());

        public async Task DownloadAsync(Message message, Stream output, CancellationToken ct)
        {
            await output.WriteAsync(new byte[] { 1, 2 }, ct);
            if (FailDownload) throw new IOException();
        }
    }

    private static Message PhotoPost(int id, long album = 0) => new()
    {
        id = id, grouped_id = album, date = DateTime.UtcNow,
        media = new MessageMediaPhoto { photo = new Photo { id = 123 } }
    };

    [Fact]
    public async Task FailedTransferDoesNotSkipTheMessageOrBlockOtherChats()
    {
        var source = new Source();
        using var store = new Store(Database);
        var worker = new Worker(Options, store, source);
        await worker.RunOnceAsync(source.Chats, default);
        source.Posts[-1].AddRange([new Message { id = 1 }, PhotoPost(3), new Message { id = 4 }]);
        source.Posts[-2].Add(new Message { id = 5 });
        source.FailDownload = true;
        Assert.False(await worker.RunOnceAsync(source.Chats, default));
        Assert.Equal(1, store.ReadCheckpoint(-1)?.LastId);
        Assert.Equal(5, store.ReadCheckpoint(-2)?.LastId);
        Assert.Empty(folder.GetFiles("*.part", SearchOption.AllDirectories));

        source.FailDownload = false;
        Assert.True(await worker.RunOnceAsync(source.Chats, default));
        Assert.Equal(4, store.ReadCheckpoint(-1)?.LastId);
        Assert.True(File.Exists(Path.Combine(folder.FullName, "-1", "3.jpg")));
    }

    [Fact]
    public void DownloadsOnlyIncomingPersistentStillImages()
    {
        var photo = PhotoPost(1);
        Assert.True(TelegramClient.IsImage(photo));
        photo.flags = Message.Flags.out_;
        Assert.False(TelegramClient.IsImage(photo));
        photo.flags = 0;
        ((MessageMediaPhoto)photo.media).ttl_seconds = 30;
        Assert.False(TelegramClient.IsImage(photo));
        var doc = new Document { mime_type = "image/webp" };
        var file = new Message { media = new MessageMediaDocument { document = doc } };
        Assert.True(TelegramClient.IsImage(file));
        doc.attributes = [new DocumentAttributeSticker()];
        Assert.False(TelegramClient.IsImage(file));
        doc.attributes = [new DocumentAttributeAnimated()];
        Assert.False(TelegramClient.IsImage(file));
    }
}
