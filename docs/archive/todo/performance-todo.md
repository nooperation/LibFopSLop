> Archived 2026-12-16: completed work log, kept for history (measurements, rejected approaches,
> verification notes). Every item was closed on that date, so there is no active copy; the remaining open renderer and performance work is in `../../renderer-todo.md`.

# Renderer performance TODO

Goal: usable on a weak integrated-GPU work laptop, buttery smooth on a gaming PC. Items are ordered by expected
payoff. Each one names the current behaviour (with code locations) and the viewer technique to borrow from
`D:\secondlife\viewer\indra`. Impact: **H** high, **M** medium, **L** low. "Load" = time until the scene appears;
"Frame" = steady-state smoothness.

## Progress 2026-12-16

- [x] **Remote-avatar arena repack measured; GPU-copy repack tried and left off.** A repack can now fill
  unchanged avatars with `glCopyBufferSubData` from the old arena into a fresh buffer and upload only changed
  avatars (`TryRepackRemoteVerticesOnGpu`, `remoteAvatarArena gpuCopy:true`). Live Ahern A/B (Iris Xe,
  ANGLE/D3D11, Debug, near/far camera alternation): GPU-copy repacks of 6–7 MB took **9–17 ms (max 77 ms)**;
  CPU repacks of 7–9 MB took **1.2–2.8 ms** (outliers 5.8/15.9 ms). ANGLE synchronises on a copy whose source
  a frame still reads, so the default stays the CPU repack; the GPU path is kept for native GLES drivers.
  Camera moves that change no avatar upload nothing (`incremental`, 0 avatars, ~0.06 ms), and a static camera
  produced no repacks in 60 s. A fragment rebuild after a LOD change allocates ~10 MB (new topology cannot
  reuse arrays); 2.6 fragments per build on average while the camera moved.
- [x] **FXAA no longer works on raw linear HDR.** The single-pass FXAA compresses taps with the reversible
  `c / (1 + e*luma)` map (e = exposure), finds edges on sqrt of the compressed luma and expands the resolved
  colour before the display transform, approximating the official tonemap-then-FXAA order without extra passes.
- [x] **Impostor bake cadence vs official.** Official avatars rebake only on view-angle/distance(10%)/extents
  (5 cm) changes checked every 32–64 frames (`LLVOAvatar::computeUpdatePeriod`, `updateCharacter`); ours uses
  a `0.15 + d/60` s timer plus 4°/0.3 m triggers with a 0.2 s floor. Live bake cost was 1.3 ms; tune only if a
  crowd capture shows bakes in the frame budget.
  *Done 2026-12-16:* the distance-scaled timer is gone. Cards re-bake on the official 10% eye-distance change
  (`TakenDistance`), the 4° view turn, a 0.3 m move, or a 2 s pose refresh that stands in for the 5 cm extents
  check (scanning bounds every frame would cost more than a bake). Live Ahern, 4–5 cards: idle 1.95 bakes/s
  (one per card per 2 s; the old timer gave ~4–9/s), orbiting 5.6 → 3.5 bakes/s, ~0.5 ms per bake.

## Progress 2026-12-13

- [x] **Dynamic-only rebuilds skip static objects before parent-chain work.** `WorldMeshBuilder`'s
  `WorldGeometryFilter.Flexible` pass used to resolve every scene object's world position and
  attachment hierarchy before deciding it was static and `continue`-ing. With ~8,000 objects in Dore
  that was most of the build. The flexible/moving/animesh test now runs first and skips static
  objects immediately. Live Dore (Intel Iris Xe, Debug, ANGLE/D3D11): the flexible rebuild fell from
  **48 ms / 3.38 MB allocated** to **13–21 ms / 506 KB**; `/status.renderer.meshBuilds` still reports
  the same flexible batches/vertices. The static per-object pass also resolved the full parent-chain
  transform for every prim even though only particle/light/probe objects use it; making that lazy
  cut Dore's static object phase from **413 ms to 220 ms** and the full static build from **436 ms
  to 253 ms** (allocation varied with streaming content, so compare multiple builds). Remaining
  Dore cost is per-object world-position resolution for ~8,000 prims, revision churn from streaming
  materials/particles, and particle-only updates still triggering a full static rebuild.

## Progress 2026-12-08 (after pull c0ddad6)

- [x] **P1 groundwork is already in the tree**: the overlay is bind-pose with per-vertex `WorldVertexSkin` data, `WorldSkinLayout`/`WorldSkinFrame`, a palette texture and `SKINNING` vertex shader. Self overlay rebuilds measured ~1/s (not 31/s), and self body geometry rebuilt only once in a 111 s run. Flexible prims and glTF-animated worn objects no longer force overlay rebuilds: they were moved to the dynamic flexible-prim mesh with presented-root model transforms (2026-12-11). Offline verification with a worn flexible attachment on the nearest crowd avatar (`LIBFOPSLOP_WORLD_FIXTURE_AVATARS=2`): two flexible batches (72 static + 40 worn triangles), the worn batch carries the avatar root's `ModelObjectId` and local-center geometry, and 44 flexible rebuilds ran — the overlay batches did not include it. Live Sandbox Island at verification time had zero flexible objects in the region, so the live check remains content-dependent.
- [x] **P2 done**: `WorldAvatarOverlayBuilder` builds directly into its output vertex/index lists (no per-attachment temp lists or skins), pre-sizes them from known geometry counts, appends merged groups into one destination instead of copying, merges transparent groups per material and avatar root, and pre-sizes the final index list. Live at Lusk: remote overlay builds allocate ~0.33–0.65 GB (was ~2.3 GB at similar counts) and remote draw batches fell from ~3,600 to ~1,100 at comparable vertex counts.
- [x] **P4 done (first pass)**: GPU textures are trimmed to budget even when every resident texture is active. Under pressure the upload-dimension limit halves (1024 → 512 → … → 128), active-but-old textures are evicted to a 75% watermark, and re-uploads use the reduced limit. Live: GPU texture bytes stayed at ~1,022 MB instead of the 2.15 GB baseline while the scene grew.
- [x] **P3 partial**: the renderer now pushes the active-texture set into `WorldScene`; scene-cache eviction scans for a non-retained, non-active victim (falling back to non-retained, then giving up) instead of evicting the oldest arrival. Combined with the viewport's cached active set, visible textures are no longer dropped and immediately re-requested during streaming. The O(1) LRU and post-upload CPU pixel release are both complete (see the P3 entry below: intrusive LRU list plus `ReleaseTexturePixels`).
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

**Per-slot spot cache and positional point cache (2026-12-11).** Both shadow targets now share one caster test
(`HasDynamicCasterWithin`): a spot atlas slot or the point cube is reusable when the static mesh and light
transform are unchanged and no moving/flexible prim, proxy avatar, or skinned avatar root (with a 3 m attachment
radius) intersects the light's influence sphere. Spot slots are tracked independently (center/direction/radius/
cosine plus the captured mesh), so one dirty light no longer forces the whole atlas to clear; captures are
scissored to the dirty slot or the cube half. The previous point guard required the entire scene to be static and
at most one avatar, which recaptured the six-face cube every 2–3 frames in any crowd even when the light was far
from everyone. `/lights.spotShadowCache` and `pointShadowCache` expose per-slot captured/meshSame/reusable plus
capture counters. Live Sandbox Island with 5 avatars and 18 dynamic batches: the point cube captured **once in an
8 s window** and the spot/point stage average fell from **3.88 ms to 0.04 ms**; no renderer warnings, scene
renders normally. `ShadowCasterCullingTests` pins the spot-state epsilon matching.

**GPU-timing measurement caveat (2026-12-10).** The residual ~0.9 ms I first attributed to the shadow stage was
an artifact of enabling `LIBFOPSLOP_GPU_TIMING`: `BeginGpuStage` reads the previous query's result with
`glGetQueryObjectuiv/glGetQueryObjectui64v`, which flushes on ANGLE and lands inside the measured window. With GPU
timing **off**, the same run gives `stagesAverage`: sky 0.155, scene 2.694, shadow 0.001, **spot 0.006**, post
0.107, HUD 0.204 ms, and render avg 3.43 ms (vs 5.4 ms with GPU timing enabled — the timer costs about 2 ms/frame
on this driver). So the point-shadow cache reduces the steady-state spot/point stage to ~6 µs, and GPU-timing
runs are only for rough GPU numbers, not CPU stage comparisons. The per-frame dynamic-scene flag snapshot
(`WorldScene.CaptureDynamicFlags`) is still in place so the scene lock is taken once per frame outside measured
stages.

**GPU timing can lock the viewer to 30 FPS (2026-12-11).** A sector sweep (orbit 45° per step, 2 s settle) with
`LIBFOPSLOP_GPU_TIMING=1` reported P50 stuck at 33.3 ms for five of eight sectors even where the GPU scene stage
read 7–8 ms, and the status line said 30 FPS. The same camera and scene with GPU timing **off** reports 59 FPS,
P50 16.67 ms and a 2.2 ms render callback; with timing on the render callback measures 7.7 ms because each
`QueryResultRead` flushes ANGLE. The scheduler is not involved: the new `frameLoop` EMA shows the animation-frame
callback (0.05 ms), `FrameUpdating` (0.04 ms) and the callback interval (16.69 ms) are all healthy. Treat the flag
as a profiling-only tool; never leave it enabled for visual or pacing measurements, and do not diagnose a "30 FPS
lock" from a run that had it on. The new `gpuTiming` input action (`{"action":"gpuTiming","enabled":true|false}`)
toggles the same path at runtime without a relaunch, and `renderer.frameLoop.gpuTimingEnabled` reports the live
state; it was smoke-tested on/off/on at Shermerville (60 FPS stayed, `gpuStages` populated and cleared correctly).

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
- [x] **P5 — Remote-avatar draw calls (M–H, frame).** 1,959 batches for 11 avatars means attachments aren't merged per
  material. Merge per avatar and material, and add impostors past N avatars (section 6).
  *Progress: `WorldAvatarOverlayBuilder.MergeGroups` merges every opaque and transparent batch by material within
  each avatar root (the per-object identity was removed), which took the busy-region remote overlay from ~3,600 to
  ~1,100 batches. Completed 2026-12-11 with the automatic impostor tier: the farthest remote avatars past 18 m use a
  single billboard card each (default on, 4/18 m), replacing their full skinned batches; a live Sandbox check turned
  one avatar's 47 batches / 3,020 triangles into 0 remote batches + 1 card. Remote avatars beyond the 12-nearest
  overlay cap use the merged low-poly proxy mesh.*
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
- [x] **Live benchmark script (M).** Log in as badcoder at a busy region and a sparse region, for both a cold and a warm
  disk cache. Record the load timeline and frame statistics, and keep the results in this file next to the dense
  fixture benchmark (`LIBFOPSLOP_WORLD_FIXTURE_DENSITY`).
  *Progress (2026-12-11): the viewer now exposes a single-call benchmark input action
  (`POST /input {"action":"benchmark","seconds":6,"orbit":true}`): it resets the frame-timing/stage-average window,
  orbits the camera for the duration, and returns `frameTiming`, `stagesAverage` and `gpuStages` in one response.
  Earlier orbits measured P50 33.34 ms and were read as "some view directions are twice as expensive". That was an
  instrumentation artifact: with `LIBFOPSLOP_GPU_TIMING` off, the same 6 s Shermerville orbit runs at
  **396 samples, P50 16.67 ms / P95 17.07 ms, render CPU 2.0 ms**, while the idle view is also 16.67 ms. The
  per-stage `QueryResultRead` stalls inflate the render callback from 2.2 to 7.7 ms and push most frames past the
  vsync deadline; the GPU itself keeps up. Benchmarks that matter for pacing must run with GPU timing **off**.
  Remaining: run the cold/warm comparison at a busy region.
  *Camera-driven avatar rebuild throttle (2026-12-11).* The self overlay rebuilt whenever the camera moved 4 m,
  purely to refresh sculpt LOD and texture demand; a 6 s orbit produced ~5 background builds (last one 43 ms) plus
  uploads. It now needs an 8 m move and at least 1 s since the previous build (structural/texture changes and
  flexible animation still bypass the delay). Benchmarks with GPU timing off: the 6 s orbit at Shermerville now
  reports P50 16.67 / P95 17.07 ms, render 2.0 ms, 2 avatar builds (the orbit radius still crosses the 8 m margin),
  and the viewer status line shows 59 FPS. `frameLoop` now also reports `animationFrameIntervalMilliseconds`,
  `animationFrameCallbackMilliseconds` and `frameUpdatingMilliseconds` (all ~0.02–0.05 ms and 16.69 ms), proving the
  UI-thread scheduler is not the limiter.
  *Managed-allocation benchmark window (2026-12-11).* `resetPerformance` and `benchmark` now also reset a
  process allocation baseline, and `/status.runtime.window` / the benchmark response's `allocationWindow` report
  elapsed seconds, allocated bytes, bytes/second and gen0/1/2 collections since the reset. First live baseline at
  Shermerville (6 s orbit, GPU timing off, settled scene): **40.8 MB allocated, 6.0 MB/s, 6 gen0, 0 gen1/gen2**,
  frame P50 16.72 ms / P95 32.66 ms / render 2.46 ms. This gives the allocation audit a repeatable number to drive
  down (the 2026-12-08 Bonifacio baseline was ~3 GB/s with 36 gen0/s and 1.9 gen2/s).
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
  4.78 GB allocated, GC 183/64/6, 1.5% pause; 90% of objects at 6.31 s.
  **Completed 2026-12-11** with `tools/benchmark-live.ps1` at busy Moose Beach (`Moose%20Beach/65/64/23`) and sparse
  Sandbox Island (`Sandbox%20Island/172/150/26`), 20–25 s after selecting World, GPU timing off, progressive textures
  at their new default:
  - busy warm: 1,879 objects / 526 textures / 368 MB, **146 previews, 0 fallbacks, 18 refinements**; P50 24.94 ms,
    P95 113.03, 124 hitches, render 10.18 ms (still streaming during the sample).
  - busy cold disk+object: 1,053 objects / 497 textures / 145 MB at the sample, **259 previews, 0 fallbacks,
    12 refinements**; P50 29.94 ms, P95 74.81, 51 hitches, render 15.4 ms; 5.27M deferred-update events this run.
  - sparse warm: 711 objects / 390 textures / 84 MB, **294 previews, 0 fallbacks, 4 refinements**; P50 16.67 ms,
    P95 17.75, 14 hitches, render 5.74 ms; spot-shadow stage 3.88 ms.
  - sparse cold: 124 objects / 164 textures / 37 MB at the sample, **94 previews, 0 fallbacks, 8 refinements**;
    P50 16.68 ms, P95 17.0, 1 hitch, render 2.07 ms.
  The busy-region pacing difference is load streaming (object/texture churn), not texture quality; progressive
  previews reported zero fallbacks in all four runs. JSON captures are in `agent-temp/bench-live-*.json` (gitignored).*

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
  **Pick culling (2026-12-11):** pointer picks now use a per-cell `WorldPickTable`. Static cell indices are
  appended object-by-object before batching, so the table keeps that pre-batch index array and one bounding
  sphere + contiguous index run per object; terrain and water are recorded per patch/plane with
  `Guid.Empty` and only considered by include-terrain picks. Cells whose bounding sphere the ray misses are
  skipped, candidates are sorted by their sphere-center projection along the ray, and the walk stops once the
  nearest confirmed hit is closer than a candidate's sphere entry. Cells without a table (or with untracked
  geometry) fall back to batch-sphere culling. Live fixture numbers: density-128 (32,780 objects / 6.45M
  vertices) static-cell pick **0.4–1.5 ms** and `/pick` **8–9 ms** steady (down from 125–228 ms before any
  culling); density-24 static pick 0.23 ms and `/pick` 2–3 ms; a default-fixture terrain pick returns
  `Guid.Empty` in 0.1 ms. `/pick` reports `pickStats` (cells/batches/triangles tested, elapsed ms) for the
  static-cell pass. The table keeps a second copy of each cell's indices in pre-batch order: 37 MB at the
  density-128 fixture's 3.1M triangles (~2% of the 1.67 GB build allocation), traded for the pick speedup.
  Bounds are computed through a span because indexing the vertex list copies the 112-byte
  vertex struct per read in Debug builds. `WorldMeshPickerTests` covers per-object filtering, distance
  pruning, terrain entries and the untracked fallback. The remaining diagnostics cost is `DescribePickAt`
  performing its own per-mesh picks and then calling `TryPickAt`, which repeats the static and HUD picks.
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
- [x] **Allocation-free builders (M, load).** Pool `List<>`/arrays (`ArrayPool`), drop the per-build `ToDictionary`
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
  **Overlay index copy removed (2026-12-11):** `WorldAvatarOverlayBuilder.ToMesh` now sizes the final `uint[]` index
  buffer once and copies each merged group's indices straight into it with `CollectionsMarshal.AsSpan`, instead of
  filling a growing `List<uint>` and then copying it with `ToArray`. That removes one full index-buffer copy (and the
  list growth copies) from every overlay rebuild, which is several megabytes on a crowded remote overlay. Density-24
  fixture with 16 synthetic avatars verified the output: 8 full overlays + 4 impostor cards + 4 proxies, 96 remote
  vertices / 144 triangles, 432 remote indices, last remote build 60 ms / 756 KB, and the capture renders normally;
  574 Avalonia tests pass (the overlay tests assert vertex/index/batch output).
  **Large-scale reproduction (2026-12-11):** the fixture density clamp is now 128 (16,384 linked pairs, 32,780
  objects). A first static build at 96 m draw distance over 65 cells / 6,450,290 vertices took **5,075 ms and
  allocated 3.72 GB** (`lastStaticAllocBytes 3724172776`; `lastStaticObjectMs 2,979`, terrain 54 ms, batch 1 ms,
  vertex packing included in the object phase), while the same fixture at 32 m draw distance built 33 cells /
  2.93M vertices. The shape cache worked (`primitiveTemplateHits 31,142`); the allocation is per-prim tessellation,
  not shape duplication. This is the next profiling target for the per-build arrays/templates.
  **Cell scratch reuse (2026-12-11):** new sub-phase counters (`lastCellPartitionAllocBytes`,
  `lastCellTessellationAllocBytes`, `lastCellBatchAllocBytes`) split the build and identified the source: each cell
  allocated a fresh `List<WorldVertex>` that grew from zero by doubling, so 65 cells at 6.45M vertices spent
  **2.16 GB** on growth copies alone. One scratch vertex/index/material list is now reused across cells (cleared per
  cell, capacities retained), dropping tessellation allocation from **2.16 GB to 72 MB** and the whole first build
  from **3.72 GB to 1.63 GB** (−56%) with identical output (65 cells, 3,816 static batches, 672 visible, 6.45M
  vertices) and the same P50 16.66 ms. The remaining 871 MB batch phase is mostly the retained per-cell vertex
  arrays (6.45M × 112 B ≈ 723 MB), which the GPU upload needs; packing directly into upload buffers remains the
  next boundary. `lastStaticMs` stayed ~4.4 s.
  **Two-pass batching (2026-12-11):** `BuildBatchSet` no longer stores each batch's indices in a growing
  `List<uint>` and copies them into a second list. The first pass creates the groups, counts their indices and
  accumulates bounds; the second resolves each triangle's group again and writes straight into one pre-sized
  `uint[]` in batch order. `BuildBatches` (the non-cell path) was a duplicate of the same grouping and now calls
  the shared implementation, so the final index/batch arrays are used without a further copy. Density-128 fixture,
  same 6,450,594 vertices / 3,119,116 triangles / 64 cells: `lastCellBatchAllocBytes` fell **871 → 776 MB**, the
  total build allocation **1.63 GB → 1.535 GB**, and the batch phase is now essentially the retained geometry floor
  (722 MB vertices + 37 MB indices) with ~16 MB of scratch. Rendering is unchanged: all five
  `tools/render-regression.ps1` views pass with zero pixels over the threshold (max 14/765), 601 Avalonia tests pass.
  Packing the retained vertices into GPU format during the build (so the 112-byte `WorldVertex` arrays can be
  released after upload) is the remaining order-of-magnitude boundary.
  **GPU-packed static cells (2026-12-11):** the interface that boundary needed is in. Static-builder cells now
  retain their vertices in the GPU layout (`WorldVertexPacker.Stride` = 44 bytes) plus one 4-byte pick tag per
  vertex and a small per-cell object table, instead of the 112-byte `WorldVertex` array: `PackCellVertices`
  writes the packed bytes during tessellation (with `cellFirstSlots` recording each object's first material slot
  so tags store the face-relative slot), `WorldStaticCellLayout.PackedVertices`/`PickTags`/`PickVertexObjects`
  carry them through the cell cache, and `PrepareStaticBuild` uploads the retained bytes directly (legacy
  layouts still pack as before). Picking reads positions/UV0 from the packed bytes and resolves object id and
  material slot through the tag table (`TryReadPickVertex`), in both the ray and surface pick paths; the cell
  cache's "empty geometry" reuse sentinel had to change from `Vertices.Length == 0` to `VertexCount == 0`
  because packed cells intentionally have no vertex array. Density-128 fixture (64 cells, same 6,450,594
  vertices / 3,119,116 triangles): `lastStaticAllocBytes` **1,464 → 716 MB (−51%)**, `lastCellBatchAllocBytes`
  740 → 378 MB, working set **1,697 → 1,042 MB**, heap 967 MB; the five render-regression views are unchanged
  (default 0.026, water 0.024, mask 0.026, hud 0.026, reflection 0.003, 0.0000 changed). Live pick check:
  `look` at fixture object 11111111 then `GET /pick` at the viewport centre returns that id, face 0 and sane
  ST; the unit suite's cell test also asserts `TryPick` and `TryPickSurface` through the packed path. 655
  Avalonia tests pass. The remaining per-build arrays are the packed bytes + tags themselves (~310 MB at
  density 128) and the packed mesh for non-static meshes. `GET /cells` now exposes the active mesh's
  per-cell storage (packed bytes, pick tags, legacy base vertices, pick objects, reuse state, vertex/index/
  batch totals) so the retained-memory floor and camera-tolerance reuse can be audited live: the plain
  fixture reports 3 cells, 1,212 packed vertices (53,328 bytes + 4,848 tag bytes) plus the 328-vertex legacy
  terrain base, matching `EffectiveVertexCount` 1,540.
  **Closure (2026-12-11):** the item's goals are in place — pooled vertex/index scratch lists, thread-local
  snapshot indexes instead of per-build dictionaries, two-pass batching without intermediate index lists, pooled
  packed upload buffers, and GPU-format cell storage with 4-byte pick tags. Density-128 first-build allocation
  fell from the original 3.72 GB (and the 1.63 GB two-pass figure) to **716 MB**, working set 1,697 → 1,042 MB,
  with identical geometry and rendering; the retained floor is now the packed vertex/tag data the GPU reads and
  the index arrays. The remaining small per-build collections (the avatar overlay's grouping sets/dictionary, the
  per-cell batch-group lists, the packer's object lookup) are tens of KB per build, not retention, and are noted
  for opportunistic pooling rather than tracked here.
- [x] **Hardware instancing for identical shapes — investigated and closed 2026-12-11.** The new
  `GET /batches` inspector was used to size the candidate pool live (Sandbox Island, 417 objects, 4 avatars):
  **431 built batches / 137,211 triangles / 304 distinct materials**, with `sharedMaterialBatches` 182 (180
  static, 2 remote) and 154 tiny batches (100 static, 54 remote, ≤8 triangles). The draw-call profile is
  *material*-bound, not shape-bound: static batching already merges identical materials within a cell, and the
  180 shared static batches are the same materials spanning 12 cells. Instancing identical shapes would not
  reduce these calls unless the material also matches (it then duplicates the existing merge), and cross-cell
  merging was the experiment that previously halved pacing. The remaining honest levers are: a joint-palette
  texture so an avatar's attachment batches can merge with other avatars' (135–198 remote batches for 4–5
  avatars), a texture atlas for unique-material static prims (100 tiny static batches), or accepting the
  submission cost. `SecondLifeSceneGeometry.cs` still merges exact coincident duplicates for alpha
  compensation.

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
- [x] **Lower-detail geometry for shadow passes (M, frame) — investigated and closed 2026-12-11.** Render shadow casters at a coarser LOD and skip small
  casters. Static and flexible shadow batches now skip casters whose bounding radius is below about one shadow-map
  texel for the cascade (`max(0.02 m, radius / 1024)`; 0.02 m for spot/point faces), avoiding draw calls that only add
  sub-pixel smudges.
  **Source check:** the official viewer does not build a separate coarse shadow mesh. `LLDrawPoolAvatar::renderShadow`
  (`lldrawpoolavatar.cpp:350-395`) draws the same skinned geometry and only skips avatars that are impostored/jellydolled,
  too slow, invisible or not friends in friends-only mode; volume/terrain/tree shadow pools likewise reuse their
  normal draw geometry. Our impostor-card skip already matches that avatar rule. A second coarse mesh would be a
  non-parity optimization whose cost (a parallel build and cache per cell) is not justified by the measured caster
  profile (density-24: 386 batches / 105,284 triangles, 1 blended + 49 culled skipped), and the earlier
  batch-merging experiment showed GPU-bound behavior rather than draw-call overhead. The parity-consistent levers
  (sub-texel caster cull, shadow-map caching, per-cascade refresh) are already in.
  **Shadow caster accounting (2026-12-11):** `meshBuilds.shadowDrawStats` reports the most recent shadow capture
  (`pass`: directional/spot/point), the submitted batches/triangles and the skipped reasons (blended, sub-texel,
  frustum/cone-culled, impostor cards). Density-24 fixture, one directional cascade after a camera move:
  **386 batches / 105,284 triangles**, 1 blended and 49 culled casters skipped. Shadow maps are cached, so the
  counters describe the last capture rather than the last frame. Use them to decide whether coarse shadow
  geometry or an extra caster cut is worth it.
  A related experiment — merging contiguous opaque static shadow batches per cell into single draw calls — was tried
  and reverted: on the density-24 fixture it halved frame pacing (P50 33 ms vs 16.7 ms) despite fewer draw calls, even
  with per-batch culling preserved. The per-batch shadow path stays until the GPU-side cause is understood.

## 3. Quality tiers for the weak machine

The viewer ships per-GPU presets (`llfeaturemanager.cpp:257–748`, `featuretable.txt:107–384`). We run every feature
at full quality all the time.

- [x] **Graphics presets: Low, Medium, High, Ultra (H, frame on the work PC).** Auto-pick from the `GL_RENDERER` string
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
  distance, batch radius and decode dimension. Live check at Moose Beach: switching High → Ultra
  via the diagnostics action activated the 256 m preset (static rebuild 342 ms over 2,319 objects), `frameLoop.qualityLevel`
  reported 3, frame P50 stayed 16.8 ms, and the viewport screenshot was unchanged; the saved tier was restored to High
  afterwards. The 2048 px decode cap applies to textures decoded after the switch (mapping unit-tested). Shadow, spot and
  reflection-probe render targets are now tier-aware as well: Ultra doubles them to a 4096×2048 directional atlas,
  2048×2048 spot/point atlas (512 px point faces) and 256 px probe cubes, while Low/Balanced/High keep 2048×1024,
  1024×1024 (256 px faces) and 128 px beyond what each tier enables. The recreation is deferred to the render thread
  (`ApplyPendingQualityTargetSizes`) because the property-changed callback runs without the GL context current, and it
  runs only when a size actually changes. `renderer.qualityResources` in `/status` reports the active sizes and the
  shadow/spot/probe readiness flags; `QualityPresetTests` pins the per-tier sizes (555 Avalonia tests pass). Live Sandbox
  Island check: quality 2 reported 1024/512/128 with all three ready, quality 3 recreated to 2048/1024/256 with all
  ready and no renderer warnings in `/events`, the Ultra screenshot was intact, and quality 2 restored the High sizes.
  VRAM detection landed 2026-12-11: GLES exposes no total, so `GraphicsMemoryQuery` asks DXGI
  (`CreateDXGIFactory1` → `IDXGIFactory1.EnumAdapters1` → `IDXGIAdapter1.GetDesc1`, vtable interop with no packages)
  for the same adapter descriptors the official Windows viewer logs (`llwindowwin32.cpp:5599-5716`), matches the
  adapter named inside the `ANGLE (vendor, description, ...)` GL_RENDERER string, and estimates the budget with the
  official Intel rule (25% of physical memory via `GlobalMemoryStatusEx`, 2048 MB fallback; other adapters use
  dedicated memory). `SelectAutoQuality` takes the budget and drops a discrete NVIDIA/AMD part below 2 GB to Balanced,
  mirroring the official `VRAMLT2GB` feature mask (`llfeaturemanager.cpp:865-868`). `/status`
  `renderer.qualityResources` reports `gpuAdapter`, `gpuVendorId`, `vramDedicatedMb`, `vramSharedMb`, `vramBudgetMb`,
  `physicalMemoryMb` and a `vramQuery` result string so a host with no information is diagnosable (the query can never
  throw into GL init). Live on this machine: Intel(R) Iris(R) Xe Graphics, vendor 0x8086, 128 MB dedicated / 8,046 MB
  shared / 16,092 MB physical → 4,023 MB budget, `ok (matched GL_RENDERER)`, tier Balanced. `AutoQualityTests` covers
  the name mapping, the sub-2 GB demotion, the Intel 25% cap and its 2048 MB fallback, and the discrete dedicated-memory
  rule; 644 Avalonia tests and all five render-regression views pass (default 0.023, water 0.021, mask 0.023, hud 0.023,
  reflection 0.003, 0.0000 changed).*
- [x] **Shader permutations instead of one uber-shader (H, frame) — investigated and scoped 2026-12-11.** The main
  fragment shader branches at runtime over up to 8 point lights, several 3×3 PCF shadow loops (cascade, spot,
  point, mirror), probes and PBR. *Findings: the expensive blocks are already gated by `uLightCount`/`uSpotCount`/
  shadow-enable uniforms, so with two lights only the two `localLight` calls execute — unused slots cost
  instruction-cache/register space, not per-pixel work, because the branches are uniform and coherent. Measured
  in the plain fixture (1,090 triangles, frozen time, 5 s per tier): average render 1.54 / 1.78 / 2.07 / 2.06 ms
  for Low/Balanced/High/Ultra, scene stage 1.09 / 1.17 / 1.21 / 1.20 ms, post 0 / 0.11 / 0.13 / 0.12 ms, P50
  16.7 ms (vsync) at every tier. The per-tier delta is dominated by post-processing/FXAA targets, not shader
  code. A real `#define` permutation system also needs a relink path: the main program and all of its cached
  uniform locations are built together in `InitializeResources` (WorldViewport.cs:4902-5073), so a runtime
  variant requires factoring that block out and re-fetching every location; the one-shot teardown
  (`OnOpenGlDeinit`) deletes VAOs/buffers/textures and is not a viable relink. Given the measured headroom on
  this hardware (Ultra at 60 FPS in the fixture) and the absence of a weak-GPU target, the permutation system is
  not justified yet; revisit together with the blocked weak-GPU checks, or after a dense-region benchmark shows
  shader-bound frames. If implemented, the cheapest first step is a 2-light variant for the Low tier with the
  relink refactor above.*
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
- [x] **Progressive textures with HTTP Range requests (H, load).** Request the first discard levels' bytes first, show a
  low-resolution version, and refine only for large or near faces (`lltexturefetch.cpp:1388–1483`). Today whole
  assets are fetched (`InventoryClient.cs` ~651–695).
  *Progress: reduced-resolution decoding is in (`J2KDecoderConfiguration.ResolutionLevel` chosen from the COD marker),
  so a partial codestream can be shown at its available resolution. The HTTP Range fetch/refinement loop itself is
  still open; assets are downloaded whole.*
  **Feasibility verified (2026-12-11):** the production CDN honors byte ranges (206 with `Content-Range` for prefix
  and middle requests; a request beyond EOF returns the whole asset with 200, which the official viewer also guards
  against). CoreJ2K 2.4.2.112 decodes J2K prefixes: the 512×512 plywood asset decodes 128×128 from 400–600 bytes
  (mean Δ 3.4–2.8/255 vs full), 16 KB (Δ 0.6) and 64 KB (exact); header-only fails cleanly. Official progressive
  loading is prefix decode plus re-decode as bytes arrive (`llimagej2c.cpp:307-348`). The full plan — checkpoint
  sizes, `Content-Range` parsing, 200 fallback, touch points, offline tests and risks — is in
  `docs/progressive-textures-design.md`.
  **Groundwork landed (2026-12-11):** `GridHttp.SendAsync` captures the raw `Content-Range`, `CapabilityResponse`
  exposes `ContentRange`, and `ViewerAssetRange` parses `Offset`/`Length`/`TotalLength` plus `Complete`/`EndExclusive`,
  tolerating scrubbed 206s and 200 whole-asset answers. `TextureImageService.DecodeTextureToRgbaPrefix` is the strict
  prefix decoder (no full-resolution retry; null for an unusable prefix, exact for a complete codestream).
  `ViewerAssetRangeTests` and `TextureImageTests` cover these (1,162 core + 518 Avalonia tests pass). The progressive
  **preview path** is now implemented behind `LIBFOPSLOP_PROGRESSIVE_TEXTURES=1`
  (`WorldTextureAssetService.DownloadProgressivePreviewAsync`): demand-capped dimensions fetch an 8/32/64 KB prefix
  (128/256/512 px), strict-decode it and return it; a 200, undecodable prefix or transport failure falls back to the
  whole asset. A forced-mode live run with a fresh cache (`...=2`, all surfaces) served **52/52 previews with 0
  fallbacks**, and a forced-daylight capture looked visually consistent; `/status.loadTimeline` exposes
  `progressivePreviews`/`progressiveFallbacks`. It stays opt-in until a busy-region quality check at demand-capped
  dimensions; the refine loop below now covers the background full-asset upgrade.
  **Refine loop landed (2026-12-11):** a completed preview is marked on its cache entry, and `UpdateDemand` now
  schedules one whole-asset refinement for previews in demand buckets 0–1 (`ShouldRefinePreview`; distant/tiny
  buckets keep their compact preview). The refinement forces the normal full-download delegate at the demand
  dimension even when it equals the preview's requested dimension (a prefix can be soft at that size), publishes the
  replacement through the existing `TextureUpgraded` path and is counted as `progressiveRefinements`. The preview
  path now checks the decoded disk cache at the tier cap first, so a warm full asset is never replaced by a prefix;
  `RequestedDimension` also takes the asset's actual size so a warm cap-sized hit cannot be downgraded by a later
  demand refresh. 535 Avalonia tests pass (`ShouldRefinePreview` cases). Live forced-mode verification with a cold
  decoded cache (`...=2`, Sandbox Island): **352 previews, 6 fallbacks (all HTTP 403 unavailable assets), 25
  refinements**, textures settled to 0 pending, and the scene rendered correctly; the forced cold load pushed the
  settled p50 to 16.8 ms and p95 to 33.8 ms with texture churn, so the default opt-in path still needs the busy-region
  check before it becomes the default.
  **Default enabled (2026-12-11):** the demand-capped preview path is now on by default after the busy-region check.
  `LIBFOPSLOP_PROGRESSIVE_TEXTURES=0` (or `false`/`off`) opts out; `=2` still forces previews for full-detail
  surfaces as a diagnostics mode, and `WorldTextureDemandTests` pins the selector (564 Avalonia tests pass). Live
  Moose Beach at 65/64/23 with the default (no environment variable): **85 previews, 0 fallbacks, 3 background
  refinements**, textures pending settled to 0, 0 renderer warnings in `/events`, in an ~1,800-object region; yaw
  captures showed sharp boardwalk, building, sign and avatar textures with no visible preview blockiness. The same
  session in opt-in `=1` mode produced 57 previews, 0 fallbacks, 4 refinements and crisp captures in three yaw
  directions. A baseline whole-asset session at the same spot differed mainly in the known bistable compositor
  cadence (settled p50 33.3 ms vs 17.6 ms with similar render CPU), not in texture quality.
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
  expose the map size and queue movement in `/status`. Last-frame drawn accounting landed 2026-12-11: the
  viewport records the maximum projected radius (batch bounding radius / distance) for every texture on batches
  actually submitted, publishes an immutable snapshot once a second, and `MainViewModel.DrawnTextureRadiiProvider`
  (wired by `MainWindow` from `WorldViewport.CaptureDrawnTextureProjectedRadii`) uses that drawn size for the
  per-face priority when present, falling back to the object estimate for undrawn/off-screen faces; HUD faces keep
  their boost. Live Sandbox Island: `loadTimeline.textureDemand` **262** with `textureDemandDrawn` **63**, buckets
  near 44 / large 20 / medium 21 / small 139 / off-screen 35, 177 downgrades, pending 0. Faces within a merged
  batch still share that batch's bounding radius; per-triangle face area remains the approximation.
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
- [x] **Draw-call breakdown diagnostics (L, audit).** `renderer.meshBuilds.drawStats` reports the last main-view
  pass by kind (static/cell, self avatar, remote avatar, flexible) with drawn batches and triangles, opaque versus
  transparent totals, and draw calls using normal maps, PBR materials, emissive maps, glow, bump, fullbright or
  terrain swatches. Live Shermerville rear view: 139 static batches / 88,094 triangles + 10 avatar batches /
  36,874 triangles = 149 draw calls; 104 opaque / 118,667 triangles versus **45 transparent / 6,301 triangles**
  (30% of calls for 5% of triangles), 6 normal-mapped, 1 glow, 1 fullbright and 1 terrain batch, no PBR or bump in
  this region. The transparent split is 43 **static** batches drawing only **674 triangles** (~16 each) plus 2
  avatar batches drawing 5,627 triangles. The 45 static faces share one texture, but `BuildBatchSet` deliberately
  keeps every blend slot separate so each keeps its own sort key for the back-to-front pass, matching the official
  alpha pass's per-face draw infos; merging them would trade ordering for a few dozen near-empty calls and is not a
  simple win. This is the measurement the shader-permutation and instancing items should use.
  The status line's FPS now uses `WorldFrameTimer.MeanIntervalMilliseconds` (the same 600-frame window as
  `frameTiming`) instead of a one-second rendered-frame delta; the old value could read 42–47 FPS while the measured
  mean interval was a steady 16.7 ms, which made transient hitches look like a sustained regression. A fresh
  Shermerville sample after the change reported 60 FPS with 600/600 frames at P95 16.98 ms and 0 hitches.
