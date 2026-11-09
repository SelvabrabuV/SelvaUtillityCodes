using System.Security.Cryptography;
using TreeckoRemote.Core.Diagnostics;
using TreeckoRemote.Core.Storage;

namespace TreeckoRemote.Core.Security;

public enum PairingStatus { Pending, Approved, Rejected, Expired }

public sealed class PairingRequest
{
    public required string Id { get; init; }
    public required string Code { get; init; }
    public required string DeviceName { get; init; }
    public required byte[] PublicKeySpki { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }
    public PairingStatus Status { get; set; } = PairingStatus.Pending;
    public string? DeviceId { get; set; }
}

public sealed class PairingException(string message) : Exception(message);

/// <summary>
/// Pairs a phone with this PC. The phone sends its ECDSA P-256 public key. The agent shows
/// a dialog on the Windows desktop with the device name and a 6-digit code; the phone shows
/// the same code. Pairing only completes when someone at the PC approves it.
/// The phone's private key never leaves the phone (WebCrypto, non-extractable).
/// </summary>
public sealed class PairingService
{
    public static readonly TimeSpan RequestLifetime = TimeSpan.FromMinutes(3);
    public const int MaxPending = 5;
    public const int MaxRequestsPerMinute = 10;

    private readonly AgentStore _store;
    private readonly AuditLog _audit;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, PairingRequest> _requests = new(StringComparer.Ordinal);
    private readonly Queue<DateTimeOffset> _recent = new();
    private readonly object _gate = new();

    public PairingService(AgentStore store, AuditLog audit, TimeProvider? time = null)
    {
        _store = store;
        _audit = audit;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Raised when a phone asks to pair. The tray shows an approval dialog.</summary>
    public event Action<PairingRequest>? RequestCreated;

    public event Action<PairingRequest>? RequestResolved;

    public PairingRequest Create(string? deviceName, string? publicKeyBase64)
    {
        string name = SanitizeName(deviceName);
        byte[] spki = ParsePublicKey(publicKeyBase64);
        var now = _time.GetUtcNow();
        PairingRequest request;
        lock (_gate)
        {
            ExpireLocked(now);
            while (_recent.Count > 0 && now - _recent.Peek() > TimeSpan.FromMinutes(1)) _recent.Dequeue();
            if (_recent.Count >= MaxRequestsPerMinute) throw new PairingException("Too many pairing requests. Wait a minute and try again.");
            if (_requests.Values.Count(r => r.Status == PairingStatus.Pending) >= MaxPending)
                throw new PairingException("Too many pairing requests are waiting for approval.");
            _recent.Enqueue(now);
            request = new PairingRequest
            {
                Id = RandomIds.New(24),
                Code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6"),
                DeviceName = name,
                PublicKeySpki = spki,
                CreatedAt = now,
                ExpiresAt = now + RequestLifetime,
            };
            _requests[request.Id] = request;
        }
        _audit.Write("pairing.requested", detail: $"device name '{name}'");
        RequestCreated?.Invoke(request);
        return request;
    }

    public PairingRequest? Get(string requestId)
    {
        lock (_gate)
        {
            ExpireLocked(_time.GetUtcNow());
            return _requests.GetValueOrDefault(requestId);
        }
    }

    public IReadOnlyList<PairingRequest> Pending()
    {
        lock (_gate)
        {
            ExpireLocked(_time.GetUtcNow());
            return _requests.Values.Where(r => r.Status == PairingStatus.Pending).ToList();
        }
    }

    /// <summary>Approves a request. Must only be called from the local Windows UI.</summary>
    public DeviceRecord Approve(string requestId)
    {
        PairingRequest request;
        DeviceRecord device;
        lock (_gate)
        {
            ExpireLocked(_time.GetUtcNow());
            if (!_requests.TryGetValue(requestId, out request!) || request.Status != PairingStatus.Pending)
                throw new PairingException("This pairing request is no longer pending.");
            device = new DeviceRecord(RandomIds.New(16), request.DeviceName, request.PublicKeySpki, _time.GetUtcNow(), null, null);
            _store.AddDevice(device);
            request.Status = PairingStatus.Approved;
            request.DeviceId = device.Id;
        }
        _audit.Write("pairing.approved", device.Id, detail: $"device '{device.Name}'");
        RequestResolved?.Invoke(request);
        return device;
    }

    public void Reject(string requestId)
    {
        PairingRequest? request;
        lock (_gate)
        {
            if (!_requests.TryGetValue(requestId, out request) || request.Status != PairingStatus.Pending) return;
            request.Status = PairingStatus.Rejected;
        }
        _audit.Write("pairing.rejected", detail: $"device name '{request.DeviceName}'");
        RequestResolved?.Invoke(request);
    }

    private void ExpireLocked(DateTimeOffset now)
    {
        foreach (var r in _requests.Values.ToList())
        {
            if (r.Status == PairingStatus.Pending && now > r.ExpiresAt) r.Status = PairingStatus.Expired;
            // Keep resolved requests briefly so the phone can read the outcome, then drop them.
            if (now - r.CreatedAt > RequestLifetime + TimeSpan.FromMinutes(5)) _requests.Remove(r.Id);
        }
    }

    public static string SanitizeName(string? name)
    {
        var cleaned = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (cleaned.Length == 0) throw new PairingException("A device name is required.");
        return cleaned.Length > 64 ? cleaned[..64] : cleaned;
    }

    /// <summary>Accepts a base64 SubjectPublicKeyInfo for an ECDSA P-256 key and returns its bytes.</summary>
    public static byte[] ParsePublicKey(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64) || base64.Length > 512) throw new PairingException("A public key is required.");
        byte[] spki;
        try { spki = Convert.FromBase64String(base64); }
        catch (FormatException) { throw new PairingException("The public key is not valid base64."); }
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(spki, out int read);
            if (read != spki.Length) throw new PairingException("The public key has trailing data.");
            var p = ecdsa.ExportParameters(false);
            if (p.Curve.Oid?.Value != ECCurve.NamedCurves.nistP256.Oid.Value && p.Curve.Oid?.FriendlyName is not ("nistP256" or "ECDSA_P256"))
                throw new PairingException("The public key must be ECDSA P-256.");
        }
        catch (CryptographicException) { throw new PairingException("The public key is not a valid ECDSA key."); }
        return spki;
    }
}
