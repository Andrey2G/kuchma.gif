# How Kuchma works

1. **First poll.** For each new chat, Kuchma saves the latest message ID and skips existing posts.
2. **Poll for new messages.** Every 60 seconds by default, Kuchma reads newer posts in order. It includes your own posts unless `Telegram.IncludeOwnMessages` is `false`. It skips outgoing GIF and MP4 replies to avoid loops.
3. **Compare within the chat.** Kuchma compares text, URLs, images and enabled video uploads with earlier posts of the same type outside the same album. Messages and media captions share one text history.
4. **Save progress.** Kuchma stores normalized text, links, fingerprints, matches and the last processed message ID in SQLite. Dry runs count toward future matches. Skipped messages also advance the checkpoint.

**Links** must match exactly, including case, query parameters, fragments and trailing slashes. Kuchma reads the destination of linked text and stores eligible URLs without opening them.

Kuchma ignores these Telegram links, including destinations hidden behind caption text, on `t.me`, `telegram.me` and `telegram.dog`.

- [Chat and folder invitations](https://core.telegram.org/api/links#chat-invite-links) such as `t.me/+<hash>`, `t.me/joinchat/<hash>` and `t.me/addlist/<slug>`.
- Channel subscriptions such as `t.me/News`, `t.me/s/News` and `News.t.me`. Telegram uses the [same username format](https://core.telegram.org/api/links#public-username-links) for profiles, so username-only profile links are skipped too.
- Bot referrals such as `t.me/NewsBot?start=campaign` and `t.me/NewsBot/app?startapp=campaign`.

Links to specific posts such as `t.me/News/42` and `t.me/c/1234567890/42`, numeric phone links and article URLs remain eligible.

**Images** score 100% for identical files. Otherwise, both PDQ fingerprints need a quality score of at least 50 and a similarity of at least 95% with the [default settings](configuration.md#matching).

## Text matching

A reader forwards a story from channel A. Another reader pastes a slightly edited version from channel B into the same group. Kuchma compares their wording and links the second post to the earliest qualifying message in that group. It never needs to visit the source channels.

1. Remove URLs, @mentions and short linked subscription labels. Ignore capitalization, punctuation and spacing. Keep numbers. Skip protected and expiring messages.
2. Require at least 12 words and 80 letters or digits after cleanup. Han and kana characters count individually.
3. Compare consecutive three-word phrases. Each occurrence can match once. The score is twice the number of shared phrases divided by the total number of phrases in both messages, expressed as a percentage. If two 22-word messages share 19 of their 20 phrases, they score 95% and qualify at the default threshold.

This detects copied wording and small edits. A translation or a rewrite can fall below the threshold. The score alone cannot establish who wrote a message.

Pastes have no reliable source marker, so the local `texts` table includes **all qualifying messages and captions**, including ordinary conversation. It stores normalized wording, the forward flag, source group or channel and post IDs when available, and the match result. The matcher logs IDs and scores without logging message bodies. It runs locally, independently of Ollama and image OCR.

Text history starts with the next processed post after upgrade. Set [`Matching.TextSimilarityThreshold`](configuration.md#matching) to `0` to stop storing and comparing new text. Existing rows remain in SQLite.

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

Replies are off by default. With `Reply.Enabled` set to `true`, Kuchma sends at most one reply per message or album. Within a message, a matching image or video takes priority, followed by matching text and then a repeated URL. Channel replies appear as comments in the linked discussion.

Normal replies count earlier posts by **any sender in the same chat**. A warning or an active cooldown takes priority.

| Event | Reply |
| --- | --- |
| First appearance in the chat | None |
| First repost | Random GIF |
| Later reposts outside the cooldown | `kuchma.mp4` with sound |
| Same sender repeats the same text, image, video or URL within 60 minutes of a normal reply | `shame.mp4` with “no-no-no” once |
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
