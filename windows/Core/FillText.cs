using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using HarfBuzzSharp;
using HbFont = HarfBuzzSharp.Font;
using HbBuffer = HarfBuzzSharp.Buffer;

namespace DumbMoviePlayer;

public readonly record struct Box(double X0, double Y0, double X1, double Y1)
{
    public static readonly Box Empty = new(double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
    public double Width => X1 - X0;
    public double Height => Y1 - Y0;
    public bool IsEmpty => X1 <= X0 || Y1 <= Y0;
}

/// Letter shapes, y pointing down. M and L use the first point, Q (quadratic) the first two.
public sealed class Outline
{
    public readonly record struct Step(char Kind, double X, double Y, double X2 = 0, double Y2 = 0);
    public readonly List<Step> Steps = [];
    public double Advance;

    /// The exact bounds of the ink.
    public Box Bounds()
    {
        double x0 = double.MaxValue, y0 = x0, x1 = double.MinValue, y1 = x1, px = 0, py = 0;
        void Add(double x, double y) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); }
        foreach (var s in Steps)
        {
            if (s.Kind == 'Q')
            {
                double At(double a, double b, double c, double t) => (1 - t) * (1 - t) * a + 2 * t * (1 - t) * b + t * t * c;
                foreach (var t in new[] { (px - s.X) / (px - 2 * s.X + s.X2), (py - s.Y) / (py - 2 * s.Y + s.Y2) })
                    if (t is > 0 and < 1) Add(At(px, s.X, s.X2, t), At(py, s.Y, s.Y2, t));
                (px, py) = (s.X2, s.Y2);
            }
            else (px, py) = (s.X, s.Y);
            Add(px, py);
        }
        return new(x0, y0, x1, y1);
    }

    public void Add(Outline other, double sx, double sy, double dx, double dy)
    {
        foreach (var s in other.Steps) Steps.Add(new(s.Kind, s.X * sx + dx, s.Y * sy + dy, s.X2 * sx + dx, s.Y2 * sy + dy));
    }
}

/// Roboto Flex, whose width and weight can be set to anything. It stands in for the Mac's system font.
public static unsafe class FlexFont
{
    const string Lib = "libHarfBuzzSharp";
    [DllImport(Lib)] static extern nint hb_draw_funcs_create();
    [DllImport(Lib)] static extern void hb_draw_funcs_set_move_to_func(nint f, delegate* unmanaged[Cdecl]<nint, nint, nint, float, float, nint, void> c, nint user, nint destroy);
    [DllImport(Lib)] static extern void hb_draw_funcs_set_line_to_func(nint f, delegate* unmanaged[Cdecl]<nint, nint, nint, float, float, nint, void> c, nint user, nint destroy);
    [DllImport(Lib)] static extern void hb_draw_funcs_set_quadratic_to_func(nint f, delegate* unmanaged[Cdecl]<nint, nint, nint, float, float, float, float, nint, void> c, nint user, nint destroy);
    [DllImport(Lib)] static extern void hb_font_draw_glyph(nint font, uint glyph, nint funcs, nint data);

    static readonly Lock Gate = new();
    // HarfBuzz reads from these for as long as the font lives, so they must not be collected.
    static Blob? keep;
    static Face? face;
    static readonly HbFont Font = Load();
    static readonly nint Funcs = MakeFuncs();
    static Outline into = new();
    static double penX, penY;

    static HbFont Load()
    {
        // Copied to memory that stays put. Blob.FromStream would point into memory that the garbage collector moves.
        using var s = (UnmanagedMemoryStream)typeof(FlexFont).Assembly.GetManifestResourceStream("RobotoFlex.ttf")!;
        var data = NativeMemory.Alloc((nuint)s.Length);
        s.ReadExactly(new Span<byte>(data, (int)s.Length));
        keep = new Blob((nint)data, (int)s.Length, MemoryMode.ReadOnly);
        face = new Face(keep, 0);
        var font = new HbFont(face);
        font.SetScale(1000, 1000);
        return font;
    }

