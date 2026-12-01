param([string]$Version = "")

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$publish = Join-Path $root "publish"
$project = Join-Path $root "Kroki\Kroki.csproj"
$out = Join-Path $PSScriptRoot "out"

if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

$publishArgs = @(
    $project,
    "-c", "Release",
    "-r", "win-x64",
    "--self-contained", "true",
    "-p:PublishSingleFile=false",
    "-p:DebugType=None",
    "-p:DebugSymbols=false",
    "-o", $publish
)
if ($Version) { $publishArgs += "-p:Version=$Version" }

dotnet publish @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
Get-ChildItem $publish -Recurse -File -Filter "*.pdb" | Remove-Item -Force -ErrorAction SilentlyContinue

$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\InnoSetup\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc) {
    Write-Host "Inno Setup 6 not found. Self-contained build is ready in publish."
    exit 0
}

New-Item -ItemType Directory -Force -Path $out | Out-Null
$isccArgs = @((Join-Path $PSScriptRoot "kroki.iss"))
if ($Version) { $isccArgs = @("/DAppVersion=$Version") + $isccArgs }

& $iscc @isccArgs
if ($LASTEXITCODE -ne 0) { throw "ISCC failed" }
Write-Host "Installer ready in installer\out"
