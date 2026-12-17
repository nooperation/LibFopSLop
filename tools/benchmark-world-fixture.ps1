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
    [switch]$RenderPump,
    [int]$RenderPumpIntervalMs = 16,
    [string]$ScreenshotPath,
    [switch]$PerformanceOverlay,
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$viewerExe = Join-Path $repo "LibFopSLop.Avalonia\bin\$Configuration\net11.0\LibFopSLop.Avalonia.exe"
if ((Test-Path $viewerExe) -eq $false) {
    throw "Build the Avalonia project first; missing $viewerExe"
}

$base = "http://127.0.0.1:$Port"
$env:LIBFOPSLOP_WORLD_FIXTURE = '1'
$env:LIBFOPSLOP_WORLD_FIXTURE_DENSITY = [string]$Density
$env:LIBFOPSLOP_DIAGNOSTICS_PORT = [string]$Port
# An empty settings file, like start-world-fixture.ps1: the developer's saved quality level,
# resolution scale and window size must not leak into benchmark numbers (and the real settings
# file is never touched).
$settingsPath = Join-Path ([System.IO.Path]::GetTempPath()) 'fopslop-benchmark-settings.json'
'{}' | Set-Content -LiteralPath $settingsPath -Encoding utf8
$env:LIBFOPSLOP_VIEWER_TEST_SETTINGS = $settingsPath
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
        Env:LIBFOPSLOP_GPU_TIMING, Env:LIBFOPSLOP_DIAGNOSTICS_PORT,
        Env:LIBFOPSLOP_VIEWER_TEST_SETTINGS -ErrorAction SilentlyContinue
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
    if ($RenderPump) {
        # The pump is a pacing probe: compare an unlocked (16.7 ms) run with the compositor's
        # 33 ms cadence lock. The interval is configurable so sub-16 ms invalidation can be tested.
        Invoke-RestMethod "$base/input" -Method Post -ContentType 'application/json' `
            -Body (@{ action = 'renderPump'; enabled = $true; milliseconds = $RenderPumpIntervalMs } | ConvertTo-Json -Compress) -TimeoutSec 15 | Out-Null
    }
    if ($PerformanceOverlay) {
        Invoke-RestMethod "$base/input" -Method Post -ContentType 'application/json' `
            -Body (@{ action = 'performanceOverlay'; enabled = $true } | ConvertTo-Json -Compress) -TimeoutSec 15 | Out-Null
    }
    Start-Sleep -Seconds $WarmupSeconds

    if ($ScreenshotPath) {
        Invoke-WebRequest "$base/screenshot" -OutFile $ScreenshotPath -TimeoutSec 30 | Out-Null
    }

    # Reset the frame-timing and CPU-stage windows after the warmup. Frame percentiles otherwise
    # keep the previous 600 frames — including the static-build/upload hitch — and stage averages
    # would cover the whole session, so both would describe the load, not the steady state.
    Invoke-RestMethod "$base/input" -Method Post -ContentType 'application/json' `
        -Body (@{ action = 'resetPerformance' } | ConvertTo-Json -Compress) -TimeoutSec 15 | Out-Null
    Start-Sleep -Seconds $SampleSeconds

    $status = Invoke-RestMethod "$base/status" -TimeoutSec 15

    # The 600-frame percentiles in status can land entirely inside one bistable cadence state. The
    # per-frame timeline makes the split explicit: fast frames near 16.7 ms vs locked frames near
    # 33.3 ms, plus the percentage of each and the mean render cost.
    $frames = Invoke-RestMethod "$base/frames?count=240" -TimeoutSec 15
    $intervals = @($frames.frames | ForEach-Object { $_.intervalMs })
    $renders = @($frames.frames | ForEach-Object { $_.renderMs })
    $sortedIntervals = $intervals | Sort-Object
    $slowFrames = @($intervals | Where-Object { $_ -gt 20 }).Count
    $fastFrames = @($intervals | Where-Object { $_ -lt 18 }).Count
    $p50Interval = $null
    $meanInterval = $null
    $slowPercent = $null
    $fastPercent = $null
    $renderMean = $null
    if ($intervals.Count -gt 0) {
        $p50Interval = [Math]::Round($sortedIntervals[[int]($intervals.Count / 2)], 2)
        $meanInterval = [Math]::Round(($intervals | Measure-Object -Average).Average, 2)
        $slowPercent = [Math]::Round(100.0 * $slowFrames / $intervals.Count, 1)
        $fastPercent = [Math]::Round(100.0 * $fastFrames / $intervals.Count, 1)
    }
    if ($renders.Count -gt 0) {
        $renderMean = [Math]::Round(($renders | Measure-Object -Average).Average, 2)
    }
    $frameTimeline = [ordered]@{
        samples = $intervals.Count
        p50IntervalMs = $p50Interval
        meanIntervalMs = $meanInterval
        slowFramePercent = $slowPercent
        fastFramePercent = $fastPercent
        renderMeanMs = $renderMean
    }

    $result = [ordered]@{
        density = $Density
        bounds = $status.renderer.bounds
        frameTiming = $status.renderer.frameTiming
        frameTimeline = $frameTimeline
        frameLoop = $status.renderer.frameLoop
        stages = $status.renderer.stagesAverage
        stagesLast = $status.renderer.stages
        stageSamples = $status.renderer.stageSamples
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
    Remove-Item -LiteralPath $settingsPath -ErrorAction SilentlyContinue
}
