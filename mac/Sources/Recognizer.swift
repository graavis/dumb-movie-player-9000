import AppKit
import Vision

/// Picture subtitles read into real text on this Mac, nearest the playhead first.
/// A cue that has not been read yet, or cannot be, still shows its picture.
final class RecognizedSubtitles: SubtitleSource {
    let pictures: ImageSubtitles
    var onChange: (() -> Void)?
    private let language: String
    private let lock = NSLock()
    private var texts: [Int: String] = [:] // "" when reading failed
    private var playhead = 0.0

    /// nil when Vision cannot read the language; guessing would lose its letters (Latvian, for one).
    init?(pictures: ImageSubtitles, language code: String) {
        let known = (try? VNRecognizeTextRequest().supportedRecognitionLanguages()) ?? []
        let short = Locale.Language(identifier: code).languageCode?.identifier(.alpha2) ?? code
        guard let match = known.first(where: { $0 == short || $0.hasPrefix(short + "-") }) else { return nil }
        self.pictures = pictures
        language = match
    }

    /// The first reading ever makes macOS prepare its model, which can take half a minute. Get that over with early.
    static func warmUp() {
        DispatchQueue.global(qos: .utility).async {
            let size = NSSize(width: 400, height: 100)
            let sample = NSImage(size: size, flipped: false) { all in
                NSColor.black.setFill(); all.fill()
                NSAttributedString(string: "Hello there", attributes: [.font: NSFont.systemFont(ofSize: 48), .foregroundColor: NSColor.white])
                    .draw(at: NSPoint(x: 20, y: 20))
                return true
            }
            guard let image = sample.cgImage(forProposedRect: nil, context: nil, hints: nil) else { return }
            let request = VNRecognizeTextRequest()
            request.recognitionLanguages = ["en-US"]
            try? VNImageRequestHandler(cgImage: image).perform([request])
        }
    }

    func start() {
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            while let self, let i = self.next() {
                let text = autoreleasepool { self.pictures.image(i).map(self.read) ?? "" }
                self.lock.lock(); self.texts[i] = text; self.lock.unlock()
                DispatchQueue.main.async { [weak self] in self?.onChange?() }
            }
        }
    }

    /// The unread cue on screen or coming up soonest, then the ones already passed.
    private func next() -> Int? {
        lock.lock(); defer { lock.unlock() }
        let open = pictures.spans.filter { texts[$0.index] == nil }
        return (open.first { $0.end > playhead } ?? open.last)?.index
    }

    func text(_ i: Int) -> String? { lock.lock(); defer { lock.unlock() }; return texts[i] }

    func key(at time: Double) -> String? {
        lock.lock(); playhead = time; lock.unlock()
        guard let i = pictures.index(at: time) else { return nil }
        return (text(i) ?? "").isEmpty ? "picture \(i)" : "text \(i)"
    }
    func content(at time: Double) -> SubtitleContent? {
        guard let i = pictures.index(at: time) else { return nil }
        if let t = text(i), !t.isEmpty { return .text(t) }
        return pictures.content(at: time)
    }

    private func read(_ image: CGImage) -> String {
        var best = "", worst = Int.max
        for scale in [1, 0.7, 2] { // another size usually cures a misread
            let text = tidy(read(image, scale: scale)), odd = Self.oddities(text)
            if !text.isEmpty, odd < worst { best = text; worst = odd }
            if worst == 0 { break }
        }
        return best
    }

    private func read(_ image: CGImage, scale: Double) -> String {
        let pad = 40, w = Int(Double(image.width) * scale), h = Int(Double(image.height) * scale)
        guard let c = CGContext(data: nil, width: w + 2 * pad, height: h + 2 * pad, bitsPerComponent: 8, bytesPerRow: 0,
                                space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { return "" }
        c.setFillColor(.black); c.fill(CGRect(x: 0, y: 0, width: w + 2 * pad, height: h + 2 * pad))
        c.interpolationQuality = .high
        c.draw(image, in: CGRect(x: pad, y: pad, width: w, height: h))
        let request = VNRecognizeTextRequest()
        request.recognitionLevel = .accurate
        request.recognitionLanguages = [language]
        request.usesLanguageCorrection = true
        guard let picture = c.makeImage(), (try? VNImageRequestHandler(cgImage: picture).perform([request])) != nil else { return "" }
        // Pieces on the same height belong to one line.
        var lines: [[VNRecognizedTextObservation]] = []
        for piece in (request.results ?? []).sorted(by: { $0.boundingBox.midY > $1.boundingBox.midY }) {
            if let last = lines.last?.first?.boundingBox, abs(last.midY - piece.boundingBox.midY) < last.height / 2 {
                lines[lines.count - 1].append(piece)
            } else { lines.append([piece]) }
        }
        return lines.map { $0.sorted { $0.boundingBox.minX < $1.boundingBox.minX }
            .compactMap { $0.topCandidates(1).first?.string }.joined(separator: " ") }.joined(separator: "\n")
    }

    private func tidy(_ s: String) -> String {
        var s = s
        var rules = [(#"(?m)^\s*[•·_~]\s*(?=\S)"#, "- "), (#"(?m)^([-–—])(?=[^\s\-–—])"#, "$1 ")]
        if language.hasPrefix("en") {
            rules += [(#"(?<=[A-Za-z])['’](?:II|Il|lI|l|1l|l1|11|\|\|)\b"#, "'ll"), (#"(?<![\w'’])[l|](?=['’ ])"#, "I")]
        }
        for (pattern, to) in rules { s = s.replacingOccurrences(of: pattern, with: to, options: .regularExpression) }
        return s
    }

    /// How many characters do not belong in a subtitle, or lack their other bracket.
    private static func oddities(_ s: String) -> Int {
        let unmatched = abs(s.filter { "[(".contains($0) }.count - s.filter { "])".contains($0) }.count)
        return unmatched + s.unicodeScalars.filter { c in
            !(c.value < 0x180 || (0x370..<0x600).contains(c.value) || (0x2010...0x2044).contains(c.value) || (0x2669...0x266F).contains(c.value)
              || c.value == 0x20AC || c.value == 0x2122 || c.value >= 0x900 && !(0x1E00..<0x1F00).contains(c.value) && c.value > 0x3000) || c == "|" || c == "•"
        }.count
    }
}
