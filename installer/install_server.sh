#!/usr/bin/env bash
# Dedicated Server installer for CS2 HumanBots (Linux)
# Usage: ./install_server.sh /path/to/cs2-ds/game/csgo [path/to/HumanBots]
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
CSGO_DIR="${1:-}"
# Release zip layout first, then a source build
DIST_DIR="${2:-$ROOT/HumanBots}"
if [[ -z "${2:-}" && ! -f "$DIST_DIR/HumanBots.dll" ]]; then
  DIST_DIR="$ROOT/dist/HumanBots"
fi

usage() {
  echo "Usage: $0 /path/to/cs2-dedicated/game/csgo [path/to/HumanBots]"
  echo "Example: $0 /srv/cs2/game/csgo ./HumanBots"
}

if [[ -z "$CSGO_DIR" || ! -d "$CSGO_DIR" ]]; then
  usage >&2
  exit 1
fi
CSGO_DIR="${CSGO_DIR%/}"
CSS_DIR="$CSGO_DIR/addons/counterstrikesharp"

missing=0
require() { # <test flag> <path> <hint>
  if ! test "$1" "$2"; then
    echo "ERROR: missing $2" >&2
    echo "       $3" >&2
    missing=1
  fi
}
require -d "$CSGO_DIR/addons/metamod" \
  "Install Metamod:Source into $CSGO_DIR/addons and add 'Game csgo/addons/metamod' to gameinfo.gi."
require -f "$CSS_DIR/api/CounterStrikeSharp.API.dll" \
  "Install CounterStrikeSharp (with runtime) into $CSGO_DIR."
require -f "$CSS_DIR/shared/BotControllerApi/BotControllerApi.dll" \
  "Install CS2-Bot-Improver into $CSGO_DIR (expected: addons/counterstrikesharp/shared/BotControllerApi/)."
require -f "$DIST_DIR/HumanBots.dll" \
  "Use the release zip, or build: dotnet build src/HumanBots/HumanBots.csproj -c Release -o dist/HumanBots"
require -f "$DIST_DIR/personalities.json" \
  "personalities.json must lie next to HumanBots.dll (release zip: HumanBots/personalities.json)."
require -d "$DIST_DIR/translations" \
  "The translations folder must lie next to HumanBots.dll (release zip: HumanBots/translations)."
require -d "$DIST_DIR/dialogue" \
  "The dialogue folder must lie next to HumanBots.dll (release zip: HumanBots/dialogue)."
if [[ "$missing" -ne 0 ]]; then
  exit 1
fi

if [[ -f "$CSGO_DIR/gameinfo.gi" ]] && ! grep -q 'csgo/addons/metamod' "$CSGO_DIR/gameinfo.gi"; then
  echo "WARNING: $CSGO_DIR/gameinfo.gi has no 'Game csgo/addons/metamod' line; Metamod will not load." >&2
fi

PLUGINS_DIR="$CSS_DIR/plugins/HumanBots"
mkdir -p "$PLUGINS_DIR/translations" "$PLUGINS_DIR/dialogue"
cp --remove-destination "$DIST_DIR/HumanBots.dll" "$DIST_DIR/personalities.json" "$PLUGINS_DIR/"
cp --remove-destination "$DIST_DIR/voices.json" "$DIST_DIR/places.json" "$DIST_DIR/Concentus.dll" "$DIST_DIR/Concentus.LICENSE.txt" "$PLUGINS_DIR/"
cp --remove-destination "$DIST_DIR"/translations/*.json "$PLUGINS_DIR/translations/"
cp --remove-destination "$DIST_DIR"/dialogue/*.json "$PLUGINS_DIR/dialogue/"

# HumanNades replaces the DLL of NadeSystem, the lineup files stay.
NADES_SRC="$(dirname "$DIST_DIR")/HumanNades"
NADES_DST="$CSS_DIR/plugins/NadeSystem"
if [[ -f "$NADES_SRC/NadeSystem.dll" && -d "$NADES_DST" ]]; then
  if [[ ! -f "$NADES_DST/HUMANNADES" && -f "$NADES_DST/NadeSystem.dll" ]]; then
    cp "$NADES_DST/NadeSystem.dll" "$NADES_DST/NadeSystem.dll.original"
  fi
  for f in "$NADES_SRC"/*; do if [[ -f "$f" ]]; then cp --remove-destination "$f" "$NADES_DST/"; fi; done
  echo "Installed HumanNades -> $NADES_DST"
fi
if [[ ! -f "$CSS_DIR/plugins/BotNav/BotNav.dll" ]]; then
  echo "Optional: put BotNav.dll 1.2.0 (https://github.com/ed0ard/CS2-Bot-Nav/releases) into $CSS_DIR/plugins/BotNav/ so bots walk to the site they call."
fi
echo "Optional: run 'pocket-tts serve --host 127.0.0.1 --port 8123' (https://github.com/kyutai-labs/pocket-tts) on this machine for AI voices."

echo "Installed HumanBots -> $PLUGINS_DIR"
echo "Add 'humanbots_rank p15k' (or 'humanbots_team_t p5k,p10k,p15k,p20k,p25k') to your server.cfg."
echo "Reminder: For offline/LAN bot testing, always launch dedicated servers with -dedicated -insecure +sv_lan 1."