- [x] **Material uniform buffers (M, frame), investigated 2026-12-11 — not worth implementing.** Per-batch uniforms
  already go through a slot cache that suppresses unchanged values between consecutive batches, and a new submission
  counter measures exactly what reaches the driver. Density-24 fixture with unique textures and 4 remote avatars
  (146 static + 1 flexible + 4 remote batches): **399–403 material-uniform calls against 5,451–5,603 cache skips**
  (~2.7 calls per batch, out of ~40 slots touched) and **295 texture binds against 460–480 skips** (~2 per batch).
  Scene CPU was 3.5–3.9 ms for ~150 batches, so the remaining per-batch cost is draw submission/state, not uniform
  volume; a UBO would replace those ~2.7 calls with a buffer upload and binding, which is not a win. The counters are
  exposed as `drawStats.materialUniformCalls`/`materialUniformSkips` and `textureBindCalls`/`textureBindSkips` so a
  future batch/instancing change can verify its effect. Also added a cached `uSkinEnabled` value per program (one
  uniform per skinned state instead of one per static batch), with the cache reset when the program's locations load.
  The density-24 + 4-avatar screenshot confirmed skinned batches still render.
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
  **Allocation attribution (2026-12-11).** The new measurement window split the settled Shermerville process rate
  (6.09 MB/s over a 7 s idle window) into: GL render callback **~1.0 KB/frame (~61 KB/s)**, `FrameUpdating`
  **232 B/frame (~14 KB/s)**, and the 30 Hz avatar animation tick **~204 KB per 33 ms tick (~6.1 MB/s)** — the last
  is essentially the whole process figure. A second pass added per-timer `GetAllocatedBytesForCurrentThread`
  counters (`worldTickAllocatedBytes`, `lodScanAllocatedBytes`, `radarTickAllocatedBytes`): a settled 10 s window
  measured world tick 24 KB/s, LOD scan 0, radar 82 KB/s, avatar tick 6.1 MB/s, total process 7.29 MB/s with
  **0 hitches, P50 16.7 ms, P95 17.07 ms** — the timers account for the steady-state figure. The tick allocates the
  pose, body-palette and per-attachment skin arrays that the published `WorldAvatarSkinFrame` hands to background
  overlay builds; those snapshots are retained across ticks, so the arrays cannot be pooled without a race.
  `timers.animationTickAllocatedBytes` exposes the per-tick figure for future work (double-buffering only becomes
  safe if overlay builds are proven to hold at most one tick's frame). The render and update halves are now
  allocation-clean at steady state. During region streaming the process rate rises to 13–19 MB/s from object/mesh/
  texture churn regardless of posing; those windows are exactly the ones with 30 Hz hitches, and each hitch is now
  recorded as a `frame-hitch` `/events` entry with the GC/upload deltas since the previous one, so churn hitches can
  **Per-avatar frame reuse (2026-12-11).** The per-avatar `AvatarAttachmentFrame` dictionaries (attachment
  transforms, local transforms and rigged-mesh skins) were allocated fresh every tick and immediately replaced
  in `_avatarAttachmentFrames`, so the previous frame's three dictionaries became garbage 30 times a second per
  avatar. The pose path now clears and refills the avatar's existing frame and stores it back; those dictionaries
  only feed the fresh per-tick published dictionaries through `MergeAvatarAttachmentFrame` (the renderer never
  sees them), so this is race-free and removes three dictionary allocations per avatar per tick. Live after the
  change: `animationTickAllocatedBytes` **197,824 B** with the self avatar wearing 16 objects; the earlier 204 KB
  figure was measured with four avatars, so the two are not a like-for-like delta — the structural saving is
  three dictionaries per avatar per tick.
  **Cached joint overrides (2026-12-11).** `CollectAvatarJointOverrides` rebuilt the avatar's
  `SecondLifeJointOverrides` (a skeleton-length position array, a scale-lock array and an
  attachment-point dictionary) every tick even though it depends only on the worn rigged meshes' skins
  and the static skeleton definition. The tick now hashes those inputs (asset id + skin reference, FNV-1a)
  and reuses the previous override instance when the signature is unchanged; the signature is dropped for
  inactive avatars with the override. Same live scene (self, 16 worn objects, the only avatar):
  `animationTickAllocatedBytes` **197,824 → 187,616 B** and `animationAvatarMs` 3–4 → 2–3 ms, a
  measured ~10 KB/tick saving for this avatar. The remaining tick allocation is the pose, body-palette
  and per-attachment skin arrays the published frame retains, which cannot be pooled without a race.
  be separated from steady-state rendering. A representative steady-state hitch record: 33.3 ms interval,
  render 4.6 ms (scene 3.7), upload 0.3 ms, gen0 4 since the previous record, no gen1/gen2, 20.3 MB allocated,
  149 visible batches, animation-frame latency 20 ms; runtime GC pause is 0.27% of wall time. The render work is not
  what misses the deadline — the avalonia compositor's request-to-callback latency sits above one vsync and the
  young-generation nibbles occasionally push a frame over it. With posing paused the process still allocates
  14–19 MB/s during region streaming, so the 33 ms frames in those windows are object/mesh/texture churn, not the
  avatar tick.
- [x] **Load-time allocation attribution (2026-12-11).** `loadTimeline.textureDecodeAllocatedBytes` reports
  worker-thread bytes for JPEG2000 decode + downsample + mip generation + BC compression, and
  `meshBuilds.staticBuildAllocatedBytes`/`avatarBuildAllocatedBytes`/`remoteAvatarBuildAllocatedBytes`/
  `flexibleBuildAllocatedBytes` are cumulative per build kind (the `last*AllocBytes` fields only described one
  build). Live Sandbox Island 60 s sample: process window **9.29 GB**, of which texture decode **5.17 GB (55.6%)**
  across 444 decoded textures (≈11.6 MB per decode including decoder intermediates) and geometry builds
  **2.56 GB (27.6%)** — remote avatar overlay 1.84 GB (48 builds ≈ 39 MB each), self avatar 0.36 GB, flexible
  0.21 GB, static 0.16 GB. P50 16.68 ms during the sample. The remote overlay still merges/packs the whole included
  crowd per paced build, and the decode figure is transient decoder/mip/BC buffers; those two paths are the next
  allocation targets.
  **Decode stage split (2026-12-11):** `textureDecodeImageAllocatedBytes`/`textureMipAllocatedBytes`/
  `textureCompressAllocatedBytes` and `texturePreviewDecodeAllocatedBytes`/`textureFullDecodeAllocatedBytes` split the
  decode figure. A live 45 s sample attributed **4.35 GB of 4.44 GB (98%) to the image decode itself**, 0.06 GB to
  mip generation and 0.03 GB to BC compression; **3.47 GB came from progressive previews** (292 of them) and only
  0.57 GB from full decodes. An offline test shows why: a 512² codestream decoded at 128 px allocates 4.9 MB versus
  4.6 MB for a capped full decode — CoreJ2K's reduced `ResolutionLevel` shrinks the output bitmap but allocates
  near-full-size working buffers, so previews cost about one full decode each. They remain a bandwidth/latency win
  (most previews were 128 px from 8 KB prefixes), but are not an allocation saving. The refine-aware small-asset
  gate (≤48 KB assets that the demand pass will refine anyway skip the preview and download whole, saving one decode;
  non-refined small assets keep their preview because it avoids the whole download for the same single decode) is
  covered by `ProgressiveRangeDecisionsSkipPreviewsForSmallOrCompleteAssets`; live samples showed 0–48 skips
  depending on which assets were present. `PrefixDecodeHonorsTheDimensionCap` pins the reduced decode output.
  592 Avalonia tests pass.
- [x] **Particles: persistent streaming buffer (partial).** The per-frame particle vertex staging array is reused and
  only the used byte range is uploaded. The simulator's batch/grouping arrays are still rebuilt each frame.
  *Particle capture now reuses its groups, sorted key list, batch list and per-key vertex buffers as well.*
  **Offline attribution 2026-12-11** (`LIBFOPSLOP_WORLD_FIXTURE_PARTICLES=N` sustains ≈N live particles from the
  fixture emitter): at ~2,200 particles the `frameLoop.particle*` split measured the simulator at **0.5–1.9 ms**,
  `particleCaptureMilliseconds` (CaptureBatches grouping/sort/particle-to-draw conversion) at **2.1–6.1 ms**,
  `particleStagingMilliseconds` (float staging) at **0.46–0.9 ms** and `particleSubmitMilliseconds` (buffer
  update + attributes + draw) at **0.28–0.5 ms** — so the per-particle draw conversion, not the GPU upload, is
  the hot spot. The per-group back-to-front sort now sorts int indices with a cached comparison instead of
  moving 144-byte `ParticleDraw` structs, and non-ribbon particles skip the ribbon parent transforms and the
  per-particle emitter dictionary lookup entirely. A compact 12-float vertex layout showed no gain and was
  reverted; the dynamic particle vertex buffer is persistent (`glBufferSubData` at capacity) instead of
  `glBufferData` per frame. Later runs on the same build showed 2–3× worse absolute numbers across every
  sub-stage, including unchanged code — the background machine drifts too much for A/B absolute timing, so
  treat only the split as reliable. Next: remove or compact the `ParticleDraw` staging (e.g., pre-size a single
  struct-of-arrays buffer) if a quieter measurement confirms capture dominance.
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
  **Included-avatar gating (2026-12-11):** `AvatarFragmentCache` now records the avatar ids each build
  actually included (`TryGet`/`Store`), and the viewport snapshots their per-avatar revisions plus the scene
  avatar count after a successful remote build. When the global avatar geometry version moves only because an
  avatar outside the overlay (proxy/impostor tier or beyond the nearest-N cap) changed, the merge/pack is
  skipped instead of producing an identical mesh; a change to an included avatar, an avatar-count change, a
  camera move or a self-avatar change still rebuilds. `FragmentCacheReportsOnlyAvatarsTheBuildIncluded` and the
  included-id assertions in `RemoteAvatarFragmentsAreReusedUntilTheirOwnRevisionChanges` cover it (586 Avalonia
  tests). Live Sandbox 60 s sample after the change: 44 remote builds / 1.75 GB; avatar counts vary per run, so
  treat that as directional — the gating removes builds whose output would be byte-for-byte identical.
- [x] **Avatar geometry revision causes and equal-material re-application (2026-12-11).** `scene.updates` now breaks
  `AvatarVersionChanges` down by cause (`AvatarVersionChangesFromUpdates/Removals/Geometry/Materials/Bulk`). A live
  Sandbox Island 60 s sample reported 16,445 avatar-version changes, of which **14,945 were from materials**, 1,036
  from object updates and 463 from geometry — so repeated material application, not streaming geometry, was driving
  overlay rebuild churn. `WorldScene.ApplyFaceMaterials` now returns false when the incoming list already equals the
  stored list by value (repeated cached legacy/PBR material resolutions were re-applying equal materials and bumping
  the static revision or every attachment owner's revision). Same-window result: avatar-version changes **16,445 →
  2,503**, material-caused 14,945 → 1,006, static `RevisionFromFaceMaterials` **2,609 → 60**, process allocation 184.7
  → 169.9 MB/s, P50 16.67 → 16.73 ms. Overlay build counts barely moved because the cost-scaled rebuild interval
  already throttled them; the remaining version changes are real object updates and geometry arrivals.
  `WorldSceneTests.ApplyingEqualFaceMaterialsIsANoOp` covers the static and attachment paths (585 Avalonia tests).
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
- [x] **Avatar impostors and complexity limits (M, crowds).** Port `RenderAvatarMaxNonImpostors` (default 12, see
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
  **Design memo (2026-12-11):** `docs/avatar-impostors-design.md` covers the official impostor pipeline and update
  cadence (`pipeline.cpp:10798-11160`, `lldrawpoolavatar.cpp:745-790`), a `WorldAvatarLodSelector` with ±2-rank
  hysteresis and quality-tier full caps, a phase-1 bake that draws the existing remote-overlay VAO into a small FBO
  and a camera-facing billboard, picking/shadow/probe treatment, a synthetic crowd fixture
  (`LIBFOPSLOP_WORLD_FIXTURE_AVATARS=N`), the test list, memory estimates and risks — use it as the implementation
  starting point.
  **Selection layer landed (2026-12-11):** `WorldAvatarLodSelector` is now the single tested split used by the
  overlay and proxy builders (nearest-N full, the rest proxy, within draw distance + 32 m, self always excluded).
  The 16-avatar fixture crowd still yields 12 full overlays + 4 proxies, and `WorldAvatarLodSelectorTests` covers
  caps, range, self exclusion and stability (522 Avalonia tests). The animation tick still applies its own cap;
  folding it in belongs with the impostor tier, as does the phase-1 FBO bake and billboard draw.
  **Bake pipeline landed (2026-12-11):** `GET /impostor` renders the self avatar overlay into a 256×256 FBO with the
  world program, avatar VAO and self skin palette, reads it back and returns a transparent PNG; validated live
  without affecting pacing. `?id=` now bakes a remote-overlay avatar by filtering its batches to the avatar's skin
  root and framing its presented root, so the offline fixture can exercise the real path.
  **Billboard tier landed (2026-12-11):** the `impostors` input action switches the farthest `limit` (default 4)
  remote avatars beyond `minimumDistance` (default 18 m) to a per-avatar 256² bake drawn as a camera-facing card.
  `UpdateImpostorBakes` bakes at most one candidate per frame into a pool (cap 8, rebake 2 s), and
  `IsImpostorBatch` hides an avatar's full remote batches only once its bake exists, so there is no hole at the
  transition. The bake FOV floor dropped to 0.01 rad so distant avatars fill the target, and the bake/card share a
  3 m window centred 0.1 m above the overlay root (the root is the pelvis). The fixture crowd verified 12 → 8
  remote batches (144 → 96 tris) with 4 cards, 0.1 ms bakes, no missing avatars between on/off, and the distance
  gate returning all 12 batches when raised; 525 Avalonia tests pass. Shadow passes now skip card avatars
  (`IsImpostorShadowBatch`, main-camera distance gate) for official parity, and the main-pass skip is gated on
  `mainView` so mirrors/probe captures keep drawing full avatars instead of hiding them without a card. Avatar-bounds
  framing landed: the overlay records `WorldMesh.AvatarBounds` (bind-pose local Y extent per root) and the bake/card
  use its centre and half-height scaled by the root with an 8% margin, so the card fits the body instead of a fixed
  3 m window; the `?id=` bake shares the framing. Rank hysteresis landed: the active card set is the nearest
  `limit` by distance, and an already-active card survives until it falls two ranks out of the set
  (`ShouldKeepImpostorActive`), so at most `limit` avatars are cards at once even as distances reorder. Baked cards
  for avatars that leave the set stay pooled for reuse but are neither drawn nor hidden. `meshBuilds.impostors.active`
  reports the set; fixture limit 4 kept active=4 through a camera move while the card pool grew to 7.
  Card picking already hits the avatar because the full overlay mesh remains for picking even when its draw is
  skipped; no separate card pick volume is needed. Jelly-doll simplification remains open.
  `cameraPose` was added to place the eye/focus directly for repeatable captures.
  **Automatic tier landed (2026-12-11):** the billboard tier is now on by default (Preferences > World has "Use
  billboard impostors for distant residents", persisted as `WorldAvatarImpostors`, and the viewport's new
  `AvatarImpostors` property applies it immediately through `SetImpostors`). The `impostors` input action still
  overrides limit/distance/state for A/B runs. A card is only created for an avatar that has at least one drawable
  overlay batch, so a bake that runs before the overlay uploads cannot hide full geometry behind a blank card.
  Live Sandbox Island with the default 4/18 m: impostors enabled at startup, 3 cards / 3 active (celestia 26 m,
  Clawz 74 m, Peheroes 84 m), 20 bakes at ~1.5 ms, and the visible remote avatar's 47 batches / 3,020 triangles
  became 0 remote batches + 1 drawn card. A/B captures on/off showed the card at the same silhouette and position
  as the full avatar; disabling through the action returned all remote batches. 556 Avalonia tests pass. The bake
  still renders full geometry; a true jelly-doll simplified bake source remains a possible fidelity/cost refinement,
  not a functional gap.
  **Complexity inspector landed 2026-12-11:** `WorldAvatarComplexityEstimator` computes an ARC-style cost from the
  render scene — triangles × 5 (min 2) with the official multipliers (alpha ×4, invisible ×1.2, glow ×1.5,
  bump ×1.25, shiny ×1.6, flexible ×5, weighted mesh ×1.2), additive particles/light costs, the unique-texture cost
  `256 + 16·(w/128 + h/128)` from decoded dimensions, and a fixed 1600 body-part share. `/avatars?complexity=1`
  exposes it per avatar with the per-attachment breakdown sorted highest first. Live Sandbox Island: self 395k
  (16 worn, 38,794 drawn triangles), Sweets 391k across 454 worn objects, Peanut 173k, Grace 46k, system-avatar
  bots 1600. `WorldAvatarComplexityTests` covers the body/texture terms, multipliers, shared-texture counting and
  shape fallbacks (612 Avalonia tests). **Jelly-doll muting landed 2026-12-11:** Preferences > World now has a
  "Maximum avatar complexity" selector (Unlimited default = the official `RenderAvatarMaxComplexity` 0; 50k/100k/
  150k/250k/500k steps, persisted as `WorldAvatarMaxComplexity`). The view model recomputes the jelly set on the
  world tick (skipped while unlimited or the scene revisions are unchanged, self never muted), tinting each
  over-limit avatar with `WorldAvatarComplexityEstimator.MutedColor` — the official UUID-derived
  red→magenta→blue→cyan→green→yellow→red spectrum, normalized and toned to 0.28
  (`calcMutedAVColor`, llvoavatar.cpp:12115-12171). `WorldAvatarOverlayBuilder` hides every worn attachment for
  jelly avatars and draws the system body as a single flat, fullbright material; the dynamic prim build hides
  their flexible/glTF-animated attachments too, and the fragment cache / remote-overlay rebuild gate fold in a
  jelly revision so the change applies within one rebuild. The `avatarComplexity` input action sets the limit
  (`limit`), and `/status` reports `renderer.avatarComplexityLimit`/`jellyAvatars`, with `jelly` on each `/avatars`
  row. Live Sandbox Island: at unlimited four avatars kept their outfits; at limit 50,000 four avatars
  (`jellyAvatars: 4`) rendered as flat blue/green bodies with no hair or clothing, distinct per UUID, while the
  self avatar and cheap residents stayed normal. `JellyAvatarsHideAttachmentsAndDrawAFlatBody`,
  `MutedColorUsesTheOfficialSpectrumAndTone` and `CollectWornByAvatarGroupsAttachmentsUnderTheirRoot` cover the
  path; 615 Avalonia tests pass. **Correction 2026-12-11:** the colourised spectrum above is only the
  `#ifdef COLORIZE_JELLYDOLLS` build, which the released source does not define; the official jelly colour is
  `LLColor4::grey4` (0.3,0.3,0.3). Jelly dolls now default to grey, the spectrum is an opt-in Preferences
  checkbox / `jellyColorize` action, and the per-resident `LLRenderMuteList` visual-mute setting (Always
  render / Never render, right-click avatar menu) is implemented with the official `getOverallAppearance`
  priority. See renderer-todo; 624 Avalonia tests pass.
- [x] **Animation level of detail (L–M), closed 2026-12-11.** Joint LOD by pixel area (`llavatarjoint.cpp:170–194`).
  Extend the existing distance stride (up to 8 ticks) with visibility: off-screen avatars are not posed.
  *Progress: peers beyond 12 m outside a 60° half-angle view cone reuse their previous pose (roots still move every
  frame) instead of rebuilding skeleton poses and attachment palettes. A source re-read shows the official
  `LLAvatarJoint::updateLOD` toggles **joint mesh parts** (`LLAvatarJointMesh`) by projected pixel area; it does not
  skip skeleton joints in the animation blend. Our avatar body is one merged GPU-skinned mesh per avatar and has no
  per-joint mesh parts, so the mechanism does not map. Its effective equivalent is already in the draw path: every
  static, self-avatar, remote-avatar and flexible batch is culled at `SelectQualityMinimumPixelRadius` before a draw
  call, and the nearest-12 overlay/proxy split plus the automatic impostor tier bound how many avatars are posed and
  drawn at all. Nothing further to port here.*

## 7. Threading and UI

- [x] **Apply object updates off the UI thread, with a per-frame budget (M, load).** The login object flood and the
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
  still applied on the UI thread; moving the scene apply itself to a worker remains open.
  **Per-update attribution + asset-queue fast path (2026-12-11):** `HandleRenderObjectChanged` now times and
  measures allocations for three phases (material decode incl. `ToRenderObject`, scene `IsMotionOnlyUpdate` +
  `AddOrUpdate`, and `QueueRenderAssets`) and accumulates them into `/status` `renderer.timers.objectUpdates`,
  `objectDecodeMs`/`objectDecodeAllocatedBytes`, `objectApplyMs`/`objectApplyAllocatedBytes` and
  `objectAssetQueueMs`/`objectAssetQueueAllocatedBytes` (averages per update since the last
  `resetPerformance`, which now also clears the object window). Live Sandbox Island (65 objects, 1 avatar):
  decode 0.008 ms / 392 B, scene apply 0.022 ms / 2.2 KB, and the asset queue — the phase that dominated the
  first measurement at 48–103 KB/update during region entry — settles to **0.015–0.024 ms / 776 B/update**.
  `QueueRenderTextures` was rewritten to walk the six material slots with a reusable `HashSet<Guid>` (no
  `SelectMany`/`Where`/`Distinct` six-Guid array per material) and to skip textures `WorldScene.TryGetTexture`
  already holds; previously every object update started an async download task for each referenced texture
  even when the content-addressed texture was already applied. The decode reuse from the earlier round keeps
  the decode phase at 392 B/update. Still open: the scene apply itself off the UI thread and the remaining
  per-update async material-fetch tasks (PBR/legacy material ids are re-requested per update; the services
  answer from cache, but the async state machines allocate).
  **Burst attribution + material-queue dedupe (2026-12-11):** the average hid per-update bursts, so the window
  now records the single largest asset-queue update with its object (`objectAssetQueueMaxMs`,
  `objectAssetQueueMaxAllocatedBytes`, `objectAssetQueueMaxObjectId`, `objectAssetQueueMaxLocalId`,
  `objectAssetQueueMaxShape`, `objectAssetQueueMaxFaces`). Live, the burst was a 45-face Box at
  ~818 KB / 1–2.6 ms per update: `QueueRenderAssets` started a cached PBR fetch for every face and, worse, a
  legacy-material fetch for every face because that loop had no dedupe. Cached PBR documents are already
  applied synchronously during `ToRenderObject` decode (`WorldPbrMaterialAssetService.GetCached` at the
  `RenderMaterial` assignment), so the queue loop now skips them, and the legacy loop dedupes material ids per
  update with the reused scratch set. Result: the 45-face update's max asset-queue allocation fell
  **818,080 → 144,584 B** (the remainder is its once-only new-texture queue) and steady-state windows report a
  flat **576 B / 0.016–0.02 ms per update**, with max `shape=Box faces=1`.
  **Closure (2026-12-11):** the per-frame-budget half of this item is implemented (per-object coalescing plus the
  8 ms soft flush budget), and the measured UI cost of applying an update is now decode 0.008 ms/392 B, scene
  apply 0.022 ms/2.2 KB, and asset queue 576 B/0.016–0.02 ms steady state. Moving the scene apply itself to a
  worker would have to preserve ordering with the asset queue (QueueRenderGeometry and HasAvatarAncestor read
  the just-applied object) and move camera-pose access off the dispatcher, for a saving below the measured
  per-update cost; the item is closed with the budget in place. The attribution survives as a regression
  guard (`objectUpdates`, the phase averages and the largest-update record in `/status`).*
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
- [x] **Background throttling for the avatar pose tick (M, background CPU/allocation).** The 30 Hz pose tick ran even
  when the World tab was hidden or the window was inactive, although nothing consumed the skin frame. `MainWindow`
  now keeps two view-model flags in sync: `IsWorldViewVisible` (center-tab selection) and `IsViewerWindowActive`
  (`Activated`/`Deactivated`). The tick returns immediately while the World tab is hidden, and while the window is
  inactive it runs at most every 200 ms (matching the 4 FPS background presentation). Live at Shermerville: with the
  Chat tab selected the process allocation window fell from **6.05 MB/s to 0.19 MB/s**, the per-tick allocation from
  **204 KB to 0**, and gen0 collections from 7 to 0 over 7 s; switching back to World resumed the 204 KB tick and the
  fully posed avatar (screenshot `fopslop-resume.png`). The `avatarAnimation` input action pauses/resumes the tick
  without leaving the World tab for pacing A/B tests. A/B result: pausing posing did **not** remove the occasional
  33 ms frames (11 hitches enabled, 30 paused, 29 enabled, 18 foregrounded across identical 10 s windows), and the
  render callback stayed at 2.5 ms, so the residual ~3% missed vsyncs are UI-thread/compositor perturbations or
  external load, not pose or GC cost. See the allocation attribution in section 5.
- [x] **Bistable compositor cadence diagnosis (M, frame pacing).** `GET /frames` now returns the last 240 rendered
  frames in order (interval, render/scene/upload ms and the gen0 count at each frame). At Shermerville it showed the
  loop alternating between long runs of 16.7 ms and long runs of 33.3 ms, with an occasional ~13 ms catch-up frame
  flipping the phase. In the locked state `frameLoop.animationFrameLatencyMilliseconds` equals the interval at
  **33.2 ms**, the callback itself runs in 0.06 ms, `FrameUpdating` in 0.05 ms, the render callback in 2.5–3.2 ms
  and the scene stage in 2–3 ms with no gen1/gen2 collections — the renderer is idle waiting for Avalonia's
  compositor. GPU stages measured briefly with `gpuTiming` were scene 6.5 / sky 0.7 / post 0.68 ms, the viewer's
  D3D 3D-engine utilization was ~55–64% at 30 FPS and DWM used ~10%, so raw GPU throughput is not the limit.
  A/B results over 10–12 s windows: frame caps of 57/58 made it worse (target interval longer than vsync), 59/60
  sometimes gave 240/240 clean frames but were not reliably better than unlimited; Low/Balanced/High interleaved
  windows were dominated by run-to-run variance. The new `renderPump` action (a 16 ms dispatcher timer that
  invalidates the viewport) produced 0/23/11 slow frames across three on-windows versus 37/30/0 with it off, at a
  steadier ~17.4 ms average — it can suppress the 33 ms stretches but is not a guaranteed fix, so it stays opt-in.
  Root cause is Avalonia's 16 ms animation timer beating against a 16.67 ms vsync; a missed compositor commit
  persists as a phase lock until the timer catches up. The official viewer avoids this with its own swap loop.
  A live test locked at 33.3 ms (32 FPS status, render 2.95 ms) returned to 59 FPS / P50 16.68 / loop interval
  16.65 within 8 s of manually enabling the pump and stayed at 58 FPS after releasing it. An adaptive
  engage/release version was tried and withdrawn: `frame-pacing` events showed it engaging, releasing after 30
  healthy callbacks, and re-engaging 0.3 s later as the compositor relocked, producing oscillation rather than a
  stable cadence. The pump therefore stays a manual A/B probe (`frameLoop.renderPumpEnabled` reports the state).
  **Interval sweep (2026-12-11, dense fixture, 1,164 objects, render 3.7–4.1 ms, scene ~1.9 ms):** the pump
  interval is now configurable (`renderPump` takes `milliseconds`, 1–33, default 16; `frameLoop.renderPumpIntervalMs`).
  Off/16/12/8/4 ms runs on the same locked view gave p50 32.95/32.39/33.22/33.28/17.04 ms; a repeat of off/4 ms gave
  p50 33.1/32.98 then **16.83** off and 32.08 at 4 ms, i.e. the state flips on its own and the first 4 ms win did not
  reproduce. 8/12 ms even raised the slow-frame share to 77%/68%. Conclusion: the cadence lock is independent of pump
  interval; do not change the default, and treat p50 17 vs 33 as the two compositor states rather than a render
  regression. `tools/benchmark-world-fixture.ps1` now takes `-RenderPump -RenderPumpIntervalMs`, emits
  `frameTimeline` (240-frame p50/mean, fast <18 ms %, slow >20 ms %, render mean) and includes `frameLoop`, so a
  benchmark cannot silently report one cadence state as if it were the whole run.
  Tools: `GET /frames`, the `frame-hitch` events, `frameCap` and `renderPump` input actions.


## 8. Network and object-update ingestion (audit 2026-12-15)

Found by a read-only audit of the protocol layer; items 1–4 were re-checked against the code. Nothing here has
been measured yet. Measure with a crowded-region load (object count, settle time) and per-packet allocation
before and after each fix.

- [x] **Each object-update packet is fully decoded three times.** Impact **H**. *Done 2026-12-15:*
  `ObjectUpdateRows.Decode` runs once per ObjectUpdate/ObjectUpdateCompressed/ImprovedTerseObjectUpdate (main and
  neighbour circuits), outside `ObjectController._gate`, and the same row arrays go to `ObjectController.Observe`,
  `SceneTracker.Observe` and `ObserveAttachmentObjects` (optional parameter; callers without rows still decode).
  `ObjectUpdateRowsShareOneDecodeAndFallBackForOtherPackets` pins the sharing and fallback. Not done: sharing one
  TextureEntry `byte[]` between `_textureEntries` and the snapshot.
  - `ClientSession` routes `ObjectUpdate`/`ObjectUpdateCompressed` to three readers, and each calls
    `SimMessages.TryReadSceneObjects` itself: `ObjectController.cs:3017`, `SceneEvents.cs:60` and
    `ClientSession.AttachmentAnimations.cs:75`. Terse updates are decoded twice
    (`ObjectController.cs:3150`, `SceneEvents.cs:70`).
  - Every decode copies the TextureEntry, animation and generic-data bytes, creates text/media strings, and
    parses NameValue lists (Dictionary + HashSet + `Split`). The first decode runs inside
    `ObjectController._gate`.
  - Decode once in `HandlePayload`, pass the rows to every observer, decode outside the lock, and share one
    TextureEntry `byte[]` between `_textureEntries` and the snapshot.
- [x] **Material-override lookups copy the whole object table on every update.** Impact **H** (PBR regions).
  *Done 2026-12-15:* `FindObjectIdForLocalId` uses `ObjectController.TryGetObjectByLocalId` (O(1)), and
  `MaterialOverrideState` caches its merged event until `Apply` changes the faces or the object id resolves, so the
  renderer's `ReferenceEquals` skip now hits (pinned with `Assert.Same` in the override session test).
  - `GetMaterialOverride` → `FindObjectIdForLocalId` (`ClientSession.ObjectMaterials.cs:220`) calls
    `Objects.GetObserved()`, a full `ToArray` under the controller lock, then scans it linearly. It is called
    for every object change (`MainViewModel.RenderWorld.cs` ~6752), so a region load becomes O(n²).
  - It also returns a new event instance each time, so the `ReferenceEquals` check in
    `DecodeFaceMaterials` misses and overridden objects re-decode their faces on every terse update.
  - Add `ObjectController.TryGetIdByLocalId` over `_localIds`, and cache the merged override event until
    `Apply` changes it.
- [x] **Removing an object scans every object to find its children.** Impact **H** for avatars leaving with
  hundreds of attachment prims. *Done 2026-12-15:* `ObjectController` keeps `_childIds` by (region, parent local
  id) through a single `SetObject` writer, and `SceneTracker` keeps `_children` the same way, so `Remove`/
  `KillEntity` visit only the linkset. The kill session test now also re-links a prim out of the linkset before the
  root dies. `ForgetAttachmentObject` was left alone (it only scans the agent's own capped attachment table).
  - `ObjectController.Remove` (`:3558`) runs `_objects.Values.Where(parent == removed)` and recurses, so
    one linkset of m prims costs O(m·n). `SceneTracker.KillEntity` (`SceneEvents.cs:215`) and
    `ForgetAttachmentObject` do the same.
  - Keep a `(region, parentLocalId)` child index, as `WorldScene._childIdsByParentLocalId` already does.
- [x] **An environment-variable lookup runs on every packet.** Impact **M**, trivial fix. *Done 2026-12-15:*
  `ClientTraceSwitches` reads the four trace variables once; all 17 call sites use the static fields.
  - `Environment.GetEnvironmentVariable("LIBFOPSLOP_TRACE_PACKETS")` runs per payload
    (`ClientSession.cs:820`) and per neighbour packet (`NeighborRegionLink.cs:323,349`); the avatar
    NameValue trace check runs per full avatar update (`SceneEvents.cs:131`). Each is a P/Invoke plus a string
    allocation on Windows.
  - Read them once into `static readonly bool`s.
- [x] **Event fan-out goes through about 125 subscribers inside the controller lock.** Impact **M/H**.
  *Done 2026-12-15 (partly):* `ClientEventHub` caches the subscribers that accept each concrete event type
  (rebuilt when the subscriber set changes), so an event only invokes matching subscriptions instead of all ~125.
  Ordering and the hub lock are unchanged; the legacy channel stays (it backs the public `ReadAllAsync`).
  `TypedSubscriptionsOnlyReceiveTheirTypesAndFollowSubscribeChanges` pins it. Not done: publishing outside
  `ObjectController._gate` and skipping event construction when nobody subscribes.
  - `ClientEventHub.TryWrite` (`EventSubscription.cs:71`) takes the hub lock, writes the 512-slot legacy
    channel, and calls every subscription's `Publish` for each event.
  - A full update row publishes about three events, all while `ObjectController._gate` is held.
    `WorldObjectChangedEvent` has no viewer subscriber.
  - Use a copy-on-write per-type subscriber table read without the lock, and skip building events that have
    no subscriber. Check whether anything reads the legacy channel.
- [x] **The receive loop waits for each packet to be processed before reading the next.** Impact **M**.
  *Done 2026-12-15:* a 32-datagram `SemaphoreSlim` window replaces the per-datagram `TaskCompletionSource`
  handshake (bounded backpressure, no hops while the window has room). Reading ahead exposed a real promotion
  race that the handshake had hidden: the teleport departure spiral was queued through the inbox, and the send
  loop sent every queued datagram to whatever transport was current, so a TeleportFinish right behind
  TeleportStart sent the origin's spiral to the destination simulator (and old-circuit packets in general could
  leak to the new one). Fixed: the departure spiral is written to the origin circuit synchronously, every outbox
  entry carries the transport of the circuit that produced it, and a promoted-away transport is retired by a
  marker in the same FIFO outbox, so its queued packets go out before it is disposed and a late failure there cannot
  fail the session. `RemoteTeleportFinishesByPromotingTheDestinationSimulator` went from 20/20 failures (window
  only) to 0/20; live Ahern → Dore → Ahern teleports verified.
  - `ClientSession.ReceiveAsync` (`:1689`) allocates a `TaskCompletionSource` plus a record per datagram,
    and makes two thread-pool hops before the next read.
  - Drop the per-packet handshake, use a bounded channel for backpressure, and drain several datagrams per
    wakeup.
- [x] **Each seated-avatar change rebuilds a dictionary of the whole region.** Impact **M**. *Done 2026-12-15:*
  `ScenePositionResolver.ResolveSeatedAvatarTransform` has a keyed-lookup overload; the roster passes
  `ObjectsClient.TryGetObservedByLocalId(entity.RegionHandle, …)`, which also fixes the neighbour local-id
  collision. The parent walk is depth-bounded (cycle test added).
  - `MainViewModel.Roster.cs:848` passes `GetObserved()` to `ResolveSeatedAvatarTransform`, which runs
    `GroupBy`/`ToDictionary` over every object on each 300 ms avatar flush.
  - It also ignores the region handle, so neighbour-region local ids can collide (a correctness issue too).
  - Use `ObjectController.TryGetWorldTransform`.
- [x] **Per-packet allocations in decode and receive.** Impact **L/M**. *Closed 2026-12-16:* the exact-length
  datagram copy is ~0.5 MB/s of short-lived gen0 arrays at a busy region's packet rate, against 100+ MB/s from
  the renderer, so a client-wide ownership change for pooling is not worth its risk. *Partly done 2026-12-15:* the zero-code
  expansion uses a per-thread scratch buffer instead of a zero-filled 8 KB `stackalloc` (no unsafe/SkipLocalsInit
  needed), ack-less packets use `Array.Empty<uint>()`, and `ObserveAcks` skips both `RemoveWhere` closures when the
  sets are empty. Remaining: the `DatagramHub` per-datagram `ToArray` and `IPEndPoint` (needs pooled ownership
  through the routing channel and the `SocketAddress` receive overload).
  *Checked 2026-12-15:* the receive loop already uses the `SocketAddress` overload with a cached endpoint per
  sender, so no `IPEndPoint` is allocated per datagram. The exact-length `ToArray` stays: `IDatagramTransport`
  hands consumers an owned `byte[]` (queued in the session inbox, decoded by array length, kept by packet bodies)
  with no release path, so pooling needs a transport/packet ownership change across the client, not a local fix.
  - `PacketCodec.cs:38`: a zero-filled 8 KB `stackalloc` per zerocoded packet. Add `[SkipLocalsInit]`.
  - `PacketCodec.cs:54`: `new uint[0]` when a packet has no ACKs. Use `Array.Empty`.
  - `DatagramHub.cs:66,72`: a `ToArray` per datagram, and (unverified) an `IPEndPoint` per receive. Pool
    the buffers and use the `SocketAddress` overload.
  - `ObserveAcks` (`ClientSession.cs:792,806`) allocates two capturing `RemoveWhere` lambdas per packet even
    when the sets are empty. Guard on `Count > 0`.
- [x] **The object disk cache rewrites the whole region file every 5 s while it is dirty.** Impact **M**.
  *Done 2026-12-15:* the timer writes a region only after 5 s without changes, or at most every 60 s while it keeps
  changing (explicit `Flush` and dispose still write everything), and a `Store` whose CRC matches the cached row
  no longer dirties the region (`UnchangedCrcStoresDoNotDirtyTheRegion`).
  - `objectCache.Store` runs per full update (`ObjectController.cs:3132`), so a busy region stays dirty, and
    `ObjectDiskCache.Flush` re-serialises every row to gzip JSON.
  - Flush on region leave, on a longer interval, or above a dirty-row threshold.
- [x] **Two costs in `WorldScene.AddOrUpdate`.** Impact **L/M**. *Done 2026-12-15:* `MarkDescendantsMovingLocked`
  walks `_childIdsByParentLocalId` recursively (depth 64) instead of every object; the linkset motion test now
  covers a grandchild and an unrelated prim. `DescribeDifference` runs only when diagnostics read the scene
  statistics (the last existing/updated pair is kept instead of the formatted string).
  - `MarkDescendantsMovingLocked` (`WorldScene.cs` ~1695) scans every object with a parent-chain walk
    whenever a prim starts moving. Walk `_childIdsByParentLocalId` instead.
  - `DescribeDifference` builds a List plus `string.Join` on every static-changing update, for diagnostics
    only. Build it lazily.

- [x] **JPEG2000 decode allocation.** Was 22.8 GB over ~3 minutes for 2,182 decodes, ~98% inside CoreJ2K.
  Replaced by the managed OpenJPEG port (`LibFopSLop.Jpeg2000`, see `jpeg2000-port-todo.md`): pooled sample
  buffers, so allocations are essentially the RGBA output. Live Ahern 2026-12-16: 2,746 decodes, 673 MB
  `textureDecodeImageAllocatedBytes`; 500-texture benchmark 2.2 GB vs CoreJ2K 11.5 GB and 3x less CPU.

## 9. Client UI, caches and timers (audit 2026-12-15)

Found by a read-only audit of `LibFopSLop.Avalonia` outside the renderer. Items 1, 3 and 6 were re-checked
against the code. The seated-avatar and material-override object copies are in section 8.

- [x] **The chat transcript is rebuilt in full for every message, and is never capped.** Impact **H** in busy
  chat. *Done (c6c8265, re-checked 2026-12-15):* `TryAppendTranscript`/`TryTrimTranscriptFront` append or drop only the
  changed runs, brushes cached per theme, 1,000-row cap, history lands as one reset with an indexed duplicate check,
  scrolls coalesced per tick; `ConversationTranscriptTests` pass.
  - `MainWindow.OnMessagesChanged` (`MainWindow.axaml.cs:375`) calls `RenderTranscript`, which rebuilds
    every `Run` and re-resolves about 20 brushes per change. `ConversationViewModel.AddMessage` never trims.
  - `PrependHistory` inserts history one row at a time (one full render per row) and does an O(N) duplicate
    scan per row. Each message also schedules about four scrolls.
  - Append only the new runs on `Add`, cache the brushes per theme, cap the transcript at about 1,000 rows,
    batch history inserts, and scroll once.
- [x] **The inventory cache serialises the whole inventory every 10 folder stores.** *Done (c6c8265, re-checked):*
  quiet-period/30 s-deadline debounce plus a save after sync and on dispose/account switch, folder lists copied under
  `_gate` and streamed with `SerializeAsync` to a temp file; `InventoryCachePersistenceTests` pass. Impact **H** for large
  inventories.
  - `InventoryCacheService.Store` (`:268`) calls `SaveAsync` every 10 folders. Each save is a full
    `JsonSerializer.Serialize` to one multi-MB string, so a first sync of 2,000 folders does about 200 of
    them.
  - Item lists are also serialised outside `_gate` while they are being mutated, which is a race.
  - Debounce saves (for example 30 s and once after sync), serialise to a `FileStream` under a snapshot, and
    fix the race.
- [x] **The inventory window walks the whole tree for every folder event.** *Done (c6c8265, re-checked):*
  `InventoryFolderIndex` lookup, cache folder events queued and drained once per dispatcher tick with one filter
  pass; `InventoryFolderIndexTests` pass. Impact **M**.
  `InventoryViewModel` (`:788`, `FindFolder` `:910`, `ApplyFilter` `:2818`) does a DFS and may refilter the
  whole tree per update. Keep a node dictionary and coalesce to one filter pass per dispatcher tick.
- [x] **UI pictures are decoded at full resolution with unbounded concurrency.** *Done (c6c8265, re-checked):*
  JPEG2000 reduction level to <= the display size straight into a `Bitmap` under `UiImageDecodeGate`, LRU
  `UiImageCache` of shared bitmaps (budget-trimmable); map tiles decode off the UI thread through the same gate;
  `UiImageCacheTests` pass. Impact **M/H** while browsing.
  - `TextureImageService` (`:33`, `:106`, `:287`) does a full JPEG2000 decode, then a PNG encode, then a PNG
    decode on the UI thread, with one `Task.Run` per image competing with the world decode budget.
  - `MapTileService` (`:109`) decodes tiles on the UI thread.
  - Decode with a reduction level to the display size, build the `Bitmap` from RGBA off the UI thread, cache
    `Bitmap` instances, and limit concurrency (a semaphore or `WorldWorkBudget`).
- [x] **The decoded-texture disk cache stores RGBA mips that are never used.** *Done (verified 2026-12-15):* the
  version-4 format (`LFTEX004`) stores the base RGBA level plus the BC chain only, the cap is 1 GB, and
  `DecodedTextureDiskCacheTests` assert no RGBA mips are read back; bakes now use their own file name. Impact **M/H** for warm loads.
  - When a BC payload exists, upload ignores the RGBA mips (`WorldViewport` ~15219), yet every cache entry
    writes and reads them. A 1024² texture costs about 6–6.7 MB on disk, so the 512 MB cap
    (`DecodedTextureDiskCache.cs:20`) holds only about 80 textures.
  - Skip the RGBA mip chain when BC exists, rebuilding it lazily only if BC is unavailable. Then reconsider
    the cap.
- [x] **The hover tooltip copies every object twice a second.** *Done 2026-12-15:* keyed `TryGetObservedById`/
  `TryGetObservedByLocalId` lookups with a depth-bounded parent walk replace the `GetObserved()` scans. Impact **M**. `MainViewModel.Hover.cs:154`
  calls `GetObserved()` and does a linear `FirstOrDefault` per parent hop on the 500 ms timer. Use id and
  local-id lookups, and cache per object until that object changes.
- [x] **The 2 s radar tick does avoidable work and change notifications.** *Done (c6c8265, re-checked):* bounded
  max-heap top 300, change-only metadata notifications, display-rounded distance, direct-conversation dictionary;
  `RosterRadarTests` pass. The one `GetObserved()` array copy per tick (~120 KB at 15k objects) remains; a
  copy-into-caller-list API belongs to the object controller (section 8). Impact **M**.
  - `MainViewModel.Roster.cs:494-696` copies every object and fully sorts every candidate within 128 m.
  - `UpdateMetadata` raises `OwnerText`/`TagsText`/`AccessibleName` unconditionally for up to 300 rows, and
    those getters build lists and strings.
  - Raw-double distance changes rebuild `AccessibleName` on any movement.
  - Notify only when a value changes, round the distance to display precision, select the top 300 instead of
    sorting everything, and keep a direct-conversation dictionary.
- [x] **The name-tag directory is rebuilt for every animation-state event.** *Done (c6c8265, re-checked):*
  dirty-avatar set flushed once per dispatcher tick, full rebuild only on roster changes. Impact **M** in crowds.
  `RefreshNameTagDirectory` (`Roster.cs:120`) rebuilds every avatar's entry, with LINQ, under
  `_avatarStateLock`, per event. Update only the changed avatar and coalesce to once per dispatcher tick.
- [x] **Chat logging starts a thread-pool task per line.** *Done (c6c8265, re-checked):* `ChatLogWriter`, one
  channel consumer, LRU of 8 open writers, 1.5 s flush; `ChatLogWriterTests` pass. Impact **L/M**. `ChatLogService.cs:18` opens,
  appends and closes the file per message under one global lock. Use one `Channel` consumer that keeps
  `StreamWriter`s open and flushes periodically.
- [x] **Minor list and timer costs.** *Done:* `RosterOrdering.ApplyOrder/Sync` (no quadratic `IndexOf`), one
  `SortFriends` per name resolve, `MapDots` published only on change (c6c8265); 2026-12-15 the shell hover
  tooltip skips its diagnostics payload when diagnostics are off. The same pattern remains in
  `WorldViewport.Grab.cs` ("Hover target changed.", renderer-owned). Impact **L**.
  - The nearby/friends/groups sorts and `SyncCollection` use `IndexOf` inside loops (O(n²)).
  - `SortFriends` runs twice in `ResolveFriendNamesAsync`.
  - `MapDots` is reassigned on every tick even when nothing changed.
  - An anonymous diagnostics object is allocated per hover change even when diagnostics are disabled.

## 10. Interaction frame rate: camera rotation, selection and zoom (requested 2026-12-15)

Goal: a steady 60 FPS during interaction, not only with an idle camera. Measure each case live in Ahern with
`/frames` (per-frame CPU stages, allocations, gen0) and `/status.renderer.stagesAverage`, A/B within one session.

- [x] **Camera rotation (orbit, mouselook, arrow-key turn).** Check for per-frame work keyed on the view
  direction: frustum-culling cost, transparent re-sorting, LOD/texture demand rescans, shadow cascade refits,
  impostor/probe refreshes and static-cell visibility churn. Record the worst frame and p95 while turning
  continuously for 10 s.
  *Measured 2026-12-16 (live Ahern, `benchmark` action, 10 s):* idle p50 16.8 / p95 41.5 ms, render 10.4 ms;
  orbiting the avatar-following camera p50 17.0 / p95 50.2 ms, render 11.7 ms (cull 0.5 ms, no static rebuilds),
  so pure rotation adds little. Orbiting a camera parked 46 m out (the eye sweeps a ~90 m circle) was the bad
  case: p95 108 ms, 400 ms worst, 128 MB/s allocated, because remote avatars left and re-entered range and
  `PruneNotIncluded` dropped their fragments at once, so every return re-tessellated the crowd (1.5 s,
  250 MB per build: 200 MB overlay + 58 MB pack; new `lastRemoteAvatarOverlayAllocBytes`/`PackAllocBytes`).
  *Fixed:* excluded fragments are kept for 30 s within a 64 MB budget, longest-excluded evicted first
  (`AvatarFragmentCache.RetentionSeconds`/`RetentionByteBudget`, `remoteAvatarFragmentsRetained`;
  `ExcludedAvatarFragmentsAreRetainedForAGracePeriodWithinTheBudget`). Live far→near return build
  1.5 s → 0.21–0.63 s. Follow-ups: (a) a remote avatar fragment averages ~13 MB (12 fragments = 161 MB:
  CPU vertices + skins + packed GPU bytes held side by side), so only ~5 fit the budget; (b) a 0→800k
  vertex transition still allocates ~150 MB of merged output arrays because `ToArrayOrReuse` reuses only
  on an exact length match.
  *2026-12-16:* (a) measured with the new `/memory renderer.avatarFragmentUsed`: 11 fragments, 1.03M
  vertices, 197 MB used against 191 MiB capacity, so there is no growth slack. Per vertex: 84 B vertex
  (44%), 56 B packed (29%), 32 B skin (17%), plus indices (10%). Storing the skin in its 16 B packed
  joint+fraction form would save ~8%, but that form is lossy (weights clamped to 0.001–0.999) and changes
  CPU skinning results; not done. (b) stays: making `WorldMesh` carry a vertex count shorter than its
  array touches ~64 `Vertices.Length` sites. Its LOH cost (1.5 GB of free space committed) is now
  reclaimed by the idle compaction below instead.
- [x] **Selecting an object in-world.** Click selection, Shift multi-select, the Edit window and the move
  manipulator: check for hitches from silhouette/highlight builds, properties requests, selection-geometry
  rebuilds and any static-cell invalidation triggered by selection.
  *Progress 2026-12-15:* `/status renderer.selectionTiming` (per-click stage attribution: pick, commit,
  events, JIT, layout, first/next frame, GC) and `renderer.pickStages` (per-mesh cost of the last pick) added;
  overlay GL programs pre-warmed once per context (1.8 ms). Live Ahern (Debug build) showed the stall was
  every click, not just the first: 7 world picks per left click at 20–35 ms each = 150–245 ms on the UI
  thread. Fixed so far: identical picks within one pointer event are memoised (7 → 3); avatar skin resolve
  skips batches whose sphere starts beyond the confirmed static hit (remote crowd 94–137 ms → 0.3–12 ms);
  the resolve scratch is grow-only (it reallocated ~56 MB on the LOH per overlay rebuild); large resolves
  skin in parallel on free work-budget slots; the overlay triangle loop no longer searches every batch per
  triangle (O(T×B) → cursor). Clicks now 46–108 ms pick + 8–34 ms commit. Remaining: (1) *done
  2026-12-16:* avatars are picked through their collision volumes like LLVOAvatar::lineSegmentIntersect
  (`WorldAvatarVolumePicker`; body and rigged batches carry `AvatarVolumePicked` and are skipped by the skin
  resolve; rigid attachments within ATTACHMENT_OVERRIDE_DIST keep the pick; self skipped in mouselook). Live
  Ahern click: static 3.6 ms, self attachments 1.0 ms (resolve 0.05 ms), volumes ~0.06 ms — the self resolve
  was 20–35 ms per pick; remote volume hits and the 0.1 m attachment rule verified with `/pick`;
  (2) *done 2026-12-16:* the static pick (4–9 ms) and the 3 remaining distinct picks (transparent,
  visible, terrain) could share one ray traversal. Instead of a shared traversal, the transparent pick now
  answers the visible request exactly whenever its world winner (before the avatar volume step) is not a
  transparent-only face, because the visible candidates are a subset and the avatar step then sees the same
  segment and attachment state. `WorldSurfacePick.Transparent` marks the flagged faces; the memo reuses only
  unflagged winners. The terrain pick stays separate (it skips the HUD pass). Injected `press` now opens the
  same timing window as a real click, so automation exercises the memo. Live Ahern: object clicks 3 → 2 full
  picks (9.5–12 ms), 4–5 memo hits per click; (3) *done 2026-12-16:* `RebuildSelectionFamily`, the manipulator preview and the
  bounds fallback walk the scene's parent/child local-id indexes (`WorldScene.CollectSelectionFamilies`,
  equivalence-tested against `CollectFamilies`) instead of capturing ~15k objects per click; the walk now stops
  at the attachment root like LLViewerObject::getRootEdit (selecting a worn prim used to pull in the wearer
  and all 17 of its attachments); (4) *done 2026-12-16:* packed-cell highlight extraction walks only the
  selected objects' pick-table runs (falls back to the full scan when the table lacks a tagged object). Live
  Ahern right-click highlight build 1.35–3.3 ms after JIT (was 8–24 ms). Hover picks (20 Hz while the mouse
  moves) pay the same costs: mouse-sweep frame interval p50 36 ms / p95 70 ms vs idle 20/51 ms.
  *2026-12-16:* new `/status renderer.hoverPicks` (count, average/max/total ms) and a `hover` scenario in
  `tools/interaction-benchmark.ps1`. Hover now casts one world ray with the land included (HUD first), not an
  object ray followed by a second terrain ray over open ground; land occludes buried objects as in the
  official land-inclusive hover pick. Live crowd sweep: 16.9 → 15.0 ms average, max 109 → 61 ms; hover p95
  80 ms vs idle 66 ms, same p50. Remaining split: static 6.3 ms, flexible 3.0 ms, avatar volumes 3.1 ms. The
  volume test takes `AvatarSkinFrameLock`, which the render thread holds while it advances every palette, so
  most of that 3 ms is waiting. Options: publish an immutable per-tick copy of collision-volume matrices for
  picking, or skip a hover pick when the pointer moved < 2 px and the view did not change.
  *2026-12-16 correction:* the "avatar volumes" stage never restarted its stopwatch, so it also counted the
  flexible stage (flexible 2.85 / volumes 2.89 ms). With the timer fixed, the volume test itself is
  ~0.1 ms. A lock-free path landed anyway (`WorldViewport.AvatarPickSnapshot.cs`): while picks are happening,
  the render thread copies roots and collision-volume matrices under a sequence counter, and the UI thread
  tests that copy, falling back to the locked path on a torn read or a stale window. Live Ahern: 136/137 and
  55/56 picks served by the snapshot (`hoverPicks.avatarSnapshotHits`/`avatarSnapshotFallbacks`). The real
  hover costs are the static (3.6 ms settled) and flexible (2.9 ms) triangle stages.
- [x] **Zooming the camera in and out.** *Done 2026-12-15 (main cause):* any static rebuild while the camera moved
  reassembled and re-uploaded every cell containing blended faces, because content reuse demanded an exact match
  of the build camera (`contentReuseCameraMismatch`). The camera only orders batches inside a cell; transparent
  batches are re-sorted against the live eye every frame and LOD is covered by fragment identity, so the
  condition was dropped. Live Ahern zoom: camera mismatches 0, static re-uploads 0–3 per 10 s run, render p95
  16–21 ms (was 59–91 ms spikes). Diagnostics added: `frameLoop.staticCellUpload`, `staticArena.uploadSplit`,
  `invalidateStaticCells` and `staticArenaUploads` actions. Tried and rejected: staging arena writes through a
  copy buffer (BufferSubData 10–32 ms → 1.3 ms, but ANGLE moved the stall into the next draws, 48–53 ms).
  Remaining: remote-avatar overlay uploads are 2.5 ms average / 13.7 ms worst (whole crowd re-uploaded).
  *Update:* a per-avatar remote arena was added, but on ANGLE an incremental `BufferSubData` cost 15.2 ms vs
  3.8 ms average for an orphaning full repack, so the default is now always-repack (`repackFraction` 0);
  cached avatars are block-copied from pre-packed bytes instead of re-packed per vertex (live: 3.0 M
  vertices block-copied, 0 late-packed).
  Original note: Mouse-wheel and Alt-zoom: LOD switches, avatar morph/cloud LOD
  gates, impostor transitions, texture demand changes and shadow cascade ranges as the distance changes.
- [x] Add a repeatable scripted run for each (diagnostics `key`/`input` actions) so regressions show up in
  `/frames`, and fix whatever stage misses the 16.7 ms budget.
  *Done 2026-12-16:* `tools/interaction-benchmark.ps1 -Port <n>` runs idle/orbit/zoom/click/walk/turn against
  a running viewer and prints p50/p95/max interval, over-budget frames, the dominant stage of the worst 5%,
  their render time versus out-of-render gap, and gen0 counts. Live Ahern crowd baseline (Debug):
  p95 43–70 ms in every scenario. In the worst frames, render time is 11–39 ms and the rest is spent
  outside the render callback; the main contributors are remote overlay uploads (`meshUploadMs` 9–17 ms on
  a crowd repack) and impostor bakes. Fixed from these runs: the idle compaction (no 1.1 s pressure pause
  mid-walk) and the pick memo (object clicks 3 → 2 full picks). Impostor bakes: most cost ~0.5 ms, but
  20–45% took 11–145 ms. New `impostors.slowBakes`/`lastSlowBake` (clear/opaque time, draws, slowest draw and
  its index, frames since the last remote upload, that frame's upload times) show the time is spent inside
  the bake's draw calls (~0.4 ms per draw against ~33 µs in the main pass). With an experimental `glFinish`
  first, the draws mostly dropped to 0.5–1 ms and the wait moved into the finish (8–15 ms): the driver is
  waiting on queued GPU work. Bakes now wait two frames after a remote upload (`deferredForUpload`), and
  each card renders into a second texture and then swaps, so a bake never writes the texture the previous
  frame's card draw sampled. Neither removed the stall. The slowest draw repeats on the same batch of the
  same avatar, which fits deferred driver work on that avatar's own textures (an impostored avatar's
  textures are drawn only by bakes, so any pending texture storage update resolves there). Next: count
  texture storage changes per bake, or skip a bake while one of its textures changed this frame.
  Still open: the out-of-render gap (UI thread layout/input, GC) and the crowd repack upload, tracked
  under the remote overlay upload item above.

## 11. Process memory (requested 2026-12-15: routinely 5–10 GB)

Goal: use memory where it buys speed, but stay well clear of exhausting a 16 GB machine (and fit mobile later).
Live Ahern after login (Debug, 2026-12-15): working set 3.6 GB (peak 5.0 GB), managed heap 2.3 GB of which the
large-object heap is **1.6 GB**, GC pause 8.8%, ~750 MB/s allocation while loading. On an integrated GPU (Iris
Xe) the GPU texture budget (1 GB) and ANGLE's staging copies also come out of system RAM.

- [x] **Decoded RGBA kept for textures applied before the GL context existed.** The apply-time release (keep
  only the BC payload + a packed pick mask) is gated on `BcAvailable`, which is set at GL init, so everything
  streamed during login kept its RGBA all session: `scene.textureBytes` 0.9 GB with 0 releases. *Done:*
  `WorldScene.ReleaseCompressedTexturePixels` sweeps the scene on a worker once BC is confirmed (alpha-mask
  verdict and pick mask preserved). Live: 2,475 released, scene texture bytes 909 → 154–184 MB.
- [x] **Texture service cache duplicated released RGBA.** Its entries keep the decoded RGBA (~3 MB each), so the
  256 MB cap kept ~275 MB alive after the scene had dropped its copies. Cap lowered to 96 MB (live 90 MB);
  re-requests hit the decoded disk cache.
- [x] **Snapshot churn from moving prims.** New `/allocations?seconds=&top=` (in-box `EventListener` on
  GCAllocationTick, by type and thread) showed interpolated motion bumping the object version every frame, so
  each flexible rebuild (~8/s) copied the 15k-object snapshot array, rebuilt the shared local-id index (LOH) and
  re-resolved every transform with a fresh `List`+`HashSet` per object (~7 MB/s). The dynamic build now reuses a
  basis that differs only by motion for up to 0.5 s (`scene.dynamicBasisReuses`; full captures stay live), and
  the transform chain walk uses thread-static scratch with a depth bound.
- Measured 2026-12-15 after these: live heap after a forced compacting GC 2.48 GB (gen2 0.83, LOH 1.68), but the
  heap swings 2.7→5.2 GB between gen2 collections and committed stays ~5.4 GB, so most of the Task Manager
  figure is uncollected garbage plus committed-free space. Idle allocation was 13–98 MB/s depending on activity.
- [x] Attribute the ~1.1 GB of live LOH that `/memory` does not account for (needs a heap census; the in-process
  GC heap-walk events fire but `EventListener` does not decode the node payload — dotnet-gcdump would answer it,
  needs approval to install). Measure LOH contents after the texture fix: static cell parts, the merged remote-avatar overlay
  (~16 MB vertices plus retired copies), flexible buffers, asset cache (≤256 MB), decoded disk-cache reads.
  *Done 2026-12-16 (dotnet-gcdump, approved):* live Ahern after a 180 s settle had a 3.9 GB heap (LOH 3.47 GB), and
  `WorldVertex[]` (112 bytes per vertex) was ~59% of it, with `WorldVertexSkin[]` ~17%. The unaccounted holder was the
  avatar overlay build pool: per-avatar work-unit scratch and the top-level self/remote/HUD builds shared one
  `ConcurrentBag<OverlayBuild>` that was never trimmed, so every pooled build grew to the whole crowd (~1M
  vertices, ~150 MB of lists) and the pool grew to peak concurrency. *Fixed:* separate pools; top-level
  builds capped at 4; work-unit scratch capped at the core count and trimmed above 512k vertices on return
  (`OverlayBuild.TrimTo`, also bounds the pooled index lists); `/memory renderer.pooledOverlayBuilds`/
  `pooledOverlayUnitScratch`. Same scene: live heap 3.9 → 2.6 GB; steady remote build 7 MB / 219 ms. The
  freed space then sits as LOH fragmentation (2.07 GB) until a compacting GC: a forced `collectGarbage` took
  ~2.1 s and brought the LOH 3.63 → 2.02 GB and the working set 5.9 → 4.2 GB. Remaining large holders are
  structural: the active and retired remote overlay arrays (~90 MB each at 805k vertices), fragments
  (~177 MB / 12 avatars), static meshes, and the per-skin pick-resolve scratch. Follow-ups: shrink `WorldVertex`
  (two Guids + three spare UV sets = 56 of its 112 bytes) and compact the LOH behind teleport/loading covers
  when fragmentation exceeds ~1 GB.
  *Follow-ups done 2026-12-16:*
  - **Compaction trigger.** `MemoryBudget`'s requested compaction (already raised behind the teleport cover
    for non-adjacent arrivals) also runs when LOH fragmentation is at least 1 GB, whatever the process ratio.
    `MemoryStatus.LargeObjectFragmentedBytes`;
    `RequestedCompactionRunsForLargeObjectHeapFragmentationBelowTheRatio`.
  - **Smaller vertices.** `WorldVertex` 112 → 84 bytes. Object ids are interned into 4-byte handles
    (`WorldObjectIdTable`, append-only, ~48 B per distinct id), and the `ObjectId`/`ModelObjectId`
    properties are unchanged for callers. Picker and selection triangle checks compare `ObjectHandle`.
    Tests: `WorldObjectIdTableTests`; the render regression is pixel-identical.
  - **Exact attribution.** The ClrMD retention analyzer (`agent-temp/gcgraph`, attaches to the live pid;
    gcdump's per-type report is sampled and overstated `WorldVertex[]` ~2.7x) found the real holders:
    - `WorldMeshBuilder`'s static vertex/index list pool held 336 MB, sized by an early login build.
      Pooled lists are now shrunk on return when capacity exceeds 2x the use
      (`WorldPooledLists.ClearAndTrim`), also in the proxy builder, bringing it to 11 MB.
    - The top-level overlay pool is now per filter (self/remote/HUD), so a small self build no longer takes
      the crowd-sized remote scratch.
    - Work-unit scratch now trims above 262k vertices (the same as its pre-size clamp).
  - **What remains** scales with the crowd (2.0M remote vertices ≈ 168 MB per copy): active overlay mesh,
    retired reuse buffers, fragments, the pooled remote build lists, and unit scratch. The next lever is
    writing the merged overlay straight into the reuse arrays instead of a pooled list plus a copy.
  - **Note:** `BuildPoseDefaultIntoRepeatedCallsDoNotAllocate` failed once in a full run and passed 4/4
    re-runs (its own-thread allocation counter; likely tiering during the loop). Watch for repeats.
- [x] Bound the remaining caches by a single process-wide budget derived from physical memory (e.g. a quarter of
  RAM), and trim on `GC.RegisterForFullGCNotification`/memory-load pressure (`GCMemoryInfo.MemoryLoadBytes`).
  *Done (c6c8265, re-checked 2026-12-15):* `MemoryBudget` (40% of RAM clamped 2–8 GB, `MemoryLoadBytes` vs the
  high-load threshold, 2 s sampler) trims the UI image, map tile, texture/geometry service, scene and static-cell
  caches; the remaining animation/material caches are small fixed-entry LRUs. `RegisterForFullGCNotification` is
  not usable: it throws while concurrent GC is enabled. `MemoryBudgetTests` pass.
- [x] Consider `GCSettings.LatencyMode = SustainedLowLatency` and periodic LOH compaction after region changes.
  *Measured 2026-12-15* with a synthetic heap shaped like live Ahern (2.4 GB live, 1.6 GB LOH, ~750 MB/s,
  workstation concurrent GC): Interactive vs Sustained gave GC pause 8.2–8.4% vs 7.9–8.0% (live 8.8%), the same
  ~8.8 GB peak commit, and at most one blocking gen2 per 40 s in either mode; ~90% of pause is gen0/gen1. Not
  enabled; the lever is allocation rate. The commit is mostly GC-retained free space (frag 95 MB): a Forced
  compaction took 801 ms and kept 8.2 GB, an Aggressive one ~600 ms and dropped to 2.7 GB. Added
  `MemoryBudget.RequestCompaction(reason)` (next sample, only when ≥50% of budget and ≥2 min since any
  compaction, no effect on the pressure back-off) and a `gc` block in `/memory`. Left: call it from the
  teleport/region-change completion in `MainViewModel` and verify the pause/commit drop live.
  *2026-12-16:* region change requests it (non-adjacent arrivals, behind the teleport cover), and it also
  runs when LOH free space is ≥ 1 GB. New **idle compaction**: after 20 s without user input (window
  pointer/key/wheel tunnel handlers, held world keys every 5 s, and every diagnostics `/input`), a LOH
  holding ≥ 1 GB of free space is compacted once per idle period (`IdleCompactionDelay`,
  `NotifyUserActivity`; `IdleCompactionWaitsForQuietInputAndRunsOncePerIdlePeriod`). Live Ahern crowd:
  before, the process hit 7.0–8.5 GB, and Critical pressure compactions (1.0–1.1 s) landed mid-walk (the
  1.14 s walk hitch); now an idle compaction took 1.07 s, 6.4 → 4.5 GB, LOH free 1.5 GB → 0.
  SustainedLowLatency stays off (measured no benefit).

## 12. Performance audit follow-up (2026-12-16, from `docs/renderer-todo.md` sections B, D and G)

- [x] **B1. Release is measurable and the tool default.** `ViewerTestHooks.Enabled` (Debug, or diagnostics
  opted in through `LIBFOPSLOP_DIAGNOSTICS_PORT`/`LIBFOPSLOP_DIAGNOSTICS`) replaces `#if DEBUG` around
  auto-login, the test settings file, theme/neighbour overrides and the test disconnect switch
  (`App.axaml.cs`, `ViewerSettings.cs`, `MainViewModel.cs`). `tools/start-world-fixture.ps1`,
  `start-live-viewer.ps1` and `benchmark-world-fixture.ps1` take `-Configuration` and default to Release.
  Verified: Release fixture ran on the isolated settings file (the user's `settings.json` hash unchanged),
  Release auto-login reached Lusk, render regression passed on Release. Fixture Debug vs Release: CPU render
  4.72 vs 3.47 ms. `tools/gui-live-smoke.ps1` still launches Debug.
- [x] **D3. `WorldSurfaceMaterial` interned.** A Lusk heap dump held 2,092,153 material records (870 MB): a
  TextureEntry decodes to 45 faces per object, and the reference-keyed variant caches
  (`s_bakedLegacyTransforms`, auto alpha) doubled each one. `WorldSurfaceMaterialInterner` (bounded at 131,072
  distinct values, then starts over) canonicalises at `DecodeFaceMaterials` and `ComposeMeshMaterials`, and the
  decode converts a run of equal faces once. Live Lusk: 8,242 distinct materials for 19.7k objects (69,985
  hits), gen2 1,436 MB -> 692-802 MB. Counters: `loadTimeline.materialIntern*`.
- [x] **G1 (texture flicker part). Trimmed textures no longer come back blurry.** Cause: a memory-budget trim
  removed the texture service's cache entry, so the next request for a texture the scene still showed started
  from scratch as a low-detail progressive preview, which replaced the sharp texture until its refinement
  arrived again. Now `TrimCompletedTo` releases only the entry's pixels (decode dimension, preview/refine state
  and download delegates stay), a request for a released entry reloads at the dimension it had reached with the
  whole-asset download when it was not a preview, and `WorldScene.ApplyTexture` ignores a preview for a texture
  it holds in full at the same or larger size. Live Lusk: 101-190 previews ignored and 49-137 released reloads
  per load (`loadTimeline.texturePreviewDowngradesIgnored`, `textureReleasedReloads`). Tests:
  `TextureServiceTrimReleasesPixelsAndReloadsAtTheSameDimension`, `ScenePreviewNeverReplacesTheFullTexture`.
- [x] **Coplanar layers z-fought (user report: Lusk platform showed striped plywood instead of grass).** The
  scene depth texture was `DEPTH_COMPONENT16`: with the 0.1 m near plane that resolves about 7.5 mm at 7 m and
  26 mm at 13 m, while the platform stacks a grass layer 2 mm and stone pavers 7 mm above the wooden deck. The
  scene depth, its water-refraction copy, the water reflection and the mirror targets are now
  `DEPTH_COMPONENT24`/`UNSIGNED_INT` (the official viewer's depth precision). Shadow atlases (orthographic),
  probes and impostor bakes stay 16-bit. Verified live from a top-down `cameraPose` capture; fixture render
  regression passed. To find the object behind a wrong surface: `/pick?x=&y=` (viewport DIPs), `/object?localId=`,
  and `derender` to peel layers.
- [x] **C1 (pack buffer part).** The remote overlay's packed vertex array (92-200 MB in Lusk) exceeded the
  64 MB shared-pool cap and was a fresh large-object allocation per rebuild. `LargePackBuffer` retains one
  array between builds: 60 of 61 rents reused live (`remoteAvatarArena.packBuffer*`).
- [x] **G1 (texture payload release).** Once the renderer has uploaded a world texture's compressed chain it
  calls `WorldScene.ReleaseTexturePayload`: the shared `WorldCompressedTexture` drops its levels in place
  (`ReleaseLevels`, `IsReleased`), so scene records, mesh snapshots and the texture-service entry all lose the
  bytes; the scene raises `TexturePayloadReleased` and the service releases the rest of the entry
  (`NotePayloadReleased`). Only ids marked reloadable (loaded through `WorldTextureAssetService.GetAsync`)
  qualify; avatar bakes, generated maps, composites and terrain PBR textures keep their payload. When an upload
  is needed again (GPU eviction, a changed dimension limit, a new GL context) `NeedsTextureUpload` calls
  `RequestTextureReload`; `MainViewModel.RefreshMissingTextures` drains the requests and reloads through the
  service, which restarts a released entry at the dimension it had. The view model skips the service for a
  texture that is already uploaded (`IsTextureUploaded`). Reloads are cheap because every whole-asset decode
  is now written to the decoded disk cache per dimension and progressive previews have their own
  `{id}-{dim}-preview.rgba` files (`texturePreviewCacheHits`). `LIBFOPSLOP_KEEP_TEXTURE_PAYLOADS=1` disables the
  release. Live Lusk: scene texture bytes 1,000 → 116 MB (compressed 926 → 85 MB), 2,490–2,656 payloads
  released per load, no reload requests in steady state; fixture tab switch restores every texture; regression
  passed. Counters: `loadTimeline.texturePayloadsReleased`, `texturePayloadBytesReleased`,
  `textureReloadsRequested`.
- [x] **G1 (idle GPU texture eviction).** `gpuTextureByteLimit` is 2 GB at quality 2, so the byte limit never
  evicted: one session hopping eight regions went from 3,636 to 7,472 GPU textures with the budget Critical
  throughout. `EvictIdleGpuTextures` scans every 5 s and deletes textures that no active mesh references and
  nothing has bound for 90 s (`LIBFOPSLOP_IDLE_TEXTURE_SECONDS`, 0 disables; at most 256 per scan). Live
  London City → Kuula → London City: 1,182 evicted about 90 s after leaving, 3,360 over the round trip, GPU
  textures 2,418 → 2,219 while Kuula loaded, and London City was fully textured again on return (capture
  checked). Counters: `textureCache.gpuTextureIdleEvictions`, `gpuTextureIdleTracked`.
- [x] **G1 (secondary pass duty cycle).** `AuxiliaryPassLimiter` (10% share) holds back probe capture and
  spot/point shadow maps after a run that cost more than 4 ms, until the pass would take at most a tenth of
  the wall time; cheap runs are unlimited, so fast scenes are unchanged (fixture regression passed).
  London City spent 40 ms (probes) and 12 ms (spot shadows) of a 210 ms frame on them; after the change the
  session averages were 1.1 ms and 2.9 ms (averages over the whole session, load frames included, so not a
  back-to-back figure; 30 of 81 probe runs and 52 of 386 spot-shadow runs were held back). `LIBFOPSLOP_AUX_PASS_SHARE=1` disables it;
  `meshBuilds.auxiliaryPasses` counts runs and skips.
- [x] **Work budget A/B (no default change).** `workBudget {capacity, lowPriority}` diagnostics action,
  `WorldWorkBudget.SetCapacity` and an optional below-normal thread priority for budget jobs
  (`LIBFOPSLOP_WORK_PRIORITY=low`). Measured back to back in London City with all six slots decoding:
  2.6 vs 2.5 and 4.0 vs 4.1 FPS with and without low priority, 4.1/3.5/2.8 FPS at 4/3/6 slots (noise). Left
  off; do not retry without a different hypothesis.
- [x] **A1. World shader variants.** `GlProgramVariantGroup` (`Controls/GlProgramVariants.cs`) serves the one
  logical world program with linked variants that share the uber program's uniform locations through
  `GL_CHROMIUM_bind_uniform_location`. Every uniform call is mirrored; `PrepareDraw` picks the variant from the
  mirrored key uniforms and replays only the uniforms that changed since that variant was last bound. Links run
  in the background with `GL_KHR_parallel_shader_compile` (`Pump` once per frame, at most 128 variants) and go
  through the program binary cache. A variant specializes `uniform T name;` into `const T name = 0;` for zero
  counts and switches (lights, projectors, mirror, probes, SSR, debug views, irradiance, terrain PBR, water
  reflection/refraction/fog, point shadows), sets the render mode, the mask pass (scene, water-exclusion mask,
  glow, glow suppression), the light/projector/probe/cube slot counts (`WORLD_*_SLOTS`), and in render mode 0
  compiles out absent normal, specular, emissive and occlusion maps; unskinned draws also get a vertex stage
  without the palette.
  - **The cost driver is active samplers, not the program.** ANGLE re-applies every active sampler on each
    texture change, and a sampler stays active while any reference survives its constant folding. ANGLE folds
    an `if` only when the whole condition is constant: `CONST > 1 && uCount > 1` keeps the sampler, so slot
    and map tests are written as preprocessor blocks or as a lone outer `if`, and `skinPosition` is an
    if/else. `shaderVariants.group.keys[].samplers` lists each variant's active samplers: the hot static
    variant went from 15 (uber) to 6.
  - **Measured.** Fixture density 24 / 16 avatars: GPU scene 7.4–9.2 → 6.6 ms, CPU render 5.6–6.5 → 4.2 ms.
    Live London City (same session, `shaderVariants` toggled, two rounds): scene 77/65 → 54/39 ms, submit
    64/48 → 40/28 ms, render 165/145 → 122/94 ms, GPU scene 63/52 → 46/41 ms. The exact policy beat the
    sticky one (reuse a compatible bound variant, half the switches but more samplers): scene 53/42 vs 68/49 ms.
  - **Switches.** `switchesByPass` counts program switches per pass. The glow pass (tag `glow` covers glow
    and glow suppression) switched on every 3.6th draw in London City. Its keys now keep only the skin and
    emissive bits and always take the no-normal-map program (both passes write alpha only and return before
    the lighting), opaque glow is sorted by vertex array, skin and map class, and glow and suppression share
    one alpha-only program: the mask pass stays a uniform there and the suppression test is rewritten to
    `if (true)`, so blend glow drawn in alpha order no longer switches twice per glowing face (guarded by
    `GlProgramVariantGroup.SuppressionPassTest` and a test). Static opaque draws sort by optional-map class
    ahead of the texture; avatar/dynamic opaque batches are drawn grouped by map class and texture instead
    of mesh order (`dynamicOpaqueSort` A/B; live A/B within throttling noise, switches 119–127 → 96–110 per
    frame).
  - Switches: `LIBFOPSLOP_SHADER_VARIANTS=0`, `LIBFOPSLOP_SHADER_VARIANT_POLICY=sticky`, diagnostics action
    `shaderVariants {enabled, sticky}`; status under `renderer.frameLoop.shaderVariants`. First use of a new
    variant can stall one frame while ANGLE compiles its vertex executable (two frames of 0.3–2.3 s in the first
    minute of a fresh cache); later launches load binaries.
- [x] **UI-thread work found by `dotnet-trace` in London City.** Method: `dotnet-trace collect -p <pid> --profile
  dotnet-sampled-thread-time --duration 00:00:00:20`, `dotnet-trace convert --format speedscope`, then a
  per-thread callee breakdown (native GL time is charged to the calling managed frame). Before: render 76% of
  the UI thread, `HandleRenderObjectChanged` 15%; after: render 87%, object-change flushing 6%.
  - Texture and mesh requests ran their synchronous prefix (decoded disk-cache probe, `FileStream` open) on
    the UI thread, the mesh one inside the service lock: `StartQueuedDownloads` and
    `WorldGeometryAssetService.GetAsync` now start them with `Task.Run`.
  - `WorldScene.ApplyTextureCore` built the 1-bit pick mask under the scene lock; the decode worker now builds
    it (`WorldTextureAsset.PickAlphaMaskOrBuild`, cached on the asset). Over the count/byte budget with every
    texture active, each apply walked the whole LRU and found nothing; the failed scan is now remembered until
    the renderer publishes a new active set.
  - `RefreshActiveBatchAlphaModes` re-walked ~13k batches with a locked lookup per batch on every texture
    revision (2.5–6%). The scene logs textures that arrive with alpha (`CollectAlphaArrivals`); per frame only
    batches using those are checked, with a full walk at most once a second.
  - Hover text took a full `scene.Capture()` once a second (~11 ms); `WorldScene.CollectHoverTextObjects`
    returns only hover-text objects and their parent chains. The name-tag attachment forest refreshes every
    0.5 s instead of 0.1 s (every frame at crowded-region frame rates).
  - `LIBFOPSLOP_PROGRESSIVE_TEXTURES` was read per texture request; it is read once.
- [x] **G7. Mesh block cache misses.** `MeshBlockDiskCache.TryReadAsync` returns null when the file does not
  exist instead of throwing `FileNotFoundException`.
- [x] **403/404/410 textures get a negative cache.** `WorldTextureAssetService.MarkRefused`: a refused asset is
  not retried for 10 minutes and does not count toward the bake retry budget. Counter
  `loadTimeline.textureRefusedDownloads`. Test `RefusedTextureBacksOffForTenMinutes`.
- [x] **G1.6. Released texture records are dropped.** `EvictIdleGpuTextures` calls
  `WorldScene.ForgetEvictedTextures`, which removes scene records whose payload was released, that are not
  retained and that no active mesh uses (`textureCache.releasedTextureRecordsDropped`, `sceneTextureRecords`).
  Test `GpuEvictionDropsReleasedRecordsOnly`.
- [x] **Shadow caster submission.** Within a static cell, world-space opaque batches now come first and
  contiguous (`CompareBatches`), so the depth-only pass merges them into one index run; masked and blend
  casters are collected across cells and drawn sorted by texture.
- [x] **Rejected or blocked this round (do not retry without new information).**
  - *Multi-draw of same-material arena runs.* Only 9% of sorted static draws share an interned material with
    their neighbour (1,849 → 1,675 calls in London City), and this ANGLE build exposes neither
    `GL_ANGLE_multi_draw` (not requestable) nor `GL_EXT_multi_draw_arrays`; runs fall back to a loop
    (`staticMultiDraw` A/B, `meshBuilds.staticArena.multiDrawExtension`). Draw-count reduction needs texture
    arrays (renderer-todo G1.3).
  - *Immutable compressed texture storage.* `glTexStorage2D` + `glCompressedTexSubImage2D` instead of per-level
    `glCompressedTexImage2D`: 5.1–5.9 ms per upload against 3.6–5.7 ms in back-to-back 45 s London City windows.
    Off by default (`LIBFOPSLOP_TEXTURE_STORAGE=1`, `textureStorage` action). Counters
    `textureCache.compressedUploads`, `compressedUploadMsTotal`, `compressedUploadMsAverage`.
- [x] **Server GC.** `LibFopSLop.Avalonia.csproj` sets `ServerGarbageCollection` (DATAS adapts the heap
  count). London City, Release, sampled five minutes after arrival in back-to-back launches: workstation GC
  paused 11.3% of wall time (2,345 gen0 / 990 gen1), render median 164–187 ms at 62–74% CPU performance;
  server GC paused 3.9% (190 gen0 / 113 gen1), render 77–182 ms at 38–89%, working set 7.1 vs 9.2 GB. A fixed
  `DOTNET_GCHeapCount=4` paused 4.2% but grew to 10 GB; `DOTNET_GCgen0size` 64/256 MB under workstation GC
  paused 6.4–6.9%. `DOTNET_gcServer=0` restores workstation GC for an A/B.
- [x] **UI thread priority.** London City saturated all eight logical CPUs (97–100% total, the viewer 3–6.5 cores:
  JPEG2000 decoding ~55% of background CPU, work-budget jobs 12%, mesh/avatar helpers), and the render thread at
  normal priority was preempted mid-frame: single shadow draws took 30–180 ms while the GPU 3D engine sat at
  13–17%. `Services/UiThreadPriority` raises the UI (render) thread to AboveNormal at startup
  (`LIBFOPSLOP_UI_PRIORITY`, `uiThreadPriority {priority}`). Same session, 20 s windows, two rounds: render mean
  normal 277/239 ms → aboveNormal 171/111 → highest 141/106; render max 1,377/1,457 → 837/438 → 519/575.
  AboveNormal is the default (highest was within noise of it). The earlier work-budget below-normal A/B only
  lowered budget jobs, not the decoders and helpers.
- [x] **Shadow-pass diagnostics.** `shadowDrawStats.slowDraws`/`slowDrawMs`/`slowDrawsWithGc` count shadow
  draws over 5 ms and log a "Slow shadow draw." event (over 30 ms, at most once a second) with the batch,
  texture and pass. In London City these were not ANGLE work (not texture staging: an immutable-storage A/B
  did not change them; not GC: 2 of 253) but preemption and, under memory pressure, hard page faults.
- [x] **Static shadow cache.** A second depth atlas holds each directional cascade's static casters
  (world-space cell batches); when only avatars, flexi or moving prims changed, the tile is restored by a depth
  blit and only the dynamic layer is drawn. Static invalidation: centre moved 0.25 m, light moved, cascade
  layout, a static cell upload/replacement/removal or a static alpha-mode change (`_shadowStaticVersion`);
  object updates and motion are dynamic-only. Fixture capture identical (particles aside), regression passed.
  London City while streaming: fills and restores about equal (cells upload continuously), so the A/B was
  within noise (shadow mean 31/55 vs 35/39 ms); expected to pay off once a region settles. Toggle
  `shadowStaticCache {enabled}`, `LIBFOPSLOP_SHADOW_STATIC_CACHE=0`; counters in
  `renderer.frameLoop.shadowCascades.staticCache`.
- [x] **Four-byte normals.** The world vertex normal attribute is read as four signed bytes (the packer's
  zero pad); Direct3D 11 has no three-channel 8-bit vertex format, so ANGLE converted three-byte normals on the
  CPU. No measurable change in London City (the stalls had other causes); kept because it removes a
  conversion path. `LIBFOPSLOP_NORMAL_BYTES3=1` restores the old layout.
- [x] **Pick scratch is compact.** `WorldSkinPalette.ResolveAlongRay` numbers the vertices of the kept batches
  densely, so its scratch is proportional to the avatars under the ray instead of a full copy of the crowd
  overlay (~200 MB at 2.36 M overlay vertices); two ints per overlay vertex remain for the remap.
- [x] **Memory pressure is the remaining stall source.** With a crowd, London City pushed the laptop to
  13–19 GB committed on 16 GB: 7,000–10,000 pages read per second and the viewer's working set trimmed from
  10 GB to 4.8 GB, while slow draws continued at AboveNormal priority. Heap census (2.64 GB live, 4.9 GB
  committed): overlay `WorldVertex[]` 821 MB (build list, active mesh and retired reuse copy of 2.36 M
  vertices, plus fragments), `WorldVertexSkin[]` 374 MB, overlay index arrays ~320 MB, and 55 pooled
  1024² `int[]` decoder component buffers (231 MB in `ArrayPool<int>.Shared`). See renderer-todo G1.1.
- [x] **G1.1 Remote overlay references avatar fragments.** The remote overlay is built *virtual*: each
  avatar's cached `AvatarFragment` arrays become a `WorldMesh.VertexParts` part (`WorldMeshVertexParts`,
  virtual vertex numbering, binary-searched `Locate`), so a rebuild no longer copies every fragment vertex into
  build lists and then into merged `Vertices`/`Skinning` arrays. Packing (`PackRemoteAvatarSegments`), the
  compact pick resolve and bounds read the parts directly. `AvatarFragmentCache.DeferRecycling` parks a
  replaced fragment and only hands its arrays back for reuse once `MarkActive` reports an uploaded overlay
  built after the one that retired it (parked entries older than three builds are dropped). London City,
  Release, back to back at 0.45–0.55 M overlay vertices: the overlay mesh's own arrays
  (`activeRemoteAvatarBytes`) 3–8 MB with parts against 47–53 MB without; process totals were within crowd
  noise. `LIBFOPSLOP_REMOTE_OVERLAY_PARTS=0` restores the merged build; `/status`
  `meshBuilds.activeRemoteAvatarParted`. Tests in `WorldAvatarOverlayTests` and `WorldSkinResolveTests`.
- [x] **Decoder component buffers.** `J2kDecoder.SamplePool` is a dedicated `ArrayPool<int>.Create(1 << 20,
  16)` instead of `ArrayPool<int>.Shared`, which had kept 55 1024² component buffers (231 MB). Later heap
  walks showed the dedicated pool still retains 124–130 MB once a region has streamed (16 arrays per size
  bucket), so it is now trimmable: `Jpeg2000Decoder.TrimPooledBuffers()` swaps in an empty pool, called by
  the memory budget at Elevated pressure or above (`DecoderBufferTrim`, cache name `jpeg2000SamplePool`).
  Test `ApiTests.DecodingIsUnchangedAcrossAPoolTrim`; JPEG2000 suite 1,051/1,051.
- [x] **Static cell occlusion flicker.** Cells near the camera vanished for a few frames while a scene loaded:
  a cell proxy cube that contains the camera is clipped by the near plane and reports zero samples, and a
  replaced cell kept the previous geometry's "occluded" result. As upstream (`LLOcclusionCullingGroup::earlyFail`,
  `llvieweroctree.cpp:1058`, camera inside bounds + 0.5 m is never culled; occlusion is not used for reflection
  renders, `llvieweroctree.cpp:1041`): no query is issued and nothing is skipped while the camera is within the
  proxy + 0.6 m, a replaced cell's occlusion state is reset, and only the main view skips occluded cells. Test
  `StaticCellOcclusionTests`.
- [x] **Heap ownership walker.** `tools/heapwalk` (Microsoft.Diagnostics.Runtime, Microsoft-published; not in
  the solution) attaches to a running viewer, marks live objects from the roots keeping the first parent, and
  sums each array type by its owner chain, so pooled and thread-static holders show up by name instead of as
  anonymous `T[]` totals. Usage in `docs/viewer.md`. Walks below are London City, Release, ~4 min after arrival.
- [x] **Overlay group indices are virtual.** Walk 1 found `UInt32[]` 526 MB, 416 MB of it in 17,132 pooled
  `List<uint>` in `OverlayBuild._indexListPool`: each avatar group's index list was copied into the merged
  group's list and grew to the largest crowd ever seen. A group now holds a `GroupIndexes` list of segments
  (a fragment's `uint[]` or a build list, each with its vertex base); merging appends segments and `ToMesh` /
  `CaptureFragment` write each index once through the SIMD `OffsetIndices`. Walk 2: `UInt32[]` 170 MB,
  pooled index lists 24 MB. Pooled top-level builds now trim their lists to 262,144 vertices on return.
- [x] **Static-cell object scratch is trimmed.** Walk 2 found a 168 MB `List<WorldVertex>` and a 32 MB
  `List<uint>` held by the thread-static per-object scratch of the static cell builder after one very large
  object. Lists above 262,144 vertices (×3 for indices) are dropped after the cell. Walk 3: gone. `/status`
  `meshBuilds.largestStaticObject` reports the largest object tessellated (vertices, indices, id, kind) to find
  the source.
- [x] **A2. Secondary scene passes.** Probe faces, mirror and water reflection already ran with the cheap
  settings upstream uses for cube snapshots: no SSAO or SSR (`pipeline.cpp:8524`, `8553`, `7343`), sun shadow
  kept, avatars/animesh/particles left out of non-dynamic probes (`llviewerwindow.cpp:5766`), 64 m far clip
  (`RenderReflectionProbeDrawDistance`), local lights kept (`pipeline.cpp:8658`). New: small-batch culling now
  uses the pass's own target height and field of view (upstream sets the view rect to the probe resolution,
  `llviewerwindow.cpp` cubeSnapshot `mWorldViewRectRaw`) instead of the window's. Per-face cost is now
  reported (`auxiliaryPasses.probes.totalMs/averageMs`, `regionProbeFaces`) because the 10% duty cycle pins
  the per-frame probe average whatever a face costs. London City, Release, back to back: 11.5–11.9 ms per face
  with target culling against 11.8–12.0 ms without (`LIBFOPSLOP_SECONDARY_PASS_CULL=0`), about 2%. A face is
  a static-scene submission within 64 m; upstream also renders one face per frame (`doProbeUpdate`,
  `llreflectionmapmanager.cpp:746`). The remaining lever is the per-draw submission cost (renderer-todo G1.3).
- [x] **C3. Settled avatar fragments keep only packed bytes.** A cached `AvatarFragment` kept its `WorldVertex`
  (84 B) and skin (32 B) arrays after its skinned GPU copy (60 B) was made. Once a fragment has been stored for
  5 s unchanged and packed, `AvatarFragmentCache.Prepare` compacts it in place (`CompactInPlace`): the unpacked
  arrays go, a 12-byte `WorldVertexTag` per vertex (object handle, model object handle, material slot) stays,
  and the instance is kept because the remote arena keys resident avatars by reference. Overlays then read the
  fragment through a packed `WorldMeshVertexPart` (`FromPacked`): `PackSkinned` block-copies, picking unpacks
  per vertex (`WorldSkinnedVertexPacking.UnpackVertex/UnpackSkin`; positions exact, normals and colours as the
  GPU sees them, weights clamped as the shader reads them). A changed avatar rebuilds into fresh arrays (a
  compact fragment has none to lend). Only with `DeferRecycling` (parts on). London City, Release
  (walk 3 → walk 4, similar crowd at 91k → 94k fragment vertices): fragment bytes per vertex 210 → 125, used
  191 → 107; 107 fragments compacted releasing 108 MB over the run (`/memory` `avatarFragmentsCompacted`,
  `avatarFragmentCompactedBytes`). Tests `CompactedFragmentsReplayTheSamePackedVerticesFromPackedBytesOnly`,
  `PackedPartsResolveLikeTheirUnpackedVertices`.
- [x] **C1 part: remote uploads read fragment bytes directly.** Every remote overlay upload copied each cached
  avatar's packed bytes into one mesh-sized staging array first; with a crowd that array exceeded the shared
  pool cap and was retained (`LargePackBuffer`, 104 MB in walk 3). `PackRemoteAvatarSegments` now records each
  fragment-backed segment's packed bytes as its source and packs only the rest (animated avatars, region-space
  attachments, uncached builds) into a residual array; whole-buffer, CPU repack, incremental and GPU-copy uploads
  write each segment from its own source (`WriteRemoteVerticesBySegment`, `RemoteSegmentVertexBytes`) into fresh
  storage. London City, Release, back to back with 60–105k remote vertices: repack 1.71–1.76 ms average (max
  29.7) against 2.04–2.82 ms (max 46.7) with the staging copy (`LIBFOPSLOP_REMOTE_DIRECT_SOURCES=0`); the crowd
  was too small that day to show the staging array, which no longer exists when every avatar is cached. Test
  `RemoteUploadReadsFragmentBytesDirectlyWithoutAStagingCopy`.
