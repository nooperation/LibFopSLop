#requires -Version 5.1
<#
.SYNOPSIS
    Offline frame-pacing benchmark for the Avalonia viewer's dense world fixture.

.DESCRIPTION
    Launches the viewer with LIBFOPSLOP_WORLD_FIXTURE=1, selects the World tab, lets the
    scene settle, then prints the renderer's frame timing, per-stage CPU timings, mesh
    build statistics and runtime GC counters as JSON. No grid login is used.

.PARAMETER Density
    Fixture density (0 = sparse, 24 = busy; each grid cell holds a linked pair).

.PARAMETER Edit
    Retint one static prim every five seconds, so static rebuilds keep running while the camera
    is stationary. Exercises the per-cell geometry cache; the reported lastStaticMs is then a warm
    rebuild rather than the initial camera build.

.PARAMETER UniqueTextures
    Gives each prim its own texture ID so a dense fixture tests texture residency, not just geometry.

.PARAMETER WarmupSeconds
    Seconds to let mesh builds and texture uploads settle before sampling.

.PARAMETER SampleSeconds
    Seconds of frame timing to keep before sampling.

.PARAMETER Port
    Loopback diagnostics port.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools/benchmark-world-fixture.ps1 -Density 24
#>
param(
    [int]$Density = 0,
    [switch]$UniqueTextures,
    [switch]$Edit,
    [int]$WarmupSeconds = 10,
    [int]$SampleSeconds = 4,
    [int]$Port = 46399,
    [switch]$GpuTiming,
    [string]$ScreenshotPath,
    [switch]$PerformanceOverlay
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$viewerExe = Join-Path $repo 'LibFopSLop.Avalonia\bin\Debug\net11.0\LibFopSLop.Avalonia.exe'
if ((Test-Path $viewerExe) -eq $false) {
    throw "Build the Avalonia project first; missing $viewerExe"
}

$base = "http://127.0.0.1:$Port"
$env:LIBFOPSLOP_WORLD_FIXTURE = '1'
$env:LIBFOPSLOP_WORLD_FIXTURE_DENSITY = [string]$Density
$env:LIBFOPSLOP_DIAGNOSTICS_PORT = [string]$Port
if ($UniqueTextures) {
    $env:LIBFOPSLOP_WORLD_FIXTURE_UNIQUE_TEXTURES = '1'
}
if ($Edit) {
    $env:LIBFOPSLOP_WORLD_FIXTURE_EDIT = '1'
}
if ($GpuTiming) {
    # Timer queries can cost frame pacing; only enable them for profiling runs.
    $env:LIBFOPSLOP_GPU_TIMING = '1'
}
try {
    $viewer = Start-Process -FilePath $viewerExe -PassThru
}
finally {
    Remove-Item Env:LIBFOPSLOP_WORLD_FIXTURE, Env:LIBFOPSLOP_WORLD_FIXTURE_DENSITY,
        Env:LIBFOPSLOP_WORLD_FIXTURE_UNIQUE_TEXTURES, Env:LIBFOPSLOP_WORLD_FIXTURE_EDIT,
        Env:LIBFOPSLOP_GPU_TIMING, Env:LIBFOPSLOP_DIAGNOSTICS_PORT -ErrorAction SilentlyContinue
}

try {
    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 1
        $viewer.Refresh()
        if ($viewer.HasExited) { throw 'The viewer exited before diagnostics became available.' }
        try { Invoke-RestMethod "$base/health" -TimeoutSec 2 | Out-Null; break } catch { continue }
    }

    Invoke-RestMethod "$base/input" -Method Post -ContentType 'application/json' `
        -Body (@{ action = 'selectWorld' } | ConvertTo-Json -Compress) -TimeoutSec 15 | Out-Null
    if ($PerformanceOverlay) {
        Invoke-RestMethod "$base/input" -Method Post -ContentType 'application/json' `
            -Body (@{ action = 'performanceOverlay'; enabled = $true } | ConvertTo-Json -Compress) -TimeoutSec 15 | Out-Null
    }
    Start-Sleep -Seconds $WarmupSeconds

    if ($ScreenshotPath) {
        Invoke-WebRequest "$base/screenshot" -OutFile $ScreenshotPath -TimeoutSec 30 | Out-Null
    }

    # Reset the frame timer window via a fresh status read after the warmup; the timer keeps
    # only the last 600 frames, so the following sleep captures steady-state pacing.
    Invoke-RestMethod "$base/status" -TimeoutSec 10 | Out-Null
    Start-Sleep -Seconds $SampleSeconds

    $status = Invoke-RestMethod "$base/status" -TimeoutSec 15
    $result = [ordered]@{
        density = $Density
        bounds = $status.renderer.bounds
        frameTiming = $status.renderer.frameTiming
        stages = $status.renderer.stages
        gpuStages = $status.renderer.gpuStages
        gpuTiming = $status.renderer.gpuTiming
        loadTimeline = $status.loadTimeline
        performanceText = $status.renderer.performanceText
        meshBuilds = $status.renderer.meshBuilds
        textureCache = $status.renderer.textureCache
        runtime = $status.runtime
        scene = [ordered]@{
            objects = $status.scene.objects
            avatars = $status.scene.avatars
            textures = $status.scene.textures
            textureBytes = $status.scene.textureBytes
            texturesReleased = $status.scene.texturesReleased
            revision = $status.scene.revision
            generation = $status.scene.generation
        }
    }
    $result | ConvertTo-Json -Depth 8
}
finally {
    try { $viewer.Refresh(); if (-not $viewer.HasExited) { Stop-Process -Id $viewer.Id -Force } } catch {}
}
