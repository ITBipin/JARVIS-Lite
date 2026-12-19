using JarvisLite.Core.Models;

namespace JarvisLite.Core.Interfaces;

public interface IWakeWordDetector : IAsyncDisposable
{
    bool IsAvailable { get; }

    bool IsRunning { get; }

    string StatusMessage { get; }

    event EventHandler<WakeWordDetectedEventArgs>? WakeWordDetected;

    event EventHandler<WakeWordStatusEventArgs>? StatusChanged;

    Task StartAsync(CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);

    Task ResetAsync(CancellationToken cancellationToken = default);

    void ProcessAudioChunk(byte[] pcmData, int bytesRecorded);
}
