<#
.SYNOPSIS
    Starts JARVIS Lite – Wake Word Edition as a standard (non-elevated) user.
.PARAMETER Configuration
    Build configuration to launch (Debug or Release). Defaults to Release.
#>
[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $RepoRoot

# Refuse to silently encourage Administrator execution.
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if ($isAdmin) {
    Write-Warning "JARVIS Lite is designed to run as a standard user, NOT as Administrator."
}

$exePathX64 = Join-Path $RepoRoot "src\JarvisLite.App\bin\x64\$Configuration\net10.0-windows\JarvisLite.App.exe"
$exePathAny = Join-Path $RepoRoot "src\JarvisLite.App\bin\$Configuration\net10.0-windows\JarvisLite.App.exe"
$exePath = if (Test-Path $exePathX64) { $exePathX64 } else { $exePathAny }

if (-not (Test-Path $exePath)) {
    Write-Host "Executable not found for $Configuration. Building first..." -ForegroundColor Yellow
    dotnet build JarvisLite.sln -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw "Build failed." }
    $exePath = if (Test-Path $exePathX64) { $exePathX64 } else { $exePathAny }
}

Write-Host "Starting JARVIS Lite ($Configuration)..." -ForegroundColor Green
Start-Process -FilePath $exePath -WorkingDirectory (Split-Path -Parent $exePath)
