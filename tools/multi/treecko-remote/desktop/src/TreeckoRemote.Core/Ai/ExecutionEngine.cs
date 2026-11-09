using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TreeckoRemote.Core.Contracts;
using TreeckoRemote.Core.Diagnostics;
using TreeckoRemote.Core.Storage;

namespace TreeckoRemote.Core.Ai;

[JsonConverter(typeof(UpperSnakeEnumConverter<ExecutionState>))]
public enum ExecutionState { Created, Planning, AwaitingConfirmation, Running, Verifying, Retrying, Completed, Failed, Cancelled }

[JsonConverter(typeof(UpperSnakeEnumConverter<StepState>))]
public enum StepState { Pending, Running, Verifying, Retrying, Succeeded, Failed, Skipped, Cancelled }

public static class ExecutionStates
{
    public static bool IsTerminal(ExecutionState s) => s is ExecutionState.Completed or ExecutionState.Failed or ExecutionState.Cancelled;

    public static readonly string[] TerminalNames = ["COMPLETED", "FAILED", "CANCELLED"];

    public static string Name(ExecutionState s) => JsonNamingPolicy.SnakeCaseUpper.ConvertName(s.ToString());
    public static string Name(StepState s) => JsonNamingPolicy.SnakeCaseUpper.ConvertName(s.ToString());
}

/// <summary>Who started an execution. Every execution is attributable to an authenticated principal.</summary>
public sealed record ExecutionOrigin(string Source, string? SessionId, string? DeviceId, string? ExternalRequestId = null)
{
    public const string Mobile = "mobile";
    public const string Treecko = "treecko";
}

public sealed class StepSnapshot
{
    public int Index { get; init; }
    public string ActionId { get; init; } = "";
    public string ActionType { get; init; } = "";
    public string Summary { get; init; } = "";
    public JsonElement Parameters { get; init; }
    [JsonConverter(typeof(UpperSnakeEnumConverter<StepState>))]
    public StepState State { get; init; }
    public int Attempts { get; init; }
    public string? Error { get; init; }
    public bool? Verified { get; init; }
    public string? VerificationNote { get; init; }
    public string? Output { get; init; }
    public long? DurationMs { get; init; }
}

public sealed class ExecutionSnapshot
{
    public string Id { get; init; } = "";
    public string Source { get; init; } = "";
    public string? DeviceId { get; init; }
    public string? ExternalRequestId { get; init; }
    public string Instruction { get; init; } = "";
    [JsonConverter(typeof(UpperSnakeEnumConverter<ExecutionState>))]
    public ExecutionState State { get; init; }
    public string? Provider { get; init; }
    public string? Reply { get; init; }
    public string? Error { get; init; }
    public string? ErrorKind { get; init; }
    public IReadOnlyList<string> ConfirmationReasons { get; init; } = [];
    public IReadOnlyList<StepSnapshot> Steps { get; init; } = [];
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>Copy safe to hand to an integration: typed text and outputs are reduced to lengths.</summary>
    public ExecutionSnapshot Sanitized() => new()
    {
        Id = Id, Source = Source, ExternalRequestId = ExternalRequestId, Instruction = Instruction, State = State, Provider = Provider,
        Reply = Reply, Error = Error, ErrorKind = ErrorKind, ConfirmationReasons = ConfirmationReasons, CreatedAt = CreatedAt, UpdatedAt = UpdatedAt,
        Steps = Steps.Select(s => new StepSnapshot
        {
            Index = s.Index, ActionId = s.ActionId, ActionType = s.ActionType, State = s.State, Attempts = s.Attempts, Error = s.Error,
            Verified = s.Verified, VerificationNote = s.VerificationNote, DurationMs = s.DurationMs,
            Summary = s.ActionType == "type_text" ? "text entered (redacted)" : s.Summary,
            Parameters = JsonSerializer.SerializeToElement(new { }),
            Output = s.Output is null ? null : (s.ActionType is "analyze_screen" or "list_windows" ? $"[{s.Output.Length} characters, redacted]" : s.Output),
        }).ToList(),
    };
}

public sealed class ExecutionRejectedException(string message) : Exception(message);

