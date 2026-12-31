#!/bin/bash
# Builds "Dumb Movie Player 9000.app" next to this script. "./build.sh test" also builds the test runner.
set -euo pipefail
cd "$(dirname "$0")"
APP="Dumb Movie Player 9000.app"
[ -x vendor/ffmpeg/ffmpeg ] && [ -x vendor/ffmpeg/ffprobe ] || ./build-ffmpeg.sh
make_app() { # <app path> <main.swift>
  rm -rf "$1"; mkdir -p "$1/Contents/MacOS" "$1/Contents/Resources"
  cp App/Info.plist "$1/Contents/"
  cp App/AppIcon.icns App/Credits.html "$1/Contents/Resources/"
  cp -R vendor/ffmpeg "$1/Contents/Resources/ffmpeg"
  swiftc -O -file-prefix-map "$PWD=." -target "$(uname -m)-apple-macosx14.0" Sources/*.swift "$2" -o "$1/Contents/MacOS/DumbMoviePlayer9000"
  strip -S -x "$1/Contents/MacOS/DumbMoviePlayer9000"
  codesign --force --sign - "$1"
}
if [ "${1:-}" = test ]; then mkdir -p build; make_app "build/Test.app" Tests/main.swift & TEST=$!; fi
make_app "$APP" App/main.swift
if [ -n "${TEST:-}" ]; then wait "$TEST"; fi
codesign --verify --strict "$APP"
echo "Built $PWD/$APP"
