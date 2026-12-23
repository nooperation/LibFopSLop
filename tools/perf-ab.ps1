#requires -Version 5.1
<#
.SYNOPSIS
  Interleaved A/B performance measurement against a running viewer: is state B faster than state A, by how
  much, and is the difference larger than the machine's own drift?

.DESCRIPTION
  A single before/after pair on the development laptop proves little: the package throttles, so the same view
  moves 1.5-3x within minutes. This script alternates the two states (A B A B ... A), measures every window the
  same way, and compares each B window with the mean of the A windows on either side of it, which cancels
  linear drift. For every metric it prints the mean of A and of B, the median drift-corrected difference, the
  spread of the per-round differences, and a verdict:

    resolved   every round moved the same way and the median is larger than the baseline's own movement
    same sign  every round moved the same way, but not by more than the baseline moved
    noise      rounds disagree

  States are diagnostics /input actions, written like `tools/sl.ps1 do` arguments ('depthPrepass masked=false')
  or as raw JSON ('{"action":"depthPrepass","masked":false}'). Several actions per state are allowed.

  Metrics per window: frames per second and mean frame interval (frame counter over wall time), render callback
  CPU ms, the process's CPU use, GPU busy ms per frame (3D engine utilisation of the viewer's process x frame
  interval; Windows only), the CPU clock (% Processor Performance; a falling value is the throttle), triangles
  and draws, managed allocation, and with -Split the GPU time of each part of the main scene pass
  (renderer.gpuSceneSplit: static depth, static opaque, static masked, avatars, cards, blend, ...).

  -Stress n holds `gpuStress repeat=n` for the run (the weak-GPU simulation: the scene pass is drawn n times so
  the frame is past one refresh and the GPU runs at full clock), turns dynamic resolution off so it cannot
  absorb the difference, and warms up 20 s first. Without it a GPU change usually cannot be seen at 60 FPS.

  The run ends in state A and puts gpuStress, the dynamic resolution override and the scene split back.

.PARAMETER A
  Action(s) that put the viewer in the baseline state.

.PARAMETER B
  Action(s) that put the viewer in the variant state.

.PARAMETER Rounds
  Number of B windows (default 3: A B A B A B A).

.PARAMETER Seconds
  Length of each measurement window (default 6).

.PARAMETER Settle
  Seconds to wait after switching state before measuring (default 3; use more when the switch rebuilds meshes).

.PARAMETER Stress
  gpuStress repeat count held for the run (0 = leave as is).

