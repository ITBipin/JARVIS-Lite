using System.Text.Json;
using System.Threading.Channels;
using JarvisLite.Core.Interfaces;
using JarvisLite.Core.Models;
using JarvisLite.Infrastructure.Windows;
using Microsoft.Extensions.Logging;
using Vosk;

namespace JarvisLite.Infrastructure.WakeWord;

/// <summary>
/// Local offline wake-word detector powered by Vosk with a tightly constrained grammar
/// so custom phrases like "Hey Bipin" work immediately on CPU without requiring a custom
/// pretrained openWakeWord ONNX file. Zero network access, zero disk recordings.
/// </summary>
public sealed class VoskWakeWordDetector : IWakeWordDetector
{
    private readonly WakeWordOptions _wakeOptions;
    private readonly SpeechRecognitionOptions _speechOptions;
    private readonly AudioOptions _audioOptions;
    private readonly IClock _clock;
    private readonly ILogger<VoskWakeWordDetector> _logger;
    private readonly string _baseDirectory;

    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly Channel<byte[]> _audioChannel = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

    private Model? _model;
    private VoskRecognizer? _recognizer;
    private CancellationTokenSource? _workerCts;
    private Task? _workerTask;
    private volatile bool _isRunning;
    private volatile bool _resetRequested;
    private DateTimeOffset _lastDetectionUtc = DateTimeOffset.MinValue;
    private bool _disposed;

    // Exact restricted grammar phrases verified against vosk-model-small-en-us-0.15 vocabulary.
    // "bipin" is natively present in the model dictionary.
    private static readonly string[] BipinGrammar =
    [
        "hey bipin",
        "hi bipin",
        "hey be pin",
        "bipin",
        "[unk]"
    ];

    private static readonly string[] BipinMatchPhrases =
    [
        "hey bipin",
        "hi bipin",
        "hey be pin"
    ];

    public VoskWakeWordDetector(
        WakeWordOptions wakeOptions,
        SpeechRecognitionOptions speechOptions,
        AudioOptions audioOptions,
        IClock clock,
        ILogger<VoskWakeWordDetector> logger,
        string? baseDirectory = null)
    {
        _wakeOptions = wakeOptions ?? throw new ArgumentNullException(nameof(wakeOptions));
        _speechOptions = speechOptions ?? throw new ArgumentNullException(nameof(speechOptions));
        _audioOptions = audioOptions ?? throw new ArgumentNullException(nameof(audioOptions));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _baseDirectory = baseDirectory ?? AppContext.BaseDirectory;

        RefreshAvailability();
    }

    public bool IsAvailable { get; private set; }

    public bool IsRunning => _isRunning;

    public string StatusMessage { get; private set; } = "Not initialized";

    public event EventHandler<WakeWordDetectedEventArgs>? WakeWordDetected;

    public event EventHandler<WakeWordStatusEventArgs>? StatusChanged;

    public void RefreshAvailability()
    {
        if (!_wakeOptions.Enabled)
        {
            IsAvailable = false;
            StatusMessage = "Wake word detection is disabled in configuration.";
            return;
        }

        string modelPath = ModelAvailabilityChecker.ResolvePath(_speechOptions.ModelPath, _baseDirectory);
        if (!ModelAvailabilityChecker.LooksLikeValidVoskModelDirectory(modelPath))
        {
            IsAvailable = false;
            StatusMessage = $"Vosk model not found at '{modelPath}'. See models/README.md.";
            return;
        }

        IsAvailable = true;
        StatusMessage = $"Ready (local Vosk wake word: \"{_wakeOptions.Phrase}\").";
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_isRunning)
            {
                return;
            }

            RefreshAvailability();
            if (!IsAvailable)
            {
                RaiseStatus(false, false, StatusMessage, "WakeWordUnavailable");
                return;
            }

            string modelPath = ModelAvailabilityChecker.ResolvePath(_speechOptions.ModelPath, _baseDirectory);
            try
            {
                Vosk.Vosk.SetLogLevel(-1);
                _model ??= new Model(modelPath);

                string[] grammar = BuildGrammarForPhrase(_wakeOptions.Phrase);
                string grammarJson = JsonSerializer.Serialize(grammar);

                _recognizer?.Dispose();
                _recognizer = new VoskRecognizer(_model, _audioOptions.SampleRate, grammarJson);
                _recognizer.SetMaxAlternatives(0);
                _recognizer.SetWords(true);
            }
            catch (Exception ex)
            {
                StatusMessage = $"Failed to initialize Vosk wake-word detector: {ex.Message}";
                _logger.LogError(ex, "Failed to start VoskWakeWordDetector for phrase '{Phrase}'.", _wakeOptions.Phrase);
                RaiseStatus(false, false, StatusMessage, "WakeWordInitFailed");
                return;
            }

            while (_audioChannel.Reader.TryRead(out _)) { }
            _resetRequested = false;
            _workerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _isRunning = true;
            _workerTask = Task.Run(() => DetectionLoopAsync(_workerCts.Token), CancellationToken.None);

