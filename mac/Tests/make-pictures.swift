// Writes a small PGS (.sup) track with picture subtitles, because ffmpeg cannot make one.
// Usage: swift make-pictures.swift <output.sup>
import AppKit

let cues: [(Double, Double, String)] = [
    (1, 3, "No!"), (4, 7, "This movie is much too large."), (8, 11, "- Who shrank the film?\n- You did."),
    (12, 15, "I'll sell it for $9,000."), (16, 19, "Nobody came to the cinema\nto look at the pictures, did they?")]
let screen = (w: 1920, h: 1080)
var file = Data()

func be(_ v: Int, _ bytes: Int) -> [UInt8] { (0..<bytes).reversed().map { UInt8(v >> ($0 * 8) & 0xFF) } }
func segment(_ time: Double, _ type: UInt8, _ body: [UInt8]) {
    file += [0x50, 0x47] + be(Int(time * 90000), 4) + be(0, 4) + [type] + be(body.count, 2) + body
}
func composition(_ time: Double, _ number: Int, _ objects: [UInt8]) {
    segment(time, 0x16, be(screen.w, 2) + be(screen.h, 2) + [0x10] + be(number, 2) + [objects.isEmpty ? 0 : 0x80, 0, 0, objects.isEmpty ? 0 : 1] + objects)
}

for (n, cue) in cues.enumerated() {
    let style = NSMutableParagraphStyle(); style.alignment = .center
    let text = NSAttributedString(string: cue.2, attributes: [.font: NSFont(name: "Arial", size: 54)!, .foregroundColor: NSColor.white, .paragraphStyle: style])
    let size = text.size(), w = Int(size.width) + 8, h = Int(size.height) + 8
    let bitmap = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: w, pixelsHigh: h, bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true,
                                  isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: bitmap)
    text.draw(in: NSRect(x: 4, y: 4, width: size.width + 1, height: size.height))
    NSGraphicsContext.current!.flushGraphics()

    // Colour number = opacity; run-length coded, one line at a time.
    var rle: [UInt8] = []
    for y in 0..<h {
        let row = (0..<w).map { UInt8(bitmap.colorAt(x: $0, y: y)!.alphaComponent * 15) }
        var x = 0
        while x < w {
            var end = x; while end < w, row[end] == row[x], end - x < 16383 { end += 1 }
            let run = end - x, c = row[x]
            if c != 0, run < 3 { rle += [UInt8](repeating: c, count: run) }
            else if run < 64 { rle += [0, UInt8(run) | (c == 0 ? 0 : 0x80)] + (c == 0 ? [] : [c]) }
            else { rle += [0, UInt8(run >> 8) | (c == 0 ? 0x40 : 0xC0), UInt8(run & 0xFF)] + (c == 0 ? [] : [c]) }
            x = end
        }
        rle += [0, 0]
    }
    let left = (screen.w - w) / 2, top = screen.h - h - 60
    composition(cue.0, n * 2, be(0, 2) + [0, 0] + be(left, 2) + be(top, 2))
    segment(cue.0, 0x17, [1, 0] + be(left, 2) + be(top, 2) + be(w, 2) + be(h, 2))
    segment(cue.0, 0x14, [0, 0] + (0...15).flatMap { [UInt8($0), 235, 128, 128, UInt8($0 * 17)] })
    // A segment holds at most 65535 bytes, so a picture may need several.
    let parts = stride(from: 0, to: rle.count, by: 60000).map { Array(rle[$0..<min($0 + 60000, rle.count)]) }
    for (i, part) in parts.enumerated() {
        let flags: UInt8 = (i == 0 ? 0x80 : 0) | (i == parts.count - 1 ? 0x40 : 0)
        segment(cue.0, 0x15, be(0, 2) + [0, flags] + (i == 0 ? be(rle.count + 4, 3) + be(w, 2) + be(h, 2) : []) + part)
    }
    segment(cue.0, 0x80, [])
    composition(cue.1, n * 2 + 1, [])
    segment(cue.1, 0x17, [1, 0] + be(left, 2) + be(top, 2) + be(w, 2) + be(h, 2))
    segment(cue.1, 0x80, [])
}
try! file.write(to: URL(fileURLWithPath: CommandLine.arguments[1]))
