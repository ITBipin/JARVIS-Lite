using System.Text.RegularExpressions;
using JarvisLite.Core.Models;

namespace JarvisLite.Core.Security;

/// <summary>
/// Sanitizes audit fields and validates runtime configuration to uphold strict local-only privacy.
/// </summary>
public static partial class AuditSanitizer
{
    private const int MaxIdentifierLength = 48;

    public static string SanitizeIdentifier(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        string trimmed = value.Trim();
        if (trimmed.Length > MaxIdentifierLength || !SafeIdentifierRegex().IsMatch(trimmed))
        {
            return fallback;
        }

        return trimmed;
    }

    [GeneratedRegex(@"^[A-Za-z0-9_.\-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeIdentifierRegex();
}

public static class ConfigurationValidator
{
    public static ConfigurationValidationResult Validate(JarvisLiteOptions options)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (options is null)
        {
            return new ConfigurationValidationResult(false, ["Configuration section 'JarvisLite' is missing."], warnings);
        }

        // Strict privacy invariants enforced at startup.
        if (!options.Privacy.LocalOnlyMode)
        {
            errors.Add("Privacy.LocalOnlyMode must be true in Release 1.");
        }

        if (!options.Privacy.DisableNetworkAccess)
        {
            errors.Add("Privacy.DisableNetworkAccess must be true in Release 1.");
        }

        if (options.Privacy.AllowAudioRecording)
        {
            errors.Add("Privacy.AllowAudioRecording must be false. Audio recordings are forbidden.");
        }

        if (options.Privacy.LogTranscripts)
        {
            errors.Add("Privacy.LogTranscripts must be false. Complete transcripts must never be logged.");
        }

        // Audio validation.
        if (options.Audio.SampleRate is not (8000 or 16000 or 22050 or 44100 or 48000))
        {
            errors.Add("Audio.SampleRate must be one of 8000, 16000, 22050, 44100, or 48000.");
        }
        else if (options.Audio.SampleRate != 16000)
        {
            warnings.Add("Audio.SampleRate is not 16000 Hz. openWakeWord and Vosk perform best at 16000 Hz.");
        }

        if (options.Audio.Channels != 1)
        {
            errors.Add("Audio.Channels must be 1 (mono) for wake-word and Vosk recognition.");
        }

        if (options.Audio.BitsPerSample != 16)
        {
            errors.Add("Audio.BitsPerSample must be 16 (PCM16).");
        }

        if (options.Audio.BufferMilliseconds is < 20 or > 500)
        {
            errors.Add("Audio.BufferMilliseconds must be between 20 and 500.");
        }

        if (options.Audio.SilenceRmsThreshold is <= 0.0 or >= 1.0)
        {
            errors.Add("Audio.SilenceRmsThreshold must be between 0.0 and 1.0 (exclusive).");
        }

        if (options.Audio.SilenceDurationMs is < 300 or > 10000)
        {
            errors.Add("Audio.SilenceDurationMs must be between 300 and 10000.");
        }

        // Timeouts.
        if (options.SpeechRecognition.CommandTimeoutSeconds is < 2 or > 30)
        {
            errors.Add("SpeechRecognition.CommandTimeoutSeconds must be between 2 and 30.");
        }

        if (options.SpeechRecognition.ListeningTimeoutSeconds is < 15 or > 3600)
        {
            errors.Add("SpeechRecognition.ListeningTimeoutSeconds must be between 15 and 3600.");
        }

        string langMode = options.SpeechRecognition.LanguageMode?.Trim() ?? "Auto";
        if (langMode is not ("Auto" or "English" or "Hindi"))
        {
            errors.Add("SpeechRecognition.LanguageMode must be 'Auto', 'English', or 'Hindi'.");
        }

        // Wake word validation.
        string wakeEngine = options.WakeWord.Engine?.Trim() ?? "Vosk";
        if (wakeEngine is not ("Vosk" or "OpenWakeWord"))
        {
            errors.Add("WakeWord.Engine must be 'Vosk' or 'OpenWakeWord'.");
        }

        if (options.WakeWord.DetectionThreshold is <= 0.0 or >= 1.0)
        {
            errors.Add("WakeWord.DetectionThreshold must be between 0.0 and 1.0 (exclusive).");
        }

        if (options.WakeWord.DebounceSeconds is < 0.5 or > 15.0)
        {
            errors.Add("WakeWord.DebounceSeconds must be between 0.5 and 15.0.");
        }

        if (options.WakeWord.StartupTimeoutSeconds is < 3 or > 60)
        {
            errors.Add("WakeWord.StartupTimeoutSeconds must be between 3 and 60.");
        }

        // Audit logging validation.
        if (options.AuditLogging.MaxAuditEvents is < 50 or > 10000)
        {
            errors.Add("AuditLogging.MaxAuditEvents must be between 50 and 10000.");
        }

        if (options.AuditLogging.RetentionDays is < 1 or > 365)
        {
            errors.Add("AuditLogging.RetentionDays must be between 1 and 365.");
        }

        if (options.AuditLogging.MaxLogFileSizeBytes < 64 * 1024)
        {
            errors.Add("AuditLogging.MaxLogFileSizeBytes must be at least 65536 bytes.");
        }

        // Application allowlist sanity checks.
        foreach (var (key, entry) in options.ApplicationAllowlist)
        {
            if (SecurityConstants.ForbiddenExecutables.Contains(entry.ExpectedExecutableName?.Trim() ?? string.Empty))
            {
                errors.Add($"ApplicationAllowlist entry '{key}' references forbidden executable '{entry.ExpectedExecutableName}'.");
            }
        }

        // TTS validation.
        if (options.TextToSpeech.Rate is < -10 or > 10)
        {
            errors.Add("TextToSpeech.Rate must be between -10 and 10.");
        }

        if (options.TextToSpeech.Volume is < 0 or > 100)
        {
            errors.Add("TextToSpeech.Volume must be between 0 and 100.");
        }

        return new ConfigurationValidationResult(errors.Count == 0, errors, warnings);
    }
}
