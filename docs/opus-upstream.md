# Opus upstream tracking

`LibFopSLop.Opus` is a C# port of the libopus **decoder and encoder** (BSD-3-Clause, see
`LibFopSLop.Opus/LICENSE-Opus.txt`; C# file names below are in `LibFopSLop.Opus/`). It replaces any external Opus
dependency for WebRTC voice (`docs/voice-todo.md`). Both directions are bit exact with the reference build.

| | |
|---|---|
| Release | libopus 1.6.1, "Opus Interactive Audio Codec", Xiph.Org Foundation |
| Tarball | https://downloads.xiph.org/releases/opus/opus-1.6.1.tar.gz |
| SHA-256 | `6ffcb593207be92584df15b32466ed64bbec99109f007c82205f0194572411a1` |
| Local copy | `D:\libs\opus` (extracted tarball, read-only reference) |
| Test vectors | `D:\libs\opus-testvectors\opus_newvectors` (RFC 6716/8251 set; override with `LIBFOPSLOP_OPUS_VECTORS`) |

## Build configuration mirrored

The port follows the default **float** build: `FLOAT_APPROX` on, no `ENABLE_QEXT`, DRED, deep PLC, OSCE or SIMD,
`opus_res` = float (`SIG2RES` = x/32768, `INT16TORES` = x·(1/32768)). In that build the CELT fixed-point macros
(`SHR32`, `PSHR32`, `MULT16_16_Q15`, `QCONST16`, ...) are plain float operations, while `FRAC_MUL16` and the
whole SILK layer stay integer. SILK is therefore bit exact: `SilkMath.cs` reproduces `silk/macros.h`,
`SigProc_FIX.h` and `Inlines.h` with C's wrap-around semantics. The 32-bit and `OPUS_FAST_INT64` forms of
`silk_SMULWB`/`SMULWW`/`SMLAWW` are equal, so the shorter 64-bit forms are used. `lrintf` is round half to even.

Pointer-based C routines (`bands.c`, `celt_decoder.c`, `pitch.c`) are ported as `unsafe` code over `float*`
so aliasing matches upstream. SILK uses spans and arrays, and its per-frame scratch is preallocated.

The encoder adds the float SILK analysis (`silk/float/*`), which is where bit exactness is easiest to lose:

- `silk_float2int` and `float2int` are round half to even (`(int)MathF.Round`); `(opus_int32)(x*65536.0f)` casts truncate.
- `silk_energy_FLP` / `silk_inner_product_FLP` accumulate in double, unrolled by four; `silk_log2` is
  `(float)(3.32192809488736 * log10(x))`; `sqrt`, `pow`, `log`, `exp` take double arguments (`(float)Math.X(...)`,
  never `MathF`).
- C ternary `MIN`/`MAX` order matters for NaN and signed zero; use `a > b ? a : b`, not `Math.Max`.
- `SILK_FIX_CONST(C, Q)` is `(int)(C * 2^Q + 0.5)` evaluated in double.
- In the float build `SHR32(x, s)` is a no-op, so `HB_gain = Q15ONE - SHR32(celt_exp2(...), 1)` is `1 - exp2(...)`.
- `M_PI` is the analysis.c / celt_encoder.c fallback `3.141592653` (MSVC defines none).
- `silk_VAD_GetSA_Q8` needs `X_offset[3] + frame_length/2` (1.25 x frame length) scratch samples.
- The tonality analysis (`analysis.c`, `mlp.c`) only runs at complexity >= 7, so it decides voice/music, detected
  bandwidth and the CELT leak boosts there; WebRTC voice uses complexity 9.

Steady-state encoding and decoding do not allocate: encoder state is preallocated (pinned where pointers are
taken), and the static CELT helpers use `OpusScratch` per-thread buffers (`OpusEncoderTests.SteadyStateEncodingDoesNotAllocate`).

## Verification

`dotnet test LibFopSLop.Opus.Tests` (about 1 minute; the project builds with `<Optimize>true</Optimize>`):

