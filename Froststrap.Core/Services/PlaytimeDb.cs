// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Data.Sqlite;
using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;

namespace Froststrap.Services;

internal sealed class PlaytimeDb : IDisposable
{
    private const int CurrentSchemaVersion = 3;
    private const string DbFileName = "playtime.db";

    private readonly string _dbPath;
    private readonly SemaphoreSlim _writerLock = new(1, 1);
    private SqliteConnection? _connection;
    private bool _disposed;

    public PlaytimeDb(string? customDataRoot = null)
    {
        var dataRoot = customDataRoot ?? Paths.DataRoot;
        _dbPath = Path.Combine(dataRoot, DbFileName);
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
    }

    private async Task<SqliteConnection> GetConnectionAsync()
    {
        if (_connection is { State: System.Data.ConnectionState.Open })
            return _connection;

        _connection = new SqliteConnection($"Data Source={_dbPath};Pooling=False;");
        await _connection.OpenAsync();

        using var pragma = _connection.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;";
        await pragma.ExecuteNonQueryAsync();

        await MigrateAsync(_connection);
        return _connection;
    }

    private static async Task MigrateAsync(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        var currentVersion = Convert.ToInt32(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);

        if (currentVersion >= CurrentSchemaVersion)
            return;

        if (currentVersion == 0)
        {
            await CreateSchemaV1Async(connection);
            currentVersion = 1;
        }

        if (currentVersion == 1)
        {
            await MigrateSchemaV2Async(connection);
            currentVersion = 2;
        }

        if (currentVersion == 2)
        {
            await MigrateSchemaV3Async(connection);
        }
    }

