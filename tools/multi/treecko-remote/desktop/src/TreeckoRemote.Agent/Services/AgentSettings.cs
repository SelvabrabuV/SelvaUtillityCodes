using System.ComponentModel;
using System.Text.Json;
using TreeckoRemote.Core.Ai;
using TreeckoRemote.Core.Contracts;
using TreeckoRemote.Core.Treecko;

namespace TreeckoRemote.Agent.Services;

public sealed class StreamingSettings
{
    [Description("Default quality for new sessions: dataSaver, balanced, high, or auto.")]
    public string DefaultQuality { get; set; } = "auto";

    [Description("Try GPU H.264 encoders before the Microsoft software encoder.")]
    public bool PreferHardwareEncoder { get; set; } = true;

    [Description("Offer H.264 first (hardware friendly). When false, VP8 is offered first.")]
    public bool PreferH264 { get; set; } = true;

    [Description("Allow the authenticated WebSocket relay when WebRTC media cannot connect.")]
    public bool AllowWebSocketRelay { get; set; } = true;

    [Description("Which local addresses WebRTC advertises: all, or tailscale (100.64.0.0/10 only).")]
    public string WebRtcInterfaces { get; set; } = "all";

    [Description("Optional STUN/TURN servers, e.g. turn:host:3478?transport=tcp. Credentials go in the secret store.")]
    public List<IceServerSetting> IceServers { get; set; } = [];
}

public sealed class LocalNetworkSettings
{
    [Description("Let phones on the same Wi-Fi connect directly over HTTPS, using the agent's own certificate that the app pins. Only local-network addresses are served.")]
    public bool Enabled { get; set; } = true;

    [Description("HTTPS port for phones on the same Wi-Fi. Restart to apply.")]
    public int Port { get; set; } = TreeckoRemote.Core.Security.LocalNetwork.DefaultPort;

    public override string ToString() => Enabled ? $"on, port {Port}" : "off";
}

public sealed class IceServerSetting
{
    public string Url { get; set; } = "";
    public string? Username { get; set; }
    /// <summary>Name of the secret that holds the TURN credential (never stored here).</summary>
    public string? CredentialSecretName { get; set; }
    public override string ToString() => Url;
}

/// <summary>Agent configuration, stored as JSON in the data folder. No secrets.</summary>
public sealed class AgentSettings
{
    [Category("Network"), Description("Local HTTP port on 127.0.0.1. Tailscale Serve proxies HTTPS to it. Restart to apply.")]
    public int Port { get; set; } = 47800;

    [Category("Network"), Description("Bind address of the local HTTP port. Keep 127.0.0.1: phones use the Same Wi-Fi HTTPS port or Tailscale Serve. Restart to apply.")]
    public string BindAddress { get; set; } = "127.0.0.1";

    [Category("Network"), DisplayName("Same Wi-Fi"), TypeConverter(typeof(ExpandableObjectConverter))]
    public LocalNetworkSettings LocalNetwork { get; set; } = new();

    [Category("Network"), Description("Extra browser origins allowed to call the API (CORS). Normally empty.")]
    public List<string> AllowedOrigins { get; set; } = [];

    [Category("Access"), Description("Master switch for remote control.")]
    public bool RemoteAccessEnabled { get; set; } = true;

    [Category("Access"), Description("Let a second paired device take over an active session.")]
    public bool AllowTakeover { get; set; }

    [Category("Access"), Description("Session token lifetime in minutes. Phones refresh silently before it expires.")]
    public int SessionTokenMinutes { get; set; } = 10;

    [Category("General"), Description("Start the agent when you sign in to Windows.")]
    public bool StartWithWindows { get; set; }

    [Category("General"), Description("Name shown on the phone.")]
    public string DesktopName { get; set; } = Environment.MachineName;

    [Category("General"), ReadOnly(true), Description("Stable id for this desktop (used by Treecko).")]
    public string DesktopId { get; set; } = Core.Security.RandomIds.New(12);

    [Category("Streaming"), TypeConverter(typeof(ExpandableObjectConverter))]
    public StreamingSettings Streaming { get; set; } = new();

    [Category("AI"), TypeConverter(typeof(ExpandableObjectConverter))]
    public AiSettings Ai { get; set; } = new();

    [Category("AI"), Description("Applications AI actions may launch.")]
    public List<AllowedApplication> AllowedApplications { get; set; } = AllowedApplication.Defaults();

    [Category("Treecko"), TypeConverter(typeof(ExpandableObjectConverter))]
    public TreeckoSettings Treecko { get; set; } = new();
}

/// <summary>Loads and saves settings.json atomically and raises Changed after a save.</summary>
public sealed class SettingsStore
{
    private readonly string _path;
    private readonly object _gate = new();
    private AgentSettings _current;

    public SettingsStore(string path)
    {
        _path = path;
        _current = Load();
        Save(_current); // writes defaults (and a generated DesktopId) on first run
    }

    public event Action<AgentSettings>? Changed;

    public AgentSettings Current { get { lock (_gate) return _current; } }

    public void Update(Action<AgentSettings> change)
    {
        AgentSettings copy;
        lock (_gate)
        {
            copy = Clone(_current);
            change(copy);
            Save(copy);
            _current = copy;
        }
        Changed?.Invoke(copy);
    }

    public void Replace(AgentSettings settings)
    {
        lock (_gate)
        {
            Save(settings);
            _current = settings;
        }
        Changed?.Invoke(settings);
    }

    public static AgentSettings Clone(AgentSettings s) =>
        JsonSerializer.Deserialize<AgentSettings>(JsonSerializer.Serialize(s, JsonDefaults.Options), JsonDefaults.Options)!;

    private AgentSettings Load()
    {
        try
        {
            if (File.Exists(_path))
                return JsonSerializer.Deserialize<AgentSettings>(File.ReadAllText(_path), JsonDefaults.Options) ?? new AgentSettings();
        }
        catch (JsonException)
        {
            File.Copy(_path, _path + ".invalid", overwrite: true);
        }
        return new AgentSettings();
    }

    private void Save(AgentSettings s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true }));
        File.Move(tmp, _path, overwrite: true);
    }
}

public sealed class AgentPaths
{
    public AgentPaths(string? root = null)
    {
        Root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TreeckoRemote");
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Logs);
    }

    public string Root { get; }
    public string Settings => Path.Combine(Root, "settings.json");
    public string Database => Path.Combine(Root, "treecko-remote.db");
    public string Secrets => Path.Combine(Root, "secrets.dat");
    public string Logs => Path.Combine(Root, "logs");
    public string Audit => Path.Combine(Logs, "audit.jsonl");
}
