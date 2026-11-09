using Microsoft.Extensions.Time.Testing;
using TreeckoRemote.Core.Diagnostics;
using TreeckoRemote.Core.Security;
using TreeckoRemote.Core.Sessions;
using TreeckoRemote.Core.Storage;

namespace TreeckoRemote.Tests.Core;

public sealed class SecurityTests : IDisposable
{
    private readonly AgentStore _store = new(":memory:");
    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-11-09T10:00:00Z"));
    private readonly AuditLog _audit;
    private readonly PairingService _pairing;
    private readonly AuthService _auth;
    private readonly FakePhoneKey _phone = new();

    public SecurityTests()
    {
        _audit = new AuditLog(null, _time);
        _pairing = new PairingService(_store, _audit, _time);
        _auth = new AuthService(_store, _audit, _time, TimeSpan.FromMinutes(10));
    }

    private string Pair()
    {
        var req = _pairing.Create("Pixel 8", _phone.PublicKeyBase64);
        return _pairing.Approve(req.Id).Id;
    }

    private IssuedToken SignIn(string deviceId)
    {
        var c = _auth.CreateChallenge(deviceId);
        return _auth.Authenticate(deviceId, c.ChallengeId, _phone.Sign(deviceId, c.ChallengeId, c.Nonce));
    }

    [Fact]
    public void Pairing_needs_local_approval_and_shows_a_six_digit_code()
    {
        PairingRequest? raised = null;
        _pairing.RequestCreated += r => raised = r;
        var req = _pairing.Create("  Pixel 8\u0007 ", _phone.PublicKeyBase64);
        Assert.Same(req, raised);
        Assert.Matches("^[0-9]{6}$", req.Code);
        Assert.Equal("Pixel 8", req.DeviceName);
        Assert.Equal(PairingStatus.Pending, _pairing.Get(req.Id)!.Status);
        Assert.Empty(_store.ListDevices());
        var device = _pairing.Approve(req.Id);
        Assert.Equal(PairingStatus.Approved, _pairing.Get(req.Id)!.Status);
        Assert.Equal(device.Id, _pairing.Get(req.Id)!.DeviceId);
        Assert.Single(_store.ListDevices());
    }

    [Fact]
    public void Rejected_or_expired_requests_cannot_be_approved()
    {
        var a = _pairing.Create("A", _phone.PublicKeyBase64);
        _pairing.Reject(a.Id);
        Assert.Throws<PairingException>(() => _pairing.Approve(a.Id));
        var b = _pairing.Create("B", _phone.PublicKeyBase64);
        _time.Advance(PairingService.RequestLifetime + TimeSpan.FromSeconds(1));
        Assert.Equal(PairingStatus.Expired, _pairing.Get(b.Id)!.Status);
        Assert.Throws<PairingException>(() => _pairing.Approve(b.Id));
    }

    [Theory]
    [InlineData("not base64!")]
    [InlineData("")]
    [InlineData("AAAA")]
    public void Invalid_public_keys_are_rejected(string key)
    {
        Assert.Throws<PairingException>(() => _pairing.Create("X", key));
    }

    [Fact]
    public void Non_p256_keys_are_rejected()
    {
        using var p384 = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP384);
        Assert.Throws<PairingException>(() => _pairing.Create("X", Convert.ToBase64String(p384.ExportSubjectPublicKeyInfo())));
    }

    [Fact]
    public void Pairing_requests_are_rate_limited()
    {
        for (int i = 0; i < PairingService.MaxPending; i++) _pairing.Create("P" + i, _phone.PublicKeyBase64);
        Assert.Throws<PairingException>(() => _pairing.Create("one too many", _phone.PublicKeyBase64));
    }

    [Fact]
    public void Signed_challenge_yields_a_short_lived_token()
    {
        var id = Pair();
        var t = SignIn(id);
        Assert.Equal(_time.GetUtcNow() + TimeSpan.FromMinutes(10), t.ExpiresAt);
        Assert.Equal(id, _auth.Validate(t.Token)!.DeviceId);
        _time.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));
        Assert.Null(_auth.Validate(t.Token));
    }

    [Fact]
    public void A_challenge_cannot_be_replayed()
    {
        var id = Pair();
        var c = _auth.CreateChallenge(id);
        var sig = _phone.Sign(id, c.ChallengeId, c.Nonce);
        _auth.Authenticate(id, c.ChallengeId, sig);
        Assert.Throws<AuthException>(() => _auth.Authenticate(id, c.ChallengeId, sig));
    }

    [Fact]
    public void Expired_challenges_are_refused()
    {
        var id = Pair();
        var c = _auth.CreateChallenge(id);
        _time.Advance(AuthService.ChallengeLifetime + TimeSpan.FromSeconds(1));
        Assert.Throws<AuthException>(() => _auth.Authenticate(id, c.ChallengeId, _phone.Sign(id, c.ChallengeId, c.Nonce)));
    }

    [Fact]
    public void A_different_key_cannot_sign_in_as_a_paired_device()
    {
        var id = Pair();
        using var attacker = new FakePhoneKey();
        var c = _auth.CreateChallenge(id);
        Assert.Throws<AuthException>(() => _auth.Authenticate(id, c.ChallengeId, attacker.Sign(id, c.ChallengeId, c.Nonce)));
        // The failed attempt consumed the challenge too.
        Assert.Throws<AuthException>(() => _auth.Authenticate(id, c.ChallengeId, _phone.Sign(id, c.ChallengeId, c.Nonce)));
    }

    [Fact]
    public void Unknown_devices_cannot_get_a_challenge()
    {
        Assert.Throws<AuthException>(() => _auth.CreateChallenge("nope"));
        Assert.Throws<AuthException>(() => _auth.CreateChallenge(null));
    }

    [Fact]
    public void Revocation_blocks_new_and_existing_tokens()
    {
        var id = Pair();
        var t = SignIn(id);
        _store.RevokeDevice(id, _time.GetUtcNow());
        Assert.Null(_auth.Validate(t.Token));
        Assert.Throws<AuthException>(() => _auth.CreateChallenge(id));
    }

    [Fact]
    public void Signature_for_another_device_id_is_rejected()
    {
        var id = Pair();
        var c = _auth.CreateChallenge(id);
        Assert.Throws<AuthException>(() => _auth.Authenticate("other", c.ChallengeId, _phone.Sign("other", c.ChallengeId, c.Nonce)));
    }

    [Fact]
    public void Dpapi_secret_store_round_trips_and_is_encrypted_on_disk()
    {
        using var dir = new TempDir();
        var path = System.IO.Path.Combine(dir.Path, "secrets.dat");
        var store = new TreeckoRemote.Windows.Security.DpapiSecretStore(path);
        store.Set(SecretNames.AnthropicKey, "sk-ant-test-123");
        Assert.DoesNotContain("sk-ant-test-123", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path)));
        Assert.Equal("sk-ant-test-123", new TreeckoRemote.Windows.Security.DpapiSecretStore(path).Get(SecretNames.AnthropicKey));
        store.Set(SecretNames.AnthropicKey, null);
        Assert.False(new TreeckoRemote.Windows.Security.DpapiSecretStore(path).Has(SecretNames.AnthropicKey));
    }

    public void Dispose()
    {
        _phone.Dispose();
        _store.Dispose();
    }
}

