using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LibVLCSharp.Shared;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace DumbMoviePlayer;

/// The tiny movie. VLC paints into memory instead of a window of its own, so that the movie can be squashed freely
/// and the controls can lie on top of it. It is small enough for that to cost next to nothing.
public sealed unsafe class VideoView : Image
{
    const int Widest = 1280;
    readonly Lock gate = new();
    WriteableBitmap? bitmap;
    nint canvas; // where VLC paints
    byte[] frame = []; // the last finished picture
    int width, height;
    bool queued;
    // VLC keeps only pointers to these.
    readonly MediaPlayer.LibVLCVideoFormatCb format;
    readonly MediaPlayer.LibVLCVideoCleanupCb cleanup;
    readonly MediaPlayer.LibVLCVideoLockCb hold;
    readonly MediaPlayer.LibVLCVideoDisplayCb show;

    public VideoView(MediaPlayer player)
    {
        Stretch = Stretch.Fill; // the window gives it the shape it should have
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        format = Format; cleanup = Cleanup; hold = Hold; show = Show;
        player.SetVideoFormatCallbacks(format, cleanup);
        player.SetVideoCallbacks(hold, null, show);
    }

    uint Format(ref nint opaque, nint chroma, ref uint w, ref uint h, ref uint pitch, ref uint lines)
    {
        Marshal.Copy("RV32"u8.ToArray(), 0, chroma, 4);
        if (w > Widest) (w, h) = (Widest, Math.Max(2, (uint)((long)h * Widest / w)));
        w = (w + 15) & ~15u;
        lock (gate)
        {
            (width, height) = ((int)w, (int)h);
            pitch = w * 4; lines = h;
            canvas = (nint)NativeMemory.AlignedAlloc((nuint)((height + 2) * width * 4 + 64), 64); // VLC writes in big aligned steps
            frame = new byte[height * width * 4];
        }
        return 1;
    }
    void Cleanup(ref nint opaque) { lock (gate) { NativeMemory.AlignedFree((void*)canvas); canvas = 0; } }
    nint Hold(nint opaque, nint planes) { Marshal.WriteIntPtr(planes, canvas); return 0; }

    void Show(nint opaque, nint picture)
    {
        lock (gate)
        {
            if (canvas == 0) return;
            Marshal.Copy(canvas, frame, 0, frame.Length);
            if (queued) return;
            queued = true;
        }
        Dispatcher.BeginInvoke(Paint);
    }

    void Paint()
    {
        lock (gate)
        {
            queued = false;
            if (bitmap?.PixelWidth != width || bitmap?.PixelHeight != height)
                Source = bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
            bitmap.WritePixels(new Int32Rect(0, 0, width, height), frame, width * 4, 0);
        }
    }

    public void Clear() { bitmap = null; Source = null; }

    /// The red, green and blue at a point from 0 to 1, for tests.
    public (byte R, byte G, byte B) Sample(double x, double y)
    {
        lock (gate)
        {
            if (frame.Length == 0) return default;
            var o = ((int)(y * (height - 1)) * width + (int)(x * (width - 1))) * 4;
            return (frame[o + 2], frame[o + 1], frame[o]);
        }
    }
}
