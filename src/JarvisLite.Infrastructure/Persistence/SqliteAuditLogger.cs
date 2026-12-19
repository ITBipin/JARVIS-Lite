using JarvisLite.Core.Interfaces;
using JarvisLite.Core.Models;
using JarvisLite.Core.Security;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace JarvisLite.Infrastructure.Persistence;

/// <summary>
/// Minimal privacy-preserving SQLite audit log.
/// Stores ONLY timestamp, sanitized command identifier, security decision, action outcome, and error category.
/// Never stores raw audio, transcripts, passwords, secrets, screenshots, or file contents.
/// </summary>
public sealed class SqliteAuditLogger : IAuditLogger
{
    private readonly string _connectionString;
    private readonly AuditLoggingOptions _options;
    private readonly IClock _clock;
    private readonly ILogger<SqliteAuditLogger> _logger;
    private readonly SemaphoreSlim _dbLock = new(1, 1);
    private bool _initialized;

    public SqliteAuditLogger(
        string databasePath,
        AuditLoggingOptions options,
        IClock clock,
        ILogger<SqliteAuditLogger> logger)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("Database path must not be empty.", nameof(databasePath));
        }

        _options = options ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        string? dir = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(databasePath),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureSchemaCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task RecordAsync(
        string commandId,
        SecurityDecision securityDecision,
        ActionOutcome actionOutcome,
        string errorCategory,
        CancellationToken cancellationToken = default)
    {
        // Strictly sanitize identifiers so freeform transcripts/paths/secrets can never enter SQLite.
        string safeCommandId = AuditSanitizer.SanitizeIdentifier(commandId, "UNKNOWN_COMMAND");
        string safeErrorCategory = AuditSanitizer.SanitizeIdentifier(errorCategory, "GeneralError");
        string timestamp = _clock.UtcNow.ToString("O");

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureSchemaCoreAsync(cancellationToken).ConfigureAwait(false);

            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO audit_events (timestamp_utc, command_id, security_decision, action_outcome, error_category)
                VALUES ($ts, $cmdId, $decision, $outcome, $error);
                """;
            cmd.Parameters.AddWithValue("$ts", timestamp);
            cmd.Parameters.AddWithValue("$cmdId", safeCommandId);
            cmd.Parameters.AddWithValue("$decision", (int)securityDecision);
            cmd.Parameters.AddWithValue("$outcome", (int)actionOutcome);
            cmd.Parameters.AddWithValue("$error", safeErrorCategory);

            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Audit logging failures are logged safely without exposing sensitive payloads or crashing shutdown.
            _logger.LogWarning(ex, "Failed to write minimal audit event for {CommandId}.", safeCommandId);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<IReadOnlyList<AuditEvent>> GetRecentEventsAsync(int count = 50, CancellationToken cancellationToken = default)
    {
        int boundedCount = Math.Clamp(count, 1, 500);
        var events = new List<AuditEvent>();

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureSchemaCoreAsync(cancellationToken).ConfigureAwait(false);

            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, timestamp_utc, command_id, security_decision, action_outcome, error_category
                FROM audit_events
                ORDER BY id DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", boundedCount);

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                long id = reader.GetInt64(0);
                string tsText = reader.GetString(1);
                var ts = DateTimeOffset.TryParse(tsText, out var parsed) ? parsed : _clock.UtcNow;
                string cmdId = reader.GetString(2);
                var decision = Enum.IsDefined((SecurityDecision)reader.GetInt32(3))
                    ? (SecurityDecision)reader.GetInt32(3)
                    : SecurityDecision.Error;
                var outcome = Enum.IsDefined((ActionOutcome)reader.GetInt32(4))
                    ? (ActionOutcome)reader.GetInt32(4)
                    : ActionOutcome.Failed;
                string errorCat = reader.GetString(5);

                events.Add(new AuditEvent(id, ts, cmdId, decision, outcome, errorCat));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read audit events from SQLite.");
        }
        finally
        {
            _dbLock.Release();
        }

        return events;
    }

    public async Task PruneOldEventsAsync(CancellationToken cancellationToken = default)
    {
        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureSchemaCoreAsync(cancellationToken).ConfigureAwait(false);

            string cutoff = _clock.UtcNow.AddDays(-Math.Max(1, _options.RetentionDays)).ToString("O");
            int maxRows = Math.Clamp(_options.MaxAuditEvents, 50, 10000);

            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);

            await using var deleteOldCmd = conn.CreateCommand();
            deleteOldCmd.CommandText = "DELETE FROM audit_events WHERE timestamp_utc < $cutoff;";
            deleteOldCmd.Parameters.AddWithValue("$cutoff", cutoff);
            await deleteOldCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            await using var trimCountCmd = conn.CreateCommand();
            trimCountCmd.CommandText = """
                DELETE FROM audit_events
                WHERE id NOT IN (
                    SELECT id FROM audit_events ORDER BY id DESC LIMIT $maxRows
                );
                """;
            trimCountCmd.Parameters.AddWithValue("$maxRows", maxRows);
            await trimCountCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to prune old SQLite audit events.");
        }
        finally
        {
            _dbLock.Release();
        }
    }

    private async Task EnsureSchemaCoreAsync(CancellationToken cancellationToken)
    {
        if (_initialized)
        {
            return;
        }

        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var walCmd = conn.CreateCommand();
        walCmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;";
        await walCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await using var schemaCmd = conn.CreateCommand();
        schemaCmd.CommandText = """
            CREATE TABLE IF NOT EXISTS audit_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                command_id TEXT NOT NULL,
                security_decision INTEGER NOT NULL,
                action_outcome INTEGER NOT NULL,
                error_category TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_audit_timestamp ON audit_events(timestamp_utc);
            """;
        await schemaCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        _initialized = true;
    }
}
