using TreeckoRemote.Core.Display;

namespace TreeckoRemote.Windows.Capture;

public enum CaptureStatus
{
    /// <summary>A new image (or a pointer change) is in the frame buffer.</summary>
    NewFrame,
    /// <summary>Nothing changed within the timeout. The previous frame is still valid.</summary>
    NoChange,
    /// <summary>Mode change, desktop switch, or device loss. Recreate the capturer.</summary>
    AccessLost,
    /// <summary>Capture is not possible right now (secure desktop, lock screen, no session).</summary>
    Unavailable,
}

/// <summary>
/// A captured desktop image in BGRA, top-down. The buffer belongs to the capturer and is
/// overwritten by the next capture, so consumers must convert it before capturing again.
/// </summary>
public sealed class CapturedFrame
{
    public required byte[] Bgra { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public int Stride => Width * 4;
    public long CapturedAtTicks { get; set; }
}

public interface IScreenCapturer : IDisposable
{
    /// <summary>"desktop-duplication" or "gdi".</summary>
    string Method { get; }
    MonitorInfo Monitor { get; }
    CapturedFrame Frame { get; }
    CaptureStatus Capture(int timeoutMs);
}

public sealed class CaptureException(string message, Exception? inner = null) : Exception(message, inner);

public static class ScreenCapturerFactory
{
    /// <summary>
    /// Desktop Duplication first: GPU-backed, change-driven, low CPU. GDI BitBlt is the
    /// fallback for sessions where duplication is not available (some RDP sessions,
    /// hybrid-GPU laptops where the output belongs to another adapter, basic display driver).
    /// </summary>
    public static IScreenCapturer Create(MonitorInfo monitor, bool allowDuplication = true)
    {
        if (allowDuplication)
        {
            try { return new DesktopDuplicationCapturer(monitor); }
            catch (Exception) { /* fall through to GDI */ }
        }
        return new GdiCapturer(monitor);
    }
}
