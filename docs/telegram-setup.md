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

In `appsettings.json`, replace only the sample `Telegram.Chats` array. Use a unique negative number for each group or channel you have joined.

```json
{
  "Telegram": {
    "Chats": [-1001234567890, -123]
  }
}
```

For a link like `https://t.me/c/1234567890/42`, the channel or supergroup ID is `1234567890` and the message ID is `42`. Add `1000000000000` to the channel ID and negate the result to get `-1001234567890`. A public link such as `https://t.me/name/42` only shows the username and message ID.

For a basic group, negate its raw ID directly (`123` becomes `-123`). If you already have a [signed chat ID](https://core.telegram.org/api/bots/ids), use it unchanged.
