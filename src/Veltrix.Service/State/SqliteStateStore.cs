namespace Veltrix.Service.State;

using Veltrix.Core.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Text.Json;

/// <summary>
/// SQLite implementation of state storage.
/// </summary>
public sealed class SqliteStateStore : IStateStore, IAuditLogger, IDisposable
{
    private readonly string _connectionString;
    private readonly ILogger<SqliteStateStore> _logger;
    private readonly StateStoreOptions _options;
    private readonly string _databasePath;
    private long _nextStorageCheck;
    private bool _canPersistHistory = true;
    private bool _disposed;

    public SqliteStateStore(ILogger<SqliteStateStore> logger, IOptions<StateStoreOptions> options)
    {
        _logger = logger;
        _options = options.Value;

        _databasePath = GetDatabasePath();
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        InitializeDatabase();
    }

    private string GetDatabasePath()
    {
        var baseDir = _options.DatabasePath;
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = ProductData.DirectoryPath;
        }

        Directory.CreateDirectory(baseDir);
        return Path.Combine(baseDir, "state.db");
    }

    private void InitializeDatabase()
    {
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        var schema = Convert.ToInt32(cmd.ExecuteScalar());
        if (schema > AgentProtocol.ConfigurationSchema)
            throw new InvalidDataException("The database schema is newer than this deployment.");
        using var transaction = connection.BeginTransaction();
        cmd.Transaction = transaction;
        cmd.CommandText = @"
            -- Preferences
            CREATE TABLE IF NOT EXISTS preferences (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS application_runs (
                application_id TEXT PRIMARY KEY,
                result TEXT NOT NULL
            );

            -- Audit log
            CREATE TABLE IF NOT EXISTS audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                activity_type INTEGER NOT NULL,
                activity_confidence REAL NOT NULL,
                foreground_process TEXT NOT NULL,
                reason_primary_factor TEXT NOT NULL,
                reason_factors TEXT NOT NULL,
                reason_explanation TEXT NOT NULL,
                proposed_action_type TEXT NOT NULL,
                proposed_action_json TEXT NOT NULL,
                applied INTEGER NOT NULL,
                apply_result INTEGER,
                safety_checks_json TEXT NOT NULL,
                restore_data TEXT,
                evaluation_duration_ms INTEGER NOT NULL,
                apply_duration_ms INTEGER NOT NULL,
                system_state_json TEXT,
                error_message TEXT
            );

            CREATE INDEX IF NOT EXISTS idx_audit_timestamp ON audit_log(timestamp_utc);
            CREATE INDEX IF NOT EXISTS idx_audit_activity ON audit_log(activity_type);
            CREATE INDEX IF NOT EXISTS idx_audit_applied ON audit_log(applied);

            -- Telemetry snapshots
            CREATE TABLE IF NOT EXISTS telemetry (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                cpu_usage REAL NOT NULL,
                gpu_usage REAL,
                memory_pressure REAL NOT NULL,
                battery_percent INTEGER NOT NULL,
                power_source INTEGER NOT NULL,
                thermal_state INTEGER NOT NULL,
                foreground_app TEXT NOT NULL,
                activity_type INTEGER NOT NULL,
                automation_enabled INTEGER NOT NULL,
                extended_metrics_json TEXT
            );

            CREATE INDEX IF NOT EXISTS idx_telemetry_timestamp ON telemetry(timestamp_utc);
            CREATE INDEX IF NOT EXISTS idx_telemetry_activity ON telemetry(activity_type);

            -- Restore points
            CREATE TABLE IF NOT EXISTS restore_points (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                audit_log_id INTEGER NOT NULL,
                category INTEGER NOT NULL,
                previous_value_json TEXT NOT NULL,
                created_at TEXT NOT NULL,
                used INTEGER NOT NULL DEFAULT 0,
                used_at TEXT,
                FOREIGN KEY (audit_log_id) REFERENCES audit_log(id)
            );

            CREATE INDEX IF NOT EXISTS idx_restore_category ON restore_points(category);
            CREATE INDEX IF NOT EXISTS idx_restore_used ON restore_points(used);
        ";
        cmd.ExecuteNonQuery();
        if (schema < AgentProtocol.ConfigurationSchema)
        {
            cmd.CommandText = $"PRAGMA user_version = {AgentProtocol.ConfigurationSchema}";
            cmd.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    internal bool CanPersistHistory()
    {
        var now = Environment.TickCount64;
        var checkAt = Interlocked.Read(ref _nextStorageCheck);
        if (now < checkAt || Interlocked.CompareExchange(ref _nextStorageCheck, now + 30000, checkAt) != checkAt)
            return Volatile.Read(ref _canPersistHistory);
        try
        {
            var volume = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_databasePath))!);
            var available = volume.AvailableFreeSpace >= 128L * 1024 * 1024;
            if (!available && _canPersistHistory) _logger.LogWarning("History writing paused because the state volume is low on free space");
            Volatile.Write(ref _canPersistHistory, available);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not check free space for history storage");
        }
        return Volatile.Read(ref _canPersistHistory);
    }

    private SqliteConnection OpenConnection()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    internal IReadOnlyList<ApplicationExecution> LoadApplicationExecutions()
    {
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT result FROM application_runs";
        using var reader = cmd.ExecuteReader();
        var results = new List<ApplicationExecution>();
        while (reader.Read())
        {
            try
            {
                if (JsonSerializer.Deserialize<ApplicationExecution>(reader.GetString(0), JsonOptions.Default) is { Application: not null } previous)
                    results.Add(previous);
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "An older application execution entry could not be read");
            }
        }
        return results;
    }

    internal HardwareInventory? LoadHardwareInventory()
    {
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT value FROM preferences WHERE key = 'hardware_inventory'";
        return cmd.ExecuteScalar() is string json
            ? JsonSerializer.Deserialize<HardwareInventory>(json, JsonOptions.Default) : null;
    }

    internal void SaveHardwareInventory(HardwareInventory inventory)
    {
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO preferences (key, value, updated_at)
            VALUES ('hardware_inventory', $value, $updated)
            """;
        cmd.Parameters.AddWithValue("$value", JsonSerializer.Serialize(inventory, JsonOptions.Default));
        cmd.Parameters.AddWithValue("$updated", inventory.ScannedAt.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    internal void SaveApplicationExecution(ApplicationExecution result)
    {
        if (!CanPersistHistory()) return;
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO application_runs (application_id, result) VALUES ($id, $result)";
        cmd.Parameters.AddWithValue("$id", result.Application.Id);
        cmd.Parameters.AddWithValue("$result", JsonSerializer.Serialize(result, JsonOptions.Default));
        cmd.ExecuteNonQuery();
    }

    public async Task<UserPreferences?> LoadPreferencesAsync(CancellationToken cancellationToken = default)
    {
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT value FROM preferences WHERE key = 'user_preferences'";
        var value = await cmd.ExecuteScalarAsync(cancellationToken) as string;
        if (value == null) return null;

        return JsonSerializer.Deserialize<UserPreferences>(value, JsonOptions.Default);
    }

    internal ApplicationSettings LoadApplicationSettings()
    {
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT value FROM preferences WHERE key = 'application_profiles'";
        if (cmd.ExecuteScalar() is not string json) return new();
        var settings = JsonSerializer.Deserialize<ApplicationSettings>(json, JsonOptions.Default);
        if (settings is null || settings.Profiles is null || settings.Baseline is null ||
            settings.Mode.HasValue && !Enum.IsDefined(settings.Mode.Value) || !Enum.IsDefined(settings.Restoration))
            throw new JsonException("Saved application settings do not match the expected schema.");
        return settings;
    }

    internal void SaveApplicationSettings(ApplicationSettings settings)
    {
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO preferences (key, value, updated_at)
            VALUES ('application_profiles', $value, $updated)
            """;
        cmd.Parameters.AddWithValue("$value", JsonSerializer.Serialize(settings, JsonOptions.Default));
        cmd.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public async Task SavePreferencesAsync(UserPreferences preferences, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(preferences, JsonOptions.Default);
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            INSERT OR REPLACE INTO preferences (key, value, updated_at)
            VALUES ('user_preferences', $value, $updated)";
        cmd.Parameters.AddWithValue("$value", json);
        cmd.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task StoreTelemetryAsync(TelemetrySnapshot snapshot, CancellationToken cancellationToken = default)
    {
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO telemetry (
                timestamp_utc, cpu_usage, gpu_usage, memory_pressure,
                battery_percent, power_source, thermal_state,
                foreground_app, activity_type, automation_enabled, extended_metrics_json
            ) VALUES (
                $ts, $cpu, $gpu, $mem, $batt, $ps, $thermal, $app, $activity, $auto, $ext
            )";
        cmd.Parameters.AddWithValue("$ts", snapshot.Timestamp.ToString("O"));
        cmd.Parameters.AddWithValue("$cpu", snapshot.CpuUsagePercent);
        cmd.Parameters.AddWithValue("$gpu", snapshot.GpuUsagePercent ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$mem", snapshot.MemoryPressurePercent);
        cmd.Parameters.AddWithValue("$batt", snapshot.BatteryPercent);
        cmd.Parameters.AddWithValue("$ps", (int)snapshot.PowerSource);
        cmd.Parameters.AddWithValue("$thermal", (int)snapshot.ThermalState);
        cmd.Parameters.AddWithValue("$app", snapshot.ForegroundApp);
        cmd.Parameters.AddWithValue("$activity", (int)snapshot.ActivityType);
        cmd.Parameters.AddWithValue("$auto", snapshot.AutomationEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$ext", snapshot.ExtendedMetricsJson ?? (object)DBNull.Value);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TelemetrySnapshot>> GetTelemetryHistoryAsync(
        DateTimeOffset? since = null, int limit = 1000, CancellationToken cancellationToken = default,
        bool sampleAcrossRange = false)
    {
        var results = new List<TelemetrySnapshot>();
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            SELECT * FROM telemetry
            WHERE ($since IS NULL OR timestamp_utc >= $since)
            ORDER BY timestamp_utc DESC
            LIMIT $limit";
        if (sampleAcrossRange && since.HasValue && limit > 1)
        {
            cmd.CommandText = """
                WITH ranked AS (
                    SELECT telemetry.*, ROW_NUMBER() OVER (ORDER BY timestamp_utc DESC, id DESC) AS position,
                        COUNT(*) OVER () AS total
                    FROM telemetry WHERE timestamp_utc >= $since
                )
                SELECT * FROM ranked
                WHERE position = total OR (position - 1) % MAX(1, (total + $limit - 3) / ($limit - 1)) = 0
                ORDER BY position
                LIMIT $limit
                """;
        }
        cmd.Parameters.AddWithValue("$since", since?.ToString("O") ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$limit", limit);

        using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(new TelemetrySnapshot
            {
                Id = reader.GetInt64(0),
                Timestamp = DateTimeOffset.Parse(reader.GetString(1)),
                CpuUsagePercent = reader.GetDouble(2),
                GpuUsagePercent = reader.IsDBNull(3) ? null : reader.GetDouble(3),
                MemoryPressurePercent = reader.GetDouble(4),
                BatteryPercent = reader.GetInt32(5),
                PowerSource = (PowerSource)reader.GetInt32(6),
                ThermalState = (ThermalState)reader.GetInt32(7),
                ForegroundApp = reader.GetString(8),
                ActivityType = (ActivityType)reader.GetInt32(9),
                AutomationEnabled = reader.GetInt32(10) == 1,
                ExtendedMetricsJson = reader.IsDBNull(11) ? null : reader.GetString(11)
            });
        }
        return results;
    }

    public async Task SaveRestorePointAsync(RestorePoint restorePoint, CancellationToken cancellationToken = default)
    {
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO restore_points (audit_log_id, category, previous_value_json, created_at)
            VALUES ($auditId, $cat, $val, $created)";
        cmd.Parameters.AddWithValue("$auditId", restorePoint.AuditLogId);
        cmd.Parameters.AddWithValue("$cat", (int)restorePoint.Category);
        cmd.Parameters.AddWithValue("$val", restorePoint.PreviousValueJson);
        cmd.Parameters.AddWithValue("$created", restorePoint.CreatedAt.ToString("O"));
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<RestorePoint>> GetRestorePointsAsync(
        RestorePoint.SettingCategory category, CancellationToken cancellationToken = default)
    {
        var results = new List<RestorePoint>();
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            SELECT * FROM restore_points
            WHERE category = $cat AND used = 0
            ORDER BY created_at DESC";
        cmd.Parameters.AddWithValue("$cat", (int)category);

        using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(new RestorePoint
            {
                Id = reader.GetInt64(0),
                AuditLogId = reader.GetInt64(1),
                Category = (RestorePoint.SettingCategory)reader.GetInt32(2),
                PreviousValueJson = reader.GetString(3),
                CreatedAt = DateTimeOffset.Parse(reader.GetString(4)),
                IsUsed = reader.GetInt32(5) == 1,
                UsedAt = reader.IsDBNull(6) ? null : DateTimeOffset.Parse(reader.GetString(6))
            });
        }
        return results;
    }

    public async Task MarkRestorePointUsedAsync(long restorePointId, CancellationToken cancellationToken = default)
    {
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE restore_points SET used = 1, used_at = $used WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", restorePointId);
        cmd.Parameters.AddWithValue("$used", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task CleanupAsync(TimeSpan auditRetention, TimeSpan telemetryRetention, CancellationToken cancellationToken = default)
    {
        var auditCutoff = DateTimeOffset.UtcNow - auditRetention;
        var telemetryCutoff = DateTimeOffset.UtcNow - telemetryRetention;

        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM audit_log WHERE timestamp_utc < $cutoff AND NOT EXISTS (SELECT 1 FROM restore_points WHERE audit_log_id = audit_log.id)";
        cmd.Parameters.AddWithValue("$cutoff", auditCutoff.ToString("O"));
        var auditDeleted = await cmd.ExecuteNonQueryAsync(cancellationToken);

        cmd.CommandText = "DELETE FROM telemetry WHERE timestamp_utc < $cutoff";
        cmd.Parameters["$cutoff"].Value = telemetryCutoff.ToString("O");
        var telemetryDeleted = await cmd.ExecuteNonQueryAsync(cancellationToken);

        cmd.CommandText = "DELETE FROM restore_points WHERE used = 1 AND used_at < $cutoff";
        cmd.Parameters["$cutoff"].Value = auditCutoff.ToString("O");
        var restoreDeleted = await cmd.ExecuteNonQueryAsync(cancellationToken);

        _logger.LogInformation("Cleanup: {Audit} audit, {Telemetry} telemetry, {Restore} restore points deleted",
            auditDeleted, telemetryDeleted, restoreDeleted);
    }

    public async Task<DatabaseStats> GetStatsAsync(CancellationToken cancellationToken = default)
    {
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();

        cmd.CommandText = @"
            SELECT COUNT(*), MIN(timestamp_utc), MAX(timestamp_utc),
                (SELECT COUNT(*) FROM telemetry),
                (SELECT COUNT(*) FROM restore_points)
            FROM audit_log";
        using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        var auditCount = reader.GetInt64(0);
        DateTimeOffset? oldest = reader.IsDBNull(1) ? null : DateTimeOffset.Parse(reader.GetString(1));
        DateTimeOffset? newest = reader.IsDBNull(2) ? null : DateTimeOffset.Parse(reader.GetString(2));
        var size = new FileInfo(connection.DataSource).Length;
        return new DatabaseStats(auditCount, reader.GetInt64(3), reader.GetInt64(4), size, oldest, newest);
    }

    // IAuditLogger implementation
    public async Task<long> LogAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO audit_log (
                timestamp_utc, activity_type, activity_confidence, foreground_process,
                reason_primary_factor, reason_factors, reason_explanation,
                proposed_action_type, proposed_action_json, applied, apply_result,
                safety_checks_json, restore_data, evaluation_duration_ms, apply_duration_ms,
                system_state_json, error_message
            ) VALUES (
                $ts, $actType, $conf, $fgProc,
                $rpf, $rf, $re,
                $pat, $paj, $applied, $aresult,
                $scj, $rd, $edur, $adur,
                $ssj, $err
            );
            SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$ts", entry.Timestamp.ToString("O"));
        cmd.Parameters.AddWithValue("$actType", (int)entry.ActivityType);
        cmd.Parameters.AddWithValue("$conf", entry.ActivityConfidence);
        cmd.Parameters.AddWithValue("$fgProc", entry.ForegroundProcess);
        cmd.Parameters.AddWithValue("$rpf", entry.Reason.PrimaryFactor);
        cmd.Parameters.AddWithValue("$rf", JsonSerializer.Serialize(entry.Reason.ContributingFactors, JsonOptions.Default));
        cmd.Parameters.AddWithValue("$re", entry.Reason.HumanReadableExplanation);
        cmd.Parameters.AddWithValue("$pat", entry.ProposedAction.ActionType);
        cmd.Parameters.AddWithValue("$paj", JsonSerializer.Serialize(entry.ProposedAction, JsonOptions.Default));
        cmd.Parameters.AddWithValue("$applied", entry.Applied ? 1 : 0);
        cmd.Parameters.AddWithValue("$aresult", entry.ApplyResult.HasValue ? (int)entry.ApplyResult.Value : (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$scj", JsonSerializer.Serialize(entry.SafetyChecks, JsonOptions.Default));
        cmd.Parameters.AddWithValue("$rd", entry.RestoreData ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$edur", entry.EvaluationDurationMs);
        cmd.Parameters.AddWithValue("$adur", entry.ApplyDurationMs);
        cmd.Parameters.AddWithValue("$ssj", entry.SystemStateSnapshot ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$err", entry.ErrorMessage ?? (object)DBNull.Value);

        var result = await cmd.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt64(result);
    }

    public async Task UpdateAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            UPDATE audit_log SET
                applied = $applied,
                apply_result = $aresult,
                apply_duration_ms = $adur,
                restore_data = $rd,
                error_message = $err,
                reason_explanation = $explanation
            WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", entry.Id);
        cmd.Parameters.AddWithValue("$applied", entry.Applied ? 1 : 0);
        cmd.Parameters.AddWithValue("$aresult", entry.ApplyResult.HasValue ? (int)entry.ApplyResult.Value : (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$adur", entry.ApplyDurationMs);
        cmd.Parameters.AddWithValue("$rd", entry.RestoreData ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$err", entry.ErrorMessage ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$explanation", entry.Reason.HumanReadableExplanation);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AuditEntry>> QueryAsync(
        DateTimeOffset? since = null, ActivityType? activityType = null, bool? applied = null,
        int limit = 1000, CancellationToken cancellationToken = default)
    {
        var results = new List<AuditEntry>();
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        var where = new List<string>();
        if (since.HasValue) where.Add("timestamp_utc >= $since");
        if (activityType.HasValue) where.Add("activity_type = $actType");
        if (applied.HasValue) where.Add("applied = $applied");

        var whereClause = where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "";
        cmd.CommandText = $@"
            SELECT * FROM audit_log
            {whereClause}
            ORDER BY timestamp_utc DESC
            LIMIT $limit";
        if (since.HasValue) cmd.Parameters.AddWithValue("$since", since.Value.ToString("O"));
        if (activityType.HasValue) cmd.Parameters.AddWithValue("$actType", (int)activityType.Value);
        if (applied.HasValue) cmd.Parameters.AddWithValue("$applied", applied.Value ? 1 : 0);
        cmd.Parameters.AddWithValue("$limit", limit);

        using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            Dictionary<string, object>? factors;
            OptimizationAction? action;
            List<SafetyCheck>? safety;
            try
            {
                factors = JsonSerializer.Deserialize<Dictionary<string, object>>(reader.GetString(6), JsonOptions.Default);
                action = JsonSerializer.Deserialize<OptimizationAction>(reader.GetString(9), JsonOptions.Default);
                safety = JsonSerializer.Deserialize<List<SafetyCheck>>(reader.GetString(12), JsonOptions.Default);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                _logger.LogWarning(ex, "Could not load audit entry {Id} from an older format", reader.GetInt64(0));
                continue;
            }
            if (action is null) continue;
            results.Add(new AuditEntry
            {
                Id = reader.GetInt64(0),
                Timestamp = DateTimeOffset.Parse(reader.GetString(1)),
                ActivityType = (ActivityType)reader.GetInt32(2),
                ActivityConfidence = reader.GetDouble(3),
                ForegroundProcess = reader.GetString(4),
                Reason = DecisionReason.Create(
                    reader.GetString(5),
                    factors ?? new(),
                    reader.GetString(7)),
                ProposedAction = action,
                Applied = reader.GetInt32(10) == 1,
                ApplyResult = reader.IsDBNull(11) ? null : (CapabilityResult)reader.GetInt32(11),
                SafetyChecks = safety ?? [],
                RestoreData = reader.IsDBNull(13) ? null : reader.GetString(13),
                EvaluationDurationMs = reader.GetInt64(14),
                ApplyDurationMs = reader.GetInt64(15),
                SystemStateSnapshot = reader.IsDBNull(16) ? null : reader.GetString(16),
                ErrorMessage = reader.IsDBNull(17) ? null : reader.GetString(17)
            });
        }
        return results;
    }

    async Task<AuditStats> IAuditLogger.GetStatsAsync(CancellationToken cancellationToken)
    {
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();

        cmd.CommandText = "SELECT COUNT(*), SUM(CASE WHEN applied=1 THEN 1 ELSE 0 END), SUM(CASE WHEN applied=0 THEN 1 ELSE 0 END) FROM audit_log";
        using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        var total = reader.GetInt64(0);
        var applied = reader.GetInt64(1);
        var skipped = reader.GetInt64(2);

        cmd.CommandText = "SELECT activity_type, COUNT(*) FROM audit_log GROUP BY activity_type";
        var byActivity = new Dictionary<ActivityType, long>();
        using (var reader2 = await cmd.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader2.ReadAsync(cancellationToken))
            {
                byActivity[(ActivityType)reader2.GetInt32(0)] = reader2.GetInt64(1);
            }
        }

        cmd.CommandText = "SELECT apply_result, COUNT(*) FROM audit_log WHERE applied=1 GROUP BY apply_result";
        var byResult = new Dictionary<CapabilityResult, long>();
        using (var reader3 = await cmd.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader3.ReadAsync(cancellationToken))
            {
                byResult[(CapabilityResult)reader3.GetInt32(0)] = reader3.GetInt64(1);
            }
        }

        return new AuditStats(total, applied, skipped, total - applied - skipped, byActivity, byResult);
    }

    public void Dispose() => _disposed = true;

    private static class JsonOptions
    {
        public static readonly JsonSerializerOptions Default = new()
        {
            WriteIndented = false,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        };
    }
}
