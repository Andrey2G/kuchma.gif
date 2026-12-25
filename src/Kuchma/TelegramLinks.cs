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

    internal static bool CanIndexContent(Message message) =>
        (message.flags & Message.Flags.noforwards) == 0 && message.ttl_period == 0 &&
        message.media is not (MessageMediaPhoto { ttl_seconds: not 0 } or MessageMediaDocument { ttl_seconds: not 0 });

    internal static string[] ExtractLinks(Message message)
    {
        if (!CanIndexContent(message)) return [];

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
            if (value != null && IsMatchableLink(value))
                links.Add((offset, value));
        }
    }

    internal static bool IsMatchableLink(string value)
    {
        if (value.Length == 0 || value.Any(char.IsWhiteSpace)) return false;
        // Validate bare domains without changing the original string used for equality.
        int separator = value.IndexOf("://", StringComparison.Ordinal);
        bool hasScheme = separator > 0 && value.AsSpan(0, separator).IndexOfAny('/', '?', '#') < 0;
        return Uri.TryCreate(hasScheme ? value : "https://" + value, UriKind.Absolute, out var uri) &&
            uri.Scheme is "http" or "https" &&
            (hasScheme || (uri.Host.Contains('.') && uri.UserInfo.Length == 0)) &&
            !IsTelegramPromotion(uri);
    }

    private static bool IsTelegramPromotion(Uri uri)
    {
        string host = uri.Host.TrimEnd('.');
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
        string path = uri.LocalPath;
        if (host.EndsWith(".t.me", StringComparison.Ordinal))
            path = "/" + host[..^5] + path; // name.t.me/42 means t.me/name/42.
        else if (host is not ("t.me" or "telegram.me" or "telegram.dog")) return false;

        // Telegram also uses /+ followed by digits for phone contacts.
        if (path.StartsWith("/+", StringComparison.Ordinal))
            return path.AsSpan(2).TrimEnd('/').ContainsAnyExceptInRange('0', '9');

        // Public users, channels and bots share /username, including ?start= and ?ref=.
        // Keep message IDs (even with query parameters), threads and service endpoints.
        string[] parts = path.ToLowerInvariant().Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts switch
        {
            ["joinchat" or "addlist", _, ..] => true,
            [var name] => IsUsername(name) && !ContentQuery().IsMatch(uri.Query),
            ["s", var name] => IsUsername(name),
            [var name, var app] => IsUsername(name) && !app.All(char.IsAsciiDigit) &&
                                    BotReferralQuery().IsMatch(uri.Query),
            _ => false
        };

        static bool IsUsername(string name) =>
            name.Length is >= 2 and <= 32 && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') &&
            name is not ("iv" or "share" or "proxy" or "socks" or "boost" or "login" or "confirmphone" or
                         "oauth" or "auth" or "web" or "invoice");
    }

    [GeneratedRegex(@"(?:^\?|&)(?:post|story|album|collection|game|livestream|voicechat|videochat)(?:[=&]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ContentQuery();

    [GeneratedRegex(@"(?:^\?|&)(?:startapp|ref)(?:[=&]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BotReferralQuery();

    [GeneratedRegex("""(?<![\w@/.:])(?:https?://|www\.|t\.me/|telegram\.(?:me|dog)/|(?=[a-z0-9_]{2,32}\.t\.me(?![\w.-])))[^\s<>"«»“”]+""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex PlainLinks();
}
