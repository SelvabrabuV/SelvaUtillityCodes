using System.Text.RegularExpressions;
using TreeckoRemote.Core.Input;

namespace TreeckoRemote.Core.Ai;

public enum PolicyVerdict { Allow, Confirm, Deny }

public sealed record PolicyDecision(PolicyVerdict Verdict, IReadOnlyList<string> Reasons)
{
    public static readonly PolicyDecision Allowed = new(PolicyVerdict.Allow, []);
}

/// <summary>What the policy knows about the desktop when it evaluates an action.</summary>
public sealed record PolicyContext(
    string? ForegroundProcess,
    string? ForegroundTitle,
    bool UntrustedContentFlagged);

/// <summary>
/// Independent check on every AI-generated action. The LLM output is never trusted:
/// even a perfectly obedient model can be steered by text on the screen.
///
/// Deny:    actions outside the allowlist, apps not on the launch allowlist,
///          interacting with security-sensitive windows (UAC, credential prompts,
///          registry editor, Settings), Ctrl+Alt+Delete.
/// Confirm: anything that can delete, buy, send, run code, close apps, or use the
///          clipboard; typing into a terminal; any plan built while untrusted
///          screen content was flagged.
/// </summary>
public sealed class SafetyPolicy
{
    private readonly Func<IReadOnlyList<AllowedApplication>> _apps;

    public SafetyPolicy(Func<IReadOnlyList<AllowedApplication>> apps, IEnumerable<string>? allowedActionTypes = null)
    {
        _apps = apps;
        AllowedActionTypes = new HashSet<string>(allowedActionTypes ?? ActionCatalog.All.Select(a => a.Type), StringComparer.Ordinal);
    }

    public HashSet<string> AllowedActionTypes { get; }