.PARAMETER Ballast
  `gpuStress ballast=n` held for the run: n GPU-only draws before each frame, which cost almost no CPU. Prefer it
  to -Stress for the lite frame, which -Stress 5 makes CPU-bound; pick n so the frame rate is 30-45 (the GPU then
  runs at full clock and the frame rate follows the scene's GPU cost). Dynamic resolution is turned off as for
  -Stress.

.PARAMETER Split
  Sample the scene pass GPU split during the windows and compare its parts.

.PARAMETER OutFile
  Optional path for the raw windows and the summary as JSON.

.EXAMPLE
  tools/perf-ab.ps1 -A 'depthPrepass masked=false' -B 'depthPrepass masked=true' -Stress 5 -Split

.EXAMPLE
  tools/perf-ab.ps1 -A 'liteMode leafThinning=-1' -B 'liteMode leafThinning=0' -Settle 8 -Stress 5 -Rounds 4

.EXAMPLE
  tools/perf-ab.ps1 -Port 18766 -A 'quality level=2' -B 'quality level=0' -Settle 5
#>
param(
    [Parameter(Mandatory = $true)]
    [string[]]$A,
    [Parameter(Mandatory = $true)]
    [string[]]$B,
    [int]$Port = 18767,
    [int]$Rounds = 3,
    [double]$Seconds = 6,
    [double]$Settle = 3,
    [int]$Stress = 0,
    [int]$Ballast = 0,
    [double]$Warmup = -1,
    [switch]$Split,
    [int]$SplitEvery = 2,
    [switch]$KeepDynamicResolution,
    [string]$OutFile
)

$ErrorActionPreference = 'Stop'
$root = "http://127.0.0.1:$Port"
$invariant = [Globalization.CultureInfo]::InvariantCulture

function ConvertTo-ActionJson([string]$text) {
    $text = $text.Trim()
    if ($text.StartsWith('{')) {
        return $text
    }

    $tokens = @($text -split '\s+' | Where-Object { $_ -ne '' })
    $parts = New-Object System.Collections.Generic.List[string]
    $parts.Add('"action":' + (ConvertTo-Json $tokens[0] -Compress))
    for ($index = 1; $index -lt $tokens.Count; $index++) {
        $separator = $tokens[$index].IndexOf('=')
        if ($separator -le 0) {
            throw "Expected key=value in '$text', got '$($tokens[$index])'."
        }

        $key = $tokens[$index].Substring(0, $separator)
        $value = $tokens[$index].Substring($separator + 1)
        $number = 0.0
        if ($value -eq 'true' -or $value -eq 'false' -or $value -eq 'null' -or $value.StartsWith('{') -or $value.StartsWith('[') `
                -or [double]::TryParse($value, [Globalization.NumberStyles]::Float, $invariant, [ref]$number)) {
            $parts.Add((ConvertTo-Json $key -Compress) + ':' + $value)
        }
        else {
            $parts.Add((ConvertTo-Json $key -Compress) + ':' + (ConvertTo-Json $value -Compress))
        }
    }

    return '{' + ($parts -join ',') + '}'
}

function Send-Action([string]$text) {
    Invoke-RestMethod -Method Post -Uri "$root/input" -ContentType 'application/json' -Body (ConvertTo-ActionJson $text) -TimeoutSec 30 | Out-Null
}

function Get-Status {
    return Invoke-RestMethod -Uri "$root/status" -TimeoutSec 20
}

function Get-Number($value) {
    if ($null -eq $value) {
        return [double]::NaN
    }

    return [double]$value
}

$viewerPid = 0
try {
    $viewerPid = [int](Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction Stop | Select-Object -First 1).OwningProcess
}
catch {
    $viewerPid = 0
}

$counters = $null
if ($viewerPid -gt 0 -and (Get-Command Get-Counter -ErrorAction SilentlyContinue)) {
    $counters = @(
        "\GPU Engine(pid_$($viewerPid)_*engtype_3D)\Utilization Percentage",
        '\Processor Information(_Total)\% Processor Performance')
}

function Measure-Window([string]$label) {
    Send-Action 'resetPerformance'
    $process = if ($viewerPid -gt 0) { Get-Process -Id $viewerPid } else { $null }
    $cpuBefore = if ($process) { $process.TotalProcessorTime.TotalMilliseconds } else { 0 }
    $before = Get-Status
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $utilisation = [double]::NaN
    $clock = [double]::NaN
    $samples = $null
    if ($counters) {
        $samples = (Get-Counter -Counter $counters -SampleInterval 1 -MaxSamples ([Math]::Max(1, [int][Math]::Round($Seconds))) -ErrorAction SilentlyContinue).CounterSamples
    }
    else {
        Start-Sleep -Milliseconds ([int]($Seconds * 1000))
    }

    $after = Get-Status
    $elapsed = $watch.Elapsed.TotalMilliseconds
    if ($samples) {
        $gpuSamples = @($samples | Where-Object { $_.Path -like '*gpu engine*' })
        if ($gpuSamples.Count -gt 0) {
            $utilisation = ($gpuSamples | Group-Object Timestamp | ForEach-Object { ($_.Group | Measure-Object CookedValue -Sum).Sum } | Measure-Object -Average).Average
        }

        $clockSamples = @($samples | Where-Object { $_.Path -like '*processor performance*' })
        if ($clockSamples.Count -gt 0) {
            $clock = ($clockSamples | Measure-Object CookedValue -Average).Average
        }
    }

    $frames = [double]($after.renderer.frameCount - $before.renderer.frameCount)
    $interval = $elapsed / [Math]::Max(1.0, $frames)
    $metrics = [ordered]@{}
    $metrics['fps'] = $frames / $elapsed * 1000.0
    $metrics['interval ms'] = $interval
    $metrics['render cpu ms'] = Get-Number $after.renderer.frameTiming.AverageRenderMs
    if ($process) {
        $process.Refresh()
        $metrics['process cpu %'] = ($process.TotalProcessorTime.TotalMilliseconds - $cpuBefore) / $elapsed * 100.0
    }

    if (-not [double]::IsNaN($utilisation)) {
        $metrics['gpu busy ms'] = $utilisation / 100.0 * $interval
    }

    if (-not [double]::IsNaN($clock)) {
        $metrics['cpu clock %'] = $clock
    }

    $draws = $after.renderer.meshBuilds.drawStats
    if ($draws) {
        $metrics['triangles'] = (Get-Number $draws.opaqueTriangles) + (Get-Number $draws.transparentTriangles)
        $metrics['draws'] = (Get-Number $draws.opaqueBatches) + (Get-Number $draws.transparentBatches)
    }

    $allocatedBefore = Get-Number $before.runtime.allocatedBytes
    $allocatedAfter = Get-Number $after.runtime.allocatedBytes
    if (-not [double]::IsNaN($allocatedBefore) -and -not [double]::IsNaN($allocatedAfter)) {
        $metrics['alloc MB/s'] = ($allocatedAfter - $allocatedBefore) / 1048576.0 / ($elapsed / 1000.0)
    }

    $sceneSplit = $after.renderer.gpuSceneSplit
    if ($Split -and $sceneSplit -and $sceneSplit.frames -gt 0) {
        $metrics['gpu scene ms'] = Get-Number $sceneSplit.sceneMilliseconds
        foreach ($part in $sceneSplit.parts) {
            $metrics["gpu $($part.part) ms"] = Get-Number $part.milliseconds
        }

        # The render thread's time between the same switch points: which class the CPU side of the pass goes to.
        $metrics['cpu scene ms'] = Get-Number $sceneSplit.sceneCpuMilliseconds
        foreach ($part in $sceneSplit.parts) {
            if ((Get-Number $part.cpuMilliseconds) -ge 0.05) {
                $metrics["cpu $($part.part) ms"] = Get-Number $part.cpuMilliseconds
            }
        }
    }

    elseif ($Split) {
        Write-Warning "No scene split frames in this window (renderer.gpuSceneSplit.state: $($sceneSplit.state)); its gpu part rows read as zero."
    }

    return [pscustomobject]@{ Label = $label; Metrics = $metrics }
}

function Format-Number([double]$value) {
    if ([double]::IsNaN($value)) {
        return 'n/a'
    }

    $magnitude = [Math]::Abs($value)
    $format = if ($magnitude -ge 1000) { 'N0' } elseif ($magnitude -ge 100) { 'N1' } elseif ($magnitude -ge 1) { 'N2' } else { 'N3' }
    return $value.ToString($format, $invariant)
}

function Get-Median([double[]]$values) {
    $sorted = @($values | Sort-Object)
    if ($sorted.Count -eq 0) {
        return [double]::NaN
    }

    $middle = [int][Math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2 -eq 1) {
        return $sorted[$middle]
    }

    return ($sorted[$middle - 1] + $sorted[$middle]) / 2.0
}

$windows = New-Object System.Collections.Generic.List[object]
$stressBefore = 1
$ballastBefore = 0
$loaded = ($Stress -gt 0) -or ($Ballast -gt 0)
try {
    Send-Action 'selectWorld'
    Send-Action 'activateWindow'
    $initial = Get-Status
    if ($initial.renderer.gpuSceneSplit -and $initial.renderer.gpuSceneSplit.stressRepeat) {
        $stressBefore = [int]$initial.renderer.gpuSceneSplit.stressRepeat
    }

    if ($initial.renderer.gpuSceneSplit -and $initial.renderer.gpuSceneSplit.ballastDraws) {
        $ballastBefore = [int]$initial.renderer.gpuSceneSplit.ballastDraws
    }

    if ($loaded) {
        if (-not $KeepDynamicResolution) {
            Send-Action 'dynamicResolution enabled=false source=gpu'
        }

        Send-Action ("gpuStress repeat={0} ballast={1}" -f $(if ($Stress -gt 0) { $Stress } else { 1 }), $Ballast)
    }

    if ($Split) {
        Send-Action "gpuSceneSplit enabled=true every=$SplitEvery"
    }

    foreach ($action in $A) {
        Send-Action $action
    }

    $warm = if ($Warmup -ge 0) { $Warmup } elseif ($loaded) { 20 } else { $Settle }
    Write-Host ("warming up {0:N0} s in state A ..." -f $warm)
    Start-Sleep -Milliseconds ([int]($warm * 1000))

    $total = (2 * $Rounds) + 1
    for ($index = 0; $index -lt $total; $index++) {
        $isB = ($index % 2) -eq 1
        if ($index -gt 0) {
            foreach ($action in $(if ($isB) { $B } else { $A })) {
                Send-Action $action
            }

            Start-Sleep -Milliseconds ([int]($Settle * 1000))
        }

        $window = Measure-Window $(if ($isB) { 'B' } else { 'A' })
        $windows.Add($window)
        $m = $window.Metrics
        $line = "{0}  fps {1,6}  interval {2,6} ms  render {3,5} ms" -f $window.Label, (Format-Number $m['fps']), (Format-Number $m['interval ms']), (Format-Number $m['render cpu ms'])
        if ($m.Contains('gpu busy ms')) {
            $line += "  gpu busy {0,6} ms" -f (Format-Number $m['gpu busy ms'])
        }

        if ($m.Contains('gpu scene ms')) {
            $line += "  gpu scene {0,6} ms" -f (Format-Number $m['gpu scene ms'])
        }

        if ($m.Contains('cpu clock %')) {
            $line += "  clock {0,4}%" -f (Format-Number $m['cpu clock %'])
        }

        Write-Host $line
    }
}
finally {
    try {
        foreach ($action in $A) {
            Send-Action $action
        }

        if ($Split) {
            Send-Action 'gpuSceneSplit enabled=false'
        }

        if ($loaded) {
            Send-Action "gpuStress repeat=$stressBefore ballast=$ballastBefore"
            if (-not $KeepDynamicResolution) {
                Send-Action 'dynamicResolution clear=true source=gpu'
            }
        }
    }
    catch {
        Write-Warning "Could not restore the viewer state: $($_.Exception.Message)"
    }
}

$names = New-Object System.Collections.Generic.List[string]
foreach ($window in $windows) {
    foreach ($key in $window.Metrics.Keys) {
        if (-not $names.Contains($key)) {
            $names.Add($key)
        }
    }
}

$summary = New-Object System.Collections.Generic.List[object]
foreach ($name in $names) {
    # A scene part that drew nothing in a window is absent from it: that is zero milliseconds, not a missing value.
    $missing = if (($name.StartsWith('gpu ') -and $name -ne 'gpu busy ms') -or $name.StartsWith('cpu ') -and $name -ne 'cpu clock %') { 0.0 } else { [double]::NaN }
    $values = @($windows | ForEach-Object { if ($_.Metrics.Contains($name)) { [double]$_.Metrics[$name] } else { $missing } })
    $deltas = New-Object System.Collections.Generic.List[double]
    $percents = New-Object System.Collections.Generic.List[double]
    $baselineMoves = New-Object System.Collections.Generic.List[double]
    $aValues = New-Object System.Collections.Generic.List[double]
    $bValues = New-Object System.Collections.Generic.List[double]
    for ($index = 0; $index -lt $values.Count; $index++) {
        if ([double]::IsNaN($values[$index])) {
            continue
        }

        if (($index % 2) -eq 0) {
            $aValues.Add($values[$index])
            continue
        }

        $bValues.Add($values[$index])
        $left = $values[$index - 1]
        $right = $values[$index + 1]
        if ([double]::IsNaN($left) -or [double]::IsNaN($right)) {
            continue
        }

        $baseline = ($left + $right) / 2.0
        $deltas.Add($values[$index] - $baseline)
        if ([Math]::Abs($baseline) -gt 1e-9) {
            $percents.Add(($values[$index] - $baseline) / $baseline * 100.0)
            # Half the step between the two neighbouring baselines: how far the interpolated baseline can be off.
            $baselineMoves.Add([Math]::Abs($right - $left) / 2.0 / [Math]::Abs($baseline) * 100.0)
        }
    }

    if ($aValues.Count -eq 0 -or $bValues.Count -eq 0) {
        continue
    }

    $medianDelta = Get-Median $deltas.ToArray()
    $medianPercent = Get-Median $percents.ToArray()
    $noise = if ($baselineMoves.Count -gt 0) { ($baselineMoves | Measure-Object -Maximum).Maximum } else { [double]::NaN }
    $positive = @($deltas | Where-Object { $_ -gt 0 }).Count
    $negative = @($deltas | Where-Object { $_ -lt 0 }).Count
    $verdict = if ($deltas.Count -eq 0) { 'n/a' }
    elseif ($positive -eq 0 -and $negative -eq 0) { 'equal' }
    elseif ($positive -gt 0 -and $negative -gt 0) { 'noise' }
    elseif (-not [double]::IsNaN($noise) -and [Math]::Abs($medianPercent) -gt $noise) { 'resolved' }
    else { 'same sign' }
    $summary.Add([pscustomobject]@{
            metric   = $name
            A        = Format-Number (($aValues | Measure-Object -Average).Average)
            B        = Format-Number (($bValues | Measure-Object -Average).Average)
            delta    = Format-Number $medianDelta
            'delta %' = if ($percents.Count -gt 0) { ('{0:+0.0;-0.0;0.0}' -f $medianPercent) } else { 'n/a' }
            'rounds %' = if ($percents.Count -gt 0) { (($percents | ForEach-Object { '{0:+0;-0;0}' -f $_ }) -join ' ') } else { '' }
            'drift %' = if ([double]::IsNaN($noise)) { 'n/a' } else { '{0:0.0}' -f $noise }
            verdict  = $verdict
        })
}

Write-Host ''
Write-Host "B against the mean of the A windows on either side of it (median of $Rounds rounds):"
$summary | Format-Table -AutoSize | Out-String -Width 200 | Write-Host
if ($OutFile) {
    $record = [pscustomobject]@{
        a       = $A
        b       = $B
        stress  = $Stress
        seconds = $Seconds
        settle  = $Settle
        windows = @($windows | ForEach-Object { [pscustomobject]@{ label = $_.Label; metrics = $_.Metrics } })
        summary = $summary
    }
    $record | ConvertTo-Json -Depth 8 | Set-Content -Path $OutFile -Encoding utf8
    Write-Host "wrote $OutFile"
}
