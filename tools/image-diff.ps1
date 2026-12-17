#requires -Version 5.1
<#
.SYNOPSIS
  Compares two existing PNG captures and prints mean per-pixel difference (R+G+B, 0..765), the share of
  sampled pixels differing by more than 12, and the sample count.

.DESCRIPTION
  For a live before/after around a diagnostics action, prefer tools/capture-ab.ps1, which captures both
  frames itself and supports region statistics and -FreezeTime. Use this for files you already have
  (render-regression outputs, ui-window captures). A whole-image mean of ~1-3 is animation noise.

.EXAMPLE
  tools/image-diff.ps1 -A agent-temp/x/before.png -B agent-temp/x/after.png -Step 1
#>
param(
    [Parameter(Mandatory = $true)][string]$A,
    [Parameter(Mandatory = $true)][string]$B,
    [int]$Step = 2
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$imageA = [System.Drawing.Bitmap]::FromFile((Resolve-Path -LiteralPath $A))
$imageB = [System.Drawing.Bitmap]::FromFile((Resolve-Path -LiteralPath $B))
try {
    if ($imageA.Width -ne $imageB.Width -or $imageA.Height -ne $imageB.Height) {
        "warning: sizes differ ($($imageA.Width)x$($imageA.Height) vs $($imageB.Width)x$($imageB.Height)); comparing the overlap"
    }

    $width = [Math]::Min($imageA.Width, $imageB.Width)
    $height = [Math]::Min($imageA.Height, $imageB.Height)
    $sum = 0.0
    $changed = 0
    $count = 0
    for ($y = 0; $y -lt $height; $y += $Step) {
        for ($x = 0; $x -lt $width; $x += $Step) {
            $pixelA = $imageA.GetPixel($x, $y)
            $pixelB = $imageB.GetPixel($x, $y)
            $delta = [Math]::Abs($pixelA.R - $pixelB.R) + [Math]::Abs($pixelA.G - $pixelB.G) + [Math]::Abs($pixelA.B - $pixelB.B)
            $sum += $delta
            $count++
            if ($delta -gt 12) {
                $changed++
            }
        }
    }

    "mean={0:N3} changed={1:P2} samples={2}" -f ($sum / [Math]::Max($count, 1)), ($changed / [Math]::Max($count, 1)), $count
}
finally {
    $imageA.Dispose()
    $imageB.Dispose()
}
