using System.Windows.Automation;

namespace TreeckoRemote.Windows.Automation;

public sealed record UiElementInfo(string Name, string ControlType, int Left, int Top, int Width, int Height, bool CanInvoke);

/// <summary>
/// Windows UI Automation helpers: list interactive elements in the foreground window, find
/// one by name, invoke or locate it, and read the focused control's value for verification.
/// UIA calls can block on unresponsive apps, so callers run them with a timeout.
/// </summary>
public sealed class UiAutomationService
{
    private static readonly ControlType[] Interactive =
    [
        ControlType.Button, ControlType.Edit, ControlType.Hyperlink, ControlType.MenuItem, ControlType.TabItem,
        ControlType.CheckBox, ControlType.RadioButton, ControlType.ComboBox, ControlType.ListItem, ControlType.SplitButton,
        ControlType.Document,
    ];

    public IReadOnlyList<string> ListInteractiveNames(nint hwnd, int max = 60)
    {
        var names = new List<string>();
        if (hwnd == 0) return names;
        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            var cond = new OrCondition(Interactive.Select(t => (Condition)new PropertyCondition(AutomationElement.ControlTypeProperty, t)).ToArray());
            var found = root.FindAll(TreeScope.Descendants, cond);
            foreach (AutomationElement e in found)
            {
                string name;
                try { if (e.Current.IsOffscreen) continue; name = e.Current.Name; } catch { continue; }
                if (string.IsNullOrWhiteSpace(name)) continue;
                var type = e.Current.ControlType.ProgrammaticName.Replace("ControlType.", "");
                var entry = $"{type}: {(name.Length > 80 ? name[..80] : name)}";
                if (!names.Contains(entry)) names.Add(entry);
                if (names.Count >= max) break;
            }
        }
        catch (Exception) { /* inaccessible or elevated window */ }
        return names;
    }

    public UiElementInfo? Find(nint hwnd, string name, string? controlType)
    {
        var e = FindElement(hwnd, name, controlType);
        return e is null ? null : Describe(e);
    }

    /// <summary>Invokes the element if it supports Invoke/Toggle/Select; otherwise returns its bounds for a click.</summary>
    public (bool Invoked, UiElementInfo? Element) InvokeOrLocate(nint hwnd, string name, string? controlType)
    {
        var e = FindElement(hwnd, name, controlType);
        if (e is null) return (false, null);
        var info = Describe(e);
        try
        {
            if (e.TryGetCurrentPattern(InvokePattern.Pattern, out var inv)) { ((InvokePattern)inv).Invoke(); return (true, info); }
            if (e.TryGetCurrentPattern(TogglePattern.Pattern, out var tog)) { ((TogglePattern)tog).Toggle(); return (true, info); }
            if (e.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var sel)) { ((SelectionItemPattern)sel).Select(); return (true, info); }
            if (info.ControlType == "Edit")
            {
                e.SetFocus();
                return (true, info);
            }
        }
        catch (Exception) { /* fall back to a coordinate click */ }
        return (false, info);
    }

    /// <summary>Text of the focused control (Value or Text pattern). Null if it cannot be read.</summary>
    public string? FocusedText()
    {
        try
        {
            var f = AutomationElement.FocusedElement;
            if (f is null) return null;
            if (f.TryGetCurrentPattern(ValuePattern.Pattern, out var vp)) return ((ValuePattern)vp).Current.Value;
            if (f.TryGetCurrentPattern(TextPattern.Pattern, out var tp))
            {
                var text = ((TextPattern)tp).DocumentRange.GetText(20_000);
                return text;
            }
        }
        catch (Exception) { }
        return null;
    }

    public string? FocusedDescription()
    {
        try
        {
            var f = AutomationElement.FocusedElement;
            if (f is null) return null;
            return $"{f.Current.ControlType.ProgrammaticName.Replace("ControlType.", "")}: {f.Current.Name}";
        }
        catch { return null; }
    }

    private static AutomationElement? FindElement(nint hwnd, string name, string? controlType)
    {
        if (hwnd == 0 || string.IsNullOrWhiteSpace(name)) return null;
        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            Condition cond = Condition.TrueCondition;
            var type = ParseType(controlType);
            if (type is not null) cond = new PropertyCondition(AutomationElement.ControlTypeProperty, type);
            var all = root.FindAll(TreeScope.Descendants, cond);
            AutomationElement? contains = null;
            foreach (AutomationElement e in all)
            {
                string n;
                try { if (e.Current.IsOffscreen) continue; n = e.Current.Name ?? ""; } catch { continue; }
                if (n.Equals(name, StringComparison.OrdinalIgnoreCase)) return e;
                if (contains is null && n.Contains(name, StringComparison.OrdinalIgnoreCase)) contains = e;
            }
            return contains;
        }
        catch (Exception) { return null; }
    }

    private static UiElementInfo Describe(AutomationElement e)
    {
        var r = e.Current.BoundingRectangle;
        bool canInvoke = e.TryGetCurrentPattern(InvokePattern.Pattern, out _);
        return new UiElementInfo(e.Current.Name, e.Current.ControlType.ProgrammaticName.Replace("ControlType.", ""),
            double.IsInfinity(r.Left) ? 0 : (int)r.Left, double.IsInfinity(r.Top) ? 0 : (int)r.Top,
            double.IsInfinity(r.Width) ? 0 : (int)r.Width, double.IsInfinity(r.Height) ? 0 : (int)r.Height, canInvoke);
    }

    private static ControlType? ParseType(string? t) => t?.ToLowerInvariant() switch
    {
        null or "" => null,
        "button" => ControlType.Button,
        "edit" or "textbox" or "box" or "field" => ControlType.Edit,
        "hyperlink" or "link" => ControlType.Hyperlink,
        "menuitem" or "menu" => ControlType.MenuItem,
        "tabitem" or "tab" => ControlType.TabItem,
        "checkbox" => ControlType.CheckBox,
        "radiobutton" => ControlType.RadioButton,
        "combobox" => ControlType.ComboBox,
        "listitem" => ControlType.ListItem,
        _ => null,
    };
}
