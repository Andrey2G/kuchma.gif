# kuchma.gif

Kuchma is a Linux client that uses your Telegram account to spot repeated images and links within each group or channel. The example configuration starts in dry-run mode. Enable replies to send a GIF or video with a link to the first matching post. Only partial image matches show a score by default.

**[Quickstart](docs/QUICKSTART.md)** · [Workflow](docs/workflow.md) · [Telegram setup](docs/telegram-setup.md) · [Configuration](docs/configuration.md) · [Example settings](appsettings.example.json) · [Linux service](docs/QUICKSTART.md#linux-service) · [Troubleshooting](docs/troubleshooting.md)

## How it works

```mermaid
flowchart TD
    A["New message"] --> B["Compare images and URLs within this chat"]
    B --> C[("Save the result and message ID in SQLite")]
    C -->|Match and replies enabled| R{"Recent reply to this sender<br/>for this link or image?"}
    R -->|None| D{"Two or more earlier posts?"}
    R -->|Normal reply| H["Send the warning video once"]
    R -->|Warning| I["Skip the reply"]
    D -->|No| F["Reply with a random GIF"]
    D -->|Yes| G["Reply with a video with sound"]
    C -.->|Image and descriptions enabled| E["Describe the image and extract text with Ollama"]
```

URLs must match exactly. Identical files score 100%. Other images need at least 95% matching PDQ fingerprint bits by default. Optional Ollama analysis runs independently of matching.

SQLite keeps setup simple by storing checkpoints, image fingerprints, URLs, and matches in one local file.

## Polling and replies

Kuchma starts at each chat’s latest message and checks for new posts every 60 seconds by default (`Telegram.PollingIntervalSeconds`). With [replies enabled](docs/QUICKSTART.md#replies), a second repost by the same sender within an hour triggers one warning and a [cooldown](docs/workflow.md#bot-protection-and-cooldown) for that image or link in that chat.

## References

- [PDQ](https://github.com/meta/ThreatExchange/blob/main/pdq/README.md) is Meta’s image fingerprinting algorithm. Kuchma uses [PdqHash](https://github.com/crispthinking/PdqHash) to generate the fingerprints.
- [WTelegramClient](https://github.com/wiz0u/WTelegramClient) handles Telegram sign-in, message polling, media downloads, and replies.
