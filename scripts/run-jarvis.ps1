<#
.SYNOPSIS
    One-click setup and launcher for JARVIS Lite – Wake Word Edition.
    On first run: verifies .NET 10, optionally downloads & SHA-256 verifies offline Vosk models
    (only after explicit user confirmation), and publishes a standalone app into .\publish\.
    On subsequent runs: launches .\publish\JarvisLite.App.exe immediately without rebuilding.
.PARAMETER Rebuild
    Forces re-publishing the standalone executable in .\publish\.
.PARAMETER SkipModelPrompt
    Skips interactive model download prompts (useful for CI/unattended checks).
.PARAMETER BuildOnly
    Completes setup and publish without launching the desktop window.
#>
[CmdletBinding()]
param(
    [switch]$Rebuild,
    [switch]$SkipModelPrompt,
    [switch]$BuildOnly
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $RepoRoot

Write-Host ""
Write-Host "==============================================" -ForegroundColor Cyan
Write-Host "  JARVIS Lite - One-Click Setup & Launcher" -ForegroundColor Cyan
Write-Host "==============================================" -ForegroundColor Cyan
Write-Host ""

# 1. Refuse elevated warning
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if ($isAdmin) {
    Write-Warning "JARVIS Lite is designed to run as a standard user (not Administrator)."
}

# 2. Verify .NET 10 SDK (required for first-time publish)
$publishDir = Join-Path $RepoRoot "publish"
$publishExe = Join-Path $publishDir "JarvisLite.App.exe"
$needsPublish = $Rebuild -or (-not (Test-Path $publishExe))

if ($needsPublish) {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw ".NET 10 SDK is not installed. Download from: https://dotnet.microsoft.com/download/dotnet/10.0"
    }
    $sdks = dotnet --list-sdks
    if (-not ($sdks | Where-Object { $_ -match '^10\.' })) {
        throw ".NET 10 SDK is required. Download from: https://dotnet.microsoft.com/download/dotnet/10.0"
    }
    Write-Host "[1/3] .NET 10 SDK verified." -ForegroundColor Green
} else {
    Write-Host "[1/3] Standalone build found at .\publish\JarvisLite.App.exe" -ForegroundColor Green
}

# 3. Check required local offline Vosk models (explicit confirmation before any download)
$modelsDir = Join-Path $RepoRoot "models"
$modelSpecs = @(
    @{
        Name = "Vosk English Model (vosk-model-small-en-us-0.15, ~40 MB)"
        Folder = "vosk-model-small-en-us-0.15"
        Url = "https://alphacephei.com/vosk/models/vosk-model-small-en-us-0.15.zip"
        Sha256 = "30f26242c4eb449f948e42cb302dd7a686cb29a3423a8367f99ff41780942498"
        Required = $true
    },
    @{
        Name = "Vosk Hindi Model (vosk-model-small-hi-0.22, ~42 MB)"
        Folder = "vosk-model-small-hi-0.22"
        Url = "https://alphacephei.com/vosk/models/vosk-model-small-hi-0.22.zip"
        Sha256 = "7c50a10866889f0ac21d912c20537a055a597ed09fc1d3e5bcd798f9f0017e48"
        Required = $false
    }
)

Write-Host "[2/3] Checking local offline speech models..." -ForegroundColor Cyan
foreach ($m in $modelSpecs) {
    $targetDir = Join-Path $modelsDir $m.Folder
    if ((Test-Path (Join-Path $targetDir "conf")) -and ((Test-Path (Join-Path $targetDir "am")) -or (Test-Path (Join-Path $targetDir "final.mdl")))) {
        Write-Host "  OK: $($m.Folder)" -ForegroundColor Green
        continue
    }

    Write-Host "  MISSING: $($m.Name)" -ForegroundColor Yellow
    if ($SkipModelPrompt) {
        continue
    }

    $answer = Read-Host "  Download and verify SHA-256 now from official alphacephei.com? [Y/n]"
    if ([string]::IsNullOrWhiteSpace($answer) -or $answer -match '^[Yy]') {
        New-Item -ItemType Directory -Force -Path $modelsDir | Out-Null
        $tmpZip = Join-Path $modelsDir "_tmp_$($m.Folder).zip"
        try {
            Write-Host "  Downloading $($m.Url)..." -ForegroundColor Gray
            Invoke-WebRequest -Uri $m.Url -OutFile $tmpZip -UseBasicParsing
            $actualHash = (Get-FileHash -Algorithm SHA256 $tmpZip).Hash.ToLowerInvariant()
            if ($actualHash -ne $m.Sha256) {
                throw "SHA-256 mismatch for $($m.Folder)! Expected $($m.Sha256), got $actualHash."
            }
            Write-Host "  SHA-256 verified! Extracting..." -ForegroundColor Green
            Expand-Archive -Path $tmpZip -DestinationPath $modelsDir -Force
            Write-Host "  Installed: $targetDir" -ForegroundColor Green
        }
        finally {
            if (Test-Path $tmpZip) { Remove-Item -Force $tmpZip }
        }
    } else {
        Write-Host "  Skipped $($m.Folder). See models\README.md for manual installation." -ForegroundColor Gray
    }
}

# 4. Publish standalone executable once (so user never needs to run the whole solution!)
if ($needsPublish) {
    if (Get-Process -Name "JarvisLite.App" -ErrorAction SilentlyContinue) {
        throw "JARVIS Lite is currently running. Close it first before rebuilding."
    }

    Write-Host "[3/3] Publishing standalone app to .\publish\ (first run only)..." -ForegroundColor Cyan
    $appProj = Join-Path $RepoRoot "src\JarvisLite.App\JarvisLite.App.csproj"
    dotnet publish $appProj -c Release -r win-x64 --self-contained false -p:Platform=x64 -o $publishDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }
    Write-Host "  Standalone app published successfully!" -ForegroundColor Green
} else {
    Write-Host "[3/3] Skipping publish (already built). Pass -Rebuild to update." -ForegroundColor Gray
}

if ($BuildOnly) {
    Write-Host ""
    Write-Host "Build ready: $publishExe" -ForegroundColor Green
    exit 0
}

Write-Host ""
Write-Host "Launching JARVIS Lite..." -ForegroundColor Green
Start-Process -FilePath $publishExe -WorkingDirectory $publishDir
Write-Host "Done! You can now double-click Run-JarvisLite.bat or .\publish\JarvisLite.App.exe anytime." -ForegroundColor Cyan
