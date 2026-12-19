using System.Threading.Channels;
using JarvisLite.Core.Commands;
using JarvisLite.Core.Interfaces;
using JarvisLite.Core.Models;
using Microsoft.Extensions.Logging;

namespace JarvisLite.Core.Orchestration;

/// <summary>
/// Coordinates the offline wake-word workflow with explicit activation, timeouts, silence detection,
/// microphone error recovery, emergency stop, and strict fail-closed command execution.
/// </summary>
public sealed class AssistantOrchestrator : IAssistantOrchestrator
{
    private readonly JarvisLiteOptions _options;
    private readonly IAudioCaptureService _audioCapture;
    private readonly IWakeWordDetector _wakeWordDetector;
    private readonly ISpeechRecognitionService _speechRecognition;
    private readonly ITextToSpeechService _tts;
    private readonly ICommandParser _commandParser;
    private readonly ICommandExecutor _commandExecutor;
    private readonly IAuditLogger _auditLogger;
    private readonly IActivationSoundPlayer _soundPlayer;
    private readonly IClock _clock;
    private readonly ILogger<AssistantOrchestrator> _logger;

    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly object _stateLock = new();

    private CancellationTokenSource? _sessionCts;
    private Channel<byte[]>? _commandAudioChannel;
    private volatile bool _routingToCommandChannel;
    private int _handlingCommandFlag;
    private int _reconnectAttempts;
    private DateTimeOffset _lastWakeDetectionUtc = DateTimeOffset.MinValue;
    private bool _disposed;

    private AssistantState _currentState = AssistantState.Stopped;
    private string _lastRecognizedDisplay = "None yet";
    private string _lastAssistantResponse = "Standby. Press Start Listening to activate microphone.";
    private EngineStatus _microphoneStatus;
    private EngineStatus _wakeWordStatus;
    private EngineStatus _speechStatus;
    private EngineStatus _ttsStatus;

    public AssistantOrchestrator(
        JarvisLiteOptions options,
        IAudioCaptureService audioCapture,
        IWakeWordDetector wakeWordDetector,
        ISpeechRecognitionService speechRecognition,
        ITextToSpeechService tts,
        ICommandParser commandParser,
        ICommandExecutor commandExecutor,
        IAuditLogger auditLogger,
        IActivationSoundPlayer soundPlayer,
        IClock clock,
        ILogger<AssistantOrchestrator> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _audioCapture = audioCapture ?? throw new ArgumentNullException(nameof(audioCapture));
        _wakeWordDetector = wakeWordDetector ?? throw new ArgumentNullException(nameof(wakeWordDetector));
        _speechRecognition = speechRecognition ?? throw new ArgumentNullException(nameof(speechRecognition));
        _tts = tts ?? throw new ArgumentNullException(nameof(tts));
        _commandParser = commandParser ?? throw new ArgumentNullException(nameof(commandParser));
        _commandExecutor = commandExecutor ?? throw new ArgumentNullException(nameof(commandExecutor));
        _auditLogger = auditLogger ?? throw new ArgumentNullException(nameof(auditLogger));
        _soundPlayer = soundPlayer ?? throw new ArgumentNullException(nameof(soundPlayer));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _microphoneStatus = new EngineStatus("Microphone", false, false, "Inactive", "Not initialized", StatusSeverity.Inactive);
        _wakeWordStatus = new EngineStatus("Wake Word", false, false, "Inactive", "Not initialized", StatusSeverity.Inactive);
        _speechStatus = new EngineStatus("Speech Recognition", false, false, "Inactive", "Not initialized", StatusSeverity.Inactive);
        _ttsStatus = new EngineStatus("Text-to-Speech", _tts.IsAvailable, false, _tts.IsAvailable ? "Ready" : "Unavailable", _tts.StatusMessage, _tts.IsAvailable ? StatusSeverity.Inactive : StatusSeverity.Warning);

        _audioCapture.AudioChunkAvailable += OnAudioChunkAvailable;
        _audioCapture.CaptureError += OnAudioCaptureError;
        _wakeWordDetector.WakeWordDetected += OnWakeWordDetected;
        _wakeWordDetector.StatusChanged += OnWakeWordStatusChanged;
    }

