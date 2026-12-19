# Architecture Overview

JARVIS Lite follows a clean layered architecture with strict separation between core security policy, Windows/native infrastructure, the local Python wake-word worker, and the WPF presentation layer.

## Solution Structure

```text
JARVIS-Lite/
├── JarvisLite.sln
├── global.json                         # Pins .NET 10.0.x SDK
├── src/
│   ├── JarvisLite.Core/                # Pure net10.0 domain, commands, security, orchestrator
│   │   ├── Commands/                   # CommandId, CommandCatalog, CommandParser, CommandExecutor
│   │   ├── Interfaces/                 # All core service contracts
│   │   ├── Models/                     # Options, state, audio/wakeword/speech/audit models
│   │   ├── Orchestration/              # AssistantOrchestrator state machine
│   │   └── Security/                   # PermissionEngine, ExecutablePathValidator, AuditSanitizer
│   ├── JarvisLite.Infrastructure/      # net10.0-windows implementations
│   │   ├── Audio/                      # NAudioCaptureService, ActivationSoundPlayer
│   │   ├── Logging/                    # RotatingFileLoggerProvider
│   │   ├── Persistence/                # SqliteAuditLogger, SqliteSettingsStore
│   │   ├── SpeechRecognition/          # VoskSpeechRecognitionService
│   │   ├── TextToSpeech/               # WindowsSpeechSynthesizerService
│   │   ├── WakeWord/                   # OpenWakeWordDetector (pipe IPC host)
│   │   └── Windows/                    # WindowsApplicationLauncher, ModelAvailabilityChecker
│   └── JarvisLite.App/                 # WPF UI (MVVM + DI + Microsoft.Extensions.Hosting)
│       ├── Resources/Theme.xaml
│       ├── ViewModels/
│       ├── Views/
│       ├── app.manifest                # Enforces asInvoker (no elevation)
│       └── appsettings.json
├── python/
│   ├── wakeword/wakeword_worker.py     # Offline openWakeWord worker (stdin/stdout pipes)
│   ├── requirements.txt                # Pinned Python dependencies
│   └── README.md
├── models/README.md                    # Manual model installation & SHA-256 verification
├── tests/
│   ├── JarvisLite.Core.Tests/          # Parser, executor, orchestrator, failure/cancel tests
│   └── JarvisLite.Security.Tests/      # Injection, allowlist, path validation, audit privacy tests
├── scripts/                            # verify-environment.ps1, setup.ps1, start.ps1
└── docs/
```

## Wake-Word Workflow State Machine

1. **Stopped (Standby):** Microphone is completely inactive until the user clicks **Start Listening** (or **Push-to-Talk**).
2. **Starting:** Verifies microphone presence, Vosk model availability, and openWakeWord worker startup. Fails closed if any required component is missing.
3. **ListeningForWakeWord:** `NAudioCaptureService` captures 16 kHz, 16-bit mono PCM in memory and forwards frames to the local Python worker over anonymous `stdin` pipe.
4. **WakeWordDetected:** Debounces duplicate triggers, plays an in-memory two-tone activation chime, and resets the wake-word buffer.
5. **ListeningForCommand:** Switches audio routing to a bounded in-memory channel feeding `VoskSpeechRecognitionService` with RMS silence detection and configurable `CommandTimeoutSeconds`.
6. **Validating:** `CommandParser` checks length limits, syntax metacharacters, blocked intents, and exact normalized phrases. Produces a typed `ParsedCommand` without retaining untrusted text.
7. **Executing:** `CommandExecutor` unconditionally invokes `IPermissionEngine.Evaluate(...)`, then dispatches via an exact compile-time `switch` statement to either `IApplicationLauncher`, `IClock`, or listening control. Writes a sanitized minimal record to SQLite.
8. **Speaking:** `WindowsSpeechSynthesizerService` speaks the response using local SAPI5 voices.
9. **Return or Stop:** If the command was `StopListening` or `Goodbye`, microphone capture stops; otherwise listening returns to `ListeningForWakeWord`.

## Anonymous Pipe IPC Protocol (C# ↔ Python)

Instead of opening a local HTTP/WebSocket server, `OpenWakeWordDetector` communicates exclusively over anonymous OS pipes:

- **C# → Python (`stdin`):** Binary framed packets `[uint8 frameType][uint32 LE payloadLength][payload]`
  - `0x01`: raw 16 kHz PCM16 mono audio bytes
  - `0x02`: UTF-8 JSON control frame (`{"cmd":"reset"}` or `{"cmd":"stop"}`)
- **Python → C# (`stdout`):** Newline-delimited JSON messages
  - `{"type":"ready","message":"..."}`
  - `{"type":"detected","score":0.87}`
  - `{"type":"error","message":"..."}`

Result: **zero listening ports**, single microphone owner (C# `NAudio`), and instant process cleanup when stdin closes or Emergency Stop fires.
