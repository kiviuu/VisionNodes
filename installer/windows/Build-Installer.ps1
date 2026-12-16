# Builds the Windows installer: a self-contained win-x64 publish of the app, checked, then packed by Inno Setup.
#
#   .\installer\windows\Build-Installer.ps1 -Version 1.0.0
#
# Result: artifacts\packages\VisionNodes-<version>-win-x64-setup.exe. Needs the .NET 10 SDK and Inno Setup 6
# (ISCC.exe found in its usual folders, or given with -IsccPath). The release workflow runs the same script.

[CmdletBinding()]
param(
    # "1.0.0" or a pre-release such as "1.0.0-beta.1" (SemVer, as in the git tag without its "v").
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')]
    [string]$Version,

    [string]$IsccPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Write-Step([string]$Message) { Write-Host ""; Write-Host $Message -ForegroundColor Cyan }

$root = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$project = Join-Path $root "VisionNodes.App\VisionNodes.App.csproj"
$script = Join-Path $PSScriptRoot "VisionNodes.iss"
$publishDir = Join-Path $root "artifacts\publish\win-x64"
$outputDir = Join-Path $root "artifacts\packages"
# Windows wants four numbers in the file's version resource; a pre-release suffix has no place there.
$numericVersion = ($Version -split '-')[0] + ".0"

if (-not $IsccPath)
{
    $IsccPath = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    ) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
}
if (-not $IsccPath -or -not (Test-Path -LiteralPath $IsccPath -PathType Leaf))
{
    throw "Inno Setup 6 (ISCC.exe) was not found. Install it from https://jrsoftware.org/isinfo.php or pass -IsccPath."
}

Write-Step "Publishing VisionNodes $Version (self-contained, win-x64)..."
if (Test-Path -LiteralPath $publishDir) { Remove-Item -LiteralPath $publishDir -Recurse -Force }
New-Item -ItemType Directory -Path $outputDir -Force | Out-Null

# Not trimmed and not single-file: nodes, parameters and help are found by reflection, and OpenCV is a native
# library next to the .exe. English only (the app is), and no debug symbols - SkiaSharp's native .pdb files alone
# are over 100 MB, and DebugType=None does not cover the ones that come with packages.
& dotnet publish $project --configuration Release --runtime win-x64 --self-contained true --output $publishDir `
    "-p:Version=$Version" -p:PublishTrimmed=false -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false `
    -p:SatelliteResourceLanguages=en
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }
Get-ChildItem -LiteralPath $publishDir -Filter "*.pdb" -File -Recurse | Remove-Item -Force

Write-Step "Checking the published files..."
# The app, the .NET runtime (self-contained), OpenCV's native library and the license files the licenses require.
$required = @(
    "VisionNodes.App.exe", "VisionNodes.App.dll", "VisionNodes.Core.dll", "hostfxr.dll", "coreclr.dll",
    "OpenCvSharpExtern.dll", "opencv_videoio_ffmpeg4140_64.dll", "LICENSE.md", "THIRD-PARTY-NOTICES.md"
)
foreach ($file in $required)
{
    if (-not (Test-Path -LiteralPath (Join-Path $publishDir $file) -PathType Leaf))
    {
        throw "The publish is incomplete - missing: $file"
    }
    Write-Host "  OK: $file" -ForegroundColor Green
}
if (-not (Get-ChildItem -LiteralPath (Join-Path $publishDir "licenses") -Filter "*.txt" -ErrorAction SilentlyContinue))
{
    throw "The publish is incomplete - the licenses folder is missing or empty."
}
Write-Host "  OK: licenses\" -ForegroundColor Green

Write-Step "Building the installer with Inno Setup..."
& $IsccPath "/DMyAppVersion=$Version" "/DMyAppVersionNumeric=$numericVersion" "/DRepositoryRoot=$root" `
    "/DPublishDir=$publishDir" "/DInstallerOutputDir=$outputDir" $script
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed with exit code $LASTEXITCODE." }

$installer = Join-Path $outputDir "VisionNodes-$Version-win-x64-setup.exe"
if (-not (Test-Path -LiteralPath $installer -PathType Leaf)) { throw "Inno Setup finished, but $installer is missing." }
$hash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
$sizeMb = [Math]::Round((Get-Item -LiteralPath $installer).Length / 1MB, 1)
Write-Host ""
Write-Host "Installer: $installer ($sizeMb MB)" -ForegroundColor Green
Write-Host "SHA-256:   $hash"
