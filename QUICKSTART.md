# Quickstart

Use Bash in the repository root with `dotnet` installed. **Steps 1–4** give you a dry run without sending replies or calling Ollama.

## 1. Copy the settings

```bash
[[ -e appsettings.json ]] || cp appsettings.example.json appsettings.json
```

## 2. Set your Telegram credentials

Get your API ID and hash from [my.telegram.org/apps](https://my.telegram.org/apps). See [Telegram setup](docs/telegram-setup.md) if you need to register an app. Enter the values at the prompts and keep using the same terminal.

```bash
read -rp 'App api_id: ' TELEGRAM_API_ID
read -rsp 'App api_hash: ' TELEGRAM_API_HASH
printf '\n'
export TELEGRAM_API_ID TELEGRAM_API_HASH
```

## 3. Choose chats and matching settings

In `appsettings.json`, replace the sample `Telegram.Chats` array with your [signed chat IDs](docs/telegram-setup.md#3-configure-chat-ids), for example `[-1001234567890]`.

| Setting | Default | What to change |
| --- | --- | --- |
| `Telegram.DeviceModel` | `kuchma.gif` | Device label in Telegram → Settings → Devices. |
| `Telegram.PollingIntervalSeconds` | `60` | Use `120` to check every two minutes. |
| `Telegram.InitialHistoryLimit` | `1000` | Set `0` before the first poll to start with new messages only. |
| `Matching.SimilarityThreshold` | `95` | Minimum similarity in percent. Higher values require a closer match. |
| `Matching.MinimumQuality` | `50` | Minimum fingerprint quality for comparing visually similar images. |
| `Storage.RetentionDays` | `30` | Days to keep downloaded images. Set `0` to keep them indefinitely. |

## 4. Sign in and test

Leave `Reply.Enabled` and `Ollama.Enabled` set to `false`. Run each command in order and follow the Telegram prompts.

```bash
dotnet run --project src/Kuchma -- --check
dotnet run --project src/Kuchma -- --login
dotnet run --project src/Kuchma -- --once
```

After the first poll, have **another account** send the same image file twice in separate messages to one configured chat. Run `--once` again and look for `match=True` on the second copy.

## 5. Enable optional features

**Image descriptions.** On the Ollama server, pull the model named in `Ollama.Model`.

```bash
ollama pull qwen3-vl:2b-instruct
```

In `appsettings.json`, set `Ollama.Endpoint` to the base URL. Kuchma adds `/api` automatically.

- If Ollama runs **on the same machine**, keep the default `http://localhost:11434`.
- If Ollama runs **on another machine**, use its hostname or private IP and port, for example `http://192.168.1.50:11434`. Run `hostname -I` on the Linux server to find its IP addresses. Ollama [only accepts local connections by default](https://docs.ollama.com/faq#how-can-i-expose-ollama-on-my-network).

From the machine running Kuchma, [list the installed models](https://docs.ollama.com/api/tags). Replace the base URL below if needed and look for `qwen3-vl:2b-instruct` in the response.

```bash
curl -fsS http://localhost:11434/api/tags
```

Set `Ollama.Enabled` to `true` to describe images and extract text in every chat listed in `Telegram.Chats`. Check [Telegram's terms](https://telegram.org/tos/content-licensing) before enabling it.

**Custom replies.** The worker sends captioned GIFs. Native Telegram stickers and MP4 replies are unsupported.

- Put your GIF in `assets/` and set `Reply.Animation` to its path, e.g. `assets/kuchma.gif`.
- Keep `{similarity}` in `Reply.Template` for the score. Set `Reply.Enabled` to `true` when ready to post from your account.

## 6. Start the worker

```bash
dotnet run --project src/Kuchma -- --run
```

Stop with Ctrl+C. Restart after changing settings.

## Linux service

For background operation, stop the manual worker and run the [installer](deploy/install-service.sh) as the same user, with both Telegram variables exported.

```bash
bash deploy/install-service.sh
systemctl --user status kuchma
journalctl --user -u kuchma -f
```

The [service](deploy/kuchma.service) starts immediately and at login. It uses this checkout's settings and data and stores credentials in `~/.config/kuchma/service.env` (mode `600`).

- Start at boot and stay running after logout with `sudo loginctl enable-linger "$USER"`.
- Apply settings changes with `systemctl --user restart kuchma`.
- For code or credential updates, run `systemctl --user stop kuchma` and rerun the installer.
- Stop and disable the service with `systemctl --user disable --now kuchma`.

See [Troubleshooting](docs/troubleshooting.md) if a step fails.