    public AssistantState CurrentState
    {
        get { lock (_stateLock) return _currentState; }
    }

    public bool IsListening => _audioCapture.IsCapturing;

    public string LastRecognizedDisplay
    {
        get { lock (_stateLock) return _lastRecognizedDisplay; }
    }

    public string LastAssistantResponse
    {
        get { lock (_stateLock) return _lastAssistantResponse; }
    }

    public EngineStatus MicrophoneStatus
    {
        get { lock (_stateLock) return _microphoneStatus; }
    }

    public EngineStatus WakeWordStatus
    {
        get { lock (_stateLock) return _wakeWordStatus; }
    }

    public EngineStatus SpeechRecognitionStatus
    {
        get { lock (_stateLock) return _speechStatus; }
    }

    public EngineStatus TextToSpeechStatus
    {
        get { lock (_stateLock) return _ttsStatus; }
    }

    public event EventHandler? StateChanged;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RefreshMicrophoneStatus(isActive: false);

            await _speechRecognition.InitializeAsync(cancellationToken).ConfigureAwait(false);
            UpdateStatuses(
                speech: new EngineStatus(
                    "Speech Recognition",
                    _speechRecognition.IsAvailable,
                    false,
                    _speechRecognition.IsAvailable ? "Ready (Offline)" : "Model Missing",
                    _speechRecognition.StatusMessage,
                    _speechRecognition.IsAvailable ? StatusSeverity.Inactive : StatusSeverity.Warning),
                wakeWord: new EngineStatus(
                    "Wake Word",
                    _wakeWordDetector.IsAvailable,
                    false,
                    _wakeWordDetector.IsAvailable ? "Ready (Offline)" : "Unavailable",
                    _wakeWordDetector.StatusMessage,
                    _wakeWordDetector.IsAvailable ? StatusSeverity.Inactive : StatusSeverity.Warning),
                tts: new EngineStatus(
                    "Text-to-Speech",
                    _tts.IsAvailable,
                    false,
                    _tts.IsAvailable ? "Ready (Local SAPI)" : "Unavailable",
                    _tts.StatusMessage,
                    _tts.IsAvailable ? StatusSeverity.Inactive : StatusSeverity.Warning));

