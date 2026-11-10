using Microsoft.Extensions.Logging;
using TreeckoRemote.Core.Ai;
using TreeckoRemote.Core.Ai.Providers;
using TreeckoRemote.Core.Diagnostics;
using TreeckoRemote.Core.Display;
using TreeckoRemote.Core.Input;
using TreeckoRemote.Core.Security;
using TreeckoRemote.Core.Sessions;
using TreeckoRemote.Core.Storage;
using TreeckoRemote.Core.Treecko;

namespace TreeckoRemote.Agent.Services;

public sealed record EncoderCapabilities(bool H264, string? H264Implementation, bool Vp8);

/// <summary>The same-Wi-Fi HTTPS endpoint, when it is listening.</summary>
public sealed record LanEndpoint(int Port, string Fingerprint);

/// <summary>
/// Everything the agent runs on, wired once. The HTTP server, the WebSocket session
/// handler, and the tray all use the same instances. Tests build one with fakes.
/// </summary>
public sealed class AgentHost : IDisposable
{
    public required AgentPaths Paths { get; init; }
    public required SettingsStore Settings { get; init; }
    public required AgentStore Store { get; init; }
    public required AuditLog Audit { get; init; }
    public required ISecretStore Secrets { get; init; }
    public required PairingService Pairing { get; init; }
    public required AuthService Auth { get; init; }
    public required SessionManager Sessions { get; init; }
    public required IMonitorProvider Monitors { get; init; }
    public required IInputInjector Injector { get; init; }
    public required IDesktopActionExecutor Executor { get; init; }
    public required IDesktopContextProvider DesktopContext { get; init; }
    public required ExecutionEngine Executions { get; init; }
    public required TreeckoService Treecko { get; init; }
    public required TreeckoRequestAuthenticator TreeckoAuth { get; init; }
    public required ILoggerFactory LoggerFactory { get; init; }
    public FileLoggerProvider? FileLogs { get; init; }
    public EncoderCapabilities Encoders { get; set; } = new(false, null, false);
    public LanEndpoint? Lan { get; set; }

    /// <summary>Whether the PC has an address a phone can reach (LAN or Tailscale). Tests replace it.</summary>
    public Func<bool> NetworkReady { get; set; } = () => LanAddresses.Find().Count > 0 || Streaming.WebRtcPeer.TailscaleAddress() is not null;
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Live stats of the active stream, published by the session handler.</summary>
    public Func<object?>? ActiveStreamStats { get; set; }

    /// <summary>Lets the session handler follow the phone's monitor choice for AI actions.</summary>
    public Action<string?>? SetAiMonitor { get; set; }

    public static AgentHost Create(
        AgentPaths paths,
        IMonitorProvider monitors,
        IInputInjector injector,
        Func<IMonitorProvider, IInputInjector, ILogger, (IDesktopActionExecutor, IDesktopContextProvider)> automation,
        ISecretStore secrets,
        IPlannerFactory? planners = null,
        TimeProvider? time = null,
        FileLoggerProvider? fileLogs = null)
    {
        time ??= TimeProvider.System;
        var loggerFactory = Microsoft.Extensions.Logging.LoggerFactory.Create(b =>
        {
            b.SetMinimumLevel(LogLevel.Information);
            if (fileLogs is not null) b.AddProvider(fileLogs);
        });
        var settings = new SettingsStore(paths.Settings);
        var store = new AgentStore(paths.Database);
        var audit = new AuditLog(paths.Audit, time);
        var pairing = new PairingService(store, audit, time);
        var auth = new AuthService(store, audit, time, TimeSpan.FromMinutes(Math.Clamp(settings.Current.SessionTokenMinutes, 1, 120)));
        var sessions = new SessionManager(audit, time)
        {
            AllowTakeover = settings.Current.AllowTakeover,
        };
        sessions.RemoteAccessEnabled = settings.Current.RemoteAccessEnabled;
        var log = loggerFactory.CreateLogger("Automation");
        var (executor, context) = automation(monitors, injector, log);
        var policy = new SafetyPolicy(() => settings.Current.AllowedApplications);
        var engine = new ExecutionEngine(
            () => settings.Current.Ai,
            () => settings.Current.AllowedApplications,
            planners ?? new PlannerFactory(secrets),
            executor, context, policy, store, audit, loggerFactory.CreateLogger("Executions"), time);
        var treecko = new TreeckoService(engine, () => settings.Current.Treecko, settings.Current.DesktopId, audit);
        var treeckoAuth = new TreeckoRequestAuthenticator(() => secrets.Get(SecretNames.TreeckoSharedSecret), time);

        var host = new AgentHost
        {
            Paths = paths, Settings = settings, Store = store, Audit = audit, Secrets = secrets, Pairing = pairing, Auth = auth,
            Sessions = sessions, Monitors = monitors, Injector = injector, Executor = executor, DesktopContext = context,
            Executions = engine, Treecko = treecko, TreeckoAuth = treeckoAuth, LoggerFactory = loggerFactory, FileLogs = fileLogs, Time = time,
        };

        settings.Changed += s =>
        {
            sessions.AllowTakeover = s.AllowTakeover;
            sessions.RemoteAccessEnabled = s.RemoteAccessEnabled;
        };
        sessions.RemoteAccessChanged += enabled =>
        {
            if (settings.Current.RemoteAccessEnabled != enabled) settings.Update(s => s.RemoteAccessEnabled = enabled);
            if (!enabled) engine.CancelAll("Remote access was turned off.");
        };
        sessions.SessionEnded += (session, reason) => engine.CancelForSession(session.Id, "Session ended: " + reason);
        return host;
    }

    /// <summary>Revokes a paired device: blocks new logins, drops its tokens, ends its session.</summary>
    public bool RevokeDevice(string deviceId)
    {
        bool revoked = Store.RevokeDevice(deviceId, Time.GetUtcNow());
        Auth.RevokeTokens(deviceId);
        Sessions.EndDevice(deviceId, "This device's access was revoked on the PC.");
        if (revoked) Audit.Write("device.revoked", deviceId);
        return revoked;
    }

    public void Dispose()
    {
        Executions.CancelAll("Agent shutting down.");
        Sessions.EndAll("The agent is shutting down.");
        Store.Dispose();
        LoggerFactory.Dispose();
    }
}
