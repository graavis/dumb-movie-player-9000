using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Tesseract;

namespace DumbMoviePlayer;

/// Picture subtitles read into real text on this computer, nearest the playhead first.
/// A cue that has not been read yet, or cannot be, still shows its picture.
public sealed class RecognizedSubtitles : ISubtitleSource
{
    static readonly string Data = Path.Combine(AppContext.BaseDirectory, "tessdata");
    static readonly Dictionary<string, string> Codes = new()
    {
        ["en"] = "eng", ["lv"] = "lav", ["lt"] = "lit", ["et"] = "est", ["de"] = "deu", ["ger"] = "deu", ["fr"] = "fra", ["fre"] = "fra",
        ["es"] = "spa", ["it"] = "ita", ["pt"] = "por", ["ru"] = "rus",
    };

    public PictureSubtitles Pictures { get; }
    readonly string language;
    readonly Dictionary<int, string> texts = []; // "" when reading failed
    double playhead;

    RecognizedSubtitles(PictureSubtitles pictures, string language) => (Pictures, this.language) = (pictures, language);

    /// Null when the language is not one we can read; guessing would lose its letters.
    public static RecognizedSubtitles? For(PictureSubtitles pictures, string code)
    {
        code = code.ToLowerInvariant().Split('-')[0];
        code = Codes.GetValueOrDefault(code, code);
        return code.Length == 3 && File.Exists(Path.Combine(Data, code + ".traineddata")) ? new(pictures, code) : null;
    }

    /// Blocks until `finished` says that no more pictures will come and all are read; call it off the main thread.
    public void Run(Func<bool> finished, Action changed, CancellationToken stop)
    {
        using var engine = new TesseractEngine(Data, language, EngineMode.LstmOnly);
        engine.DefaultPageSegMode = PageSegMode.SingleBlock;
        while (!stop.IsCancellationRequested)
        {
            var last = finished(); // asked first, so that a cue added meanwhile is not missed
            if (Next() is not { } i) { if (last) return; stop.WaitHandle.WaitOne(100); continue; }
            var text = Pictures.Render(i) is { } p ? Read(engine, p) : "";
            lock (texts) texts[i] = text;
            changed();
        }
    }

    /// The unread cue on screen or coming up soonest, then the ones already passed.
    int? Next()
    {
        var spans = Pictures.Spans();
        lock (texts)
        {
            var open = spans.Where(s => !texts.ContainsKey(s.Index)).ToList();
            if (open.Count == 0) return null;
            var ahead = open.FindIndex(s => s.End > playhead);
            return open[ahead < 0 ? open.Count - 1 : ahead].Index;
        }
    }

    public string? Text(int i) { lock (texts) return texts.GetValueOrDefault(i); }

    public string? Key(double time)
    {
        lock (texts) playhead = time;
        return Pictures.Index(time) is { } i ? (string.IsNullOrEmpty(Text(i)) ? "picture " : "text ") + i : null;
    }
    public SubtitleContent? Content(double time) =>
        Pictures.Index(time) is { } i && Text(i) is { Length: > 0 } s ? new TextContent(s) : Pictures.Content(time);

    string Read(TesseractEngine engine, Picture picture)
    {
        var best = ""; var bestScore = double.MinValue;
        foreach (var scale in new[] { 1, 0.7, 1.6 }) // another size usually cures a misread
        {
            using var pix = Pix.LoadFromMemory(Page(picture, scale));
            using var page = engine.Process(pix);
            var text = Tidy(page.GetText() ?? "");
            if (text.Length == 0) continue;
            var score = page.GetMeanConfidence() - Oddities(text);
            if (score > bestScore) (best, bestScore) = (text, score);
            if (score > 0.88) break;
        }
        return best;
    }

    /// Black letters on a white page, which is what the reader knows best, as a .pgm file.
    static byte[] Page(Picture p, double scale)
    {
        const int pad = 30;
        int w = (int)(p.Width * scale), h = (int)(p.Height * scale), across = w + 2 * pad, down = h + 2 * pad;
        var head = Encoding.ASCII.GetBytes($"P5\n{across} {down}\n255\n");
        var all = new byte[head.Length + across * down];
        Array.Fill(all, (byte)255); head.CopyTo(all, 0);
        // The pixels are premultiplied, so adding nothing puts them on black.
        double Light(int x, int y)
        {
            var o = (Math.Clamp(y, 0, p.Height - 1) * p.Width + Math.Clamp(x, 0, p.Width - 1)) * 4;
            return Math.Max(p.Pixels[o], Math.Max(p.Pixels[o + 1], p.Pixels[o + 2])); // coloured letters count as white
        }
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                double sx = (x + 0.5) / scale - 0.5, sy = (y + 0.5) / scale - 0.5;
                int x0 = (int)Math.Floor(sx), y0 = (int)Math.Floor(sy); double fx = sx - x0, fy = sy - y0;
                var v = (Light(x0, y0) * (1 - fx) + Light(x0 + 1, y0) * fx) * (1 - fy) + (Light(x0, y0 + 1) * (1 - fx) + Light(x0 + 1, y0 + 1) * fx) * fy;
                all[head.Length + (y + pad) * across + x + pad] = (byte)(255 - v);
            }
        return all;
    }

    string Tidy(string s)
    {
        s = string.Join("\n", s.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
        s = Regex.Replace(s, @"(?m)^\s*[•·_~]\s*(?=\S)", "- ");
        s = Regex.Replace(s, @"(?m)^([-–—])(?=[^\s\-–—])", "$1 ");
        if (language == "eng")
        {
            s = Regex.Replace(s, @"(?<=[A-Za-z])['’](?:II|Il|lI|l|1l|l1|11|\|\|)\b", "'ll");
            s = Regex.Replace(s, @"(?<![\w'’])[l|](?=['’ ])", "I");
        }
        return s;
    }

    /// How many characters do not belong in a subtitle, or lack their other bracket.
    static int Oddities(string s) =>
        Math.Abs(s.Count(c => c is '[' or '(') - s.Count(c => c is ']' or ')')) + s.Count(c => c is '|' or '•' or '~' or '\\' or '{' or '}' or '=' or '<' or '>' or '_');
}