- [x] **D6 and part of D1: shared build lists were pre-sized for work they never received.** `BuildCore` reserved
  the whole-scene vertex estimate in the pooled `vertices`/`indices` lists before every build, and the return
  trim (`ClearAndTrim`, used + 25%) dropped it again, so each build allocated a fresh array. The static cell
  path writes objects to per-cell scratch (the shared lists get terrain and water only), yet reserved up to the
  2M-vertex clamp: 168 MB of `WorldVertex` plus 32 MB of indices per static build. The 5 Hz dynamic build
  counted 725 worn flexible prims at 384 vertices each (~345k) against ~35k emitted: ~29 MB per build. Only the
  flat static path pre-sizes now (`presizeForObjects`). London City, Release, settled (`/allocations`, same
  window length): 565 → 180 MB/s; last static build 221 → 15 MB; last flexible build 36.5 → 3.2 MB.
- [x] **Legacy material ping-pong.** An object update re-decoded its TextureEntry without the legacy (normal/
  specular) material applied, which differed from the resolved faces the scene held: one revision bump for
  the update and a second when `LoadRenderMaterialAsync` put the same material back, so scripted prims and
  attachments rebuilt their static cell or avatar fragment twice per update. The legacy material cache also
  held only 128 entries and thrashed at busy regions, while `LLMaterialMgr` keeps every material for the
  session (`llmaterialmgr.cpp:364,379`). The decode now applies finished materials synchronously
  (`ApplyCompletedLegacyMaterials`, like cached PBR documents; a cache entry remembers pending ones and
  resolves them on a later hit), finished requests are not refetched, and the cache holds 16,384 entries.
  London City: static face-material revisions 51 → 10 per 15 s window.
