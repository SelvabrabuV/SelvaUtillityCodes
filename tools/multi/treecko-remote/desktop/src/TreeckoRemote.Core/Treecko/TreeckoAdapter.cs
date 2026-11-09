using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TreeckoRemote.Core.Ai;
using TreeckoRemote.Core.Diagnostics;

namespace TreeckoRemote.Core.Treecko;

/// <summary>Request from the Treecko assistant. Mirrors the TypeScript contract in docs/treecko-integration.md.</summary>
public sealed class TreeckoDesktopRequest
{
    public string RequestId { get; set; } = "";
    public string DesktopId { get; set; } = "";
    public string Instruction { get; set; } = "";
    /// <summary>"ai": plan with the configured provider. "manual": run <see cref="Actions"/> as given.</summary>
    public string Mode { get; set; } = "ai";
    public bool RequireConfirmation { get; set; } = true;
    public List<TreeckoAction>? Actions { get; set; }
}

public sealed class TreeckoAction
{
    public string? Id { get; set; }
    public string Type { get; set; } = "";
    public Dictionary<string, JsonElement>? Parameters { get; set; }
}

public sealed class TreeckoSettings
{
    public bool Enabled { get; set; }
    /// <summary>When false (default), the policy forces confirmation on the phone or tray for every Treecko request.</summary>
    public bool AllowUnconfirmed { get; set; }
}

public sealed record TreeckoRequestStatus(
    string RequestId,
    string ExecutionId,
    string State,
    string? Reply,
    string? Error,
    string? ErrorKind,
    IReadOnlyList<string> ConfirmationReasons,
    IReadOnlyList<TreeckoStepStatus> Steps,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static TreeckoRequestStatus From(ExecutionSnapshot raw)
    {
        var s = raw.Sanitized();
        return new TreeckoRequestStatus(s.ExternalRequestId ?? "", s.Id, ExecutionStates.Name(s.State), s.Reply, s.Error, s.ErrorKind,
            s.ConfirmationReasons, s.Steps.Select(x => new TreeckoStepStatus(x.Index, x.ActionType, ExecutionStates.Name(x.State), x.Summary, x.Error, x.Verified)).ToList(),
            s.CreatedAt, s.UpdatedAt);
    }
}

public sealed record TreeckoStepStatus(int Index, string Type, string State, string Summary, string? Error, bool? Verified);

public sealed class TreeckoRequestException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>
/// Maps Treecko requests to executions. Treecko cannot bypass anything: requests go through
/// the same validation, safety policy, confirmation, and verification as phone requests.
/// </summary>
public sealed class TreeckoService
{
    private static readonly Regex IdPattern = new("^[A-Za-z0-9._:-]{1,64}$", RegexOptions.Compiled);
    private readonly ExecutionEngine _engine;
    private readonly Func<TreeckoSettings> _settings;
    private readonly string _desktopId;
    private readonly AuditLog _audit;

    public TreeckoService(ExecutionEngine engine, Func<TreeckoSettings> settings, string desktopId, AuditLog audit)
    {
        _engine = engine;
        _settings = settings;
        _desktopId = desktopId;
        _audit = audit;
    }

    public TreeckoRequestStatus Submit(TreeckoDesktopRequest req)
    {
        if (!IdPattern.IsMatch(req.RequestId ?? "")) throw new TreeckoRequestException(400, "requestId must be 1-64 characters of letters, digits, . _ : -");
        if (!string.Equals(req.DesktopId, _desktopId, StringComparison.Ordinal)) throw new TreeckoRequestException(404, "Unknown desktopId.");
        if (req.Mode is not ("ai" or "manual")) throw new TreeckoRequestException(400, "mode must be \"ai\" or \"manual\".");

        // Idempotent: the same requestId returns the existing execution.
        var existing = _engine.FindExternal(ExecutionOrigin.Treecko, req.RequestId!);
        if (existing is not null) return TreeckoRequestStatus.From(existing);

        List<DesktopAction>? manual = null;
        if (req.Mode == "manual")
        {
            if (req.Actions is not { Count: > 0 }) throw new TreeckoRequestException(400, "manual mode needs a non-empty actions array.");
            if (req.Actions.Count > PlanParser.MaxActionsPerPlan) throw new TreeckoRequestException(400, $"At most {PlanParser.MaxActionsPerPlan} actions.");
            manual = req.Actions.Select((a, i) => new DesktopAction
            {
                Id = string.IsNullOrWhiteSpace(a.Id) ? $"t{i + 1}" : a.Id!,
                Type = a.Type ?? "",
                Parameters = a.Parameters ?? new(),
            }).ToList();
            foreach (var a in manual)
            {
                var errors = ActionCatalog.Validate(a);
                if (errors.Count > 0) throw new TreeckoRequestException(400, string.Join(" ", errors));
            }
        }
        else if (string.IsNullOrWhiteSpace(req.Instruction)) throw new TreeckoRequestException(400, "instruction is required in ai mode.");

        bool requireConfirmation = req.RequireConfirmation || !_settings().AllowUnconfirmed;
        try
        {
            var snapshot = _engine.Start(req.Instruction ?? "", new ExecutionOrigin(ExecutionOrigin.Treecko, null, "treecko", req.RequestId), requireConfirmation, manual);
            _audit.Write("treecko.request", "treecko", detail: $"{req.RequestId} -> {snapshot.Id} ({req.Mode})");
            return TreeckoRequestStatus.From(snapshot);
        }
        catch (ExecutionRejectedException ex)
        {
            throw new TreeckoRequestException(409, ex.Message);
        }
    }

