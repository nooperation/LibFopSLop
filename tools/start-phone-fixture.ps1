#requires -Version 5.1
<#
.SYNOPSIS
  Builds the phone app for tests, installs it on the phone at the USB cable and shows the offline world fixture there.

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

.PARAMETER NoBuild
  Installs the package that is there.

.EXAMPLE
  tools/start-phone-fixture.ps1
  tools/sl.ps1 status -Port 18768
#>
param(
    [int]$Port = 18768,
    [int]$Avatars = 0,
    [int]$Density = 0,
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$package = 'org.libfopslop.viewer'
$sdk = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { Join-Path ${env:ProgramFiles(x86)} 'Android\android-sdk' }
$adb = Join-Path $sdk 'platform-tools\adb.exe'
if (-not (Test-Path $adb)) {
    throw "adb was not found at $adb. Set ANDROID_HOME to the Android SDK."
}

$phones = @(& $adb devices | Select-Object -Skip 1 | Where-Object { $_ -match "\tdevice$" })
if ($phones.Count -ne 1) {
    throw "Exactly one phone must be connected and have accepted this computer; there are $($phones.Count)."
}

if (-not $NoBuild) {
    dotnet build (Join-Path $repo 'LibFopSLop.Android') -c Release -p:PhoneTest=true
    if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }
}

$apk = Join-Path $repo "LibFopSLop.Android\bin\Release\net11.0-android\$package-Signed.apk"
& $adb install -r $apk
if ($LASTEXITCODE -ne 0) { throw 'The app could not be installed.' }

$settings = @('--es', 'LIBFOPSLOP_WORLD_FIXTURE', '1', '--es', 'LIBFOPSLOP_DIAGNOSTICS_PORT', "$Port")
if ($Avatars -gt 0) { $settings += @('--es', 'LIBFOPSLOP_WORLD_FIXTURE_AVATARS', "$Avatars") }
if ($Density -gt 0) { $settings += @('--es', 'LIBFOPSLOP_WORLD_FIXTURE_DENSITY', "$Density") }
& $adb shell am force-stop $package
& $adb forward "tcp:$Port" "tcp:$Port"
& $adb shell am start -n "$package/$package.MainActivity" @settings
if ($LASTEXITCODE -ne 0) { throw 'The app did not start.' }
"started $package, diagnostics at http://127.0.0.1:$Port"
