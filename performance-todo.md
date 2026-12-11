# Renderer performance TODO

Goal: usable on a weak integrated-GPU work laptop, buttery smooth on a gaming PC. Items are ordered by expected
payoff. Each one names the current behaviour (with code locations) and the viewer technique to borrow from
`D:\secondlife\viewer\indra`. Impact: **H** high, **M** medium, **L** low. "Load" = time until the scene appears;
"Frame" = steady-state smoothness.

## Progress 2026-12-08 (after pull c0ddad6)

- [x] **P1 groundwork is already in the tree**: the overlay is bind-pose with per-vertex `WorldVertexSkin` data, `WorldSkinLayout`/`WorldSkinFrame`, a palette texture and `SKINNING` vertex shader. Self overlay rebuilds measured ~1/s (not 31/s), and self body geometry rebuilt only once in a 111 s run. Flexible prims and glTF-animated worn objects still force overlay rebuilds; moving them to a dynamic path remains open.
- [x] **P2 done**: `WorldAvatarOverlayBuilder` builds directly into its output vertex/index lists (no per-attachment temp lists or skins), pre-sizes them from known geometry counts, appends merged groups into one destination instead of copying, merges transparent groups per material and avatar root, and pre-sizes the final index list. Live at Lusk: remote overlay builds allocate ~0.33–0.65 GB (was ~2.3 GB at similar counts) and remote draw batches fell from ~3,600 to ~1,100 at comparable vertex counts.
- [x] **P4 done (first pass)**: GPU textures are trimmed to budget even when every resident texture is active. Under pressure the upload-dimension limit halves (1024 → 512 → … → 128), active-but-old textures are evicted to a 75% watermark, and re-uploads use the reduced limit. Live: GPU texture bytes stayed at ~1,022 MB instead of the 2.15 GB baseline while the scene grew.
- [x] **P3 partial**: the renderer now pushes the active-texture set into `WorldScene`; scene-cache eviction scans for a non-retained, non-active victim (falling back to non-retained, then giving up) instead of evicting the oldest arrival. Combined with the viewport's cached active set, visible textures are no longer dropped and immediately re-requested during streaming. Remaining: true O(1) LRU and releasing full CPU RGBA after GPU upload.
- [x] **P7 partial**: `WorldMeshBuilder.Build` now pre-sizes its vertex and index lists from the static (non-worn) geometry in the scene, and `PrepareMesh` allocates its packed float buffer uninitialized (every element is written). This removes repeated `List` doubling and a full zero-fill of tens of megabytes on every region rebuild. The remaining static-build cost is tessellation, `BuildBatches` grouping and the per-vertex repack.
- [x] **Zero per-frame allocations (partial).** The transparent-batch list and the particle vertex staging buffer are now reused across frames instead of allocated fresh on every scene pass. Remaining frame-time allocations include matrix conversion scratch arrays and particle grouping arrays.
- [x] **Flexible-only static rebuilds are now throttled.** `QueueMeshBuild` no longer lets `flexibleDue` bypass the adaptive interval; a region containing a single flexi prim used to rebuild and re-upload the entire static mesh back-to-back (only bounded by the build itself). Flexible prims now refresh on the same 3×-last-build, 1–10 s cadence as other structural rebuilds; camera movement still bypasses.
- [x] **P5 partial**: transparent overlay groups now merge per material and avatar root instead of per object, and opaque groups already merged per material. Live remote-avatar batches fell from ~3,600 to ~1,100 at comparable vertex counts. Avatar impostors/complexity limits and per-avatar material batching across roots remain open.
- [x] **P6 already fixed in the tree**: both `DecodeTextureToPng` and `DecodeTextureToRgba` use `using` for the decoded `SKBitmap`.
- [x] Fixed the seven overlay tests left failing by the pulled GPU-skinning change (they now resolve the fallback palette before asserting world positions, and no longer expect pose changes to bump `AvatarGeometryVersion`), plus a stale `SceneEntity` velocity expectation in `SessionTests`. 312 Avalonia + 1,133 core tests pass; zero-warning build.
- Next up: **P3** release full CPU RGBA after GPU upload (or keep a small mip) and convert scene-cache eviction to a true O(1) LRU; **P7/section 1** per-cell static rebuilds, per-object geometry cache and terrain-per-patch caching; **P5** avatar impostors/complexity limits; **section 1** move flexible and terse-moving prims to a dynamic per-object path.

## Live baseline: Straits of Shermerville, 2026-12-10, badcoder, Debug build, GPU timing enabled

Debug build on the Intel Iris Xe machine (ANGLE/D3D11, GLES 3.0), 1648×1195 framebuffer, 396 static batches /
175,778 triangles visible, 2 directional cascades + point shadow, FXAA, bloom, authored EEP sky with cloud/moon
textures. 600 frames sampled after settling.

| Metric | Value |
|---|---|
| Frame interval P50 / P95 / P99 / max | 16.67 / 17.09 / 18.88 / 33.41 ms; 1 hitch |
| CPU render callback avg / P95 | 4.74 / 5.63 ms |
| CPU stages (per frame) | scene 1.43, spot shadow 0.95, shadow 0.36, sky 0.27, mirror 0.26, mesh upload 0.20, texture upload 0.16, post 0.13, HUD 0.12, probe 0.05, particles 0.06 ms |
| GPU stages (per sampled frame) | scene 4.66, sky 0.70, post 0.68, HUD 0.10 ms; directional/spot/mirror read 0 on the sampled frame because their captures are amortized (cascades one per frame, spot/point every 2–3 frames) |
| Managed allocation | 1.03 GB over 600 frames, 74 Gen0 / 22 Gen1 / 5 Gen2, heap 432 MB, GC pause 0.51% |
| Runtime | 59 FPS (vsync-capped 60) |

The scene GPU pass dominates; sky, post and shadows are small. GC pause is under 1% and allocations are ~14× lower
than the 2026-12-08 Bonifacio baseline, so load/build churn — not steady-state GC — remains the place to look for
the weak laptop. Re-measure on a Release build and a busy region before choosing the next optimization.

A follow-up measurement used the new `resetPerformance` window (reset, 5 s, read `/status`): 290 samples, P50
16.68 ms, P95 17.92, render avg 4.46 ms, `stagesAverage` sky 0.32 / scene 1.66 / shadow 0.20 / spot shadow 1.24 /
post 0.17 / HUD 0.18 ms. The spot/point shadow pass is the largest non-scene CPU stage because it draws the whole
caster set into the 1024² atlas every 2–3 frames; if a weak-GPU optimization round is needed, caching static
casters or using a coarser shadow-only mesh there has the clearest payoff. GPU scene read 6.1 ms in that window
(EMA still settling). The new `/lights` inspector explains the figure: the region has 0 spot lights but 2
scripted point lights (a red one at region (192,110,89) radius 10 and a white one at (202,1,28) radius 10), so
the 1.24 ms is the six-face point-light cube capture (1024² atlas clear + six caster passes every 2–3 frames),
not spot cones. A cheap follow-up is to skip the point cube when a stationary light's influence contains no
moving caster (the current loop already iterates every static cell per face).

**Point-light cube cache (2026-12-10).** Implemented: `UpdateSpotShadowMaps` now reuses the captured cube when
no spot lights exist and the point light is stationary, the static mesh instance is unchanged, the scene reports
no moving objects, no flexible batches exist, no remote avatar is present, and the self avatar is outside
`radius + 4`. `/lights.pointShadowCache` reports each guard, the capture counter and `reusable`. Live at
Shermerville: 0 captures over a 351-frame window (previously one every 2–3 frames).

**GPU-timing measurement caveat (2026-12-10).** The residual ~0.9 ms I first attributed to the shadow stage was
an artifact of enabling `LIBFOPSLOP_GPU_TIMING`: `BeginGpuStage` reads the previous query's result with
`glGetQueryObjectuiv/glGetQueryObjectui64v`, which flushes on ANGLE and lands inside the measured window. With GPU
timing **off**, the same run gives `stagesAverage`: sky 0.155, scene 2.694, shadow 0.001, **spot 0.006**, post
0.107, HUD 0.204 ms, and render avg 3.43 ms (vs 5.4 ms with GPU timing enabled — the timer costs about 2 ms/frame
on this driver). So the point-shadow cache reduces the steady-state spot/point stage to ~6 µs, and GPU-timing
runs are only for rough GPU numbers, not CPU stage comparisons. The per-frame dynamic-scene flag snapshot
(`WorldScene.CaptureDynamicFlags`) is still in place so the scene lock is taken once per frame outside measured
stages.

## Live baseline: Bonifacio, 2026-12-08, badcoder, gaming PC, Release

The scene had 2,317 objects, 11 avatars, 258k static triangles and 517k avatar triangles. Measurements came from
`/status`, a 15 s `dotnet-trace` gc-verbose allocation trace and a 10 s CPU sample.

| Metric | Value |
|---|---|
| Frame interval p50 / p95 / p99 / max | 13 / 15–30 / 30–86 / up to 484 ms (about 20 hitches per 600 frames, 64 during texture churn) |
| Render callback avg / p95 | 7.5 / 10–25 ms |
| **Managed allocation rate** | **≈3 GB/s**, with 36 Gen0, 21 Gen1 and **1.9 Gen2 GCs per second**, 5% GC pause, managed heap 2–4 GB |
| Self avatar overlay rebuilds | **31 per second**, 19 MB allocated each |
| Remote avatar overlay rebuilds | about 2.2 per second, 100–240 ms and **763 MB allocated each** |
| Static scene rebuild | 90–320 ms, 230 MB allocated each |
| Draw batches | 722 static + 1,959 remote-avatar + 13 self (2,687 total; about 1,970 visible) |
| GPU textures | 510 textures, **2.15 GB**, despite the 1 GiB `MaximumGpuTextureBytes` |

Where the allocations come from (inclusive share of the 40 GB sampled):

- `WorldAvatarOverlayBuilder.Build`: 33 GB (83%).
  - `AddAttachment`: 16 GB, mostly `List<WorldVertex>` growth.
  - `MergeGroups`: 13 GB of `uint[]` and `WorldVertex[]` copies.
- `WorldMeshBuilder` and sculpt or volume tessellation: about 4 GB.
- `PrepareMesh`: 2 GB.
- `AdvanceAvatarAnimations`: 1.7 GB.

CPU is mostly idle on this machine, so the stutter is GC and rebuild churn rather than raw compute. On the weak laptop
the same churn will also saturate the CPU.

## Top priorities from the live data

