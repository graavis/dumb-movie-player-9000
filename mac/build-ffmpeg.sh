#!/bin/bash
# Builds a small LGPL ffmpeg and ffprobe from the official source into vendor/ffmpeg.
# They need only libraries that come with macOS. Nothing is installed. build.sh runs this once.
set -euo pipefail
cd "$(dirname "$0")"
VERSION=9.1
SHA256=1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433
mkdir -p vendor && cd vendor
[ -f ffmpeg-$VERSION.tar.xz ] || curl -fLO https://ffmpeg.org/releases/ffmpeg-$VERSION.tar.xz
echo "$SHA256  ffmpeg-$VERSION.tar.xz" | shasum -a 256 -c - >/dev/null
rm -rf ffmpeg-$VERSION ffmpeg && tar xf ffmpeg-$VERSION.tar.xz && cd ffmpeg-$VERSION
CONFIGURE=(
  --arch="$(uname -m)" --cc=clang --extra-cflags=-mmacosx-version-min=14.0 --extra-ldflags=-mmacosx-version-min=14.0
  --disable-autodetect --enable-videotoolbox --enable-audiotoolbox --enable-zlib
  --disable-debug --disable-doc --disable-ffplay --disable-network --disable-devices
  --disable-encoders --enable-encoder=h264_videotoolbox,aac,srt,subrip
  --disable-muxers --enable-muxer=mp4,srt,sup
  --disable-filters --enable-filter=scale,format,aformat,aresample,null,anull,hflip,vflip,transpose,rotate
)
echo "./configure ${CONFIGURE[*]}" > ../configure-line.txt
./configure "${CONFIGURE[@]}" > ../configure.log
make -j"$(sysctl -n hw.ncpu)" ffmpeg ffprobe > ../make.log 2>&1 || { tail -20 ../make.log >&2; exit 1; }
mkdir -p ../ffmpeg
cp ffmpeg ffprobe ../ffmpeg/
cp COPYING.LGPLv2.1 ../ffmpeg/
cd .. && strip ffmpeg/ffmpeg ffmpeg/ffprobe && codesign --force --sign - ffmpeg/ffmpeg ffmpeg/ffprobe
ffmpeg/ffmpeg -hide_banner -L | grep -q "GNU Lesser General Public" || { echo "This ffmpeg is not LGPL" >&2; exit 1; }
rm -rf ffmpeg-$VERSION
