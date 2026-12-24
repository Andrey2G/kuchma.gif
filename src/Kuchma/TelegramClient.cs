using System.Globalization;
using System.Text;
using Serilog;
using TL;
using WTelegram;

namespace Kuchma;

internal sealed partial class TelegramClient : IDisposable
{
    private readonly Client client;
    private readonly Dictionary<long, ChatBase> chats = [];
    public long UserId => client.UserId;

    public TelegramClient(int apiId, string apiHash, string? phone, string sessionPath, string deviceModel)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(sessionPath))!);
        Helpers.Log = (_, _) => { }; // Keep MTProto diagnostics and account details out of worker logs.
        client = new Client(key => key switch
        {
            "api_id" => apiId.ToString(CultureInfo.InvariantCulture),
            "api_hash" => apiHash,
            "device_model" => deviceModel,
            "app_version" => typeof(TelegramClient).Assembly.GetName().Version!.ToString(3),
            "session_pathname" => sessionPath,
            "user_id" when string.IsNullOrWhiteSpace(phone) => "-1", // Reuse this file's signed-in user.
            "phone_number" => string.IsNullOrWhiteSpace(phone) ? Prompt(key) : phone,
            "verification_code" or "password" or "email_verification_code" => Prompt(key),
            _ => null
        }) { FloodRetryThreshold = 0 };
    }

    public Task LoginAsync(CancellationToken ct) =>
        AwaitTelegram(client.LoginUserIfNeeded(reloginOnFailedResume: false), ct);

    public async Task<IReadOnlyDictionary<long, string>> ResolveAsync(long[] chatIds, CancellationToken ct)
    {
        var dialogs = await AwaitTelegram(client.Messages_GetAllDialogs(), ct);
        chats.Clear();
        foreach (var dialog in dialogs.dialogs.OfType<Dialog>())
        {
            if (dialog.peer is not (PeerChat or PeerChannel) ||
                !dialogs.chats.TryGetValue(dialog.peer.ID, out var chat) || !chat.IsActive)
                continue;

            long id = MarkedId(chat);
            if (chatIds.Contains(id))
                chats[id] = chat;
        }

        var missing = chatIds.Except(chats.Keys).ToArray();
        if (missing.Length > 0)
            throw new SetupException($"No active Telegram dialog found for {string.Join(", ", missing)}.");
        return chats.ToDictionary(pair => pair.Key, pair => pair.Value.Title);
    }

    // Telegram uses raw positive IDs in MTProto. Configuration uses signed Bot API IDs.
    internal const long ChannelIdOffset = 1_000_000_000_000L;

    internal static long MarkedId(ChatBase chat) =>
        chat is Channel ? -ChannelIdOffset - chat.ID : -chat.ID;

    private static string Prompt(string key)
    {
        if (Console.IsInputRedirected || !Environment.UserInteractive)
            throw new SetupException("Sign in to Telegram interactively before starting the worker.");
        Console.Write($"Telegram {key.Replace('_', ' ')} (hidden): ");
        var value = new StringBuilder();
        while (true)
        {
            var input = Console.ReadKey(intercept: true);
            if (input.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return value.ToString();
            }
            if (input.Key == ConsoleKey.Backspace && value.Length > 0)
                value.Length--;
            else if (!char.IsControl(input.KeyChar))
                value.Append(input.KeyChar);
        }
    }

    private static async Task<T> AwaitTelegram<T>(Task<T> request, CancellationToken ct)
    {
        try
        {
            return await request.WaitAsync(ct);
        }
        catch (RpcException ex) when (ex.Code == 420 && ex.X > 0)
        {
            Log.Warning("Telegram rate limit. Waiting {WaitSeconds}s", ex.X);
            await Task.Delay(TimeSpan.FromSeconds(ex.X), ct);
            throw;
        }
    }

    public void Dispose() => client.Dispose();
}
