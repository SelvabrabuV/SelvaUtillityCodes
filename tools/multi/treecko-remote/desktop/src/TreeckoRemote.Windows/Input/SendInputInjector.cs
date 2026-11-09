using System.Runtime.InteropServices;
using TreeckoRemote.Core.Display;
using TreeckoRemote.Core.Input;
using TreeckoRemote.Windows.Native;

namespace TreeckoRemote.Windows.Input;

/// <summary>
/// Injects input with SendInput. Absolute moves use MOUSEEVENTF_VIRTUALDESK so a single
/// 0..65535 range covers every monitor, including ones at negative coordinates.
/// Windows blocks injection into elevated windows (UIPI) and the secure desktop; we do
/// not try to work around either.
/// </summary>
public sealed unsafe class SendInputInjector : IInputInjector
{
    private readonly IMonitorProvider _monitors;

    public SendInputInjector(IMonitorProvider monitors)
    {
        DpiAwareness.EnsurePerMonitorV2();
        _monitors = monitors;
    }

    /// <summary>Number of SendInput calls that Windows refused (UIPI, secure desktop).</summary>
    public long Blocked { get; private set; }

    public void MoveAbsolute(int desktopX, int desktopY)
    {
        var (ax, ay) = CoordinateMapper.DesktopToAbsolute(_monitors.GetVirtualScreen(), desktopX, desktopY);
        Mouse(ax, ay, 0, Win32.MOUSEEVENTF_MOVE | Win32.MOUSEEVENTF_ABSOLUTE | Win32.MOUSEEVENTF_VIRTUALDESK);
    }

    public void MoveRelative(int dx, int dy)
    {
        if (dx == 0 && dy == 0) return;
        Mouse(dx, dy, 0, Win32.MOUSEEVENTF_MOVE);
    }

    public void Button(MouseButton button, bool down)
    {
        uint flags = (button, down) switch
        {
            (MouseButton.Left, true) => Win32.MOUSEEVENTF_LEFTDOWN,
            (MouseButton.Left, false) => Win32.MOUSEEVENTF_LEFTUP,
            (MouseButton.Right, true) => Win32.MOUSEEVENTF_RIGHTDOWN,
            (MouseButton.Right, false) => Win32.MOUSEEVENTF_RIGHTUP,
            (MouseButton.Middle, true) => Win32.MOUSEEVENTF_MIDDLEDOWN,
            _ => Win32.MOUSEEVENTF_MIDDLEUP,
        };
        Mouse(0, 0, 0, flags);
    }

    public void Wheel(int deltaX, int deltaY)
    {
        if (deltaY != 0) Mouse(0, 0, deltaY, Win32.MOUSEEVENTF_WHEEL);
        if (deltaX != 0) Mouse(0, 0, deltaX, Win32.MOUSEEVENTF_HWHEEL);
    }

    public void Unicode(string text)
    {
        // Each UTF-16 unit (including both halves of a surrogate pair) becomes a down/up pair.
        var inputs = new INPUT[text.Length * 2];
        int i = 0;
        foreach (char c in text)
        {
            inputs[i++] = KeyInput(0, c, Win32.KEYEVENTF_UNICODE);
            inputs[i++] = KeyInput(0, c, Win32.KEYEVENTF_UNICODE | Win32.KEYEVENTF_KEYUP);
        }
        // Send in chunks so a long string does not monopolise the input queue.
        for (int offset = 0; offset < inputs.Length; offset += 64)
        {
            int count = Math.Min(64, inputs.Length - offset);
            Send(inputs.AsSpan(offset, count));
        }
    }

    public void Key(VirtualKey key, bool down)
    {
        uint flags = (key.Extended ? Win32.KEYEVENTF_EXTENDEDKEY : 0) | (down ? 0 : Win32.KEYEVENTF_KEYUP);
        Send([KeyInput(key.Code, 0, flags)]);
    }

    private void Mouse(int dx, int dy, int data, uint flags)
    {
        var input = new INPUT
        {
            type = Win32.INPUT_MOUSE,
            U = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags, dwExtraInfo = Win32.InjectedMarker } },
        };
        Send([input]);
    }

    private static INPUT KeyInput(ushort vk, ushort scan, uint flags) => new()
    {
        type = Win32.INPUT_KEYBOARD,
        U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags, dwExtraInfo = Win32.InjectedMarker } },
    };

    private void Send(ReadOnlySpan<INPUT> inputs)
    {
        fixed (INPUT* p = inputs)
        {
            uint sent = Win32.SendInput((uint)inputs.Length, p, Marshal.SizeOf<INPUT>());
            if (sent != inputs.Length) Blocked++;
        }
    }
}
