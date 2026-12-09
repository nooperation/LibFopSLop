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
- [x] **Flexible-only static rebuilds are now throttled.** `QueueMeshBuild` no longer lets `flexibleDue` bypass the adaptive interval; a region containing a single flexi prim used to rebuild and re-upload the entire static mesh back-to-back (only bounded by the build itself). Flexible prims now refresh on the same 3×-last-build, 1–10 s cadence as other structural rebuilds; camera movement still bypasses.
- [x] **P5 partial**: transparent overlay groups now merge per material and avatar root instead of per object, and opaque groups already merged per material. Live remote-avatar batches fell from ~3,600 to ~1,100 at comparable vertex counts. Avatar impostors/complexity limits and per-avatar material batching across roots remain open.
- [x] **P6 already fixed in the tree**: both `DecodeTextureToPng` and `DecodeTextureToRgba` use `using` for the decoded `SKBitmap`.
- [x] Fixed the seven overlay tests left failing by the pulled GPU-skinning change (they now resolve the fallback palette before asserting world positions, and no longer expect pose changes to bump `AvatarGeometryVersion`), plus a stale `SceneEntity` velocity expectation in `SessionTests`. 312 Avalonia + 1,133 core tests pass; zero-warning build.
- Next up: **P3** release full CPU RGBA after GPU upload (or keep a small mip) and convert scene-cache eviction to a true O(1) LRU; **P7/section 1** per-cell static rebuilds, per-object geometry cache and terrain-per-patch caching; **P5** avatar impostors/complexity limits; **section 1** move flexible and terse-moving prims to a dynamic per-object path.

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

- [ ] **P1 — Stop rebuilding avatar overlays to animate them (H, both).** Animation currently re-poses every attachment
  vertex on the CPU and rebuilds and re-merges the whole overlay mesh (31 times a second for self, about 2 times a
  second for the crowd). Do GPU skinning instead (section 6): upload bind-pose avatar and attachment meshes once, and
  per tick upload only joint palettes (about 110 × 64 bytes per avatar) and rigid attachment matrices. This removes
  about 85% of all allocations.
- [x] **P2 — Until GPU skinning lands: reusable, pre-sized buffers in the overlay builder (H).** Pre-size vertex and index
  lists from known geometry counts, rent from `ArrayPool`, and have `MergeGroups` write into one destination instead
  of copying per group. Cache merged-batch topology, which does not change while only poses change.
- [ ] **P3 — Fix texture thrash every 60 s (H, smoothness + load).** `WorldScene.ApplyTexture` evicts in arrival order
  once its 1 GiB CPU-side RGBA store fills (`WorldScene.cs` ~1046–1064). Textures that are still in use get dropped,
  re-requested, re-decoded and re-uploaded: the scene texture count oscillates 272 → 191 → 243 and p99 spikes to
  86 ms. Each eviction also runs an O(n) LINQ `Where`/`MinBy` under the scene lock. Instead:
  - stop keeping decoded RGBA on the CPU after GPU upload, or keep only a small mip;
  - make eviction usage-based, using textures referenced by visible batches;
  - use an O(1) LRU structure.
- [x] **P4 — Enforce the GPU texture budget (H, iGPU).** 2.15 GB is resident against a 1 GiB constant. Find why the trim
  doesn't apply (pinned or in-use textures?) and add downscaling (higher discard) under pressure. Otherwise the
  laptop's shared memory will page.
- [ ] **P5 — Remote-avatar draw calls (M–H, frame).** 1,959 batches for 11 avatars means attachments aren't merged per
  material. Merge per avatar and material, and add impostors past N avatars (section 6).
- [x] **P6 — Dispose SkiaSharp bitmaps after J2K decode (L–M).** `SKNativeObject.Finalize` takes 1.5% of sampled
  thread time: `TextureImageService.DecodeTextureToRgba` leaves `SKBitmap`s to the finalizer. Use `using`, or decode
  straight into a pooled RGBA buffer.
