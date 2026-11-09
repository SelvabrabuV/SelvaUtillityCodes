using TreeckoRemote.Core.Contracts;
using TreeckoRemote.Core.Display;

namespace TreeckoRemote.Core.Input;

public enum MouseButton { Left, Right, Middle }

/// <summary>Low-level input sink. The Windows implementation calls SendInput.</summary>
public interface IInputInjector
{
    /// <summary>Moves the pointer to a physical virtual-desktop pixel.</summary>
    void MoveAbsolute(int desktopX, int desktopY);
    void MoveRelative(int dx, int dy);
    void Button(MouseButton button, bool down);
    /// <summary>Wheel deltas in WHEEL_DELTA units (120 = one notch). Positive Y scrolls up.</summary>
    void Wheel(int deltaX, int deltaY);
    void Unicode(string text);
    void Key(VirtualKey key, bool down);
}

public enum InputStatus { Ok, Invalid, RateLimited, Blocked }

public readonly record struct InputResult(InputStatus Status, string? Error = null)
{
    public static readonly InputResult Success = new(InputStatus.Ok);
    public static InputResult Bad(string error) => new(InputStatus.Invalid, error);
}

/// <summary>
/// Validates remote input events, rate-limits them, maps coordinates to the selected
/// monitor, and tracks held buttons and keys so they can be released on disconnect.
/// Thread-safe: the data channel and WebSocket may deliver events on different threads.
/// </summary>
public sealed class InputController
{
    public const int MaxTextLength = 1000;
    public const double MaxRelativeMove = 5000;
    public const double MaxWheelNotches = 50;

    private readonly IInputInjector _injector;
    private readonly Func<MonitorInfo> _monitor;
    private readonly TokenBucket _bucket;
    private readonly object _gate = new();
    private readonly HashSet<MouseButton> _heldButtons = new();
    private readonly Dictionary<ushort, VirtualKey> _heldKeys = new();

    public InputController(IInputInjector injector, Func<MonitorInfo> monitor, TimeProvider? time = null,
        int eventsPerSecond = 400, int burst = 800)
    {
        _injector = injector;
        _monitor = monitor;
        _bucket = new TokenBucket(burst, eventsPerSecond, time ?? TimeProvider.System);
    }

    public long Accepted { get; private set; }
    public long Rejected { get; private set; }

    public IReadOnlyCollection<MouseButton> HeldButtons { get { lock (_gate) return _heldButtons.ToArray(); } }
    public IReadOnlyCollection<ushort> HeldKeys { get { lock (_gate) return _heldKeys.Keys.ToArray(); } }

    public InputResult Handle(InputEvent? e)
    {
        if (e is null) return Count(InputResult.Bad("Empty event."));
        lock (_gate)
        {
            // Releasing is always allowed, even when rate limited.
            if (e.T != InputEventTypes.ReleaseAll && e.T != InputEventTypes.MouseUp && !_bucket.TryTake())
                return Count(new InputResult(InputStatus.RateLimited, "Too many input events."));
            try
            {
                return Count(Dispatch(e));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return Count(new InputResult(InputStatus.Invalid, "Input failed: " + ex.Message));
            }
        }
    }

    private InputResult Count(InputResult r)
    {
        if (r.Status == InputStatus.Ok) Accepted++; else Rejected++;
        return r;
    }