    static nint MakeFuncs()
    {
        var f = hb_draw_funcs_create();
        hb_draw_funcs_set_move_to_func(f, &Move, 0, 0);
        hb_draw_funcs_set_line_to_func(f, &Line, 0, 0);
        hb_draw_funcs_set_quadratic_to_func(f, &Quad, 0, 0);
        return f;
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    static void Move(nint f, nint d, nint st, float x, float y, nint u) => into.Steps.Add(new('M', penX + x, penY - y));
    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    static void Line(nint f, nint d, nint st, float x, float y, nint u) => into.Steps.Add(new('L', penX + x, penY - y));
    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    static void Quad(nint f, nint d, nint st, float cx, float cy, float x, float y, nint u) => into.Steps.Add(new('Q', penX + cx, penY - cy, penX + x, penY - y));

    /// Used for text with characters Roboto Flex lacks. The app supplies one that uses the fonts in Windows.
    public static Func<string, double, Outline?>? Fallback;

    /// `t` runs from condensed and lighter (0) to expanded and black (1). 1000 units to the em.
    public static Outline Draw(string s, double t)
    {
        lock (Gate)
        {
            Font.SetVariations([Axis("wdth", 25 + 126 * t), Axis("wght", 500 + 500 * t), Axis("opsz", 96)]);
            using var buffer = new HbBuffer();
            buffer.AddUtf16(s);
            buffer.GuessSegmentProperties();
            Font.Shape(buffer);
            var infos = buffer.GlyphInfos; var places = buffer.GlyphPositions;
            if (Array.Exists(infos, i => i.Codepoint == 0) && Fallback?.Invoke(s, t) is { } other) return other;
            var result = into = new Outline();
            double x = 0, y = 0;
            for (var i = 0; i < infos.Length; i++)
            {
                penX = x + places[i].XOffset; penY = y - places[i].YOffset;
                hb_font_draw_glyph(Font.Handle, infos[i].Codepoint, Funcs, 0);
                x += places[i].XAdvance; y -= places[i].YAdvance;
            }
            result.Advance = x;
            return result;
        }
    }

    static Variation Axis(string tag, double v) => new() { Tag = Tag.Parse(tag), Value = (float)v };
}

public static class FillText
{
    /// Sets text so that it fills a rectangle completely. Line breaks are chosen for the best fill, every line
    /// spans the full width, and the lines together span the full height. The font's width and weight
    /// axes do the work; whatever they cannot reach is stretched.
    public static Outline? Fill(string text, Box area)
    {
        // Words, with a speaker's dash glued to the word after it. A new speaker always starts a new line.
        var words = new List<string>(); var starts = new HashSet<int> { 0 };
        foreach (var (n, line) in text.Split('\n').Index())
        {
            var dash = "";
            foreach (var (k, word) in line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Index())
            {
                if (n > 0 && k == 0 && "-–—".Contains(word[0])) starts.Add(words.Count);
                if (k == 0 && word is "-" or "–" or "—") { dash = word + " "; continue; }
                words.Add(dash + word); dash = "";
            }
            if (dash != "") words.Add(dash.Trim());
        }
        if (words.Count == 0 || area.Width <= 10 || area.Height <= 10) return null;

        const double normal = 0.58, space = 240;
        var boxes = words.Select(w => FlexFont.Draw(w, normal).Bounds()).ToArray();
        if (boxes.All(b => b.IsEmpty)) return null;
        (double W, double H) Size(int from, int to)
        {
            var used = boxes[from..to].Where(b => !b.IsEmpty).ToArray();
            if (used.Length == 0) return (1, 1);
            return (Math.Max(1, used.Sum(b => b.Width) + space * (to - from - 1)), Math.Max(1, used.Max(b => b.Y1) - used.Min(b => b.Y0)));
        }

        // For each number of lines, the evenest split; keep the count whose natural shape is closest to the area.
        (double Score, List<(int From, int To)> Lines, double[] Heights)? best = null;
        int count = words.Count, most = Math.Min(count, 14);
        var cost = new double[most + 1, count + 1]; var origin = new int[most + 1, count + 1];
        for (var i = 0; i <= most; i++) for (var j = 0; j <= count; j++) cost[i, j] = double.PositiveInfinity;
        cost[0, 0] = 0;
        for (var n = 1; n <= most; n++)
        {
            for (var end = n; end <= count; end++)
                for (var start = end - 1; start >= n - 1; start--)
                {
                    var c = cost[n - 1, start] + Math.Pow(Size(start, end).W, 2);
                    if (c < cost[n, end]) { cost[n, end] = c; origin[n, end] = start; }
                    if (starts.Contains(start)) break;
                }
            if (double.IsInfinity(cost[n, count])) continue;
            var lines = new List<(int, int)>();
            for (int k = n, end = count; k > 0; end = origin[k--, end]) lines.Insert(0, (origin[k, end], end));
            var heights = lines.Select(l => { var (w, h) = Size(l.Item1, l.Item2); return h / w * area.Width; }).ToArray();
            var score = Math.Abs(Math.Log(area.Height / heights.Sum()));
            if (best == null || score < best.Value.Score) best = (score, lines, heights);
        }
        if (best is not { } chosen) return null;

        var gap = chosen.Lines.Count > 1 ? area.Height * 0.02 : 0;
        var shares = chosen.Heights.Select(h => Math.Pow(h, 0.75)).ToArray();
        double room = area.Height - gap * (chosen.Lines.Count - 1), top = area.Y0;
        var result = new Outline();
        foreach (var (line, share) in chosen.Lines.Zip(shares))
        {
            var s = string.Join(" ", words[line.From..line.To]);
            double height = room * share / shares.Sum(), low = 0, high = 1;
            for (var i = 0; i < 7; i++)
            {
                var mid = (low + high) / 2; var b = FlexFont.Draw(s, mid).Bounds();
                if (b.Width / b.Height < area.Width / height) low = mid; else high = mid;
            }
            var shape = FlexFont.Draw(s, (low + high) / 2); var box = shape.Bounds();
            if (!box.IsEmpty)
            {
                double sx = area.Width / box.Width, sy = height / box.Height;
                result.Add(shape, sx, sy, area.X0 - box.X0 * sx, top - box.Y0 * sy);
            }
            top += height + gap;
        }
        return result;
    }