- [ ] **P7 — Static scene build allocates 230 MB per build (H, load).** See section 1; per-cell incremental builds plus
  pooled buffers.

## 0. Measure first

- [ ] **Per-stage frame profiler (H, both).** `WorldFrameTimer` only records total interval and render-callback time.
  Add CPU timings per stage: sky, shadow cascades, spot/point shadows, probe capture, mirror, opaque, transparent,
  particles, post/bloom, texture upload, mesh upload. Add GPU timings via `EXT_disjoint_timer_query` where the host
  exposes it. Report everything in `/status` and an optional on-screen overlay. Count GC collections per second too.
- [ ] **Load timeline metrics (H, load).** Record time from region entry to first terrain, first objects, 90% of objects
  drawn, and textures pending→downloaded→decoded→uploaded. Also record mesh build ms, bytes allocated, and the build
  reason (`_lastMeshBuildReason`). Without these numbers, load-time work is guesswork.
- [ ] **Live benchmark script (M).** Log in as badcoder at a busy region and a sparse region, for both a cold and a warm
  disk cache. Record the load timeline and frame statistics, and keep the results in this file next to the dense
  fixture benchmark (`LIBFOPSLOP_WORLD_FIXTURE_DENSITY`).

## 1. Stop rebuilding the whole region (biggest load and hitch win)

`WorldViewport.QueueMeshBuild` (WorldViewport.cs ~1146–1230) re-runs `WorldMeshBuilder.Build` over the full snapshot,
re-packs every vertex in `PrepareMesh`, and re-uploads the whole static buffer whenever:

- the camera moves 4 m, because CPU draw-distance culling is baked into the mesh;
- any flexible prim exists, every `FlexibleRebuildSeconds` = 0.2 s (five full-region rebuilds per second);
- any structural change occurs, at 1–10 s intervals;
- any texture arrives, at most every 30 s.

The viewer instead marks only dirty `LLSpatialGroup`s (`gPipeline.markRebuild`, `pipeline.cpp:3104`) and
time-slices `rebuildPriorityGroups` / `updateGeom` (`pipeline.cpp:2830`).

- [ ] **Spatial cells with their own buffers (H, load + frame).** Split static geometry into region cells (for example
  32 m × 32 m, or an octree like `LLSpatialPartition`). Each cell owns a VBO/IBO and batches, plus a bounding box for
  culling. An object change dirties only its cell, and only dirty cells rebuild and re-upload.
- [ ] **Per-object geometry cache (H, load).** Cache tessellated prim faces by
  `(shape parameters, LOD, sculpt/mesh asset id)`, the way `LLVolumeMgr` / `LLVolumeLODGroup` share volumes
  (`llvolumemgr.cpp:117–305`). Cell rebuilds then only transform and pack cached geometry. Today every build
  re-tessellates every prim (`SecondLifeSceneGeometry.cs` ~528–568).
- [ ] **Draw-distance culling at draw time, not build time (H, frame).** With cells, the camera moving 4 m becomes a cell
  visibility change and needs no rebuild. Remove the `cameraMoved` rebuild trigger.
- [ ] **Move flexible prims and moving objects to a dynamic path (H, frame).** Like the viewer's active drawables, put
  flexi prims, physical or scripted movers, and terse-updated objects in a small dynamic partition. Draw it with a
  per-object `uModel` matrix (already in the shader); flexi vertices update in a small streaming buffer. A terse update
  then changes a matrix, not the region mesh.
- [ ] **Texture/material changes must not rebuild geometry (M, load).** Resolve texture handles at draw time from the
  material slot. A texture arrival should only swap the bound texture (the `textureChanged` path in `QueueMeshBuild`).
- [ ] **Terrain built per patch, once per patch revision (M, load).** Terrain is regenerated in every scene build today
  (`SecondLifeSceneGeometry.cs` ~318–380).
