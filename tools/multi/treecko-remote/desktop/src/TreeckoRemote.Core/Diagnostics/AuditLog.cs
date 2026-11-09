using System.Collections.Concurrent;
using System.Text.Json;
using TreeckoRemote.Core.Contracts;

namespace TreeckoRemote.Core.Diagnostics;

public sealed record AuditEntry(DateTimeOffset Time, string Event, string? DeviceId, string? SessionId, string? Detail);

/// <summary>
/// Security audit trail: pairing, authentication, session start/end, revocations,
/// AI executions. Writes JSON lines. Never pass secrets, tokens, typed text, or
/// screenshots in <c>detail</c>; callers pass short descriptions only.
/// </summary>
public sealed class AuditLog
{
    private readonly string? _path;
    private readonly TimeProvider _time;
    private readonly ConcurrentQueue<AuditEntry> _recent = new();
    private readonly object _fileGate = new();
    private const int RecentCapacity = 500;

    public AuditLog(string? path, TimeProvider? time = null)
    {
        _path = path;
        _time = time ?? TimeProvider.System;
        if (_path is not null) Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
    }

    public event Action<AuditEntry>? Written;

    public void Write(string evt, string? deviceId = null, string? sessionId = null, string? detail = null)
    {
        var entry = new AuditEntry(_time.GetUtcNow(), evt, deviceId, sessionId, Truncate(detail, 300));
        _recent.Enqueue(entry);
        while (_recent.Count > RecentCapacity && _recent.TryDequeue(out _)) { }
        if (_path is not null)
        {
            try
            {
                lock (_fileGate) File.AppendAllText(_path, JsonSerializer.Serialize(entry, JsonDefaults.Options) + Environment.NewLine);
            }
            catch (IOException) { /* audit must not crash the agent */ }
        }
        Written?.Invoke(entry);
    }

    public IReadOnlyList<AuditEntry> Recent(int count = 100) => _recent.Reverse().Take(count).ToList();

    private static string? Truncate(string? s, int max) => s is null || s.Length <= max ? s : s[..max] + "…";
}