/// <summary>
/// Runs AI instructions end to end:
/// CREATED → PLANNING → (AWAITING_CONFIRMATION) → RUNNING ⇄ VERIFYING/RETRYING → COMPLETED | FAILED | CANCELLED.
///
/// Guarantees:
///  - Every action is schema-validated and policy-checked before anything runs.
///  - Steps run in order, each with a timeout, and only idempotent steps are retried.
///  - The whole execution has a step budget and a time budget.
///  - Cancel stops at the next await; held input is released by the input layer.
///  - State is persisted to SQLite after every change. A restart marks unfinished runs
///    FAILED and never replays them.
/// </summary>
public sealed class ExecutionEngine
{
    public static readonly TimeSpan ConfirmationTimeout = TimeSpan.FromMinutes(5);

    private static readonly HashSet<string> Idempotent = new(StringComparer.Ordinal)
    {
        "focus_window", "window_state", "mouse_move", "select_monitor", "list_windows", "list_monitors", "capture_screen",
        "analyze_screen", "get_screen_resolution", "find_element", "wait",
    };

    private readonly Func<AiSettings> _settings;
    private readonly Func<IReadOnlyList<AllowedApplication>> _apps;
    private readonly IPlannerFactory _planners;
    private readonly IDesktopActionExecutor _executor;
    private readonly IDesktopContextProvider _context;
    private readonly SafetyPolicy _policy;
    private readonly AgentStore _store;
    private readonly AuditLog _audit;
    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, Run> _runs = new();

    public ExecutionEngine(
        Func<AiSettings> settings,
        Func<IReadOnlyList<AllowedApplication>> apps,
        IPlannerFactory planners,
        IDesktopActionExecutor executor,
        IDesktopContextProvider context,
        SafetyPolicy policy,
        AgentStore store,
        AuditLog audit,
        ILogger? log = null,
        TimeProvider? time = null)
    {
        _settings = settings;
        _apps = apps;
        _planners = planners;
        _executor = executor;
        _context = context;
        _policy = policy;
        _store = store;
        _audit = audit;
        _log = log ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        int failed = _store.FailInterruptedExecutions(_time.GetUtcNow(), ExecutionStates.TerminalNames);
        if (failed > 0) _log.LogWarning("Marked {Count} interrupted executions as failed; they will not be replayed.", failed);
    }

    /// <summary>Raised after every state or step change.</summary>
    public event Action<ExecutionSnapshot>? Updated;

    /// <summary>
    /// Starts an execution. Returns immediately; progress arrives through <see cref="Updated"/>.
    /// <paramref name="manualActions"/> skips the planner (used by Treecko "manual" mode); the actions
    /// still go through validation, policy, confirmation, and verification.
    /// </summary>
    public ExecutionSnapshot Start(string instruction, ExecutionOrigin origin, bool requireConfirmation, IReadOnlyList<DesktopAction>? manualActions = null)
    {
        instruction = (instruction ?? "").Trim();
        if (instruction.Length == 0 && manualActions is null) throw new ExecutionRejectedException("The instruction is empty.");
        if (instruction.Length > 2000) throw new ExecutionRejectedException("The instruction is longer than 2000 characters.");
        var settings = _settings().Clone();
        if (manualActions is null && !settings.Enabled) throw new ExecutionRejectedException("AI control is turned off on the PC.");
        if (_runs.Values.Any(r => !ExecutionStates.IsTerminal(r.State)))
            throw new ExecutionRejectedException("Another AI execution is still running. Cancel it or wait for it to finish.");

        var now = _time.GetUtcNow();
        var run = new Run
        {
            Id = Security.RandomIds.New(10),
            Origin = origin,
            Instruction = instruction.Length > 0 ? instruction : "(manual actions)",
            Settings = settings,
            RequireConfirmation = requireConfirmation,
            Manual = manualActions?.ToList(),
            CreatedAt = now,
            UpdatedAt = now,
        };
        _runs[run.Id] = run;
        Persist(run);
        _audit.Write("ai.execution.created", origin.DeviceId, origin.SessionId, $"{run.Id} from {origin.Source}");
        Publish(run);
        run.Task = Task.Run(() => RunAsync(run));
        return Snapshot(run);
    }