            RaiseStateChanged();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StartListeningAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_audioCapture.IsCapturing && _wakeWordDetector.IsRunning)
            {
                return;
            }

            SetState(AssistantState.Starting, "Starting local voice engines...");

            if (!_audioCapture.HasAvailableInputDevice())
            {
                UpdateStatuses(mic: new EngineStatus("Microphone", false, false, "Unavailable", "No recording device detected.", StatusSeverity.Error));
                SetState(AssistantState.Error, "No microphone device was detected. Connect a microphone and try again.");
                await _auditLogger.RecordAsync("START_LISTENING", SecurityDecision.Error, ActionOutcome.Unavailable, "MicrophoneUnavailable", cancellationToken).ConfigureAwait(false);
                return;
            }

            if (!_speechRecognition.IsAvailable)
            {
                await _speechRecognition.InitializeAsync(cancellationToken).ConfigureAwait(false);
            }

            if (!_speechRecognition.IsAvailable)
            {
                UpdateStatuses(speech: new EngineStatus("Speech Recognition", false, false, "Model Missing", _speechRecognition.StatusMessage, StatusSeverity.Error));
                SetState(AssistantState.Error, $"Speech recognition is not ready: {_speechRecognition.StatusMessage}");
                await _auditLogger.RecordAsync("START_LISTENING", SecurityDecision.Error, ActionOutcome.Unavailable, "SpeechModelUnavailable", cancellationToken).ConfigureAwait(false);
                return;
            }

            // Wake-word engine must actually be available and running — never pretend it works.
            if (!_options.WakeWord.Enabled)
            {
                UpdateStatuses(wakeWord: new EngineStatus("Wake Word", false, false, "Disabled", "Wake word is disabled in settings.", StatusSeverity.Warning));
                SetState(AssistantState.Error, "Wake word detection is disabled in settings. Use Push-to-Talk or enable wake word.");
                await _auditLogger.RecordAsync("START_LISTENING", SecurityDecision.Error, ActionOutcome.Unavailable, "WakeWordDisabled", cancellationToken).ConfigureAwait(false);
                return;
            }

            _sessionCts?.Dispose();
            _sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _reconnectAttempts = 0;

            try
            {
                await _wakeWordDetector.StartAsync(_sessionCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Wake-word detector failed to start.");
                UpdateStatuses(wakeWord: new EngineStatus("Wake Word", false, false, "Failed", _wakeWordDetector.StatusMessage, StatusSeverity.Error));
                SetState(AssistantState.Error, $"Wake-word engine failed to start: {_wakeWordDetector.StatusMessage}");
                await _auditLogger.RecordAsync("START_LISTENING", SecurityDecision.Error, ActionOutcome.Failed, "WakeWordStartFailed", CancellationToken.None).ConfigureAwait(false);
                CleanupSessionCts();
                return;
            }

            if (!_wakeWordDetector.IsRunning)
            {
                UpdateStatuses(wakeWord: new EngineStatus("Wake Word", _wakeWordDetector.IsAvailable, false, "Unavailable", _wakeWordDetector.StatusMessage, StatusSeverity.Error));
                SetState(AssistantState.Error, _wakeWordDetector.StatusMessage);
                await _auditLogger.RecordAsync("START_LISTENING", SecurityDecision.Error, ActionOutcome.Unavailable, "WakeWordUnavailable", CancellationToken.None).ConfigureAwait(false);
                CleanupSessionCts();
                return;
            }

            try
            {
                await _audioCapture.StartCaptureAsync(_options.Audio.DeviceIndex, _sessionCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Microphone capture failed to start.");
                await _wakeWordDetector.StopAsync(CancellationToken.None).ConfigureAwait(false);
                UpdateStatuses(mic: new EngineStatus("Microphone", false, false, "Error", "Failed to open microphone device.", StatusSeverity.Error));
                SetState(AssistantState.Error, "Could not start microphone capture. Check Windows microphone privacy permissions.");
                await _auditLogger.RecordAsync("START_LISTENING", SecurityDecision.Error, ActionOutcome.Failed, "MicrophoneOpenFailed", CancellationToken.None).ConfigureAwait(false);
                CleanupSessionCts();
                return;
            }

            StartListeningTimeoutMonitor(_sessionCts);

            RefreshMicrophoneStatus(isActive: true);
            UpdateStatuses(
                wakeWord: new EngineStatus("Wake Word", true, true, $"Listening for \"{_options.WakeWord.Phrase}\"", _wakeWordDetector.StatusMessage, StatusSeverity.Active),
                speech: new EngineStatus("Speech Recognition", true, false, "Standby (Offline)", _speechRecognition.StatusMessage, StatusSeverity.Inactive));

            SetState(AssistantState.ListeningForWakeWord, $"Listening locally for \"{_options.WakeWord.Phrase}\".");
            await _auditLogger.RecordAsync("START_LISTENING", SecurityDecision.Allowed, ActionOutcome.Succeeded, "None", CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopListeningAsync(string reason = "User requested stop.", CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopInternalAsync(AssistantState.Stopped, reason, cancelSpeech: false).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task EmergencyStopAsync()
    {
        _tts.CancelSpeech();
        _routingToCommandChannel = false;
        _commandAudioChannel?.Writer.TryComplete();

        // Cancel immediately without blocking on any active command first.
        try { _sessionCts?.Cancel(); } catch { /* ignore */ }

        await _lifecycleLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await StopInternalAsync(AssistantState.EmergencyStopped, "Emergency stop activated. Microphone is OFF.", cancelSpeech: true).ConfigureAwait(false);
            await _auditLogger.RecordAsync("EMERGENCY_STOP", SecurityDecision.Allowed, ActionOutcome.Succeeded, "None", CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task<CommandExecutionResult> ListenForSingleCommandAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        bool wasCapturing = _audioCapture.IsCapturing;
        if (!wasCapturing)
        {
            if (!_audioCapture.HasAvailableInputDevice())
            {
                RefreshMicrophoneStatus(isActive: false);
                SetState(AssistantState.Error, "No microphone device was detected.");
                await _auditLogger.RecordAsync("PUSH_TO_TALK", SecurityDecision.Error, ActionOutcome.Unavailable, "MicrophoneUnavailable", cancellationToken).ConfigureAwait(false);
                return new CommandExecutionResult(false, CommandId.Unknown, "No microphone device was detected.", false, SecurityDecision.Error, ActionOutcome.Unavailable, "MicrophoneUnavailable");
            }

            if (!_speechRecognition.IsAvailable)
            {
                await _speechRecognition.InitializeAsync(cancellationToken).ConfigureAwait(false);
            }

            if (!_speechRecognition.IsAvailable)
            {
                SetState(AssistantState.Error, _speechRecognition.StatusMessage);
                await _auditLogger.RecordAsync("PUSH_TO_TALK", SecurityDecision.Error, ActionOutcome.Unavailable, "SpeechModelUnavailable", cancellationToken).ConfigureAwait(false);
                return new CommandExecutionResult(false, CommandId.Unknown, _speechRecognition.StatusMessage, false, SecurityDecision.Error, ActionOutcome.Unavailable, "SpeechModelUnavailable");
            }

            await _audioCapture.StartCaptureAsync(_options.Audio.DeviceIndex, cancellationToken).ConfigureAwait(false);
            RefreshMicrophoneStatus(isActive: true);
        }

        try
        {
            return await CaptureRecognizeAndExecuteAsync(fromWakeWord: wasCapturing, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (!wasCapturing && _audioCapture.IsCapturing)
            {
                await _audioCapture.StopCaptureAsync(CancellationToken.None).ConfigureAwait(false);
                RefreshMicrophoneStatus(isActive: false);
                if (CurrentState is not AssistantState.EmergencyStopped and not AssistantState.Error)
                {
                    SetState(AssistantState.Stopped, LastAssistantResponse);
                }
            }
        }
    }

    public async Task<CommandExecutionResult> ExecuteCommandTextAsync(string inputText, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        SetState(AssistantState.Validating, "Validating command against security policy...");
        var parsed = _commandParser.Parse(inputText);
        UpdateLastRecognized(parsed.SafeDisplayLabel);

        SetState(AssistantState.Executing, "Processing command...");
        var result = await _commandExecutor.ExecuteAsync(parsed, cancellationToken).ConfigureAwait(false);

        SetLastResponse(result.SpokenMessage);

        if (_options.TextToSpeech.Enabled && _tts.IsAvailable && !string.IsNullOrWhiteSpace(result.SpokenMessage))
        {
            await SpeakSafelyAsync(result.SpokenMessage, cancellationToken).ConfigureAwait(false);
        }

        if (result.ShouldStopListening && IsListening)
        {
            await StopListeningAsync(result.SpokenMessage, CancellationToken.None).ConfigureAwait(false);
        }
        else if (IsListening && _wakeWordDetector.IsRunning)
        {
            SetState(AssistantState.ListeningForWakeWord, result.SpokenMessage);
        }
        else
        {
            SetState(AssistantState.Stopped, result.SpokenMessage);
        }

        return result;
    }

    private void OnAudioChunkAvailable(object? sender, AudioChunkEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (_routingToCommandChannel)
        {
            var channel = _commandAudioChannel;
            if (channel is not null && e.BytesRecorded > 0)
            {
                // Copy only the active bytes in-memory; never retained beyond recognition.
                byte[] copy = new byte[e.BytesRecorded];
                Buffer.BlockCopy(e.PcmData, 0, copy, 0, e.BytesRecorded);
                channel.Writer.TryWrite(copy);
            }

            return;
        }

        if (CurrentState == AssistantState.ListeningForWakeWord && _wakeWordDetector.IsRunning)
        {
            _wakeWordDetector.ProcessAudioChunk(e.PcmData, e.BytesRecorded);
        }
    }

    private void OnWakeWordDetected(object? sender, WakeWordDetectedEventArgs e)
    {
        if (_disposed || CurrentState != AssistantState.ListeningForWakeWord)
        {
            return;
        }

        var now = _clock.UtcNow;
        if ((now - _lastWakeDetectionUtc).TotalSeconds < _options.WakeWord.DebounceSeconds)
        {
            return;
        }

        _lastWakeDetectionUtc = now;
        var token = _sessionCts?.Token ?? CancellationToken.None;
        if (token.IsCancellationRequested)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await CaptureRecognizeAndExecuteAsync(fromWakeWord: true, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected on stop/emergency stop.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled error during wake-word command cycle.");
                await _auditLogger.RecordAsync("WAKEWORD_CYCLE", SecurityDecision.Error, ActionOutcome.Failed, "CommandCycleError", CancellationToken.None).ConfigureAwait(false);
            }
        }, CancellationToken.None);
    }

    private async Task<CommandExecutionResult> CaptureRecognizeAndExecuteAsync(bool fromWakeWord, CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _handlingCommandFlag, 1, 0) != 0)
        {
            return new CommandExecutionResult(false, CommandId.Unknown, "Already processing a command.", false, SecurityDecision.Invalid, ActionOutcome.Cancelled, "Busy");
        }

        try
        {
            SetState(AssistantState.WakeWordDetected, "Wake word detected.");
            await _soundPlayer.PlayActivationChimeAsync(cancellationToken).ConfigureAwait(false);

            if (fromWakeWord)
            {
                // Brief pause after the chime so speaker echo and the trailing wake syllable
                // do not leak into the command recognizer.
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                if (_wakeWordDetector.IsRunning)
                {
                    await _wakeWordDetector.ResetAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            _commandAudioChannel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(128)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false
            });

            _routingToCommandChannel = true;
            // Drain any stale audio queued during transition.
            while (_commandAudioChannel.Reader.TryRead(out _)) { }
            UpdateStatuses(speech: new EngineStatus("Speech Recognition", true, true, "Listening (Offline)", "Capturing single command locally.", StatusSeverity.Active));
            SetState(AssistantState.ListeningForCommand, "Listening for your command...");

            SpeechRecognitionResult recognition;
            try
            {
                recognition = await _speechRecognition.RecognizeSingleCommandAsync(
                    ReadNextCommandChunkAsync,
                    TimeSpan.FromSeconds(_options.SpeechRecognition.CommandTimeoutSeconds),
                    TimeSpan.FromMilliseconds(_options.Audio.SilenceDurationMs),
                    _options.Audio.SilenceRmsThreshold,
                    cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _routingToCommandChannel = false;
                _commandAudioChannel?.Writer.TryComplete();
                _commandAudioChannel = null;
                UpdateStatuses(speech: new EngineStatus("Speech Recognition", _speechRecognition.IsAvailable, false, _speechRecognition.IsAvailable ? "Ready (Offline)" : "Unavailable", _speechRecognition.StatusMessage, _speechRecognition.IsAvailable ? StatusSeverity.Inactive : StatusSeverity.Warning));
            }

            if (!recognition.Succeeded)
            {
                string errMsg = "Speech recognition failed. Returning to standby.";
                await _auditLogger.RecordAsync("SPEECH_RECOGNITION", SecurityDecision.Error, ActionOutcome.Failed, recognition.ErrorCategory ?? "RecognitionError", CancellationToken.None).ConfigureAwait(false);
                SetState(fromWakeWord && _audioCapture.IsCapturing ? AssistantState.ListeningForWakeWord : AssistantState.Error, errMsg);
                return new CommandExecutionResult(false, CommandId.Unknown, errMsg, false, SecurityDecision.Error, ActionOutcome.Failed, recognition.ErrorCategory ?? "RecognitionError");
            }

            if (string.IsNullOrWhiteSpace(recognition.Text))
            {
                UpdateLastRecognized("(No speech detected)");
                const string timeoutMsg = "I did not hear a command.";
                await _auditLogger.RecordAsync("NO_SPEECH", SecurityDecision.Invalid, ActionOutcome.Cancelled, "SilenceTimeout", CancellationToken.None).ConfigureAwait(false);
                SetState(fromWakeWord && _audioCapture.IsCapturing ? AssistantState.ListeningForWakeWord : AssistantState.Stopped, timeoutMsg);
                return new CommandExecutionResult(false, CommandId.Unknown, timeoutMsg, false, SecurityDecision.Invalid, ActionOutcome.Cancelled, "SilenceTimeout");
            }

            SetState(AssistantState.Validating, "Checking security permissions...");
            var parsed = _commandParser.Parse(recognition.Text);
            // In-memory UI feedback ONLY — never written to SQLite or log files.
            string heardDisplay = parsed.CommandId == CommandId.Unknown && !string.IsNullOrWhiteSpace(recognition.Text)
                ? $"Unrecognized: \"{recognition.Text.Trim()}\""
                : parsed.SafeDisplayLabel;
            UpdateLastRecognized(heardDisplay);

            SetState(AssistantState.Executing, "Executing approved action...");
            var execResult = await _commandExecutor.ExecuteAsync(parsed, cancellationToken).ConfigureAwait(false);
            SetLastResponse(execResult.SpokenMessage);

            if (_options.TextToSpeech.Enabled && _tts.IsAvailable && !string.IsNullOrWhiteSpace(execResult.SpokenMessage))
            {
                await SpeakSafelyAsync(execResult.SpokenMessage, cancellationToken).ConfigureAwait(false);
            }

            if (execResult.ShouldStopListening)
            {
                await StopListeningAsync(execResult.SpokenMessage, CancellationToken.None).ConfigureAwait(false);
            }
            else if (fromWakeWord && _audioCapture.IsCapturing && _wakeWordDetector.IsRunning && !cancellationToken.IsCancellationRequested)
            {
                await _wakeWordDetector.ResetAsync(cancellationToken).ConfigureAwait(false);
                SetState(AssistantState.ListeningForWakeWord, execResult.SpokenMessage);
            }
            else if (!cancellationToken.IsCancellationRequested)
            {
                SetState(AssistantState.Stopped, execResult.SpokenMessage);
            }

            return execResult;
        }
        catch (OperationCanceledException)
        {
            await _auditLogger.RecordAsync("COMMAND_CANCELLED", SecurityDecision.Invalid, ActionOutcome.Cancelled, "Cancelled", CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        finally
        {
            Interlocked.Exchange(ref _handlingCommandFlag, 0);
        }
    }

    private async Task<byte[]?> ReadNextCommandChunkAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var channel = _commandAudioChannel;
        if (channel is null)
        {
            return null;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            if (await channel.Reader.WaitToReadAsync(timeoutCts.Token).ConfigureAwait(false) &&
                channel.Reader.TryRead(out byte[]? chunk))
            {
                return chunk;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        return null;
    }

    private void OnAudioCaptureError(object? sender, AudioCaptureErrorEventArgs e)
    {
        _logger.LogWarning("Audio capture error ({Category}): {Message}", e.ErrorCategory, e.Message);

        _ = Task.Run(async () =>
        {
            await _auditLogger.RecordAsync("MICROPHONE_ERROR", SecurityDecision.Error, ActionOutcome.Failed, e.ErrorCategory, CancellationToken.None).ConfigureAwait(false);

            if (e.IsRecoverable && _sessionCts is not null && !_sessionCts.IsCancellationRequested &&
                _reconnectAttempts < _options.Audio.MaxReconnectAttempts)
            {
                _reconnectAttempts++;
                SetState(AssistantState.Starting, $"Microphone interrupted. Reconnecting ({_reconnectAttempts}/{_options.Audio.MaxReconnectAttempts})...");
                try
                {
                    await Task.Delay(_options.Audio.ReconnectDelayMs, _sessionCts.Token).ConfigureAwait(false);
                    if (_audioCapture.HasAvailableInputDevice())
                    {
                        await _audioCapture.StartCaptureAsync(_options.Audio.DeviceIndex, _sessionCts.Token).ConfigureAwait(false);
                        RefreshMicrophoneStatus(isActive: true);
                        SetState(AssistantState.ListeningForWakeWord, $"Microphone restored. Listening for \"{_options.WakeWord.Phrase}\".");
                        return;
                    }
                }
                catch
                {
                    // Fall through to safe stop.
                }
            }

            UpdateStatuses(mic: new EngineStatus("Microphone", false, false, "Error", e.Message, StatusSeverity.Error));
            await StopListeningAsync($"Microphone stopped due to error: {e.Message}", CancellationToken.None).ConfigureAwait(false);
            SetState(AssistantState.Error, $"Microphone error: {e.Message}");
        });
    }

    private void OnWakeWordStatusChanged(object? sender, WakeWordStatusEventArgs e)
    {
        var severity = e.IsRunning
            ? StatusSeverity.Active
            : e.IsAvailable
                ? StatusSeverity.Inactive
                : StatusSeverity.Error;

        string label = e.IsRunning
            ? $"Listening for \"{_options.WakeWord.Phrase}\""
            : e.IsAvailable ? "Standby" : "Unavailable";

        UpdateStatuses(wakeWord: new EngineStatus("Wake Word", e.IsAvailable, e.IsRunning, label, e.Message, severity));
        RaiseStateChanged();

        if (!e.IsRunning && !string.IsNullOrEmpty(e.ErrorCategory) && CurrentState == AssistantState.ListeningForWakeWord)
        {
            _ = Task.Run(async () =>
            {
                await _auditLogger.RecordAsync("WAKEWORD_ERROR", SecurityDecision.Error, ActionOutcome.Failed, e.ErrorCategory, CancellationToken.None).ConfigureAwait(false);
                await StopListeningAsync($"Wake-word engine stopped: {e.Message}", CancellationToken.None).ConfigureAwait(false);
                SetState(AssistantState.Error, $"Wake-word engine stopped: {e.Message}");
            });
        }
    }

    private void StartListeningTimeoutMonitor(CancellationTokenSource sessionCts)
    {
        var timeout = TimeSpan.FromSeconds(_options.SpeechRecognition.ListeningTimeoutSeconds);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(timeout, sessionCts.Token).ConfigureAwait(false);
                if (!sessionCts.IsCancellationRequested && IsListening)
                {
                    await StopListeningAsync($"Listening timeout reached ({_options.SpeechRecognition.ListeningTimeoutSeconds}s). Microphone stopped for privacy.", CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Normal cancellation.
            }
        });
    }

    private async Task SpeakSafelyAsync(string text, CancellationToken cancellationToken)
    {
        try
        {
            var prevState = CurrentState;
            SetState(AssistantState.Speaking, text);
            UpdateStatuses(tts: new EngineStatus("Text-to-Speech", _tts.IsAvailable, true, "Speaking (Local)", _tts.StatusMessage, StatusSeverity.Active));
            await _tts.SpeakAsync(text, cancellationToken).ConfigureAwait(false);
            UpdateStatuses(tts: new EngineStatus("Text-to-Speech", _tts.IsAvailable, false, "Ready (Local SAPI)", _tts.StatusMessage, StatusSeverity.Inactive));
            if (CurrentState == AssistantState.Speaking)
            {
                SetState(prevState, text);
            }
        }
        catch (OperationCanceledException)
        {
            UpdateStatuses(tts: new EngineStatus("Text-to-Speech", _tts.IsAvailable, false, "Ready (Local SAPI)", _tts.StatusMessage, StatusSeverity.Inactive));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Local TTS playback failed.");
            UpdateStatuses(tts: new EngineStatus("Text-to-Speech", false, false, "Error", "Local speech synthesis failed.", StatusSeverity.Warning));
        }
    }

    private async Task StopInternalAsync(AssistantState targetState, string reason, bool cancelSpeech)
    {
        _routingToCommandChannel = false;
        _commandAudioChannel?.Writer.TryComplete();
        _commandAudioChannel = null;

        if (cancelSpeech)
        {
            _tts.CancelSpeech();
        }

        try { _sessionCts?.Cancel(); } catch { /* ignore */ }

        try
        {
            await _audioCapture.StopCaptureAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error stopping audio capture.");
        }

        try
        {
            await _wakeWordDetector.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error stopping wake-word detector.");
        }

        CleanupSessionCts();

        RefreshMicrophoneStatus(isActive: false);
        UpdateStatuses(
            wakeWord: new EngineStatus(
                "Wake Word",
                _wakeWordDetector.IsAvailable,
                false,
                _wakeWordDetector.IsAvailable ? "Inactive" : "Unavailable",
                _wakeWordDetector.StatusMessage,
                _wakeWordDetector.IsAvailable ? StatusSeverity.Inactive : StatusSeverity.Warning),
            speech: new EngineStatus(
                "Speech Recognition",
                _speechRecognition.IsAvailable,
                false,
                _speechRecognition.IsAvailable ? "Inactive" : "Model Missing",
                _speechRecognition.StatusMessage,
                _speechRecognition.IsAvailable ? StatusSeverity.Inactive : StatusSeverity.Warning));

        SetState(targetState, reason);
    }

    private void RefreshMicrophoneStatus(bool isActive)
    {
        bool hasDevice = _audioCapture.HasAvailableInputDevice();
        var severity = isActive ? StatusSeverity.Active : hasDevice ? StatusSeverity.Inactive : StatusSeverity.Warning;
        string label = isActive ? "ACTIVE (Local Only)" : hasDevice ? "OFF (Privacy Standby)" : "No Device Found";
        string detail = isActive
            ? "Capturing 16 kHz mono PCM in memory only. No recordings stored."
            : hasDevice
                ? "Microphone is completely inactive until you press Start Listening."
                : "Connect a microphone to enable voice input.";

        UpdateStatuses(mic: new EngineStatus("Microphone", hasDevice, isActive, label, detail, severity));
    }

    private void SetState(AssistantState state, string responseMessage)
    {
        lock (_stateLock)
        {
            _currentState = state;
            _lastAssistantResponse = responseMessage;
        }

        RaiseStateChanged();
    }

    private void UpdateLastRecognized(string display)
    {
        lock (_stateLock)
        {
            _lastRecognizedDisplay = display;
        }

        RaiseStateChanged();
    }

    private void SetLastResponse(string message)
    {
        lock (_stateLock)
        {
            _lastAssistantResponse = message;
        }

        RaiseStateChanged();
    }

    private void UpdateStatuses(
        EngineStatus? mic = null,
        EngineStatus? wakeWord = null,
        EngineStatus? speech = null,
        EngineStatus? tts = null)
    {
        lock (_stateLock)
        {
            if (mic is not null) _microphoneStatus = mic;
            if (wakeWord is not null) _wakeWordStatus = wakeWord;
            if (speech is not null) _speechStatus = speech;
            if (tts is not null) _ttsStatus = tts;
        }
    }

    private void CleanupSessionCts()
    {
        _sessionCts?.Dispose();
        _sessionCts = null;
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _audioCapture.AudioChunkAvailable -= OnAudioChunkAvailable;
        _audioCapture.CaptureError -= OnAudioCaptureError;
        _wakeWordDetector.WakeWordDetected -= OnWakeWordDetected;
        _wakeWordDetector.StatusChanged -= OnWakeWordStatusChanged;

        await StopInternalAsync(AssistantState.Stopped, "Application shutting down.", cancelSpeech: true).ConfigureAwait(false);
        _lifecycleLock.Dispose();
    }
}
