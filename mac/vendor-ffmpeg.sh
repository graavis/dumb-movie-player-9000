#!/bin/bash
# Copies ffmpeg, ffprobe and every library they need into vendor/ffmpeg, rewritten to load from
# their own folder. build.sh runs this once. Uses Homebrew's ffmpeg, or the folder in FFMPEG_DIR.
set -euo pipefail
cd "$(dirname "$0")"
BREW=$(brew --prefix 2>/dev/null || true)
FROM=${FFMPEG_DIR:-${BREW:+$BREW/bin}}
if [ -z "$FROM" ] || [ ! -x "$FROM/ffmpeg" ] || [ ! -x "$FROM/ffprobe" ]; then
  echo "No ffmpeg and ffprobe found${FROM:+ in $FROM}." >&2
  echo "Run 'brew install ffmpeg', or set FFMPEG_DIR to a folder that has both." >&2
  exit 1
fi
OUT=vendor/ffmpeg
rm -rf "$OUT"; mkdir -p "$OUT"
deps() { otool -L "$1" | tail -n +2 | awk '{print $1}' | grep -Ev '^(/usr/lib|/System)/' || true; }
resolve() { # <reference> <folder of the original file that uses it>
  case "$1" in
    @loader_path/*) echo "$2/${1#@loader_path/}";;
    @rpath/*) if [ -e "$2/${1#@rpath/}" ]; then echo "$2/${1#@rpath/}"; else ls "$BREW"/opt/*/lib/"${1#@rpath/}" | head -1; fi;;
    *) echo "$1";;
  esac
}
add() { # <original file>
  local src name d from
  src=$(realpath "$1"); name=$(basename "$1")
  [ -e "$OUT/$name" ] && return 0
  cp "$src" "$OUT/$name"; chmod u+w "$OUT/$name"
  for d in $(deps "$src"); do
    [ "$(basename "$d")" = "$name" ] && continue
    from=$(resolve "$d" "$(dirname "$src")")
    add "$from"
    install_name_tool -change "$d" "@loader_path/$(basename "$d")" "$OUT/$name" 2>/dev/null
  done
  case "$name" in *.dylib) install_name_tool -id "@loader_path/$name" "$OUT/$name" 2>/dev/null;; esac
  codesign --force --sign - "$OUT/$name" 2>/dev/null
}
add "$FROM/ffmpeg"
add "$FROM/ffprobe"
for f in "$OUT"/*; do
  if deps "$f" | grep -v '^@loader_path/'; then echo "$f still needs a library outside its folder" >&2; exit 1; fi
done
