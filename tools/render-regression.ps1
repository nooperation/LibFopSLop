#requires -Version 5.1
<#
.SYNOPSIS
  Captures a fixed set of deterministic fixture views and compares them with stored baselines, so a renderer
  change can be checked for unintended visual regressions without a human looking at screenshots.

.DESCRIPTION
  Designed for the offline fixture viewer (`LIBFOPSLOP_WORLD_FIXTURE=1` with the diagnostics port). For each
  named view the script sets a region-space camera pose, freezes the render clock (water/cloud/texture/particle
  animation), toggles the view's diagnostics actions, waits for the frame, and captures /screenshot. With
  -UpdateBaseline the captures become the new baselines; otherwise each view is compared pixel-by-pixel and a
  view fails when its mean absolute RGB difference exceeds -MeanTolerance or more than -ChangedTolerance of
  pixels differ by more than 12/765.

  Views (default set; `-Views` can pick a subset):
    default     fixture spawn camera (terrain, water, prims, HUD)
    water       grazing view along the water plane (refraction + shoreline; planar reflection off)
    mask        water-exclusion debug tint (magenta masked / cyan surface)
    hud         spawn camera with the screen-space HUD panel
    reflection  raw planar water reflection image on the surface
    beam        Control+grab of the wall prim from a side view, capturing the tractor-beam dots
    waterdepth  investigation only (not in the default set): the water surface painted with the
                shoreline inputs (red = depth-copy sample, green = shoreline fade, blue = distortion)
    waterfogoff, pointshadowsoff, spotshadowsoff, dirshadowsoff
                investigation only: the water view with one water/shadow input disabled, for A/Bs

  A view may also have a second accepted baseline named `<view>-alt.png`. It was added for a
  two-state session bug (a stale directional shadow-map cache, since fixed; see
  docs/archive/todo/renderer-todo.md); a capture passes when it matches either the primary or the alt
  baseline within the tolerances, and any third behaviour still fails both with the per-baseline
  details printed.

  The script needs the fixture viewer already running; start it with `tools/start-world-fixture.ps1`, which
  sets LIBFOPSLOP_WORLD_FIXTURE=1, an isolated settings file and the diagnostics port, so captures do not depend on
  the developer's saved preferences. Pass that port in -BaseUrl. Particles are disabled for the run (the
  `particles` action clears live bursts) and the script waits for the HUD/world texture uploads to settle, so a
  stable scene produces near-identical captures between runs. A change to the renderer, the fixture content or
  the camera definitions invalidates the baselines: re-run with -UpdateBaseline and review the PNGs.

.PARAMETER BaseUrl
  Diagnostics base URL, e.g. http://127.0.0.1:18766.

.PARAMETER BaselineDirectory
  Where reference PNGs live. Defaults to <repo>\agent-temp\render-baseline (gitignored scratch space).

.PARAMETER OutDirectory
  Where the current run's PNGs are written. Defaults to <repo>\agent-temp\render-current.

.PARAMETER UpdateBaseline
  Save the current captures as the new baselines and skip comparison.

.PARAMETER Views
  Subset of views to capture; defaults to all six.

.PARAMETER QualityLevel
  Quality preset pinned for the captures (0=Low, 1=Balanced, 2=High, 3=Ultra). Default 2 (High): the
  reflection view and the wall's mirror probe only exist at level 2+, and the automatic preset picked
  from the detected GPU/VRAM (or the timing of its detection) must not leak into the baselines. The
  pinned level is part of the baseline definition; changing it invalidates every baseline.

.PARAMETER MeanTolerance
  Maximum allowed mean absolute RGB difference (0..765 scale) for a view to pass. Default 1.5.

.PARAMETER ChangedTolerance
  Maximum fraction of pixels allowed to differ by more than 12 (0..1). Default 0.01 (1%): probe
  radiance mips add sub-1% variance on reflective views, while real regressions changed 5%+.

.EXAMPLE
  tools/render-regression.ps1 -BaseUrl http://127.0.0.1:18766 -UpdateBaseline

.EXAMPLE
  tools/render-regression.ps1 -BaseUrl http://127.0.0.1:18766 -Views default,water
