using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using JarvisLite.Core.Commands;
using JarvisLite.Core.Interfaces;
using JarvisLite.Core.Models;
using JarvisLite.Infrastructure.Windows;
using Microsoft.Extensions.Logging;
using Vosk;

namespace JarvisLite.Infrastructure.SpeechRecognition;

/// <summary>
/// Local offline speech-to-text using Vosk with dual English + Hindi ("Auto") support.
/// Uses direct UTF-8 P/Invoke against libvosk.dll so Devanagari (Hindi) grammars and results
/// are NEVER corrupted by Windows-1252 ANSI marshaling.
/// Never sends audio over the network and never stores audio or transcripts on disk.
/// </summary>
public sealed class VoskSpeechRecognitionService : ISpeechRecognitionService
{
    private readonly SpeechRecognitionOptions _options;
    private readonly AudioOptions _audioOptions;
    private readonly ICommandParser _commandParser;
    private readonly string _baseDirectory;
    private readonly ILogger<VoskSpeechRecognitionService> _logger;
    private readonly object _modelLock = new();

    private Model? _englishModel;
    private Model? _hindiModel;
    private bool _disposed;

    private static readonly JsonSerializerOptions UnescapedJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly string[] HinglishWords =
        ["kholo", "khol", "karo", "chalu", "kya", "hua", "batao", "samay", "kitne", "baje", "kitna", "baja", "aaj", "tarikh", "kaun", "din", "sunna", "band", "ruk", "jao", "chup", "alvida", "so", "vscode"];

    private static readonly FieldInfo? ModelHandleField =
        typeof(Model).GetField("handle", BindingFlags.NonPublic | BindingFlags.Instance);

    public VoskSpeechRecognitionService(
        SpeechRecognitionOptions options,
        AudioOptions audioOptions,
        ICommandParser commandParser,
        ILogger<VoskSpeechRecognitionService> logger,
        string? baseDirectory = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _audioOptions = audioOptions ?? throw new ArgumentNullException(nameof(audioOptions));
        _commandParser = commandParser ?? throw new ArgumentNullException(nameof(commandParser));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _baseDirectory = baseDirectory ?? AppContext.BaseDirectory;
    }

    public bool IsAvailable { get; private set; }

    public bool IsHindiAvailable { get; private set; }

