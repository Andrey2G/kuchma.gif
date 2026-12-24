# Telegram setup

## 1. Get your API ID and hash

1. Sign in at [my.telegram.org/apps](https://my.telegram.org/apps) with your phone number and the code Telegram sends you.
2. Open **API development tools**. [Telegram allows one API ID per phone number](https://core.telegram.org/api/obtaining_api_id). If you already have an application, use its credentials. Otherwise, choose **Create new application** and fill in the form.
3. Copy **App api_id** and **App api_hash**. Keep the hash private.

## 2. Set the credentials

Run this in the Bash terminal where you will start the client or install the service. The hash stays hidden as you type. A saved Telegram session still needs both variables.

```bash
read -rp 'App api_id: ' TELEGRAM_API_ID
read -rsp 'App api_hash: ' TELEGRAM_API_HASH
printf '\n'
export TELEGRAM_API_ID TELEGRAM_API_HASH
```

## 3. Configure chat IDs

From the repository root, copy the [example settings](../appsettings.example.json) if needed.

```bash
[[ -e appsettings.json ]] || cp appsettings.example.json appsettings.json
```

Kuchma uses [Telegram’s signed chat IDs](https://core.telegram.org/api/bots/ids). Each group or channel in `Telegram.Chats` needs a unique negative number.

### From a private supergroup or channel link

1. Right-click a new post in Telegram Desktop and choose **Copy Message Link**.
2. Take the first number after `/c/`. In `https://t.me/c/1234567890/42`, the raw chat ID is `1234567890`. The final `42` identifies the message. [Links with a topic ID](https://core.telegram.org/api/links#message-links) use the same first number.
3. Calculate `-(1000000000000 + raw_chat_id)`. For a **10-digit** raw ID, this is the same as putting `-100` in front. A minus sign alone gives a basic group ID.

To calculate it in Bash, replace `1234567890` with the number from your link.

```bash
raw_chat_id=1234567890
echo $(( -(1000000000000 + raw_chat_id) ))
```

Put the result in the existing `Telegram.Chats` array in `appsettings.json`.

```json
{
  "Telegram": {
    "Chats": [-1001234567890]
  }
}
```

**After upgrading a basic group**, copy a link from a post sent after the upgrade. Replace the old ID and restart Kuchma. The first poll saves the new chat’s latest message ID and skips earlier posts.

### Other ID formats

- **Basic group** — Negate the raw ID directly. For example, `123` becomes `-123`.
- **Already signed ID** — Use it unchanged.
- **Public link** — `https://t.me/name/42` contains a username and message ID. You need the group or channel’s numeric ID to configure Kuchma.
