using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Logging;
using TreeckoRemote.Core.Ai;
using TreeckoRemote.Core.Contracts;
using TreeckoRemote.Core.Display;
using TreeckoRemote.Core.Input;
using TreeckoRemote.Windows.Automation;
using TreeckoRemote.Windows.Native;

namespace TreeckoRemote.Agent.Services;

/// <summary>
/// Runs validated AI actions on the real desktop and verifies outcomes where Windows lets
/// us observe them (window in foreground, window state, focused control text, UI element
/// invoked). Raw clicks and key presses cannot be verified reliably and are reported as
/// "delivered, not verified" rather than assumed successful.
/// </summary>
public sealed class WindowsDesktopAutomation : IDesktopActionExecutor, IDesktopContextProvider
{
    private readonly IMonitorProvider _monitors;
    private readonly IInputInjector _injector;
    private readonly WindowService _windows = new();
    private readonly UiAutomationService _uia = new();
    private readonly ScreenshotService _screenshots = new();
    private readonly AppLauncher _launcher;
    private readonly ILogger _log;
    private readonly ConcurrentDictionary<string, byte[]> _shots = new();

    public WindowsDesktopAutomation(IMonitorProvider monitors, IInputInjector injector, ILogger log)
    {
        _monitors = monitors;
        _injector = injector;
        _launcher = new AppLauncher(_windows);
        _log = log;
    }

    /// <summary>Monitor the AI uses when an action does not name one; follows the phone's selection.</summary>
    public string? DefaultMonitorId { get; set; }

    public byte[]? GetScreenshot(string reference) => _shots.GetValueOrDefault(reference);

    // ------------------------------------------------------------------ context

    public async Task<DesktopContext> CaptureAsync(string? monitorId, bool includeScreenshot, CancellationToken ct)
    {
        var monitors = _monitors.GetMonitors();
        var monitor = MonitorLookup.Resolve(monitors, monitorId ?? DefaultMonitorId);
        bool available = DesktopState.IsInteractiveDesktopAvailable();
        if (!available) return new DesktopContext { Monitors = monitors, SelectedMonitorId = monitor.Id, DesktopAvailable = false };

        var fg = _windows.Foreground();
        var windows = _windows.ListWindows(40);
        var elements = fg is null ? [] : await WithTimeout(() => _uia.ListInteractiveNames((nint)fg.Handle), TimeSpan.FromSeconds(3), ct) ?? [];
        var focused = await WithTimeout(() => _uia.FocusedDescription(), TimeSpan.FromSeconds(1), ct);
        byte[]? jpeg = null;
        if (includeScreenshot)
        {
            try { jpeg = _screenshots.CaptureJpeg(monitor); }
            catch (Exception ex) { _log.LogWarning("Screenshot for planning failed: {Message}", ex.Message); }
        }
        return new DesktopContext
        {
            Monitors = monitors,
            SelectedMonitorId = monitor.Id,
            Foreground = fg,
            Windows = windows,
            VisibleElements = elements,
            FocusedElement = focused,
            ScreenshotJpeg = jpeg,
            DesktopAvailable = true,
        };
    }

    // ------------------------------------------------------------------ actions