- [x] **P1 — Stop rebuilding avatar overlays to animate them (H, both).** Animation currently re-poses every attachment
  vertex on the CPU and rebuilds and re-merges the whole overlay mesh (31 times a second for self, about 2 times a
  second for the crowd). Do GPU skinning instead (section 6): upload bind-pose avatar and attachment meshes once, and
  per tick upload only joint palettes (about 110 × 64 bytes per avatar) and rigid attachment matrices. This removes
  about 85% of all allocations.
  *Progress: GPU skinning landed — bodies and rigged attachments upload bind-pose vertices with a joint palette, so
  ordinary animation no longer rebuilds the overlay. Flexible prims and glTF-animated worn objects used to bake their
  animated vertices into the overlay and force full rebuilds; they are now split out (2026-12-09): a worn link on a
  flexible path (or a glTF-animated mesh without a usable skin) is no longer included in
  `WorldAvatarOverlayBuilder`. `WorldMeshBuilder`'s flexible filter emits it in avatar-local space with
  `ModelObjectId` = the owner avatar, so the draw path applies the avatar's presented root each frame (including
  dead reckoning and damping from the skin palette), while the dynamic prim mesh rebuilds it independently on the
  avatar cadence (20 Hz within 8 m, 10 Hz to 24 m, 5 Hz beyond, via `WorldMesh.NearestAvatarAnimatedDistance`; loose
  flexible scenery keeps its 5 Hz cadence). `WorldScene.HasAnimatedWornObjects` keeps the dynamic mesh scheduled in
  regions with no other dynamic prims. Rigid attachments and skinned meshes stay in the bind-pose overlay and are
  unaffected. Covered by `WorldAvatarOverlayTests.AnimatedAttachmentDistanceUsesTheAvatarRootPosition`, which pins the
  dynamic-mesh placement, the overlay exclusion, and the avatar-root distance, plus the existing
  `AnimatedOverlayCadenceTests`; 392 Avalonia tests pass. A live Moose Beach run with the updated viewer rendered the
  whole avatar and dock scene with no regressions: 2,319 objects, P50 16.9 ms, 75 dynamic-prim builds with 4,010
  vertices / 45 batches of flexible scenery, and 17 self-overlay builds that stopped after load. That region had no
  flexible or glTF worn objects in the nearby set, so the animation path itself remains unit-verified rather than
  live-verified.*
- [x] **P2 — Until GPU skinning lands: reusable, pre-sized buffers in the overlay builder (H).** Pre-size vertex and index
  lists from known geometry counts, rent from `ArrayPool`, and have `MergeGroups` write into one destination instead
  of copying per group. Cache merged-batch topology, which does not change while only poses change.
- [x] **P3 — Fix texture thrash every 60 s (H, smoothness + load).** `WorldScene.ApplyTexture` evicts in arrival order
  once its 1 GiB CPU-side RGBA store fills (`WorldScene.cs` ~1046–1064). Textures that are still in use get dropped,
  re-requested, re-decoded and re-uploaded: the scene texture count oscillates 272 → 191 → 243 and p99 spikes to
  86 ms. Each eviction also runs an O(n) LINQ `Where`/`MinBy` under the scene lock. Instead:
  - stop keeping decoded RGBA on the CPU after GPU upload, or keep only a small mip;
  - make eviction usage-based, using textures referenced by visible batches;
  - use an O(1) LRU structure.
  Eviction is usage-aware (active render textures are skipped while a non-retained fallback exists) and walks an
  O(1)-touch intrusive LRU list from the oldest entry instead of scanning the whole stamp dictionary per eviction.
  Decoded pixels are now released too: after a compressed GPU upload, `WorldScene.ReleaseTexturePixels` drops the
  RGBA and mip chain while keeping the BC1/BC3 levels for a later re-upload after eviction. Terrain PBR swatches keep
  their pixels because the atlas builder resamples them, and hosts without S3TC keep the RGBA path. `/status` exposes
  `scene.textureBytes`/`scene.texturesReleased`; the fixture reports all 6 textures released and 0 CPU bytes with the
  same checkered rendering (screenshot-verified). Covered by `ReleasedTexturePixelsKeepTheCompressedPayload` and
  `TerrainPbrSwatchesKeepTheirPixels`.
- [x] **P4 — Enforce the GPU texture budget (H, iGPU).** 2.15 GB is resident against a 1 GiB constant. Find why the trim
  doesn't apply (pinned or in-use textures?) and add downscaling (higher discard) under pressure. Otherwise the
  laptop's shared memory will page.
- [ ] **P5 — Remote-avatar draw calls (M–H, frame).** 1,959 batches for 11 avatars means attachments aren't merged per
  material. Merge per avatar and material, and add impostors past N avatars (section 6).
  *Progress: `WorldAvatarOverlayBuilder.MergeGroups` now merges every opaque and transparent batch by material within
  each avatar root (the per-object identity was removed), which took the busy-region remote overlay from ~3,600 to
  ~1,100 batches. Still open: impostors/LOD past a remote-avatar count threshold.*
- [x] **P6 — Dispose SkiaSharp bitmaps after J2K decode (L–M).** `SKNativeObject.Finalize` takes 1.5% of sampled
  thread time: `TextureImageService.DecodeTextureToRgba` leaves `SKBitmap`s to the finalizer. Use `using`, or decode
  straight into a pooled RGBA buffer.
- [x] **P7 — Static scene build allocates 230 MB per build (H, load).** See section 1; per-cell incremental builds plus
  pooled buffers. The density-24 fixture (1,159 objects, 414,620 static vertices) measured 180 MB / 542 ms for one
  build; after raising the primitive vertex estimate to 384 and pooling the vertex/index scratch lists across builds
  the first build dropped to 126 MB / 524 ms, and later builds reuse the retained capacity. The final `ToArray` copies
  and per-object slots/auxiliary lists still dominate; cells remain the structural fix.
  Per-cell layouts landed: the first build is now ~162 MB / ~315 ms for 208k vertices after the volume-LOD pass, and a
  warm camera rebuild allocates ~1 MB and takes 4–10 ms with 61/61 cells reused. The first build's remaining cost is
  the initial tessellation of every cell, which only happens once per region/reset.

## 0. Measure first

