# Dumb Movie Player 9000

A movie player that knows what you are really there for: the subtitles.

The subtitles are enormous. The movie is a small squashed strip at the bottom, about the size of a subtitle.

![A giant subtitle reading "This movie is much too large." above a tiny squashed movie](screenshot.png)

## What it does

- **Giant Text**, on by default, stretches every subtitle until it fills the window. "No!" gets the whole screen. So does everything else.
- The movie is squashed to fit under the text. The aspect ratio did not survive.
- Turn Giant Text off and you get merely large subtitles and a tiny movie in its correct shape, for purists.
- Plays `.mkv`, `.mp4` and most other things ffmpeg can read.
- Uses the subtitles inside the movie, or an `.srt` you drop on the window (UTF-8 or Windows-1257).
- Subtitles stored as pictures (Blu-ray PGS) are read into real text on your own Mac. Nothing is uploaded.

## Download

**Mac:** get the `.dmg` from the [latest release](https://github.com/graavis/dumb-movie-player-9000/releases/latest), open it, and drag the app to Applications. It is for Apple silicon Macs with macOS 14 or later, though so far only macOS 27 has seen it.

The app is not notarized by Apple, so macOS will refuse to open it the first time. Try to open it once, then go to System Settings > Privacy & Security, scroll down, and click Open Anyway.

**Windows:** in progress. The movie will be just as small there.

## Controls

| | |
|---|---|
| Open a movie or `.srt` | drop it on the window, or ⌘O |
| Play / pause | space |
| Skip 5 seconds | ← → |
| Giant Text | ⌘G |
| Fullscreen | ⌃⌘F |

Seeking, volume, sound track, subtitle track and subtitle delay are in the small bar at the bottom. In Giant Text it hides until you move the mouse, because it is not a subtitle.

## Build it on a Mac

You need macOS 14 or later and the Xcode command line tools (`xcode-select --install`). Then:

```bash
./mac/build.sh
```

This makes `mac/Dumb Movie Player 9000.app`. The first build also downloads the ffmpeg source and builds a small copy of it for the app, which takes a minute or two. `./mac/make-dmg.sh` makes the installer.

### Tests

The tests make their own movies, which needs a full ffmpeg (`brew install ffmpeg`).

```bash
./mac/build.sh test
./mac/Tests/make-samples.sh /tmp/samples
mkdir -p /tmp/shots
mac/build/Test.app/Contents/MacOS/DumbMoviePlayer9000 /tmp/samples /tmp/shots text
```

Replace `text` with `pictures` or `fullscreen` for the other two runs.

## Known limits

- The first time it reads picture subtitles, macOS prepares its text recognition, which can take a minute. Until then you see the original pictures, stretched.
- macOS cannot read some languages from pictures, Latvian among them. Those stay pictures.
- DVD picture subtitles (VobSub) are not shown.
- While a movie is open, a temporary copy about the size of the movie sits in the cache folder.
- You will not see much of the movie.

## Credits

Movies are opened by [FFmpeg](https://ffmpeg.org) 9.1, licensed under the [LGPL 2.1 or later](https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html). Its source is attached to each release, and `mac/build-ffmpeg.sh` shows how the Mac copy is built.
