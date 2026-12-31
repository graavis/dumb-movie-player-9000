using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace DumbMoviePlayer;

/// A subtitle track inside a movie file. Source is null for a kind we cannot show.
public sealed record SubtitleTrack(string Language, string Title, bool IsDefault, ISubtitleSource? Source);

/// Finds the subtitle tracks in .mkv/.webm and .mp4/.mov files. The file is only ever read, and only the
/// subtitles are: everything else is skipped over. Tracks are announced at once, then fill up as reading goes on.
public static class SubtitleTracks
{
    /// Blocks; call it off the main thread. `found` is called once, before any subtitle is read.
    public static void Read(string path, Action<List<SubtitleTrack>> found, CancellationToken stop)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        var start = new byte[12];
        var length = file.ReadAtLeast(start, 12, false);
        file.Position = 0;
        if (length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(start) == 0x1A45DFA3) new Matroska(file, found, stop).Read();
        else if (length >= 8 && Encoding.ASCII.GetString(start, 4, 4) is "ftyp" or "moov" or "mdat" or "free" or "wide" or "skip") Mp4.Read(file, found, stop);
        else found([]);
    }
}

sealed class Matroska(FileStream file, Action<List<SubtitleTrack>> found, CancellationToken stop)
{
    sealed class Track
    {
        public long Number, Type, Default = 1;
        public string Codec = "", Language = "eng", Title = "";
        public string? Bcp47;
        public long Compression = -1; // 0 zlib, 3 the same few bytes cut from the start of every block
        public byte[] Header = [];
        public bool Unreadable;
        public ISubtitleSource? Source;
    }

    const long Unknown = -1;
    readonly Dictionary<long, Track> tracks = [];
    double scale = 1_000_000 / 1e9;
    long cluster;
    bool announced;

    public void Read() { Walk(file.Length, 0); Announce([]); }

    /// An element's id or size. Sizes lose their length marker; all ones means unknown.
    long Number(bool keepMarker)
    {
        var first = file.ReadByte();
        if (first <= 0) return first < 0 ? throw new EndOfStreamException() : throw new InvalidDataException();
        int bytes = System.Numerics.BitOperations.LeadingZeroCount((uint)first) - 23;
        long value = keepMarker ? first : first & ((1 << (8 - bytes)) - 1);
        var ones = value == (1 << (8 - bytes)) - 1;
        for (var i = 1; i < bytes; i++) { var b = file.ReadByte(); ones &= b == 0xFF; value = value << 8 | (long)(byte)b; }
        return ones && !keepMarker ? Unknown : value;
    }

    byte[] Bytes(long size)
    {
        if (size > 64 << 20) throw new InvalidDataException();
        var b = new byte[size]; file.ReadExactly(b); return b;
    }
    long UInt(long size) { long v = 0; foreach (var b in Bytes(size)) v = v << 8 | b; return v; }
    string Text(long size) => Encoding.UTF8.GetString(Bytes(size)).TrimEnd('\0');

    void Walk(long end, long parent, Track? track = null, List<(byte[] Data, long Duration)>? group = null)
    {
        while (file.Position < end)
        {
            stop.ThrowIfCancellationRequested();
            long id, size;
            try { id = Number(true); size = Number(false); }
            catch (Exception e) when (e is EndOfStreamException or InvalidDataException) { file.Position = end; return; } // cut off or damaged
            // Streamed files leave out the size of segments and clusters; their children then just follow.
            var next = size == Unknown ? end : Math.Min(end, file.Position + size);
            switch (id)
            {
                case 0x18538067 or 0x1549A966 or 0x1F43B675: Walk(next, id); if (size == Unknown) continue; break; // segment, info, cluster
                case 0x1654AE6B: Walk(next, id); Announce([.. tracks.Values]); break;
                case 0xAE when parent == 0x1654AE6B:
                    var t = new Track(); Walk(next, id, t);
                    if (t.Type == 0x11) { t.Source = Source(t); tracks[t.Number] = t; }
                    break;
                case 0x6D80 or 0x6240 or 0x5034 when track != null: // how blocks are packed
                    if (id == 0x5034) track.Compression = 0;
                    Walk(next, id, track); break;
                case 0x2AD7B1: scale = UInt(size) / 1e9; break;
                case 0xE7: cluster = UInt(size); break;
                case 0xD7 when track != null: track.Number = UInt(size); break;
                case 0x83 when track != null: track.Type = UInt(size); break;
                case 0x88 when track != null: track.Default = UInt(size); break;
                case 0x86 when track != null: track.Codec = Text(size); break;
                case 0x22B59C when track != null: track.Language = Text(size); break;
                case 0x22B59D when track != null: track.Bcp47 = Text(size); break;
                case 0x536E when track != null: track.Title = Text(size); break;
                case 0x4254 when track != null: track.Compression = UInt(size); break;
                case 0x4255 when track != null: track.Header = Bytes(size); break;
                case 0x5035 when track != null: track.Unreadable = true; break; // encrypted
                case 0xA3: Block(size, null); break;
                case 0xA0:
                    var parts = new List<(byte[], long)>(); Walk(next, id, null, parts);
                    var body = parts.Find(p => p.Item1.Length > 0).Item1;
                    var duration = parts.Find(p => p.Item1.Length == 0);
                    if (body != null) Block(body, parts.Exists(p => p.Item1.Length == 0) ? duration.Item2 : null);
                    break;
                case 0xA1 when group != null: if (Peek(size)) group.Add((Bytes(size), 0)); break;
                case 0x9B when group != null: group.Add(([], UInt(size))); break;
            }
            file.Position = next;
        }
    }

