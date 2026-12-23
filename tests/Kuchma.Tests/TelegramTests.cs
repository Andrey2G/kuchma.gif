using TL;

namespace Kuchma.Tests;

public class TelegramTests
{
    [Theory]
    [InlineData("sample", "https://t.me/sample/42")]
    [InlineData(null, "https://t.me/c/123/42")]
    public void CaptionLinksTheFirstPostInTheSourceChannel(string? username, string link)
    {
        var channel = new Channel { id = 123, username = username };
        var post = new PendingReply(TelegramClient.MarkedId(channel), 91, 1234, 95.3125, 42, false);
        var (text, entities) = TelegramClient.ReplyCaption(channel, post, "📷 {similarity}% — {first_seen}");
        Assert.Equal($"📷 95.31% — {link}", text);
        var url = Assert.IsType<MessageEntityUrl>(Assert.Single(entities!));
        Assert.Equal(link, text.Substring(url.offset, url.length));
    }

    [Fact]
    public void LinkCaptionPointsToTheFirstPostWithoutAPercentage()
    {
        var source = new Channel { id = 123, username = "sample" };
        var post = new PendingReply(TelegramClient.MarkedId(source), 91, 1234, 100, 42, false, IsLink: true);
        var settings = new ReplySettings();
        var (text, entities) = TelegramClient.ReplyCaption(source, post, settings.TemplateFor(post));
        const string link = "https://t.me/sample/42";
        Assert.Equal($"Це ж було вже! Перше згадування — {link}", text);
        var entity = Assert.IsType<MessageEntityUrl>(Assert.Single(entities!));
        Assert.Equal(link, text.Substring(entity.offset, entity.length));

        var linkOnly = settings with { LinkTemplate = "{first_seen}" };
        Assert.Equal(link, TelegramClient.ReplyCaption(source, post, linkOnly.TemplateFor(post)).Text);
    }

    [Fact]
    public void CaptionSupportsBasicGroupsAndTemplatesWithoutALink()
    {
        var post = new PendingReply(-123, 91, 1234, 100, 42, false);
        var basic = TelegramClient.ReplyCaption(new Chat { id = 123 }, post, "{first_seen} {similarity}%");
        Assert.Equal("#42 100%", basic.Text);
        Assert.Null(basic.Entities);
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
