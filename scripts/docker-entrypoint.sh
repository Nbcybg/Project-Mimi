#!/bin/sh
# Starts the Mimi core in Docker as the unprivileged "node" user.
# Hosted volumes (Railway) and bind folders Docker creates itself are owned by root, which
# "node" cannot write to. Started as root, this hands such folders to "node" and then drops
# root for good; folders the user already owns are left as they are.
set -e
if [ "$(id -u)" = "0" ]; then
  for dir in "${MIMI_USER:-/app/user}" "${MIMI_BACKUP_DIR:-/app/backups}"; do
    mkdir -p "$dir"
    if [ "$(stat -c %u "$dir")" = "0" ]; then
      chown -R node:node "$dir"
    fi
  done
  exec setpriv --reuid=node --regid=node --init-groups -- "$0" "$@"
fi
# A hosted volume has no shell to put the personal config on it. Given its text in
# MIMI_CONFIG_SEED, write it to MIMI_CONFIG once; a file that is already there is never touched.
# No API keys belong in that text: they are their own variables, or are entered in the app.
if [ -n "${MIMI_CONFIG:-}" ] && [ -n "${MIMI_CONFIG_SEED:-}" ] && [ ! -e "$MIMI_CONFIG" ]; then
  mkdir -p "$(dirname "$MIMI_CONFIG")"
  printf '%s\n' "$MIMI_CONFIG_SEED" > "$MIMI_CONFIG"
  echo "Mimi: wrote $MIMI_CONFIG from MIMI_CONFIG_SEED (only when the file is missing)."
fi
exec "$@"
