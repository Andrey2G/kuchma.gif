# kuchma.gif

A Linux client that uses your Telegram account to spot repeated images and links within each group or channel. It can reply with a GIF or video and a link to the first matching post. By default, only partial image matches show a similarity score. Optional Ollama image descriptions run independently of matching.

## How it works

```mermaid
flowchart TD
    A["New message"] --> B["Check images and URLs against earlier posts in this chat"]
    B --> C[("Save the result and message ID in SQLite")]
    C -->|Match and replies enabled| R{"Recent reply to this sender for this link or image?"}
    R -->|None| D{"Two or more earlier posts?"}
    R -->|Normal reply| H["Send the warning video once"]
    R -->|Warning| I["Skip the reply"]
    D -->|No| F["Reply with a random GIF"]
    D -->|Yes| G["Reply with a video with sound"]
    C -.->|Image and descriptions enabled| E["Describe the image and extract text with Ollama"]
```

URLs must match exactly. Identical files score 100%. Other images use the percentage of matching PDQ fingerprint bits, with a default threshold of 95%.

SQLite keeps setup simple by storing checkpoints, image fingerprints, URLs, and matches in one local file.

## Polling and replies

The client polls each chat every 60 seconds by default (`Telegram.PollingIntervalSeconds`). With [replies enabled](docs/QUICKSTART.md#5-enable-optional-features), repeated posts of the same link or image by one sender in one chat get a normal reply, then one warning, then an hour of silence (`Reply.CooldownMinutes`).

**[Quickstart](docs/QUICKSTART.md)** · [Workflow](docs/workflow.md) · [Telegram setup](docs/telegram-setup.md) · [Configuration](docs/configuration.md) · [Example settings](appsettings.example.json) · [Linux service](docs/QUICKSTART.md#linux-service) · [Troubleshooting](docs/troubleshooting.md)

## References

- [PDQ](https://github.com/meta/ThreatExchange/blob/main/pdq/README.md) is Meta’s image fingerprinting algorithm. Kuchma uses [PdqHash](https://github.com/crispthinking/PdqHash) to generate the fingerprints.
- [WTelegramClient](https://github.com/wiz0u/WTelegramClient) handles Telegram sign-in, message polling, media downloads, and replies.
