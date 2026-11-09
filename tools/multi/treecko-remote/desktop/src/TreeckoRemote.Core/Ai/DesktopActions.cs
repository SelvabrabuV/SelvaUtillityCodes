using System.Text.Json;
using System.Text.Json.Serialization;
using TreeckoRemote.Core.Contracts;
using TreeckoRemote.Core.Input;

namespace TreeckoRemote.Core.Ai;

/// <summary>One structured action proposed by a planner (LLM, rule-based, or Treecko manual mode).</summary>
public sealed class DesktopAction
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public Dictionary<string, JsonElement> Parameters { get; set; } = new();

    public string? GetString(string name) =>
        Parameters.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public double? GetNumber(string name) =>
        Parameters.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    public int? GetInt(string name) => GetNumber(name) is { } d ? (int)Math.Round(d) : null;

    public bool? GetBool(string name) =>
        Parameters.TryGetValue(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    public string[]? GetStringArray(string name) =>
        Parameters.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToArray()
            : null;

    public static DesktopAction Create(string type, object? parameters = null, string? id = null)
    {
        var json = JsonSerializer.SerializeToElement(parameters ?? new { }, JsonDefaults.Options);
        var dict = new Dictionary<string, JsonElement>();
        foreach (var p in json.EnumerateObject()) dict[p.Name] = p.Value.Clone();
        return new DesktopAction { Id = id ?? Security.RandomIds.New(6), Type = type, Parameters = dict };
    }
}

public sealed class ActionResult
{
    public string ActionId { get; set; } = "";
    public bool Success { get; set; }
    public string? Error { get; set; }
    public ErrorKind? ErrorKind { get; set; }
    public string? ScreenshotReference { get; set; }
    public long DurationMs { get; set; }
    /// <summary>True when the outcome was checked (window state, UI Automation, screenshot), false when it could not be.</summary>
    public bool Verified { get; set; }
    public string? VerificationNote { get; set; }
    /// <summary>Short, already-sanitized output (for example a window list or screen description).</summary>
    public string? Output { get; set; }

    public static ActionResult Ok(string id, string? output = null, bool verified = false, string? note = null) =>
        new() { ActionId = id, Success = true, Output = output, Verified = verified, VerificationNote = note };

    public static ActionResult Fail(string id, string error, ErrorKind kind) =>
        new() { ActionId = id, Success = false, Error = error, ErrorKind = kind };
}

[JsonConverter(typeof(JsonStringEnumConverter<ErrorKind>))]
public enum ErrorKind
{
    /// <summary>Bad parameters or unknown action. Retrying will not help.</summary>
    Validation,
    /// <summary>Blocked by the safety policy.</summary>
    Policy,
    /// <summary>Target not found (window, element, application). Retry may help.</summary>
    NotFound,
    /// <summary>Action ran but verification failed. Retry may help.</summary>
    VerificationFailed,
    Timeout,
    Cancelled,
    /// <summary>The desktop is locked or on the secure desktop.</summary>
    DesktopUnavailable,
    Provider,
    Internal,
}

public enum ParamKind { String, Integer, Number, Boolean, StringArray }

public sealed record ParamSpec(string Name, ParamKind Kind, bool Required = false, double? Min = null, double? Max = null, int? MaxLength = null, string[]? Allowed = null, string Description = "");

public sealed record ActionSpec(string Type, string Description, IReadOnlyList<ParamSpec> Parameters, bool ObservesOnly = false);

/// <summary>
/// The fixed set of desktop actions an AI plan may contain. Each action has a strict
/// parameter schema; unknown parameters are rejected. There is no shell, script, file,
/// registry, or clipboard-read action.
/// </summary>
public static class ActionCatalog
{
    private static ParamSpec Coord(string n, bool req = true) => new(n, ParamKind.Number, req, 0, 1, Description: "0..1 across the monitor");
    private static readonly ParamSpec MonitorParam = new("monitorId", ParamKind.String, MaxLength: 64, Description: "monitor id; default is the selected monitor");
    private static readonly ParamSpec ButtonParam = new("button", ParamKind.String, Allowed: ["left", "right", "middle"]);