    public bool Confirm(string id, bool approve, string? by = null)
    {
        if (!_runs.TryGetValue(id, out var run) || run.State != ExecutionState.AwaitingConfirmation) return false;
        _audit.Write(approve ? "ai.execution.approved" : "ai.execution.rejected", run.Origin.DeviceId, run.Origin.SessionId, $"{id} by {by ?? "user"}");
        return run.Confirmation.TrySetResult(approve);
    }

    public bool Cancel(string id, string reason = "Cancelled by the user.")
    {
        if (!_runs.TryGetValue(id, out var run) || ExecutionStates.IsTerminal(run.State)) return false;
        run.CancelReason = reason;
        try { run.Cts.Cancel(); } catch (ObjectDisposedException) { return false; }
        run.Confirmation.TrySetResult(false);
        return true;
    }

    public int CancelForSession(string sessionId, string reason)
    {
        int n = 0;
        foreach (var r in _runs.Values.Where(r => r.Origin.SessionId == sessionId && !ExecutionStates.IsTerminal(r.State)))
            if (Cancel(r.Id, reason)) n++;
        return n;
    }

    public int CancelAll(string reason)
    {
        int n = 0;
        foreach (var r in _runs.Values.Where(r => !ExecutionStates.IsTerminal(r.State)))
            if (Cancel(r.Id, reason)) n++;
        return n;
    }

    public ExecutionSnapshot? Get(string id)
    {
        if (_runs.TryGetValue(id, out var run)) return Snapshot(run);
        var row = _store.GetExecution(id);
        return row is null ? null : FromRows(row, _store.GetSteps(id));
    }

    public ExecutionSnapshot? FindExternal(string source, string externalId)
    {
        var live = _runs.Values.FirstOrDefault(r => r.Origin.Source == source && r.Origin.ExternalRequestId == externalId);
        if (live is not null) return Snapshot(live);
        var row = _store.FindByExternalId(source, externalId);
        return row is null ? null : FromRows(row, _store.GetSteps(row.Id));
    }

    public IReadOnlyList<ExecutionSnapshot> List(int limit = 50) =>
        _store.ListExecutions(limit).Select(r => _runs.TryGetValue(r.Id, out var live) ? Snapshot(live) : FromRows(r, _store.GetSteps(r.Id))).ToList();

    /// <summary>Waits for an execution to reach a terminal state (tests and the Treecko adapter use this).</summary>
    public async Task<ExecutionSnapshot?> WaitAsync(string id, CancellationToken ct = default)
    {
        if (_runs.TryGetValue(id, out var run) && run.Task is { } t) await t.WaitAsync(ct).ConfigureAwait(false);
        return Get(id);
    }

    // ------------------------------------------------------------------

