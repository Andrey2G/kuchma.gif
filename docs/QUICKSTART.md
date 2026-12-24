# Quickstart

Use Bash in the repository root with `dotnet` installed. **Steps 1–4** give you a dry run without sending replies or calling Ollama.

## 1. Copy the settings

```bash
[[ -e appsettings.json ]] || cp appsettings.example.json appsettings.json
```

## 2. Set your Telegram credentials

Get your API ID and hash from [my.telegram.org/apps](https://my.telegram.org/apps). See [Telegram setup](telegram-setup.md) if you need to register an app. Enter the values at the prompts and keep using the same terminal.

```bash
read -rp 'App api_id: ' TELEGRAM_API_ID
read -rsp 'App api_hash: ' TELEGRAM_API_HASH
printf '\n'
export TELEGRAM_API_ID TELEGRAM_API_HASH
```

## 3. Choose chats and matching settings

In `appsettings.json`, replace the sample `Telegram.Chats` array with your [signed chat IDs](telegram-setup.md#3-configure-chat-ids), for example `[-1001234567890]`. See the [configuration reference](configuration.md) for all settings, defaults and limits.

| Setting | Default | What to change |
| --- | --- | --- |
| `Telegram.DeviceModel` | `kuchma.gif` | Device label in Telegram → Settings → Devices. |
| `Telegram.IncludeOwnMessages` | `true` | Match your own links and photos. Set to `false` to skip messages from the signed-in account. |
| `Telegram.PollingIntervalSeconds` | `60` | Use `120` to check every two minutes. |
| `Matching.SimilarityThreshold` | `95` | Minimum image similarity in percent. Links always require an exact match. |
| `Matching.MinimumQuality` | `50` | Minimum fingerprint quality for comparing visually similar images. |
| `Storage.RetentionDays` | `30` | Days to keep downloaded images. Set `0` to keep them indefinitely. |

## 4. Sign in and test

Leave `Reply.Enabled` and `Ollama.Enabled` set to `false`. Run each command in order and follow the Telegram prompts.

```bash
dotnet run --project src/Kuchma -- --check
dotnet run --project src/Kuchma -- --login
dotnet run --project src/Kuchma -- --once
```

The first poll of each new chat saves the latest message ID (or `0` for an empty chat) and skips existing messages. Later polls process only newer messages.

Send the same image or URL (for example, `https://example.org/news/42`) twice in separate messages to one configured chat. If `Telegram.IncludeOwnMessages` is `false`, send them from another account. Run `--once` again and look for `match=True` on the second post.

Kuchma compares URLs in messages and captions exactly as posted, including case, query parameters, and fragments. For linked text it uses the destination URL. It stores URLs locally without opening them. To avoid reacting to its own replies, Kuchma skips captions on outgoing GIF and MP4 replies.

## 5. Enable optional features

**Image descriptions.** On the Ollama server, pull the model named in `Ollama.Model`.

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

Set `Ollama.Enabled` to `true` to describe images and extract text in every chat listed in `Telegram.Chats`. Check [Telegram's terms](https://telegram.org/tos/content-licensing) before enabling it.

**Custom replies.** Kuchma sends at most one reply per message or album. When both an image and links match in a message, the image takes priority. Otherwise the first repeated link determines the reply.

- **First repost** — Put one or more GIFs in `assets/`. Kuchma picks one at random from `Reply.Animations`. This folder takes precedence over the older `Reply.Animation` file setting.
- **Third appearance and later** — Normal replies use the MP4 with sound from `Reply.RepeatVideo`. If upgrading, update the path to `assets/repeat/kuchma.mp4`.
- **Warning** — If the same sender repeats that image or URL in the same chat within `Reply.CooldownMinutes` (default `60`), Kuchma sends `Reply.ShameVideo` (`assets/repeat/shame.mp4`) with `Reply.ShameTemplate` (`no-no-no`). The clip can be silent.
- **Cooldown** — The warning starts a fresh interval of the same length. Further copies still count toward matching but get no reply and never extend the timer. Set `Reply.CooldownMinutes` to `0` to disable both the warning and the cooldown.
- **Partial image matches** — `Reply.Template` includes `{similarity}%` for scores below 100%.
- **Exact matches** — Images scoring 100% and repeated URLs use `Reply.ExactTemplate`. It omits the score by default. Add `{similarity}%` to show it. If upgrading, rename `Reply.LinkTemplate` to `Reply.ExactTemplate`.
- **First post** — In either template, `[тут]({first_seen})` makes **тут** a link to the first matching post. Replace `тут` with your preferred text or use `{first_seen}` alone to show the full URL. Basic groups show a message number instead.
- Set `Reply.Enabled` to `true` when ready to post from your account. Run `dotnet run --project src/Kuchma -- --check` to validate the settings before starting the worker.

For example, a normal reply at 12:00 and a warning at 12:10 silence that sender's copies until 13:10. Other links, images, senders and chats have independent timers. Kuchma uses Telegram post times and saves the timers in SQLite across restarts. If Telegram hides the sender identity, normal replies continue.

## 6. Start the worker

```bash
dotnet run --project src/Kuchma -- --run
```

Stop with Ctrl+C. Restart after changing settings.

### Follow the log

Serilog writes `--run`, `--once`, and `--login` events to the console and `logs/kuchma.log` by default. In another terminal, follow the active file across rotations.

```bash
tail -F logs/kuchma.log
```

- `Logging.File` is relative to the settings file. The active filename stays the same. By default, Kuchma rotates at 10 MB (`Logging.MaxFileSizeMB`) and keeps five files (`Logging.MaxArchiveFiles`) in `logs/archive/`.
- `Logging.Level` defaults to `Information`. Use `Debug` for checkpoints and PDQ distances.
- `Logging.Console` defaults to `true` for terminal, debugger, and systemd journal output. Set it to `false` for file-only logging.

## Linux service

For background operation, stop the manual worker and run the [installer](../deploy/install-service.sh) as the same user, with both Telegram variables exported.

```bash
bash deploy/install-service.sh
systemctl --user status kuchma
journalctl --user -u kuchma -f
```

The [service](../deploy/kuchma.service) starts immediately and at login. It uses this checkout's settings and data and stores credentials in `~/.config/kuchma/service.env` (mode `600`).

- Start at boot and stay running after logout with `sudo loginctl enable-linger "$USER"`.
- Apply settings changes with `systemctl --user restart kuchma`.
- For code or credential updates, run `systemctl --user stop kuchma` and rerun the installer.
- Stop and disable the service with `systemctl --user disable --now kuchma`.

See [Troubleshooting](troubleshooting.md) if a step fails.