- [x] **Per-stage frame profiler (H, both).** `WorldFrameTimer` only records total interval and render-callback time.
  Add CPU timings per stage: sky, shadow cascades, spot/point shadows, probe capture, mirror, opaque, transparent,
  particles, post/bloom, texture upload, mesh upload. Add GPU timings via `EXT_disjoint_timer_query` where the host
  exposes it. Report everything in `/status` and an optional on-screen overlay. Count GC collections per second too.
  `/status` reports `renderer.stages` with CPU milliseconds for sky, mesh upload, texture upload, probe capture, sun
  shadows, spot/point shadows, mirror, the scene draw pass, particles, post and HUD, plus gen0/1/2 GC counts under
  `runtime`. GPU timings: when `LIBFOPSLOP_GPU_TIMING=1` (or the benchmark script's `-GpuTiming`), two
  `EXT_disjoint_timer_query` objects per stage measure GL time without stalling for results, reported under
  `renderer.gpuStages` with `renderer.gpuTiming` counters (extension/API availability, queries issued and results read).
  The density-24 fixture shows the scene draw at ~8.6 ms GPU vs ~0.9 ms CPU, with spot shadows ~1.2 ms and mirror
  ~1.3 ms GPU, which explains the 16.7 ms frame interval. Timer queries stay opt-in because some drivers serialize
  them. The on-screen overlay is the World tab's **Perf** toggle: a multi-line panel above the status bar shows FPS,
  frame p50/p95 and render ms, CPU stage costs, GPU stage costs when enabled, visible batches, triangles, resident
  textures/bytes and GC counts; the same text is exposed as `renderer.performanceText`, and the diagnostics
  `performanceOverlay` input action toggles it for automation.
- [x] **Load timeline metrics (H, load).** Record time from region entry to first terrain, first objects, 90% of objects
  drawn, and textures pending→downloaded→decoded→uploaded. Also record mesh build ms, bytes allocated, and the build
  reason (`_lastMeshBuildReason`). Without these numbers, load-time work is guesswork.
  `renderer.loadTimeline` reports elapsed time plus `firstTerrainMs`, `firstObjectMs`, `hundredObjectsMs`,
  `firstTextureMs` (first texture registered in the scene), `firstTextureDecodeMs`, `firstTextureUploadMs`,
  `ninetyPercentObjectsMs`, `peakObjects`, and live `texturesPending`/`texturesDecoded`/`texturesUploaded` counts.
  Object updates do not announce a total, so `LoadMilestoneTracker` waits for the scene object count to stay unchanged
  for two seconds, takes that as the final count, and back-dates the first sample that reached 90% of it; later growth
  invalidates and re-detects the milestone. Mesh build milliseconds, allocated bytes and the build reason live in
  `renderer.meshBuilds`. Live 2026-12-09 (badcoder, Bonifacio): first terrain 543 ms, first object 282 ms, 100 objects
  888 ms, 90% of 1,532 objects at 4.44 s, textures still streaming at the 20 s sample. Covered by
  `LoadMilestoneTrackerTests`.
- [ ] **Live benchmark script (M).** Log in as badcoder at a busy region and a sparse region, for both a cold and a warm
  disk cache. Record the load timeline and frame statistics, and keep the results in this file next to the dense
  fixture benchmark (`LIBFOPSLOP_WORLD_FIXTURE_DENSITY`).
  *Progress: `tools/benchmark-world-fixture.ps1` runs the offline fixture (no grid login), selects the World tab,
  warms up, and prints frame timing, per-stage timings, mesh-build stats, texture-cache stats and runtime GC counters.
  Measured on 2026-12-09 (Debug build, default Balanced/96 m, 50–100% scale off): sparse density 0 → 16.69 ms average
  interval, 1.38 ms render CPU, 0 hitches, 7 objects. Dense density 24 with `-Edit` after the volume-LOD pass → P50
  16.65 ms / 16.81 ms average, 2 hitches, 1,159 objects, 208,304 active vertices (down from 414,620 at full-ring
  tessellation), 616 cell batches / 91 visible, initial static build 496 ms, warm rebuild 4–9 ms with 61/61 cells reused.
  One sample window caught a spot-shadow capture in `renderer.stages` (~7 ms); steady-state render CPU outside that
  capture is ~2.6 ms. The script now also prints `gpuStages`/`gpuTiming` with `-GpuTiming` and the region-entry
  `loadTimeline`. A live login/disconnect smoke (`tools/gui-live-smoke.ps1 -OnlyDisconnect`) passed on 2026-12-09
  against the real grid with the HTTP/2-preferring client.
  A live warm-cache run on 2026-12-09 used `gui-live-smoke.ps1 -OnlyStatus -SelectWorldForStatus` as badcoder at the
  last Bonifacio location (Debug, Balanced/96 m): 862 objects, 4 avatars, 512 terrain patches, 191 scene textures
  (148 released after BC upload, 94 MB GPU), persistent object cache 333 hits / 0 misses / 333 probes. Frame timing:
  600 samples, P50 16.69 ms / 17.03 ms average, P95 18.77, P99 33.26, 5 hitches, render CPU 3.49 ms average
  (6.3 ms P95). Avatar overlay rebuilt 84 times in 26 s (12 ms / 2.4 MB each); 7 static rebuilds at 31 ms / 7.7 MB
  warm. Load: first terrain 451 ms, first object 222 ms, 100 objects 506 ms, first texture upload 4.1 s. GC: 160/64/9
  gen0/1/2, 1.27% pause, 804 MB heap.
  `tools/benchmark-live.ps1` now wraps that capture: it runs gui-live-smoke `-OnlyStatus`, selects the World tab,
  waits `-SampleSeconds`, and prints the same JSON blocks as the fixture script (frame timing, CPU/GPU stages, mesh
  builds, texture/object caches, load timeline, runtime). `-ColdObjectCache` points the persistent object cache at a
  disposable temp directory (via the new `LIBFOPSLOP_OBJECT_CACHE_DIR` override) so a cold revisit can be measured
  without deleting the user's cache, and `-GpuTiming` enables GPU stage timers. Live 2026-12-09 at Bonifacio:
  cold object cache → 1,005 objects (684 worn), 4 avatars, 259 textures, 41,287 static vertices; P50 16.69 ms /
  19.01 average, 31 hitches, render CPU 6.93 ms average, 5.73 GB allocated, GC 180/70/9, 2.26% pause. Warm object
  cache → 1,000 objects, 25 hits / 152 misses / 177 probes; P50 16.69 / 17.75 average, 24 hitches, render CPU 6.26 ms,
  4.78 GB allocated, GC 183/64/6, 1.5% pause; 90% of objects at 6.31 s. A sparse-region run remains open.*

## 1. Stop rebuilding the whole region (biggest load and hitch win)

`WorldViewport.QueueMeshBuild` (WorldViewport.cs ~1146–1230) re-runs `WorldMeshBuilder.Build` over the full snapshot,
re-packs every vertex in `PrepareMesh`, and re-uploads the whole static buffer whenever:

- the camera moves 4 m, because CPU draw-distance culling is baked into the mesh;
- any flexible prim exists, every `FlexibleRebuildSeconds` = 0.2 s (five full-region rebuilds per second);
- any structural change occurs, at 1–10 s intervals;
- any texture arrives, at most every 30 s.

The viewer instead marks only dirty `LLSpatialGroup`s (`gPipeline.markRebuild`, `pipeline.cpp:3104`) and
time-slices `rebuildPriorityGroups` / `updateGeom` (`pipeline.cpp:2830`).

- [x] **Spatial cells with their own buffers (H, load + frame).** Split static geometry into region cells (for example
  32 m × 32 m, or an octree like `LLSpatialPartition`). Each cell owns a VBO/IBO and batches, plus a bounding box for
  culling. An object change dirties only its cell, and only dirty cells rebuild and re-upload.
  *Progress: `WorldScene` now tracks a per-cell change serial over the 8×8 grid of 32 m cells
  (`StaticCellSerials`/`StaticCellEpoch` on the snapshot). Object add/update/remove marks the cell(s) of the old and
  new region position; face-material and geometry changes mark their cell; linked children (whose stored position is
  linkset-local) conservatively invalidate every cell; clear/bulk replace bumps the epoch. Continued motion of an
  already-moving prim does not touch the serials, and avatars/attachments are excluded. Covered by four scene tests.
  `WorldStaticCellCache` now stores each cell's render-space vertices/indices and raw material definitions; a static
  build partitions objects by resolved world position and replays unchanged cells into the merged mesh with
  slot/index offsets, re-resolving material alpha against the current textures. Cells containing duplicate merges or
  glTF-animated mesh assets stay uncacheable so representative/animation state cannot go stale. Reuse is disabled on
  camera-triggered rebuilds (the 48 m ring guarantees culling changes only appear past a camera rebuild), and quality
  or draw-distance changes reset the cache. Warm rebuilds replay exactly (covered by
  `StaticCellCacheReplaysUnchangedCellsExactly`).
  Per-cell GPU buffers are now in: cell-aware grouping emits a contiguous index/batch run per 32 m cell (base
  terrain/water is cell -1), `WorldMesh.StaticCells` exposes each cell's vertex/index/batch ranges, bounds and reuse
  flag, and the viewport packs/uploads only non-reused cells into per-cell VAO/VBO/IBO pairs. Reused cells keep their
  GPU buffers; changed cells upload in the background under the byte budget while the previous buffers keep drawing,
  and a newer build supersedes a still-pending part. Draw, shadow, probe and mirror passes cull and bind per cell;
  transparent batches still sort globally before drawing. Dense fixture (density 24, one static prim edited every 5 s):
  warm revision rebuilds fell to ~135–157 ms (cold ~447 ms), with 60 of 61 cells reused and no pending uploads.
  `activeStaticCells`, `pendingStaticCellUploads` and `staticCellsReused` are reported in `renderer.meshBuilds`.
  Cell-major batching raises the batch count (86 → 616 in the dense fixture) but draw-time culling keeps ~92 visible
  and the scene stage stays ~1.2 ms.
  Each cached cell also stores its batched local indices and batch runs (`WorldStaticCellGeometry.LocalIndices`/
  `LocalBatches` plus bounds), so a reused cell skips regrouping as well as tessellation and packing; auto-detected
  alpha is re-resolved against the current textures on replay. Cell vertices keep their local material slots
  (per-cell batches carry the materials), avoiding per-vertex slot rewriting.
  The static CPU mesh is segmented: each layout owns its vertices, local indices and local batches, the merged
  `WorldMesh.Vertices`/`Indices` arrays are empty for cell builds, and `WorldMeshPicker` walks each cell's arrays
  (picking verified live by clicking a fixture prim). `EffectiveVertexCount`/`EffectiveIndexCount` cover
  diagnostics/selection checks, and cached bounds are carried on entries so replay does not rescan vertices.
  The base terrain/water geometry is cached under a `WorldStaticBaseKey` (generation, `TerrainRevision`,
  `TextureRevision`, draw distance, camera X/Y quantized to 0.5 m). `WorldScene.TerrainRevision` advances on patch,
  terrain-material and water changes, so terrain edits rebuild the base while object edits replay it, including its
  GPU buffer. The 48 m culling margin makes the 0.5 m camera quantization safe for all drawn patches, and the water
  plane can shift at most that amount between hits.
  Dense fixture (density 24, one static prim edited every 5 s): warm revision rebuilds are **~3–5 ms** with
  **~1 MB** allocated and all 61 layouts reused (from ~447 ms and ~57 MB originally); heap dropped from ~483 MB to
  ~281 MB. Covered by `StaticCellBuildReportsPerCellLayouts`, `StaticCellLayoutsMarkReusedCells`,
  `StaticCellCacheReplaysUnchangedCellsExactly`, `TerrainChangesInvalidateTheCachedBaseCell` and
  `TerrainRevisionTracksPatchesMaterialAndWater`; 346 tests pass.*
- [x] **Per-object geometry cache (H, load).** Cache tessellated prim faces by
  `(shape parameters, LOD, sculpt/mesh asset id)`, the way `LLVolumeMgr` / `LLVolumeLODGroup` share volumes
  (`llvolumemgr.cpp:117–305`). Cell rebuilds then only transform and pack cached geometry. Today every build
  re-tessellates every prim (`SecondLifeSceneGeometry.cs` ~528–568).
  `WorldVolumeMeshBuilder` now keeps a bounded shared cache of prim-local render-space templates keyed by the effective
  `WorldPrimitiveParameters` and detail, built with raw face indices in `MaterialSlot`. Every non-flexible prim instance
  (static scene, avatar attachments, HUD) reuses the template and only transforms positions/normals with the instance's
  render-space matrix and remaps material slots; flexible-path prims still build their simulated sweep each frame.
  Template count/hits/misses are reported in `renderer.meshBuilds`. Sculpt maps and mesh assets keep their existing
  paths (sculpt detail and mesh LOD are handled separately).
- [x] **Draw-distance culling at draw time, not build time (H, frame).** With cells, the camera moving 4 m becomes a cell
  visibility change and needs no rebuild. Remove the `cameraMoved` rebuild trigger.
  *Progress: the static build tessellates a buffered ring (`cullingDistance = drawDistance + 48 m`) while terrain
  detail and water use the configured draw distance, and the scene pass culls whole cells/batches whose near edge lies
  beyond the draw distance (`distance - BoundingRadius > drawDistance`). Camera moves no longer disable cell reuse:
  `WorldStaticCellCache.TryGet` accepts the render-space camera and reuses a cell while the camera's distance to its
  centre changes by less than `max(4 m, 15%)`, so a camera-triggered rebuild only re-tessellates cells whose LOD tier
  could have changed. The base terrain/water key uses an 8 m quantized camera, so walking reuses terrain/water too.
  The 48 m `cameraMoved` trigger remains purely as an LOD refresh cadence; quality/draw-distance changes reset the
  cache. Covered by `CameraMovesReuseCellsWhoseLodDistanceDidNotChange`.*
  *Density-64 verification (2026-12-10, offline fixture, 8,204 prims, test settings `worldDrawDistance` 32 vs 96,
  12 s settle): DD 32 built 746,338 vertices in 1,152 static batches with 104 visible batches and P50 16.69 ms;
  DD 96 built 1,627,330 vertices in 3,096 batches with 433 visible and P50 49.97 ms (average render 2.74 vs
  20.29 ms). The build ring is `drawDistance + 48 m`, so the cap still tessellates a margin around the camera but
  more than halves the built geometry and restores 60 FPS on 8k prims. A true tens-of-thousands live region is the
  only unverified scale point.*
- [x] **Move flexible prims and moving objects to a dynamic path (H, frame).** Like the viewer's active drawables, put
  flexi prims, physical or scripted movers, and terse-updated objects in a small dynamic partition. Draw it with a
  per-object `uModel` matrix (already in the shader); flexi vertices update in a small streaming buffer. A terse update
  then changes a matrix, not the region mesh.
  *Progress: flexible prims now have their own dynamic mesh. `WorldMeshBuilder.Build` takes a `WorldGeometryFilter`
  (`All`/`Static`/`Flexible`); the viewport's static build excludes flexi geometry while still collecting its lights,
  probes and particles, and a separate `QueueFlexibleMeshBuild` rebuilds only flexible prims on the 0.2 s simulation
  cadence into its own VAO/VBO/IBO. That mesh participates in frustum/pixel/distance culling, transparent sorting,
  picking, shadow casting, texture requests and diagnostics (`renderer.meshBuilds.flexibleBuilds`). Moving prims now
  join the same dynamic mesh: `WorldScene` marks any non-avatar prim that receives a transform-only update
  (`IsMoving` + `MovingSinceRevision`), stops advancing the static revision for its later motion, and the dynamic build
  includes it once the static mesh has been published at or after the transition (avoiding a duplicated copy).
  *Per-object `uModel` is also in: prims without mesh/sculpt/planar-mapped material are baked object-local (scale only,
  shared prim templates stay valid) in batches carrying `ModelObjectId`, and every draw, shadow, pick and cull uses the
  live scene rigid transform converted to render space. A terse update now changes the matrix per frame instead of
  requiring any dynamic rebuild; the dynamic mesh still rebuilds for flexible simulation. `ReplaceObjects` normalizes
  `MovingSinceRevision` from the source scene's revision timeline, and diagnostics expose `flexibleBatches`,
  `modelBatches` and per-object `isMoving`. Motion-only detection compares face materials by value (simulator updates
  re-decode them into new arrays), so terse-updated prims actually enter the dynamic path instead of rebuilding the
  static mesh on every update. Verified in the offline fixture (`modelBatches=1`, moving green box drawn at its
  updated transform) and covered by `MotionOnlyDetectionComparesRecreatedFaceMaterialsByValue`.*
- [x] **Texture/material changes must not rebuild geometry (M, load).** Avatar overlays no longer rebuild on
  `TextureRevision`; active batches re-resolve auto-detected alpha in place from the live texture (`RefreshActiveBatchAlphaModes`),
  and avatar texture uploads now fall back to the scene texture lookup. The static mesh keeps a slow (30 s) texture
  rebuild only to refresh terrain PBR atlases; texture handles themselves are bound per draw.
- [x] **Terrain built per patch, once per patch revision (M, load).** Terrain is regenerated in every scene build today
  (`SecondLifeSceneGeometry.cs` ~318–380). `WorldTerrainGeometryCache` now stores each patch's local vertices and
  indices keyed by the patch record, its four same-sized neighbours (edge normals sample across patch borders), the
  detail step and the material slot. Rebuilds replay unchanged patches by offsetting their local indices; a terrain
  update arrives as a new patch record and misses the cache. Cache hits/misses/patch count are reported in
  `renderer.meshBuilds`, and `WorldSceneTests.TerrainGeometryCacheReplaysUnchangedPatches` covers replay equality.
- [x] **Progressive appearance (H, perceived load).** Publish cells as they finish, nearest to the camera first, instead
  of keeping the old mesh until the full replacement is uploaded (`WorldViewport.cs` ~4732–4848).
  Cell builds already replace one cell at a time as its upload completes, and new parts are now sorted terrain/water
  first and then nearest-to-camera, so a rebuild's visible cells appear in view-distance order while unchanged buffers
  keep drawing.
- [x] **Time- and byte-budgeted uploads (M, frame).** `StaticUploadBytesPerFrame` is a fixed 8 MiB. Derive the budget
  from remaining frame time, as `LLViewerTextureList::updateImagesCreateTextures` and `createObjects(max_dtime)` do.
  The static mesh chunk is now 2 MiB after a frame over 25 ms, 16 MiB after a frame under 12 ms (including settling
  frames), and 8 MiB otherwise; texture uploads already have their own 32 MB/6 ms budget.
- [x] **Compact vertex format (M, both).** `PrepareMesh` packs 18 floats (72 bytes) per vertex. Use half-float UVs,
  packed normals and tangents (`INT_2_10_10_10_REV`) and byte colors, targeting about 32 bytes. This halves upload
  bandwidth, VRAM and vertex fetch, which matters most on iGPUs.
  The packed layout is 44 bytes (60 for skinned vertices): position float3, normal normalized signed bytes, UV0 kept
  as floats because terrain uses large UVs where half precision is visible, UV1–UV3 as half floats, color as
  normalized bytes, and four float skin influences for skinned meshes only. All static, HUD, flexible, avatar and
  remote-avatar VAOs and the chunked uploader use the byte layout. Verified in the fixture viewer and with a live
  self-avatar screenshot; an intermediate bug where non-skin attributes used the unskinned stride (exploding skinned
  avatars) was fixed by configuring every attribute with the mesh's actual stride.
- [ ] **Allocation-free builders (M, load).** Pool `List<>`/arrays (`ArrayPool`), drop the per-build `ToDictionary`
  and LINQ ordering (`SecondLifeSceneGeometry.cs` ~328–337, 570–575), and pack directly into upload buffers.
  *Progress: the static build's by-id object index is now built lazily (only regions with target-following particle
  sources pay for it), and the static opaque batch ordering is a single sort at build time. The vertex/index scratch
  lists are pooled across builds (bounded retained capacity, thread-safe) and pre-sized with a better per-prim vertex
  estimate; the density-24 fixture's first build fell from 180 MB to 126 MB. The per-build local-id dictionary and the
  final `ToArray` copies remain, as does pooling the smaller slots/emitter/light lists.
  Batch grouping now resolves each material slot to a batch group once (instead of building a `BatchKey` with a
  `string.Join` terrain key for every triangle) and accumulates each group's AABB while indices are appended, removing
  the per-batch vertex rescan. A new phase breakdown (`lastStaticTerrainMs`, `lastStaticObjectMs`, `lastStaticBatchMs`
  in `renderer.meshBuilds`) shows the density-24 fixture's static build at ~447 ms: terrain ~50 ms, objects ~150 ms,
  batching ~100 ms (was 245 ms), and vertex packing ~140 ms.
  Packed upload bytes are pooled now: `PrepareMesh` and the per-cell packer rent their vertex buffers from
  `ArrayPool<byte>.Shared` when the packed size is at most 16 MiB (larger meshes still allocate uninitialized) and
  return them right after `glBufferData`/`glBufferSubData`. The upload uses the packed length, not the rented capacity.
  This removes the large-object-heap packed-vertex allocation from repeated avatar-overlay and static-cell rebuilds;
  a live badcoder session with 30 overlay rebuilds rendered the self body, hair, clothing and attachment correctly.
  The per-build object and terrain lookup dictionaries are gone too: `WorldSnapshotIndex` keeps thread-local
  `Dictionary` tables that are cleared and refilled for each static, flexible, avatar, proxy or HUD build, so a large
  region's local-id map is no longer allocated per rebuild (density-24 `-Edit` warm static allocation fell from
  1,049,416 to 1,012,160 bytes).
  The avatar overlay builder now reuses a thread-static scratch build: its vertex/skin/index/slot/root/group/emitter
  lists keep their capacity across builds (the pre-size pass only grows them), and `ToMesh` copies the emitter list and
  emitter-root map into the returned mesh instead of leaking the reusable collections. `CaptureFragment` copies straight
  into right-sized arrays, removing the intermediate `List.GetRange` copy for every rebuilt avatar. The pooled packed
  mesh threshold rose from 16 to 64 MiB, so a crowded remote overlay's ~32 MB packed vertex buffer is rented from
  `ArrayPool<byte>.Shared` instead of allocated on the large-object heap each rebuild.
  Live Moose Beach with 11 avatars and 533,501 remote-avatar vertices: the last remote build allocated **198 MB / 719 ms**
  at the same crowd size that previously measured 228 MB / 425 ms with fewer vertices. What remains is the per-build
  `WorldMesh` vertex/skin/index arrays and the packing copies — packing directly into upload buffers is the next step —
  plus the per-build worn-object grouping dictionaries in the overlay builder.