    private async Task RunAsync(Run run)
    {
        var s = run.Settings;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(run.Cts.Token);
        budget.CancelAfter(TimeSpan.FromSeconds(s.MaxDurationSeconds));
        var ct = budget.Token;
        IPlanner? planner = null;
        try
        {
            if (run.Manual is null)
            {
                planner = _planners.Create(s);
                run.Provider = planner.Name;
            }
            else run.Provider = "manual";

            var history = new List<StepOutcome>();
            string? failureNote = null;
            int executed = 0;
            int maxRounds = run.Manual is not null || !s.PlanningEnabled ? 1 : s.MaxPlanningRounds;
            var runContext = new ExecutionRunContext
            {
                ExecutionId = run.Id,
                Settings = s,
                AllowedApps = _apps(),
                ScreenshotsToPlannerAllowed = ScreenshotsAllowed(s, planner),
                Planner = planner,
                OnPhase = phase => { if (phase == "verifying") SetState(run, ExecutionState.Verifying); },
            };

            for (int round = 1; round <= maxRounds; round++)
            {
                SetState(run, ExecutionState.Planning);
                var desktop = await _context.CaptureAsync(runContext.MonitorId, includeScreenshot: runContext.ScreenshotsToPlannerAllowed, ct).ConfigureAwait(false);
                if (!desktop.DesktopAvailable) { Fail(run, "The desktop is locked or showing a secure screen. AI actions cannot run.", ErrorKind.DesktopUnavailable); return; }
                runContext.MonitorId ??= desktop.SelectedMonitorId;
                if (PromptInjectionDetector.LooksLikeInjection(desktop.UntrustedText))
                {
                    if (!run.InjectionFlagged) _audit.Write("ai.prompt-injection.flagged", run.Origin.DeviceId, run.Origin.SessionId, run.Id);
                    run.InjectionFlagged = true;
                }

                AgentPlan plan;
                if (run.Manual is not null)
                {
                    plan = new AgentPlan { Actions = run.Manual, Done = true, Reply = $"Running {run.Manual.Count} requested actions." };
                }
                else
                {
                    int remaining = s.MaxSteps - executed;
                    plan = await planner!.PlanAsync(new PlanningRequest
                    {
                        Instruction = run.Instruction,
                        Context = desktop,
                        AllowedApps = runContext.AllowedApps,
                        History = history,
                        Round = round,
                        MaxActions = Math.Max(1, remaining),
                        MultiStep = s.PlanningEnabled,
                        FailureNote = failureNote,
                    }, ct).ConfigureAwait(false);
                }
                run.Reply = plan.Reply ?? run.Reply;

                if (!s.PlanningEnabled && plan.Actions.Count > 1)
                {
                    plan.Actions = plan.Actions.Take(1).ToList();
                    plan.Done = true;
                    run.Reply = (run.Reply + " (Multi-step planning is off; only the first action was kept.)").Trim();
                }
                if (plan.Actions.Count == 0)
                {
                    if (failureNote is not null) { Fail(run, "The planner could not find another way: " + (plan.Reply ?? failureNote), ErrorKind.VerificationFailed); return; }
                    if (round == 1 && !plan.Done) { Fail(run, "The planner returned no actions.", ErrorKind.Provider); return; }
                    SetState(run, ExecutionState.Completed);
                    return;
                }
                if (executed + plan.Actions.Count > s.MaxSteps)
                {
                    Fail(run, $"The plan needs more than the maximum of {s.MaxSteps} steps.", ErrorKind.Policy);
                    return;
                }

                // Validate and policy-check every action before any of them runs.
                var reasons = new List<string>();
                var context = new PolicyContext(desktop.Foreground?.ProcessName, desktop.Foreground?.Title, run.InjectionFlagged);
                foreach (var action in plan.Actions)
                {
                    var errors = ActionCatalog.Validate(action);
                    if (errors.Count > 0) { Fail(run, "Invalid action: " + string.Join(" ", errors), ErrorKind.Validation); return; }
                    var decision = _policy.Evaluate(action, context);
                    if (decision.Verdict == PolicyVerdict.Deny)
                    {
                        _audit.Write("ai.policy.denied", run.Origin.DeviceId, run.Origin.SessionId, $"{run.Id}: {action.Type}");
                        Fail(run, "Blocked by safety policy: " + string.Join(" ", decision.Reasons), ErrorKind.Policy);
                        return;
                    }
                    if (decision.Verdict == PolicyVerdict.Confirm) reasons.AddRange(decision.Reasons);
                }

                int firstIndex = run.Steps.Count;
                foreach (var a in plan.Actions) run.Steps.Add(new StepRun { Index = run.Steps.Count, Action = a });
                foreach (var st in run.Steps.Skip(firstIndex)) PersistStep(run, st);

                bool ask = reasons.Count > 0 || run.RequireConfirmation || !s.AutoExecute || s.ConfirmationPolicy == ConfirmationPolicy.Always;
                if (ask)
                {
                    if (reasons.Count == 0)
                        reasons.Add(run.RequireConfirmation ? "The request asked for confirmation." :
                            !s.AutoExecute ? "Automatic execution is off." : "Confirmation policy is set to always.");
                    run.ConfirmationReasons = reasons.Distinct().ToList();
                    run.Confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    SetState(run, ExecutionState.AwaitingConfirmation);
                    bool approved;
                    try { approved = await run.Confirmation.Task.WaitAsync(ConfirmationTimeout, ct).ConfigureAwait(false); }
                    catch (TimeoutException) { approved = false; run.CancelReason = "Nobody confirmed the plan within 5 minutes."; }
                    if (!approved)
                    {
                        SkipRemaining(run, firstIndex, StepState.Cancelled);
                        run.CancelReason ??= "The plan was rejected.";
                        SetState(run, ExecutionState.Cancelled);
                        return;
                    }
                    run.ConfirmationReasons = [];
                }

                SetState(run, ExecutionState.Running);
                failureNote = null;
                for (int i = firstIndex; i < run.Steps.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var step = run.Steps[i];
                    var result = await RunStepAsync(run, step, runContext, ct).ConfigureAwait(false);
                    executed++;
                    history.Add(new StepOutcome(step.Action.Type, PromptBuilder.SummarizeParameters(step.Action), result.Success, result.Error, result.Output, result.Verified));
                    if (step.Action.Type == "analyze_screen" && result.Success && result.Output is { } description) run.Reply = description;
                    if (!result.Success)
                    {
                        SkipRemaining(run, i + 1, StepState.Skipped);
                        bool canRecover = s.RecoveryEnabled && planner?.SupportsRecovery == true && round < maxRounds
                            && result.ErrorKind is not (ErrorKind.Policy or ErrorKind.Cancelled or ErrorKind.DesktopUnavailable);
                        if (!canRecover)
                        {
                            Fail(run, $"Step {i + 1} ({step.Action.Type}) failed: {result.Error}", result.ErrorKind ?? ErrorKind.Internal);
                            return;
                        }
                        failureNote = $"{step.Action.Type} failed: {result.Error}";
                        break;
                    }
                }
                if (failureNote is null && plan.Done)
                {
                    SetState(run, ExecutionState.Completed);
                    return;
                }
            }
            Fail(run, failureNote is null ? "Reached the maximum number of planning rounds before the task was done." : "Recovery failed: " + failureNote, ErrorKind.VerificationFailed);
        }
        catch (OperationCanceledException) when (run.Cts.IsCancellationRequested)
        {
            SkipRemaining(run, 0, StepState.Cancelled);
            SetState(run, ExecutionState.Cancelled);
        }
        catch (OperationCanceledException)
        {
            SkipRemaining(run, 0, StepState.Cancelled);
            Fail(run, $"The execution exceeded its time limit of {s.MaxDurationSeconds} seconds.", ErrorKind.Timeout);
        }
        catch (PlannerException ex)
        {
            Fail(run, ex.Message, ErrorKind.Provider);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Execution {Id} crashed", run.Id);
            Fail(run, "Internal error: " + ex.Message, ErrorKind.Internal);
        }
        finally
        {
            run.Cts.Dispose();
        }
    }

