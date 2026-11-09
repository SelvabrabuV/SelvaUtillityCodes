using System.Text.RegularExpressions;

namespace TreeckoRemote.Core.Ai;

/// <summary>
/// Offline planner. Understands short imperative commands without any model:
///   open|launch|start &lt;app&gt;, switch to|focus &lt;window&gt;, find the window titled &lt;title&gt;,
///   type|write|enter &lt;text&gt;, press &lt;key or combo&gt;, scroll up|down [n],
///   click &lt;element name&gt;, minimize|maximize|restore, wait &lt;n&gt; seconds,
///   take a screenshot, list windows, list monitors, open the start menu.
/// Clauses are split on "and", "then", and ";". A text clause takes the rest of the sentence.
/// Nothing leaves the PC, so it is useful for testing and when no provider is configured.
/// </summary>
public sealed class LocalRulePlanner : IPlanner
{
    public string Name => "local";
    public bool IsExternal => false;
    public bool SupportsRecovery => false;

    private static readonly Regex Splitter = new(@"\s*(?:;|,?\s+and\s+then\s+|,?\s+then\s+|,?\s+and\s+|,\s+)\s*", RegexOptions.IgnoreCase);
    private static readonly Regex TextVerb = new(@"^(?:type|write|enter|input)\s+(?<text>.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline);

    public Task<AgentPlan> PlanAsync(PlanningRequest request, CancellationToken ct)
    {
        var plan = new AgentPlan { Done = true };
        var clauses = SplitClauses(request.Instruction.Trim().TrimEnd('.', '!'));
        string? lastApp = null;
        var unknown = new List<string>();

        foreach (var raw in clauses)
        {
            var clause = raw.Trim().TrimEnd('.', '!');
            if (clause.Length == 0) continue;
            if (!Interpret(clause, request, plan, ref lastApp)) unknown.Add(clause);
        }

        if (unknown.Count > 0)
        {
            plan.Actions.Clear();
            plan.Reply = $"The offline planner did not understand \"{unknown[0]}\". It understands: open <app>, switch to <window>, " +
                         "type <text>, press <keys>, scroll up/down, click <name>, minimize/maximize, wait <n> seconds, take a screenshot. " +
                         "Configure an AI provider for free-form requests.";
            return Task.FromResult(plan);
        }
        if (!request.MultiStep && plan.Actions.Count > 1) plan.Actions = plan.Actions.Take(1).ToList();
        plan.Reply ??= plan.Actions.Count == 0 ? "Nothing to do." : $"Running {plan.Actions.Count} step{(plan.Actions.Count == 1 ? "" : "s")}.";
        return Task.FromResult(plan);
    }

    public Task<string> DescribeScreenAsync(byte[] jpeg, string question, CancellationToken ct) =>
        Task.FromResult("The offline planner cannot describe screenshots. Configure an AI provider and allow screenshots to use this.");

    public static List<string> SplitClauses(string instruction)
    {
        var result = new List<string>();
        string rest = instruction;
        while (rest.Length > 0)
        {
            // A typing clause swallows the rest of the sentence so "write salt and pepper" stays intact.
            var tm = TextVerb.Match(rest);
            if (tm.Success) { result.Add(rest); break; }
            var m = Splitter.Match(rest);
            if (!m.Success) { result.Add(rest); break; }
            result.Add(rest[..m.Index]);
            rest = rest[(m.Index + m.Length)..];
        }
        return result.Where(c => c.Trim().Length > 0).ToList();
    }

    private static bool Interpret(string clause, PlanningRequest req, AgentPlan plan, ref string? lastApp)
    {
        Match m;
        string c = Regex.Replace(clause, @"^(please|can you|could you)\s+", "", RegexOptions.IgnoreCase).Trim();

        if (Regex.IsMatch(c, @"^(open|show)\s+(the\s+)?start(\s+menu)?$", RegexOptions.IgnoreCase))
        {
            plan.Actions.Add(DesktopAction.Create("press_key", new { key = "Meta" }));
            return true;
        }
        if ((m = Regex.Match(c, @"^(?:find|locate)\s+(?:the\s+)?window\s+(?:titled|called|named)\s+(?<t>.+)$", RegexOptions.IgnoreCase)).Success)
        {
            plan.Actions.Add(DesktopAction.Create("focus_window", new { title = Unquote(m.Groups["t"].Value) }));
            return true;
        }
        if ((m = Regex.Match(c, @"^(?:open|launch|start|run)\s+(?:the\s+|my\s+)?(?<app>.+?)(?:\s+(?:app|application|program|window))?$", RegexOptions.IgnoreCase)).Success)
        {
            var app = FindApp(m.Groups["app"].Value, req.AllowedApps);
            if (app is not null)
            {
                plan.Actions.Add(DesktopAction.Create("launch_allowed_application", new { app = app.Id }));
                lastApp = app.Id;
            }
            else
            {
                throw new PlannerException($"\"{m.Groups["app"].Value}\" is not on the application allowlist. Add it in the agent settings first.");
            }
            return true;
        }
        if ((m = Regex.Match(c, @"^(?:switch|go|change)\s+to\s+(?:the\s+)?(?<w>.+?)(?:\s+window)?$|^(?:focus|activate|bring\s+up)\s+(?:on\s+)?(?:the\s+)?(?<w>.+?)(?:\s+window)?$", RegexOptions.IgnoreCase)).Success)
        {
            plan.Actions.Add(FocusAction(m.Groups["w"].Value, req));
            return true;
        }
        if ((m = TextVerb.Match(c)).Success)
        {
            var text = Unquote(m.Groups["text"].Value.Trim());
            plan.Actions.Add(DesktopAction.Create("type_text", new { text }));
            // In Calculator, "enter 1250 + 875" means evaluate it.
            bool calc = lastApp == "calculator" || (req.Context.Foreground?.Title.Contains("Calculator", StringComparison.OrdinalIgnoreCase) ?? false);
            if (calc && Regex.IsMatch(text, @"^[\d\s.+\-*/()=x×÷]+$"))
            {
                if (!text.TrimEnd().EndsWith('=')) plan.Actions.Add(DesktopAction.Create("press_key", new { key = "Enter" }));
            }
            return true;
        }
        if ((m = Regex.Match(c, @"^press\s+(?<k>.+)$", RegexOptions.IgnoreCase)).Success)
        {
            var keys = m.Groups["k"].Value.Split(new[] { '+', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(k => !k.Equals("key", StringComparison.OrdinalIgnoreCase) && !k.Equals("the", StringComparison.OrdinalIgnoreCase))
                .Select(NormalizeKey).ToArray();
            if (keys.Length == 1) plan.Actions.Add(DesktopAction.Create("press_key", new { key = keys[0] }));
            else if (keys.Length > 1) plan.Actions.Add(DesktopAction.Create("press_key_combination", new { keys }));
            return true;
        }
        if ((m = Regex.Match(c, @"^scroll\s+(?<dir>up|down|left|right)(?:\s+(?<n>\d+))?(?:\s+(?:times|notches|lines))?$", RegexOptions.IgnoreCase)).Success)
        {
            int n = m.Groups["n"].Success ? Math.Clamp(int.Parse(m.Groups["n"].Value), 1, 30) : 5;
            var dir = m.Groups["dir"].Value.ToLowerInvariant();
            object p = dir switch { "up" => new { dy = n }, "down" => new { dy = -n }, "left" => new { dx = -n }, _ => new { dx = n } };
            plan.Actions.Add(DesktopAction.Create("scroll", p));
            return true;
        }
        if ((m = Regex.Match(c, @"^(?:click|tap|press|select)\s+(?:on\s+)?(?:the\s+)?(?<n>.+?)(?:\s+(?<kind>button|link|box|field|tab|menu|item|checkbox))?$", RegexOptions.IgnoreCase)).Success)
        {
            var kind = m.Groups["kind"].Value.ToLowerInvariant() switch
            {
                "button" => "Button", "link" => "Hyperlink", "box" or "field" => "Edit", "tab" => "TabItem",
                "menu" or "item" => "MenuItem", "checkbox" => "CheckBox", _ => null,
            };
            var name = Unquote(m.Groups["n"].Value);
            plan.Actions.Add(kind is null
                ? DesktopAction.Create("click_element", new { name })
                : DesktopAction.Create("click_element", new { name, controlType = kind }));
            return true;
        }
        if ((m = Regex.Match(c, @"^(?<s>minimize|maximize|maximise|restore)(?:\s+(?:the\s+)?(?<t>.+?))?(?:\s+window)?$", RegexOptions.IgnoreCase)).Success)
        {
            var state = m.Groups["s"].Value.ToLowerInvariant().Replace("maximise", "maximize");
            var t = m.Groups["t"].Success ? m.Groups["t"].Value : null;
            if (t is "window" or "it" or "this") t = null;
            plan.Actions.Add(t is null ? DesktopAction.Create("window_state", new { state }) : DesktopAction.Create("window_state", new { state, title = t }));
            return true;
        }
        if ((m = Regex.Match(c, @"^wait\s+(?:for\s+)?(?<n>\d+(?:\.\d+)?)\s*(?<u>ms|milliseconds?|s|secs?|seconds?)?$", RegexOptions.IgnoreCase)).Success)
        {
            double n = double.Parse(m.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture);
            int ms = m.Groups["u"].Value.StartsWith("m", StringComparison.OrdinalIgnoreCase) ? (int)n : (int)(n * 1000);
            plan.Actions.Add(DesktopAction.Create("wait", new { ms = Math.Clamp(ms, 0, 10_000) }));
            return true;
        }
        if (Regex.IsMatch(c, @"^(take\s+a\s+)?screen\s?shot\b|^what('s| is)\s+(on|visible)", RegexOptions.IgnoreCase))
        {
            bool explain = Regex.IsMatch(c, @"explain|describe|what", RegexOptions.IgnoreCase);
            plan.Actions.Add(explain
                ? DesktopAction.Create("analyze_screen", new { question = "Describe what is visible on the screen." })
                : DesktopAction.Create("capture_screen"));
            return true;
        }
        if (Regex.IsMatch(c, @"^(explain|describe|tell\s+me)\b", RegexOptions.IgnoreCase))
        {
            // "Take a screenshot and explain what is visible": upgrade the capture to an analysis.
            if (plan.Actions.Count > 0 && plan.Actions[^1].Type == "capture_screen") plan.Actions.RemoveAt(plan.Actions.Count - 1);
            plan.Actions.Add(DesktopAction.Create("analyze_screen", new { question = "Describe what is visible on the screen." }));
            return true;
        }
        if (Regex.IsMatch(c, @"^(list|show)\s+(all\s+)?(open\s+)?windows$", RegexOptions.IgnoreCase))
        {
            plan.Actions.Add(DesktopAction.Create("list_windows"));
            return true;
        }
        if (Regex.IsMatch(c, @"^(list|show)\s+(all\s+)?(monitors|displays|screens)$", RegexOptions.IgnoreCase))
        {
            plan.Actions.Add(DesktopAction.Create("list_monitors"));
            return true;
        }
        return false;
    }

    private static DesktopAction FocusAction(string target, PlanningRequest req)
    {
        target = Unquote(target);
        string t = target.ToLowerInvariant();
        if (t is "browser" or "web browser" or "the browser")
        {
            var browser = req.Context.Windows.FirstOrDefault(w => w.ProcessName is "chrome" or "msedge" or "firefox" or "brave" or "opera");
            return DesktopAction.Create("focus_window", new { processName = browser?.ProcessName ?? "msedge" });
        }
        var app = FindApp(target, req.AllowedApps);
        if (app is not null && req.Context.Windows.FirstOrDefault(w => app.ProcessNames.Contains(w.ProcessName, StringComparer.OrdinalIgnoreCase)) is { } win)
            return DesktopAction.Create("focus_window", new { processName = win.ProcessName, title = app.WindowTitles.FirstOrDefault() ?? target });
        return DesktopAction.Create("focus_window", new { title = target });
    }

    private static AllowedApplication? FindApp(string name, IReadOnlyList<AllowedApplication> apps)
    {
        var n = Unquote(name).ToLowerInvariant().Replace("folder", "").Replace("the ", "").Trim();
        if (n.Length == 0) return null;
        var aliases = new Dictionary<string, string>
        {
            ["calc"] = "calculator", ["file explorer"] = "explorer", ["files"] = "explorer", ["explorer"] = "explorer",
            ["google chrome"] = "chrome", ["microsoft edge"] = "edge", ["visual studio code"] = "vscode", ["vs code"] = "vscode",
            ["code"] = "vscode", ["browser"] = "edge", ["my downloads"] = "downloads",
        };
        if (aliases.TryGetValue(n, out var alias)) n = alias;
        return apps.FirstOrDefault(a => a.Id.Equals(n, StringComparison.OrdinalIgnoreCase))
            ?? apps.FirstOrDefault(a => a.DisplayName.Equals(n, StringComparison.OrdinalIgnoreCase))
            ?? apps.FirstOrDefault(a => a.DisplayName.Replace(" folder", "", StringComparison.OrdinalIgnoreCase).Equals(n, StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeKey(string k) => k.ToLowerInvariant() switch
    {
        "ctrl" or "control" => "Control",
        "alt" => "Alt",
        "shift" => "Shift",
        "win" or "windows" or "meta" => "Meta",
        "enter" or "return" => "Enter",
        "esc" or "escape" => "Escape",
        "tab" => "Tab",
        "backspace" => "Backspace",
        "delete" or "del" => "Delete",
        "up" => "ArrowUp", "down" => "ArrowDown", "left" => "ArrowLeft", "right" => "ArrowRight",
        "space" => "Space",
        _ when k.Length == 1 => k.ToUpperInvariant(),
        _ => k,
    };

    private static string Unquote(string s)
    {
        s = s.Trim();
        if (s.Length >= 2 && (s[0] == '"' || s[0] == '\'' || s[0] == '“') && (s[^1] == '"' || s[^1] == '\'' || s[^1] == '”')) return s[1..^1];
        return s;
    }
}