public sealed class SessionManagerTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly SessionManager _sessions;
    private readonly List<string> _terminated = [];

    public SessionManagerTests() => _sessions = new SessionManager(new AuditLog(null, _time), _time);

    private SessionBeginResult Begin(string device) =>
        _sessions.TryBegin(device, device + "-name", _time.GetUtcNow().AddMinutes(10), r => { _terminated.Add(device + ": " + r); return Task.CompletedTask; });

    [Fact]
    public void Only_one_device_controls_at_a_time()
    {
        Assert.Equal(SessionBeginStatus.Started, Begin("a").Status);
        var b = Begin("b");
        Assert.Equal(SessionBeginStatus.Busy, b.Status);
        Assert.Null(b.Session);
        Assert.Equal("a", _sessions.Active!.DeviceId);
    }

    [Fact]
    public void Reconnecting_device_replaces_its_old_session_without_duplicates()
    {
        var first = Begin("a").Session!;
        var second = Begin("a");
        Assert.Equal(SessionBeginStatus.Replaced, second.Status);
        Assert.True(first.IsEnded);
        Assert.True(first.Ending.IsCancellationRequested);
        Assert.Same(second.Session, _sessions.Active);
        Assert.Single(_terminated);
    }

    [Fact]
    public void Takeover_can_be_allowed()
    {
        _sessions.AllowTakeover = true;
        Begin("a");
        Assert.Equal(SessionBeginStatus.Replaced, Begin("b").Status);
        Assert.Equal("b", _sessions.Active!.DeviceId);
    }

    [Fact]
    public void Missing_heartbeats_end_the_session()
    {
        var s = Begin("a").Session!;
        _time.Advance(TimeSpan.FromSeconds(15));
        _sessions.Touch(s);
        _time.Advance(TimeSpan.FromSeconds(15));
        Assert.False(_sessions.CheckTimeouts());
        _time.Advance(TimeSpan.FromSeconds(6));
        Assert.True(_sessions.CheckTimeouts());
        Assert.Contains("heartbeat", s.EndReason);
        Assert.Null(_sessions.Active);
    }

    [Fact]
    public void Session_expires_when_the_token_is_not_refreshed()
    {
        var s = Begin("a").Session!;
        for (int i = 0; i < 45; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(16));
            _sessions.Touch(s);
            _sessions.CheckTimeouts();
        }
        Assert.True(s.IsEnded);
        Assert.Contains("expired", s.EndReason);
    }

    [Fact]
    public void Refreshing_the_token_keeps_the_session_alive()
    {
        var s = Begin("a").Session!;
        for (int i = 0; i < 80; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(15));
            _sessions.Touch(s);
            if (i % 20 == 0) _sessions.RefreshToken(s, _time.GetUtcNow().AddMinutes(10));
            Assert.False(_sessions.CheckTimeouts());
        }
        Assert.False(s.IsEnded);
    }

    [Fact]
    public void Turning_remote_access_off_ends_and_blocks_sessions()
    {
        var s = Begin("a").Session!;
        _sessions.RemoteAccessEnabled = false;
        Assert.True(s.IsEnded);
        Assert.Equal(SessionBeginStatus.RemoteAccessDisabled, Begin("a").Status);
        _sessions.RemoteAccessEnabled = true;
        Assert.Equal(SessionBeginStatus.Started, Begin("a").Status);
    }

    [Fact]
    public void Ending_a_device_only_ends_that_device()
    {
        Begin("a");
        _sessions.EndDevice("b", "revoked");
        Assert.NotNull(_sessions.Active);
        _sessions.EndDevice("a", "revoked");
        Assert.Null(_sessions.Active);
    }
}
