namespace Kuchma;

internal sealed record ReplySettings
{
    public bool Enabled { get; init; }
    public string? Animations { get; init; }
    public string? Animation { get; init; } // Older configurations can still pin a single GIF.
    public string RepeatVideo { get; init; } = "assets/repeat/kuchma.mp4";
    public int CooldownMinutes { get; init; } = 60;
    public string ShameVideo { get; init; } = "assets/repeat/shame.mp4";
    public string ShameTemplate { get; init; } = "no-no-no";
    public string Template { get; init; } = "Баян! Збіг — {similarity}%. Перша публікація — [тут]({first_seen})";

    private readonly string? exactTemplate;
    public string ExactTemplate
    {
        get => exactTemplate ?? "Це ж було вже! Перше згадування — [тут]({first_seen})";
        init => exactTemplate = value;
    }

    // Accept older settings files. ExactTemplate wins regardless of JSON property order.
    public string? LinkTemplate { init => exactTemplate ??= value; }

    public void Validate()
    {
        if (!Template.Contains("{similarity}"))
            throw new InvalidDataException("Reply.Template must include {similarity}.");
        if (string.IsNullOrWhiteSpace(ExactTemplate))
            throw new InvalidDataException("Reply.ExactTemplate cannot be blank.");
        GifFiles();
        if (!RepeatVideo.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || !File.Exists(RepeatVideo))
            throw new InvalidDataException("Reply.RepeatVideo must point to an existing MP4 file.");
        if (TelegramClient.VideoAttribute(RepeatVideo).flags.HasFlag(TL.DocumentAttributeVideo.Flags.nosound))
            throw new InvalidDataException("Reply.RepeatVideo must contain an audio track.");
        if (CooldownMinutes < 0)
            throw new InvalidDataException("Reply.CooldownMinutes cannot be negative.");
        if (CooldownMinutes == 0) return;
        if (string.IsNullOrWhiteSpace(ShameTemplate))
            throw new InvalidDataException("Reply.ShameTemplate cannot be blank.");
        if (!ShameVideo.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || !File.Exists(ShameVideo))
            throw new InvalidDataException("Reply.ShameVideo must point to an existing MP4 file.");
        TelegramClient.VideoAttribute(ShameVideo);
    }

    public string TemplateFor(PendingReply reply) => reply.Score == 100 ? ExactTemplate : Template;

    public string MediaFor(PendingReply reply)
    {
        if (reply.IsRepeat) return RepeatVideo;
        var gifs = GifFiles();
        // The random ID is persisted, so a retry selects the same GIF from an unchanged folder.
        return gifs[reply.RandomId % gifs.Length];
    }

    private string[] GifFiles()
    {
        if (Animations is null && Animation != null)
        {
            if (!Animation.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) || !File.Exists(Animation))
                throw new InvalidDataException("Reply.Animation must point to an existing GIF file.");
            return [Animation];
        }

        var folder = Animations ?? "assets";
        if (!Directory.Exists(folder))
            throw new InvalidDataException("Reply.Animations must point to an existing folder.");
        var gifs = Directory.EnumerateFiles(folder)
            .Where(path => path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal).ToArray();
        if (gifs.Length == 0)
            throw new InvalidDataException("Add at least one GIF file to the Reply.Animations folder.");
        return gifs;
    }
}