- [ ] **Hardware instancing for identical shapes (M, frame).** With the shape cache, repeated prims (fences, tiles,
  foliage) can use `glDrawElementsInstanced`, which GLES 3.0 supports. Today only exact duplicates are merged
  (`SecondLifeSceneGeometry.cs` ~450–500).

## 2. Level of detail

- [x] **Prim volume LOD by projected size (H, both).** Port `LLVOVolume::computeLODDetail` / `calcLOD`
  (`llvovolume.cpp:1469–1651`): detail scales 1, 1.5, 2.5 and 4, chosen from distance, radius and
  `RenderVolumeLODFactor`, with hysteresis. Profiles currently use fixed segment counts
  (`WorldVolumeMeshBuilder.cs` ~475–505). **Final 2026-12-10:** `SelectVolumeLod` now uses the exact dynamic-LOD
  formula — radius = `Scale.Length()` (the viewer's non-halved radius), distance ramped inside `sLODFactor * 2`,
  multiplied by `PI/3`, tangent compared against `mDetailThresholds` {0.03, 0.06, 0.24, 3.0} with the user
  bias scaling the tangent. Density-24 benchmark (Debug, offline fixture): 208,304 → **248,280 vertices**
  (+19%), 120,442 → 139,954 triangles, `lastStaticMs` 377 → 370, frame pacing P50 16.73 ms (60 FPS), average
  render 2.76 ms, scene stage 2.08 ms, 616 static batches — so the faithful thresholds are affordable. Tests
  updated: `VolumeLodBiasScalesPrimDetail` (0.5× now keeps detail 2.5 at 8 m per the official tangent) and
  `PrimDetailFollowsTheViewerLodScales` (20 m → 2.5, 40 m → 1.5).
  *Progress: volume prims now follow the viewer's four detail scales (1, 1.5, 2.5 and 4) selected from projected
  size: circle profiles use the viewer's `MIN_DETAIL_FACES * detail` (6–24 sides, capped at the authored 16-segment
  ring) and curved paths use `(6 * detail + twist * 3.5 * (detail - 0.5)) * revolutions` points, while squares,
  triangles and cut arcs keep their authored counts. LOD 3 uses the authored ring, LOD 2 uses 2.5 (15-sided circles),
  LOD 1 uses 1.5 (9 sides) and LOD 0 uses 1 (6 sides), so medium and far prims drop segments that were previously
  always built at full resolution. The static cell cache's 4 m / 15% camera tolerance supplies hysteresis between
  rebuilds. The viewer's `RenderVolumeLODFactor` is now exposed as Preferences > World "Volume detail" (0.5×–2×,
  persisted as `WorldVolumeLodBias`), scaling only the projected-size test used for prim and sculpt tessellation while
  mesh-asset LOD keeps its own thresholds; changing it resets the static cell cache and rebuilds. Density-24 fixture:
  0.5× → 190,280 vertices / 111,682 triangles, 1× → 208,304 / 120,442, 2× → 244,748 / 138,190, all at 60 FPS.
  `WorldSceneTests.VolumeLodBiasScalesPrimDetail` and `PrimDetailFollowsTheViewerLodScales` cover the mapping. A
  dedicated per-object volume hysteresis margin remains open (the cell-cache tolerance covers rebuild flapping).*
  *Follow-up (2026-12-10, worn-sculpt face fix): the avatar overlay now selects sculpt detail with the exact
  `LLVOVolume::calcLOD`/`computeLODDetail` formula (near ramp `sLODFactor*2`, `distance *= PI/3`, radius =
  scale length, thresholds 0.03/0.06/0.24/3.0), folded into a coarse camera-distance band in the fragment cache.
  Live at ~5 m the remote overlay dropped 191,614 → 119,002 vertices. The static path's older projected-size
  approximation (`SelectVolumeLod`: radius = scale length × 0.5, `tan(PI/6)`, thresholds 0.04/0.12/0.35) was
  unified onto the same exact formula: density-24 rose 208,304 → 248,280 vertices (+19%) while frame pacing
  stayed at P50 16.73 ms with the scene stage at 2.08 ms and build time unchanged (see the item above).*
