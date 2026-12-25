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
    public void SkipsChatAndFolderInvitesInPlainTextAndCaptionEntities()
    {
        const string visible = "telegram.me/joinchat/Old_Invite";
        const string article = "https://news.example/story";
        var message = new Message
        {
            media = new MessageMediaPhoto { photo = new Photo { id = 42 } },
            message = $"{visible} Join {article} t.me/+AbC-123 https://T.ME/addlist/Folder?x=1 " +
                      "http://www.telegram.me/JOINCHAT/AbC/ https://t.me/%2BAbC#section",
            entities =
            [
                new MessageEntityUrl { length = visible.Length },
                new MessageEntityTextUrl { offset = visible.Length + 1, length = 4, url = "https://telegram.dog/+AbC" }
            ]
        };
        Assert.Equal([article], TelegramClient.ExtractLinks(message));
    }

    [Fact]
    public void SkipsPublicSubscriptionAndBotLinksInTextAndBehindLabels()
    {
        const string visible = "t.me/News";
        const string article = "https://news.example/article?ref=me";
        var message = new Message
        {
            message = $"{visible} Subscribe Launch {article} https://T.ME/s/News/ https://News.t.me " +
                      "http://www.telegram.me/News_Name/?utm_source=post t.me/SomeBot?start=123 " +
                      "t.me/SomeBot?startgroup=foo telegram.dog/SomeBot?startchannel&admin=add_admins " +
                      "SomeBot.t.me/?ref=user t.me/SomeBot/Game?mode=compact&startapp=campaign",
            entities =
            [
                new MessageEntityUrl { length = visible.Length },
                new MessageEntityTextUrl { offset = visible.Length + 1, length = 9, url = "https://t.me/News" },
                new MessageEntityTextUrl { offset = visible.Length + 11, length = 6, url = "t.me/SomeBot?ref=user" }
            ]
        };
        Assert.Equal([article], TelegramClient.ExtractLinks(message));
    }

    [Fact]
    public void KeepsTelegramPostsThreadsAndServiceLinksWithTheirOriginalParameters()
    {
        string[] urls = ["t.me/News/42?single&comment=8", "https://t.me/c/123/4/5", "t.me/News/34/56",
            "https://T.ME/s/News/123/?ref=abc", "News.t.me/42?startapp=code", "telegram.me/News/42",
            "https://t.me/News/s/4", "https://t.me/News?album=4", "https://t.me/NewsBot/123?start=abc",
            "https://t.me/addstickers/Faces", "https://t.me/share?url=https://news.example",
            "https://t.me/iv?url=https://news.example", "https://t.me.example/Bot?start=abc"];
        Assert.Equal(urls, TelegramClient.ExtractLinks(new Message { message = string.Join(' ', urls) }));
    }

    [Fact]
    public void KeepsTelegramPostsContactsAndUnrelatedUrlsWithInviteLikeText()
    {
        string[] urls = ["t.me/News/42", "https://t.me/c/123/456",
            "https://t.me/+12025550123?profile", "https://t.me/joinchatNews/42",
            "https://t.me.example/+AbC", "https://example.org/joinchat/AbC",
            "https://example.org/out?next=https://t.me/+AbC"];
        Assert.Equal(urls, TelegramClient.ExtractLinks(new Message { message = string.Join(' ', urls) }));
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
    public void SkipsProtectedAndExpiringMessages()
    {
        const string url = "https://example.org";
        Assert.Equal([url], TelegramClient.ExtractLinks(new Message { message = url, flags = Message.Flags.out_ }));
        Assert.Empty(TelegramClient.ExtractLinks(new Message { message = url, flags = Message.Flags.noforwards }));
        Assert.Empty(TelegramClient.ExtractLinks(new Message { message = url, ttl_period = 30 }));
        Assert.Empty(TelegramClient.ExtractLinks(new Message
            { message = url, media = new MessageMediaPhoto { ttl_seconds = 30 } }));
        Assert.Empty(TelegramClient.ExtractLinks(new Message
            { message = url, media = new MessageMediaDocument { ttl_seconds = 30 } }));
    }
}
