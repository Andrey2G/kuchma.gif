namespace Kuchma;

internal sealed record ReplySettings
{
    public bool Enabled { get; init; }
    public string? Animations { get; init; }
    public string? Animation { get; init; } // Older configurations can still pin a single GIF.
    public string RepeatVideo { get; init; } = "assets/kuchma.mp4";
    public string Template { get; init; } = "Баян! Збіг — {similarity}%. Перша публікація — [тут]({first_seen})";
    public string LinkTemplate { get; init; } = "Це ж було вже! Перше згадування — [тут]({first_seen})";

    public void Validate()
    {
        if (!Template.Contains("{similarity}"))
            throw new InvalidDataException("Reply.Template must include {similarity}.");
        if (!LinkTemplate.Contains("{first_seen}") || LinkTemplate.Contains("{similarity}"))
            throw new InvalidDataException("Reply.LinkTemplate must include {first_seen} and omit {similarity}.");
        GifFiles();
        if (!RepeatVideo.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || !File.Exists(RepeatVideo))
            throw new InvalidDataException("Reply.RepeatVideo must point to an existing MP4 file.");
        TelegramClient.VideoAttribute(RepeatVideo);
    }

    public string TemplateFor(PendingReply reply) => reply.IsLink ? LinkTemplate : Template;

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
