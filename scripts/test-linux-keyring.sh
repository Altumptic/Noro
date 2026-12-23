#!/usr/bin/env bash
# Runs KeyringTests against a real GNOME Keyring in a throwaway home: first use, the next start, the
# keyring locked, unlocked again, and none at all. Needs gnome-keyring, libsecret-1-0 and dbus.
# Usage: scripts/test-linux-keyring.sh [dotnet test arguments, such as -c Release --no-build]
set -euo pipefail
cd "$(dirname "$0")/.."

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
export NORO_KEYRING_BLOB="$work/blob" WORK="$work"
export DOTNET_CLI_HOME="${DOTNET_CLI_HOME:-$HOME}" NUGET_PACKAGES="${NUGET_PACKAGES:-$HOME/.nuget/packages}"

# A session bus with a keyring daemon, unlocked with the password when one is given.
session() {
  XDG_DATA_HOME="$work/data" XDG_RUNTIME_DIR="$work" PASSWORD="$1" dbus-run-session -- bash -c '
    set -euo pipefail
    if [ -n "$PASSWORD" ]; then
      printf %s "$PASSWORD" | gnome-keyring-daemon --unlock --components=secrets --control-directory="$WORK/control" > /dev/null
    else
      gnome-keyring-daemon --start --components=secrets --control-directory="$WORK/control" > /dev/null
    fi
    "$@"' _ "${@:2}"
}

options=("$@")
run() { session "$1" dotnet test desktop/tests/Umbrella.Wallet.Core.Tests "${options[@]}" --filter "FullyQualifiedName~KeyringTests.$2"; }

echo "== first use";       run login-password An_open_keyring_keeps_the_key
echo "== next start";      run login-password The_same_key_is_there_at_the_next_start
echo "== keyring locked";  run "" A_locked_or_missing_keyring_gives_no_seal_and_no_new_key
echo "== unlocked again";  run login-password The_same_key_is_there_at_the_next_start
echo "== no keyring";      rm -rf "$work/data"; run "" A_locked_or_missing_keyring_gives_no_seal_and_no_new_key
