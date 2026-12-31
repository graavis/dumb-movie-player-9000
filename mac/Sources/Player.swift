import AppKit
import AVFoundation
import UniformTypeIdentifiers

final class Player: NSObject {
    let window: NSWindow
    let root: RootView
    let player = AVPlayer()

    private let playButton = NSButton(), seekBar = NSSlider(), clock = NSTextField(labelWithString: "0:00 / 0:00")
    private let volume = NSSlider(), delayLabel = NSTextField(labelWithString: "")
    private let giantButton = NSButton(title: "Giant Text", target: nil, action: nil)
    private let subtitleMenu = NSPopUpButton(), audioMenu = NSPopUpButton()

    private(set) var movie: Movie?
    private var subtitles: [Movie.Subtitle] = []
    private var current: SubtitleSource?
    private var shownKey: String?
    private var delay = 0.0
    private var seekTarget: Double?
    private var converter: Converter?
    private var statusWatch: NSKeyValueObservation?, rateWatch: NSKeyValueObservation?

    override init() {
        let bar = NSStackView(frame: NSRect(x: 0, y: 0, width: 1076, height: 34))
        root = RootView(controls: bar)
        window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 1100, height: 700),
                          styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: false)
        super.init()
        window.title = "Dumb Movie Player 9000"
        window.appearance = NSAppearance(named: .darkAqua)
        window.collectionBehavior = .fullScreenPrimary
        window.contentMinSize = NSSize(width: 760, height: 360)
        window.isReleasedWhenClosed = false
        window.contentView = root
        window.center()
        root.onDrop = { [weak self] in self?.open($0) }
        root.video.playerLayer.player = player

        func button(_ symbol: String, _ tip: String, _ action: Selector) -> NSButton {
            let b = NSButton(image: NSImage(systemSymbolName: symbol, accessibilityDescription: tip)!, target: self, action: action)
            b.toolTip = tip
            style(b)
            return b
        }
        func style(_ b: NSButton) { b.isBordered = false; b.contentTintColor = .gray; b.refusesFirstResponder = true }
        playButton.target = self; playButton.action = #selector(togglePlay); style(playButton)
        seekBar.target = self; seekBar.action = #selector(seekBarMoved); seekBar.isEnabled = false
        volume.target = self; volume.action = #selector(volumeMoved); volume.doubleValue = 1; volume.toolTip = "Volume"
        for s in [seekBar, volume] { s.controlSize = .mini; s.refusesFirstResponder = true; s.trackFillColor = .darkGray }
        for l in [clock, delayLabel] { l.font = .monospacedDigitSystemFont(ofSize: 10, weight: .regular); l.textColor = .gray }
        for (m, action, tip) in [(subtitleMenu, #selector(subtitlePicked), "Subtitles"), (audioMenu, #selector(audioPicked), "Sound")] {
            m.target = self; m.action = action; m.toolTip = tip; m.refusesFirstResponder = true
            m.controlSize = .mini; m.font = .systemFont(ofSize: 10); m.isBordered = false
            m.widthAnchor.constraint(lessThanOrEqualToConstant: 130).isActive = true
            m.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        }
        giantButton.target = self; giantButton.action = #selector(toggleGiant); giantButton.font = .systemFont(ofSize: 10, weight: .bold)
        giantButton.toolTip = "Fill the screen with the subtitles and squash the movie (⌘G)"; style(giantButton)
        let speaker = NSImageView(image: NSImage(systemSymbolName: "speaker.wave.2", accessibilityDescription: "Volume")!)
        speaker.contentTintColor = .gray
        bar.setViews([button("folder", "Open a movie", #selector(chooseFile)), playButton, seekBar, clock, speaker, volume,
                      audioMenu, subtitleMenu,
                      button("minus", "Subtitles earlier", #selector(subtitlesEarlier)), delayLabel,
                      button("plus", "Subtitles later", #selector(subtitlesLater)), giantButton,
                      button("arrow.up.left.and.arrow.down.right", "Fullscreen", #selector(fullscreen))], in: .leading)
        bar.spacing = 8
        volume.widthAnchor.constraint(equalToConstant: 60).isActive = true
        seekBar.widthAnchor.constraint(greaterThanOrEqualToConstant: 100).isActive = true
        seekBar.setContentHuggingPriority(.init(1), for: .horizontal)

        rateWatch = player.observe(\.timeControlStatus) { [weak self] _, _ in DispatchQueue.main.async { self?.updatePlayButton() } }
        player.addPeriodicTimeObserver(forInterval: CMTime(value: 1, timescale: 30), queue: .main) { [weak self] _ in self?.tick() }
        NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] e in self?.handleKey(e) == true ? nil : e }
        updatePlayButton()
        Self.settings.register(defaults: ["giantText": true])
        setGiant(Self.settings.bool(forKey: "giantText"))
        reset(message: "Drop a movie here")
    }

    // MARK: Giant text

    static var settings = UserDefaults.standard

    @objc func toggleGiant() { setGiant(!root.giant); Self.settings.set(root.giant, forKey: "giantText") }

    private func setGiant(_ on: Bool) {
        root.giant = on
        giantButton.contentTintColor = on ? .white : .gray
    }

    // MARK: Opening

    @objc func chooseFile() {
        let panel = NSOpenPanel()
        panel.message = "Open a movie, or an .srt for the movie that is playing"
        if panel.runModal() == .OK, let url = panel.url { open(url) }
    }

    func open(_ url: URL) {
        if url.pathExtension.lowercased() == "srt" { openSubtitles(url) } else { openMovie(url, transcode: false) }
    }

    private func openSubtitles(_ url: URL) {
        guard movie != nil else { return say("Open a movie first") }
        guard let data = try? Data(contentsOf: url) else { return say("Cannot read that file") }
        let track = Movie.Track(name: url.lastPathComponent, isLatvian: false, isDefault: false)
        subtitles.append(Movie.Subtitle(track: track, source: TextSubtitles(data: data)))
        fillMenus()
        selectSubtitle(subtitles.count - 1)
    }

    private func openMovie(_ url: URL, transcode: Bool) {
        close()
        reset(message: "0%")
        window.title = url.deletingPathExtension().lastPathComponent
        let converter = Converter()
        self.converter = converter
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let result = Result {
                try converter.convert(url, transcode: transcode) { p in
                    DispatchQueue.main.async {
                        if self?.converter === converter, self?.movie == nil { self?.say("\(Int(p * 100))%") }
                    }
                }
            }
            DispatchQueue.main.async {
                guard let self, self.converter === converter else { return }
                switch result {
                case .success(let movie): self.start(movie, from: url)
                case .failure(let error): self.close(); self.reset(message: error.localizedDescription)
                }
            }
        }
    }

    private func start(_ movie: Movie, from original: URL) {
        let item = AVPlayerItem(url: movie.file)
        statusWatch = item.observe(\.status) { [weak self] item, _ in
            DispatchQueue.main.async {
                guard let self, self.player.currentItem === item else { return }
                if item.status == .readyToPlay { self.ready(item) }
                if item.status == .failed {
                    // Copying was not good enough for AVFoundation, so make it a plain H.264 file.
                    if movie.videoWasCopied { self.openMovie(original, transcode: true) } else {
                        self.close(); self.reset(message: item.error?.localizedDescription ?? "This movie does not play")
                    }
                }
            }
        }
        self.movie = movie
        subtitles = movie.subtitles
        player.replaceCurrentItem(with: item)
    }

    private func ready(_ item: AVPlayerItem) {
        guard let movie, !seekBar.isEnabled else { return }
        let size = item.presentationSize
        if size.width > 0, size.height > 0 { root.videoAspect = size.width / size.height }
        root.video.isHidden = false
        root.needsLayout = true
        seekBar.isEnabled = true
        seekBar.maxValue = item.duration.seconds
        fillMenus()
        func best(_ tracks: [Movie.Track]) -> Int? {
            tracks.firstIndex(where: \.isLatvian) ?? tracks.firstIndex(where: \.isDefault) ?? (tracks.isEmpty ? nil : 0)
        }
        for s in movie.subtitles {
            guard let text = s.source as? RecognizedSubtitles else { continue }
            text.onChange = { [weak self] in self?.showSubtitle() }
            text.start()
        }
        root.wakeControls()
        if let a = best(movie.audio) { selectAudio(a) }
        selectSubtitle(best(movie.subtitles.map(\.track)))
        player.play()
    }

    /// Stops playback and deletes the temporary files.
    func close() {
        player.pause()
        player.replaceCurrentItem(with: nil)
        statusWatch = nil
        converter?.cancel()
        converter = nil
        movie = nil; subtitles = []; current = nil; seekTarget = nil
    }

    private func reset(message: String) {
        root.video.isHidden = true
        root.wakeControls()
        root.needsLayout = true
        seekBar.isEnabled = false; seekBar.doubleValue = 0
        clock.stringValue = "0:00 / 0:00"
        delay = 0; updateDelay(); fillMenus()
        say(message)
    }

    private func say(_ message: String) {
        shownKey = nil
        root.subtitle.content = .text(message)
    }

    // MARK: Tracks

    private func fillMenus() {
        subtitleMenu.removeAllItems(); audioMenu.removeAllItems()
        // Added as menu items because addItem(withTitle:) drops duplicates.
        for s in subtitles { subtitleMenu.menu!.addItem(withTitle: s.track.name, action: nil, keyEquivalent: "") }
        subtitleMenu.menu!.addItem(withTitle: "No subtitles", action: nil, keyEquivalent: "")
        for t in movie?.audio ?? [] { audioMenu.menu!.addItem(withTitle: t.name, action: nil, keyEquivalent: "") }
        audioMenu.isHidden = (movie?.audio.count ?? 0) < 2
    }

    @objc private func subtitlePicked() {
        let i = subtitleMenu.indexOfSelectedItem
        selectSubtitle(i < subtitles.count ? i : nil)
    }
    @objc private func audioPicked() { selectAudio(audioMenu.indexOfSelectedItem) }

    func selectSubtitle(_ index: Int?) {
        subtitleMenu.selectItem(at: index ?? subtitles.count)
        current = index.flatMap { subtitles[$0].source }
        shownKey = nil
        root.subtitle.content = nil
        if index != nil, current == nil { return say("Cannot show this kind of subtitles") }
        if index == nil, movie != nil, subtitles.isEmpty { return say("No subtitles. Drop an .srt here") }
        showSubtitle()
    }

    func selectAudio(_ index: Int) {
        audioMenu.selectItem(at: index)
        guard let item = player.currentItem else { return }
        Task { @MainActor in
            guard let group = try? await item.asset.loadMediaSelectionGroup(for: .audible),
                  index < group.options.count else { return }
            item.select(group.options[index], in: group)
        }
    }

    // MARK: Playback

    var time: Double { seekTarget ?? player.currentTime().seconds }

    private func tick() {
        guard movie != nil, seekBar.isEnabled else { return }
        if seekTarget == nil { seekBar.doubleValue = time }
        clock.stringValue = "\(Self.stamp(time)) / \(Self.stamp(seekBar.maxValue))"
        showSubtitle()
    }

    private func showSubtitle() {
        guard let current else { return }
        let t = time - delay, key = current.key(at: t)
        if key != shownKey || (key == nil && root.subtitle.content != nil) {
            shownKey = key
            root.subtitle.content = current.content(at: t)
        }
    }

    static func stamp(_ t: Double) -> String {
        let s = t.isFinite ? max(0, Int(t)) : 0
        return s >= 3600 ? String(format: "%d:%02d:%02d", s / 3600, s / 60 % 60, s % 60) : String(format: "%d:%02d", s / 60, s % 60)
    }

    @objc func togglePlay() {
        guard seekBar.isEnabled else { return }
        if player.timeControlStatus != .paused { player.pause(); return }
        if time >= seekBar.maxValue - 0.1 { seek(to: 0) }
        player.play()
    }

    func seek(to t: Double) {
        guard seekBar.isEnabled else { return }
        let target = min(max(0, t), seekBar.maxValue)
        seekTarget = target
        seekBar.doubleValue = target
        player.seek(to: CMTime(seconds: target, preferredTimescale: 600), toleranceBefore: .zero, toleranceAfter: .zero) { [weak self] done in
            DispatchQueue.main.async { if done { self?.seekTarget = nil; self?.tick() } }
        }
        tick()
    }

    @objc private func seekBarMoved() { seek(to: seekBar.doubleValue) }
    @objc private func volumeMoved() { player.volume = volume.floatValue }
    @objc func fullscreen() { window.toggleFullScreen(nil) }
    @objc func subtitlesEarlier() { delay -= 0.25; updateDelay() }
    @objc func subtitlesLater() { delay += 0.25; updateDelay() }

    private func updateDelay() {
        delayLabel.stringValue = String(format: "%+.2f s", delay)
        delayLabel.toolTip = "Subtitle delay"
        showSubtitle()
    }

    private func updatePlayButton() {
        let paused = player.timeControlStatus == .paused
        playButton.image = NSImage(systemSymbolName: paused ? "play.fill" : "pause.fill", accessibilityDescription: paused ? "Play" : "Pause")
    }

    private func handleKey(_ e: NSEvent) -> Bool {
        guard e.window === window, e.modifierFlags.isDisjoint(with: [.command, .option, .control]) else { return false }
        switch e.keyCode {
        case 49: if !e.isARepeat { togglePlay() }
        case 123: seek(to: time - 5)
        case 124: seek(to: time + 5)
        default: return false
        }
        return true
    }
}
