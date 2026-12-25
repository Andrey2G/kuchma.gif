# kuchma.gif

Kuchma is a Linux client that uses your Telegram account to spot repeated [text](docs/workflow.md#text-matching), images, [videos](docs/QUICKSTART.md#video-matching) and links within each group or channel. The example configuration starts in dry-run mode. Enable replies to send a GIF or video with a link to the first matching post. Only partial matches show a score by default.

**[Quickstart](docs/QUICKSTART.md)** · [Workflow](docs/workflow.md) · [Telegram setup](docs/telegram-setup.md) · [Configuration](docs/configuration.md) · [Example settings](appsettings.example.json) · [Linux service](docs/QUICKSTART.md#linux-service) · [Troubleshooting](docs/troubleshooting.md)

## How it works

```mermaid
flowchart TD
    A["New message"] --> B["Compare images, videos, text and URLs within this chat"]
    B --> C[("Save the result and message ID in SQLite")]
    C -->|Match and replies enabled| R{"Recent reply to this sender<br/>for this content?"}
    R -->|None| D{"Two or more earlier posts?"}
    R -->|Normal reply| H["Send the warning video once"]
    R -->|Warning| I["Skip the reply"]
    D -->|No| F["Reply with a random GIF"]
    D -->|Yes| G["Reply with a video with sound"]
    C -.->|Descriptions enabled| E["Ollama describes the image or video preview<br/>and extracts visible text"]
```

Kuchma compares the wording of forwards, pasted messages and captions at a 95% threshold by default. It ignores Telegram invitations, username-only links and bot referrals. Links to specific posts still count and must match exactly.

Identical files score 100%. The default PDQ thresholds are 95% for images and 90% across sampled video frames. Video matching is optional and uses FFmpeg. Ollama runs independently of matching.

SQLite stores normalized message text, fingerprints, URLs, matches and checkpoints locally. Set `Matching.TextSimilarityThreshold` to `0` to disable text storage and comparison for new posts.

## Polling and replies

Kuchma starts at each chat’s latest message and checks for new posts every 60 seconds by default (`Telegram.PollingIntervalSeconds`). With [replies enabled](docs/QUICKSTART.md#replies), a second repost by the same sender within an hour triggers one warning and a [cooldown](docs/workflow.md#bot-protection-and-cooldown) for that content in that chat.

## References

- [PDQ](https://github.com/meta/ThreatExchange/blob/main/pdq/README.md) is Meta’s image fingerprinting algorithm. Kuchma uses [PdqHash](https://github.com/crispthinking/PdqHash) to generate the fingerprints.
- [FFmpeg](https://ffmpeg.org/) provides `ffprobe` to check video duration and `ffmpeg` to extract frames.
- [WTelegramClient](https://github.com/wiz0u/WTelegramClient) handles Telegram sign-in, message polling, media downloads, and replies.

## License

Kuchma’s source code and documentation are available under the [MIT License](LICENSE). Third-party media in `assets/` is excluded.