#>
param(
    [string]$BaseUrl = 'http://127.0.0.1:18766',
    [string]$BaselineDirectory = (Join-Path $PSScriptRoot '..\agent-temp\render-baseline'),
    [string]$OutDirectory = (Join-Path $PSScriptRoot '..\agent-temp\render-current'),
    [switch]$UpdateBaseline,
    [string[]]$Views = @('default', 'water', 'mask', 'hud', 'reflection', 'beam'),
    [int]$QualityLevel = 2,
    [double]$MeanTolerance = 1.5,
    # Probe radiance mips are sampled by roughness and refreshed incrementally, which gives sub-1%
    # pixel variance on reflective/water views between otherwise identical captures. Real renderer
    # regressions observed on this harness changed 5-68% of pixels, so 1% still catches them.
    [double]$ChangedTolerance = 0.01
)

$ErrorActionPreference = 'Stop'
$root = $BaseUrl.TrimEnd('/')

# `powershell -File` passes a comma list as one string; accept "a,b,c" as well as -Views a,b,c.
$Views = @($Views | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ -ne '' })

# View definitions: camera pose plus diagnostics actions applied after the shared reset.
$viewDefinitions = @{
    default = @{
        Eye = @(125, 128, 24.75); Focus = @(129, 128, 25)
        # Planar water reflection off so the view isolates terrain/prims/HUD from the water
        # surface; the 'reflection' view pins the raw planar-reflection image instead.
        Actions = @('{"action":"waterReflection","enabled":false}')
    }
    water = @{
        Eye = @(125, 128, 25); Focus = @(175, 128, 20.4)
        # Planar reflection off so this view pins refraction + shoreline; the 'reflection' view
        # pins the raw planar-reflection image separately.
        Actions = @('{"action":"waterReflection","enabled":false}')
    }
    mask = @{
        Eye = @(125, 128, 24.75); Focus = @(129, 128, 25)
        Actions = @('{"action":"waterExclusionDebug","enabled":true}')
    }
    reflection = @{
        Eye = @(131, 140, 23); Focus = @(136, 134, 20)
        Actions = @('{"action":"waterReflectionDebug","enabled":true}')
    }
    hud = @{
        Eye = @(125, 128, 24.75); Focus = @(129, 128, 25)
        Actions = @('{"action":"waterReflection","enabled":false}')
    }
    beam = @{
        # Side view of the avatar and the wall prim (aaaa at region (132,128,23)): a Control+left press
        # starts the grab tractor beam, whose dot stream flies from the avatar's hand to the grabbed
        # point. The shared freeze pins the dot phase, so the stream is part of the deterministic frame.
        Eye = @(130, 122, 24); Focus = @(130, 128, 23)
        Actions = @(
            '{"action":"waterReflection","enabled":false}',
            '{"action":"press","x":460,"y":200,"button":"left","modifiers":"Control"}'
        )
    }
    # Investigation view from the (fixed) two-state water bug (docs/archive/todo/renderer-todo.md): the water-surface pixels
    # show the depth-copy sample (red), shoreline fade (green) and distortion strength (blue). Not part
    # of the default set; compare -Views water,waterdepth across sessions.
    waterdepth = @{
        Eye = @(125, 128, 25); Focus = @(175, 128, 20.4)
        Actions = @(
            '{"action":"waterReflection","enabled":false}',
            '{"action":"waterDepthDebug","enabled":true}'
        )
    }
    # Investigation-only water-view A/Bs for the two-state bug: whichever toggle makes the state
    # difference disappear identifies the varying input. Run -Views water,<variant> in both states.
    waterfogoff = @{
        Eye = @(125, 128, 25); Focus = @(175, 128, 20.4)
        Actions = @('{"action":"waterReflection","enabled":false}', '{"action":"waterFog","enabled":false}')
    }
    pointshadowsoff = @{
        Eye = @(125, 128, 25); Focus = @(175, 128, 20.4)
        Actions = @('{"action":"waterReflection","enabled":false}', '{"action":"pointShadows","enabled":false}')
    }
    spotshadowsoff = @{
        Eye = @(125, 128, 25); Focus = @(175, 128, 20.4)
        Actions = @('{"action":"waterReflection","enabled":false}', '{"action":"spotShadows","enabled":false}')
    }
    dirshadowsoff = @{
        Eye = @(125, 128, 25); Focus = @(175, 128, 20.4)
        Actions = @('{"action":"waterReflection","enabled":false}', '{"action":"directionalShadows","enabled":false}')
    }
}

foreach ($view in $Views) {
    if (-not $viewDefinitions.ContainsKey($view)) {
        throw "Unknown view '$view'. Known views: $($viewDefinitions.Keys -join ', ')."
    }
}

New-Item -ItemType Directory -Force -Path $BaselineDirectory, $OutDirectory | Out-Null

