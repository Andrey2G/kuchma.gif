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
    if (args.Length > 2 || mode is not ("--check" or "--verify" or "--list-chats" or "--login" or "--once" or "--run"))
        throw new ArgumentException("Usage: Kuchma [--check|--verify|--list-chats|--login|--once|--run] [settings.json]");

    var path = Path.GetFullPath(args.ElementAtOrDefault(1) ?? "appsettings.json");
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
            $"IncludeOwnMessages: {settings.Telegram.IncludeOwnMessages}. " +
            $"Replies: {(settings.Reply.Enabled ? "enabled" : "dry run")}. " +
            $"CooldownMinutes: {settings.Reply.CooldownMinutes}. AI: {settings.Ollama.Enabled}.");
        if (mode == "--verify") Store.Verify(settings.Storage);
        return 0;
    }

    Log.Information("Kuchma {Version} started mode={Mode} chats={ChatCount} includeOwnMessages={IncludeOwnMessages} " +
        "replies={Replies} cooldownMinutes={CooldownMinutes} AI={AI} interval={Interval}s threshold={Threshold}%",
        typeof(KuchmaService).Assembly.GetName().Version!.ToString(3), mode, settings.Telegram.Chats.Length,
        settings.Telegram.IncludeOwnMessages, settings.Reply.Enabled ? "enabled" : "dry run",
        settings.Reply.CooldownMinutes, settings.Ollama.Enabled,
        settings.Telegram.PollingIntervalSeconds, settings.Matching.SimilarityThreshold);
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
