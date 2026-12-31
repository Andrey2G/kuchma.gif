# appsettings.json reference

[Telegram](#telegram) · [Matching](#matching) · [Video](#video) · [Reply](#reply) · [Ollama](#ollama) · [Storage](#storage) · [Logging](#logging)

Start with [appsettings.example.json](../appsettings.example.json) and replace the sample chat IDs. The tables show the **built-in defaults** used when a setting is omitted. The example overrides `Reply.Template` and `Logging.Console`. Names are case-sensitive. Unknown settings fail validation.

The similarity thresholds, `Ollama.Temperature` and `Ollama.RepeatPenalty` accept decimals. Use whole numbers for other numeric settings. Relative paths start in the directory containing `appsettings.json`. Keep [Telegram credentials](telegram-setup.md#2-set-the-credentials) in environment variables.

After editing, validate the file from the repository root, then restart the worker. This check runs offline.

```bash
dotnet run --project src/Kuchma -- --check
```

## Telegram

| Setting | Default | What it controls |
| --- | --- | --- |
| `DeviceModel` | `kuchma.gif` | Device name shown in Telegram → Settings → Devices. Must contain text. |
| `Chats` | Required for the worker | Array of unique negative IDs, such as `[-1001234567890, -123]`. [Run `--list-chats`](telegram-setup.md#list-your-chats) to get the IDs before configuring this list. Each chat has its own history. |
| `IncludeOwnMessages` | `true` | Include your own text, links, photos and videos. Kuchma skips outgoing GIF and MP4 replies to avoid loops. |
| `PollingIntervalSeconds` | `60` | Seconds between polls, from `1` to `86400`. |
| `InitialHistoryLimit` | `1000` | Legacy setting. Limits how many messages to read when resuming an interrupted import. Must be at least `0`. New chats always start at the latest message. |

## Matching

[Media posts](workflow.md#media-posts) must have the same number of photos and the same number of videos. Each attachment must meet its own threshold with a distinct earlier attachment of the same type. Kuchma also checks the combined caption when text matching is enabled.

| Setting | Default | What it controls |
| --- | --- | --- |
| `SimilarityThreshold` | `95` | Minimum [photo similarity](workflow.md#photo-matching), above `0` and up to `100` percent. A PDQ score equal to the threshold qualifies. The additional check for slightly cropped photos requires at least 99% or this threshold, whichever is higher. |
| `MinimumQuality` | `50` | Minimum PDQ fingerprint quality for both images or both frames in a pair, from `0` to `100`. Identical files match even below this limit. |
| `TextSimilarityThreshold` | `95` | Minimum [text similarity](workflow.md#text-matching) in percent for standalone messages and long captions, up to `100`. Short captions must match exactly after cleanup. Set `0` to ignore captions and disable new text storage and matching. |

Standalone [URL matches](workflow.md#standalone-links) always require an exact match. A repeated URL in a caption cannot trigger a reply on its own.

## Video

[Install FFmpeg](QUICKSTART.md#video-matching) to process new video uploads. Kuchma checks these settings only when video matching is enabled. Sending an MP4 as a reply works independently.

| Setting | Default | What it controls |
| --- | --- | --- |
| `Enabled` | `false` | Include videos in matching. When disabled, a post containing a video cannot qualify, even if its photos or caption match. |
| `FfmpegPath` | `ffmpeg` | Frame extraction executable on `PATH` or a path such as `/usr/bin/ffmpeg`. |
| `FfprobePath` | `ffprobe` | Stream and duration inspection executable on `PATH` or a path such as `/usr/bin/ffprobe`. |
| `MaxFileSizeMB` | `100` | Maximum download size in MB. Must be positive. |
| `MaxDurationSeconds` | `300` | Maximum clip length in seconds. Must be positive. |
| `SampleFrames` | `10` | Number of evenly spaced frames to sample, from `3` to `30`. More frames take longer. |
| `SimilarityThreshold` | `90` | Minimum average PDQ similarity for [matching videos](workflow.md#video-matching), above `0` and up to `100` percent. |
| `AnalyzeWithOllama` | `true` | With `Ollama.Enabled`, send one JPEG preview of up to six frames for description and text extraction. Audio stays local. |
| `KeepOriginal` | `false` | Save the original clip beside its JPEG preview. Otherwise Kuchma deletes the download after processing. Both files follow `Storage.RetentionDays`. |

## Reply

Kuchma checks the captions and media files when `Reply.Enabled` is `true`.

| Setting | Default | What it controls |
| --- | --- | --- |
| `Enabled` | `false` | Set to `true` to post from your account. A dry run saves matches and advances checkpoints without sending replies. |
| `Animations` | `assets` | Folder containing at least one GIF. Kuchma picks one at random for the first repost. |
| `RepeatVideo` | `assets/repeat/kuchma.mp4` | MP4 with audio for normal replies from the third appearance onward. |
| `CooldownMinutes` | `60` | Window for a repeat warning and duration of silence after the warning, per sender, content and chat. Set to `0` to disable both. [See the timeline](workflow.md#bot-protection-and-cooldown). |
| `ShameVideo` | `assets/repeat/shame.mp4` | Warning MP4. It can be silent. Required when the cooldown is enabled. |
| `ShameTemplate` | `no-no-no` | Warning caption. Must contain text when the cooldown is enabled. |
| `Template` | See below | Reply caption for text or media posts scoring below 100%. Must include `{similarity}`. |
| `ExactTemplate` | See below | Reply caption for posts scoring 100% and repeated standalone URLs. Must contain text. |
| `Animation` | Unset | Legacy path to a single GIF. Used only when `Animations` is omitted. |
| `LinkTemplate` | Unset | Legacy fallback for `ExactTemplate`. An explicit `ExactTemplate` takes priority. |

**Built-in captions inside `Reply`**

```json
{
  "Template": "Баян! Збіг — {similarity}%. Перша публікація — [тут]({first_seen})",
  "ExactTemplate": "Це ж було вже! Перше згадування — [тут]({first_seen})"
}
```

The example file uses “Рівень кучмізму” in place of “Збіг —” in `Template`. You can customize both captions.

- `{similarity}%` displays the score with a percent sign. For a media post this is the lowest score among the matched attachment pairs and the caption.
- `{first_seen}` links to the first message of the earliest matching post in the chat, including the first item of an album. Use `[тут]({first_seen})` to make **тут** clickable, or `{first_seen}` alone to show the URL.

For channels and supergroups, captions and the `firstSeen` log field use [Telegram’s numeric message links](https://core.telegram.org/api/links#message-links). For example, chat `-1001234567890` and original message `42` give `https://t.me/c/1234567890/42`. Basic groups show `#42` in captions and `firstSeen=42` in logs.

## Ollama

Kuchma validates these settings even when analysis is off. Matching works independently of Ollama.

| Setting | Default | What it controls |
| --- | --- | --- |
| `Enabled` | `false` | Describe new images and eligible video previews and extract [meaningful text](workflow.md#optional-descriptions) in every configured chat. Files saved while disabled stay skipped. Identical files in the same chat reuse completed results. |
| `Endpoint` | `http://localhost:11434` | HTTP or HTTPS base URL reachable from Kuchma. Use the exposed port and omit `/api`. [Check the endpoint](QUICKSTART.md#image-descriptions-with-ollama). |
| `Model` | `qwen3-vl:2b-instruct` | Name and tag of the vision model installed on the Ollama server. |
| `ContextLength` | `4096` | Context window in tokens. Must be greater than `MaxTokens`. |
| `Temperature` | `0` | Controls how much the wording varies. Use `0` for more consistent descriptions. Negative values are invalid. |
| `RepeatPenalty` | `1.15` | Sets Ollama’s [`repeat_penalty`](https://docs.ollama.com/modelfile#valid-parameters-and-values). Values above `1` discourage repetition. Use `1` for no penalty. Must be finite and positive. |
| `MaxTokens` | `1024` | Output token budget for the entire JSON answer. Must be positive and below `ContextLength`. Kuchma stores up to 1,000 characters of extracted text. |
| `MaxRetries` | `3` | Retries after the first failed analysis, one per later poll. The default allows four attempts in total. Set to `0` for one attempt. [Retry manually](troubleshooting.md#retry-failed-ollama-images). |
| `LogSuccessfulResponses` | `true` | Include the [model response](troubleshooting.md#inspect-successful-json) in `Information` logs after saving an analysis. Set to `false` to hide successful responses. |
| `LogFailedResponses` | `false` | Include the [failed JSON](troubleshooting.md#inspect-failed-json) in warning and error logs. Enable temporarily because the output can contain private chat text. |
| `MaxImageDimension` | `1024` | Longest side in pixels of the copy sent to Ollama, from `1` to `8192`. The downloaded file stays unchanged. |
| `KeepAlive` | `5m` | How long Ollama keeps an idle model loaded. Use `1`–`99999` followed by `s`, `m` or `h`, such as `30s`. |
| `UnloadAfterProcessing` | `true` | Request immediate unloading after each batch to free memory. Set to `false` to let `KeepAlive` control unloading. |

## Storage

| Setting | Default | What it controls |
| --- | --- | --- |
| `Database` | `data/kuchma.db` | SQLite file for checkpoints, post and album history, normalized text and captions, forward metadata, links, fingerprints, descriptions, replies and cooldowns. |
| `Images` | `data/images` | Folder for images, video previews and any kept originals, organized by chat ID. |
| `RetentionDays` | `30` | Days to keep files after download, from `0` to `365000`. Set to `0` to keep them indefinitely. Cleanup preserves files with pending work and keeps the matching history in SQLite. |

## Logging

The example sets `Logging.Console` to `false`, so `--login`, `--once` and `--run` log to the file only. Sign-in prompts and output from `--list-chats`, `--retry-failed`, `--check` and `--verify` still appear in the terminal.

| Setting | Default | What it controls |
| --- | --- | --- |
| `Level` | `Information` | Minimum severity. Choose `Verbose`, `Debug`, `Information`, `Warning`, `Error` or `Fatal`. `Critical` also means `Fatal`. Use `Information` for [match details](troubleshooting.md#why-did-these-posts-match) and `Debug` for checkpoints. |
| `Console` | `true` | Set to `true` to also print log entries to the terminal or systemd journal. |
| `File` | `logs/kuchma.log` | Active log file. The name must end in `.log` and stays the same after rotation. |
| `MaxFileSizeMB` | `10` | Rotate the log before the next entry once it reaches this size in MB. Minimum `1`. |
| `MaxArchiveFiles` | `5` | Number of rotated logs to keep in the `archive/` folder beside the active log, from `1` to `1000`. |
