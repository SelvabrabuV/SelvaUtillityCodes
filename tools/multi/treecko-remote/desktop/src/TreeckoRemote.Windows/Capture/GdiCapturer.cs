using System.Diagnostics;
using System.Runtime.InteropServices;
using TreeckoRemote.Core.Display;
using TreeckoRemote.Windows.Native;

namespace TreeckoRemote.Windows.Capture;

/// <summary>
/// Fallback capture with GDI BitBlt into a top-down 32-bit DIB, plus the cursor drawn with
/// DrawIconEx. Slower than Desktop Duplication and has no change detection, so the caller
/// paces it with the target frame rate.
/// </summary>
public sealed unsafe class GdiCapturer : IScreenCapturer
{
    private readonly nint _memDc;
    private readonly nint _bitmap;
    private readonly nint _oldBitmap;
    private readonly nint _bits;
    private readonly int _width, _height;

    public GdiCapturer(MonitorInfo monitor)
    {
        DpiAwareness.EnsurePerMonitorV2();
        Monitor = monitor;
        _width = monitor.Width;
        _height = monitor.Height;
        nint screen = Win32.GetDC(0);
        try
        {
            _memDc = Win32.CreateCompatibleDC(screen);
            var bih = new BITMAPINFOHEADER
            {
                biSize = sizeof(BITMAPINFOHEADER),
                biWidth = _width,
                biHeight = -_height, // top-down
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0, // BI_RGB
            };
            _bitmap = Win32.CreateDIBSection(screen, &bih, 0, out _bits, 0, 0);
            if (_bitmap == 0 || _bits == 0) throw new CaptureException("CreateDIBSection failed.");
            _oldBitmap = Win32.SelectObject(_memDc, _bitmap);
        }
        finally { Win32.ReleaseDC(0, screen); }
        Frame = new CapturedFrame { Bgra = new byte[_width * _height * 4], Width = _width, Height = _height };
    }

    public string Method => "gdi";
    public MonitorInfo Monitor { get; }
    public CapturedFrame Frame { get; }

    public CaptureStatus Capture(int timeoutMs)
    {
        if (!DesktopState.IsInteractiveDesktopAvailable()) return CaptureStatus.Unavailable;
        nint screen = Win32.GetDC(0);
        if (screen == 0) return CaptureStatus.Unavailable;
        try
        {
            if (!Win32.BitBlt(_memDc, 0, 0, _width, _height, screen, Monitor.Left, Monitor.Top, Win32.SRCCOPY | Win32.CAPTUREBLT))
                return CaptureStatus.Unavailable;
        }
        finally { Win32.ReleaseDC(0, screen); }

        DrawCursor();
        Marshal.Copy(_bits, Frame.Bgra, 0, Frame.Bgra.Length);
        Frame.CapturedAtTicks = Stopwatch.GetTimestamp();
        return CaptureStatus.NewFrame;
    }

    private void DrawCursor()
    {
        var ci = new CURSORINFO { cbSize = sizeof(CURSORINFO) };
        if (!Win32.GetCursorInfo(&ci) || (ci.flags & Win32.CURSOR_SHOWING) == 0 || ci.hCursor == 0) return;
        // Approximate hotspot: standard arrow cursors have it at the top-left.
        int x = ci.ptScreenPos.X - Monitor.Left;
        int y = ci.ptScreenPos.Y - Monitor.Top;
        if (x < -64 || y < -64 || x > _width || y > _height) return;
        Win32.DrawIconEx(_memDc, x, y, ci.hCursor, 0, 0, 0, 0, Win32.DI_NORMAL);
    }

    public void Dispose()
    {
        Win32.SelectObject(_memDc, _oldBitmap);
        Win32.DeleteObject(_bitmap);
        Win32.DeleteDC(_memDc);
    }
}
