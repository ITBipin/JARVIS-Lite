using JarvisLite.Core.Models;

namespace JarvisLite.Core.Interfaces;

public interface IAudioCaptureService : IDisposable
{
    bool IsCapturing { get; }

    IReadOnlyList<AudioDeviceInfo> EnumerateInputDevices();

    bool HasAvailableInputDevice();

    event EventHandler<AudioChunkEventArgs>? AudioChunkAvailable;

    event EventHandler<AudioCaptureErrorEventArgs>? CaptureError;

    Task StartCaptureAsync(int? deviceIndex, CancellationToken cancellationToken = default);

    Task StopCaptureAsync(CancellationToken cancellationToken = default);
}
