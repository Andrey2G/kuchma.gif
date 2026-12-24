using TL;

namespace Kuchma.Tests;

public class ChatListTests
{
    [Fact]
    public void ListsActiveDialogsByNameWithCopyableSignedIds()
    {
        var dialogs = new Messages_Dialogs
        {
            dialogs = [
                new Dialog { peer = new PeerChannel { channel_id = 1234567890 }, folder_id = 1 },
                new Dialog { peer = new PeerChat { chat_id = 123 } },
                new Dialog { peer = new PeerChannel { channel_id = 42 } },
                new Dialog { peer = new PeerChat { chat_id = 123 } }
            ],
            chats = new()
            {
                [123] = new Chat { id = 123, title = "Family" },
                [1234567890] = new Channel { id = 1234567890, title = "Тест 🖼", flags = Channel.Flags.megagroup },
                [42] = new Channel { id = 42, title = "Daily News", flags = Channel.Flags.broadcast }
            }
        };

        using var output = new StringWriter();
        TelegramClient.WriteChatList(output, TelegramClient.ActiveChats(dialogs));
        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, lines.Length);
        Assert.Matches(@"^Chat ID\s+Type\s+Name$", lines[0]);
        Assert.Matches(@"^-1000000000042\s+Channel\s+Daily News$", lines[1]);
        Assert.Matches(@"^-123\s+Group\s+Family$", lines[2]);
        Assert.Matches(@"^-1001234567890\s+Supergroup\s+Тест 🖼$", lines[3]);
    }

    [Fact]
    public void ExcludesPeopleInactiveGroupsAndIncidentalChatReferences()
    {
        var dialogs = new Messages_Dialogs
        {
            dialogs = [
                new Dialog { peer = new PeerUser { user_id = 1 } },
                new Dialog { peer = new PeerChat { chat_id = 2 } },
                new Dialog { peer = new PeerChat { chat_id = 3 } },
                new Dialog { peer = new PeerChannel { channel_id = 4 } },
                new Dialog { peer = new PeerChannel { channel_id = 5 } },
                new Dialog { peer = new PeerChat { chat_id = 6 } }
            ],
            chats = new()
            {
                [1] = new Chat { id = 1, title = "Unrelated" },
                [2] = new Chat { id = 2, flags = Chat.Flags.deactivated },
                [3] = new Chat { id = 3, migrated_to = new InputChannel(123, 456) },
                [4] = new Channel { id = 4, flags = Channel.Flags.left },
                [5] = new ChannelForbidden { id = 5 },
                [7] = new Channel { id = 7, title = "Mention only" }
            }
        };

        var available = TelegramClient.ActiveChats(dialogs);
        Assert.Empty(available);
        using var output = new StringWriter();
        TelegramClient.WriteChatList(output, available);
        Assert.Contains("No active Telegram groups or channels found.", output.ToString());
    }

    [Fact]
    public void KeepsDuplicateNamesOnSeparateRowsAndStripsTerminalControls()
    {
        using var output = new StringWriter();
        TelegramClient.WriteChatList(output, new Dictionary<long, ChatBase>
        {
            [-1] = new Chat { id = 1, title = "Same\nname\x1b" },
            [-2] = new Chat { id = 2, title = "Same\nname\x1b" }
        });
        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("-2 ", lines[1]);
        Assert.StartsWith("-1 ", lines[2]);
        Assert.Contains("Same name", lines[1]);
        Assert.DoesNotContain('\x1b', output.ToString());
    }
}
