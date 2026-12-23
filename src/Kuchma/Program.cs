using Kuchma;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
var ct = stop.Token;

try
{
    var mode = args.FirstOrDefault() ?? "--login";
    if (args.Length > 2 || mode is not ("--check" or "--login" or "--once"))
        throw new ArgumentException("Usage: Kuchma [--check|--login|--once] [settings.json]");

    var path = Path.GetFullPath(args.ElementAtOrDefault(1) ?? "appsettings.json");
    Directory.SetCurrentDirectory(Path.GetDirectoryName(path)!);
    var settings = Settings.Load(path);
    Console.WriteLine($"Chats: {settings.Telegram.Chats.Length}. " +
        $"Replies: {(settings.Reply.Enabled ? "enabled" : "dry run")}. AI: {settings.Ollama.Enabled}.");
    if (mode == "--check") return 0;

    var apiHash = Environment.GetEnvironmentVariable("TELEGRAM_API_HASH");
    if (!int.TryParse(Environment.GetEnvironmentVariable("TELEGRAM_API_ID"), out var apiId)
        || apiId <= 0 || string.IsNullOrWhiteSpace(apiHash))
        throw new InvalidOperationException("Set TELEGRAM_API_ID and TELEGRAM_API_HASH before signing in.");

    using var telegram = new TelegramClient(apiId, apiHash,
        Environment.GetEnvironmentVariable("TELEGRAM_PHONE"), "data/kuchma.session");
    await telegram.LoginAsync(ct);
    var chats = await telegram.ResolveAsync(settings.Telegram.Chats, ct);
    Console.WriteLine($"Resolved {chats.Count} Telegram chats.");
    if (mode == "--login") return 0;
    using var store = new Store(settings.Storage.Database);
    var worker = new Worker(settings, store, telegram);
    bool success = await worker.RunOnceAsync(chats, ct);
    if (settings.Ollama.Enabled)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        var client = new OllamaClient(http, settings.Ollama);
        var batch = store.PendingAnalysis(settings.Ollama, settings.Storage.Images);
        await client.ProcessBatchAsync(batch, store.CompleteAnalysis, ct);
    }
    return success ? 0 : 1;
}
catch (OperationCanceledException) when (ct.IsCancellationRequested)
{
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
