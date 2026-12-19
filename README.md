# JARVIS Lite – Wake Word Edition

A lightweight, offline-first, security-hardened Windows desktop voice assistant built with **.NET 10**, **C#**, **WPF**, **Vosk (English + Hindi)**, **openWakeWord (optional)**, **Windows local SAPI5 TTS**, and **SQLite**.

## One-Click Setup & Launch (No Visual Studio Required!)

After cloning this repository, just **double-click `Run-JarvisLite.bat`** (or run `.\scripts\run-jarvis.ps1`):

1. Verifies `.NET 10 SDK` (first run only).
2. Checks for local offline **Vosk English (`vosk-model-small-en-us-0.15`)** and **Hindi (`vosk-model-small-hi-0.22`)** models — asks your explicit permission before downloading and **verifies SHA-256 checksums**.
3. Publishes a clean standalone app to **`.\publish\JarvisLite.App.exe`** (first run only).
4. Launches JARVIS Lite immediately — future runs start in **< 1 second** without rebuilding the solution!

To force a rebuild after editing code:
```powershell
.\scripts\run-jarvis.ps1 -Rebuild
```

## Key Security & Privacy Guarantees

- **100% Local Processing:** Microphone audio, wake-word detection, speech-to-text, and text-to-speech all run locally on your PC.
- **Zero Network Exposure:** No cloud APIs, no telemetry, no analytics, no automatic silent downloads, and no open TCP/UDP ports.
- **Microphone Privacy:** Inactive by default until you explicitly click **Start Listening** or **Push-to-Talk**. No recordings are ever saved.
- **Deny-by-Default Permission Engine:** Every command passes through `PermissionEngine` outside the speech engine. Raw speech can never become a shell command.
- **Standard User Execution:** Manifest enforces `asInvoker` (never requests Administrator privileges).
- **Privacy-Minimal Audit Log:** SQLite records only timestamp, sanitized command ID, security decision, action outcome, and error category — never audio, transcripts, passwords, or secrets.

## Wake Word

- **Default:** `"Hey Bipin"` via local offline `VoskWakeWordDetector` (tight restricted grammar, zero Python required).
- **Optional:** `openWakeWord` Python worker (`python/wakeword/wakeword_worker.py`) is included if you prefer an ONNX wake-word model such as `hey_jarvis_v0.1.onnx` (`WakeWord.Engine = "OpenWakeWord"` in `appsettings.json`).

## Allowed Commands (English + Hindi + Hinglish)

| Action | English | Hindi / Hinglish |
|---|---|---|
| Open Notepad | `"Open Notepad"` | `"नोटपैड खोलो"` / `"notepad kholo"` |
| Close Notepad | `"Close Notepad"` | `"नोटपैड बंद करो"` / `"notepad band karo"` |
| Open Calculator | `"Open Calculator"` | `"कैलकुलेटर खोलो"` / `"calculator kholo"` |
| Close Calculator | `"Close Calculator"` | `"कैलकुलेटर बंद करो"` / `"calculator band karo"` |
| Open Paint | `"Open Paint"` | `"पेंट खोलो"` / `"paint kholo"` |
| Close Paint | `"Close Paint"` | `"पेंट बंद करो"` / `"paint band karo"` |
| Open VS Code | `"Open Visual Studio Code"` | `"वीएस कोड खोलो"` / `"vs code kholo"` |
| Close VS Code | `"Close Visual Studio Code"` | `"वीएस कोड बंद करो"` / `"vs code band karo"` |
| Open Visual Studio | `"Open Visual Studio"` | `"विजुअल स्टूडियो खोलो"` |
| Close Visual Studio | `"Close Visual Studio"` | `"विजुअल स्टूडियो बंद करो"` |
| Local Time | `"What time is it?"` | `"समय क्या हुआ है"` / `"time batao"` |
| Local Date | `"What's today's date?"` | `"आज की तारीख क्या है"` / `"aaj ki tarikh"` |
| Stop Listening | `"Stop listening"` | `"सुनना बंद करो"` / `"sunna band karo"` |
| Goodbye | `"Goodbye Bipin"` | `"अलविदा बिपिन"` / `"alvida"` |

All close actions use **exact allowlisted process names** in the current user session only (graceful `CloseMainWindow` so unsaved files are never force-killed; zero `taskkill.exe`). Blocked requests respond:

> `"I cannot perform that action because it is not permitted."`

## Technology Stack

- **Desktop:** .NET 10 (`net10.0-windows`, x64), C#, WPF (dark theme, MVVM)
- **Hosting & DI:** `Microsoft.Extensions.Hosting` `10.0.16`, `Microsoft.Extensions.Logging`
- **Audio Capture & Chime:** `NAudio` `3.4.0` (in-memory 16 kHz mono PCM16, smart physical mic selection)
- **Speech Recognition & Wake Word:** `Vosk` `0.3.38` (with raw UTF-8 `libvosk` P/Invoke for Devanagari Hindi)
- **Optional Wake Word Worker:** `openWakeWord` `0.6.0` + `onnxruntime` `1.20.1` (anonymous pipes)
- **Text-to-Speech:** `System.Speech` `10.0.16` (local Windows SAPI5 voices)
- **Storage:** `Microsoft.Data.Sqlite` `10.0.16` (minimal audit events & safe settings)
- **Testing:** `xUnit` `2.9.3`, `Microsoft.NET.Test.Sdk` `18.13.0`, `xunit.runner.visualstudio` `3.1.5` (93 automated tests)

## Emergency Stop & Exit

- Click **Stop Listening** or press **`Ctrl+Shift+S`** to stop microphone capture.
- Click **Emergency Stop** or press **`Ctrl+Shift+X`** to immediately cancel audio capture, wake-word detection, and speech synthesis.
- Click **Exit** (or close the window) for guaranteed graceful cleanup.

## Documentation

- [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md)
- [`docs/SECURITY.md`](docs/SECURITY.md)
- [`docs/INSTALLATION.md`](docs/INSTALLATION.md)
- [`docs/USER_GUIDE.md`](docs/USER_GUIDE.md)
- [`docs/TROUBLESHOOTING.md`](docs/TROUBLESHOOTING.md)
- [`models/README.md`](models/README.md)
- [`python/README.md`](python/README.md)
