import AppKit
import CoreText

/// Sets text so that it fills a rectangle completely. Line breaks are chosen for the best fill, every line
/// spans the full width, and the lines together span the full height. The system font's width and weight
/// axes do the work; whatever they cannot reach is stretched. The result is outlines, so it is always sharp.
enum FillText {
    /// `t` runs from condensed and lighter (0) to expanded and black (1).
    private static func outline(_ s: String, _ t: CGFloat) -> CGPath {
        let axes: [Int: CGFloat] = [0x77647468: 30 + 120 * t, 0x77676874: 500 + 500 * t, 0x6F70737A: 96] // wdth, wght, opsz
        let font = CTFontCreateCopyWithAttributes(NSFont.systemFont(ofSize: 100, weight: .bold), 100, nil,
            CTFontDescriptorCreateWithAttributes([kCTFontVariationAttribute: axes] as CFDictionary))
        let line = CTLineCreateWithAttributedString(NSAttributedString(string: s, attributes: [.font: font]))
        let path = CGMutablePath()
        for run in CTLineGetGlyphRuns(line) as! [CTRun] {
            let count = CTRunGetGlyphCount(run), all = CFRange(location: 0, length: 0)
            var glyphs = [CGGlyph](repeating: 0, count: count), places = [CGPoint](repeating: .zero, count: count)
            CTRunGetGlyphs(run, all, &glyphs); CTRunGetPositions(run, all, &places)
            // Another font may stand in for a character the system font lacks.
            let used = (CTRunGetAttributes(run) as NSDictionary)[kCTFontAttributeName] as! CTFont
            for i in 0..<count {
                if let g = CTFontCreatePathForGlyph(used, glyphs[i], nil) {
                    path.addPath(g, transform: CGAffineTransform(translationX: places[i].x, y: places[i].y))
                }
            }
        }
        return path
    }

    static func path(_ text: String, in area: CGRect) -> CGPath? {
        // Words, with a speaker's dash glued to the word after it. A new speaker always starts a new line.
        var words: [String] = [], starts: Set<Int> = [0]
        for (n, line) in text.components(separatedBy: "\n").enumerated() {
            var dash = ""
            for (k, word) in line.split(whereSeparator: \.isWhitespace).map(String.init).enumerated() {
                if n > 0, k == 0, "-–—".contains(word.first!) { starts.insert(words.count) }
                if k == 0, ["-", "–", "—"].contains(word) { dash = word + " "; continue }
                words.append(dash + word); dash = ""
            }
        }
        guard !words.isEmpty, area.width > 10, area.height > 10 else { return nil }

        let normal: CGFloat = 0.58, space: CGFloat = 24
        let boxes = words.map { outline($0, normal).boundingBoxOfPath }
        guard boxes.contains(where: { !$0.isNull && $0.width > 0 }) else { return nil }
        func size(_ r: Range<Int>) -> CGSize {
            let used = boxes[r].filter { !$0.isNull }
            return CGSize(width: max(1, used.map(\.width).reduce(0, +) + space * CGFloat(r.count - 1)),
                          height: max(1, (used.map(\.maxY).max() ?? 1) - (used.map(\.minY).min() ?? 0)))
        }

        // For each number of lines, the evenest split; keep the count whose natural shape is closest to the area.
        var best: (score: CGFloat, lines: [Range<Int>], heights: [CGFloat])?
        let most = min(words.count, 14)
        var cost = [[CGFloat]](repeating: [CGFloat](repeating: .infinity, count: words.count + 1), count: most + 1)
        var from = [[Int]](repeating: [Int](repeating: 0, count: words.count + 1), count: most + 1)
        cost[0][0] = 0
        for n in 1...most {
            for end in n...words.count {
                for start in stride(from: end - 1, through: n - 1, by: -1) {
                    let c = cost[n - 1][start] + pow(size(start..<end).width, 2)
                    if c < cost[n][end] { cost[n][end] = c; from[n][end] = start }
                    if starts.contains(start) { break }
                }
            }
            guard cost[n][words.count].isFinite else { continue }
            var lines: [Range<Int>] = [], end = words.count
            for k in stride(from: n, to: 0, by: -1) { lines.insert(from[k][end]..<end, at: 0); end = from[k][end] }
            let heights = lines.map { size($0).height / size($0).width * area.width }
            let score = abs(log(area.height / heights.reduce(0, +)))
            if best == nil || score < best!.score { best = (score, lines, heights) }
        }
        guard let best else { return nil }

        let gap = best.lines.count > 1 ? area.height * 0.02 : 0
        let shares = best.heights.map { pow($0, 0.75) }, room = area.height - gap * CGFloat(best.lines.count - 1)
        let result = CGMutablePath()
        var top = area.maxY
        for (range, share) in zip(best.lines, shares) {
            let string = words[range].joined(separator: " "), height = room * share / shares.reduce(0, +)
            var low: CGFloat = 0, high: CGFloat = 1
            for _ in 0..<7 {
                let mid = (low + high) / 2, box = outline(string, mid).boundingBoxOfPath
                if box.width / box.height < area.width / height { low = mid } else { high = mid }
            }
            let line = outline(string, (low + high) / 2), box = line.boundingBoxOfPath
            if !box.isNull, box.width > 0, box.height > 0 {
                result.addPath(line, transform: CGAffineTransform(translationX: area.minX, y: top - height)
                    .scaledBy(x: area.width / box.width, y: height / box.height).translatedBy(x: -box.minX, y: -box.minY))
            }
            top -= height + gap
        }
        return result
    }
}