- [x] **Mesh LOD requests no longer rebuild avatar overlays; rigged LOD hysteresis.** A worn mesh LOD switch stores
  the wanted `GeometryLod` while keeping the old geometry until the new LOD lands, and that request alone
  invalidated the owner's fragment (then the arrival did again). The overlay draws `Geometry`, so
  `AvatarOverlayGeometryChange` no longer compares `GeometryLod`. Peer rigged LODs also get a 10% distance band
  around each avatar's last choice (`SelectRiggedAttachmentLod(..., currentLod)`, one anchor per avatar so
  every worn part switches together); upstream swaps resident LODs in memory, here a switch refetches and
  re-uploads, a deliberate divergence. London City, settled 15 s windows: `geometryLod` fragment
  invalidations 527 → 0, remote overlay builds 32–55 → 23, remote arena uploads ~400 → 239 MB.
- [x] **BC textures with an unaligned base level never uploaded.** ANGLE validates a compressed image with
  `level > 0 || size % 4 == 0`, so BC1 gradients of 128x1 and 128x2 failed every upload with
  INVALID_OPERATION and retried every 2 s forever (63 failures in 15 s, `textureCache.uploadFailures` lists
  them now). The compressor skips unaligned base levels (`SkipNotBlockAligned`), the first upload level stops
  before an unaligned level, and cached unaligned chains fall back to their RGBA. Live: 0 failures. Tests
  `SkipsBaseLevelsThatAreNotBlockAligned`, `FirstUploadLevelStopsBeforeAnUnalignedLevel`.
