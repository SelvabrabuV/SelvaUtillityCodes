namespace TreeckoRemote.Core.Ai;

public enum ConfirmationPolicy
{
    /// <summary>Ask before every plan.</summary>
    Always,
    /// <summary>Ask only when the safety policy flags an action. High-impact actions always ask.</summary>
    SensitiveOnly,
}

/// <summary>
/// AI configuration. Secrets (API keys) are not part of this object; they live in the
/// secret store and are referenced by provider name.
/// </summary>
public sealed class AiSettings
{
    /// <summary>Global switch. Off: no LLM requests and no AI-generated actions at all.</summary>
    public bool Enabled { get; set; }

    /// <summary>Planning switch. Off: a plan may contain at most one action and no follow-up planning rounds.</summary>
    public bool PlanningEnabled { get; set; } = true;

    /// <summary>Execution switch. Off: every plan waits for explicit approval before it runs.</summary>
    public bool AutoExecute { get; set; }

    /// <summary>Recovery switch. On: after a failed step the planner may propose an alternative.</summary>
    public bool RecoveryEnabled { get; set; } = true;

    /// <summary>local, openai, anthropic, gemini, treecko.</summary>
    public string Provider { get; set; } = "local";

    public string? Model { get; set; }

    /// <summary>Used by the treecko planner provider only.</summary>
    public string? TreeckoPlannerUrl { get; set; }

    public int MaxSteps { get; set; } = 12;
    public int MaxDurationSeconds { get; set; } = 120;
    public int RequestTimeoutSeconds { get; set; } = 45;
    public int StepTimeoutSeconds { get; set; } = 20;
    public int MaxRetriesPerStep { get; set; } = 1;
    public int MaxPlanningRounds { get; set; } = 4;

    /// <summary>Allow screenshots in planning context at all (local use, e.g. find_element fallbacks).</summary>
    public bool ScreenshotsEnabled { get; set; }

    /// <summary>Explicit consent to send screenshots to an external model provider.</summary>
    public bool SendScreenshotsToExternalProvider { get; set; }

    public ConfirmationPolicy ConfirmationPolicy { get; set; } = ConfirmationPolicy.SensitiveOnly;

    public static readonly string[] Providers = ["local", "openai", "anthropic", "gemini", "treecko"];

    public static string DefaultModel(string provider) => provider switch
    {
        "anthropic" => "claude-opus-5-5",
        "openai" => "gpt-5-mini",
        "gemini" => "gemini-2.5-flash",
        _ => "",
    };

    public AiSettings Clone() => (AiSettings)MemberwiseClone();

    public List<string> Validate()
    {
        var e = new List<string>();
        if (!Providers.Contains(Provider)) e.Add("Unknown provider.");
        if (MaxSteps is < 1 or > 50) e.Add("maxSteps must be 1 to 50.");
        if (MaxDurationSeconds is < 5 or > 1800) e.Add("maxDurationSeconds must be 5 to 1800.");
        if (RequestTimeoutSeconds is < 5 or > 300) e.Add("requestTimeoutSeconds must be 5 to 300.");
        if (StepTimeoutSeconds is < 2 or > 120) e.Add("stepTimeoutSeconds must be 2 to 120.");
        if (MaxRetriesPerStep is < 0 or > 5) e.Add("maxRetriesPerStep must be 0 to 5.");
        if (MaxPlanningRounds is < 1 or > 10) e.Add("maxPlanningRounds must be 1 to 10.");
        if (Model is { Length: > 100 }) e.Add("model is too long.");
        if (TreeckoPlannerUrl is { Length: > 0 } u && (!Uri.TryCreate(u, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")))
            e.Add("treeckoPlannerUrl must be an http(s) URL.");
        return e;
    }
}

/// <summary>An application the AI may start. Nothing outside this list can be launched by AI actions.</summary>
public sealed class AllowedApplication
{
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";
    /// <summary>Executable or shell target (an exe name on PATH, a full path, or a shell: URI).</summary>
    public string Command { get; set; } = "";
    public string? Arguments { get; set; }
    /// <summary>Process names (without .exe) whose windows count as "this app started".</summary>
    public string[] ProcessNames { get; set; } = [];
    /// <summary>Window title substrings that count as "this app started".</summary>
    public string[] WindowTitles { get; set; } = [];

    public static List<AllowedApplication> Defaults() =>
    [
        new() { Id = "notepad", DisplayName = "Notepad", Command = "notepad.exe", ProcessNames = ["notepad"], WindowTitles = ["Notepad"] },
        new() { Id = "calculator", DisplayName = "Calculator", Command = "calc.exe", ProcessNames = ["CalculatorApp", "Calculator", "ApplicationFrameHost"], WindowTitles = ["Calculator"] },
        new() { Id = "explorer", DisplayName = "File Explorer", Command = "explorer.exe", ProcessNames = ["explorer"], WindowTitles = ["File Explorer", "Home", "This PC"] },
        new() { Id = "downloads", DisplayName = "Downloads folder", Command = "explorer.exe", Arguments = "shell:Downloads", ProcessNames = ["explorer"], WindowTitles = ["Downloads"] },
        new() { Id = "documents", DisplayName = "Documents folder", Command = "explorer.exe", Arguments = "shell:Personal", ProcessNames = ["explorer"], WindowTitles = ["Documents"] },
        new() { Id = "chrome", DisplayName = "Google Chrome", Command = "chrome.exe", ProcessNames = ["chrome"], WindowTitles = ["Google Chrome", "Chrome"] },
        new() { Id = "edge", DisplayName = "Microsoft Edge", Command = "msedge.exe", ProcessNames = ["msedge"], WindowTitles = ["Edge"] },
        new() { Id = "vscode", DisplayName = "Visual Studio Code", Command = "code", ProcessNames = ["Code"], WindowTitles = ["Visual Studio Code"] },
        new() { Id = "paint", DisplayName = "Paint", Command = "mspaint.exe", ProcessNames = ["mspaint"], WindowTitles = ["Paint"] },
    ];
}
