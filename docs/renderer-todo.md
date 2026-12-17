# World renderer TODO

Open renderer and performance work only. Completed rounds, measurements, rejected approaches and
verification notes are in `docs/archive/todo/` (`renderer-todo.md`, `performance-todo.md`,
`viewer-todo.md`, `appearance-todo.md`, `parity-todo.md`, `jpeg2000-port-todo.md`); search there before
re-trying an idea.

Live numbers on the development laptop swing 3–4x with package throttling (check
`% Processor Performance`); compare builds back to back or on the offline fixture
(`tools/start-world-fixture.ps1`, `tools/render-regression.ps1`).

## Performance audit 2026-12-16 (measured; do these first)

Measured on the development laptop (i7-1165G7, 4C/8T, 16 GB, Iris Xe, ANGLE/D3D11), window 1658×988,
quality 2 (High), draw distance 96. Fixture = `-Density 24 -Avatars 16`; live = Ahern, 15.6k objects,
18 avatars, Debug build. Raw captures and the scripts used are in `agent-temp/perf-audit/` (gitignored):
`measure-gpubound.ps1` derives GPU ms per frame from the `\GPU Engine(pid_*engtype_3D)\Utilization Percentage`
counter × frame interval, which works while vsync-locked and without `gpuTiming`.

Items are ordered by expected payoff. "Verified" means measured in this audit; "Investigate" means the
number is real but the cause was not traced in code.

### A. GPU: the frame is fill-bound, not compositor-bound

- [ ] **A1. Split the uber fragment shader into compile-time permutations.** Impact **very high** (verified).
  Under ANGLE/D3D11 the main world fragment shader (`WorldViewport.cs`, `fragmentBody`, `void main()` near
  line 9814) runs every code path for every pixel: uniform branches around implicit-derivative texture
  samples are flattened by the HLSL compiler, so terrain (4-layer triplanar PBR), water, mirror, probes,
  8 point lights, 2 projectors and both shading models are all evaluated and then selected. Evidence, fixture,
  Release build, GPU scene stage / FPS:

  | Variant | GPU scene ms | FPS |
  | --- | --- | --- |
  | Stock shader | 19–23.6 | 23–27 |
  | `uDebugView = 3` set as a **uniform** (early `return` after the base texture fetch) | unchanged (30 ms GPU/frame total) | 21–24 |
  | `uDebugView = 3` as a compile-time **constant** | 1.7 | 56–58 |
  | `uRenderMode`/`uTerrainPbr` constant 0 (terrain + water paths compiled out) | 12.6 | 30 |
  | plus `uMirrorEnabled`, `uProbeCount`, `uSpotCount`, `uLightCount` constant 0 | 6.5 | 30–35 |

  Quality Low still cost 22.6 ms GPU per frame and turning off SSAO, FXAA, bloom, default probe, atmospheric
  fog, shadows or shadow taps moved the total by under 1 ms, because none of them remove shader code.
  `renderScale 0.5` took 27 → 44 FPS. The experiment replaced `uniform <type> <name>;` with
  `const <type> <name> = <value>;` in `modernFragment` (not committed).
  Do: build variants by `#define` (at least prim-legacy, prim-PBR, terrain-legacy, terrain-PBR, water; then
  light-count 0/≤2/8, projector, mirror, probe on/off), pick the program per batch (batches are already sorted
  by state), and give each variant its own uniform-location and uniform-value cache. The relink refactor is
  described in `docs/archive/todo/performance-todo.md` ("Shader permutations instead of one uber-shader");
  its conclusion that permutations were not needed came from a 1,090-triangle scene at a small window and is
  superseded by the table above. Alternative for single branches: compute `dFdx/dFdy` once outside the branch
  and use `textureGrad`, which lets D3D keep a real branch. Check each variant with `render-regression.ps1`.