- [x] **Allocation and CPU stacks: `tools/tracewalk`.** Reads a `dotnet-trace` capture (GC allocation ticks with
  stacks plus SampleProfiler) through TraceEvent and charges allocations and samples to the innermost
  LibFopSLop frames, which `/allocations` cannot do for thread-pool workers. Usage in `docs/viewer.md`.
- [x] **Texture evict/reload loop.** `QueueRenderAssets` requested every texture of an updated object, drawn or
  not (worn items on proxy/impostor avatars, culled prims), and `ApplyTexture`'s budget then evicted an inactive
  record to make room, which the next update requested again. The scene record cap (4,096) was below the ~7,000
  textures a crowded region references, so it evicted on every arrival. Now the scene remembers ids it evicted
  while inactive (`IsInactiveEvictedTexture`, bounded set cleared on arrival), object updates skip them, and
  `SetActiveTextureIds` queues them as reload requests once an active mesh references them; the record cap is
  32,768 (records hold no pixels after upload; the 1 GB byte budget still bounds memory). London City, settled
  15 s windows (before / skip / skip + cap): textures decoded 488 / 341 / 74, J2K decode time 49.9 / 6.1 /
  5.0 s, GPU uploads 137 / 49 / 6, repeated loads 1,517 / 1,334 / 280. Test
  `InactiveEvictedTexturesAreSkippedUntilDrawnThenQueuedForReload`.
