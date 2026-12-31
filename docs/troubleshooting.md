# Troubleshooting

The [example settings](../appsettings.example.json) send application logs to `logs/kuchma.log`. From the repository root, run `tail -F logs/kuchma.log` while testing. If you changed `Logging.File`, use that path.

| Symptom | What to check |
| --- | --- |
| The terminal or journal is quiet | The example sets `Logging.Console` to `false`. Set it to `true` and restart to see application logs there too. Sign-in prompts still appear in the terminal. |
| No new entries in the file | [Validate settings](#offline-checks) and check the [log path and level](configuration.md#logging). The worker needs write access and `Information` or a more detailed level to show poll summaries. |
| `Set TELEGRAM_API_ID and TELEGRAM_API_HASH before signing in.` | [Export both credentials](telegram-setup.md) in the same Bash terminal that starts the client. The API ID must be a positive integer. |
| `No active Telegram dialog found` | [Run `--list-chats`](telegram-setup.md#list-your-chats) with the same account. Replace missing or outdated IDs in `Telegram.Chats` and restart. If the chat is absent, check that the account has joined it. |
| Sign-in works but no media or links appear | `--login` only signs in and checks the chats. With replies off, run the [two-poll test](QUICKSTART.md#4-sign-in-and-test). Use a new unprotected photo or URL. For your own posts, check `Telegram.IncludeOwnMessages`. Older messages stay skipped. |
| `--check` rejects a video tool path | [Install FFmpeg](QUICKSTART.md#video-matching) and set `Video.FfmpegPath` and `Video.FfprobePath` to the full executable paths. The service may have a different `PATH` than your terminal. |
| `videos=0` or `Skipping video` | Check `Video.Enabled`, [supported uploads](workflow.md#video-matching) and the size and duration limits. The worker skips invalid clips, frames above 16,777,216 pixels and processing that exceeds 90 seconds. Try a new short MP4 as a standalone post. |
| A repeated photo, caption or link in an album gets no reply | Check the `Post saved` result for the [whole post](workflow.md#media-posts). Each earlier attachment can match once. Counts must agree for each media type, and short captions must match after cleanup. Try the [album dry run](QUICKSTART.md#test-an-album). |
| `Post saved` shows `complete=False` | Check for a skipped item, a disabled video or an album with only one visible member. Incomplete posts cannot trigger a reply or count as an earlier match. |
| The first copy predates the upgrade and its short caption seems to be missing | Earlier versions did not retain short captions. Kuchma treats missing captions as empty when rebuilding post history from SQLite. |
| A video arrives instead of the first GIF | Dry-run posts count toward the total. Try a fresh URL twice in the same chat. |
| Exact matches still show a percentage | Remove `{similarity}%` from `Reply.ExactTemplate`. If only the old `Reply.LinkTemplate` is set, Kuchma uses it for all exact matches. |
| A match appears in the log but no reply is sent | Dry-run matches stay silent after enabling replies. For new matches, check `Reply.Enabled`, posting permissions and [reply assets](QUICKSTART.md#replies). Channel posts need comments enabled. `Reply suppressed by cooldown` means this sender already received a warning for that content. |
| `Ollama.ContextLength (4096) must be greater than Ollama.MaxTokens (4096).` | Raise `ContextLength` or lower `MaxTokens` to leave room for the image and prompt. For example, use `8192` and `4096` respectively, then run [`--check`](#offline-checks). |
| Ollama stays idle | [Check the endpoint and model](QUICKSTART.md#image-descriptions-with-ollama). Test with a new photo after enabling analysis. Identical files in the same chat reuse saved descriptions. |
| `Ollama analysis failed` | Check the failure stage and [requeue the image](#retry-failed-ollama-images) after correcting the problem. |

## Why did these posts match?

At `Information` level, look for `match=True` on a `Post saved`, `Text` or `Link` entry. Use `current` and `firstSeen` to open both posts in Telegram. Basic groups show numeric IDs instead. The example below wraps one log line for readability.

```text
Post saved chat=-1001234567890 message=102 images=2 videos=0 match=True
similarity=95% firstSeen=https://t.me/c/1234567890/41 queued=True
previousMessage=41 current=https://t.me/c/1234567890/102 reason=whole-post
caption=95% (three-word phrases, min 95%)
pairs=[image 102->43 identical SHA-256 100%, image 103->41 PDQ 98.44% (min 95%)]
```

The album starts at message 102. Its first photo is identical to photo 43 in the earlier album starting at 41. The second photo matches photo 41 visually. The caption sets the overall score of 95%.

- `pairs` lists current → earlier Telegram message IDs. SHA-256 indicates identical files. PDQ measures visual similarity for photos or sampled video frames. Even a 100% PDQ score can come from different files.
- `aligned pixels 99.78% (min 99%, PDQ 90.625%)` means the original fingerprint fell below the photo threshold, but a [comparison of the saved photos](workflow.md#photo-matching) after aligning their edges passed. This works before Ollama runs.
- `caption` shows the wording score, `identical-normalized-text`, `both-empty` or `disabled`.
- Standalone text entries report identical normalized wording or counts of shared three-word phrases and the totals for each message.
- `reason=exact-url` identifies a repeated link. `linkIndex=2` means the second distinct eligible destination in the current message. Match logs omit the URL itself and the message body.
- `queued=True` means a reply was scheduled. A `Post rechecked` entry can update or cancel that match before sending. Check `Reply sent` or `Reply suppressed by cooldown` for the outcome.

## Retry failed Ollama images

`image=4` identifies a SQLite row for an image or video preview. For video retries, enable both `Video.Enabled` and `Video.AnalyzeWithOllama`. A `pending` image retries automatically on a later poll. With `Ollama.MaxRetries` set to `3`, a fourth failure marks it `failed`. Restarting preserves the count. A model load failure or worker shutdown does not consume a retry.

| Log field | Meaning |
| --- | --- |
| `stage=response-json` | Kuchma could not read the Ollama API response or find the message content. |
| `stage=model-json` | The model’s answer could not be parsed as the expected JSON. `jsonLine` and `jsonByte` locate the error. |
| `doneReason=length` | Generation hit a limit. Compare generated `tokens` with `maxTokens`. Ollama also reports input tokens as `promptTokens` when available. |
| `issue=repetitive-output` | A short sequence repeats at least six times in a row over at least 48 characters in a broken response or after cleanup. The next attempt asks for one phrase or value of up to 80 characters, prioritizing the headline or question. The normal retry limit still applies. |
| `responseBytes` | UTF-8 size of the full Ollama response text, including its metadata. |
| `contentBytes`, `contentChars` | Size of the model’s answer inside `message.content`, in UTF-8 bytes and UTF-16 code units respectively. |
| `stage=validation` | The JSON was readable but a required field was missing, invalid or repetitive. Check `issue`. |

To requeue just image 4, run this from the repository root.

```bash
dotnet run --project src/Kuchma -- --retry-failed 4
```

To requeue **all failed images** in the configured chats, omit the ID.

```bash
dotnet run --project src/Kuchma -- --retry-failed
```

The command resets the retry count in SQLite. If the last answer looped, the worker remembers to use the shorter prompt. Telegram replies and checkpoints stay unchanged. The worker processes the images on its next poll with Ollama enabled. Retry before `Storage.RetentionDays` expires. If the file is gone, the command reports it under `missingFiles` and leaves the row failed.

### Inspect successful JSON

With `Ollama.LogSuccessfulResponses` enabled by default, each saved analysis logs the original `message.content` as `successfulJson=` at `Information` level. When Kuchma collapses runs of repeated labels for display, the field becomes `successfulJsonPreview=`. Size and token counts always describe the original answer. Cached results make no new request.

```bash
grep -F ' successfulJson' logs/kuchma.log | tail -n 1
```

Kuchma escapes quotes and line breaks to keep the response on one line. To keep private chat content out of future logs, set both `Ollama.LogSuccessfulResponses` and `Ollama.LogFailedResponses` to `false` and restart.

### Inspect failed JSON

Set `Ollama.LogFailedResponses` to `true` and restart the worker. Look for `failedJson=` or `failedJsonPreview=` at the end of the next parsing or validation warning or error.

```bash
grep -F ' failedJson' logs/kuchma.log | tail -n 1
```

For `stage=model-json` or `stage=validation`, `failedJson` contains the model's answer, even if it ends mid-sentence. For `stage=response-json`, it contains the outer response text. A preview shows one copy of each repeated label run. Kuchma still rejects truncated JSON and keeps response text out of SQLite retry details.

For loops, start with `Ollama.RepeatPenalty` set to `1.15` and `Ollama.MaxTokens` set to `1024`. If useful text is cut off at `maxTokens`, consider raising `Ollama.MaxTokens` while keeping it below `Ollama.ContextLength`. Restart after changes.

Turn this setting off after diagnosis. The output may include private text in the log, its archives and any enabled console or journal. Earlier failures cannot be recovered from the size fields.

## Offline checks

Both commands print to the terminal even when console logging is off. Neither connects to Telegram.

```bash
# Validate settings, enabled reply assets and video tool paths.
dotnet run --project src/Kuchma -- --check

# Check SQLite, show chat checkpoints and verify retained images, previews and originals.
dotnet run --project src/Kuchma -- --verify
```
