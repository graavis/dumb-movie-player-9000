import AppKit

enum SubtitleContent {
    case text(String)
    case image(CGImage)
}

/// One subtitle track, however it was stored.
protocol SubtitleSource {
    /// Identifies what is on screen at `time`; nil when nothing is.
    func key(at time: Double) -> String?
    func content(at time: Double) -> SubtitleContent?
}

// MARK: - Text

struct TextSubtitles: SubtitleSource {
    struct Cue { let start, end: Double; let text: String }
    let cues: [Cue]

    init(data: Data) { cues = Self.parse(Self.decode(data)) }

    func key(at time: Double) -> String? {
        let lines = cues.filter { $0.start <= time && time < $0.end }.map(\.text)
        return lines.isEmpty ? nil : lines.joined(separator: "\n")
    }
    func content(at time: Double) -> SubtitleContent? { key(at: time).map(SubtitleContent.text) }

    /// UTF-8 or UTF-16 when it is valid, otherwise the old Windows Baltic encoding.
    static func decode(_ data: Data) -> String {
        if data.starts(with: [0xFF, 0xFE]) || data.starts(with: [0xFE, 0xFF]),
           let s = String(data: data, encoding: .utf16) { return s }
        if let s = String(data: data, encoding: .utf8) { return s.replacingOccurrences(of: "\u{FEFF}", with: "") }
        let baltic = CFStringConvertWindowsCodepageToEncoding(1257)
        let encoding = String.Encoding(rawValue: CFStringConvertEncodingToNSStringEncoding(baltic))
        return String(data: data, encoding: encoding) ?? String(decoding: data, as: UTF8.self)
    }

    static func parse(_ raw: String) -> [Cue] {
        let lines = raw.replacingOccurrences(of: "\r\n", with: "\n")
            .replacingOccurrences(of: "\r", with: "\n").components(separatedBy: "\n")
        var cues: [Cue] = []
        var i = 0
        while i < lines.count {
            let times = lines[i].components(separatedBy: "-->")
            i += 1
            guard times.count == 2, let start = seconds(times[0]), let end = seconds(times[1]) else { continue }
            var body: [String] = []
            while i < lines.count, !lines[i].trimmingCharacters(in: .whitespaces).isEmpty, !lines[i].contains("-->") {
                body.append(lines[i]); i += 1
            }
            let text = clean(body.joined(separator: "\n"))
            if !text.isEmpty { cues.append(Cue(start: start, end: end, text: text)) }
        }
        return cues.sorted { $0.start < $1.start }
    }

    static func seconds(_ s: String) -> Double? {
        guard let stamp = s.split(whereSeparator: \.isWhitespace).first else { return nil }
        let parts = stamp.replacingOccurrences(of: ",", with: ".").split(separator: ":").map { Double($0) }
        guard (2...3).contains(parts.count), !parts.contains(nil) else { return nil }
        return parts.reduce(0) { $0 * 60 + $1! }
    }

    /// Removes <i>, <font …>, {\an8} and friends.
    static func clean(_ s: String) -> String {
        s.replacingOccurrences(of: #"</?[A-Za-z][^>]*>|\{[\\][^}]*\}"#, with: "", options: .regularExpression)
            .replacingOccurrences(of: "\\N", with: "\n").replacingOccurrences(of: "\\h", with: " ")
            .replacingOccurrences(of: "&amp;", with: "&").replacingOccurrences(of: "&lt;", with: "<")
            .replacingOccurrences(of: "&gt;", with: ">").replacingOccurrences(of: "&nbsp;", with: " ")
            .components(separatedBy: "\n").map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }.joined(separator: "\n")
    }
}

// MARK: - Images (Blu-ray PGS, as a raw .sup file)

final class ImageSubtitles: SubtitleSource {
    private struct Bitmap { let width, height: Int; var rle: [UInt8] }
    private struct Placement { let object, x, y: Int; let crop: (x: Int, y: Int, w: Int, h: Int)? }
    private struct Event {
        let start: Double, width: Int, height: Int
        let placements: [Placement], objects: [Int: Bitmap], palette: [Int: (UInt8, UInt8, UInt8, UInt8)]
    }
    private var events: [Event] = []
    private var cached: (index: Int, image: CGImage?)?

    init(data: Data) { parse([UInt8](data)); _ = spans }

    /// Everything that shows a picture.
    private(set) lazy var spans: [(index: Int, start: Double, end: Double)] =
        events.indices.filter { !events[$0].placements.isEmpty }.map { ($0, events[$0].start, end(of: $0)) }

    func image(_ index: Int) -> CGImage? { render(events[index]) }

    private func end(of i: Int) -> Double { i + 1 < events.count ? events[i + 1].start : events[i].start + 10 }

    func index(at time: Double) -> Int? {
        guard let i = events.lastIndex(where: { $0.start <= time }),
              !events[i].placements.isEmpty, time < end(of: i) else { return nil }
        return i
    }
    func key(at time: Double) -> String? { index(at: time).map { "image \($0)" } }
    func content(at time: Double) -> SubtitleContent? {
        guard let i = index(at: time) else { return nil }
        if cached?.index != i { cached = (i, render(events[i])) }
        return cached?.image.map(SubtitleContent.image)
    }

