#requires -Version 5.1
<#
.SYNOPSIS
    Repeatable interaction benchmark against a running viewer's diagnostics endpoint.

.DESCRIPTION
    Drives the World viewport through scripted scenarios with the diagnostics input actions and reports,
    for each one, the frame interval p50/p95/max, hitches over the 16.7 ms budget, and the CPU stage
    that dominated the worst frames (from /frames). Run it after login has settled, for example after
    agent-temp/start-live-viewer.ps1 or tools/start-world-fixture.ps1, so regressions in orbiting,
    zooming, clicking, walking or turning show up as numbers rather than impressions.

    Scenarios:
      idle    nothing moves
      orbit   avatar-following camera orbit (resetCamera first, so it is a rotation, not a sweep)
      zoom    mouse wheel in and out
      click   left clicks on a grid of viewport points (pick + selection + highlight)
      hover   pointer sweeps across the viewport (hover picks, cursor and hover text)
      walk    W held (forward walk)
      turn    Left arrow held (avatar turn)

.PARAMETER Port
    Diagnostics port of the running viewer.

.PARAMETER Seconds
    Length of each timed scenario.

.PARAMETER Scenarios
    Subset of scenarios to run, in order.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools/interaction-benchmark.ps1 -Port 18767
#>
param(
    [int]$Port = 18767,
    [int]$Seconds = 8,
    [string[]]$Scenarios = @('idle', 'orbit', 'zoom', 'click', 'hover', 'walk', 'turn')
)

$ErrorActionPreference = 'Stop'
$root = "http://127.0.0.1:$Port"

function Send-Input([hashtable]$body) {
    Invoke-RestMethod -Method Post -Uri "$root/input" -Body ($body | ConvertTo-Json -Compress) -ContentType 'application/json' -TimeoutSec 120 | Out-Null
}

function Get-FrameCount {
    return [int](Invoke-RestMethod "$root/status" -TimeoutSec 30).renderer.frameCount
}

function Measure-Window([string]$name, [int]$startFrame) {
    $endFrame = Get-FrameCount
    $count = [Math]::Max(1, [Math]::Min(1000, $endFrame - $startFrame))
    $frames = @((Invoke-RestMethod "$root/frames?count=$count" -TimeoutSec 30).frames)
    if ($frames.Count -eq 0) {
        return [pscustomobject]@{ Scenario = $name; Frames = 0 }
    }

    $intervals = @($frames | ForEach-Object { [double]$_.intervalMs } | Sort-Object)
    $pick = { param($p) $intervals[[Math]::Min($intervals.Count - 1, [int][Math]::Floor($intervals.Count * $p))] }
    $stageNames = @('sceneMs', 'shadowMs', 'meshUploadMs', 'textureUploadMs', 'particleMs', 'hudMs', 'postMs', 'skyMs')
    $worst = @($frames | Sort-Object { [double]$_.intervalMs } -Descending | Select-Object -First ([Math]::Max(1, [int]($frames.Count * 0.05))))
    $stageTotals = @{}
    foreach ($frame in $worst) {
        foreach ($stage in $stageNames) {
            $value = $frame.$stage
            if ($null -ne $value) { $stageTotals[$stage] = [double]$stageTotals[$stage] + [double]$value }
        }
    }

    $dominant = $stageTotals.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 1
    $renderWorst = ($worst | Measure-Object -Property renderMs -Average).Average
    $intervalWorst = ($worst | Measure-Object -Property intervalMs -Average).Average
    return [pscustomobject]@{
        Scenario      = $name
        Frames        = $frames.Count
        P50Ms         = [Math]::Round((& $pick 0.50), 1)
        P95Ms         = [Math]::Round((& $pick 0.95), 1)
        MaxMs         = [Math]::Round($intervals[-1], 1)
        OverBudget    = @($intervals | Where-Object { $_ -gt 16.7 }).Count
        WorstStage    = if ($dominant) { $dominant.Key } else { '' }
        WorstStageMs  = if ($dominant) { [Math]::Round($dominant.Value / $worst.Count, 1) } else { 0 }
        # Worst-5% frames whose render time is small were stalled outside the render callback
        # (UI thread, GC or input handling), not by a render stage.
        WorstRenderMs = [Math]::Round($renderWorst, 1)
        WorstGapMs    = [Math]::Round($intervalWorst - $renderWorst, 1)
        Gen0          = [int]$frames[-1].gen0 - [int]$frames[0].gen0
    }
}

$status = Invoke-RestMethod "$root/status" -TimeoutSec 30
$bounds = $status.renderer.bounds
if ($null -eq $bounds -or [double]$bounds[0] -le 0) {
    Send-Input @{ action = 'activateWindow' }
    Start-Sleep -Seconds 2
    $bounds = (Invoke-RestMethod "$root/status" -TimeoutSec 30).renderer.bounds
}

$width = [double]$bounds[0]
$height = [double]$bounds[1]
$results = @()
foreach ($scenario in $Scenarios) {
    Send-Input @{ action = 'resetCamera' }
    Start-Sleep -Seconds 2
    $start = Get-FrameCount
    $deadline = (Get-Date).AddSeconds($Seconds)
    switch ($scenario) {
        'idle' { Start-Sleep -Seconds $Seconds }
        'orbit' { Send-Input @{ action = 'benchmark'; seconds = $Seconds; orbit = $true } }
        'zoom' {
            $direction = -1
            while ((Get-Date) -lt $deadline) {
                for ($step = 0; $step -lt 6; $step++) {
                    Send-Input @{ action = 'wheel'; deltaY = $direction }
                    Start-Sleep -Milliseconds 80
                }
                $direction = -$direction
            }
        }
        'click' {
            $points = @(@(0.5, 0.75), @(0.35, 0.6), @(0.65, 0.6), @(0.5, 0.5), @(0.2, 0.8), @(0.8, 0.8))
            $index = 0
            while ((Get-Date) -lt $deadline) {
                $point = $points[$index % $points.Count]
                $x = [int]($width * $point[0])
                $y = [int]($height * $point[1])
                Send-Input @{ action = 'press'; x = $x; y = $y }
                Send-Input @{ action = 'release'; x = $x; y = $y }
                Start-Sleep -Milliseconds 600
                $index++
            }
            Send-Input @{ action = 'press'; x = 2; y = 2 }
            Send-Input @{ action = 'release'; x = 2; y = 2 }
        }
        'hover' {
            $step = 0
            while ((Get-Date) -lt $deadline) {
                $phase = ($step % 120) / 120.0
                $x = [int]($width * (0.1 + 0.8 * $phase))
                $y = [int]($height * (0.45 + 0.3 * [Math]::Sin($phase * 2 * [Math]::PI)))
                Send-Input @{ action = 'move'; x = $x; y = $y }
                Start-Sleep -Milliseconds 16
                $step++
            }
        }
        'walk' {
            Send-Input @{ action = 'key'; key = 'W'; down = $true }
            Start-Sleep -Seconds $Seconds
            Send-Input @{ action = 'key'; key = 'W'; down = $false }
        }
        'turn' {
            Send-Input @{ action = 'key'; key = 'Left'; down = $true }
            Start-Sleep -Seconds $Seconds
            Send-Input @{ action = 'key'; key = 'Left'; down = $false }
        }
        default { throw "Unknown scenario '$scenario'." }
    }

    $results += Measure-Window $scenario $start
}

$results | Format-Table -AutoSize | Out-String -Width 200
$results | ConvertTo-Json -Depth 3
