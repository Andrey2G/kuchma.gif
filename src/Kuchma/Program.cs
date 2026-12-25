using Kuchma;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Extensions.Logging;

bool logging = false;
try
{
    var mode = args.FirstOrDefault() ?? "--run";
    long? retryId = null;
    if (mode == "--retry-failed" && args.Length > 1 && !args[1].EndsWith(".json", StringComparison.OrdinalIgnoreCase))
    {
        if (!long.TryParse(args[1], out var id) || id <= 0)
            throw new ArgumentException("Use --retry-failed with a positive image ID, or omit the ID to retry all failed images.");
        retryId = id;
    }
    int pathIndex = retryId.HasValue ? 2 : 1;
    if (args.Length > pathIndex + 1 ||
        mode is not ("--check" or "--verify" or "--list-chats" or "--retry-failed" or "--login" or "--once" or "--run"))
        throw new ArgumentException("Usage: Kuchma [--check|--verify|--list-chats|--retry-failed [image-id]|--login|--once|--run] [settings.json]");

    var path = Path.GetFullPath(args.ElementAtOrDefault(pathIndex) ?? "appsettings.json");
    Directory.SetCurrentDirectory(Path.GetDirectoryName(path)!);
    if (mode == "--list-chats")
    {
        // Discovery works before the worker is configured. Keep the chat list out of Serilog.
        var options = args.Length == 1 && !File.Exists(path) ? new TelegramSettings() : Settings.Read(path).Telegram;
        options.ValidateDeviceModel();
        using var telegram = TelegramClient.FromEnvironment(options);
        await telegram.LoginAsync(default);
        TelegramClient.WriteChatList(Console.Out, await telegram.GetChatsAsync(default));
        return 0;
    }

    var settings = Settings.Read(path);
    if (mode == "--retry-failed")
    {
        settings.Validate();
        if (!File.Exists(settings.Storage.Database))
            throw new InvalidDataException("The configured SQLite database does not exist.");
        using var store = new Store(settings.Storage.Database);
        var (queued, missing) = store.RetryFailed(settings, retryId);
        if (retryId.HasValue && queued == 0 && missing == 0)
            throw new InvalidDataException($"No failed image with ID {retryId} in the configured chats.");
        Console.WriteLine($"Ollama analysis requeued={queued} missingFiles={missing}");
        if (queued > 0)
            Console.WriteLine("The worker will process these images on the next poll with Ollama enabled.");
        return missing == 0 ? 0 : 1;
    }

    // Keep diagnostic commands read-only. During a normal start, log validation failures too.
    if (mode is not ("--check" or "--verify"))
    {
        Log.Logger = settings.Logging.CreateLogger();
        logging = true;
    }
    settings.Validate();
    if (!logging)
    {
        Console.WriteLine($"Chats: {settings.Telegram.Chats.Length}. " +
            $"IncludeOwnMessages: {settings.Telegram.IncludeOwnMessages}. Video: {settings.Video.Enabled}. " +
            $"TextSimilarityThreshold: {settings.Matching.TextSimilarityThreshold}%. " +
            $"Replies: {(settings.Reply.Enabled ? "enabled" : "dry run")}. " +
            $"CooldownMinutes: {settings.Reply.CooldownMinutes}. AI: {settings.Ollama.Enabled}. " +
            $"Ollama.MaxRetries: {settings.Ollama.MaxRetries}. " +
            $"Ollama.LogSuccessfulResponses: {settings.Ollama.LogSuccessfulResponses}. " +
            $"Ollama.LogFailedResponses: {settings.Ollama.LogFailedResponses}.");
        if (mode == "--verify") Store.Verify(settings.Storage);
        return 0;
    }

    Log.Information("Kuchma {Version} started mode={Mode} chats={ChatCount} includeOwnMessages={IncludeOwnMessages} " +
        "replies={Replies} cooldownMinutes={CooldownMinutes} AI={AI} video={Video} interval={Interval}s " +
        "threshold={Threshold}% videoThreshold={VideoThreshold}% textThreshold={TextThreshold}%",
        typeof(KuchmaService).Assembly.GetName().Version!.ToString(3), mode, settings.Telegram.Chats.Length,
        settings.Telegram.IncludeOwnMessages, settings.Reply.Enabled ? "enabled" : "dry run",
        settings.Reply.CooldownMinutes, settings.Ollama.Enabled, settings.Video.Enabled,
        settings.Telegram.PollingIntervalSeconds, settings.Matching.SimilarityThreshold, settings.Video.SimilarityThreshold,
        settings.Matching.TextSimilarityThreshold);
    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
    builder.Services.AddWindowsService(options => options.ServiceName = "Kuchma");
    builder.Logging.ClearProviders().AddSerilog()
        .AddFilter<SerilogLoggerProvider>("Microsoft", LogLevel.Warning);
    builder.Services.AddHostedService(provider =>
        new KuchmaService(settings, mode, provider.GetRequiredService<IHostApplicationLifetime>()));
    using var host = builder.Build();
    await host.RunAsync();
    Log.Information("Kuchma stopped exitCode={ExitCode}", Environment.ExitCode);
    return Environment.ExitCode;
}
catch (Exception error)
{
    if (logging) Log.Fatal("Kuchma failed. {Reason}", error is InvalidDataException ? error.Message : error.GetType().Name);
    else Console.Error.WriteLine(error.Message);
    return 1;
}
finally
{
    Log.CloseAndFlush();
}
