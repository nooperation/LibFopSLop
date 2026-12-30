#requires -Version 5.1
<#
.SYNOPSIS
  Builds the phone app for tests, installs it on the phone at the USB cable and shows the offline world fixture there,
  or signs a smoke-test account in.

.DESCRIPTION
  Needs a phone with USB debugging on that has accepted this computer. The app's diagnostics port is reached over the
  cable at the same number here, so tools/sl.ps1 and tools/render-regression.ps1 can talk to it. The build takes its
  settings from whoever starts it (PhoneTest=true): never hand it out.

.PARAMETER Port
  Diagnostics port, on the phone and on this computer (default 18768).

.PARAMETER Avatars
  Sets LIBFOPSLOP_WORLD_FIXTURE_AVATARS (0 omits it).

.PARAMETER Density
  Sets LIBFOPSLOP_WORLD_FIXTURE_DENSITY (0 omits it).

.PARAMETER Emulator
  Builds for an emulator on this computer (x86-64) instead of a phone. Start the emulator first.

.PARAMETER NoBuild
  Installs the package that is there.

.PARAMETER SignIn
  No fixture: signs a smoke-test account in (see tools/start-live-viewer.ps1 for the accounts and what must not be
  printed). Sign out with `tools/sl.ps1 do logout -Port 18768` before stopping the app.

.PARAMETER ClientIndex
  Which account: index into smoke-test.json `clients` (0 = badcoder, 1 = nopbot).

.PARAMETER Start
  Where to start, with -SignIn. Only Ahern or Dore.

.PARAMETER ScreenOnly
  Neither fixture nor account: the app as a user meets it, with the diagnostics port open.

.PARAMETER Setting
  More settings for the app, NAME=VALUE, as the environment gives them to the desktop viewer.

.EXAMPLE
  tools/start-phone.ps1
  tools/sl.ps1 status -Port 18768
#>
param(
    [int]$Port = 18768,
    [int]$Avatars = 0,
    [int]$Density = 0,
    [switch]$Emulator,
    [switch]$NoBuild,
    [switch]$SignIn,
    [int]$ClientIndex = 0,
    [ValidatePattern('^(Ahern|Dore)/\d+/\d+/\d+$')]
    [string]$Start = 'Dore/128/128/30',
    [switch]$ScreenOnly,
    [string[]]$Setting = @()
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$package = 'org.libfopslop.viewer'
$sdk = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { Join-Path ${env:ProgramFiles(x86)} 'Android\android-sdk' }
$adb = Join-Path $sdk 'platform-tools\adb.exe'
if (-not (Test-Path $adb)) {
    throw "adb was not found at $adb. Set ANDROID_HOME to the Android SDK."
}

# A phone and an emulator may be there together
$phones = @(& $adb devices | Select-Object -Skip 1 | Where-Object { $_ -match "\tdevice$" } |
    ForEach-Object { ($_ -split "\t")[0] } | Where-Object { ($_ -like 'emulator-*') -eq $Emulator.IsPresent })
if ($phones.Count -ne 1) {
    throw "Exactly one $(if ($Emulator) { 'emulator' } else { 'phone' }) must be connected and have accepted this computer; there are $($phones.Count)."
}

$device = @('-s', $phones[0])
if (-not $NoBuild) {
    dotnet build (Join-Path $repo 'LibFopSLop.Android') -c Release -p:PhoneTest=true "-p:ForEmulator=$($Emulator.IsPresent)"
    if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }
}

$apk = Join-Path $repo "LibFopSLop.Android\bin\Release\net11.0-android\$package-Signed.apk"
# Android opens an app that was in front again after an update, without the settings given below
& $adb @device shell am force-stop $package
& $adb @device install -r $apk
if ($LASTEXITCODE -ne 0) { throw 'The app could not be installed.' }

$settings = @('--es', 'LIBFOPSLOP_DIAGNOSTICS_PORT', "$Port")
if (-not $SignIn -and -not $ScreenOnly) {
    $settings += @('--es', 'LIBFOPSLOP_WORLD_FIXTURE', '1')
    if ($Avatars -gt 0) { $settings += @('--es', 'LIBFOPSLOP_WORLD_FIXTURE_AVATARS', "$Avatars") }
    if ($Density -gt 0) { $settings += @('--es', 'LIBFOPSLOP_WORLD_FIXTURE_DENSITY', "$Density") }
}

foreach ($pair in $Setting) {
    $name, $value = $pair -split '=', 2
    $settings += @('--es', $name, "'$value'")
}

if ($SignIn) {
    $credentials = Get-Content -LiteralPath (Join-Path $env:LOCALAPPDATA 'LibFopSLop\smoke-test.json') -Raw | ConvertFrom-Json
    $client = @($credentials.clients)[$ClientIndex]
    if ($null -eq $client) { throw "No client at index $ClientIndex." }
    Add-Type -AssemblyName System.Security
    $digest = [System.Security.Cryptography.ProtectedData]::Unprotect(
        [Convert]::FromBase64String([string]$client.protectedPassword), $null, [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
    $settings += @(
        '--es', 'LIBFOPSLOP_VIEWER_TEST_USER', "'$($client.username)'",
        '--es', 'LIBFOPSLOP_VIEWER_TEST_DIGEST', "'$([Convert]::ToBase64String($digest))'",
        '--es', 'LIBFOPSLOP_VIEWER_TEST_START', "'$Start'")
    [Array]::Clear($digest, 0, $digest.Length)
}

& $adb @device forward "tcp:$Port" "tcp:$Port" | Out-Null
# Through standard input: what stands on a command line can be read by every program of this user. The # takes the line end.
"am start -S -f 0x10008000 -n $package/$package.MainActivity $($settings -join ' ') > /dev/null; exit `$? #" | & $adb @device shell
if ($LASTEXITCODE -ne 0) { throw 'The app did not start.' }
"started $package, diagnostics at http://127.0.0.1:$Port"