    public TreeckoRequestStatus? Status(string requestId)
    {
        var s = _engine.FindExternal(ExecutionOrigin.Treecko, requestId);
        return s is null ? null : TreeckoRequestStatus.From(s);
    }

    public bool Cancel(string requestId)
    {
        var s = _engine.FindExternal(ExecutionOrigin.Treecko, requestId);
        if (s is null) return false;
        _audit.Write("treecko.cancel", "treecko", detail: requestId);
        return _engine.Cancel(s.Id, "Cancelled by Treecko.");
    }
}

/// <summary>
/// HMAC-SHA256 request signing for the Treecko integration.
///
/// Headers:
///   X-Treecko-Timestamp: unix seconds
///   X-Treecko-Nonce:     random string, 16-64 chars, single use
///   X-Treecko-Signature: base64(HMAC-SHA256(secret, canonical))
///
/// canonical = METHOD \n PATH(with query) \n TIMESTAMP \n NONCE \n hex(SHA256(body))
///
/// Requests outside ±5 minutes or with a reused nonce are rejected (replay protection).
/// </summary>
public sealed class TreeckoRequestAuthenticator
{
    public static readonly TimeSpan MaxSkew = TimeSpan.FromMinutes(5);
    private readonly Func<string?> _secret;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, DateTimeOffset> _nonces = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public TreeckoRequestAuthenticator(Func<string?> secret, TimeProvider? time = null)
    {
        _secret = secret;
        _time = time ?? TimeProvider.System;
    }

    public static string Canonical(string method, string pathAndQuery, string timestamp, string nonce, ReadOnlySpan<byte> body) =>
        $"{method.ToUpperInvariant()}\n{pathAndQuery}\n{timestamp}\n{nonce}\n{Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant()}";

    public static string Sign(string secret, string canonical) =>
        Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(canonical)));

    /// <summary>Returns null when valid, otherwise a short reason.</summary>
    public string? Verify(string method, string pathAndQuery, string? timestamp, string? nonce, string? signature, ReadOnlySpan<byte> body)
    {
        var secret = _secret();
        if (string.IsNullOrEmpty(secret)) return "Treecko integration has no shared secret configured.";
        if (timestamp is null || nonce is null || signature is null) return "Missing signature headers.";
        if (!long.TryParse(timestamp, out var ts)) return "Bad timestamp.";
        var now = _time.GetUtcNow();
        var when = DateTimeOffset.FromUnixTimeSeconds(ts);
        if ((now - when).Duration() > MaxSkew) return "Timestamp is outside the allowed window.";
        if (nonce.Length is < 16 or > 64) return "Bad nonce.";

        var expected = Convert.FromBase64String(Sign(secret, Canonical(method, pathAndQuery, timestamp, nonce, body)));
        byte[] given;
        try { given = Convert.FromBase64String(signature); } catch (FormatException) { return "Bad signature encoding."; }
        if (!CryptographicOperations.FixedTimeEquals(expected, given)) return "Signature mismatch.";

        lock (_gate)
        {
            foreach (var k in _nonces.Where(kv => now - kv.Value > MaxSkew * 2).Select(kv => kv.Key).ToList()) _nonces.Remove(k);
            if (!_nonces.TryAdd(nonce, now)) return "Nonce already used.";
        }
        return null;
    }
}
