<#
.SYNOPSIS
    Builds a self-contained, single-file PrintSync release and (optionally) an Inno Setup installer.
.PARAMETER Version
    Version string, e.g. 1.0.0 (defaults to the version in PrintSync.csproj).
.PARAMETER SkipInstaller
    Skip iscc if Inno Setup is not installed.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\build-release.ps1 -Version 1.0.0
#>
param(
    [string]$Version = "1.0.0",
    [switch]$SkipInstaller
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$publishDir = Join-Path $root "publish\win-x64"
$artifactsDir = Join-Path $root "artifacts"
$project = Join-Path $root "src\PrintSync\PrintSync.csproj"

Write-Host "==> Running tests" -ForegroundColor Cyan
dotnet test (Join-Path $root "PrintSync.slnx") --nologo
if ($LASTEXITCODE -ne 0) { throw "Tests failed." }

Write-Host "==> Publishing self-contained single-file (win-x64)" -ForegroundColor Cyan
if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }
dotnet publish $project -c Release -o $publishDir -p:Version=$Version --nologo
if ($LASTEXITCODE -ne 0) { throw "Publish failed." }

New-Item -ItemType Directory -Force $artifactsDir | Out-Null
$zipPath = Join-Path $artifactsDir "PrintSync-$Version-win-x64.zip"
if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
Compress-Archive -Path (Join-Path $publishDir "*") -DestinationPath $zipPath
Write-Host "==> Portable zip: $zipPath" -ForegroundColor Green

if (-not $SkipInstaller) {
    $iscc = (Get-Command iscc -ErrorAction SilentlyContinue).Source
    if (-not $iscc) {
        $iscc = @(
            "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
            "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
        ) | Where-Object { Test-Path $_ } | Select-Object -First 1
    }
    if ($iscc) {
        Write-Host "==> Building Inno Setup installer" -ForegroundColor Cyan
        & $iscc "/DMyAppVersion=$Version" (Join-Path $root "installer\PrintSync.iss")
        if ($LASTEXITCODE -ne 0) { throw "Installer build failed." }
    } else {
        Write-Host "!! Inno Setup (iscc) not found; skipping installer. Use -SkipInstaller to silence." -ForegroundColor Yellow
    }
}

Write-Host "==> Done. Artifacts in $artifactsDir" -ForegroundColor Green
Get-ChildItem $artifactsDir | Select-Object Name,Length
