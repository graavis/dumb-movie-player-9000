using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace DumbMoviePlayer;

public sealed partial class PlayerWindow : Window
{
    public const string AppName = "Dumb Movie Player 9000";
    /// Holds one word: whether Giant Text is on.
    public static string SettingsFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName, "giant-text.txt");

    readonly LibVLC vlc = new("--no-video-title-show", "--no-osd", "--no-spu", "--no-sub-autodetect-file", "--no-stats", "--avcodec-hw=none");
    readonly MediaPlayer player;
    public SubtitleView Subtitle { get; } = new();
    public VideoView Video { get; }

    sealed record Subs(string Name, bool IsLatvian, bool IsDefault, ISubtitleSource? Source);
    sealed record Sound(string Name, bool IsLatvian, int Id);
    readonly List<Subs> subtitles = [];
    readonly List<Sound> sounds = [];
    ISubtitleSource? current;
    string? shownKey;
    double delay;
    Media? media;
    CancellationTokenSource? work; // reading subtitles, for the movie that is open
    bool subtitlesFound;

    public PlayerWindow()
    {
        player = new MediaPlayer(vlc) { EnableKeyInput = false, EnableMouseInput = false };
        Video = new VideoView(player);
        Title = AppName; MinWidth = 760; MinHeight = 400;
        Width = Math.Min(1100, SystemParameters.WorkArea.Width); Height = Math.Min(700, SystemParameters.WorkArea.Height);
        Background = Brushes.Black;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        AllowDrop = true;
        BuildControls();

        // VLC calls from its own threads, and must not be called back from them.
        void On(Action a) { var m = media; Dispatcher.BeginInvoke(() => { if (m != null && media == m) a(); }); }
        player.TimeChanged += (_, e) => { var at = Stopwatch.GetTimestamp(); On(() => ClockTick(e.Time / 1000.0, at)); };
        player.Playing += (_, _) => On(OnPlaying);
        player.Paused += (_, _) => On(() => { Freeze(); UpdatePlayButton(); });
        player.EndReached += (_, _) => On(() => { ended = true; clockTime = Duration; clockAt = null; UpdatePlayButton(); });
        player.EncounteredError += (_, _) => On(() => { CloseMovie(); Reset("Cannot open this"); });

        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) => Tick();
        timer.Start();
        Closed += (_, _) => { timer.Stop(); CloseMovie(); player.Dispose(); vlc.Dispose(); };

        var saved = true;
        try { saved = File.ReadAllText(SettingsFile).Trim() != "off"; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        SetGiant(saved);
        Reset("Drop a movie here");
    }

    // Giant text

    public bool Giant { get; private set; }

    public void ToggleGiant()
    {
        SetGiant(!Giant);
        try { Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!); File.WriteAllText(SettingsFile, Giant ? "on" : "off"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // Opening

    public void Open(string path)
    {
        if (Path.GetExtension(path).Equals(".srt", StringComparison.OrdinalIgnoreCase)) OpenSubtitles(path); else OpenMovie(path);
    }

    void OpenSubtitles(string path)
    {
        if (media == null) { Say("Open a movie first"); return; }
        byte[] data;
        try { data = File.ReadAllBytes(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("Cannot read that file"); return; }
        subtitles.Add(new(Path.GetFileName(path), false, false, new TextSubtitles(data)));
        FillMenus();
        SelectSubtitle(subtitles.Count - 1);
    }

    async void OpenMovie(string path)
    {
        CloseMovie();
        Reset("Opening…");
        if (!File.Exists(path)) { Say("Cannot find that file"); return; }
        Title = Path.GetFileNameWithoutExtension(path);
        var opened = media = new Media(vlc, path);
        var stop = work = new CancellationTokenSource();
        await opened.Parse(MediaParseOptions.ParseLocal, 15000);
        if (media != opened) { opened.Dispose(); return; } // another one was opened meanwhile
        var picture = opened.Tracks.Where(t => t.TrackType == TrackType.Video).Select(t => (VideoTrack?)t.Data.Video).FirstOrDefault();
        if (picture is not { } v) { CloseMovie(); Reset("There is no movie in this movie"); return; }

        double wide = v.Width, tall = Math.Max(1, v.Height);
        if (v.SarNum > 0 && v.SarDen > 0) wide = wide * v.SarNum / v.SarDen;
        aspect = v.Orientation >= VideoOrientation.LeftTop ? tall / wide : wide / tall;
        Duration = Math.Max(0, opened.Duration / 1000.0);
        foreach (var t in opened.Tracks.Where(t => t.TrackType == TrackType.Audio))
            sounds.Add(new(Label(sounds.Count, t.Language ?? "", t.Description ?? ""), IsLatvian(t.Language ?? "", t.Description ?? ""), t.Id));
        FillMenus();
        if (sounds.Count > 0)
        {
            var best = Math.Max(0, sounds.FindIndex(s => s.IsLatvian));
            // Left alone, VLC picks the file's default.
            if (sounds[best].IsLatvian) { opened.AddOption($":audio-track-id={sounds[best].Id}"); audioMenu.SelectedIndex = best; }
        }
        seekBar.Maximum = Math.Max(0.1, Duration);
        seekBar.IsEnabled = true;
        ReadSubtitles(path, stop.Token);
        Video.Visibility = Visibility.Visible;
        Arrange();
        WakeControls();
        player.Play(opened);
    }

    /// Reads the subtitles while the movie is already playing.
    void ReadSubtitles(string path, CancellationToken stop)
    {
        void OnMain(Action a) => Dispatcher.BeginInvoke(() => { if (!stop.IsCancellationRequested) a(); });
        var done = false;
        Task.Factory.StartNew(() =>
        {
            var announced = false;
            try
            {
                SubtitleTracks.Read(path, found => { announced = true; OnMain(() => ShowTracks(found, () => Volatile.Read(ref done), OnMain, stop)); }, stop);
            }
            catch (Exception) when (announced || stop.IsCancellationRequested) { } // keep what was read before the damage
            catch (Exception) { OnMain(() => ShowTracks([], () => true, OnMain, stop)); }
            finally { Volatile.Write(ref done, true); }
        }, stop, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    void ShowTracks(List<SubtitleTrack> found, Func<bool> done, Action<Action> onMain, CancellationToken stop)
    {
        var added = subtitles.Count; // an .srt may have been dropped already
        foreach (var t in found)
        {
            var name = Label(subtitles.Count, t.Language, t.Title); var latvian = IsLatvian(t.Language, t.Title);
            if (t.Source is PictureSubtitles pictures && RecognizedSubtitles.For(pictures, t.Language) is { } text)
            {
                subtitles.Add(new(name, latvian, t.IsDefault, text));
                subtitles.Add(new(name + " (pictures)", false, false, pictures));
                Task.Factory.StartNew(() =>
                {
                    try { text.Run(done, () => onMain(ShowSubtitle), stop); }
                    catch (Exception e) { Debug.WriteLine(e); } // the pictures stay
                }, stop, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
            else subtitles.Add(new(name, latvian, t.IsDefault, t.Source));
        }
        subtitlesFound = true;
        FillMenus();
        if (added > 0) { SelectSubtitle(added - 1); return; }
        var best = subtitles.FindIndex(s => s.IsLatvian);
        if (best < 0) best = subtitles.FindIndex(s => s.IsDefault);
        SelectSubtitle(best >= 0 ? best : subtitles.Count > 0 ? 0 : null);
    }

    static bool IsLatvian(string code, string title) =>
        code.ToLowerInvariant() is "lav" or "lv" || title.Contains("latv", StringComparison.OrdinalIgnoreCase);

    static string Label(int before, string code, string title)
    {
        var language = code is "" or "und" ? "" : code;
        // Matroska uses the older codes for some languages, which Windows does not know.
        code = code switch { "ger" => "deu", "fre" => "fra", "dut" => "nld", "cze" => "ces", "gre" => "ell", "rum" => "ron", "slo" => "slk", "chi" => "zho", "ice" => "isl", _ => code };
        var known = System.Globalization.CultureInfo.GetCultures(System.Globalization.CultureTypes.NeutralCultures)
            .FirstOrDefault(c => c.Name.Length > 0 && (c.Name.Equals(code, StringComparison.OrdinalIgnoreCase) || c.ThreeLetterISOLanguageName == code));
        if (language != "" && known != null) language = known.EnglishName;
        var name = string.Join(" – ", new[] { language, title }.Where(s => s.Length > 0));
        return $"{before + 1}. {(name.Length > 0 ? name : "Unknown")}";
    }

    /// Stops playback and whatever was still being read.
    public void CloseMovie()
    {
        work?.Cancel(); work = null;
        var old = media; media = null;
        if (old != null) { player.Stop(); player.Media = null; if (old.ParsedStatus != 0) old.Dispose(); }
        subtitles.Clear(); sounds.Clear(); current = null; subtitlesFound = false;
        seekTarget = null; ended = false; clockAt = null; clockTime = 0; Duration = 0;
        KeepAwake(false);
        Video.Clear();
    }

    void Reset(string message)
    {
        Video.Visibility = Visibility.Collapsed;
        WakeControls();
        seekBar.IsEnabled = false; seekBar.Value = 0;
        clock.Text = "0:00 / 0:00";
        delay = 0; UpdateDelay(); FillMenus(); Arrange(); UpdatePlayButton();
        Say(message);
    }

    void Say(string message) { shownKey = null; Subtitle.Content = new TextContent(message); }

    // Tracks

    public int SubtitleCount => subtitles.Count;
    public int SoundCount => sounds.Count;
    public int CurrentSound => player.AudioTrack;
    public ISubtitleSource? CurrentSource => current;

    public void SelectSubtitle(int? index)
    {
        picking = true; subtitleMenu.SelectedIndex = index ?? subtitles.Count; picking = false;
        current = index is { } i ? subtitles[i].Source : null;
        shownKey = null;
        Subtitle.Content = null;
        if (index != null && current == null) { Say("Cannot show this kind of subtitles"); return; }
        if (index == null && subtitlesFound && subtitles.Count == 0) { Say("No subtitles. Drop an .srt here"); return; }
        ShowSubtitle();
    }

    public void SelectSound(int index)
    {
        picking = true; audioMenu.SelectedIndex = index; picking = false;
        player.SetAudioTrack(sounds[index].Id);
    }

    // Playback. VLC reports the time only a few times a second, so a stopwatch fills in between.

    public double Duration { get; private set; }
    double clockTime;
    long? clockAt; // null while standing still
    double? seekTarget;
    long seekAt;
    double? startAt;
    bool ended, frozen;

    public bool IsPlaying => media != null && !ended && player.IsPlaying;

    public double Time
    {
        get
        {
            if (seekTarget is { } t) return t;
            var now = clockAt is { } at ? clockTime + Stopwatch.GetElapsedTime(at).TotalSeconds : clockTime;
            return Duration > 0 ? Math.Min(now, Duration) : now;
        }
    }

    void ClockTick(double time, long at)
    {
        if (ended) return;
        if (seekTarget is { } target)
        {
            // A report from before the seek can still be on its way.
            if (Math.Abs(time - target) > 1 && Stopwatch.GetElapsedTime(seekAt).TotalSeconds < 2) return;
            seekTarget = null;
        }
        clockTime = time;
        clockAt = frozen ? null : at;
    }

    void Freeze() { if (seekTarget == null) clockTime = Time; clockAt = null; frozen = true; }

    void OnPlaying()
    {
        ended = false; frozen = false;
        if (Duration <= 0) { Duration = player.Length / 1000.0; seekBar.Maximum = Math.Max(0.1, Duration); }
        if (clockAt == null && clockTime > 0) clockAt = Stopwatch.GetTimestamp();
        if (startAt is { } t) { startAt = null; Seek(t); }
        KeepAwake(true);
        UpdatePlayButton();
    }

    void Tick()
    {
        if (media == null || !seekBar.IsEnabled) return;
        if (!dragging) { picking = true; seekBar.Value = Time; picking = false; }
        clock.Text = $"{Stamp(Time)} / {Stamp(Duration)}";
        ShowSubtitle();
    }

    void ShowSubtitle()
    {
        if (current == null) return;
        var t = Time - delay; var key = current.Key(t);
        if (key == shownKey && (key != null || Subtitle.Content == null)) return;
        shownKey = key;
        Subtitle.Content = current.Content(t);
    }

    public static string Stamp(double t)
    {
        var s = double.IsFinite(t) ? Math.Max(0, (int)t) : 0;
        return s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
    }

    public void TogglePlay()
    {
        if (!seekBar.IsEnabled || media == null) return;
        if (ended) { Restart(0); return; }
        if (player.IsPlaying) { Freeze(); player.SetPause(true); KeepAwake(false); }
        else player.SetPause(false);
        UpdatePlayButton();
    }

    /// VLC lets go of a movie that has ended, so it has to be started again.
    void Restart(double at)
    {
        ended = false; clockTime = at; clockAt = null; startAt = at > 0 ? at : null;
        player.Stop();
        player.Play(media!);
    }

    public void Seek(double t)
    {
        if (!seekBar.IsEnabled || media == null) return;
        t = Math.Clamp(t, 0, Duration);
        if (ended) { if (t < Duration) Restart(t); return; }
        seekTarget = t; seekAt = Stopwatch.GetTimestamp();
        // Standing still, the clock shows exactly what was asked for.
        clockTime = t; if (clockAt != null) clockAt = seekAt;
        player.Time = (long)(t * 1000);
        if (frozen) seekTarget = null;
        Tick();
    }

    public void MoveSubtitles(double by) { delay += by; UpdateDelay(); }

    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
    static void KeepAwake(bool on) => SetThreadExecutionState(on ? 0x80000003 : 0x80000000);
}
