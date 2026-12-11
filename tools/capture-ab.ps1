#requires -Version 5.1
<#
.SYNOPSIS
Captures the viewer framebuffer before and after a diagnostics /input action and reports pixel-difference
statistics, so a renderer A/B (bloom, shadows, normal maps, avatar debug filters, environment position, ...)
can be verified without a separate image tool.

.DESCRIPTION
Sequence: GET /screenshot -> POST /input <Action> -> wait -> GET /screenshot -> optional POST /input
<RestoreAction> -> compare. The script writes <Name>-before.png and <Name>-after.png to -OutDirectory and
prints the mean absolute per-pixel difference (summed over R+G+B, 0..765), the number of pixels differing by
more than 12, the maximum difference and its coordinate, and optionally the same statistics for a region.

Animated content (clouds, water ripples, avatar animation) changes pixels between any two captures, so use a
static camera, force the environment (environmentPosition) and treat a whole-image mean of ~1-3 as noise.
Pass -FreezeTime to stop water/cloud/texture/particle animation (freezeTime input action) for the duration of
the capture, which removes that noise entirely.
The status line's FPS is a 600-frame mean; screenshot capture itself adds a frame hitch.

.PARAMETER Action
JSON body posted to /input between the captures, e.g. '{"action":"bloom","enabled":false}'.

.PARAMETER ActionFile
Path to a file containing the JSON action body. Use this instead of -Action when the JSON is complex or the
calling shell mangles embedded double quotes.

.PARAMETER RestoreAction
Optional JSON body posted to /input after the second capture, e.g. '{"action":"bloom","enabled":true}'.

.PARAMETER RestoreActionFile
Path to a file containing the restore JSON body.

.PARAMETER RegionX / RegionY / RegionWidth / RegionHeight
Optional crop for the region statistics (framebuffer pixels, origin top-left).

.PARAMETER FreezeTime
Freeze the render clock (water ripples, cloud drift, texture animation, particles) at a fixed shader time
before the first capture and resume it after the A/B, so the two captures differ only in the action under test.

.EXAMPLE
tools/capture-ab.ps1 -BaseUrl http://127.0.0.1:46520 -Action '{"action":"materialChannels","normal":true}' `
    -RestoreAction '{"action":"materialChannels"}' -Name normals -RegionX 700 -RegionY 600 -RegionWidth 260 -RegionHeight 540
#>
param(
    [string]$BaseUrl = 'http://127.0.0.1:46290',
    [string]$Action,
    [string]$ActionFile,
    [string]$RestoreAction,
    [string]$RestoreActionFile,
    [string]$Name = 'capture-ab',
    [string]$OutDirectory = $env:TEMP,
    [int]$SettleMilliseconds = 800,
    [int]$RegionX = 0,
    [int]$RegionY = 0,
    [int]$RegionWidth = 0,
    [int]$RegionHeight = 0,
    [switch]$FreezeTime,
    [string]$Token
)

$ErrorActionPreference = 'Stop'
if (-not [string]::IsNullOrEmpty($ActionFile)) {
    $Action = Get-Content -Raw -LiteralPath $ActionFile
}
if (-not [string]::IsNullOrEmpty($RestoreActionFile)) {
    $RestoreAction = Get-Content -Raw -LiteralPath $RestoreActionFile
}
if ([string]::IsNullOrEmpty($Action)) {
    throw 'Provide -Action or -ActionFile with the /input JSON body.'
}
$root = $BaseUrl.TrimEnd('/')
$query = if ([string]::IsNullOrEmpty($Token)) { '' } else { '?token=' + [Uri]::EscapeDataString($Token) }
$beforePath = Join-Path $OutDirectory ($Name + '-before.png')
$afterPath = Join-Path $OutDirectory ($Name + '-after.png')

if ($FreezeTime) {
    Invoke-RestMethod -Method Post -Uri ($root + '/input' + $query) -ContentType 'application/json' `
        -Body '{"action":"freezeTime","enabled":true,"time":3.5}' -TimeoutSec 15 | Out-Null
    Start-Sleep -Milliseconds 300
}

Invoke-WebRequest -Uri ($root + '/screenshot' + $query) -OutFile $beforePath -TimeoutSec 30 | Out-Null
Invoke-RestMethod -Method Post -Uri ($root + '/input' + $query) -ContentType 'application/json' `
    -Body $Action -TimeoutSec 15 | Out-Null
Start-Sleep -Milliseconds $SettleMilliseconds
Invoke-WebRequest -Uri ($root + '/screenshot' + $query) -OutFile $afterPath -TimeoutSec 30 | Out-Null
if (-not [string]::IsNullOrEmpty($RestoreAction)) {
    Invoke-RestMethod -Method Post -Uri ($root + '/input' + $query) -ContentType 'application/json' `
        -Body $RestoreAction -TimeoutSec 15 | Out-Null
}
if ($FreezeTime) {
    Invoke-RestMethod -Method Post -Uri ($root + '/input' + $query) -ContentType 'application/json' `
        -Body '{"action":"freezeTime","enabled":false}' -TimeoutSec 15 | Out-Null
}
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

public static class CaptureAbDiff
{
    public static string Run(string beforePath, string afterPath, bool hasRegion,
        int rx, int ry, int rw, int rh)
    {
        using (Bitmap before = new Bitmap(beforePath))
        using (Bitmap after = new Bitmap(afterPath))
        {
            if (before.Width != after.Width || before.Height != after.Height)
                return string.Format("size-mismatch before={0}x{1} after={2}x{3}",
                    before.Width, before.Height, after.Width, after.Height);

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
            long maximum = 0;
            int maximumX = 0;
            int maximumY = 0;
            long regionSum = 0;
            long regionChanged = 0;
            long regionMaximum = 0;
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
                    if (difference > maximum) { maximum = difference; maximumX = x; maximumY = y; }
                    if (hasRegion && x >= rx && x < rx + rw && y >= ry && y < ry + rh)
                    {
                        regionSum += difference;
                        if (difference > 12) regionChanged++;
                        if (difference > regionMaximum) regionMaximum = difference;
                    }
                }
            }

            double total = (double)before.Width * before.Height;
            string result = string.Format(
                "mean={0:F3} changed>12={1} max={2} at {3},{4}",
                sum / total, changed, maximum, maximumX, maximumY);
            if (hasRegion)
            {
                result += string.Format(
                    " regionMean={0:F3} regionChanged>12={1} regionMax={2} region={3},{4} {5}x{6}",
                    regionSum / ((double)rw * rh), regionChanged, regionMaximum, rx, ry, rw, rh);
            }

            return result;
        }
    }
}
'@

$hasRegion = ($RegionWidth -gt 0) -and ($RegionHeight -gt 0)
$stats = [CaptureAbDiff]::Run($beforePath, $afterPath, $hasRegion,
    $RegionX, $RegionY, $RegionWidth, $RegionHeight)
Write-Output ('BEFORE ' + $beforePath)
Write-Output ('AFTER  ' + $afterPath)
Write-Output ('ACTION ' + $Action)
Write-Output ('DIFF   ' + $stats)