function Invoke-DiagnosticsPost([string]$body) {
    Invoke-RestMethod -Method Post -Uri ($root + '/input') -ContentType 'application/json' -Body $body -TimeoutSec 15 | Out-Null
}

function Set-ViewCamera($view) {
    $definition = $viewDefinitions[$view]
    $body = '{"action":"cameraPose","eyeX":' + $definition.Eye[0] + ',"eyeY":' + $definition.Eye[1] + ',"eyeZ":' + $definition.Eye[2] +
        ',"focusX":' + $definition.Focus[0] + ',"focusY":' + $definition.Focus[1] + ',"focusZ":' + $definition.Focus[2] + '}'
    Invoke-DiagnosticsPost $body
}

# Tolerate the renderer being mid-stream: wait for the diagnostics endpoint to answer /status.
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
    throw "The diagnostics endpoint at $root did not answer /status."
}

# The fixture starts on the Chat tab; the World viewport only renders its scene once its tab is
# selected, and /screenshot cannot capture a frame before that.
Invoke-DiagnosticsPost '{"action":"selectWorld"}'
Start-Sleep -Seconds 2

# Pin the quality preset: the automatic preset is picked from the detected GPU/VRAM and can drop to a
# tier that enables or disables whole features (the planar water reflection needs level 2+), which
# would make the captures depend on the host machine and the start-up timing. Level 0=Low 1=Balanced
# 2=High 3=Ultra; the pinned tier is part of the baseline definition.
Invoke-DiagnosticsPost ('{"action":"quality","level":' + $QualityLevel + '}')
Start-Sleep -Milliseconds 500

# Deterministic particle state: the fixture's burst emitter otherwise freezes at whatever particle
# state the mask happened to catch. Also wait until the HUD and world textures have finished
# uploading, since a capture before the HUD lands shows its grey fallback, and until the pinned
# quality tier is the one actually rendering (a tier mismatch would bake the host's auto preset into
# the baselines).
$qualityApplied = $false
Invoke-DiagnosticsPost '{"action":"particles","enabled":false}'
for ($attempt = 0; $attempt -lt 60; $attempt++) {
    $status = Invoke-RestMethod ($root + '/status') -TimeoutSec 10
    $cache = $status.renderer.textureCache
    $activeQuality = $status.renderer.meshBuilds.waterRefraction.qualityLevel
    if ($activeQuality -eq $QualityLevel) {
        $qualityApplied = $true
    }

    # Probe cubemaps recapture incrementally (one face per frame); a capture taken mid-refresh
    # samples partly stale radiance, which showed up as run-to-run differences in the mask view.
    $probesReady = $status.renderer.frameLoop.probeCapturesPending -eq 0

    if ($qualityApplied -and $probesReady -and $cache.hudTextures -gt 0 -and $cache.hudTexturesResident -eq $cache.hudTextures -and $cache.deferredUploads -eq 0) {
        break
    }

    Start-Sleep -Milliseconds 500
}

if (-not $qualityApplied) {
    throw "The fixture did not switch to quality level $QualityLevel; the baselines would not be comparable."
}

# Reflection-probe cubemaps are captured once during the first frames after start-up, when the animated
# texture/sky clock is at whatever phase the frame timing happens to produce; the water (with planar
# reflection disabled) and env-mapped materials reflect those cubemaps, so a session's start-up timing
# can leak a few percent of pixels into the captures. Freeze the clock at the same time the views use,
# disable the planar water reflection first (the probe pass renders water faces, which would otherwise
# bake the reflection image of whatever camera state preceded the run into the cubemaps), force a
# recapture, and wait for the incremental six-faces-per-probe capture to settle.
Invoke-DiagnosticsPost '{"action":"freezeTime","enabled":true,"time":3.5}'
Invoke-DiagnosticsPost '{"action":"waterReflection","enabled":false}'
Invoke-DiagnosticsPost '{"action":"recaptureProbes"}'
$probeReady = $false
for ($attempt = 0; $attempt -lt 100; $attempt++) {
    Start-Sleep -Milliseconds 100
    $status = Invoke-RestMethod ($root + '/status') -TimeoutSec 10
    $frameLoop = $status.renderer.frameLoop
    if ($frameLoop.probeCapturesPending -eq 0 -and $frameLoop.probeCaptureCount -gt 0) {
        $probeReady = $true
        break
    }
}

if (-not $probeReady) {
    throw "The reflection-probe cubemaps did not finish recapturing on the frozen clock."
}

Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

