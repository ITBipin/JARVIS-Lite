using System.Globalization;
using JarvisLite.Core.Interfaces;
using JarvisLite.Core.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace JarvisLite.Infrastructure.Persistence;

/// <summary>
/// Persists strictly allowlisted non-sensitive user preferences in SQLite.
/// Cannot override privacy invariants (LocalOnlyMode, DisableNetworkAccess, AllowAudioRecording, LogTranscripts).
/// </summary>
public sealed class SqliteSettingsStore : ISettingsStore
{
    private static readonly IReadOnlySet<string> AllowedSettingKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "Audio.DeviceIndex",
        "WakeWord.DetectionThreshold",
        "SpeechRecognition.CommandTimeoutSeconds",
        "SpeechRecognition.ListeningTimeoutSeconds",
        "SpeechRecognition.LanguageMode",
        "SpeechRecognition.UseRestrictedGrammar",
        "TextToSpeech.Enabled",
        "TextToSpeech.Rate",
        "TextToSpeech.Volume"
    };

    private readonly string _connectionString;
    private readonly IClock _clock;
    private readonly ILogger<SqliteSettingsStore> _logger;
    private readonly SemaphoreSlim _dbLock = new(1, 1);
    private bool _initialized;

    public SqliteSettingsStore(string databasePath, IClock clock, ILogger<SqliteSettingsStore> logger)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("Database path must not be empty.", nameof(databasePath));
        }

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

    public async Task<string?> GetSettingAsync(string key, CancellationToken cancellationToken = default)
    {
        if (!AllowedSettingKeys.Contains(key))
        {
            return null;
        }

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureSchemaCoreAsync(cancellationToken).ConfigureAwait(false);

            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM app_settings WHERE key = $key LIMIT 1;";
            cmd.Parameters.AddWithValue("$key", key);
            object? result = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return result as string;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read setting '{Key}' from SQLite.", key);
            return null;
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task SetSettingAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        if (!AllowedSettingKeys.Contains(key))
        {
            throw new InvalidOperationException($"Setting key '{key}' is not permitted in persistent storage.");
        }

        if (value.Length > 128)
        {
            throw new ArgumentException("Setting value exceeds maximum length.", nameof(value));
        }

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureSchemaCoreAsync(cancellationToken).ConfigureAwait(false);

            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO app_settings (key, value, updated_utc)
                VALUES ($key, $value, $updated)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_utc = excluded.updated_utc;
                """;
            cmd.Parameters.AddWithValue("$key", key);
            cmd.Parameters.AddWithValue("$value", value);
            cmd.Parameters.AddWithValue("$updated", _clock.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task ApplySavedOverridesAsync(JarvisLiteOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        string? deviceIndex = await GetSettingAsync("Audio.DeviceIndex", cancellationToken).ConfigureAwait(false);
        if (int.TryParse(deviceIndex, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx) && idx >= 0)
        {
            options.Audio.DeviceIndex = idx;
        }

        string? threshold = await GetSettingAsync("WakeWord.DetectionThreshold", cancellationToken).ConfigureAwait(false);
        if (double.TryParse(threshold, NumberStyles.Float, CultureInfo.InvariantCulture, out double thr) && thr is > 0.0 and < 1.0)
        {
            options.WakeWord.DetectionThreshold = thr;
        }

        string? cmdTimeout = await GetSettingAsync("SpeechRecognition.CommandTimeoutSeconds", cancellationToken).ConfigureAwait(false);
        if (int.TryParse(cmdTimeout, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ct) && ct is >= 2 and <= 30)
        {
            options.SpeechRecognition.CommandTimeoutSeconds = ct;
        }

        string? listenTimeout = await GetSettingAsync("SpeechRecognition.ListeningTimeoutSeconds", cancellationToken).ConfigureAwait(false);
        if (int.TryParse(listenTimeout, NumberStyles.Integer, CultureInfo.InvariantCulture, out int lt) && lt is >= 15 and <= 3600)
        {
            options.SpeechRecognition.ListeningTimeoutSeconds = lt;
        }

        string? langMode = await GetSettingAsync("SpeechRecognition.LanguageMode", cancellationToken).ConfigureAwait(false);
        if (langMode is "Auto" or "English" or "Hindi")
        {
            options.SpeechRecognition.LanguageMode = langMode;
        }

        string? restricted = await GetSettingAsync("SpeechRecognition.UseRestrictedGrammar", cancellationToken).ConfigureAwait(false);
        if (bool.TryParse(restricted, out bool useRestricted))
        {
            options.SpeechRecognition.UseRestrictedGrammar = useRestricted;
        }

        string? ttsEnabled = await GetSettingAsync("TextToSpeech.Enabled", cancellationToken).ConfigureAwait(false);
        if (bool.TryParse(ttsEnabled, out bool enabled))
        {
            options.TextToSpeech.Enabled = enabled;
        }

        string? ttsRate = await GetSettingAsync("TextToSpeech.Rate", cancellationToken).ConfigureAwait(false);
        if (int.TryParse(ttsRate, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rate) && rate is >= -10 and <= 10)
        {
            options.TextToSpeech.Rate = rate;
        }

        string? ttsVol = await GetSettingAsync("TextToSpeech.Volume", cancellationToken).ConfigureAwait(false);
        if (int.TryParse(ttsVol, NumberStyles.Integer, CultureInfo.InvariantCulture, out int vol) && vol is >= 0 and <= 100)
        {
            options.TextToSpeech.Volume = vol;
        }

        // Enforce strict privacy invariants unconditionally.
        options.Privacy.LocalOnlyMode = true;
        options.Privacy.DisableNetworkAccess = true;
        options.Privacy.AllowAudioRecording = false;
        options.Privacy.LogTranscripts = false;
    }

    private async Task EnsureSchemaCoreAsync(CancellationToken cancellationToken)
    {
        if (_initialized)
        {
            return;
        }

        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS app_settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        _initialized = true;
    }
}
