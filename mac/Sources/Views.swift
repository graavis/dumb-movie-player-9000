import AppKit
import AVFoundation

/// The star of the show: one subtitle, as large as fits.
final class SubtitleView: NSView {
    var content: SubtitleContent? { didSet { needsDisplay = true } }
    /// Where the subtitle was last drawn, in this view's coordinates.
    private(set) var drawnRect = NSRect.zero

    /// Fill every bit of the view instead of keeping the natural shape.
    var fills = false { didSet { needsDisplay = true } }
    private var filled: (text: String, area: NSRect, path: CGPath?)?

    override func setFrameSize(_ s: NSSize) { super.setFrameSize(s); needsDisplay = true }

    override func draw(_ dirty: NSRect) {
        let area = fills ? bounds.insetBy(dx: 5, dy: 5) : bounds.insetBy(dx: bounds.width * 0.02, dy: bounds.height * 0.03)
        drawnRect = .zero
        guard area.width > 10, area.height > 10 else { return }
        let context = NSGraphicsContext.current!.cgContext
        switch content {
        case .text(let s) where fills && fillPath(s, area) != nil:
            let path = fillPath(s, area)!
            drawnRect = path.boundingBoxOfPath
            context.setFillColor(.white)
            context.addPath(path); context.fillPath()
        case .image(let image) where fills:
            drawnRect = area
            context.interpolationQuality = .high
            context.draw(image, in: area)
        case .text(let s):
            let (string, size) = Self.fit(s, in: area.size)
            drawnRect = NSRect(x: area.minX, y: area.midY - size.height / 2, width: area.width, height: size.height)
            string.draw(with: drawnRect, options: [.usesLineFragmentOrigin, .usesFontLeading])
        case .image(let image):
            let w = CGFloat(image.width), h = CGFloat(image.height), scale = min(area.width / w, area.height / h)
            drawnRect = NSRect(x: area.midX - w * scale / 2, y: area.midY - h * scale / 2, width: w * scale, height: h * scale)
            context.interpolationQuality = .high
            context.draw(image, in: drawnRect)
        case nil: break
        }
    }

    private func fillPath(_ text: String, _ area: NSRect) -> CGPath? {
        if filled?.text != text || filled?.area != area { filled = (text, area, FillText.path(text, in: area)) }
        return filled!.path
    }

    /// The biggest font at which `text` fits `area` without splitting a word.
    static func fit(_ text: String, in area: NSSize) -> (NSAttributedString, NSSize) {
        // Line breaks in the file suit small subtitles. Keep only the ones that start a new speaker.
        let text = text.replacingOccurrences(of: #"\n(?!\s*[-–—])"#, with: " ", options: .regularExpression)
        let style = NSMutableParagraphStyle()
        style.alignment = .center
        func make(_ s: String, _ size: CGFloat) -> NSAttributedString {
            NSAttributedString(string: s, attributes: [.font: NSFont.systemFont(ofSize: size, weight: .heavy),
                                                       .foregroundColor: NSColor.white, .paragraphStyle: style])
        }
        func measure(_ s: NSAttributedString, _ width: CGFloat) -> NSSize {
            s.boundingRect(with: NSSize(width: width, height: .greatestFiniteMagnitude),
                           options: [.usesLineFragmentOrigin, .usesFontLeading]).size
        }
        let words = text.split(whereSeparator: \.isWhitespace).map(String.init)
        var low: CGFloat = 4, high = max(5, area.height)
        while high - low > 0.5 {
            let mid = (low + high) / 2
            let widest = words.map { measure(make($0, mid), .greatestFiniteMagnitude).width }.max() ?? 0
            if widest <= area.width - 2, measure(make(text, mid), area.width).height <= area.height { low = mid } else { high = mid }
        }
        let result = make(text, low)
        return (result, measure(result, area.width))
    }
}

final class VideoView: NSView {
    let playerLayer = AVPlayerLayer()
    override init(frame: NSRect) {
        super.init(frame: frame)
        wantsLayer = true
        playerLayer.videoGravity = .resizeAspect
        layer!.addSublayer(playerLayer)
    }
    required init?(coder: NSCoder) { fatalError() }
    override func layout() {
        super.layout()
        CATransaction.begin(); CATransaction.setDisableActions(true)
        playerLayer.frame = bounds
        CATransaction.commit()
    }
}

/// Lays out subtitle, tiny movie and controls, and accepts dropped files.
final class RootView: NSView {
    let subtitle = SubtitleView(), video = VideoView(), controls: NSView
    var videoAspect: CGFloat = 16 / 9 { didSet { needsLayout = true } }
    var onDrop: ((URL) -> Void)?

    init(controls: NSView) {
        self.controls = controls
        super.init(frame: .zero)
        wantsLayer = true
        layer!.backgroundColor = NSColor.black.cgColor
        controls.wantsLayer = true
        [subtitle, video, controls].forEach(addSubview)
        registerForDraggedTypes([.fileURL])
    }
    required init?(coder: NSCoder) { fatalError() }

    /// Giant text: the text takes everything and the movie is squashed into one subtitle line.
    var giant = false {
        didSet {
            subtitle.fills = giant
            video.playerLayer.videoGravity = giant ? .resize : .resizeAspect
            controls.layer?.backgroundColor = NSColor.black.withAlphaComponent(giant ? 0.85 : 0).cgColor
            needsLayout = true
            wakeControls()
        }
    }
    private var idle: Timer?

    override func layout() {
        super.layout()
        let bar: CGFloat = 34, gap: CGFloat = 6
        controls.frame = NSRect(x: 12, y: 0, width: bounds.width - 24, height: bar)
        if giant {
            video.frame = NSRect(x: bounds.width * 0.2, y: gap, width: bounds.width * 0.6, height: max(30, bounds.height * 0.07)).integral
        } else {
            var height = max(50, bounds.height * 0.15), width = height * videoAspect
            if width > bounds.width * 0.4 { width = bounds.width * 0.4; height = width / videoAspect }
            video.frame = NSRect(x: (bounds.width - width) / 2, y: bar + gap, width: width, height: height)
        }
        let bottom = video.isHidden ? bar : video.frame.maxY + (giant ? 0 : gap)
        subtitle.frame = NSRect(x: 0, y: bottom, width: bounds.width, height: bounds.height - bottom)
    }

    /// Shows the controls. In giant mode they lie over the movie, so they leave again when the mouse rests.
    func wakeControls() {
        controls.isHidden = false
        idle?.invalidate()
        guard giant, !video.isHidden else { return }
        idle = Timer.scheduledTimer(withTimeInterval: 2, repeats: false) { [weak self] _ in
            // Not in the middle of dragging a slider.
            if NSEvent.pressedMouseButtons != 0 { self?.wakeControls() } else { self?.controls.isHidden = true }
        }
    }
    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        trackingAreas.forEach(removeTrackingArea)
        addTrackingArea(NSTrackingArea(rect: .zero, options: [.mouseMoved, .activeInActiveApp, .inVisibleRect], owner: self))
    }
    override func mouseMoved(with event: NSEvent) { wakeControls() }

    private func file(_ info: NSDraggingInfo) -> URL? {
        info.draggingPasteboard.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true])?.first as? URL
    }
    override func draggingEntered(_ sender: NSDraggingInfo) -> NSDragOperation { file(sender) == nil ? [] : .copy }
    override func performDragOperation(_ sender: NSDraggingInfo) -> Bool {
        guard let url = file(sender) else { return false }
        onDrop?(url)
        return true
    }
}
