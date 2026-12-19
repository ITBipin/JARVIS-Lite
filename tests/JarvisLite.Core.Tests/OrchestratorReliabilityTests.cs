using JarvisLite.Core.Commands;
using JarvisLite.Core.Models;
using JarvisLite.Core.Orchestration;
using JarvisLite.Core.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace JarvisLite.Core.Tests;

public sealed class OrchestratorReliabilityTests
{
    private static (AssistantOrchestrator Orchestrator, FakeAudioCapture Audio, FakeWakeWord Wake, FakeSpeechRecognition Speech, FakeTts Tts, RecordingAuditLogger Audit, FakeLauncher Launcher)
        CreateSut()
    {
        var options = TestOptionsFactory.CreateDefault();
        var audio = new FakeAudioCapture();
        var wake = new FakeWakeWord();
        var speech = new FakeSpeechRecognition();
        var tts = new FakeTts();
        var audit = new RecordingAuditLogger();
        var launcher = new FakeLauncher();
        var clock = new FixedClock();
        var parser = new CommandParser();
        var permission = new PermissionEngine(options, new ExecutablePathValidator());
        var executor = new CommandExecutor(permission, launcher, audit, clock);

        var orchestrator = new AssistantOrchestrator(
            options,
            audio,
            wake,
            speech,
            tts,
            parser,
            executor,
            audit,
            new NoOpSoundPlayer(),
            clock,
            NullLogger<AssistantOrchestrator>.Instance);

        return (orchestrator, audio, wake, speech, tts, audit, launcher);
    }

    [Fact]
    public async Task StartListening_WhenMicrophoneUnavailable_FailsHonestlyAndDoesNotStart()
    {
        var (orch, audio, wake, _, _, audit, _) = CreateSut();
        audio.DeviceAvailable = false;

        await orch.StartListeningAsync();

        Assert.False(orch.IsListening);
        Assert.False(wake.IsRunning);
        Assert.Equal(AssistantState.Error, orch.CurrentState);
        Assert.Contains(audit.Events, e => e.ErrorCategory == "MicrophoneUnavailable");
    }

    [Fact]
    public async Task StartListening_WhenWakeWordFails_StopsCleanlyAndReportsError()
    {
        var (orch, audio, wake, _, _, audit, _) = CreateSut();
        wake.ThrowOnStart = true;

        await orch.StartListeningAsync();

        Assert.False(orch.IsListening);
        Assert.False(audio.IsCapturing);
        Assert.Equal(AssistantState.Error, orch.CurrentState);
        Assert.Contains(audit.Events, e => e.ErrorCategory == "WakeWordStartFailed");
    }

    [Fact]
    public async Task ListenForSingleCommand_WhenSpeechRecognitionFails_ReturnsFailureAndLogs()
    {
        var (orch, audio, _, speech, _, audit, launcher) = CreateSut();
        speech.NextResult = SpeechRecognitionResult.Failure("VoskRecognitionError", "Engine crashed");

        var result = await orch.ListenForSingleCommandAsync();

        Assert.False(result.Succeeded);
        Assert.Equal(ActionOutcome.Failed, result.Outcome);
        Assert.False(audio.IsCapturing);
        Assert.Empty(launcher.LaunchedKeys);
        Assert.Contains(audit.Events, e => e.ErrorCategory == "VoskRecognitionError");
    }

    [Fact]
    public async Task ListenForSingleCommand_WhenCancelled_ThrowsOperationCanceledAndStopsMic()
    {
        var (orch, audio, _, _, _, _, _) = CreateSut();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => orch.ListenForSingleCommandAsync(cts.Token));
        Assert.False(audio.IsCapturing);
    }

    [Fact]
    public async Task EmergencyStop_StopsAudioWakeWordAndSpeechImmediately()
    {
        var (orch, audio, wake, _, tts, audit, _) = CreateSut();
        await orch.StartListeningAsync();
        Assert.True(orch.IsListening);

        await orch.EmergencyStopAsync();

        Assert.False(orch.IsListening);
        Assert.False(audio.IsCapturing);
        Assert.False(wake.IsRunning);
        Assert.True(tts.Cancelled);
        Assert.Equal(AssistantState.EmergencyStopped, orch.CurrentState);
        Assert.Contains(audit.Events, e => e.CommandId == "EMERGENCY_STOP");
    }
}