- [ ] **A2. Lean programs for the secondary scene passes.** Impact **high** (follows from A1). Mirror, water
  reflection, reflection-probe faces, the default probe and impostor bakes all draw with the same uber shader.
  GPU mirror stage alone was 1.4–1.6 ms at 512². Give them the cheapest variant that is visually acceptable
  (no SSR/SSAO/mirror/projectors; fewer lights).
- [ ] **A3. Reduce overdraw: sky after opaque, front-to-back or depth pre-pass.** Impact **high until A1
  lands, medium after** (investigate). The sky draws first (0.94 ms GPU) and is then mostly overdrawn; draw it
  after opaque geometry with depth test at the far plane. Opaque static draws are texture-sorted across cells,
  which defeats early-Z. Measure overdraw first (additive debug view), then try (a) coarse front-to-back by cell
  with texture sort inside a cell, or (b) a depth-only pre-pass with `GL_EQUAL` colour pass (the shadow program
  is a ready depth-only shader). With an expensive pixel shader a pre-pass usually wins; re-measure after A1.
- [ ] **A4. Turn dynamic resolution on by default, GPU-driven, until A1 lands.** Impact **medium** (verified
  that scale 0.5 gives 44 FPS). It is off by default (`worldDynamicRenderResolution`), so the default
  experience on integrated GPUs is 23–30 FPS. Drive it from the GPU-utilisation estimate or the whole-frame
  timer query, not CPU render time (CPU render was 3.5 ms while the GPU needed 26 ms).
- [ ] **A5. Correct the "bistable compositor cadence" diagnosis.** The 16.7/33 ms flip recorded in the archive
  was read as an Avalonia timer problem because GPU utilisation was "only" 55–64% — but 60% of a 33 ms frame is
  ~20 ms of GPU work, which cannot fit in 16.7 ms. The flip is a vsync-locked renderer whose GPU cost straddles
  one refresh. `Win32CompositionMode` A/B (fixture, Release): default 27 FPS, `LowLatencyDxgiSwapChain` 37 FPS
  (half the frames under 20 ms), `DirectComposition` 23 FPS. Re-test composition modes after A1; consider
  `LowLatencyDxgiSwapChain` only if nothing in the UI needs window transparency.

### B. Measurement

B1 is done (tools default to Release; see `docs/archive/todo/performance-todo.md` section 12). Numbers above
this line that are not marked Release were taken on the Debug build.

- [ ] **B2. Decide the shipping runtime configuration.** Impact **medium** (investigate). No
  `runtimeconfig` options are set: workstation concurrent GC, default tiering. Try and measure on Release:
  `TieredPGO` (default on) with `TieredCompilation` quick-jit-for-loops/OSR settings for load-time loops,
  ReadyToRun for start-up, `System.GC.Concurrent`, and a larger gen0 budget (`GCgen0size`) so 100–400 MB/s
  build churn causes fewer gen0/gen1 collections. Server GC is probably wrong on 4 cores with 16 GB; measure
  before rejecting. Document how the user launches the viewer (a Debug `dotnet run` pays all of B1 every day).
- [ ] **B3. Live GPU-bound check not done.** The live A/B (render scale, debug view, shadows, impostors with the
  GPU counter) ran with the Chat tab selected and captured nothing. Re-run `agent-temp/perf-audit/live-gpu.ps1`
  after `selectWorld`. Live Ahern showed a 83 ms frame interval with 36.5 ms CPU render (Debug) and a 43.6 ms
  gap between render callbacks; whether that gap is GPU or UI-thread work decides between sections A and E.

### C. Remote avatars dominate geometry, uploads and memory

Live Ahern, 17 remote avatars: 1,831,508 vertices / 2.77 M triangles, against 369,997 vertices for the whole
static world. Remote avatars were 897k of the 1.15 M opaque triangles drawn per frame.

