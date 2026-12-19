using JarvisLite.Core.Interfaces;
using JarvisLite.Core.Models;

namespace JarvisLite.Core.Security;

/// <summary>
/// Validates approved Windows executable paths against strict allowlist rules:
/// absolute rooted path, no UNC/device/ADS/traversal tricks, exact filename match,
/// forbidden executable blacklist, approved parent root directory, and reparse-point checks.
/// </summary>
public sealed class ExecutablePathValidator : IExecutablePathValidator
{
    public bool IsForbiddenExecutableName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return true;
        }

        string nameOnly = Path.GetFileName(fileName.Trim());
        return SecurityConstants.ForbiddenExecutables.Contains(nameOnly);
    }

    public PathValidationResult ValidateApplicationExecutable(ApplicationEntryOptions entry)
    {
        if (entry is null)
        {
            return PathValidationResult.Invalid("InvalidEntry", "Application allowlist entry is missing.");
        }

        if (!entry.Enabled)
        {
            return PathValidationResult.Invalid("Disabled", "Application is disabled in configuration.");
        }

        string expectedName = entry.ExpectedExecutableName?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(expectedName) ||
            expectedName.IndexOfAny(['\\', '/', ':', '*', '?']) >= 0 ||
            !expectedName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return PathValidationResult.Invalid("InvalidExecutableName", "Expected executable name must be a plain .exe filename.");
        }

        if (IsForbiddenExecutableName(expectedName))
        {
            return PathValidationResult.Invalid("ForbiddenExecutable", $"Executable '{expectedName}' is explicitly forbidden.");
        }

        if (entry.CandidatePaths.Count == 0 || entry.AllowedRoots.Count == 0)
        {
            return PathValidationResult.Invalid("IncompleteAllowlist", "Allowlist entry lacks candidate paths or allowed roots.");
        }

        var expandedRoots = ExpandAllowedRoots(entry.AllowedRoots);
        if (expandedRoots.Count == 0)
        {
            return PathValidationResult.Invalid("NoValidRoots", "No valid allowed root directories could be resolved.");
        }

        bool sawDisallowedPath = false;
        string? lastSecurityReason = null;

        foreach (string rawCandidate in entry.CandidatePaths)
        {
            foreach (string resolvedCandidate in ExpandCandidatePaths(rawCandidate, expectedName))
            {
                var check = ValidateSingleCandidate(resolvedCandidate, expectedName, expandedRoots, entry.AllowAppExecutionAlias);
                if (check.IsValid)
                {
                    return check;
                }

                if (check.ErrorCategory != "NotInstalled")
                {
                    sawDisallowedPath = true;
                    lastSecurityReason = check.Reason;
                }
            }
        }

        if (sawDisallowedPath && !string.IsNullOrEmpty(lastSecurityReason))
        {
            return PathValidationResult.Invalid("PathValidationFailed", lastSecurityReason);
        }

        return PathValidationResult.Invalid("NotInstalled", $"{entry.DisplayName} is not installed in an approved location.");
    }

    public static string? ExpandKnownFolderToken(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return null;
        }

        string expanded = rawPath.Trim();

        // Only expand an explicit, closed set of trusted OS tokens — never arbitrary env vars.
        string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string systemDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        expanded = expanded
            .Replace("%SystemRoot%", windowsDir, StringComparison.OrdinalIgnoreCase)
            .Replace("%WINDIR%", windowsDir, StringComparison.OrdinalIgnoreCase)
            .Replace("%SYSTEM32%", systemDir, StringComparison.OrdinalIgnoreCase)
            .Replace("%ProgramFiles%", programFiles, StringComparison.OrdinalIgnoreCase)
            .Replace("%ProgramFiles(x86)%", programFilesX86, StringComparison.OrdinalIgnoreCase)
            .Replace("%LOCALAPPDATA%", localAppData, StringComparison.OrdinalIgnoreCase);

        // If any unexpanded '%' variable remains, reject it.
        if (expanded.Contains('%'))
        {
            return null;
        }

        return expanded;
    }

    private static PathValidationResult ValidateSingleCandidate(
        string candidate,
        string expectedName,
        IReadOnlyList<string> allowedRoots,
        bool allowAppExecutionAlias)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return PathValidationResult.Invalid("InvalidPath", "Candidate path is empty.");
        }

        if (candidate.Contains("..", StringComparison.Ordinal))
        {
            return PathValidationResult.Invalid("TraversalRejected", "Path traversal segments are not allowed.");
        }

        // Reject UNC paths (\\server\share) and device paths (\\?\ or \\.\).
        if (candidate.StartsWith(@"\\", StringComparison.Ordinal) || candidate.StartsWith("//", StringComparison.Ordinal))
        {
            return PathValidationResult.Invalid("NetworkOrDevicePathRejected", "UNC and device paths are not permitted.");
        }

        // Reject alternate data streams (more than one colon, or colon not at index 1).
        int firstColon = candidate.IndexOf(':');
        if (firstColon != 1 || candidate.IndexOf(':', firstColon + 1) >= 0)
        {
            return PathValidationResult.Invalid("AlternateDataStreamRejected", "Path must be a local drive path without alternate data streams.");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(candidate);
        }
        catch (Exception)
        {
            return PathValidationResult.Invalid("InvalidPath", "Candidate path could not be normalized.");
        }

        string fileName = Path.GetFileName(fullPath);
        if (!string.Equals(fileName, expectedName, StringComparison.OrdinalIgnoreCase))
        {
            return PathValidationResult.Invalid("FilenameMismatch", $"Resolved filename '{fileName}' does not match '{expectedName}'.");
        }

        if (!IsUnderAnyAllowedRoot(fullPath, allowedRoots))
        {
            return PathValidationResult.Invalid("OutsideAllowedRoot", "Executable path is outside approved installation directories.");
        }

        if (!File.Exists(fullPath))
        {
            return PathValidationResult.Invalid("NotInstalled", "Executable does not exist at candidate path.");
        }

        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(fullPath);
        }
        catch (Exception)
        {
            return PathValidationResult.Invalid("AccessError", "Could not inspect executable file attributes.");
        }

        if ((attributes & FileAttributes.Directory) != 0)
        {
            return PathValidationResult.Invalid("IsDirectory", "Candidate path points to a directory.");
        }

        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            bool isTrustedWindowsAppsAlias = allowAppExecutionAlias && IsInsideWindowsAppsFolder(fullPath);
            if (!isTrustedWindowsAppsAlias)
            {
                return PathValidationResult.Invalid("ReparsePointRejected", "Symbolic links and reparse points are not permitted for this executable.");
            }
        }

        return PathValidationResult.Valid(fullPath);
    }

    private static bool IsInsideWindowsAppsFolder(string fullPath)
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            return false;
        }

        string windowsApps = EnsureTrailingSeparator(Path.GetFullPath(Path.Combine(localAppData, "Microsoft", "WindowsApps")));
        return fullPath.StartsWith(windowsApps, StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> ExpandAllowedRoots(IEnumerable<string> rawRoots)
    {
        var roots = new List<string>();
        foreach (string raw in rawRoots)
        {
            string? expanded = ExpandKnownFolderToken(raw);
            if (expanded is null || expanded.Contains('*') || expanded.Contains('?') ||
                expanded.StartsWith(@"\\", StringComparison.Ordinal) || expanded.Contains("..", StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                roots.Add(EnsureTrailingSeparator(Path.GetFullPath(expanded)));
            }
            catch
            {
                // Ignore malformed roots; validation fails closed if none remain.
            }
        }

        return roots;
    }

    private static IEnumerable<string> ExpandCandidatePaths(string rawCandidate, string expectedName)
    {
        string? expanded = ExpandKnownFolderToken(rawCandidate);
        if (expanded is null)
        {
            yield break;
        }

        if (!expanded.Contains('*'))
        {
            yield return expanded;
            yield break;
        }

        // Safely support Visual Studio version/edition discovery (e.g.,
        // %ProgramFiles%\Microsoft Visual Studio\*\*\Common7\IDE\devenv.exe)
        // without calling external helper binaries or invoking a shell.
        string[] segments = expanded.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 3 || segments[0].Length != 2 || segments[0][1] != ':')
        {
            yield break;
        }

        var currentPaths = new List<string> { segments[0] + Path.DirectorySeparatorChar };
        for (int i = 1; i < segments.Length; i++)
        {
            string segment = segments[i];
            var nextPaths = new List<string>();
            bool isLast = i == segments.Length - 1;

            if (segment == "*")
            {
                if (isLast)
                {
                    // Wildcard filename is forbidden for security.
                    yield break;
                }

                foreach (string dir in currentPaths)
                {
                    try
                    {
                        if (Directory.Exists(dir))
                        {
                            // Sort descending so newest Visual Studio version (e.g. 18 > 2022) is preferred.
                            nextPaths.AddRange(Directory.GetDirectories(dir)
                                .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase));
                        }
                    }
                    catch
                    {
                        // Ignore unreadable directories.
                    }
                }
            }
            else if (segment.Contains('*') || segment.Contains('?'))
            {
                // Partial wildcards are rejected to keep matching strictly predictable.
                yield break;
            }
            else
            {
                foreach (string dir in currentPaths)
                {
                    nextPaths.Add(Path.Combine(dir, segment));
                }
            }

            currentPaths = nextPaths;
            if (currentPaths.Count == 0)
            {
                yield break;
            }
        }

        foreach (string path in currentPaths)
        {
            if (string.Equals(Path.GetFileName(path), expectedName, StringComparison.OrdinalIgnoreCase))
            {
                yield return path;
            }
        }
    }

    private static bool IsUnderAnyAllowedRoot(string fullPath, IReadOnlyList<string> allowedRoots)
    {
        foreach (string root in allowedRoots)
        {
            if (fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;
}