- [ ] **Progressive appearance (H, perceived load).** Publish cells as they finish, nearest to the camera first, instead
  of keeping the old mesh until the full replacement is uploaded (`WorldViewport.cs` ~4732–4848).
- [ ] **Time- and byte-budgeted uploads (M, frame).** `StaticUploadBytesPerFrame` is a fixed 8 MiB. Derive the budget
  from remaining frame time, as `LLViewerTextureList::updateImagesCreateTextures` and `createObjects(max_dtime)` do.
- [ ] **Compact vertex format (M, both).** `PrepareMesh` packs 18 floats (72 bytes) per vertex. Use half-float UVs,
  packed normals and tangents (`INT_2_10_10_10_REV`) and byte colors, targeting about 32 bytes. This halves upload
  bandwidth, VRAM and vertex fetch, which matters most on iGPUs.
- [ ] **Allocation-free builders (M, load).** Pool `List<>`/arrays (`ArrayPool`), drop the per-build `ToDictionary`
  and LINQ ordering (`SecondLifeSceneGeometry.cs` ~328–337, 570–575), and pack directly into upload buffers.
- [ ] **Hardware instancing for identical shapes (M, frame).** With the shape cache, repeated prims (fences, tiles,
  foliage) can use `glDrawElementsInstanced`, which GLES 3.0 supports. Today only exact duplicates are merged
  (`SecondLifeSceneGeometry.cs` ~450–500).

## 2. Level of detail

- [ ] **Prim volume LOD by projected size (H, both).** Port `LLVOVolume::computeLODDetail` / `calcLOD`
  (`llvovolume.cpp:1469–1651`): detail scales 1, 1.5, 2.5 and 4, chosen from distance, radius and
  `RenderVolumeLODFactor`, with hysteresis. Profiles currently use fixed segment counts
  (`WorldVolumeMeshBuilder.cs` ~475–505).
- [ ] **Mesh asset LOD by projected size (H, load + frame).** `WorldGeometryAssetService` always decodes LOD 2. Select
  lowest, low, medium or high per object the way `llvovolume.cpp:565, 1651` does, and swap LOD when the object's
  projected size changes.
- [ ] **Fetch only the needed mesh LOD (H, load).** Fetch the mesh header first, then HTTP Range-request only the
  selected LOD block from GetMesh2, as `LLMeshRepository` does (`llmeshrepository.cpp:424, 2391`). Today the whole
  asset is downloaded and decompressed.
- [ ] **Lower-detail geometry for shadow passes (M, frame).** Render shadow casters at a coarser LOD and skip small
  casters.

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
- [ ] **Shader permutations instead of one uber-shader (H, frame).** The main fragment shader branches at runtime over
  up to 8 point lights, several 3×3 PCF shadow loops (cascade, spot, point, mirror), probes and PBR
  (WorldViewport.cs ~1869–2780). Compile `#define` variants per enabled feature and material type, so Low-tier and
  simple-material pixels skip the cost entirely.
- [ ] **Render resolution scale and dynamic resolution (H, frame on iGPU).** Add a `RenderResolutionDivisor`
  equivalent (`pipeline.cpp:868–876`), plus optional dynamic scaling that targets a frame time.
- [ ] **Skip post-processing when unused (M).** When neither MSAA resolve nor bloom is needed, render straight to the
  backbuffer. Run bloom at half or quarter resolution (WorldViewport.cs ~3529–3591).
- [ ] **Frame cap, vsync and background throttling (M, both).** The fixture benchmark rendered uncapped at 143 FPS.
  Add an FPS limit and vsync option, and throttle to a low rate when the window is unfocused or minimized, so the
  laptop doesn't burn CPU and GPU time on frames nobody sees.
- [ ] **GPU texture budget from VRAM, with a discard-bias feedback loop (H, iGPU).** `MaximumGpuTextureBytes` is a fixed
  1 GiB (WorldViewport.cs:30). Derive it from detected memory and raise a discard bias under pressure, as
  `LLViewerTextureList` / `sDesiredDiscardBias` do (`llviewertexture.cpp:495–639`).

