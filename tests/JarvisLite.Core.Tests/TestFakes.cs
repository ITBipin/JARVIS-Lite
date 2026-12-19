using JarvisLite.Core.Commands;
using JarvisLite.Core.Interfaces;
using JarvisLite.Core.Models;
using JarvisLite.Core.Orchestration;
using JarvisLite.Core.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace JarvisLite.Core.Tests;

internal sealed class FixedClock : IClock
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 19, 20, 15, 0, TimeSpan.FromHours(5.5));
    public DateTimeOffset UtcNow => Now.ToUniversalTime();
}

internal sealed class RecordingAuditLogger : IAuditLogger
{
    public List<AuditEvent> Events { get; } = [];

    public Task RecordAsync(string commandId, SecurityDecision securityDecision, ActionOutcome actionOutcome, string errorCategory, CancellationToken cancellationToken = default)
    {
        Events.Add(new AuditEvent(Events.Count + 1, DateTimeOffset.UtcNow, commandId, securityDecision, actionOutcome, errorCategory));
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AuditEvent>> GetRecentEventsAsync(int count = 50, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AuditEvent>>(Events.TakeLast(count).Reverse().ToList());

    public Task PruneOldEventsAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

internal sealed class FakeLauncher : IApplicationLauncher
{
    public List<string> LaunchedKeys { get; } = [];
    public List<string> ClosedKeys { get; } = [];
    public LaunchResult NextResult { get; set; } = LaunchResult.Success(1234, "App");

    public Task<LaunchResult> LaunchApprovedApplicationAsync(string applicationKey, IReadOnlyList<string> validatedArguments, CancellationToken cancellationToken = default)
    {
        LaunchedKeys.Add(applicationKey);
        return Task.FromResult(NextResult);
    }

    public Task<LaunchResult> CloseApprovedApplicationAsync(string applicationKey, CancellationToken cancellationToken = default)
    {
        ClosedKeys.Add(applicationKey);
        return Task.FromResult(new LaunchResult(true, "None", $"Closed {applicationKey}."));
    }
}

internal sealed class FakeAudioCapture : IAudioCaptureService
{
    public bool IsCapturing { get; set; }
    public bool DeviceAvailable { get; set; } = true;
    public bool ThrowOnStart { get; set; }
    public event EventHandler<AudioChunkEventArgs>? AudioChunkAvailable;
    public event EventHandler<AudioCaptureErrorEventArgs>? CaptureError;

    public IReadOnlyList<AudioDeviceInfo> EnumerateInputDevices() =>
        DeviceAvailable ? [new AudioDeviceInfo(0, "Test Mic", 1, true)] : [];

    public bool HasAvailableInputDevice() => DeviceAvailable;

    public Task StartCaptureAsync(int? deviceIndex, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ThrowOnStart) throw new InvalidOperationException("Simulated mic open error");
        IsCapturing = true;
        return Task.CompletedTask;
    }

    public Task StopCaptureAsync(CancellationToken cancellationToken = default)
    {
        IsCapturing = false;
        return Task.CompletedTask;
    }

    public void EmitChunk(byte[] pcm) => AudioChunkAvailable?.Invoke(this, new AudioChunkEventArgs(pcm, pcm.Length, 16000, 1));
    public void EmitError(string cat, string msg) => CaptureError?.Invoke(this, new AudioCaptureErrorEventArgs(cat, msg, false));
    public void Dispose() => IsCapturing = false;
}

internal sealed class FakeWakeWord : IWakeWordDetector
{
    public bool IsAvailable { get; set; } = true;
    public bool IsRunning { get; set; }
    public string StatusMessage { get; set; } = "Fake ready";
    public bool ThrowOnStart { get; set; }
    public event EventHandler<WakeWordDetectedEventArgs>? WakeWordDetected;
    public event EventHandler<WakeWordStatusEventArgs>? StatusChanged;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ThrowOnStart)
        {
            StatusMessage = "Simulated wake-word failure";
            throw new InvalidOperationException("Wake word boom");
        }
        IsRunning = IsAvailable;
        StatusChanged?.Invoke(this, new WakeWordStatusEventArgs(IsRunning, IsAvailable, StatusMessage));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        IsRunning = false;
        return Task.CompletedTask;
    }

    public Task ResetAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public void ProcessAudioChunk(byte[] pcmData, int bytesRecorded) { }
    public void SimulateDetection() => WakeWordDetected?.Invoke(this, new WakeWordDetectedEventArgs("Hey Jarvis", 0.92, DateTimeOffset.UtcNow));
    public ValueTask DisposeAsync()
    {
        IsRunning = false;
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeSpeechRecognition : ISpeechRecognitionService
{
    public bool IsAvailable { get; set; } = true;
    public string StatusMessage { get; set; } = "Fake Vosk ready";
    public SpeechRecognitionResult NextResult { get; set; } = SpeechRecognitionResult.Success("what time is it");

    public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<SpeechRecognitionResult> RecognizeSingleCommandAsync(
        Func<TimeSpan, CancellationToken, Task<byte[]?>> readNextAudioChunk,
        TimeSpan commandTimeout,
        TimeSpan silenceDuration,
        double silenceRmsThreshold,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(NextResult);
    }

    public void Dispose() { }
}

internal sealed class FakeTts : ITextToSpeechService
{
    public bool IsAvailable => true;
    public string StatusMessage => "Fake TTS ready";
    public List<string> Spoken { get; } = [];
    public bool Cancelled { get; private set; }

    public Task SpeakAsync(string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Spoken.Add(text);
        return Task.CompletedTask;
    }

    public void CancelSpeech() => Cancelled = true;
    public void Dispose() { }
}

internal sealed class NoOpSoundPlayer : IActivationSoundPlayer
{
    public Task PlayActivationChimeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

internal static class TestOptionsFactory
{
    public static JarvisLiteOptions CreateDefault() => new()
    {
        ApplicationAllowlist = new(StringComparer.OrdinalIgnoreCase)
        {
            ["OpenNotepad"] = new() { Enabled = true, DisplayName = "Notepad", ExpectedExecutableName = "notepad.exe", CandidatePaths = [@"%SYSTEM32%\notepad.exe"], AllowedRoots = [@"%SYSTEM32%"] },
            ["OpenCalculator"] = new() { Enabled = true, DisplayName = "Calculator", ExpectedExecutableName = "calc.exe", CandidatePaths = [@"%SYSTEM32%\calc.exe"], AllowedRoots = [@"%SYSTEM32%"] },
            ["OpenPaint"] = new() { Enabled = true, DisplayName = "Paint", ExpectedExecutableName = "mspaint.exe", CandidatePaths = [@"%SYSTEM32%\mspaint.exe"], AllowedRoots = [@"%SYSTEM32%"] },
            ["OpenVsCode"] = new() { Enabled = true, DisplayName = "Visual Studio Code", ExpectedExecutableName = "Code.exe", CandidatePaths = [@"%LOCALAPPDATA%\Programs\Microsoft VS Code\Code.exe"], AllowedRoots = [@"%LOCALAPPDATA%\Programs\Microsoft VS Code"] },
            ["OpenVisualStudio"] = new() { Enabled = true, DisplayName = "Visual Studio", ExpectedExecutableName = "devenv.exe", CandidatePaths = [@"%ProgramFiles%\Microsoft Visual Studio\*\*\Common7\IDE\devenv.exe"], AllowedRoots = [@"%ProgramFiles%\Microsoft Visual Studio"] }
        }
    };
}