- [x] **Mesh asset LOD by projected size (H, load + frame).** `WorldGeometryAssetService` always decodes LOD 2. Select
  lowest, low, medium or high per object the way `llvovolume.cpp:565, 1651` does, and swap LOD when the object's
  projected size changes. `SelectRenderMeshLod` already picks 0–3 from projected size (avatar parts share their
  root's LOD, with closer thresholds), `WorldGeometryAssetService` decodes only the requested mesh LOD and keys its
  cache by it, and `QueueRenderGeometry`/`RefreshRenderObjectLods` swap the object's LOD while keeping the previous
  geometry visible until the new mesh arrives. Mesh assets now have a 10% hysteresis band: stepping to a more detailed
  LOD requires clearing its projected-size boundary by 10%, and stepping down requires falling 10% below the current
  boundary, so a camera hovering at a threshold no longer re-requests and re-decodes the mesh repeatedly
  (`MeshLodHysteresisPreventsFlappingAtThresholds`).
- [x] **Fetch only the needed mesh LOD (H, load).** Fetch the mesh header first, then HTTP Range-request only the
  selected LOD block from GetMesh2, as `LLMeshRepository` does (`llmeshrepository.cpp:424, 2391`). Today the whole
  asset is downloaded and decompressed.
  Implemented: `GridHttp.GetViewerAssetRangeAsync` sends `Range: bytes=…` through ViewerAsset and returns
  `ViewerAssetRange(Partial)` (a 200 means the server sent the whole asset). `SecondLifeAssetMeshDecoder.TryReadLayout`
  parses the binary LLSD header (a 4 KB read is enough) into offset/size blocks, exposes the viewer's lower-before-higher
  LOD fallback names, and `DecodeMesh(layout, header, blocks, lod)` assembles the requested LOD plus the skin block;
  a missing skin raises rather than silently unskinning a rigged mesh. `WorldGeometryAssetService` checks the full-asset
  disk cache first (no network on existing caches), then the new `MeshBlockDiskCache` (one atomic binary file per asset,
  header + fetched blocks, 512 MB oldest-first trim, `LIBFOPSLOP_MESH_BLOCK_CACHE_DIR` override for benchmarks), and
  otherwise fetches the 4 KB header plus only the required LOD/skin blocks, merges them into the cache and decodes.
  Any failure, unreadable header, or 200 range response falls back to the normal whole-asset path (a 200 is also stored
  in the full-asset cache). Counters: `loadTimeline.meshRangeFetches/meshBlockCacheHits/meshWholeDownloads/meshRangeFallbacks`.
  Live Moose Beach with fresh asset/decoded/block caches: **560 range block fetches, 63 block hits, 0 whole responses,
  0 fallbacks**, 222 block files / 8.3 MB, and the viewport screenshot was unchanged. A warm rerun on the same caches:
  **348 block-cache hits vs 29 range fetches**, 0 fallbacks, same 222 files (15 MB after LOD additions) and correct
  rendering. `WorldAssetMeshDecoderTests` covers layout/block assembly and `MeshBlockDiskCacheTests` the cache
  round-trip; 417 Avalonia tests pass.
- [ ] **Lower-detail geometry for shadow passes (M, frame).** Render shadow casters at a coarser LOD and skip small
  casters. Static and flexible shadow batches now skip casters whose bounding radius is below about one shadow-map
  texel for the cascade (`max(0.02 m, radius / 1024)`; 0.02 m for spot/point faces), avoiding draw calls that only add
  sub-pixel smudges. Coarse-LOD casting geometry remains open.
  A related experiment — merging contiguous opaque static shadow batches per cell into single draw calls — was tried
  and reverted: on the density-24 fixture it halved frame pacing (P50 33 ms vs 16.7 ms) despite fewer draw calls, even
  with per-batch culling preserved. The per-batch shadow path stays until the GPU-side cause is understood.

## 3. Quality tiers for the weak machine

The viewer ships per-GPU presets (`llfeaturemanager.cpp:257–748`, `featuretable.txt:107–384`). We run every feature
at full quality all the time.

- [ ] **Graphics presets: Low, Medium, High, Ultra (H, frame on the work PC).** Auto-pick from the `GL_RENDERER` string
  and VRAM, with a settings UI and persistence. Suggested Low preset:
  - no sun, spot or point shadows;
  - no probe captures (sky ambient only);
  - no mirror and no bloom;
  - FXAA or no anti-aliasing;
  - 64 m draw distance;
  - 512 px texture cap;
  - aggressive small-object culling.
  *Progress: the existing Low/Balanced/High preset now implements the frame-side Low tier — no scene target (so no FXAA
  or bloom), no sun/spot/point shadow captures, no probe captures or mirror reflections, aggressive 1.5 px small-batch
  culling, the 64 m quality-preset draw distance, and a 512 px decoded-texture cap (`MaximumDecodedDimension` follows the
  tier). Automatic quality is in: Preferences > World has an opt-in "Choose 3D quality automatically from the graphics
  card" setting (persisted as `WorldQualityAuto`). At GL initialization the viewport reads `GL_RENDERER` and picks Low
  for software/WARP and Intel HD/UHD parts, Balanced for other integrated GPUs, and High for NVIDIA/AMD discrete parts;
  unknown strings keep Balanced. Turning the setting on in Preferences applies the detected tier immediately, and the
  choice flows through the existing quality binding to the world-tab preset and the texture/decode budgets. Live-verified
  on this machine's ANGLE Intel Iris Xe string, which selects Balanced; `AutoQualityTests` covers the mapping. An
  **Ultra** tier is now available as a manual preset (auto detection still picks at most High): 256 m preset draw
  distance, 0.25 px minimum batch radius, and a 2048 px decoded-texture/GPU upload cap through the quality-aware
  `_maximumGpuTextureDimension` (the discard-bias halving/restoration respects the tier maximum). The world-tab preset
  selector has four entries, the diagnostics `/input` `{"action":"quality","level":N}` action selects a tier for
  automation, and `renderer.frameLoop.qualityLevel` reports the active tier. `QualityPresetTests` pins the per-tier draw
  distance, batch radius and decode dimension (404 Avalonia tests pass). Live check at Moose Beach: switching High → Ultra
  via the diagnostics action activated the 256 m preset (static rebuild 342 ms over 2,319 objects), `frameLoop.qualityLevel`
  reported 3, frame P50 stayed 16.8 ms, and the viewport screenshot was unchanged; the saved tier was restored to High
  afterwards. The 2048 px decode cap applies to textures decoded after the switch (mapping unit-tested). Still missing:
  VRAM detection (GLES exposes no total), and probe/shadow target resolution stays at the High settings for Ultra.*
- [ ] **Shader permutations instead of one uber-shader (H, frame).** The main fragment shader branches at runtime over
  up to 8 point lights, several 3×3 PCF shadow loops (cascade, spot, point, mirror), probes and PBR
  (WorldViewport.cs ~1869–2780). Compile `#define` variants per enabled feature and material type, so Low-tier and
  simple-material pixels skip the cost entirely.
- [x] **Render resolution scale and dynamic resolution (H, frame on iGPU).** Add a `RenderResolutionDivisor`
  equivalent (`pipeline.cpp:868–876`), plus optional dynamic scaling that targets a frame time. A persisted World-tab
  render-resolution selector (Auto, 100/90/80/75/66/50%) renders the scene target at that fraction and upscales it in
  the post pass; HUD, picking, captures and bloom use the output resolution while FXAA samples the render-resolution
  target. Auto steps the scale between 0.5 and 1.0 once per second with hysteresis against the target frame time
  (60 FPS default, the frame cap when set), skipped while settling or unfocused. Verified in the fixture viewer at 50%
  (full-window content, 60 FPS, no GL errors) and with Auto enabled (scale holds 1.0 at 60 FPS); `/status` exposes the
  current scale and the Auto flag.
- [x] **Skip post-processing when unused (M).** Low quality renders straight to the backbuffer (no scene target,
  FXAA or bloom) unless a reduced render-resolution target is needed for upscaling, skipping the full-screen resolve;
  Balanced/High still use the scene target for FXAA and bloom. Bloom already runs on a half-resolution target
  (`EnsureBloomTarget`); quarter resolution and a free-standing "bloom off" path for Balanced/High remain optional.
- [x] **Anisotropic filtering on mipmapped world textures (M, face/ground quality).** The official viewer's
  textures default to `TFO_ANISOTROPIC` (`llimagegl.cpp:568`) and `LLTexUnit::setTextureFilteringOptionFast` applies
  `glTexParameterf(GL_TEXTURE_MAX_ANISOTROPY, RenderAnisotropicLevel)` clamped to the driver maximum
  (`llrender.cpp:527-538`); the featuretable tiers are 0/2/4/8 with 16 on the highest GPU profile. We sampled every
  world texture with trilinear mips only, which smears steeply viewed surfaces (the face atlas at an angle, ground
  planes) into visible blocks. `WorldViewport` now detects `GL_EXT_texture_filter_anisotropic`, adds a
  `glTexParameterf` binding, sets the level (1/2/4/8 for Low/Balanced/High/Ultra) on every mipmapped upload, and
  reports `textureCache.anisotropicFiltering` / `anisotropyLevel` in `/status`. Live Shermerville at High with the
  initial mapping (8×): frame P50 16.69 ms, GPU scene 6.6 ms and HUD 1.24 ms from `EXT_disjoint_timer_query`, so
  anisotropic filtering has no measurable frame cost at this scene. The mapping was then aligned to the official
  tiers (Low 1×/off, Balanced 2×, High 4×, Ultra 8×); the 4× High state was re-checked live.
- [x] **Frame cap, vsync and background throttling (M, both).** The fixture benchmark rendered uncapped at 143 FPS.
  Add an FPS limit and vsync option, and throttle to a low rate when the window is unfocused or minimized, so the
  laptop doesn't burn CPU and GPU time on frames nobody sees. The World tab now has a persisted frame-rate cap
  (Unlimited/30/60/90/120/144); the animation-frame loop schedules its next invalidation using a measured
  invalidate-to-callback latency so the cap tracks the target. An unfocused window renders at 4 FPS and minimized
  windows are skipped. Vsync stays with the platform compositor, which already presents at the display rate.
- [x] **GPU texture budget from VRAM, with a discard-bias feedback loop (H, iGPU).** `MaximumGpuTextureBytes` is a fixed
  1 GiB (WorldViewport.cs:30). Derive it from detected memory and raise a discard bias under pressure, as
  `LLViewerTextureList` / `sDesiredDiscardBias` do (`llviewertexture.cpp:495–639`).
  The budget is now adaptive: the Low quality tier starts at 512 MB and others at 1 GiB, and a feedback loop evaluated
  every 8 s lowers the byte limit by 12.5% (floor 256 MB) after eight or more evictions or when the cache sits above
  95% utilization, raising it again by 12.5% after a quiet interval under half the budget. `TrimGpuTextures` uses the
  adaptive limit for both normal and pinned-cache trimming, and `renderer.textureCache.gpuTextureByteLimit` /
  `gpuTextureEvictions` / `gpuTextureBudgetReductions` expose the state. VRAM is inferred from pressure rather than a
  driver-reported size, which ANGLE does not expose reliably; compressed textures reduce the pressure directly.

## 4. Asset loading

- [x] **Persistent per-region object cache (H, load on revisit).** `SimMessages.HandshakeReply` always reports an empty
  object cache, and `ObjectController` keeps CRCs only in memory, so every visit re-downloads every object. Port the
  `LLVOCache` idea (`llvocache.h:244–291`): persist full object updates per region keyed by local ID and CRC, and
  advertise the cache in RegionHandshakeReply. `ObjectUpdateCached` hits then load from disk instantly, and only
  misses use `RequestMultipleObjects`.
  Implemented as `ObjectDiskCache` (`Options`/`IObjectCacheStore`): one gzipped JSON file per region handle under
  `<viewer data>/object-cache/v1`, rows keyed by local id with the update CRC, a 5-second dirty-region flush plus a
  flush on client dispose, and a 256 MiB oldest-file trim. The client loads the region file before sending
  RegionHandshakeReply and advertises bit 0 (flags `0x05`) only when rows exist; otherwise it keeps the empty-cache
  flags (`0x06`). Full and compressed updates store their snapshot; `ObjectUpdateCached` rows with a matching CRC are
  restored and published as `SceneChange.Added` without a request, stale/missing CRCs go through
  `RequestMultipleObjects`, and `KillObject` removes rows. `/status.objectCache` exposes `hits`, `misses` and
  `cachedRows`. Live-verified on 2026-12-09: a cold Bonifacio session wrote ~398 rows; the next session had 49 hits
  and 349 misses while the file was still being refreshed; the third session restored 354/354 probes with zero
  requests. Covered by `ObjectDiskCacheTests`, `SimHandshakeReplyTests` and the two `SessionTests.ObjectCache` cases.
  Neighbour-region circuits consult the same store when they send RegionHandshakeReply, so their probes work
  too. Remaining: terse transforms and lazily fetched object properties are not merged into the cache. 1,532 tests pass.
- [x] **Faster JPEG2000 decoding (H, load).** `TextureImageService` decodes every texture at full resolution with
  managed CoreJ2K through SkiaSharp. Evaluate native OpenJPEG (P/Invoke) and decode only up to the needed discard
  level. This is likely the single largest asset-load cost.
  `Jpeg2000Image.TryReadCodestreamInfo` now parses the COD marker's decomposition-level count alongside the image size,
  and `TextureImageService.DecodeTextureToRgba(bytes, maximumDimension)` passes the matching CoreJ2K
  `J2KDecoderConfiguration.ResolutionLevel` so a 2048 source capped at 1024 decodes at half resolution and a 4096 at
  a quarter instead of paying a full decode and downsampling afterwards. Non-power-of-two caps keep full resolution
  and downsample as before; a failed reduced decode falls back to the full path. The decode worker passes the service's
  dimension cap (1024, 512 on Low, 512 for avatar bakes). Covered by
  `TextureImageTests.ReducedResolutionDecodeDiscardsLevelsForTheCap` (64×64 full vs 32×32 at a 32 px cap). No native
  OpenJPEG interop was needed.
- [x] **Store decoded textures in the disk cache (H, warm load).** `AssetDiskCache` stores raw J2C, so warm starts still
  pay the full decode. Add a second-tier cache of decoded RGBA at the capped resolution, or GPU-compressed data.
  Implemented as `DecodedTextureDiskCache` under `<viewer data>/decoded-textures-v1/`: read/write per texture id and
  decode-dimension cap, atomic temp-file writes, a 512 MB bounded LRU trim (checked at most once a minute), and a
  validated magic/length header. Version 2 entries also persist the precomputed mip chain and the BC1/BC3 payload, so a
  warm start skips mip generation and recompression; version 1 files remain readable and are rebuilt through the old
  path. `WorldTextureAssetService` checks it before downloading and writes after decoding. Covered by four cache
  round-trip tests (RGBA, mips + BC levels, version-1 compatibility, foreign files).
- [x] **Remove SHA-256 hashing on every cache hit (M, warm load).** `AssetDiskCache` no longer re-hashes the full file on
  read; it validates the magic and length, and writes are atomic (temporary file + move). The SHA-256 is still written
  for diagnostics. Verification stays on the write side.
- [ ] **Progressive textures with HTTP Range requests (H, load).** Request the first discard levels' bytes first, show a
  low-resolution version, and refine only for large or near faces (`lltexturefetch.cpp:1388–1483`). Today whole
  assets are fetched (`InventoryClient.cs` ~651–695).
  *Progress: reduced-resolution decoding is in (`J2KDecoderConfiguration.ResolutionLevel` chosen from the COD marker),
  so a partial codestream can be shown at its available resolution. The HTTP Range fetch/refinement loop itself is
  still open; assets are downloaded whole.*
- [x] **Prioritize fetches by on-screen pixel area (H, perceived load).** Compute each texture's maximum virtual size
  from faces drawn last frame, as `LLViewerFetchedTexture::processTextureStats` does, and re-prioritize the queue
  about once a second. `WorldTextureAssetService` only has a binary `prioritize` flag. Drop or deprioritize
  off-screen requests.
  *Progress: object texture queues still mark self worn items and nearby objects as priority, and the world timer now
  computes a demand bucket per texture every second from each object's projected radius (0 for large/near surfaces
  through 3 for distant ones; terrain textures are always 0) covering all six material texture channels, particle
  textures and light images. Surfaces outside the animation stride's 60-degree view cone (widened by the object radius)
  get bucket 4, so hidden work waits behind visible work. `WorldTextureAssetService.UpdateDemand` now moves queued
  downloads both ways: a texture leaving the view cone can be deferred and re-entering restores it, while started or
  completed downloads are never reordered. `loadTimeline.textureDemand`/`textureDemandUpgrades`/`textureDemandDowngrades`
  expose the map size and queue movement in `/status`. True last-frame face-area accounting remains open;
  `WorldTextureDemandTests` covers the bucket and off-screen mapping.*
