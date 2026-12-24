# How Kuchma works

1. **First poll.** For each new chat, Kuchma saves the latest message ID and skips existing posts.
2. **Poll for new messages.** Every 60 seconds by default, Kuchma reads newer posts in order, including your own.
3. **Compare within the chat.** URLs in messages and captions must match exactly. Identical images score 100%. Other images need at least 95% PDQ similarity by default.
4. **Save progress.** Kuchma stores links, image fingerprints, matches and the last processed message ID in SQLite.

Optional Ollama analysis runs separately. It loads the model only for pending images, saves descriptions and extracted text, and unloads the model by default.

## When does Kuchma reply?

Replies are off by default. With `Reply.Enabled` set to `true`, Kuchma sends at most one reply per message or album. A matching image takes priority over the first repeated URL.

| Event | Reply |
| --- | --- |
| First appearance in the chat | None |
| First repost | Random GIF |
| Later reposts outside the cooldown | `kuchma.mp4` with sound |
| Same sender repeats the same image or URL within 60 minutes of a normal reply | `shame.mp4` with “no-no-no” once |
| Further copies during the 60 minutes after the warning | None. Copies still count and never extend the timer. |

Cooldowns apply only to **the same sender, content and chat**. A warning for link A leaves link B and other senders unaffected. Timers survive restarts.

Change both intervals with `Reply.CooldownMinutes` or set it to `0` to disable warnings and cooldowns. See the [quickstart](QUICKSTART.md) for setup.
