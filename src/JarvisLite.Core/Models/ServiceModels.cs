namespace JarvisLite.Core.Models;

public sealed class WakeWordDetectedEventArgs : EventArgs
{
    public WakeWordDetectedEventArgs(string wakePhrase, double confidence, DateTimeOffset detectedAtUtc)
    {
        WakePhrase = wakePhrase;
        Confidence = confidence;
        DetectedAtUtc = detectedAtUtc;
    }

    public string WakePhrase { get; }

    public double Confidence { get; }

    public DateTimeOffset DetectedAtUtc { get; }
}

public sealed class WakeWordStatusEventArgs : EventArgs
{
    public WakeWordStatusEventArgs(bool isRunning, bool isAvailable, string message, string? errorCategory = null)
    {
        IsRunning = isRunning;
        IsAvailable = isAvailable;
        Message = message;
        ErrorCategory = errorCategory;
    }

    public bool IsRunning { get; }

    public bool IsAvailable { get; }

    public string Message { get; }

    public string? ErrorCategory { get; }
}

public sealed record SpeechRecognitionResult(
    bool Succeeded,
    string? Text,
    bool IsFinal,
    string? ErrorCategory = null,
    string? ErrorMessage = null)
{
    public static SpeechRecognitionResult Empty() => new(true, string.Empty, true);

    public static SpeechRecognitionResult Success(string text, bool isFinal = true) =>
        new(true, text, isFinal);

    public static SpeechRecognitionResult Failure(string errorCategory, string errorMessage) =>
        new(false, null, true, errorCategory, errorMessage);
}

public enum SecurityDecision
{
    Allowed = 0,
    Denied = 1,
    Invalid = 2,
    Error = 3
}

public enum ActionOutcome
{
    Succeeded = 0,
    Refused = 1,
    Failed = 2,
    Cancelled = 3,
    Unavailable = 4,
    NotApplicable = 5
}

/// <summary>
/// Privacy-minimal audit event. Intentionally excludes audio bytes, transcripts, file contents,
/// credentials, screenshots, and user secrets.
/// </summary>
public sealed record AuditEvent(
    long Id,
    DateTimeOffset TimestampUtc,
    string CommandId,
    SecurityDecision SecurityDecision,
    ActionOutcome ActionOutcome,
    string ErrorCategory);

public sealed record LaunchResult(
    bool Succeeded,
    string ErrorCategory,
    string Message,
    int? ProcessId = null)
{
    public static LaunchResult Success(int processId, string displayName) =>
        new(true, "None", $"Launched {displayName}.", processId);

    public static LaunchResult Failure(string errorCategory, string message) =>
        new(false, errorCategory, message);
}

public sealed record PathValidationResult(
    bool IsValid,
    string? ValidatedPath,
    string ErrorCategory,
    string Reason)
{
    public static PathValidationResult Valid(string normalizedPath) =>
        new(true, normalizedPath, "None", "Executable path validated against allowlist.");

    public static PathValidationResult Invalid(string errorCategory, string reason) =>
        new(false, null, errorCategory, reason);
}

public sealed record ModelCheckItem(
    string Name,
    string ExpectedPath,
    bool Exists,
    bool IntegrityVerified,
    string StatusMessage,
    string? ExpectedSha256 = null,
    string? ActualSha256 = null);

public sealed record ModelAvailabilityReport(
    ModelCheckItem WakeWordModel,
    ModelCheckItem SpeechModel,
    ModelCheckItem HindiSpeechModel,
    bool PythonEnvironmentAvailable,
    string PythonEnvironmentMessage);
