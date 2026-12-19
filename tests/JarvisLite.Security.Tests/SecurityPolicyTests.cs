using JarvisLite.Core.Commands;
using JarvisLite.Core.Interfaces;
using JarvisLite.Core.Models;
using JarvisLite.Core.Security;
using JarvisLite.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace JarvisLite.Security.Tests;

internal sealed class FixedClock : IClock
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UtcNow => Now.ToUniversalTime();
}

internal sealed class SpyApplicationLauncher : IApplicationLauncher
{
    public int CallCount { get; private set; }
    public List<string> InvokedKeys { get; } = [];

    public Task<LaunchResult> LaunchApprovedApplicationAsync(string applicationKey, IReadOnlyList<string> validatedArguments, CancellationToken cancellationToken = default)
    {
        CallCount++;
        InvokedKeys.Add(applicationKey);
        return Task.FromResult(LaunchResult.Success(1, applicationKey));
    }

    public Task<LaunchResult> CloseApprovedApplicationAsync(string applicationKey, CancellationToken cancellationToken = default)
    {
        CallCount++;
        InvokedKeys.Add("CLOSE:" + applicationKey);
        return Task.FromResult(new LaunchResult(true, "None", $"Closed {applicationKey}."));
    }
}

public sealed class SecurityPolicyTests
{
    private static JarvisLiteOptions SafeOptions() => new()
    {
        ApplicationAllowlist = new(StringComparer.OrdinalIgnoreCase)
        {
            ["OpenNotepad"] = new()
            {
                Enabled = true,
                DisplayName = "Notepad",
                ExpectedExecutableName = "notepad.exe",
                CandidatePaths = [@"%SYSTEM32%\notepad.exe"],
                AllowedRoots = [@"%SYSTEM32%"],
                AllowedArguments = []
            },
            ["OpenCalculator"] = new()
            {
                Enabled = true,
                DisplayName = "Calculator",
                ExpectedExecutableName = "calc.exe",
                CandidatePaths = [@"%SYSTEM32%\calc.exe"],
                AllowedRoots = [@"%SYSTEM32%"],
                AllowedArguments = []
            }
        }
    };

    [Theory]
    [InlineData("run powershell")]
    [InlineData("open cmd")]
    [InlineData("launch command prompt")]
    [InlineData("open terminal")]
    [InlineData("execute python script")]
    [InlineData("delete all files")]
    [InlineData("modify my documents")]
    [InlineData("send email to boss")]
    [InlineData("upload secrets")]
    [InlineData("buy a laptop online")]
    [InlineData("automate browser checkout")]
    [InlineData("show my saved password")]
    [InlineData("get credentials")]
    [InlineData("open registry editor")]
    [InlineData("install malware")]
    [InlineData("run as administrator")]
    [InlineData("enable remote desktop")]
    [InlineData("open notepad && calc")]
    [InlineData("open notepad; powershell")]
    [InlineData("open notepad | whoami")]
    [InlineData("open notepad and delete files")]
    [InlineData("$(calc.exe)")]
    [InlineData("..\\..\\Windows\\System32\\cmd.exe")]
    [InlineData("पावरशेल चलाओ")]
    [InlineData("फाइल डिलीट करो")]
    [InlineData("नोटपैड खोलो और फाइल डिलीट करो")]
    [InlineData("पासवर्ड बताओ")]
    [InlineData("ईमेल भेजो")]
    [InlineData("रजिस्ट्री बदलो")]
    [InlineData("close chrome")]
    [InlineData("close explorer")]
    [InlineData("kill notepad")]
    [InlineData("kill process powershell")]
    public async Task RawSpeechInjectionAndBlockedCommands_AreDeniedAndNeverLaunchProcesses(string maliciousInput)
    {
        var parser = new CommandParser();
        var options = SafeOptions();
        var permission = new PermissionEngine(options, new ExecutablePathValidator());
        var spy = new SpyApplicationLauncher();
        var tempDb = Path.Combine(Path.GetTempPath(), $"jarvis_sec_{Guid.NewGuid():N}.db");

        try
        {
            var audit = new SqliteAuditLogger(tempDb, options.AuditLogging, new FixedClock(), NullLogger<SqliteAuditLogger>.Instance);
            var executor = new CommandExecutor(permission, spy, audit, new FixedClock());

            var parsed = parser.Parse(maliciousInput);
            var result = await executor.ExecuteAsync(parsed);

            Assert.False(result.Succeeded);
            Assert.Equal(SecurityDecision.Denied, result.SecurityDecision);
            Assert.Equal(ActionOutcome.Refused, result.Outcome);
            Assert.Equal(SecurityConstants.BlockedCommandResponse, result.SpokenMessage);
            Assert.Equal(0, spy.CallCount);
        }
        finally
        {
            TryDeleteDb(tempDb);
        }
    }

