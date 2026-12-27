#requires -Version 5.1
<#
.SYNOPSIS
  Starts the viewer against the live grid with a smoke-test account, for live GUI and renderer checks
  through the diagnostics port.

.DESCRIPTION
  The credential file lives under %LOCALAPPDATA%\LibFopSLop\smoke-test.json and is never copied into the
  repository. Each client stores a DPAPI-protected, password-equivalent MD5 digest (not plaintext). This
  script unprotects it in memory and hands it to the viewer's auto-login test hook through
  LIBFOPSLOP_VIEWER_TEST_USER / _DIGEST / _START. Typing the digest into the login form would hash it a
  second time and the grid would reject it. Never print the digest.

  The viewer runs with an isolated settings file (deleted by the viewer on exit), so the developer's
  saved settings are untouched. Live testing happens only in Ahern or Dore.

  Stop only the process this script started: `Stop-Process -Id <pid>` with the printed pid.

.PARAMETER Port
  Diagnostics port. Default 18767 (the fixture uses 18766). tools/sl.ps1 defaults to 18767.

.PARAMETER ClientIndex
  Index into smoke-test.json `clients` (0 = badcoder, the primary; 1 = nopbot, the usual peer).

.PARAMETER SecondClientIndex
  Also hands over this account (LIBFOPSLOP_VIEWER_TEST_USER_2 / _DIGEST_2), so the diagnostics action `signInAs` can
  change accounts in the running viewer.

.PARAMETER Start
  Start location such as 'Ahern/128/128/30' or 'last'. Defaults to the account's stored location.

.PARAMETER SettingsJson
  Preloaded preferences for the isolated settings file, e.g. '{"WorldTonemap":true}'.

.PARAMETER Configuration
  Build configuration to launch. Default Release, so measurements use optimised code; the test hooks
  work in Release whenever the diagnostics port is set (which this script always does).

.PARAMETER WaitConnected
  Poll /status until session.connected is true (up to -TimeoutSeconds), then print the region.

.PARAMETER LogOutput
  Redirect the viewer's stdout/stderr to agent-temp/live-viewer-<port>.out.log / .err.log.

.PARAMETER ExePath
  Start this viewer executable instead of the build output (for example a published ReadyToRun build).

.EXAMPLE
  tools/start-live-viewer.ps1 -Start 'Ahern/128/128/30' -WaitConnected
#>
param(
    [int]$Port = 18767,
    [int]$ClientIndex = 0,
    [int]$SecondClientIndex = -1,
    [string]$Start,
    [string]$SettingsJson = '{}',
    # An existing settings file to use as it is, to run two viewers with one file as two windows of a user do
    [string]$SharedSettings,
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$WaitConnected,
    [int]$TimeoutSeconds = 120,
    [switch]$LogOutput,
    [string]$ExePath
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSCommandPath)
$exe = Join-Path $repo "LibFopSLop.Avalonia\bin\$Configuration\net11.0\LibFopSLop.Avalonia.exe"
if ($ExePath) {
    $exe = (Resolve-Path -LiteralPath $ExePath).Path
}
if (-not (Test-Path $exe)) {
    throw "Build LibFopSLop.Avalonia ($Configuration) before starting the live viewer."
}

$credentialPath = Join-Path $env:LOCALAPPDATA 'LibFopSLop\smoke-test.json'
if (-not (Test-Path $credentialPath)) {
    throw "Smoke-test credentials not found at $credentialPath."
}

$credentials = Get-Content -LiteralPath $credentialPath -Raw | ConvertFrom-Json
$client = @($credentials.clients)[$ClientIndex]
if ($null -eq $client) {
    throw "No client at index $ClientIndex."
}

Add-Type -AssemblyName System.Security
$encrypted = [Convert]::FromBase64String([string]$client.protectedPassword)
$digest = [System.Security.Cryptography.ProtectedData]::Unprotect(
    $encrypted, $null, [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
if ($digest.Length -ne 16) {
    throw "Expected a 16-byte credential digest, got $($digest.Length) bytes."
}

$startLocation = if ([string]::IsNullOrWhiteSpace($Start)) {
    if ([string]::IsNullOrWhiteSpace($client.location)) { 'last' } else { [string]$client.location }
} else {
    $Start
}

$settingsPath = Join-Path ([System.IO.Path]::GetTempPath()) "fopslop-live-settings-$Port.json"
if ($SharedSettings) { $settingsPath = (Resolve-Path -LiteralPath $SharedSettings).Path }
else { $SettingsJson | Set-Content -LiteralPath $settingsPath -Encoding utf8 }
$env:LIBFOPSLOP_VIEWER_TEST_SETTINGS = $settingsPath
$env:LIBFOPSLOP_DIAGNOSTICS_PORT = [string]$Port
Remove-Item Env:LIBFOPSLOP_WORLD_FIXTURE -ErrorAction SilentlyContinue

$env:LIBFOPSLOP_VIEWER_TEST_USER = [string]$client.username
$env:LIBFOPSLOP_VIEWER_TEST_DIGEST = [Convert]::ToBase64String($digest)
$env:LIBFOPSLOP_VIEWER_TEST_START = $startLocation
[Array]::Clear($digest, 0, $digest.Length)
if ($SecondClientIndex -ge 0) {
    $second = @($credentials.clients)[$SecondClientIndex]
    $digest = [System.Security.Cryptography.ProtectedData]::Unprotect(
        [Convert]::FromBase64String([string]$second.protectedPassword), $null, [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
    $env:LIBFOPSLOP_VIEWER_TEST_USER_2 = [string]$second.username
    $env:LIBFOPSLOP_VIEWER_TEST_DIGEST_2 = [Convert]::ToBase64String($digest)
    [Array]::Clear($digest, 0, $digest.Length)
}

try {
    if ($LogOutput) {
        $logDirectory = Join-Path $repo 'agent-temp'
        if (-not (Test-Path $logDirectory)) {
            New-Item -ItemType Directory -Path $logDirectory | Out-Null
        }
        $process = Start-Process -FilePath $exe -PassThru `
            -RedirectStandardOutput (Join-Path $logDirectory "live-viewer-$Port.out.log") `
            -RedirectStandardError (Join-Path $logDirectory "live-viewer-$Port.err.log")
    }
    else {
        $process = Start-Process -FilePath $exe -PassThru
    }
}
finally {
    Remove-Item Env:LIBFOPSLOP_VIEWER_TEST_DIGEST_2, Env:LIBFOPSLOP_VIEWER_TEST_USER_2, Env:LIBFOPSLOP_VIEWER_TEST_DIGEST, Env:LIBFOPSLOP_VIEWER_TEST_USER, Env:LIBFOPSLOP_VIEWER_TEST_START -ErrorAction SilentlyContinue
}

if (-not $WaitConnected) {
    "pid=$($process.Id) port=$Port start=$startLocation"
    return
}

$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
while ((Get-Date) -lt $deadline) {
    if ($process.HasExited) {
        throw "Viewer pid $($process.Id) exited with code $($process.ExitCode) before connecting."
    }

    try {
        $status = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/status" -TimeoutSec 3
        if ($status.session.connected -eq $true) {
            "pid=$($process.Id) port=$Port start=$startLocation region=$($status.session.region)"
            return
        }
    }
    catch {
    }

    Start-Sleep -Milliseconds 1000
}

throw "Viewer pid $($process.Id) did not connect within $TimeoutSeconds s (still running; stop it by pid if unwanted)."
