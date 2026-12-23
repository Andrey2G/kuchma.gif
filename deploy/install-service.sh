#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.."

: "${TELEGRAM_API_ID:?Set TELEGRAM_API_ID first}"
: "${TELEGRAM_API_HASH:?Set TELEGRAM_API_HASH first}"
if [[ ! -s data/kuchma.session ]]; then
    echo 'Sign in first with dotnet run --project src/Kuchma -- --login' >&2
    exit 1
fi
if systemctl --user is-active --quiet kuchma.service; then
    echo 'Stop the running service first with systemctl --user stop kuchma.service' >&2
    exit 1
fi

app="$HOME/.local/lib/kuchma"
config="$HOME/.config/kuchma"
dotnet publish src/Kuchma -c Release --use-current-runtime --self-contained true -o "$app"
"$app/Kuchma" --check "$PWD/appsettings.json"

umask 077
mkdir -p "$config"
envfile=$(mktemp "$config/service.env.XXXXXX")
trap 'rm -f -- "$envfile"' EXIT
printf 'TELEGRAM_API_ID=%s\nTELEGRAM_API_HASH=%s\n' "$TELEGRAM_API_ID" "$TELEGRAM_API_HASH" > "$envfile"
# Quote the absolute path for systemd, including checkouts with spaces.
settings=${PWD//\\/\\\\}
printf 'KUCHMA_SETTINGS="%s/appsettings.json"\n' "${settings//\"/\\\"}" >> "$envfile"
mv -f -- "$envfile" "$config/service.env"
install -Dm644 deploy/kuchma.service "$HOME/.config/systemd/user/kuchma.service"
systemctl --user daemon-reload
systemctl --user enable --now kuchma.service
