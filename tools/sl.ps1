#requires -Version 5.1
<#
.SYNOPSIS
  One-line CLI for the LibFopSLop diagnostics server: status reads, input actions, waits, event
  tailing and screenshots against a running fixture or live viewer.

.DESCRIPTION
  The viewer's diagnostics server (LIBFOPSLOP_DIAGNOSTICS_PORT) already exposes everything needed for
  live debugging, but from a terminal each probe means a multi-line Invoke-RestMethod call. This
  wrapper makes the common operations single-line:

    status [dot.path]     GET /status; optionally print one value (arrays index with .0 .1 ...)
    get <endpoint> [path] GET any endpoint, e.g. /animesh, /animation?id=..., /events
    do <action> [k=v ...] POST /input; values are typed automatically (numbers, true/false, raw
                          JSON when they start with { or [, strings otherwise)
    key <name> [down=true] [modifiers=Shift]   shortcut for do key
    wait <path> <op> <value> [-Timeout s]      poll /status until a value matches
                          ops: eq ne gt ge lt le contains (numeric for comparisons)
    events [-Category x] [-Count n] [-After seq] [-Follow]   print diagnostic events
    gpusplit [-Seconds 6] GPU and render-thread ms of the main scene pass by draw class
    shot <file>           download /screenshot to a PNG
    help                  print usage

  Default port is 18767 (tools/start-live-viewer.ps1); pass -Port 18766 for the fixture.
  Exit codes: 0 success, 1 wait timeout, 2 request/usage failure.

.EXAMPLE
  tools/sl.ps1 status session.connected
  tools/sl.ps1 status renderer.frameTiming.AverageIntervalMs

.EXAMPLE
  tools/sl.ps1 do selectWorld
  tools/sl.ps1 do teleportRegionByName name=Zoobyland positionX=141 positionY=123 positionZ=21
  tools/sl.ps1 key key=W down=true
  tools/sl.ps1 key key=W up=true

.EXAMPLE
  tools/sl.ps1 wait renderer.frameLoop.probeCapturesPending eq 0 -Timeout 20

.EXAMPLE
  tools/sl.ps1 events -Category renderer -Count 5
  tools/sl.ps1 events -Follow

.EXAMPLE
  tools/sl.ps1 shot agent-temp/live.png
#>
param(
    [Parameter(Position = 0)]
    [string]$Command = 'help',
    [Parameter(Position = 1, ValueFromRemainingArguments = $true)]
    [string[]]$Rest,
    [int]$Port = 18767,
    [string]$BaseUrl,
    [string]$Category,
    [int]$Count = 20,
    [long]$After = -1,
    [double]$Timeout = 30,
    [int]$IntervalMs = 250,
    [double]$Seconds = 6,
    [switch]$Follow,
    [switch]$GpuTiming,
    [switch]$Json
)

$ErrorActionPreference = 'Stop'
$root = if ([string]::IsNullOrWhiteSpace($BaseUrl)) {
    "http://127.0.0.1:$Port"
}
else {
    $BaseUrl.TrimEnd('/')
}
$rest = @($Rest | Where-Object { $null -ne $_ })

function Show-Usage {
    Write-Output @'
Usage: tools/sl.ps1 <command> [arguments] [-Port 18767|-BaseUrl URL]

  status [dot.path]         GET /status; print the whole JSON or one value
  get <endpoint> [path]     GET an endpoint; the endpoint may include a query string
  do <action> [key=value]   POST /input; numbers, true/false and raw {json}/[json] are typed
  key <name> [down=true] [modifiers=Shift]   send a keyboard event
  wait <path> <op> <value>  poll /status: eq ne gt ge lt le contains (default timeout 30 s)
  events [-Category x] [-Count n] [-After seq] [-Follow]
  perf [-Seconds 6] [-GpuTiming] [-Json]   activate the window, select World, reset the
                            timing window, sample, and print frame/stage costs
  gpusplit [-Seconds 6] [-Json]   GPU ms of the main scene pass by draw class (static opaque,
                            masked, terrain, avatars, cards, blend, water, ...), largest first
  doctor [-Json]            one-shot health check (connection, renderer, scene, uploads)
  watch <dot.path> [-Timeout s]   print a status value whenever it changes
  shot <file>               save /screenshot
  help

Examples:
  tools/sl.ps1 status session.connected
  tools/sl.ps1 do selectWorld
  tools/sl.ps1 do teleportRegionByName name=Zoobyland positionX=141 positionY=123 positionZ=21
  tools/sl.ps1 wait renderer.frameLoop.probeCapturesPending eq 0 -Timeout 20
  tools/sl.ps1 events -Category pointer -Count 5
  tools/sl.ps1 perf -GpuTiming -Seconds 5
  tools/sl.ps1 shot agent-temp/live.png
'@
}

function Get-Diagnostics([string]$endpoint) {
    $path = $endpoint.TrimStart('/')
    $uri = if ($path.Contains('?')) {
        "$root/$path"
    }
    else {
        "$root/$path"
    }
    return Invoke-RestMethod -Uri $uri -TimeoutSec 20
}

function Send-Diagnostics([string]$body) {
    return Invoke-RestMethod -Method Post -Uri "$root/input" -ContentType 'application/json' -Body $body -TimeoutSec 30
}

function Convert-ValueToken([string]$text) {
    if ($text -eq 'null') {
        return $null
    }
    if ($text -eq 'true') {
        return $true
    }
    if ($text -eq 'false') {
        return $false
    }
    if ($text.StartsWith('{') -or $text.StartsWith('[')) {
        # Raw JSON literal: embed it as-is by returning a marker the caller recognizes.
        return [pscustomobject]@{ RawJson = $text }
    }

    $longValue = 0L
    if ([long]::TryParse($text, [Globalization.NumberStyles]::Integer, [Globalization.CultureInfo]::InvariantCulture, [ref]$longValue)) {
        return $longValue
    }
    $doubleValue = 0.0
    if ([double]::TryParse($text, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$doubleValue)) {
        return $doubleValue
    }

    return $text
}

function ConvertTo-ActionBody([string]$action, [string[]]$pairs) {
    if ($action -notmatch '^[A-Za-z][A-Za-z0-9_]*$') {
        throw "Invalid action name '$action'."
    }

    $parts = New-Object System.Collections.Generic.List[string]
    $parts.Add('"action":' + (ConvertTo-Json $action -Compress))
    foreach ($pair in $pairs) {
        $separator = $pair.IndexOf('=')
        if ($separator -le 0) {
            throw "Expected key=value, got '$pair'."
        }

        $key = $pair.Substring(0, $separator)
        if ($key -notmatch '^[A-Za-z_][A-Za-z0-9_]*$') {
            throw "Invalid field name '$key'."
        }

        $valueText = $pair.Substring($separator + 1)
        $value = Convert-ValueToken $valueText
        $jsonValue = if ($value -is [pscustomobject] -and $null -ne $value.PSObject.Properties['RawJson']) {
            $value.RawJson
        }
        elseif ($null -eq $value) {
            'null'
        }
        elseif ($value -is [bool]) {
            if ($value) { 'true' } else { 'false' }
        }
        elseif ($value -is [long] -or $value -is [double]) {
            [string]$value.ToString([Globalization.CultureInfo]::InvariantCulture)
        }
        else {
            ConvertTo-Json ([string]$value) -Compress
        }

        $parts.Add((ConvertTo-Json $key -Compress) + ':' + $jsonValue)
    }

    return '{' + ($parts -join ',') + '}'
}

function Read-ValueAtPath($value, [string]$path) {
    if ([string]::IsNullOrWhiteSpace($path)) {
        return $value
    }

    $current = $value
    foreach ($segment in $path.Split('.')) {
        if ($null -eq $current) {
            return $null
        }

        $index = 0
        if ([int]::TryParse($segment, [ref]$index)) {
            $current = $current[$index]
            continue
        }

        $property = $current.PSObject.Properties[$segment]
        if ($null -eq $property) {
            throw "The status object has no '$segment' at this path."
        }

        $current = $property.Value
    }

    # The comma keeps an array (including an empty one) as a single pipeline object; without it
    # PowerShell unrolls the array and an empty list becomes indistinguishable from null.
    return ,$current
}

function Format-Value($value) {
    if ($null -eq $value) {
        return 'null'
    }
    if ($value -is [bool]) {
        return $value.ToString().ToLowerInvariant()
    }
    if ($value -is [System.ValueType] -or $value -is [string]) {
        return [string]$value
    }
    return (ConvertTo-Json -InputObject $value -Depth 10 -Compress)
}

function Test-WaitMatch($actual, [string]$op, [string]$expected) {
    $actualText = Format-Value $actual
    if ($op -in @('eq', 'ne')) {
        $actualNumber = 0.0
        $expectedNumber = 0.0
        $bothNumeric = [double]::TryParse($actualText, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$actualNumber) -and
            [double]::TryParse($expected, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$expectedNumber)
        $equal = if ($bothNumeric) {
            $actualNumber -eq $expectedNumber
        }
        else {
            [string]::Equals($actualText, $expected, [StringComparison]::OrdinalIgnoreCase)
        }
        if ($op -eq 'eq') {
            return $equal
        }

        return (-not $equal)
    }

    if ($op -eq 'contains') {
        return $actualText.IndexOf($expected, [StringComparison]::OrdinalIgnoreCase) -ge 0
    }

    if ($op -notin @('gt', 'ge', 'lt', 'le')) {
        throw "Unknown wait operator '$op'. Use eq, ne, gt, ge, lt, le or contains."
    }

    $left = 0.0
    $right = 0.0
    if ([double]::TryParse($actualText, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$left) -eq $false -or
        [double]::TryParse($expected, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$right) -eq $false) {
        throw "The '$op' operator needs numeric values; got '$actualText' and '$expected'."
    }

    switch ($op) {
        'gt' { return $left -gt $right }
        'ge' { return $left -ge $right }
        'lt' { return $left -lt $right }
        'le' { return $left -le $right }
    }
}

function Write-EventRow($event) {
    $data = ''
    if ($null -ne $event.PSObject.Properties['data'] -and $null -ne $event.data) {
        $data = ' ' + ($event.data | ConvertTo-Json -Depth 8 -Compress)
    }
    Write-Output ('[{0}] {1} [{2}] {3}{4}' -f $event.sequence, $event.timestamp, $event.category, $event.message, $data)
}

try {
    switch ($Command.ToLowerInvariant()) {
        'help' {
            Show-Usage
            exit 0
        }
        'status' {
            $status = Get-Diagnostics 'status'
            if ($rest.Count -eq 0) {
                $status | ConvertTo-Json -Depth 20
            }
            else {
                Write-Output (Format-Value (Read-ValueAtPath $status $rest[0]))
            }
            exit 0
        }
        'get' {
            if ($rest.Count -eq 0) {
                throw 'get needs an endpoint, e.g. get animesh.'
            }
            $value = Get-Diagnostics $rest[0]
            $path = if ($rest.Count -gt 1) { $rest[1] } else { '' }
            if ([string]::IsNullOrWhiteSpace($path)) {
                $value | ConvertTo-Json -Depth 20
            }
            else {
                Write-Output (Format-Value (Read-ValueAtPath $value $path))
            }
            exit 0
        }
        'do' {
            if ($rest.Count -eq 0) {
                throw 'do needs an action, e.g. do selectWorld.'
            }
            $action = $rest[0]
            $pairs = if ($rest.Count -gt 1) { @($rest[1..($rest.Count - 1)]) } else { @() }
            $body = ConvertTo-ActionBody $action $pairs
            Send-Diagnostics $body | ConvertTo-Json -Depth 12
            exit 0
        }
        'key' {
            $pairs = @('down=true')
            $name = $null
            foreach ($item in $rest) {
                if ($item.StartsWith('key=')) {
                    $name = $item.Substring(4)
                }
                else {
                    $pairs += $item
                }
            }
            if ([string]::IsNullOrWhiteSpace($name)) {
                throw 'key needs key=<Avalonia key name>, e.g. key key=W down=true.'
            }
            $body = ConvertTo-ActionBody 'key' (@('key=' + $name) + $pairs)
            Send-Diagnostics $body | ConvertTo-Json -Depth 12
            exit 0
        }
        'wait' {
            if ($rest.Count -lt 3) {
                throw 'wait needs <dot.path> <op> <value>, e.g. wait session.connected eq true.'
            }
            $path = $rest[0]
            $op = $rest[1].ToLowerInvariant()
            $expected = $rest[2]
            $started = Get-Date
            $lastText = ''
            while (((Get-Date) - $started).TotalSeconds -le $Timeout) {
                try {
                    $status = Get-Diagnostics 'status'
                }
                catch {
                    # The viewer's diagnostics endpoint is unavailable or still binding during
                    # start-up; keep waiting instead of failing the whole probe.
                    Start-Sleep -Milliseconds $IntervalMs
                    continue
                }

                $actual = Read-ValueAtPath $status $path
                $lastText = Format-Value $actual
                if (Test-WaitMatch $actual $op $expected) {
                    Write-Output ('{0} = {1} (wanted {2} {3}; matched in {4:N0} ms)' -f $path, $lastText, $op, $expected, ((Get-Date) - $started).TotalMilliseconds)
                    exit 0
                }
                Start-Sleep -Milliseconds $IntervalMs
            }

            Write-Output ('Timed out after {0} s: {1} is {2}, wanted {3} {4}.' -f $Timeout, $path, $lastText, $op, $expected)
            exit 1
        }
        'events' {
            $lastSequence = $After
            do {
                $query = 'events?count=' + [math]::Max(1, $Count)
                if (-not [string]::IsNullOrWhiteSpace($Category)) {
                    $query += '&category=' + [uri]::EscapeDataString($Category)
                }
                if ($lastSequence -ge 0) {
                    $query += '&after=' + $lastSequence
                }

                $response = Get-Diagnostics $query
                foreach ($event in @($response.events)) {
                    Write-EventRow $event
                    if ($null -ne $event.sequence -and [long]$event.sequence -gt $lastSequence) {
                        $lastSequence = [long]$event.sequence
                    }
                }

                if ($Follow) {
                    Start-Sleep -Milliseconds $IntervalMs
                }
            }
            while ($Follow)
            exit 0
        }
        'perf' {
            if ($Seconds -le 0) {
                throw 'perf needs a positive -Seconds value.'
            }

            # Frame-rate samples are meaningless on an inactive window (the renderer presents at a
            # reduced rate) or without the World tab attached, so normalize both first.
            Send-Diagnostics '{"action":"selectWorld"}' | Out-Null
            Send-Diagnostics '{"action":"activateWindow"}' | Out-Null
            $enabledGpu = $false
            if ($GpuTiming) {
                Send-Diagnostics '{"action":"gpuTiming","enabled":true}' | Out-Null
                $enabledGpu = $true
                for ($attempt = 0; $attempt -lt 50; $attempt++) {
                    Start-Sleep -Milliseconds 100
                    $probe = Get-Diagnostics 'status'
                    if ($probe.renderer.gpuTiming.supported -eq $true -and $probe.renderer.gpuTiming.results -gt 0) {
                        break
                    }
                }
            }

            Send-Diagnostics '{"action":"resetPerformance"}' | Out-Null
            Start-Sleep -Seconds $Seconds
            $status = Get-Diagnostics 'status'
            if ($enabledGpu) {
                Send-Diagnostics '{"action":"gpuTiming","enabled":false}' | Out-Null
            }

            $timing = $status.renderer.frameTiming
            $stages = $status.renderer.stagesAverage
            $gpu = $status.renderer.gpuStages
            $gpuSupported = $status.renderer.gpuTiming.supported -eq $true
            $interval = [double]$timing.AverageIntervalMs
            $fps = 0
            if ($interval -gt 0) {
                $fps = [math]::Round(1000.0 / $interval, 1)
            }
            $gpuScene = $null
            $gpuSun = $null
            $gpuSpot = $null
            $gpuPost = $null
            $gpuAlpha = $null
            $gpuImpostor = $null
            if ($gpuSupported) {
                $gpuScene = $gpu.SceneMilliseconds
                $gpuSun = $gpu.ShadowMilliseconds
                $gpuSpot = $gpu.SpotShadowMilliseconds
                $gpuPost = $gpu.PostMilliseconds
                $gpuAlpha = $gpu.SceneAlphaMilliseconds
                $gpuImpostor = $gpu.ImpostorMilliseconds
            }

            $result = [ordered]@{
                seconds = $Seconds
                qualityLevel = $status.renderer.frameLoop.qualityLevel
                renderer = $status.renderer.frameLoop.rendererName
                samples = $timing.Samples
                fps = $fps
                intervalAverageMs = $interval
                p50Ms = $timing.P50IntervalMs
                p95Ms = $timing.P95IntervalMs
                p99Ms = $timing.P99IntervalMs
                maximumMs = $timing.MaximumIntervalMs
                hitches = $timing.Hitches
                renderAverageMs = $timing.AverageRenderMs
                sceneMs = $stages.SceneMilliseconds
                shadowMs = $stages.ShadowMilliseconds
                spotShadowMs = $stages.SpotShadowMilliseconds
                particleMs = $stages.ParticleMilliseconds
                meshUploadMs = $stages.MeshUploadMilliseconds
                textureUploadMs = $stages.TextureUploadMilliseconds
                gpuSupported = $gpuSupported
                gpuSceneMs = $gpuScene
                gpuSunMs = $gpuSun
                gpuSpotMs = $gpuSpot
                gpuPostMs = $gpuPost
                gpuAlphaMs = $gpuAlpha
                gpuImpostorMs = $gpuImpostor
            }

            if ($Json) {
                $result | ConvertTo-Json -Depth 6
                exit 0
            }

            Write-Output ('perf {0}s  quality={1}  {2}' -f $Seconds, $status.renderer.frameLoop.qualityLevel, $status.renderer.frameLoop.rendererName)
            Write-Output ('frames {0}  fps {1:N1}  interval avg {2:N1}  p50 {3:N1}  p95 {4:N1}  p99 {5:N1}  max {6:N1}  hitches {7}' -f `
                $timing.Samples, $fps, $interval, $timing.P50IntervalMs, $timing.P95IntervalMs, $timing.P99IntervalMs, $timing.MaximumIntervalMs, $timing.Hitches)
            Write-Output ('cpu ms  render {0:N1}  scene {1:N1}  shadow {2:N1}  spot {3:N1}  particles {4:N1}  upload {5:N1}/{6:N1}' -f `
                $timing.AverageRenderMs, $stages.SceneMilliseconds, $stages.ShadowMilliseconds, $stages.SpotShadowMilliseconds, $stages.ParticleMilliseconds, $stages.MeshUploadMilliseconds, $stages.TextureUploadMilliseconds)
            if ($gpuSupported) {
                Write-Output ('gpu ms  scene {0:N2}  alpha {4:N2}  impostor {5:N2}  sun {1:N2}  spot {2:N2}  post {3:N2}' -f $gpuScene, $gpuSun, $gpuSpot, $gpuPost, $gpuAlpha, $gpuImpostor)
            }
            else {
                Write-Output 'gpu ms  unavailable (use -GpuTiming on a driver with EXT_disjoint_timer_query)'
            }
            exit 0
        }
        'gpusplit' {
            if ($Seconds -le 0) {
                throw 'gpusplit needs a positive -Seconds value.'
            }

            # Where the GPU time of the main scene pass goes (renderer.gpuSceneSplit). One frame in two is
            # sampled; at 60 FPS with head-room the GPU clocks down and the figures stretch, so read the
            # shares, or hold `do gpuStress repeat=5` first to get milliseconds at full clock.
            Send-Diagnostics '{"action":"selectWorld"}' | Out-Null
            Send-Diagnostics '{"action":"activateWindow"}' | Out-Null
            $wasEnabled = (Get-Diagnostics 'status').renderer.gpuSceneSplit.enabled -eq $true
            Send-Diagnostics '{"action":"gpuSceneSplit","enabled":true,"every":2}' | Out-Null
            Start-Sleep -Milliseconds 500
            Send-Diagnostics '{"action":"resetPerformance"}' | Out-Null
            Start-Sleep -Seconds $Seconds
            $status = Get-Diagnostics 'status'
            if (-not $wasEnabled) {
                Send-Diagnostics '{"action":"gpuSceneSplit","enabled":false}' | Out-Null
            }

            $split = $status.renderer.gpuSceneSplit
            if ($Json) {
                $split | ConvertTo-Json -Depth 6
                exit 0
            }

            if ($split.frames -le 0) {
                Write-Output "gpusplit: no sampled frames (state: $($split.state))"
                exit 2
            }

            $repeat = [Math]::Max(1, [int]$split.stressRepeat)
            Write-Output ('gpusplit {0}s  {1} sampled frames ({2} dropped)  scene pass gpu {3:N2} ms  cpu {5:N2} ms{4}' -f `
                $Seconds, $split.frames, $split.droppedFrames, $split.sceneMilliseconds, $(if ($repeat -gt 1) { "  (gpuStress x$repeat, $([math]::Round($split.sceneMilliseconds / $repeat, 2)) ms gpu a pass)" } else { '' }), $split.sceneCpuMilliseconds)
            Write-Output ('  (timer query calls cost another {0:N2} ms of cpu a sampled frame; cpu ms excludes them)' -f $split.queryCpuMilliseconds)
            Write-Output '  part            gpu ms  share   cpu ms    runs'
            foreach ($part in ($split.parts | Sort-Object milliseconds -Descending)) {
                Write-Output ('  {0,-14} {1,7:N2}  {2,5:P0}  {3,7:N2}  {4,6:N1}' -f $part.part, $part.milliseconds, $part.share, $part.cpuMilliseconds, $part.segments)
            }
            exit 0
        }
        'doctor' {
            $status = Get-Diagnostics 'status'
            $frameLoop = $status.renderer.frameLoop
            $frames = $status.renderer.frameTiming
            $textures = $status.renderer.textureCache
            $checks = New-Object System.Collections.Generic.List[object]
            $checks.Add([pscustomobject]@{ name = 'diagnostics'; ok = $true; detail = $root })

            $connected = $status.session.connected -eq $true
            $sessionDetail = if ($connected) {
                "$($status.session.state) in $($status.session.region) (self $($status.session.selfId))"
            }
            else {
                [string]$status.session.state
            }
            $checks.Add([pscustomobject]@{ name = 'session'; ok = $connected; detail = $sessionDetail })

            $attached = $frameLoop.attached -eq $true
            $interval = [double]$frames.AverageIntervalMs
            $fps = 0.0
            if ($interval -gt 0) {
                $fps = [math]::Round(1000.0 / $interval, 1)
            }
            $checks.Add([pscustomobject]@{
                name = 'renderer'
                ok = $attached
                detail = "attached=$attached frames=$($frameLoop.renderedFrames) fps=$fps samples=$($frames.Samples)"
            })

            $noError = [string]::IsNullOrEmpty([string]$status.renderer.initializationError) -and
                [string]::IsNullOrEmpty([string]$status.renderer.failureDetail)
            $checks.Add([pscustomobject]@{
                name = 'render-errors'
                ok = $noError
                detail = if ($noError) { 'none' } else { "$($status.renderer.initializationError) $($status.renderer.failureDetail)" }
            })

            $uploadFailures = [int]$textures.gpuTextureUploadFailures
            $checks.Add([pscustomobject]@{
                name = 'uploads'
                ok = $uploadFailures -eq 0
                detail = "$uploadFailures GPU texture upload failures, $($textures.queuedUploads) queued"
            })

            $scene = $status.scene
            $checks.Add([pscustomobject]@{
                name = 'scene'
                ok = $true
                detail = "$($scene.objects) objects, $($scene.avatars) avatars, $($scene.textures) textures, quality $($frameLoop.qualityLevel)"
            })

            $animeshCount = -1
            try {
                $animeshCount = [int](Get-Diagnostics 'animesh').count
            }
            catch {
                $animeshCount = -1
            }
            $checks.Add([pscustomobject]@{
                name = 'animesh'
                ok = $animeshCount -ge 0
                detail = "$animeshCount ObjectAnimation states"
            })

            $failed = @($checks | Where-Object { $_.ok -ne $true })
            $ok = $failed.Count -eq 0
            if ($Json) {
                [ordered]@{
                    timestamp = (Get-Date).ToUniversalTime().ToString('o')
                    baseUrl = $root
                    ok = $ok
                    checks = $checks
                } | ConvertTo-Json -Depth 6
            }
            else {
                foreach ($check in $checks) {
                    $marker = if ($check.ok -eq $true) { 'OK' } else { 'FAIL' }
                    Write-Output ('{0,-4} {1,-13} {2}' -f $marker, $check.name, $check.detail)
                }
                if ($ok) {
                    Write-Output 'doctor: PASS'
                }
                else {
                    Write-Output 'doctor: FAIL'
                }
            }

            if ($ok) { exit 0 } else { exit 1 }
        }
        'watch' {
            if ($rest.Count -eq 0) {
                throw 'watch needs a dot.path, e.g. watch session.state.'
            }

            $path = $rest[0]
            $started = Get-Date
            $lastText = $null
            $hasLast = $false
            while (((Get-Date) - $started).TotalSeconds -le $Timeout) {
                try {
                    $status = Get-Diagnostics 'status'
                }
                catch {
                    Start-Sleep -Milliseconds $IntervalMs
                    continue
                }

                $text = Format-Value (Read-ValueAtPath $status $path)
                if ($hasLast -eq $false -or $text -ne $lastText) {
                    Write-Output ('{0} {1} = {2}' -f (Get-Date).ToString('HH:mm:ss.fff'), $path, $text)
                    $lastText = $text
                    $hasLast = $true
                }
                Start-Sleep -Milliseconds $IntervalMs
            }
            exit 0
        }
        'shot' {
            if ($rest.Count -eq 0) {
                throw 'shot needs an output path, e.g. shot agent-temp/live.png.'
            }
            $output = $rest[0]
            $directory = Split-Path -Parent $output
            if (-not [string]::IsNullOrWhiteSpace($directory)) {
                New-Item -ItemType Directory -Force -Path $directory | Out-Null
            }
            Invoke-WebRequest "$root/screenshot" -OutFile $output -TimeoutSec 30 | Out-Null
            Write-Output ((Resolve-Path -LiteralPath $output).Path)
            exit 0
        }
        default {
            Show-Usage
            exit 2
        }
    }
}
catch {
    Write-Output ('Error: ' + $_.Exception.Message)
    exit 2
}
