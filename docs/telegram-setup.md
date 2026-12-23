# Telegram setup

## 1. Get your API ID and hash

1. Sign in at [my.telegram.org/apps](https://my.telegram.org/apps) with your phone number and the code Telegram sends you.
2. Open **API development tools**. Use your existing application or choose **Create new application**. For example, use `Kuchma GIF` as the title, `kuchmagif` as the short name, and **Desktop** as the platform.
3. Copy **App api_id** and **App api_hash**. Keep the hash private.

## 2. Set the credentials

Run this in the Bash terminal where you will start the client. The hash stays hidden as you type.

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

In `appsettings.json`, replace the sample `Telegram.Chats` array with the signed IDs of groups or channels you have joined.

```json
{
  "Telegram": {
    "Chats": [-1001234567890, -123]
  }
}
```

For a private channel or supergroup, copy a message link. In `https://t.me/c/1234567890/42`, the chat number is `1234567890`. Add `1000000000000` and negate the result to get `-1001234567890`.

For a basic group, negate its raw ID directly (`123` becomes `-123`). If you already have a [signed chat ID](https://core.telegram.org/api/bots/ids), use it unchanged.
