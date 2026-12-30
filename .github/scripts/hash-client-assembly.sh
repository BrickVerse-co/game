set -euo pipefail

export_dir=$1
platform=$2
mapfile -d '' -t assemblies < <(find "$export_dir" -type f -name BrickVerse.dll -print0)

if [[ "$platform" == macos ]]; then
  # Godot publishes the managed assembly once per architecture in a universal app.
  if (( ${#assemblies[@]} != 2 )); then
    echo "Expected two macOS assemblies, found ${#assemblies[@]}" >&2
    exit 1
  fi
  for arch in x86_64 arm64; do
    matches=("$export_dir"/*.app/Contents/Resources/data_*_"$arch"/BrickVerse.dll)
    if (( ${#matches[@]} != 1 )) || [[ ! -f "${matches[0]}" ]]; then
      echo "Missing or ambiguous macOS assembly for $arch" >&2
      exit 1
    fi
  done
  if ! cmp -s "${assemblies[0]}" "${assemblies[1]}"; then
    echo "The Intel and Apple Silicon assemblies differ. A single release hash cannot verify both." >&2
    exit 1
  fi
elif (( ${#assemblies[@]} != 1 )); then
  echo "Expected one $platform assembly, found ${#assemblies[@]}" >&2
  exit 1
fi

sha256sum "${assemblies[0]}" | cut -d ' ' -f1