    private InputResult Dispatch(InputEvent e)
    {
        switch (e.T)
        {
            case InputEventTypes.MoveAbsolute:
                if (!TryPoint(e, required: true, out var p) || p is null) return InputResult.Bad("mm needs x and y between 0 and 1.");
                _injector.MoveAbsolute(p.Value.X, p.Value.Y);
                return InputResult.Success;

            case InputEventTypes.MoveRelative:
                if (!Finite(e.Dx, MaxRelativeMove) || !Finite(e.Dy, MaxRelativeMove)) return InputResult.Bad("mr needs finite dx and dy.");
                _injector.MoveRelative((int)Math.Round(e.Dx!.Value), (int)Math.Round(e.Dy!.Value));
                return InputResult.Success;

            case InputEventTypes.MouseDown:
            case InputEventTypes.MouseUp:
            {
                if (!TryButton(e.B, out var button)) return InputResult.Bad("Unknown mouse button.");
                if (!TryPoint(e, required: false, out var pt)) return InputResult.Bad("Coordinates must be between 0 and 1.");
                if (pt is { } at) _injector.MoveAbsolute(at.X, at.Y);
                bool down = e.T == InputEventTypes.MouseDown;
                if (down) _heldButtons.Add(button);
                else if (!_heldButtons.Remove(button)) { /* release anyway; harmless */ }
                _injector.Button(button, down);
                return InputResult.Success;
            }

            case InputEventTypes.Click:
            {
                if (!TryButton(e.B ?? "left", out var button)) return InputResult.Bad("Unknown mouse button.");
                int n = e.N ?? 1;
                if (n is < 1 or > 3) return InputResult.Bad("Click count must be 1 to 3.");
                if (!TryPoint(e, required: false, out var pt)) return InputResult.Bad("Coordinates must be between 0 and 1.");
                if (pt is { } at) _injector.MoveAbsolute(at.X, at.Y);
                for (int i = 0; i < n; i++)
                {
                    _injector.Button(button, true);
                    _injector.Button(button, false);
                }
                _heldButtons.Remove(button);
                return InputResult.Success;
            }

            case InputEventTypes.Wheel:
            {
                double dx = e.Dx ?? 0, dy = e.Dy ?? 0;
                if (!Finite(dx, MaxWheelNotches) || !Finite(dy, MaxWheelNotches)) return InputResult.Bad("Wheel delta out of range.");
                int wx = (int)Math.Round(dx * 120), wy = (int)Math.Round(dy * 120);
                if (wx == 0 && wy == 0) return InputResult.Success;
                _injector.Wheel(wx, wy);
                return InputResult.Success;
            }

            case InputEventTypes.Text:
                return TypeText(e.S);

            case InputEventTypes.Key:
            {
                if (!KeyMap.TryGet(e.K, out var key)) return InputResult.Bad("Unknown key.");
                switch (e.A ?? "press")
                {
                    case "down":
                        _heldKeys[key.Code] = key;
                        _injector.Key(key, true);
                        break;
                    case "up":
                        _heldKeys.Remove(key.Code);
                        _injector.Key(key, false);
                        break;
                    case "press":
                        _injector.Key(key, true);
                        _injector.Key(key, false);
                        break;
                    default:
                        return InputResult.Bad("Key action must be down, up, or press.");
                }
                return InputResult.Success;
            }

            case InputEventTypes.Combo:
                return Combo(e.Keys);

            case InputEventTypes.ReleaseAll:
                ReleaseAllLocked();
                return InputResult.Success;

            default:
                return InputResult.Bad("Unknown input type.");
        }
    }

    /// <summary>Types text. Newline and tab become Enter and Tab key presses.</summary>
    public InputResult TypeText(string? text)
    {
        lock (_gate)
        {
            if (string.IsNullOrEmpty(text)) return InputResult.Bad("Text is empty.");
            if (text.Length > MaxTextLength) return InputResult.Bad($"Text is longer than {MaxTextLength} characters.");
            var run = new System.Text.StringBuilder();
            void Flush() { if (run.Length > 0) { _injector.Unicode(run.ToString()); run.Clear(); } }
            foreach (char c in text.Replace("\r\n", "\n"))
            {
                if (c == '\n' || c == '\r') { Flush(); KeyMap.TryGet("Enter", out var k); _injector.Key(k, true); _injector.Key(k, false); }
                else if (c == '\t') { Flush(); KeyMap.TryGet("Tab", out var k); _injector.Key(k, true); _injector.Key(k, false); }
                else if (char.IsControl(c)) return InputResult.Bad("Text contains control characters.");
                else run.Append(c);
            }
            Flush();
            return InputResult.Success;
        }
    }

