# Troubleshooting

| Symptom | What to check |
| --- | --- |
| `Set TELEGRAM_API_ID and TELEGRAM_API_HASH before signing in.` | [Export both credentials](telegram-setup.md) in the same Bash terminal that starts the client. The API ID must be a positive integer. |
| `No active Telegram dialog found` | Check that the signed-in account has joined the chat and that `Telegram.Chats` contains only your signed numeric IDs. |
| Sign-in works but no images appear | `--login` only signs in. Run `--once` to set the initial checkpoint, have another account send a new unprotected photo, then run `--once` again. The client skips your outgoing messages. |
| `Reply.LinkTemplate must include {first_seen} and omit {similarity}.` | Use `[тут]({first_seen})` in `Reply.LinkTemplate`. Keep `{similarity}` in the image caption, `Reply.Template`. |
| A match appears in the log but no reply is sent | Check `Reply.Enabled`, posting permissions, and the [reply assets](QUICKSTART.md#5-enable-optional-features). Channel posts need comments enabled. Matches recorded in dry-run mode stay silent. |
| No new log entries | `--check` and `--verify` print to the console only. Run `--check` to catch settings errors, then check that the worker can write to the [log directory](QUICKSTART.md#follow-the-log). |
