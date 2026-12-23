using Kuchma;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

try
{
    var mode = args.FirstOrDefault() ?? "--run";
    if (args.Length > 2 || mode is not ("--check" or "--verify" or "--login" or "--once" or "--run"))
        throw new ArgumentException("Usage: Kuchma [--check|--verify|--login|--once|--run] [settings.json]");

    var path = Path.GetFullPath(args.ElementAtOrDefault(1) ?? "appsettings.json");
    Directory.SetCurrentDirectory(Path.GetDirectoryName(path)!);
    var settings = Settings.Load(path);
    Console.WriteLine($"Chats: {settings.Telegram.Chats.Length}. " +
        $"Replies: {(settings.Reply.Enabled ? "enabled" : "dry run")}. AI: {settings.Ollama.Enabled}.");
    if (mode == "--check") return 0;
    if (mode == "--verify")
    {
        Store.Verify(settings.Storage);
        return 0;
    }

    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
    builder.Services.AddWindowsService(options => options.ServiceName = "Kuchma");
    builder.Services.AddHostedService(provider =>
        new KuchmaService(settings, mode, provider.GetRequiredService<IHostApplicationLifetime>()));
    using var host = builder.Build();
    await host.RunAsync();
    return Environment.ExitCode;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
