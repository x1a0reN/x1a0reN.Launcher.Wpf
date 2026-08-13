[CmdletBinding()]
param(
    [string]$MSBuildPath =
        'D:\Program Files\Visual Studio 2026\MSBuild\Current\Bin\MSBuild.exe',

    [string]$DotNetPath
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $projectRoot 'x1a0reN.Launcher.Wpf.csproj'
$toolManifest = Join-Path $projectRoot '.config\dotnet-tools.json'
$frameworkReferencePath =
    'C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
$expectedVersion = '0.1.22.0'
$obfuscarVersion = '2.2.50'

if ([string]::IsNullOrWhiteSpace($DotNetPath)) {
    $command = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($null -ne $command) {
        $DotNetPath = $command.Source
    }
    else {
        $DotNetPath = 'C:\Program Files\dotnet\dotnet.exe'
    }
}

foreach ($required in @(
    $MSBuildPath,
    $DotNetPath,
    $projectPath,
    $toolManifest,
    (Join-Path $frameworkReferencePath 'PresentationFramework.dll')
)) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) {
        throw "Required protected-release tool or input not found: $required"
    }
}

$runId = Get-Date -Format 'yyyyMMdd_HHmmss_fff'
$runRoot = Join-Path $projectRoot ('artifacts\ProtectedLauncher\' + $runId)
$rawRoot = Join-Path $runRoot 'raw'
$objRoot = Join-Path $runRoot 'obj'
$obfuscatedRoot = Join-Path $runRoot 'obfuscated'
$publishRoot = Join-Path $runRoot 'publish'
$verifyRoot = Join-Path $runRoot 'verify'

foreach ($directory in @(
    $runRoot,
    $rawRoot,
    $objRoot,
    $obfuscatedRoot,
    $publishRoot,
    $verifyRoot
)) {
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
}

& $MSBuildPath $projectPath /t:Build /p:Configuration=Protected `
    /p:Platform=x86 "/p:OutputPath=$rawRoot\" `
    "/p:IntermediateOutputPath=$objRoot\" /m /v:minimal
if ($LASTEXITCODE -ne 0) {
    throw "Protected intermediate build failed: $LASTEXITCODE"
}

$rawAssembly = Join-Path $rawRoot 'x1a0reN.Launcher.exe'
if (-not (Test-Path -LiteralPath $rawAssembly -PathType Leaf)) {
    throw "Protected intermediate assembly was not produced: $rawAssembly"
}
if (Get-ChildItem -LiteralPath $rawRoot -Filter '*.pdb' -File) {
    throw "Protected intermediate output unexpectedly contains a PDB: $rawRoot"
}

Push-Location $projectRoot
try {
    & $DotNetPath tool restore --tool-manifest $toolManifest
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet tool restore failed: $LASTEXITCODE"
    }
    $toolVersion = (& $DotNetPath tool run obfuscar.console -V | Out-String)
    if ($LASTEXITCODE -ne 0 -or
        $toolVersion.IndexOf($obfuscarVersion, [StringComparison]::Ordinal) -lt 0) {
        throw "Unexpected Obfuscar version: $toolVersion"
    }
}
finally {
    Pop-Location
}

