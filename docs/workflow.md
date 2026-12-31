# How Kuchma works

1. **Start at the latest message.** The first poll saves the latest message ID in each new chat and skips existing posts.
2. **Read newer messages.** Every 60 seconds by default, Kuchma reads messages in order. It includes your own posts unless `Telegram.IncludeOwnMessages` is `false`. It skips outgoing GIF and MP4 replies to avoid loops.
3. **Collect each post.** Messages with the same nonzero Telegram `grouped_id` in the same chat form one album, even across history pages. Each ungrouped message forms its own post. If the newest message belongs to an album, Kuchma waits one second and checks for more items before comparing it.
4. **Compare and save.** Kuchma checks earlier posts in this chat and saves the result and checkpoint in SQLite. Dry runs count toward future matches. Skipped messages also advance the checkpoint.

## Media posts

Kuchma compares a single photo, a single video or an entire album against **one earlier complete post at a time**. A shared caption, a repeated URL or a partial overlap between albums cannot trigger a reply. A post is incomplete if an item is skipped or Kuchma receives only one member of a Telegram album.

If another member arrives in a later poll, Kuchma extends the saved album and checks it again. A failed download pauses that chat's replies until the next successful poll. Before retrying a queued reply, Kuchma checks that both posts still qualify. It leaves any reply already sent in Telegram unchanged.

```mermaid
flowchart TD
    A["Collect the full media post"] --> B{"Post complete?"}
    B -->|No| X["Save as incomplete and skip the reply"]
    B -->|Yes| C{"Another earlier complete post<br/>in this chat, oldest first?"}
    C -->|No| N["Save as a new post"]
    C -->|Yes| D{"Same photo count and<br/>same video count?"}
    D -->|No| C
    D -->|Yes| E{"Combined captions match<br/>or text matching is off?"}
    E -->|No| C
    E -->|Yes| F{"Can every item meet its threshold<br/>with a distinct item of its type?"}
    F -->|No| C
    F -->|Yes| G["Keep the first match and its score"]
    G --> H["Check for another qualifying post<br/>to choose the reply media"]
```

**Pairing.** Each photo must match a different earlier photo and each video a different earlier video. Attachment order can change. For example, photos A and B match B and A. Two copies of A cannot both use the same copy of A in an earlier album.

