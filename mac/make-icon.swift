// Renders ../icon/icon.svg into App/AppIcon.icns and ../icon/icon-1024.png.
// Only needed after changing the picture: swift make-icon.swift
import AppKit
let art = NSImage(contentsOfFile: "../icon/icon.svg")!
let set = FileManager.default.temporaryDirectory.appendingPathComponent("AppIcon-\(getpid()).iconset")
try! FileManager.default.createDirectory(at: set, withIntermediateDirectories: true)
for points in [32, 128, 256, 512] {
    for scale in [1, 2] {
        let px = points * scale
        if px < 64 { continue } // macOS puts a grey plate behind these; without them it shrinks the bigger ones
        let bitmap = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: px, pixelsHigh: px, bitsPerSample: 8, samplesPerPixel: 4,
                                      hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
        NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: bitmap)
        NSGraphicsContext.current!.imageInterpolation = .high
        art.draw(in: NSRect(x: 0, y: 0, width: px, height: px))
        NSGraphicsContext.current!.flushGraphics()
        let png = bitmap.representation(using: .png, properties: [:])!
        if px == 1024 { try! png.write(to: URL(fileURLWithPath: "../icon/icon-1024.png")) }
        try! png.write(to: set.appendingPathComponent("icon_\(points)x\(points)\(scale == 2 ? "@2x" : "").png"))
    }
}
let tool = Process()
tool.executableURL = URL(fileURLWithPath: "/usr/bin/iconutil")
tool.arguments = ["-c", "icns", set.path, "-o", "App/AppIcon.icns"]
try! tool.run(); tool.waitUntilExit()
try? FileManager.default.removeItem(at: set)
exit(tool.terminationStatus)
