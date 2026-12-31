// Drives the real window with real key events and checks what it shows.
// Usage: Test.app/Contents/MacOS/DumbMoviePlayer9000 <samples folder> <screenshot folder> <text | pictures | fullscreen>
// Each run tests one thing, so they can go in parallel. Only the fullscreen run takes over the screen.
import AppKit
import AVFoundation

let samples = URL(fileURLWithPath: CommandLine.arguments[1]), shots = CommandLine.arguments[2]
var failures = 0
func check(_ ok: Bool, _ what: String) { print(ok ? "ok    " : "FAIL  ", what); if !ok { failures += 1 } }

@MainActor func wait(_ s: Double) async { try? await Task.sleep(nanoseconds: UInt64(s * 1e9)) }
@MainActor func until(_ limit: Double, _ done: () -> Bool) async -> Bool {
    let end = Date() + limit
    while !done() { if Date() > end { return false }; await wait(0.02) }
    return true
}

@MainActor func run(_ p: Player) async {
    p.player.isMuted = true
    var text: String? { if case .text(let s)? = p.root.subtitle.content { return s }; return nil }
    var isImage: Bool { if case .image? = p.root.subtitle.content { return true }; return false }
    func key(_ code: UInt16, _ chars: String) {
        for type in [NSEvent.EventType.keyDown, .keyUp] {
            NSApp.sendEvent(NSEvent.keyEvent(with: type, location: .zero, modifierFlags: [], timestamp: 0, windowNumber: p.window.windowNumber,
                context: nil, characters: chars, charactersIgnoringModifiers: chars, isARepeat: false, keyCode: code)!)
        }
    }
    func load(_ url: URL) async -> Bool {
        p.open(url)
        return await until(120) { p.movie != nil && p.player.timeControlStatus == .playing && p.player.currentTime().seconds > 0.1 }
    }
    func seek(_ t: Double) async { p.seek(to: t); _ = await until(5) { abs(p.player.currentTime().seconds - t) < 0.05 }; await wait(0.15) }
    func layoutOK(_ what: String) {
        p.root.layoutSubtreeIfNeeded(); p.root.display()
        if p.root.giant {
            let v = p.root.subtitle, b = v.bounds, d = v.drawnRect, m = p.root.video.frame
            check(abs(d.minX - b.minX - 5) < 1 && abs(b.maxX - 5 - d.maxX) < 1 && abs(d.minY - b.minY - 5) < 1 && abs(b.maxY - 5 - d.maxY) < 1
                  && !v.frame.intersects(m) && v.layer?.contentsScale == p.window.backingScaleFactor,
                  "\(what), giant: text \(Int(d.width))x\(Int(d.height)) of \(Int(b.width))x\(Int(b.height)), movie \(Int(m.width))x\(Int(m.height)), scale \(p.window.backingScaleFactor)")
            return
        }
        let s = p.root.subtitle, v = p.root.video.frame, drawn = s.convert(s.drawnRect, to: p.root)
        check(drawn.height > 0 && s.bounds.contains(s.drawnRect) && p.root.bounds.contains(drawn) && !drawn.intersects(v)
              && !drawn.intersects(p.root.controls.frame) && !v.intersects(p.root.controls.frame),
              "\(what): subtitle \(Int(drawn.width))x\(Int(drawn.height)), movie \(Int(v.width))x\(Int(v.height)), window \(Int(p.root.bounds.width))x\(Int(p.root.bounds.height)), no overlap")
    }
    func shot(_ name: String) async {
        await wait(0.4)
        // An app may capture its own window without the screen recording permission.
        typealias Capture = @convention(c) (CGRect, UInt32, UInt32, UInt32) -> Unmanaged<CGImage>?
        guard let f = dlsym(UnsafeMutableRawPointer(bitPattern: -2), "CGWindowListCreateImage") else { return print("note   no capture") }
        guard let image = unsafeBitCast(f, to: Capture.self)(.null, 8, UInt32(p.window.windowNumber), 9)?.takeRetainedValue()
        else { return print("note   screenshot \(name) was refused") }
        try? NSBitmapImageRep(cgImage: image).representation(using: .png, properties: [:])!.write(to: URL(fileURLWithPath: "\(shots)/\(name).png"))
    }

    if CommandLine.arguments[3] == "text" {
    check(p.root.giant, "giant text is on by default"); p.toggleGiant()
    // Embedded Latvian text
    check(await load(samples.appendingPathComponent("h264.mkv")), "h264.mkv opens and plays")
    check(p.movie?.videoWasCopied == true, "H.264 video is copied")
    check(await until(3) { text == "Jā!" }, "first cue appears, tags stripped, Latvian track chosen")
    var t = p.time; check(abs(t - 1) < 0.15, "it appears at 1.0 s (\(t))")
    check(await until(3) { text == nil }, "it goes away"); t = p.time; check(abs(t - 3) < 0.15, "at 3.0 s (\(t))")
    key(49, " "); await wait(0.2); check(p.player.timeControlStatus == .paused, "space pauses")
    await seek(6)
    let long = text ?? ""
    check(long.hasPrefix("Šķiet, ka vecā ģērbtuve") && long.hasSuffix("draudziņ!”") && long.contains("\n"), "seek to 6 s shows the long two-line cue")
    layoutOK("long cue"); await shot("sample-long")
    for size in [(760, 360), (900, 1000), (1600, 500), (1100, 700)] {
        p.window.setContentSize(NSSize(width: size.0, height: size.1)); await wait(0.1); layoutOK("resized")
    }
    key(124, "\u{F703}"); await wait(0.4); check(abs(p.time - 11) < 0.05 && text?.contains("kaķis") == true, "right arrow skips to 11 s, dialogue cue")
    layoutOK("dialogue"); await shot("sample-dialogue")
    key(124, "\u{F703}"); key(124, "\u{F703}"); await wait(0.4); check(abs(p.time - 20) < 0.1, "two quick presses stop at the end")
    await seek(15); check(text == "āčēģīķļņšūž ĀČĒĢĪĶĻŅŠŪŽ", "all Latvian letters"); layoutOK("letters"); await shot("sample-letters")
    key(123, "\u{F702}"); key(123, "\u{F702}"); await wait(0.4); check(abs(p.time - 5) < 0.05 && text == long, "left arrow twice goes back to 5 s")
    await seek(3.9); check(text == nil, "nothing at 3.9 s")
    p.subtitlesEarlier(); check(text == long, "0.25 s earlier shows the next cue"); p.subtitlesLater(); check(text == nil, "and later hides it")
    await seek(5); p.selectSubtitle(0); check(text == "English line", "switch to the English subtitles")
    p.selectAudio(0); await wait(0.5)
    if let item = p.player.currentItem, let g = try? await item.asset.loadMediaSelectionGroup(for: .audible) {
        check(item.currentMediaSelection.selectedMediaOption(in: g) == g.options[0], "switch to English sound")
        p.selectAudio(1); await wait(0.5); check(item.currentMediaSelection.selectedMediaOption(in: g) == g.options[1], "and back to Latvian")
    }
    // Giant text, switched on while playing
    p.player.play(); await wait(0.3); p.toggleGiant(); await wait(0.3)
    check(p.root.giant && Player.settings.bool(forKey: "giantText") && p.player.timeControlStatus == .playing, "giant text switches on mid-playback and is remembered")
    check(p.root.video.playerLayer.videoGravity == .resize, "movie is stretched, not letterboxed")
    check(await until(4) { p.root.controls.isHidden }, "controls hide when the mouse rests (key window: \(p.window.isKeyWindow), mouse at \(p.window.mouseLocationOutsideOfEventStream))")
    p.player.pause(); p.selectSubtitle(1)
    for (t, name) in [(2.0, "short"), (6, "long"), (11, "dialogue"), (15, "letters")] {
        await seek(t); layoutOK(name); await shot("giant-\(name)")
        for size in [(760, 360), (760, 1100), (1100, 700)] { p.window.setContentSize(NSSize(width: size.0, height: size.1)); await wait(0.1); layoutOK("resized") }
    }
    await seek(9.5); p.root.display(); check(p.root.subtitle.content == nil && p.root.subtitle.drawnRect == .zero, "empty when nobody speaks")
    p.toggleGiant(); await seek(5); check(!p.root.giant && !p.root.controls.isHidden && text == long, "and back off"); layoutOK("normal again")
    p.open(samples.appendingPathComponent("lv-1257.srt")); check(text == long, "separate Windows-1257 .srt reads the same")
    p.open(samples.appendingPathComponent("lv.srt")); check(text == long, "separate UTF-8 .srt reads the same")

    // Video and audio AVFoundation cannot play as they are
    check(await load(samples.appendingPathComponent("transcode.mkv")), "10-bit H.264 + Opus + ASS opens and plays")
    check(p.movie?.videoWasCopied == false, "video is transcoded")
    p.player.pause(); await seek(6); check(text?.hasPrefix("Šķiet") == true && text?.contains("{") == false, "ASS cue is clean")
    check((try? FileManager.default.contentsOfDirectory(atPath: Converter.cache.path).count) == 1, "previous temporary files are gone")
    check(await load(samples.appendingPathComponent("nosubs.mkv")), "movie without subtitles plays"); check(text?.hasPrefix("No subtitles") == true, "and says so")
    p.open(samples.appendingPathComponent("lv.srt")); p.player.pause(); await seek(2); check(text == "Jā!", "adding an .srt to it works")
    p.open(samples.appendingPathComponent("lv.srt.missing.mkv")); await wait(1); check(p.movie == nil && text != nil, "missing file shows a message: \(text ?? "")")

    }

    if CommandLine.arguments.last == "fullscreen" {
        check(await load(samples.appendingPathComponent("h264.mkv")), "opens with giant text already on"); p.player.pause()
        p.fullscreen(); check(await until(5) { p.window.styleMask.contains(.fullScreen) }, "enters fullscreen"); await wait(1)
        await seek(6); layoutOK("fullscreen"); await shot("fullscreen-giant")
        p.toggleGiant(); await wait(0.3); layoutOK("fullscreen"); await shot("fullscreen-normal")
        p.fullscreen(); check(await until(5) { !p.window.styleMask.contains(.fullScreen) }, "leaves fullscreen"); await wait(1)
    } else if CommandLine.arguments[3] == "pictures" {
        let began = Date()
        p.open(samples.appendingPathComponent("pictures.mkv"))
        check(await until(30) { p.player.timeControlStatus == .playing }, "movie with picture subtitles plays")
        // The very first recognition on a Mac waits for macOS to prepare its model.
        check(await until(45) { text != nil && p.time > 1 }, "a cue is real text \(String(format: "%.2f", -began.timeIntervalSinceNow)) s after opening, at \(String(format: "%.2f", p.time)) s in the movie")
        check(p.movie!.subtitles.count == 2, "text and pictures are both offered")
        guard let read = p.movie!.subtitles[0].source as? RecognizedSubtitles else { check(false, "pictures are read"); return }
        p.player.pause()
        let expected = ["No!", "This movie is much too large.", "- Who shrank the film?\n- You did.", "I'll sell it for $9,000.",
                        "Nobody came to the cinema\nto look at the pictures, did they?"]
        check(read.pictures.spans.count == expected.count, "all \(expected.count) pictures are found")
        for (n, (span, words)) in zip(read.pictures.spans, expected).enumerated() {
            await seek(span.start + 0.3); _ = await until(5) { text != nil }
            check(text == words, "reads \(words.debugDescription)" + (text == words ? "" : " as \(text.debugDescription)"))
            layoutOK("picture cue"); await shot("pictures-\(n)")
        }
        p.selectSubtitle(1); await seek(read.pictures.spans[1].start + 0.3); check(isImage, "pictures can still be chosen"); layoutOK("picture")
        p.toggleGiant(); await wait(0.2); layoutOK("picture, normal layout")
    }
    p.close()
    check((try? FileManager.default.contentsOfDirectory(atPath: Converter.cache.path).isEmpty) != false, "temporary files deleted on close")
    try? FileManager.default.removeItem(at: Converter.cache)
    Player.settings.removePersistentDomain(forName: suite)
    print(failures == 0 ? "ALL PASSED" : "\(failures) FAILED"); exit(failures == 0 ? 0 : 1)
}

setvbuf(stdout, nil, _IONBF, 0)
Converter.cache = Converter.cache.deletingLastPathComponent().appendingPathComponent("DumbMoviePlayer9000-test-\(getpid())")
let suite = "dumb-movie-player-test-\(getpid())"
Player.settings = UserDefaults(suiteName: suite)!
let delegate = AppDelegate()
delegate.staysBehind = CommandLine.arguments.last != "fullscreen"
NSApplication.shared.delegate = delegate
NSApp.setActivationPolicy(.regular)
Task { @MainActor in await wait(1); await run(delegate.player) }
NSApp.run()
