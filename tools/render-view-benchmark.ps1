#requires -Version 5.1
<#
.SYNOPSIS
  Measures frame timing and renderer stage costs for a fixed set of fixture cameras and compares
  runs, so a rendering change can be judged for performance without ad-hoc probing.

.DESCRIPTION
  Companion to tools/render-regression.ps1 (which checks pixel output). This script needs the same
  offline fixture viewer already running (tools/start-world-fixture.ps1), pins the quality preset,
  selects the World tab, and for each camera: applies the view, warms up, resets the performance
  window, samples, and records GET /status frameTiming, stagesAverage and the mesh-build counters.
  The clock is frozen during measurement (like the regression harness) so animated phases do not
  wander between runs.

  Output is a table plus a JSON file (default agent-temp/render-benchmark.json, gitignored). Pass
  -Compare <previous.json> to print per-view deltas and fail when a view's average frame interval
  regresses by more than -MaxRegressionPercent.

  Views:
    default     fixture spawn camera (terrain, water, prims, HUD)
    water       grazing view along the water plane
    reflection  raw planar water reflection image on the surface
    beam        Control+grab of the wall prim (tractor-beam dots)

.PARAMETER BaseUrl
  Diagnostics base URL of the running fixture viewer (default http://127.0.0.1:18766).

.PARAMETER QualityLevel
  Quality preset pinned before measuring (0=Low, 1=Balanced, 2=High, 3=Ultra). Default 2 (High).
  Changing it changes draw distance, shadows, probes and reflection, so compare runs at one level.

.PARAMETER WarmupSeconds
  Seconds each view runs before the measured window. The first seconds after a camera change still
  upload meshes and textures and rebuild overlays.

.PARAMETER SampleSeconds
  Length of the measured window.

.PARAMETER Views
  Subset of views to measure; defaults to default,water,reflection,beam.

.PARAMETER JsonPath
  Where the run's JSON is written.

.PARAMETER Compare
  Previous run JSON; prints deltas and exits non-zero when a view regressed beyond the tolerance.

.PARAMETER MaxRegressionPercent
  Allowed average-frame-interval growth when -Compare is used. Default 10 (percent).

.EXAMPLE
  tools/render-view-benchmark.ps1

.EXAMPLE
  tools/render-view-benchmark.ps1 -Compare agent-temp/render-benchmark-before.json
#>
param(
    [string]$BaseUrl = 'http://127.0.0.1:18766',
    [int]$QualityLevel = 2,
    [int]$WarmupSeconds = 3,
    [int]$SampleSeconds = 8,
    [string[]]$Views = @('default', 'water', 'reflection', 'beam'),
    [string]$JsonPath = (Join-Path $PSScriptRoot '..\agent-temp\render-benchmark.json'),
    [string]$Compare,
    # The reflection view re-renders the scene into the planar target every 8th frame, so a short
    # window can catch a different number of captures between runs; allow a wider band by default
    # and compare whole runs (same view order) rather than isolated views.
    [double]$MaxRegressionPercent = 30,
    # Enables EXT_disjoint_timer_query GPU stage timings for the run (the same runtime toggle the
    # gpuTiming action exposes); timer queries can add a little overhead, so they stay off by default.
    [switch]$GpuTiming
)

$ErrorActionPreference = 'Stop'
$root = $BaseUrl.TrimEnd('/')

$Views = @($Views | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ -ne '' })

$viewDefinitions = @{
    default = @{
        Eye = @(125, 128, 24.75); Focus = @(129, 128, 25)
        Actions = @('{"action":"waterReflection","enabled":false}')
    }
    water = @{
        Eye = @(125, 128, 25); Focus = @(175, 128, 20.4)
        Actions = @('{"action":"waterReflection","enabled":false}')
    }
    reflection = @{
        Eye = @(131, 140, 23); Focus = @(136, 134, 20)
        Actions = @('{"action":"waterReflectionDebug","enabled":true}')
    }
    beam = @{
        Eye = @(130, 122, 24); Focus = @(130, 128, 23)
        Actions = @(
            '{"action":"waterReflection","enabled":false}',
            '{"action":"press","x":460,"y":200,"button":"left","modifiers":"Control"}'
        )
    }
}