- [x] **Cap texture resolution by need, before decode (H, load + VRAM).** Today the only limit is 4096 px, applied after
  decode (`WorldTextureAssetService.cs` ~13, 167–180). Use the tier cap and pixel-area demand to pick the decode
  discard level.
  *Progress: the CPU store is capped at 1024 px (512 px on Low), matching the GPU upload limit instead of holding
  full-resolution RGBA that upload would immediately downscale, and decoding now starts at the matching JPEG2000
  resolution level (`DecodeTextureToRgba(bytes, maximumDimension)`), so the cap is applied before pixels are produced.
  Per-texture caps now use the on-screen demand bucket at download start: bucket 0 decodes at the tier cap,
  bucket 1 at ≤512, bucket 2 at ≤256 and buckets 3–4 (tiny/distant or off-screen) at ≤128
  (`SelectDemandDecodeDimension`). Textures without a demand bucket yet default to the full cap so close surfaces are
  never decoded soft; the first demand refresh (within a second) descends the queued ones. When a completed texture's
  demand improves, `UpdateDemand` re-decodes it at the higher dimension (two concurrent upgrade decodes), the service
  raises `TextureUpgraded`, the view model applies the replacement to the scene, and the viewport's texture sweep
  notices the larger asset (`WorldGpuTexture.AssetWidth/Height`) and re-uploads it; stale queued copies are substituted
  at upload time. Demand-capped decodes do not write the decoded disk cache (only full-cap and avatar-bake decodes do),
  so a transient low-detail decode cannot replace a higher-resolution cached variant. `loadTimeline.textureUpgrades`
  and `WorldTextureDemandTests.DecodeDimensionFollowsTheDemandBucket` cover it. Live Moose Beach with a fresh decoded
  cache: 1,135 textures decoded, 342 demand downgrades and **10 upgrades**, with scene textures spread across
  219×128 px, 35×256, 255×512 and 146×1024; the viewport screenshot was unchanged. 413 Avalonia tests pass.*
- [x] **Bounded, prioritized decode worker pool (M, load).** `WorldTextureAssetService` limits downloads to 12, orders
  the download queue by priority then recency, and now gates the JPEG2000 decode behind a `ProcessorCount - 1` semaphore
  so decoding can no longer occupy every core while a region streams. Decode order still follows download completion
  rather than the fetch priority, since a decode-cost estimate is not available before decoding.
- [x] **Generate mipmaps on workers and budget uploads by bytes and time (H, frame during loading).**
  `UploadPendingTextures` uses a count-based budget (2, 8 or 16 per frame) and `GenerateMipmap` on the render thread
  (WorldViewport.cs ~5004–5069). Build the mip chain off-thread, and limit uploads by bytes and elapsed milliseconds.
  Power-of-two textures now get a box-filtered mip chain built on the decode worker (`WorldTextureAssetService`) and
  upload through `UploadMipLevels` without a render-thread `GenerateMipmap`; non-power-of-two textures keep the existing
  linear sampling. Uploads are also capped at 32 MB and 6 ms per frame. A later GPU-pressure downscale drops the
  explicit chain and falls back to `GenerateMipmap` for that texture.
- [x] **GPU-compressed textures where supported (M, VRAM + upload).** ANGLE exposes BC1–BC3 (`EXT_texture_compression_dxt1/s3tc`),
  and ETC2 is core in GLES 3. Compress on workers and cache the result on disk. This uses about 4–6× less VRAM and
  upload bandwidth.
  `WorldTextureCompressor` is a managed BC1 (opaque) / BC3 (alpha) block encoder using farthest-luminance endpoints and
  a nearest-palette search; the asset service compresses the base level and every mip on the decode workers (also on
  decoded-disk-cache reads, under the decode semaphore). `WorldViewport` detects
  `GL_EXT_texture_compression_s3tc` / `GL_NV_texture_compression_s3tc` / `GL_ANGLE_texture_compression_dxt5`, uploads
  the chain through `glCompressedTexImage2D` (DXT1/DXT5), skips the RGBA dimension downscale for compressed payloads,
  and reports `renderer.textureCache.compressedTextures[Supported|Bytes]`. The fixture verifies the path: 6 textures
  upload as 11,264 GPU bytes instead of 86,016 RGBA (~7.6×), and the checkered/PBR/particle rendering is unchanged.
  The decoded-texture disk cache now stores the BC payload and mip chain alongside the RGBA base, so warm starts skip
  recompression on the decode workers. ETC2 for hosts without S3TC remains open. 1,532 tests pass.
- [x] **HTTP tuning (M, load).** Set `MaxConnectionsPerServer` explicitly, and size texture concurrency (12 now) and mesh
  concurrency (16) adaptively. Prefer HTTP/2 to the CDN where it is offered. Make the throttle bandwidth configurable
  instead of the fixed 3000 Kbps split (`SimMessages.Throttle`).
  `GridHttp` now builds its `SocketsHttpHandler` with an explicit `MaxConnectionsPerServer = 32` (texture + mesh + capability
  traffic), `EnableMultipleHttp2Connections`, and a 10-minute pooled lifetime, and its client prefers HTTP/2 with
  `RequestVersionOrLower` so HTTP/1.1-only login endpoints still work. The texture-CDN fallback client uses the same policy
  with 16 connections, and map tiles use 6. Texture downloads start at 12 and mesh downloads at 16, both behind an
  additive-increase/multiplicative-decrease window (`AdaptiveDownloadConcurrency`, 4–16 textures, 4–24 meshes) that grows on
  quick completions and shrinks on slow or failed ones; geometry waits on `AdaptiveDownloadGate`, textures on the existing
  priority queue. Total simulator bandwidth is a setting (Preferences > World, 500–10000 Kbps, default 3000) persisted as
  `ViewerSettings.NetworkBandwidthKbps` and sent through `SimMessages.Throttle(..., totalKbps)`, which scales the viewer's
  default channel shares proportionally. New `AdaptiveDownloadConcurrencyTests` and `SimThrottleTests` pin the window and
  scaling behavior; 1,532 tests pass.
- [x] **Avatars first during the object flood (H, perceived load).** A busy region streams thousands of object updates and
  the coalesced 8 ms flush applied them in dictionary order, so the worn linksets that make an avatar whole could arrive
  behind a minute of scenery. `SlSessionService` now routes each worn-object update (`AttachmentState`) into a dedicated
  queue as it arrives and drains that queue before one pass over the static pending set, all under the same per-tick
  budget. Checking the budget while draining means a 23k-entry cache replay no longer consumes the tick by rescanning the
  whole set twice before dispatching anything.
  `WorldGeometryAssetService` gained a dedicated 8-request priority lane for avatar and attachment meshes so their
  downloads no longer queue behind the static geometry gate, and `WorldAvatarOverlayBuilder` keeps the classic body
  visible until every known Avatar Center mesh-body piece has loaded instead of hiding it as soon as the first piece
  appears. Found at Moose Beach (2,348 objects, 10 avatars, 90% of objects at 60.8 s): 20 s after the World tab opened
  the self avatar's mesh body was only partly loaded while its composed body bakes were fully transparent, so the
  avatar rendered without head or hands; after the complete 112 s load it was whole. `WorldAvatarOverlayTests` covers the
  partial mesh-body linkset; 392 Avalonia tests pass. The first recheck also exposed a liveness bug: the object dispatch
  timer starts before `ConnectAsync` completes, and the new self-local-id lookup threw "requires a connected session"
  on those early ticks, which stopped the timer and left 19k updates unapplied. The lookup is now guarded and each
  object dispatch is exception-isolated so one bad update cannot stop the stream. Warm-cache live recheck at the same
  location: 15 s after selecting the World tab (36.7 s from region entry) the avatar screenshot was complete — head,
  hair, hands, jacket and pants — while only 596 of the region's objects had been applied; all 224 applied worn objects
  had geometry. The first version scanned the whole pending dictionary once per priority tier and still spent most of
  the 8 ms budget re-examining 23k entries (603 objects applied and 23.6k still pending at 40.9 s from region entry).
  The worn-id queue replaced those scans: the same location reached all 2,344 stable objects with 1 pending update at
  55.5 s, and a later viewport capture showed the complete avatar and dock scene.
