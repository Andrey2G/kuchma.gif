# kuchma.gif

A Linux client that uses your Telegram account to spot reposted images within each group or channel. It stores matches in SQLite and can reply with a GIF and a similarity score. Optional Ollama descriptions run independently of matching.

## How it works

```mermaid
flowchart TD
    A["New image"] --> B["Compare with earlier images in this chat"]
    B --> C[("Save the result and message ID in SQLite")]
    C -->|Match and replies enabled| D["Reply with kuchma.gif and the score"]
    C -.->|Descriptions enabled| E["Describe the image and extract text with Ollama"]
```

The score is 100% for identical files or the percentage of matching PDQ fingerprint bits for other images, with a default threshold of 95%.

SQLite keeps setup simple by storing checkpoints, image fingerprints, and matches in one local file.

## Polling and replies

The client polls each chat every 60 seconds by default, which you can change with `Telegram.PollingIntervalSeconds` in `appsettings.json`. To reply to matching posts with the GIF and similarity score, add `assets/kuchma.gif` and set `Reply.Enabled` to `true`.

**[Quickstart](QUICKSTART.md)** · [Telegram setup](docs/telegram-setup.md) · [Example settings](appsettings.example.json) · [Linux service](QUICKSTART.md#linux-service) · [Troubleshooting](docs/troubleshooting.md)

## References

- [PDQ](https://github.com/meta/ThreatExchange/blob/main/pdq/README.md) is Meta’s image fingerprinting algorithm. Kuchma uses [PdqHash](https://github.com/crispthinking/PdqHash) to generate the fingerprints.
- [WTelegramClient](https://github.com/wiz0u/WTelegramClient) handles Telegram sign-in, message polling, media downloads, and replies.
