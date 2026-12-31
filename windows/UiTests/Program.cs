// Drives the real window with real key events and checks what it shows.
// Usage: UiTests <folder made by make-samples.sh> <screenshot folder>
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DumbMoviePlayer;

static class UiTests
{
    static int failures;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok     " : "FAIL   ") + what); if (!ok) failures++; }

    static async Task<bool> Until(double limit, Func<bool> done)
    {
        var end = DateTime.Now.AddSeconds(limit);
        while (!done()) { if (DateTime.Now > end) return false; await Task.Delay(10); }
        return true;
    }

    [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, nint extra);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint w);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint x, uint y, uint data, nint extra);
    [DllImport("user32.dll")] static extern nint GetDC(nint w);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint w, nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleBitmap(nint dc, int w, int h);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint o);
    [DllImport("gdi32.dll")] static extern bool BitBlt(nint to, int x, int y, int w, int h, nint from, int sx, int sy, uint op);

    static async Task Press(params byte[] keys)
    {
        foreach (var k in keys) keybd_event(k, 0, k is 0x25 or 0x27 ? 1u : 0, 0);
        foreach (var k in keys.Reverse()) keybd_event(k, 0, k is 0x25 or 0x27 ? 3u : 2, 0);
        await Task.Delay(120);
    }
    static async Task Click(FrameworkElement e, double at = 0.5)
    {
        var p = e.PointToScreen(new(e.ActualWidth * at, e.ActualHeight / 2));
        SetCursorPos((int)p.X, (int)p.Y); await Task.Delay(80);
        mouse_event(2, 0, 0, 0, 0); await Task.Delay(40); mouse_event(4, 0, 0, 0, 0); await Task.Delay(200);
    }

    [STAThread]
    static int Main(string[] args)
    {
        PlayerWindow.SettingsFile = Path.Combine(Path.GetTempPath(), $"dumb-test-{Environment.ProcessId}.txt");
        var app = new Application { ThemeMode = ThemeMode.Dark };
        var w = new PlayerWindow { Topmost = true };
        w.Loaded += async (_, _) =>
        {
            try { await Run(w, args[0], args[1]); } catch (Exception e) { Check(false, e.ToString()); }
            File.Delete(PlayerWindow.SettingsFile);
            Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
            w.Close();
        };
        app.Run(w);
        return failures == 0 ? 0 : 1;
    }

    static async Task Run(PlayerWindow w, string samples, string shots)
    {
        Directory.CreateDirectory(shots);
        string Sample(string n) => Path.Combine(samples, n);
        string? Text() => (w.Subtitle.Content as TextContent)?.Text;
        async Task Load(string name) { w.Open(Sample(name)); Check(await Until(20, () => w.IsPlaying && w.Time > 0.1), $"{name} opens and plays"); }
        async Task Pause() { if (w.IsPlaying) w.TogglePlay(); await Until(3, () => !w.IsPlaying); }
        async Task Seek(double t) { w.Seek(t); await Task.Delay(150); }
        async Task Shot(string name)
        {
            await Task.Delay(400);
            var a = w.PointToScreen(new()); var b = w.PointToScreen(new(w.ActualWidth, w.ActualHeight));
            int x = (int)a.X, y = (int)a.Y, cx = (int)(b.X - a.X), cy = (int)(b.Y - a.Y);
            nint screen = GetDC(0), dc = CreateCompatibleDC(screen), bmp = CreateCompatibleBitmap(screen, cx, cy);
            SelectObject(dc, bmp); BitBlt(dc, 0, 0, cx, cy, screen, x, y - 0, 0x00CC0020); ReleaseDC(0, screen);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(Imaging.CreateBitmapSourceFromHBitmap(bmp, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions())));
            using var f = File.Create(Path.Combine(shots, name + ".png")); png.Save(f);
        }
        Rect At(FrameworkElement e, Rect r) => e.TransformToAncestor(w).TransformBounds(r);
        async Task Layout(string what)
        {
            await Task.Delay(60);
            var s = w.Subtitle; var d = s.DrawnRect; var view = new Rect(0, 0, s.ActualWidth, s.ActualHeight);
            var movie = At(w.Video, new(0, 0, w.Video.ActualWidth, w.Video.ActualHeight));
            var ok = !d.IsEmpty && view.Contains(d) && !At(s, d).IntersectsWith(movie);
            if (w.Giant) ok &= Math.Abs(d.Left - 5) < 1 && Math.Abs(d.Top - 5) < 1 && Math.Abs(view.Right - 5 - d.Right) < 1 && Math.Abs(view.Bottom - 5 - d.Bottom) < 1;
            else ok &= !movie.IntersectsWith(At(w.Controls, new(0, 0, w.Controls.ActualWidth, w.Controls.ActualHeight)));
            Check(ok, $"{what}: text {d.Width:F0}x{d.Height:F0} of {view.Width:F0}x{view.Height:F0}, movie {movie.Width:F0}x{movie.Height:F0}, no overlap");
        }

        await Task.Delay(800);
        SetForegroundWindow(new WindowInteropHelper(w).Handle); w.Activate();
        var at = w.PointToScreen(new()); Check(at.X >= 0 && w.ActualWidth <= SystemParameters.WorkArea.Width, $"the window fits on the screen ({w.ActualWidth}x{w.ActualHeight})");
        Check(w.Giant && Text() == "Drop a movie here", "giant text is on from the start"); await Shot("start");

        // Is the clock right? This movie turns from black to white at exactly 5 s.
        await Load("flash.mkv");
        await Until(8, () => w.Video.Sample(0.5, 0.5).R > 128); var flash = w.Time;
        Check(Math.Abs(flash - 5) < 0.15, $"the picture changes at {flash:F2} s, should be 5");
        var bottom = w.Video.Sample(0.5, 1); Check(bottom is { R: > 200, G: > 200, B: > 200 }, $"no stray lines at the bottom of the picture ({bottom})");
        await Seek(2); await Until(4, () => w.Video.Sample(0.5, 0.5).R < 50); await Until(5, () => w.Video.Sample(0.5, 0.5).R > 128); flash = w.Time;
        Check(Math.Abs(flash - 5) < 0.15, $"and after a seek at {flash:F2} s");
        await Seek(9); Check(await Until(4, () => !w.IsPlaying) && Math.Abs(w.Time - w.Duration) < 0.1, "stops at the end");
        await Press(0x20); Check(await Until(4, () => w.IsPlaying && w.Time is > 0.05 and < 2), "space plays it again");

        await Load("h264.mkv");
        Check(await Until(3, () => Text() == "Jā!"), "first cue appears, tags stripped, Latvian track chosen");
        Check(Math.Abs(w.Time - 1) < 0.1, $"at {w.Time:F2} s, should be 1");
        Check(await Until(3, () => Text() == null) && Math.Abs(w.Time - 3) < 0.1, $"it goes away at {w.Time:F2} s, should be 3");
        Check(w.SoundCount == 2 && w.CurrentSound == 2, $"Latvian sound is playing ({w.CurrentSound})");
        w.SelectSound(0); await Task.Delay(300); Check(w.CurrentSound == 1, "switches to English sound"); w.SelectSound(1);
        await Press(0x20); Check(await Until(2, () => !w.IsPlaying), "space pauses");
        var still = w.Time; await Task.Delay(500); Check(w.Time == still, "the clock stands still");
        var colour = w.Video.Sample(0.1, 0.5); Check(colour is { R: > 150, G: < 100, B: < 100 }, $"the movie has the right colours ({colour})");

        foreach (var (t, name) in new[] { (2.0, "short"), (6, "long"), (11, "dialogue"), (15, "letters") })
        {
            await Seek(t); await Layout(name); await Shot("giant-" + name);
            foreach (var (x, y) in new[] { (780, 420), (780, 760), (1100, 700) }) { w.Width = x; w.Height = y; await Layout("resized"); }
        }
        await Seek(9.5); Check(w.Subtitle.Content == null, "empty when nobody speaks");
        Check(await Until(4, () => w.Controls.Visibility != Visibility.Visible), "controls hide when the mouse rests");
        SetCursorPos(500, 500); await Task.Delay(50); SetCursorPos(520, 480); Check(await Until(1, () => w.Controls.IsVisible), "and come back when it moves");

        await Press(0x11, 0x47); Check(!w.Giant && File.ReadAllText(PlayerWindow.SettingsFile) == "off", "Ctrl+G turns giant text off and that is remembered");
        await Seek(6); var longCue = Text(); await Layout("normal, long"); await Shot("normal-long");
        await Press(0x27); Check(Math.Abs(w.Time - 11) < 0.05 && Text()!.Contains("kaķēns"), "right arrow skips to 11 s"); await Layout("normal, dialogue");
        await Press(0x25); await Press(0x25); Check(Math.Abs(w.Time - 1) < 0.05 && Text() == "Jā!", "left arrow twice goes back to 1 s"); await Layout("normal, short");
        await Seek(3.9); w.MoveSubtitles(-0.25); Check(Text() == longCue, "0.25 s earlier shows the next cue"); w.MoveSubtitles(0.25); Check(Text() == null, "and later hides it");
        await Seek(5); w.SelectSubtitle(0); Check(Text() == "English line", "switches to the English subtitles");
        w.Open(Sample("lv-1257.srt")); Check(Text() == longCue, "a separate Windows-1257 .srt reads the same");

        // A real mouse, on the last buttons of the bar: fullscreen is first in it, then giant text.
        var giant = VisualButtons(w.Controls).First(b => (b.Content as string) == "Giant Text");
        await Click(giant); Check(w.Giant, "clicking Giant Text turns it on");
        var seek = VisualSlider(w.Controls); await Click(seek, 0.5); Check(Math.Abs(w.Time - 10) < 0.7, $"clicking the middle of the seek bar goes to {w.Time:F1} s of 20");
        await Press(0x7A); await Task.Delay(500);
        Check(w.IsFullscreen && w.ActualWidth >= SystemParameters.PrimaryScreenWidth - 1 && w.ActualHeight >= SystemParameters.PrimaryScreenHeight - 1, $"F11 fills the screen ({w.ActualWidth}x{w.ActualHeight})");
        await Seek(6); await Layout("fullscreen"); await Shot("fullscreen"); await Press(0x1B); await Task.Delay(300); Check(!w.IsFullscreen, "Esc leaves");

        await Load("hevc10-ass.mkv"); await Pause(); await Seek(6); Check(Text() == longCue, "10-bit HEVC, Opus and ASS: cue is clean");
        colour = w.Video.Sample(0.1, 0.5); Check(colour is { R: > 150, G: < 100, B: < 100 }, $"10-bit colours are right ({colour})");
        await Load("movtext.mp4"); await Pause(); await Seek(6); Check(Text() == longCue, ".mp4 subtitles");
        await Load("nosubs.mkv"); Check(await Until(2, () => Text()?.StartsWith("No subtitles") == true), "a movie without subtitles says so");
        w.Open(Sample("lv.srt")); await Pause(); await Seek(2); Check(Text() == "Jā!", "adding an .srt to it works");

        await Load("pictures.mkv");
        Check(await Until(10, () => w.CurrentSource is RecognizedSubtitles r && r.Text(4) != null), "picture subtitles are read"); await Pause();
        foreach (var (t, want) in new[] { (2.0, "Hello there!"), (6, "- I'll fill the whole screen.\n- Who asked you to?"), (11, "[MUSIC PLAYING]") })
        { await Seek(t); Check(Text() == want, $"read as: {Text()?.Replace("\n", " / ")}"); }
        await Seek(6); await Shot("pictures-read");
        w.SelectSubtitle(1); await Layout("the pictures themselves"); Check(w.Subtitle.Content is PictureContent, "can still be chosen"); await Shot("pictures");

        w.Open(Sample("missing.mkv")); await Task.Delay(300); Check(Text() == "Cannot find that file", "missing file says so");
        w.Open(Sample("cut.txt")); await Task.Delay(2500); Check(!w.IsPlaying && Text() == "There is no movie in this movie", $"not a movie: {Text()}");
        w.Open(Sample("h264.mkv")); w.Open(Sample("flash.mkv")); w.Open(Sample("h264.mkv"));
        Check(await Until(15, () => w.IsPlaying && w.Time > 1.2 && Text() == "Jā!"), "opening several in a row plays the last one");
    }

    static IEnumerable<System.Windows.Controls.Button> VisualButtons(System.Windows.Controls.Panel p) => p.Children.OfType<System.Windows.Controls.Button>();
    static System.Windows.Controls.Slider VisualSlider(System.Windows.Controls.Panel p) => p.Children.OfType<System.Windows.Controls.Slider>().Last();
}