- [x] **G9. Script-animated worn prims rebuilt whole outfits.** Worn-object updates invalidated their owner's
  overlay fragment ~1,370 times per 15 s at London City: scripted colour/glow (`faceMaterials`, 434), prim-cut
  animation (`parameters` 840) and particles (99). Each rebuilt the owner's body and outfit and repacked the
  whole remote arena (22 MB). Upstream marks only the drawable (`LLVOVolume::setTEColor` REBUILD_COLOR,
  `llvovolume.cpp:2350`). Now the scene marks a worn, unrigged, non-HUD prim `VolatileAttachment` at its fourth
  script-animatable change within 10 s (geometry/asset fields from outfit loading are not counted); the flag
  carries across wire updates and routes it through `IsDynamicAttachment`, so it draws from the dynamic prim
  mesh in avatar space like a flexible attachment, and further changes advance only the scene revision.
  Geometry and material arrivals for dynamic attachments no longer bump the owner either
  (`BumpWornGeometryLocked`). The dynamic build's early filter now also admits worn glTF-animated meshes,
  which the overlay already skipped, so they had not been drawn at all. London City, settled 15 s windows,
  before → after: remote overlay builds 70 → 3, remote upload time 470 → 10 ms, mean mesh-upload stage
  8.8 → 4.7 ms, render 47.7 → 40.7 ms; 36 prims marked, 1,154 changes absorbed by the dynamic mesh (30k → 33k
  vertices, last build 24 → 15 ms). Test `ScriptAnimatedWornPrimMovesToTheDynamicMeshAndStopsRebuildingTheOverlay`.
- [x] **G2. The static mesh never stops rebuilding.** Impact **very high** (verified). In the same 30 s the
  static revision advanced by 2,560 and three full static builds ran: 2.1–2.8 s each, 263 MB allocated, pack
  2.3 s, 6 cells rebuilt, 288,831 materials assembled. 236 static cell uploads averaged 44 ms on the render
  thread (max 338 ms; vertex `BufferSubData` average 30 ms). Find what bumps the static revision ~85 times a
  second in a settled scene (texture re-applications from G1 explain only ~5/s; suspect texture-animation,
  moving or flexible objects, or avatar attachments counted as static) and make texture-only changes patch
  batches instead of re-tessellating (D2).
  *Closed 2026-12-17:* London City, settled 15 s window (Release): static revision +328, 7 static builds at
  ~109 ms and 14 MB each, 1–5 objects tessellated and 5–10 cells rebuilt per build, 52 cell uploads totalling
  173 ms. The rest of the churn is genuine scripted content (lights, texture animation, colour). The fixes
  were the per-object static fragments and content reuse, the presize fix and the legacy-material fix above.
- [x] **D2. A texture arrival rebuilt 2,666 objects.** Impact **high** (verified, cause to trace). Last static
  build: 889 ms, 255 MB allocated, `lastStaticReason = texture`, one cell rebuilt, `objectsTessellatedLastBuild`
  2,666, pack 362 ms, object loop 542 ms, material assembly 85 ms for 114,822 materials. A texture that only
  changes an alpha classification should re-run batching for the affected faces, not re-tessellate and repack
  the cell's objects. Also check why one 32 m cell holds 2,666 objects (worn objects or a missing cull?).
  *Closed 2026-12-17:* texture arrivals advance `TextureAlphaRevision` only when the alpha classification
  changes, and static cells rebuild from per-object fragments, so only invalidated objects re-tessellate
  (London City: 1–5 objects per build, ~109 ms). No texture-reason build stood out in the settled windows.
- [x] **Next submission lever, option (1): base-colour texture arrays.** Compressed square base textures of
  128–1024 texels upload into `GL_TEXTURE_2D_ARRAY` pages per shape (format, size, mip count; 4 MB first page
  doubling to 64 MB, up to `GL_MAX_ARRAY_TEXTURE_LAYERS`, 2,048 on ANGLE/D3D11) with `TexStorage3D` and
  `CompressedTexSubImage3D` (`Controls/WorldTextureArrays.cs`, `WorldViewport.TextureArrays.cs`). The world and
  shadow programs sample pages on unit 5 through `sampleBaseTexture`; `uMaterialFlags.x` (shadow `uTextureFlags.x`)
  carries 2 + layer; shader variant key bit 25 folds the test so each variant keeps one base sampler. Opaque
  static and dynamic draws sort by map class, then page, so draws in one page change only a uniform. Ids sampled
  as plain 2D (terrain, emissive, particles, projectors, sky, water normal) stay 2D or are demoted once.
  London City, Release, settled 8 s windows, three rounds each, normal vs one-texture `uvChecker` bound:
  before (bindab1) scene 16.1–18.0 ms, render 29.7–31.0 ms, ~1,640 binds (unit 0 ~1,620); arrays unsorted
  (arrays1, 256 layers, 39 pages) binds unchanged (unit 0 335 + unit 5 ~1,040); arrays sorted (arrays2, 2,048
  layers, 28 pages for 4,855 layers) scene 10.9–11.9 ms, render 21.5–24.4 ms, 881–892 binds (unit 0 ~330,
  unit 5 ~313), against the checker bound of 8.0–9.2 / 17.1–19.5 ms. Pages held 381 MB with 111 MB unused
  (open follow-up in `docs/renderer-todo.md`). Arrays-on and arrays-off captures of the same view match
  (`agent-temp/survey/arrays3`); fixture regression passed. Tests `WorldTextureArrayTests`,
  `BaseArrayVariantsServeOnlyDrawsWithTheSameBaseSampler`, `WorldAndShadowShadersSampleArraysOnlyInTheModernDialects`.
- [x] **G5. 1,244 textures stay at preview resolution indefinitely.** Two causes. (1) The texture service kept
  only 256 completed cache entries, so in a region with 7,000+ textures a preview was evicted right after it
  completed and `UpdateDemand` never found it to refine (`progressiveRefinements` 0, `textureUpgrades` 0 at
  London City, with 40 near and 161 large-bucket previews). Entries now outlive their pixels: over the 96 MB
  byte budget the oldest drop their payload but stay as released entries (decode dimension, preview state,
  delegates), and entries go only beyond 32,768; each trim works down to 75% so one sort serves many
  completions (it was a LINQ sort per completion). (2) The "unknown" bucket was a diagnostics artifact: the
  demand map was cleared at the start of each ~1 s sliced pass, so `/textures` read a half-built pass; it is now
  double-buffered and swapped on completion ("unknown" 1,613 → 31–66). London City after the fix:
  `progressiveRefinements` 244, `textureUpgrades` 326, near/large-bucket previews 0, working set 4.1 GB, repeated
  loads 202. Test `PreviewsCompletedAmongThousandsOfTexturesStillRefineOnDemand`.
- [x] **E1. Event handling cost.** Impact **medium** (partly fixed). `timers.eventMs` was 18,811 ms for 21,039
  events in ~160 s (Ahern, Debug). London City profile (Release): object-change handling fell from 15% to 6% of
  the UI thread after texture/mesh disk-cache work moved to the pool (archive section 12). What remains is
  `SlSessionService.FlushObjectChanges` → `QueueRenderAssets`: per-object texture/material queueing and
  `ApplyTexture` when a texture request completes synchronously. Profile again with `dotnet-trace` before
  changing it.
  *Closed 2026-12-17:* London City streaming phase (Release, dotnet-trace 20 s from 30 s after world select,
  ~25 UI-thread samples per second). `FlushObjectChanges` was 12 samples (~2% of the UI thread). Two other costs
  dominated: (1) `RefreshCloudAppearanceStates` at 13.9% of the UI thread: the 4 Hz universal-bake scan read
  every face of every worn object for avatars whose universal bakes no worn face uses, which never clears.
  `WorldAvatarBakeVisibility.CollectUsedBakes` now caches the mask per face-list instance (a
  `ConditionalWeakTable`; lists are replaced on any material change): 74 → 3 samples. (2) The UI thread blocked
  ~10% of its time on `_avatarStateLock`, which the animation worker holds for its whole tick: animation-state
  events, look-at effects, animation asset results, name-tag flushes and sim attachment counts now try the lock
  and otherwise park their work (`TryEnterAvatarState`/`DeferAvatarState`, latest animation set per avatar),
  applied by the UI pump once the worker is idle (`timers.animationStatesDeferred`). Wait samples ~10% → 0;
  `timers.eventMs` grew 1,214–1,257 ms per 20 s window before and 318 ms after. Test
  `UsedBakesFollowAReplacedFaceList`.
- [x] **E2. Periodic world ticks on the UI thread.** Impact **medium** (verified). `worldTickMs` 14,
  `worldLodMs` 22 (`worldMeshLodMs` 17), `worldMissingTextureMs` 14, 636 KB allocated per tick; 25 animation
  ticks dropped. Each is a visible hitch at 60 FPS. Move the scans to a worker over a snapshot or time-slice
  them to ≤2 ms per frame.
  *Closed 2026-12-17:* London City streaming phase (Release): `worldTickMs` 4–6, `worldMissingTextureMs` 4,
  the LOD/demand pass runs in ≤4 ms slices every 100 ms and drew 3 of 482 UI-thread samples (0.6%) in a 20 s
  trace while rendering drew 75%. `worldLodMs` (307 ms while streaming) is the sum of a whole pass's per-object
  steps across its slices, not a per-frame cost.
- [x] **G8. Animation tick 82 ms.** Impact **medium** (verified, Debug). `animationAvatarMs` 77 for 14 avatars,
  27 dropped ticks; `worldLodMs` 48. Re-measure on Release; if still high, profile per-avatar posing with
  2,623 worn objects (attachment transform updates are the likely cost).
  *Closed 2026-12-17:* Release, London City while streaming: `animationTickMs` 14 on the animation worker
  (`animationAvatarMs` 4, `animationPublishMs` 6, 34 KB allocated per tick), 62 of 475 pumps dropped because a
  tick was still running. The UI thread no longer waits on the worker's lock (E1).
- [x] **E5. Scene submission.** Impact **medium** (verified, Debug). Scene stage 18.7 ms for 394 visible
  batches: draw 6.3 ms, submit 4.8 ms, setup 1.4 ms, 654 texture binds, 1,156 material-uniform calls. Re-measure
  on Release (B1) before working on it; the existing "fewer texture-change events" and "instanced/merged
  submission" items below remain the levers.
  *Closed 2026-12-17 (superseded):* Release, London City, ~2,150 batches per main pass: scene 10.9–11.9 ms,
  ~885 texture binds (base-colour texture arrays, this section). Further submission work is tracked in
  `docs/renderer-todo.md` under "Next submission lever" and "Instanced/merged batch submission".
- [x] **G3. Scene submission at 2,600 batches.** Impact **high** (verified, Debug). 107 ms per frame, 2,275
  texture binds and 11,223 material-uniform calls. 655 fullbright, 273 glow and 454 transparent batches
  (388 static runs from 219 material keys). Re-measure on Release (B1), then apply the texture-change and
  merged-submission items below; 1,808 sorted opaque static draws for 26 cells suggests many small prims with
  unique textures, where texture arrays or atlasing of small textures would pay.
  *Closed 2026-12-17 (superseded):* Release, London City, ~2,150 batches per main pass: scene 10.9–11.9 ms,
  ~885 texture binds (base-colour texture arrays, this section). Further submission work is tracked in
  `docs/renderer-todo.md` under "Next submission lever" and "Instanced/merged batch submission".
- [x] **G4. Shadow, reflection and HUD cost scale with the scene.** Impact **high** (verified). 16.5 + 17.7 +
  12.7 ms per frame for directional shadows, spot/point shadows and the mirror/water reflection; the point
  pass drew 647k triangles. HUD 7.2 ms. Cap these by time budget (skip or stagger captures when the frame is
  already over budget) and drop to cheaper settings automatically.
  *Closed 2026-12-17 (superseded):* those figures were Lusk on Debug. Release, London City, settled: directional
  shadows 1.2 ms, spot/point shadows 0.7 ms, probe capture 1.1 ms, mirror 0, HUD 0.5 ms CPU per frame. The
  remaining cascade-refresh policy work stays in E3.
- [x] **C4. Impostor bake stalls.** Impact **medium** (verified). `impostors.maxBakeMs` 954 ms, 46 slow bakes;
  the last slow bake spent 13.8 ms in a single draw nine frames after an arena upload, i.e. the driver
  finishing the 143 MB buffer copy. C1 should remove most of it; otherwise defer bakes until the arena has
  been drawn once.
  *Closed 2026-12-17:* London City (Release): 352 bakes, worst 39 ms (was 954), 74 over the 10 ms slow mark;
  175 bakes were deferred while uploads ran (`impostors.deferredForUpload`), and the remote arena now rebuilds
  ~3 times per 15 s (G9, C1).
- [x] **B3. Live GPU-bound check not done.** The live A/B (render scale, debug view, shadows, impostors with the
  GPU counter) ran with the Chat tab selected and captured nothing. Re-run `agent-temp/perf-audit/live-gpu.ps1`
  after `selectWorld`. Live Ahern showed a 83 ms frame interval with 36.5 ms CPU render (Debug) and a 43.6 ms
  gap between render callbacks; whether that gap is GPU or UI-thread work decides between sections A and E.
  *Closed 2026-12-17:* CPU-bound. London City (Release, 200 s after login, `agent-temp/survey/gpu-bound.ps1`):
  baseline 21.2 fps, p50 49.3 ms, CPU render 38.2 ms, GPU 3D engine 42.9% (~20 ms/frame); render scale 0.5 cut
  GPU to 31.4% (~15.5 ms) and left the interval at 49.3 ms. Later windows of the same run (debug view 3 onward)
  collapsed to 1–11 fps with CPU render 80–490 ms and are not usable; repeat them separately if needed. Section
  E (CPU) stays the priority.