    /// Whether the block here belongs to a subtitle track, without reading all of a video frame.
    bool Peek(long size)
    {
        var at = file.Position;
        var ours = size > 4 && tracks.TryGetValue(Number(false), out var t) && t.Source != null;
        file.Position = at;
        return ours;
    }

    void Block(long size, long? duration) { if (Peek(size)) Block(Bytes(size), duration); }

    void Block(byte[] b, long? duration)
    {
        var n = System.Numerics.BitOperations.LeadingZeroCount((uint)b[0]) - 23;
        long number = b[0] & ((1 << (8 - n)) - 1);
        for (var i = 1; i < n; i++) number = number << 8 | b[i];
        if (!tracks.TryGetValue(number, out var t) || b.Length < n + 3) return;
        var start = (cluster + BinaryPrimitives.ReadInt16BigEndian(b.AsSpan(n))) * scale;
        var data = b[(n + 3)..];
        if (t.Compression == 3) data = [.. t.Header, .. data];
        if (t.Compression == 0)
        {
            using var z = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
            var all = new MemoryStream();
            try { z.CopyTo(all); } catch (InvalidDataException) { return; }
            data = all.ToArray();
        }
        if (t.Source is PictureSubtitles pictures) pictures.Add(start, data);
        if (t.Source is TextSubtitles text)
        {
            var s = Encoding.UTF8.GetString(data);
            text.Add(start, duration is > 0 ? start + duration * scale : null, t.Codec is "S_TEXT/ASS" or "S_TEXT/SSA" or "S_ASS" or "S_SSA" ? TextSubtitles.FromAss(s) : s);
        }
    }

    static ISubtitleSource? Source(Track t) => t.Unreadable || t.Compression is 1 or 2 ? null : t.Codec switch
    {
        "S_TEXT/UTF8" or "S_TEXT/ASCII" or "S_TEXT/ASS" or "S_TEXT/SSA" or "S_ASS" or "S_SSA" or "S_TEXT/WEBVTT" => new TextSubtitles(),
        "S_HDMV/PGS" => new PictureSubtitles(),
        _ => null,
    };

    void Announce(List<Track> all)
    {
        if (announced) return;
        announced = true;
        found([.. all.Select(t => new SubtitleTrack(t.Bcp47 ?? t.Language, t.Title, t.Default == 1, t.Source))]);
    }
}