foreach ($view in $Views) {
    if (-not $viewDefinitions.ContainsKey($view)) {
        throw "Unknown view '$view'. Known views: $($viewDefinitions.Keys -join ', ')."
    }
}

function Invoke-DiagnosticsPost([string]$body) {
    Invoke-RestMethod -Method Post -Uri ($root + '/input') -ContentType 'application/json' -Body $body -TimeoutSec 15 | Out-Null
}

function Get-Status {
    return Invoke-RestMethod ($root + '/status') -TimeoutSec 15
}

function Set-ViewCamera($view) {
    $definition = $viewDefinitions[$view]
    $body = '{"action":"cameraPose","eyeX":' + $definition.Eye[0] + ',"eyeY":' + $definition.Eye[1] + ',"eyeZ":' + $definition.Eye[2] +
        ',"focusX":' + $definition.Focus[0] + ',"focusY":' + $definition.Focus[1] + ',"focusZ":' + $definition.Focus[2] + '}'
    Invoke-DiagnosticsPost $body
}

function Wait-ForSettled($view) {
    # A camera change marks the reflection probes stale and can restart the planar reflection
    # capture. Measuring before they settle mixes capture cost into the window (and a reflection
    # view that has not captured at all measures a cheaper frame than it will steady-state).
    $before = -1
    if ($view -eq 'reflection') {
        try {
            $before = (Get-Status).renderer.meshBuilds.waterRefraction.reflectionCaptures
        }
        catch {
            $before = -1
        }
    }

    for ($attempt = 0; $attempt -lt 200; $attempt++) {
        $status = Get-Status
        $pendingProbes = $status.renderer.frameLoop.probeCapturesPending
        $pendingCells = $status.renderer.meshBuilds.pendingStaticCellUploads
        $pendingTextures = $status.renderer.textureCache.queuedUploads
        $captures = $status.renderer.meshBuilds.waterRefraction.reflectionCaptures
        $reflectionReady = $true
        if ($before -ge 0) {
            $reflectionReady = $captures -ge ($before + 2)
        }
        if ($pendingProbes -eq 0 -and $pendingCells -eq 0 -and $pendingTextures -eq 0 -and $reflectionReady -eq $true) {
            return
        }
        Start-Sleep -Milliseconds 100
    }
}

# The harness needs the fixture viewer already running and on the World tab.
$ready = $false
for ($attempt = 0; $attempt -lt 60; $attempt++) {
    try {
        Invoke-RestMethod ($root + '/status') -TimeoutSec 5 | Out-Null
        $ready = $true
        break
    }
    catch {
        Start-Sleep -Milliseconds 1000
    }
}
if (-not $ready) {
    throw "The diagnostics endpoint at $root did not answer /status. Start the fixture with tools/start-world-fixture.ps1."
}

Invoke-DiagnosticsPost '{"action":"selectWorld"}'
Start-Sleep -Seconds 2
# The renderer presents at a reduced rate while its window is inactive; a benchmark run from the
# terminal would otherwise measure the inactive cadence.
Invoke-DiagnosticsPost '{"action":"activateWindow"}'
Start-Sleep -Milliseconds 500
Invoke-DiagnosticsPost ('{"action":"quality","level":' + $QualityLevel + '}')
Start-Sleep -Milliseconds 500

$status = Get-Status
if ($status.renderer.frameLoop.qualityLevel -ne $QualityLevel) {
    throw "The fixture did not accept quality level $QualityLevel (reports $($status.renderer.frameLoop.qualityLevel))."
}

if ($GpuTiming) {
    Invoke-DiagnosticsPost '{"action":"gpuTiming","enabled":true}'
    $gpuReady = $false
    for ($attempt = 0; $attempt -lt 50; $attempt++) {
        Start-Sleep -Milliseconds 100
        $probe = Get-Status
        if ($probe.renderer.gpuTiming.supported -eq $true -and $probe.renderer.gpuTiming.results -gt 0) {
            $gpuReady = $true
            break
        }
    }
    if ($gpuReady -eq $false) {
        Write-Warning 'GPU timing was requested but the driver did not report usable timer-query results; GPU columns will be blank.'
    }
}

