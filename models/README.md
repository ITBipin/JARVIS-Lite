# Local Models Directory (Manual Installation Required)

JARVIS Lite **never** downloads speech or wake-word models automatically at runtime. You must explicitly download and verify them locally before voice recognition and wake-word detection become operational.

## 1. Vosk Offline Speech Recognition Model (English)

- **Required folder:** `models/vosk-model-small-en-us-0.15/`
- **Version:** `0.15` (~40 MB compressed, ~68 MB extracted, CPU-friendly)
- **Official source:** https://alphacephei.com/vosk/models
- **Direct archive:** `https://alphacephei.com/vosk/models/vosk-model-small-en-us-0.15.zip`

### Installation steps

```powershell
# 1. Download the archive manually in your browser (or explicitly with Invoke-WebRequest).
# 2. Verify its SHA-256 checksum against the value published on alphacephei.com:
Get-FileHash -Algorithm SHA256 "$env:USERPROFILE\Downloads\vosk-model-small-en-us-0.15.zip"

# 3. Extract into JARVIS-Lite\models\
Expand-Archive -Path "$env:USERPROFILE\Downloads\vosk-model-small-en-us-0.15.zip" -DestinationPath ".\models"
```

Verify that the extracted directory contains:
```
models/vosk-model-small-en-us-0.15/
  am/
  conf/
  graph/
  ivector/
```

### Optional Hindi Offline Model (`Auto` dual-language mode)

- **Required folder:** `models/vosk-model-small-hi-0.22/`
- **Version:** `0.22` (~42 MB compressed)
- **Official source:** https://alphacephei.com/vosk/models
- **Direct archive:** `https://alphacephei.com/vosk/models/vosk-model-small-hi-0.22.zip`
- **Verified SHA-256 (archive):** `7c50a10866889f0ac21d912c20537a055a597ed09fc1d3e5bcd798f9f0017e48`

Extract into `JARVIS-Lite\models\` so it forms `models\vosk-model-small-hi-0.22\conf\...`. When `SpeechRecognition.LanguageMode` is `"Auto"` (default), JARVIS Lite loads both English and Hindi offline models and understands either language seamlessly.

---

## 2. openWakeWord Model ("Hey Jarvis")

- **Required file:** `models/hey_jarvis_v0.1.onnx`
- **Official repository:** https://github.com/dscripka/openWakeWord
- **Release assets:** https://github.com/dscripka/openWakeWord/releases

### Honest status note

openWakeWord provides a pretrained English `hey_jarvis_v0.1.onnx` model in its official v0.5.1 release assets (and supporting feature extractor models `melspectrogram.onnx` and `embedding_model.onnx`). Because wake-word accuracy depends heavily on your microphone and accent:

- JARVIS Lite **does not ship** the binary model inside this repository.
- JARVIS Lite **does not claim** wake-word detection works until the model file is present and the Python virtual environment is configured.
- If `hey_jarvis_v0.1.onnx` does not give satisfactory accuracy for your voice, you can train a custom model using the official openWakeWord training notebook documented in the repository above (or adjust `WakeWord.DetectionThreshold` in Settings).

### Installation & SHA-256 pinning steps

```powershell
# 1. Download from official openWakeWord release assets:
#    - hey_jarvis_v0.1.onnx  -> place at JARVIS-Lite\models\hey_jarvis_v0.1.onnx
#    - melspectrogram.onnx   -> place in python\.venv\Lib\site-packages\openwakeword\resources\models\
#    - embedding_model.onnx  -> place in python\.venv\Lib\site-packages\openwakeword\resources\models\

# 2. Compute SHA-256 hash of your verified file:
Get-FileHash -Algorithm SHA256 ".\models\hey_jarvis_v0.1.onnx"

# 3. Pin the lowercase hex SHA-256 string into src\JarvisLite.App\appsettings.json:
#    "WakeWord": { "ModelSha256": "<paste-64-char-hex-hash>" }
```

When `ModelSha256` is configured, JARVIS Lite verifies the file hash on startup and refuses to load a modified or corrupted ONNX model.