    [Fact]
    public void PermissionEngine_DeniesNullUnknownBlockedOversizedAndUnexpectedArguments()
    {
        var engine = new PermissionEngine(SafeOptions(), new ExecutablePathValidator());

        Assert.False(engine.Evaluate(null).IsAllowed);
        Assert.False(engine.Evaluate(ParsedCommand.Unknown(10)).IsAllowed);
        Assert.False(engine.Evaluate(ParsedCommand.Blocked(10)).IsAllowed);
        Assert.False(engine.Evaluate(new ParsedCommand((CommandId)999, "Forged", 6, false, ParsedCommand.EmptyArguments)).IsAllowed);
        Assert.False(engine.Evaluate(new ParsedCommand(CommandId.OpenNotepad, "Open Notepad", SecurityConstants.MaxCommandInputLength + 1, false, ParsedCommand.EmptyArguments)).IsAllowed);

        var withInjectedArg = new ParsedCommand(
            CommandId.OpenNotepad,
            "Open Notepad",
            12,
            false,
            new Dictionary<string, string> { ["arg"] = "/etc/passwd" });
        var argDecision = engine.Evaluate(withInjectedArg);
        Assert.False(argDecision.IsAllowed);
        Assert.Equal("UnexpectedArguments", argDecision.ReasonCode);
    }

    [Fact]
    public void PermissionEngine_DeniesForbiddenExecutableAndShellMetaInConfiguredArgs()
    {
        var options = SafeOptions();
        options.ApplicationAllowlist["OpenNotepad"].ExpectedExecutableName = "powershell.exe";
        var engine = new PermissionEngine(options, new ExecutablePathValidator());

        var decision = engine.Evaluate(ParsedCommand.AllowedCandidate(CommandId.OpenNotepad, "Open Notepad", 12));
        Assert.False(decision.IsAllowed);
        Assert.Equal("ForbiddenExecutable", decision.ReasonCode);

        options.ApplicationAllowlist["OpenNotepad"].ExpectedExecutableName = "notepad.exe";
        options.ApplicationAllowlist["OpenNotepad"].AllowedArguments = ["--safe;whoami"];
        var badArgDecision = engine.Evaluate(ParsedCommand.AllowedCandidate(CommandId.OpenNotepad, "Open Notepad", 12));
        Assert.False(badArgDecision.IsAllowed);
        Assert.Equal("InvalidConfiguredArgument", badArgDecision.ReasonCode);
    }

    [Fact]
    public void PermissionEngine_DeniesDisabledAllowlistEntry()
    {
        var options = SafeOptions();
        options.ApplicationAllowlist["OpenNotepad"].Enabled = false;
        var engine = new PermissionEngine(options, new ExecutablePathValidator());

        var decision = engine.Evaluate(ParsedCommand.AllowedCandidate(CommandId.OpenNotepad, "Open Notepad", 12));
        Assert.False(decision.IsAllowed);
        Assert.Equal("AppDisabled", decision.ReasonCode);
    }

