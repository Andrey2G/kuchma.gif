# How Kuchma works

1. **First poll.** For each new chat, Kuchma saves the latest message ID and skips existing posts.
2. **Poll for new messages.** Every 60 seconds by default, Kuchma reads newer posts in order. It includes your own posts unless `Telegram.IncludeOwnMessages` is `false`. It skips outgoing GIF and MP4 reply captions to avoid loops.
3. **Compare within the chat.** Kuchma compares each URL or image with earlier posts outside the same album.
4. **Save progress.** Kuchma stores links, image fingerprints, matches and the last processed message ID in SQLite. Dry runs count toward future matches. Skipped messages also advance the checkpoint.

**Links** must match exactly, including case, query parameters, fragments and trailing slashes. Kuchma reads the destination of linked text and stores URLs without opening them.

**Images** score 100% for identical files. Otherwise, both PDQ fingerprints need a quality score of at least 50 and a similarity of at least 95% with the [default settings](configuration.md#matching).

Optional Ollama analysis saves descriptions and visible text separately. It reuses results for identical files in the same chat, loads the model only for pending images and unloads it after each batch by default.

If analysis fails, Kuchma retries on later polls. After the initial attempt and `Ollama.MaxRetries` retries, the image stays `failed` until you [requeue it](troubleshooting.md#retry-failed-ollama-images). Matching and replies continue independently.

## When does Kuchma reply?

Replies are off by default. With `Reply.Enabled` set to `true`, Kuchma sends at most one reply per message or album. A matching image takes priority over the first repeated URL. Channel replies appear as comments in the linked discussion.

Normal replies count earlier posts by **any sender in the same chat**. A warning or an active cooldown takes priority.

| Event | Reply |
| --- | --- |
| First appearance in the chat | None |
| First repost | Random GIF |
| Later reposts outside the cooldown | `kuchma.mp4` with sound |
| Same sender repeats the same image or URL within 60 minutes of a normal reply | `shame.mp4` with “no-no-no” once |
| Further copies during the 60 minutes after the warning | None. Copies still count and never extend the timer. |

## Bot protection and cooldown

Cooldowns apply only to **the same sender, content and chat**. In this example, links A and B have each appeared once in the chat. Images follow the same rules.

```mermaid
sequenceDiagram
    participant S as Sender
    participant K as Kuchma
    S->>K: 12:00 · Repost link A
    K-->>S: Random GIF
    S->>K: 12:10 · Repost A within 60 minutes
    K-->>S: One warning · shame.mp4 with "no-no-no"
    Note over S,K: Cooldown for A starts at 12:10 and ends at 13:10
    S->>K: 12:20 · Repost link B
    K-->>S: Random GIF · B has its own timer
    S->>K: 13:09 · Repost link A
    Note over S,K: No reply · The deadline stays at 13:10
    S->>K: 13:10 · Repost link A
    K-->>S: Normal replies resume · kuchma.mp4
```

Timers use Telegram post times and survive restarts. If Kuchma cannot identify the sender, normal replies continue. Change both intervals with `Reply.CooldownMinutes` or set it to `0` to disable warnings and cooldowns.
