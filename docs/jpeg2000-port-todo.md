# JPEG 2000 port (OpenJPEG → C#) todo

`LibFopSLop.Jpeg2000` is a managed, memory-safe, allocation-light C# port of the OpenJPEG decoder plus a
compact encoder, lossless and lossy (uploads). It replaced CoreJ2K for both decoding and encoding; CoreJ2K is
no longer referenced. The port must run unchanged on desktop and mobile (no native code), be as fast as we
can make it, and stay easy to re-sync with upstream OpenJPEG. The completed task list, benchmarks and
rejected experiments are in `docs/archive/todo/jpeg2000-port-todo.md`.

Upstream tracking lives in `docs/jpeg2000-upstream.md` (pinned commit, file map, deviations, sync
procedure; `tools/openjpeg-upstream-diff.ps1`). Reference checkout: `D:\libs\openjpeg`; native reference
tools (oracle for tests, never shipped): `D:\libs\openjpeg\build\bin\Release\opj_decompress.exe` /
`opj_compress.exe`.

Scope: JPEG 2000 Part 1 raw codestreams (what Second Life textures are); JP2 files are unwrapped to their
codestream. Out of scope: lossy encoding, JP2 colour boxes, JPX, Part 2 (custom MCT/MCC/MCO, arbitrary
wavelets), HTJ2K (Part 15, `ht_dec.c`), ICC/colour-space conversion. Out-of-scope features are rejected
with a clear error.

## Open

- [ ] Single-thread tier-1: the remaining ~1.2x gap to native is register pressure in the 17 KB cleanup
  pass; candidates are upstream's dedicated 64x64 / non-VSC pass variants and splitting the partial-stripe path.
  *2026-12-16:* the 64x64 / non-VSC variants were tried as generic struct-flag specialisations of
  `CleanPass` (JIT-constant width/height/vsc): corpus best-of-3 37.5 s before vs 38.0 s after (noise), so it
  was reverted. The JIT already folds the per-call `vsc` constants after inlining; remaining ideas need a
  profiler (e.g. PerfView/ETW) on the cleanup loop rather than more source-level variants.
  *2026-12-18:* `dotnet-trace` (EventPipe, `dotnet-sampled-thread-time`, no elevation) is not usable for this:
  on the corpus (baseline best 36.5 s) it put 31.8% in `SigPassMqc`, 20.1% `RefPassMqc`, 13.8% `CleanPass` but
  also 13.7% in `ZeroMemoryNative` under `DecodeCodeBlock` (the per-block `AllocateBuffers` clears). Removing
  the data clear outright only moved the corpus to 35.9 s (≤1.6%), so EventPipe samples land on the native
  helper transitions, not where tight managed loops spend time. Real attribution needs ETW kernel CPU sampling
  (PerfView or WPR, elevated); ask the user first (same approval as D6). Upstream also clears per block
  (`t1.c:1480,1506`); our whole-tile clear in `DecodeTile` is not upstream (`tcd.c:1287` "no memset") but is
  worth <1%.

## Notes

- Keep the C structure recognisable (same function names in comments, same order of operations) so upstream
  fixes map onto the port line by line.
