using TL;

namespace Kuchma;

internal sealed partial class TelegramClient
{
    public static bool IsImage(Message message)
    {
        if ((message.flags & (Message.Flags.out_ | Message.Flags.noforwards)) != 0)
            return false;

        return message.media switch
        {
            MessageMediaPhoto { photo: Photo, ttl_seconds: 0 } => true,
            MessageMediaDocument { document: Document doc, ttl_seconds: 0 } =>
                doc.size <= 64 * 1024 * 1024 && doc.mime_type?.ToLowerInvariant() is "image/jpeg" or "image/png" or "image/webp" or "image/bmp"
                && doc.attributes?.Any(a => a is DocumentAttributeAnimated or DocumentAttributeSticker
                    or DocumentAttributeCustomEmoji or DocumentAttributeVideo) != true,
            _ => false
        };
    }

    public async Task DownloadAsync(Message message, Stream output, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsImage(message))
            throw new ArgumentException("Expected a downloadable image.", nameof(message));

        void CheckCancellation(long _, long __) => ct.ThrowIfCancellationRequested();
        if (message.media is MessageMediaPhoto { photo: Photo photo })
            await AwaitTelegram(client.DownloadFileAsync(photo, output, progress: CheckCancellation), ct);
        else if (message.media is MessageMediaDocument { document: Document document })
            await AwaitTelegram(client.DownloadFileAsync(document, output, progress: CheckCancellation), ct);
    }
}
