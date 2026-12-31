using System.Text;
using System.Text.RegularExpressions;

namespace DumbMoviePlayer;

/// What is on screen at one moment: text, or a picture where the file has nothing better.
public abstract record SubtitleContent;
public sealed record TextContent(string Text) : SubtitleContent;
public sealed record PictureContent(Picture Picture) : SubtitleContent;

/// Premultiplied BGRA pixels.
public sealed record Picture(int Width, int Height, byte[] Pixels);

/// One subtitle track, however it was stored. Tracks fill up while the file is still being read,
/// so everything here may be called while another thread adds to it.
public interface ISubtitleSource
{
    /// Identifies what is on screen at `time`; null when nothing is.
    string? Key(double time);
    SubtitleContent? Content(double time);
}

public sealed class TextSubtitles : ISubtitleSource
{
    public readonly record struct Cue(double Start, double End, string Text);

    readonly List<Cue> cues = [];

    public TextSubtitles() { }
    public TextSubtitles(byte[] srt) { foreach (var c in Parse(Decode(srt))) Add(c.Start, c.End, c.Text); }

    /// A cue without an end lasts until the next one, five seconds at most.
    public void Add(double start, double? end, string text)
    {
        text = Clean(text);
        if (text.Length == 0) return;
        lock (cues)
        {
            var at = cues.Count;
            while (at > 0 && cues[at - 1].Start > start) at--;
            if (at > 0 && double.IsNegative(cues[at - 1].End))
                cues[at - 1] = cues[at - 1] with { End = Math.Min(start, cues[at - 1].Start + 5) };
            cues.Insert(at, new(start, end ?? -1, text));
        }
    }

    public string? Key(double time)
    {
        lock (cues)
        {
            var lines = cues.Where(c => c.Start <= time && time < (double.IsNegative(c.End) ? c.Start + 5 : c.End)).Select(c => c.Text);
            var all = string.Join("\n", lines);
            return all.Length == 0 ? null : all;
        }
    }
    public SubtitleContent? Content(double time) => Key(time) is { } s ? new TextContent(s) : null;

    /// UTF-8 or UTF-16 when it is valid, otherwise the old Windows Baltic encoding.
    public static string Decode(byte[] data)
    {
        if (data is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        if (data is [0xFE, 0xFF, ..]) return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        try { return new UTF8Encoding(false, true).GetString(data).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { }
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1257).GetString(data);
    }

    static IEnumerable<Cue> Parse(string raw)
    {
        var lines = raw.ReplaceLineEndings("\n").Split('\n');
        for (var i = 0; i < lines.Length;)
        {
            var times = lines[i++].Split("-->");
            if (times.Length != 2 || Seconds(times[0]) is not { } start || Seconds(times[1]) is not { } end) continue;
            var body = new List<string>();
            while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]) && !lines[i].Contains("-->")) body.Add(lines[i++]);
            yield return new(start, end, string.Join("\n", body));
        }
    }

    static double? Seconds(string s)
    {
        var parts = s.Trim().Split((char[]?)null, 2)[0].Replace(',', '.').Split(':');
        if (parts.Length is < 2 or > 3) return null;
        double total = 0;
        foreach (var p in parts)
        {
            if (!double.TryParse(p, System.Globalization.CultureInfo.InvariantCulture, out var v)) return null;
            total = total * 60 + v;
        }
        return total;
    }

    /// Removes <i>, <font …>, {\an8} and friends.
    public static string Clean(string s)
    {
        s = Regex.Replace(s, @"</?[A-Za-z][^>]*>|\{\\[^}]*\}", "");
        s = s.Replace("\\N", "\n").Replace("\\n", "\n").Replace("\\h", " ").Replace("&lt;", "<").Replace("&gt;", ">")
             .Replace("&nbsp;", " ").Replace("&amp;", "&").Replace("\0", "");
        return string.Join("\n", s.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
    }

    /// The text of an ASS event as Matroska stores it: eight fields, then the words.
    public static string FromAss(string s)
    {
        var fields = s.Split(',', 9);
        return fields.Length < 9 || Regex.IsMatch(fields[8], @"\{[^}]*\\p[1-9]") ? "" : fields[8]; // \p draws shapes
    }
}
