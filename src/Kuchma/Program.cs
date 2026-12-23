using Kuchma;

try
{
    var settings = Settings.Load(args.FirstOrDefault() ?? "appsettings.json");
    Console.WriteLine($"Chats: {settings.Telegram.Chats.Length}. " +
        $"Replies: {(settings.Reply.Enabled ? "enabled" : "dry run")}. AI: {settings.Ollama.Enabled}.");
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