    private func parse(_ d: [UInt8]) {
        func u16(_ i: Int) -> Int { Int(d[i]) << 8 | Int(d[i + 1]) }
        var objects: [Int: Bitmap] = [:]
        var palettes: [Int: [Int: (UInt8, UInt8, UInt8, UInt8)]] = [:]
        var header: (start: Double, w: Int, h: Int, palette: Int, placements: [Placement])?
        var p = 0
        while p + 13 <= d.count, d[p] == 0x50, d[p + 1] == 0x47 {
            let time = Double(u16(p + 2) << 16 | u16(p + 4)) / 90000
            let type = d[p + 10], s = p + 13, e = s + u16(p + 11)
            guard e <= d.count else { break }
            p = e
            switch type {
            case 0x16 where e - s >= 11: // what to show, and where
                if d[s + 7] == 0x80 { objects = [:]; palettes = [:] }
                var list: [Placement] = [], q = s + 11
                for _ in 0..<Int(d[s + 10]) where q + 8 <= e {
                    let cropped = d[q + 3] & 0x80 != 0 && q + 16 <= e
                    list.append(Placement(object: u16(q), x: u16(q + 4), y: u16(q + 6),
                        crop: cropped ? (u16(q + 8), u16(q + 10), u16(q + 12), u16(q + 14)) : nil))
                    q += cropped ? 16 : 8
                }
                header = (time, u16(s), u16(s + 2), Int(d[s + 9]), list)
            case 0x14 where e - s >= 2: // colours
                var palette = palettes[Int(d[s])] ?? [:]
                for q in stride(from: s + 2, to: e - 4, by: 5) {
                    let y = 1.164 * (Double(d[q + 1]) - 16), cr = Double(d[q + 2]) - 128, cb = Double(d[q + 3]) - 128
                    func byte(_ v: Double) -> UInt8 { UInt8(max(0, min(255, v))) }
                    palette[Int(d[q])] = (byte(y + 1.793 * cr), byte(y - 0.213 * cb - 0.533 * cr), byte(y + 2.112 * cb), d[q + 4])
                }
                palettes[Int(d[s])] = palette
            case 0x15 where e - s >= 4: // a bitmap, possibly in several pieces
                if d[s + 3] & 0x80 != 0, e - s >= 11 {
                    objects[u16(s)] = Bitmap(width: u16(s + 7), height: u16(s + 9), rle: Array(d[(s + 11)..<e]))
                } else {
                    objects[u16(s)]?.rle += d[(s + 4)..<e]
                }
            case 0x80: // end of this set
                if let h = header {
                    events.append(Event(start: h.start, width: h.w, height: h.h, placements: h.placements,
                                        objects: objects, palette: palettes[h.palette] ?? [:]))
                }
                header = nil
            default: break
            }
        }
    }

    private func pixels(of b: Bitmap) -> [UInt8] {
        var out: [UInt8] = []
        out.reserveCapacity(b.width * b.height)
        var i = 0, row = 0
        func next() -> Int { defer { i += 1 }; return i < b.rle.count ? Int(b.rle[i]) : 0 }
        while i < b.rle.count, row < b.height {
            let c = next()
            if c != 0 { out.append(UInt8(c)); continue }
            let flags = next()
            if flags == 0 { // end of line
                row += 1
                let want = row * b.width
                if out.count < want { out += [UInt8](repeating: 0xFF, count: want - out.count) } else { out.removeLast(out.count - want) }
                continue
            }
            let count = flags & 0x40 != 0 ? (flags & 0x3F) << 8 | next() : flags & 0x3F
            out += [UInt8](repeating: flags & 0x80 != 0 ? UInt8(next()) : 0, count: count)
        }
        if out.count < b.width * b.height { out += [UInt8](repeating: 0xFF, count: b.width * b.height - out.count) }
        return out
    }

    /// Paints the event on a video-sized canvas, then cuts away the empty space around it.
    private func render(_ event: Event) -> CGImage? {
        let w = event.width, h = event.height
        guard w > 0, h > 0 else { return nil }
        var canvas = [UInt8](repeating: 0, count: w * h * 4)
        for place in event.placements {
            guard let bitmap = event.objects[place.object] else { continue }
            let source = pixels(of: bitmap)
            let crop = place.crop ?? (0, 0, bitmap.width, bitmap.height)
            for y in 0..<crop.h where y + crop.y < bitmap.height && y + place.y < h {
                for x in 0..<crop.w where x + crop.x < bitmap.width && x + place.x < w {
                    guard let c = event.palette[Int(source[(y + crop.y) * bitmap.width + x + crop.x])], c.3 > 0 else { continue }
                    let o = ((y + place.y) * w + x + place.x) * 4, a = Int(c.3)
                    canvas[o] = UInt8(Int(c.0) * a / 255); canvas[o + 1] = UInt8(Int(c.1) * a / 255)
                    canvas[o + 2] = UInt8(Int(c.2) * a / 255); canvas[o + 3] = c.3
                }
            }
        }
        return Self.trimmed(canvas, width: w, height: h)
    }

    private static func trimmed(_ px: [UInt8], width w: Int, height h: Int) -> CGImage? {
        var x0 = w, x1 = -1, y0 = h, y1 = -1
        for y in 0..<h { for x in 0..<w where px[(y * w + x) * 4 + 3] > 0 {
            x0 = min(x0, x); x1 = max(x1, x); y0 = min(y0, y); y1 = max(y1, y)
        } }
        guard x1 >= x0, let provider = CGDataProvider(data: Data(px) as CFData) else { return nil }
        return CGImage(width: w, height: h, bitsPerComponent: 8, bitsPerPixel: 32, bytesPerRow: w * 4,
                       space: CGColorSpace(name: CGColorSpace.sRGB)!,
                       bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.premultipliedLast.rawValue),
                       provider: provider, decode: nil, shouldInterpolate: true, intent: .defaultIntent)?
            .cropping(to: CGRect(x: x0, y: y0, width: x1 - x0 + 1, height: y1 - y0 + 1))
    }
}
