# Troubleshooting

| Symptom | What to check |
| --- | --- |
| `Set TELEGRAM_API_ID and TELEGRAM_API_HASH before signing in.` | [Export both credentials](telegram-setup.md) in the same Bash terminal that starts the client. The API ID must be a positive integer. |
| `No active Telegram dialog found` | Check that the signed-in account has joined the chat and that `Telegram.Chats` contains only your signed numeric IDs. |
| Sign-in works but no images or links appear | Run `--once` to set the initial checkpoint. Send a new unprotected photo or URL, then run `--once` again. To test with your own account, set `Telegram.IncludeOwnMessages` to `true` (the default). Restart the worker after changes. Previously skipped messages stay skipped. |
| Exact matches still show a percentage | Remove `{similarity}%` from `Reply.ExactTemplate`. If only the old `Reply.LinkTemplate` is set, Kuchma uses it for all exact matches. |
| A match appears in the log but no reply is sent | `Reply suppressed by cooldown` means this sender already received a warning for that link or image in this chat. Otherwise check `Reply.Enabled`, posting permissions, and the [reply assets](QUICKSTART.md#5-enable-optional-features). Channel posts need comments enabled. Matches recorded in dry-run mode stay silent. |
| No new log entries | `--check` and `--verify` print to the console only. Run `--check` to catch settings errors, then check that the worker can write to the [log directory](QUICKSTART.md#follow-the-log). |