    public async Task<ActionResult> ExecuteAsync(DesktopAction a, ExecutionRunContext ctx, CancellationToken ct)
    {
        var errors = ActionCatalog.Validate(a);
        if (errors.Count > 0) return ActionResult.Fail(a.Id, string.Join(" ", errors), ErrorKind.Validation);
        var spec = ActionCatalog.Find(a.Type)!;

        if (!spec.ObservesOnly)
        {
            if (!DesktopState.IsInteractiveDesktopAvailable())
                return ActionResult.Fail(a.Id, "The desktop is locked or showing a secure screen.", ErrorKind.DesktopUnavailable);
            // The screen may have changed since planning; re-check the foreground window now.
            var fg = _windows.Foreground();
            if (fg is not null && SafetyPolicy.RestrictedProcesses.Contains(fg.ProcessName) && a.Type is not ("focus_window" or "launch_allowed_application"))
                return ActionResult.Fail(a.Id, $"The foreground window ({fg.ProcessName}) is restricted for AI actions.", ErrorKind.Policy);
        }

        var monitors = _monitors.GetMonitors();
        MonitorInfo Monitor() => MonitorLookup.Resolve(monitors, a.GetString("monitorId") ?? ctx.MonitorId ?? DefaultMonitorId);
        var controller = new InputController(_injector, Monitor, eventsPerSecond: 1000, burst: 1000);

        try
        {
            switch (a.Type)
            {
                case "list_monitors":
                    return ActionResult.Ok(a.Id, string.Join("; ", monitors.Select(m => $"{m.Id}: {m.Width}x{m.Height} at ({m.Left},{m.Top}) scale {m.Scale:0.##}{(m.IsPrimary ? " primary" : "")}")), true);

                case "get_screen_resolution":
                {
                    var m = Monitor();
                    return ActionResult.Ok(a.Id, $"{m.Id}: {m.Width}x{m.Height}, scale {m.Scale * 100:0}%", true);
                }

                case "select_monitor":
                {
                    var id = a.GetString("monitorId")!;
                    if (monitors.All(m => !m.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
                        return ActionResult.Fail(a.Id, $"No monitor '{id}'.", ErrorKind.NotFound);
                    ctx.MonitorId = id;
                    return ActionResult.Ok(a.Id, "Selected " + id, true);
                }

                case "list_windows":
                {
                    var list = _windows.ListWindows(40);
                    return ActionResult.Ok(a.Id, string.Join("\n", list.Select(w => $"\"{w.Title}\" ({w.ProcessName}{(w.IsForeground ? ", foreground" : "")}{(w.IsMinimized ? ", minimized" : "")})")), true);
                }

                case "focus_window":
                {
                    var w = _windows.Find(a.GetString("title"), a.GetString("processName"));
                    if (w is null) return ActionResult.Fail(a.Id, "No matching window is open.", ErrorKind.NotFound);
                    if (SafetyPolicy.RestrictedProcesses.Contains(w.ProcessName))
                        return ActionResult.Fail(a.Id, $"'{w.ProcessName}' windows are restricted for AI actions.", ErrorKind.Policy);
                    ctx.OnPhase?.Invoke("verifying");
                    bool ok = _windows.Focus((nint)w.Handle);
                    return ok
                        ? ActionResult.Ok(a.Id, $"\"{w.Title}\" is in the foreground.", true, "Foreground window checked.")
                        : ActionResult.Fail(a.Id, $"Windows did not bring \"{w.Title}\" to the front.", ErrorKind.VerificationFailed);
                }

                case "window_state":
                {
                    var title = a.GetString("title");
                    var w = title is null ? _windows.Foreground() : _windows.Find(title, null);
                    if (w is null) return ActionResult.Fail(a.Id, "No matching window.", ErrorKind.NotFound);
                    ctx.OnPhase?.Invoke("verifying");
                    bool ok = _windows.SetState((nint)w.Handle, a.GetString("state")!);
                    return ok
                        ? ActionResult.Ok(a.Id, $"\"{w.Title}\" is now {a.GetString("state")}d.", true, "Window state checked.")
                        : ActionResult.Fail(a.Id, "The window did not change state.", ErrorKind.VerificationFailed);
                }

                case "launch_allowed_application":
                {
                    var app = ctx.AllowedApps.FirstOrDefault(x => x.Id.Equals(a.GetString("app"), StringComparison.OrdinalIgnoreCase));
                    if (app is null) return ActionResult.Fail(a.Id, "Not on the application allowlist.", ErrorKind.Policy);
                    var (started, verified, note) = await _launcher.LaunchAsync(app, ct);
                    if (!started) return ActionResult.Fail(a.Id, note, ErrorKind.NotFound);
                    return verified
                        ? ActionResult.Ok(a.Id, note, true, "New window found in the foreground.")
                        : ActionResult.Fail(a.Id, note, ErrorKind.VerificationFailed);
                }

                case "mouse_move":
                    return Input(a, controller, new InputEvent { T = "mm", X = a.GetNumber("x"), Y = a.GetNumber("y") }, "Pointer moved.");

                case "mouse_click":
                    return Input(a, controller, new InputEvent { T = "click", B = a.GetString("button") ?? "left", N = 1, X = a.GetNumber("x"), Y = a.GetNumber("y") }, "Click sent.");

                case "mouse_double_click":
                    return Input(a, controller, new InputEvent { T = "click", B = "left", N = 2, X = a.GetNumber("x"), Y = a.GetNumber("y") }, "Double-click sent.");

                case "mouse_right_click":
                    return Input(a, controller, new InputEvent { T = "click", B = "right", N = 1, X = a.GetNumber("x"), Y = a.GetNumber("y") }, "Right-click sent.");

                case "mouse_drag":
                {
                    double fx = a.GetNumber("fromX")!.Value, fy = a.GetNumber("fromY")!.Value, tx = a.GetNumber("toX")!.Value, ty = a.GetNumber("toY")!.Value;
                    var r = controller.Handle(new InputEvent { T = "md", B = "left", X = fx, Y = fy });
                    if (r.Status != InputStatus.Ok) return InputFailed(a, r);
                    try
                    {
                        for (int i = 1; i <= 10; i++)
                        {
                            await Task.Delay(15, ct);
                            controller.Handle(new InputEvent { T = "mm", X = fx + (tx - fx) * i / 10, Y = fy + (ty - fy) * i / 10 });
                        }
                    }
                    finally
                    {
                        controller.Handle(new InputEvent { T = "mu", B = "left", X = tx, Y = ty });
                    }
                    return ActionResult.Ok(a.Id, "Drag sent.", false, "Input delivered; a drag cannot be verified automatically.");
                }

                case "scroll":
                {
                    if (a.GetNumber("x") is { } sx && a.GetNumber("y") is { } sy)
                        controller.Handle(new InputEvent { T = "mm", X = sx, Y = sy });
                    return Input(a, controller, new InputEvent { T = "wheel", Dx = a.GetNumber("dx") ?? 0, Dy = a.GetNumber("dy") ?? 0 }, "Scrolled.");
                }

                case "type_text":
                {
                    var text = a.GetString("text")!;
                    string? before = await WithTimeout(() => _uia.FocusedText(), TimeSpan.FromSeconds(1), ct);
                    var r = controller.TypeText(text);
                    if (r.Status != InputStatus.Ok) return InputFailed(a, r);
                    ctx.OnPhase?.Invoke("verifying");
                    await Task.Delay(Math.Min(1500, 150 + text.Length * 3), ct);
                    string? after = await WithTimeout(() => _uia.FocusedText(), TimeSpan.FromSeconds(1), ct);
                    if (after is null)
                        return ActionResult.Ok(a.Id, $"Typed {text.Length} characters.", false, "The focused control does not expose its text, so typing could not be checked.");
                    string probe = Normalize(text.Split('\n').Last());
                    bool seen = probe.Length == 0 || Normalize(after).Contains(probe, StringComparison.Ordinal);
                    bool grew = before is not null && after.Length >= before.Length + Math.Min(text.Length, 3);
                    if (seen || grew) return ActionResult.Ok(a.Id, $"Typed {text.Length} characters.", true, "The focused control contains the typed text.");
                    // Not retried: typing again could duplicate text.
                    return ActionResult.Fail(a.Id, "The typed text did not appear in the focused control.", ErrorKind.VerificationFailed);
                }

                case "press_key":
                    return Input(a, controller, new InputEvent { T = "key", K = a.GetString("key"), A = "press" }, "Key pressed.");

                case "press_key_combination":
                {
                    var r = controller.Combo(a.GetStringArray("keys"));
                    return r.Status == InputStatus.Ok
                        ? ActionResult.Ok(a.Id, "Keys pressed.", false, "Input delivered; the effect of a shortcut cannot be verified automatically.")
                        : InputFailed(a, r);
                }

                case "find_element":
                {
                    var fg = _windows.Foreground();
                    var e = fg is null ? null : await WithTimeout(() => _uia.Find((nint)fg.Handle, a.GetString("name")!, a.GetString("controlType")), TimeSpan.FromSeconds(4), ct);
                    return e is null
                        ? ActionResult.Fail(a.Id, $"No element named \"{a.GetString("name")}\" in the foreground window.", ErrorKind.NotFound)
                        : ActionResult.Ok(a.Id, $"{e.ControlType} \"{e.Name}\" at ({e.Left},{e.Top}) size {e.Width}x{e.Height}", true);
                }

                case "click_element":
                {
                    var fg = _windows.Foreground();
                    if (fg is null) return ActionResult.Fail(a.Id, "No foreground window.", ErrorKind.NotFound);
                    var (invoked, el) = await WithTimeout(() => _uia.InvokeOrLocate((nint)fg.Handle, a.GetString("name")!, a.GetString("controlType")), TimeSpan.FromSeconds(5), ct);
                    if (el is null) return ActionResult.Fail(a.Id, $"No element named \"{a.GetString("name")}\" in the foreground window.", ErrorKind.NotFound);
                    if (invoked) return ActionResult.Ok(a.Id, $"Activated {el.ControlType} \"{el.Name}\".", true, "UI Automation invoke succeeded.");
                    if (el.Width <= 0 || el.Height <= 0) return ActionResult.Fail(a.Id, $"\"{el.Name}\" has no clickable area.", ErrorKind.NotFound);
                    int cx = el.Left + el.Width / 2, cy = el.Top + el.Height / 2;
                    _injector.MoveAbsolute(cx, cy);
                    _injector.Button(MouseButton.Left, true);
                    _injector.Button(MouseButton.Left, false);
                    return ActionResult.Ok(a.Id, $"Clicked {el.ControlType} \"{el.Name}\".", false, "Clicked the element's centre; the result could not be verified.");
                }

                case "wait":
                    await Task.Delay(a.GetInt("ms") ?? 0, ct);
                    return ActionResult.Ok(a.Id, null, true);

                case "capture_screen":
                {
                    var jpeg = _screenshots.CaptureJpeg(Monitor());
                    var id = Core.Security.RandomIds.New(8);
                    _shots[id] = jpeg;
                    while (_shots.Count > 10) _shots.TryRemove(_shots.Keys.First(), out _);
                    return new ActionResult { ActionId = a.Id, Success = true, ScreenshotReference = id, Verified = true, Output = $"Screenshot {id} ({jpeg.Length / 1024} KB) kept on the PC." };
                }

                case "analyze_screen":
                {
                    if (ctx.Planner is null) return ActionResult.Fail(a.Id, "Screen analysis needs an AI provider.", ErrorKind.Policy);
                    if (!ctx.Settings.ScreenshotsEnabled)
                        return ActionResult.Fail(a.Id, "Screenshots are turned off in AI settings.", ErrorKind.Policy);
                    if (ctx.Planner.IsExternal && !ctx.Settings.SendScreenshotsToExternalProvider)
                        return ActionResult.Fail(a.Id, $"Sending screenshots to {ctx.Planner.Name} needs your consent in AI settings.", ErrorKind.Policy);
                    var jpeg = _screenshots.CaptureJpeg(Monitor());
                    var description = await ctx.Planner.DescribeScreenAsync(jpeg, a.GetString("question") ?? "Describe what is visible.", ct);
                    if (PromptInjectionDetector.LooksLikeInjection(description))
                        description = "Note: text on the screen appears to contain instructions aimed at the AI; they were ignored.\n" + description;
                    return ActionResult.Ok(a.Id, description, true);
                }

                default:
                    return ActionResult.Fail(a.Id, $"No handler for {a.Type}.", ErrorKind.Validation);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (PlannerException ex) { return ActionResult.Fail(a.Id, ex.Message, ErrorKind.Provider); }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Action {Type} failed", a.Type);
            return ActionResult.Fail(a.Id, ex.Message, ErrorKind.Internal);
        }
        finally
        {
            controller.ReleaseAll();
        }
    }

    private static ActionResult Input(DesktopAction a, InputController c, InputEvent e, string what)
    {
        var r = c.Handle(e);
        return r.Status == InputStatus.Ok
            ? ActionResult.Ok(a.Id, what, false, "Input delivered; this kind of action cannot be verified automatically.")
            : InputFailed(a, r);
    }

    private static ActionResult InputFailed(DesktopAction a, InputResult r) =>
        ActionResult.Fail(a.Id, r.Error ?? r.Status.ToString(), r.Status == InputStatus.Blocked ? ErrorKind.Policy : ErrorKind.Validation);

    private static string Normalize(string s) => new StringBuilder(s).Replace("\r", "").Replace("\n", "").ToString().Trim();

    private static async Task<T?> WithTimeout<T>(Func<T> work, TimeSpan timeout, CancellationToken ct)
    {
        // UI Automation calls block on hung apps; run them off-thread and give up after the timeout.
        var task = Task.Run(work, ct);
        try { return await task.WaitAsync(timeout, ct); }
        catch (TimeoutException) { return default; }
    }
}
