#!/usr/bin/env bash
# Fetches MatPhoto's video natives (FFmpeg + OpenAL Soft, our own LGPL build: .github/workflows/video-natives.yml) of the release
# natives/video-natives.json names, checks their SHA-256, unpacks them into natives/pkg/runtimes/<rid>/native/ and packs
# natives/Thix.VideoNatives.csproj into the local NuGet feed natives/feed (version = "version" of the json, e.g. 9.1.0.<run>).
# Local development and CI alike (Git Bash on Windows); natives/download, natives/pkg and natives/feed are not in git.
#
#   scripts/video-natives.sh <rid>…      rid: win-x64, osx-arm64, osx-x64
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
manifest=$root/natives/video-natives.json
[ $# -gt 0 ] || { echo "usage: scripts/video-natives.sh <rid>… (win-x64, osx-arm64, osx-x64)" >&2; exit 2; }
[ -f "$manifest" ] || { echo "missing $manifest" >&2; exit 1; }

# The first "<key>": "<value>" of the json (one key per line, as the release job writes it).
value() { sed -n "s/^[[:space:]]*\"$1\":[[:space:]]*\"\([^\"]*\)\".*/\1/p" "$manifest" | head -n1; }
tag=$(value tag)
version=$(value version)
repository=$(value repository)
repository=${repository:-Real-TTX/MatPhotoDesktop}
[ -n "$tag" ] && [ -n "$version" ] || { echo "natives/video-natives.json has no tag or version" >&2; exit 1; }

if command -v sha256sum > /dev/null; then sha=(sha256sum); else sha=(shasum -a 256); fi
download=$root/natives/download/$tag
pkg=$root/natives/pkg
feed=$root/natives/feed
mkdir -p "$download" "$feed"

# natives/pkg holds one release only: the libraries of another tag go first.
if [ "$(cat "$pkg/.tag" 2>/dev/null)" != "$tag" ]; then rm -rf "$pkg"; fi
mkdir -p "$pkg"
echo "$tag" > "$pkg/.tag"

for rid in "$@"; do
  case "$rid" in win-x64|osx-arm64|osx-x64) ;; *) echo "unknown rid: $rid" >&2; exit 2 ;; esac
  zip=thix-video-natives-$rid.zip
  expected=$(value "$rid")
  [ -n "$expected" ] || { echo "natives/video-natives.json has no SHA-256 for $rid" >&2; exit 1; }
  check() { (cd "$download" && printf '%s  %s\n' "$expected" "$zip" | "${sha[@]}" -c - > /dev/null 2>&1); }
  if [ ! -f "$download/$zip" ] || ! check; then
    echo "download $tag/$zip"
    curl -fL --retry 3 -o "$download/$zip.part" "https://github.com/$repository/releases/download/$tag/$zip"
    mv "$download/$zip.part" "$download/$zip"
  fi
  (cd "$download" && printf '%s  %s\n' "$expected" "$zip" | "${sha[@]}" -c -)

  unpacked=$download/$rid
  rm -rf "$unpacked" "$pkg/runtimes/$rid"
  mkdir -p "$unpacked" "$pkg/runtimes/$rid/native" "$pkg/LICENSES"
  # unzip is not on every runner (GitHub's Windows image lost it in December 2026): 7-Zip, else PowerShell's Expand-Archive
  if command -v unzip >/dev/null 2>&1; then
    unzip -q "$download/$zip" -d "$unpacked"
  elif command -v 7z >/dev/null 2>&1; then
    7z x -y -bd "-o$unpacked" "$download/$zip" >/dev/null
  else
    powershell.exe -NoProfile -Command "Expand-Archive -Force -LiteralPath '$(cygpath -w "$download/$zip")' -DestinationPath '$(cygpath -w "$unpacked")'"
  fi
  # NuGet drops symbolic links: every library goes in as a file under its soname.
  for lib in "$unpacked"/*.dll "$unpacked"/*.dylib; do
    [ -e "$lib" ] || continue
    cp -L "$lib" "$pkg/runtimes/$rid/native/"
  done
  cp "$unpacked"/LICENSES/* "$pkg/LICENSES/"
  cp "$unpacked/BUILD.txt" "$pkg/LICENSES/BUILD-$rid.txt"
  echo "$rid: $(ls "$pkg/runtimes/$rid/native" | tr '\n' ' ')"
done

# A package of this version restored before (perhaps with other RIDs) would win over the new one: NuGet keeps it by version.
packages=${NUGET_PACKAGES:-$HOME/.nuget/packages}
rm -rf "$packages/thix.videonatives/$version"
rm -f "$feed"/*.nupkg
dotnet pack "$root/natives/Thix.VideoNatives.csproj" -c Release -p:PackageVersion="$version" -o "$feed" --nologo -v:q
ls -la "$feed"