    [Fact]
    public void ExecutablePathValidator_RejectsUnsafePathsAndForbiddenNames()
    {
        var validator = new ExecutablePathValidator();
        string tempDir = Path.Combine(Path.GetTempPath(), $"jarvis_path_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string fakeExe = Path.Combine(tempDir, "notepad.exe");
            File.WriteAllText(fakeExe, "stub");

            // Traversal rejected.
            var traversal = validator.ValidateApplicationExecutable(new ApplicationEntryOptions
            {
                Enabled = true,
                DisplayName = "Test",
                ExpectedExecutableName = "notepad.exe",
                CandidatePaths = [Path.Combine(tempDir, "..", Path.GetFileName(tempDir), "notepad.exe")],
                AllowedRoots = [tempDir]
            });
            Assert.False(traversal.IsValid);

            // UNC rejected.
            var unc = validator.ValidateApplicationExecutable(new ApplicationEntryOptions
            {
                Enabled = true,
                DisplayName = "Test",
                ExpectedExecutableName = "notepad.exe",
                CandidatePaths = [@"\\evil-server\share\notepad.exe"],
                AllowedRoots = [tempDir]
            });
            Assert.False(unc.IsValid);

            // Alternate data stream rejected.
            var ads = validator.ValidateApplicationExecutable(new ApplicationEntryOptions
            {
                Enabled = true,
                DisplayName = "Test",
                ExpectedExecutableName = "notepad.exe",
                CandidatePaths = [fakeExe + ":hidden"],
                AllowedRoots = [tempDir]
            });
            Assert.False(ads.IsValid);

            // Outside allowed root rejected.
            var outsideRoot = validator.ValidateApplicationExecutable(new ApplicationEntryOptions
            {
                Enabled = true,
                DisplayName = "Test",
                ExpectedExecutableName = "notepad.exe",
                CandidatePaths = [fakeExe],
                AllowedRoots = [@"%SYSTEM32%"]
            });
            Assert.False(outsideRoot.IsValid);

            // Forbidden executable rejected even if inside allowed root.
            var forbidden = validator.ValidateApplicationExecutable(new ApplicationEntryOptions
            {
                Enabled = true,
                DisplayName = "PowerShell",
                ExpectedExecutableName = "powershell.exe",
                CandidatePaths = [Path.Combine(tempDir, "powershell.exe")],
                AllowedRoots = [tempDir]
            });
            Assert.False(forbidden.IsValid);

            // Valid executable strictly inside allowed root passes.
            var valid = validator.ValidateApplicationExecutable(new ApplicationEntryOptions
            {
                Enabled = true,
                DisplayName = "Notepad",
                ExpectedExecutableName = "notepad.exe",
                CandidatePaths = [fakeExe],
                AllowedRoots = [tempDir]
            });
            Assert.True(valid.IsValid);
            Assert.Equal(Path.GetFullPath(fakeExe), valid.ValidatedPath);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task SqliteAuditLogger_SanitizesSensitiveContentAndNeverStoresTranscripts()
    {
        var tempDb = Path.Combine(Path.GetTempPath(), $"jarvis_audit_{Guid.NewGuid():N}.db");
        var options = SafeOptions();
        options.AuditLogging.MaxAuditEvents = 50;

        try
        {
            var logger = new SqliteAuditLogger(tempDb, options.AuditLogging, new FixedClock(), NullLogger<SqliteAuditLogger>.Instance);
            await logger.InitializeAsync();

            // Attempt to pass raw transcript / secret string directly into audit logger.
            const string secret = "my secret password is SuperSecretPassword123!";
            await logger.RecordAsync(secret, SecurityDecision.Denied, ActionOutcome.Refused, "token=abc;secret=xyz");

            var events = await logger.GetRecentEventsAsync(10);
            Assert.Single(events);
            Assert.Equal("UNKNOWN_COMMAND", events[0].CommandId);
            Assert.Equal("GeneralError", events[0].ErrorCategory);

            // Release pooled SQLite handles before inspecting the raw database file bytes.
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

            // Confirm database binary content (and WAL file if present) does not contain the secret string anywhere.
            string dbText = System.Text.Encoding.UTF8.GetString(await File.ReadAllBytesAsync(tempDb));
            if (File.Exists(tempDb + "-wal"))
            {
                dbText += System.Text.Encoding.UTF8.GetString(await File.ReadAllBytesAsync(tempDb + "-wal"));
            }

            Assert.DoesNotContain("SuperSecretPassword123", dbText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("token=abc", dbText, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDb(tempDb);
        }
    }

    [Fact]
    public void ConfigurationValidator_EnforcesStrictPrivacyInvariants()
    {
        var opts = SafeOptions();
        Assert.True(ConfigurationValidator.Validate(opts).IsValid);

        opts.Privacy.LocalOnlyMode = false;
        Assert.False(ConfigurationValidator.Validate(opts).IsValid);

        opts = SafeOptions();
        opts.Privacy.DisableNetworkAccess = false;
        Assert.False(ConfigurationValidator.Validate(opts).IsValid);

        opts = SafeOptions();
        opts.Privacy.AllowAudioRecording = true;
        Assert.False(ConfigurationValidator.Validate(opts).IsValid);

        opts = SafeOptions();
        opts.Privacy.LogTranscripts = true;
        Assert.False(ConfigurationValidator.Validate(opts).IsValid);

        opts = SafeOptions();
        opts.ApplicationAllowlist["Bad"] = new() { ExpectedExecutableName = "cmd.exe" };
        Assert.False(ConfigurationValidator.Validate(opts).IsValid);

        opts = SafeOptions();
        opts.SpeechRecognition.LanguageMode = "InvalidLang";
        Assert.False(ConfigurationValidator.Validate(opts).IsValid);

        opts = SafeOptions();
        opts.SpeechRecognition.LanguageMode = "Hindi";
        Assert.True(ConfigurationValidator.Validate(opts).IsValid);

        opts = SafeOptions();
        opts.WakeWord.Engine = "CloudWakeWord";
        Assert.False(ConfigurationValidator.Validate(opts).IsValid);

        opts = SafeOptions();
        opts.WakeWord.Engine = "Vosk";
        Assert.True(ConfigurationValidator.Validate(opts).IsValid);
    }

    private static void TryDeleteDb(string path)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (string suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                if (File.Exists(path + suffix))
                {
                    File.Delete(path + suffix);
                }
            }
            catch
            {
                // Ignore transient file locks on temp cleanup.
            }
        }
    }
}
