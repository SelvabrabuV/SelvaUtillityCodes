using System.Security.Cryptography;
using System.Text;
using TreeckoRemote.Core.Diagnostics;
using TreeckoRemote.Core.Storage;

namespace TreeckoRemote.Core.Security;

public sealed record AuthChallenge(string ChallengeId, string DeviceId, string Nonce, DateTimeOffset ExpiresAt);

public sealed record SessionToken(string DeviceId, string DeviceName, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt);

public sealed record IssuedToken(string Token, DateTimeOffset ExpiresAt);

public sealed class AuthException(string message) : Exception(message);

/// <summary>
/// Device authentication by challenge-response.
///
/// 1. Phone asks for a challenge for its device id. The agent returns a random nonce
///    that expires in 60 seconds and can be used once.
/// 2. Phone signs "treecko-remote-auth-v1|deviceId|challengeId|nonce" with its private
///    key (ECDSA P-256, SHA-256, IEEE P1363 signature as WebCrypto produces).
/// 3. Agent verifies the signature with the stored public key and issues a random bearer
///    token that expires after <see cref="TokenLifetime"/>. Only the SHA-256 of the token is kept.
///
/// Replay protection: a challenge is deleted on first use, success or failure, and expires quickly.
/// </summary>
public sealed class AuthService
{
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromSeconds(60);
    public const string SignaturePrefix = "treecko-remote-auth-v1";
    public const int MaxOutstandingChallenges = 64;

    private readonly AgentStore _store;
    private readonly AuditLog _audit;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, AuthChallenge> _challenges = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SessionToken> _tokens = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public AuthService(AgentStore store, AuditLog audit, TimeProvider? time = null, TimeSpan? tokenLifetime = null)
    {
        _store = store;
        _audit = audit;
        _time = time ?? TimeProvider.System;
        TokenLifetime = tokenLifetime ?? TimeSpan.FromMinutes(10);
    }

    public TimeSpan TokenLifetime { get; }

    public AuthChallenge CreateChallenge(string? deviceId)
    {
        // Same answer for unknown and revoked devices; do not reveal which ids exist.
        var device = string.IsNullOrEmpty(deviceId) ? null : _store.GetDevice(deviceId);
        if (device is null || !device.IsActive) throw new AuthException("This device is not paired with this PC.");
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            PurgeLocked(now);
            if (_challenges.Count >= MaxOutstandingChallenges) throw new AuthException("Too many outstanding challenges. Try again shortly.");
            var c = new AuthChallenge(RandomIds.New(16), device.Id, RandomIds.New(32), now + ChallengeLifetime);
            _challenges[c.ChallengeId] = c;
            return c;
        }
    }

    public IssuedToken Authenticate(string? deviceId, string? challengeId, string? signatureBase64)
    {
        var now = _time.GetUtcNow();
        AuthChallenge? challenge;
        lock (_gate)
        {
            if (challengeId is null || !_challenges.Remove(challengeId, out challenge)) challenge = null;
        }
        if (challenge is null || challenge.DeviceId != deviceId || now > challenge.ExpiresAt)
        {
            _audit.Write("auth.failed", deviceId, detail: "unknown, reused, or expired challenge");
            throw new AuthException("The challenge is unknown, already used, or expired.");
        }
        var device = _store.GetDevice(challenge.DeviceId);
        if (device is null || !device.IsActive)
        {
            _audit.Write("auth.failed", deviceId, detail: "device revoked");
            throw new AuthException("This device is not paired with this PC.");
        }
        if (!VerifySignature(device.PublicKeySpki, BuildPayload(device.Id, challenge.ChallengeId, challenge.Nonce), signatureBase64))
        {
            _audit.Write("auth.failed", deviceId, detail: "bad signature");
            throw new AuthException("The signature is not valid.");
        }

        string token = RandomIds.New(32);
        var expires = now + TokenLifetime;
        lock (_gate)
        {
            PurgeLocked(now);
            _tokens[RandomIds.Sha256Hex(token)] = new SessionToken(device.Id, device.Name, now, expires);
        }
        _store.TouchDevice(device.Id, now);
        _audit.Write("auth.succeeded", device.Id);
        return new IssuedToken(token, expires);
    }

    public SessionToken? Validate(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 128) return null;
        var now = _time.GetUtcNow();
        SessionToken? info;
        lock (_gate)
        {
            if (!_tokens.TryGetValue(RandomIds.Sha256Hex(token), out info)) return null;
            if (now > info.ExpiresAt)
            {
                _tokens.Remove(RandomIds.Sha256Hex(token));
                return null;
            }
        }
        var device = _store.GetDevice(info.DeviceId);
        return device is { IsActive: true } ? info : null;
    }

    /// <summary>Drops every token for a device, e.g. after revocation.</summary>
    public void RevokeTokens(string deviceId)
    {
        lock (_gate)
        {
            foreach (var key in _tokens.Where(kv => kv.Value.DeviceId == deviceId).Select(kv => kv.Key).ToList())
                _tokens.Remove(key);
        }
    }

    public static byte[] BuildPayload(string deviceId, string challengeId, string nonce) =>
        Encoding.UTF8.GetBytes($"{SignaturePrefix}|{deviceId}|{challengeId}|{nonce}");

    public static bool VerifySignature(byte[] spki, byte[] payload, string? signatureBase64)
    {
        if (string.IsNullOrEmpty(signatureBase64) || signatureBase64.Length > 256) return false;
        byte[] sig;
        try { sig = Convert.FromBase64String(signatureBase64); }
        catch (FormatException) { return false; }
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(spki, out _);
            // WebCrypto emits r||s (IEEE P1363). Accept DER too for non-browser clients.
            return ecdsa.VerifyData(payload, sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
                || ecdsa.VerifyData(payload, sig, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private void PurgeLocked(DateTimeOffset now)
    {
        foreach (var k in _challenges.Where(kv => now > kv.Value.ExpiresAt).Select(kv => kv.Key).ToList()) _challenges.Remove(k);
        foreach (var k in _tokens.Where(kv => now > kv.Value.ExpiresAt).Select(kv => kv.Key).ToList()) _tokens.Remove(k);
    }
}
