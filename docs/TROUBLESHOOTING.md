# Troubleshooting

## 1. "Wake-word model not found" or "Python venv not found"

- JARVIS Lite does **not** bundle models or download them automatically.
- Run `.\scripts\verify-environment.ps1` to see which prerequisite is missing.
- For Python: install standard CPython **3.11 or 3.12 (64-bit)** side-by-side if you only have Python 3.14, then re-run `.\scripts\setup.ps1`.
- For the model: place `hey_jarvis_v0.1.onnx` in `models/` as described in [`../models/README.md`](../models/README.md).

## 2. "Vosk model folder not found" or "missing am/conf/graph"

- Make sure you extracted the **folder** inside the zip archive so the path is:
  `models\vosk-model-small-en-us-0.15\conf\...`
- Avoid double-nested folders such as `models\vosk-model-small-en-us-0.15\vosk-model-small-en-us-0.15\conf\...`.

## 3. "No microphone device detected" or Microphone Open Error

- Confirm a microphone is connected and enabled in **Windows Settings → System → Sound → Input**.
- Confirm **Windows Settings → Privacy & security → Microphone → Let desktop apps access your microphone** is turned **ON**.
- If using virtual audio software (e.g., NVIDIA Broadcast, DroidCam), select your physical microphone explicitly on **Settings → Microphone Device** and click **Save Settings**.

## 4. `openWakeWord` fails to load `melspectrogram.onnx` or `embedding_model.onnx`

- Because runtime downloads are disabled (`OPENWAKEWORD_OFFLINE=1`), openWakeWord cannot fetch its feature extractor ONNX files automatically.
- Download `melspectrogram.onnx` and `embedding_model.onnx` from the official openWakeWord release assets and copy them into:
  `python\.venv\Lib\site-packages\openwakeword\resources\models\`

## 5. "Open Visual Studio" or "Open Visual Studio Code" reports not installed

- JARVIS Lite only launches applications from validated paths configured in `src/JarvisLite.App/appsettings.json`.
- If VS Code or Visual Studio is installed in a non-standard directory, update `CandidatePaths` and `AllowedRoots` in `appsettings.json` (forbidden executables and traversal paths remain rejected).

## 6. `Startup blocked by configuration/privacy validation`

- Ensure `src/JarvisLite.App/appsettings.json` keeps:
  - `Privacy.LocalOnlyMode = true`
  - `Privacy.DisableNetworkAccess = true`
  - `Privacy.AllowAudioRecording = false`
  - `Privacy.LogTranscripts = false`
- Check the exact validation error message shown at startup.

## 7. Logs

Diagnostic logs are stored locally with automatic size rotation in `logs/jarvislite-YYYYMMDD.log`. They do not contain microphone audio or full speech transcripts.