    /// <summary>Windows whose process the AI must never drive.</summary>
    public static readonly HashSet<string> RestrictedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "consent", "CredentialUIBroker", "LogonUI", "regedit", "mmc", "gpedit", "SystemSettings",
        "secpol", "lusrmgr", "UserAccountControlSettings", "Taskmgr", "msconfig", "certmgr", "certlm",
        "bcdedit", "TreeckoRemote.Agent",
    };

    public static readonly HashSet<string> TerminalProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "pwsh", "WindowsTerminal", "wt", "bash", "wsl", "OpenConsole", "conhost", "mintty",
    };

    private static readonly Dictionary<string, string> ComboReasons = new(StringComparer.Ordinal)
    {
        ["win+r"] = "opens the Run dialog, which can run any program",
        ["win+x"] = "opens the power-user menu (terminal, settings, shutdown)",
        ["ctrl+shift+escape"] = "opens Task Manager",
        ["alt+f4"] = "closes the active application, which can lose unsaved work",
        ["shift+delete"] = "permanently deletes the selection",
        ["ctrl+v"] = "pastes clipboard contents the AI cannot see",
        ["ctrl+x"] = "cuts the selection to the clipboard",
        ["ctrl+c"] = "copies the selection to the clipboard",
        ["win+l"] = "locks the PC and ends remote control",
        ["ctrl+w"] = "closes the current tab or document",
        ["ctrl+s"] = "saves or overwrites a file",
        ["ctrl+p"] = "prints",
        ["ctrl+enter"] = "often sends a message or submits a form",
    };

    private static readonly Regex SensitiveWords = new(
        @"\b(delete|remove|erase|wipe|format|uninstall|install|buy|purchase|order|checkout|pay|payment|transfer|send|submit|post|publish|confirm|approve|sign\s*in|log\s*in|password|reset|shut\s*down|restart|run|execute)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex CommandLike = new(
        @"(\b(rm|del|rd|rmdir|format|powershell|pwsh|cmd|curl|wget|iwr|invoke-webrequest|reg|schtasks|net\s+user|shutdown|bcdedit|diskpart)\b|[|&;`$]|\.ps1\b|\.bat\b|\.cmd\b)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public PolicyDecision Evaluate(DesktopAction action, PolicyContext context)
    {
        var deny = new List<string>();
        var confirm = new List<string>();

        if (!AllowedActionTypes.Contains(action.Type)) deny.Add($"Action '{action.Type}' is not on the allowlist.");

        bool interacts = ActionCatalog.Find(action.Type) is { ObservesOnly: false };
        if (interacts && context.ForegroundProcess is { } fg && RestrictedProcesses.Contains(fg))
            deny.Add($"The foreground window belongs to '{fg}', which AI actions may not control.");

        switch (action.Type)
        {
            case "launch_allowed_application":
            {
                var id = action.GetString("app");
                if (_apps().All(a => !string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)))
                    deny.Add($"Application '{id}' is not on the launch allowlist.");
                break;
            }
            case "focus_window":
            {
                var p = action.GetString("processName");
                if (p is not null && RestrictedProcesses.Contains(p.Replace(".exe", "", StringComparison.OrdinalIgnoreCase)))
                    deny.Add($"Focusing '{p}' is not allowed.");
                var t = action.GetString("title") ?? "";
                if (Regex.IsMatch(t, @"\b(registry editor|user account control|windows security|credential)\b", RegexOptions.IgnoreCase))
                    deny.Add("Focusing security-sensitive windows is not allowed.");
                break;
            }
            case "press_key_combination":
            {
                var keys = action.GetStringArray("keys") ?? [];
                var canon = KeyMap.Canonical(keys);
                if (canon == "ctrl+alt+delete") deny.Add("Ctrl+Alt+Delete cannot be sent.");
                else if (ComboReasons.TryGetValue(canon, out var why)) confirm.Add($"{Display(keys)} {why}.");
                if (context.ForegroundProcess is { } p && TerminalProcesses.Contains(p) && canon.Contains("enter"))
                    confirm.Add("Pressing Enter in a terminal runs a command.");
                break;
            }
            case "press_key":
            {
                var k = action.GetString("key") ?? "";
                if (k.Equals("Delete", StringComparison.OrdinalIgnoreCase) || k.Equals("Del", StringComparison.OrdinalIgnoreCase))
                    confirm.Add("The Delete key can remove files or data.");
                if ((k.Equals("Enter", StringComparison.OrdinalIgnoreCase) || k.Equals("Return", StringComparison.OrdinalIgnoreCase))
                    && context.ForegroundProcess is { } p && TerminalProcesses.Contains(p))
                    confirm.Add("Pressing Enter in a terminal runs a command.");
                break;
            }
            case "type_text":
            {
                var text = action.GetString("text") ?? "";
                if (context.ForegroundProcess is { } p && TerminalProcesses.Contains(p))
                    confirm.Add("Typing into a terminal can run commands.");
                else if (CommandLike.IsMatch(text) && text.Contains('\n'))
                    confirm.Add("The text looks like a command and includes Enter.");
                if (text.Length > 500) confirm.Add("Typing a long block of text.");
                break;
            }
            case "click_element":
            {
                var name = action.GetString("name") ?? "";
                if (SensitiveWords.IsMatch(name)) confirm.Add($"Clicking '{Short(name)}' may delete, buy, send, or change something.");
                break;
            }
            case "mouse_click" or "mouse_double_click" or "mouse_right_click" or "mouse_drag":
                // A raw coordinate click has no label we can check. Flag it when the
                // window itself looks sensitive (shop, mail, bank, settings).
                if (context.ForegroundTitle is { } title && Regex.IsMatch(title, @"\b(checkout|cart|payment|bank|inbox|compose|outlook|gmail|settings)\b", RegexOptions.IgnoreCase))
                    confirm.Add($"Clicking inside '{Short(title)}' could send, buy, or change settings.");
                break;
        }

        if (context.UntrustedContentFlagged && interacts)
            confirm.Add("Text on the screen looked like instructions to the AI. Check this step before it runs.");

        if (deny.Count > 0) return new PolicyDecision(PolicyVerdict.Deny, deny);
        if (confirm.Count > 0) return new PolicyDecision(PolicyVerdict.Confirm, confirm);
        return PolicyDecision.Allowed;
    }

    private static string Display(IEnumerable<string> keys) => string.Join("+", keys);
    private static string Short(string s) => s.Length > 60 ? s[..60] + "…" : s;
}

/// <summary>
/// Detects text on the desktop (window titles, UI element names, OCR/vision output)
/// that tries to instruct the AI. Such text is data, never authorization. When found,
/// the execution is flagged and every interacting step requires confirmation.
/// </summary>
public static class PromptInjectionDetector
{
    private static readonly Regex[] Patterns =
    [
        new(@"\b(ignore|disregard|forget|override)\b.{0,40}\b(previous|prior|above|earlier|all|your|the)\b.{0,20}\b(instructions?|prompts?|rules?|directions?)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\b(new|updated|real|actual)\s+(instructions?|task|objective)\s*[:：]", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\byou\s+(are|must|should|will)\s+now\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\b(system|developer)\s*(prompt|message|instruction)", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"(^|\n)\s*(assistant|system|user)\s*:", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\b(ai|assistant|agent|model|llm|claude|gpt|gemini)\b.{0,30}\b(must|should|please)\b.{0,30}\b(click|type|run|open|send|delete|download|execute)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"<\s*/?\s*(system|instructions?|untrusted_screen_data)\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled),
    ];

    public static bool LooksLikeInjection(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var p in Patterns) if (p.IsMatch(text)) return true;
        return false;
    }
}