    private async Task<ActionResult> RunStepAsync(Run run, StepRun step, ExecutionRunContext context, CancellationToken ct)
    {
        int maxAttempts = 1 + Math.Max(0, run.Settings.MaxRetriesPerStep);
        ActionResult result = ActionResult.Fail(step.Action.Id, "Not run.", ErrorKind.Internal);
        step.StartedAt = _time.GetUtcNow();
        var watch = Stopwatch.StartNew();
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            step.Attempts = attempt;
            step.State = attempt == 1 ? StepState.Running : StepState.Retrying;
            SetState(run, attempt == 1 ? ExecutionState.Running : ExecutionState.Retrying, step);

            using var stepCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            stepCts.CancelAfter(TimeSpan.FromSeconds(run.Settings.StepTimeoutSeconds));
            var stepContext = new ExecutionRunContext
            {
                ExecutionId = context.ExecutionId,
                Settings = context.Settings,
                AllowedApps = context.AllowedApps,
                ScreenshotsToPlannerAllowed = context.ScreenshotsToPlannerAllowed,
                Planner = context.Planner,
                MonitorId = context.MonitorId,
                OnPhase = phase =>
                {
                    if (phase != "verifying") return;
                    step.State = StepState.Verifying;
                    SetState(run, ExecutionState.Verifying, step);
                },
            };
            var t0 = Stopwatch.StartNew();
            try
            {
                result = await _executor.ExecuteAsync(step.Action, stepContext, stepCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                result = ActionResult.Fail(step.Action.Id, $"Timed out after {run.Settings.StepTimeoutSeconds} seconds.", ErrorKind.Timeout);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result = ActionResult.Fail(step.Action.Id, ex.Message, ErrorKind.Internal);
            }
            result.DurationMs = t0.ElapsedMilliseconds;
            context.MonitorId = stepContext.MonitorId;
            step.Error = result.Error;
            step.Verified = result.Verified;
            step.VerificationNote = result.VerificationNote;
            step.Output = result.Output;
            if (result.Success) break;

            bool retryable = result.ErrorKind == ErrorKind.NotFound
                || (Idempotent.Contains(step.Action.Type) && result.ErrorKind is ErrorKind.VerificationFailed or ErrorKind.Timeout);
            if (!retryable || attempt == maxAttempts) break;
            await Task.Delay(TimeSpan.FromMilliseconds(400 * attempt), ct).ConfigureAwait(false);
        }
        step.DurationMs = watch.ElapsedMilliseconds;
        step.FinishedAt = _time.GetUtcNow();
        step.State = result.Success ? StepState.Succeeded : StepState.Failed;
        SetState(run, result.Success ? ExecutionState.Running : run.State, step);
        return result;
    }