public static class RenderRegressionDiff
{
    public static string Run(string beforePath, string afterPath, out double mean, out double changedFraction, out int maximum)
    {
        mean = 0;
        changedFraction = 1;
        maximum = 0;
        using (Bitmap before = new Bitmap(beforePath))
        using (Bitmap after = new Bitmap(afterPath))
        {
            if (before.Width != after.Width || before.Height != after.Height)
            {
                return string.Format("size-mismatch {0}x{1} vs {2}x{3}", before.Width, before.Height, after.Width, after.Height);
            }

            Rectangle bounds = new Rectangle(0, 0, before.Width, before.Height);
            BitmapData beforeData = before.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            BitmapData afterData = after.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            int stride = beforeData.Stride;
            int length = stride * before.Height;
            byte[] pixelsBefore = new byte[length];
            byte[] pixelsAfter = new byte[length];
            Marshal.Copy(beforeData.Scan0, pixelsBefore, 0, length);
            Marshal.Copy(afterData.Scan0, pixelsAfter, 0, length);
            before.UnlockBits(beforeData);
            after.UnlockBits(afterData);

            long sum = 0;
            long changed = 0;
            for (int y = 0; y < before.Height; y++)
            {
                int row = y * stride;
                for (int x = 0; x < before.Width; x++)
                {
                    int index = row + x * 4;
                    int difference = Math.Abs(pixelsBefore[index] - pixelsAfter[index])
                        + Math.Abs(pixelsBefore[index + 1] - pixelsAfter[index + 1])
                        + Math.Abs(pixelsBefore[index + 2] - pixelsAfter[index + 2]);
                    sum += difference;
                    if (difference > 12) changed++;
                    if (difference > maximum) maximum = difference;
                }
            }

            double total = (double)before.Width * before.Height;
            mean = sum / total;
            changedFraction = changed / total;
            return string.Format("mean={0:F3} changed={1:F4} max={2}", mean, changedFraction, maximum);
        }
    }
}
'@

function Wait-ForReflectionCapture() {
    # The planar water reflection re-renders every 8th frame and can be skipped while frames are
    # slow; a capture taken before it catches the new camera pose reflects the previous view's
    # scene. Wait until at least two captures have happened since the pose was set.
    try {
        $before = (Invoke-RestMethod ($root + '/status') -TimeoutSec 10).renderer.meshBuilds.waterRefraction.reflectionCaptures
    }
    catch {
        return
    }

    for ($attempt = 0; $attempt -lt 20; $attempt++) {
        Start-Sleep -Milliseconds 120
        try {
            $now = (Invoke-RestMethod ($root + '/status') -TimeoutSec 10).renderer.meshBuilds.waterRefraction.reflectionCaptures
        }
        catch {
            continue
        }

        if ($now -ge ($before + 2)) {
            return
        }
    }
}

function Capture-View([string]$view, [string]$path) {
    # Reset every diagnostics override so views are independent, then apply this view's actions. The
    # release ends the beam view's grab (and any other pressed button) before the next view starts, and
    # the marker clear drops a steering/walk destination dot left by an ad-hoc action.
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

    Wait-ForReflectionCapture
    Start-Sleep -Milliseconds 700
    # A camera-driven mesh rebuild can reassign reflection-probe slots and restart the incremental
    # cubemap capture; wait for it to settle so no capture samples a partially recaptured cubemap.
    for ($attempt = 0; $attempt -lt 100; $attempt++) {
        $frameLoop = (Invoke-RestMethod ($root + '/status') -TimeoutSec 10).renderer.frameLoop
        if ($frameLoop.probeCapturesPending -eq 0) {
            break
        }

        Start-Sleep -Milliseconds 100
    }

    Invoke-WebRequest ($root + '/screenshot') -OutFile $path -TimeoutSec 30 | Out-Null
    if ($env:FOPSLOP_REGRESSION_DEBUG -eq '1') {
        $wr = (Invoke-RestMethod ($root + '/status') -TimeoutSec 10).renderer.meshBuilds.waterRefraction
        Write-Output ("WATERDBG " + $view + " " + ($wr | Select-Object enabled,supported,active,depthEnabled,depthActive,waterVisibleLastFrame | ConvertTo-Json -Compress))
    }
}

