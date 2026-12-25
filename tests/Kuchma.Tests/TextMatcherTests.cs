using TL;

namespace Kuchma.Tests;

public class TextMatcherTests
{
    private const string Report = "У Києві сьогодні відкрили новий парк неподалік центральної станції метро. " +
        "Перші відвідувачі вже пройшли маршрутом довжиною 12 кілометрів.";

    [Fact]
    public void CaptionsKeepShortTextWithoutChangingStandaloneEligibility()
    {
        var message = new Message { message = "📷 НОВИНИ,  сьогодні! 10:30 @SomeNews https://example.org" };
        Assert.Equal("новини сьогодні 10 30", TextMatcher.NormalizeCaption(message));
        Assert.Null(TextMatcher.Normalize(message));
        Assert.Equal("", TextMatcher.NormalizeCaption(new Message { message = "@SomeNews t.me/SomeNews" }));
        Assert.Equal("", TextMatcher.NormalizeCaption(new Message { message = Report, ttl_period = 1 }));
        var report = new Message { message = Report };
        Assert.Equal(TextMatcher.Normalize(report), TextMatcher.NormalizeCaption(report));
    }

    [Fact]
    public void ForwardAndPasteKeepTheSameWordsDespiteDifferentLinksAndFormatting()
    {
        const string prefix = "📰 " + Report + "\n";
        const string label = "Підписатися на новини";
        var forward = new Message
        {
            message = prefix + label + " @SomeNews",
            entities =
            [
                new MessageEntityTextUrl { offset = 3, length = 7, url = "https://t.me/SomeNews/123" },
                new MessageEntityTextUrl { offset = prefix.Length, length = label.Length, url = "https://t.me/SomeNews" }
            ]
        };
        var paste = new Message
        {
            message = Report.ToUpperInvariant().Replace(". ", "!\n\n") + " t.me/+AbC https://example.org/article"
        };
        var normalized = TextMatcher.Normalize(forward);
        Assert.Equal("у києві сьогодні відкрили новий парк неподалік центральної станції метро " +
            "перші відвідувачі вже пройшли маршрутом довжиною 12 кілометрів", normalized);
        Assert.Equal(normalized, TextMatcher.Normalize(paste));
    }

    [Fact]
    public void KeepsSubstantialTextEvenWhenLinkedToTheChannel()
    {
        var message = new Message
        {
            message = Report,
            entities = [new MessageEntityTextUrl { length = Report.Length, url = "https://t.me/SomeNews" }]
        };
        Assert.NotNull(TextMatcher.Normalize(message));
        Assert.Equal(TextMatcher.Normalize(new Message { message = Report }), TextMatcher.Normalize(message));
    }

    [Fact]
    public void SkipsShortChatLinkOnlyProtectedAndExpiringMessages()
    {
        Assert.Null(TextMatcher.Normalize(new Message { message = string.Join(' ', Enumerable.Repeat("yes", 24)) }));
        Assert.Null(TextMatcher.Normalize(new Message { message = new string('a', 100) }));
        Assert.Null(TextMatcher.Normalize(new Message { message = string.Join(' ', Enumerable.Repeat("https://example.org", 12)) }));
        Assert.Null(TextMatcher.Normalize(new Message { message = Report, flags = Message.Flags.noforwards }));
        Assert.Null(TextMatcher.Normalize(new Message { message = Report, ttl_period = 10 }));
        Assert.Null(TextMatcher.Normalize(new Message { message = Report, media = new MessageMediaPhoto { ttl_seconds = 1 } }));
    }

    [Fact]
    public void RecognizesLongCaptionsWithoutSpaces()
    {
        const string report = "市政府宣布新的公共交通路线将从下周一开始运营，连接市中心和北部工业区。" +
            "乘客可以在火车站广场乘坐首班公交车，沿途经过市立图书馆、大学和体育馆，终点站设在工业区东门附近。" +
            "详细的发车时间表将于本周五在市政府网站公布。";
        var text = TextMatcher.Normalize(new Message { message = report });
        Assert.NotNull(text);
        Assert.StartsWith("市 政 府 ", text);
    }

    [Fact]
    public void SmallEditsMatchButRearrangedWordsDoNot()
    {
        var original = TextMatcher.Normalize(new Message { message = Report + " " + Report })!;
        var edited = TextMatcher.Normalize(new Message { message = "В" + Report[1..] + " " + Report })!;
        var matcher = new TextMatcher(original);
        Assert.Equal(100, matcher.Similarity(original));
        Assert.InRange(matcher.Similarity(edited), TextMatcher.Threshold, 99.99);
        var reversed = string.Join(' ', original.Split(' ').Reverse());
        Assert.True(matcher.Similarity(reversed) < TextMatcher.Threshold);
    }

    [Fact]
    public void EachRepeatedPhraseCanContributeOnlyOnceInEitherDirection()
    {
        const string first = "a b c x y z";
        const string second = "a b c a b c";
        // Only one of the four phrases on each side is shared.
        Assert.Equal(25, new TextMatcher(first).Similarity(second));
        Assert.Equal(25, new TextMatcher(second).Similarity(first));
    }
}
