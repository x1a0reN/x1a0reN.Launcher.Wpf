[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][int]$ProcessId,
    [Parameter(Mandatory = $true)][string]$LauncherAssembly,
    [Parameter(Mandatory = $true)][string]$HelperAssembly,
    [Parameter(Mandatory = $true)][string]$TestAssembly
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$assembly = [Reflection.Assembly]::LoadFile(
    [IO.Path]::GetFullPath($LauncherAssembly))
$type = $assembly.GetType(
    'X1a0reN.Launcher.Injection.MonoRemoteInjector',
    $true)
$staticFlags = [Reflection.BindingFlags]'Static,NonPublic'
$instanceFlags = [Reflection.BindingFlags]'Instance,NonPublic'
$open = $type.GetMethod('Open', $staticFlags)
$inject = $type.GetMethod('Inject', $instanceFlags)
$process = [Diagnostics.Process]::GetProcessById($ProcessId)
$injector = $null

try {
    $injector = $open.Invoke($null, @($process))
    [byte[]]$helper = [IO.File]::ReadAllBytes($HelperAssembly)
    [byte[]]$payload = [IO.File]::ReadAllBytes($TestAssembly)
    try {
        $inject.Invoke($injector, @(
            $helper,
            $helper,
            $helper,
            $payload
        )) | Out-Null
    }
    catch [Reflection.TargetInvocationException] {
        throw $_.Exception.InnerException
    }
    finally {
        [Array]::Clear($helper, 0, $helper.Length)
        [Array]::Clear($payload, 0, $payload.Length)
    }
}
finally {
    if ($null -ne $injector) {
        ([IDisposable]$injector).Dispose()
    }
    $process.Dispose()
}
