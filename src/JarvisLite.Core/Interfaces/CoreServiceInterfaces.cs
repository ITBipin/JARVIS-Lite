using JarvisLite.Core.Commands;
using JarvisLite.Core.Models;
using JarvisLite.Core.Security;

namespace JarvisLite.Core.Interfaces;

public interface ICommandParser
{
    ParsedCommand Parse(string? rawTranscript);
}

public interface IPermissionEngine
{
    PermissionDecision Evaluate(ParsedCommand? command);
}

public interface ICommandExecutor
{
    Task<CommandExecutionResult> ExecuteAsync(ParsedCommand? command, CancellationToken cancellationToken = default);
}

public interface IAuditLogger
{
    Task RecordAsync(
        string commandId,
        SecurityDecision securityDecision,
        ActionOutcome actionOutcome,
        string errorCategory,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AuditEvent>> GetRecentEventsAsync(int count = 50, CancellationToken cancellationToken = default);

    Task PruneOldEventsAsync(CancellationToken cancellationToken = default);
}

public interface IApplicationLauncher
{
    Task<LaunchResult> LaunchApprovedApplicationAsync(
        string applicationKey,
        IReadOnlyList<string> validatedArguments,
        CancellationToken cancellationToken = default);

    Task<LaunchResult> CloseApprovedApplicationAsync(
        string applicationKey,
        CancellationToken cancellationToken = default);
}

public interface IExecutablePathValidator
{
    PathValidationResult ValidateApplicationExecutable(ApplicationEntryOptions entry);

    bool IsForbiddenExecutableName(string fileName);
}

public interface IActivationSoundPlayer
{
    Task PlayActivationChimeAsync(CancellationToken cancellationToken = default);
}

public interface IClock
{
    DateTimeOffset Now { get; }

    DateTimeOffset UtcNow { get; }
}

public interface ISettingsStore
{
    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task<string?> GetSettingAsync(string key, CancellationToken cancellationToken = default);

    Task SetSettingAsync(string key, string value, CancellationToken cancellationToken = default);

    Task ApplySavedOverridesAsync(JarvisLiteOptions options, CancellationToken cancellationToken = default);
}

public interface IModelAvailabilityChecker
{
    ModelAvailabilityReport CheckModels();
}
