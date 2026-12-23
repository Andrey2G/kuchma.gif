using TL;

namespace Kuchma.Tests;

public class TelegramTests
{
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
