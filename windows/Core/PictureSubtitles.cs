namespace DumbMoviePlayer;

/// Blu-ray (PGS) subtitles, which are pictures rather than text.
public sealed class PictureSubtitles : ISubtitleSource
{
    sealed record Bitmap(int Width, int Height, List<byte> Rle);
    readonly record struct Placement(int Object, int X, int Y, (int X, int Y, int W, int H)? Crop);
    sealed record Event(double Start, int Width, int Height, List<Placement> Placements,
                        Dictionary<int, Bitmap> Objects, Dictionary<int, (byte R, byte G, byte B, byte A)> Palette);

    readonly List<Event> events = [];
    Dictionary<int, Bitmap> objects = [];
    Dictionary<int, Dictionary<int, (byte, byte, byte, byte)>> palettes = [];
    (double Start, int W, int H, int Palette, List<Placement> Placements)? header;
    (int Index, Picture? Picture)? cached;

    /// Adds one Matroska block: a run of segments, each a type, a length and data.
    public void Add(double time, byte[] d)
    {
        int U16(int i) => d[i] << 8 | d[i + 1];
        for (var p = 0; p + 3 <= d.Length;)
        {
            int type = d[p], s = p + 3, e = s + U16(p + 1);
            if (e > d.Length) break;
            p = e;
            if (type == 0x16 && e - s >= 11) // what to show, and where
            {
                Finish();
                if ((d[s + 7] & 0xC0) != 0) { objects = []; palettes = []; }
                var list = new List<Placement>();
                for (int n = d[s + 10], q = s + 11; n > 0 && q + 8 <= e; n--)
                {
                    var cropped = (d[q + 3] & 0x80) != 0 && q + 16 <= e;
                    list.Add(new(U16(q), U16(q + 4), U16(q + 6), cropped ? (U16(q + 8), U16(q + 10), U16(q + 12), U16(q + 14)) : null));
                    q += cropped ? 16 : 8;
                }
                header = (time, U16(s), U16(s + 2), d[s + 9], list);
            }
            else if (type == 0x14 && e - s >= 2) // colours
            {
                // Copied, because events already hold the earlier one.
                var palette = palettes.TryGetValue(d[s], out var old) ? new Dictionary<int, (byte, byte, byte, byte)>(old) : [];
                for (var q = s + 2; q + 5 <= e; q += 5)
                {
                    double y = 1.164 * (d[q + 1] - 16), cr = d[q + 2] - 128, cb = d[q + 3] - 128;
                    static byte B(double v) => (byte)Math.Clamp(v, 0, 255);
                    palette[d[q]] = (B(y + 1.793 * cr), B(y - 0.213 * cb - 0.533 * cr), B(y + 2.112 * cb), d[q + 4]);
                }
                palettes[d[s]] = palette;
            }
            else if (type == 0x15 && e - s >= 4) // a bitmap, possibly in several pieces
            {
                if ((d[s + 3] & 0x80) != 0 && e - s >= 11) objects[U16(s)] = new(U16(s + 7), U16(s + 9), [.. d[(s + 11)..e]]);
                else if (objects.TryGetValue(U16(s), out var b)) b.Rle.AddRange(d[(s + 4)..e]);
            }
            else if (type == 0x80) Finish();
        }
    }

    void Finish()
    {
        if (header is not { } h) return;
        header = null;
        lock (events) events.Add(new(h.Start, h.W, h.H, h.Placements, new(objects), palettes.GetValueOrDefault(h.Palette) ?? []));
    }

    /// Everything that shows a picture.
    public IEnumerable<(int Index, double Start, double End)> Spans()
    {
        lock (events)
            return Enumerable.Range(0, events.Count).Where(i => events[i].Placements.Count > 0)
                .Select(i => (i, events[i].Start, End(i))).ToList();
    }

    double End(int i) => i + 1 < events.Count ? events[i + 1].Start : events[i].Start + 10;

    public int? Index(double time)
    {
        lock (events)
        {
            var i = events.FindLastIndex(e => e.Start <= time);
            return i < 0 || events[i].Placements.Count == 0 || time >= End(i) ? null : i;
        }
    }

    public string? Key(double time) => Index(time) is { } i ? $"picture {i}" : null;
    public SubtitleContent? Content(double time)
    {
        if (Index(time) is not { } i) return null;
        if (cached?.Index != i) cached = (i, Render(i));
        return cached.Value.Picture is { } p ? new PictureContent(p) : null;
    }

    static byte[] Pixels(Bitmap b)
    {
        var px = new byte[b.Width * b.Height];
        Array.Fill(px, (byte)0xFF);
        int i = 0, row = 0, x = 0;
        int Next() => i < b.Rle.Count ? b.Rle[i++] : 0;
        while (i < b.Rle.Count && row < b.Height)
        {
            int colour = Next(), count = 1;
            if (colour == 0)
            {
                var flags = Next();
                if (flags == 0) { row++; x = 0; continue; } // end of line
                count = (flags & 0x40) != 0 ? (flags & 0x3F) << 8 | Next() : flags & 0x3F;
                colour = (flags & 0x80) != 0 ? Next() : 0;
            }
            for (; count > 0 && x < b.Width; count--) px[row * b.Width + x++] = (byte)colour;
        }
        return px;
    }

    /// Paints the event on a video-sized canvas, then cuts away the empty space around it.
    public Picture? Render(int index)
    {
        Event ev;
        lock (events) ev = events[index];
        int w = ev.Width, h = ev.Height, x0 = w, x1 = -1, y0 = h, y1 = -1;
        var canvas = new byte[w * h * 4];
        foreach (var place in ev.Placements)
        {
            if (!ev.Objects.TryGetValue(place.Object, out var bitmap)) continue;
            var source = Pixels(bitmap);
            var crop = place.Crop ?? (0, 0, bitmap.Width, bitmap.Height);
            for (var y = 0; y < crop.H && y + crop.Y < bitmap.Height && y + place.Y < h; y++)
                for (var x = 0; x < crop.W && x + crop.X < bitmap.Width && x + place.X < w; x++)
                {
                    if (!ev.Palette.TryGetValue(source[(y + crop.Y) * bitmap.Width + x + crop.X], out var c) || c.A == 0) continue;
                    int px = x + place.X, py = y + place.Y, o = (py * w + px) * 4;
                    canvas[o] = (byte)(c.B * c.A / 255); canvas[o + 1] = (byte)(c.G * c.A / 255);
                    canvas[o + 2] = (byte)(c.R * c.A / 255); canvas[o + 3] = c.A;
                    x0 = Math.Min(x0, px); x1 = Math.Max(x1, px); y0 = Math.Min(y0, py); y1 = Math.Max(y1, py);
                }
        }
        if (x1 < x0) return null;
        int cw = x1 - x0 + 1, ch = y1 - y0 + 1;
        var cut = new byte[cw * ch * 4];
        for (var y = 0; y < ch; y++) Buffer.BlockCopy(canvas, ((y + y0) * w + x0) * 4, cut, y * cw * 4, cw * 4);
        return new(cw, ch, cut);
    }
}
