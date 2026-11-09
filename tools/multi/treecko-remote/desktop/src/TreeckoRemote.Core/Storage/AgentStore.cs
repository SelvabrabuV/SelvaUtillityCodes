using Microsoft.Data.Sqlite;

namespace TreeckoRemote.Core.Storage;

public sealed record DeviceRecord(
    string Id,
    string Name,
    byte[] PublicKeySpki,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastSeenAt,
    DateTimeOffset? RevokedAt)
{
    public bool IsActive => RevokedAt is null;
}

/// <summary>
/// Local SQLite store for paired devices and AI execution history.
/// Public keys are not secret; secrets (API keys, Treecko shared secret) live in the
/// DPAPI-protected secret store, never here.
/// </summary>
public sealed class AgentStore : IDisposable
{
    private readonly string _connectionString;
    private readonly SqliteConnection? _keepAlive;
    private readonly object _gate = new();

    public AgentStore(string databasePath)
    {
        if (databasePath == ":memory:")
        {
            // Shared in-memory database for tests. A held connection keeps it alive.
            _connectionString = $"Data Source=file:mem{Guid.NewGuid():N}?mode=memory&cache=shared";
            _keepAlive = new SqliteConnection(_connectionString);
            _keepAlive.Open();
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
            _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = true }.ToString();
        }
        Migrate();
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        using var pragma = c.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return c;
    }

    private void Migrate()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS devices (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                public_key BLOB NOT NULL,
                created_at TEXT NOT NULL,
                last_seen_at TEXT NULL,
                revoked_at TEXT NULL
            );
            CREATE TABLE IF NOT EXISTS executions (
                id TEXT PRIMARY KEY,
                source TEXT NOT NULL,
                session_id TEXT NULL,
                device_id TEXT NULL,
                external_request_id TEXT NULL,
                instruction TEXT NOT NULL,
                state TEXT NOT NULL,
                provider TEXT NULL,
                reply TEXT NULL,
                error TEXT NULL,
                error_kind TEXT NULL,
                confirmation_reasons TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS ix_exec_external ON executions(source, external_request_id) WHERE external_request_id IS NOT NULL;
            CREATE INDEX IF NOT EXISTS ix_exec_created ON executions(created_at DESC);
            CREATE TABLE IF NOT EXISTS execution_steps (
                execution_id TEXT NOT NULL REFERENCES executions(id) ON DELETE CASCADE,
                step_index INTEGER NOT NULL,
                action_id TEXT NOT NULL,
                action_type TEXT NOT NULL,
                parameters_json TEXT NOT NULL,
                state TEXT NOT NULL,
                attempts INTEGER NOT NULL DEFAULT 0,
                error TEXT NULL,
                verified INTEGER NULL,
                verification_note TEXT NULL,
                output TEXT NULL,
                started_at TEXT NULL,
                finished_at TEXT NULL,
                duration_ms INTEGER NULL,
                PRIMARY KEY (execution_id, step_index)
            );
            """;
        cmd.ExecuteNonQuery();
    }

    // ---------------- devices ----------------

    public void AddDevice(DeviceRecord d)
    {
        lock (_gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO devices (id, name, public_key, created_at) VALUES ($id, $name, $key, $created)";
            cmd.Parameters.AddWithValue("$id", d.Id);
            cmd.Parameters.AddWithValue("$name", d.Name);
            cmd.Parameters.AddWithValue("$key", d.PublicKeySpki);
            cmd.Parameters.AddWithValue("$created", d.CreatedAt.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public DeviceRecord? GetDevice(string id)
    {
        lock (_gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT id, name, public_key, created_at, last_seen_at, revoked_at FROM devices WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadDevice(r) : null;
        }
    }

    public IReadOnlyList<DeviceRecord> ListDevices(bool includeRevoked = false)
    {
        lock (_gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT id, name, public_key, created_at, last_seen_at, revoked_at FROM devices"
                + (includeRevoked ? "" : " WHERE revoked_at IS NULL") + " ORDER BY created_at";
            using var r = cmd.ExecuteReader();
            var list = new List<DeviceRecord>();
            while (r.Read()) list.Add(ReadDevice(r));
            return list;
        }
    }

    public bool RevokeDevice(string id, DateTimeOffset when)
    {
        lock (_gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE devices SET revoked_at = $when WHERE id = $id AND revoked_at IS NULL";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$when", when.ToString("O"));
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public void TouchDevice(string id, DateTimeOffset when)
    {
        lock (_gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE devices SET last_seen_at = $when WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$when", when.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    private static DeviceRecord ReadDevice(SqliteDataReader r) => new(
        r.GetString(0),
        r.GetString(1),
        (byte[])r["public_key"],
        DateTimeOffset.Parse(r.GetString(3)),
        r.IsDBNull(4) ? null : DateTimeOffset.Parse(r.GetString(4)),
        r.IsDBNull(5) ? null : DateTimeOffset.Parse(r.GetString(5)));

    // ---------------- executions ----------------

    public void UpsertExecution(ExecutionRow e)
    {
        lock (_gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                INSERT INTO executions (id, source, session_id, device_id, external_request_id, instruction, state, provider, reply, error, error_kind, confirmation_reasons, created_at, updated_at)
                VALUES ($id, $source, $session, $device, $ext, $instruction, $state, $provider, $reply, $error, $kind, $reasons, $created, $updated)
                ON CONFLICT(id) DO UPDATE SET state = $state, provider = $provider, reply = $reply, error = $error,
                    error_kind = $kind, confirmation_reasons = $reasons, updated_at = $updated
                """;
            cmd.Parameters.AddWithValue("$id", e.Id);
            cmd.Parameters.AddWithValue("$source", e.Source);
            cmd.Parameters.AddWithValue("$session", (object?)e.SessionId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$device", (object?)e.DeviceId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ext", (object?)e.ExternalRequestId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$instruction", e.Instruction);
            cmd.Parameters.AddWithValue("$state", e.State);
            cmd.Parameters.AddWithValue("$provider", (object?)e.Provider ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$reply", (object?)e.Reply ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$error", (object?)e.Error ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$kind", (object?)e.ErrorKind ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$reasons", (object?)e.ConfirmationReasons ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$created", e.CreatedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$updated", e.UpdatedAt.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public void UpsertStep(StepRow s)
    {
        lock (_gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                INSERT INTO execution_steps (execution_id, step_index, action_id, action_type, parameters_json, state, attempts, error, verified, verification_note, output, started_at, finished_at, duration_ms)
                VALUES ($eid, $idx, $aid, $type, $params, $state, $attempts, $error, $verified, $note, $output, $started, $finished, $duration)
                ON CONFLICT(execution_id, step_index) DO UPDATE SET state = $state, attempts = $attempts, error = $error,
                    verified = $verified, verification_note = $note, output = $output, started_at = $started,
                    finished_at = $finished, duration_ms = $duration
                """;
            cmd.Parameters.AddWithValue("$eid", s.ExecutionId);
            cmd.Parameters.AddWithValue("$idx", s.Index);
            cmd.Parameters.AddWithValue("$aid", s.ActionId);
            cmd.Parameters.AddWithValue("$type", s.ActionType);
            cmd.Parameters.AddWithValue("$params", s.ParametersJson);
            cmd.Parameters.AddWithValue("$state", s.State);
            cmd.Parameters.AddWithValue("$attempts", s.Attempts);
            cmd.Parameters.AddWithValue("$error", (object?)s.Error ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$verified", s.Verified is null ? DBNull.Value : s.Verified.Value ? 1 : 0);
            cmd.Parameters.AddWithValue("$note", (object?)s.VerificationNote ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$output", (object?)s.Output ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$started", (object?)s.StartedAt?.ToString("O") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$finished", (object?)s.FinishedAt?.ToString("O") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$duration", (object?)s.DurationMs ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    public ExecutionRow? GetExecution(string id)
    {
        lock (_gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = ExecSelect + " WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadExecution(r) : null;
        }
    }

    public ExecutionRow? FindByExternalId(string source, string externalRequestId)
    {
        lock (_gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = ExecSelect + " WHERE source = $source AND external_request_id = $ext";
            cmd.Parameters.AddWithValue("$source", source);
            cmd.Parameters.AddWithValue("$ext", externalRequestId);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadExecution(r) : null;
        }
    }

    public IReadOnlyList<ExecutionRow> ListExecutions(int limit = 50)
    {
        lock (_gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = ExecSelect + " ORDER BY created_at DESC LIMIT $limit";
            cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
            using var r = cmd.ExecuteReader();
            var list = new List<ExecutionRow>();
            while (r.Read()) list.Add(ReadExecution(r));
            return list;
        }
    }

    public IReadOnlyList<StepRow> GetSteps(string executionId)
    {
        lock (_gate)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                SELECT execution_id, step_index, action_id, action_type, parameters_json, state, attempts, error, verified,
                       verification_note, output, started_at, finished_at, duration_ms
                FROM execution_steps WHERE execution_id = $id ORDER BY step_index
                """;
            cmd.Parameters.AddWithValue("$id", executionId);
            using var r = cmd.ExecuteReader();
            var list = new List<StepRow>();
            while (r.Read())
            {
                list.Add(new StepRow(
                    r.GetString(0), r.GetInt32(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetInt32(6),
                    r.IsDBNull(7) ? null : r.GetString(7),
                    r.IsDBNull(8) ? null : r.GetInt32(8) == 1,
                    r.IsDBNull(9) ? null : r.GetString(9),
                    r.IsDBNull(10) ? null : r.GetString(10),
                    r.IsDBNull(11) ? null : DateTimeOffset.Parse(r.GetString(11)),
                    r.IsDBNull(12) ? null : DateTimeOffset.Parse(r.GetString(12)),
                    r.IsDBNull(13) ? null : r.GetInt64(13)));
            }
            return list;
        }
    }

    /// <summary>
    /// Called at startup. Any execution that was still in flight when the agent stopped is
    /// marked FAILED. It is never replayed: input that may or may not have been delivered
    /// must not be sent twice.
    /// </summary>
    public int FailInterruptedExecutions(DateTimeOffset now, IEnumerable<string> terminalStates)
    {
        lock (_gate)
        {
            var terminal = terminalStates.ToArray();
            using var c = Open();
            using var cmd = c.CreateCommand();
            var names = string.Join(",", terminal.Select((_, i) => "$t" + i));
            cmd.CommandText = $"""
                UPDATE executions SET state = 'FAILED', error = 'Interrupted by agent restart. Not replayed.',
                    error_kind = 'interrupted', updated_at = $now
                WHERE state NOT IN ({names})
                """;
            for (int i = 0; i < terminal.Length; i++) cmd.Parameters.AddWithValue("$t" + i, terminal[i]);
            cmd.Parameters.AddWithValue("$now", now.ToString("O"));
            int n = cmd.ExecuteNonQuery();
            using var steps = c.CreateCommand();
            steps.CommandText = "UPDATE execution_steps SET state = 'FAILED', error = COALESCE(error, 'Interrupted by agent restart.') WHERE state IN ('RUNNING', 'VERIFYING', 'RETRYING', 'PENDING') AND execution_id IN (SELECT id FROM executions WHERE error_kind = 'interrupted')";
            steps.ExecuteNonQuery();
            return n;
        }
    }

    private const string ExecSelect = """
        SELECT id, source, session_id, device_id, external_request_id, instruction, state, provider, reply, error, error_kind,
               confirmation_reasons, created_at, updated_at FROM executions
        """;

    private static ExecutionRow ReadExecution(SqliteDataReader r) => new(
        r.GetString(0), r.GetString(1),
        r.IsDBNull(2) ? null : r.GetString(2),
        r.IsDBNull(3) ? null : r.GetString(3),
        r.IsDBNull(4) ? null : r.GetString(4),
        r.GetString(5), r.GetString(6),
        r.IsDBNull(7) ? null : r.GetString(7),
        r.IsDBNull(8) ? null : r.GetString(8),
        r.IsDBNull(9) ? null : r.GetString(9),
        r.IsDBNull(10) ? null : r.GetString(10),
        r.IsDBNull(11) ? null : r.GetString(11),
        DateTimeOffset.Parse(r.GetString(12)),
        DateTimeOffset.Parse(r.GetString(13)));

    public void Dispose() => _keepAlive?.Dispose();
}

public sealed record ExecutionRow(
    string Id,
    string Source,
    string? SessionId,
    string? DeviceId,
    string? ExternalRequestId,
    string Instruction,
    string State,
    string? Provider,
    string? Reply,
    string? Error,
    string? ErrorKind,
    string? ConfirmationReasons,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record StepRow(
    string ExecutionId,
    int Index,
    string ActionId,
    string ActionType,
    string ParametersJson,
    string State,
    int Attempts,
    string? Error,
    bool? Verified,
    string? VerificationNote,
    string? Output,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    long? DurationMs);
