using System.Text.RegularExpressions;
using TL;

namespace Kuchma;

internal sealed partial class TelegramClient
{
    internal static string[] ExtractLinks(Message message)
    {
        if ((message.flags & (Message.Flags.out_ | Message.Flags.noforwards)) != 0 ||
            message.ttl_period != 0 || message.media is MessageMediaPhoto { ttl_seconds: not 0 }
                or MessageMediaDocument { ttl_seconds: not 0 })
            return [];

        var text = message.message ?? "";
        var entities = message.entities ?? [];
        var links = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in entities)
        {
            // Telegram offsets and .NET string indices both count UTF-16 code units.
            if (entity is MessageEntityTextUrl hidden)
                Add(hidden.url);
            else if (entity is MessageEntityUrl { offset: >= 0, length: > 0 } url &&
                     url.offset <= text.Length - url.length)
                Add(text.Substring(url.offset, url.length));
        }

        // Trust URL entities even when the displayed label looks like a different URL.
        if (!entities.Any(e => e is MessageEntityUrl or MessageEntityTextUrl))
        {
            foreach (var match in PlainLinks().EnumerateMatches(text))
            {
                int start = match.Index, end = start + match.Length;
                if (entities.Any(e => e is MessageEntityCode or MessageEntityPre &&
                    e.offset < end && (long)e.offset + e.length > start))
                    continue;

                var link = text.AsSpan(start, match.Length).TrimEnd(".,;:!?…']}");
                if (link.EndsWith(")") && link.Count(')') > link.Count('(')) link = link[..^1];
                Add(link.ToString());
            }
        }
        return [.. links];

        void Add(string? value)
        {
            if (string.IsNullOrEmpty(value) || value.Any(char.IsWhiteSpace)) return;
            // Validate bare domains without changing the original string used for equality.
            bool hasScheme = value.Contains("://", StringComparison.Ordinal);
            if (Uri.TryCreate(hasScheme ? value : "https://" + value, UriKind.Absolute, out var uri) &&
                uri.Scheme is "http" or "https" &&
                (hasScheme || (uri.Host.Contains('.') && uri.UserInfo.Length == 0)))
                links.Add(value);
        }
    }

    [GeneratedRegex("""(?<![\w@/.:])(?:https?://|t\.me/)[^\s<>"«»“”]+""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlainLinks();
}