- `OpusVectorTests.TestVectorMatchesReference`: all 12 vectors in stereo and mono, decoded at 48 kHz as
  `tests/run_vectors.sh` does (opus_demo's 24-bit path, then 16-bit). Every packet's range coder final state
  must equal the encoder's, and a port of `src/opus_compare.c` must report quality >= 0. Mono passes against
  `.dec` or `m.dec`. Status (2026-12-20): 24/24 pass, zero range mismatches.
- `PacketLossConcealmentAndFecStayInStep`: drops packets, then recovers them through SILK LBRR FEC and CELT/SILK
  PLC. Each result must have the expected duration and bounded, finite samples. Upstream gives no reference
  output for this.
- `OpusEncoderTests.EncoderMatchesReferenceDigest`: SHA-256 of the packet stream (length, final range, bytes) for
  SILK, hybrid, auto stereo at complexity 9, FEC, DTX, AUDIO at complexity 10 and CBR 60 ms, on the integer-only
  `OpusTestSignal`. The digests were produced by the reference `opus_encode()` (x64 only; other architectures skip).
- `EncodedPacketsDecodeInStep`: every packet decodes with our decoder to the encoder's final range, forced modes
  appear in the TOC, and the segmental SNR is sane.

Encoder development used a reference harness (scratch, not in the repo): libopus 1.6.1 compiled with MSVC
`/O2 /fp:precise /DFLOAT_APPROX /DHAVE_LRINTF` and a C# runner comparing every packet and final range. The last run
(2026-12-20) matched 328/328 configurations: 8/12/16/24/48 kHz, mono and stereo, VOIP/AUDIO/RESTRICTED_LOWDELAY,
complexity 0-10, forced SILK/hybrid/CELT and auto mode, 2.5-120 ms frames, CBR/VBR/CVBR, FEC with loss, DTX,
forced bandwidths and signal types, and the float API with clipping input.

## Tables

`tools/opus-tables.py <opus root> <class> < spec` extracts constant arrays from the upstream C sources. It
resolves `#if` branches for the float build, strips comments and integer suffixes, and replaces numeric
`#define` names from the celt/silk headers. A spec line is `file array type CsName [expectedCount]`.

| Spec | Output |
|---|---|
| `tools/opus-tables-celt-mode.txt` | `CeltTables.Mode.cs` (`static_modes_float.h`, `modes.c`) |
| `tools/opus-tables-celt-pvq.txt` | `CeltTables.Pvq.cs` (`cwrs.c` `CELT_PVQ_U_DATA`) |
| `tools/opus-tables-silk.txt` | `SilkTables.Data.cs` (`silk/tables_*.c`, `pitch_est_tables.c`, `resampler_rom.c`, `table_LSF_cos.c`) |
| `tools/opus-tables-analysis.txt` | `AnalysisTables.Data.cs` (`src/analysis.c` tables, `src/mlp_data.c` weights) |

Codebook structs and pointer tables that reference those arrays live in hand-written `SilkTables.cs` (static
constructor, because initialisers in different partial-class files run in an unspecified order). Small tables
that are inline in upstream functions (`e_means`, `pred_coef`, `trim_icdf`, ...) are copied by hand next to
their code.

## File map

| Upstream | C# |
|---|---|
| `celt/entcode.c`, `entdec.c`, `entenc.c`, `laplace.c` | `RangeCoder.cs`, `CeltEnergy.cs` (`Laplace`) |
| `celt/mathops.c/.h`, `float_cast.h` | `MathOps.cs` |
| `celt/kiss_fft.c`, `mdct.c` | `KissFft.cs` |
| `celt/modes.c`, `static_modes_float.h` | `CeltMode.cs`, `CeltTables.Mode.cs` |
| `celt/rate.c` | `CeltRate.cs` |
| `celt/quant_bands.c` (decoder side) | `CeltEnergy.cs` |
| `celt/cwrs.c` | `Cwrs.cs`, `CeltTables.Pvq.cs` |
| `celt/vq.c` | `Vq.cs` |
| `celt/bands.c` | `Bands.cs` |
| `celt/pitch.c`, `celt_lpc.c` | `Pitch.cs` |
| `celt/celt.c` | `CeltCommon.cs` |
| `celt/celt_decoder.c` | `CeltDecoder.cs` |
| `src/opus_decoder.c`, `opus.c` | `OpusDecoder.cs` |
| `silk/dec_API.c` | `SilkDecoder.cs` |
| `silk/init_decoder.c`, `decoder_set_fs.c`, `decode_frame.c`, `decode_indices.c`, `decode_pulses.c`, `shell_coder.c`, `code_signs.c`, `decode_parameters.c`, `decode_core.c`, `PLC.c`, `CNG.c` | `SilkChannelDecoder.cs` |
| `silk/NLSF_decode.c`, `NLSF_unpack.c`, `NLSF_stabilize.c`, `NLSF2A.c`, `LPC_fit.c`, `LPC_inv_pred_gain.c`, `bwexpander*.c`, `sort.c`, `LPC_analysis_filter.c`, `sum_sqr_shift.c`, `gain_quant.c`, `decode_pitch.c`, `stereo_decode_pred.c`, `stereo_MS_to_LR.c` | `SilkDsp.cs` |
| `silk/resampler*.c` | `SilkResampler.cs` |
| `silk/macros.h`, `SigProc_FIX.h`, `Inlines.h`, `lin2log.c`, `log2lin.c` | `SilkMath.cs` |
| `silk/tables_*.c`, `structs.h` (`silk_NLSF_CB_struct`) | `SilkTables.cs`, `SilkTables.Data.cs` |
| `src/opus_encoder.c`, `repacketizer.c` (single-config cat/out), `opus.c` (`opus_packet_pad`) | `OpusEncoder.cs` |
| `src/analysis.c`, `mlp.c`, `mlp_data.c` | `TonalityAnalysis.cs`, `AnalysisTables.Data.cs` |
| `celt/celt_encoder.c` | `CeltEncoder.cs` (also `AnalysisInfo`) |
| `celt/quant_bands.c` (encoder side) | `CeltEnergy.Encoder.cs` |
| `silk/enc_API.c`, `init_encoder.c`, `control_codec.c`, `control_audio_bandwidth.c`, `control_SNR.c`, `LP_variable_cutoff.c`, `HP_variable_cutoff.c`, `encode_indices.c`, `process_NLSFs.c`, `float/encode_frame_FLP.c`, `float/find_pitch_lags_FLP.c`, `float/noise_shape_analysis_FLP.c`, `float/find_pred_coefs_FLP.c`, `float/find_LPC_FLP.c`, `float/process_gains_FLP.c`, `float/LTP_scale_ctrl_FLP.c`, `float/wrappers_FLP.c` | `SilkEncoder.cs` |
| `silk/float/*` signal processing (`autocorrelation`, `burg_modified`, `schur`, `k2a`, `bwexpander`, `apply_sine_window`, `sort`, `scale_*`, `LPC_analysis_filter`, `warped_autocorrelation`, `corrMatrix`, `residual_energy`, `LTP_analysis_filter`, `find_LTP`, `energy`, `inner_product`, `LPC_inv_pred_gain`, `regularize_correlations`), `SigProc_FLP.h` | `SilkEncoderFlp.cs` |
| `silk/float/pitch_analysis_core_FLP.c` | `SilkPitchAnalysis.cs` |
| `silk/NSQ.c`, `NSQ_del_dec.c` | `SilkNsq.cs` |
| `silk/A2NLSF.c`, `NLSF_encode.c`, `NLSF_VQ.c`, `NLSF_del_dec_quant.c`, `NLSF_VQ_weights_laroia.c`, `interpolate.c`, `quant_LTP_gains.c`, `VQ_WMat_EC.c`, `gain_quant.c` (encoder), `VAD.c`, `ana_filt_bank_1.c`, `sigm_Q15.c`, `stereo_LR_to_MS.c`, `stereo_find_predictor.c`, `stereo_quant_pred.c`, `stereo_encode_pred.c`, `encode_pulses.c`, `shell_coder.c` (encoder), `code_signs.c` (encoder), `biquad_alt.c`, `resampler_down2.c`, `resampler_down2_3.c`, `inner_prod_aligned.c` | `SilkEncoderDsp.cs` |
| (none; per-thread scratch for static CELT helpers) | `OpusScratch.cs` |

## Syncing with upstream

1. Download and verify the new release tarball, extract it next to `D:\libs\opus` and diff the files in the
   map (`diff -ru opus-1.6.1 opus-X.Y.Z -- celt silk src`).
2. Apply changes to the matching C# files. Regenerate the tables with the four spec files and check the
   generated files with `git diff`. Rebuild the reference encoder and regenerate the `OpusEncoderTests` digests
   if upstream changed encoder output on purpose.
3. Run `dotnet test LibFopSLop.Opus.Tests` (update the vector set too if upstream changed it), then update the
   release, URL and hash here and in `THIRD_PARTY_NOTICES.md`.
