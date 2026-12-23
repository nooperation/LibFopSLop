#requires -Version 5.1
<#
.SYNOPSIS
  Records every frame of a running viewer for a while and reports the hitches: how many, how long, in which
  stage, and when.

.DESCRIPTION
  A mean frame rate hides what a load feels like: 55 FPS over a minute can be 45 smooth seconds and 15 seconds
  of stalls. This polls /frames (the per-frame timeline, 240 rows a call), keeps each frame once, and prints

    frames, the time they span, FPS, the process's CPU use (percent of one processor), interval percentiles
    (the first poll includes up to 240 frames from just before the recording started)
    hitches: frames whose interval is over -HitchMs (default 33), those over 100 ms, and their summed time
    blame: a frame's interval is the previous frame's render callback plus the gap before its own, so each
           hitch is charged to the largest timed stage of the previous frame, or, when the gap is the larger
           part, to the gap's largest part: gapPresentMs (the toolkit finishing the previous frame), gapBusyMs
           (other UI-thread work) or gapIdleMs (the UI thread idle until the next frame was requested);
           then the hitch time summed by those four parts
    the mean stage cost per frame, the eight worst frames, and frames/hitches/hitch time per 15 s

  Start it right after `selectWorld` to measure a cold start. With -ThreadCpu it ends with tools/thread-cpu.ps1
  (cumulative CPU by thread, which after a cold start is the cost of the load: JIT, driver, workers).
  -Json keeps the raw rows.

