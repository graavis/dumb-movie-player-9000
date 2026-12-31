using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DumbMoviePlayer;

/// The star of the show: one subtitle, as large as fits. Everything is drawn as outlines, so it is always sharp.
public sealed class SubtitleView : FrameworkElement
{
    static SubtitleView() => FlexFont.Fallback = WindowsFonts;

    public SubtitleContent? Content { get; set { field = value; InvalidateVisual(); } }
    /// Fill every bit of the view instead of keeping the natural shape.
    public bool Fills { get; set { field = value; InvalidateVisual(); } }
    /// Where the subtitle was last drawn, in this view's coordinates.
    public Rect DrawnRect { get; private set; }

    (string Text, Rect Area, bool Fills, Geometry? Shape)? last;

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        double mx = Fills ? 5 : w * 0.02, my = Fills ? 5 : h * 0.03;
        DrawnRect = Rect.Empty;
        if (w - 2 * mx <= 10 || h - 2 * my <= 10) return;
        var area = new Rect(mx, my, w - 2 * mx, h - 2 * my);
        if (Content is TextContent { Text: var text })
        {
            if (last is not { } l || l.Text != text || l.Area != area || l.Fills != Fills)
            {
                var box = new Box(area.Left, area.Top, area.Right, area.Bottom);
                last = (text, area, Fills, Shape((Fills ? FillText.Fill(text, box) : null) ?? FillText.Fit(text, box)));
            }
            if (last.Value.Shape is not { } shape) return;
            DrawnRect = shape.Bounds;
            dc.DrawGeometry(Brushes.White, null, shape);
        }
        else if (Content is PictureContent { Picture: var p })
        {
            var scale = Math.Min(area.Width / p.Width, area.Height / p.Height);
            DrawnRect = Fills ? area : new Rect(w / 2 - p.Width * scale / 2, h / 2 - p.Height * scale / 2, p.Width * scale, p.Height * scale);
            var bitmap = BitmapSource.Create(p.Width, p.Height, 96, 96, PixelFormats.Pbgra32, null, p.Pixels, p.Width * 4);
            dc.DrawImage(bitmap, DrawnRect);
        }
    }

    static Geometry? Shape(Outline? outline)
    {
        if (outline == null || outline.Steps.Count == 0) return null;
        var g = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var c = g.Open())
            foreach (var s in outline.Steps)
                if (s.Kind == 'M') c.BeginFigure(new(s.X, s.Y), true, true);
                else if (s.Kind == 'L') c.LineTo(new(s.X, s.Y), false, false);
                else c.QuadraticBezierTo(new(s.X, s.Y), new(s.X2, s.Y2), false, false);
        g.Freeze();
        return g;
    }

    /// Letters that Roboto Flex lacks come from whatever Windows has.
    static Outline? WindowsFonts(string s, double t)
    {
        var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Black, FontStretches.Normal);
        var line = new FormattedText(s, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 1000, Brushes.White, 1);
        var result = new Outline { Advance = line.WidthIncludingTrailingWhitespace };
        foreach (var figure in line.BuildGeometry(new(0, -line.Baseline)).GetFlattenedPathGeometry(0.5, ToleranceType.Absolute).Figures)
        {
            result.Steps.Add(new('M', figure.StartPoint.X, figure.StartPoint.Y));
            foreach (var segment in figure.Segments)
                foreach (var p in segment is PolyLineSegment many ? [.. many.Points] : segment is LineSegment one ? new[] { one.Point } : [])
                    result.Steps.Add(new('L', p.X, p.Y));
        }
        return result;
    }
}
