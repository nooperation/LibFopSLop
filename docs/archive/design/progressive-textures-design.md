# Progressive textures with HTTP Range: feasibility memo

Status: **implemented and enabled by default.** Written 2026-12-11 from a deep dive into the official viewer at
`D:\libs\viewer\indra`, our texture pipeline, and live probes against the production Second Life asset CDN. The
tracking item is "Progressive textures with HTTP Range requests" in `docs/archive/todo/performance-todo.md` section 4.

Progress 2026-12-11 (default): after the busy-region check, the demand-capped preview path is on by default.
`LIBFOPSLOP_PROGRESSIVE_TEXTURES=0` (or `false`/`off`) restores whole-asset downloads; `=2` still forces previews for
full-detail surfaces as a diagnostics mode. Live Moose Beach at 65/64/23 in default mode: **85 previews, 0
fallbacks, 3 background refinements**, textures pending settled to 0, no renderer warnings, and crisp captures in
several yaw directions across an ~1,800-object region.

Progress 2026-12-11: the transport, decode and preview path landed. `GridHttp.SendAsync` captures the raw
`Content-Range` header, `CapabilityResponse.ContentRange` exposes it, and `ViewerAssetRange` parses the served window
(`Offset`/`Length`/`TotalLength`, `Complete`, `EndExclusive`), tolerating scrubbed 206s, 200 whole assets and
malformed forms. `TextureImageService.DecodeTextureToRgbaPrefix` is the strict prefix decoder (null instead of a
full-size retry for an unusable prefix, exact for a complete codestream). `WorldTextureAssetService` now has
`DownloadProgressivePreviewAsync`: for demand-capped dimensions it fetches an 8/32/64 KB prefix (128/256/512 px),
strict-decodes it and returns the preview; a 200, failed prefix or transport error falls back to the whole-asset
path. The path is enabled by default; `LIBFOPSLOP_PROGRESSIVE_TEXTURES=0` opts out, and `=2` forces the preview for
full-detail surfaces for diagnostics. The counters are `loadTimeline.progressivePreviews`/`progressiveFallbacks`.

Progress 2026-12-11 (refine loop): a completed preview is marked on its cache entry (`WorldTextureAsset.Preview`),
and `UpdateDemand` schedules one whole-asset refinement for previews in demand buckets 0–1
(`ShouldRefinePreview`); distant/tiny buckets keep their compact preview. The refinement uses the normal full-download
delegate at the demand dimension even when it equals the preview's requested dimension (a prefix can be soft at that
size), publishes through `TextureUpgraded`, and is counted as `loadTimeline.progressiveRefinements`. The preview path
now checks the decoded disk cache at the tier cap first, so a warm full asset is never replaced by a prefix, and
`RequestedDimension` takes the asset's actual size so a cap-sized warm hit cannot be downgraded by a demand refresh.
`WorldTextureDemandTests` covers the refine predicate; 535 Avalonia tests pass. Live forced-mode verification with a
cold decoded cache (Sandbox Island): **352 previews, 6 fallbacks (all HTTP 403 unavailable assets), 25
refinements**, pending textures settled to 0, and the scene rendered correctly. The feature stays opt-in until a
busy-region quality check at demand-capped dimensions; the forced cold-load pacing observation (p50 16.8, p95 33.8 ms
with texture churn) is why the default still waits for that check.

## 1. Does the CDN/ViewerAsset honor Range, and what does progressive depend on?

Verified live on 2026-12-11 against the production public CDN with the standard plywood texture UUID
`89556747-24cb-43ed-920b-47caed15465f`
(`http://asset-cdn.glb.agni.lindenlab.com/?texture_id=...`): HEAD/GET returns `Content-Type: image/x-j2c`,
`Accept-Ranges: bytes`, length 98,282. `Range: bytes=0-599` and `bytes=0-4095` returned 206 with
`Content-Range: bytes 0-N/98282`; a middle request (`49141-57344`) returned 206 with 8,204 bytes. A request beyond
EOF returned **200 with the whole 98,282-byte asset**, exactly the Varnish behavior the official viewer guards
against.