$mappingPath = Join-Path $runRoot 'obfuscation-map.xml'
$configPath = Join-Path $runRoot 'obfuscar.xml'
$xmlSettings = New-Object Xml.XmlWriterSettings
$xmlSettings.Indent = $true
$xmlSettings.Encoding = New-Object Text.UTF8Encoding($false)
$writer = [Xml.XmlWriter]::Create($configPath, $xmlSettings)
try {
    $writer.WriteStartDocument()
    $writer.WriteStartElement('Obfuscator')

    $variables = [ordered]@{
        InPath = $rawRoot
        OutPath = $obfuscatedRoot
        LogFile = $mappingPath
        XmlMapping = 'true'
        RegenerateDebugInfo = 'false'
        MarkedOnly = 'false'
        KeepPublicApi = 'true'
        HidePrivateApi = 'true'
        RenameProperties = 'false'
        RenameEvents = 'false'
        RenameFields = 'false'
        ReuseNames = 'true'
        UseUnicodeNames = 'false'
        HideStrings = 'true'
        OptimizeMethods = 'false'
        SuppressIldasm = 'true'
        AnalyzeXaml = 'true'
        SkipSpecialName = 'true'
        SkipGenerated = 'true'
    }
    foreach ($item in $variables.GetEnumerator()) {
        $writer.WriteStartElement('Var')
        $writer.WriteAttributeString('name', [string]$item.Key)
        $writer.WriteAttributeString('value', [string]$item.Value)
        $writer.WriteEndElement()
    }

    $writer.WriteStartElement('AssemblySearchPath')
    $writer.WriteAttributeString('path', $frameworkReferencePath)
    $writer.WriteEndElement()

    $writer.WriteStartElement('Module')
    $writer.WriteAttributeString('file', $rawAssembly)

    # The harness reflects this type by name. Its implementation remains eligible
    # for member renaming except for the two reflected entry points below.
    $writer.WriteStartElement('SkipType')
    $writer.WriteAttributeString(
        'name',
        'X1a0reN.Launcher.Injection.MonoRemoteInjector')
    $writer.WriteAttributeString('skipMethods', 'false')
    $writer.WriteAttributeString('skipFields', 'false')
    $writer.WriteAttributeString('skipProperties', 'false')
    $writer.WriteAttributeString('skipEvents', 'false')
    $writer.WriteEndElement()

    $preservedMethods = @(
        'Open',
        'Inject',
        'Window_Loaded',
        'Window_Closing',
        'TitleBar_MouseLeftButtonDown',
        'MinimizeButton_Click',
        'CloseButton_Click',
        'PasteButton_Click',
        'LicenseTextBox_TextChanged',
        'LicenseTextBox_KeyDown',
        'HelpButton_Click',
        'LoginButton_Click',
        'TrialClaimButton_Click',
        'AnnouncementCard_MouseEnter',
        'AnnouncementCard_MouseLeave',
        'AnnouncementFrontCard_MouseLeftButtonUp',
        'AnnouncementPreviousButton_Click',
        'AnnouncementNextButton_Click',
        'SuccessCloseButton_Click',
        'AnnouncementDialogCloseButton_Click',
        'AnnouncementDialogAcknowledgeButton_Click',
        'UpdateCloseButton_Click',
        'UpdateLaterButton_Click',
        'UpdateNowButton_Click',
        'CreateRoundRectRgn',
        'CreateRectRgn',
        'DeleteObject',
        'SetWindowRgn',
        'GetWindowRect',
        'OpenProcess',
        'QueryFullProcessImageName',
        'CloseHandle',
        'VirtualAllocEx',
        'VirtualFreeEx',
        'WriteProcessMemory',
        'ReadProcessMemory',
        'FlushInstructionCache',
        'CreateRemoteThread',
        'WaitForSingleObject',
        'LoadLibraryEx',
        'FreeLibrary',
        'GetProcAddress',
        'LoadLibrary',
        'vg_sdk_protocol_version',
        'vg_sdk_list_public_software_announcements',
        'vg_sdk_get_public_trial_campaign',
        'vg_sdk_claim_public_trial_campaign',
        'vg_sdk_last_error_diagnostic',
        'vg_sdk_windows_client_new',
        'vg_sdk_client_free',
        'vg_sdk_client_activate',
        'vg_sdk_client_create_session',
        'vg_sdk_client_refresh',
        'vg_sdk_client_verify',
        'vg_sdk_client_download_artifact',
        'vg_sdk_client_logout',
        'vg_sdk_buffer_free'
    )
    $escapedMethods = $preservedMethods | ForEach-Object {
        [Regex]::Escape($_)
    }
    $writer.WriteStartElement('SkipMethod')
    $writer.WriteAttributeString('type', '*')
    $writer.WriteAttributeString(
        'rx',
        '^(' + ($escapedMethods -join '|') + ')$')
    $writer.WriteEndElement()

    $writer.WriteEndElement()
    $writer.WriteEndElement()
    $writer.WriteEndDocument()
}
finally {
    $writer.Dispose()
}

