using JarvisLite.Core.Interfaces;
using JarvisLite.Core.Models;
using Microsoft.Extensions.Logging;
using NAudio.Wave;

namespace JarvisLite.Infrastructure.Audio;

/// <summary>
/// Captures local microphone audio strictly in memory using Windows WinMM via NAudio.
/// Never writes audio to disk, never transmits audio over any network.
/// </summary>
public sealed class NAudioCaptureService : IAudioCaptureService
{
    private readonly AudioOptions _options;
    private readonly ILogger<NAudioCaptureService> _logger;
    private readonly object _syncLock = new();

    private WaveIn? _waveIn;
    private volatile bool _isCapturing;
    private bool _disposed;

    public NAudioCaptureService(AudioOptions options, ILogger<NAudioCaptureService> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public bool IsCapturing => _isCapturing;

    public event EventHandler<AudioChunkEventArgs>? AudioChunkAvailable;

    public event EventHandler<AudioCaptureErrorEventArgs>? CaptureError;

    private static readonly string[] VirtualDeviceKeywords =
        ["droidcam", "virtual", "vb-audio", "cable", "stereo mix", "nvidia broadcast", "voicemeeter", "what u hear"];

    public IReadOnlyList<AudioDeviceInfo> EnumerateInputDevices()
    {
        var devices = new List<AudioDeviceInfo>();
        try
        {
            int count = WaveIn.DeviceCount;
            int preferredIndex = SelectPreferredDeviceIndex(count);
            for (int i = 0; i < count; i++)
            {
                try
                {
                    var caps = WaveIn.GetCapabilities(i);
                    devices.Add(new AudioDeviceInfo(
                        DeviceIndex: i,
                        Name: string.IsNullOrWhiteSpace(caps.ProductName) ? $"Microphone {i}" : caps.ProductName.Trim(),
                        Channels: caps.Channels,
                        IsDefault: i == preferredIndex));
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Could not query audio input device index {Index}.", i);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to enumerate audio input devices.");
        }

        return devices;
    }

    private static int SelectPreferredDeviceIndex(int deviceCount)
    {
        if (deviceCount <= 0)
        {
            return 0;
        }

        // Prefer the first real physical microphone when no explicit device is configured,
        // avoiding silent virtual devices (e.g., DroidCam, NVIDIA Broadcast, Stereo Mix).
        for (int i = 0; i < deviceCount; i++)
        {
            try
            {
                string name = WaveIn.GetCapabilities(i).ProductName ?? string.Empty;
                bool looksVirtual = VirtualDeviceKeywords.Any(k => name.Contains(k, StringComparison.OrdinalIgnoreCase));
                if (!looksVirtual)
                {
                    return i;
                }
            }
            catch
            {
                // Keep searching.
            }
        }

        return 0;
    }

    public bool HasAvailableInputDevice()
    {
        try
        {
            return WaveIn.DeviceCount > 0;
        }
        catch
        {
            return false;
        }
    }

    public Task StartCaptureAsync(int? deviceIndex, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncLock)
        {
            if (_isCapturing)
            {
                return Task.CompletedTask;
            }

            int deviceCount = WaveIn.DeviceCount;
            if (deviceCount <= 0)
            {
                throw new InvalidOperationException("No microphone input devices are available.");
            }

            int selectedIndex = deviceIndex.HasValue && deviceIndex.Value >= 0 && deviceIndex.Value < deviceCount
                ? deviceIndex.Value
                : SelectPreferredDeviceIndex(deviceCount);

            string selectedName;
            try
            {
                selectedName = WaveIn.GetCapabilities(selectedIndex).ProductName?.Trim() ?? $"Device {selectedIndex}";
            }
            catch
            {
                selectedName = $"Device {selectedIndex}";
            }

            var waveIn = new WaveIn
            {
                DeviceNumber = selectedIndex,
                WaveFormat = new WaveFormat(_options.SampleRate, _options.BitsPerSample, _options.Channels),
                BufferMilliseconds = Math.Clamp(_options.BufferMilliseconds, 20, 500),
                NumberOfBuffers = 3
            };

            waveIn.DataAvailable += OnWaveInDataAvailable;
            waveIn.RecordingStopped += OnWaveInRecordingStopped;

            try
            {
                waveIn.StartRecording();
                _waveIn = waveIn;
                _isCapturing = true;
                _logger.LogInformation("Local microphone capture started on device index {Index} ('{Name}', {SampleRate}Hz, {Channels}ch).",
                    selectedIndex, selectedName, _options.SampleRate, _options.Channels);
            }
            catch (Exception ex)
            {
                waveIn.DataAvailable -= OnWaveInDataAvailable;
                waveIn.RecordingStopped -= OnWaveInRecordingStopped;
                waveIn.Dispose();
                _isCapturing = false;
                _logger.LogError(ex, "Failed to start local microphone capture on device index {Index}.", selectedIndex);
                throw;
            }
        }

        return Task.CompletedTask;
    }

    public Task StopCaptureAsync(CancellationToken cancellationToken = default)
    {
        WaveIn? toDispose;
        lock (_syncLock)
        {
            if (!_isCapturing && _waveIn is null)
            {
                return Task.CompletedTask;
            }

            _isCapturing = false;
            toDispose = _waveIn;
            _waveIn = null;
        }

        if (toDispose is not null)
        {
            try
            {
                toDispose.DataAvailable -= OnWaveInDataAvailable;
                toDispose.RecordingStopped -= OnWaveInRecordingStopped;
                toDispose.StopRecording();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Exception while stopping WaveInEvent.");
            }
            finally
            {
                toDispose.Dispose();
            }

            _logger.LogInformation("Local microphone capture stopped.");
        }

        return Task.CompletedTask;
    }

    private void OnWaveInDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (!_isCapturing || e.BytesRecorded <= 0)
        {
            return;
        }

        var handler = AudioChunkAvailable;
        if (handler is null)
        {
            return;
        }

        handler.Invoke(this, new AudioChunkEventArgs(
            e.Buffer,
            e.BytesRecorded,
            _options.SampleRate,
            _options.Channels));
    }

    private void OnWaveInRecordingStopped(object? sender, StoppedEventArgs e)
    {
        bool wasCapturing = _isCapturing;
        if (e.Exception is not null)
        {
            _isCapturing = false;
            _logger.LogWarning(e.Exception, "Microphone recording stopped unexpectedly.");
            CaptureError?.Invoke(this, new AudioCaptureErrorEventArgs(
                errorCategory: "DeviceError",
                message: "Microphone disconnected or access was interrupted.",
                isRecoverable: true));
        }
        else if (wasCapturing && !HasAvailableInputDevice())
        {
            _isCapturing = false;
            CaptureError?.Invoke(this, new AudioCaptureErrorEventArgs(
                errorCategory: "DeviceRemoved",
                message: "Microphone device was removed.",
                isRecoverable: true));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopCaptureAsync().GetAwaiter().GetResult();
    }
}
