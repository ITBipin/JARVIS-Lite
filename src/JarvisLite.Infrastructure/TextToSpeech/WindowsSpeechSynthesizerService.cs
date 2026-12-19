using System.Speech.Synthesis;
using JarvisLite.Core.Interfaces;
using JarvisLite.Core.Models;
using Microsoft.Extensions.Logging;

namespace JarvisLite.Infrastructure.TextToSpeech;

/// <summary>
/// Offline Windows text-to-speech using local SAPI5 voices via System.Speech.
/// Zero cloud services, zero network traffic.
/// </summary>
public sealed class WindowsSpeechSynthesizerService : ITextToSpeechService
{
    private readonly TextToSpeechOptions _options;
    private readonly ILogger<WindowsSpeechSynthesizerService> _logger;
    private readonly SemaphoreSlim _speakLock = new(1, 1);

    private SpeechSynthesizer? _synthesizer;
    private bool _disposed;

    public WindowsSpeechSynthesizerService(
        TextToSpeechOptions options,
        ILogger<WindowsSpeechSynthesizerService> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        InitializeSynthesizer();
    }

    public bool IsAvailable { get; private set; }

    public string StatusMessage { get; private set; } = "Not initialized";

    private void InitializeSynthesizer()
    {
        if (!_options.Enabled)
        {
            IsAvailable = false;
            StatusMessage = "Text-to-speech is disabled in settings.";
            return;
        }

        try
        {
            var synth = new SpeechSynthesizer
            {
                Rate = Math.Clamp(_options.Rate, -10, 10),
                Volume = Math.Clamp(_options.Volume, 0, 100)
            };

            synth.SetOutputToDefaultAudioDevice();

            var voices = synth.GetInstalledVoices().Where(v => v.Enabled).ToList();
            if (voices.Count == 0)
            {
                synth.Dispose();
                IsAvailable = false;
                StatusMessage = "No local Windows SAPI5 voices are installed.";
                return;
            }

            if (!string.IsNullOrWhiteSpace(_options.PreferredVoiceName))
            {
                var preferred = voices.FirstOrDefault(v =>
                    v.VoiceInfo.Name.Contains(_options.PreferredVoiceName, StringComparison.OrdinalIgnoreCase));
                if (preferred is not null)
                {
                    synth.SelectVoice(preferred.VoiceInfo.Name);
                }
            }

            _synthesizer = synth;
            IsAvailable = true;
            StatusMessage = $"Ready (local voice: {synth.Voice.Name}).";
        }
        catch (Exception ex)
        {
            IsAvailable = false;
            StatusMessage = "Local Windows speech synthesis is unavailable.";
            _logger.LogWarning(ex, "Could not initialize System.Speech SpeechSynthesizer.");
        }
    }

    public async Task SpeakAsync(string text, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_options.Enabled || !IsAvailable || _synthesizer is null || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        await _speakLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var synth = _synthesizer;
            if (synth is null)
            {
                return;
            }

            synth.Rate = Math.Clamp(_options.Rate, -10, 10);
            synth.Volume = Math.Clamp(_options.Volume, 0, 100);

            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Prompt? prompt = null;

            void OnCompleted(object? s, SpeakCompletedEventArgs e)
            {
                if (e.Prompt != prompt)
                {
                    return;
                }

                if (e.Cancelled)
                {
                    tcs.TrySetCanceled();
                }
                else if (e.Error is not null)
                {
                    tcs.TrySetException(e.Error);
                }
                else
                {
                    tcs.TrySetResult();
                }
            }

            synth.SpeakCompleted += OnCompleted;
            try
            {
                prompt = synth.SpeakAsync(text);
                using var reg = cancellationToken.Register(() =>
                {
                    try { synth.SpeakAsyncCancel(prompt); } catch { /* ignore */ }
                    tcs.TrySetCanceled(cancellationToken);
                });

                await tcs.Task.ConfigureAwait(false);
            }
            finally
            {
                synth.SpeakCompleted -= OnCompleted;
            }
        }
        finally
        {
            _speakLock.Release();
        }
    }

    public void CancelSpeech()
    {
        try
        {
            _synthesizer?.SpeakAsyncCancelAll();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error cancelling active speech.");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelSpeech();
        _synthesizer?.Dispose();
        _synthesizer = null;
        IsAvailable = false;
        _speakLock.Dispose();
    }
}
