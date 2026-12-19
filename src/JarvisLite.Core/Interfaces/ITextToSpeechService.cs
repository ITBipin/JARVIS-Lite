namespace JarvisLite.Core.Interfaces;

public interface ITextToSpeechService : IDisposable
{
    bool IsAvailable { get; }

    string StatusMessage { get; }

    Task SpeakAsync(string text, CancellationToken cancellationToken = default);

    void CancelSpeech();
}
