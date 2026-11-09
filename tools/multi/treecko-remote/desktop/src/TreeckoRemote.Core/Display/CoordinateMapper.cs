namespace TreeckoRemote.Core.Display;

/// <summary>
/// Maps between the coordinate spaces used in a session.
///
///   phone viewport  --(client: letterbox, zoom, pan, orientation)-->  normalized monitor (0..1)
///   normalized      --(NormalizedToDesktop)-->                         physical desktop pixel
///   desktop pixel   --(DesktopToAbsolute)-->                           SendInput 0..65535 over the virtual desktop
///
/// The client never sends phone pixels. It sends 0..1 within the streamed monitor,
/// so the agent does not need to know the phone's size, zoom, or orientation.
/// </summary>
public static class CoordinateMapper
{
    public static (int X, int Y) NormalizedToDesktop(MonitorInfo monitor, double nx, double ny)
    {
        nx = Clamp01(nx);
        ny = Clamp01(ny);
        int x = monitor.Left + (int)Math.Round(nx * (monitor.Width - 1));
        int y = monitor.Top + (int)Math.Round(ny * (monitor.Height - 1));
        return (x, y);
    }

    public static (double X, double Y) DesktopToNormalized(MonitorInfo monitor, int x, int y)
    {
        double nx = monitor.Width <= 1 ? 0 : (x - monitor.Left) / (double)(monitor.Width - 1);
        double ny = monitor.Height <= 1 ? 0 : (y - monitor.Top) / (double)(monitor.Height - 1);
        return (Clamp01(nx), Clamp01(ny));
    }

    /// <summary>
    /// Converts a physical desktop pixel to the 0..65535 range that SendInput expects
    /// with MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK. Uses (size - 1) so the last
    /// pixel maps to 65535, matching how Windows de-normalizes.
    /// </summary>
    public static (int X, int Y) DesktopToAbsolute(VirtualScreen screen, int x, int y)
    {
        int ax = screen.Width <= 1 ? 0 : (int)Math.Round((x - screen.Left) * 65535.0 / (screen.Width - 1));
        int ay = screen.Height <= 1 ? 0 : (int)Math.Round((y - screen.Top) * 65535.0 / (screen.Height - 1));
        return (Math.Clamp(ax, 0, 65535), Math.Clamp(ay, 0, 65535));
    }

    /// <summary>Inverse of DesktopToAbsolute, used by tests to prove the round trip.</summary>
    public static (int X, int Y) AbsoluteToDesktop(VirtualScreen screen, int ax, int ay)
    {
        int x = screen.Left + (int)Math.Round(ax * (screen.Width - 1) / 65535.0);
        int y = screen.Top + (int)Math.Round(ay * (screen.Height - 1) / 65535.0);
        return (x, y);
    }

    /// <summary>Maps a pixel in a scaled video frame back to a desktop pixel.</summary>
    public static (int X, int Y) FramePixelToDesktop(MonitorInfo monitor, int frameWidth, int frameHeight, double fx, double fy)
    {
        double nx = frameWidth <= 1 ? 0 : fx / (frameWidth - 1);
        double ny = frameHeight <= 1 ? 0 : fy / (frameHeight - 1);
        return NormalizedToDesktop(monitor, nx, ny);
    }

    private static double Clamp01(double v) => double.IsNaN(v) ? 0 : Math.Clamp(v, 0, 1);
}