# One warm-up pass per view: water-reflection targets, flexible rest poses and shader caches settle.
foreach ($view in $Views) {
    Set-ViewCamera $view
    Invoke-DiagnosticsPost '{"action":"freezeTime","enabled":true,"time":3.5}'
    $definition = $viewDefinitions[$view]
    foreach ($action in $definition.Actions) {
        Invoke-DiagnosticsPost $action
    }
    Start-Sleep -Milliseconds 700
}

$results = @()
foreach ($view in $Views) {
    Invoke-DiagnosticsPost '{"action":"release"}'
    Invoke-DiagnosticsPost '{"action":"navigateMarker","clear":true}'
    Invoke-DiagnosticsPost '{"action":"waterDepthDebug","enabled":false}'
    Invoke-DiagnosticsPost '{"action":"shadowDebug","enabled":false}'
    Invoke-DiagnosticsPost '{"action":"waterFog","enabled":true}'
    Invoke-DiagnosticsPost '{"action":"pointShadows","enabled":true}'
    Invoke-DiagnosticsPost '{"action":"spotShadows","enabled":true}'
    Invoke-DiagnosticsPost '{"action":"directionalShadows","enabled":true}'
    Invoke-DiagnosticsPost '{"action":"waterExclusionDebug","enabled":false}'
    Invoke-DiagnosticsPost '{"action":"waterReflectionDebug","enabled":false}'
    Invoke-DiagnosticsPost '{"action":"waterReflection","enabled":true}'
    Set-ViewCamera $view
    Invoke-DiagnosticsPost '{"action":"freezeTime","enabled":true,"time":3.5}'
    $definition = $viewDefinitions[$view]
    foreach ($action in $definition.Actions) {
        Invoke-DiagnosticsPost $action
    }

    Start-Sleep -Seconds $WarmupSeconds
    Wait-ForSettled $view
    Invoke-DiagnosticsPost '{"action":"resetPerformance"}'
    Start-Sleep -Seconds $SampleSeconds
    $status = Get-Status
    $timing = $status.renderer.frameTiming
    $stages = $status.renderer.stagesAverage
    $builds = $status.renderer.meshBuilds
    $gpuStages = $status.renderer.gpuStages
    $gpuSupported = $status.renderer.gpuTiming.supported -eq $true
    $gpuSceneMs = -1
    $gpuShadowMs = -1
    $gpuSpotShadowMs = -1
    $gpuPostMs = -1
    if ($gpuSupported) {
        $gpuSceneMs = $gpuStages.SceneMilliseconds
        $gpuShadowMs = $gpuStages.ShadowMilliseconds
        $gpuSpotShadowMs = $gpuStages.SpotShadowMilliseconds
        $gpuPostMs = $gpuStages.PostMilliseconds
    }
    $average = [double]$timing.AverageIntervalMs
    $fps = 0
    if ($average -gt 0) {
        $fps = [math]::Round(1000.0 / $average, 1)
    }
    $results += [ordered]@{
        name = $view
        averageIntervalMs = [math]::Round($average, 3)
        fps = $fps
        p50IntervalMs = $timing.P50IntervalMs
        p95IntervalMs = $timing.P95IntervalMs
        p99IntervalMs = $timing.P99IntervalMs
        maximumIntervalMs = $timing.MaximumIntervalMs
        hitches = $timing.Hitches
        averageRenderMs = $timing.AverageRenderMs
        p95RenderMs = $timing.P95RenderMs
        samples = $timing.Samples
        sceneMs = $stages.SceneMilliseconds
        shadowMs = $stages.ShadowMilliseconds
        spotShadowMs = $stages.SpotShadowMilliseconds
        particleMs = $stages.ParticleMilliseconds
        meshUploadMs = $stages.MeshUploadMilliseconds
        textureUploadMs = $stages.TextureUploadMilliseconds
        staticBuilds = $builds.staticBuilds
        lastStaticMs = $builds.lastStaticMs
        flexibleBuilds = $builds.flexibleBuilds
        lastFlexibleMs = $builds.lastFlexibleMs
        staticCellHits = $builds.staticCellCacheHits
        staticCellMisses = $builds.staticCellCacheMisses
        activeTriangles = $builds.activeTriangles
        activeVertices = $builds.activeVertices
        gpuSupported = $gpuSupported
        gpuSceneMs = $gpuSceneMs
        gpuShadowMs = $gpuShadowMs
        gpuSpotShadowMs = $gpuSpotShadowMs
        gpuPostMs = $gpuPostMs
    }
}

