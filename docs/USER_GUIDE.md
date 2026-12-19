# User Guide

## Starting JARVIS Lite

Run `.\scripts\start.ps1` (or open `src\JarvisLite.App\bin\Release\net10.0-windows\JarvisLite.App.exe`).

On startup, the microphone is **OFF**. The top-right header pill always displays the exact live state:

- **`MIC OFF`** (slate/grey): Microphone capture is inactive.
- **`MIC ACTIVE (LOCAL)`** (green): Microphone is capturing audio strictly in memory.

## Using Voice Wake Word

1. Click **Start Listening**.
2. Wait until the **Wake Word Engine** card turns green and displays `Listening for "Hey Jarvis"`.
3. Say **"Hey Jarvis"**.
4. Listen for the short two-tone activation chime.
5. Speak one approved command (e.g. **"What time is it?"** or **"Open Notepad"**).
6. JARVIS recognizes your speech offline, validates it through `PermissionEngine`, executes the action (or refuses it), speaks the result locally, and returns to wake-word standby.

## Using Push-to-Talk

Click **Push-to-Talk** to capture and recognize **one single command** using Vosk without waiting for the wake word. When the command completes, the microphone automatically turns back off (if it was off before).

## Testing Without a Microphone or Models

Use the **Manual Command Test (Non-Microphone)** box on the Dashboard to route typed text through the exact same `CommandParser → PermissionEngine → CommandExecutor → AuditLogger` pipeline. Try:

- `What time is it?` → Allowed (speaks current time)
- `Open Notepad` → Allowed (launches validated `notepad.exe`)
- `run powershell` → Denied (`"I cannot perform that action because it is not permitted."`)

## Stopping & Emergency Stop

- **Stop Listening button** or **`Ctrl+Shift+S`**: Stops microphone capture and wake-word worker cleanly.
- **Emergency Stop button** or **`Ctrl+Shift+X`**: Immediately cancels microphone capture, wake-word detection, and active speech synthesis.
- **Exit button** or closing the window: Performs full cancellation and disposal of all background services.

## Settings Page

Configurable settings saved to local SQLite (`data/jarvislite.db`):
- Microphone input device
- Wake-word detection threshold (`0.10` – `0.90`)
- Command timeout (`2` – `30` seconds)
- Listening session timeout (`15` – `3600` seconds)
- Restricted Vosk grammar toggle (restricts Vosk decoder vocabulary to approved phrases + `[unk]`)
- Local Windows TTS enable, rate, and volume

Privacy locks (local-only mode, disabled network, no audio recording, no transcript logging) are displayed read-only and cannot be disabled.
