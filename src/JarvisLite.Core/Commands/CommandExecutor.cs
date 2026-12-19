using JarvisLite.Core.Interfaces;
using JarvisLite.Core.Models;
using JarvisLite.Core.Security;

namespace JarvisLite.Core.Commands;

/// <summary>
/// Executes strictly approved commands after re-validating every invocation through
/// <see cref="IPermissionEngine"/>. Zero reflection, zero shell invocation, zero arbitrary arguments.
/// </summary>
public sealed class CommandExecutor : ICommandExecutor
{
    private readonly IPermissionEngine _permissionEngine;
    private readonly IApplicationLauncher _applicationLauncher;
    private readonly IAuditLogger _auditLogger;
    private readonly IClock _clock;

    public CommandExecutor(
        IPermissionEngine permissionEngine,
        IApplicationLauncher applicationLauncher,
        IAuditLogger auditLogger,
        IClock clock)
    {
        _permissionEngine = permissionEngine ?? throw new ArgumentNullException(nameof(permissionEngine));
        _applicationLauncher = applicationLauncher ?? throw new ArgumentNullException(nameof(applicationLauncher));
        _auditLogger = auditLogger ?? throw new ArgumentNullException(nameof(auditLogger));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public async Task<CommandExecutionResult> ExecuteAsync(
        ParsedCommand? command,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Mandatory security gate outside speech recognition and command parsing.
        var decision = _permissionEngine.Evaluate(command);
        if (!decision.IsAllowed)
        {
            string auditId = decision.CommandId == CommandId.Blocked
                ? "BLOCKED_COMMAND"
                : decision.CommandId == CommandId.Unknown
                    ? "UNKNOWN_COMMAND"
                    : decision.CommandId.ToString();

            await _auditLogger.RecordAsync(
                auditId,
                decision.SecurityDecision,
                ActionOutcome.Refused,
                decision.ReasonCode,
                cancellationToken).ConfigureAwait(false);

            return new CommandExecutionResult(
                Succeeded: false,
                CommandId: decision.CommandId,
                SpokenMessage: SecurityConstants.BlockedCommandResponse,
                ShouldStopListening: false,
                SecurityDecision: decision.SecurityDecision,
                Outcome: ActionOutcome.Refused,
                ErrorCategory: decision.ReasonCode);
        }

        // Exact compile-time mapping from CommandId to handler. No dynamic dispatch.
        CommandExecutionResult result = decision.CommandId switch
        {
            CommandId.OpenNotepad or
            CommandId.OpenCalculator or
            CommandId.OpenPaint or
            CommandId.OpenVsCode or
            CommandId.OpenVisualStudio =>
                await ExecuteLaunchAsync(decision, cancellationToken).ConfigureAwait(false),

            CommandId.CloseNotepad or
            CommandId.CloseCalculator or
            CommandId.ClosePaint or
            CommandId.CloseVsCode or
            CommandId.CloseVisualStudio =>
                await ExecuteCloseAsync(decision, cancellationToken).ConfigureAwait(false),

            CommandId.GetTime => ExecuteGetTime(decision.CommandId),
            CommandId.GetDate => ExecuteGetDate(decision.CommandId),
            CommandId.StopListening => ExecuteStopListening(),
            CommandId.Goodbye => ExecuteGoodbye(),

            // Deny by default if a new enum value is ever added without explicit mapping.
            _ => new CommandExecutionResult(
                Succeeded: false,
                CommandId: decision.CommandId,
                SpokenMessage: SecurityConstants.BlockedCommandResponse,
                ShouldStopListening: false,
                SecurityDecision: SecurityDecision.Denied,
                Outcome: ActionOutcome.Refused,
                ErrorCategory: "UnmappedCommand")
        };

        await _auditLogger.RecordAsync(
            result.CommandId.ToString(),
            result.SecurityDecision,
            result.Outcome,
            result.ErrorCategory,
            cancellationToken).ConfigureAwait(false);

        return result;
    }

    private async Task<CommandExecutionResult> ExecuteLaunchAsync(
        PermissionDecision decision,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(decision.ValidatedApplicationKey))
        {
            return new CommandExecutionResult(
                Succeeded: false,
                CommandId: decision.CommandId,
                SpokenMessage: SecurityConstants.BlockedCommandResponse,
                ShouldStopListening: false,
                SecurityDecision: SecurityDecision.Denied,
                Outcome: ActionOutcome.Refused,
                ErrorCategory: "MissingApplicationKey");
        }

        var launchResult = await _applicationLauncher.LaunchApprovedApplicationAsync(
            decision.ValidatedApplicationKey,
            decision.ValidatedArguments,
            cancellationToken).ConfigureAwait(false);

        if (launchResult.Succeeded)
        {
            string appName = decision.CommandId switch
            {
                CommandId.OpenNotepad => "Notepad",
                CommandId.OpenCalculator => "Calculator",
                CommandId.OpenPaint => "Paint",
                CommandId.OpenVsCode => "Visual Studio Code",
                CommandId.OpenVisualStudio => "Visual Studio",
                _ => "the application"
            };

            return new CommandExecutionResult(
                Succeeded: true,
                CommandId: decision.CommandId,
                SpokenMessage: $"Opening {appName}.",
                ShouldStopListening: false,
                SecurityDecision: SecurityDecision.Allowed,
                Outcome: ActionOutcome.Succeeded,
                ErrorCategory: "None");
        }

        return new CommandExecutionResult(
            Succeeded: false,
            CommandId: decision.CommandId,
            SpokenMessage: launchResult.Message,
            ShouldStopListening: false,
            SecurityDecision: SecurityDecision.Allowed,
            Outcome: launchResult.ErrorCategory == "NotInstalled" ? ActionOutcome.Unavailable : ActionOutcome.Failed,
            ErrorCategory: launchResult.ErrorCategory);
    }