- [x] **Transient worn-geometry failures must not stick for the session (M, perceived load).** A worn object only requests
  its geometry when it updates, so one transient HTTP or decode failure left that piece missing until the sim happened
  to send a full update. `WorldGeometryAssetService` now records when a cached load finished without a mesh, keeps the
  entry for a 15 s retry window, and lets the next request start a fresh download; `RetryMissingWornGeometry` in
  `MainViewModel.RenderWorld.cs` sweeps every 5 s and re-queues worn objects (`AttachmentPoint != 0`,
  `GeometryAssetId != Guid.Empty`, `Geometry is null`) at most three times with 10/20/30 s backoff, counted as
  `loadTimeline.wornGeometryRetries`.
  The sweep also explained the five permanently-missing meshes found at Moose Beach: `scene.missingGeometry` shows all
  five are Box child prims of one Attachment Center linkset sharing the malformed sculpt UUID
  `3542cb00-0000-0000-0000-000000000000`, whose asset fetch returns 403. They render as procedural boxes, so no clothing
  is actually missing. The lingering consequence was the classic-body guard: it treated *any* pending Avatar Center
  geometry as a mesh-body piece, so an unloaded legacy sculpt kept the classic body visible next to the mesh body.
  `WorldAvatarOverlayBuilder` now only holds the body open for mesh/glTF pieces (`GeometryType & 0x3F` 5 or 6), covered
  by `WorldAvatarOverlayTests.UnloadedSculptAtAvatarCenterDoesNotHoldTheClassicBodyOpen`.
  Live Moose Beach recheck: at 85 s the scene had 2,371 objects, 789 worn, the five known failures and 25 retries; at
  157 s it had streamed to 3,161 objects and 1,433 worn objects, still only those five without geometry, still 25
  retries. The extra retries were later-arriving worn pieces that were transiently missing geometry and then loaded,
  not the five permanent failures being retried without bound. The 102 ms P50 seen at 85 s was a load transient: the
  settled 600-frame window at 157 s reported P50 46.7 ms / average 55.8 ms / P95 141 ms with 11 avatars and 485k
  remote-avatar vertices (757k triangles), and the avatar screenshot showed the complete body, hair and clothing with
  no ghost head.

## 5. Per-frame CPU and GPU cost

- [x] **Sort opaque batches by a state key (M, frame).** Sort by program, then textures, then material, and keep the
  texture-binding cache valid across the batch loop. `InvalidateMaterialTextureBindings()` runs before every scene
  draw (WorldViewport.cs ~5210–5386). Static opaque batches are now ordered by their texture set (base, normal,
  specular, metallic-roughness, emissive, occlusion) and double-sided flag; transparent batches keep their
  camera-distance order. The per-draw texture-binding cache is invalidated once per scene pass.
- [x] **Bake transform-quiet moving prims into merged world-space batches (M, frame).** `IsMoving` latches forever after
  one terse transform update, so a scripted region kept prims on the per-object model-matrix draw path long after they
  stopped moving; during a busy load the dynamic mesh reached ~900 model batches. `WorldScene` now records a
  `MotionTimestamp` whenever a moving prim's transform changes, and the dynamic build bakes a prim's world transform
  (so its batch merges per material) when no object on its moving ancestor chain changed within 20 s
  (`MovingPrimsStayDynamicSeconds`). A later update stamps the timestamp again, the next 0.2 s dynamic rebuild puts the
  prim back on the per-object model path, and children of an active linkset root stay dynamic so they never lag at the
  rebuild cadence. `renderer.meshBuilds.movingPrims` / `dormantMovingPrims` expose the split; covered by
  `WorldSceneTests.TransformQuietMovingPrimsBakeIntoMergedWorldSpaceBatches`. Live Moose Beach at 96 s: 27 prims were
  on the moving path, 25 transform-quiet and baked. The ~900 persistent `modelBatches` there are worn avatar-attachment
  materials (951k remote-avatar vertices, 51 HUD textures), not moving prims, so this targets scripted-scene motion
  rather than the crowd's per-material draw calls.
- [ ] **Material uniform buffers (M, frame).** Upload per-material data once into a UBO and bind an offset, instead of
  setting many uniforms per batch.
  *Progress: per-batch uniforms already go through a slot cache that suppresses unchanged values between consecutive
  batches, so the ~45 calls per batch collapse to the values that actually change. Draw-thread scene CPU is ~0.9 ms in
  the density-24 fixture, so a UBO would mainly reduce driver calls for material-heavy scenes; it stays low priority.*
- [x] **Zero per-frame allocations (M, smoothness).** Remove the remaining frame-time allocations:
  - `MatrixToOpenGlColumnMajor` (use scratch arrays);
  - the transparent batch list and sort (reuse it);
  - particle grouping, LINQ and vertex arrays (`WorldParticles.cs` ~225, 294–337; WorldViewport.cs ~5486–5512);
  - the emitter `ToArray`.

  Track this with a GC-count metric in `/status`.
  Matrix uploads share one scratch array; the transparent batch list is reused; particle capture reuses its grouping
  dictionary, key list, batch list, sort keys, comparer and vertex capacity buffers; the emitter merge and probe keys
  reuse their buffers; the skin-palette loop no longer allocates a two-element array per frame. The steady-state draw
  path is allocation-free; upload frames (mesh/texture buffers, pinned handles) and the 30 Hz scene snapshot still
  allocate as expected. `/status` reports gen0/1/2 collection counts under `runtime`.
  The 30 Hz avatar animation tick now also reuses its per-tick attachment-transform dictionary (hundreds of worn
  entries in a crowd), active-avatar set and per-avatar animation-blend sample list instead of allocating them every
  tick. The local-transform/skin dictionaries and avatar-root map deliberately stay per-tick because the published
  `WorldAvatarSkinFrame` retains them until the next frame.
- [x] **Particles: persistent streaming buffer (partial).** The per-frame particle vertex staging array is reused and
  only the used byte range is uploaded. The simulator's batch/grouping arrays are still rebuilt each frame.
  *Particle capture now reuses its groups, sorted key list, batch list and per-key vertex buffers as well.*
- [x] **Occlusion culling per cell (M, frame in dense builds).** Once cells exist, issue `GL_ANY_SAMPLES_PASSED` queries
  against cell bounds and use the previous frame's result, as `LLOcclusionCullingGroup` does
  (`llspatialpartition.cpp:1046–1140`).
  Implemented as an opt-in experiment: a position-only program draws a conservative bounding cube per
  frustum-visible cell (colour writes off, depth writes off) with one occlusion query, and the results are polled
  one frame later with `QUERY_RESULT_AVAILABLE` (unfinished queries are never overwritten, so there is no synchronous
  read). Cells whose previous result was zero are skipped; the terrain/base cell is never culled. Measured on the
  density-24 fixture (ANGLE/D3D11): the scene stage rose from ~0.8–1.1 ms without queries to ~13.5 ms with them and
  average render time from ~2.9 ms to ~14.9 ms while only 2 of 64 cells were culled, so the driver serializes the
  queries and the feature stays **off by default** behind `LIBFOPSLOP_OCCLUSION=1`. `renderer.meshBuilds.occlusionCulling`
  / `occludedStaticCells` / `occludedStaticCellsTotal` expose the state. Re-evaluate on drivers where occlusion queries
  do not force a flush; `WorldViewportShaderTests.OcclusionProxyShadersProvideDepthOnlyVariants` covers the proxy shader
  variants (405 Avalonia tests pass).
- [x] **Shadow caster culling and update thresholds (M, frame).** Cull casters against each cascade or light frustum, and
  re-render a cascade only when the sun or camera has moved past a threshold or its cells changed. Sun cascades already
  culled casters to 1.5× the cascade extent; they now also skip recapture entirely while the shadow centre has moved
  less than 0.25 m and the static mesh revision is unchanged. Draw-distance/quality changes reset the prepared revision,
  which dirties the cascades. Spot and point shadow maps now recapture every second frame when the scene has moving
  objects (previously every frame) and every third frame when static, keeping shadow lag under ~17 ms at 60 FPS.
  Spot-light passes also cull casters against the light's range and outer cone (widened by the batch bounding radius)
  instead of submitting every static, flexible and avatar batch to every spot face. Density-24 `-Edit` fixture: the
  spot-shadow stage fell from ~6.95 ms to ~0.69 ms and average render CPU from ~7.9 ms to ~3.9 ms, with P50 unchanged
  at ~16.7 ms and the screenshot identical.
- [x] **Probe capture one face per frame, with probe count by tier (M, frame).** Port `LLReflectionMapManager::doProbeUpdate`
  scheduling (`llreflectionmapmanager.cpp:741–783`). Today a dynamic probe re-captures all six faces in one frame.
  Probe capture now renders one cubemap face per pending slot per frame (per-slot face cursors), keeping the previous
  cubemap bound until the sixth face completes, so a dynamic probe spreads its six faces across six frames instead of
  one long frame. Balanced captures one probe cubemap, High captures two, and Low disables probes; the shader probe
  uniforms use the same per-tier count.
- [x] **Point light shadows and mirror only on High or Ultra, at reduced resolution (M, frame).** These are six-face and
  full-scene re-renders on their capture frames (WorldViewport.cs ~4020–4048, 4372–4457). Point shadows and mirror
  probes now capture and sample only on the High tier; Balanced keeps sun cascades and spot-light shadows, and Low keeps
  none. Reduced resolution for these targets remains optional.
- [x] **Small-object pixel culling per tier (L, frame).** `MinimumBatchPixelRadius` is 0.75 px. Raise it on Low, and cull
  per cell or object rather than per merged batch. The threshold is now 1.5 px on Low, 0.75 px on Balanced and 0.5 px
  on High. Culling is still per merged batch, which is the granularity the draw call actually has until cells exist.

## 6. Avatars

- [x] **GPU skinning (H, frame in crowds).** Bodies and rigged attachments are skinned on the CPU and the full avatar mesh
  is re-uploaded on a 33 ms tick (`WorldAvatarOverlayBuilder`, `UploadAvatarMesh`). Upload static bind-pose meshes
  once and skin in the vertex shader from a joint-matrix palette (UBO or float texture), as the viewer's `avatarSkinV`
  does. Animation then costs only a joint-palette upload.