    public static readonly IReadOnlyList<ActionSpec> All =
    [
        new("capture_screen", "Capture the selected monitor and keep it as a screenshot reference.", [MonitorParam], ObservesOnly: true),
        new("analyze_screen", "Capture the screen and describe it (needs screenshot consent).", [new("question", ParamKind.String, MaxLength: 500), MonitorParam], ObservesOnly: true),
        new("list_monitors", "List displays.", [], ObservesOnly: true),
        new("select_monitor", "Choose the monitor used for coordinates and capture.", [new("monitorId", ParamKind.String, true, MaxLength: 64)]),
        new("list_windows", "List visible top-level windows.", [], ObservesOnly: true),
        new("focus_window", "Bring a window to the foreground and restore it if minimized.",
            [new("title", ParamKind.String, MaxLength: 200, Description: "substring of the window title"), new("processName", ParamKind.String, MaxLength: 100)]),
        new("window_state", "Minimize, maximize, or restore the foreground window or a named window.",
            [new("state", ParamKind.String, true, Allowed: ["minimize", "maximize", "restore"]), new("title", ParamKind.String, MaxLength: 200)]),
        new("launch_allowed_application", "Start an application from the allowlist by its id.", [new("app", ParamKind.String, true, MaxLength: 64)]),
        new("mouse_move", "Move the pointer.", [Coord("x"), Coord("y"), MonitorParam]),
        new("mouse_click", "Click at a point.", [Coord("x"), Coord("y"), ButtonParam, MonitorParam]),
        new("mouse_double_click", "Double-click at a point.", [Coord("x"), Coord("y"), MonitorParam]),
        new("mouse_right_click", "Right-click at a point.", [Coord("x"), Coord("y"), MonitorParam]),
        new("mouse_drag", "Press at one point, move, release at another.", [Coord("fromX"), Coord("fromY"), Coord("toX"), Coord("toY"), MonitorParam]),
        new("scroll", "Scroll the wheel. Positive dy scrolls up.",
            [new("dy", ParamKind.Number, false, -30, 30), new("dx", ParamKind.Number, false, -30, 30), Coord("x", false), Coord("y", false), MonitorParam]),
        new("type_text", "Type text into the focused control.", [new("text", ParamKind.String, true, MaxLength: 2000)]),
        new("press_key", "Press one key.", [new("key", ParamKind.String, true, MaxLength: 32)]),
        new("press_key_combination", "Press keys together, modifiers first.", [new("keys", ParamKind.StringArray, true, MaxLength: 5)]),
        new("find_element", "Find a UI element by name with Windows UI Automation.",
            [new("name", ParamKind.String, true, MaxLength: 200), new("controlType", ParamKind.String, MaxLength: 40)], ObservesOnly: true),
        new("click_element", "Find a UI element by name and click or invoke it.",
            [new("name", ParamKind.String, true, MaxLength: 200), new("controlType", ParamKind.String, MaxLength: 40)]),
        new("wait", "Wait before the next step.", [new("ms", ParamKind.Integer, true, 0, 10_000)], ObservesOnly: true),
        new("get_screen_resolution", "Report the resolution and scale of a monitor.", [MonitorParam], ObservesOnly: true),
    ];

    private static readonly Dictionary<string, ActionSpec> ByType = All.ToDictionary(a => a.Type, StringComparer.Ordinal);

    public static ActionSpec? Find(string type) => ByType.GetValueOrDefault(type);

