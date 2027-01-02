#!/usr/bin/env bash
set -euo pipefail

if [[ $# -lt 1 ]]; then
	printf 'Usage: %s <world.bvxw> [client-join options]\n' "$0" >&2
	exit 2
fi

ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd)"
WORLD_FILE="$(realpath "$1")"
shift
LUAU_LSP_BIN="$ROOT_DIR/BrickVerse/native/luau-lsp/linux/luau-lsp"
if [[ -f "$LUAU_LSP_BIN" ]]; then
	LUAU_LSP_ORIGINAL_MODE="$(stat -c '%a' "$LUAU_LSP_BIN")"
	restore_luau_lsp_mode() {
		chmod "$LUAU_LSP_ORIGINAL_MODE" "$LUAU_LSP_BIN"
	}
	trap restore_luau_lsp_mode EXIT
fi
GODOT_VERSION="4.7-stable"
DOTNET_BIN="${DOTNET_BIN:-dotnet}"
GODOT_BIN="${GODOT_BIN:-}"

if [[ ! -f "$WORLD_FILE" ]]; then
	printf 'World file not found: %s\n' "$WORLD_FILE" >&2
	exit 2
fi

if ! command -v "$DOTNET_BIN" >/dev/null 2>&1; then
	printf 'The .NET 10 SDK is required. Install it or set DOTNET_BIN.\n' >&2
	exit 1
fi

DOTNET_PATH="$(command -v "$DOTNET_BIN")"
export PATH="$(dirname -- "$DOTNET_PATH"):$PATH"

DOTNET_VERSION="$("$DOTNET_BIN" --version)"
if [[ "$DOTNET_VERSION" != 10.* ]]; then
	printf 'Expected .NET SDK 10.x; found %s.\n' "$DOTNET_VERSION" >&2
	exit 1
fi

if [[ -z "$GODOT_BIN" ]]; then
	GODOT_CACHE_DIR="${GODOT_CACHE_DIR:-${XDG_CACHE_HOME:-/tmp}/brickverse-godot-${GODOT_VERSION}-mono}"
	GODOT_BIN="$(find "$GODOT_CACHE_DIR" -type f -name 'Godot_*_mono_linux.x86_64' -print -quit 2>/dev/null || true)"
	if [[ -z "$GODOT_BIN" ]]; then
		if ! command -v curl >/dev/null 2>&1 || ! command -v unzip >/dev/null 2>&1; then
			printf 'curl and unzip are required to download Godot %s .NET.\n' "$GODOT_VERSION" >&2
			exit 1
		fi
		mkdir -p "$GODOT_CACHE_DIR"
		GODOT_ARCHIVE="$GODOT_CACHE_DIR/godot.zip"
		GODOT_URL="https://github.com/godotengine/godot/releases/download/${GODOT_VERSION}/Godot_v${GODOT_VERSION}_mono_linux_x86_64.zip"
		curl --fail --location --retry 3 --output "$GODOT_ARCHIVE" "$GODOT_URL"
		unzip -oq "$GODOT_ARCHIVE" -d "$GODOT_CACHE_DIR"
		rm "$GODOT_ARCHIVE"
		GODOT_BIN="$(find "$GODOT_CACHE_DIR" -type f -name 'Godot_*_mono_linux.x86_64' -print -quit)"
		if [[ -z "$GODOT_BIN" ]]; then
			printf 'Could not locate Godot %s .NET after extraction.\n' "$GODOT_VERSION" >&2
			exit 1
		fi
		chmod +x "$GODOT_BIN"
	fi
fi

GODOT_ENGINE_VERSION="$("$GODOT_BIN" --version)"
if [[ "$GODOT_ENGINE_VERSION" != 4.7.stable.mono.* ]]; then
	printf 'Expected Godot 4.7 stable .NET; found %s.\n' "$GODOT_ENGINE_VERSION" >&2
	exit 1
fi

cd "$ROOT_DIR"
"$DOTNET_BIN" restore BrickVerse/BrickVerse.csproj
"$DOTNET_BIN" build BrickVerse/BrickVerse.csproj --configuration Debug --no-restore
GODOT_IMPORT_LOG="${TMPDIR:-/tmp}/brickverse-godot-import-$$.log"
if ! GODOT_SILENCE_ROOT_WARNING=1 "$GODOT_BIN" --headless --editor --path BrickVerse --import >"$GODOT_IMPORT_LOG" 2>&1; then
	tail -n 120 "$GODOT_IMPORT_LOG" >&2
	printf 'Godot project import failed; full log: %s\n' "$GODOT_IMPORT_LOG" >&2
	exit 1
fi
rm "$GODOT_IMPORT_LOG"
PYTHONDONTWRITEBYTECODE=1 python3 tests/ClientJoin/run.py "$GODOT_BIN" "$WORLD_FILE" "$@"
