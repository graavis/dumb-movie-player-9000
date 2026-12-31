#!/bin/bash
# Makes small test movies in the folder given as the first argument. Needs ffmpeg, and python3 with Pillow.
set -euo pipefail
HERE=$(cd "$(dirname "$0")" && pwd); mkdir -p "$1"; cd "$1"
cat > lv.srt <<'S'
1
00:00:01,000 --> 00:00:03,000
<i>Jā!</i>

2
00:00:04,000 --> 00:00:09,000
{\an8}Šķiet, ka vecā ģērbtuve pie jūras ir pilnīgi tukša, <b>bet</b> kaķēns
joprojām čukst: „Žēl, ka ļaudis mūs aizmirsuši, mīļo ņipro draudziņ!”

3
00:00:10,000 --> 00:00:12,000
- Kur ir kaķēns?
- Aiz stūra, ēd ķiršus.

4
00:00:14,000 --> 00:00:19,000
āčēģīķļņšūž ĀČĒĢĪĶĻŅŠŪŽ
S
printf '1\n00:00:01,000 --> 00:00:03,000\nYes!\n\n2\n00:00:04,000 --> 00:00:09,000\nEnglish line\n' > en.srt
iconv -f UTF-8 -t WINDOWS-1257 lv.srt > lv-1257.srt
python3 "$HERE/make-pictures.py" pictures.sup
FF="ffmpeg -nostdin -v error -y"
SRC="-f lavfi -i testsrc2=s=640x480:r=25:d=20 -f lavfi -i sine=440:d=20 -f lavfi -i sine=880:d=20"
SUB="-i en.srt -i lv.srt -map 0 -map 1 -map 2 -map 3 -map 4 -metadata:s:a:0 language=eng -metadata:s:a:1 language=lav -metadata:s:s:0 language=eng -metadata:s:s:1 language=lav"
$FF $SRC $SUB -c:v libx264 -pix_fmt yuv420p -c:a ac3 -c:s srt h264.mkv
$FF $SRC $SUB -c:v libx265 -x265-params log-level=error -pix_fmt yuv420p10le -c:a libopus -c:s ass hevc10-ass.mkv
$FF $SRC $SUB -c:v libx264 -pix_fmt yuv420p -c:a aac -c:s mov_text movtext.mp4
$FF $SRC $SUB -c:v libx264 -pix_fmt yuv420p -c:a aac -c:s srt -f matroska -live 1 - > streamed.mkv # sizes left out
$FF $SRC -map 0 -map 1 -c:v libx264 -pix_fmt yuv420p -c:a aac nosubs.mkv
# ffmpeg starts a file at its first cue, so put the first second back.
$FF $SRC -itsoffset 1 -i pictures.sup -map 0 -map 1 -map 3 -c:v libx264 -pix_fmt yuv420p -c:a aac -c:s copy -metadata:s:s:0 language=eng pictures.mkv
# Black until exactly 5 s, then white: shows whether the clock agrees with the picture.
$FF -f lavfi -i "color=black:s=1920x1080:r=25:d=5" -f lavfi -i "color=white:s=1920x1080:r=25:d=5" -f lavfi -i sine=440:d=10 \
  -filter_complex "[0][1]concat[v]" -map "[v]" -map 2 -c:v libx264 -pix_fmt yuv420p -c:a aac flash.mkv
echo "This is not a movie." > cut.txt
