# OpenJPEG upstream tracking

This project is a C# port of the **decoder** half of OpenJPEG (BSD-2-Clause, see `LibFopSLop.Jpeg2000/LICENSE-OpenJPEG.txt`; C# file names below are in `LibFopSLop.Jpeg2000/`), plus a
compact encoder (`Jpeg2000Encoder.cs`) whose MQ coder (`mqc.c` encode), packet-header bit writer (`bio.c`),
tag trees (`tgt.c`), packet header layout (`t2.c` `opj_t2_encode_packet`), forward 5/3 (`dwt.c`
`opj_dwt_encode_and_deinterleave_h_one_row`) and RCT follow upstream; its tier-1 is a straightforward
EBCOT implementation (not a port of `t1.c`'s encoder). Encoder-side upstream fixes in those functions should
be mirrored there; `EncoderTests.OfficialDecoderAgrees` checks output against the native `opj_decompress`.
`Jpeg2000Encoder.Lossy.cs` adds the 9/7 transform and band norms (`dwt.c`), ICT (`mct.c`), rate allocation over quality
layers (`tcd.c` `opj_tcd_rateallocate`, `opj_tcd_makelayer`) and the pass ends of `opj_t1_encode_cblk`, with the layers and
rates of the official viewer (`llimagej2coj.cpp:228-258`). Distortion is computed exactly instead of with `t1.c`'s tables.
On five pictures at 8:1 it was between 0.02 dB below and 0.05 dB above `opj_compress -I -p RLCP` at the same size
(2026-12-27; 1024 × 1024 in 190 ms).

| | |
|---|---|
| Repository | https://github.com/uclouvain/openjpeg |
| Pinned commit | `8314119b067c0fc77834731168daaebd379fdb12` |
| `git describe` | `v2.5.4-29-g8314119` |
| Commit date | 2026-09-05 ("Merge pull request #1666 from rouault/mco_zero_stage") |
| Local clone | `D:\libs\openjpeg` (native reference build in `build\bin\Release`) |

## Syncing with upstream

1. Run `tools/openjpeg-upstream-diff.ps1 [-Ref origin/master]`. It fetches the clone and prints the diff of
   every ported upstream file between the pinned commit and `-Ref`.
2. Apply the relevant decoder changes to the C# files listed below (encoder-only changes can be ignored).
3. Rebuild the native oracle (`cmake --build D:\libs\openjpeg\build --config Release`), regenerate the
   vectors (`python LibFopSLop.Jpeg2000.Tests/TestData/generate.py D:\libs\openjpeg\build\bin\Release`;
   decoder fixes may legitimately change some oracle hashes) and run `dotnet test LibFopSLop.Jpeg2000.Tests`.
4. Update the pinned commit, describe string and date above.

## File map

| Upstream (`src/lib/openjp2`) | C# |
|---|---|
| `j2k.c` (main header, tile-part headers, `opj_j2k_update_image_data`) | `J2kDecoder.Codestream.cs` |
| `tcd.c` (tile init, decode pipeline, DC level shift) | `J2kDecoder.TileCoder.cs`, `Mct.cs` |
| `pi.c` (decoder packet iterator) | `J2kDecoder.Tier2.cs` (`Iterate*`, `PrecinctAt`, `PrecinctSteps`) |
| `t2.c` (packet headers / data) | `J2kDecoder.Tier2.cs` |
| `tgt.c`, `bio.c` | `TagTree.cs` |
| `t1.c`, `mqc.c`, `mqc.h`, `mqc_inl.h` | `Tier1Decoder.cs`, `MqcStates.cs` |
| `t1_luts.h` | `T1Luts.cs` |
| `dwt.c` (5/3 and 9/7 inverse) | `DwtDecoder.cs` |
| `mct.c` (RCT / ICT inverse) | `Mct.cs` |
| `opj_intmath.h` | `J2kTypes.cs` (`IntMath`) |
| `opj_includes.h` / `j2k.h` / `tcd.h` structures | `J2kTypes.cs` |

## Deliberate deviations

- Whole-image decoding only: no decode window (`opj_set_decode_area`), no tile-by-tile API, no thread pool.
- All tile-parts are collected in one pass, then tiles are decoded in index order (output is identical).
- Unknown markers are skipped by their length (upstream `opj_j2k_read_unk` scans forward).
- Part 2 multi-component transforms (MCT/MCC/MCO/CBD) and HTJ2K (Part 15) code-blocks are rejected.
- No `nb_tile_parts_correction` hack (Issue 254) and no TLM-based seeking.
- Always non-strict (like the official viewer's `opj_decoder_set_strict_mode(FALSE)`): a truncated stream decodes
  what is present; truncation inside a tile-part header, or with no tile-part data byte at all, fails like upstream.
- Packet iteration is written as nested loops per progression order instead of upstream's goto-resumable
  `opj_pi_next_*`; the include-array dedupe and the visiting order are the same.
- The DWT lifts de-interleaved low/high arrays with vector kernels (5/3 integer, 9/7 float without FMA); the
  arithmetic per sample is the same as `opj_dwt_decode_1_` / `opj_v8dwt_decode`, so output is bit-identical.
- Hardening limits upstream lacks: precincts per band (2^24), code-blocks per precinct (2^20), component
  samples (`MaxComponentPixels`, default 4096²), segments per code-block (1024); inconsistent segment lengths stop the code-block instead of
  reading past the buffer.
- Parallelism: code-blocks of a tile and DWT row/column ranges run on the .NET thread pool (upstream's
  `opj_thread_pool`); the per-sample arithmetic does not change, so threaded output is identical.
- Memory: sample buffers come from `ArrayPool<int>.Shared`; a single-tile image takes the tile buffer as its
  output (upstream copies in `opj_j2k_update_image_data`). Components above `MaxComponentPixels` are rejected
  (upstream relies on allocation failure).
- JP2 input: `Jpeg2000Decoder.Unwrap` returns the first `jp2c` box; `jp2.c` (colour spec, palette, channel
  definitions) is not ported.
- Output conversion (`Jpeg2000Decoder.DecodeRgba`) is ours: 8-bit unsigned samples are truncated to bytes like
  the official viewer's `LLImageJ2COJ`; other precisions are rescaled.

## Validation status

Byte-exact against `opj_decompress -allow-partial` (raw output) on: 500 Second Life texture-cache streams (full,
reduce 1–3, layer limits, truncated prefixes at 0.3–90 %), and a synthetic matrix built with `opj_compress`
(5/3 and 9/7, all five progression orders, precincts, tiles and tile offsets, every code-block style bit,
SOP/EPH, POC, tile-parts by R/L/C, ROI, sub-sampling, no-MCT, 1 and 8 resolutions, 12-bit and signed 16-bit).
