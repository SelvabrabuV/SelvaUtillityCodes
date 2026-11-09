using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using TreeckoRemote.Core.Ai;
using TreeckoRemote.Core.Diagnostics;
using TreeckoRemote.Core.Storage;
using TreeckoRemote.Core.Treecko;

namespace TreeckoRemote.Tests.Core;

public sealed class TreeckoAuthTests
{
    private const string Secret = "s3cret-shared-value-for-tests";
    private readonly FakeTimeProvider _time = new(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
    private TreeckoRequestAuthenticator Auth => new(() => Secret, _time);

    private (string ts, string nonce, string sig) SignFor(string method, string path, string body, long? ts = null, string? nonce = null)
    {
        var t = (ts ?? _time.GetUtcNow().ToUnixTimeSeconds()).ToString();
        var n = nonce ?? Guid.NewGuid().ToString("N");
        var canonical = TreeckoRequestAuthenticator.Canonical(method, path, t, n, Encoding.UTF8.GetBytes(body));
        return (t, n, TreeckoRequestAuthenticator.Sign(Secret, canonical));
    }

    [Fact]
    public void Valid_signature_passes_once()
    {
        var auth = Auth;
        var (ts, nonce, sig) = SignFor("POST", "/api/treecko/v1/requests", "{}");
        Assert.Null(auth.Verify("POST", "/api/treecko/v1/requests", ts, nonce, sig, "{}"u8));
        Assert.Equal("Nonce already used.", auth.Verify("POST", "/api/treecko/v1/requests", ts, nonce, sig, "{}"u8));
    }

    [Fact]
    public void Tampered_body_path_or_method_fails()
    {
        var (ts, nonce, sig) = SignFor("POST", "/api/treecko/v1/requests", "{\"a\":1}");
        Assert.NotNull(Auth.Verify("POST", "/api/treecko/v1/requests", ts, nonce, sig, "{\"a\":2}"u8));
        Assert.NotNull(Auth.Verify("POST", "/api/treecko/v1/requests/x/cancel", ts, nonce, sig, "{\"a\":1}"u8));
        Assert.NotNull(Auth.Verify("GET", "/api/treecko/v1/requests", ts, nonce, sig, "{\"a\":1}"u8));
    }

    [Fact]
    public void Old_or_future_timestamps_fail()
    {
        var now = _time.GetUtcNow().ToUnixTimeSeconds();
        var (ts, nonce, sig) = SignFor("GET", "/x", "", now - 400);
        Assert.NotNull(Auth.Verify("GET", "/x", ts, nonce, sig, ""u8));
        (ts, nonce, sig) = SignFor("GET", "/x", "", now + 400);
        Assert.NotNull(Auth.Verify("GET", "/x", ts, nonce, sig, ""u8));
    }

    [Fact]
    public void Missing_secret_or_headers_fail()
    {
        Assert.NotNull(new TreeckoRequestAuthenticator(() => null, _time).Verify("GET", "/x", "1", "n", "s", ""u8));
        Assert.NotNull(Auth.Verify("GET", "/x", null, null, null, ""u8));
    }
}

public sealed class TreeckoServiceTests : IDisposable
{
    private readonly AgentStore _store = new(":memory:");
    private readonly FakeDesktop _desktop = new();
    private readonly FakePlanner _planner = new();
    private readonly AiSettings _ai = new() { Enabled = true, AutoExecute = true };
    private readonly TreeckoSettings _treecko = new() { Enabled = true, AllowUnconfirmed = true };
    private readonly ExecutionEngine _engine;
    private readonly TreeckoService _service;

    public TreeckoServiceTests()
    {
        _engine = new ExecutionEngine(() => _ai, () => AllowedApplication.Defaults(), new FakePlannerFactory(_planner), _desktop, _desktop,
            new SafetyPolicy(() => AllowedApplication.Defaults()), _store, new AuditLog(null));
        _service = new TreeckoService(_engine, () => _treecko, "desk-1", new AuditLog(null));
    }

    private static TreeckoDesktopRequest Manual(string id, params (string type, object p)[] actions) => new()
    {
        RequestId = id,
        DesktopId = "desk-1",
        Mode = "manual",
        RequireConfirmation = false,
        Actions = actions.Select(a => new TreeckoAction
        {
            Type = a.type,
            Parameters = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(a.p)),
        }).ToList(),
    };

    [Fact]
    public async Task Manual_request_runs_and_reports_sanitized_status()
    {
        var st = _service.Submit(Manual("req-1", ("launch_allowed_application", new { app = "notepad" }), ("type_text", new { text = "secret text" })));
        await _engine.WaitAsync(st.ExecutionId);
        var status = _service.Status("req-1")!;
        Assert.Equal("COMPLETED", status.State);
        Assert.Equal(2, status.Steps.Count);
        Assert.DoesNotContain("secret text", JsonSerializer.Serialize(status));
    }

    [Fact]
    public async Task Submitting_the_same_request_id_is_idempotent()
    {
        var a = _service.Submit(Manual("req-2", ("wait", new { ms = 1 })));
        await _engine.WaitAsync(a.ExecutionId);
        var b = _service.Submit(Manual("req-2", ("wait", new { ms = 1 })));
        Assert.Equal(a.ExecutionId, b.ExecutionId);
        Assert.Single(_desktop.Executed);
    }

    [Fact]
    public void Wrong_desktop_bad_mode_and_invalid_actions_are_rejected()
    {
        Assert.Equal(404, Assert.Throws<TreeckoRequestException>(() => _service.Submit(new TreeckoDesktopRequest { RequestId = "a", DesktopId = "other", Instruction = "x" })).Status);
        Assert.Equal(400, Assert.Throws<TreeckoRequestException>(() => _service.Submit(new TreeckoDesktopRequest { RequestId = "b", DesktopId = "desk-1", Mode = "god" })).Status);
        Assert.Equal(400, Assert.Throws<TreeckoRequestException>(() => _service.Submit(Manual("c", ("run_shell", new { cmd = "x" })))).Status);
        Assert.Equal(400, Assert.Throws<TreeckoRequestException>(() => _service.Submit(new TreeckoDesktopRequest { RequestId = "bad id!", DesktopId = "desk-1", Instruction = "x" })).Status);
    }

    [Fact]
    public async Task Confirmation_is_forced_unless_the_agent_allows_unconfirmed_requests()
    {
        _treecko.AllowUnconfirmed = false;
        var st = _service.Submit(Manual("req-3", ("wait", new { ms = 1 })));
        for (int i = 0; i < 100 && _service.Status("req-3")!.State != "AWAITING_CONFIRMATION"; i++) await Task.Delay(20);
        Assert.Equal("AWAITING_CONFIRMATION", _service.Status("req-3")!.State);
        Assert.True(_service.Cancel("req-3"));
        await _engine.WaitAsync(st.ExecutionId);
        Assert.Equal("CANCELLED", _service.Status("req-3")!.State);
        Assert.Empty(_desktop.Executed);
    }

    [Fact]
    public async Task Ai_mode_uses_the_planner_and_policy()
    {
        _planner.Plan = _ => new AgentPlan { Actions = [DesktopAction.Create("launch_allowed_application", new { app = "powershell" })] };
        var st = _service.Submit(new TreeckoDesktopRequest { RequestId = "req-4", DesktopId = "desk-1", Instruction = "open powershell", Mode = "ai", RequireConfirmation = false });
        await _engine.WaitAsync(st.ExecutionId);
        var status = _service.Status("req-4")!;
        Assert.Equal("FAILED", status.State);
        Assert.Equal("Policy", status.ErrorKind);
    }

    public void Dispose() => _store.Dispose();
}
