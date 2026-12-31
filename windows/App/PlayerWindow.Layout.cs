using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DumbMoviePlayer;

/// Lays out subtitle, tiny movie and controls, and takes keys, clicks and dropped files.
public sealed partial class PlayerWindow
{
    static readonly Brush Quiet = Brushes.Gray;
    static readonly FontFamily Symbols = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    readonly Canvas root = new() { Background = Brushes.Black, ClipToBounds = true };
    public DockPanel Controls { get; } = new() { Height = 36 };
    readonly Slider seekBar = new() { Minimum = 0, IsMoveToPointEnabled = true, IsEnabled = false }, volume = new() { Minimum = 0, Maximum = 100, Value = 100, Width = 70, IsMoveToPointEnabled = true };
    readonly TextBlock clock = Label(), delayLabel = Label();
    readonly ComboBox subtitleMenu = Menu("Subtitles"), audioMenu = Menu("Sound");
    Button playButton = null!, giantButton = null!;
    double aspect = 16.0 / 9;
    bool picking, dragging; // picking: the app itself is changing a control
    readonly DispatcherTimer idle = new() { Interval = TimeSpan.FromSeconds(2) };
    Point mouse;

    static TextBlock Label() => new() { Foreground = Quiet, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new(5, 0, 5, 0) };
    static ComboBox Menu(string tip) => new() { ToolTip = tip, Focusable = false, FontSize = 11, MaxWidth = 150, MinHeight = 0, Height = 26, Padding = new(8, 0, 0, 0), VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new(3, 0, 3, 0) };

    static Button Flat(object content, string tip, Action click)
    {
        // Only the content, without the system's button around it.
        var frame = new FrameworkElementFactory(typeof(Border));
        frame.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        frame.SetValue(Border.PaddingProperty, new Thickness(6, 0, 6, 0));
        var inner = new FrameworkElementFactory(typeof(ContentPresenter));
        inner.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        frame.AppendChild(inner);
        var b = new Button { Content = content, ToolTip = tip, Focusable = false, Foreground = Quiet, Template = new ControlTemplate(typeof(Button)) { VisualTree = frame } };
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }
    static Button Symbol(string symbol, string tip, Action click)
    {
        var b = Flat(symbol, tip, click); b.FontFamily = Symbols; b.FontSize = 13; return b;
    }