- [x] **Incremental remote-avatar overlay builds (H, frame in crowds).** Any avatar or attachment appearance change
  bumped one global `AvatarGeometryVersion`, so the viewport re-tessellated every remote avatar body and garment
  (`WorldAvatarOverlayBuilder.Build` with `RemoteOnly`). In a settled 11-avatar crowd that cost ~1.9 s and 247 MB per
  build; the paced rebuild interval kept it from running back-to-back but each single-avatar change still rebuilt the
  whole crowd.
  `WorldScene` now keeps a per-avatar revision sequence (`CaptureAvatarRevisions`, `WorldAvatarRevisionSet`): an avatar
  update bumps its own id, attachment updates resolve their linkset owner by walking parent local ids, and clear/replace
  bump an epoch. `WorldAvatarOverlayBuilder.AvatarFragmentCache` stores one avatar-local bind-pose fragment (vertices,
  palette-relative skins, slots, group index lists and material) per avatar; the build reuses fragments whose revision
  is unchanged and re-tessellates only the changed avatar. Fragments stay valid across root movement, animation and
  camera culling because roots and poses are applied at draw time, so a cached avatar that walks back into the nearest
  12 is still valid. Particle sources, flexible/animated content and zero-vertex avatars are never cached. The viewport
  passes the cache only for the remote overlay and reports `renderer.meshBuilds.remoteAvatarFragmentsBuilt/Reused/Cached`.
  `WorldAvatarOverlayTests.RemoteAvatarFragmentsAreReusedUntilTheirOwnRevisionChanges` covers build-once, reuse-unchanged,
  reuse-across-root-movement and rebuild-only-the-changed-avatar, and
  `WorldSceneTests.AvatarRevisionsTrackAttachmentOwnersAndClearWithTheEpoch` pins owner resolution and the clear epoch;
  420 Avalonia tests pass. Live Moose Beach mid-load
  (68 s, 9 avatars): the last-build cost fell to **688 ms / 169.6 MB** from the previous ~1.9 s / 247 MB, with 14
  fragments built and **23 reused** across 6 builds. The settled sample (230 s, 8 avatars, 7 remote) showed all seven
  remote avatars cached, 17 rebuild passes with 26 fragments built and **86 reused (77%)**, the last build at
  **783 ms / 168 MB**, frame P50 49.7 ms / P95 84.2 ms, render average 17.5 ms, and a 1.44 GB heap with 3.96% GC pause
  (the pre-cache run at a comparable crowd sat at 3 GB heap and 5.96% pause).
- [x] **Stop full-scene snapshots on the animation tick (M, frame).** `AdvanceAvatarAnimations` captures every object,
  builds a local-ID dictionary and regroups attachments every 33 ms (`MainViewModel.RenderWorld.cs` ~954–1005).
  Maintain attachment groups incrementally from scene change events.
  `WorldScene` now maintains a parent-local-id to child-id index under the same lock as the object table (updated on
  add/reparent/remove/replace/clear and on the cross-region preserved-subtree path) plus an avatar-id set, so
  `CaptureAvatarForest` starts from avatars only and walks their descendant linksets. The 30 Hz tick no longer copies
  unrelated region prims or scans them for avatar ancestors; the load timeline's object count comes from the O(1)
  `WorldScene.ObjectCount` instead of the captured list. Covered by
  `AvatarForestCaptureFollowsTheIncrementalParentIndex`, `ReplaceObjectsRebuildsTheAvatarForestIndex` and
  `AvatarShapeChangesUpdateTheForestRoots`.
- [ ] **Avatar impostors and complexity limits (M, crowds).** Port `RenderAvatarMaxNonImpostors` (default 12, see
  `llvoavatar.cpp:11034–11092`) and jelly-doll limits. Distant avatars render as cached billboards.
  *Progress: the remote overlay caps full skinned bodies/garments at the 12 nearest peers (self exempt), and
  `WorldAvatarProxyBuilder` now renders the remaining in-range peers as low-poly unskinned mannequins merged into the
  dynamic-prim mesh (picking, shadows and texture lookup included). The animation tick applies the same 12-nearest cap,
  so proxy stand-ins no longer rebuild skeleton poses or attachment frames every tick. This is a cheap stand-in rather
  than a pre-rendered billboard/avatar image; jelly-doll simplification and true impostor billboards remain open.
  Evidence for the remaining cost from a settled 157 s Moose Beach sample (11 avatars): the remote overlay reached
  485k vertices / 757k triangles, and each paced rebuild cost ~1.9 s and 247 MB allocated (`remoteAvatarBuilds` 18,
  one every ~8.7 s under the cost-scaled interval); the process allocated 53.5 GB over the sample and spent 6% of time
  in GC with a 3 GB heap, frame P50 46.7 ms and P95 141 ms. The incremental fragment cache (section 6) has since cut
  unchanged-avatar rebuilds to ~0.8 s / 168 MB with 77% fragment reuse, but the merge, pack and upload still cover the
  whole crowd on every change, and the 12-nearest full-skin cap means every peer is still fully skinned. Billboard /
  jelly-doll LOD is what would cut the 385k–485k drawn vertices, not more batching.*
- [ ] **Animation level of detail (L–M).** Joint LOD by pixel area (`llavatarjoint.cpp:170–194`). Extend the existing
  distance stride (up to 8 ticks) with visibility: off-screen avatars are not posed.
  *Progress: peers beyond 12 m outside a 60° half-angle view cone now reuse their previous pose (roots still move every
  frame) instead of rebuilding skeleton poses and attachment palettes. Per-joint pixel-area LOD remains open.*

## 7. Threading and UI

- [ ] **Apply object updates off the UI thread, with a per-frame budget (M, load).** The login object flood and the
  1-second world timer (LOD scans, terrain textures, missing-texture retries; `MainViewModel.cs` ~119–159) run on the
  dispatcher. Apply them on a worker into the scene, and process scene changes under a time budget per frame, as
  `LLViewerObjectList` does (`llviewerobjectlist.cpp:868–877`).
  *Progress: the two O(n) costs per streamed update are gone. Asset priority no longer captures the scene and builds a
  local-id dictionary for every update (`WorldScene.HasAvatarAncestor` walks the parent chain under the scene lock),
  and `HandleRenderObjectChanged` skips `QueueRenderAssets` entirely for motion-only updates via the new public
  `WorldScene.IsMotionOnlyUpdate`. Motion-only detection compares face materials by value, so terse updates actually
  enter the `IsMoving` dynamic path instead of bumping the static revision every update; the decoded array is now
  reused for unchanged texture entries, so that comparison also sees the same instance in the common case.
  `SlSessionService` now coalesces object updates per object before they reach the dispatcher (40 ms last-wins timer,
  like the existing avatar coalescing), and clears the pending object queue on scene-clear/region-entry events; a
  region load no longer posts one closure per object update. `loadTimeline.pendingObjectUpdates` and
  `coalescedObjectUpdates` expose the queue. `FlushObjectChanges` now applies pending updates under a soft 8 ms budget and
  leaves the rest queued for the next 40 ms tick, so a login flood cannot monopolize the UI thread; `objectFlushBudgetHits`
  and `deferredObjectUpdates` expose the deferrals. `DecodeFaceMaterials` also reuses the previously decoded material
  array when the object's TextureEntry, TextureAnim, property face count, material override and fallback color are the
  same instances; the object controller keeps those arrays when an update does not carry new values, so terse movement
  updates skip the decode and its allocations. Objects with PBR render materials always decode so late-arriving material
  assets are still picked up. `/status` reports `loadTimeline.materialDecodes`/`materialCacheHits`; a live Moose Beach
  run with a 38k-row cache replay logged 2,432 decodes (one per applied object) and 985 reused updates. Updates are
  still applied on the UI thread; moving the scene apply itself to a worker remains open.*
- [x] **World tick instrumentation and time-slicing (M, frame in busy regions).** The 1-second world timer runs on the
  UI thread; its total hid which stage caused hitches. `/status` now reports `timers.worldUpdateMs`, `worldLodMs`,
  `worldMeshLodMs`, `worldTextureDemandMs`, `worldTerrainTextureMs`, `worldMissingTextureMs` and `worldWornRetryMs`.
  Live Moose Beach at 60 s: the whole 17 ms tick was the projected-LOD/texture-demand scan, and the missing-texture
  safety sweep measured ~66 ms per five-second pass during load. The LOD/demand scan now skips when the scene versions
  (including the new `CaptureVersion().ObjectTransformVersion`), camera position and camera forward are unchanged
  since the last scan, and it uses the thread-local `WorldSnapshotIndex` instead of a fresh `ToDictionary` over every
  object. The missing-texture sweep now scans a 4 ms round-robin slice every second instead of every object every five
  seconds, resetting its cursor on a scene generation change; `worldMissingTextureMs` fell from 66 ms to **4 ms**
  during the same load, and the scan no longer produces a multi-frame hitch every five seconds. While the region is
  still streaming objects the LOD scan still runs and measured 21–30 ms; the skip is for the settled idle case.
  Moose Beach never reached that case: its scripts kept bumping the static revision (`lastStaticReason: revision`,
  896–1,247 ms rebuilds) even with a stable 2,941 objects, so the scan kept running at 32–44 ms once per second and
  the skip did not engage. The scan is therefore **sliced**: a 100 ms timer processes at most 4 ms per tick, the mesh
  LOD phase and texture-demand phase share one cursor, and `UpdateDemand` is applied only when a full pass finishes
  (so a slice never publishes a partial demand map). Live Moose Beach: the world tick fell to **4 ms** from 32–44 ms;
  the last completed pass reported 2 ms mesh LOD + 23 ms texture demand. A fresh pass starts when the scene or camera
  changes after the previous pass, so a busy region still scans about once a second, just without the single-frame
  spike.
  The demand phase now caches each object's resolved world position and bounding radius, keyed by object id and reused
  while the same scene object instance remains (`_textureDemandPositions`, cleared on generation change). Avatar
  attachments always resolve from the posed transform; any object update replaces its instance and misses the cache.
  Live Moose Beach at 2,289 objects: `worldTextureDemandMs` fell from 52 ms at a similar load stage to **8 ms**, and
  the whole completed pass now measures ~10 ms (1 ms mesh LOD + 8 ms demand) on top of the 4 ms world tick.
- [x] **Copy-on-write scene snapshots (M, both).** `WorldScene.Capture` copies object, terrain, texture and attachment
  collections under the scene lock (~1222–1239). Use immutable or persistent collections with dirty-ID sets, so
  captures are O(1) and the network thread never waits on the renderer.
  `WorldScene.Capture` now caches the static and full snapshots behind a version key covering object, generation,
  texture, terrain, static-cell, avatar-geometry, transform, wind, water and terrain-material state. Repeating a
  capture with no changes returns the same snapshot object. When only attachment transforms/skins changed — the
  per-animation-tick case — a full capture reuses the cached object/terrain/texture/serial collections and copies only
  the attachment dictionaries, so overlay builds no longer re-copy hundreds of objects, 512 terrain patches and the
  texture table every tick. `Capture(includeAttachmentState: false)` shares empty attachment dictionaries. Motion-only
  avatar and dynamic-prim updates and texture-pixel release bump cache invalidators even though they intentionally do
  not advance the static revision. Covered by `CapturesAreReusedUntilTheSceneChanges`,
  `AttachmentChangesShareTheBaseSnapshotAndRefreshOnlyState` and
  `SelfAvatarTransformAndTextureReleaseInvalidateCaches`. Attachment dictionaries are still copied per full capture,
  and the scene lock is still held while a snapshot is built.

