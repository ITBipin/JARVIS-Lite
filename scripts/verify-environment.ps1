<#
.SYNOPSIS
    Verifies the local environment for JARVIS Lite without installing anything or making network calls.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = "Continue"
$RepoRoot = Split-Path -Parent $PSScriptRoot

Write-Host "=== JARVIS Lite Environment Verification ===" -ForegroundColor Cyan
Write-Host "Repository root: $RepoRoot"
Write-Host ""

# 1. Windows OS check
$os = [System.Environment]::OSVersion.VersionString
Write-Host "[OS] $os" -ForegroundColor Green

# 2. .NET 10 SDK check
Write-Host ""
Write-Host "[.NET SDKs]" -ForegroundColor Cyan
if (Get-Command dotnet -ErrorAction SilentlyContinue) {
    $sdks = dotnet --list-sdks
    $hasNet10 = $sdks | Where-Object { $_ -match '^10\.' }
    if ($hasNet10) {
        Write-Host "  OK: .NET 10 SDK detected:" -ForegroundColor Green
        $hasNet10 | ForEach-Object { Write-Host "      $_" }
    } else {
        Write-Host "  MISSING: .NET 10 SDK is required. Install from https://dotnet.microsoft.com/download/dotnet/10.0" -ForegroundColor Red
    }
} else {
    Write-Host "  MISSING: 'dotnet' CLI not found on PATH." -ForegroundColor Red
}

# 3. Python check (for optional openWakeWord worker)
Write-Host ""
Write-Host "[Python Environment (openWakeWord)]" -ForegroundColor Cyan
if (Get-Command py -ErrorAction SilentlyContinue) {
    Write-Host "  Detected Python installations via 'py -0p':" -ForegroundColor Gray
    py -0p | ForEach-Object { Write-Host "      $_" }
    $py312 = py -3.12 -c "import sys, platform; print(f'{sys.version.split()[0]} {platform.architecture()[0]}')" 2>$null
    $py311 = py -3.11 -c "import sys, platform; print(f'{sys.version.split()[0]} {platform.architecture()[0]}')" 2>$null
    if ($py312) {
        Write-Host "  OK: Recommended Python 3.12 detected ($py312)." -ForegroundColor Green
    } elseif ($py311) {
        Write-Host "  OK: Recommended Python 3.11 detected ($py311)." -ForegroundColor Green
    } else {
        Write-Host "  NOTE: Python 3.11 or 3.12 (64-bit) is recommended for openwakeword==0.6.0." -ForegroundColor Yellow
    }
} else {
    Write-Host "  NOTE: Python launcher 'py' not found. Wake-word detection requires Python 3.11/3.12." -ForegroundColor Yellow
}

$venvPython = Join-Path $RepoRoot "python\.venv\Scripts\python.exe"
if (Test-Path $venvPython) {
    Write-Host "  OK: Local virtual environment exists at python\.venv" -ForegroundColor Green
} else {
    Write-Host "  MISSING: python\.venv not created yet. Run .\scripts\setup.ps1 to create it." -ForegroundColor Yellow
}

# 4. Local model checks
Write-Host ""
Write-Host "[Local Models (Manual Installation)]" -ForegroundColor Cyan
$voskPath = Join-Path $RepoRoot "models\vosk-model-small-en-us-0.15"
$voskValid = (Test-Path (Join-Path $voskPath "conf")) -and ((Test-Path (Join-Path $voskPath "am")) -or (Test-Path (Join-Path $voskPath "final.mdl")))
if ($voskValid) {
    Write-Host "  OK: Vosk English model found at models\vosk-model-small-en-us-0.15" -ForegroundColor Green
} else {
    Write-Host "  MISSING: Vosk model not installed. See models\README.md." -ForegroundColor Yellow
}

$owwModelPath = Join-Path $RepoRoot "models\hey_jarvis_v0.1.onnx"
if (Test-Path $owwModelPath) {
    $hash = (Get-FileHash -Algorithm SHA256 $owwModelPath).Hash.ToLowerInvariant()
    Write-Host "  OK: Wake-word ONNX model found (SHA-256: $hash)" -ForegroundColor Green
} else {
    Write-Host "  MISSING: Wake-word model models\hey_jarvis_v0.1.onnx not installed. See models\README.md." -ForegroundColor Yellow
}

# 5. Approved application paths
Write-Host ""
Write-Host "[Approved Windows Applications]" -ForegroundColor Cyan
$checks = @(
    @{ Name = "Notepad"; Path = "$env:WINDIR\System32\notepad.exe" },
    @{ Name = "Calculator"; Path = "$env:WINDIR\System32\calc.exe" },
    @{ Name = "Paint (System32)"; Path = "$env:WINDIR\System32\mspaint.exe" },
    @{ Name = "Paint (WindowsApps Alias)"; Path = "$env:LOCALAPPDATA\Microsoft\WindowsApps\mspaint.exe" },
    @{ Name = "VS Code (User)"; Path = "$env:LOCALAPPDATA\Programs\Microsoft VS Code\Code.exe" },
    @{ Name = "VS Code (Machine)"; Path = "$env:ProgramFiles\Microsoft VS Code\Code.exe" }
)
foreach ($c in $checks) {
    $status = if (Test-Path $c.Path) { "FOUND" } else { "Not found" }
    $color = if ($status -eq "FOUND") { "Green" } else { "DarkGray" }
    Write-Host "  $($c.Name): $status" -ForegroundColor $color
}
$vsPaths = Get-ChildItem "$env:ProgramFiles\Microsoft Visual Studio\*\*\Common7\IDE\devenv.exe" -ErrorAction SilentlyContinue
if ($vsPaths) {
    $vsPaths | ForEach-Object { Write-Host "  Visual Studio: FOUND ($($_.FullName))" -ForegroundColor Green }
} else {
    Write-Host "  Visual Studio: Not found" -ForegroundColor DarkGray
}

# 6. Audio devices
Write-Host ""
Write-Host "[Audio Devices]" -ForegroundColor Cyan
Get-CimInstance Win32_SoundDevice | ForEach-Object {
    Write-Host "  - $($_.Name) [$($_.Status)]"
}

Write-Host ""
Write-Host "Verification complete." -ForegroundColor Cyan
