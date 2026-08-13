[CmdletBinding()]
param(
    [string]$GameData = "$env:LOCALAPPDATA\ASWII\Data",
    [string]$LauncherAssembly
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$testRoot = $PSScriptRoot
$projectRoot = Split-Path -Parent (Split-Path -Parent $testRoot)
if ([string]::IsNullOrWhiteSpace($LauncherAssembly)) {
    $LauncherAssembly = Join-Path $projectRoot 'bin\Release\x1a0reN.Launcher.exe'
}

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$payloadCsc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v3.5\csc.exe'
$powershell32 = Join-Path $env:WINDIR (
    'SysWOW64\WindowsPowerShell\v1.0\powershell.exe')
$monoDirectory = Join-Path $GameData 'ASWII_Data\Mono'
$managedDirectory = Join-Path $GameData 'ASWII_Data\Managed'
$mscorlib = Join-Path $managedDirectory 'mscorlib.dll'

foreach ($required in @(
    $csc,
    $payloadCsc,
    $powershell32,
    (Join-Path $monoDirectory 'mono.dll'),
    $mscorlib,
    $LauncherAssembly
)) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) {
        throw "Required harness input not found: $required"
    }
}

$runRoot = Join-Path $projectRoot (
    'artifacts\MonoInjectorHarness\' +
    (Get-Date -Format 'yyyyMMdd_HHmmss_fff'))
New-Item -ItemType Directory -Path $runRoot | Out-Null

$hostAssembly = Join-Path $runRoot 'MonoHost.exe'
$helperAssembly = Join-Path $runRoot 'InjectorHarnessHelper.dll'
$testAssembly = Join-Path $runRoot 'InjectorHarnessPayload.dll'
$readyFile = Join-Path $runRoot 'host.ready'
$markerFile = Join-Path $runRoot 'injection.marker'
$stdoutFile = Join-Path $runRoot 'host.stdout.log'
$stderrFile = Join-Path $runRoot 'host.stderr.log'

& $csc /nologo /target:exe /platform:x86 "/out:$hostAssembly" (
    Join-Path $testRoot 'MonoHost.cs')
if ($LASTEXITCODE -ne 0) {
    throw "Mono host compilation failed: $LASTEXITCODE"
}

foreach ($sourceAndOutput in @(
    @('HelperPayload.cs', $helperAssembly),
    @('TestPayload.cs', $testAssembly)
)) {
    & $payloadCsc /nologo /target:library (
        "/out:$($sourceAndOutput[1])") (
        Join-Path $testRoot $sourceAndOutput[0])
    if ($LASTEXITCODE -ne 0) {
        throw "Payload compilation failed: $($sourceAndOutput[0])"
    }
}

$previousMarker = $env:X1A0REN_INJECTOR_HARNESS_MARKER
$env:X1A0REN_INJECTOR_HARNESS_MARKER = $markerFile
$hostProcess = $null
try {
    $hostProcess = Start-Process -FilePath $hostAssembly -ArgumentList @(
        $monoDirectory,
        $managedDirectory,
        $readyFile
    ) -PassThru -WindowStyle Hidden -RedirectStandardOutput $stdoutFile `
        -RedirectStandardError $stderrFile

    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    while (-not (Test-Path -LiteralPath $readyFile -PathType Leaf) -and
           -not $hostProcess.HasExited -and
           [DateTime]::UtcNow -lt $deadline) {
        Start-Sleep -Milliseconds 100
        $hostProcess.Refresh()
    }

    if (-not (Test-Path -LiteralPath $readyFile -PathType Leaf)) {
        $stderr = if (Test-Path -LiteralPath $stderrFile) {
            Get-Content -LiteralPath $stderrFile -Raw
        }
        else {
            ''
        }
        throw "Mono host did not become ready. stderr=$stderr"
    }

    & $powershell32 -NoProfile -ExecutionPolicy Bypass -File (
        Join-Path $testRoot 'Invoke-Injection.ps1') `
        -ProcessId $hostProcess.Id `
        -LauncherAssembly $LauncherAssembly `
        -HelperAssembly $helperAssembly `
        -TestAssembly $testAssembly
    if ($LASTEXITCODE -ne 0) {
        throw "32-bit injection driver failed: $LASTEXITCODE"
    }

    if (-not (Test-Path -LiteralPath $markerFile -PathType Leaf) -or
        (Get-Content -LiteralPath $markerFile -Raw) -ne 'StartInjected') {
        throw 'Injected StartInjected() did not produce the expected marker.'
    }

    Write-Host "Mono injector harness passed: $runRoot"
    Write-Output $runRoot
}
finally {
    $env:X1A0REN_INJECTOR_HARNESS_MARKER = $previousMarker
    if ($null -ne $hostProcess) {
        $hostProcess.Refresh()
        if (-not $hostProcess.HasExited) {
            $hostProcess.Kill()
            $hostProcess.WaitForExit()
        }
        $hostProcess.Dispose()
    }
}
