<#
.SYNOPSIS
  Shows upstream OpenJPEG changes to the files ported into LibFopSLop.Jpeg2000 since the pinned commit.
.EXAMPLE
  tools/openjpeg-upstream-diff.ps1
  tools/openjpeg-upstream-diff.ps1 -Ref v2.5.5 -StatOnly
#>
param(
    [string]$Clone = 'D:\libs\openjpeg',
    [string]$Ref = 'origin/master',
    [string]$Pinned = '8314119b067c0fc77834731168daaebd379fdb12',
    [switch]$StatOnly,
    [switch]$NoFetch
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Clone)) {
    git clone https://github.com/uclouvain/openjpeg $Clone
}
if (-not $NoFetch) {
    git -C $Clone fetch --tags origin
}

$files = @(
    'j2k.c', 'j2k.h', 'tcd.c', 'tcd.h', 'pi.c', 't2.c', 'tgt.c', 'bio.c',
    't1.c', 't1.h', 'mqc.c', 'mqc.h', 'mqc_inl.h', 't1_luts.h',
    'dwt.c', 'mct.c', 'opj_intmath.h'
) | ForEach-Object { "src/lib/openjp2/$_" }

Write-Host "Pinned: $Pinned"
Write-Host "Target: $Ref ($(git -C $Clone rev-parse $Ref))"
git -C $Clone log --oneline "$Pinned..$Ref" -- @files
if ($StatOnly) {
    git -C $Clone diff --stat "$Pinned" "$Ref" -- @files
} else {
    git -C $Clone diff "$Pinned" "$Ref" -- @files
}
