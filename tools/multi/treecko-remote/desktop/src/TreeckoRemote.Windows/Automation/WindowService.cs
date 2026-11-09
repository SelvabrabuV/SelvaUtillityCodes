using System.Diagnostics;
using System.Runtime.InteropServices;
using TreeckoRemote.Core.Ai;
using TreeckoRemote.Windows.Native;

namespace TreeckoRemote.Windows.Automation;

/// <summary>Lists and controls top-level windows (what Alt+Tab would show).</summary>
public sealed unsafe class WindowService
{
    public IReadOnlyList<WindowSummary> ListWindows(int max = 60)
    {
        var handles = new List<nint>();
        var gc = GCHandle.Alloc(handles);
        try { Win32.EnumWindows(&Collect, GCHandle.ToIntPtr(gc)); }
        finally { gc.Free(); }

        nint fg = Win32.GetForegroundWindow();
        var result = new List<WindowSummary>();
        var processNames = new Dictionary<uint, string>();
        foreach (var h in handles)
        {
            if (!IsAltTabWindow(h)) continue;
            string title = GetTitle(h);
            if (title.Length == 0) continue;
            Win32.GetWindowThreadProcessId(h, out uint pid);
            if (!processNames.TryGetValue(pid, out var pname))
            {
                pname = ProcessName(pid);
                processNames[pid] = pname;
            }
            result.Add(new WindowSummary(h, title, pname, h == fg, Win32.IsIconic(h)));
            if (result.Count >= max) break;
        }
        return result;
    }

    public WindowSummary? Foreground()
    {
        nint h = Win32.GetForegroundWindow();
        if (h == 0) return null;
        Win32.GetWindowThreadProcessId(h, out uint pid);
        return new WindowSummary(h, GetTitle(h), ProcessName(pid), true, Win32.IsIconic(h));
    }

    /// <summary>Finds the best matching window: exact title, then title substring, then process name.</summary>
    public WindowSummary? Find(string? title, string? processName)
    {
        var windows = ListWindows(200);
        IEnumerable<WindowSummary> c = windows;
        if (!string.IsNullOrWhiteSpace(processName))
        {
            var p = processName.Replace(".exe", "", StringComparison.OrdinalIgnoreCase);
            c = c.Where(w => w.ProcessName.Equals(p, StringComparison.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrWhiteSpace(title))
        {
            var list = c.ToList();
            return list.FirstOrDefault(w => w.Title.Equals(title, StringComparison.OrdinalIgnoreCase))
                ?? list.FirstOrDefault(w => w.Title.Contains(title, StringComparison.OrdinalIgnoreCase))
                ?? (string.IsNullOrWhiteSpace(processName) ? null : list.FirstOrDefault());
        }
        return c.FirstOrDefault();
    }

    /// <summary>
    /// Brings a window to the foreground. Windows restricts SetForegroundWindow for background
    /// processes; attaching to the foreground thread's input is the documented way for a
    /// process that is handling user input (remote input counts) to pass focus on.
    /// </summary>
    public bool Focus(nint hwnd)
    {
        if (!Win32.IsWindow(hwnd)) return false;
        if (Win32.IsIconic(hwnd)) Win32.ShowWindow(hwnd, Win32.SW_RESTORE);
        if (Win32.GetForegroundWindow() == hwnd) return true;

        nint fg = Win32.GetForegroundWindow();
        uint fgThread = fg == 0 ? 0 : Win32.GetWindowThreadProcessId(fg, out _);
        uint me = Win32.GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != me && Win32.AttachThreadInput(me, fgThread, true);
        try
        {
            Win32.BringWindowToTop(hwnd);
            Win32.SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) Win32.AttachThreadInput(me, fgThread, false);
        }
        return WaitForForeground(hwnd, 1000);
    }

    public bool WaitForForeground(nint hwnd, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (Win32.GetForegroundWindow() == hwnd) return true;
            Thread.Sleep(30);
        }
        return Win32.GetForegroundWindow() == hwnd;
    }

    public bool SetState(nint hwnd, string state)
    {
        int cmd = state switch { "minimize" => Win32.SW_MINIMIZE, "maximize" => Win32.SW_MAXIMIZE, _ => Win32.SW_RESTORE };
        Win32.ShowWindow(hwnd, cmd);
        Thread.Sleep(150);
        return state switch
        {
            "minimize" => Win32.IsIconic(hwnd),
            "maximize" => Win32.IsZoomed(hwnd),
            _ => !Win32.IsIconic(hwnd) && !Win32.IsZoomed(hwnd),
        };
    }

    public static string GetTitle(nint h)
    {
        int len = Win32.GetWindowTextLength(h);
        if (len <= 0) return "";
        len = Math.Min(len, 512);
        char* buf = stackalloc char[len + 1];
        int n = Win32.GetWindowText(h, buf, len + 1);
        return new string(buf, 0, n);
    }

    public static string ProcessName(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch { return "unknown"; }
    }

    private static bool IsAltTabWindow(nint h)
    {
        if (!Win32.IsWindowVisible(h)) return false;
        if (Win32.GetWindow(h, Win32.GW_OWNER) != 0) return false;
        long ex = Win32.GetWindowLongPtr(h, Win32.GWL_EXSTYLE);
        if ((ex & Win32.WS_EX_TOOLWINDOW) != 0) return false;
        if (Win32.DwmGetWindowAttribute(h, Win32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        return true;
    }

    [UnmanagedCallersOnly]
    private static int Collect(nint hwnd, nint data)
    {
        ((List<nint>)GCHandle.FromIntPtr(data).Target!).Add(hwnd);
        return 1;
    }
}
