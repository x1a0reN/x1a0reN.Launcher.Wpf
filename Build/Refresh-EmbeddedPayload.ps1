[CmdletBinding()]
param(
    [string]$AswDebugRoot,
    [string]$Configuration = 'Debug',
    [string]$MSBuildPath =
        'D:\Program Files\Visual Studio 2026\MSBuild\Current\Bin\MSBuild.exe',
    [switch]$SkipBuild
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($AswDebugRoot)) {
    $launcherRoot = Split-Path -Parent $PSScriptRoot
    $AswDebugRoot = Join-Path (Split-Path -Parent $launcherRoot) 'ASWDEBUG'
}

$project = Join-Path $AswDebugRoot 'ASWDEBUG.csproj'
if (-not (Test-Path -LiteralPath $project -PathType Leaf)) {
    throw "Main ASWDEBUG project not found: $project"
}

if (-not $SkipBuild) {
    if (-not (Test-Path -LiteralPath $MSBuildPath -PathType Leaf)) {
        throw "MSBuild not found: $MSBuildPath"
    }

    & $MSBuildPath $project /t:Build /m /v:minimal `
        "/p:Configuration=$Configuration" /p:DeployToGame=false
    if ($LASTEXITCODE -ne 0) {
        throw "Main ASWDEBUG build failed with exit code $LASTEXITCODE."
    }
}

$payloadRoot = Join-Path (Split-Path -Parent $PSScriptRoot) 'Payload'
$sources = @{
    '0Harmony.dll' = Join-Path $AswDebugRoot 'Lib\0Harmony.dll'
    'Mono.Cecil.dll' = Join-Path $AswDebugRoot 'Lib\Mono.Cecil.dll'
    'BouncyCastle.Crypto.dll' =
        Join-Path $AswDebugRoot 'Lib\BouncyCastle.Crypto.dll'
    'ASWDEBUG.dll' =
        Join-Path $AswDebugRoot ("bin\{0}\ASWDEBUG.dll" -f $Configuration)
}

if (-not (Test-Path -LiteralPath $payloadRoot -PathType Container)) {
    New-Item -ItemType Directory -Path $payloadRoot | Out-Null
}

foreach ($fileName in @(
    '0Harmony.dll',
    'Mono.Cecil.dll',
    'BouncyCastle.Crypto.dll',
    'ASWDEBUG.dll'
)) {
    $source = $sources[$fileName]
    $destination = Join-Path $payloadRoot $fileName
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
        throw "Payload source not found: $source"
    }

    Copy-Item -LiteralPath $source -Destination $destination -Force
    $sourceHash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
    $destinationHash =
        (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash
    if ($sourceHash -ne $destinationHash) {
        throw "Payload hash mismatch after copy: $fileName"
    }

    Write-Host "$fileName $destinationHash"
}

Write-Host "Embedded payload refreshed from main ASWDEBUG: $AswDebugRoot"