- [ ] **C1. Stop re-uploading the whole remote-avatar arena.** Impact **high** (verified). Each change
  repacks everything: 143 MB per upload (110 MB vertices + 33 MB indices), 27 repacks in ~160 s, 16–18 ms
  average and 51 ms worst on the render thread, 3.76 GB uploaded in total. The pack step allocates 122.6 MB per
  build (`lastRemoteAvatarPackAllocBytes`), 7.7 GB cumulative. Options: one VBO/IBO per avatar (or per size
  class) so a change uploads one avatar; orphan-and-fill per avatar instead of `BufferSubData` into a live
  buffer (the archived ANGLE stall was on in-place updates and `glCopyBufferSubData`); pack into a pooled
  buffer instead of a fresh 122 MB array.
- [ ] **C2. Level of detail for worn rigged meshes and distant full avatars.** Impact **high** (investigate).
  ~108k vertices per avatar on average suggests worn meshes use their highest LOD regardless of screen size.
  Check which LOD worn rigged meshes request and build (`SelectRenderMeshLod`, `WorldAvatarOverlayBuilder`),
  and apply the official avatar LOD rule (projected size of the avatar bounding box). Also review the 12
  full-detail avatar limit against screen coverage: a full avatar covering a few hundred pixels should be a card.
- [ ] **C3. Avatar fragments keep three CPU copies of every vertex.** Impact **high for memory** (verified
  numbers, cause to confirm). `/memory`: `avatarFragmentBytes` 340 MB for 17 avatars (`WorldVertex` 147 MB,
  skin 56 MB, packed 105 MB, indices 32 MB) plus `activeRemoteAvatarBytes` 178 MB. Avatars are picked by
  collision volumes, so after packing the `WorldVertex` and skin arrays are only needed for a rebuild. Drop
  them after packing (rebuild from the mesh asset on change), or build fragments directly in the packed
  format, and stop keeping a second merged CPU copy once the GPU has it.
- [ ] **C4. Impostor bake stalls.** Impact **medium** (verified). `impostors.maxBakeMs` 954 ms, 46 slow bakes;
  the last slow bake spent 13.8 ms in a single draw nine frames after an arena upload, i.e. the driver
  finishing the 143 MB buffer copy. C1 should remove most of it; otherwise defer bakes until the arena has
  been drawn once.

### D. Build pipeline allocation and memory footprint

Live process: working set 6.38 GB, managed heap 2.72 GB (3.35 GB committed; LOH 2.62 GB with 588 MB
fragmented), machine at 13.2 of 16 GB, memory budget level Elevated with 11 trims. GC pause 4.3% of wall time
(7.0 s in ~160 s), one blocking gen2 of 763 ms and one pressure compaction of 789 ms. Allocation rate
390 MB/s while streaming, 104 MB/s settled.