## 4. Asset loading

- [ ] **Persistent per-region object cache (H, load on revisit).** `SimMessages.HandshakeReply` always reports an empty
  object cache, and `ObjectController` keeps CRCs only in memory, so every visit re-downloads every object. Port the
  `LLVOCache` idea (`llvocache.h:244–291`): persist full object updates per region keyed by local ID and CRC, and
  advertise the cache in RegionHandshakeReply. `ObjectUpdateCached` hits then load from disk instantly, and only
  misses use `RequestMultipleObjects`.
- [ ] **Faster JPEG2000 decoding (H, load).** `TextureImageService` decodes every texture at full resolution with
  managed CoreJ2K through SkiaSharp. Evaluate native OpenJPEG (P/Invoke) and decode only up to the needed discard
  level. This is likely the single largest asset-load cost.
- [ ] **Store decoded textures in the disk cache (H, warm load).** `AssetDiskCache` stores raw J2C, so warm starts still
  pay the full decode. Add a second-tier cache of decoded RGBA at the capped resolution, or GPU-compressed data.
- [ ] **Remove SHA-256 hashing on every cache hit (M, warm load).** `AssetDiskCache` hashes the full file on each read
  (~65–84). Verify on write, and on read check only length plus a cheap checksum.
- [ ] **Progressive textures with HTTP Range requests (H, load).** Request the first discard levels' bytes first, show a
  low-resolution version, and refine only for large or near faces (`lltexturefetch.cpp:1388–1483`). Today whole
  assets are fetched (`InventoryClient.cs` ~651–695).
- [ ] **Prioritize fetches by on-screen pixel area (H, perceived load).** Compute each texture's maximum virtual size
  from faces drawn last frame, as `LLViewerFetchedTexture::processTextureStats` does, and re-prioritize the queue
  about once a second. `WorldTextureAssetService` only has a binary `prioritize` flag. Drop or deprioritize
  off-screen requests.
- [ ] **Cap texture resolution by need, before decode (H, load + VRAM).** Today the only limit is 4096 px, applied after
  decode (`WorldTextureAssetService.cs` ~13, 167–180). Use the tier cap and pixel-area demand to pick the decode
  discard level.
- [ ] **Bounded, prioritized decode worker pool (M, load).** Each decode currently runs as its own `Task.Run` with no
  limit. Use a priority queue drained by `ProcessorCount - 1` workers, so the nearest and largest textures decode
  first and the UI and render threads are never starved.
- [ ] **Generate mipmaps on workers and budget uploads by bytes and time (H, frame during loading).**
  `UploadPendingTextures` uses a count-based budget (2, 8 or 16 per frame) and `GenerateMipmap` on the render thread
  (WorldViewport.cs ~5004–5069). Build the mip chain off-thread, and limit uploads by bytes and elapsed milliseconds.
- [ ] **GPU-compressed textures where supported (M, VRAM + upload).** ANGLE exposes BC1–BC3 (`EXT_texture_compression_dxt1/s3tc`),
  and ETC2 is core in GLES 3. Compress on workers and cache the result on disk. This uses about 4–6× less VRAM and
  upload bandwidth.
- [ ] **HTTP tuning (M, load).** Set `MaxConnectionsPerServer` explicitly, and size texture concurrency (12 now) and mesh
  concurrency (16) adaptively. Prefer HTTP/2 to the CDN where it is offered. Make the throttle bandwidth configurable
  instead of the fixed 3000 Kbps split (`SimMessages.Throttle`).

## 5. Per-frame CPU and GPU cost

- [ ] **Sort opaque batches by a state key (M, frame).** Sort by program, then textures, then material, and keep the
  texture-binding cache valid across the batch loop. `InvalidateMaterialTextureBindings()` runs before every scene
  draw (WorldViewport.cs ~5210–5386).