The official viewer uses the same region `ViewerAsset` URL (`/?texture_id=<uuid>`) and issues `requestGetByteRange`
(`newview\lltexturefetch.cpp:1283-1290,1483-1492`), with `HttpRangeRequestsDisable` as an escape hatch
(1388,1469-1480). It handles 206 bodies, including 206s whose `Content-Range` was scrubbed by capability services,
and 200 full bodies (`lltexturefetch.cpp:1641-1663,2207-2263`). Mesh block fetching documents the same service quirks
(`llmeshrepository.cpp:3560-3622`). Our own texture CDN fallback uses `asset-cdn.glb.agni.lindenlab.com`
(`LibFopSLop.Client\InventoryClient.cs:9,718-733`), and our `GridHttp` already permits the production CDN's HTTP
ViewerAsset endpoint (`GridHttp.Capabilities.cs:24-31`). Capability proxies can still ignore Range, so 200 fallback
is mandatory.

Discard levels are **not** server-provided. They are the codestream's DWT resolution levels, and progressiveness is
an artifact of upload encoding: the SL KDU encoder writes 5+ decomposition levels, a 600-byte first quality layer
followed by geometric layers (2,000; 8,000; 32,000; 128,000; …), in LRCP order
(`D:\libs\viewer\indra\llkdu\llimagej2ckdu.cpp:743-806`; constants `llimage.h:41,52,64`; observed plywood COD:
prog=0/LRCP, 5 layers, 5 levels, 120-byte header). A plain J2K prefix is the mechanism; authoring only determines how
much low-resolution quality sits in the first bytes. Non-J2C and server bakes are forced to full requests
(`lltexturefetch.cpp:2554-2571`). Unknown dimensions are handled by fetching just `TEXTURE_CACHE_ENTRY_SIZE`=600
bytes at `MAX_DISCARD_LEVEL` (2587-2593), then sizing the next request with `LLImageJ2C::calcDataSizeJ2C`
(269-300).

## 2. Can CoreJ2K decode a normal J2K prefix?

Yes, empirically, provided the main header plus some tile-part data is present. CoreJ2K 2.4.2.112 silently treats
missing packets as absent; it has no completeness flag. Probe against the real 512×512 plywood asset (98,282 B):

- 120 B (header only) and 121 B: throw `InvalidOperationException: Codestream too short or bad header`.
- 200 B: decodes 128×128 but garbage (mean |Δ| 64.5/255 vs full).
- 400 B: 128×128, mean Δ 3.39; 600 B: 2.79; 4 KB: 1.6; 16 KB: 0.6; 64 KB: exact.
- Full-res decode also succeeds from 700 B (mean Δ 4.1), improving to 1.8 at 64 KB.
- Synthetic 1024×1024 LRCP multi-layer: 700 B decoded with mean Δ 69, 2 KB gave 128 px mean Δ 6.6, 8 KB 0.5.

This mirrors the official decoder: it feeds KDU the currently loaded buffer, sets `max_bytes` to the data size, and
applies the requested discard (`llimagej2ckdu.cpp:282-328,456-487,540-674`; `llimagej2c.cpp:148-179,454-457`;
discard is set in `llimage.cpp:2188`). `LLImageJ2C::calcDiscardLevelBytes` maps available bytes to a discard level
(`llimagej2c.cpp:307-348`). So official progressive loading is literally prefix decode plus re-decode as bytes
arrive.

## 3. What can we implement today without changing authoring?

Everything needed, using existing seams:

- Add `GetTextureRangeAsync` in `InventoryClient.cs` beside `GetAssetRangeAsync` (624-633) and `GetTextureAsync`
  (691-695), calling `ClientSession.GetViewerAssetRangeAsync` (`ClientSession.ViewerAsset.cs:32-53`). On
  GridException/HTTP failure, fall back to the existing full path (including CDN).
- In `WorldTextureAssetService.GetAsync` (145-164), replace the single full-download delegate with a progressive
  source that: (a) fetches 600-4,096 bytes first; (b) parses SIZ/COD via `Jpeg2000Image.TryReadCodestreamInfo`
  (71-113); (c) decodes the prefix at the demand-selected RL (`SelectDemandDecodeDimension` 129-143,
  `SelectReductionLevel` in `TextureImageService.cs:129-151`) and publishes it through the existing completion /
  `TextureUpgraded` path (52,345); (d) fetches further 2K/8K/32K checkpoints only as the target demands, then final.
  Follow official first-request sizing (`lltexturefetch.cpp:2587-2593`) rather than `calcDataSizeJ2C` for small
  targets: the official estimate overshoots (for plywood at 128 px it is ~705 KB versus a 98 KB asset), while 16 KB
  already gave mean Δ 0.6.
