using System.Collections.Concurrent;
using System.Security.Cryptography;
using TreeckoRemote.Core.Ai;
using TreeckoRemote.Core.Display;
using TreeckoRemote.Core.Input;
using TreeckoRemote.Core.Security;

namespace TreeckoRemote.Tests;

/// <summary>Primary 1920x1080 at 150% plus a 1280x1024 monitor to the left (negative origin).</summary>
public sealed class FakeMonitors : IMonitorProvider
{
    public static readonly MonitorInfo Primary = new(@"\\.\DISPLAY1", "Display 1", 0, 0, 1920, 1080, 1.5, true);
    public static readonly MonitorInfo Left = new(@"\\.\DISPLAY2", "Display 2", -1280, -200, 1280, 1024, 1.0, false);

    public List<MonitorInfo> Monitors { get; } = [Primary, Left];
    public IReadOnlyList<MonitorInfo> GetMonitors() => Monitors;
    public VirtualScreen GetVirtualScreen() => VirtualScreen.FromMonitors(Monitors);
}

public sealed class RecordingInjector : IInputInjector
{
    public ConcurrentQueue<string> Calls { get; } = new();
    public void MoveAbsolute(int x, int y) => Calls.Enqueue($"move {x},{y}");
    public void MoveRelative(int dx, int dy) => Calls.Enqueue($"rel {dx},{dy}");
    public void Button(MouseButton b, bool down) => Calls.Enqueue($"{b.ToString().ToLowerInvariant()} {(down ? "down" : "up")}");
    public void Wheel(int dx, int dy) => Calls.Enqueue($"wheel {dx},{dy}");
    public void Unicode(string text) => Calls.Enqueue($"text {text}");
    public void Key(VirtualKey key, bool down) => Calls.Enqueue($"key 0x{key.Code:X2} {(down ? "down" : "up")}");
    public List<string> Snapshot() => Calls.ToList();
}

/// <summary>Scriptable desktop for the execution engine.</summary>
public sealed class FakeDesktop : IDesktopActionExecutor, IDesktopContextProvider
{
    public ConcurrentQueue<string> Executed { get; } = new();
    public Func<DesktopAction, int, ActionResult>? Behavior { get; set; }
    public TimeSpan Delay { get; set; } = TimeSpan.Zero;
    public string ForegroundProcess { get; set; } = "explorer";
    public string ForegroundTitle { get; set; } = "Desktop";
    public List<string> ScreenText { get; set; } = [];
    public bool Available { get; set; } = true;
    private readonly ConcurrentDictionary<string, int> _attempts = new();

    public Task<DesktopContext> CaptureAsync(string? monitorId, bool includeScreenshot, CancellationToken ct) =>
        Task.FromResult(new DesktopContext
        {
            Monitors = [FakeMonitors.Primary],
            SelectedMonitorId = FakeMonitors.Primary.Id,
            Foreground = new WindowSummary(1, ForegroundTitle, ForegroundProcess, true, false),
            Windows = [new WindowSummary(1, ForegroundTitle, ForegroundProcess, true, false)],
            VisibleElements = ScreenText,
            DesktopAvailable = Available,
            ScreenshotJpeg = includeScreenshot ? [1, 2, 3] : null,
        });

    public async Task<ActionResult> ExecuteAsync(DesktopAction action, ExecutionRunContext context, CancellationToken ct)
    {
        int attempt = _attempts.AddOrUpdate(action.Id, 1, (_, n) => n + 1);
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
        Executed.Enqueue(action.Type);
        context.OnPhase?.Invoke("verifying");
        return Behavior?.Invoke(action, attempt) ?? ActionResult.Ok(action.Id, verified: true);
    }
}

public sealed class FakePlanner : IPlanner
{
    public Func<PlanningRequest, AgentPlan> Plan { get; set; } = _ => new AgentPlan();
    public List<PlanningRequest> Requests { get; } = [];
    public string Name { get; set; } = "fake";
    public bool IsExternal { get; set; } = true;
    public bool SupportsRecovery { get; set; } = true;
    public Exception? Throw { get; set; }

    public Task<AgentPlan> PlanAsync(PlanningRequest request, CancellationToken ct)
    {
        Requests.Add(request);
        if (Throw is not null) throw Throw;
        return Task.FromResult(Plan(request));
    }

    public Task<string> DescribeScreenAsync(byte[] jpeg, string question, CancellationToken ct) => Task.FromResult("A desktop.");
}

public sealed class FakePlannerFactory(IPlanner planner) : IPlannerFactory
{
    public IPlanner Create(AiSettings settings) => planner;
}

/// <summary>A phone's device key, signing exactly like WebCrypto (P-256, SHA-256, IEEE P1363).</summary>
public sealed class FakePhoneKey : IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public string PublicKeyBase64 => Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());
    public string Sign(string deviceId, string challengeId, string nonce) =>
        Convert.ToBase64String(_key.SignData(AuthService.BuildPayload(deviceId, challengeId, nonce), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    public void Dispose() => _key.Dispose();
}

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "treecko-tests-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(Path, true); } catch { }
    }
}