    /// <summary>Validates an action against its schema. Returns a list of problems; empty means valid.</summary>
    public static List<string> Validate(DesktopAction action)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(action.Type)) { errors.Add("Action type is missing."); return errors; }
        var spec = Find(action.Type);
        if (spec is null) { errors.Add($"Unknown action type '{Trim(action.Type)}'."); return errors; }
        if (action.Parameters.Count > 12) errors.Add("Too many parameters.");

        foreach (var name in action.Parameters.Keys)
            if (spec.Parameters.All(p => p.Name != name)) errors.Add($"{spec.Type}: unknown parameter '{Trim(name)}'.");

        foreach (var p in spec.Parameters)
        {
            if (!action.Parameters.TryGetValue(p.Name, out var v) || v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                if (p.Required) errors.Add($"{spec.Type}: '{p.Name}' is required.");
                continue;
            }
            switch (p.Kind)
            {
                case ParamKind.String:
                    if (v.ValueKind != JsonValueKind.String) { errors.Add($"{spec.Type}: '{p.Name}' must be a string."); break; }
                    var s = v.GetString()!;
                    if (p.Required && s.Length == 0) errors.Add($"{spec.Type}: '{p.Name}' must not be empty.");
                    if (p.MaxLength is { } ml && s.Length > ml) errors.Add($"{spec.Type}: '{p.Name}' is longer than {ml} characters.");
                    if (p.Allowed is { } allowed && !allowed.Contains(s)) errors.Add($"{spec.Type}: '{p.Name}' must be one of {string.Join(", ", allowed)}.");
                    break;
                case ParamKind.Integer:
                case ParamKind.Number:
                    if (v.ValueKind != JsonValueKind.Number) { errors.Add($"{spec.Type}: '{p.Name}' must be a number."); break; }
                    double d = v.GetDouble();
                    if (!double.IsFinite(d)) errors.Add($"{spec.Type}: '{p.Name}' must be finite.");
                    if (p.Kind == ParamKind.Integer && Math.Abs(d - Math.Round(d)) > 1e-9) errors.Add($"{spec.Type}: '{p.Name}' must be a whole number.");
                    if (p.Min is { } min && d < min) errors.Add($"{spec.Type}: '{p.Name}' must be at least {min}.");
                    if (p.Max is { } max && d > max) errors.Add($"{spec.Type}: '{p.Name}' must be at most {max}.");
                    break;
                case ParamKind.Boolean:
                    if (v.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) errors.Add($"{spec.Type}: '{p.Name}' must be true or false.");
                    break;
                case ParamKind.StringArray:
                    if (v.ValueKind != JsonValueKind.Array) { errors.Add($"{spec.Type}: '{p.Name}' must be an array of strings."); break; }
                    var items = v.EnumerateArray().ToList();
                    if (items.Count == 0) errors.Add($"{spec.Type}: '{p.Name}' must not be empty.");
                    if (p.MaxLength is { } maxItems && items.Count > maxItems) errors.Add($"{spec.Type}: '{p.Name}' has more than {maxItems} items.");
                    if (items.Any(i => i.ValueKind != JsonValueKind.String)) errors.Add($"{spec.Type}: '{p.Name}' must only contain strings.");
                    break;
            }
        }

        // Action-specific checks beyond the schema.
        switch (action.Type)
        {
            case "press_key":
                if (action.GetString("key") is { } key && !KeyMap.IsKnown(key)) errors.Add($"press_key: unknown key '{Trim(key)}'.");
                break;
            case "press_key_combination":
                foreach (var k in action.GetStringArray("keys") ?? [])
                    if (!KeyMap.IsKnown(k)) errors.Add($"press_key_combination: unknown key '{Trim(k)}'.");
                break;
            case "focus_window":
                if (action.GetString("title") is null && action.GetString("processName") is null)
                    errors.Add("focus_window: give a title or a processName.");
                break;
            case "scroll":
                if ((action.GetNumber("dy") ?? 0) == 0 && (action.GetNumber("dx") ?? 0) == 0) errors.Add("scroll: dx or dy must be non-zero.");
                if ((action.GetNumber("x") is null) != (action.GetNumber("y") is null)) errors.Add("scroll: give both x and y, or neither.");
                break;
            case "type_text":
                if (action.GetString("text") is { } t && t.Any(c => char.IsControl(c) && c is not ('\n' or '\t')))
                    errors.Add("type_text: text contains control characters.");
                break;
        }
        if (string.IsNullOrWhiteSpace(action.Id) || action.Id.Length > 64) errors.Add("Action id must be 1 to 64 characters.");
        return errors;
    }

    /// <summary>Compact schema description used in planner prompts.</summary>
    public static string DescribeForPrompt()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var a in All)
        {
            sb.Append("- ").Append(a.Type).Append(": ").Append(a.Description);
            if (a.Parameters.Count > 0)
            {
                sb.Append(" Parameters: ");
                sb.Append(string.Join("; ", a.Parameters.Select(p =>
                {
                    var t = p.Kind switch { ParamKind.StringArray => "string[]", ParamKind.Integer => "integer", _ => p.Kind.ToString().ToLowerInvariant() };
                    var extra = new List<string>();
                    if (p.Required) extra.Add("required");
                    if (p.Min is not null || p.Max is not null) extra.Add($"{p.Min}..{p.Max}");
                    if (p.Allowed is not null) extra.Add(string.Join("|", p.Allowed));
                    if (p.Description.Length > 0) extra.Add(p.Description);
                    return $"{p.Name} ({t}{(extra.Count > 0 ? ", " + string.Join(", ", extra) : "")})";
                })));
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static string Trim(string s) => s.Length > 40 ? s[..40] + "…" : s;
}
