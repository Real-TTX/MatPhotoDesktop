#!/usr/bin/env bash
# Checks ThixPhoto's video natives of one RID in a folder (a stage of .github/workflows/video-natives.yml, later also
# ThixPhoto.app/Contents/MacOS): exactly the FFmpeg libraries plus OpenAL Soft, nothing else, and
#   win-x64   : every DLL imports only system DLLs of the allow-list or its siblings (x86_64-w64-mingw32-objdump);
#   osx-<arch>: one architecture, install name @rpath/<file>, links only @rpath siblings, /usr/lib and /System/Library,
#               LC_RPATH @loader_path, minos <= MACOS_MIN (13.0), a valid signature.
#
#   scripts/check-video-natives.sh <rid> <folder> [--others-allowed]
#     --others-allowed: the folder may hold other files (an app bundle); without it only BUILD.txt and LICENSES/ may be beside the libraries.
set -euo pipefail

rid=$1
dir=$2
others=${3:-}
macos_min=${MACOS_MIN:-13.0}
failed=0
fail() { echo "::error::$*"; failed=1; }

case "$rid" in
  win-x64)
    expected=(avcodec-63.dll avfilter-12.dll avformat-63.dll avutil-61.dll swresample-7.dll swscale-10.dll OpenAL32.dll)
    pattern='*.dll' ;;
  osx-x64|osx-arm64)
    expected=(libavcodec.63.dylib libavfilter.12.dylib libavformat.63.dylib libavutil.61.dylib libswresample.7.dylib libswscale.10.dylib libopenal.1.dylib)
    pattern='*.dylib' ;;
  *) echo "unknown rid: $rid" >&2; exit 2 ;;
esac

# Exactly these libraries.
for name in "${expected[@]}"; do
  [ -f "$dir/$name" ] || fail "$rid: $name is missing"
  [ -L "$dir/$name" ] && fail "$rid: $name is a link, not a file"
done
if [ "$others" != "--others-allowed" ]; then
  while IFS= read -r -d '' path; do
    name=${path#"$dir"/}
    case "$name" in
      BUILD.txt|LICENSES|LICENSES/*) ;;
      *) printf '%s\n' "${expected[@]}" | grep -qx "$name" || fail "$rid: $name does not belong here" ;;
    esac
  done < <(find "$dir" -mindepth 1 -print0)
else
  for path in "$dir"/lib{avcodec,avformat,avutil,avfilter,swscale,swresample,openal}*.dylib "$dir"/{avcodec,avformat,avutil,avfilter,swscale,swresample,postproc,avdevice}-*.dll; do
    [ -e "$path" ] || continue
    printf '%s\n' "${expected[@]}" | grep -qx "$(basename "$path")" || fail "$rid: $(basename "$path") does not belong here"
  done
fi

if [ "$rid" = win-x64 ]; then
  # System DLLs the libraries may import (case-insensitive): the C runtime, Win32, Media Foundation, Direct3D 11, the audio APIs.
  allowed='^(kernel32|msvcrt|api-ms-win-crt-[a-z0-9-]+|advapi32|bcrypt|ole32|user32|shell32|mfplat|mf|mfuuid|d3d11|dxgi|winmm|avrt)\.dll$'
  for name in "${expected[@]}"; do
    [ -f "$dir/$name" ] || continue
    echo "== $name"
    while read -r dll; do
      lower=$(echo "$dll" | tr '[:upper:]' '[:lower:]')
      if printf '%s\n' "${expected[@]}" | tr '[:upper:]' '[:lower:]' | grep -qx "$lower"; then echo "   $dll (sibling)"; continue; fi
      if echo "$lower" | grep -Eq "$allowed"; then echo "   $dll"; else fail "$name imports $dll, which is not on the allow-list"; fi
    done < <(x86_64-w64-mingw32-objdump -p "$dir/$name" | sed -n 's/^[[:space:]]*DLL Name: //p' | tr -d '\r')
  done
else
  arch=${rid#osx-}; [ "$arch" = x64 ] && arch=x86_64
  for name in "${expected[@]}"; do
    file=$dir/$name
    [ -f "$file" ] || continue
    echo "== $name"
    archs=$(lipo -archs "$file")
    [ "$archs" = "$arch" ] || fail "$name: architectures '$archs', expected '$arch'"
    id=$(otool -D "$file" | sed -n 2p)
    [ "$id" = "@rpath/$name" ] || fail "$name: install name '$id', expected '@rpath/$name'"
    while read -r dep; do
      case "$dep" in
        "$id") ;;
        @rpath/*) printf '%s\n' "${expected[@]}" | grep -qx "${dep#@rpath/}" || fail "$name links $dep, which is not one of the natives" ;;
        /usr/lib/*|/System/Library/*) ;;
        *) fail "$name links $dep" ;;
      esac
      echo "   $dep"
    done < <(otool -L "$file" | tail -n +2 | sed 's/^[[:space:]]*//; s/ (compatibility.*//')
    otool -l "$file" | grep -A2 'cmd LC_RPATH' | grep -q 'path @loader_path ' || fail "$name: no LC_RPATH @loader_path"
    minos=$(vtool -show-build "$file" | awk '$1 == "minos" { print $2; exit }')
    if [ -z "$minos" ]; then
      minos=$(otool -l "$file" | awk '/LC_VERSION_MIN_MACOSX/ { found = 1 } found && $1 == "version" { print $2; exit }')
    fi
    echo "   minos $minos"
    [ -n "$minos" ] && [ "$(printf '%s\n%s\n' "$minos" "$macos_min" | sort -V | tail -n1)" = "$macos_min" ] \
      || fail "$name: minos '$minos' is above $macos_min"
    codesign --verify --strict "$file" || fail "$name: the signature is not valid"
  done
fi

if [ "$failed" != 0 ]; then echo "$rid: the natives check failed"; exit 1; fi
echo "$rid: the natives are as they should be"
