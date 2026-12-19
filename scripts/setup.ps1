<#
.SYNOPSIS
    Sets up JARVIS Lite build environment without silently installing system software or models.
.PARAMETER SkipPython
    Skips creating the Python virtual environment and installing pinned Python packages.
.PARAMETER SkipTests
    Skips running automated unit and security tests after building.
#>
[CmdletBinding()]
param(
    [switch]$SkipPython,
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $RepoRoot

Write-Host "=== JARVIS Lite Setup ===" -ForegroundColor Cyan

# 1. Verify .NET 10 SDK
$sdks = dotnet --list-sdks
if (-not ($sdks | Where-Object { $_ -match '^10\.' })) {
    throw ".NET 10 SDK is required but not installed. Download from https://dotnet.microsoft.com/download/dotnet/10.0"
}
Write-Host "[1/5] .NET 10 SDK verified." -ForegroundColor Green

# 2. Optional Python virtual environment for openWakeWord
if (-not $SkipPython) {
    Write-Host "[2/5] Setting up Python virtual environment for local openWakeWord..." -ForegroundColor Cyan
    $venvDir = Join-Path $RepoRoot "python\.venv"
    $venvPython = Join-Path $venvDir "Scripts\python.exe"

    if (Test-Path $venvPython) {
        Write-Host "  Existing virtual environment detected at python\.venv." -ForegroundColor Green
    } else {
        $pythonCmd = $null
        if (Get-Command py -ErrorAction SilentlyContinue) {
            & py -3.12 -c "import sys" 2>$null | Out-Null
            if ($LASTEXITCODE -eq 0) {
                $pythonCmd = @("py", "-3.12")
            } else {
                & py -3.11 -c "import sys" 2>$null | Out-Null
                if ($LASTEXITCODE -eq 0) {
                    $pythonCmd = @("py", "-3.11")
                } else {
                    Write-Warning "Python 3.11/3.12 not found. openwakeword==0.6.0 may not resolve cleanly on newer Python versions (e.g. 3.14). See python/README.md."
                }
            }
        }

        if ($null -ne $pythonCmd) {
            & $pythonCmd[0] $pythonCmd[1] -m venv $venvDir
            if ($LASTEXITCODE -ne 0) { throw "Failed to create Python virtual environment." }
        }
    }

    if (Test-Path $venvPython) {
        $reqFile = Join-Path $RepoRoot "python\requirements.txt"
        & $venvPython -c "import openwakeword, onnxruntime, numpy" 2>$null | Out-Null
        if ($LASTEXITCODE -eq 0) {
            Write-Host "  openWakeWord and ONNX Runtime already installed and verified." -ForegroundColor Green
        } else {
            Write-Host "Installing pinned Python dependencies from python\requirements.txt..." -ForegroundColor Yellow
            & $venvPython -m pip install --upgrade "pip==24.3.1"
            & $venvPython -m pip install -r $reqFile
            if ($LASTEXITCODE -ne 0) {
                Write-Warning "Python dependency installation failed. Check python/README.md for compatibility notes."
            } else {
                Write-Host "  Python virtual environment ready." -ForegroundColor Green
            }
        }
    }
} else {
    Write-Host "[2/5] Skipping Python setup (-SkipPython)." -ForegroundColor Gray
}

# 3. Model availability check (never auto-downloads models!)
Write-Host "[3/5] Checking local models..." -ForegroundColor Cyan
$voskExists = Test-Path (Join-Path $RepoRoot "models\vosk-model-small-en-us-0.15\conf")
$owwExists = Test-Path (Join-Path $RepoRoot "models\hey_jarvis_v0.1.onnx")
Write-Host ("  Vosk English model: " + $(if ($voskExists) { "FOUND" } else { "MISSING (see models/README.md)" }))
Write-Host ("  openWakeWord model: " + $(if ($owwExists) { "FOUND" } else { "MISSING (see models/README.md)" }))

# 4. Restore and build .NET solution
Write-Host "[4/5] Restoring and building JarvisLite.sln (Release)..." -ForegroundColor Cyan
if (Get-Process -Name "JarvisLite.App" -ErrorAction SilentlyContinue) {
    throw "JARVIS Lite is currently running. Close it first before rebuilding."
}
dotnet restore JarvisLite.sln
if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed." }
dotnet build JarvisLite.sln -c Release --no-restore
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed." }

# 5. Run automated tests
if (-not $SkipTests) {
    Write-Host "[5/5] Running automated tests..." -ForegroundColor Cyan
    dotnet test JarvisLite.sln -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw "Automated tests failed." }
} else {
    Write-Host "[5/5] Skipping automated tests (-SkipTests)." -ForegroundColor Gray
}

Write-Host ""
Write-Host "Setup complete! Start the app with: .\scripts\start.ps1" -ForegroundColor Green