**Captions.** Kuchma [normalizes each Telegram caption](#text-matching) and joins them in message order. Text extracted from the pixels by Ollama has no effect. With text matching enabled, the following rules apply.

| Captions after cleanup | Requirement |
| --- | --- |
| Both empty | Pass |
| Only one empty | Fail |
| Either has fewer than 12 words or fewer than 80 letters and digits combined | Exact same normalized wording |
| Both meet the length minimums | At least `Matching.TextSimilarityThreshold` (95% by default) |

**Score.** For each possible pairing, the lowest score across all pairs and the caption determines the result. Kuchma picks the pairing with the highest result. For example, two photos scoring 98% and 96%, a video scoring 92% and a caption scoring 97% all qualify at the default thresholds. The post scores **92%**. The reply points to the first message of the earliest qualifying post, even if a later copy scored higher.

**Existing history.** On upgrade, Kuchma adds the `posts` and `post_items` tables to SQLite using the saved album IDs, fingerprints, video records and text. It preserves existing data and does not fetch old messages from Telegram for the upgrade. Older versions skipped short captions, so missing captions count as empty. New media replies use `posts.reply_status` and `posts.first_seen_id`. Old per-file match and reply records remain available for reference.

### Photo matching

Identical files score 100%. For different files, both PDQ fingerprints must pass the [quality check](configuration.md#matching) (50 by default). A PDQ score at or above the configured photo threshold (95% by default) qualifies immediately.

Resizing a photo and trimming a narrow border can change its fingerprint. When PDQ reaches 90% but falls short of the configured threshold, Kuchma checks the saved photos directly.

1. Verify both files against their saved SHA-256 hashes. Each must be opaque and at least 256 pixels on both sides. The aspect ratios must agree within 2%.
2. Compare brightness across rows and columns to align the photos, allowing up to 1% off each edge.
3. Divide the overlap into a 64 × 64 grid. Compare the mean red, green and blue values in each cell. A difference above 32 out of 255 in any channel of any cell rejects the pair. This helps catch edits such as a changed word on a meme.
4. Subtract the average absolute channel difference, expressed as a percentage of 255, from 100%. This score must reach **both 99% and the configured photo threshold**.

The log shows both scores for an [aligned match](troubleshooting.md#why-did-these-posts-match). Small details can still disappear in a cell average. If a file has expired, only SHA-256 and PDQ are available, including when rechecking a queued reply. The same caption and album checks apply to all three methods.

## Standalone links

For messages without media, a URL can trigger a reply when it matches a URL from another message without media. The URLs must match exactly, including case, query parameters, fragments and trailing slashes. Kuchma reads the destination of linked text without opening it. If both text and a URL match, the text match takes priority.

Kuchma ignores these Telegram links, including destinations hidden behind caption text, on `t.me`, `telegram.me` and `telegram.dog`.

- [Chat and folder invitations](https://core.telegram.org/api/links#chat-invite-links) such as `t.me/+<hash>`, `t.me/joinchat/<hash>` and `t.me/addlist/<slug>`.
- Channel subscriptions such as `t.me/News`, `t.me/s/News` and `News.t.me`. Telegram uses the [same username format](https://core.telegram.org/api/links#public-username-links) for profiles, so username-only profile links are skipped too.
- Bot referrals such as `t.me/NewsBot?start=campaign` and `t.me/NewsBot/app?startapp=campaign`.

Links to specific posts such as `t.me/News/42` and `t.me/c/1234567890/42`, numeric phone links and article URLs remain eligible.

## Text matching

A reader forwards a text story from channel A. Another reader pastes a slightly edited version from channel B into the same group. Kuchma compares their wording and links the second post to the earliest qualifying text message in that group. It never needs to visit the source channels. Media captions are compared only as part of their media posts.

1. Skip protected and expiring messages. Remove URLs, @mentions and short linked subscription labels. Ignore capitalization, punctuation and spacing. Keep numbers.
2. Require at least 12 words and 80 letters or digits after cleanup for standalone text matching. Han and kana characters count individually. Short [media captions](#media-posts) use exact comparison.
3. Compare consecutive three-word phrases. Each occurrence can match once. The score is twice the number of shared phrases divided by the total number of phrases in both messages, expressed as a percentage. If two 22-word messages share 19 of their 20 phrases, they score 95% and qualify at the default threshold.

This detects copied wording and small edits. A translation or a rewrite can fall below the threshold. The score alone cannot establish who wrote a message.

Pastes have no reliable source marker, so SQLite stores normalized wording for **all qualifying messages**, including ordinary conversation, and captions for media posts. Telegram can supply a forward flag and source group or channel and post IDs. The matcher logs IDs and scores without logging message bodies. It runs locally, independently of Ollama and image OCR.

Set [`Matching.TextSimilarityThreshold`](configuration.md#matching) to `0` to stop storing and comparing new text. Media posts then match on their attachments alone. Existing rows remain in SQLite.

## Video matching

With [video matching enabled](QUICKSTART.md#video-matching), Kuchma processes MP4, MOV, WebM, MKV and AVI uploads. It skips protected or temporary media, animations, stickers and round video messages. A skipped or disabled video makes its media post ineligible for a reply, even if a caption or URL repeats.

1. Check the size and duration limits. Identical files in the same chat score 100% by SHA-256 and can reuse a saved preview.
2. For new files, `ffprobe` checks the duration and `ffmpeg` samples 10 frames by default. Kuchma compares frames in order when the shorter clip is at least 95% as long as the longer one.
3. At least half the frame pairs, with a minimum of three, must meet `Matching.MinimumQuality`. An average PDQ similarity of 90% or more qualifies by default.

Audio has no effect on visual similarity. Brief edits between samples can go unnoticed. Kuchma saves a JPEG preview and deletes the original by default. Fingerprints stay in SQLite after files expire.

## Optional descriptions

Ollama receives an image or one preview of up to six video frames in time order. Kuchma asks for a short description and relevant text in the original language, including captions, comments, dates and technical labels. The prompt asks the model to skip interface elements, usernames and reaction counters.

For maps, the prompt prioritizes the title or question over repeated labels. For a complete answer, Kuchma removes duplicate lines and collapses runs of four or more copies of the same word (2–32 letters). Short emphasis and numbers such as dates are preserved. It keeps the first occurrence of each part code such as `1N5822`, including across lines. Different suffixes such as `1N5822-A` stay distinct.

Kuchma checks the cleaned answer for remaining repetition loops before saving up to 1,000 characters of extracted text. An incomplete JSON answer goes through the [retry process](troubleshooting.md#retry-failed-ollama-images). After a loop the retry asks for a single phrase, preferably the main headline or question.

Kuchma reuses results for identical files in the same chat, loads the model only for pending work and unloads it after each batch by default.

If analysis fails, Kuchma retries on later polls. After the initial attempt and `Ollama.MaxRetries` retries, the image stays `failed` until you [requeue it](troubleshooting.md#retry-failed-ollama-images). Matching and replies continue independently.

## When does Kuchma reply?

Replies are off by default. With `Reply.Enabled` set to `true`, Kuchma sends at most one reply per post, including an entire album. Channel replies appear as comments in the linked discussion. A failed send can retry on a later poll using the saved reply ID.

Normal replies count earlier posts by **any sender in the same chat**. A warning or an active cooldown takes priority.

| Event | Reply |
| --- | --- |
| First appearance in the chat | None |
| First repost | Random GIF |
| Later reposts outside the cooldown | `kuchma.mp4` with sound |
| Same sender repeats the same post within 60 minutes of a normal reply | `shame.mp4` with “no-no-no” once |
| Further copies during the 60 minutes after the warning | None. Copies still count and never extend the timer. |

## Bot protection and cooldown

Cooldowns apply only to **the same sender, content and chat**. In this example, links A and B have each appeared once in the chat. Text and media posts follow the same rules.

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
