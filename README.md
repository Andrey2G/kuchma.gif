# kuchma.gif

A self-hosted Telegram client that detects reposted images in selected chats, remembers their history, and replies with `kuchma.gif` and a visual similarity score.

**Status — implemented, pending live checks on your account and target hardware.** Replies and image descriptions default to off. The local tests use simulated Telegram and Ollama calls.

The client signs in with your personal Telegram account. If someone posts a photo that appeared earlier **in the same chat**, the client can reply to the new post with the animation and a caption such as *Баян! Збіг — 97.66%*. The first appearance of that photo in a different chat starts a separate history.

## Quick start

The [Telegram setup and first repost test](docs/telegram-setup.md) walks you through getting an API ID and hash, choosing a chat, and detecting a duplicate without sending a reply.

Use the .NET 10 SDK or a newer SDK with .NET 10 installed. Run these commands in the repository root.

```powershell
dotnet test Kuchma.slnx
dotnet run --project src/Kuchma -- --check appsettings.example.json
```

The check should print `Chats: 2. Replies: dry run. AI: False.` and exit without connecting to Telegram. For a first login on Windows, copy the example once.

```powershell
Copy-Item -LiteralPath appsettings.example.json -Destination appsettings.json
```

1. Edit `appsettings.json`. Replace the example IDs with your own active dialogs. Use signed Telegram IDs, e.g. `-123` for basic group 123 and `-1000000000123` for channel or supergroup 123. Set `InitialHistoryLimit` to zero to start with future posts only. Paths are relative to the settings file.
2. Set `TELEGRAM_API_ID` and `TELEGRAM_API_HASH` in the process environment using your [Telegram app credentials](https://my.telegram.org). Optionally set `TELEGRAM_PHONE`. Keep the local settings, credentials, and `data/kuchma.session` private.
3. Run `dotnet run --project src/Kuchma -- --login` interactively. Follow the hidden prompts and confirm the number of resolved chats. A second run should reuse the session.
4. Run `dotnet run --project src/Kuchma -- --once` for one poll or `dotnet run --project src/Kuchma -- --run` for continuous polling. The default is `--run`. Stop with Ctrl+C. Use only one worker per account.
5. Test in a controlled chat first. To allow replies, supply your own `assets/kuchma.gif` and set `Reply.Enabled` to `true`. To enable eligible descriptions, install Ollama, run `ollama pull qwen3-vl:2b-instruct`, set `Ollama.AllowedChatIds`, then enable `Ollama.Enabled`. Restart after changing settings.

Dry-run mode still downloads and indexes media. A match observed while replies are disabled is never queued for later sending. If replies were previously enabled, pending retries remain paused until re-enabled.

## How it works

One .NET 10 application runs the polling loop and keeps its state in SQLite. Matching and replies work even when Ollama is offline. Optional image descriptions run separately in the same application.

```mermaid
flowchart TD
    poll["Poll from each chat's checkpoint"] --> photo{"Image?"}
    photo -->|No| skip["Advance checkpoint"]
    photo -->|Yes| download["Download and compute SHA-256 and PDQ"]
    download --> compare["Find the closest earlier image in this chat"]
    compare --> save[("Save result, pending work and checkpoint in SQLite")]
    save --> reply{"Reply due?"}
    reply -->|Yes| send["Reply to the new post with kuchma.gif and score"]
    reply -->|No| quiet["No post"]
    save -.-> batch{"AI work due?"}
    batch -->|No| idle["No Ollama calls"]
    batch -->|Yes| load["Load Qwen once"]
    load --> analyze["Describe each image and save its text"]
    analyze --> unload["Unload Qwen"]
```

The dotted branch reads pending work across all configured chats. It runs independently of the reply decision. A poll with no new images and no pending work makes **zero Ollama requests**.

| Component | Responsibility |
| --- | --- |
| [WTelegramClient](https://github.com/wiz0u/WTelegramClient) | Sign in through MTProto, read history, download media, and send replies |
| [PdqHash](https://github.com/crispthinking/PdqHash) and SHA-256 | Find visually similar images and byte-for-byte duplicates |
| SQLite via `Microsoft.Data.Sqlite` | Store checkpoints, fingerprints, matches, reply state, and descriptions |
| Local filesystem | Keep downloaded originals during the retention period and the supplied `assets/kuchma.gif` |
| [Ollama](https://docs.ollama.com/capabilities/vision) and Qwen3-VL | Optionally describe images and transcribe visible text in its original language |

## Polling and replies

1. Sign in once using your own [Telegram application credentials](https://my.telegram.org) and save a dedicated user session. No bot token is needed. Keep credentials, session files, the database, and downloaded media out of version control.
2. Poll the configured chats every 30 seconds. On the first run, record the latest message ID as the boundary for each chat. Optionally index up to 1,000 recent messages through that boundary **without replying**. Preserve the boundary across restarts. A history limit of zero starts with future messages only.
3. [Page through history](https://core.telegram.org/api/offsets) above the saved checkpoint and process messages oldest first. Accept Telegram photos and JPEG, PNG, WebP or BMP documents. Skip outgoing, protected, disappearing, sticker, animated, corrupt, and unrelated media. The decoder accepts up to 64 MiB and 32 megapixels. Advance the checkpoint for skipped messages too.
4. Download each image, find its best earlier match, then commit the image record, any pending work, and the chat checkpoint in one SQLite transaction. A temporary download failure pauses that chat at the failed message. Other chats can continue.
5. Send pending replies after the commit. Store the Telegram [`random_id`](https://core.telegram.org/method/messages.sendMedia) before sending and reuse it on retries. Respect Telegram flood waits. Dry runs record the proposed match without queuing a future send.

| Source | Where the reply goes |
| --- | --- |
| Group or supergroup | Directly to the new message containing the matching image |
| Channel with comments | To that post's forwarded message in the [linked discussion group](https://core.telegram.org/api/discussion), resolved with `messages.getDiscussionMessage` |
| Comments disabled or posting forbidden | Keep the match locally and skip the reply |

Always use the **original chat ID** for matching, even when the reply goes to another peer. Exclude other images in the same album from comparison and send at most one reply per album. Use a [captioned animation](https://core.telegram.org/tdlib/docs/classtd_1_1td__api_1_1input_message_animation.html) so the GIF and percentage appear together. A Telegram sticker would require a separate text message.

## How a match is scored

**SHA-256** identifies identical files. A byte-for-byte match scores 100% and can reuse a completed description within the same authorized chat. Recompression changes the file bytes, so the client also calculates **PDQ**.

[Meta's PDQ](https://github.com/meta/ThreatExchange/blob/main/pdq/README.md) converts the image to grayscale, reduces it, and uses a discrete cosine transform to capture visual patterns. It produces a 256-bit fingerprint and a quality score. The number of bits that differ between two fingerprints is their *Hamming distance*.

`similarity = 100 × (1 − differing bits / 256)`

| Differing bits | Fingerprint similarity | At a 95% threshold |
| ---: | ---: | --- |
| 6 | 97.66% | Reply |
| 12 | 95.31% | Reply |
| 16 | 93.75% | Skip |
| 32 | 87.50% | Skip |

For a near match, require both quality scores to be at least 50. Choose the smallest distance among earlier images in the same chat. Apply the threshold before rounding the displayed percentage. Start at **95%**, which allows up to 12 differing bits. Review dry-run results before lowering it toward 85%.

The percentage measures fingerprint agreement. It cannot tell us the probability of a repost. Resizing and recompression are good test cases. Cropping can hide a match, and two memes with the same background and different jokes can score highly. **Qwen never decides whether to reply.** A PDQ match alone cannot justify copying text from another image.

### Why SQLite is enough

PDQ creates fingerprints. [Qdrant](https://qdrant.tech/documentation/manage-data/collections/) stores and searches vectors supplied to it. The first version can read the current chat's fingerprints from SQLite and compare them in the application. At 32 bytes each, 100,000 raw fingerprints take about 3.05 MiB.

Add a vector index only if measured search time becomes a problem or the goal expands to finding images by meaning. Neither embeddings nor a Qdrant server are required for repost detection or storing descriptions.

### Persistent state

| Table | Fields to keep |
| --- | --- |
| `chats` | `chat_id`, title, last processed message ID, initial history boundary, update time |
| `images` | Internal ID, source chat and message IDs, Telegram media and album IDs, date, relative file path, SHA-256, PDQ fingerprint and quality |
| `images` — match and reply | Earlier image ID, similarity, reply status, send random ID, sent message ID |
| `images` — optional analysis | Description, extracted text, analysis status |

Keep two tables. Make `(chat_id, message_id)` unique in `images` so replaying a page cannot create duplicate records. Keep relative paths to simplify migration. The worker checks retention at startup and daily thereafter. It removes originals older than `Storage.RetentionDays` only after pending work finishes. Set this value to zero to disable cleanup. Retain fingerprints and message references for future matching.

## Optional image descriptions

[Telegram's API terms](https://core.telegram.org/api/terms) and [content licensing terms](https://telegram.org/tos/content-licensing) restrict AI processing of Telegram data, including deployment. Running locally provides no stated exemption. Leave analysis disabled unless an applicable exception covers the content and the relevant users' informed, ongoing consent is in place. Check eligibility per chat before queuing or retrying analysis.

Start with **`qwen3-vl:2b-instruct`** for a one-sentence description and visible text. Use the explicit [Instruct tags](https://ollama.com/library/qwen3-vl/tags) for short answers. Compare 4B on small Cyrillic text and complex screenshots if 2B misses useful details.

For a meme, the expected result might look like this. Leave `extracted_text` empty when the image contains no readable text.

```json
{
  "description": "A cat wearing sunglasses sits in front of a computer.",
  "extracted_text": "Коли закрив всі таски в п'ятницю"
}
```

| Ollama model | Q4_K_M download | Estimated memory for inference |
| --- | ---: | ---: |
| `qwen3-vl:2b-instruct` | 1.9 GB | 3–4 GiB |
| `qwen3-vl:4b-instruct` | 3.3 GB | 5–6 GiB |

These are planning estimates for one moderately sized image and a 4,096-token context. Allow extra memory for the operating system and application. Measure peak usage over repeated batches on the target machine.

### Load once, process the batch, unload

Keep the Ollama service running. Manage only the configured model through the [Ollama API](https://docs.ollama.com/faq#how-do-i-keep-a-model-loaded-in-memory-or-make-it-unload-immediately).

1. Collect newly downloaded, eligible images across chats and any failed items due for retry. Reuse existing results for exact duplicates within the same chat. If nothing remains, skip Ollama entirely.
2. Preload the model with an empty `POST /api/generate` request containing the model name and `keep_alive: "5m"`. Wait for readiness before sending the first image.
3. Send one image at a time to `POST /api/chat` with the same timeout. Save each description and transcription as soon as it succeeds. Leave failed items pending for a later retry.
4. In a `finally` block, request immediate unloading through `POST /api/generate` with `keep_alive: 0`. The finite idle timeout provides a fallback if the app crashes or the unload request fails.

Unloading a shared model can affect other clients using it. Use a dedicated Ollama instance if another application needs the same model to stay resident.

## Configuration

The [example settings](appsettings.example.json) use placeholder chat IDs. Replies and AI start disabled. The analysis allowlist is a subset of the monitored chats.

```json
{
  "Telegram": {
    "Chats": [-1001234567890, -1009876543210],
    "PollingIntervalSeconds": 30,
    "InitialHistoryLimit": 1000
  },
  "Matching": {
    "SimilarityThreshold": 95,
    "MinimumQuality": 50
  },
  "Reply": {
    "Enabled": false,
    "Animation": "assets/kuchma.gif",
    "Template": "Баян! Збіг — {similarity}%"
  },
  "Ollama": {
    "Enabled": false,
    "AllowedChatIds": [],
    "Endpoint": "http://localhost:11434",
    "Model": "qwen3-vl:2b-instruct",
    "ContextLength": 4096,
    "Temperature": 0,
    "MaxTokens": 256,
    "MaxImageDimension": 1024,
    "KeepAlive": "5m",
    "UnloadAfterProcessing": true
  },
  "Storage": {
    "Database": "data/kuchma.db",
    "Images": "data/images",
    "RetentionDays": 30
  }
}
```

## Step-by-step implementation plan

Keep the solution small. The `src/Kuchma/` project contains the entry point, settings, polling worker, Telegram client, image matcher, SQLite access, and optional Ollama client. Put tests and sample images in `tests/Kuchma.Tests/`. The worker needs no web server, message broker, or Docker deployment.

The steps below map to the implementation commits. Local checks cover simulated Telegram and Ollama responses, real SQLite and PDQ, and a Windows-to-emulated-ARM64 migration using synthetic images. Live sign-in, delivery, model performance, continuous operation on the SER8, and the final Graviton cutover require checks on the target systems.

| Step | Work | Expected result |
| ---: | --- | --- |
| 1 | Create one .NET 10 console project and one test project. Add configuration validation and exclude private data from Git. | The application starts in dry-run mode and rejects invalid thresholds or chat settings. |
| 2 | Add WTelegramClient sign-in and session persistence. Resolve the configured chats. | A second launch reuses the session. No messages are sent. |
| 3 | Create the SQLite tables, unique key, and per-chat checkpoints. Implement bounded history indexing and paginated polling. | More than one page of messages survives a restart without gaps, duplicates, or replies to history. |
| 4 | Download photos and image documents. Handle albums, skipped messages, and failed downloads. | A failed download is retried while other chats continue. Text-only polls advance their checkpoints. |
| 5 | Add SHA-256 and PDQ matching. Log the best earlier message, quality, distance, and score. | Known fixtures pass the checks below. The same image in another chat never matches. |
| 6 | Add optional captioned replies, discussion lookup, persisted send IDs, and flood-wait handling. | A controlled test sends one reply to the intended post. Restarting cannot replay a completed reply. |
| 7 | Add optional descriptions, exact-file reuse, batch loading, retries, and unloading. | Empty batches make no model calls. An Ollama outage leaves matching and replies operational. |
| 8 | Add retention and run continuously on the Windows SER8. | Expired originals are removed safely. Earlier posts remain searchable by fingerprint. |
| 9 | Validate a Linux ARM64 build and rehearse migration to AWS. | The same fixtures, database, and checkpoints work on Graviton before switching the live worker. |

### Hands-on acceptance checks

Use two controlled test chats, A and B. Start with replies disabled and an empty history. Use a simulated Ollama endpoint or separately authorized test images for the analysis checks.

1. Post a photo in A, then post the identical file again. The second record points to the first with a 100% match. Post it in B. There is no match in B.
2. In A, try a resized copy, a cropped copy, and a meme with changed text. Inspect the scores and false positives. With high-quality test fingerprints, 12 differing bits must pass and 16 must fail at 95%.
3. Restart the worker. Old posts produce no sends. Enable replies only in the test environment and post another copy. Expect one captioned animation attached to the new message.
4. Run batches of zero, one, and 20 distinct eligible images. Expect zero, one, and one model loads respectively. With a real Ollama instance, confirm the model disappears from `ollama ps` after each nonempty batch. Interrupt analysis and check that unfinished items can resume.

### Moving from SER8 to AWS

Publish a Windows build for the SER8 and a self-contained ARM64 build for Graviton. Keep configuration, private sessions, media, and the SQLite database outside the published binaries.

```powershell
dotnet publish src/Kuchma -c Release -r win-x64 --self-contained -o artifacts/win-x64
dotnet publish src/Kuchma -c Release -r linux-arm64 --self-contained -o artifacts/linux-arm64
```

The Windows executable can run as a Windows Service named `Kuchma` with arguments `--run "C:\path\to\appsettings.json"`. Sign in interactively first, and give the service account access to the same credentials, session and data directory. On Linux, use the ARM64 executable under systemd with the absolute settings path.

1. Stop the source worker. Take a consistent SQLite backup and copy the retained images with the same relative paths. Preserve the original data until cutover has been verified.
2. Run `Kuchma.exe --verify C:\path\to\appsettings.json` on Windows. Copy the configuration with replies and AI disabled. On Linux run `./Kuchma --verify /path/to/appsettings.json`. This opens the existing database read-only, checks SQLite integrity, prints chat checkpoints and recomputes SHA-256, PDQ and quality for every retained file. Compare the checkpoints and counts. Investigate any mismatch before continuing.
3. Supply credentials separately, run `--login` on the target, and check one poll with `--once`. Dry-run polling advances checkpoints, so any matches observed during that poll will stay silent. Keep the source stopped when enabling the new worker.

[AWS t4g.large](https://aws.amazon.com/ec2/instance-types/t4/) has 8 GiB RAM and two burstable Graviton2 vCPUs with a 30% baseline per vCPU. Monitor memory and CPU credits during sustained analysis. [Ollama supports Linux ARM64](https://docs.ollama.com/linux).
