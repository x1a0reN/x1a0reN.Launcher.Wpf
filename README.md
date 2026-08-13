# x1a0reN Launcher WPF

WPF verification launcher and x86 Mono runtime loader for ASWII.

## Scope

- .NET Framework 4.8, x86, Windows 7 SP1 through Windows 11.
- The launcher requests administrator elevation because the QQGame-started
  `ASWII.exe` processes run at high integrity and reject cross-integrity module
  inspection and injection.
- VeriGate direct-card activation, device binding, session refresh, and policy
  verification are connected.
- Published software announcements are loaded without a card from
  `/v1/client/software-announcements` when the launcher opens and refreshed from
  `/v1/client/verify` after authorization; only the server-provided title,
  content, severity, and publication time are rendered.
- Public announcements use the embedded SDK's bounded Rustls transport instead
  of Windows SChannel, so legacy machine-wide .NET/PowerShell TLS defaults do not
  control this pre-login request. The SDK tries an explicit direct route first and
  retries through a valid environment proxy only after a transport-level failure.
  If the canonical hostname still has a transport failure, the launcher retries
  the announcement-only route through a separately certified public IP. HTTP and
  protocol failures do not trigger this fallback.
- When selected, the direct-card value is encrypted with Windows DPAPI for the
  current user and prefilled on the next launch.
- The real `%LOCALAPPDATA%\ASWII\Data\ASWII.exe` process must already be
  running before verification starts. Successful verification shows the existing
  success dialog; acknowledging it hides the window and injects that exact existing
  process. The launcher does not wait for a game started later.
- Once the game's Mono root domain is ready, the launcher downloads and verifies
  the currently published encrypted core through VeriGate, then loads it together
  with the embedded `0Harmony.dll`, `Mono.Cecil.dll`, and
  `BouncyCastle.Crypto.dll` images through Mono and invokes
  `Doorstop.Entrypoint.StartInjected()`.
- The former launcher dashboard files are preserved as source history but are
  excluded from the project and executable.

## Network verification

The public VeriGate IDs are configured in `Services\VeriGateOptions.cs`. They must
match the tenant, application, environment, card product, and published policy
configured by the server. The direct-card secret is entered by the user and is never
compiled into the launcher.

The x86 native VeriGate SDK is embedded in the launcher resource section. At runtime
it is hash-verified and extracted to a versioned
`%LOCALAPPDATA%\x1a0reN.Launcher\Native` cache before loading. The build output and
distributed application therefore contain only `x1a0reN.Launcher.exe`; no DLL is
required beside it.

## Game payload

The main-branch ASWDEBUG core is not embedded in `x1a0reN.Launcher.exe`. The
launcher obtains the published P1 ciphertext after authorization, verifies the
signed manifest, opens the device-bound content key, and decrypts the core only
for the current injection attempt. A mirror-capable SDK may use the server-verified
Lanzou ciphertext URL first and the authenticated private object URL as fallback;
both sources are subject to the same size, SHA-256, VGCH and manifest checks.

Just before injection, the three dependency resources are staged below
`%LOCALAPPDATA%\Microsoft\CLR_v4.0\NativeCache`, read into memory, loaded with
`mono_image_open_from_data_full`, and removed immediately after the injection
attempt. The target process does not load the payload assemblies from their staged
file paths.

Refresh the embedded dependency copies from the main ASWDEBUG project:

```powershell
& '.\Build\Refresh-EmbeddedPayload.ps1'
```

Compiling ASWDEBUG produces `ASWDEBUG.dll`. Publishing that DLL in VeriGate creates
the authoritative encrypted object and automatically downloads its exact
`ASWDEBUG.payload` export. Only this exported `.payload` file may be uploaded to
Lanzou; a locally renamed or separately encrypted DLL will fail the server's
immutable size and SHA-256 verification.

Injection diagnostics are written to
`%LOCALAPPDATA%\x1a0reN.Launcher\injection.log`. Schema 2 records local/UTC time,
process/thread/session correlation, OS/.NET/network/proxy/DNS summaries, SDK load
stages, bounded Rustls outcomes, and expanded exception chains. All persisted and
heartbeat-copied text is redacted for cards, tokens, authorization headers, cookies,
private keys, passwords, and proxy credentials. Request/response bodies are never
logged. After a successful injection the launcher closes; the injected managed
assembly remains active in the game process.

The injector treats only a not-yet-ready Mono runtime as retryable. Any failure after
assembly loading begins is reported back to the login window instead of blindly
loading the same assembly again. Expired authorization is refreshed before the first
injection attempt.

## Injector regression harness

`Tests\MonoInjectorHarness\Run-Harness.ps1` starts a minimal x86 process with the
game's own Mono runtime, exercises the four-image injection path, invokes
`Doorstop.Entrypoint.StartInjected()`, and verifies a marker written by the target
process. It does not start or modify the game process.

```powershell
& '.\Tests\MonoInjectorHarness\Run-Harness.ps1'
```

## Build

```powershell
& 'D:\Program Files\Visual Studio 2026\MSBuild\Current\Bin\MSBuild.exe' `
  '.\x1a0reN.Launcher.Wpf.sln' `
  /t:Build /p:Configuration=Release /p:Platform=x86 /m /v:minimal
```

Output:

```text
bin\Release\x1a0reN.Launcher.exe
```

The normal Release output is an intermediate developer build and must not be
distributed. Build the protected release with the pinned Obfuscar tool instead:

```powershell
& '.\Build\Build-ProtectedRelease.ps1'
```

The script builds `Protected|x86` without a PDB, applies WPF-aware string hiding
and private implementation renaming, verifies the managed entry point, XAML event
handlers, P/Invoke entry points, embedded resources and high-value method renames,
then publishes:

```text
bin\Protected\x1a0reN.Launcher.exe
bin\Protected\x1a0reN.Launcher.release.json
```

The timestamped Obfuscar mapping below `artifacts\ProtectedLauncher` is sensitive
release evidence. Keep it private and do not distribute it with the executable.

VMProtect is not part of this build unless a licensed CLI and a reviewed project
are added later. Do not virtualize the whole WPF application: XAML/BAML startup,
generated event glue, async state machines and P/Invoke-heavy injection code need
compatibility testing. Apply virtualization only to a small set of authorization,
manifest verification and payload orchestration methods, then rerun the WPF startup
check and `Tests\MonoInjectorHarness\Run-Harness.ps1` against the final file.

Obfuscation and virtualization increase reverse-engineering cost; they cannot stop
an authorized managed assembly from being dumped after Mono loads it in the target
process. Per-license P2 watermarking and moving non-exportable behavior to P3 are
the controls for identifying leaked builds and keeping durable capability on the
server.
