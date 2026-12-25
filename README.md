# kuchma.gif

Kuchma is a Linux client that uses your Telegram account to spot repeated posts in each group or channel. It compares photos, [videos](docs/QUICKSTART.md#video-matching), captions, [text](docs/workflow.md#text-matching) and links. The example configuration starts in dry-run mode. Enable replies to send a GIF or video with a link to the first matching post.

**[Quickstart](docs/QUICKSTART.md)** · [Workflow](docs/workflow.md) · [Telegram setup](docs/telegram-setup.md) · [Configuration](docs/configuration.md) · [Example settings](appsettings.example.json) · [Linux service](docs/QUICKSTART.md#linux-service) · [Troubleshooting](docs/troubleshooting.md)

## How it works

```mermaid
flowchart TD
    A["Read new messages in one chat"] --> B["Group each album into one post"]
    B --> C{"Media attached?"}
    C -->|Yes| D["Compare all photos, videos<br/>and the combined caption"]
    C -->|No| E["Check for repeated wording<br/>and exact URLs"]
    D --> F[("Save the result and checkpoint in SQLite")]
    E --> F
    F -->|Match and replies enabled| G["Apply the cooldown and<br/>send at most one reply"]
    D -.->|Optional| H["Ollama describes saved media separately"]
```

**An album counts as one post.** A photo on its own and an album containing that photo plus another one are different posts. Reordering the same two photos with the same caption still matches. [See how Kuchma compares media posts](docs/workflow.md#media-posts).

By default, each photo needs 95% similarity, each video needs 90% across sampled frames, and long captions and standalone text need 95%. Video matching is optional and uses FFmpeg. Only partial matches show a score by default.

For messages without media, Kuchma recognizes forwarded or pasted wording and exact links to articles and specific Telegram posts. It skips Telegram invitations, username-only links and bot referrals.

SQLite stores post history, normalized text, fingerprints, URLs and checkpoints locally. Set `Matching.TextSimilarityThreshold` to `0` to stop storing new text and ignore wording, including media captions.

## Polling and replies

Kuchma starts at each chat’s latest message and checks for new posts every 60 seconds by default (`Telegram.PollingIntervalSeconds`). With [replies enabled](docs/QUICKSTART.md#replies), a second repost by the same sender within an hour triggers one warning and a [cooldown](docs/workflow.md#bot-protection-and-cooldown) for that content in that chat.

## References

- [PDQ](https://github.com/meta/ThreatExchange/blob/main/pdq/README.md) is Meta’s image fingerprinting algorithm. Kuchma uses [PdqHash](https://github.com/crispthinking/PdqHash) to generate the fingerprints.
- [FFmpeg](https://ffmpeg.org/) provides `ffprobe` to check video duration and `ffmpeg` to extract frames.
- [WTelegramClient](https://github.com/wiz0u/WTelegramClient) handles Telegram sign-in, message polling, media downloads, and replies.

## License

Kuchma’s source code and documentation are available under the [MIT License](LICENSE). Third-party media in `assets/` is excluded.
