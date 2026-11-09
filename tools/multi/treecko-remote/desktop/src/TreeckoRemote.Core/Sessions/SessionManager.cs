using TreeckoRemote.Core.Diagnostics;

namespace TreeckoRemote.Core.Sessions;

public sealed class ControlSession
{
    private readonly CancellationTokenSource _cts = new();

    public required string Id { get; init; }
    public required string DeviceId { get; init; }
    public required string DeviceName { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset LastSeen { get; internal set; }
    public DateTimeOffset TokenExpiresAt { get; internal set; }
    public string? EndReason { get; internal set; }
    public bool IsEnded => EndReason is not null;

    /// <summary>Cancelled when the session ends. Stream, input, and AI work observe it.</summary>
    public CancellationToken Ending => _cts.Token;

    /// <summary>Called by the manager when it ends the session (e.g. close the WebSocket).</summary>
    internal Func<string, Task>? OnTerminate { get; init; }

    internal void Cancel()
    {
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
    }
}

public enum SessionBeginStatus { Started, Replaced, Busy, RemoteAccessDisabled }

public sealed record SessionBeginResult(SessionBeginStatus Status, ControlSession? Session, string? Message = null);

/// <summary>
/// Owns the single active controlling session. Rules:
///  - Remote access off: no new sessions; existing ones end.
///  - Same device reconnects: the old session ends ("replaced"), so a reconnect never
///    leaves two live sessions.
///  - Another device while one is active: rejected (busy), unless takeover is allowed.
///  - No heartbeat for <see cref="HeartbeatTimeout"/>, or token not refreshed before it
///    expires (plus a grace period): the session ends.
/// </summary>
public sealed class SessionManager
{
    public TimeSpan HeartbeatTimeout { get; init; } = TimeSpan.FromSeconds(20);
    public TimeSpan TokenGrace { get; init; } = TimeSpan.FromSeconds(30);

    private readonly AuditLog _audit;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private ControlSession? _active;
    private bool _remoteAccessEnabled = true;

    public SessionManager(AuditLog audit, TimeProvider? time = null)
    {
        _audit = audit;
        _time = time ?? TimeProvider.System;
    }

    public bool AllowTakeover { get; set; }

    public event Action<ControlSession>? SessionStarted;
    public event Action<ControlSession, string>? SessionEnded;
    public event Action<bool>? RemoteAccessChanged;

    public ControlSession? Active { get { lock (_gate) return _active; } }

    public bool RemoteAccessEnabled
    {
        get { lock (_gate) return _remoteAccessEnabled; }
        set
        {
            lock (_gate)
            {
                if (_remoteAccessEnabled == value) return;
                _remoteAccessEnabled = value;
            }
            _audit.Write(value ? "remote-access.enabled" : "remote-access.disabled");
            if (!value) EndAll("Remote access was turned off on the PC.");
            RemoteAccessChanged?.Invoke(value);
        }
    }

    public SessionBeginResult TryBegin(string deviceId, string deviceName, DateTimeOffset tokenExpiresAt, Func<string, Task>? onTerminate)
    {
        ControlSession? replaced = null;
        ControlSession session;
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (!_remoteAccessEnabled)
                return new SessionBeginResult(SessionBeginStatus.RemoteAccessDisabled, null, "Remote access is turned off on the PC.");
            if (_active is { IsEnded: false } current)
            {
                if (current.DeviceId == deviceId || AllowTakeover) replaced = current;
                else return new SessionBeginResult(SessionBeginStatus.Busy, null, $"Another device ({current.DeviceName}) is in control.");
            }
            session = new ControlSession
            {
                Id = Security.RandomIds.New(12),
                DeviceId = deviceId,
                DeviceName = deviceName,
                StartedAt = now,
                LastSeen = now,
                TokenExpiresAt = tokenExpiresAt,
                OnTerminate = onTerminate,
            };
            _active = session;
        }
        if (replaced is not null) Finish(replaced, "Replaced by a new connection from " + (replaced.DeviceId == deviceId ? "the same device." : deviceName + "."));
        _audit.Write("session.started", deviceId, session.Id, replaced is null ? null : "replaced " + replaced.Id);
        SessionStarted?.Invoke(session);
        return new SessionBeginResult(replaced is null ? SessionBeginStatus.Started : SessionBeginStatus.Replaced, session);
    }

    public void Touch(ControlSession session)
    {
        lock (_gate) session.LastSeen = _time.GetUtcNow();
    }

    public void RefreshToken(ControlSession session, DateTimeOffset expiresAt)
    {
        lock (_gate)
        {
            session.TokenExpiresAt = expiresAt;
            session.LastSeen = _time.GetUtcNow();
        }
    }

    public void End(ControlSession session, string reason) => Finish(session, reason);

    public void EndAll(string reason)
    {
        ControlSession? s;
        lock (_gate) s = _active;
        if (s is not null) Finish(s, reason);
    }

    public void EndDevice(string deviceId, string reason)
    {
        ControlSession? s;
        lock (_gate) s = _active?.DeviceId == deviceId ? _active : null;
        if (s is not null) Finish(s, reason);
    }

    /// <summary>Ends a session that missed heartbeats or let its token lapse. Returns true if one ended.</summary>
    public bool CheckTimeouts()
    {
        ControlSession? s;
        string? reason = null;
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            s = _active;
            if (s is null || s.IsEnded) return false;
            if (now - s.LastSeen > HeartbeatTimeout) reason = "Connection timed out (no heartbeat).";
            else if (now > s.TokenExpiresAt + TokenGrace) reason = "Session credentials expired.";
        }
        if (reason is null) return false;
        Finish(s, reason);
        return true;
    }

    private void Finish(ControlSession session, string reason)
    {
        lock (_gate)
        {
            if (session.IsEnded) return;
            session.EndReason = reason;
            if (ReferenceEquals(_active, session)) _active = null;
        }
        // Tell the connection first (it queues a "session-ended" message), then cancel its work.
        try { session.OnTerminate?.Invoke(reason); } catch { /* best effort */ }
        session.Cancel();
        _audit.Write("session.ended", session.DeviceId, session.Id, reason);
        SessionEnded?.Invoke(session, reason);
    }
}