Push-Location $projectRoot
try {
    & $DotNetPath tool run obfuscar.console '-v:minimal' $configPath
    if ($LASTEXITCODE -ne 0) {
        throw "Obfuscar failed: $LASTEXITCODE"
    }
}
finally {
    Pop-Location
}

$obfuscatedAssembly = Join-Path $obfuscatedRoot 'x1a0reN.Launcher.exe'
if (-not (Test-Path -LiteralPath $obfuscatedAssembly -PathType Leaf)) {
    throw "Obfuscar did not produce the protected assembly: $obfuscatedAssembly"
}

$publishedAssembly = Join-Path $publishRoot 'x1a0reN.Launcher.exe'
Copy-Item -LiteralPath $obfuscatedAssembly -Destination $publishedAssembly

& (Join-Path $PSScriptRoot 'Verify-ProtectedRelease.ps1') `
    -RawAssembly $rawAssembly `
    -ProtectedAssembly $publishedAssembly `
    -MappingFile $mappingPath `
    -ExpectedVersion $expectedVersion `
    -WorkRoot $verifyRoot

$stableRoot = Join-Path $projectRoot 'bin\Protected'
New-Item -ItemType Directory -Path $stableRoot -Force | Out-Null
$stableAssembly = Join-Path $stableRoot 'x1a0reN.Launcher.exe'
if (Test-Path -LiteralPath $stableAssembly -PathType Leaf) {
    $oldHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $stableAssembly).Hash
    $newHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $publishedAssembly).Hash
    if (-not [string]::Equals(
        $oldHash,
        $newHash,
        [StringComparison]::OrdinalIgnoreCase)) {
        $backupRoot = Join-Path $stableRoot ('backups\' + $runId)
        New-Item -ItemType Directory -Path $backupRoot -Force | Out-Null
        Copy-Item -LiteralPath $stableAssembly -Destination $backupRoot
    }
}
Copy-Item -LiteralPath $publishedAssembly -Destination $stableAssembly -Force

$stableHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $stableAssembly).Hash
$stableItem = Get-Item -LiteralPath $stableAssembly
$signature = Get-AuthenticodeSignature -LiteralPath $stableAssembly
$vmpCommand = Get-Command VMProtect_Con.exe -ErrorAction SilentlyContinue
$manifest = [ordered]@{
    format = 'x1a0ren-launcher-protected-release-v1'
    generated_at_utc = [DateTime]::UtcNow.ToString('o')
    configuration = 'Protected|x86'
    target_framework = '.NET Framework 4.8'
    assembly_version = $expectedVersion
    obfuscator = 'Obfuscar ' + $obfuscarVersion
    vmprotect = [ordered]@{
        applied = $false
        cli_detected = $null -ne $vmpCommand
        reason = 'A licensed VMProtect CLI and reviewed per-method project are required.'
    }
    payload = [ordered]@{
        path = 'bin/Protected/x1a0reN.Launcher.exe'
        bytes = $stableItem.Length
        sha256 = $stableHash
        pdb_published = $false
        authenticode_status = [string]$signature.Status
    }
    run = [ordered]@{
        id = $runId
        evidence = 'artifacts/ProtectedLauncher/' + $runId
        mapping = 'artifacts/ProtectedLauncher/' + $runId +
            '/obfuscation-map.xml'
    }
    residual_risk =
        'An authorized Mono assembly remains dumpable from the target process. Use P2 watermarking and P3 server-side logic for durable control.'
}
$manifestPath = Join-Path $stableRoot 'x1a0reN.Launcher.release.json'
$manifest | ConvertTo-Json -Depth 5 | Set-Content `
    -LiteralPath $manifestPath -Encoding UTF8

Write-Host "Protected release passed: $stableAssembly"
Write-Host "SHA-256: $stableHash"
Write-Host "Evidence: $runRoot"
Write-Output $stableAssembly
