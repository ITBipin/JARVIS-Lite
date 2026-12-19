# Installation Guide

## Prerequisites

- **OS:** Windows 10 (x64) or Windows 11 (x64)
- **Runtime / SDK:** [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (`10.0.401` or newer 10.0.x patch)
- **Python (for wake-word detection):** Standard CPython **3.11 or 3.12 (64-bit)** recommended (`openwakeword==0.6.0` dependency compatibility)
- **Hardware:** Any modern x64 CPU (tested target: AMD Ryzen 7 7435HS; GPU is NOT required)
- **Microphone:** Standard Windows recording device with microphone privacy permission enabled for desktop apps

## Step 1: Verify Environment

```powershell
cd JARVIS-Lite
.\scripts\verify-environment.ps1
```

## Step 2: Setup & Build

```powershell
.\scripts\setup.ps1
```

This script:
1. Checks that the .NET 10 SDK is installed.
2. Creates `python\.venv` and installs pinned dependencies from `python\requirements.txt` (if Python 3.11 or 3.12 is available).
3. Checks local model presence (does **not** download anything automatically).
4. Restores and builds `JarvisLite.sln` in `Release` configuration.
5. Runs all automated unit and security tests (`JarvisLite.Core.Tests` and `JarvisLite.Security.Tests`).

Use `-SkipPython` if you want to build and run the .NET application before installing Python 3.12.

## Step 3: Install Local Models (Manual)

Follow [`../models/README.md`](../models/README.md) to explicitly download and verify:

1. **Vosk English model:** `models/vosk-model-small-en-us-0.15/`
2. **openWakeWord model:** `models/hey_jarvis_v0.1.onnx` (and supporting ONNX feature extractors in the Python venv if not bundled)

Optionally pin the SHA-256 hash of `hey_jarvis_v0.1.onnx` in `src/JarvisLite.App/appsettings.json`:

```json
"WakeWord": {
  "ModelSha256": "<64-char-lowercase-hex-sha256>"
}
```

## Step 4: Start JARVIS Lite

```powershell
.\scripts\start.ps1
```

Verify on the **Settings → Local Model & Runtime Readiness** panel that:
- `openWakeWord Model` is green
- `Vosk Offline Speech Model` is green
- `Python Virtual Environment` is green
