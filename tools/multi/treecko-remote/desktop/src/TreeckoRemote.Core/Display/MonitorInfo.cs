namespace TreeckoRemote.Core.Display;

/// <summary>
/// One display. Bounds are physical pixels in virtual-desktop coordinates
/// (the agent runs Per-Monitor-V2 DPI aware, so Windows reports physical pixels).
/// Left/Top can be negative for monitors placed left of or above the primary.
/// </summary>
public sealed record MonitorInfo(
    string Id,
    string Name,
    int Left,
    int Top,
    int Width,
    int Height,
    double Scale,
    bool IsPrimary)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
}

/// <summary>Bounding box of all monitors (SM_XVIRTUALSCREEN etc.).</summary>
public readonly record struct VirtualScreen(int Left, int Top, int Width, int Height)
{
    public static VirtualScreen FromMonitors(IEnumerable<MonitorInfo> monitors)
    {
        var list = monitors.ToList();
        if (list.Count == 0) return new VirtualScreen(0, 0, 1, 1);
        int l = list.Min(m => m.Left), t = list.Min(m => m.Top);
        int r = list.Max(m => m.Right), b = list.Max(m => m.Bottom);
        return new VirtualScreen(l, t, r - l, b - t);
    }
}

public interface IMonitorProvider
{
    IReadOnlyList<MonitorInfo> GetMonitors();
    VirtualScreen GetVirtualScreen();
}

public static class MonitorLookup
{
    public static MonitorInfo Resolve(IReadOnlyList<MonitorInfo> monitors, string? id)
    {
        if (monitors.Count == 0) throw new InvalidOperationException("No displays are attached.");
        if (!string.IsNullOrEmpty(id))
        {
            var match = monitors.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }
        return monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
    }
}