    /// The biggest size at which `text` fits the area in its natural shape, centred, without splitting a word.
    public static Outline? Fit(string text, Box area)
    {
        if (area.Width <= 10 || area.Height <= 10) return null;
        // Line breaks in the file suit small subtitles. Keep only the ones that start a new speaker.
        text = Regex.Replace(text, @"\n(?!\s*[-–—])", " ");
        const double normal = 0.6, leading = 1200;
        var paragraphs = text.Split('\n').Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length > 0).ToArray();
        if (paragraphs.Length == 0) return null;
        var widths = paragraphs.SelectMany(p => p).Distinct().ToDictionary(w => w, w => FlexFont.Draw(w, normal).Advance);
        var space = FlexFont.Draw(" ", normal).Advance;
        List<string> Wrap(double width)
        {
            var lines = new List<string>();
            foreach (var p in paragraphs)
            {
                var line = p[0]; var used = widths[p[0]];
                foreach (var w in p[1..])
                {
                    if (used + space + widths[w] <= width) { line += " " + w; used += space + widths[w]; }
                    else { lines.Add(line); line = w; used = widths[w]; }
                }
                lines.Add(line);
            }
            return lines;
        }
        double low = 0.001, high = area.Height / leading, widest = widths.Values.Max();
        for (var i = 0; i < 20; i++)
        {
            var mid = (low + high) / 2;
            if (widest * mid <= area.Width && Wrap(area.Width / mid).Count * leading * mid <= area.Height) low = mid; else high = mid;
        }
        var result = new Outline(); var final = Wrap(area.Width / low);
        var y = (area.Y0 + area.Y1) / 2 - final.Count * leading * low / 2;
        foreach (var line in final)
        {
            var shape = FlexFont.Draw(line, normal);
            result.Add(shape, low, low, (area.X0 + area.X1 - shape.Advance * low) / 2, y + 940 * low);
            y += leading * low;
        }
        // Tall accents and overhanging letters can poke out of their line.
        var ink = result.Bounds();
        if (ink.X0 >= area.X0 && ink.X1 <= area.X1 && ink.Y0 >= area.Y0 && ink.Y1 <= area.Y1) return result;
        var shrink = Math.Min(1, Math.Min(area.Width / ink.Width, area.Height / ink.Height)); var inside = new Outline();
        inside.Add(result, shrink, shrink, (area.X0 + area.X1 - (ink.X0 + ink.X1) * shrink) / 2, (area.Y0 + area.Y1 - (ink.Y0 + ink.Y1) * shrink) / 2);
        return inside;
    }
}
