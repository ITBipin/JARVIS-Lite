using System.Diagnostics;
using JarvisLite.Core.Interfaces;
using JarvisLite.Core.Models;
using Microsoft.Extensions.Logging;

namespace JarvisLite.Infrastructure.Windows;

/// <summary>
/// Launches strictly allowlisted Windows desktop applications without invoking any shell.
/// Re-validates executable path, forbidden executable list, and arguments immediately before start.
/// </summary>
public sealed class WindowsApplicationLauncher : IApplicationLauncher
{
    private readonly JarvisLiteOptions _options;
    private readonly IExecutablePathValidator _pathValidator;
    private readonly ILogger<WindowsApplicationLauncher> _logger;

    public WindowsApplicationLauncher(
        JarvisLiteOptions options,
        IExecutablePathValidator pathValidator,
        ILogger<WindowsApplicationLauncher> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _pathValidator = pathValidator ?? throw new ArgumentNullException(nameof(pathValidator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Task<LaunchResult> LaunchApprovedApplicationAsync(
        string applicationKey,
        IReadOnlyList<string> validatedArguments,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(applicationKey) ||
            !_options.ApplicationAllowlist.TryGetValue(applicationKey, out var entry))
        {
            return Task.FromResult(LaunchResult.Failure("NotAllowlisted", "That application is not permitted."));
        }

        var pathCheck = _pathValidator.ValidateApplicationExecutable(entry);
        if (!pathCheck.IsValid || string.IsNullOrWhiteSpace(pathCheck.ValidatedPath))
        {
            return Task.FromResult(LaunchResult.Failure(
                pathCheck.ErrorCategory,
                pathCheck.ErrorCategory == "NotInstalled"
                    ? $"{entry.DisplayName} does not appear to be installed in an approved location."
                    : $"I cannot launch {entry.DisplayName} because path validation failed."));
        }

        string exePath = pathCheck.ValidatedPath;
        if (_pathValidator.IsForbiddenExecutableName(Path.GetFileName(exePath)))
        {
            return Task.FromResult(LaunchResult.Failure("ForbiddenExecutable", "That executable is explicitly blocked."));
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = exePath,
                // UseShellExecute is false by default so ArgumentList is used directly without shell parsing.
                UseShellExecute = entry.RequireUseShellExecute,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.SystemDirectory,
                CreateNoWindow = false
            };

            if (!entry.RequireUseShellExecute)
            {
                foreach (string arg in validatedArguments)
                {
                    startInfo.ArgumentList.Add(arg);
                }
            }

            using var process = Process.Start(startInfo);
            int pid = 0;
            try
            {
                pid = process?.Id ?? 0;
            }
            catch
            {
                // Some Windows App Execution Alias stubs exit quickly after handing off activation.
            }

            _logger.LogInformation("Launched allowlisted application '{Key}' (PID={Pid}).", applicationKey, pid);
            return Task.FromResult(LaunchResult.Success(pid, entry.DisplayName));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to launch allowlisted application '{Key}'.", applicationKey);
            return Task.FromResult(LaunchResult.Failure("LaunchFailed", $"Could not launch {entry.DisplayName}."));
        }
    }

    // Exact allowlisted mapping from application key to Windows process names.
    // Prevents arbitrary process termination and ensures e.g. "Code" never matches "codex".
    private static readonly IReadOnlyDictionary<string, (string[] ProcessNames, bool AllowStatelessForceClose)> CloseMap =
        new Dictionary<string, (string[], bool)>(StringComparer.OrdinalIgnoreCase)
        {
            ["OpenNotepad"] = (["Notepad", "notepad"], false),
            ["OpenCalculator"] = (["CalculatorApp", "calc"], true),
            ["OpenPaint"] = (["mspaint"], false),
            ["OpenVsCode"] = (["Code"], false),
            ["OpenVisualStudio"] = (["devenv"], false)
        };

    public async Task<LaunchResult> CloseApprovedApplicationAsync(
        string applicationKey,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(applicationKey) ||
            !_options.ApplicationAllowlist.TryGetValue(applicationKey, out var entry) ||
            !CloseMap.TryGetValue(applicationKey, out var target))
        {
            return LaunchResult.Failure("NotAllowlisted", "That application is not permitted.");
        }

        if (!entry.Enabled)
        {
            return LaunchResult.Failure("Disabled", $"{entry.DisplayName} is disabled in configuration.");
        }

        if (_pathValidator.IsForbiddenExecutableName(entry.ExpectedExecutableName))
        {
            return LaunchResult.Failure("ForbiddenExecutable", "That executable is explicitly blocked.");
        }

        int currentSessionId = Process.GetCurrentProcess().SessionId;
        var matched = new List<Process>();
        var seenPids = new HashSet<int>();

        foreach (string procName in target.ProcessNames)
        {
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName(procName);
            }
            catch
            {
                continue;
            }

            foreach (var p in processes)
            {
                try
                {
                    if (seenPids.Add(p.Id) && p.SessionId == currentSessionId)
                    {
                        matched.Add(p);
                    }
                    else
                    {
                        p.Dispose();
                    }
                }
                catch
                {
                    p.Dispose();
                }
            }
        }

        if (matched.Count == 0)
        {
            return LaunchResult.Failure("NotRunning", $"{entry.DisplayName} is not currently running.");
        }

        int closedCount = 0;
        int requestedCount = 0;
        try
        {
            foreach (var p in matched)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (p.HasExited)
                    {
                        continue;
                    }

                    if (p.MainWindowHandle != IntPtr.Zero)
                    {
                        if (p.CloseMainWindow())
                        {
                            requestedCount++;
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "CloseMainWindow failed for '{Key}' PID={Pid}.", applicationKey, p.Id);
                }
            }

            // Wait briefly for graceful close (up to 1.2s).
            if (requestedCount > 0)
            {
                await Task.Delay(1200, cancellationToken).ConfigureAwait(false);
            }

            foreach (var p in matched)
            {
                try
                {
                    p.Refresh();
                    if (p.HasExited)
                    {
                        closedCount++;
                    }
                    else if (target.AllowStatelessForceClose)
                    {
                        // Safe ONLY for stateless apps with zero unsaved files (Windows 11 CalculatorApp).
                        p.Kill(entireProcessTree: false);
                        closedCount++;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Error checking/closing '{Key}' PID={Pid}.", applicationKey, p.Id);
                }
            }
        }
        finally
        {
            foreach (var p in matched)
            {
                p.Dispose();
            }
        }

        if (closedCount > 0)
        {
            _logger.LogInformation("Closed allowlisted application '{Key}' (count={Count}).", applicationKey, closedCount);
            return new LaunchResult(true, "None", $"Closed {entry.DisplayName}.");
        }

        if (requestedCount > 0)
        {
            _logger.LogInformation("Requested graceful close for '{Key}' (still open — likely save prompt).", applicationKey);
            return new LaunchResult(true, "None", $"Asked {entry.DisplayName} to close. Check for any save prompt.");
        }

        return LaunchResult.Failure("CloseFailed", $"Could not close {entry.DisplayName}.");
    }
}
