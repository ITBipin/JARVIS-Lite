using JarvisLite.Core.Models;

namespace JarvisLite.Core.Commands;

/// <summary>
/// Typed parsed command produced by <see cref="ICommandParser"/>.
/// Does not retain raw untrusted transcript text to prevent accidental logging or command injection.
/// </summary>
public sealed record ParsedCommand(
    CommandId CommandId,
    string SafeDisplayLabel,
    int InputLength,
    bool IsBlockedPattern,
    IReadOnlyDictionary<string, string> Arguments)
{
    public static readonly IReadOnlyDictionary<string, string> EmptyArguments =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public static ParsedCommand Unknown(int inputLength) =>
        new(CommandId.Unknown, "Unrecognized command", inputLength, false, EmptyArguments);

    public static ParsedCommand Blocked(int inputLength) =>
        new(CommandId.Blocked, "Blocked command request", inputLength, true, EmptyArguments);

    public static ParsedCommand AllowedCandidate(CommandId id, string displayPhrase, int inputLength) =>
        new(id, displayPhrase, inputLength, false, EmptyArguments);
}

public sealed record CommandExecutionResult(
    bool Succeeded,
    CommandId CommandId,
    string SpokenMessage,
    bool ShouldStopListening,
    SecurityDecision SecurityDecision,
    ActionOutcome Outcome,
    string ErrorCategory);
