#requires -Version 5.1
<#
.SYNOPSIS
    Runs a live-renderer benchmark through the GUI smoke auto-login path.

.DESCRIPTION
    Uses tools/gui-live-smoke.ps1 -OnlyStatus to log in with the saved smoke profile, opens the
    World tab, lets the region settle for the requested number of seconds, and prints the
    renderer's frame timing, stage costs, texture/object cache state, mesh builds, load timeline
    and runtime GC counters as JSON.

.PARAMETER AccountIndex
    Smoke profile index (0 = primary/badcoder, 1 = disposable fixture account).

.PARAMETER SampleSeconds
    Seconds between selecting the World tab and sampling /status.

.PARAMETER ColdObjectCache
    Points the persistent object cache at a disposable temp directory, so the run measures a cold
    revisit without touching the user's saved cache. The directory is deleted afterwards.

.PARAMETER ColdDiskCache
    Also isolates the asset and decoded-texture caches in disposable temp directories, for a fully
    cold asset/texture/object load. The directories are deleted afterwards.

.PARAMETER GpuTiming
    Enables EXT_disjoint_timer_query GPU stage timings for the run.

.PARAMETER Location
    Logs in directly at a named region (e.g. "Sandbox Cordova") instead of the smoke profile's last
    location. The profile itself is not changed.

.PARAMETER Port
    Loopback diagnostics port used during the run.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools/benchmark-live.ps1 -SampleSeconds 20

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools/benchmark-live.ps1 -ColdObjectCache -GpuTiming

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools/benchmark-live.ps1 -Location "Sandbox Cordova" -ColdDiskCache
#>
param(
    [int]$AccountIndex = 0,
    [int]$SampleSeconds = 20,
    [int]$Port = 46440,
    [switch]$ColdObjectCache,
    [switch]$ColdDiskCache,
    [switch]$GpuTiming,
    [string]$Location
)

$ErrorActionPreference = 'Stop'
$statusPath = Join-Path $env:TEMP ('fopslop-live-status-' + [guid]::NewGuid().ToString('N') + '.json')
$cacheDirectory = $null
$assetCacheDirectory = $null
$decodedCacheDirectory = $null
if ($ColdObjectCache -or $ColdDiskCache) {
    $cacheDirectory = Join-Path $env:TEMP ('fopslop-live-object-cache-' + [guid]::NewGuid().ToString('N'))
    $env:LIBFOPSLOP_OBJECT_CACHE_DIR = $cacheDirectory
}
if ($ColdDiskCache) {
    $assetCacheDirectory = Join-Path $env:TEMP ('fopslop-live-asset-cache-' + [guid]::NewGuid().ToString('N'))
    $decodedCacheDirectory = Join-Path $env:TEMP ('fopslop-live-decoded-cache-' + [guid]::NewGuid().ToString('N'))
    $env:LIBFOPSLOP_ASSET_CACHE_DIR = $assetCacheDirectory
    $env:LIBFOPSLOP_DECODED_TEXTURE_CACHE_DIR = $decodedCacheDirectory
}
if ($GpuTiming) {
    $env:LIBFOPSLOP_GPU_TIMING = '1'
}

try {
    $smokeArguments = @(
        '-OnlyStatus',
        '-AccountIndex', $AccountIndex,
        '-DiagnosticsPort', $Port,
        '-StatusPath', $statusPath,
        '-StatusDelaySeconds', $SampleSeconds,
        '-SelectWorldForStatus'
    )
    if (-not [string]::IsNullOrWhiteSpace($Location)) {
        $smokeArguments += @('-StartLocation', $Location)
    }
    # Keep stdout machine-parseable: the smoke script's markers are only surfaced when the capture
    # fails. Successful runs print exactly one JSON object.
    $smokeOutput = & powershell -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'gui-live-smoke.ps1') @smokeArguments
    if ($LASTEXITCODE -ne 0) {
        $smokeOutput | Write-Output
        throw "The live status capture failed with exit code $LASTEXITCODE."
    }
    if ((Test-Path -LiteralPath $statusPath) -eq $false) {
        $smokeOutput | Write-Output
        throw 'The live status file was not captured.'
    }

    $status = Get-Content -LiteralPath $statusPath -Raw | ConvertFrom-Json
    $result = [ordered]@{
        capturedAt = $status.timestamp
        region = $status.session.region
        sampleSeconds = $SampleSeconds
        coldObjectCache = [bool]($ColdObjectCache -or $ColdDiskCache)
        coldDiskCache = [bool]$ColdDiskCache
        frameTiming = $status.renderer.frameTiming
        stages = $status.renderer.stages
        gpuStages = $status.renderer.gpuStages
        gpuTiming = $status.renderer.gpuTiming
        frameLoop = $status.renderer.frameLoop
        meshBuilds = $status.renderer.meshBuilds
        textureCache = $status.renderer.textureCache
        loadTimeline = $status.loadTimeline
        objectCache = $status.objectCache
        runtime = $status.runtime
        scene = $status.scene
    }
    $result | ConvertTo-Json -Depth 10
}
finally {
    Remove-Item Env:LIBFOPSLOP_OBJECT_CACHE_DIR, Env:LIBFOPSLOP_ASSET_CACHE_DIR, Env:LIBFOPSLOP_DECODED_TEXTURE_CACHE_DIR,
        Env:LIBFOPSLOP_GPU_TIMING -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $statusPath) {
        Remove-Item -LiteralPath $statusPath -ErrorAction SilentlyContinue
    }
    foreach ($directory in @($cacheDirectory, $assetCacheDirectory, $decodedCacheDirectory)) {
        if ($directory -and (Test-Path -LiteralPath $directory)) {
            Remove-Item -LiteralPath $directory -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}