    void BuildControls()
    {
        playButton = Symbol("\uE768", "Play", TogglePlay);
        giantButton = Flat("Giant Text", "Fill the screen with the subtitles and squash the movie (Ctrl+G)", ToggleGiant);
        giantButton.FontSize = 11; giantButton.FontWeight = FontWeights.Bold;
        var speaker = new TextBlock { Text = "\uE767", FontFamily = Symbols, Foreground = Quiet, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new(6, 0, 2, 0) };
        foreach (var e in new UIElement[] { Symbol("\uE838", "Open a movie (Ctrl+O)", ChooseFile), playButton }) { DockPanel.SetDock(e, Dock.Left); Controls.Children.Add(e); }
        foreach (var e in new UIElement[] { Symbol("\uE740", "Fullscreen (F11)", ToggleFullscreen), giantButton, Symbol("\uE710", "Subtitles later", () => MoveSubtitles(0.25)), delayLabel,
                     Symbol("\uE738", "Subtitles earlier", () => MoveSubtitles(-0.25)), subtitleMenu, audioMenu, volume, speaker, clock })
        { DockPanel.SetDock(e, Dock.Right); Controls.Children.Add(e); }
        Controls.Children.Add(seekBar);
        volume.ToolTip = "Volume"; delayLabel.ToolTip = "Subtitle delay";
        foreach (var s in new[] { seekBar, volume }) { s.Focusable = false; s.VerticalAlignment = VerticalAlignment.Center; }

        seekBar.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => dragging = true));
        seekBar.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => dragging = false));
        seekBar.ValueChanged += (_, e) => { if (!picking) Seek(e.NewValue); };
        volume.ValueChanged += (_, e) => player.Volume = (int)e.NewValue;
        subtitleMenu.SelectionChanged += (_, _) => { if (!picking && subtitleMenu.SelectedIndex >= 0) SelectSubtitle(subtitleMenu.SelectedIndex < subtitles.Count ? subtitleMenu.SelectedIndex : null); };
        audioMenu.SelectionChanged += (_, _) => { if (!picking && audioMenu.SelectedIndex >= 0) SelectSound(audioMenu.SelectedIndex); };

        foreach (var e in new UIElement[] { Subtitle, Video, Controls }) root.Children.Add(e);
        Content = root;
        root.SizeChanged += (_, _) => Arrange();
        idle.Tick += (_, _) =>
        {
            // Not in the middle of dragging a slider or choosing from a menu.
            if (Mouse.LeftButton == MouseButtonState.Pressed || subtitleMenu.IsDropDownOpen || audioMenu.IsDropDownOpen) return;
            idle.Stop();
            if (Giant && Video.IsVisible) Controls.Visibility = Visibility.Collapsed;
        };
        PreviewMouseMove += (_, e) => { var p = e.GetPosition(this); if (p != mouse) { mouse = p; WakeControls(); } }; // WPF also reports moves that did not happen
        PreviewKeyDown += OnKey;
        DragOver += (_, e) => { e.Effects = Dropped(e) == null ? DragDropEffects.None : DragDropEffects.Copy; e.Handled = true; };
        Drop += (_, e) => { foreach (var f in (Dropped(e) ?? []).OrderBy(f => Path.GetExtension(f).Equals(".srt", StringComparison.OrdinalIgnoreCase)).Take(2)) Open(f); };
    }

    static string[]? Dropped(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files ? files : null;

    void OnKey(object sender, KeyEventArgs e)
    {
        var control = Keyboard.Modifiers == ModifierKeys.Control;
        if (!control && Keyboard.Modifiers != ModifierKeys.None) return;
        switch (e.Key)
        {
            case Key.O when control: ChooseFile(); break;
            case Key.G when control: if (!e.IsRepeat) ToggleGiant(); break;
            case Key.Space when !control: if (!e.IsRepeat) TogglePlay(); break;
            case Key.Left when !control: Seek(Time - 5); break;
            case Key.Right when !control: Seek(Time + 5); break;
            case Key.F11 when !control: if (!e.IsRepeat) ToggleFullscreen(); break;
            case Key.Escape when !control && IsFullscreen: ToggleFullscreen(); break;
            default: return;
        }
        e.Handled = true;
    }

    void ChooseFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Open a movie, or an .srt for the movie that is playing",
            Filter = "Movies and subtitles|*.mkv;*.mp4;*.m4v;*.mov;*.avi;*.webm;*.wmv;*.ts;*.m2ts;*.mpg;*.mpeg;*.flv;*.srt|Everything|*.*",
        };
        if (dialog.ShowDialog(this) == true) Open(dialog.FileName);
    }

    /// Giant text: the text takes everything and the movie is squashed into one subtitle line.
    void SetGiant(bool on)
    {
        Giant = on;
        Subtitle.Fills = on;
        Controls.Background = on ? new SolidColorBrush(Color.FromArgb(217, 0, 0, 0)) : Brushes.Transparent;
        giantButton.Foreground = on ? Brushes.White : Quiet;
        Arrange();
        WakeControls();
    }

    void Arrange()
    {
        double w = root.ActualWidth, h = root.ActualHeight, bar = Controls.Height;
        const double gap = 6;
        if (w <= 0 || h <= 0) return;
        static void Place(FrameworkElement e, double x, double y, double w, double h)
        {
            Canvas.SetLeft(e, x); Canvas.SetTop(e, y); e.Width = Math.Max(0, w); e.Height = Math.Max(0, h);
        }
        Place(Controls, 8, h - bar, w - 16, bar);
        var top = h - bar;
        if (Video.Visibility == Visibility.Visible)
        {
            double vw, vh;
            if (Giant) (vw, vh, top) = (w * 0.6, Math.Max(30, h * 0.07), h - gap - Math.Max(30, h * 0.07));
            else
            {
                vh = Math.Max(50, h * 0.15); vw = vh * aspect;
                if (vw > w * 0.4) (vw, vh) = (w * 0.4, w * 0.4 / aspect);
                top = h - bar - gap - vh;
            }
            Place(Video, (w - vw) / 2, top, vw, vh);
            if (!Giant) top -= gap;
        }
        Place(Subtitle, 0, 0, w, top);
    }

    /// Shows the controls. In giant mode they lie over the movie, so they leave again when the mouse rests.
    public void WakeControls()
    {
        Controls.Visibility = Visibility.Visible;
        idle.Stop(); idle.Start();
    }

    void FillMenus()
    {
        picking = true;
        var (sub, sound) = (subtitleMenu.SelectedIndex, audioMenu.SelectedIndex);
        subtitleMenu.ItemsSource = subtitles.Select(s => s.Name).Append("No subtitles").ToList();
        audioMenu.ItemsSource = sounds.Select(s => s.Name).ToList();
        subtitleMenu.SelectedIndex = sub >= 0 && sub <= subtitles.Count ? sub : subtitles.Count;
        audioMenu.SelectedIndex = sounds.Count == 0 ? -1 : Math.Clamp(sound, 0, sounds.Count - 1);
        audioMenu.Visibility = sounds.Count < 2 ? Visibility.Collapsed : Visibility.Visible;
        picking = false;
    }

    void UpdateDelay()
    {
        delayLabel.Text = delay.ToString("+0.00 s;-0.00 s;0.00 s", System.Globalization.CultureInfo.InvariantCulture);
        ShowSubtitle();
    }

    void UpdatePlayButton()
    {
        var playing = media != null && !ended && !frozen;
        playButton.Content = playing ? "\uE769" : "\uE768";
        playButton.ToolTip = playing ? "Pause" : "Play";
        if (!playing) KeepAwake(false);
    }

    // Fullscreen

    WindowState before;
    public bool IsFullscreen { get; private set; }
    public void ToggleFullscreen()
    {
        IsFullscreen = !IsFullscreen;
        if (IsFullscreen)
        {
            before = WindowState;
            WindowState = WindowState.Normal; // or a maximized window would stay above the taskbar
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else { WindowStyle = WindowStyle.SingleBorderWindow; ResizeMode = ResizeMode.CanResize; WindowState = before; }
        WakeControls();
    }
}
