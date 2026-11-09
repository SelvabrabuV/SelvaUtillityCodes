using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TreeckoRemote.Core.Display;
using TreeckoRemote.Windows.Native;

namespace TreeckoRemote.Windows.Display;

/// <summary>
/// Enumerates monitors with EnumDisplayMonitors. Bounds are physical pixels in virtual
/// desktop coordinates (process is Per-Monitor-V2 aware), so negative origins and mixed
/// DPI layouts come through unchanged.
/// </summary>
public sealed unsafe class MonitorService : IMonitorProvider
{
    public MonitorService() => DpiAwareness.EnsurePerMonitorV2();

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var handles = new List<nint>();
        var gc = GCHandle.Alloc(handles);
        try
        {
            Win32.EnumDisplayMonitors(0, 0, &Collect, GCHandle.ToIntPtr(gc));
        }
        finally { gc.Free(); }

        var list = new List<MonitorInfo>();
        foreach (var h in handles)
        {
            var mi = new MONITORINFOEXW { cbSize = sizeof(MONITORINFOEXW) };
            if (!Win32.GetMonitorInfo(h, &mi)) continue;
            string device = new string(mi.szDevice);
            double scale = 1.0;
            if (Win32.GetDpiForMonitor(h, 0 /* MDT_EFFECTIVE_DPI */, out uint dpiX, out _) == 0 && dpiX > 0) scale = dpiX / 96.0;
            bool primary = (mi.dwFlags & Win32.MONITORINFOF_PRIMARY) != 0;
            var r = mi.rcMonitor;
            list.Add(new MonitorInfo(device, "", r.Left, r.Top, r.Width, r.Height, Math.Round(scale, 2), primary));
        }
        // Stable, friendly order: primary first, then left to right, top to bottom.
        list = list.OrderByDescending(m => m.IsPrimary).ThenBy(m => m.Left).ThenBy(m => m.Top).ToList();
        for (int i = 0; i < list.Count; i++)
        {
            var m = list[i];
            list[i] = m with { Name = $"Display {i + 1}{(m.IsPrimary ? " (primary)" : "")} · {m.Width}×{m.Height} · {m.Scale * 100:0}%" };
        }
        return list;
    }

    public VirtualScreen GetVirtualScreen()
    {
        int x = Win32.GetSystemMetrics(Win32.SM_XVIRTUALSCREEN);
        int y = Win32.GetSystemMetrics(Win32.SM_YVIRTUALSCREEN);
        int w = Win32.GetSystemMetrics(Win32.SM_CXVIRTUALSCREEN);
        int h = Win32.GetSystemMetrics(Win32.SM_CYVIRTUALSCREEN);
        return w > 0 && h > 0 ? new VirtualScreen(x, y, w, h) : VirtualScreen.FromMonitors(GetMonitors());
    }

    [UnmanagedCallersOnly]
    private static int Collect(nint hMonitor, nint hdc, RECT* rect, nint data)
    {
        var list = (List<nint>)GCHandle.FromIntPtr(data).Target!;
        list.Add(hMonitor);
        return 1;
    }
}