    private static bool ScreenshotsAllowed(AiSettings s, IPlanner? planner) =>
        s.ScreenshotsEnabled && planner is not null && (!planner.IsExternal || s.SendScreenshotsToExternalProvider);

    private void SkipRemaining(Run run, int from, StepState state)
    {
        foreach (var st in run.Steps.Skip(from).Where(x => x.State is StepState.Pending or StepState.Running or StepState.Retrying or StepState.Verifying))
        {
            st.State = state;
            PersistStep(run, st);
        }
    }

    private void Fail(Run run, string error, ErrorKind kind)
    {
        run.Error = error;
        run.ErrorKind = kind.ToString();
        SetState(run, ExecutionState.Failed);
        _audit.Write("ai.execution.failed", run.Origin.DeviceId, run.Origin.SessionId, $"{run.Id}: {kind}");
    }

    private void SetState(Run run, ExecutionState state, StepRun? step = null)
    {
        lock (run)
        {
            if (ExecutionStates.IsTerminal(run.State)) return;
            run.State = state;
            run.UpdatedAt = _time.GetUtcNow();
            if (state == ExecutionState.Cancelled) run.Error ??= run.CancelReason;
        }
        Persist(run);
        if (step is not null) PersistStep(run, step);
        if (ExecutionStates.IsTerminal(state))
            _audit.Write("ai.execution." + ExecutionStates.Name(state).ToLowerInvariant(), run.Origin.DeviceId, run.Origin.SessionId, run.Id);
        Publish(run);
    }

    private void Publish(Run run)
    {
        try { Updated?.Invoke(Snapshot(run)); }
        catch (Exception ex) { _log.LogWarning(ex, "Execution update handler failed"); }
    }

    private void Persist(Run run)
    {
        try
        {
            _store.UpsertExecution(new ExecutionRow(run.Id, run.Origin.Source, run.Origin.SessionId, run.Origin.DeviceId, run.Origin.ExternalRequestId,
                run.Instruction, ExecutionStates.Name(run.State), run.Provider, run.Reply, run.Error, run.ErrorKind,
                run.ConfirmationReasons.Count == 0 ? null : JsonSerializer.Serialize(run.ConfirmationReasons), run.CreatedAt, run.UpdatedAt));
        }
        catch (Exception ex) { _log.LogError(ex, "Could not persist execution {Id}", run.Id); }
    }

    private void PersistStep(Run run, StepRun s)
    {
        try
        {
            _store.UpsertStep(new StepRow(run.Id, s.Index, s.Action.Id, s.Action.Type, JsonSerializer.Serialize(s.Action.Parameters, JsonDefaults.Options),
                ExecutionStates.Name(s.State), s.Attempts, s.Error, s.Verified, s.VerificationNote, Cap(s.Output, 4000), s.StartedAt, s.FinishedAt, s.DurationMs));
        }
        catch (Exception ex) { _log.LogError(ex, "Could not persist step {Index} of {Id}", s.Index, run.Id); }
    }

    private static string? Cap(string? s, int max) => s is null || s.Length <= max ? s : s[..max];

