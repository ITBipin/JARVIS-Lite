using JarvisLite.Core.Commands;
using JarvisLite.Core.Interfaces;
using JarvisLite.Core.Models;

namespace JarvisLite.Core.Security;

public sealed record PermissionDecision(
    bool IsAllowed,
    CommandId CommandId,
    SecurityDecision SecurityDecision,
    string ReasonCode,
    string RefusalMessage,
    string? ValidatedApplicationKey,
    IReadOnlyList<string> ValidatedArguments)
{
    public static PermissionDecision Allow(
        CommandId commandId,
        string? validatedApplicationKey = null,
        IReadOnlyList<string>? validatedArguments = null) =>
        new(
            IsAllowed: true,
            CommandId: commandId,
            SecurityDecision: SecurityDecision.Allowed,
            ReasonCode: "AllowedByPolicy",
            RefusalMessage: string.Empty,
            ValidatedApplicationKey: validatedApplicationKey,
            ValidatedArguments: validatedArguments ?? []);

    public static PermissionDecision Deny(
        CommandId commandId,
        SecurityDecision decision,
        string reasonCode) =>
        new(
            IsAllowed: false,
            CommandId: commandId,
            SecurityDecision: decision,
            ReasonCode: reasonCode,
            RefusalMessage: SecurityConstants.BlockedCommandResponse,
            ValidatedApplicationKey: null,
            ValidatedArguments: []);
}

/// <summary>
/// Central deny-by-default security gate evaluated before any command executes.
/// Completely independent of speech recognition, wake-word detection, or any future AI component.
/// </summary>
public sealed class PermissionEngine : IPermissionEngine
{
    private readonly JarvisLiteOptions _options;
    private readonly IExecutablePathValidator _pathValidator;

    public PermissionEngine(JarvisLiteOptions options, IExecutablePathValidator pathValidator)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _pathValidator = pathValidator ?? throw new ArgumentNullException(nameof(pathValidator));
    }

    public PermissionDecision Evaluate(ParsedCommand? command)
    {
        if (command is null)
        {
            return PermissionDecision.Deny(CommandId.Unknown, SecurityDecision.Invalid, "NullCommand");
        }

        if (command.InputLength < 0 || command.InputLength > SecurityConstants.MaxCommandInputLength)
        {
            return PermissionDecision.Deny(CommandId.Blocked, SecurityDecision.Denied, "InputTooLong");
        }

        if (command.IsBlockedPattern || command.CommandId == CommandId.Blocked)
        {
            return PermissionDecision.Deny(CommandId.Blocked, SecurityDecision.Denied, "BlockedIntent");
        }

        if (command.CommandId == CommandId.Unknown)
        {
            return PermissionDecision.Deny(CommandId.Unknown, SecurityDecision.Denied, "UnknownCommand");
        }

        if (!Enum.IsDefined(command.CommandId) || !CommandCatalog.TryGetDefinition(command.CommandId, out var definition))
        {
            return PermissionDecision.Deny(command.CommandId, SecurityDecision.Denied, "NotInAllowlist");
        }

        // Release 1 does not accept arbitrary speech-derived command arguments.
        if (command.Arguments is null || command.Arguments.Count > 0)
        {
            return PermissionDecision.Deny(command.CommandId, SecurityDecision.Denied, "UnexpectedArguments");
        }

        if (!definition.RequiresApplicationLaunch)
        {
            return PermissionDecision.Allow(command.CommandId);
        }

        if (string.IsNullOrWhiteSpace(definition.ApplicationKey) ||
            !_options.ApplicationAllowlist.TryGetValue(definition.ApplicationKey, out var entry))
        {
            return PermissionDecision.Deny(command.CommandId, SecurityDecision.Denied, "AppNotAllowlisted");
        }

        if (!entry.Enabled)
        {
            return PermissionDecision.Deny(command.CommandId, SecurityDecision.Denied, "AppDisabled");
        }

        if (string.IsNullOrWhiteSpace(entry.ExpectedExecutableName) ||
            _pathValidator.IsForbiddenExecutableName(entry.ExpectedExecutableName))
        {
            return PermissionDecision.Deny(command.CommandId, SecurityDecision.Denied, "ForbiddenExecutable");
        }

        // Only explicitly configured, pre-validated arguments are ever permitted.
        var validatedArgs = new List<string>();
        foreach (string arg in entry.AllowedArguments)
        {
            if (string.IsNullOrWhiteSpace(arg) || arg.Length > 64 || ContainsShellMeta(arg))
            {
                return PermissionDecision.Deny(command.CommandId, SecurityDecision.Denied, "InvalidConfiguredArgument");
            }

            validatedArgs.Add(arg);
        }

        return PermissionDecision.Allow(command.CommandId, definition.ApplicationKey, validatedArgs);
    }

    private static bool ContainsShellMeta(string value)
    {
        foreach (char c in value)
        {
            if (c is ';' or '|' or '&' or '>' or '<' or '`' or '$' or '\0' or '\r' or '\n')
            {
                return true;
            }
        }

        return false;
    }
}