# One warm-up pass per view. Beyond the one-time state (water-reflection target, flexible rest-pose
# rebuild, shader/pipeline caches), a capture pass that starts on a freshly started process lands in a
# different water-shading state than later passes (the first pass after start-up captures state A, later
# passes state B — a still-open water determinism bug); running the warm-ups first makes every run's
# measured captures come from the same state.
# Shader variants the views need for the first time compile in the background, minutes in all, with a simpler
# program drawing until then: warm up again until there is nothing left to compile.
for ($attempt = 0; $attempt -lt 300; ) {
    foreach ($view in $Views) {
        Capture-View $view (Join-Path $OutDirectory ($view + '-warmup.png'))
    }

    $waited = $false
    for (; $attempt -lt 300; $attempt++) {
        $variants = (Invoke-RestMethod ($root + '/status') -TimeoutSec 10).renderer.frameLoop.shaderVariants.group
        if ($null -eq $variants -or $variants.pending -eq 0) {
            break
        }

        $waited = $true
        Start-Sleep -Seconds 1
    }

    if (-not $waited) {
        break
    }
}

$results = @()
foreach ($view in $Views) {
    $currentPath = Join-Path $OutDirectory ($view + '.png')
    Capture-View $view $currentPath
    $baselinePath = Join-Path $BaselineDirectory ($view + '.png')

    if ($UpdateBaseline -or -not (Test-Path -LiteralPath $baselinePath)) {
        Copy-Item -LiteralPath $currentPath -Destination $baselinePath -Force
        $baselineStatus = 'baseline-created'
        if ($UpdateBaseline) {
            $baselineStatus = 'baseline-saved'
        }

        $results += [pscustomobject]@{ View = $view; Status = $baselineStatus; Detail = '' }
        continue
    }

    $mean = 0.0
    $changedFraction = 1.0
    $maximum = 0
    $detail = [RenderRegressionDiff]::Run($baselinePath, $currentPath, [ref]$mean, [ref]$changedFraction, [ref]$maximum)
    $pass = ($detail -notlike 'size-mismatch*') -and ($mean -le $MeanTolerance) -and ($changedFraction -le $ChangedTolerance)

    # A view may have a second accepted baseline (`<view>-alt.png`), added for the fixed two-state shadow
    # cache bug (docs/archive/todo/renderer-todo.md); either known-good render passes, while any third
    # behaviour still fails both.
    $usedAlt = $false
    if (-not $pass) {
        $altBaselinePath = Join-Path $BaselineDirectory ($view + '-alt.png')
        if (Test-Path -LiteralPath $altBaselinePath) {
            $altMean = 0.0
            $altChanged = 1.0
            $altMaximum = 0
            $altDetail = [RenderRegressionDiff]::Run($altBaselinePath, $currentPath, [ref]$altMean, [ref]$altChanged, [ref]$altMaximum)
            if (($altDetail -notlike 'size-mismatch*') -and ($altMean -le $MeanTolerance) -and ($altChanged -le $ChangedTolerance)) {
                $pass = $true
                $usedAlt = $true
                $detail = "alt: $altDetail"
            } else {
                $detail = "$detail | alt: $altDetail"
            }
        }
    }

    $status = 'FAIL'
    if ($pass) {
        $status = 'pass'
        if ($usedAlt) {
            $status = 'pass (alt)'
        }
    }

    $results += [pscustomobject]@{
        View = $view
        Status = $status
        Detail = $detail
    }
}

# Restore the live clock and neutral diagnostics.
Invoke-DiagnosticsPost '{"action":"release"}'
Invoke-DiagnosticsPost '{"action":"navigateMarker","clear":true}'
Invoke-DiagnosticsPost '{"action":"shadowDebug","enabled":false}'
Invoke-DiagnosticsPost '{"action":"waterFog","enabled":true}'
Invoke-DiagnosticsPost '{"action":"pointShadows","enabled":true}'
Invoke-DiagnosticsPost '{"action":"spotShadows","enabled":true}'
Invoke-DiagnosticsPost '{"action":"directionalShadows","enabled":true}'
Invoke-DiagnosticsPost '{"action":"waterExclusionDebug","enabled":false}'
Invoke-DiagnosticsPost '{"action":"waterReflectionDebug","enabled":false}'
Invoke-DiagnosticsPost '{"action":"waterReflection","enabled":true}'
Invoke-DiagnosticsPost '{"action":"freezeTime","enabled":false}'
Invoke-DiagnosticsPost '{"action":"particles","enabled":true}'

$results | Format-Table -AutoSize | Out-String | Write-Output
$failures = @($results | Where-Object { $_.Status -eq 'FAIL' })
if ($failures.Count -gt 0) {
    Write-Output ("RENDER_REGRESSION_FAILED " + (($failures | ForEach-Object { $_.View }) -join ','))
    exit 1
}

Write-Output 'RENDER_REGRESSION_PASSED'
