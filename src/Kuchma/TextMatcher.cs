using System.Text;
using System.Text.RegularExpressions;
using TL;

namespace Kuchma;

internal sealed class TextMatcher
{
    public const double Threshold = 95;
    private const int MinimumWords = 12;
    private const int MinimumCharacters = 80;
    private static readonly Regex Mentions = new(@"(?<!\w)@[A-Za-z0-9_]+");

    public static string? Normalize(Message message)
    {
        if (message.message is not { Length: >= MinimumCharacters }) return null;
        string body = NormalizeCaption(message);
        return IsSubstantial(body) ? body : null;
    }

    public static bool IsSubstantial(string normalized)
    {
        int spaces = normalized.AsSpan().Count(' ');
        return spaces + 1 >= MinimumWords && normalized.Length - spaces >= MinimumCharacters;
    }

    public static string NormalizeCaption(Message message)
    {
        if (!TelegramClient.CanIndexContent(message) || message.message is not { Length: > 0 } text)
            return "";

        // Blank out links before changing UTF-16 offsets. Keep article titles linked to actual posts.
        char[]? buffer = null;
        foreach (var entity in message.entities ?? [])
        {
            // Drop short subscription labels, but don't lose an entire story wrapped in a hyperlink.
            bool skip = entity is MessageEntityUrl or MessageEntityMention ||
                entity is MessageEntityTextUrl { url: { } target, length: < MinimumCharacters } &&
                !TelegramClient.IsMatchableLink(target);
            if (!skip || entity.offset < 0 || entity.length <= 0 || entity.offset > text.Length - entity.length)
                continue;
            buffer ??= text.ToCharArray();
            buffer.AsSpan(entity.offset, entity.length).Fill(' ');
        }
        if (buffer != null) text = new string(buffer);
        text = Mentions.Replace(TelegramClient.PlainLinks().Replace(text, " "), " ");

        var result = new StringBuilder(text.Length);
        bool inWord = false;
        foreach (char c in text)
        {
            if (!char.IsLetterOrDigit(c))
            {
                inWord = false;
                continue;
            }
            // Han and kana typically have no spaces between words.
            bool standalone = c is >= '\u3400' and <= '\u9fff' or >= '\u3040' and <= '\u30ff';
            if ((!inWord || standalone) && result.Length > 0) result.Append(' ');
            result.Append(char.ToLowerInvariant(c));
            inWord = !standalone;
        }
        return result.ToString();
    }

    private readonly Dictionary<(string, string, string), int> counts = [];
    public string Body { get; }
    public int WordCount { get; }

    // Build the incoming message's phrases once for all earlier candidates.
    public TextMatcher(string body)
    {
        Body = body;
        var words = body.Split(' ');
        WordCount = words.Length;
        for (int i = 2; i < words.Length; i++)
        {
            var phrase = (words[i - 2], words[i - 1], words[i]);
            counts[phrase] = counts.GetValueOrDefault(phrase) + 1;
        }
    }

    // Sørensen–Dice similarity of consecutive three-word phrases. Each occurrence can match only once.
    public double Similarity(string candidate) => Similarity(candidate, out _, out _);

    public double Similarity(string candidate, out int shared, out int previousPhrases)
    {
        shared = previousPhrases = Math.Max(0, WordCount - 2);
        if (Body == candidate) return 100;
        var words = candidate.Split(' ');
        previousPhrases = Math.Max(0, words.Length - 2);
        shared = 0;
        if (WordCount < 3 || words.Length < 3) return 0;

        var used = new Dictionary<(string, string, string), int>();
        for (int i = 2; i < words.Length; i++)
        {
            var phrase = (words[i - 2], words[i - 1], words[i]);
            if (!counts.TryGetValue(phrase, out int count)) continue;
            int seen = used.GetValueOrDefault(phrase);
            if (seen == count) continue;
            used[phrase] = seen + 1;
            shared++;
        }
        return 200.0 * shared / (WordCount + words.Length - 4);
    }
}