    private static async Task CreateSchemaV1Async(SqliteConnection connection)
    {
        await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync();
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;

            cmd.CommandText = """
                CREATE TABLE sessions (
                    id TEXT PRIMARY KEY,
                    user_id INTEGER NOT NULL,
                    universe_id INTEGER NOT NULL,
                    place_id INTEGER NOT NULL,
                    job_id TEXT,
                    started_at INTEGER NOT NULL,
                    ended_at INTEGER,
                    last_seen_at INTEGER NOT NULL,
                    updated_at INTEGER NOT NULL,
                    synced_at INTEGER,
                    deleted INTEGER NOT NULL DEFAULT 0
                );
                CREATE INDEX idx_sessions_user_universe_started ON sessions(user_id, universe_id, started_at);
                CREATE TABLE games (
                    universe_id INTEGER PRIMARY KEY,
                    name TEXT,
                    icon_url TEXT,
                    fetched_at INTEGER
                );
                PRAGMA user_version = 1;
                """;
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    private static async Task MigrateSchemaV2Async(SqliteConnection connection)
    {
        await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync();
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                CREATE TABLE cloud_accounts (
                    environment TEXT NOT NULL CHECK(environment IN ('staging', 'production')),
                    account_id TEXT NOT NULL,
                    device_id TEXT NOT NULL,
                    roblox_user_id TEXT,
                    device_name TEXT NOT NULL,
                    platform TEXT NOT NULL,
                    app_version TEXT NOT NULL,
                    updated_at INTEGER NOT NULL,
                    PRIMARY KEY(environment, account_id, device_id)
                );
                CREATE TABLE cloud_sync_state (
                    environment TEXT NOT NULL,
                    account_id TEXT NOT NULL,
                    last_successful_sync_at INTEGER,
                    last_attempt_at INTEGER,
                    status TEXT NOT NULL DEFAULT 'idle',
                    last_error_code TEXT,
                    PRIMARY KEY(environment, account_id)
                );
                CREATE TABLE cloud_totals (
                    environment TEXT NOT NULL,
                    account_id TEXT NOT NULL,
                    universe_id INTEGER NOT NULL,
                    total_seconds INTEGER NOT NULL,
                    first_played_at INTEGER,
                    last_played_at INTEGER,
                    updated_at INTEGER NOT NULL,
                    cached_at INTEGER NOT NULL,
                    PRIMARY KEY(environment, account_id, universe_id)
                );
                CREATE TABLE cloud_outbox (
                    event_id TEXT PRIMARY KEY,
                    environment TEXT NOT NULL CHECK(environment IN ('staging', 'production')),
                    account_id TEXT NOT NULL,
                    source_user_id INTEGER NOT NULL,
                    universe_id INTEGER NOT NULL,
                    seconds INTEGER NOT NULL CHECK(seconds BETWEEN 1 AND 86400),
                    started_at INTEGER NOT NULL,
                    ended_at INTEGER NOT NULL,
                    created_at INTEGER NOT NULL,
                    attempt_count INTEGER NOT NULL DEFAULT 0,
                    next_attempt_at INTEGER,
                    last_error_code TEXT,
                    is_blocked INTEGER NOT NULL DEFAULT 0 CHECK(is_blocked IN (0, 1)),
                    CHECK(ended_at > started_at)
                );
                CREATE INDEX idx_cloud_outbox_due
                    ON cloud_outbox(environment, account_id, is_blocked, next_attempt_at, created_at);
                ALTER TABLE sessions ADD COLUMN presence_confirmed INTEGER NOT NULL DEFAULT 0 CHECK(presence_confirmed IN (0, 1));
                CREATE TABLE session_sync_progress (
                    session_id TEXT PRIMARY KEY REFERENCES sessions(id),
                    exported_seconds INTEGER NOT NULL DEFAULT 0 CHECK(exported_seconds >= 0),
                    cloud_environment TEXT,
                    cloud_account_id TEXT
                );
                PRAGMA user_version = 2;
                """;
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    private static async Task MigrateSchemaV3Async(SqliteConnection connection)
    {
        await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync();
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                ALTER TABLE cloud_totals ADD COLUMN observed_seconds INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE cloud_totals ADD COLUMN credited_seconds INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE cloud_totals ADD COLUMN eligible_seconds INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE cloud_totals ADD COLUMN trust_state TEXT;
                ALTER TABLE cloud_totals ADD COLUMN leaderboard_eligible INTEGER;
                PRAGMA user_version = 3;
                """;
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task SaveCloudAccountAsync(CloudAccountRecord account, CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var conn = await GetConnectionAsync();
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO cloud_accounts(environment, account_id, device_id, roblox_user_id, device_name, platform, app_version, updated_at)
                VALUES($environment, $accountId, $deviceId, $robloxUserId, $deviceName, $platform, $appVersion, $updatedAt)
                ON CONFLICT(environment, account_id, device_id) DO UPDATE SET
                    roblox_user_id = excluded.roblox_user_id,
                    device_name = excluded.device_name,
                    platform = excluded.platform,
                    app_version = excluded.app_version,
                    updated_at = excluded.updated_at;
                INSERT INTO cloud_sync_state(environment, account_id, status)
                VALUES($environment, $accountId, 'idle')
                ON CONFLICT(environment, account_id) DO UPDATE SET status = 'idle', last_error_code = NULL;
                """;
            cmd.Parameters.AddWithValue("$environment", account.Environment);
            cmd.Parameters.AddWithValue("$accountId", account.AccountId);
            cmd.Parameters.AddWithValue("$deviceId", account.DeviceId);
            cmd.Parameters.AddWithValue("$robloxUserId", account.RobloxUserId ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$deviceName", account.DeviceName);
            cmd.Parameters.AddWithValue("$platform", account.Platform);
            cmd.Parameters.AddWithValue("$appVersion", account.AppVersion);
            cmd.Parameters.AddWithValue("$updatedAt", account.UpdatedAt);
            await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task<List<CloudAccountRecord>> GetCloudAccountsAsync(CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT environment, account_id, device_id, roblox_user_id, device_name, platform, app_version, updated_at FROM cloud_accounts ORDER BY updated_at DESC;";
            var results = new List<CloudAccountRecord>();
            using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                results.Add(new CloudAccountRecord(
                    reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    await reader.IsDBNullAsync(3, ct) ? null : reader.GetString(3),
                    reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetInt64(7)));
            }
            return results;
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task<CloudSyncStateRecord?> GetCloudSyncStateAsync(string environment, string accountId, CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT environment, account_id, last_successful_sync_at, last_attempt_at, status, last_error_code FROM cloud_sync_state WHERE environment = $environment AND account_id = $accountId;";
            cmd.Parameters.AddWithValue("$environment", environment);
            cmd.Parameters.AddWithValue("$accountId", accountId);
            using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;
            return new CloudSyncStateRecord(
                reader.GetString(0), reader.GetString(1),
                await reader.IsDBNullAsync(2, ct) ? null : reader.GetInt64(2),
                await reader.IsDBNullAsync(3, ct) ? null : reader.GetInt64(3),
                reader.GetString(4),
                await reader.IsDBNullAsync(5, ct) ? null : reader.GetString(5));
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task SetCloudSyncStateAsync(CloudSyncStateRecord state, CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO cloud_sync_state(environment, account_id, last_successful_sync_at, last_attempt_at, status, last_error_code)
                VALUES($environment, $accountId, $lastSuccess, $lastAttempt, $status, $error)
                ON CONFLICT(environment, account_id) DO UPDATE SET
                    last_successful_sync_at = excluded.last_successful_sync_at,
                    last_attempt_at = excluded.last_attempt_at,
                    status = excluded.status,
                    last_error_code = excluded.last_error_code;
                """;
            cmd.Parameters.AddWithValue("$environment", state.Environment);
            cmd.Parameters.AddWithValue("$accountId", state.AccountId);
            cmd.Parameters.AddWithValue("$lastSuccess", state.LastSuccessfulSyncAt ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$lastAttempt", state.LastAttemptAt ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$status", state.Status);
            cmd.Parameters.AddWithValue("$error", state.LastErrorCode ?? (object)DBNull.Value);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task<List<CloudTotalRecord>> GetCloudTotalsAsync(string environment, string accountId, CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT environment, account_id, universe_id, total_seconds, first_played_at, last_played_at, updated_at, cached_at, observed_seconds, credited_seconds, eligible_seconds, trust_state, leaderboard_eligible FROM cloud_totals WHERE environment = $environment AND account_id = $accountId ORDER BY universe_id;";
            cmd.Parameters.AddWithValue("$environment", environment);
            cmd.Parameters.AddWithValue("$accountId", accountId);
            var results = new List<CloudTotalRecord>();
            using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                long observed = reader.GetInt64(8);
                long credited = reader.GetInt64(9);
                long eligible = reader.GetInt64(10);
                string? trustState = await reader.IsDBNullAsync(11, ct) ? null : reader.GetString(11);
                bool? leaderboardEligible = await reader.IsDBNullAsync(12, ct) ? null : (bool?)(reader.GetInt32(12) != 0);
                results.Add(new CloudTotalRecord(
                    reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3),
                    await reader.IsDBNullAsync(4, ct) ? null : reader.GetInt64(4),
                    await reader.IsDBNullAsync(5, ct) ? null : reader.GetInt64(5),
                    reader.GetInt64(6), reader.GetInt64(7),
                    credited, observed, eligible, trustState, leaderboardEligible));
            }
            return results;
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task ReplaceCloudTotalsAsync(string environment, string accountId, IReadOnlyCollection<CloudTotalRecord> totals, CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var conn = await GetConnectionAsync();
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
            using var delete = conn.CreateCommand();
            delete.Transaction = tx;
            delete.CommandText = "DELETE FROM cloud_totals WHERE environment = $environment AND account_id = $accountId;";
            delete.Parameters.AddWithValue("$environment", environment);
            delete.Parameters.AddWithValue("$accountId", accountId);
            await delete.ExecuteNonQueryAsync(ct);

            foreach (var total in totals)
            {
                using var insert = conn.CreateCommand();
                insert.Transaction = tx;
                insert.CommandText = "INSERT INTO cloud_totals(environment, account_id, universe_id, total_seconds, first_played_at, last_played_at, updated_at, cached_at, observed_seconds, credited_seconds, eligible_seconds, trust_state, leaderboard_eligible) VALUES($environment, $accountId, $universeId, $seconds, $first, $last, $updated, $cached, $observed, $credited, $eligible, $trust, $leaderboard);";
                insert.Parameters.AddWithValue("$environment", environment);
                insert.Parameters.AddWithValue("$accountId", accountId);
                insert.Parameters.AddWithValue("$universeId", total.UniverseId);
                insert.Parameters.AddWithValue("$seconds", total.TotalSeconds);
                insert.Parameters.AddWithValue("$first", total.FirstPlayedAt ?? (object)DBNull.Value);
                insert.Parameters.AddWithValue("$last", total.LastPlayedAt ?? (object)DBNull.Value);
                insert.Parameters.AddWithValue("$updated", total.UpdatedAt);
                insert.Parameters.AddWithValue("$cached", total.CachedAt);
                insert.Parameters.AddWithValue("$observed", total.ObservedSeconds);
                insert.Parameters.AddWithValue("$credited", total.CreditedSeconds);
                insert.Parameters.AddWithValue("$eligible", total.EligibleSeconds);
                insert.Parameters.AddWithValue("$trust", total.TrustState ?? (object)DBNull.Value);
                insert.Parameters.AddWithValue("$leaderboard", total.LeaderboardEligible is null ? (object)DBNull.Value : total.LeaderboardEligible.Value ? 1 : 0);
                await insert.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task QueueCloudEventsAsync(IReadOnlyCollection<CloudOutboxEvent> events, IReadOnlyCollection<CloudSessionExportProgress> exportedProgress, CancellationToken ct = default)
    {
        if (events.Count == 0) throw new ArgumentException("At least one Cloud event is required.", nameof(events));
        if (events.Any(item => item.Seconds is < 1 or > 86400 || item.EndedAt <= item.StartedAt))
            throw new ArgumentException("Cloud event seconds and timestamps are invalid.", nameof(events));

        await _writerLock.WaitAsync(ct);
        try
        {
            var conn = await GetConnectionAsync();
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
            foreach (var item in events)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO cloud_outbox(event_id, environment, account_id, source_user_id, universe_id, seconds, started_at, ended_at, created_at, attempt_count, next_attempt_at, last_error_code, is_blocked)
                    VALUES($eventId, $environment, $accountId, $userId, $universeId, $seconds, $startedAt, $endedAt, $createdAt, $attemptCount, $nextAttemptAt, $error, $blocked);
                    """;
                cmd.Parameters.AddWithValue("$eventId", item.EventId);
                cmd.Parameters.AddWithValue("$environment", item.Environment);
                cmd.Parameters.AddWithValue("$accountId", item.AccountId);
                cmd.Parameters.AddWithValue("$userId", item.SourceUserId);
                cmd.Parameters.AddWithValue("$universeId", item.UniverseId);
                cmd.Parameters.AddWithValue("$seconds", item.Seconds);
                cmd.Parameters.AddWithValue("$startedAt", item.StartedAt);
                cmd.Parameters.AddWithValue("$endedAt", item.EndedAt);
                cmd.Parameters.AddWithValue("$createdAt", item.CreatedAt);
                cmd.Parameters.AddWithValue("$attemptCount", item.AttemptCount);
                cmd.Parameters.AddWithValue("$nextAttemptAt", item.NextAttemptAt ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("$error", item.LastErrorCode ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("$blocked", item.IsBlocked ? 1 : 0);
                await cmd.ExecuteNonQueryAsync(ct);
            }

            foreach (var progress in exportedProgress)
            {
                if (progress.ExportedSeconds < 0) throw new ArgumentOutOfRangeException(nameof(exportedProgress));
                using var validate = conn.CreateCommand();
                validate.Transaction = tx;
                validate.CommandText = """
                    SELECT s.user_id, s.universe_id, s.started_at, s.ended_at, s.presence_confirmed,
                           p.cloud_environment, p.cloud_account_id
                    FROM sessions s LEFT JOIN session_sync_progress p ON p.session_id = s.id
                    WHERE s.id = $sessionId AND s.deleted = 0;
                    """;
                validate.Parameters.AddWithValue("$sessionId", progress.SessionId);
                using (var reader = await validate.ExecuteReaderAsync(ct))
                {
                    if (!await reader.ReadAsync(ct) || await reader.IsDBNullAsync(3, ct) || reader.GetInt32(4) == 0)
                        throw new InvalidOperationException("Only Presence-confirmed completed sessions can enter Cloud outbox.");
                    long duration = Math.Max(0, reader.GetInt64(3) - reader.GetInt64(2));
                    if (progress.ExportedSeconds > duration)
                        throw new ArgumentOutOfRangeException(nameof(exportedProgress), "Exported playtime exceeds source session duration.");
                    if (!await reader.IsDBNullAsync(5, ct)
                        && (!string.Equals(reader.GetString(5), progress.Environment, StringComparison.Ordinal)
                            || !string.Equals(reader.GetString(6), progress.AccountId, StringComparison.Ordinal)))
                        throw new InvalidOperationException("A session cannot change its assigned Cloud account.");
                }
                if (!events.Any(item => item.Environment == progress.Environment && item.AccountId == progress.AccountId))
                    throw new InvalidOperationException("Session progress must be committed with an event for the same Cloud account.");
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO session_sync_progress(session_id, exported_seconds, cloud_environment, cloud_account_id)
                    VALUES($sessionId, $seconds, $environment, $accountId)
                    ON CONFLICT(session_id) DO UPDATE SET
                        exported_seconds = MAX(exported_seconds, excluded.exported_seconds),
                        cloud_environment = COALESCE(session_sync_progress.cloud_environment, excluded.cloud_environment),
                        cloud_account_id = COALESCE(session_sync_progress.cloud_account_id, excluded.cloud_account_id);
                    """;
                cmd.Parameters.AddWithValue("$sessionId", progress.SessionId);
                cmd.Parameters.AddWithValue("$seconds", progress.ExportedSeconds);
                cmd.Parameters.AddWithValue("$environment", progress.Environment);
                cmd.Parameters.AddWithValue("$accountId", progress.AccountId);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task<List<CloudOutboxEvent>> GetDueCloudEventsAsync(string environment, string accountId, long now, int limit = 50, CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT event_id, environment, account_id, source_user_id, universe_id, seconds, started_at, ended_at, created_at, attempt_count, next_attempt_at, last_error_code, is_blocked
                FROM cloud_outbox
                WHERE environment = $environment AND account_id = $accountId AND is_blocked = 0
                  AND (next_attempt_at IS NULL OR next_attempt_at <= $now)
                ORDER BY created_at, event_id LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$environment", environment);
            cmd.Parameters.AddWithValue("$accountId", accountId);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 50));
            var results = new List<CloudOutboxEvent>();
            using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                results.Add(new CloudOutboxEvent(
                    reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3), reader.GetInt64(4),
                    reader.GetInt32(5), reader.GetInt64(6), reader.GetInt64(7), reader.GetInt64(8), reader.GetInt32(9),
                    await reader.IsDBNullAsync(10, ct) ? null : reader.GetInt64(10),
                    await reader.IsDBNullAsync(11, ct) ? null : reader.GetString(11), reader.GetInt32(12) != 0));
            }
            return results;
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task AcknowledgeCloudEventsAsync(IReadOnlyCollection<string> eventIds, CancellationToken ct = default)
    {
        if (eventIds.Count == 0) return;
        await _writerLock.WaitAsync(ct);
        try
        {
            var conn = await GetConnectionAsync();
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
            foreach (string eventId in eventIds)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM cloud_outbox WHERE event_id = $eventId;";
                cmd.Parameters.AddWithValue("$eventId", eventId);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task RecordCloudEventFailureAsync(string eventId, int attemptCount, long? nextAttemptAt, string errorCode, bool blocked, CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE cloud_outbox SET attempt_count = $attempt, next_attempt_at = $next, last_error_code = $error, is_blocked = $blocked WHERE event_id = $eventId;";
            cmd.Parameters.AddWithValue("$eventId", eventId);
            cmd.Parameters.AddWithValue("$attempt", attemptCount);
            cmd.Parameters.AddWithValue("$next", nextAttemptAt ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$error", errorCode);
            cmd.Parameters.AddWithValue("$blocked", blocked ? 1 : 0);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task<int> GetExportedSecondsAsync(string sessionId, CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT exported_seconds FROM session_sync_progress WHERE session_id = $sessionId;";
            cmd.Parameters.AddWithValue("$sessionId", sessionId);
            var result = await cmd.ExecuteScalarAsync(ct);
            return result is null or DBNull ? 0 : Convert.ToInt32(result, CultureInfo.InvariantCulture);
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task AssignCompletedSessionsToCloudAccountAsync(string environment, string accountId, CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT OR IGNORE INTO session_sync_progress(session_id, cloud_environment, cloud_account_id)
                SELECT id, $environment, $accountId FROM sessions
                WHERE deleted = 0 AND ended_at IS NOT NULL AND presence_confirmed = 1;
                UPDATE session_sync_progress
                SET cloud_environment = COALESCE(cloud_environment, $environment),
                    cloud_account_id = COALESCE(cloud_account_id, $accountId)
                WHERE cloud_account_id IS NULL
                  AND session_id IN (
                      SELECT id FROM sessions WHERE deleted = 0 AND ended_at IS NOT NULL AND presence_confirmed = 1
                  );
                """;
            cmd.Parameters.AddWithValue("$environment", environment);
            cmd.Parameters.AddWithValue("$accountId", accountId);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task<List<CloudSyncCandidate>> GetCloudSyncCandidatesAsync(CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT s.id, s.user_id, s.universe_id, s.started_at, s.ended_at,
                       COALESCE(p.exported_seconds, 0), p.cloud_environment, p.cloud_account_id
                FROM sessions s LEFT JOIN session_sync_progress p ON p.session_id = s.id
                WHERE s.deleted = 0 AND s.ended_at IS NOT NULL AND s.presence_confirmed = 1
                ORDER BY s.user_id, s.universe_id, s.started_at, s.id;
                """;
            var results = new List<CloudSyncCandidate>();
            using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                results.Add(new CloudSyncCandidate(
                    reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4),
                    reader.GetInt32(5),
                    await reader.IsDBNullAsync(6, ct) ? null : reader.GetString(6),
                    await reader.IsDBNullAsync(7, ct) ? null : reader.GetString(7)));
            }
            return results;
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task<CloudOutboxStats> GetCloudOutboxStatsAsync(string environment, string accountId, CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*), COALESCE(SUM(seconds), 0), COALESCE(SUM(CASE WHEN is_blocked = 1 THEN 1 ELSE 0 END), 0) FROM cloud_outbox WHERE environment = $environment AND account_id = $accountId;";
            cmd.Parameters.AddWithValue("$environment", environment);
            cmd.Parameters.AddWithValue("$accountId", accountId);
            using var reader = await cmd.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            return new CloudOutboxStats(reader.GetInt32(0), reader.GetInt64(1), reader.GetInt32(2));
        }
        finally
        {
            _writerLock.Release();
        }
    }

    private static long NowUnix() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public async Task<SessionRow> OpenSessionAsync(long userId, long universeId, long placeId, string? jobId = null, CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var id = GenerateUlid();
            var now = NowUnix();

            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO sessions (id, user_id, universe_id, place_id, job_id, started_at, ended_at, last_seen_at, updated_at, deleted)
                VALUES ($id, $userId, $universeId, $placeId, $jobId, $startedAt, NULL, $lastSeenAt, $updatedAt, 0);
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$userId", userId);
            cmd.Parameters.AddWithValue("$universeId", universeId);
            cmd.Parameters.AddWithValue("$placeId", placeId);
            cmd.Parameters.AddWithValue("$jobId", jobId ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$startedAt", now);
            cmd.Parameters.AddWithValue("$lastSeenAt", now);
            cmd.Parameters.AddWithValue("$updatedAt", now);
            await cmd.ExecuteNonQueryAsync(ct);

            return new SessionRow(id, userId, universeId, placeId, jobId, now, null, now, now, 0);
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task<int> ConfirmUnconfirmedSessionsAsync(long userId, CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE sessions SET presence_confirmed = 1, updated_at = $now WHERE user_id = $userId AND deleted = 0 AND ended_at IS NOT NULL AND presence_confirmed = 0;";
            cmd.Parameters.AddWithValue("$userId", userId);
            cmd.Parameters.AddWithValue("$now", NowUnix());
            return await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task<List<SessionRow>> GetOpenSessionsAsync(CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, user_id, universe_id, place_id, job_id, started_at, ended_at, last_seen_at, updated_at, deleted
                FROM sessions WHERE deleted = 0 AND ended_at IS NULL;
                """;
            var results = new List<SessionRow>();
            using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                results.Add(new SessionRow(
                    reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3),
                    await reader.IsDBNullAsync(4, ct) ? null : reader.GetString(4), reader.GetInt64(5), null,
                    reader.GetInt64(7), reader.GetInt64(8), reader.GetInt32(9)));
            }
            return results;
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task<bool> TouchSessionAsync(string sessionId, CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var now = NowUnix();

            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE sessions
                SET last_seen_at = $now, updated_at = $now
                WHERE id = $id AND deleted = 0 AND ended_at IS NULL;
                """;
            cmd.Parameters.AddWithValue("$id", sessionId);
            cmd.Parameters.AddWithValue("$now", now);
            var rows = await cmd.ExecuteNonQueryAsync(ct);
            return rows > 0;
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task<EndSessionResult> EndSessionAsync(string sessionId, long? endedAt = null, bool presenceConfirmed = false, CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var now = NowUnix();
            var endTime = endedAt ?? now;

            var conn = await GetConnectionAsync();

            // First, get current session values for clamping
            using var selectCmd = conn.CreateCommand();
            selectCmd.CommandText = "SELECT started_at, last_seen_at FROM sessions WHERE id = $id AND deleted = 0 AND ended_at IS NULL;";
            selectCmd.Parameters.AddWithValue("$id", sessionId);

            long startedAt = 0;
            long lastSeenAt = 0;
            using (var reader = await selectCmd.ExecuteReaderAsync(ct))
            {
                if (await reader.ReadAsync(ct))
                {
                    startedAt = reader.GetInt64(0);
                    lastSeenAt = reader.GetInt64(1);
                }
                else
                {
                    return new EndSessionResult(false, 0, 0, 0);
                }
            }

            // Apply clamping in C#
            if (endTime < startedAt)
                endTime = startedAt;
            else if (endTime < lastSeenAt)
                endTime = lastSeenAt;

            var finalLastSeenAt = endTime > lastSeenAt ? endTime : lastSeenAt;

            using var updateCmd = conn.CreateCommand();
            updateCmd.CommandText = """
                UPDATE sessions
                SET ended_at = $endedAt,
                    last_seen_at = $lastSeenAt,
                    updated_at = $now,
                    presence_confirmed = $presenceConfirmed
                WHERE id = $id AND deleted = 0 AND ended_at IS NULL;
                """;
            updateCmd.Parameters.AddWithValue("$id", sessionId);
            updateCmd.Parameters.AddWithValue("$endedAt", endTime);
            updateCmd.Parameters.AddWithValue("$lastSeenAt", finalLastSeenAt);
            updateCmd.Parameters.AddWithValue("$now", now);
            updateCmd.Parameters.AddWithValue("$presenceConfirmed", presenceConfirmed ? 1 : 0);
            var rows = await updateCmd.ExecuteNonQueryAsync(ct);
            
            if (rows > 0)
            {
                return new EndSessionResult(true, endTime, finalLastSeenAt, now);
            }
            return new EndSessionResult(false, 0, 0, 0);
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public sealed record EndSessionResult(bool Success, long EndedAt, long LastSeenAt, long UpdatedAt);

    public async Task<int> CloseOrphansAsync(CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var now = NowUnix();

            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE sessions
                SET ended_at = last_seen_at, updated_at = $now
                WHERE deleted = 0 AND ended_at IS NULL;
                """;
            cmd.Parameters.AddWithValue("$now", now);
            return await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task<List<UniverseTotal>> GetTotalsPerUniverseAsync(long userId, CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT universe_id, SUM(COALESCE(ended_at, last_seen_at) - started_at) as total_seconds
                FROM sessions
                WHERE user_id = $userId AND deleted = 0
                GROUP BY universe_id
                ORDER BY total_seconds DESC;
                """;
            cmd.Parameters.AddWithValue("$userId", userId);

            var results = new List<UniverseTotal>();
            using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                results.Add(new UniverseTotal(
                    reader.GetInt64(0),
                    Math.Max(0, reader.GetInt64(1))
                ));
            }
            return results;
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task<List<SessionRow>> GetSessionsAsync(long userId, long universeId, CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, user_id, universe_id, place_id, job_id, started_at, ended_at, last_seen_at, updated_at, deleted
                FROM sessions
                WHERE user_id = $userId AND universe_id = $universeId AND deleted = 0
                ORDER BY started_at DESC;
                """;
            cmd.Parameters.AddWithValue("$userId", userId);
            cmd.Parameters.AddWithValue("$universeId", universeId);

            var results = new List<SessionRow>();
            using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                results.Add(new SessionRow(
                    reader.GetString(0),
                    reader.GetInt64(1),
                    reader.GetInt64(2),
                    reader.GetInt64(3),
                    await reader.IsDBNullAsync(4, ct) ? null : reader.GetString(4),
                    reader.GetInt64(5),
                    await reader.IsDBNullAsync(6, ct) ? null : reader.GetInt64(6),
                    reader.GetInt64(7),
                    reader.GetInt64(8),
                    reader.GetInt32(9)
                ));
            }
            return results;
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task<int> DeleteAllForUserAsync(long userId, CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var now = NowUnix();

            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE sessions
                SET deleted = 1, updated_at = $now
                WHERE user_id = $userId AND deleted = 0;
                """;
            cmd.Parameters.AddWithValue("$userId", userId);
            cmd.Parameters.AddWithValue("$now", now);
            return await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task<bool> UpsertGameAsync(long universeId, string? name, string? iconUrl, CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var now = NowUnix();

            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO games (universe_id, name, icon_url, fetched_at)
                VALUES ($universeId, $name, $iconUrl, $fetchedAt)
                ON CONFLICT(universe_id) DO UPDATE SET
                    name = COALESCE($name, name),
                    icon_url = COALESCE($iconUrl, icon_url),
                    fetched_at = $fetchedAt;
                """;
            cmd.Parameters.AddWithValue("$universeId", universeId);
            cmd.Parameters.AddWithValue("$name", name ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$iconUrl", iconUrl ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$fetchedAt", now);
            await cmd.ExecuteNonQueryAsync(ct);
            return true;
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public async Task<GameRow?> GetGameAsync(long universeId, CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT universe_id, name, icon_url, fetched_at FROM games WHERE universe_id = $universeId;";
            cmd.Parameters.AddWithValue("$universeId", universeId);

            using var reader = await cmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                return new GameRow(
                    reader.GetInt64(0),
                    await reader.IsDBNullAsync(1, ct) ? null : reader.GetString(1),
                    await reader.IsDBNullAsync(2, ct) ? null : reader.GetString(2),
                    reader.GetInt64(3)
                );
            }
            return null;
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            _connection?.Dispose();
        }
        finally
        {
            _writerLock.Dispose();
        }
    }

    private static string GenerateUlid()
    {
        // Generate a ULID-compatible 26-char string (Crockford's Base32)
        // 48-bit timestamp + 80-bit randomness
        var timestamp = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var random = new byte[10];
        RandomNumberGenerator.Fill(random);

        const string encoding = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
        Span<char> result = stackalloc char[26];

        // Encode 48-bit timestamp (10 chars)
        for (int i = 9; i >= 0; i--)
        {
            result[i] = encoding[(int)(timestamp & 0x1F)];
            timestamp >>= 5;
        }

        // Encode 80-bit randomness (16 chars)
        int bitPos = 0;
        for (int i = 10; i < 26; i++)
        {
            int byteIndex = bitPos / 8;
            int bitOffset = bitPos % 8;
            int val;
            if (bitOffset <= 3)
            {
                val = (random[byteIndex] >> bitOffset) & 0x1F;
            }
            else
            {
                val = ((random[byteIndex] >> bitOffset) | (random[byteIndex + 1] << (8 - bitOffset))) & 0x1F;
            }
            result[i] = encoding[val];
            bitPos += 5;
        }

        return new string(result);
    }

    /// <summary>
    /// Test-only: creates a session with specific timestamps for testing.
    /// </summary>
    public async Task<SessionRow> CreateTestSessionAsync(
        long userId,
        long universeId,
        long placeId,
        long startedAt,
        long? endedAt = null,
        long? lastSeenAt = null,
        string? jobId = null,
        bool presenceConfirmed = false,
        CancellationToken ct = default)
    {
        await _writerLock.WaitAsync(ct);
        try
        {
            var id = GenerateUlid();
            var now = lastSeenAt ?? startedAt;
            var updatedAt = endedAt ?? lastSeenAt ?? startedAt;

            var conn = await GetConnectionAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO sessions (id, user_id, universe_id, place_id, job_id, started_at, ended_at, last_seen_at, updated_at, deleted, presence_confirmed)
                VALUES ($id, $userId, $universeId, $placeId, $jobId, $startedAt, $endedAt, $lastSeenAt, $updatedAt, 0, $presenceConfirmed);
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$userId", userId);
            cmd.Parameters.AddWithValue("$universeId", universeId);
            cmd.Parameters.AddWithValue("$placeId", placeId);
            cmd.Parameters.AddWithValue("$jobId", jobId ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$startedAt", startedAt);
            cmd.Parameters.AddWithValue("$endedAt", endedAt ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("$lastSeenAt", lastSeenAt ?? startedAt);
            cmd.Parameters.AddWithValue("$updatedAt", endedAt ?? lastSeenAt ?? startedAt);
            cmd.Parameters.AddWithValue("$presenceConfirmed", presenceConfirmed ? 1 : 0);
            await cmd.ExecuteNonQueryAsync(ct);

            return new SessionRow(id, userId, universeId, placeId, jobId, startedAt, endedAt, lastSeenAt ?? startedAt, updatedAt, 0);
        }
        finally
        {
            _writerLock.Release();
        }
    }

    public sealed record SessionRow(
        string Id,
        long UserId,
        long UniverseId,
        long PlaceId,
        string? JobId,
        long StartedAt,
        long? EndedAt,
        long LastSeenAt,
        long UpdatedAt,
        int Deleted
    );

    public sealed record UniverseTotal(long UniverseId, long TotalSeconds);

    public sealed record GameRow(long UniverseId, string? Name, string? IconUrl, long FetchedAt);
}