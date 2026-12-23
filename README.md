# kuchma.gif

A Linux client that uses your Telegram account to detect images reposted in the same group or channel.

## Quick start

Install `dotnet` and follow [Telegram setup](docs/telegram-setup.md). In the same Bash terminal, run these commands from the repository root.

```bash
dotnet run --project src/Kuchma -- --check
dotnet run --project src/Kuchma -- --login
dotnet run --project src/Kuchma -- --run
```

Use `--once` instead of `--run` for a single poll. By default, the client downloads and indexes images without posting replies or calling Ollama.

## Linux service

After `--login`, stop any manual worker. Run the [installer](deploy/install-service.sh) from the repository root as the same user, with both Telegram variables still exported.

```bash
bash deploy/install-service.sh
systemctl --user status kuchma
journalctl --user -u kuchma -f
```

The [systemd user service](deploy/kuchma.service) starts immediately and at login. It reuses this checkout's settings and data and reads credentials from `~/.config/kuchma/service.env` (mode `600`). To start at boot and keep running after logout, run `sudo loginctl enable-linger "$USER"`.

After editing `appsettings.json`, run `systemctl --user restart kuchma`. For code or credential updates, stop the service with `systemctl --user stop kuchma` and rerun the installer. To disable it, run `systemctl --user disable --now kuchma`.

## Polling and replies

The client polls each chat every 60 seconds by default, which you can change with `Telegram.PollingIntervalSeconds` in `appsettings.json`. To reply to matching posts with the GIF and similarity score, add `assets/kuchma.gif` and set `Reply.Enabled` to `true`.

## How it works

```mermaid
flowchart TD
    A["New image"] --> B["Compare with earlier images in this chat"]
    B --> C[("Save the result and message ID in SQLite")]
    C -->|Match and replies enabled| D["Reply with kuchma.gif and the score"]
    C -.->|Descriptions enabled| E["Describe the image and extract text with Ollama"]
```

The score is 100% for identical files or the percentage of matching PDQ fingerprint bits for other images, with a default threshold of 95%.

SQLite keeps setup simple by storing checkpoints, image fingerprints, and matches in one local file.

## Optional image descriptions

For chats eligible under [Telegram's terms](https://telegram.org/tos/content-licensing), list the chat IDs in `Ollama.AllowedChatIds` and set `Ollama.Enabled` to `true` in `appsettings.json`.

```bash
ollama pull qwen3-vl:2b-instruct
```

The client loads the model only when images need analysis and unloads it after each batch. Matching works independently of Ollama.

[Example settings](appsettings.example.json) · [Troubleshooting](docs/troubleshooting.md)