    public InputResult Combo(IReadOnlyList<string>? keys)
    {
        lock (_gate)
        {
            if (keys is null || keys.Count is < 1 or > 5) return InputResult.Bad("A combination needs 1 to 5 keys.");
            var resolved = new List<VirtualKey>();
            foreach (var name in keys)
            {
                if (!KeyMap.TryGet(name, out var k)) return InputResult.Bad($"Unknown key '{name}'.");
                resolved.Add(k);
            }
            var canonical = KeyMap.Canonical(keys);
            if (canonical is "ctrl+alt+delete")
                return new InputResult(InputStatus.Blocked, "Ctrl+Alt+Delete is a secure attention sequence and cannot be sent by an app.");

            // Modifiers first, then the rest; release in reverse order even if a send fails.
            var ordered = resolved.Where(k => k.IsModifier).Concat(resolved.Where(k => !k.IsModifier)).ToList();
            var pressed = new Stack<VirtualKey>();
            try
            {
                foreach (var k in ordered) { _injector.Key(k, true); pressed.Push(k); }
            }
            finally
            {
                while (pressed.Count > 0) _injector.Key(pressed.Pop(), false);
            }
            return InputResult.Success;
        }
    }

    /// <summary>Releases every button and key this controller pressed. Safe to call repeatedly.</summary>
    public void ReleaseAll()
    {
        lock (_gate) ReleaseAllLocked();
    }

    private void ReleaseAllLocked()
    {
        foreach (var b in _heldButtons.ToArray())
        {
            try { _injector.Button(b, false); } catch { /* keep releasing */ }
        }
        _heldButtons.Clear();
        foreach (var k in _heldKeys.Values.ToArray())
        {
            try { _injector.Key(k, false); } catch { /* keep releasing */ }
        }
        _heldKeys.Clear();
    }

    private bool TryPoint(InputEvent e, bool required, out (int X, int Y)? point)
    {
        point = null;
        if (e.X is null && e.Y is null) return !required;
        if (e.X is not { } x || e.Y is not { } y) return false;
        if (!double.IsFinite(x) || !double.IsFinite(y)) return false;
        // Allow a small tolerance for rounding at the edges, then clamp.
        if (x < -0.01 || x > 1.01 || y < -0.01 || y > 1.01) return false;
        point = CoordinateMapper.NormalizedToDesktop(_monitor(), x, y);
        return true;
    }

    private static bool TryButton(string? name, out MouseButton button)
    {
        button = MouseButton.Left;
        switch (name?.ToLowerInvariant())
        {
            case "left": button = MouseButton.Left; return true;
            case "right": button = MouseButton.Right; return true;
            case "middle": button = MouseButton.Middle; return true;
            default: return false;
        }
    }

    private static bool Finite(double? v, double max) => v is { } d && double.IsFinite(d) && Math.Abs(d) <= max;
}

/// <summary>Simple token bucket. Not thread-safe on its own; callers lock.</summary>
public sealed class TokenBucket
{
    private readonly double _capacity;
    private readonly double _ratePerSecond;
    private readonly TimeProvider _time;
    private double _tokens;
    private long _last;

    public TokenBucket(double capacity, double ratePerSecond, TimeProvider time)
    {
        _capacity = capacity;
        _ratePerSecond = ratePerSecond;
        _time = time;
        _tokens = capacity;
        _last = time.GetTimestamp();
    }

    public bool TryTake(double cost = 1)
    {
        long now = _time.GetTimestamp();
        double elapsed = _time.GetElapsedTime(_last, now).TotalSeconds;
        _last = now;
        _tokens = Math.Min(_capacity, _tokens + elapsed * _ratePerSecond);
        if (_tokens < cost) return false;
        _tokens -= cost;
        return true;
    }
}
