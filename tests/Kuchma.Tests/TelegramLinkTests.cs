using TL;

namespace Kuchma.Tests;

public class TelegramLinkTests
{
    [Fact]
    public void ExtractsVisibleAndHiddenTargetsFromCaptionUsingUtf16Offsets()
    {
        const string prefix = "🔗 Новини ";
        const string visible = "Example.org/News?a=1&b=%2F#Section";
        const string label = "https://display.example";
        const string target = "https://t.me/NewsChannel/42";
        var message = new Message
        {
            media = new MessageMediaPhoto { photo = new Photo { id = 42 } },
            message = $"{prefix}{visible} {label}",
            entities =
            [
                new MessageEntityUrl { offset = prefix.Length, length = visible.Length },
                new MessageEntityTextUrl
                {
                    offset = prefix.Length + visible.Length + 1, length = label.Length, url = target
                }
            ]
        };
        Assert.Equal([visible, target], TelegramClient.ExtractLinks(message));
    }

    [Fact]
    public void KeepsMixedLinksInTextOrderAndPreservesNestedDestinationParameters()
    {
        const string first = "www.example.org/story";
        const string second = "news.example/out?next=https://t.me/News/42";
        const string label = "https://display.example";
        var message = new Message
        {
            message = $"{first} {label} {first}",
            entities = [new MessageEntityTextUrl { offset = first.Length + 1, length = label.Length, url = second }]
        };
        Assert.Equal([first, second], TelegramClient.ExtractLinks(message));
    }

    [Fact]
    public void DeduplicationPreservesCaseQueriesFragmentsAndTrailingSlashes()
    {
        string[] urls = ["https://news.ua/A", "https://news.ua/a", "https://news.ua/A/",
            "https://news.ua/A?utm=1", "https://news.ua/A#part", "https://news.ua/A?"];
        var message = new Message
        {
            message = "link link link link link link link",
            entities = urls.Append(urls[0]).Select((url, i) =>
                new MessageEntityTextUrl { offset = 5 * i, length = 4, url = url }).ToArray()
        };
        Assert.Equal(urls, TelegramClient.ExtractLinks(message));
    }

    [Fact]
    public void PlainTextHandlesPunctuationWithoutTurningCodeOrEmailsIntoLinks()
    {
        const string code = "https://code.example/a";
        var message = new Message
        {
            message = $"{code} (t.me/News/3), http://site.example/A_(B). «HTTPS://example.org/» " +
                      "a@t.me/skip ftp://t.me/no t.me/News/3!",
            entities = [new MessageEntityCode { offset = 0, length = code.Length }]
        };
        Assert.Equal(["t.me/News/3", "http://site.example/A_(B)", "HTTPS://example.org/"],
            TelegramClient.ExtractLinks(message));
    }

    [Fact]
    public void MalformedOffsetsAndNonWebTargetsAreIgnored()
    {
        var message = new Message
        {
            message = "label",
            entities =
            [
                new MessageEntityUrl { offset = -1, length = 2 },
                new MessageEntityUrl { offset = int.MaxValue, length = 1 },
                new MessageEntityUrl { offset = 3, length = int.MaxValue },
                new MessageEntityTextUrl { url = "mailto:user@example.org" },
                new MessageEntityTextUrl { url = "ftp://example.org" },
                new MessageEntityTextUrl { url = "not a link" }
            ]
        };
        Assert.Empty(TelegramClient.ExtractLinks(message));
        Assert.Empty(TelegramClient.ExtractLinks(new Message()));
    }

    [Fact]
    public void SkipsOutgoingProtectedAndExpiringMessages()
    {
        const string url = "https://example.org";
        Assert.Empty(TelegramClient.ExtractLinks(new Message { message = url, flags = Message.Flags.out_ }));
        Assert.Empty(TelegramClient.ExtractLinks(new Message { message = url, flags = Message.Flags.noforwards }));
        Assert.Empty(TelegramClient.ExtractLinks(new Message { message = url, ttl_period = 30 }));
        Assert.Empty(TelegramClient.ExtractLinks(new Message
            { message = url, media = new MessageMediaPhoto { ttl_seconds = 30 } }));
        Assert.Empty(TelegramClient.ExtractLinks(new Message
            { message = url, media = new MessageMediaDocument { ttl_seconds = 30 } }));
    }
}