- [ ] **Material uniform buffers (M, frame).** Upload per-material data once into a UBO and bind an offset, instead of
  setting many uniforms per batch.
- [ ] **Zero per-frame allocations (M, smoothness).** Remove the remaining frame-time allocations:
  - `MatrixToOpenGlColumnMajor` (use scratch arrays);
  - the transparent batch list and sort (reuse it);
  - particle grouping, LINQ and vertex arrays (`WorldParticles.cs` ~225, 294–337; WorldViewport.cs ~5486–5512);
  - the emitter `ToArray`.

  Track this with a GC-count metric in `/status`.
- [ ] **Particles: persistent streaming buffer (M, frame).** Write vertices straight into a reused orphaned or ring
  buffer, and sort only alpha-blended groups.
- [ ] **Occlusion culling per cell (M, frame in dense builds).** Once cells exist, issue `GL_ANY_SAMPLES_PASSED` queries
  against cell bounds and use the previous frame's result, as `LLOcclusionCullingGroup` does
  (`llspatialpartition.cpp:1046–1140`).
- [ ] **Shadow caster culling and update thresholds (M, frame).** Cull casters against each cascade or light frustum, and
  re-render a cascade only when the sun or camera has moved past a threshold or its cells changed.
- [ ] **Probe capture one face per frame, with probe count by tier (M, frame).** Port `LLReflectionMapManager::doProbeUpdate`
  scheduling (`llreflectionmapmanager.cpp:741–783`). Today a dynamic probe re-captures all six faces in one frame.
- [ ] **Point light shadows and mirror only on High or Ultra, at reduced resolution (M, frame).** These are six-face and
  full-scene re-renders on their capture frames (WorldViewport.cs ~4020–4048, 4372–4457).
- [ ] **Small-object pixel culling per tier (L, frame).** `MinimumBatchPixelRadius` is 0.75 px. Raise it on Low, and cull
  per cell or object rather than per merged batch.

## 6. Avatars

- [x] **GPU skinning (H, frame in crowds).** Bodies and rigged attachments are skinned on the CPU and the full avatar mesh
  is re-uploaded on a 33 ms tick (`WorldAvatarOverlayBuilder`, `UploadAvatarMesh`). Upload static bind-pose meshes
  once and skin in the vertex shader from a joint-matrix palette (UBO or float texture), as the viewer's `avatarSkinV`
  does. Animation then costs only a joint-palette upload.
- [ ] **Stop full-scene snapshots on the animation tick (M, frame).** `AdvanceAvatarAnimations` captures every object,
  builds a local-ID dictionary and regroups attachments every 33 ms (`MainViewModel.RenderWorld.cs` ~954–1005).
  Maintain attachment groups incrementally from scene change events.
- [ ] **Avatar impostors and complexity limits (M, crowds).** Port `RenderAvatarMaxNonImpostors` (default 12, see
  `llvoavatar.cpp:11034–11092`) and jelly-doll limits. Distant avatars render as cached billboards.
- [ ] **Animation level of detail (L–M).** Joint LOD by pixel area (`llavatarjoint.cpp:170–194`). Extend the existing
  distance stride (up to 8 ticks) with visibility: off-screen avatars are not posed.

## 7. Threading and UI

- [ ] **Apply object updates off the UI thread, with a per-frame budget (M, load).** The login object flood and the
  1-second world timer (LOD scans, terrain textures, missing-texture retries; `MainViewModel.cs` ~119–159) run on the
  dispatcher. Apply them on a worker into the scene, and process scene changes under a time budget per frame, as
  `LLViewerObjectList` does (`llviewerobjectlist.cpp:868–877`).
- [ ] **Copy-on-write scene snapshots (M, both).** `WorldScene.Capture` copies object, terrain, texture and attachment
  collections under the scene lock (~1222–1239). Use immutable or persistent collections with dirty-ID sets, so
  captures are O(1) and the network thread never waits on the renderer.
