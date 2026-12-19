using JarvisLite.Core.Commands;
using JarvisLite.Core.Models;

namespace JarvisLite.Core.Interfaces;

public interface IAssistantOrchestrator : IAsyncDisposable
{
    AssistantState CurrentState { get; }

    bool IsListening { get; }

    string LastRecognizedDisplay { get; }

    string LastAssistantResponse { get; }

    EngineStatus MicrophoneStatus { get; }

    EngineStatus WakeWordStatus { get; }

    EngineStatus SpeechRecognitionStatus { get; }

    EngineStatus TextToSpeechStatus { get; }

    event EventHandler? StateChanged;

    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task StartListeningAsync(CancellationToken cancellationToken = default);

    Task StopListeningAsync(string reason = "User requested stop.", CancellationToken cancellationToken = default);

    Task EmergencyStopAsync();

    Task<CommandExecutionResult> ListenForSingleCommandAsync(CancellationToken cancellationToken = default);

    Task<CommandExecutionResult> ExecuteCommandTextAsync(string inputText, CancellationToken cancellationToken = default);
}
