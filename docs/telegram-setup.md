# Telegram setup and first repost test

You can run the automated tests without a Telegram account. To read a real chat, you need your Telegram application's **API ID** and **API hash**. These identify the application. A separate sign-in authorizes your personal account. You do not need BotFather, a bot token, Ollama, or a GIF for this test.

The goal is to detect the second copy of a file without posting anything. Use a private test chat you control. Dry-run mode still downloads images and records message IDs locally.

## 1. Check the project without signing in

Open PowerShell 7.1 or later in the repository root. Use the same window throughout the test. The .NET 10 SDK and runtime are sufficient.

```powershell
dotnet test Kuchma.slnx -c Release
$app = '.\src\Kuchma\bin\Release\net10.0\Kuchma.dll'
dotnet $app --check appsettings.example.json
```

The tests should pass. The configuration check should print `Chats: 2. Replies: dry run. AI: False.` The two example chat IDs are placeholders. This check does not contact Telegram.

## 2. Get your API ID and hash

1. Open [Telegram's API development tools](https://my.telegram.org/apps). If you start at [my.telegram.org](https://my.telegram.org/), choose **API development tools** after signing in.
2. Enter your Telegram phone number in international format, including the country code and leading `+`. Telegram sends the website confirmation code to your Telegram app. Enter it only on `my.telegram.org`.
3. If an existing application appears, reuse its credentials and go to step 5. [Telegram currently allows one API ID per phone number](https://core.telegram.org/api/obtaining_api_id).
4. Otherwise, fill in **Create new application** and select **Create application**. These are example values for this project.

   | Field | Example |
   | --- | --- |
   | App title | `Kuchma GIF` |
   | Short name | `kuchmagif` |
   | URL | `https://github.com/Andrey2G/kuchma.gif` |
   | Platform | Desktop |
   | Description | Personal desktop client for detecting repeated images in selected chats. |

5. Find **App api_id** (a number) and **App api_hash** (a secret string). Keep them in a password manager. You can ignore the server addresses and public keys.

Keep the API hash, confirmation codes, two-step verification password, and session file private. Do not paste them into chat, screenshots, source files, or Git.

## 3. Choose one test chat

Use a private supergroup that your account has joined and where another account can post. In Telegram Desktop, right-click an existing message and choose **Copy Message Link**. For a [private message link](https://core.telegram.org/api/links#message-links) such as `https://t.me/c/1234567890/42`, the first number after `/c/` identifies the chat. The last number is the message ID.

Convert the chat number to the [signed ID format](https://core.telegram.org/api/bots/ids) used by the worker.

```powershell
$rawId = 1234567890   # Replace with the number after /c/
-(1000000000000L + $rawId)
```

The example gives `-1001234567890`. If you already have the signed ID, use it directly. A public link containing a username does not give you the numeric ID. For a basic group with a known raw ID, negate it directly, e.g. `123` becomes `-123`. Saved Messages and private conversations are unsupported.

Copy the [example settings](../appsettings.example.json) only if you have no local configuration yet.

```powershell
if (-not (Test-Path -LiteralPath .\appsettings.json)) {
    Copy-Item -LiteralPath .\appsettings.example.json -Destination .\appsettings.json
}
```

Edit `appsettings.json`. Replace the entire `Telegram.Chats` array with your one signed ID and set `InitialHistoryLimit` to zero. This minimal configuration works for a fresh test. Other settings use their defaults.

```json
{
  "Telegram": {
    "Chats": [-1001234567890],
    "InitialHistoryLimit": 0
  },
  "Reply": { "Enabled": false },
  "Ollama": { "Enabled": false }
}
```

Run `dotnet $app --check`. Confirm **`Chats: 1. Replies: dry run. AI: False.`** before proceeding. A zero history limit applies when a chat is first added. It does not reset an existing checkpoint.

## 4. Sign in from PowerShell

Enter the values from step 2 at the prompts. [`-MaskInput`](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.utility/read-host) hides the hash while typing. The worker receives the values as plain text in the current process environment. They are not saved in PowerShell command history.

```powershell
$env:TELEGRAM_API_ID = (Read-Host 'App api_id').Trim()
$env:TELEGRAM_API_HASH = (Read-Host 'App api_hash' -MaskInput).Trim()
dotnet $app --login
```

Enter your phone number when prompted, then the **new** verification code for the client sign-in. If Telegram requests your two-step verification password or an email verification code, enter it in the terminal. The worker hides your input. You can optionally set `TELEGRAM_PHONE` to supply the number.

Expect `Resolved 1 Telegram chats.` The worker saves the session in `data/kuchma.session` and exits without polling. Run `dotnet $app --login` again to check that it reuses the session. In a new PowerShell window, set `$app` and both environment variables again.

## 5. Detect a duplicate without sending a reply

1. Run `dotnet $app --once` **before posting the test files**. This records the current message ID in `data/kuchma.db`. With a fresh chat and zero history, no earlier images are downloaded.
2. From **another Telegram account**, send the same small JPEG or PNG twice to that chat. Send it as a file in two separate messages to preserve identical bytes. The worker skips your own outgoing messages and excludes matches within one album.
3. Run `dotnet $app --once` again. For a fresh test, the first file should show `match=False`. The second should reference the first message and show `distance=0`, `similarity=100.00`, `match=True`, and `history=False`. The decimal separator depends on your locale. No Telegram reply should appear.
4. Run `dotnet $app --verify`. It reads the local database and checks the files under `data/images/`. If these are the only two images, expect `SQLite OK. Verified 2 retained images.`
5. Run `dotnet $app --once` once more without posting anything. No image lines should repeat. To keep polling, run `dotnet $app --run` and stop with Ctrl+C.

Close the PowerShell window when finished. This removes the temporary environment variables from that shell. The session file remains available for the next run.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| `Set TELEGRAM_API_ID and TELEGRAM_API_HASH before signing in.` | Set both variables in the same PowerShell window. The ID must be a positive integer. |
| `No active Telegram dialog found` | Check the signed ID, remove any leftover sample IDs, and confirm that the signed-in account has joined the chat. |
| Login succeeds but no files appear | Run the initial poll first. Use a second sender and fresh, unprotected, non-disappearing images. |
| The worker reports a match but sends nothing | This is the expected dry-run result. Enabling replies later will not send old dry-run matches. |

See the [README](../README.md#quick-start) when you are ready to test the GIF or optional descriptions.
