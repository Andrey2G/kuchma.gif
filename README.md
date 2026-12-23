# kuchma.gif

A Linux client that uses your Telegram account to spot reposted images within each group or channel. It stores matches in SQLite and can reply with a GIF and a similarity score. Optional Ollama descriptions run independently of matching.

**[Quickstart](QUICKSTART.md)** · [Telegram setup](docs/telegram-setup.md) · [Example settings](appsettings.example.json) · [Linux service](QUICKSTART.md#linux-service) · [Troubleshooting](docs/troubleshooting.md)

## References

- [PDQ](https://github.com/meta/ThreatExchange/blob/main/pdq/README.md) is Meta’s image fingerprinting algorithm. Kuchma uses [PdqHash](https://github.com/crispthinking/PdqHash) to generate the fingerprints.
- [WTelegramClient](https://github.com/wiz0u/WTelegramClient) handles Telegram sign-in, message polling, media downloads, and replies.