/// Only what is needed for the plain text tracks an .mp4 can have.
static class Mp4
{
    static IEnumerable<(string Type, int Start, int End)> Boxes(byte[] d, int p, int end)
    {
        while (p + 8 <= end)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(p)); var head = 8;
            if (size == 1 && p + 16 <= end) { size = BinaryPrimitives.ReadInt64BigEndian(d.AsSpan(p + 8)); head = 16; }
            if (size == 0) size = end - p;
            if (size < head || p + size > end) yield break;
            yield return (Encoding.Latin1.GetString(d, p + 4, 4), p + head, (int)(p + size));
            p += (int)size;
        }
    }

    public static void Read(FileStream file, Action<List<SubtitleTrack>> found, CancellationToken stop)
    {
        byte[]? moov = null;
        var h = new byte[16];
        while (moov == null && file.Position + 8 <= file.Length)
        {
            var at = file.Position;
            file.ReadExactly(h, 0, 8);
            long size = BinaryPrimitives.ReadUInt32BigEndian(h), head = 8;
            if (size == 1) { file.ReadExactly(h, 8, 8); size = BinaryPrimitives.ReadInt64BigEndian(h.AsSpan(8)); head = 16; }
            if (size == 0) size = file.Length - at;
            if (size < head) break;
            if (Encoding.Latin1.GetString(h, 4, 4) == "moov" && size < 256 << 20 && at + size <= file.Length) file.ReadExactly(moov = new byte[size - head]);
            file.Position = at + size;
        }
        if (moov == null) { found([]); return; }

        var tracks = new List<SubtitleTrack>();
        var work = new List<(TextSubtitles, Dictionary<string, (int, int)>, double)>();
        foreach (var trak in Boxes(moov, 0, moov.Length).Where(b => b.Type == "trak"))
        {
            var all = new Dictionary<string, (int Start, int End)>();
            void Collect(int s, int e)
            {
                foreach (var b in Boxes(moov, s, e))
                {
                    all.TryAdd(b.Type, (b.Start, b.End));
                    if (b.Type is "mdia" or "minf" or "stbl") Collect(b.Start, b.End);
                }
            }
            Collect(trak.Start, trak.End);
            if (!all.TryGetValue("hdlr", out var hdlr) || !all.TryGetValue("mdhd", out var mdhd) || !all.TryGetValue("stsd", out var stsd)) continue;
            if (Encoding.Latin1.GetString(moov, hdlr.Start + 8, 4) is not ("sbtl" or "text" or "subt" or "subp" or "clcp")) continue;
            var wide = moov[mdhd.Start] == 1;
            var rate = BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(mdhd.Start + (wide ? 20 : 12)));
            var code = BinaryPrimitives.ReadUInt16BigEndian(moov.AsSpan(mdhd.Start + (wide ? 32 : 20)));
            var language = new string([(char)((code >> 10 & 31) + 96), (char)((code >> 5 & 31) + 96), (char)((code & 31) + 96)]);
            var enabled = all.TryGetValue("tkhd", out var tkhd) && (moov[tkhd.Start + 3] & 1) == 1;
            var text = Encoding.Latin1.GetString(moov, stsd.Start + 12, 4) is "tx3g" or "text" ? new TextSubtitles() : null;
            tracks.Add(new(language, "", enabled, text));
            if (text != null && rate > 0) work.Add((text, all, rate));
        }
        found(tracks);

        foreach (var (text, all, rate) in work)
        {
            int U32(string box, int i) => (int)BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(all[box].Item1 + i));
            var offsets = all.ContainsKey("co64") ? "co64" : "stco";
            if (!all.ContainsKey("stts") || !all.ContainsKey("stsc") || !all.ContainsKey("stsz") || !all.ContainsKey(offsets)) continue;
            int sample = 0, samples = U32("stsz", 8), fixedSize = U32("stsz", 4), run = 0, left = U32("stts", 4) > 0 ? U32("stts", 8) : 0, rule = 0;
            long clock = 0;
            for (var chunk = 0; chunk < U32(offsets, 4); chunk++)
            {
                while (rule + 1 < U32("stsc", 4) && U32("stsc", 8 + 12 * (rule + 1)) <= chunk + 1) rule++;
                var at = offsets == "co64" ? BinaryPrimitives.ReadInt64BigEndian(moov.AsSpan(all[offsets].Item1 + 8 + 8 * chunk)) : (uint)U32(offsets, 8 + 4 * chunk);
                for (var n = U32("stsc", 12 + 12 * rule); n > 0 && sample < samples; n--, sample++)
                {
                    stop.ThrowIfCancellationRequested();
                    while (left == 0 && run + 1 < U32("stts", 4)) left = U32("stts", 8 + 8 * ++run);
                    var ticks = U32("stts", 12 + 8 * run); left--;
                    var size = fixedSize != 0 ? fixedSize : U32("stsz", 12 + 4 * sample);
                    if (size > 2 && size < 1 << 20)
                    {
                        var b = new byte[size]; file.Position = at; file.ReadExactly(b);
                        var length = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(b), size - 2);
                        text.Add(clock / rate, (clock + ticks) / rate, TextSubtitles.Decode(b[2..(2 + length)]));
                    }
                    at += size; clock += ticks;
                }
            }
        }
    }
}
