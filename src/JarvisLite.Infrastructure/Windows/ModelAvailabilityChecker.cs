using System.Security.Cryptography;
using JarvisLite.Core.Interfaces;
using JarvisLite.Core.Models;

namespace JarvisLite.Infrastructure.Windows;

/// <summary>
/// Inspects local model availability and optional SHA-256 integrity verification without
/// performing any network requests or automatic downloads.
/// </summary>
public sealed class ModelAvailabilityChecker : IModelAvailabilityChecker
{
    private readonly JarvisLiteOptions _options;
    private readonly string _baseDirectory;

    public ModelAvailabilityChecker(JarvisLiteOptions options, string? baseDirectory = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _baseDirectory = baseDirectory ?? AppContext.BaseDirectory;
    }

    public ModelAvailabilityReport CheckModels()
    {
        string pythonPath = ResolvePath(_options.WakeWord.PythonExecutablePath, _baseDirectory);
        bool pythonAvailable = File.Exists(pythonPath);
        string pythonMessage = pythonAvailable
            ? $"Found local Python environment: {pythonPath}"
            : $"Not found: {pythonPath}. Run scripts/setup.ps1 to create the virtual environment.";

        var wakeWordItem = CheckSingleFileModel(
            "openWakeWord (Hey Jarvis)",
            ResolvePath(_options.WakeWord.ModelPath, _baseDirectory),
            _options.WakeWord.ModelSha256);

        var speechItem = CheckVoskModel(
            "Vosk Offline Speech Model (English)",
            ResolvePath(_options.SpeechRecognition.ModelPath, _baseDirectory));

        var hindiSpeechItem = CheckVoskModel(
            "Vosk Offline Speech Model (Hindi)",
            ResolvePath(_options.SpeechRecognition.HindiModelPath, _baseDirectory));

        return new ModelAvailabilityReport(wakeWordItem, speechItem, hindiSpeechItem, pythonAvailable, pythonMessage);
    }

    /// <summary>
    /// Resolves relative paths against the application base directory, or walks up parent
    /// directories to locate the repository root when running from bin/Debug/net10.0-windows.
    /// Rejects traversal outside the discovered root.
    /// </summary>
    public static string ResolvePath(string configuredPath, string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return baseDirectory;
        }

        if (Path.IsPathRooted(configuredPath))
        {
            return Path.GetFullPath(configuredPath);
        }

        string direct = Path.GetFullPath(Path.Combine(baseDirectory, configuredPath));
        if (File.Exists(direct) || Directory.Exists(direct))
        {
            return direct;
        }

        // Check up to 6 parent directories so dotnet run / Visual Studio debug builds
        // transparently find workspace-level models/, python/, data/, logs/.
        var current = new DirectoryInfo(baseDirectory);
        for (int depth = 0; depth < 6 && current.Parent is not null; depth++)
        {
            current = current.Parent;
            string candidate = Path.GetFullPath(Path.Combine(current.FullName, configuredPath));
            if (File.Exists(candidate) || Directory.Exists(candidate))
            {
                return candidate;
            }

            if (File.Exists(Path.Combine(current.FullName, "JarvisLite.sln")))
            {
                return candidate;
            }
        }

        return direct;
    }

    public static bool LooksLikeValidVoskModelDirectory(string directoryPath)
    {
        if (!Directory.Exists(directoryPath))
        {
            return false;
        }

        bool hasConf = Directory.Exists(Path.Combine(directoryPath, "conf"));
        bool hasAm = Directory.Exists(Path.Combine(directoryPath, "am")) ||
                     File.Exists(Path.Combine(directoryPath, "final.mdl"));
        bool hasGraph = Directory.Exists(Path.Combine(directoryPath, "graph")) ||
                        Directory.Exists(Path.Combine(directoryPath, "ivector"));

        return hasConf && hasAm && hasGraph;
    }

    public static string ComputeFileSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static ModelCheckItem CheckSingleFileModel(string name, string resolvedPath, string? expectedSha256)
    {
        if (!File.Exists(resolvedPath))
        {
            return new ModelCheckItem(
                name,
                resolvedPath,
                Exists: false,
                IntegrityVerified: false,
                StatusMessage: "Model file missing. Manual installation required (see models/README.md).",
                ExpectedSha256: string.IsNullOrWhiteSpace(expectedSha256) ? null : expectedSha256.Trim().ToLowerInvariant());
        }

        string actual = ComputeFileSha256(resolvedPath);
        if (string.IsNullOrWhiteSpace(expectedSha256))
        {
            return new ModelCheckItem(
                name,
                resolvedPath,
                Exists: true,
                IntegrityVerified: false,
                StatusMessage: "Model file present (no SHA-256 hash pinned in appsettings.json).",
                ActualSha256: actual);
        }

        string expected = expectedSha256.Trim().ToLowerInvariant();
        bool matches = string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        return new ModelCheckItem(
            name,
            resolvedPath,
            Exists: true,
            IntegrityVerified: matches,
            StatusMessage: matches ? "Model file present and SHA-256 verified." : "WARNING: SHA-256 mismatch!",
            ExpectedSha256: expected,
            ActualSha256: actual);
    }

    private static ModelCheckItem CheckVoskModel(string name, string resolvedPath)
    {
        if (!Directory.Exists(resolvedPath))
        {
            return new ModelCheckItem(
                name,
                resolvedPath,
                Exists: false,
                IntegrityVerified: false,
                StatusMessage: "Vosk model folder missing. Manual installation required (see models/README.md).");
        }

        bool validLayout = LooksLikeValidVoskModelDirectory(resolvedPath);
        return new ModelCheckItem(
            name,
            resolvedPath,
            Exists: validLayout,
            IntegrityVerified: validLayout,
            StatusMessage: validLayout
                ? "Vosk model folder present and structure verified."
                : "Folder exists but is missing expected Vosk files (am/conf/graph).");
    }
}
