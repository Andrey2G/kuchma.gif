using TL;

namespace Kuchma;

internal sealed partial class TelegramClient : ITelegram
{
    public async Task<IReadOnlyList<MessageBase>> GetHistoryAsync(
        long chatId, int offsetId, int minId, int limit, CancellationToken ct)
    {
        var page = await AwaitTelegram(
            client.Messages_GetHistory(chats[chatId], offset_id: offsetId, min_id: minId, limit: limit), ct);
        return page.Messages;
    }
}
