# How Kuchma works

1. **First poll.** For each new chat, Kuchma saves the latest message ID and skips existing posts.
2. **Poll for new messages.** Every 60 seconds by default, Kuchma reads newer posts in order. It includes your own posts unless `Telegram.IncludeOwnMessages` is `false`. It skips outgoing GIF and MP4 replies to avoid loops.
3. **Compare within the chat.** Kuchma compares each URL, image or enabled video upload with earlier posts of the same type outside the same album.
4. **Save progress.** Kuchma stores links, fingerprints, matches and the last processed message ID in SQLite. Dry runs count toward future matches. Skipped messages also advance the checkpoint.

**Links** must match exactly, including case, query parameters, fragments and trailing slashes. Kuchma reads the destination of linked text and stores URLs without opening them.

**Images** score 100% for identical files. Otherwise, both PDQ fingerprints need a quality score of at least 50 and a similarity of at least 95% with the [default settings](configuration.md#matching).

## Video matching

With [video matching enabled](QUICKSTART.md#video-matching), Kuchma processes MP4, MOV, WebM, MKV and AVI uploads. It skips protected or temporary media, animations, stickers and round video messages. Eligible links in captions still count when a clip is skipped.

1. Check the size and duration limits. Identical files in the same chat score 100% by SHA-256 and can reuse a saved preview.
2. For new files, `ffprobe` checks the duration and `ffmpeg` samples 10 frames by default. Kuchma compares frames in order when the shorter clip is at least 95% as long as the longer one.
3. At least half the frame pairs, with a minimum of three, must meet `Matching.MinimumQuality`. An average PDQ similarity of 90% or more qualifies by default.

Audio has no effect on visual similarity. Brief edits between samples can go unnoticed. Kuchma saves a JPEG preview and deletes the original by default. Fingerprints stay in SQLite after files expire.

## Optional descriptions

Ollama receives an image or one preview of up to six video frames in time order. Kuchma asks for a short description and relevant text in the original language, including captions, comments, dates and technical labels. The prompt asks the model to skip interface elements, usernames and reaction counters.

For a complete answer, Kuchma keeps the first occurrence of each part code such as `1N5822`, including across lines. It rejects remaining repetition loops, removes duplicate lines and saves up to 1,000 characters of extracted text. Different suffixes such as `1N5822-A` stay distinct.

Kuchma reuses results for identical files in the same chat, loads the model only for pending work and unloads it after each batch by default.

If analysis fails, Kuchma retries on later polls. After the initial attempt and `Ollama.MaxRetries` retries, the image stays `failed` until you [requeue it](troubleshooting.md#retry-failed-ollama-images). Matching and replies continue independently.

## When does Kuchma reply?

Replies are off by default. With `Reply.Enabled` set to `true`, Kuchma sends at most one reply per message or album. A matching image or video takes priority over a repeated URL in its caption. Channel replies appear as comments in the linked discussion.

Normal replies count earlier posts by **any sender in the same chat**. A warning or an active cooldown takes priority.

| Event | Reply |
| --- | --- |
| First appearance in the chat | None |
| First repost | Random GIF |
| Later reposts outside the cooldown | `kuchma.mp4` with sound |
| Same sender repeats the same image, video or URL within 60 minutes of a normal reply | `shame.mp4` with “no-no-no” once |
| Further copies during the 60 minutes after the warning | None. Copies still count and never extend the timer. |

## Bot protection and cooldown

Cooldowns apply only to **the same sender, content and chat**. In this example, links A and B have each appeared once in the chat. Images and videos follow the same rules.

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
