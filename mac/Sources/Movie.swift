import Foundation

struct MovieError: LocalizedError {
    let errorDescription: String?
    init(_ s: String) { errorDescription = s }
}

/// A movie turned into an .mp4 that AVFoundation can play, plus its subtitle tracks.
struct Movie {
    struct Track { let name: String; let isLatvian, isDefault: Bool }
    struct Subtitle { let track: Track; let source: SubtitleSource? } // nil: a kind we cannot show
    let file: URL
    let audio: [Track]
    let subtitles: [Subtitle]
    let videoWasCopied: Bool
}

/// Runs the bundled ffmpeg to read any movie file. The original is only ever read.
final class Converter {
    static var cache = FileManager.default.urls(for: .cachesDirectory, in: .userDomainMask)[0]
        .appendingPathComponent("DumbMoviePlayer9000")

    private struct Probe: Decodable {
        struct Stream: Decodable {
            let index: Int
            let codec_name, codec_type, pix_fmt: String?
            let tags: [String: String]?
            let disposition: [String: Int]?
        }
        struct Format: Decodable { let duration: String? }
        let streams: [Stream]
        let format: Format
    }

    let folder = Converter.cache.appendingPathComponent(UUID().uuidString)
    private let lock = NSLock()
    private var process: Process?
    private var cancelled = false

    func cancel() {
        lock.lock(); cancelled = true; let running = process; lock.unlock()
        if let running, running.isRunning { running.terminate(); running.waitUntilExit() }
        try? FileManager.default.removeItem(at: folder)
    }

    /// Blocks; call it off the main thread.
    func convert(_ input: URL, transcode: Bool, progress: @escaping (Double) -> Void) throws -> Movie {
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let json = try run("ffprobe", ["-v", "error", "-show_streams", "-show_format", "-of", "json", input.path]) { _ in }
        let probe = try JSONDecoder().decode(Probe.self, from: json)
        guard let video = probe.streams.first(where: { $0.codec_type == "video" && $0.disposition?["attached_pic"] != 1 })
        else { throw MovieError("There is no movie in this movie") }
        let audio = probe.streams.filter { $0.codec_type == "audio" }
        let subs = probe.streams.filter { $0.codec_type == "subtitle" }

        let output = folder.appendingPathComponent("movie.mp4")
        var args = ["-nostdin", "-v", "error", "-y", "-progress", "pipe:1", "-i", input.path,
                    "-map", "0:\(video.index)", "-map_chapters", "-1"]
        let pixels = video.pix_fmt ?? "", copy: Bool
        switch video.codec_name {
        case "h264": copy = !transcode && ["yuv420p", "yuvj420p"].contains(pixels)
        case "hevc": copy = !transcode && ["yuv420p", "yuvj420p", "yuv420p10le"].contains(pixels)
        default: copy = false
        }
        if copy {
            args += ["-c:v", "copy"] + (video.codec_name == "hevc" ? ["-tag:v", "hvc1"] : [])
        } else {
            args += ["-c:v", "h264_videotoolbox", "-allow_sw", "1", "-b:v", "8M", "-pix_fmt", "yuv420p"]
        }
        for (i, a) in audio.enumerated() {
            let playable = ["aac", "ac3", "eac3", "alac"].contains(a.codec_name)
            args += ["-map", "0:\(a.index)", "-c:a:\(i)", playable ? "copy" : "aac"]
            if !playable { args += ["-b:a:\(i)", "192k"] }
        }
        args.append(output.path)
        var files: [Int: URL] = [:]
        for s in subs {
            switch s.codec_name {
            case "subrip", "ass", "ssa", "mov_text", "webvtt", "text":
                files[s.index] = folder.appendingPathComponent("\(s.index).srt")
                args += ["-map", "0:\(s.index)", "-c:s", "srt", files[s.index]!.path]
            case "hdmv_pgs_subtitle":
                files[s.index] = folder.appendingPathComponent("\(s.index).sup")
                args += ["-map", "0:\(s.index)", "-c:s", "copy", files[s.index]!.path]
            default: break
            }
        }

        let duration = Double(probe.format.duration ?? "") ?? 0
        _ = try run("ffmpeg", args) { line in
            if duration > 0, line.hasPrefix("out_time_us="), let us = Double(line.dropFirst(12)) {
                progress(min(1, max(0, us / 1_000_000 / duration)))
            }
        }

        func track(_ s: Probe.Stream, _ number: Int) -> Movie.Track {
            let code = s.tags?["language"] ?? "", title = s.tags?["title"] ?? ""
            let language = code.isEmpty || code == "und" ? "" : Locale(identifier: "en").localizedString(forLanguageCode: code) ?? code
            let name = [language, title].filter { !$0.isEmpty }.joined(separator: " – ")
            return Movie.Track(name: "\(number). " + (name.isEmpty ? "Unknown" : name),
                               isLatvian: ["lav", "lv"].contains(code.lowercased()) || title.lowercased().contains("latv"),
                               isDefault: s.disposition?["default"] == 1)
        }
        var subtitles: [Movie.Subtitle] = []
        for (i, s) in subs.enumerated() {
            let info = track(s, i + 1), data = files[s.index].flatMap { try? Data(contentsOf: $0) }
            guard let data, s.codec_name == "hdmv_pgs_subtitle" else {
                subtitles.append(Movie.Subtitle(track: info, source: data.map { TextSubtitles(data: $0) }))
                continue
            }
            let pictures = ImageSubtitles(data: data)
            if let text = RecognizedSubtitles(pictures: pictures, language: s.tags?["language"] ?? "") {
                subtitles.append(Movie.Subtitle(track: info, source: text))
                let original = Movie.Track(name: info.name + " (pictures)", isLatvian: false, isDefault: false)
                subtitles.append(Movie.Subtitle(track: original, source: pictures))
            } else {
                subtitles.append(Movie.Subtitle(track: info, source: pictures))
            }
        }
        return Movie(file: output, audio: audio.enumerated().map { track($1, $0 + 1) }, subtitles: subtitles, videoWasCopied: copy)
    }

    /// Runs a bundled tool, handing over its output line by line, and returns all of it.
    private func run(_ tool: String, _ args: [String], line: (String) -> Void) throws -> Data {
        let p = Process(), out = Pipe()
        p.executableURL = Bundle.main.resourceURL!.appendingPathComponent("ffmpeg/\(tool)")
        p.arguments = args
        p.standardInput = FileHandle.nullDevice
        p.standardOutput = out
        let log = folder.appendingPathComponent("log.txt")
        FileManager.default.createFile(atPath: log.path, contents: nil)
        p.standardError = try FileHandle(forWritingTo: log)
        lock.lock()
        if cancelled { lock.unlock(); throw CancellationError() }
        process = p
        do { try p.run() } catch { lock.unlock(); throw error }
        lock.unlock()

        var all = Data(), pending = Data()
        while case let chunk = out.fileHandleForReading.availableData, !chunk.isEmpty {
            all += chunk; pending += chunk
            while let n = pending.firstIndex(of: 10) {
                line(String(decoding: pending[..<n], as: UTF8.self))
                pending = Data(pending[(n + 1)...])
            }
        }
        p.waitUntilExit()
        lock.lock(); let stopped = cancelled; lock.unlock()
        if stopped { throw CancellationError() }
        guard p.terminationStatus == 0 else {
            let message = (try? String(contentsOf: log, encoding: .utf8))?.split(separator: "\n").last.map(String.init)
            throw MovieError("Cannot open this: " + (message?.components(separatedBy: ": ").last ?? "\(tool) failed"))
        }
        return all
    }
}