            StatusMessage = $"Active (local Vosk: \"{_wakeOptions.Phrase}\").";
            RaiseStatus(true, true, StatusMessage);
            _logger.LogInformation("Local Vosk wake-word detector started for phrase '{Phrase}'.", _wakeOptions.Phrase);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _isRunning = false;
            _workerCts?.Cancel();

            if (_workerTask is not null)
            {
                try { await _workerTask.ConfigureAwait(false); } catch { /* ignore */ }
                _workerTask = null;
            }

            _workerCts?.Dispose();
            _workerCts = null;

            _recognizer?.Dispose();
            _recognizer = null;

            RefreshAvailability();
            RaiseStatus(false, IsAvailable, StatusMessage);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public Task ResetAsync(CancellationToken cancellationToken = default)
    {
        _resetRequested = true;
        while (_audioChannel.Reader.TryRead(out _)) { }
        return Task.CompletedTask;
    }

    public void ProcessAudioChunk(byte[] pcmData, int bytesRecorded)
    {
        if (!_isRunning || bytesRecorded <= 0 || bytesRecorded > pcmData.Length)
        {
            return;
        }

        byte[] copy = new byte[bytesRecorded];
        Buffer.BlockCopy(pcmData, 0, copy, 0, bytesRecorded);
        _audioChannel.Writer.TryWrite(copy);
    }

    private async Task DetectionLoopAsync(CancellationToken cancellationToken)
    {
        string[] matches = BuildMatchPhrases(_wakeOptions.Phrase);

        try
        {
            while (!cancellationToken.IsCancellationRequested && _isRunning)
            {
                if (!await _audioChannel.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }

                while (_audioChannel.Reader.TryRead(out byte[]? chunk))
                {
                    if (cancellationToken.IsCancellationRequested || !_isRunning)
                    {
                        break;
                    }

                    var rec = _recognizer;
                    if (rec is null)
                    {
                        break;
                    }

                    if (_resetRequested)
                    {
                        _resetRequested = false;
                        rec.Reset();
                    }

                    bool isFinal = rec.AcceptWaveform(chunk, chunk.Length);
                    string json = isFinal ? rec.Result() : rec.PartialResult();
                    string text = ExtractField(json, isFinal ? "text" : "partial");

                    if (!string.IsNullOrWhiteSpace(text) && MatchesWakePhrase(text, matches))
                    {
                        var now = _clock.UtcNow;
                        if ((now - _lastDetectionUtc).TotalSeconds >= Math.Max(0.5, _wakeOptions.DebounceSeconds))
                        {
                            _lastDetectionUtc = now;
                            rec.Reset();
                            while (_audioChannel.Reader.TryRead(out _)) { }

                            _logger.LogInformation("Local wake-word phrase '{Phrase}' detected.", _wakeOptions.Phrase);
                            WakeWordDetected?.Invoke(this, new WakeWordDetectedEventArgs(_wakeOptions.Phrase, 0.95, now));
                            break;
                        }
                    }

                    if (isFinal)
                    {
                        rec.Reset();
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on stop.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Vosk wake-word detection loop failed.");
            _isRunning = false;
            StatusMessage = "Wake-word detector encountered an error.";
            RaiseStatus(false, IsAvailable, StatusMessage, "VoskWakeWordError");
        }
    }

    private static string[] BuildGrammarForPhrase(string phrase)
    {
        string normalized = phrase.Trim().ToLowerInvariant();
        if (normalized.Contains("bipin", StringComparison.Ordinal))
        {
            return BipinGrammar;
        }

        string[] words = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var list = new List<string> { normalized };
        if (words.Length > 1)
        {
            list.Add(words[^1]);
        }
        list.Add("[unk]");
        return [.. list];
    }

    private static string[] BuildMatchPhrases(string phrase)
    {
        string normalized = phrase.Trim().ToLowerInvariant();
        return normalized.Contains("bipin", StringComparison.Ordinal)
            ? BipinMatchPhrases
            : [normalized];
    }

    private static bool MatchesWakePhrase(string decodedText, string[] allowedMatches)
    {
        string cleaned = decodedText.Trim().ToLowerInvariant();
        if (cleaned == "[unk]")
        {
            return false;
        }

        foreach (string match in allowedMatches)
        {
            if (cleaned.Contains(match, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string ExtractField(string json, string propertyName)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return string.Empty;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty(propertyName, out var prop))
            {
                return prop.GetString()?.Trim() ?? string.Empty;
            }
        }
        catch (JsonException)
        {
            // Ignore malformed JSON.
        }

        return string.Empty;
    }

    private void RaiseStatus(bool isRunning, bool isAvailable, string message, string? errorCategory = null) =>
        StatusChanged?.Invoke(this, new WakeWordStatusEventArgs(isRunning, isAvailable, message, errorCategory));

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await StopAsync().ConfigureAwait(false);
        _model?.Dispose();
        _model = null;
        _lifecycleLock.Dispose();
    }
}
