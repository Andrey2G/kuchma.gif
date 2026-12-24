using System.Text.RegularExpressions;
using TL;

namespace Kuchma;

internal sealed partial class TelegramClient
{
    internal static string FirstSeenReference(long chatId, int messageId)
    {
        // Basic groups have no shareable post link. Channels use the raw MTProto ID.
        if (chatId >= -ChannelIdOffset)
            return messageId.ToString(System.Globalization.CultureInfo.InvariantCulture);

        return FormattableString.Invariant($"https://t.me/c/{-chatId - ChannelIdOffset}/{messageId}");
    }

    internal static string[] ExtractLinks(Message message)
    {
        if ((message.flags & Message.Flags.noforwards) != 0 ||
            message.ttl_period != 0 || message.media is MessageMediaPhoto { ttl_seconds: not 0 }
                or MessageMediaDocument { ttl_seconds: not 0 })
            return [];

        var text = message.message ?? "";
        var entities = message.entities ?? [];
        var links = new List<(int Offset, string Url)>();
        foreach (var entity in entities)
        {
            // Telegram offsets and .NET string indices both count UTF-16 code units.
            if (entity is MessageEntityTextUrl hidden)
                Add(hidden.offset, hidden.url);
            else if (entity is MessageEntityUrl { offset: >= 0, length: > 0 } url &&
                     url.offset <= text.Length - url.length)
                Add(url.offset, text.Substring(url.offset, url.length));
        }

        // Look for unmarked links without treating a hyperlink's label as another destination.
        foreach (var match in PlainLinks().EnumerateMatches(text))
        {
            int start = match.Index, end = start + match.Length;
            if (entities.Any(e => e is MessageEntityCode or MessageEntityPre or MessageEntityUrl or MessageEntityTextUrl &&
                e.offset < end && (long)e.offset + e.length > start))
                continue;

            var link = text.AsSpan(start, match.Length).TrimEnd(".,;:!…']}");
            if (link.EndsWith(")") && link.Count(')') > link.Count('(')) link = link[..^1];
            Add(start, link.ToString());
        }
        if (links.Count == 0) return [];
        return links.OrderBy(link => link.Offset).Select(link => link.Url).Distinct(StringComparer.Ordinal).ToArray();

        void Add(int offset, string? value)
        {
            if (string.IsNullOrEmpty(value) || value.Any(char.IsWhiteSpace)) return;
            // Validate bare domains without changing the original string used for equality.
            int separator = value.IndexOf("://", StringComparison.Ordinal);
            bool hasScheme = separator > 0 && value.AsSpan(0, separator).IndexOfAny('/', '?', '#') < 0;
            if (Uri.TryCreate(hasScheme ? value : "https://" + value, UriKind.Absolute, out var uri) &&
                uri.Scheme is "http" or "https" &&
                (hasScheme || (uri.Host.Contains('.') && uri.UserInfo.Length == 0)))
                links.Add((offset, value));
        }
    }

    [GeneratedRegex("""(?<![\w@/.:])(?:https?://|t\.me/|www\.)[^\s<>"«»“”]+""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlainLinks();
}