.PARAMETER BaseUrl
  Diagnostics base URL (default the live viewer, http://127.0.0.1:18767).

.PARAMETER Seconds
  How long to record (default 60).

.PARAMETER FromNow
  Only frames rendered after the tool starts. Without it the first poll also brings up to 240 earlier frames
  (wanted right after `selectWorld`), which at a low frame rate reach far back into whatever ran before.

.EXAMPLE
  tools/frame-hitches.ps1 -Seconds 60 -ThreadCpu
#>
param(
    [string]$BaseUrl = 'http://127.0.0.1:18767',
    [int]$Seconds = 60,
    [double]$HitchMs = 33,
    [string]$Label = '',
    [string]$Json,
    [switch]$ThreadCpu,
    [switch]$FromNow
)
$ErrorActionPreference = 'Stop'
$status = Invoke-RestMethod "$BaseUrl/status"
$viewerPid = [int]$status.runtime.processId
$process = if ($viewerPid -gt 0) { Get-Process -Id $viewerPid -ErrorAction SilentlyContinue } else { $null }
$seen = @{}
$rows = New-Object System.Collections.Generic.List[object]
if ($FromNow) {
    foreach ($frame in (Invoke-RestMethod "$BaseUrl/frames?count=240").frames) { $seen[$frame.frame] = $true }
}
$watch = [System.Diagnostics.Stopwatch]::StartNew()
$cpuStart = if ($process) { $process.TotalProcessorTime.TotalMilliseconds } else { 0 }
while ($watch.Elapsed.TotalSeconds -lt $Seconds) {
    foreach ($frame in (Invoke-RestMethod "$BaseUrl/frames?count=240").frames) {
        if (-not $seen.ContainsKey($frame.frame)) { $seen[$frame.frame] = $true; $rows.Add($frame) }
    }
    Start-Sleep -Milliseconds 1500
}
$elapsed = $watch.Elapsed.TotalSeconds
$cpu = if ($process) { $process.Refresh(); ($process.TotalProcessorTime.TotalMilliseconds - $cpuStart) / ($elapsed * 10) } else { 0 }
if ($rows.Count -eq 0) { throw 'No frames were recorded: is the World tab selected?' }
if ($Json) {
    [pscustomobject]@{ label = $Label; pid = $viewerPid; elapsed = $elapsed; cpu = $cpu; frames = $rows } |
        ConvertTo-Json -Depth 5 -Compress | Set-Content -LiteralPath $Json -Encoding utf8
}

$ordered = @($rows | Sort-Object frame)
$count = $ordered.Count
$intervals = @($ordered | ForEach-Object { [double]$_.intervalMs } | Sort-Object)
$hitches = @($ordered | Where-Object { [double]$_.intervalMs -gt $HitchMs })
$long = @($ordered | Where-Object { [double]$_.intervalMs -gt 100 })
$hitchSeconds = ($hitches | ForEach-Object { [double]$_.intervalMs } | Measure-Object -Sum).Sum / 1000
# The first poll also returns up to 240 frames from before the recording started (the first seconds of a load
# when this starts right after selectWorld), so the frame rate is taken over the time the frames span.
$spanSeconds = ($intervals | Measure-Object -Sum).Sum / 1000
'{0}pid {1}: {2} frames spanning {3:N0} s ({4:N1} FPS), process CPU {5:N0}%, p50 {6:N1} p95 {7:N1} p99 {8:N1} max {9:N0} ms, over {10:N0} ms: {11}, over 100 ms: {12}, hitch time {13:N1} s' -f `
    $(if ($Label) { "$Label " } else { '' }), $viewerPid, $count, $spanSeconds, ($count / [math]::Max(0.001, $spanSeconds)), $cpu,
    $intervals[[int][math]::Floor($count / 2)], $intervals[[int][math]::Floor($count * 0.95)], $intervals[[int][math]::Floor($count * 0.99)], $intervals[-1],
    $HitchMs, $hitches.Count, $long.Count, $hitchSeconds

# Stage fields are the scalar "...Ms" properties of a row other than the interval and the callback total.
$stages = @($ordered[0].PSObject.Properties | Where-Object { $_.Name -like '*Ms' -and $_.Name -notlike 'gap*' -and $_.Name -notin 'intervalMs', 'renderMs' -and $_.Value -isnot [array] } | ForEach-Object { $_.Name })
$blame = @{}
# A row's interval runs from the previous callback's start to this one's: it holds the PREVIOUS frame's render
# time and then the gap before this callback. So a hitch is charged to the previous row's stages, or, when the
# gap is the larger part, to the gap's largest part (the timeline's gapPresentMs / gapBusyMs / gapIdleMs).
$hasGaps = $null -ne $ordered[0].PSObject.Properties['gapIdleMs']
$parts = @{ render = 0.0; present = 0.0; busy = 0.0; idle = 0.0; gc = 0.0; gcFrames = 0 }
$hasGcPause = $null -ne $ordered[0].PSObject.Properties['gcPause']
for ($index = 0; $index -lt $count; $index++) {
    $row = $ordered[$index]
    $interval = [double]$row.intervalMs
    if ($interval -le $HitchMs) { continue }
    $previous = if ($index -gt 0 -and [long]$ordered[$index - 1].frame -eq [long]$row.frame - 1) { $ordered[$index - 1] } else { $null }
    $render = if ($previous) { [math]::Min($interval, [double]$previous.renderMs) } else { 0.0 }
    $gap = $interval - $render
    $best = 'gap (unsplit)'
    $value = $gap
    if ($previous -and $render -ge $gap) {
        $value = -1
        foreach ($stage in $stages) {
            $stageValue = [double]$previous.$stage
            if ($stageValue -gt $value) { $value = $stageValue; $best = $stage }
        }
    }
    elseif ($hasGaps) {
        $value = -1
        foreach ($part in 'gapPresentMs', 'gapBusyMs', 'gapIdleMs') {
            if ([double]$row.$part -gt $value) { $value = [double]$row.$part; $best = $part }
        }
    }
    $parts.render += $render
    if ($hasGcPause) {
        # A pause is recorded with the frame that ended after it: this row's and the previous row's cover the interval.
        $pause = [double]$row.gcPause + $(if ($previous) { [double]$previous.gcPause } else { 0.0 })
        if ($pause -gt 0) { $parts.gc += [math]::Min($interval, $pause); $parts.gcFrames++ }
    }
    if ($hasGaps) {
        $parts.present += [double]$row.gapPresentMs
        $parts.busy += [double]$row.gapBusyMs
        $parts.idle += [double]$row.gapIdleMs
    }
    if (-not $blame.ContainsKey($best)) { $blame[$best] = @(0, 0.0) }
    $blame[$best][0]++
    $blame[$best][1] += $value
}
$blame.GetEnumerator() | Sort-Object { -$_.Value[1] } | Select-Object -First 10 | ForEach-Object {
    '  {0,-18} {1,4} hitches {2,8:N0} ms in that stage' -f $_.Key, $_.Value[0], $_.Value[1]
}
if ($hasGaps -and $hitches.Count -gt 0) {
    '  hitch time by part: render callback {0:N0} ms, toolkit finishing the frame {1:N0} ms, other UI-thread work {2:N0} ms, UI thread idle until the next frame request {3:N0} ms' -f `
        $parts.render, $parts.present, $parts.busy, $parts.idle
}
if ($hasGcPause) {
    $allPause = ($ordered | ForEach-Object { [double]$_.gcPause } | Measure-Object -Sum).Sum
    '  garbage collection: {0:N0} ms of pauses in all frames; {1} hitches had a pause, {2:N0} ms of pause inside them (part of the stage or gap it fell in)' -f `
        $allPause, $parts.gcFrames, $parts.gc
}
$means = foreach ($stage in $stages) {
    $mean = ($ordered | ForEach-Object { [double]$_.$stage } | Measure-Object -Average).Average
    if ($mean -ge 0.05) { '{0} {1:N2}' -f ($stage -replace 'Ms$', ''), $mean }
}
'  mean per frame: render {0:N2} ms  {1}' -f ($ordered | ForEach-Object { [double]$_.renderMs } | Measure-Object -Average).Average, ($means -join '  ')
'  worst frames: ' + (($ordered | Sort-Object { -[double]$_.intervalMs } | Select-Object -First 8 | ForEach-Object { '{0:N0}ms(render {1:N0}, f{2})' -f [double]$_.intervalMs, [double]$_.renderMs, $_.frame }) -join '  ')
$time = 0.0
$windows = [ordered]@{}
foreach ($row in $ordered) {
    $time += [double]$row.intervalMs / 1000
    # A string key: an integer would index the ordered dictionary by position.
    $window = 'w{0}' -f [int][math]::Floor($time / 15)
    if (-not $windows.Contains($window)) { $windows[$window] = @(0, 0, 0.0) }
    $windows[$window][0]++
    if ([double]$row.intervalMs -gt $HitchMs) { $windows[$window][1]++; $windows[$window][2] += [double]$row.intervalMs }
}
'  per 15 s (frames/hitches/hitch ms): ' + (($windows.Values | ForEach-Object { '{0}/{1}/{2:N0}' -f $_[0], $_[1], $_[2] }) -join '  ')
if ($ThreadCpu -and $viewerPid -gt 0) { & (Join-Path $PSScriptRoot 'thread-cpu.ps1') -ViewerPid $viewerPid -Top 10 }