- [x] **D1. Stop tessellating through `WorldVertex[]`.** Impact **high** (verified by `/allocations`; the
  shared-list pre-size share is fixed, archive section 12: London City settled 565 → 180 MB/s). During
  streaming the top allocations were LOH `WorldVertex[]` 108 MB/s, `byte[]` 52 MB/s, `uint[]` 23 MB/s and
  `WorldVertexSkin[]` 11 MB/s, all on worker threads. Every LOH allocation counts toward gen2. Tessellate
  straight into pooled or arena-backed packed buffers (44 B static, skinned layout for avatars), or at least
  rent the intermediate arrays. This is the same root as the two existing items below ("fragment arrays
  contend", "cell reassembly allocates").
  *Closed 2026-12-17 (superseded):* London City streaming trace (`agent-temp/survey/trace8`): `WorldVertex[]`
  34 MB in 21 s (1.6 MB/s), `uint[]` 35 MB, `WorldVertexSkin[]` 9 MB; `byte[]` (texture decode, cache reads,
  mips, BC output) is 78% of 1,575 MB. Packed static-cell assembly rents (`RentOrAllocatePacked`). Texture-side
  allocation is tracked in D8/D9.

### Fused mip chain for compressed textures (2026-12-17)

`WorldTextureAssetService.CompressWithMipChain` box-filters each mip into one of two pooled buffers and
compresses it immediately, so a texture that gets a BC/ETC2 chain no longer allocates (or carries) its RGBA mip
levels. Before, `BuildMipLevels` allocated 153 MB in 21 s of London City streaming (9.7% of all bytes) for mips
the scene dropped at apply time. Output is byte-identical to the separate path
(`FusedMipChainMatchesSeparateMipsThenCompression`). Textures that do not compress keep `BuildMipLevels`; data
textures that upload as RGBA from a compressed asset regenerate mips with `glGenerateMipmap`, as warm
disk-cache loads (version-4 entries have no RGBA mips) already did.
- [x] **B2. Decide the shipping runtime configuration.** Impact **medium** (investigate). No
  `runtimeconfig` options are set: workstation concurrent GC, default tiering. Try and measure on Release:
  `TieredPGO` (default on) with `TieredCompilation` quick-jit-for-loops/OSR settings for load-time loops,
  ReadyToRun for start-up, `System.GC.Concurrent`, and a larger gen0 budget (`GCgen0size`) so 100–400 MB/s
  build churn causes fewer gen0/gen1 collections. Server GC is probably wrong on 4 cores with 16 GB; measure
  before rejecting. Document how the user launches the viewer (a Debug `dotnet run` pays all of B1 every day).
  *Closed 2026-12-17: keep the runtime defaults.* London City (Release, `agent-temp/survey/gc-ab.ps1`, 150 s
  settle, 30 s window, one launch per config): default 21.6 fps, p95 69 ms, CPU render 37 ms, gen0/1/2 14/9/7;
  `DOTNET_GCgen0size=0x4000000` 9.4 fps, gen0/1/2 9/6/6; `DOTNET_gcConcurrent=0` 7.9 fps, 7/7/7. CPU render
  rose 2.5–3× in the later launches (throttling suspected), but no setting showed a benefit: a larger gen0
  budget only cut gen0 collections 14 → 9. The lever is the 7 gen2 collections per 30 s, triggered by LOH
  allocation (texture decode output, D9). Tools and `tools/start-live-viewer.ps1` launch the Release build (B1).
- [x] **D8. Cached BC textures read RGBA only to drop it.** Impact **medium** (measured 2026-12-17, London City
  streaming, `trace8` allocation ticks): `DecodedTextureDiskCache.ReadLayeredAsync` allocated 280 MB in 21 s
  (18% of all bytes), almost all of it the full RGBA of entries that also carry a BC/ETC2 chain. For those the
  scene keeps only the chain, `HasAlpha`, the alpha-mask verdict and the 1-bit pick mask (`WorldScene.cs:4037`),
  so the RGBA (about 6× the BC1 bytes) is read from disk, sent to the LOH and dropped at apply. Fix: a version-5
  entry that stores the verdict and pick mask after the chain, and a read mode that seeks past the RGBA when the
  host can upload the format. It must be opt-in per request: sculpts (`WorldVolumeMeshBuilder.cs:737`), standard
  bump maps (`MainViewModel.StandardBump.cs:40`), the wearable compositor and terrain PBR read `.Rgba` from
  service results, and the service shares one task between callers.
- [x] **D9. Decoded RGBA output is the largest allocator.** Impact **medium** (same trace):
  `Jpeg2000Decoder.DecodeRgba` output arrays were 467 MB in 21 s (30%). The RGBA lives until the scene applies
  the texture (alpha verdict, pick mask, disk-cache write), then is dropped for BC textures. Renting it from a
  pool needs an owner that returns it after the disk write and apply; the decode-to-BC path could also write the
  cache entry and build the pick mask on the worker and return the RGBA there.
  *Closed 2026-12-17 (D8 and D9):* world texture loads are upload-only (`GetAsync(pixelsRequired: false)` from
  `LoadRenderTextureAsync`, except terrain PBR ids). A compressed version-4 cache entry the context can upload is
  read without RGBA: the pixels stream through a pooled buffer for the alpha-mask verdict and pick mask, and
  opaque entries seek past them. JPEG2000 decodes for upload-only loads write into a bounded pool
  (`TextureImageService` 4 MB × 4 per size, power-of-two byte lengths so rented arrays are exact), which is
  returned once the BC chain, verdict, pick mask and cache entries (full and preview, the preview write moved into
  the decode) exist. A pixel caller that meets an upload-only entry reloads it (`texturePixelReloads`). The asset
  cache's file streams are unbuffered and the decoded cache's use 4 KB (the 64 KB buffers were 133 MB + 63 MB of
  churn). London City streaming, 21 s traces: `byte[]` 1,230 MB (78% of 1,575 MB, trace8) → 361 MB (31% of
  1,171 MB, trace10); decode output ~715 MB → 49 MB (pool misses and non-power-of-two sizes); gen2 collections
  during the window 6 (trace9) → 2. Tests: `UploadOnlyReadsKeepTheChainVerdictAndPickMaskWithoutRgba`,
  `PixelReadersReloadAnUploadOnlyEntry`, `UploadOnlyDecodesMatchPixelDecodesAndReuseTheirBuffers`.
- [x] **C2. Full-detail avatar count against screen coverage.** Impact **medium** (investigate). The LOD part
  is done: worn rigged meshes take one LOD per avatar from `WorldAvatarLodSelector.SelectRiggedAttachmentLod`,
  which matches `LLVOVolume::calcLOD` (RIGGED branch, `llvovolume.cpp:1517`), `computeLODDetail` and
  `LLVolumeLODGroup::getDetailFromTan` (checked 2026-12-17). Remaining: the 12 nearest remote avatars stay
  full detail whatever their size on screen; a full avatar covering a few hundred pixels should be a card.
  Compare with upstream impostor selection (`RenderAvatarMaxNonImpostors`, `LLVOAvatar::isImpostor`).
  *Closed 2026-12-17:* upstream does not card small avatars while fewer than `RenderAvatarMaxNonImpostors` are
  visible: it sorts avatars visible-first, then by pixel area (`llvoavatar.cpp:10830-10866`), and impostors only
  rank > 12 (`shouldImpostor`, 11168) unless within `1 + half size` of the camera (4521). Ours ranked the built
  avatars by distance, so avatars behind the camera held full-detail slots while ones in view were cards. The
  render-time rank (`UpdateImpostorBakes`) now uses `CompareImpostorRank`/`RankImpostorView` (bounding sphere
  against the view cone, `(halfExtent / distance)²`); the build selection stays distance-based so turning the
  camera does not rebuild geometry. Live London City, 45° orbit steps: facing the crowd 0 in-view cards with 2
  out-of-view full avatars; facing away 13 full avatars out of view, 0 in-view cards
  (`agent-temp/survey/rank2`). Test: `FullDetailRankPutsVisibleAvatarsFirstThenLargerOnScreen`.

### Texture arrays for every power-of-two shape (2026-12-17)

`WorldTextureArrayAllocator.IsEligibleShape` now takes any power-of-two shape from 4 to 1024 texels a side; the
square 128–1024 shapes keep their 4 MB → 64 MB pages and the rest start at 1 MB / 32 layers, doubling
(`IsCommonShape`, `RareFirstPageBytes`, `RareFirstPageLayers`). London City census (Release, 200 s settle,
`agent-temp/survey/census1` → `census2`): unit-0 binds 334 → 69, base-array page binds 362 → 501 (pages 31 → 99),
total binds per pass 1,070 → 942; last-frame submit 15.8 → 8.6 ms (single frames, different launches). Page
bytes 539 → 515 MB, unused 165 → 143 MB. Fixture render regression passed; a live screenshot matches the
earlier arrays-off capture of the same view. The bind census (`LIBFOPSLOP_BIND_CENSUS=1`) now reports base,
normal and specular shapes and tags arrayed ones. Tests: `PowerOfTwoShapesUpTo1024UseArrays`,
`RareShapesStartWithSmallPagesAndGrow`.

### D10. Per-snapshot lookup tables off the LOH (2026-12-17)

Every published snapshot built a `Dictionary<uint, WorldSceneObject>` over ~15k objects (~420 KB of entries on
the large object heap) and a `TransformCache` whose `ConcurrentDictionary` nodes were ~100 bytes per resolved
object. `WorldSnapshotIndex.ObjectsByLocalId` now returns a `WorldLocalIdIndex`: an open-addressed table of
source positions (Fibonacci hash, linear probing, 64 KB chunks, last duplicate wins like the indexer), read-only
after construction and implementing `IReadOnlyDictionary`. The transform memo keeps a position-to-slot map
(4 bytes per object, allocated on the first store) into densely appended 256-matrix chunks (16 KB); a slot is
published after its matrix is written, and racing writers waste a slot but store the same value. (A first
version indexed chunks by position, which allocated every 1024-entry chunk a sparse build touched: 103 MB of
chunks against 22 MB of index tables in trace12.) An object from another snapshot resolves against this
snapshot's ancestors without being memoized (the old cache overwrote the shared entry). London City streaming
traces, 21 s: trace10 index ~46 MB on the LOH + ~64 MB of memo nodes; trace13 index 13 MB + memo ~11.5 MB, all
gen0 (snapshot counts differ between runs, so compare the memo:index ratio: ~1.4 nodes → 0.9). Not done:
coalescing snapshot publication (trace12 rebuilt the index ~8 times a second while a crowd arrived). Tests:
`WorldLocalIdIndexTests`.

Same day: avatar bakes load upload-only too (`GetAvatarBakedAsync(pixelsRequired: false)` from
`LoadAvatarBakedTextureAsync`; the scene already released bake pixels after apply). Direct (unpooled) JPEG2000
output fell 75 → 36 MB per 21 s; live: 250 bakes applied, 0 `texturePixelReloads`, self-avatar 1024 bakes
render correctly.

### Slim decoded-texture cache entries (2026-12-17)

The decoded cache (1 GiB) thrashed in London City: every compressed `LFTEX004` entry kept the RGBA base level
(4 B/px) next to a BC chain under 1 B/px, so the region's working set did not fit, and each visit re-decoded
and rewrote ~190 textures a second (trace14: `DecodeAssetBytesAsync` 9.8% and `DecodedTextureDiskCache.WriteAsync`
5.7% of all CPU samples, 26k textures still pending after 80 s). Upload-only loads now write `LFTEX005`
entries: header with the alpha-mask verdict and pick-mask length, the packed 1-bit pick mask, then the
length-prefixed BC levels (~5× smaller). Pixel loads keep writing v4, and a v5 entry reads as a miss for a pixel
caller or a context that cannot upload its format. Second warm run (trace16): textures done at 60 s 2,728 →
9,083, `texturesPending` 0 at 80 s, decode 9.8% → 2.0% and cache writes 5.7% → 1.0% of samples in the 20 s
window. Tests: `SlimEntriesKeepTheChainVerdictAndPickMaskAndMissForPixelReaders`; the classes that set
`WorldTextureCompressionSupport.BcAvailable` now share a non-parallel xUnit collection (a pre-existing race that
the new test exposed).

Rejected the same day: writing entries in place with the magic as a commit marker instead of a temporary file
plus rename. Opening an existing entry with `CREATE_ALWAYS` cost more than it saved (write-side opens ~1.9k →
9.5k samples against ~3.9k saved on rename and exists checks). Kept: the directory is created once and a
successful rename skips the cleanup `File.Exists`.

### Worn objects without geometry (2026-12-17)

`wornWithoutGeometry` was 40 in London City: every one used sculpt type 0 or 128 (LL_SCULPT_TYPE_NONE, plus
the mirror flag) with a sculpt texture, which our decoder rejected as `SculptTopologyUnsupported`. The official
viewer accepts it (`LLSculptParams::setSculptTexture`, `llprimitive.cpp:2173`) and builds it through the normal
sculpt path with clamped edges and the non-sculpt normal rules (`llvolume.cpp:3172-3240, 7308`), which
`WorldVolumeMeshBuilder` already implements for stitching 0; only the topology gates in
`SecondLifeAssetMeshDecoder.DecodeSculpt/DecodeSculptMap` and `WorldVolumeMeshBuilder.AddSculpt` refused it.
Live: `wornWithoutGeometry` 40 → 0 and `meshObjectsWithoutGeometry` 41 → 0, no geometry load failures. Tests:
`SculptTypeNoneBuildsTheClampedPlaneGridIncludingTheMirrorFlag`, decoder assertions in
`SculptTextureDecodesTopologyAndHonorsInvertAndMirrorFlags`.

### A5. Composition mode re-test after A1 (2026-12-17)

- [x] **A5. Correct the "bistable compositor cadence" diagnosis.** The 16.7/33 ms flip recorded in the archive
  was read as an Avalonia timer problem because GPU utilisation was "only" 55–64% — but 60% of a 33 ms frame is
  ~20 ms of GPU work, which cannot fit in 16.7 ms. The flip is a vsync-locked renderer whose GPU cost straddles
  one refresh. `Win32CompositionMode` A/B (fixture, Release): default 27 FPS, `LowLatencyDxgiSwapChain` 37 FPS
  (half the frames under 20 ms), `DirectComposition` 23 FPS. Re-test composition modes after A1; consider
  `LowLatencyDxgiSwapChain` only if nothing in the UI needs window transparency.
  *Closed 2026-12-17.* `LIBFOPSLOP_COMPOSITION` (`Program.ApplyCompositionOverride`) now switches modes without a
  code change. Fixture (Release): default, `lowlatency`, `dcomp` and `swapchain` all hold 16.7 ms (59.8–59.9
  FPS, render ~2.2 ms) and `redirection` 17.0 ms (p95 22.2), so the 27-vs-37 FPS split was the pre-A1 GPU cost
  straddling a refresh. London City back to back (`agent-temp/a5/composition-live.ps1`): default 22.4 / 17.8
  FPS vs `lowlatency` 24.9 / 14.9 FPS, following the CPU performance level (60–71% vs 50–64%), not the mode; the
  frame interval is render time plus ~9–11 ms in every mode. Default composition kept (window transparency
  stays available).

  A5 addendum (same day, `agent-temp/a5/gap-probe.ps1`, 240 frames): the ~11 ms between render time and frame
  interval is vsync wait, not UI-thread work. 187 frames took exactly two refreshes and 40 three; the
  vsync-rounded render time averages 33.8 ms against a 35.8 ms measured interval, so real non-render time is ~2
  ms per frame. Render-time cuts only show up in FPS when they cross a refresh boundary (24 ms → under 16.7 ms).

### D7. Compact decoded mesh storage: measured, not worth it (2026-12-17)

- [x] **D7. Compact decoded mesh storage.** Impact **low–medium for memory** (by reading). `WorldObjectMesh`
  keeps `Vector3[]` positions and normals, `Vector2[]` UVs and `uint[]` indices (72 MB for 1,873 meshes).
  The asset format is 16-bit; keep `ushort` indices for sub-meshes under 65,536 vertices and consider
  quantised normals.
  *Closed 2026-12-17 without a change.* London City (Release, 150 s, `agent-temp/a5/gap/memory.json`): 9,186
  unique decoded meshes hold 35 MB (`meshAssets.meshBytes`) plus 21 MB of sculpt maps. 16-bit indices save ~2
  bytes per index and oct-encoded normals 8 bytes per vertex, about 10 MB in total, against touching every
  `WorldObjectMesh` consumer (builders, picking, physics shapes, flexi, static cells). The managed memory that
  matters is texture payloads and heap fragmentation (D4/D5).

### A3. Overdraw: static depth pre-pass (2026-12-17)

- [x] **A3. Reduce overdraw: sky after opaque, front-to-back or depth pre-pass.** Impact **high until A1
  lands, medium after** (investigate). The sky draws first (0.94 ms GPU) and is then mostly overdrawn; draw it
  after opaque geometry with depth test at the far plane. Opaque static draws are texture-sorted across cells,
  which defeats early-Z. Measure overdraw first (additive debug view), then try (a) coarse front-to-back by cell
  with texture sort inside a cell, or (b) a depth-only pre-pass with `GL_EQUAL` colour pass (the shadow program
  is a ready depth-only shader). With an expensive pixel shader a pre-pass usually wins; re-measure after A1.
  *Done 2026-12-17.* London City (Release, `agent-temp/a3/`): the GPU scene stage was 12–19 ms; at
  `renderScale` 0.5 it fell to 6.5–8.9 ms, so ~7 ms is per-pixel work. Bounding experiments
  (`opaqueStaticExperiment`): the static opaque list cost 9–17 ms GPU, redrawing it after a perfect depth pass
  6.4–7.2 ms, a depth-rejected redraw 1.2–2.8 ms. Strict front-to-back (`opaqueOrder` 1) was worse on both sides
  (GPU +1.4–2.2 ms, CPU scene +5–11 ms from 3.6x the texture changes). Sky-after-opaque was not pursued: the sky
  is 0.57 ms GPU and upstream also draws it first (`lldrawpool.h:57-60`).

  Landed: `DrawStaticDepthPrepass` (main view only) lays down depth for the visible opaque arena batches with
  one depth-only multi-draw before the state-sorted colour pass. Only alpha-mode-opaque, multi-drawable batches
  (no terrain, water or per-batch model transform, so the fragment shader cannot discard) take part; ranges are
  back-face culled (the colour pass culls the same faces or fewer); the world and pre-pass vertex shaders share
  `invariant gl_Position` and the same `uViewProjection * (uModel * p)` chain, and a 1/1 polygon offset keeps
  pre-pass depth just behind, so LEQUAL accepts the same surface. Index ranges are sorted and coalesced
  (`CoalesceIndexRanges`): 1,807 batches → ~315 ranges, which took the CPU cost from +5 ms to neutral.
  Results, four alternating live runs: GPU scene −1 to −5 ms (about −3 ms on average; order-reversed run −1.9,
  −3.4, −5.1), CPU scene equal or lower, London City pacing unchanged (frames are CPU-limited at two
  refreshes). Fixture regression passed (mean 0.007); live screenshots with and without match apart from the
  avatar's idle pose. Switches: `LIBFOPSLOP_DEPTH_PREPASS=0`, `depthPrepass` action;
  `meshBuilds.staticArena.lastDepthPrepassBatches/Ranges`. Tests: `StaticDepthPrepassTests`.

### A4. Dynamic resolution default: closed, stays opt-in (2026-12-17)

- [x] **A4. Turn dynamic resolution on by default, GPU-driven, until A1 lands.** Impact **medium** (verified
  that scale 0.5 gives 44 FPS). It is off by default (`worldDynamicRenderResolution`), so the default
  experience on integrated GPUs is 23–30 FPS. Drive it from the GPU-utilisation estimate or the whole-frame
  timer query, not CPU render time (CPU render was 3.5 ms while the GPU needed 26 ms).
  *Closed 2026-12-17 without a change.* The item was conditional on A1, which has landed (and A3 since). The
  fixture now holds 16.7 ms frames at ~2 ms render in every composition mode; in London City frames are
  CPU-limited at two refreshes (`agent-temp/a5/gap-probe.ps1`: 187 of 240 frames exactly 33.3 ms), so a lower
  render scale rarely crosses a refresh boundary while costing sharpness. The official viewer has no dynamic
  resolution, only the fixed `RenderResolutionDivisor` (default 1, `settings.xml:9596`). The GPU-driven
  controller stays available through `worldDynamicRenderResolution` and the `dynamicResolution` action.

### E6. Dedicated render thread: measured, not worth it now (2026-12-17)

- [x] **E6. Consider a dedicated render thread.** Impact **high, large change** (investigate after B1 and B3).
  A render thread with its own GL context would decouple frames from UI work (E1, E2). Measure first how much
  of the live 43.6 ms render gap is UI work rather than GPU wait.
  *Closed 2026-12-17.* The "render gap" is vsync wait, not UI work (A5 addendum above): over 240 London City
  frames the vsync-rounded render time was 33.8 ms against a 35.8 ms interval, so UI-thread work outside the
  render callback is ~2 ms per frame, the most a render thread could hand back. It would cost a second GL
  context sharing every resource, cross-thread hand-off of every scene/upload structure and Avalonia's
  composition integration. Revisit only if `/frames` shows interval − ceil(render / refresh) rising well
  above ~2 ms.

### E7. Glow mask redraws every blended face: done (2026-12-17)

- [x] **E7. Glow mask redraws every blended face.** Impact **medium**. London City (Release): `DrawGlowMask`
  cost 3.2–4.8 ms CPU per frame for 74 glow draws plus ~230 suppression redraws, 65% of it inside ANGLE's draw
  call (~7 µs each).
  *Rejected on the way:* binding fewer maps in the glow passes (no change; kept because it also cuts variant
  switches); a 32x32 screen-coverage cull of suppression against projected glow bounds (exact, near-plane
  clipped, kept as `glowScreenCull`, but it skips only 2–5 draws there because three glow batches enclose the
  view); sorting and merging the suppression redraws by state (calls 236 → 196, time unchanged 2.9 vs 2.8 ms;
  reverted, the per-call cost does not depend on texture changes).
  *Done:* the upstream design (`lldrawpoolalpha.cpp:249-254`, emissives `:757-833`). After the opaque phase the
  main view clears the scene alpha and adds opaque glow (`DrawOpaqueSceneGlow`); blended faces then draw with
  `glBlendFuncSeparate(SRC_ALPHA, 1-SRC_ALPHA, ZERO, 1-SRC_ALPHA)`, so suppression is free, and glowing blended
  faces add their own glow right after their draw. Other blends in the window (water, particles, avatar joint
  passes) keep the alpha with `ZERO, ONE`, which matches what the old pass suppressed. Once the transparent lists
  finish, overlays restore colour masks without alpha (`RestoreSceneColorMask`) until the glow mask, which now
  only adds particle glow. Frames that draw the water-exclusion alpha mask keep the separate pass (open as E8).
  *Measured* (alternating 10 s windows, `agent-temp/glow/sceneglow-ab.ps1`): `glowMaskMs` 2.23/2.16/2.76 →
  0.24/0.57/0.15 ms with suppression draws 225 → 0; `sceneMs` unchanged within throttling (11.59/11.14/15.12
  vs 11.65/14.48/15.11). Screenshots with the clock frozen differ between modes less than between two shots in
  the same mode (mean abs 0.67 vs 2.29 from animation). Fixture regression passed (the fixture always takes the
  fallback path because it shows the exclusion mask). Switches: `LIBFOPSLOP_SCENE_GLOW=0`, `transparentOrder`
  `sceneGlow`; `drawStats.transparentOrder.sceneGlow*` counters.

### G6. Flexible flag brightness jumps between frames: done (2026-12-17)

- [x] **G6. Flexible flag brightness jumps between frames.** Impact **low–medium, rendering bug**. The waving flag
  at the Lusk entrance was evenly lit in some frames and much darker in others.
  *Cause:* the directional cascades are cached and refreshed on one frame in three (outer tiles in rotation),
  while the flexible mesh swaps on nearly every frame. A flag drawn against a tile captured with its earlier pose
  shadows itself wherever it has swung away from the light. Official renders every cascade each frame.
  *Reproduced offline:* new `wind` diagnostics action (uniform region wind) alternating ±4 m/s on the fixture's
  flexible prim (local id 104), camera at (132,122.5,24.2) → (132,126,22.6), `agent-temp/g6/fixture-gust.ps1`.
  The large brightness swing between gust directions is the flag curling away from the sun and is identical with
  `directionalShadows` off; the bug is the extra 22% dark frames at the same gust direction: 3 of 12 at the default
  cadence, 0 of 12 with `shadowCadence` 1.
  *Fix:* the dynamic mesh build reports `NearestLooseFlexibleDistance` (loose, not worn, flexible prims). While one
  is within the near tile (`_shadowSplit` + 4 m) and a flexible swap is pending, off-cadence frames refresh only
  the near tile from its cached static depth. Fixture with the fix: 0 of 12 dark frames (87 near-flex captures of
  178); without it, 3 of 12. Live London City has no loose flexible prims in range, so the refresh never fired there
  and shadow time was unchanged (2.95/3.18/4.73 vs 3.71/3.12/3.40 ms in alternating windows). Switches:
  `shadowNearFlexible`, `shadowCadence`; `frameLoop.shadowCascades.nearFlexibleCaptures/nearestLooseFlexible`.
  Not yet seen live on a waving flag (Luskwood is off limits for testing); worn flexible attachments still use
  the cadence.

### D4. Attribute the native memory: done (2026-12-17)

Original item: **Attribute the ~3 GB of native memory.** Impact **high for memory** (investigate). Working set minus
  committed managed heap is about 3 GB while GPU textures are 137 MB. Suspects: ANGLE keeping system-memory
  copies of large buffers (arena `BufferData` of 143 MB, static arena 1 M vertices / 4 M indices), render
  targets (2048² shadow atlas, HDR scene, half-res copies, probe cubes, impostor bakes), Skia, and staging
  copies on shared-memory iGPUs. Use VMMap (Microsoft Sysinternals) and the `\GPU Process Memory` counters.
  Measured 2026-12-17 (London City, Release, 200 s, `agent-temp/survey/native-mem.ps1`, `mem1`): working set
  4,208 MB, private 4,155 MB, GC committed 2,468 MB (heap 2,219, fragmented 878), so ~1.7 GB is native. GPU
  Process Memory shared usage is 901 MB, which matches GPU textures (315 MB 2D) plus array pages (~515 MB) plus
  buffers and targets, so most of the native remainder is D3D allocations; ~0.8 GB is still unattributed (ANGLE
  CPU shadows, Skia, stacks). Managed: the census accounts ~0.7 GB of 1.77 GB live (scene textures 315 of
  which 278 MB are compressed payloads of textures never uploaded: 10,538 demanded vs 1,286 drawn; static cell
  cache 104, avatar fragments 99; scene objects ~125: decoded meshes 35, sculpt maps 21, 117k distinct interned
  materials ~47 for 1.08M face slots, object records ~21. The earlier "mesh assets 406" figure charged every
  face slot a full material record; `/memory` `meshAssets.uniqueMaterials` now counts each record once).
  *Inactive payloads done 2026-12-17*: the "never uploaded" payloads were textures that object demand loads but no
  active mesh draws (worn attachments of avatars shown as impostor cards, culled linksets; `/textures?inactive=1&users=1`),
  so they never reached the post-upload release. The scene now evicts a reloadable undrawn texture after 20 s
  (official `max_inactive_time`, llviewertexturelist.cpp:1039) behind the existing inactive-evicted gate. London City
  A/B, 180 s each, back to back: undrawn held bytes 210 → 53 MB, 3,696 evicted (176 MB), 11 reloaded on return, GPU
  texture count unchanged (6,905 vs 6,720). Remaining lever: the gen2 fragmentation (D5) and the ~0.8 GB of
  unattributed native memory (needs VMMap).

Result (London City, Release, 180 s, `/nativememory`, no external tool: `VirtualQuery` over the address space,
`HeapSummary` per Win32 heap, GC committed from `GC.GetGCMemoryInfo`):

| Run | Private | GC committed | Win32 heaps | Other private (VirtualAlloc) | GPU Process Memory shared |
|---|---|---|---|---|---|
| A | 4,088 MB | 2,495 MB | 542 MB | 1,027 MB | 887 MB |
| B | 4,112 MB | 1,485 MB | 569 MB | 2,021 MB | 1,711 MB |

- "Other private" tracks the GPU Process Memory shared usage: on the integrated GPU, D3D11 resources are process
  commit (a run of fully committed 73.5 MB private allocations, read-write). It is mostly GPU textures (253 MB to
  1 GB in these runs) plus render targets, so the lever is the GPU texture footprint, not a hidden native leak.
- Win32 heaps: one heap holds ~540 MB; ~270 MB of it already exists at the login screen. GL buffer objects total
  75 MB (static arena 44 + 16 MB), so ANGLE system-memory copies of our buffers are not the cause. Follow-up D6.
- Undrawn texture payloads (278 MB in the original census) were evicted on a 20 s idle timer, the official
  `max_inactive_time` (llviewertexturelist.cpp:1039): held undrawn bytes 210 → 53 MB, 11 reloads in 3 minutes.
  `/textures?inactive=1&users=1` shows which objects use them (worn attachments on impostor-card avatars and
  culled linksets).

### D5. What holds the rest of the LOH: done (2026-12-17)

Original item: **Find what holds the rest of the LOH.** Impact **medium** (investigate). The `/memory` census
  accounts for roughly 1.1 GB of a 2.6 GB LOH. Add pool sizes to the census (overlay build pools, static
  assembly pool, thread-static scratch) and cap or trim them when the scene is idle.

Result: the unaccounted LOH is mostly free space, not live data. `/memory` `managed.gc` in London City (Release,
server GC, budget level Normal throughout): LOH 900–990 MB after 2 minutes with 300–390 MB fragmentation (33–40%);
the ClrMD heap walk (`agent-temp/heapwalk`, approved tool) found ~720 MB of live arrays in the whole heap, led by the
JPEG2000 sample pool (118 MB, 108 component arrays), compressed texture levels (84 MB), texture loads in flight
(80 MB), static object/cell caches (~90 MB) and Avalonia font tables (36 MB, ten typefaces with fallbacks). Pool
sizes are visible there; no further census field was needed.
- The sample pool now also drops after 15 s without a decode (`/memory` `scene.decoderPoolIdleTrims`;
  `Jpeg2000Decoder.TrimPooledBuffersIfIdle`). London City decodes continuously for at least 4 minutes, so it did not
  fire there; it releases the pool once a quieter region settles. Shrinking the pool itself would trade the memory
  for a 4 MB LOH allocation per component decode.
- LOH compaction stays pressure-driven (`MemoryBudget`): a blocking LOH compaction measured 700–790 ms, too long to
  run on a timer in a renderer. `System.GC.ConserveMemory` was evaluated earlier and rejected (csproj note).

### E4. Static arena upload spikes: measured, paging not worth it now (2026-12-17)

Original item: **Static arena upload spikes.** Impact **medium** (re-measured 2026-12-17). London City (Release):
  vertex `BufferSubData` into the arena averaged 1.4 ms over 2,187 cell uploads, worst 44.5 ms, none over 50 ms
  (`staticArena.uploadSplit`; `vertexSubDataMaxOrdinal`/`MaxBytes`/`Over50Ms` added). One earlier throttled run
  hit 631 ms once. The stall is not size-bound (150 KB and 740 KB writes both took ~43 ms) and the first write
  into the fresh 48 MB buffer was cheap (2.6 ms), so it is ANGLE/D3D11 waiting for in-flight frames that read the
  arena; the arena never grew. A staging buffer + `CopyBufferSubData` only moved the stall into the next draws
  (2026-12-15). Remaining options: two arena buffers alternated per rebuild generation so writes go to the one
  the last frames did not read, or defer cell writes while `gpuStagesAverage` shows the GPU is the bottleneck.

Result: tested whether the write cost follows the arena size (the G1 item 2 hypothesis that ANGLE re-synchronises the
whole buffer after a sub-range write). London City, Release, 150 s each, back to back, new
`LIBFOPSLOP_STATIC_ARENA_VERTICES` initial-capacity override:

| Arena | Cell writes | Vertex `BufferSubData` average | Max | Over 50 ms |
|---|---|---|---|---|
| 1 M vertices (48 MB, default) | 1,371 | 1.01 ms | 37.7 ms | 0 |
| 8 M vertices (384 MB) | 1,329 | 2.56 ms | 60.4 ms | 2 |
| 1 M vertices (48 MB, default) | 1,008 | 1.15 ms | 56.4 ms | 1 |

The cost does grow with the buffer, but by 2.4x for 8x the size, and at the default size it is ~1 ms per write
(about 8 ms per second of render thread while cells stream, ~1% of frame time). Paging the arena into a few-MB
buffers would save under 1 ms per write and add a VAO key to the opaque sort, so it is deferred until a region's
arena grows past ~100 MB (G1 item 2). The 38–60 ms maxima do not follow write size (140 KB writes among them) and
are frame-sync waits.

### F1a. GPU texture budget cliff: done (2026-12-17)

Found while attributing texture reloads (`loadTimeline.textureReloadsRequested`). At quality 1 (auto-selected on
this iGPU, 1 GB GPU texture budget) London City passed the budget at ~90–120 s, and `TryReduceGpuTextureResolution`
halved the dimension limit for every texture. Payloads are released after upload, so each halving needed a reload
per texture, and the new-texture path (a texture that does not fit) halved again before those replacements
landed: 3 reductions in ~30 s, 1024 → 128 px everywhere, 5,264 reloads, GPU textures 1,015 → 94 MB.

Now (official `LLViewerTexture::updateClass` bias ramp, llviewertexture.cpp:526-585, applied to off-screen faces
first in `LLViewerTextureList::updateImageDecodePriority`, llviewertexturelist.cpp:969-973):
- `WorldViewport.SelectGpuTextureCap`: bias 1 caps off-screen textures at limit/8; bias 2 also caps medium/small
  on-screen ones at limit/4; bias 3 halves near/large ones. Textures without demand (bakes, HUD, sky) count as near.
- The view model hands its demand buckets to the viewport each frame (`TextureDemandBuckets`, UI thread only).
- A step waits until the previous one is applied (no active texture above its cap) or 45 s; at bias 3 the old global
  halving is the last resort. The bias drops one step after 60 s under half the budget. GL out-of-memory forces a step.

London City, Release, back to back: before, 3 global reductions (and 2 in another run); after, 0 reductions in 240 s
and 320 s runs, bias 1 → 3 over ~80 s, relaxing to 2, GPU textures 500–1,024 MB, ~1,800–2,200 reloads (most from the
off-screen downscale and its later upgrades). Near pavement stays sharp in screenshots at bias 3.

### F1b. Texture load failures and repeated fetches: done (2026-12-17)

Found from `loadTimeline.textureRepeatedLoads` (assets fetched from the network up to 5–10 times in one London City
session) and the `texture` events:
- **Decode buffer pool returned wrong-sized arrays.** `ArrayPool.Create` pools fall back to the next larger buckets when
  the requested one is empty, so `TextureImageService.RentDecodeBuffer` could hand the JPEG2000 decoder a 2 or 4 MB array
  for a 1 MB image, and the decoder threw "The output allocator returned an array of the wrong length": 272 failed
  decodes in 150 s, each retried later with a fresh network fetch and decode while the texture stayed missing. The rent
  now returns a larger array to its bucket and allocates the exact size. Live: 0 such failures after the fix.
- **403s were not negative-cached.** The texture fetch raises `HttpRequestException` (with `StatusCode`), not
  `GridException`, so `MarkRefused` never ran and 28 refused assets were retried on the 5/15/60 s failure backoff
  (84 failures in 150 s). `WorldTextureAssetService.IsRefusal` accepts both; live: 28 failures, one per asset.
- **Whole-asset demand decodes were not disk-cached.** When a range "prefix" already covers a small asset, or the server
  ignores Range, the asset was decoded at the demand size without a cache entry, so every reload went back to the
  network. Entries are keyed by dimension, so these now write `{id}-{dimension}.rgba`.
- `textureRepeatedLoads.repeatedNetworkLoads` counts network fetches beyond the first per asset.

### Idle flicker: probe irradiance left depth test off: done (2026-12-17)

User report: standing still, every few seconds a lot of the scene vanished for one frame. Rapid screenshots in
London City caught 5–13 single-frame events per 90 s, all the same picture: near trees, cut-out facades, lamp posts
and the worn mesh hair gone, farther buildings showing through. `/frames` draw counts on those frames matched
their neighbours, every event frame had a probe capture, and turning off impostors or the default probe did not
help. The new `glStateTrace` showed the main static pass starting with `GL_DEPTH_TEST` off on exactly the frames
before each captured event. Cause: `UpdateProbeIrradiance` (the cosine irradiance convolution after a probe's last
face) disabled depth test, blending and depth writes and only restored culling through the cache; the main pass
never sets depth test itself and inherited it whenever no impostor bake ran in between (a bake's cleanup
re-enabled it, which hid the bug on most frames). Static opaque geometry then drew in material order without depth
testing. Fix: the convolution restores depth state, and every scene pass starts from an explicit baseline
(`ResetScenePassState`: depth test LEQUAL with writes, blend off, back-face culling, caches resynchronised; five
GL calls per pass). Live: 0 events in 257 screenshots, every traced scene start has depth test on. The earlier
occlusion-proxy fix (section 12) addressed a different, load-time flicker.
New diagnostics: `/frames` `frame`, `kindBatches`, `kindTriangles`, `occludedCells`, `cellReplacements`,
`textureUploads`, `textureEvictions`; `screenshot` events carry `frame`; `glStateTrace`.

### Static layer merging and tint baking: done (2026-12-17)

Renderer-todo "next submission lever" (3). The scene stage was the largest CPU cost in London City (submit ~25 of
~70 ms render, throttled), and a census (`LIBFOPSLOP_MERGE_CENSUS=1`) showed 1,890 opaque arena draws would drop to
~1,030 if batches that share an array page and differ only in base texture and tint merged.
- Tint: static cells move a legacy face's RGB tint into its vertex colours (`BakeStaticTint`); the material keeps
  white RGB and its alpha, so tint-only differences share one canonical material. Linear PBR factors and water keep
  the uniform. Static draws 2,105 → 1,980; timing within noise. `LIBFOPSLOP_STATIC_TINT_BAKE=0` turns it off.
- Layers: assembly orders a cell's opaque batches so materials equal except the base texture sit together, gives
  them a merge group and slots 0–31, and writes each vertex's slot into the spare fourth normal byte. The world
  vertex shader reads the slot's layer from `uMergeLayers0-7` (eight vec4 uniforms, so the variant mirroring needs
  no array support) and the fragment adds it to `uMaterialFlags.x`. The renderer draws a run of one group in one
  page with consecutive index ranges as one `glDrawElements`; in the main view a gap of culled members whose
  textures are in the same page is drawn along. `staticLayerMerge` toggles the draw side,
  `LIBFOPSLOP_STATIC_LAYER_MERGE=0` the assembly side.