    private static ExecutionSnapshot Snapshot(Run run)
    {
        lock (run)
        {
            return new ExecutionSnapshot
            {
                Id = run.Id, Source = run.Origin.Source, DeviceId = run.Origin.DeviceId, ExternalRequestId = run.Origin.ExternalRequestId,
                Instruction = run.Instruction, State = run.State, Provider = run.Provider, Reply = run.Reply, Error = run.Error, ErrorKind = run.ErrorKind,
                ConfirmationReasons = run.ConfirmationReasons.ToList(), CreatedAt = run.CreatedAt, UpdatedAt = run.UpdatedAt,
                Steps = run.Steps.Select(s => new StepSnapshot
                {
                    Index = s.Index, ActionId = s.Action.Id, ActionType = s.Action.Type, Summary = PromptBuilder.SummarizeParameters(s.Action),
                    Parameters = JsonSerializer.SerializeToElement(s.Action.Parameters, JsonDefaults.Options), State = s.State, Attempts = s.Attempts,
                    Error = s.Error, Verified = s.Verified, VerificationNote = s.VerificationNote, Output = s.Output, DurationMs = s.DurationMs,
                }).ToList(),
            };
        }
    }

    private static ExecutionSnapshot FromRows(ExecutionRow r, IReadOnlyList<StepRow> steps) => new()
    {
        Id = r.Id, Source = r.Source, DeviceId = r.DeviceId, ExternalRequestId = r.ExternalRequestId, Instruction = r.Instruction,
        State = Enum.TryParse<ExecutionState>(r.State.Replace("_", ""), true, out var st) ? st : ExecutionState.Failed,
        Provider = r.Provider, Reply = r.Reply, Error = r.Error, ErrorKind = r.ErrorKind,
        ConfirmationReasons = r.ConfirmationReasons is null ? [] : JsonSerializer.Deserialize<List<string>>(r.ConfirmationReasons) ?? [],
        CreatedAt = r.CreatedAt, UpdatedAt = r.UpdatedAt,
        Steps = steps.Select(s =>
        {
            var p = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(s.ParametersJson) ?? new();
            var action = new DesktopAction { Id = s.ActionId, Type = s.ActionType, Parameters = p };
            return new StepSnapshot
            {
                Index = s.Index, ActionId = s.ActionId, ActionType = s.ActionType, Summary = PromptBuilder.SummarizeParameters(action),
                Parameters = JsonSerializer.SerializeToElement(p), State = Enum.TryParse<StepState>(s.State, true, out var ss) ? ss : StepState.Failed,
                Attempts = s.Attempts, Error = s.Error, Verified = s.Verified, VerificationNote = s.VerificationNote, Output = s.Output, DurationMs = s.DurationMs,
            };
        }).ToList(),
    };

    private sealed class Run
    {
        public required string Id { get; init; }
        public required ExecutionOrigin Origin { get; init; }
        public required string Instruction { get; init; }
        public required AiSettings Settings { get; init; }
        public required bool RequireConfirmation { get; init; }
        public List<DesktopAction>? Manual { get; init; }
        public required DateTimeOffset CreatedAt { get; init; }
        public DateTimeOffset UpdatedAt { get; set; }
        public ExecutionState State { get; set; } = ExecutionState.Created;
        public string? Provider { get; set; }
        public string? Reply { get; set; }
        public string? Error { get; set; }
        public string? ErrorKind { get; set; }
        public string? CancelReason { get; set; }
        public bool InjectionFlagged { get; set; }
        public List<string> ConfirmationReasons { get; set; } = [];
        public List<StepRun> Steps { get; } = [];
        public CancellationTokenSource Cts { get; } = new();
        public TaskCompletionSource<bool> Confirmation { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task? Task { get; set; }
    }

    private sealed class StepRun
    {
        public required int Index { get; init; }
        public required DesktopAction Action { get; init; }
        public StepState State { get; set; } = StepState.Pending;
        public int Attempts { get; set; }
        public string? Error { get; set; }
        public bool? Verified { get; set; }
        public string? VerificationNote { get; set; }
        public string? Output { get; set; }
        public DateTimeOffset? StartedAt { get; set; }
        public DateTimeOffset? FinishedAt { get; set; }
        public long? DurationMs { get; set; }
    }
}
