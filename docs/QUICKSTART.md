# Quickstart

Run these Bash commands from the repository root on Linux with the `dotnet` SDK installed. **Steps 1–4** test matching without sending replies or calling Ollama.

## 1. Copy the settings

```bash
[[ -e appsettings.json ]] || cp appsettings.example.json appsettings.json
```

This keeps an existing `appsettings.json`. The example writes logs to `logs/kuchma.log` only. Set `Logging.Console` to `true` if you also want log entries in the terminal.

## 2. Set your Telegram credentials

Get your API ID and hash from [my.telegram.org/apps](https://my.telegram.org/apps). See [Telegram setup](telegram-setup.md) if you need to register an app. Enter the values at the prompts and keep using the same terminal.

```bash
read -rp 'App api_id: ' TELEGRAM_API_ID
read -rsp 'App api_hash: ' TELEGRAM_API_HASH
printf '\n'
export TELEGRAM_API_ID TELEGRAM_API_HASH
```

## 3. Choose chats and matching settings

List your groups and channels. Sign in if prompted.

```bash
dotnet run --project src/Kuchma -- --list-chats
```

In `appsettings.json`, replace the sample `Telegram.Chats` array with the **Chat ID** values you want, for example `[-1001234567890, -123]`. Copy the numbers exactly as shown. See [example output](telegram-setup.md#list-your-chats) or the [configuration reference](configuration.md).

| Setting | Default | What to change |
| --- | --- | --- |
| `Telegram.DeviceModel` | `kuchma.gif` | Device label in Telegram → Settings → Devices. |
| `Telegram.IncludeOwnMessages` | `true` | Match your own posts. Set to `false` to skip messages from the signed-in account. |
| `Telegram.PollingIntervalSeconds` | `60` | Use `120` to check every two minutes. |
| `Matching.SimilarityThreshold` | `95` | Minimum similarity for each photo pair in a [media post](workflow.md#media-posts). |
| `Matching.MinimumQuality` | `50` | Minimum fingerprint quality for images and video frames. |
| `Matching.TextSimilarityThreshold` | `95` | Minimum score for [repeated wording](workflow.md#text-matching) in messages and long captions. Short captions must match exactly after cleanup. Set `0` to ignore captions and disable new text storage and matching. |
| `Reply.CooldownMinutes` | `60` | Minutes for the warning and cooldown windows. Set to `0` to disable both. |
| `Storage.RetentionDays` | `30` | Days to keep images, video previews and any saved originals. Set `0` to keep them indefinitely. |

## 4. Sign in and test

Set both `Reply.Enabled` and `Ollama.Enabled` to `false`. Run each command in order. `--check` validates settings offline. `--login` reuses the session from `--list-chats` in `data/kuchma.session` and checks access to the IDs you selected.

```bash
dotnet run --project src/Kuchma -- --check
dotnet run --project src/Kuchma -- --login
dotnet run --project src/Kuchma -- --once
```

The first `--once` saves the latest message ID for each new chat (`0` for an empty chat). It skips existing posts. Later polls process only newer messages.

Send a new URL such as `https://example.org/news/42` twice in separate messages to the same chat. If `Telegram.IncludeOwnMessages` is `false`, use another account. Then run another poll and read the log.

```bash
dotnet run --project src/Kuchma -- --once
tail -n 20 logs/kuchma.log
```

Look for `match=True` and `queued=False` on the second URL. With only those two messages, the poll summary includes `links=2 replies=0`.

To test text matching at the default threshold, post this sentence in the same test chat, then post it again with “Our” in place of “The” at the start.

> The city library opens its renovated reading room on Monday and invites local families to explore the new science collection this weekend.

Run `--once` again. The second post should log `Text`, `match=True`, `similarity=95%` and `queued=False`. The `firstSeen` field points to the first post.

### Test an album

Keep replies off and use the default matching settings. Pick two visibly different photos, A and B, that are new to this chat. Send these four posts in order. Use Telegram's album option for each pair and enter one caption per post.

| Post | Photos | Caption | Expected result |
| --- | --- | --- | --- |
| 1 | A alone | Morning walk | New post |
| 2 | A and B | Morning walk | New post because the photo count changed |
| 3 | B and A | Morning walk | Matches post 2, even with the photos reversed |
| 4 | B and A | Evening walk | New post because the short caption changed |

```bash
dotnet run --project src/Kuchma -- --once
grep -F 'Post saved' logs/kuchma.log | tail -n 4
```

Look for one result per post. Only post 3 should show `match=True`. Its `firstSeen` points to the first message of post 2 and `queued=False` confirms the dry run. [See the matching rules](workflow.md#media-posts).

## 5. Enable optional features

### Video matching

Install FFmpeg on the machine running Kuchma. On Ubuntu or Debian, run

```bash
sudo apt install ffmpeg
command -v ffmpeg
command -v ffprobe
```

Set `Video.Enabled` to `true` in `appsettings.json`. Keep `Video.FfmpegPath` and `Video.FfprobePath` as `ffmpeg` and `ffprobe` if both are on the worker’s `PATH`. Otherwise use the full paths printed above. For an older configuration, copy the `Video` section from [the example](../appsettings.example.json) first.

Run `--check` again. With replies still off, upload the same short MP4 twice as separate posts in one chat, leave both captions empty and run `--once`. Look for `Post saved` with `match=True` on the second post and `videos=2` in the summary.

By default, Kuchma accepts clips up to 100 MB and five minutes, samples 10 frames and keeps a JPEG preview. [Video settings](configuration.md#video) control the limits, similarity threshold and whether to keep original files.

### Replies

1. Check the GIFs in `assets/` or set `Reply.Animations` to your own folder. Kuchma picks a random GIF for the first repost.
2. Check `Reply.RepeatVideo` (`assets/repeat/kuchma.mp4` with audio) and `Reply.ShameVideo` (`assets/repeat/shame.mp4`, which can be silent). The [cooldown timeline](workflow.md#bot-protection-and-cooldown) shows when each plays.
3. Customize [the reply captions](configuration.md#reply) if needed. `Reply.Template` is for partial text and media post matches. `Reply.ExactTemplate` covers 100% matches and repeated standalone URLs. `Reply.ShameTemplate` is the warning.
4. **Set `Reply.Enabled` to `true`** when ready to post from your account. This applies to both `--once` and `--run`.

For a live GIF test, send a **fresh URL** twice after starting the worker. Look for `Reply sent` in the log. The dry-run URL already has two recorded posts, so another copy normally gets the video.

### Image descriptions with Ollama

Enabling Ollama sends images from **all configured chats** to `Ollama.Endpoint`. With video matching enabled, Kuchma also sends one JPEG containing up to six frames per clip. Set `Video.AnalyzeWithOllama` to `false` to skip video descriptions. Keep Ollama off unless your use is permitted under [Telegram’s restrictions on AI use](https://telegram.org/tos/content-licensing).

On the Ollama server, pull the [vision model](https://ollama.com/library/qwen3-vl:2b-instruct) named in `Ollama.Model`.

```bash
ollama pull qwen3-vl:2b-instruct
```

In `appsettings.json`, set `Ollama.Endpoint` to the base URL reachable from Kuchma. Kuchma adds `/api` automatically. Ollama defaults to `11434`, but [`OLLAMA_HOST`](https://docs.ollama.com/faq#how-can-i-expose-ollama-on-my-network) can change the listening port.

- **Native Linux** — Run `sudo ss -ltnp | grep ollama` on the Ollama server to see the listening ports. For `127.0.0.1:11434`, use `http://localhost:11434` on that machine.
- **Ollama in Docker** — Check `PORTS` in `docker ps`. For `0.0.0.0:18080->11434/tcp`, use `http://localhost:18080` from the Docker host. The port before the arrow is the [published host port](https://docs.docker.com/engine/network/port-publishing/). If you see only `11434/tcp`, Docker hasn't published a host port.
- **Both services on the same Compose network** — Use the [service name and container port](https://docs.docker.com/compose/how-tos/networking/), for example `http://ollama:11434`.

If Kuchma runs on **another machine**, use the server's hostname or private IP and the port reachable over the network, for example `http://192.168.1.50:18080`. Run `hostname -I` on the Linux server to find its IP addresses. A port bound only to `127.0.0.1` is local to that machine.

From the machine or container running Kuchma, [list the installed models](https://docs.ollama.com/api/tags). Replace the base URL below with your endpoint and look for `qwen3-vl:2b-instruct` in the response.

```bash
curl -fsS http://localhost:11434/api/tags
```

Set `Ollama.Enabled` to `true`. After starting the worker, send a fresh photo and look for `Ollama batch ended saved=1 pending=0 failed=0` if it was the only pending image. Images saved during the dry run stay skipped. See [retrying failed images](troubleshooting.md#retry-failed-ollama-images) if analysis fails.

By default, [`successfulJson` and `successfulJsonPreview`](troubleshooting.md#inspect-successful-json) include descriptions and extracted chat text in the log file, its archives and any enabled console or journal. Set `Ollama.LogSuccessfulResponses` to `false` to hide them.

## 6. Start the worker

Validate the final settings. If the check succeeds, start the worker.

```bash
dotnet run --project src/Kuchma -- --check && dotnet run --project src/Kuchma -- --run
```

Stop with Ctrl+C. Restart after changing settings.

### Follow the log

In another terminal, follow the active file across rotations. Use your `Logging.File` path if you changed it.

```bash
tail -F logs/kuchma.log
```

Look for `Post saved` to see the media counts and match decision for each post. Set `Logging.Level` to `Debug` for checkpoints. See [logging settings](configuration.md#logging) for rotation and console output.

## Linux service

For background operation, stop the manual worker. Run the [installer](../deploy/install-service.sh) as the same user who signed in, with `data/kuchma.session` present and both Telegram variables exported.

```bash
bash deploy/install-service.sh
systemctl --user status kuchma
tail -F logs/kuchma.log
```

The [service](../deploy/kuchma.service) starts immediately and at login. It uses this checkout's settings and data and stores credentials in `~/.config/kuchma/service.env` (mode `600`).

- With `Logging.Console` set to `true`, you can also follow application logs with `journalctl --user -u kuchma -f`.
- Start at boot and stay running after logout with `sudo loginctl enable-linger "$USER"`.
- Apply settings changes with `systemctl --user restart kuchma`.
- For code or credential updates, run `systemctl --user stop kuchma` and rerun the installer.
- Stop and disable the service with `systemctl --user disable --now kuchma`.

See [Troubleshooting](troubleshooting.md) if a step fails.