- [ ] **D1. Stop tessellating through `WorldVertex[]`.** Impact **high** (verified by `/allocations`). During
  streaming the top allocations were LOH `WorldVertex[]` 108 MB/s, `byte[]` 52 MB/s, `uint[]` 23 MB/s and
  `WorldVertexSkin[]` 11 MB/s, all on worker threads. Every LOH allocation counts toward gen2. Tessellate
  straight into pooled or arena-backed packed buffers (44 B static, skinned layout for avatars), or at least
  rent the intermediate arrays. This is the same root as the two existing items below ("fragment arrays
  contend", "cell reassembly allocates").
- [ ] **D2. A texture arrival rebuilt 2,666 objects.** Impact **high** (verified, cause to trace). Last static
  build: 889 ms, 255 MB allocated, `lastStaticReason = texture`, one cell rebuilt, `objectsTessellatedLastBuild`
  2,666, pack 362 ms, object loop 542 ms, material assembly 85 ms for 114,822 materials. A texture that only
  changes an alpha classification should re-run batching for the affected faces, not re-tessellate and repack
  the cell's objects. Also check why one 32 m cell holds 2,666 objects (worn objects or a missing cull?).
- [ ] **D4. Attribute the ~3 GB of native memory.** Impact **high for memory** (investigate). Working set minus
  committed managed heap is about 3 GB while GPU textures are 137 MB. Suspects: ANGLE keeping system-memory
  copies of large buffers (arena `BufferData` of 143 MB, static arena 1 M vertices / 4 M indices), render
  targets (2048² shadow atlas, HDR scene, half-res copies, probe cubes, impostor bakes), Skia, and staging
  copies on shared-memory iGPUs. Use VMMap (Microsoft Sysinternals) and the `\GPU Process Memory` counters.
- [ ] **D5. Find what holds the rest of the LOH.** Impact **medium** (investigate). The `/memory` census
  accounts for roughly 1.1 GB of a 2.6 GB LOH. Add pool sizes to the census (overlay build pools, static
  assembly pool, thread-static scratch) and cap or trim them when the scene is idle.
- [ ] **D6. Flexible builds.** Impact **medium** (verified totals). 411 builds, 21 ms each (Debug),
  `flexibleBuildAllocatedBytes` 3.75 GB cumulative (9 MB average) although the last build allocated 80 KB, so
  some builds allocate far more. Find which (first build per object? LOD change?) and pool it.
- [ ] **D7. Compact decoded mesh storage.** Impact **low–medium for memory** (by reading). `WorldObjectMesh`
  keeps `Vector3[]` positions and normals, `Vector2[]` UVs and `uint[]` indices (72 MB for 1,873 meshes).
  The asset format is 16-bit; keep `ushort` indices for sub-meshes under 65,536 vertices and consider
  quantised normals.

### E. UI-thread and render-thread CPU

Rendering runs on the Avalonia UI thread (`OpenGlControlBase`), so everything below competes with the frame.

- [ ] **E1. Event handling cost.** Impact **medium–high** (verified total, cause to trace). `timers.eventMs`
  18,811 ms for 21,039 events in ~160 s: 12% of UI-thread wall time, 0.9 ms per event. Profile by event type,
  batch per frame, and move non-UI work off the dispatcher.
- [ ] **E2. Periodic world ticks on the UI thread.** Impact **medium** (verified). `worldTickMs` 14,
  `worldLodMs` 22 (`worldMeshLodMs` 17), `worldMissingTextureMs` 14, 636 KB allocated per tick; 25 animation
  ticks dropped. Each is a visible hitch at 60 FPS. Move the scans to a worker over a snapshot or time-slice
  them to ≤2 ms per frame.
- [ ] **E3. Shadow passes.** Impact **medium** (verified). CPU 5.1 ms directional + 2.8 ms spot/point per
  frame (Debug). Cascades were captured 660 times in 1,094 frames and the point cube 368 times in a mostly
  static scene; the point pass drew 137 batches / 352k triangles. Tighten the "caster moved" test (avatars
  idling should not dirty far cascades), refresh far cascades less often, and skip avatar casters beyond a
  screen-size threshold.
- [ ] **E4. Static arena upload spikes.** Impact **medium** (verified). `staticCellUpload.maxMs` 88,
  index `BufferSubData` max 69 ms, vertex max 38 ms for a 12 MB cell. Split large cell uploads across frames by
  byte budget, or upload into a fresh buffer range that no in-flight frame reads.
- [ ] **E5. Scene submission.** Impact **medium** (verified, Debug). Scene stage 18.7 ms for 394 visible
  batches: draw 6.3 ms, submit 4.8 ms, setup 1.4 ms, 654 texture binds, 1,156 material-uniform calls. Re-measure
  on Release (B1) before working on it; the existing "fewer texture-change events" and "instanced/merged
  submission" items below remain the levers.
- [ ] **E6. Consider a dedicated render thread.** Impact **high, large change** (investigate after B1 and B3).
  A render thread with its own GL context would decouple frames from UI work (E1, E2). Measure first how much
  of the live 43.6 ms render gap is UI work rather than GPU wait.

### F. Loading

- [ ] **F1. Texture residency lags.** Impact **medium** (investigate). After more than two minutes in Ahern
  304 of 581 active textures were resident and GPU texture memory was 143 MB of a 2 GB limit, so the budget is
  not the constraint. Find the bottleneck stage (fetch window, decode workers, BC compression, upload budget of
  2/8/16 per frame) from `/textures` and the load timeline, on a Release build.
- [ ] **F2. Not yet audited.** `LibFopSLop.Jpeg2000` hot loops (T1, DWT, MCT: SIMD and per-tile/per-code-block
  parallelism), mesh/sculpt decode, the protocol receive path on Release, and start-up time. Profile on Release
  with a cold cache before proposing work.

### G. Live run: Lusk (234, 157, 61), 2026-12-16

Debug build, quality 2, draw distance 96, 1658×988, logged in directly at the location. 13.6k–14k objects,
11–14 avatars, 2,623 worn objects, ~2,300 textures. Captures: `agent-temp/lusk/` (`load.log`,
`settled-1.json`, screenshots).

Load: objects stop arriving at ~80 s; 2,050 of 2,129 active textures resident at 92 s. Frame rate falls from
23 FPS (8 s) to 3–5 FPS once geometry is in (34 s onward) and never recovers.
Settled frame: 3.4 FPS, CPU render 247 ms: scene 107 ms (2,600 visible batches; draw 58, submit 39, setup 19),
mesh upload 38 ms, directional shadow 16.5 ms, spot/point shadow 17.7 ms, mirror/water reflection 12.7 ms,
texture upload 9.4 ms, HUD 7.2 ms. Static world 1.55 M vertices / 5,051 batches; remote avatars 1.14 M vertices.
Process 7.7–9.0 GB (managed heap 3.8–5.2 GB), memory budget Critical, GC pause 7.4% (13.2 s total), heap
compactions of 1.1–1.6 s.

- [ ] **G1. Crowded regions are slow and memory-heavy.** Impact **very high** (verified, partly fixed). Done
  parts are in archive section 12 (texture flicker, material interning, 24-bit depth, payload release after
  upload, idle GPU texture eviction, probe/spot-shadow duty cycle). Test location is now **London City
  (128,128,25)**, a welcome area with ~60 avatars and 7,500–15,000 objects, by user direction (not Lusk); it
  reproduces the slowness without hitting the memory ceiling. Other regions surveyed 2026-12-16: Portal Park 1
  (1.1 M avatar vertices), Kuula (11 k objects, no crowd), Mauve, Violet, Bear, Hippo Hollow.
  Release build, quality 2, draw distance 96, i7-1165G7 (package throttled to ~53% frequency under this load):
  London City renders 2–7 FPS for more than six minutes after arrival because the region is still streaming
  in (50 object adds/s, 11 texture uploads/s, 1,600 queued texture uploads). Per-frame averages before the
  duty-cycle change: scene 68 ms (2,750 visible batches, ~20–25 µs per draw), mesh upload 52 ms, probe capture
  40 ms, shadows 13 + 12 ms, texture upload 12 ms, HUD 10 ms. Half resolution (`renderScale 0.5`) changes
  nothing, so it is CPU-bound. `workBudget` A/B (worker thread priority below normal; 3, 4 or 6 slots) changed
  nothing either, so the render thread's own stages are the cost, not contention. Remaining sources, in order:
  1. **Remote avatar overlay (C1/C3).** Heap dump in Lusk (14 mesh avatars, 1.73 M vertices): three 176 MB
     `WorldVertex[]` (active mesh, retired reuse buffers, and the pick scratch
     `WorldSkinResolveScratch.Vertices`, which is sized to the whole overlay), five 64 MB `WorldVertexSkin[]`,
     a 125 MB pack buffer, 54 `int[]` of 4.6 MB: about 1.4 GB of a 2.6 GB heap. Every rebuild (1.4/s in Lusk,
     0.4/s in London City) copies every avatar fragment into build lists, then into the merged arrays, block-
     copies the packed bytes and re-uploads the whole arena (135 MB, 25 ms). Designed, not started: build the
     remote overlay *virtual*: region-space attachments first in the real arrays, then each avatar as a part
     that references its cached `AvatarFragment` arrays (`WorldMesh.VertexParts`, virtual vertex numbering);
     pack and upload straight from fragment packed bytes; compute bounds per fragment; make
     `WorldSkinPalette.ResolveAlongRay` compact (remap only the vertices of kept batches) so the pick scratch is
     proportional to the clicked avatar. Hazard found while designing: `AvatarFragmentCache.TakeReusable`
     recycles a stale fragment's arrays in place, so a mesh that references fragment arrays needs the recycle
     deferred by one build (keep the replaced fragment as a spare and reuse the spare).
  2. **Static arena uploads scale with arena size.** In Lusk (2.3 M vertices, ~120 MB arena) a 3 MB
     `glBufferSubData` averaged 76 ms (max 1.1 s) over 1,005 uploads, about 76 s of render-thread stall per
     load; in London City (smaller arena) the average is 3–25 ms. A 135 MB orphaning `glBufferData` takes 25 ms,
     so the cost is not the bytes written: ANGLE appears to re-synchronise the whole buffer after a sub-range
     write (the earlier staging-buffer attempt moved the same stall to the next draw). Split the arena into
     pages of a few MB (one VAO per page, page in the opaque sort key ahead of the texture) or re-specify a
     page with `glBufferData`. Supersedes E4.
  3. **Draw count.** 2,750 visible batches at 20–25 µs each is 55–70 ms. Batches differ mostly by diffuse
     texture (texture binds 1,177 vs material uniform calls 6,393 skipped 43,975 per frame). Candidates:
     2D array textures per (size, format) with the layer in the vertex so same-material batches merge, coarser
     far-cell merging, instancing for repeated prims.
  4. **Texture decode throughput.** While a region streams in, JPEG2000 decoding uses ~3.7 cores (398 decodes
     and 73.7 s of decode time per 20 s wall, 185 ms and 3–4 MB per decode, 2.6 decodes per uploaded texture).
     Profile the decoder (tier-1 and inverse DWT), pool the decode/mip buffers, and check the requested
     dimension against what the screen needs. Every whole-asset decode and progressive preview is now written
     to the decoded disk cache per dimension, so repeat visits skip most of this.
  5. **Other per-frame stages:** mesh upload 52 ms average (self avatar 28 ms, remote 42 ms, flexible 12 ms
     per upload: C3), HUD 10 ms, flexible rebuilds 2.6/s at 22 MB each (15 MB in the object phase,
     `meshBuilds.flexiblePhaseAllocBytes`), static builds 0.8/s (G2).
  6. Scene texture *records* with a released payload are no longer trimmed (`TrimInactiveTextures` skips
     them), so their count grows across teleports; drop records whose texture is neither active nor on the GPU.
  Heap dump method: `dotnet-gcdump collect -p <pid>` then `dotnet-gcdump report`; the report's first column is
  the size of one object, so multiply by the count.
- [ ] **G2. The static mesh never stops rebuilding.** Impact **very high** (verified). In the same 30 s the
  static revision advanced by 2,560 and three full static builds ran: 2.1–2.8 s each, 263 MB allocated, pack
  2.3 s, 6 cells rebuilt, 288,831 materials assembled. 236 static cell uploads averaged 44 ms on the render
  thread (max 338 ms; vertex `BufferSubData` average 30 ms). Find what bumps the static revision ~85 times a
  second in a settled scene (texture re-applications from G1 explain only ~5/s; suspect texture-animation,
  moving or flexible objects, or avatar attachments counted as static) and make texture-only changes patch
  batches instead of re-tessellating (D2).
- [ ] **G3. Scene submission at 2,600 batches.** Impact **high** (verified, Debug). 107 ms per frame, 2,275
  texture binds and 11,223 material-uniform calls. 655 fullbright, 273 glow and 454 transparent batches
  (388 static runs from 219 material keys). Re-measure on Release (B1), then apply the texture-change and
  merged-submission items below; 1,808 sorted opaque static draws for 26 cells suggests many small prims with
  unique textures, where texture arrays or atlasing of small textures would pay.
- [ ] **G4. Shadow, reflection and HUD cost scale with the scene.** Impact **high** (verified). 16.5 + 17.7 +
  12.7 ms per frame for directional shadows, spot/point shadows and the mirror/water reflection; the point
  pass drew 647k triangles. HUD 7.2 ms. Cap these by time budget (skip or stagger captures when the frame is
  already over budget) and drop to cheaper settings automatically.
- [ ] **G5. 1,244 textures stay at preview resolution indefinitely.** Impact **medium** (verified count, cause
  to trace). After 6 minutes 1,244 of 2,282 resident textures were still progressive previews and the count
  did not change over 40 s; 1,613 textures have demand bucket "unknown". Either the refine pass never runs for
  them or demand is never computed for objects the LOD scan does not visit. Blurry signs are the visible result.
- [ ] **G6. Flexible flag brightness jumps between frames.** Impact **low–medium, rendering bug** (observed).
  The waving flag at the entrance is evenly lit in some frames and much darker in others
  (`agent-temp/lusk/flag-strip.png`). Suspects: per-batch local-light selection changing as the flexible
  mesh's bounds move, or recomputed flexible normals flipping. Check with `/lights` and `debugView 1`.
- [ ] **G7. Mesh block cache misses are raised as exceptions.** Impact **low–medium for load** (verified).
  1,580 "Mesh block cache read failed" events, all `FileNotFoundException` for files that were never cached.
  Test for existence (or keep an in-memory index) instead of throwing on the load path; exceptions are slow,
  especially under a debugger.
- [ ] **G8. Animation tick 82 ms.** Impact **medium** (verified, Debug). `animationAvatarMs` 77 for 14 avatars,
  27 dropped ticks; `worldLodMs` 48. Re-measure on Release; if still high, profile per-avatar posing with
  2,623 worn objects (attachment transform updates are the likely cost).
- [ ] 11 worn mesh objects had no geometry after 6 minutes (`wornWithoutGeometry`); two textures return HTTP 403
  and are retried (4 failures each) — give them a negative cache.

## Performance (earlier open items)

- [ ] **Next submission lever: fewer texture-change events.** Options, in order of expected payoff:
  (1) texture arrays for the base-colour unit keyed by (format, size, mip count) — only pays when a few
  large pages hold most visible textures, which costs memory on mobile; (2) split rarely used samplers
  (terrain ×4 is already done by aliasing; spot ×3, mirror, second environment map) out of the main
  program into variants so ANGLE re-syncs fewer samplers per change (measured: ≈0.35–0.9 µs per active
  sampler per texture-changing draw; a lean variant must keep identical uniform locations or carry its own
  location/uniform-value state); (3) `GL_ANGLE_multi_draw`/instancing for same-material static runs now
  that cells share a VAO.
- [ ] **Instanced/merged batch submission.** Scene submission was ~7 ms for ~460 batches, and remote-avatar
  batches dominate crowded views; instanced/merged submission (persistent arenas, per-instance attributes)
  is the next large CPU win. Overlaps option (3) above.
- [ ] **Worker-filled dynamic uploads (PBO / `MapBufferRange`) and overlapped particle capture.**
  Impact **L/M** (mobile). Add feature-guarded `MapBufferRange`/`UnmapBuffer` bindings and double-buffered
  VBOs for the flexible/overlay meshes. Run particle `Update`/`CaptureBatches` on a worker between frame
  start and the particle stage, behind a fence for `MoveEmitter`/`SyncEmitters`. Measure `MeshUploadMilliseconds`
  and `ParticleMilliseconds` on a mobile-class GPU first; desktop drivers already copy `BufferData`
  asynchronously. GL calls must stay on the render thread.
- [ ] **Per-object static fragment arrays contend across build workers.** Impact **M**. Each fragment
  allocates packed bytes (44 B/vertex), face slots, raw indices and a runs list. These are retained in the
  object cache, so they cannot simply be pooled. With parallel cell builds, summed pack time varies about 3×
  between identical runs. Options:
  - pack straight into one per-cell arena, with fragments referencing slices;
  - reuse a retired fragment's arrays when the vertex/index counts match (avatars already do this);
  - batch small prims into a shared slab.
  Measure with `LastCellPackMilliseconds` across repeated builds and with gen0/gen1 counts.
- [ ] **Static cell reassembly still allocates full cell arrays.** Assembly allocates the full cell
  packed/tags/indices arrays when it runs; dirty-fragment patching or pooled per-cell buffers would avoid
  the remaining ~35 MB LOH write per reassembly. Full initial builds are still dominated by object
  tessellation + fragment packing (`lastStaticPackMs`).
- [ ] **GPU skinning shader does many vertex texture fetches per vertex — measure on mobile before changing.**
  Impact **M (GPU/latency)**. `SkinningShaderSource` fetches three RGBA32F palette texels per nonzero
  influence (up to four influences) plus three for the root: worst case **15 vertex texture fetches** and a
  four-iteration loop per vertex, repeated in shadow and main passes. Vertex texture fetch latency/bandwidth
  is more expensive on mobile tile GPUs. Compare GPU stage timings on target hardware, and only if
  vertex-bound consider a fast path for one-influence rigid/body vertices, palette packing/UBO
  alternatives, or reducing duplicate root/influence fetches.
- [ ] **Add a SIMD-ready data/layout pass before hand-vectorizing.** Impact **enabler**. Most hot loops are
  AoS record structs (`WorldVertex` 84 B, `Particle` class, `WorldParticleVertex`) with per-item branches, so
  JIT auto-vectorization is limited and portable SIMD gains would be small. Introduce SoA scratch spans for
  positions/normals/colors/ages in geometry/particle/animation loops, prefer `Vector4`/`Vector128<float>` or
  `Vector<T>` with `IsSupported` guards for mobile ARM64 (NEON is baseline) and x64 fallback, keep 128-bit
  lanes as the common denominator (do not require AVX2/AVX-512), and measure each item against the 16.67 ms
  frame budget plus static/flexible/overlay build timings and render-regression captures.

## Validation (blocked on content or hardware)

- [ ] Verify the 3D-unavailable path on an unsupported or unavailable OpenGL host beyond the deliberate
  shader-failure test. **Blocked on access to an unsupported host;** the deliberate shader-failure path
  already exercises the UI fallback.
- [ ] Record results across additional desktop GPU vendors; Android, iOS, and WebAssembly rendering are not
  validated or claimed supported. **Blocked on additional hardware.**
- [ ] Play the built-in away/breathe/head-rot BVH animations locally. The grid refuses the away asset
  (`fd037134-…`) with HTTP 403, so although the sim echoes it and other viewers can build it from their
  installed `viewerart.xml` BVH files, our avatar keeps its base pose. Bundling the viewer's LGPL BVH
  files (avatar_away.bvh, avatar_breathe*.bvh, …) and porting `LLKeyframeMotion`'s BVH loader would close
  this, and would also enable the procedural editing/head-rot motions later.
- [ ] Live-verify a worn skinned animesh attachment in a region that has one. Zoobyland's wearers do
  not currently carry animated mesh pets (the animated pets there are region display objects; its one
  worn animation state is a HUD/attachment box prim with no mesh), and Zoobyville's 7 states are all
  region objects too. `/animesh` `worn`/`avatarId` makes such content identifiable when it appears.
