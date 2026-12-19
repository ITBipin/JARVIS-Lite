using JarvisLite.Core.Interfaces;
using Microsoft.Extensions.Logging;
using NAudio.Wave;

namespace JarvisLite.Infrastructure.Audio;

/// <summary>
/// Synthesizes a subtle two-tone activation chime completely in memory so no external audio
/// asset is required and no network access occurs.
/// </summary>
public sealed class ActivationSoundPlayer : IActivationSoundPlayer
{
    private const int SampleRate = 16000;
    private readonly ILogger<ActivationSoundPlayer> _logger;
    private readonly byte[] _chimePcm;

    public ActivationSoundPlayer(ILogger<ActivationSoundPlayer> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _chimePcm = GenerateTwoToneChime();
    }

    public async Task PlayActivationChimeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var ms = new MemoryStream(_chimePcm, writable: false);
            using var raw = new RawSourceWaveStream(ms, new WaveFormat(SampleRate, 16, 1));
            using var output = new WaveOut();
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            output.PlaybackStopped += (_, _) => tcs.TrySetResult();
            output.Init(raw);
            output.Play();

            using var reg = cancellationToken.Register(() =>
            {
                try { output.Stop(); } catch { /* ignore */ }
                tcs.TrySetCanceled(cancellationToken);
            });

            await Task.WhenAny(tcs.Task, Task.Delay(500, cancellationToken)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Missing speaker output must never block voice command handling.
            _logger.LogDebug(ex, "Could not play activation chime (no audio output device?).");
        }
    }

    private static byte[] GenerateTwoToneChime()
    {
        // Two gentle ascending sine tones: 660 Hz (70 ms) + 880 Hz (100 ms) with fade envelope.
        var tones = new (double FreqHz, int DurationMs)[]
        {
            (660.0, 70),
            (880.0, 100)
        };

        int totalSamples = tones.Sum(t => SampleRate * t.DurationMs / 1000);
        byte[] buffer = new byte[totalSamples * 2];
        int offset = 0;

        foreach (var (freq, durationMs) in tones)
        {
            int count = SampleRate * durationMs / 1000;
            for (int i = 0; i < count; i++)
            {
                double t = (double)i / SampleRate;
                double fadeIn = Math.Min(1.0, i / (SampleRate * 0.01));
                double fadeOut = Math.Min(1.0, (count - i) / (SampleRate * 0.02));
                double envelope = fadeIn * fadeOut * 0.28;
                short sample = (short)(Math.Sin(2.0 * Math.PI * freq * t) * envelope * short.MaxValue);

                buffer[offset++] = (byte)(sample & 0xFF);
                buffer[offset++] = (byte)((sample >> 8) & 0xFF);
            }
        }

        return buffer;
    }
}