    public string StatusMessage { get; private set; } = "Not initialized";

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_modelLock)
        {
            Vosk.Vosk.SetLogLevel(-1);

            string enPath = ModelAvailabilityChecker.ResolvePath(_options.ModelPath, _baseDirectory);
            if (_englishModel is null && ModelAvailabilityChecker.LooksLikeValidVoskModelDirectory(enPath))
            {
                try
                {
                    _englishModel = new Model(enPath);
                    _logger.LogInformation("Loaded local Vosk English model from '{Path}'.", enPath);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to initialize Vosk English model from '{Path}'.", enPath);
                }
            }

            string hiPath = ModelAvailabilityChecker.ResolvePath(_options.HindiModelPath, _baseDirectory);
            if (_hindiModel is null && ModelAvailabilityChecker.LooksLikeValidVoskModelDirectory(hiPath))
            {
                try
                {
                    _hindiModel = new Model(hiPath);
                    _logger.LogInformation("Loaded local Vosk Hindi model from '{Path}'.", hiPath);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to initialize Vosk Hindi model from '{Path}'.", hiPath);
                }
            }

            IsHindiAvailable = _hindiModel is not null;
            string mode = NormalizeMode(_options.LanguageMode);

            if (mode == "Hindi")
            {
                IsAvailable = _hindiModel is not null;
                StatusMessage = IsAvailable
                    ? $"Ready (Hindi Vosk UTF-8: {Path.GetFileName(hiPath)})."
                    : $"Hindi Vosk model not found at '{hiPath}'. See models/README.md.";
            }
            else if (mode == "English")
            {
                IsAvailable = _englishModel is not null;
                StatusMessage = IsAvailable
                    ? $"Ready (English Vosk: {Path.GetFileName(enPath)})."
                    : $"English Vosk model not found at '{enPath}'. See models/README.md.";
            }
            else
            {
                IsAvailable = _englishModel is not null || _hindiModel is not null;
                StatusMessage = (_englishModel is not null, _hindiModel is not null) switch
                {
                    (true, true) => "Ready (Auto: English + Hindi UTF-8 offline).",
                    (true, false) => "Ready (English only — Hindi model missing).",
                    (false, true) => "Ready (Hindi only — English model missing).",
                    _ => $"No Vosk model found. Install English/Hindi models in '{enPath}' / '{hiPath}'."
                };
            }
        }

        return Task.CompletedTask;
    }

    public async Task<SpeechRecognitionResult> RecognizeSingleCommandAsync(
        Func<TimeSpan, CancellationToken, Task<byte[]?>> readNextAudioChunk,
        TimeSpan commandTimeout,
        TimeSpan silenceDuration,
        double silenceRmsThreshold,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        Model? enModel;
        Model? hiModel;
        lock (_modelLock)
        {
            string mode = NormalizeMode(_options.LanguageMode);
            enModel = mode is "Auto" or "English" ? _englishModel : null;
            hiModel = mode is "Auto" or "Hindi" ? _hindiModel : null;
        }

        if (enModel is null && hiModel is null)
        {
            return SpeechRecognitionResult.Failure("ModelUnavailable", StatusMessage);
        }

        NativeUtf8VoskRecognizer? enRecognizer = null;
        NativeUtf8VoskRecognizer? hiRecognizer = null;
        try
        {
            if (enModel is not null)
            {
                enRecognizer = CreateUtf8Recognizer(enModel, isHindi: false);
            }

            if (hiModel is not null)
            {
                hiRecognizer = CreateUtf8Recognizer(hiModel, isHindi: true);
            }

            string enUtterance = string.Empty;
            double enConfidence = 0.0;
            bool enDone = enRecognizer is null;

            string hiUtterance = string.Empty;
            double hiConfidence = 0.0;
            bool hiDone = hiRecognizer is null;

            var deadline = DateTimeOffset.UtcNow + commandTimeout;
            bool speechDetected = false;
            DateTimeOffset? lastVoiceActivityUtc = null;

            while (DateTimeOffset.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
            {
                if (enDone && hiDone)
                {
                    break;
                }

                // If one recognizer already matched an exact allowlisted command, don't wait for the other to time out!
                if (enDone && !string.IsNullOrWhiteSpace(enUtterance) && CommandCatalog.IsAllowedCommandId(_commandParser.Parse(enUtterance).CommandId))
                {
                    break;
                }
                if (hiDone && !string.IsNullOrWhiteSpace(hiUtterance) && CommandCatalog.IsAllowedCommandId(_commandParser.Parse(hiUtterance).CommandId))
                {
                    break;
                }

                var remaining = deadline - DateTimeOffset.UtcNow;
                var waitTime = remaining < TimeSpan.FromMilliseconds(200) ? remaining : TimeSpan.FromMilliseconds(200);
                if (waitTime <= TimeSpan.Zero)
                {
                    break;
                }

                byte[]? chunk = await readNextAudioChunk(waitTime, cancellationToken).ConfigureAwait(false);
                if (chunk is null || chunk.Length == 0)
                {
                    if (speechDetected && lastVoiceActivityUtc.HasValue &&
                        DateTimeOffset.UtcNow - lastVoiceActivityUtc.Value >= silenceDuration)
                    {
                        break;
                    }

                    continue;
                }

                double rms = ComputeRms(chunk);
                if (rms >= silenceRmsThreshold)
                {
                    speechDetected = true;
                    lastVoiceActivityUtc = DateTimeOffset.UtcNow;
                }

                if (enRecognizer is not null && !enDone && enRecognizer.AcceptWaveform(chunk, chunk.Length))
                {
                    var (text, conf) = ExtractTextAndConfidence(enRecognizer.ResultUtf8());
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        enUtterance = text;
                        enConfidence = conf;
                        enDone = true;
                    }
                }

                if (hiRecognizer is not null && !hiDone && hiRecognizer.AcceptWaveform(chunk, chunk.Length))
                {
                    var (text, conf) = ExtractTextAndConfidence(hiRecognizer.ResultUtf8());
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        hiUtterance = text;
                        hiConfidence = conf;
                        hiDone = true;
                    }
                }

                if (speechDetected && lastVoiceActivityUtc.HasValue &&
                    DateTimeOffset.UtcNow - lastVoiceActivityUtc.Value >= silenceDuration)
                {
                    break;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (enRecognizer is not null && !enDone)
            {
                (enUtterance, enConfidence) = ExtractTextAndConfidence(enRecognizer.FinalResultUtf8());
            }

            if (hiRecognizer is not null && !hiDone)
            {
                (hiUtterance, hiConfidence) = ExtractTextAndConfidence(hiRecognizer.FinalResultUtf8());
            }

            string best = ChooseBestTranscript(enUtterance, enConfidence, hiUtterance, hiConfidence);
            return string.IsNullOrWhiteSpace(best)
                ? SpeechRecognitionResult.Empty()
                : SpeechRecognitionResult.Success(best, isFinal: true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Local Vosk recognition failed.");
            return SpeechRecognitionResult.Failure("VoskRecognitionError", "Speech recognition encountered an internal error.");
        }
        finally
        {
            enRecognizer?.Dispose();
            hiRecognizer?.Dispose();
        }
    }

    private string ChooseBestTranscript(string enText, double enConf, string hiText, double hiConf)
    {
        bool hasEn = !string.IsNullOrWhiteSpace(enText);
        bool hasHi = !string.IsNullOrWhiteSpace(hiText);

        if (!hasEn && !hasHi) return string.Empty;
        if (hasEn && !hasHi) return enText;
        if (hasHi && !hasEn) return hiText;

        var enParsed = _commandParser.Parse(enText);
        var hiParsed = _commandParser.Parse(hiText);

        bool enAllowed = CommandCatalog.IsAllowedCommandId(enParsed.CommandId);
        bool hiAllowed = CommandCatalog.IsAllowedCommandId(hiParsed.CommandId);

        if (enAllowed && !hiAllowed) return enText;
        if (hiAllowed && !enAllowed) return hiText;

        if (enParsed.IsBlockedPattern && !hiParsed.IsBlockedPattern) return enText;
        if (hiParsed.IsBlockedPattern && !enParsed.IsBlockedPattern) return hiText;

        return hiConf > enConf ? hiText : enText;
    }

    private NativeUtf8VoskRecognizer CreateUtf8Recognizer(Model model, bool isHindi)
    {
        var hr = (HandleRef)ModelHandleField!.GetValue(model)!;
        string? grammarJson = null;

        if (_options.UseRestrictedGrammar)
        {
            var phrases = CommandCatalog.GetAllAcceptedPhrases()
                .Where(p => isHindi ? ContainsDevanagari(p) : (!ContainsDevanagari(p) && !ContainsHinglishToken(p)))
                .ToList();
            phrases.Add("[unk]");
            grammarJson = JsonSerializer.Serialize(phrases, UnescapedJsonOptions);
        }

        return new NativeUtf8VoskRecognizer(hr.Handle, _audioOptions.SampleRate, grammarJson);
    }

    private static bool ContainsHinglishToken(string phrase)
    {
        foreach (string word in phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (HinglishWords.Contains(word, StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsDevanagari(string text)
    {
        foreach (char c in text)
        {
            if (c is >= '\u0900' and <= '\u097F')
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizeMode(string? mode) => mode?.Trim() switch
    {
        var m when string.Equals(m, "Hindi", StringComparison.OrdinalIgnoreCase) => "Hindi",
        var m when string.Equals(m, "English", StringComparison.OrdinalIgnoreCase) => "English",
        _ => "Auto"
    };

    private static (string Text, double AvgConfidence) ExtractTextAndConfidence(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return (string.Empty, 0.0);
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string text = root.TryGetProperty("text", out var textProp)
                ? textProp.GetString()?.Trim() ?? string.Empty
                : string.Empty;

            if (text == "[unk]" || string.IsNullOrWhiteSpace(text))
            {
                return (string.Empty, 0.0);
            }

            double sum = 0.0;
            int count = 0;
            if (root.TryGetProperty("result", out var wordsProp) && wordsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var w in wordsProp.EnumerateArray())
                {
                    if (w.TryGetProperty("conf", out var confProp) && confProp.TryGetDouble(out double c))
                    {
                        sum += c;
                        count++;
                    }
                }
            }

            return (text, count > 0 ? sum / count : 0.5);
        }
        catch (JsonException)
        {
            return (string.Empty, 0.0);
        }
    }

    private static double ComputeRms(byte[] pcmData)
    {
        int sampleCount = pcmData.Length / 2;
        if (sampleCount <= 0)
        {
            return 0.0;
        }

        double sum = 0.0;
        for (int i = 0; i + 1 < pcmData.Length; i += 2)
        {
            short sample = (short)(pcmData[i] | (pcmData[i + 1] << 8));
            double norm = sample / 32768.0;
            sum += norm * norm;
        }

        return Math.Sqrt(sum / sampleCount);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_modelLock)
        {
            _englishModel?.Dispose();
            _englishModel = null;
            _hindiModel?.Dispose();
            _hindiModel = null;
            IsAvailable = false;
            IsHindiAvailable = false;
        }
    }

    private sealed class NativeUtf8VoskRecognizer : IDisposable
    {
        private IntPtr _handle;

        public NativeUtf8VoskRecognizer(IntPtr modelHandle, float sampleRate, string? grammarJson)
        {
            if (!string.IsNullOrWhiteSpace(grammarJson))
            {
                byte[] utf8NullTerminated = Encoding.UTF8.GetBytes(grammarJson + "\0");
                _handle = vosk_recognizer_new_grm(modelHandle, sampleRate, utf8NullTerminated);
            }
            else
            {
                _handle = vosk_recognizer_new(modelHandle, sampleRate);
            }

            if (_handle == IntPtr.Zero)
            {
                throw new InvalidOperationException("libvosk failed to create recognizer.");
            }

            vosk_recognizer_set_max_alternatives(_handle, 0);
            vosk_recognizer_set_words(_handle, 1);
        }

        public bool AcceptWaveform(byte[] data, int length) =>
            _handle != IntPtr.Zero && vosk_recognizer_accept_waveform(_handle, data, length) != 0;

        public string ResultUtf8() =>
            _handle == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUTF8(vosk_recognizer_result(_handle)) ?? string.Empty;

        public string FinalResultUtf8() =>
            _handle == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUTF8(vosk_recognizer_final_result(_handle)) ?? string.Empty;

        public void Dispose()
        {
            if (_handle != IntPtr.Zero)
            {
                vosk_recognizer_free(_handle);
                _handle = IntPtr.Zero;
            }
        }

        [DllImport("libvosk", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr vosk_recognizer_new(IntPtr model, float sample_rate);

        [DllImport("libvosk", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr vosk_recognizer_new_grm(IntPtr model, float sample_rate, byte[] grammar);

        [DllImport("libvosk", CallingConvention = CallingConvention.Cdecl)]
        private static extern void vosk_recognizer_set_max_alternatives(IntPtr recognizer, int max_alternatives);

        [DllImport("libvosk", CallingConvention = CallingConvention.Cdecl)]
        private static extern void vosk_recognizer_set_words(IntPtr recognizer, int words);

        [DllImport("libvosk", CallingConvention = CallingConvention.Cdecl)]
        private static extern int vosk_recognizer_accept_waveform(IntPtr recognizer, byte[] data, int length);

        [DllImport("libvosk", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr vosk_recognizer_result(IntPtr recognizer);

        [DllImport("libvosk", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr vosk_recognizer_final_result(IntPtr recognizer);

        [DllImport("libvosk", CallingConvention = CallingConvention.Cdecl)]
        private static extern void vosk_recognizer_free(IntPtr recognizer);
    }
}