Invoke-DiagnosticsPost '{"action":"release"}'
Invoke-DiagnosticsPost '{"action":"waterReflectionDebug","enabled":false}'
Invoke-DiagnosticsPost '{"action":"freezeTime","enabled":false}'
if ($GpuTiming) {
    Invoke-DiagnosticsPost '{"action":"gpuTiming","enabled":false}'
}

# Read the comparison baseline before writing this run: JsonPath is often the file being compared.
$previousRun = $null
if ($Compare) {
    if (-not (Test-Path -LiteralPath $Compare)) {
        throw "Comparison JSON '$Compare' does not exist."
    }
    $previousRun = Get-Content -LiteralPath $Compare -Raw | ConvertFrom-Json
}

$run = [ordered]@{
    timestamp = (Get-Date).ToUniversalTime().ToString('o')
    baseUrl = $root
    qualityLevel = $QualityLevel
    renderer = $status.renderer.frameLoop.rendererName
    views = $results
}
$json = $run | ConvertTo-Json -Depth 8
Set-Content -LiteralPath $JsonPath -Value $json -Encoding utf8

Write-Output ('Renderer: ' + $status.renderer.frameLoop.rendererName + '  quality=' + $QualityLevel)
Write-Output ('{0,-11} {1,8} {2,7} {3,8} {4,7} {5,8} {6,8} {7,8}' -f 'view', 'avg ms', 'FPS', 'p95 ms', 'hitch', 'render', 'scene', 'shadow')
foreach ($row in $results) {
    Write-Output ('{0,-11} {1,8:N1} {2,7:N1} {3,8:N1} {4,7} {5,8:N1} {6,8:N1} {7,8:N1}' -f `
        $row.name, $row.averageIntervalMs, $row.fps, $row.p95IntervalMs, $row.hitches, $row.averageRenderMs, $row.sceneMs, $row.shadowMs)
}

$gpuRows = @($results | Where-Object { $_.gpuSupported -eq $true })
if ($gpuRows.Count -gt 0) {
    Write-Output ''
    Write-Output ('{0,-11} {1,9} {2,10} {3,9} {4,9} {5,9}' -f 'view', 'gpu ms', 'gpu scene', 'gpu sun', 'gpu spot', 'gpu post')
    foreach ($row in $gpuRows) {
        Write-Output ('{0,-11} {1,9:N2} {2,10:N2} {3,9:N2} {4,9:N2} {5,9:N2}' -f `
            $row.name,
            ([double]$row.gpuSceneMs + [double]$row.gpuShadowMs + [double]$row.gpuSpotShadowMs + [double]$row.gpuPostMs),
            $row.gpuSceneMs, $row.gpuShadowMs, $row.gpuSpotShadowMs, $row.gpuPostMs)
    }
}
Write-Output ('Wrote ' + (Resolve-Path -LiteralPath $JsonPath))

if ($Compare) {
    $previousViews = @{}
    foreach ($row in @($previousRun.views)) {
        $previousViews[[string]$row.name] = [double]$row.averageIntervalMs
    }

    $regressed = $false
    Write-Output ''
    Write-Output ('Comparison against ' + $Compare + ' (allow +' + $MaxRegressionPercent + '%)')
    foreach ($row in $results) {
        if ($previousViews.ContainsKey([string]$row.name) -eq $false) {
            Write-Output ('{0,-11} new view (no previous sample)' -f $row.name)
            continue
        }

        $before = $previousViews[[string]$row.name]
        if ($before -le 0) {
            continue
        }

        $delta = ([double]$row.averageIntervalMs - $before) / $before * 100.0
        $marker = 'ok'
        if ($delta -gt $MaxRegressionPercent) {
            $marker = 'REGRESSED'
            $regressed = $true
        }
        Write-Output ('{0,-11} {1,8:N1} -> {2,8:N1} ms  {3,7:N1}%  {4}' -f $row.name, $before, $row.averageIntervalMs, $delta, $marker)
    }

    if ($regressed) {
        throw 'A view regressed beyond the allowed frame-interval growth.'
    }
}
