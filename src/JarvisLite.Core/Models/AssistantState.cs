namespace JarvisLite.Core.Models;

/// <summary>
/// High-level lifecycle state of the voice assistant orchestrator.
/// </summary>
public enum AssistantState
{
    Stopped = 0,
    Starting = 1,
    ListeningForWakeWord = 2,
    WakeWordDetected = 3,
    ListeningForCommand = 4,
    Recognizing = 5,
    Validating = 6,
    Executing = 7,
    Speaking = 8,
    Error = 9,
    EmergencyStopped = 10
}

public enum StatusSeverity
{
    Inactive = 0,
    Active = 1,
    Warning = 2,
    Error = 3
}

/// <summary>
/// Honest, real-time status snapshot for an individual subsystem.
/// </summary>
public sealed record EngineStatus(
    string ComponentName,
    bool IsAvailable,
    bool IsActive,
    string Label,
    string Detail,
    StatusSeverity Severity);
