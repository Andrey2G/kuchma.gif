using TL;

namespace Kuchma.Tests;

public class TelegramTests
{
    [Theory]
    [InlineData("sample")]
    [InlineData(null)]
    public void CaptionLinksTheFirstPostByNumericIdEvenWithAPublicUsername(string? username)
    {
        const string link = "https://t.me/c/1234567890/42";
        var channel = new Channel { id = 1234567890, username = username };
        var post = new PendingReply(TelegramClient.MarkedId(channel), 91, 1234, 95.3125, 42, false);
        var (text, entities) = TelegramClient.ReplyCaption(channel, post, "📷 {similarity}% — {first_seen}");
        Assert.Equal($"📷 95.31% — {link}", text);
        var url = Assert.IsType<MessageEntityUrl>(Assert.Single(entities!));
        Assert.Equal(link, text.Substring(url.offset, url.length));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExactCaptionPointsToTheFirstPostWithoutAPercentage(bool isLink)
    {
        var source = new Channel { id = 123, username = "sample" };
        var post = new PendingReply(TelegramClient.MarkedId(source), 91, 1234, 100, 42, false,
            Url: isLink ? "https://example.org" : null);
        var settings = new ReplySettings();
        var (text, entities) = TelegramClient.ReplyCaption(source, post, settings.TemplateFor(post));
        const string link = "https://t.me/c/123/42";
        Assert.Equal("Це ж було вже! Перше згадування — тут", text);
        var entity = Assert.IsType<MessageEntityTextUrl>(Assert.Single(entities!));
        Assert.Equal(link, entity.url);
        Assert.Equal("тут", text.Substring(entity.offset, entity.length));

        var linkOnly = settings with { ExactTemplate = "{first_seen}" };
        Assert.Equal(link, TelegramClient.ReplyCaption(source, post, linkOnly.TemplateFor(post)).Text);
    }

    [Fact]
    public void TemplateSelectionUsesTheUnroundedScoreAndAllowsAnExplicitPercentage()
    {
        var settings = new ReplySettings { Template = "Partial {similarity}%", ExactTemplate = "Exact {similarity}%" };
        var post = new PendingReply(-123, 91, 1234, 99.999, 42, true);
        Assert.Equal(settings.Template, settings.TemplateFor(post));
        var exact = post with { Score = 100 };
        var caption = TelegramClient.ReplyCaption(new Chat { id = 123 }, exact, settings.TemplateFor(exact));
        Assert.Equal("Exact 100%", caption.Text);
    }

    [Fact]
    public void ImageCaptionKeepsCustomLabelsClickableAfterScoreAndEmojiSubstitution()
    {
        var source = new Channel { id = 123 };
        var post = new PendingReply(TelegramClient.MarkedId(source), 91, 1234, 95.3125, 42, false);
        const string template = "📷 {similarity}% [перший допис 🔗]({first_seen}) або {first_seen} і [тут]({first_seen}).";
        var (text, entities) = TelegramClient.ReplyCaption(source, post, template);
        const string link = "https://t.me/c/123/42";
        Assert.Equal($"📷 95.31% перший допис 🔗 або {link} і тут.", text);
        Assert.Equal(["перший допис 🔗", link, "тут"], entities!.Select(e => text.Substring(e.offset, e.length)));
        Assert.Equal(link, Assert.IsType<MessageEntityTextUrl>(entities![0]).url);
        Assert.IsType<MessageEntityUrl>(entities[1]);
        Assert.Equal(link, Assert.IsType<MessageEntityTextUrl>(entities[2]).url);
    }

    [Fact]
    public void CaptionSupportsBasicGroupsAndTemplatesWithoutALink()
    {
        var post = new PendingReply(-123, 91, 1234, 100, 42, false);
        var basic = TelegramClient.ReplyCaption(new Chat { id = 123 }, post, "{first_seen} {similarity}%");
        Assert.Equal("#42 100%", basic.Text);
        Assert.Null(basic.Entities);
        var labeled = TelegramClient.ReplyCaption(new Chat { id = 123 }, post, "Вже було [тут]({first_seen})");
        Assert.Equal("Вже було #42", labeled.Text);
        Assert.Null(labeled.Entities);
        var legacy = TelegramClient.ReplyCaption(new Channel { id = 123 }, post, "{similarity}%");
        Assert.Equal("100%", legacy.Text);
        Assert.Null(legacy.Entities);
    }

    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(0, 92, 92)]
    [InlineData(42, 92, 42)]
    public void ForumReplyKeepsTheMessageAndItsTopic(int root, int parent, int expected)
    {
        var reply = TelegramClient.ForumReply(new Message
        {
            id = 123, reply_to = new MessageReplyHeader
            {
                flags = MessageReplyHeader.Flags.forum_topic,
                reply_to_top_id = root, reply_to_msg_id = parent
            }
        });
        Assert.Equal(123, reply.reply_to_msg_id);
        Assert.Equal(expected, reply.top_msg_id);
        Assert.Equal(expected > 0, reply.flags.HasFlag(InputReplyToMessage.Flags.has_top_msg_id));
    }

    [Fact]
    public void GroupAndChannelWithTheSameRawIdHaveDistinctKeys()
    {
        Assert.Equal(-123L, TelegramClient.MarkedId(new Chat { id = 123 }));
        Assert.Equal(-1000000000123L, TelegramClient.MarkedId(new Channel { id = 123 }));
    }
}
