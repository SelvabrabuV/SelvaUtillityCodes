using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using TreeckoRemote.Core.Display;
using TreeckoRemote.Windows.Capture;

namespace TreeckoRemote.Windows.Automation;

/// <summary>Single still captures for AI screen understanding, encoded as JPEG and downscaled.</summary>
public sealed class ScreenshotService
{
    /// <summary>Captures a monitor and returns a JPEG no wider than <paramref name="maxWidth"/>.</summary>
    public byte[] CaptureJpeg(MonitorInfo monitor, int maxWidth = 1280, long quality = 70)
    {
        // GDI capture is fine for a still image and never fights the live stream's duplication.
        using var cap = new GdiCapturer(monitor);
        if (cap.Capture(0) != CaptureStatus.NewFrame) throw new CaptureException("The desktop is not available for capture (locked or secure desktop).");
        return EncodeJpeg(cap.Frame.Bgra, cap.Frame.Width, cap.Frame.Height, maxWidth, quality);
    }

    public static byte[] EncodeJpeg(byte[] bgra, int width, int height, int maxWidth, long quality)
    {
        var handle = GCHandle.Alloc(bgra, GCHandleType.Pinned);
        try
        {
            using var full = new Bitmap(width, height, width * 4, PixelFormat.Format32bppRgb, handle.AddrOfPinnedObject());
            double scale = Math.Min(1.0, maxWidth / (double)width);
            int w = Math.Max(1, (int)(width * scale)), h = Math.Max(1, (int)(height * scale));
            using var scaled = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(scaled))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                g.DrawImage(full, 0, 0, w, h);
            }
            var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var ps = new EncoderParameters(1);
            ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
            using var ms = new MemoryStream();
            scaled.Save(ms, codec, ps);
            return ms.ToArray();
        }
        finally { handle.Free(); }
    }
}
