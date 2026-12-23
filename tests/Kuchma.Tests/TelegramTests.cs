using TL;

namespace Kuchma.Tests;

public class TelegramTests
{
    [Fact]
    public void GroupAndChannelWithTheSameRawIdHaveDistinctKeys()
    {
        Assert.Equal(-123L, TelegramClient.MarkedId(new Chat { id = 123 }));
        Assert.Equal(-1000000000123L, TelegramClient.MarkedId(new Channel { id = 123 }));
    }
}