- On 200, treat the body as the complete asset (precedent `WorldGeometryAssetService.LoadMeshRangeAsync`, 256-265),
  decode once and store via `StoreCachedAssetAsync` (645-655). On short 206, treat as EOF. On header-only failure or
  malformed codestream, retry with a larger prefix, then fall back to the existing whole download.
- Reuse, don't duplicate: `StartTextureUpgrade` (311-353) currently re-runs `entry.Download(target)`, which would
  download from zero; the progressive source must retain accumulated bytes. Extend `CacheEntry` (710-749) or
  introduce a per-asset progressive state.
- `ViewerAssetRange` currently exposes only bytes/Partial (`GridHttp.ViewerAsset.cs:105-151,177-178`); add the parsed
  `Content-Range` offset/length/full-length. This detects valid 206 offsets, real EOF, and helps avoid the
  beyond-EOF 200. Also mimic the viewer's `offset-1,size+1` overlap for nonzero offsets (`lltexturefetch.cpp:1429-1442`)
  since this CDN answers an unsatisfiable range with 200.
- `DecodeTextureToRgba` fallback at `TextureImageService.cs:170-175` masks prefix failures by retrying full
  resolution; add a strict prefix-decode variant that returns null on failure so the fetcher knows to grow the
  prefix.
- Keep `GetAvatarBakedAsync` (170-194) on the full path; bakes use a different service and the viewer fetches them
  whole.

Existing `TextureUpgraded` already re-applies replacements to the scene (`MainViewModel.RenderWorld.cs:3116-3139`),
and the GPU sweep notices larger `AssetWidth/Height`; no scene changes are needed.

## 4. Benefit, touch points, tests, risks

On plywood, bucket-3/4 textures (≤128 px) can show at 600 B and converge at 16 KB — an ~83% byte reduction with
imperceptible error; bucket 2 (256 px) at 32-64 KB — 35-67% saved. Bucket 1/full-res surfaces still need the whole
asset, but time-to-first-pixel falls from full download to one RTT; total bytes are unchanged and one extra prefix
decode/upload is paid. The live Moose Beach histogram was 219 textures at 128 px and 35 at 256 px out of 655
(`docs/archive/todo/performance-todo.md`), so this is a meaningful bandwidth/latency win where most textures are.

Touch points: `WorldTextureAssetService.cs:145-164,311-353,401-533,710-749`; `TextureImageService.cs:89-176`;
`Jpeg2000Image.cs:71-113`; `GridHttp.ViewerAsset.cs:105-151,177-178`; `ClientSession.ViewerAsset.cs:32-53`;
`InventoryClient.cs:624-655,691-733`; counters/status in `WorldTextureAssetService.cs:45-58` and
`MainViewModel.RenderWorld.cs:249-256`; optional compressed-prefix cache modeled on `MeshBlockDiskCache.cs:11-120`.

Offline tests: (1) `TextureImageTests`-style prefix tests using CoreJ2K-generated LRCP J2K truncated at header, 600 B,
4/16/64 KB, asserting header parse, strict failure at header, 128 px success, and pixel-error tolerances; (2) `GridHttp`
tests using `StubHttpHandler` (`LibFopSLop.Tests\GridFixture.cs:55`) for 206+Content-Range, 206 without it, 200 whole
asset, 416/out-of-range, and exact `Range` header; (3) a `WorldTextureProgressiveTests` with a fake range source
asserting early completion, contiguous offsets, upgrade event, no full fetch when target is 128, fallback on
200/failure/cancellation; (4) live check fetching the plywood UUID in ranges and comparing assembled bytes to
`GetTextureAsync`; (5) Moose Beach smoke comparing new range/bytes counters, `texturesUploaded`, and `firstTextureMs`.

Risks/unknowns: CoreJ2K truncation is undocumented/version-specific (pin 2.4.2.112 and test); it can return
plausible-looking garbage before ~400-600 B; 206/200/proxy behavior varies (missing Content-Range, beyond-EOF 200,
416); third-party codestreams may use different progression/layers, so quality heuristics are SL-encoder-specific;
extra requests and duplicate decodes/uploads need queue-accounting care because `CompleteDownloadAsync` currently
treats early completion as download pressure (`WorldTextureAssetService.cs:370-399`); accumulating a full asset
duplicates memory up to the 32 MB source cap unless spilled; and warm starts get no benefit until full bytes are
stored or a prefix cache is added.
