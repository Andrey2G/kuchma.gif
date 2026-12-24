using TL;

namespace Kuchma;

internal sealed partial class TelegramClient
{
    public static bool IsImage(Message message)
    {
        if ((message.flags & Message.Flags.noforwards) != 0)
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

    internal static string? VideoExtension(Message message)
    {
        if ((message.flags & Message.Flags.noforwards) != 0 || message.ttl_period != 0 ||
            message.media is not MessageMediaDocument { document: Document doc, ttl_seconds: 0 } ||
            doc.attributes?.Any(a => a is DocumentAttributeAnimated or DocumentAttributeSticker
                or DocumentAttributeCustomEmoji || a is DocumentAttributeVideo v &&
                    v.flags.HasFlag(DocumentAttributeVideo.Flags.round_message)) == true)
            return null;

        return doc.mime_type?.ToLowerInvariant() switch
        {
            "video/mp4" => "mp4",
            "video/quicktime" => "mov",
            "video/webm" => "webm",
            "video/x-matroska" => "mkv",
            "video/x-msvideo" or "video/avi" => "avi",
            _ => null
        };
    }

    public async Task DownloadAsync(Message message, Stream output, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsImage(message) && VideoExtension(message) == null)
            throw new ArgumentException("Expected a downloadable image or video.", nameof(message));

        void CheckCancellation(long _, long __) => ct.ThrowIfCancellationRequested();
        if (message.media is MessageMediaPhoto { photo: Photo photo })
            await AwaitTelegram(client.DownloadFileAsync(photo, output, progress: CheckCancellation), ct);
        else if (message.media is MessageMediaDocument { document: Document document })
            await AwaitTelegram(client.DownloadFileAsync(document, output, progress: CheckCancellation), ct);
    }
}