    private async Task<CommandExecutionResult> ExecuteCloseAsync(
        PermissionDecision decision,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(decision.ValidatedApplicationKey))
        {
            return new CommandExecutionResult(
                Succeeded: false,
                CommandId: decision.CommandId,
                SpokenMessage: SecurityConstants.BlockedCommandResponse,
                ShouldStopListening: false,
                SecurityDecision: SecurityDecision.Denied,
                Outcome: ActionOutcome.Refused,
                ErrorCategory: "MissingApplicationKey");
        }

        var closeResult = await _applicationLauncher.CloseApprovedApplicationAsync(
            decision.ValidatedApplicationKey,
            cancellationToken).ConfigureAwait(false);

        return new CommandExecutionResult(
            Succeeded: closeResult.Succeeded,
            CommandId: decision.CommandId,
            SpokenMessage: closeResult.Message,
            ShouldStopListening: false,
            SecurityDecision: SecurityDecision.Allowed,
            Outcome: closeResult.Succeeded
                ? ActionOutcome.Succeeded
                : closeResult.ErrorCategory == "NotRunning"
                    ? ActionOutcome.Unavailable
                    : ActionOutcome.Failed,
            ErrorCategory: closeResult.ErrorCategory);
    }

    private CommandExecutionResult ExecuteGetTime(CommandId commandId)
    {
        var now = _clock.Now;
        string spoken = $"It is {now:h:mm tt}.";
        return new CommandExecutionResult(
            Succeeded: true,
            CommandId: commandId,
            SpokenMessage: spoken,
            ShouldStopListening: false,
            SecurityDecision: SecurityDecision.Allowed,
            Outcome: ActionOutcome.Succeeded,
            ErrorCategory: "None");
    }

    private CommandExecutionResult ExecuteGetDate(CommandId commandId)
    {
        var now = _clock.Now;
        string spoken = $"Today is {now:dddd, MMMM d, yyyy}.";
        return new CommandExecutionResult(
            Succeeded: true,
            CommandId: commandId,
            SpokenMessage: spoken,
            ShouldStopListening: false,
            SecurityDecision: SecurityDecision.Allowed,
            Outcome: ActionOutcome.Succeeded,
            ErrorCategory: "None");
    }

    private static CommandExecutionResult ExecuteStopListening() =>
        new(
            Succeeded: true,
            CommandId: CommandId.StopListening,
            SpokenMessage: "Stopping listening.",
            ShouldStopListening: true,
            SecurityDecision: SecurityDecision.Allowed,
            Outcome: ActionOutcome.Succeeded,
            ErrorCategory: "None");

    private static CommandExecutionResult ExecuteGoodbye() =>
        new(
            Succeeded: true,
            CommandId: CommandId.Goodbye,
            SpokenMessage: "Goodbye. I am no longer listening.",
            ShouldStopListening: true,
            SecurityDecision: SecurityDecision.Allowed,
            Outcome: ActionOutcome.Succeeded,
            ErrorCategory: "None");
}