- London City: sorted opaque calls 1,766 → 1,377, 1,281 with gap bridging (6 bridged batches joined ~90 runs).
  Twelve interleaved 6 s pairs: median saving 1.1 ms submit, 2.0 ms scene, 1.6 ms render per frame (8/12 pairs
  positive; laptop throttling swung CPU performance 43–103 % during the run). Static geometry is pixel-identical
  on/off (difference maps show only the animated avatar, sky and an animated neon sign); fixture regression passes.
- Rejected: a uniform array per merged draw (the variant group mirrors scalar/vector uniforms only and binds them by
  name), a new vertex attribute (GLES2 contexts stop at index 7) and baking layers into vertices (layers change
  with texture residency, which would force cell re-uploads).

### HUD capture walked every region object: done (2026-12-17)

G1 item 5. The new `/frames` `meshUploadSplitMs` showed the HUD part of the settled London City mesh-upload stage
at 4–8 ms (p95) on ~15% of frames. `meshBuilds.hud`: 506 rescans and 3 real rebuilds per window, 1,034 ms of
capture, 11 ms of signature. While the scene changes (always, in a busy region) the HUD rescans at 4 Hz, and
`WorldScene.CaptureHud` walked every one of ~15k objects up its parent chain, then made a second full pass to keep
region order, all under the scene lock (no contention: wait 0.1 ms, hold 915 ms). It now walks down from the
avatar's HUD attachment roots through the existing child index and returns the subtree in walk order (avatar,
roots before children). Capture 1,034 → 18 ms per window (~2 → 0.03 ms each); HUD stage per frame 0.71 → 0.00 ms
average; HUD icons render as before.

### Texture refill and alpha refresh scanned every active texture and batch: done (2026-12-17)

G1 item 5, London City, Release, settled. `frameLoop.flexibleUploadSplitMs` showed each flexible upload at
5–10 ms, of which ~9 ms was `EnqueueMissingActiveTextures`: every mesh upload (flexible ~3/s, remote overlay,
self, HUD, static) and every frame with an empty upload queue resolved every active texture (thousands, one
scene lock and LRU touch each) to find the few that needed uploading. Now:
- The scene logs every applied texture (`CollectTextureArrivals`, a cursor log like the alpha-arrival log); the
  idle refill checks only arrivals against the active set, plus a full sweep once a second, when the log was
  trimmed or cleared, or after a check stopped at the 32-upload cap.
- Mesh uploads check only the texture ids that mesh did not reference before (`CollectMeshTextureIds`).
Flexible upload 5–10 → 0.25–0.4 ms average; enqueue time 2,771 → 0.3–0.8 ms per ~200 s window.

`RefreshActiveBatchAlphaModes` then showed as the next cost (0.2–3.2 ms per frame, 4.5–7 ms per walk): every
alpha arrival walked every batch of every static cell plus the static mesh's union batch list (~20k entries, not
drawn in cell mode), and a full walk with scene lookups ran every second. Now arrival walks visit only cells whose
lazily built auto-alpha texture set overlaps the arrivals, the union list is skipped in cell mode, newly installed
meshes and cells get a one-time check (skipped when their build-time `TextureAlphaRevision`, now carried on
`WorldMesh` and `WorldStaticCellLayout`, still matches the scene), and the full walk is a 10 s safety sweep.
Total walk time 2,780 → ~640 ms per window, `alphaModes` 0.04–0.11 ms average per frame; 1,320 of 1,347
install checks skipped.

Diagnostics added: `/frames` `meshUploadSplitMs`; `frameLoop.flexibleUploadSplitMs`, `textureRefill`,
`alphaRefresh`, `textureUploadSplitMs`. After this, the upload loop (real ANGLE texture writes) is ~95% of
`textureUploadMs`.

### In-place static cell patches: done (2026-12-17)

G1 item 5. `frameLoop.staticStageSplitMs` (build apply, whole-mesh streaming, cell uploads, release) put the
settled London City static slot almost entirely in cell uploads: ~6 rebuilt cells a second at ~2 ms each, with
the vertex `BufferSubData` 1.15 of 1.41 ms. Of 1,712 assemblies, 608 were Shared (vertex bytes identical to the
previous assembly) and 539 Patched (same fragment layout, a few objects changed: scripted colour, light and
texture-animation content), yet every one rewrote its whole vertex buffer (up to 5.4 MB).

Each assembly now carries a `VertexContentSerial` (equal serial means equal bytes) and, for Patched/Shared, the
base serial it derived from plus `DirtyVertexRanges` from a 1,024-vertex block compare on the build worker
(which also catches layer-merge slot rewrites; more than 3/4 dirty means a whole write). When the GPU cell's
serial equals the base and the vertex/index counts match, `TryPatchStaticCellInArena` writes only the dirty
blocks and the re-sorted indices into the cell's existing arena range and hands the range to the successor.
Settled 60 s, A/B (`LIBFOPSLOP_STATIC_CELL_PATCH=0`): cell uploads 1,244 → 200 ms, 2.61 → 0.55 ms each, vertex
bytes written ~175 → 5.4 MB, 320 of 362 uploads patched. `verifyStaticArena` (GPU readback through
`glMapBufferRange`) found all 64 arena cells (41 MB) byte-identical to their CPU copies after 610 and 822 patches.

Same day, `frameLoop.staticApplySplitMs` (particle sync, selection prune, texture ids, texture enqueue, cell
cleanup) showed each applied static build spending 5.3 of 5.5 ms collecting texture ids from the static mesh's
union batch list on the render thread. The build thread now collects them into `PreparedStaticBuild.TextureIds`
(plus the data/plain subsets) and the render thread only diffs and swaps: apply 5.5 → 1.1 ms, texture ids 0.85 ms.

### Texture array page compaction: done (2026-12-17)

Formerly "Texture array page slack" (deprioritised as low impact). New upload-kind counters
(`frameLoop.textureUploadKinds`: new, larger, smaller, same-size) showed it is not a memory footnote: once the
1 GB budget filled (~150 s into London City), each discard-bias step re-uploaded hundreds of textures smaller
(664 downscales against 671 new uploads in one settled minute). A downscale moves a texture from a 1024 page to a
512 page and leaves a hole, but page bytes are only freed when a page empties, so the budget stayed full and the
bias climbed again (0 → 1 → 2 with page bytes 949 MB, 452 MB of them unused layers).

`WorldTextureArrayAllocator.SelectDrainCandidate` picks the page that frees the most bytes among pages at most
half used, at least 8 MB, whose used layers fit in the free layers of the other pages of their shape. The
renderer (`UpdateTextureArrayCompaction`, once a second) marks it draining (no new layers), drops its inactive
textures and re-uploads the active ones into other pages (payloads reload from the disk cache; until then they
draw from the old layer); the page is deleted with its last layer. Drains start past half the budget when no
streaming backlog is queued, or regardless past 90%; a bias step waits while a drain runs; a drain is abandoned
after 60 s or when the other pages fill first. Paired London City runs at `LIBFOPSLOP_GPU_TEXTURE_MB=600`, 270 s:
compaction on bias 1, 319 downscale re-uploads, 104 MB unused page bytes; off bias 2, 854 downscales, 221 MB
unused. At the default budget one run reclaimed 126 MB (page bytes 556 → 430 MB) with no bias step.
Not possible on this ANGLE build: GPU-side moves (no `EXT_copy_image`; `ANGLE_copy_texture_3d` and
`CHROMIUM_copy_compressed_texture` cannot address compressed array layers).

### Texture upload cost per array layer: investigated, rewrite path avoided (2026-12-17)

Live array uploads averaged ~2 ms per texture (`textureArrays.layerWriteMsAverage`). A render-thread benchmark
(`textureWriteBench`, synthetic BC1, 8 textures per case, fixture) shows the cost is per GL call, not per byte, and
depends on whether the mip level was written before:

| chain | array first write | array rewrite | plain 2D new texture | plain 2D rewrite |
|---|---|---|---|---|
| 1024 (699 KB, 11 levels) | 0.69–0.81 ms | 3.6–3.9 ms | 0.55–0.56 ms | 2.6–3.1 ms |
| 256 (44 KB, 9 levels) | 0.38–0.40 ms | 1.9–2.2 ms | 0.38–0.47 ms | 1.9–2.2 ms |
| 64 (2.7 KB, 7 levels) | 0.26–0.27 ms | 1.5–1.7 ms | 0.30–0.33 ms | 1.5–1.6 ms |

A rewrite costs ~0.2–0.3 ms per level regardless of size: ANGLE's D3D11 backend copies a previously written
level back from GPU storage into its staging texture before applying any sub-image update, even a full one.
`WorldTextureArrayPage.TryTake` handed out freed layers before never-written ones; it now takes never-written
layers first (`FindFresh` prefers pages that still have them). Live London City, 240 s: reused writes cost
6–13 ms each against ~1.4–1.9 ms for first writes (`reusedWriteMsAverage`/`freshWriteMsAverage`), but only 29–122
of ~6,800 uploads hit a reused layer under either order, so the live average did not move measurably. Opening a
new page instead of reusing freed layers while under 75% of the budget was tried and dropped for the same reason.
The same synthetic bench run inside the live viewer costs 1.5–3x the fixture figures (1024 first write 1.5–2.8 ms)
with large run-to-run spread, so what remains is ANGLE's CPU-side per-call staging work inflated by contention
with decode workers and laptop throttling, not a GPU sync. Remaining levers, not pursued: fewer calls per texture
(the 1x1–4x4 tail levels are 2–3 of 11 calls) at a small parity cost, or less decode contention while streaming.
No `EXT_copy_image` on this ANGLE build, so resident textures cannot be moved or downscaled on the GPU the way
`LLImageGL::scaleDown` does (`llrender/llimagegl.cpp:2605`).

### Plain 2D textures in the texture budget: attributed (2026-12-17)

`textureCache.textureArrays.plainCensus` classifies every resident texture outside the array pages by why it is
plain (data map, environment, plain-only caller, demoted, uncompressed, non-power-of-two, over 1024). London City
at 200 s: 813 MB of `gpuTextureBytes`, 572 MB in array pages, 241 MB plain, of which 232 MB are 635 normal and
specular maps (all block-compressed; 325 at 1024 a side hold 213 MB), 6.7 MB uncompressed, 1.4 MB plain-only
callers and 0.4 MB environment textures. Plain textures have no page slack, so nothing is wasted there; data maps
shrink only with a per-texture desired resolution (F1), and arraying them is the bind-count lever (samplers), not
a memory one.

### Texture arrival latency (F1 "attribute a cold-cache arrival"): done (2026-12-17)

`loadTimeline.textureLoadTrace` stamps each world texture's first load from request to first GPU upload. London
City, Release, 150 s after selecting the world, fresh cache directories for the cold run (p50 ms):

| | queue | fetch | decode wait | decode | referenced | upload | total |
|---|---|---|---|---|---|---|---|
| cold, network | 68,049 | 81 | 112 | 30 | — | 1,640 (apply to GPU) | 70,983 |
| warm before, cache | 43,703 | — | — | — | — | 43,576 (apply to GPU) | 89,396 |
| warm after, cache | 8 | — | — | — | 70,680 | 196 | 70,984 |

Findings and fixes:
- Cache hits waited behind network loads. A download slot was held through the decode-slot wait, the adaptive
  window shrank as decodes queued, and a 7 ms disk read sat 43 s in the queue. `DecodedTextureDiskCache` now keeps
  an index of cached world assets (built from the directory listing in the background, updated on writes and
  trims) and `WorldTextureAssetService` routes listed assets to a 4-slot disk-cache lane. A lane load that would
  fetch throws `CacheLaneMissException` before any network work and goes back to the network queue. Without that
  requeue, 329 misses decoding inside the lane held it for most of the run.
- The cache holds one file per dimension, and demand moves textures between dimensions between visits. ~10,000
  warm first loads found only a smaller decode (2,057 entries were 128 px previews) and fetched and decoded the
  asset again. `TryReadLowerCachedAsync` now returns the largest smaller cached decode as a preview, which the
  existing refine path upgrades (refinement and demand upgrades never accept a smaller decode). The official
  viewer likewise shows a cached discard level before fetching more.
- The 1 GB decoded cache held ~4,500 of the 10-15k textures London City demands. The default is now 4 GB
  (`LIBFOPSLOP_DECODED_TEXTURE_CACHE_MB`), against the official viewer's ~4 GB texture share of `CacheSize` 6144 MB
  (`app_settings/settings.xml`).
- Dimension probes opened ~67k missing files per warm login. The index now records which dimensions and kinds
  exist per asset (`IndexBit`), so reads skip absent files: 64-70k skipped, 32-36 not found.
- Slim (BC-only) entries were refused until the World view's GL context confirmed BC, so ~1,000 early warm reads
  went to the network. They are now read before confirmation on hosts that have not reported "no S3TC"
  (`CanUploadOrUnconfirmed`, the same assumption the decode workers make).

Result, warm London City at 150 s: 6,958-6,993 textures resident (3,377 with the first lane version and no
requeue), 386 decodes (548 before the BC fix), 1 lane miss of 10,900.

Fetch window: a download slot used to cover probe, fetch and decode, with a 4-16 window adapting on end-to-end time.
The official viewer keeps fetch concurrency separate from decode, with up to 40 texture requests in flight without
pipelining and 100 with it (`lltexturefetch.cpp:231-234`). A slot now ends when its fetch completes
(`ReleaseSlotAfterFetch`), the window (4-32) adapts on fetch time, and new fetches wait while 48 fetched codestreams
await decode.

A cold CPU trace taken under the old scheme (`dotnet-trace`, 20 s at 40 s in) put the JPEG2000 pipeline at ~15% of
samples and BC compression at ~4%, with idle pool threads at 32%. Under the new scheme the window runs at 32 and the
decode backlog stays full (decode-slot wait p50 1.5 s), so decode CPU is the limit. Three back-to-back cold A/B
pairs (`LIBFOPSLOP_TEXTURE_FETCH_SLOTS=legacy`) were dominated by thermal drift: the first run of each pair won
whatever the mode (1,907/1,649 resident at 120 s for legacy-first/new-first, then 576-1,039). The CPU reported 55%
`% Processor Performance` while idle, so the throughput gain is unmeasured on this machine.

Still open:
- Cold arrivals are decode-bound (~6 shared work-budget workers; F2 below). The fetch-window change still needs a
  cool-machine A/B.
- Every arrival then waits for its geometry (`referenced`), which is object and static-cell streaming.

### Static cell reassembly allocations: closed (2026-12-17)

The item expected ~35 MB of large-object-heap arrays per reassembly. London City, settled (120-200 s), one sample
every 10 s (`meshBuilds.staticAssembly`): reassemblies are Patched or Shared (0 Full, 2-7 Patched and 0-5 Shared
cells per build, ~1 build/s), and each build allocates 0.5-5.3 MB (`lastAllocBytes`), with 0.2-9.4 MB served from the
retired-buffer pool (`lastPooledBytes`). In-place GPU patches (above) also stopped those cells re-uploading. What is
left is a few MB/s against the 100+ MB/s allocation rates of earlier rounds; full initial builds are dominated by
tessellation and fragment packing (`lastStaticPackMs`).

### F2. Decode, mesh, protocol and start-up audit: done (2026-12-17)

Cold-cache London City CPU profile (Release, `dotnet-trace` SampleProfiler, 20 s at 40 s after selecting the world,
`tools/tracewalk cpu`). The texture decode job (`DecodeAssetBytesAsync`) was the largest CPU consumer: JPEG2000
decode 72% of it (tier-1 code-blocks 62%, DWT 24%), BC compression 28%. Mesh and sculpt decode, UDP receive,
LLSD and terrain decompression were each at most 0.1% of samples.

Fixed:
- **BC1 encoder 1.8x faster, bit-identical.** The SIMD path de-interleaved each row with two shuffles and two
  widenings, re-broadcast the palette per row and pulled indices out lane by lane, and the endpoint search was
  scalar. One 32-bit lane per pixel now gives channels by mask and shift, the endpoint pixels are the first lanes
  holding the min/max luma (the scalar loop's strict comparisons keep the first), the palette is broadcast once
  per block and each row's indices pack with one multiply-and-sum. 600 London City textures (1.5 GB RGBA): 1.69-1.86
  s → 0.95 s, same output hash; the scalar-vs-SIMD tests still match. In the live profile BC compression went from
  28% to 8% of the decode job.
- **No decoder helper threads when the budget is saturated.** `Parallel.For` in tier-1 and the DWT runs on the
  thread pool outside the world work budget, so during a streaming backlog two threads per large image only
  spun and oversubscribed: a 6-worker run over 2,627 cached codestreams (cap 1024) used 286-398 s CPU with two
  threads per large image against 234-288 s with one, for the same wall time. `TextureImageService` now passes
  one thread unless the budget has an idle slot and nothing waiting (`WorldWorkBudget.HasIdleSlot`); the spin and
  wait samples under `DecodeCodeBlocks`/`ForRanges` (~9% of the decode job) are gone.
- **Persistent avatar overlay helpers.** `RunAvatarWorkUnits` started up to three new threads per avatar overlay
  build (`Thread.StartCore`, 434 samples in 20 s). `WorldHelperThreads` keeps parked helpers that concurrent
  batches take separately; the caller cancels the helpers' budget waits and waits for them in a `finally`.

Not changed:
- `Tier1Decoder.AllocateBuffers` clears the code-block data and flags (5% of decode), and the DWT copies each row
  and column strip before lifting (the memmove under `Decode97`, mostly tile reads from memory). Both follow
  OpenJPEG (`opj_t1_allocate_buffers`, `opj_v8dwt_interleave_h/v`) and stay for upstream parity.
- Start-up is 2.8-2.9 s warm (5.1 s on a cold disk) to diagnostics ready. Our code is ~0.4 s of it (XAML, theme);
  D3D11 device creation is ~0.6 s and the rest is runtime start and JIT. ReadyToRun would need a publish step
  instead of the `dotnet build` output the tools launch.

### E8. In-pass glow on water-exclusion frames: measured, not needed (2026-12-17)

Frames that draw the water-exclusion alpha mask before the refraction copy keep the separate glow pass (E7), and
that fallback lacks the particle and classic hair/skirt glow suppression of the in-pass path (parity O15). New
counters `transparentOrder.sceneGlowPlannedFrames`/`sceneGlowWaterFallbackFrames` (under
`renderer.meshBuilds.drawStats`), live, Release, 10 s per camera direction after settling: Ahern (coastal)
981 planned frames, 0 fallbacks; London City 379 planned, 0 fallbacks. The fallback needs a water-exclusion
surface in view (invisiprims hiding water, e.g. inside boats). Not worth the extra pass ordering until content
shows it; the counters say when. The idea if it is needed: write opaque glow after `RestoreSceneAlpha`, redraw
suppression only for the pre-water list and run the post-water list in-pass.

### Merge-group page affinity: tried and reverted (2026-12-17)

Static layer merging draws a merge group's members that share an array page and a contiguous index range as one
call. London City (Release, settled, `LIBFOPSLOP_MERGE_CENSUS=1`, three 10 s rounds): 1,772-1,784 opaque arena
draws, 1,178-1,216 merge runs, 957-976 distinct (group, page), 860-870 distinct (group, texture shape), 690-699
groups. New census fields attribute each run broken at an index gap: `gapOtherShape` 142-145 (a member of another
texture shape between them), `gapSameShape` 55-63 (same shape, other page), `gapUnarrayed` 1-2, `gapOther` 20-21.

Tried: placement that sends a texture to the page holding a group mate of the same shape (group ids collected on
the build thread with the static build, pages noted at upload and at apply time for resident members, falling back
to fresh-first placement). It was used for 2,795 placements, but runs (1,194-1,198 vs 1,178-1,179 without) and
(group, page) pairs (972-976 vs 959) did not drop. Why: reassembly renumbers groups about once a second, so the map
churned past a 65k bound within minutes; a texture appears in groups of many cells but has one page; and the
mates that matter were often resident already in other pages, which only a re-upload could fix. Reverted.

Also tried: ordering members by (size, alpha) instead of size alone, since BC1 and BC3 pages differ. Kept (free and
correct), but `gapOtherShape` did not move: the shapes that interleave come from uploads at another size than the
asset (per-texture demand cap and discard bias), which the build does not know.

The remaining lever is to make the uploaded shape predictable at assembly (e.g. one demand cap per merge group) or
to reassemble a cell when its members' uploaded shapes settle; neither is cheap, against ~200 calls (~2-3 ms).

Material table census: if fullbright, emissive mask, glow, shiny, specular colour/strength/glossiness, environment
intensity, alpha cutoff and the legacy material id came from a per-slot table instead of the merge key, the
1,568 mergeable draws would form 749 (cell, page, key) groups instead of 821 (`relaxedGroups`; 747 with opaque and
masked together, `relaxedAlphaGroups`). Not worth a uniform-table rework: a cell's draw floor is set by how many
array pages its textures span.

### Material uniform calls (2026-12-17)

London City (Release, settled) issued ~9,200 material glUniform calls per frame for ~2,150 visible batches
(`drawStats.materialUniformCalls`), with sceneSetup ~3 ms and sceneSubmit ~11 ms. The new per-slot split
(`materialUniformCallsBySlot`) showed the four secondary UV transforms and their rotations (normal,
metallic-roughness/specular, emissive, occlusion) at ~4,500 calls: legacy materials mirror the base transform into
them, so every base-transform change between draws cost ten more calls, though the fragment shader reads each only
under its map's flag (`uMaterialFlags.y`/`.z`, `uEmissiveTextureEnabled`, `uOcclusionTextureEnabled`).

Changes: those transforms (and `uNormalScale`, `uOcclusionStrength`) are set only when their map is bound
(terrain's occlusion-unit ramp samples at its own coordinates); `uBaseTexel` only for the emboss bump branch,
which also skips a texture lookup per draw; and `uTextureScale` + `uTextureOffset` became one `vec4
uTextureTransform`. Calls per frame 9,171 → 4,818 → 3,528. Two back-to-back A/B pairs swung with throttling (51-88%
`% Processor Performance`); scaled by it, sceneSetup fell ~40% and sceneSubmit ~25%. The fixture render regression
passed (the `beam`/`reflection` views vary run to run with or without the change).

Left: `MaterialFlags` (~870, carries the array layer per unmerged draw), the base transform and rotation (~760 and
~470: unbaked batches interleaved with baked identity ones), then colour/specular/glow (~140-210 each).

### Program switches from 2D base textures (2026-12-17)

`switchesByPass[].keyBits` (new: per variant-key bit, how often it differed across a switch) showed London City's
transparent pass switching program on ~40% of its draws, glow ~20%, and bit 25 (base texture in an array page
versus plain 2D) in 59% of transparent switches and most opaque ones. `LIBFOPSLOP_PLAIN_DRAW_CENSUS=1` (new
`plainCensus.drawnReasons`) put ~64 of ~85 plain-2D base draws per frame on one texture: the blank IMG_WHITE
(`indra_constants.cpp:53`), which content also sets as the specular map, so it is a data texture and never enters
an array page. The rest were other data maps used as a base (~22 per frame) and a few uncompressed textures.

Changes: (1) the variant key treats the base-array bit as don't-care for untextured draws (it keeps the bound
variant's), since `uMaterialFlags.x` is read only behind `x > 0.5`; alone this changed nothing measurable. (2)
Uploads whose texels are all opaque white (`WorldTextureCompressor.IsOpaqueWhite` on BC1/BC3 blocks, or the RGBA, up to
256x256) are flagged, and `BindTexture` leaves them unbound as a prim base, specular/ORM, emissive or occlusion
map; the shader's no-map value is 1.0, so the image is unchanged (live `whiteMaps` capture A/B mean 0.91 against a
no-op control's 1.07). (3) The opaque state sort's map class (`DrawMapClass`) counts such maps as absent;
without it static opaque bit-23 switches doubled.

Result, transparent switches per draw 40% → 24.5%, glow ~20% → 14%, static opaque ~0.8% → 0.7%. Back-to-back A/B
of (1)+(2) (two pairs; `% Processor Performance` 53-63%): render 36.3/43.2 → 27.9/30.5 ms, submit 14.5/15.3 →
10.7/12.1 ms, about 13-15% after scaling by processor performance. Remaining switch drivers in the transparent
pass: the in-order emissive (alpha-only mask pass) draws, ~45% of its switches and matching the official
per-group `renderEmissives` (`lldrawpoolalpha.cpp:843-847`), and map-class changes between depth-sorted neighbours.

### C1. Remote-avatar arena re-uploads: done (2026-12-18)

Original item (renderer-todo C1): each change repacked the whole remote arena, 143 MB per upload and a fresh
122 MB pack array per build in Ahern. By this round the pack allocation was already gone (direct fragment
sources plus the retained `LargePackBuffer`: 0.5 MB per build in London City), and always-repack stays the
default (an orphaning repack averages 1.6 ms, max 8 ms, against 15 ms for one in-place `BufferSubData` on ANGLE).
The remaining churn was the trigger: London City, settled, 18-20 remote rebuilds per 15 s, all with reason
`animesh`. Any animesh in the region starting or stopping an animation bumped `AnimeshPaletteRevision`, the remote
and self overlays rebuilt on it, and the builder folded that revision into the fragment cache's filter key, so
every cached avatar fragment was dropped and the whole crowd rebuilt. Only worn animesh affects the overlays (they
leave a worn animesh to the dynamic mesh). Now the builder folds a per-wearer hash of worn animesh ids into that
avatar's fragment revision, and the self/remote triggers compare `WornAnimeshSignature` (the worn subset of the
palette keys, recomputed only when the revision moves); the static and dynamic meshes still follow the full
revision. London City back to back, settled 15 s windows, before -> after: animesh rebuilds 18-20 -> 0, repacks
18-20 -> 0-1, uploaded ~490 MB -> 0-8 MB, remote build allocation ~250 MB -> 3-26 MB. Test
`AnimeshPalettesInvalidateOnlyTheWearersFragment`. Per-avatar buffers stay rejected (VAO switch cost, header of
`WorldViewport.RemoteAvatars.cs`).
