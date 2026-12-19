using JarvisLite.Core.Models;

namespace JarvisLite.Core.Interfaces;

public interface ISpeechRecognitionService : IDisposable
{
    bool IsAvailable { get; }

    string StatusMessage { get; }

    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task<SpeechRecognitionResult> RecognizeSingleCommandAsync(
        Func<TimeSpan, CancellationToken, Task<byte[]?>> readNextAudioChunk,
        TimeSpan commandTimeout,
        TimeSpan silenceDuration,
        double silenceRmsThreshold,
        CancellationToken cancellationToken = default);
}
