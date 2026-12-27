# Build-PublicRelease.ps1 — Builds a standalone, zero-requirement single-file Simple.exe (no .NET 10 runtime needed on user PCs)
param(
    [ValidateSet("Stable", "Beta")]
    [string]$Channel = "Stable",
    [string]$Version = "0.4.0"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$outDir = Join-Path $repoRoot "dist\$Channel-v$Version"
$iconFile = if ($Channel -eq "Beta") { "Assets\SimpleBeta.ico" } else { "Assets\Simple.ico" }

Write-Host "Building Simple ($Channel v$Version) self-contained single-file win-x64..." -ForegroundColor Cyan

if (Test-Path $outDir) { Remove-Item -Recurse -Force $outDir }

dotnet publish (Join-Path $repoRoot "Simple.csproj") `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -p:ApplicationIcon=$iconFile `
    -o $outDir `
    --nologo

if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$exePath = Join-Path $outDir "Simple.exe"
$sizeMb = [Math]::Round((Get-Item $exePath).Length / 1MB, 1)
Write-Host ""
Write-Host "Done! Standalone public build ready:" -ForegroundColor Green
Write-Host "  $exePath ($sizeMb MB — runs on any Windows 10/11 PC without .NET installed)" -ForegroundColor White
