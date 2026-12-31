// Checks everything that does not need Windows. Usage: Tests <folder made by make-samples.sh> [folder for .svg files]
using System.Diagnostics;
using System.Globalization;
using DumbMoviePlayer;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
string samples = args[0]; var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "ok     " : "FAIL   ") + what); if (!ok) failures++; }

List<SubtitleTrack> Read(string name)
{
    List<SubtitleTrack>? tracks = null; var calls = 0;
    SubtitleTracks.Read(Path.Combine(samples, name), t => { tracks = t; calls++; }, default);
    if (calls != 1) Check(false, $"{name}: tracks announced {calls} times");
    return tracks!;
}

string? longCue = null;
foreach (var name in new[] { "h264.mkv", "hevc10-ass.mkv", "streamed.mkv", "movtext.mp4" })
{
    var t = Read(name);
    Check(t.Count == 2 && t[0].Language is "eng" or "en" && t[1].Language is "lav" or "lv", $"{name}: English and Latvian tracks");
    var lv = t[1].Source!;
    Check(lv.Key(0.95) == null && lv.Key(1.01) == "Jā!" && lv.Key(2.95) == "Jā!" && lv.Key(3.05) == null, $"{name}: first cue from 1 to 3 s, tags stripped");
    longCue ??= lv.Key(6);
    Check(lv.Key(6) is { } s && s == longCue && s.StartsWith("Šķiet, ka vecā") && s.EndsWith("draudziņ!”") && s.Contains('\n'), $"{name}: long two-line cue");
    Check(lv.Key(15) == "āčēģīķļņšūž ĀČĒĢĪĶĻŅŠŪŽ", $"{name}: all Latvian letters");
    Check(t[0].Source!.Key(5) == "English line", $"{name}: other track");
}
foreach (var name in new[] { "lv.srt", "lv-1257.srt" })
    Check(new TextSubtitles(File.ReadAllBytes(Path.Combine(samples, name))).Key(6) == longCue, $"{name} on its own reads the same");
Check(Read("nosubs.mkv").Count == 0 && Read("lv.srt").Count == 0, "no tracks where there are none");
var whole = File.ReadAllBytes(Path.Combine(samples, "h264.mkv")); var cut = Path.Combine(samples, "cut.mkv");
File.WriteAllBytes(cut, whole[..(whole.Length / 2)]);
Check(Read("cut.mkv")[1].Source!.Key(6) == longCue, "a cut-off file still gives what it has");

var pictures = (PictureSubtitles)Read("pictures.mkv")[0].Source!;
var spans = pictures.Spans().ToList();
Check(spans.Count == 3 && Math.Abs(spans[1].Start - 4) < 0.01 && Math.Abs(spans[1].End - 9) < 0.01 && pictures.Key(9.5) == null, $"picture subtitles: times {string.Join(" ", spans)}, {pictures.Key(9.5)}");
foreach (var (i, _, _) in spans)
{
    var p = pictures.Render(i)!;
    Check(p.Width is > 200 and < 1500 && p.Height is > 40 and < 200, $"picture {i} is {p.Width}x{p.Height}");
    using var f = File.Create(Path.Combine(samples, $"picture-{i}.pam"));
    f.Write(System.Text.Encoding.ASCII.GetBytes($"P7\nWIDTH {p.Width}\nHEIGHT {p.Height}\nDEPTH 4\nMAXVAL 255\nTUPLTYPE RGB_ALPHA\nENDHDR\n")); f.Write(p.Pixels);
}

var texts = new Dictionary<string, string>
{
    ["short"] = "Jā!", ["long"] = longCue!, ["dialogue"] = "- Kur ir kaķēns?\n- Aiz stūra, ēd ķiršus.", ["dash"] = "-", ["letters"] = "āčēģīķļņšūž ĀČĒĢĪĶĻŅŠŪŽ",
    ["very-long"] = string.Join(" ", Enumerable.Repeat("This subtitle simply does not know when to stop talking,", 6)),
};
foreach (var (name, text) in texts)
    foreach (var (w, h) in new[] { (1100, 650), (760, 300), (760, 1040), (3840, 2000) })
    {
        var area = new Box(5, 5, w - 5, h - 5); var clock = Stopwatch.StartNew();
        var fill = FillText.Fill(text, area)!; var took = clock.ElapsedMilliseconds; var b = fill.Bounds();
        Check(Math.Abs(b.X0 - 5) < 1 && Math.Abs(b.Y0 - 5) < 1 && Math.Abs(b.X1 - area.X1) < 1 && Math.Abs(b.Y1 - area.Y1) < 1, $"{name} fills {w}x{h} ({took} ms)");
        var fit = FillText.Fit(text, area)!; var c = fit.Bounds();
        Check(c.X0 >= 4 && c.Y0 >= 4 && c.X1 <= area.X1 + 1 && c.Y1 <= area.Y1 + 1, $"{name} fits {w}x{h}");
        if (args.Length > 1 && w == 1100) foreach (var (kind, o) in new[] { ("fill", fill), ("fit", fit) })
            File.WriteAllText(Path.Combine(args[1], $"{name}-{kind}.svg"),
                $"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 {w} {h}'><rect width='100%' height='100%'/><path fill='#fff' d='" + string.Concat(o.Steps.Select(s =>
                    s.Kind == 'Q' ? $"Q{s.X:F1} {s.Y:F1} {s.X2:F1} {s.Y2:F1}" : $"{s.Kind}{s.X:F1} {s.Y:F1}")) + "'/></svg>");
    }
Check(FillText.Fill(" \n ", new(0, 0, 500, 500)) == null, "blank text draws nothing");

// The letters must survive the garbage collector moving things around.
var before = FlexFont.Draw("Šķiet", 0.3).Steps; var junk = new List<byte[]>();
for (var i = 0; i < 300; i++) { for (var n = 0; n < 20; n++) junk.Add(new byte[50_000]); FlexFont.Draw($"cue {i}", i / 300.0); if (i % 3 == 0) { junk.Clear(); GC.Collect(); } }
Check(FlexFont.Draw("Šķiet", 0.3).Steps.SequenceEqual(before), "same letters after a lot of garbage collection");

Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
return failures == 0 ? 0 : 1;
