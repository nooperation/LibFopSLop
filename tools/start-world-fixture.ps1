#requires -Version 5.1
<#
.SYNOPSIS
  Starts the offline world fixture with an isolated settings file, the fixture environment and the
  diagnostics port, so captures are reproducible and do not depend on the developer's saved viewer
  preferences (quality level, draw distance, anti-aliasing, ...).

.DESCRIPTION
  Use this instead of launching the exe with LIBFOPSLOP_WORLD_FIXTURE=1 by hand whenever you will
  compare against tools/render-regression.ps1 baselines. The settings file is a fresh `{}`, which
  makes ViewerSettings use its defaults; the app deletes it on exit.

.PARAMETER Port
  Diagnostics port (default 18766).

.PARAMETER Density
  Sets LIBFOPSLOP_WORLD_FIXTURE_DENSITY (N×N linked prim pairs; 0 omits it).

.PARAMETER Avatars
  Sets LIBFOPSLOP_WORLD_FIXTURE_AVATARS (synthetic remote crowd; 0 omits it).

.PARAMETER Particles
  Sets LIBFOPSLOP_WORLD_FIXTURE_PARTICLES (live particle target; 0 omits it).

.PARAMETER Alpha
  Sets LIBFOPSLOP_WORLD_FIXTURE_ALPHA: interleaved tinted glass panes and two particle emitters in front
  of the spawn camera for alpha-order checks; values above 1 add an N×N grid of pane stacks.

.PARAMETER Moving
  Sets LIBFOPSLOP_WORLD_FIXTURE_MOVING=1.

.PARAMETER Edit
  Sets LIBFOPSLOP_WORLD_FIXTURE_EDIT=1: every 5 s one static box changes, which builds the static mesh anew.

.PARAMETER Blink
  Sets LIBFOPSLOP_WORLD_FIXTURE_EDIT=blink: every 2 s one box changes its size and tint in place. After four
  times it leaves the static mesh (/status renderer.meshBuilds.restyledObjects) and causes no more static builds.

.PARAMETER Foliage
  Sets LIBFOPSLOP_WORLD_FIXTURE_FOLIAGE=1: one species-textured grass object is planted behind the
  default regression camera so the foliage path can be inspected without changing the five standard views.

.PARAMETER Grab
  Sets LIBFOPSLOP_WORLD_FIXTURE_GRAB=1: three prims in front of the spawn camera exercise the grab
  cursor modes (physical movable, non-physical touchable, and locked/no-move-rights).

.EXAMPLE
  tools/start-world-fixture.ps1
  tools/start-world-fixture.ps1 -Port 18766 -Density 24 -Avatars 16
#>
param(
    [int]$Port = 18766,
    [int]$Density = 0,
    [int]$Avatars = 0,
    [int]$Particles = 0,
    [int]$Alpha = 0,
    [switch]$Moving,
    [switch]$Edit,
    [switch]$Blink,
    [switch]$Foliage,
    [switch]$Grab,
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $repo "LibFopSLop.Avalonia\bin\$Configuration\net11.0\LibFopSLop.Avalonia.exe"
if (-not (Test-Path $exe)) {
    throw "Build LibFopSLop.Avalonia ($Configuration) before starting the fixture: dotnet build LibFopSLop.Avalonia -c $Configuration"
}

$settingsPath = Join-Path ([System.IO.Path]::GetTempPath()) 'fopslop-fixture-settings.json'
Set-Content -LiteralPath $settingsPath -Value '{}' -Encoding utf8
$env:LIBFOPSLOP_WORLD_FIXTURE = '1'
$env:LIBFOPSLOP_VIEWER_TEST_SETTINGS = $settingsPath
$env:LIBFOPSLOP_DIAGNOSTICS_PORT = [string]$Port
if ($Density -gt 0) { $env:LIBFOPSLOP_WORLD_FIXTURE_DENSITY = [string]$Density }
if ($Avatars -gt 0) { $env:LIBFOPSLOP_WORLD_FIXTURE_AVATARS = [string]$Avatars }
if ($Particles -gt 0) { $env:LIBFOPSLOP_WORLD_FIXTURE_PARTICLES = [string]$Particles }
if ($Alpha -gt 0) { $env:LIBFOPSLOP_WORLD_FIXTURE_ALPHA = [string]$Alpha }
if ($Moving) { $env:LIBFOPSLOP_WORLD_FIXTURE_MOVING = '1' }
if ($Edit) { $env:LIBFOPSLOP_WORLD_FIXTURE_EDIT = '1' }
if ($Blink) { $env:LIBFOPSLOP_WORLD_FIXTURE_EDIT = 'blink' }
if ($Foliage) { $env:LIBFOPSLOP_WORLD_FIXTURE_FOLIAGE = '1' }
if ($Grab) { $env:LIBFOPSLOP_WORLD_FIXTURE_GRAB = '1' }

$process = Start-Process -FilePath $exe -PassThru
"pid=$($process.Id) port=$Port settings=$settingsPath"
