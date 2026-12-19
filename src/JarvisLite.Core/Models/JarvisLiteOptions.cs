namespace JarvisLite.Core.Models;

/// <summary>
/// Strongly typed root configuration bound from appsettings.json.
/// Default values enforce strict local-only, privacy-first operation.
/// </summary>
public sealed class JarvisLiteOptions
{
    public const string SectionName = "JarvisLite";

    public WakeWordOptions WakeWord { get; set; } = new();
    public AudioOptions Audio { get; set; } = new();
    public SpeechRecognitionOptions SpeechRecognition { get; set; } = new();
    public TextToSpeechOptions TextToSpeech { get; set; } = new();
    public PrivacyOptions Privacy { get; set; } = new();
    public AuditLoggingOptions AuditLogging { get; set; } = new();
    public Dictionary<string, ApplicationEntryOptions> ApplicationAllowlist { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}

public sealed class WakeWordOptions
{
    public bool Enabled { get; set; } = true;
    /// <summary>
    /// Supported engines: "Vosk" (offline keyword grammar — works for "Hey Bipin" out of the box)
    /// or "OpenWakeWord" (requires a matching custom/pretrained ONNX model file).
    /// </summary>
    public string Engine { get; set; } = "Vosk";
    public string Phrase { get; set; } = "Hey Bipin";
    public string ModelPath { get; set; } = "models/hey_jarvis_v0.1.onnx";
    public string ModelSha256 { get; set; } = string.Empty;
    public string PythonExecutablePath { get; set; } = "python/.venv/Scripts/python.exe";
    public string WorkerScriptPath { get; set; } = "python/wakeword/wakeword_worker.py";
    public double DetectionThreshold { get; set; } = 0.5;
    public double DebounceSeconds { get; set; } = 2.0;
    public int StartupTimeoutSeconds { get; set; } = 15;
}

public sealed class AudioOptions
{
    public int SampleRate { get; set; } = 16000;
    public int Channels { get; set; } = 1;
    public int BitsPerSample { get; set; } = 16;
    public int BufferMilliseconds { get; set; } = 80;
    public int? DeviceIndex { get; set; }
    public double SilenceRmsThreshold { get; set; } = 0.015;
    public int SilenceDurationMs { get; set; } = 1400;
    public int MaxReconnectAttempts { get; set; } = 3;
    public int ReconnectDelayMs { get; set; } = 1500;
}

public sealed class SpeechRecognitionOptions
{
    public string ModelPath { get; set; } = "models/vosk-model-small-en-us-0.15";
    public string HindiModelPath { get; set; } = "models/vosk-model-small-hi-0.22";
    /// <summary>
    /// Supported modes: "Auto" (English + Hindi dual offline recognition), "English", or "Hindi".
    /// </summary>
    public string LanguageMode { get; set; } = "Auto";
    public string ModelSha256 { get; set; } = string.Empty;
    public bool UseRestrictedGrammar { get; set; } = false;
    public int CommandTimeoutSeconds { get; set; } = 8;
    public int ListeningTimeoutSeconds { get; set; } = 300;
}

public sealed class TextToSpeechOptions
{
    public bool Enabled { get; set; } = true;
    public int Rate { get; set; } = 0;
    public int Volume { get; set; } = 90;
    public string PreferredVoiceName { get; set; } = string.Empty;
}

public sealed class PrivacyOptions
{
    public bool LocalOnlyMode { get; set; } = true;
    public bool DisableNetworkAccess { get; set; } = true;
    public bool AllowAudioRecording { get; set; } = false;
    public bool LogTranscripts { get; set; } = false;
    public bool RequireExplicitStart { get; set; } = true;
}

public sealed class AuditLoggingOptions
{
    public string DatabasePath { get; set; } = "data/jarvislite.db";
    public int MaxAuditEvents { get; set; } = 500;
    public int RetentionDays { get; set; } = 30;
    public string LogDirectory { get; set; } = "logs";
    public long MaxLogFileSizeBytes { get; set; } = 2 * 1024 * 1024;
    public int MaxRetainedLogFiles { get; set; } = 5;
}

public sealed class ApplicationEntryOptions
{
    public bool Enabled { get; set; } = true;
    public string DisplayName { get; set; } = string.Empty;
    public string ExpectedExecutableName { get; set; } = string.Empty;
    public List<string> CandidatePaths { get; set; } = [];
    public List<string> AllowedRoots { get; set; } = [];
    public List<string> AllowedArguments { get; set; } = [];
    public bool RequireUseShellExecute { get; set; } = false;
    public bool AllowAppExecutionAlias { get; set; } = false;
}

public sealed record ConfigurationValidationResult(bool IsValid, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings);
