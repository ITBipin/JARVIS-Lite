# Python Local Wake-Word Worker

JARVIS Lite uses a minimal local Python worker (`wakeword/wakeword_worker.py`) to run **openWakeWord** with **ONNX Runtime** on CPU.

## Security Design

- No TCP/UDP ports are opened (not even on `127.0.0.1`).
- Audio travels strictly from the C# host to the Python worker over anonymous `stdin` pipes using a 5-byte binary frame header (`[uint8 type][uint32 LE length][payload]`).
- Detections and errors travel back as newline-delimited JSON on `stdout`.
- Runtime model downloads are **disabled** (`HF_HUB_OFFLINE=1`, `OPENWAKEWORD_OFFLINE=1`).
- Microphone recordings are **never** written to disk.

## Python Version Compatibility

- **Recommended:** Standard CPython **3.11 or 3.12 (64-bit)** on Windows.
- **Python 3.14:** As of late 2026, `openwakeword==0.6.0` pins older dependency ranges that may conflict with Python 3.14 wheels. If you only have Python 3.14 installed, install Python 3.12 side-by-side (`winget install Python.Python.3.12`) and run `scripts/setup.ps1`, which checks for Python 3.11/3.12 first.

## Manual Setup

```powershell
# From the JARVIS-Lite directory
py -3.12 -m venv python\.venv
python\.venv\Scripts\python.exe -m pip install --upgrade pip==24.3.1
python\.venv\Scripts\pip.exe install -r python\requirements.txt
```

## Required Local Models

The worker requires:
1. Your target wake-word model: `models/hey_jarvis_v0.1.onnx`
2. openWakeWord's bundled ONNX feature extractor models (`melspectrogram.onnx` and `embedding_model.onnx`) inside `python\.venv\Lib\site-packages\openwakeword\resources\models\`.

See [`../models/README.md`](../models/README.md) for explicit manual download URLs and SHA-256 verification steps.
