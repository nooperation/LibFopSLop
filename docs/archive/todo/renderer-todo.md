> Archived 2026-12-16: completed work log, kept for history (measurements, rejected approaches,
> verification notes). Items still open on that date were moved to `../../renderer-todo.md`.

# World renderer TODO

## Lite mode (done 2026-12-22)

User request: a lower quality mode for weak computers that need not follow the official viewer, with every
performance gain that keeps "the same sort of scene". Design and the list of pieces are in `viewer.md` ("Lite mode
is not the official viewer"); open follow-ups are the LM items in `renderer-todo.md`. All numbers: Release, Intel Iris
Xe, Bonifacio at 240, 240, 42 looking at the plaza, 11-14 avatars, window about 760 x 613 px; GPU ms is 3D engine
utilisation x frame interval. The laptop throttles, so only rows measured back to back compare.

- **Where the time was.** Lit against albedo-only at the Low tier with avatars hidden: GPU 10.2 against 10.0 ms, so
  fragment lighting is not the cost there and a simpler lite shader would gain nothing. Sky-only view: 6.9 ms at
  scale 1, 6.0 at 0.5 (fixed, LM1). Avatars: 637 draw batches and 2.9M triangles of the frame.
- **Clustering alone** (1.5 px cells): avatar triangles 2.9M > 0.53M, GPU 31.2 > 15.6 ms, interval 35.6 > 23.5 ms,
  CPU unchanged (13.5 > 13.2 ms). The first version welded clothing layers into the skin (position-only cells);
  clustering per connected component with material/normal/UV sub-cells fixed that.
- **Budgets** (200k triangles, 160 draws; 5-9 avatars full): GPU 12.2-12.9 ms, interval 18.0-19.9, CPU 8.5-11.4,
  avatar draws ~630 > 161-172. A rank limit instead of a per-avatar greedy set left one full avatar when the
  second was heavy; rejected.
- **All but one avatar as cards**: GPU 10.2-11.1 ms, interval 17.0-18.3, CPU 3.1-6.6, 36-42 avatar draws: the
  no-avatar floor.
- **Whole mode against normal** (Balanced tier, 128 m), two back-to-back pairs: GPU 28.2 > 14.3 ms, interval
  44.5 > 29.7, CPU 9.6 > 7.5 (throttled); GPU 19.1 > 11.1 ms, interval 24.3 > 17.2 (vsync floor), CPU 8.3 > 3.5.
  Dynamic resolution stayed at scale 1.0 in both lite rows; at fixed scale GPU was 10.0 ms (1.0), 8.9 (0.75),
  6.9 (0.5).
- **Simplifier worker cost.** Without a cache every fragment rebuild clustered all of the avatar's attachments
  again: 4.9 s of worker time per 30 s in steady state (13.2M triangles in). With `WorldMeshSimplifyCache`:
  14 ms per 30 s, 2,524 hits against 23 misses.
- **Card correctness, in the order found.** Legs cut off: the card window used raw bind-space heights although a
  rigged mesh's bind origin is at the feet (`PlacedHeight`); then extents from all skeleton joints were bogus
  (restricted to body joints); then crouching avatars (CPU-skinned sample bounds at bake time). Blended surfaces
  faint: alpha applied at bake and again at draw (transmittance alpha), and the bake's direct `glBlendFunc`
  bypassed the blend-state cache (`InvalidateBlendStateCache`). Cards behind walls they should be in front of:
  the depth reconstruction assumed a -1..1 clip range but the bake projection maps to 0..1. Black cards: blended
  bake draws wrote depth (the card treats a texel with depth as opaque), and the card draw's blend wrote the
  scene's alpha.
- **Dark picture after switching to Low at run time** (not lite-specific, fixed): `_hdrSceneActive` stayed set
  from the HDR target when the frame stopped using a scene target, so the world wrote linear colour straight to
  the window.
- **Not kept.** Keeping the default reflection probe on the Low tier in lite: no visible change once the HDR flag
  was fixed, so it was removed again.

### Lite mode, second round (done 2026-12-22): worker CPU and allocation

Same view and machine. Process CPU is `TotalProcessorTime` over 20 s as a share of one core; it swings +-10 points
between identical windows, so read the build and allocation counts first.

- **Where the CPU was** (lite steady state, 62-90% of a core, 78 threads). `tracewalk -- threads` joined with
  per-thread CPU time: UI/render thread ~18%, Avalonia compositor thread ~16%, one native thread ~11%, the avatar
  animation worker ~5%, overlay helper threads and thread-pool builders ~20% together. The always-sampled
  `AvatarParallelHelperLoop`, `StaticCellHelperLoop` and `WasapiVoiceDevice.StreamWorker.RunStream` frames are
  blocked waits (0.4% CPU each for the voice threads), not spins.
- **LM2, card pose throttle** (carded avatars posed 1 tick in 8, both the parallel prepass and the serial loop):
  animation tick 2.08/1.94 ms > 1.80/1.78 ms at the default budgets, 1.77/1.57 > 1.22/1.49 ms with every avatar
  a card; about 28 ticks a second. A 5-25% cut of a 5%-of-a-core job; kept because it is free.
- **Cosmetic morphs off** (physics, blink, lip sync, hand-pose fades; A/B with `liteMode avatarMorphs=`), two
  back-to-back pairs of 20 s: avatar geometry version changes 76 and 46 > 0, self overlay builds 0.8 and 0.5 a
  second > 0, remote overlay builds 1.3 > 1.2 and 1.3 > 0.5, overlay build allocation 7.0 > 1.4 and 3.6 > 0.6
  MB/s, whole-process allocation 28.8 > 7.0 and 14.5 > 4.8 MB/s, process CPU 80 > 66% and 83 > 74%. The own
  avatar was the worst case: its physics interval is zero, so it rebuilt body and overlay on every moving tick.
- **Stretched rebuild cadences** (x2.5; A/B with `liteMode cadence=`): flexible mesh builds 8.7 > 4.0 a second,
  remote overlay builds 1.7 > 1.3; process CPU 86 > 57% and 72 > 75%, i.e. inside the noise. Kept for the
  halved uploads and garbage.
- **LOD scan garbage** (all modes): `SelectRenderMeshLod` copied the whole `WorldSceneObject` record per mesh
  per scan pass to pass a position (0.8 MB/s in this view); it now calls the position overload.
- **Rejected: auxiliary maps at quarter resolution.** Normal, specular, metallic-roughness and occlusion maps
  demanded with a 0.25 factor (two demand buckets down). Two cold-cache lite sessions: resident textures 59 MB
  with the factor off against 66 MB with it on, 512 px uploads 243 against 282, i.e. no effect outside session
  noise (10 textures left the near bucket). Three reasons: few faces here carry such maps, a texture queued
  before the demand scan reaches its object decodes at the cap (`DefaultDownloadPriority` 0) and demand never
  downgrades a decoded texture, and a warm decoded-texture cache restores the stored size. Removed.
- **Scene GPU time does not respond to scene content at 60 FPS.** Stage queries, live lite, back to back
  (Scene ms; baseline 6.8-7.5 between repeats): plain albedo (`debugView` 3) 8.6 in a disturbed window, draw
  distance 32 6.89 (471k > 456k triangles), water off 7.09, small-object cull 12 px 7.05, avatar cell 4 px 6.77
  and 10 px 6.75 (471k > 326k > 295k triangles), volume LOD bias 0.5 6.75 against 6.81 right after at 1.0
  (static 219k > 183k triangles; not adopted), client 1600 x 900 instead of 1770 x 1140 px 5.90. The
  `renderScale` action did not take effect in this session (applied scale stayed 1 with the dynamic resolution
  setting on, also after `dynamicResolution enabled=false`), so the first round's fixed-scale rows were not
  repeated; the window size stood in for it.
- **Composition modes do not help lite** (`LIBFOPSLOP_COMPOSITION`). Fixture in lite, two rounds: default 39.9
  and 47.5 FPS, `dcomp` 36.6 and 44.8, `lowlatency` 58.1 and 57.2, `swapchain` 61.2 and 60.3, `redirection`
  57.2 and 59.3, with the GPU at 14-27% and render at 2 ms; the default mode was at 31-43 FPS outside lite in
  the same minutes, so that is the compositor's cadence on an almost idle, clocked-down machine and not a lite
  effect. Process CPU per frame swung 7-14 ms within a mode. Live Bonifacio in lite, back to back: default
  60.2 / 60.1 FPS, GPU 11.3 ms a frame by counter, against `lowlatency` 60.3 / 60.2 FPS, 11.5 ms. Default kept.

### Lite mode, third round (done 2026-12-22): two processors, memory pressure, texture loads

A weak machine was simulated on the i7-1165G7: `DOTNET_PROCESSOR_COUNT=n` with a process affinity of n processors
(`agent-temp/lowend/restart.ps1 -Cores`, `cores.ps1` for the fixture) and `LIBFOPSLOP_MEMORY_BUDGET_MB`. The
affinity is set after start, so native components sized for eight processors may exaggerate; treat the absolute
numbers as indicative and the before/after pairs as the result.

**Two processors: 9-14 FPS became 52-60 (every mode, `Services/FrameThreadPolicy.cs`).** Lite Bonifacio on two
processors ran at 8-10 FPS (p50 ~110 ms) with 4 ms of render CPU and every worker idle; the lite fixture, 8 draw
batches, ran at 11.5 FPS on two processors, 58.3 on three and 61.1 on four. Per-thread CPU joined with
`tracewalk -- threads`: the UI thread at 86-94% of a processor (leaves `CompositionGlTexture.BeginDraw`,
`EglContext.MakeCurrent`) and Avalonia's composition thread at 84-90% (`GlSkiaImportedImage.TakeSnapshot`),
nothing else above 3%. The two hand the frame to each other through ANGLE/Direct3D and busy-wait for it; with
both processors taken, the driver thread that ends either wait only runs when a quantum expires.
- No effect at two processors (fixture, FPS): UI priority normal 11.3, frame cap 30 10.5, cap 45 10.7, both
  9.9; composition modes `redirection` 16.6, `swapchain` 11.4, `dcomp` 11.1; process priority class
  AboveNormal/High (four alternations, same hitch counts).
- `lowlatency` composition: 41.3 FPS at 101% CPU. Not adopted, the priorities do better and are not
  Windows-only.
- Lowering only the two spinning threads to below normal (set from outside, same process): 14.1 > 56.6 FPS,
  threads 90/88% > 21/15%; back to normal 14.0.
- Shipped: with one or two processors the UI thread, the composition thread (reached by a one-pixel control's
  custom draw operation, `Controls/RenderThreadPriorityHook.cs`) and the avatar animation tick run below normal;
  decode, mesh-build and helper threads at the lowest priority so a frame still preempts them. Three or more
  processors keep the UI thread above normal as before. Fixture, lite, back to back:

  | Processors (affinity) | Normal-machine priorities | Low priorities |
  |---|---|---|
  | 2 (two cores) | 11.2 FPS, 212% CPU, threads 99/98% | 59.7 FPS, 41%, 16/12% (chosen) |
  | 2 (one core, two threads) | 11.4 FPS, 200% | 57.4 FPS, 41% (chosen) |
  | 1 | 3.1 FPS | 9.6 FPS (chosen; one thread still at 93%, open as LM9) |
  | 3 | 59.3 FPS, 36% (chosen) | 61.2 FPS, 39% |
  | 4 (two cores, four threads) | 61.4 FPS, 36% (chosen) | 61.4 FPS, 33% |

  Outside lite on two processors: 59.5 FPS, 44%. Live lite Bonifacio on two processors: 51-55 FPS (p50 16.7 ms,
  p95 18-33 ms, 17-29 hitches per 20 s with maxima of 109-210 ms) at 73-85% CPU from one to four minutes after
  login, then 58-59 FPS with 3-13 hitches per 15-20 s; UI thread 24%, composition thread 26%. Before: 8-10 FPS.
  The remaining hitches coincide with nothing in the build, upload or GC counters
  (`agent-temp/lowend/hitchcorr.py`: flexible builds and patch uploads step in every window, hitch or not), so
  they are most likely scheduling; not pursued further.
  `framePriority` action and `LIBFOPSLOP_FRAME_PRIORITY` switch it; on eight processors the action reports
  `low=false`, UI AboveNormal, composition Normal, and toggling moves both threads and back.

**Memory budget below the process floor (every mode).** Budget forced to 1.6 GB, eight processors, lite
Bonifacio: 57-60 FPS but the level stayed Critical for the whole session (process 2.0-2.8 GB), with a trim
every 4 s and a compacting collection every 30 s: 35 trims and 6 compactions in 3 minutes, 2-6 hitches per 20 s
with maxima of 107-235 ms. Each compaction recovered 300+ MB of garbage, which counted as "effective" and kept
the 30 s interval, and the process was back there before the next one.
- A compaction that leaves the level Critical now doubles the interval like one that recovered nothing
  (`MemoryBudget.RunCompaction`; test `CompactionThatLeavesTheLevelCriticalBacksOffEvenWhenItRecoversALot`).
  After: 3 compactions in 4.4 minutes with the interval at 240 s, 0-3 hitches per 30 s, maxima 19-34 ms.
- A Critical trim spares scene textures first seen undrawn less than 6 s ago
  (`WorldScene.CriticalTrimGraceSeconds`; test `CriticalSceneTrimSparesTexturesThatJustArrived`), since every
  texture arrives undrawn. Its own effect is not separable: the trim volume was the same with it (258 MB in
  4.4 minutes against 260 MB in the first minute before) and only 22 trimmed textures ever came back
  (`inactiveEvictedReactivated`), so that volume is demand for surfaces that are never drawn, which the next item
  removes in lite, not an evict/reload loop. Steady state trims 6 MB a minute.
- Rejected: workstation GC (`DOTNET_gcServer=0`), lite Bonifacio at 3 minutes: GC committed 3.0 GB against
  2.0 GB, private 4.25 GB against 3.24 GB, 555 gen0 collections against 45, pause 1.6% against 0.4%.
- Not solved: the floor itself (LM8).

**Lite: textures load when a mesh uses them (`WorldScene.DeferTextureUntilReferenced`).** In a lite session
3,281 textures had been decoded after six minutes and the renderer's active set, every texture a built mesh
references, held 427; the texture demand listed 3,182 ids, 145 of them drawn. Every object update queues all six
texture slots of every face regardless of whether anything draws the object (objects beyond the 64 m draw
distance, culled by size, worn by avatars that are not drawn). In lite the first load of a face texture now
waits until the active set lists it; the scene then queues it through the reload requests that the
inactive-eviction gate already used. Loaded at once as before: the own avatar's attachments, objects within
24 m of the eye, particle and light textures, terrain, bakes.
Lite Bonifacio, lite saved in the settings before login (`restart.ps1 -PersistLite`), empty decoded-texture
cache per run (`LIBFOPSLOP_DECODED_TEXTURE_CACHE_DIR`; raw assets still cached), `LIBFOPSLOP_LITE_DEFER_TEXTURES`
0/1, three pairs. The later run of each pair is slower by thermal throttling, so the order is given:

| Pair | Run (order) | JPEG2000 decodes | JPEG2000 time | Process CPU | Uploaded (active resident/active) |
|---|---|---|---|---|---|
| 1 | eager (1st) | 3,436 at 163 s | 204 s | 407 s | 445 at 42 s (382/382) |
| 1 | deferred (2nd) | 1,672 at 177 s | 234 s | 530 s | 353 at 56 s (314/354), 437 at 87 s (383/383) |
| 2 | deferred (1st) | 1,734 at 179 s | 126 s | 382 s | 448 at 43 s (382/382) |
| 2 | eager (2nd) | 3,521 at 184 s | 282 s | 531 s | 452 at 48 s (398/398) |
| 3 | deferred (1st) | 1,449 at 104 s | 149 s | | 103 at 23 s, 444 at 43 s (413/413) |
| 3 | eager (2nd) | 3,239 at 104 s | 288 s | | 100 at 32 s, 387 at 63 s (370/416), 496 at 83 s (430/430) |

- Decode count halves (-51%). Decoded pixels fall only ~10% (`textureDecodeAllocatedBytes` 663 against 736 MB,
  pair 2), because the skipped textures were decoded small.
- JPEG2000 time: separating the order effect in pairs 1 and 2 (second run x1.6) leaves about -28% for the
  deferral; pair 3 agrees in direction (149 against 288 s). Process CPU by the same split: -3%, which is noise.
- Time to a fully textured scene is not shown to change: whichever run of a pair went first finished first.
  What does change is where the drawn textures wait: download-slot wait p50 0.12 s deferred (pair 3) against
  4.0 s and 7.4 s eager (pairs 2 and 3, `textureLoadTrace`; its later stages and `total` are not comparable
  between the modes, since a deferred texture is requested later).
- Not measured: the download saving on a cold asset cache (raw assets were cached in every run).
- 2,591-2,716 textures deferred, 923-978 activated, ~1,500 never needed. Screenshots of the settled scene match
  apart from avatar poses. Working set and heap are the same in both modes (3.2 GB, 1.5-1.7 GB).
- Tests `DeferredTexturesLoadWhenAMeshFirstReferencesThem`, `AnArrivingTextureIsNoLongerDeferred`.

### Lite mode, fourth round (done 2026-12-22): legacy material maps, demand-sized decode, composition mode

Live lite Bonifacio at 240,240, cold decoded-texture cache per run (`LIBFOPSLOP_DECODED_TEXTURE_CACHE_DIR`, raw
assets cached), `agent-temp/lowend/texload.ps1` and `texdim.py`. Throttling made the second run of every pair
slower (JPEG2000 time x1.6 to x3.6), so only results that hold in both orders are claimed.

**Legacy normal and specular maps kept the decoders busy after the scene had settled.** The "~4 decodes a
second" the third round left unexplained: `LoadRenderMaterialAsync` queued both maps of every resolved legacy
material directly, past the lite deferral, and materials resolve for every object in the region over the first
minutes. `loadTimeline.textureLoadSources` (new, load requests by queueing path) named it:

| | t 46 s | t 76 s | t 106 s |
|---|---|---|---|
| `legacyMaps` requests, before | 1,482 | 2,848 | 3,832 |
| textures decoded, before | 583 | 704 | 844 |
| textures uploaded, before | 468 | 497 | 512 |

| | t 46 s | t 86 s | t 126 s |
|---|---|---|---|
| `legacyMaps` requests, after | 2 | 2 | 2 |
| textures decoded, after | 457 | 466 | 473 |
| JPEG2000 time, after | 84.4 s | 85.0 s | 85.2 s |

Before, 261 textures were decoded in a minute in which 44 were uploaded; after, 16 in 80 s (0.8 s of JPEG2000
time). The maps now wait like face textures (`QueueLegacyMaterialMap`, `TryDeferLiteTexture`) and load when a
built mesh lists them. The JPEG2000 time of the 261 was not captured; at the 100-250 ms mean decode of these
sessions it would be 25-65 s of processor time a minute (estimate). Settled-scene screenshots match apart from
avatars. The first session of the round also loaded two locations (region centre, then a local teleport), which
had inflated the earlier count; the harness now logs in at the test position.

**First decode at the demand size.** With deferral the load queue is short, so nearly every load started at
priority 0 and decoded at the tier cap: 409 resident textures held 75.6 Mpx, 50.9 Mpx of it above the demand
bucket (133 off-screen textures at 512 px). A deferred load now starts at its demand bucket
(`LiteFirstDecodePriority`, `GetAsync` `demandPriority`; off-screen starts at 256 px).

| pair | mode (order) | resident | GPU textures | 128 / 256 / 512 px | JPEG2000 decodes (time) | upgrades |
|---|---|---|---|---|---|---|
| 1 | demand (1st) | 82.8 Mpx | 53 MB | 84 / 93 / 309 | 555 (54.6 s) | 37 |
| 1 | cap (2nd) | 129.2 Mpx | 89 MB | - / - / 480 | 550 (194.8 s) | 2 |
| 2 | cap (1st) | 93.0 Mpx, 450 textures | 80 MB | 66 / 64 / 285 | 490 (85.2 s) | 23 |
| 2 | demand (2nd) | 77.3 Mpx, 499 textures | 66 MB | 110 / 127 / 229 | 567 (140.0 s) | 47 |

Pair 1 ran before the legacy-map change, pair 2 after it (both arms).

- Resident pixels -36% and -17%, GPU texture memory -40% and -18%; per texture in pair 2, 0.155 against
  0.207 Mpx (-25%).
- No decode time saving is shown: JPEG2000 time was lower for whichever arm ran first. Decode allocation per
  decode is the same (pair 2: 395 MB / 567 against 351 MB / 490), and the demand arm does about 25-35 more
  upgrade decodes.
- 229 of 499 textures are still at the cap in the demand arm: 99 of 369 deferred starts had no demand entry yet
  (`textureLiteDemandUnknown`), and prioritized near loads (84) and particle/light textures (56) start at the cap
  (open, LM3).
- Kept on for the memory; `liteMode demandDecode=false` and `LIBFOPSLOP_LITE_DEMAND_DECODE=0` switch it off.
  Test `LiteFirstDecodeFollowsTheDemandBucketAndKeepsOffScreenTexturesUsable`.

**Low-latency swap chain on one or two processors.** The settled two-processor lite session still ran 54-56 FPS
with 15-30 hitches per timing sample; the UI and composition threads were 24% and 12% of a processor, 83-86% of
their samples waiting in `GetMessage`. Composition modes on two processors (`LIBFOPSLOP_COMPOSITION`, low
priority policy on in every row):

| fixture, lite, two processors | default | `lowlatency` | `swapchain` | `redirection` | `dcomp` |
|---|---|---|---|---|---|
| FPS | 57.9 | 61.0 | 57.1 | 59.9 (p95 20.3 ms) | 60.8 |
| process CPU | 48% | 28% | 42% | 18% | 29% |

| live lite Bonifacio, two processors, in run order | FPS over three 20 s samples | hitches per sample | p99 interval |
|---|---|---|---|
| default (earlier session, nine samples) | 53.9-56.8 | 15-30 | 35-75 ms |
| `lowlatency` | 59.5-59.9 | 0-4 | 18-21 ms |
| `redirection` | 55.6-57.1 | 14-16 | 34-38 ms |
| `dcomp` | 55.0-58.1 | 10-20 | 34-54 ms |
| default | 52.8-57.7 | 13-32 | 34-100 ms |
| `lowlatency` | 58.5-59.9 | 0-4 | 17-24 ms |
| default | 51.8-57.0 | 15-26 | 50-100 ms |

A hitch is a frame interval over 33 ms. `lowlatency` held 58.5-59.9 FPS with 0-4 hitches both before and after
default sessions, so the result is not run order. One- and two-processor machines now start with it on Windows
(`FrameThreadPolicy.SelectComposition`; the framework's modes stay behind it as fallback because the swap chain
needs Direct3D feature level 11_3; `LIBFOPSLOP_COMPOSITION=default` opts out). The mode has no window
transparency or blur effects, which the viewer does not use. Under it the View menu was opened through UI
Automation and captured: it drew normally. Other popups and floaters were not checked.

- Eight processors, live lite: default 59.8-60.0 FPS against `lowlatency` 59.8-60.0; process CPU 71-89% against
  57-75% with `lowlatency` run first, so not separable from the order. Default kept there, as in the first round.
- One processor: `lowlatency` 9.6, `swapchain` 9.7, `redirection` 8.8 FPS on the fixture. Not the lever (LM9).
- Tests `CompositionFollowsTheOverrideThenTheProcessorCount`.
- With nothing set, a two-processor start reports `composition: lowlatency` from `framePriority`; fixture lite
  60.9 and 61.1 FPS at 28% and 25% of a processor against 54.8 FPS at 54% with `LIBFOPSLOP_COMPOSITION=default`
  between them; live lite Bonifacio 58.8-59.9 FPS, 0-4 hitches, 48-55% CPU, scene fully textured.

**Test fix.** `RebuildCadencesStretchOnlyInLiteMode` (first round) constructed a `WorldViewport` in
`WorldMeshClusterSimplifierTests`. The first thread to touch Avalonia's dispatcher becomes its UI thread, so
whenever that class ran before `WorldViewportSelectionTests` the nine selection tests that pass through
`EnsureUiThread` failed (two of three full-solution runs; the last commit passes). The test moved into
`WorldViewportSelectionTests`, the one class that builds viewports; three full-solution runs then passed.

Verification: `dotnet build LibFopSLop.slnx` clean, `dotnet test LibFopSLop.slnx` 2,598 + 49 + 1,404 + 1,051
passed three times, fixture render regression on a fresh fixture passed all six views.

### Lite mode, fifth round (done 2026-12-22): weak-GPU simulation, texture demand in rendered pixels

**`gpuStress`: a load that takes the laptop GPU past one refresh.** LM1 could not judge GPU work in lite because
at 60 FPS the GPU clocks down. `gpuStress repeat=n` (`WorldViewport.GpuStressRepeat`) draws the sky and the main
scene pass n times a frame. Live lite Bonifacio, 1770 x 1140 px client at render scale 0.75, dynamic resolution
off (`agent-temp/lowend/stress.ps1`, `stressab.ps1`; GPU busy = 3D engine utilisation x frame interval):

| repeat | FPS | GPU busy | utilisation |
|---|---|---|---|
| 1 | 59.8 | 9.0 ms | 54% |
| 3 | 59.1 | 14.5 ms | 86% |
| 5 | 37.2 | 24.4 ms | 91% |
| 8 | 21.6 | 43.8 ms | 95% |

About 5 ms a repeat at full clock; the 9 ms at repeat 1 is the clocked-down reading. The first readings after a
load step are 30-40% slow (repeat 3: 20.4 ms, repeat 5: 32.8 ms), and the baseline at repeat 5 swung between 24.2
and 36.7 ms within minutes, with render CPU following it (9 to 24 ms), so only large effects resolve live:

| variant at repeat 5 | GPU busy | baselines before / after |
|---|---|---|
| render scale 0.5 (from 0.75) | 18.6 ms | 24.2 / 26.3 |
| render scale 1.0 | 35.3 ms | 26.3 / 30.2 |
| no static opaque (33k of 250-300k triangles left) | 16.8 ms | 32.8 / 33.2 |
| no depth pre-pass | 28.4 ms | 24.2 / 24.2 |
| no water | 27.9 ms | 33.2 / 24.6 (not resolved) |
| unlit albedo (`debugView` 2) | 27.2 ms | 30.9 / 24.2 (not resolved) |
| pixel cull 12 px (340k triangles against 345k) | 29.8, 35.8 ms | 28.5 / 32.5, 36.7 / 36.7 |
| pixel cull 24 px (294-302k) | 31.0, 31.5 ms | 32.5 / 36.0, 36.7 / 29.5 |
| pixel cull 48 px (262k) | 30.7, 24.8 ms | 36.0 / 36.7, 29.5 / 24.4 |

- Roughly half of the pass is proportional to pixels and half is the static opaque geometry. The second-round
  conclusion that nothing but pixels moves the scene figure was read off a clocked-down GPU.
- The small-object cull is weak even at 48 px (-8 to -15%, inside the noise); the depth pre-pass earns its keep.
- `debugView` 3 (early-out after the base sample) and hiding avatars gave 15-19 FPS windows polluted by variant
  compiles and rebuilds, and on the fixture `debugView` 3 measured slower than normal shading (22.8-23.4 against
  20.3-20.8 ms at repeat 16): the debug variants keep every path, so they are no bound on shading cost.
- Fixture (7 batches, 2.9k triangles): 18-20 ms at repeat 16, about 1.2 ms for one full-window layer plus sky.
- With dynamic resolution on, repeat 4-6 ran 28-38 FPS at scale 0.5: the pixel half adapts, the geometry half
  does not (open, LM11).

**Texture demand in rendered pixels, at half scale.** The demand buckets come from radius / distance: 512 px
from a projected diameter of 118 px, 256 px from 29 px at the 736 px reference focal length, 2.2-8.7 texels per
pixel. Lite halves the projected size (`LiteTextureDemandScale`, 1.1-4.3 texels per pixel) and scales the
object-level estimate by the main view's focal length, which the drawn sizes already carried. Same settled scene,
toggled live (`agent-temp/lowend/texdemand.py`, demand bucket of each resident texture):

| scale | bucket 0 | 1 | 2 | 3 | 4 (off screen) | demanded |
|---|---|---|---|---|---|---|
| 1 | 105 | 42 | 53 | 62 | 191 | 55.5 Mpx |
| 0.5 | 85 | 31 | 63 | 83 | 191 | 48.4 Mpx |
| 0.35 | 73 | 32 | 51 | 111 | 192 | 45.3 Mpx |
| 0.25 | 72 | 30 | 45 | 119 | 193 | 44.3 Mpx |

- 0.5: on-screen textures asking for 512 px 147 > 116, demanded pixels -13%. Below 0.5 little more moves: the
  rest is near surfaces at the cap and the off-screen bucket, which is 40% of the resident textures.
- Cold-cache captures at 0.5 and 1 show no difference at the lite render size.
- A cold pair (0.5 first) did not resolve a session-level difference: 57.0 Mpx in 460 textures against 64.2 Mpx
  in 524 (0.124 and 0.123 Mpx each), `textureDecodeAllocatedBytes` 258 MB for 537 decodes against 268 MB for
  650. The scenes differed by 64 textures and in the 0.5 run 88 of 362 deferred starts had timed out waiting for
  the scan (below) and decoded at the cap.

**Deferred loads wait for the demand scan.** A texture whose mesh was built since the last scan had no demand
entry and started at the cap (48-99 a session, `textureLiteDemandUnknown`). It now waits for the scan
(`_liteDemandWaiting`, `textureLiteDemandHeld`), up to 5 s; 2.5 s was too short while a region loads (88
time-outs). Final cold session with both changes: 71 held, 0 time-outs, 404 textures in 44.0 Mpx resident against
40.9 Mpx demanded, 127 at 512 px (31%; 229 of 499 in the fourth round), 209 MB of decode allocation for 462
decodes (0.45 MB each; 0.70 in the fourth round's demand arm), 42 upgrades. One session each, with different
avatars present, so the comparison with the fourth round is indicative.

Not established: a decode time saving (JPEG2000 time was 36 s for 460 decodes in the final session and 95 s for
490 in the pair, by thermal state), and any change in frame rate (60 FPS settled before and after; the first
session after the test runs sat at 39-47 FPS for two minutes and a repeat after a pause at 58-60).

Tests `DemandScalesAreOneOutsideLiteMode`, `LiteDemandScalesPutTheObjectEstimateInRenderedPixels`,
`LiteTextureScaleOverrideIsClampedAndDefaultsToHalf`, `HalvingTheProjectedSizeMovesASurfaceOneBucketDownAtMost`.
Verification: `dotnet build LibFopSLop.slnx` clean, `dotnet test LibFopSLop.slnx` 2,613 + 49 + 1,404 + 1,051
passed, fixture render regression on a fresh fixture passed all six views, `gpuStress` on and off on the fixture
(60.7 > 54.1 > 60.6 FPS).

### Lite mode, sixth round (done 2026-12-22): neighbour regions in their own cells, scene detail level (LM11)

**Why static geometry never responded to a cull.** LM11 began as a detail level that shortens the main view's
draw distance and raises its small-object cull at draw time. Pinned at 0 (32 m, 16 px) under
`gpuStress repeat=5` it took the frame from 338k triangles to 326k and GPU busy from 34-38 ms to 32-34: nothing.
`/batches?kind=static` showed why: one cell held batches of 46k, 35k and 24k triangles with 65-88 m bounding
radii. `StaticCellOf` and `WorldScene.MarkStaticCellLocked` clamped positions into the region's own 8 x 8 grid,
and objects of neighbouring regions sit below 0 or above 256, so near a border they all landed in the edge
cells. At Bonifacio 240, 240 the corner cell held 2,770 of 3,846 objects and 191k of 273k triangles in a 98 m
sphere centred outside the region: always in the frustum, never beyond the draw distance, never small. This
was so in every mode, not only lite.

Fix: the grid is 24 x 24 and covers one neighbouring region on each side (`WorldScene.StaticCellMargin`,
`StaticCellIndex`, `StaticCellCenter`; positions further out share the outer ring). Same place, same camera,
live lite, separate sessions:

| | clamped grid | neighbour cells |
|---|---|---|
| cells with content | 11 | 32 |
| largest cell | 190,953 triangles, radius 97.7 m | 52,664 triangles, radius 34.0 m |
| triangles drawn a frame | 306k | 183-191k |
| opaque draws in view | 140 | 213-230 |
| render callback | 2.5 ms | 2.2-2.6 ms |
| GPU busy at 60 FPS (clocked down) | 10.0-10.4 ms | 9.4-9.7 ms |
| `gpuStress repeat=5`, dynamic resolution off: GPU busy | 34.2-37.9 ms | 25.7-28.0 ms |
| `gpuStress repeat=5`, dynamic resolution off: FPS | 22.9-25.1 | 30.1-34.2 |
| static builds in the first ~75 s / allocation per build | 135 / 3.8 MB | 60 / 3.2 MB |
| last static build | 49 ms | 33 ms |

The two columns are different sessions (15-17 avatars in each); the triangle counts and cell sizes
are structural, the times carry the usual session-to-session swing. Tests that named cells by their number in
the old grid go through `StaticCellTestHelper.RegionCell`. The fixture render regression passes unchanged (a
single region).

**Scene detail level (LM11).** `World/LiteDetailController.cs` holds a level from 1 to 0, fed once a frame from
the dynamic resolution controller's state (`WorldViewport.AdaptLiteDetail`): down 0.125 every 0.5 s while the
render scale is at its floor and smoothed GPU time is over the budget, or while the render callback is over 90%
of the frame; up 0.125 every 2 s once GPU time has stayed under 70% of the budget and the callback under 55% of
the frame. A level scales the full-detail avatar budgets (x0.25 at 0), the main view's draw distance (x0.5 at 0)
and its small-object cull (16 px at 0). `liteMode detail=` pins it.

What each part buys, `gpuStress repeat=5`, dynamic resolution off, alternating:

| | GPU busy | FPS | triangles |
|---|---|---|---|
| clamped grid, detail 1 (5 readings) | 34.2-37.9 ms | 22.9-25.1 | 286-339k |
| clamped grid, detail 0, distance and cull only (3) | 32.4-34.3 ms | 24.9-26.7 | 273-326k |
| clamped grid, avatar budget 200k > 60k (4 pairs) | 30.0-40.7 > 30.7-33.4 ms, not resolved | | 335k > 274k |
| neighbour cells, detail 1 (6) | 25.7-28.0 ms | 30.1-34.2 | 174-181k |
| neighbour cells, detail 0.5 (2) | 25.7-26.2 ms | 30.9-34.5 | 160-167k |
| neighbour cells, detail 0, all three parts (3) | 18.9-23.7 ms | 36.1-45.1 | 122-137k |

Each detail 0 reading against the detail 1 readings beside it: -13%, -18%, -26% GPU busy. With the dynamic
resolution on (scale 0.5 under this load), automatic against pinned at 1, back to back, four pairs: 50.3 / 37.4,
49.6 / 38.9, 48.7 / 41.0, 57.7 / 52.8 FPS, GPU busy 14.6-16.6 against 15.9-20.0 ms, render callback 8.0-9.2
against 9.1-13.7 ms. The level was at 0 by each automatic reading, 12 s after the pin was released (the frame
was still under 60 FPS there), and back at 1 at the reading 30 s after the load ended; without the load it stays
at 1 (two adjustments in a session, during login). On the clamped grid the same comparison gave 43.7 / 43.0, 39.7 / 33.2, 42.2 / 39.1 FPS.

At level 0 the view loses what is beyond 32 m (a far tree, a planter) and small fittings (lamps, a sign, a
hanging lantern); avatars stay, more of them as cards. A first version applied the culls in every pass, and the
impostor bakes (one avatar in a small target) came out empty, so carded avatars vanished: main view only now.

**Rejected: pruning tree recursion into larger leaf cards.** Trees are 93k of the 261k static triangles here
(`/cells?census=1`), so a first lite tree LOD replaced each side branch of the last one or two recursion levels
by a single leaf card sized to the area of the cards it stood for. Tessellated tree triangles 92.5k > 26.0k
(per tree by size on screen), 39.1k (one level), 22.5k (two). `gpuStress repeat=5`, dynamic resolution off,
against the unpruned readings beside each: by size 24.0 / 25.6 and 26.2 / 28.3-27.0 ms, two levels 25.8 /
27.2-28.1 ms, so 6-7%; bare trees 19.5 / 28.1-28.3 ms (-31%). Leaves cost fill, and the same area in fewer
cards is the same fill. The larger cards also magnify the leaf texture: a dogwood a few metres away turned into
a handful of oversized maple leaves. Removed; the thinning that replaced it in the code is LM12, unmeasured.

Open follow-ups are LM12 (trees and cut boxes are the static triangles here), LM13 (more draws with finer
cells) and LM14 (the level needs the dynamic resolution setting) in `renderer-todo.md`.

Verification: `dotnet build LibFopSLop.slnx` (Release), `dotnet test LibFopSLop.slnx` 2,624 + 49 + 1,404 + 1,051
passed (again after the leaf thinning switch went in, off), fixture render regression on a fresh fixture passed
all six views (repeated after the tree changes, see the review fixes below).

### Lite mode, review fixes (done 2026-12-22)

Six defects a review of the uncommitted lite work found, all fixed:

- **Kept components lost their triangles** (`WorldMeshClusterSimplifier`): a component kept whole (a thin strap
  beside geometry that clusters) still carried the position clusters of the last pass, so step 3 gave its
  vertices a sub index and the emit loop read that as "already written": every triangle pointed below the vertex
  base and `SimplifyAttachment` skipped it. Step 3 now marks every vertex of a component that is not clustered
  as not emitted. Test: `AStrapKeptWholeBesideAClusteredSheetKeepsItsTriangles`.
- **Depth cards drawn by the flat program** (`DrawImpostorBillboards`): the program followed `_liteMode`, not the
  card's format, so cards baked in lite (premultiplied over opaque black, alpha as transmittance) were black
  squares after lite mode or its depth cards were switched off, until their next bake. The program now follows
  the card (`DepthFar`, `DepthTexture`), and `AttachLiteCardDepth` bakes no depth card when the lite card
  program is unavailable. Live: lite off with 7 cards drawn, capture right after the switch shows no squares.
- **Cards of off-centre avatars always stale, every mode** (`UpdateImpostorBakes`): the view-angle and distance
  checks aimed at the pelvis while the bake recorded them towards the sampled geometry centre (`BodyOffset`).
  The check now aims where the bake did; the pelvis stays the reference of the movement test. Not reproduced
  live (needs an avatar whose drawn geometry sits about a metre off its body).
- **Held reloads dropped** (`DrainTextureReloadRequests`): a reload held for its demand bucket was dropped when
  the scene held the texture, which is always so for a reload after GPU eviction (the record stays, its payload
  released). Reloads of a held record are remembered as such and dropped only when the payload is back
  (`ShouldSkipHeldTextureLoad`, test `AHeldReloadIsOnlyDroppedWhenItsPayloadIsBack`). Not reproduced live.
- **Lite mode committed on twice replaced the restore record** (`NotifySettingChanged`): the Debug settings
  editor writes the flag before the switch runs, and the handler ran the switch whatever the previous value, so
  the on-branch captured the lite values as the settings to return to. The view model tracks the value the
  switch last applied (`_liteModeApplied`) and the setter keeps an existing record. Live: 128 m / quality 1,
  lite on 64 m / 0, committed on again, off: 128 m / 1; committing off twice changes nothing.
- **Card pool smaller than the lite card set** (`MaximumImpostorCards`): 20 slots (8 preferred + 12 forced)
  against up to 23 carded avatars in lite, so each bake evicted another avatar's card. The pool is one card per
  built remote avatar (24) and eviction takes cards nobody draws first. Not reproduced live (15 avatars
  present; 14 carded: 13 cards, 23.7 bakes a second, 58.5 FPS).

Verification: `dotnet test LibFopSLop.slnx` 2,626 + 49 + 1,404 + 1,051 passed; fixture render regression on a
fresh fixture passed all six views (this run includes the leaf thinning code, off).

### Lite mode, seventh round (done 2026-12-22): measurement tooling, masked depth pre-pass, leaf thinning (LM12)

The user asked for tooling to find and resolve bottlenecks. Until now a GPU question meant hiding one class of
geometry and comparing two readings by hand, on a laptop whose baseline moves 1.5-3x within minutes.

- **Scene pass GPU split** (`gpuSceneSplit`, `tools/sl.ps1 gpusplit`, `WorldViewport.GpuSceneSplit.cs`): every
  draw of a sampled frame is classed and each run of one class gets its own `GL_TIME_ELAPSED` query, with the
  render thread's time between the same switch points beside it. First readings, lite Bonifacio, per pass under
  `gpuStress repeat=5`: static opaque 1.6 ms (35%), static masked 1.1 ms + 0.25 ms depth (29%), remote avatars
  0.7 ms (14%), blend 0.23 ms, avatar blend 0.21-0.35 ms, terrain 0.16-0.2 ms, static depth 0.2 ms, water
  0.16 ms, cards 0.04 ms. So with avatars budgeted and carded, the lite frame's GPU time is static geometry,
  and nearly half of that is tree leaves. Cost of the tool itself: about 0.3 ms of render-thread time per class
  switch under ANGLE (9.8 ms for the 29 switches of a frame), which is why it samples one frame in four by
  default and reports `queryCpuMilliseconds`; the per-part CPU figures exclude it (scene pass 1.79 ms).
- **Interleaved A/B** (`tools/perf-ab.ps1`): A B A B ... A, each B against the mean of its neighbouring A
  windows, a verdict per metric (`resolved` / `same sign` / `noise`) from the rounds' agreement and the
  baseline's own movement. It resolved a 6% difference in a session where the baseline moved 8% between
  windows, and called two experiments noise that single pairs would have reported either way.
- **Depth pre-pass for alpha-masked static batches (every mode).** `DrawStaticDepthPrepass` took opaque batches
  only, so tree leaves (and the trunks, which share their batch) were shaded in build order, every layer
  nearer than the ones before it. `DrawStaticMaskedDepthPrepass` draws masked arena batches depth-only with the
  shadow program (base texture alpha only) at cutoff + 0.02, so depth is laid only where the colour pass,
  which tests the same texel against the plain cutoff, keeps the fragment; one-unit polygon offset as for the
  opaque pre-pass. Captures with it on and off are pixel-identical (frozen clock, lite and Balanced, 23 masked
  batches in view: mean 0, max 0). Interleaved, three rounds each:
  - lite, tree view, `gpuStress repeat=5`: masked colour 8.61 > 5.71 ms (-32.5%, resolved), terrain -17%
    (resolved), masked depth +1.1-1.5 ms, scene pass 21.09 > 19.45 ms (-5.9%, every round), FPS +7% (every round);
  - Balanced tier, same view, `gpuStress repeat=3`, baseline steady within 2.4%: masked colour 10.70 > 7.04 ms
    (-34%), terrain 3.13 > 2.33 ms (-25%), masked depth +1.10 ms, scene pass 31.56 > 28.50 ms (-9.5%), GPU busy
    37.1 > 34.4 ms (-6.9%), FPS 21.8 > 23.5 (+6.9%), all resolved. In that tier masked foliage was the largest
    part of the pass (34%).
  `LIBFOPSLOP_MASKED_DEPTH_PREPASS=0` / `depthPrepass masked=false`.
- **Leaf thinning measured, and switched by a governor** (`LiteLeafThinningGovernor`): thinning by size on
  screen (`leafThinning=0`) against full leaves, crowd view, `gpuStress repeat=5`, three rounds: masked colour
  6.26 > 3.74 ms (-40%), masked depth 1.46 > 0.71 ms (-53%), scene pass 26.39 > 23.44 ms (-11.6%), GPU busy
  -8.3%, triangles -8.7%, all resolved; FPS +6% (every round); terrain +19% (it shows through). Tree view by
  hand before the tool existed: about -20% GPU busy for levels 0 and 3, -7% for level 1, -27% bare. Captures
  (`agent-temp/lowend/r7-leaf*.png`): the trees read as the same trees but visibly sparser, worst on small
  potted plants close to the camera. Because it shows, it is not on by default: the governor thins after 3 s
  of GPU pressure (render scale below its maximum, or detail below 1) and restores after 20 s with the GPU
  under 75% of its budget. Observed live: pinned `detail=0.5` engaged it after 3 s (`leafThinningActive` 0),
  back at detail 1 it released between 12 and 26 s later (`leafThinningChanges` 2).
  The potted plants were then fixed in the same round: thinning by size skips trees with fewer than 48 leaf
  sets (`CountLeafSets`, checked against the generator for all 21 species), and a second stage thins those too
  once the detail level is below 0.7 (back at 0.875). First stage alone against full leaves, same view and
  stress: masked colour 6.30 > 5.09 ms (-19%), masked depth 1.52 > 1.08 ms (-29%), both resolved, tree
  triangles 158.9k > 127.1k (every tree: 117.1k); the scene pass total was noise in that run (baseline moved
  17% as the package clock recovered). Observed live: pinned detail 0.5 gives `leafThinningActive` 8, detail
  0.8 keeps 8 (dead band), 0.9 gives 0, and automatic detail restored all leaves 35 s later.
  Levels 2 and 3 build the same mesh for three-branch species (119.0k against 118.8k tree triangles in the
  region): the leaf counter advances by branches + 1 a tip, so with three branches "one in four" and "one in
  three" pick the same sets.
- **Rejected.** (1) Colour pass of pre-passed masked batches without depth writes, so the GPU could reject
  hidden fragments before shading despite the discard: no difference (scene pass -1.0%, rounds +4 -1 -2,
  noise); the driver already tests early. Removed. (2) `debugView 3` as a bound on shading cost: every part
  4-10% slower, the depth pre-pass included, so the difference is not shading (confirms the fifth round's note).

Checks: `dotnet test LibFopSLop.slnx` 2,636 + 49 + 1,404 + 1,051 passed (new `LiteLeafThinningGovernorTests`,
leaf set count and sparse-tree cases in `WorldFoliageTests`); fixture render regression on a fresh fixture
passed all six views; fixture with `-Foliage` (one masked batch) pixel-identical with the masked pre-pass on
and off.

### Lite mode, eighth round (done 2026-12-22): lite shading path and point light limit (LM15)

The scene split of the seventh round put static opaque colour at 35% of the lite scene pass after the depth
pre-pass, i.e. a per-pixel shader cost. The quality-0 variant of the official shading still ran, per pixel,
seven or so vec3 `pow` (exact sRGB transfers on the texel, the ambient, the sun term, the specular colour, the
emissive, the haze and the output), two vec3 `exp` (haze), the legacy highlight and environment code, and the
official attenuation for all eight selected local lights.

- **Lite shading path.** `uLiteShading` selects a block right after the alpha test that lights the face with
  sun + ambient (both sky models), diffuse local lights, emissive and the haze on the vertex normal, decodes the
  texel with x^2 and encodes with sqrt, and returns. The level is a variant constant (key bits 26-27, render
  mode moved to bit 28), so the lite programs contain nothing else, lose every sampler but the base texture
  (and skin palette / emissive map), and `ApplyLiteShading` gives the key bits of unread inputs one value so
  fewer programs are bound. Interleaved, Bonifacio crowd view, `gpuStress repeat=5`, official against lite
  shading, 3 rounds, all resolved: scene pass GPU 29.97 > 21.67 ms (-27.8%), static opaque 8.14 > 5.43 (-34%),
  static masked 5.74 > 3.50 (-39%), terrain -35%, remote avatars 8.40 > 6.39 (-25%), blend -41%, avatar blend
  -30%, GPU busy -22%, FPS 17.5 > 21.2 (+22%); render-thread time in the scene pass also fell 19%
  (15.5 against 19.2 ms under stress: fewer samplers to re-apply per texture change).
- **What is left in the lite lighting**, from two more variant-constant levels: texel and colour only
  (`shading=2`) against lite: scene pass -16%, static opaque -24%, masked -34%, terrain -39%, avatars
  unchanged (noise). Lite without fog (`shading=3`): static opaque -7%, terrain -7% (same sign), the rest
  noise. Eight local lights against none: static opaque -10%, masked -14%, blend -23%, scene pass -9%.
  So the lights were the largest remaining term, the haze a small one, and avatars are not shading-bound at all
  (their GPU time is geometry: see the avatar rounds).
- **Local lights.** The lite light is the official attenuation rewritten as one line,
  `clamp(y - distance * w)`, with y = 1 / (1 + falloff) and w = y / size computed on the CPU into the two
  components of `uLightParams` the official path never reads: no branch, no division. Lite wants at most 4
  point lights a frame (`LitePointLights`, 2 below half scene detail) instead of 8: `WorldLightKey.KeepBest`
  excludes the rest before the selector runs, so they fade out like any light that lost its slot. 8 against 4:
  static opaque -4%, masked -9%, terrain -8%, blend -6% (resolved), scene pass -3.8% (every round).
- **Old lite against the new defaults** (official shading + 8 lights, lite shading + 4), same view and stress,
  3 rounds: scene pass GPU 30.51 > 20.44 ms (-30.7%), static opaque -35%, masked -46%, terrain -44%, avatars
  -27%, blend -43%, GPU busy 38.9 > 27.5 ms (-25.6%), all resolved; FPS 16.8 > 24.3 (+53 +34 +36; the first
  baseline window was throttled).
- **Looks.** Captures against the official shading at a fixed render scale with a frozen clock: mean difference
  4.0 (tree view) and 7.0 (crowd view) of 765 by day, 8.0 and 10.8 at night, lamp-lit floor 10.4. What changes
  visibly: shiny legacy faces and metallic PBR faces show their base colour instead of the dim sky-gradient
  reflection lite gave them (no probes at quality 0), so some clothing and the fixture's metallic checker and
  mirror wall are brighter. `agent-temp/lowend/r8-*.png`.
- **Why `debugView 3` never bounded anything**: its early `return` sits behind a uniform test, which ANGLE's
  HLSL flattens when implicit-derivative samples follow. Only variant constants remove code.

Checks: `dotnet test LibFopSLop.slnx` 2,639 + 49 + 1,404 + 1,051 passed (lite key and `KeepBest` tests added);
fixture render regression (official shading, lite off) passed all six views with the new shader source; 80
variants linked on the fixture in lite, none failed.

### Lite mode, ninth round (done 2026-12-22): late sky, what the lite frame is bound by, flat faces (LM16)

**Late sky (done, every mode).** The sky was the first draw of the frame, a full-screen triangle with the
depth test off, so every pixel the scene later covered had run the sky shader (atmosphere, two cloud layers,
sun, moon). `WorldViewport.DrawLateSky` (`WorldViewport.GpuSceneSplit.cs`) now draws it inside the main
scene pass after the opaque phase (static, avatars, flexible) and before everything that blends over it
(impostor cards, land owners, glow, water mask and refraction copy, transparency): the sky vertex shader
takes `uSkyDepth` and puts the triangle on the far plane, the depth test is LEQUAL with depth writes off, and
the stars (already at `clip.xyww`) follow in the same state. Water reflection and probe captures keep the
sky-first order. `lateSky enabled=false` / `LIBFOPSLOP_LATE_SKY=0` is the old order; `renderer.lateSky`;
the scene split has a `Sky` part. Without the `uSkyDepth` uniform the old order stays (the triangle would sit
at mid depth).

- Same image: fixture captures late against first are identical (mean 0, max 0) at the default tier and in
  lite, and the render regression passes all six views. Live lite captures with a crowd in view differ by
  mean 0.6 of 765 by day and 6.6 at night; the night pair, looked at, differs where name tags and avatars
  moved between the shots (the day pair was not inspected).
- Lite Bonifacio, `gpuStress repeat=5`. Crowd view (sky on about a third of the screen): sky 1.62-1.74 ms as
  the first stage against 0.47 ms as the scene part (-72%); the sum of sky and scene is inside the noise of
  that view. Looking down at the plaza (no sky on screen), five interleaved rounds: GPU busy 18.39 > 15.34 ms
  (-14.3%, rounds -14 -17 -14 -13 -19, resolved), FPS +5.2% (+5 +7 +6 +3 +5, same sign).
- Unstressed at render scale 1: 0.67 ms as the first stage, 0.20 ms as the scene part.

**The lite frame is triangle-bound, not pixel-bound.** With lite shading in, the same crowd view unstressed
at render scale 1 against 0.5 (a quarter of the pixels, dynamic resolution pinned off, three rounds, all
resolved): scene pass GPU 5.68 > 4.16 ms (-23%), static opaque 1.50 > 1.24 (-14%), static depth 0.26 > 0.24,
static masked 0.95 > 0.55 (-40%), masked depth -34%, remote avatars 1.17 > 0.84 (-24%, with 11% fewer
triangles from the pixel culls), particles -58%, late sky -63%, GPU busy 8.97 > 7.42 (-14%). So about three
quarters of the scene pass does not follow the pixel count, and the dynamic resolution has little left to
give below the lite maximum; what is left is geometry (270-310k triangles a pass here). Under
`gpuStress repeat=5` the same comparison (0.75 against 0.5) moves static opaque not at all, but that state
is no longer a clean GPU bound: the render callback is 31-33 ms of a 42 ms frame, so the timer queries include
time the GPU waits for the CPU. Judge pixel questions unstressed.

Things tried on the way that say nothing: `staticMultiDraw` (ANGLE has no multi-draw here, both states loop
`glDrawElements`) and `staticLayerMerge` (by the arena counters 37 merged draws become their 86 members;
static opaque GPU unchanged, so it is not bound by the call count). `opaqueStaticExperiment mode=2` (no
pre-pass, colour pass plus a depth-rejected colour-masked redraw) costs +4.1 ms static opaque and +2.9 ms
static masked over five passes; taking off what the missing pre-pass costs (below), a redraw that shades
nothing is roughly 3.3 ms against 5.5 ms for the normal colour pass. That estimate comes from the stressed
state and carries its caveat.

**Rejected: no depth pre-passes in lite.** With lite shading cheap the pre-passes might have cost more than
they save. `depthPrepass enabled=false masked=false` against both on, crowd view, stress 5: static opaque
+15%, static masked +48%, terrain +287% (resolved), scene pass +6.4% (same sign), FPS -9.9%. They stay.

**Rejected as a default: flat faces (LM16).** `LLVolume::generate` splits every profile edge of a prim into
`detail * 0.66 + 1` pieces and the path into as many steps, so a plain box is 48 triangles at detail 2.5 and
108 at detail 4. On a straight untwisted sweep of a square or triangular profile every face is a flat
parallelogram and 12 triangles show the same surface. `WorldVolumeMeshBuilder.LiteFlatFaces` builds such prims
with split 0 (and keeps the normal wrap on S that the three-row split mesh has and the two-row one loses to
the official `s_bottom_converges` self-comparison, which would crease a round hole); tests pin the triangle
counts, equal area per face and that every vertex is one the official mesh has with the same normal and
texture coordinate. Cached per-object static geometry is keyed on it (`StaticObjectCacheKey.FlatFaceSize`);
without that the switch rebuilt cells from the same cached objects and changed nothing.

- Bonifacio lite: box triangles 157.2k > 133.0k, static total 411.6k > 387.4k (-6%). Stress 5, three rounds:
  static opaque GPU -8.8% (-9 -12 -5, resolved), static depth -12.5% (resolved), scene pass -2.9%, GPU busy
  -3.0%, FPS +2.7% (same sign).
- The prims that gain are the 5-10 m ones: a limit of 2.5 m saves 0.4k triangles, 5 m 3.3k, 10 m 24.2k, no
  limit 24.2k. Smaller prims are already at detail 1.5 or below at the Low tier, which has no split.
- It is not the same image. A single prim is (the fixture's opaque boxes and the live static scene near the
  camera compare black), but in two of three static live views something changed, and it followed the
  tessellation in either capture order: a far wall strip showed a lighter surface (about 1,150 pixels), and a
  floor grew a dotted line across it. A 10 m limit keeps both artefacts. That is the pattern of coplanar or
  nearly coplanar prims resolved by depth rounding, which differs per triangle (the prims were not traced).
  Builds in Second Life are tuned against the official tessellation, so any other triangulation re-rolls
  those. Fixture: 26 pixels differ in lite (825 > 369 triangles); at the default tier the mirror panel
  differs visibly (the render regression fails its reflection and beam views with `flatFaces=2`).
- Left in as an experiment, off: `liteMode flatFaces=1` (lite) or `2` (every mode), `flatFaceSize=<m>`,
  `LIBFOPSLOP_LITE_FLAT_FACES=1`.

**Tooling.** `tools/perf-ab.ps1` kept its scene-split object in `$split`, which PowerShell treats as the
`-Split` switch (names are case-insensitive): after the first window a run without `-Split` warned about
missing split frames. The local is `$sceneSplit` now.

Checks: 2,651 + 49 + 1,404 + 1,051 tests pass; the fixture render regression passes all six views.

### Lite mode, tenth round (done 2026-12-22): GPU-only load, the flat varying behind "triangle-bound", vertex stage variants

**One `flat` varying made every world draw three times as expensive in its geometry stages (fixed, every
mode).** The world shader passed the layer slot of a layer-merged static draw to the fragment stage as
`flat out float vMergeLayer` (added with the static layer merge). OpenGL takes a flat varying from a
triangle's last vertex and Direct3D from its first, so ANGLE's Direct3D 11 back end gives a program that
declares one a geometry shader, on every draw of every variant, merged or not. Nothing in GL reports it; it
read as "the frame is triangle-bound" for two rounds (ninth round, AR13). All three vertices of a triangle
carry the same slot, so the varying is smooth now and interpolation returns the same value;
`LIBFOPSLOP_FLAT_MERGE_LAYER=1` puts the old form back for an A/B. A test
(`ShaderVariantTests.WorldShadersDeclareNoFlatVarying`) keeps `flat` out of the world shader.

How it was found, live lite Bonifacio (240, 240, 42), crowd view, Iris Xe, GPU held at full clock by the
ballast below:

- A depth-rejected, colour-masked redraw of the opaque static batches (nothing shaded, nothing written) cost
  0.65-0.67 ms with the colour program and 0.24 ms with the depth-only pre-pass program
  (`opaqueStaticExperiment mode=4` against `5`). One draw per batch or coalesced ranges made no difference, and
  the ratio (3.0, nine samples 2.70-3.29) was the same at 800 x 500 and 1600 x 1000: a per-vertex or
  per-triangle cost of the colour program, not pixels and not draw calls.
- Folding `uParticleInstancing` and `uMergeLayerMode` to zero brought the ratio to 2.75, constant texture
  coordinate sets 1-3 to 2.37, constant normal, height and colour outputs no further.
- Stand-alone probe programs with the world attributes (`WorldViewport.VertexStageProbe.cs`): four outputs
  1.0, two outputs 1.0, the world shader's nine outputs including the flat one 2.5-3.0. Without `flat` in the
  world shader its own ratio fell to 1.40-1.54 while the probe that keeps `flat` stayed at 2.8-3.3.

**Vertex stage variants (done, every mode).** What was left above the depth-only program was the three extra
texture coordinate sets: attributes read and varyings handed on for every vertex although only planar-mapped
and multi-set PBR faces read them, plus the instanced-particle branch that reads them as instance data.
Key bit 28 (`GlProgramVariantGroup.PlainCoordinatesBit`, render mode 0 only: all five `u*TextureCoordinateSet`
uniforms and `uParticleInstancing` are zero) compiles a vertex stage that writes constants to sets 1-3 and has
no particle branch, and a variant without the array page (bit 25 clear) folds `uMergeLayerMode` to zero
(`SpecializeVertex`, now static and tested). The render mode moved to bits 29-30. Depth-rejected redraw ratio
with it: 0.94-1.08, the depth-only program's cost. 24 variants in the lite session, none failed to link.

Measured back to back by restarting the same view with and without `LIBFOPSLOP_FLAT_MERGE_LAYER=1`, scene
split per frame under `gpuStress ballast=8` (ms; FPS under ballast is too noisy here to quote):

| build | scene pass | static opaque | static masked | remote avatars | avatar blend | terrain |
| --- | --- | --- | --- | --- | --- | --- |
| lite, flat (4 readings) | 3.51-4.36 | 1.05-1.29 | 0.54-0.70 | 0.56-0.72 | 0.34-0.43 | 0.10-0.12 |
| lite, smooth (6 readings) | 2.49-3.01 | 0.66-0.85 | 0.47-0.76 | 0.14-0.32 | 0.14-0.19 | 0.06-0.08 |
| lite, smooth + plain coordinates (6) | 2.39-2.82 | 0.67-0.82 | 0.42-0.55 | 0.14-0.26 | 0.10-0.22 | 0.06-0.10 |
| default tier, flat (2, no ballast) | 10.52-10.88 | 3.10-3.19 | 2.29-2.33 | 1.95-2.06 | 0.87-0.89 | 0.31-0.34 |
| default tier, new (2, no ballast) | 8.62-8.77 | 2.99-3.03 | 2.20-2.29 | 0.83-0.87 | 0.30-0.32 | 0.30-0.32 |

Lite scene pass about -30%, remote avatars and avatar blend -55 to -60% in both tiers (3.0 million avatar
indices at the default tier), default tier scene pass -19% and 50.0-54.1 > 58.1-59.0 FPS in that view. Static
parts move less at the default tier because they are shading-bound there. The plain-coordinate step does not
resolve on the whole pass (it is worth about 0.1 ms of the redraw).

Same picture: the fixture render regression passes all six views; live, frozen-time captures with
`staticLayerMerge` on against off differ in 2 pixels, a no-change control pair in 1 at the same place.

**What the lite frame is bound by now.** Same view, ballast 8:

- Pixels again. 1600 x 1000 against 800 x 500: scene pass 2.39-2.76 > 1.16-1.42 ms, static opaque 0.70-0.79 >
  0.38-0.47, static masked 0.45-0.55 > 0.17-0.22, the two depth pre-passes 0.54-0.59 > 0.36-0.42. Before the
  fix the same pair read 3.4-3.8 > 2.42. So the ninth round's "three quarters of the scene pass does not follow
  the pixel count" was the geometry shader, and the dynamic resolution has its lever back.
- The whole frame's own GPU work by stage queries at full clock: scene 1.85 ms, scene alpha 0.39, post 0.13,
  HUD 0.07, impostors 0.01: about 2.5 ms.
- Depth pre-passes re-judged with cheap geometry (`depthPrepass enabled=false masked=false`, three rounds):
  scene pass +8.3% without them (+17 +8 +8, resolved): static opaque +40%, static masked +54%, terrain
  0.06 > 0.33 ms, against 0.51 ms of pre-pass saved; render-thread scene CPU -9% (0.2 ms). They stay.
- CPU, 15 s sample at 60 FPS: the UI thread is busy 21% of the time, 16.3% in the render callback (2.7 ms a
  frame; `DrawSceneBatches` 12.5%, of which `DrawBatchCore` 8% with 5.3% self, which is the driver's draw call;
  deferred static opaque 4.3%, dynamic opaque 3.2%, transparent 3.2%, variant `Apply` 1.5%); Avalonia's
  compositor thread 15%.

**Tooling added.**

- GPU ballast (`gpuStress ballast=n`, 0-512; `Controls/WorldViewport.GpuBallast.cs`): n full-screen draws of a
  48-step arithmetic loop into a private 1024 x 1024 target before the frame's own work. About 1.6 ms of GPU
  a draw on Iris Xe and almost no CPU: ballast 4 gives 57.8 FPS in the lite crowd view, 8 gives 43, 16 gives
  27, 32 gives 18.5. The GPU runs at full clock and the frame stays GPU-bound, where `repeat=5` made the lite
  frame CPU-bound. The render callback's CPU figure (6-19 ms) is then the thread blocked on the GPU, not work.
  `tools/perf-ab.ps1 -Ballast n`; `renderer.gpuSceneSplit.ballastDraws`.
- Prim form census (`/cells?census=1`, `prims`): static prim objects and tessellated triangles by path curve,
  profile and the cuts that change tessellation (`SecondLifeSceneGeometry.PrimForm`).
- `opaqueStaticExperiment mode=4..8`: the depth-rejected redraw of the opaque arena batches, timed as the
  `StaticDepth` part, with the bound colour program (4), the depth-only program one draw a batch (5) or a
  vertex stage probe program (6 four outputs, 7 two, 8 the world shader's nine with a flat one). The ratio of
  4 to 5 is the colour program's geometry-stage cost over the floor.

**Lite sessions present through the low-latency swap chain (done, Windows).** With the GPU held over one
refresh the default window composition mode does not use the GPU it has: the frame waits for the GPU before
the next one starts, misses the refresh and takes two. `agent-temp/lowend/presentcost.ps1` restarts the viewer
per `LIBFOPSLOP_COMPOSITION` mode under a fixed ballast and reads frame rate, GPU busy time (3D engine
utilisation x interval) and the interval histogram; the ballast's own cost moves with the thermal state (13-22
ms for the same 14 draws), so the comparable figure is the share of time the GPU is busy:

| lite fixture, ballast 14 | FPS | GPU busy share | frames at one / two refreshes |
| --- | --- | --- | --- |
| default (3 rounds) | 50.1, 41.8, 31.5 | 65%, 69%, 68% | 151/89, 162/77, 0/240 |
| `lowlatency` (3 rounds) | 42.8, 58.8, 43.5 | 97%, 97%, 97% | 138/99, 228/11, 142/97 |
| `dcomp` (2) | 34.2, 33.7 | 53%, 59% | |
| `redirection` (2) | 57.6, 49.0 | 91%, 90% | |

So for the same GPU cost a frame the swap chain delivers about 1.4 times the frames on the fixture. Live lite
Bonifacio (ballast 12, two rounds, the CPU clock between 39 and 72%): default 83% and 88% busy, swap chain 96%
and 96%: a smaller gain there, about 10-15%. Frames still land on refreshes in both modes (none between 20 and
28 ms); the swap chain mixes one- and two-refresh frames where the default settles on two. CPU per frame is
the same once the clock and the frame rate are taken out (the processor clocks lower while the GPU is
saturated, so the raw process figure reads higher). At 60 FPS the modes do not differ. `SelectComposition`
therefore returns `lowlatency` when lite mode is on in the saved settings (`FrameThreadPolicy.SavedLiteMode`,
read before the window exists), as it already did for one and two processors; `LIBFOPSLOP_COMPOSITION=default`
opts out. Confirmed live: a session started with lite saved reports `composition=lowlatency`. A live comparison
under heavy throttling (clock 38-43%) was unusable in either direction and is not counted.

Also checked: the render thread does not busy-wait for the GPU. Per-thread CPU at ballast 0 / 8 / 16 / 32: the
UI thread 25 / 23 / 25 / 17% of a core while the frame rate fell to 14 FPS, the process 77 / 69 / 93 / 71%.

Things tried that say nothing: `staticLayerMerge` on against off (static opaque unchanged). Considered and
not done: a lite vertex format diet (the static vertex is already packed: float position, byte normal, float
uv, byte colour, half-float uv1-3), tree billboards.

Checks: 2,672 + 49 + 1,407 + 1,051 tests pass; the fixture render regression passes all six views.

### Lite mode, eleventh round (done 2026-12-22): the cold start on two processors

What a weak machine's first minute looks like: lite mode saved in the settings, `DOTNET_PROCESSOR_COUNT=2` plus
a two-processor affinity, a fresh process logging in to Bonifacio (240, 240, 42), every frame recorded from the
moment the World tab is selected (`tools/frame-hitches.ps1`; a hitch is a frame interval over 33 ms). The mean
frame rate hides it: the first run was 52 FPS over 95 s with 14.1 s of that in 125 hitches, one of them 3.1 s,
and in 120 of them the render callback was a small part of the interval ("outsideRender"). The process was not
out of CPU on average (65-105% of 200%).

**A neighbour's object cache file was read under the cache's lock (fixed, every mode): the 3.1 s freeze.** CPU
stacks over the load (`tracewalk -- stacks`, `-- gaps`) showed three threads in one chain: a thread-pool
thread decompressing and parsing a region's cache file inside `ObjectDiskCache` while holding its gate
(`EnsureLoadedLocked < HasEntries < OpenNeighborAsync`, about 3.0 s); the session thread waiting for that gate
in `Store < ObjectController.ObserveLocked` while holding the object lock; the UI thread waiting for the object
lock in `MainViewModel.UpdateAudio` (2.2 s). `ObjectDiskCache` now reads a region file outside the gate
(`EnsureLoaded`: the first caller reads, others wait on that region only, then the file rows merge under the
gate unless the session touched them meanwhile). Stores, removals and material-override stores never wait for a
read; lookups and the flush of that region do, so a region is never written before its file has been merged.
Tests: `StoresAndRemovalsDoNotWaitForARegionFileBeingRead`,
`ARegionThatOnlyEverHadRowsStoredKeepsItsFileRowsWhenFlushed`. After it the longest frame of a two-processor
start was between 185 and 1,979 ms over 28 runs (median about 700 ms; 217-409 ms in the six runs without PGO
below) instead of 3,065 ms. On its own the fix did not shorten the total: three runs after it had 18.8-20.9 s
of hitches against the one 14.1 s run before, on a warmer machine, which is the spread of this measurement.

**Cache trims sorted the whole cache on every insert (fixed).** `WorldGeometryAssetService`,
`WorldMaterialAssetService` and `WorldPbrMaterialAssetService` found their least recently used entry with
`Where/OrderBy/FirstOrDefault` and compared the result with `default` through `KeyValuePair.Equals`
(reflection): 0.36 s of the traced load. Now one pass.

**Dynamic PGO off (done, every mode): the largest part.** Per-thread CPU by name (`tools/thread-cpu.ps1`, which
sees the native threads the managed sampler cannot) put the runtime's tiering thread second after the UI thread:
13-17 s of CPU in the first minute, at normal priority while the UI and composition threads run below normal on
these machines. With PGO the runtime compiles every hot method three times (tier 0, instrumented, tier 1 with
the profile). `<TieredPGO>false</TieredPGO>` in `LibFopSLop.Avalonia.csproj`; `DOTNET_TieredPGO=1` restores it.
Cold starts, first minute, interleaved:

| | PGO on | PGO off |
| --- | --- | --- |
| two processors: hitch time (s) | 10.5, 12.1, 13.6, 12.6 | 8.6, 8.2, 5.9, 5.7 |
| two processors: FPS | 52.3, 50.8, 49.3, 50.2 | 53.6, 53.9, 55.7, 55.9 |
| two processors: process CPU (% of one) | 80, 83, 84, 86 | 69, 70, 69, 65 |
| two processors: tiering thread CPU (s) | 13.7, 13.2, 13.2, 15.9 | 5.8, 5.1, 5.6, 6.3 |
| total JIT time, methods (`runtime.jit`) | 29.3 s, 77.0 k | 13.9 s, 61.7 k |
| eight processors: hitch time (s) | 3.0, 1.8 | 1.7, 0.5 |
| eight processors: process CPU | 128, 94 | 72, 62 |

In the two-processor rows the first three values of a cell are the environment variable on the build before
the change (three interleaved pairs) and the fourth is the shipped setting against `DOTNET_TieredPGO=1`; the
JIT totals are from that last pair. Two more two-processor runs of the shipped build: 7.0 and 4.9 s of hitches
at 55.1 and 56.4 FPS. Runs with PGO on earlier the same day ranged up to 18.8 s. What PGO buys once warm was not measurable: render callback
after 30 s 2.48-2.57 ms with it and 2.47-2.75 without on two processors, 2.12-2.18 against 2.10-2.12 on eight;
the dense fixture 1.17-1.23 against 1.22-1.24 ms; the JPEG2000 test suite 35-42 s against 33-34 s.

**Checked and kept: the two-processor thread priorities.** The same start with
`LIBFOPSLOP_FRAME_PRIORITY=default`: 23.3 FPS and 61 s of hitches in 85 s, against 49.9 FPS and 16.3 s.

**Tried, no gain.**

- The tiering thread at a lower priority (set from outside the process; managed code cannot reach it): lowest
  14.0 and 12.1 s of hitches against 18.8, 15.5 and 13.0 at normal, below normal 10.4 and 14.6. The same
  direction as PGO off but smaller, and not something the viewer can do portably.
- A ReadyToRun publish (`-p:PublishReadyToRun=true`): with PGO on 12.5 and 16.7 s against 13.6 and 18.5; with
  PGO off 7.3 and 6.6 against 7.0 and 4.9. It halves the methods compiled (32 k against 62 k) but not the time
  (8.4-10.2 s against 11.8-12.8 s), and nothing in the frames.

**Tooling added.**

- `tools/frame-hitches.ps1`: every frame of a window from `/frames`, hitches charged to their largest stage or
  to "outsideRender", frames/hitches/hitch time per 15 s, `-ThreadCpu`, `-Json`.
- `tools/thread-cpu.ps1`: CPU per OS thread with the runtime's thread names and, for unnamed native threads,
  the module they started in (the Intel driver's two threads took 7-8 s of the first minute).
- `tracewalk -- stacks <trace> [top] [method] [thread]` (full stacks for a method or thread) and
  `-- gaps <trace> [top] [marker=OnOpenGlRender] [minMs]` (what the UI thread was in during stretches without
  the render callback, runtime suspensions by reason, GC counts; capture with
  `Microsoft-Windows-DotNETRuntime:0x1:4` added).
- `/status` `runtime.jit` (methods, compile time, IL bytes, `tieredPgo`), `runtime.processId`,
  `runtime.processors`. `tools/start-live-viewer.ps1 -ExePath` starts another build of the viewer.
- A warning for traces on two processors: the sample profiler suspended the process 10,412 times for 13.4 s
  of a 40 s trace (GC: 19 collections, 42 ms). Use a trace to find who holds what, and untraced
  `frame-hitches` runs for timing.

What still hitches is in `renderer-todo.md` LM18.

Checks: 2,681 + 49 + 1,409 + 1,051 tests pass.

### Lite mode, twelfth round (done 2026-12-23): a busy city on two processors

Bonifacio no longer shows what a weak machine is short of (54-56 FPS in its first minute after the eleventh
round), so this round moved to London City (128, 128, 25): 56-69 avatars, 22,700 objects, lite saved in the
settings, `DOTNET_PROCESSOR_COUNT=2` plus a two-processor affinity. Settled, the committed build ran 50-53 FPS at
137-157% of a processor with 6-7 s of hitches in 34 s, nearly all "outsideRender"; `tools/thread-cpu.ps1` put
thread-pool workers at 52% of a processor in one 15 s window although nothing was loading.

*Correction (thirteenth round):* the scratch script that started these sessions sent `perfTune drawDistance=128`
about 14 s after `selectWorld`, so every London City number in this section, both columns of the load table
included, is lite mode at a 128 m draw distance, not at the 64 m the lite preset applies. The comparisons hold
(both sides ran the same way); the absolute numbers are for a scene about three times as large as a lite
user's. The eleventh round's "lite saved" Bonifacio starts ran through the same script. Numbers at 64 m are in
the thirteenth round below.

**Background mesh rebuilds were the largest avoidable cost.** A CPU trace of the settled scene
(`tracewalk -- cpu`, `-- stacks <trace> 26 BuildCore`) had more samples in `WorldMeshBuilder.Build` than in
`OnOpenGlRender` (1,528 against 1,593 of 5,795 a thread). New counters (`renderer.meshBuilds.buildTimeMs`, wall
time per builder since start) put it at 42-45% of a processor: the static build 223-251 ms each, once a second;
the dynamic build (flexible prims, moving prims, proxy bodies) 42-47 ms each, 4.2-5.4 times a second; the
remote avatar overlay 20-25 ms, 1.2 times a second.

- *Duplicate-prim counting compared positions last (fixed, every mode).* `CountDuplicatePrimitives` built a
  full key for every root prim on every static build: geometry, transform, parameters and every face material
  hashed (`DuplicatePrimKey.GetHashCode`, `WorldSurfaceMaterial.GetHashCode`), 386 of the static build's 832
  samples, nearly always to find no coincident copy. Copies share an exact position by definition, so positions
  are counted first and keys are built only for prims that share one (`DuplicatePrimCounts`); lookups test the
  position before building a key. Static build 223 and 251 ms > 87 and 82 ms each (interleaved, two processors,
  a temporary switch restoring the old scan); all builds 42.2 and 45.1% > 34.0 and 34.0% of a processor.
  Test: `PrimsThatShareAPositionButDifferAreAllBuilt` next to the existing stacked-alpha test.
- *The sizing pass ran for builds that take nothing from it (fixed, every mode).* Before its object loop every
  build walked all objects resolving `IsWorn` (a parent-chain walk each). The static cell build uses none of
  its results and now skips it; the dynamic build runs the cheap self-animation tests first. Not measurable
  on its own (dynamic build 42 > 42-49 ms).
- *Lite stretches the two cadences that follow scene changes.* Any scene revision asks for a dynamic rebuild,
  and in a crowd the revision moves all the time, so the floor (three build times, at least 0.1 s) was the
  cadence: five builds a second to move far avatars' stand-ins. `SelectDynamicRebuildFloor` scales the floor by
  the lite cadence and raises it to 0.2 s times the scale (0.5 s). The static build likewise ran every second
  for as long as scripted objects kept changing; a change first seen before the usual wait after the previous
  build had passed is now churn (`IsStaticChurn`) and waits 2.5 times as long, while a change after a quiet
  spell still builds at once and camera-triggered rebuilds are not stretched. Runtime A/B in one session
  (`liteMode cadence=1` against `2.5`, twice each, 30 s): all builds 35.9 and 37.6% > 15.3 and 16.1% of a
  processor (static 1.0-1.1 > 0.5 a second, dynamic 5.1 > 1.8-1.9, remote avatars 2.8-2.9 > 1.3); process CPU
  141 and 151% > 132 and 134%. Proxy bodies now move in half-second steps.
  Tests: `TheDynamicMeshFloorStretchesWithTheLiteCadence`, `OnlyAStreamOfStaticChangesCountsAsChurn`.

**The build ring (lite: 16 m beyond the draw distance instead of 48 m).** `renderer.textureCache
.activeTextureSources` showed 6,992-7,068 of 7,400-7,500 active textures held by static cells while 620-1,300
of 16,000 static batches were drawn: everything built loads its textures, and at lite's 64 m draw distance the
48 m ring makes the built area three times the drawn one (112 against 64 m radius). `renderer.meshBuilds
.buildRing` counted 16,970 objects inside the ring and 5,700 beyond it, 433 kept only because their size
reaches in (measured at the 128 m of the correction above, a 144 m ring; at 64 m the 80 m ring holds 5,554
objects with 16,059 beyond). 48 m > 16 m at rest: cells 87 > 77, batches 16,005-16,059 > 14,086-14,143, static cell textures
7,014-7,068 > 6,219-6,381, GPU textures 7,492-7,617 > 6,768-6,910. The build re-centres after three quarters of
the margin (12 m) so the camera does not reach unbuilt ground while a build runs. Moving the camera 100 m at
8 m/s and back (`agent-temp` script over `cameraPose`, two processors): 48 m ring 38.8 and 37.6 FPS with 6.9
and 7.7 s of hitches in 16 s, 8 and 9 static builds; 16 m ring 48.7, 41.6, 36.5 and 41.3 FPS with 3.9, 5.8, 7.9
and 6.6 s, 10-15 builds. More builds, no worse to move through. `LIBFOPSLOP_LITE_BUILD_MARGIN` overrides.
Test: `LiteModeBuildsANarrowerRingAndRecentresItSooner`.

**A cached cell is reused only while the same objects are in range (fixed, every mode).** The cell cache
replayed a cell whenever the scene had not changed it and the camera's distance to it had changed by less than
a quarter. The ring moves with the camera though: objects that had come into range since the cell was built
stayed out of it until that band was left, and a cell the camera had left kept its geometry and textures as
long. With the 48 m ring the band never reached inside the draw distance; with 16 m an object could be missing
a few metres inside it. The ids of the in-range objects of each cell are now summed into the cell's cache
serial (`StaticCellMembershipTerm`), so exactly the cells whose membership changed rebuild, from the per-object
cache. Test: `ACachedCellFollowsTheObjectsInsideTheBuildRing`.

**Transparent batches (LM10) looked at, nothing changed.** A census of the static blended draws
(`drawStats.transparentOrder.staticKeys`: faces, triangles, why each material is blended, the texture, its share
of soft-alpha texels from `WorldPixelAlpha.SoftAlphaShare`) in three lite Bonifacio views: 58, 100 and 132
static blended draws over 12-13 material keys, nearly all `textureSoftAlpha` with face alpha 1 on two visually
identical 512 px translucent pane textures of the pavilion's glass roof. Real translucency: an alpha test or a
dither would change the look. `transparentOrder faceSort=false` against the default over four `perf-ab` rounds:
render 2.70 against 2.76 ms, 580 against 586 draws; the sorted runs already equal the unsorted batch count.
The remaining idea (merging blended runs across textures) is in `renderer-todo.md` LM10.

**Tooling.** `/status` gained `renderer.textureCache.activeTextureSources`, `renderer.meshBuilds.buildRing`,
`renderer.meshBuilds.buildTimeMs`, `renderer.liteMode.staticBuildMargin` and
`drawStats.transparentOrder.staticKeys`; `/texture?id=` loads a texture again when the scene released its
pixels after the upload (every array texture, so the endpoint had stopped returning scene textures).

**A load is only comparable at the same texture-cache state.** The first London City run of the session was a
first visit: 28.9 FPS over 96 s, 58.8 s of hitches, 182% CPU, 16.6 s of UI-thread texture uploads (3,645 at
4.55 ms each; 0.75-1.2 ms each when the processors are not saturated), thread-pool workers 52 s. The next start
of the same code ran 53 FPS: its 7,000 textures came from the decoded cache. The before/after below therefore
alternates this tree with the committed one built in a worktree (`git worktree add --detach`, started with
`tools/start-live-viewer.ps1 -ExePath`), all with a warm cache. One baseline run that spent 20.8 s in ANGLE's
shader compile threads (the first start of that executable) is left out.

First 90 s after `selectWorld`, London City, lite saved, two processors, warm texture cache, alternating (the
last two runs of this round with the cell membership rule in, the first two without):

| | committed tree | this round |
| --- | --- | --- |
| FPS | 45.2, 46.2, 42.6 | 50.4, 55.9, 51.1, 52.5 |
| hitch time (frames over 33 ms) | 28.9, 26.6, 34.0 s | 18.8, 7.9, 16.9, 14.9 s |
| frames over 100 ms | 58, 83, 115 | 71, 8, 55, 45 |
| process CPU (of 200%) | 159, 149, 160% | 128, 112, 128, 123% |
| render callback per frame | 10.6, 9.7, 11.8 ms | 8.8, 7.3, 8.6, 8.2 ms |
| texture upload per frame | 2.97, 2.59, 3.41 ms | 1.76, 0.82, 1.64, 1.51 ms |
| thread-pool worker CPU | 24.8, 29.9, 37.5 s | 29.7, 15.6, 22.6, 14.5 s |

The render callback and the uploads are shorter only because the UI thread is preempted less: the same calls,
on processors that are no longer saturated. Settled afterwards (the last of these runs): 53.0 FPS at 135% with
4.6 s of hitches in 33 s, mesh builds 16.4% of a processor (static 0.5 a second, dynamic 1.7, remote avatars
0.3); the camera traverse 48.0 and 46.1 FPS with 4.0 and 4.6 s of hitches in 17 s, 10 and 11 static builds.
With the membership rule the build at the far end of the traverse held 49 cells and 9,588 batches (4,461
static cell textures active) and was back at 77 cells and 14,128 batches on return.

What is left is in `renderer-todo.md` LM19.

Checks: 2,686 + 49 + 1,409 + 1,051 tests pass; fixture render regression passes (six views).

### Lite mode, thirteenth round (done 2026-12-23): the animation tick, the dynamic buffer, the real draw distance

Same scene as the twelfth round (London City 128, 128, 25, lite saved, two processors). The first two parts
were measured at the 128 m draw distance the scratch script had set by mistake (see the correction in the
twelfth round); the script is fixed and the last part is at lite's own 64 m.

**Attachment children are composed once per posed avatar (every mode).** The avatar animation tick (24 a
second, its own thread) poses about two avatars a tick and reuses every other avatar's last attachment frame,
but then placed all 5,800 worn child prims below their roots again in one pass over the whole avatar forest
(`ResolveAttachmentChildren`, 384 of 990 tick samples in a trace). The children of an avatar's attachments only
move when their root does, so they are now composed when the avatar is posed and kept in its
`AvatarAttachmentFrame` (`ComposeAttachmentFrameChildren`); an avatar whose worn list changed between poses
keeps its roots' last placements and recomposes just its own children (`MergeAvatarAttachmentFrame`,
`timers.animationAttachmentChildRefreshes`). `WorldAttachmentTransforms.ResolveChildren` is the shared one-pass
placement (out-of-order parents retried). Interleaved in one session behind a temporary switch, 30 s each: old
11.81 and 11.66 ms a tick (publish stage 7.8), then 6.33 and 7.21 (publish 3.8-4.2); new 4.52, 4.17, 4.63 and
4.37 ms (publish 0.81-1.08); animation thread CPU per 15 s 1,938 and 1,516 ms > 844 and 1,047 ms. New
cumulative counters: `timers.animationStageTotalMs` (prep, avatars, publish), `timers.animationPosedAvatars`.
Test: `LinkedChildrenArePlacedBelowTheirAttachmentRootInOnePassOrOutOfOrder`.

**The flexible refresh re-sends the whole dynamic vertex buffer, so its size is the cost.** A frame dump
(1,764 frames) had mesh upload at 1.79 ms a frame, 1.53 of it the dynamic mesh: FX2 re-tessellates the due
flexible prims and then sends the complete buffer again (the "Orphan" mode; a partial `glBufferSubData` into a
buffer in use costs an ANGLE staging copy). New `meshBuilds.flexiblePatch` fields showed what was in it:
2.45-2.68 MB, 22,128 dynamic vertices plus 33,516 proxy doll vertices, of which 4,159 actually change (3,505 of
them on worn flexible attachments), sent on every frame at 0.58-0.81 ms, worst 75 ms. Three lite changes:
- *Coarse proxy doll*: 10 ellipsoids at 3x5 to 4x6 segments instead of 14 at 6x8 (no neck, no hands): 297
  vertices and 384 triangles against 882 and 1,344 (`WorldAvatarMeshBuilder.Add(coarse:)`), same height and
  centre.
- *Refresh at 20 Hz* (`LiteFlexiblePatchSeconds`, `IsFlexiblePatchDue`): flexible prims swing slowly; 7,080 of
  10,200 frames skipped the refresh (`flexiblePatch.skippedCadence`).
- *Worn dynamic attachments only for avatars drawn with their own geometry*: flexible, script-animated and
  glTF-animated attachments were built for every avatar in range, cards and dolls included, where they are
  never drawn (`IsImpostorBatch` skips them; cards are baked from the avatar arena). `LiteWornDynamicAvatars`
  is the self avatar plus the built avatars that are not cards (`liteMode.wornDynamicAvatars`, 5 here); a
  change of that set rebuilds the dynamic mesh.
Same scene after: buffer 1.25 MB, 14,060-14,600 dynamic and 14,256 proxy vertices, 654-1,194 changing; mesh
upload 1.79 > 0.40 ms a frame; dynamic build 58.5 > 28.2 ms each; the detail governor rose from 0.125-0.25 to
0.5-1.0 with the time. Tests: `LiteModeRefreshesFlexiblePrimsTwentyTimesASecond`,
`LiteModeBuildsWornDynamicAttachmentsOnlyForAvatarsDrawnWithTheirOwnGeometry`, the proxy builder and
`DynamicBuildCanExcludeOneAvatarsWornObjectsForMouselook` extensions.

**Remote avatars are built 8 m beyond the draw distance, not 32 m (lite).** The avatar and doll builds add 32 m
to the draw distance, and cards are not culled by distance: at 64 m the nearest twelve avatars out to 96 m were
built, posed and baked, 8 of the 12 standing beyond the drawn world, and every other avatar out to 96 m got a
doll that the batch distance cull then dropped. `SelectAvatarDrawDistance` hands both builds the draw distance
less 24 m in lite (`LiteAvatarMargin` 8 m); toggling lite rebuilds the remote avatars. At 64 m: cards 12 > 8
(the farthest at 71.6 m), dolls none, textures held by remote avatars 283 > 202; frame times unchanged (the
scene is at the frame cap either way). Test: `LiteModeBuildsRemoteAvatarsOnlyJustPastTheDrawDistance`.

**At lite's real 64 m the city holds the frame cap on two processors.** Settled, 34 s windows: 58.6 FPS at
83-88% of a processor (of 200%), render callback 5.1-5.3 ms (draw 2.3, submit 1.5, cull 0.6, mesh upload 0.3,
HUD 0.5), detail 1 "full", 19-28 frames over 33 ms (0.9-1.2 s, all "outsideRender"). Threads over 15 s: UI
35-38% of a processor, the Intel driver 18-20%, composition 10-14%, avatar animation 5-7% (2.6-2.8 ms a tick),
thread-pool workers up to 10%; mesh builds 6.7% (static 24-27 ms each at 0.6 a second, dynamic 13-15 ms at 2.0,
remote avatars 18-23 ms at 1.1-1.3); 2,530 textures held by static cells (6,200-6,400 at 128 m). First 90 s
after `selectWorld`, warm texture cache: 57.9 FPS, 4.6 s of hitches (2.7 s of them in the first 15 s), 79% CPU.
(The "outsideRender" label in these lines is the old attribution of `tools/frame-hitches.ps1`, corrected
below.)

**What is still slow there: moving into ground that is not loaded.** The camera moved 100 m at 8 m/s
(`agent-temp` script over `cameraPose`): along a street whose textures are resident 56 FPS, 1.5 s of hitches in
17 s, 84% CPU; along one not visited in the session 24-36 FPS, 8-12 s of hitches, 167-192% CPU; a street left
half a minute earlier 36-44 FPS with 6-10 s.

**The hitch tool charged the wrong frame (fixed).** A timeline row's interval runs from the previous
callback's start to its own, so it holds the previous frame's render time; `tools/frame-hitches.ps1` compared
it with the row's own render time and so reported a slow frame as "outsideRender" of the next one. That label
in the eleventh to thirteenth rounds is therefore mostly render time of the frame before. The tool now charges
the previous row's stages, and the gap between two callbacks is split by two dispatcher markers posted when a
callback returns (`WorldViewport.FrameGap.cs`; `/frames` `gapPresentMs`, `gapBusyMs`, `gapIdleMs`): the toolkit
finishing the frame, other UI-thread work until the queue is empty, and the UI thread idle until the next frame
is requested. `/frames` also carries `gcPause` (`GC.GetTotalPauseDuration` per frame). A first-visit traverse
with it: 9.4 s of hitches in 17 s = render callback 4.3 s (the texture upload stage, single frames of 80-113
ms), other UI-thread work 2.7 s, idle 1.8 s, the toolkit 0.6 s; 1.0 s of it inside garbage-collection pauses
(33 of 112 hitches had one). Settled, the few hitches are `gapPresentMs` (3 of 4, 196 ms in 23 s). Test:
`TheGapBetweenTwoRenderCallbacksSplitsIntoPresentBusyAndIdle`.

**What a texture upload costs there.** New `textureCache.textureArrays` counters (`freshWriteMs`,
`reusedWriteMs`, the share of the first mip level's call, `slowWrites`): a compressed array-layer write (one
`glCompressedTexSubImage3D` per mip level, 8 for 128 px) takes 1.3-2.0 ms on processors that are not saturated
(2,300-2,400 writes in 2.8-3.6 s over a load), 3.4-5.8 ms during a first-visit traverse, and 6-20 ms into a
layer another texture left (ANGLE reads an already written level back from the storage before it writes; the
allocator already prefers never-written layers, but with the 512 MB budget full after a few streets 300-700 of
a traverse's writes are reused ones). Writes of 16 ms or more: one single mip-level call holds nearly all of
the time (1,182 of 1,219 ms over 23 writes, 53 ms each, the longest 170 ms) and it is the first level in only
half of them, so any upload call can block the frame for several refreshes. Sessions of a load and the same
four traverses each (hitch seconds per traverse):
- texture arrays off (`LIBFOPSLOP_TEXTURE_ARRAYS=0`): 3.7, 9.4, 7.1, 1.8 against 1.4, 7.9, 7.0, 3.8 and 1.5,
  8.5, 8.1, 3.2 with them: plain textures stall the same, the array pages are not the cause.
- workstation GC (`DOTNET_gcServer=0`): 2.5, 9.3, 11.4, 3.1: no better than server GC.
- thread priority boost off for the process (set from outside, alternating traverses): no consistent change.
- GPU stage profiling off (`perfTune profiling=false`; the sessions above ran with its timer queries around
  every stage): 1.8, 7.8, 6.1, 2.7: a little better, the upload hitches remain (38 hitches with 2.8 s of
  upload stage in the return traverse).
In return traverses the upload stage sums more than the layer writes inside it (3.1 s against 1.0 s, 2.8 s
against 1.5 s): the rest of that stage (plain compressed uploads, eviction, the queue scan) is not split yet.

**Lite uploads a world texture when a drawn batch uses it.** The build ring holds every object within 80 m,
most of it behind the camera, outside the frustum or under the small-object cull, and all of its textures
were uploaded in arrival order. In lite, textures only static or dynamic world geometry uses that no batch
submitted in the last one to two seconds asks for (`_publishedDrawnTextureProjectedRadii`) are held back
(`PrepareHeldTextureUploads`, `IsUnseenWorldTexture`): promoted ahead of the queue as soon as a drawn batch
uses them, otherwise one per frame while nothing else waits and the last frame was on time (20 ms). Avatar,
HUD, environment and data textures are not held. Same four traverses, one session each: layer writes 1,089,
716, 203, 1,245 > 880, 595, 222, 778 (3,253 > 2,475); hitch time 2.9, 9.3, 10.0, 5.9 s > 1.5, 8.5, 8.1, 3.2 s
(28.1 > 21.3 s); FPS 51.9, 30.3, 37.5, 42.7 > 55.9, 32.8, 41.5, 51.6. A first-visit traverse gains little: the
frustum sweeps through most of what the ring holds. `LIBFOPSLOP_LITE_VISIBLE_UPLOADS=0` or `liteMode
visibleUploads=false` turns it off; `liteMode.visibleUploads` and `textureCache.heldUploads` report it. Test:
`LiteModeHoldsAWorldTextureUntilItIsDrawnOrTheFrameHasRoom`. Open as LM19.

**Looked at, not changed.**
- *Draw merging*: `LIBFOPSLOP_MERGE_CENSUS=1` at detail 0.125: 843 draws, 720 mergeable, 458 merged groups
  where 416 material groups exist; the gaps are 50 runs broken by another texture shape, 34 by the same shape
  in another page, 7 other. Perfect merging would save about 200 of 843 draws, and relaxing the material
  scalars gains almost nothing: the splits are by cell and by array page.
- *The census flag itself* allocates about 60 MB/s (1.2 of 1.65 GB sampled in 20 s, one material copy per
  batch per frame): do not read frame times or allocation with it on. Without it the settled scene allocates
  about 22 MB/s.
- *Name tags* as the cause of the 0.8 ms HUD stage: `perf-ab` with them on and off is noise.
- *Buffer zeroing in the pose code* (`Array.Clear` leaves in the sampled trace): small arrays, sampling bias.

**Tooling.** `tools/frame-hitches.ps1` (corrected attribution, gap split, GC pauses, see above). `/status`:
`timers.animationStageTotalMs`, `timers.animationPosedAvatars`,
`timers.animationAttachmentChildRefreshes`; `meshBuilds.flexiblePatch.dynamicVertices`, `proxyVertices`,
`patchVertices`, `wornPatchVertices`, `skippedCadence`; `meshBuilds.dynamicCensus` (objects and vertices of the
last dynamic build by reason: flexible, moving, animesh, worn animated; at 64 m here 7 flexible prims with 364
vertices, 5 moving with 343, 3 animesh members with 11,942); `liteMode.wornDynamicAvatars`.

Checks: 2,692 + 49 + 1,409 + 1,051 tests pass; fixture render regression passes (six views).

### Lite mode, fourteenth round (done 2026-12-23): background work pacing, texture layer write ages, geometry in range

Same case as the two rounds before: London City (128, 128, 25), lite saved (64 m), two processors, the camera
at 8 m/s over 100 m four times (a resident street, a first visit, back, another). One session per row unless
noted; sessions differ by several seconds of hitch time with the laptop's thermal state, so only large or
repeated differences count. Open rest: LM19.

**What the UI thread does in a late frame** (`tools/thread-states.ps1`, new: scheduler state of every thread,
100-200 samples a second). In a first-visit traverse the UI thread is mostly running or blocked in a driver
call, not starved: ready-without-a-processor time is 1-3 s of 16. Of the pool's time at normal priority
(9.5 s) the largest part was not computation but the disk caches.

**Disk cache reads.** Every hit of the decoded-texture cache, the mesh block cache and the library's asset
cache rewrote the file's last-access time, and a miss opened a file that was not there. Now: the mesh block
cache and the asset cache answer a miss from an index of present files, reads are synchronous (`RandomAccess`
or one `ReadFile`, no async state machines for files of a few kB), a time is refreshed only when older than
12 hours and outside the cache's gate, the asset cache scans its directory every 10 minutes and trims to 90%.
Pool time at normal priority over the measured window: 9.5 > about 4.9 s. Tests: `AReadOpensOnlyIndexedFilesAndRefreshesOnlyAStaleTime`.

**Not garbage collection, not shader compiles.** `tracewalk -- gc` (new): a traverse stops the managed threads
for 987 ms in all, of which 76 ms is suspension, spread over many short gen0 collections. The four traverses
compile no shader variant, or one (`shaderVariants.group.compiled`, "Shader variant compiled." event).

**Continuous background work costs frames at any priority; work in pieces does not.** `cpuStress` (new action:
synthetic compute threads at a chosen priority, duty and pacing, reporting the work done) on the settled scene,
11 s windows:

| load | FPS | hitch time | work done (k rounds/s) |
|---|---|---|---|
| none | 56.9-60.0 | | |
| 1 thread, lowest | 53.2 | 1.6 s | 1,308 |
| 1 thread, lowest, sleep-paced 4/4 ms | 58.7 | 0.3 s | 307 |
| 1 thread, lowest, frame-paced | 57.7-57.9 | 0.5 s | 599-890 |
| 2 threads, lowest | 35.2 | 5.1 s | 1,788 |
| 2 threads, lowest, sleep-paced | 58.1 | 0.5 s | 468 |
| 2 threads, lowest, frame-paced | 58.3 | 0.3 s | 1,019 |

`Thread.Yield` every millisecond changes nothing (41.1 against 36.6 FPS for one thread, 18.7 against 19.4-20.3
for two, on a hot machine), and raising the render callback above the workers gained nothing in two tries
(41.6 against 53.2 FPS with one lowest thread, 42.0 against 43.7 with one normal one): that switch is removed.
So budgeted jobs on one or two processors are paced (`WorldWorkBudget.Checkpoint`, `WorldWorkPacingMode`):
checkpoints per scene object in the static and dynamic builds, per static cell item, per mesh face decode, per
1,024 triangles of the vertex-cache reorder and per JPEG2000 code block (`Jpeg2000Decoder.CodeBlockCheckpoint`),
and the two direct `AcquireAsync` users in the texture service now enter the background scope too. *Frame*
mode (default) lets a job run from the moment the UI thread goes idle until 2 ms before the next frame is due
(median of the last nine intervals) and wakes it through an event; *sleep* mode runs 4 ms and sleeps, which on
Windows is a 15.6 ms sleep and half the throughput. In a traced paced traverse the budgeted threads spend 53%
of their samples waiting for a window; what is left outside the budget is the compositor (about 450 of 1,165
samples) and cache file I/O (250). Four traverses, FPS each, hitch time, UI ready after login:

| | FPS | hitch time | UI ready |
|---|---|---|---|
| before | 54.8 / 39.7 / 44.7 / 50.0 | 19.0 s | 5.7 s |
| pacing off, same build | 55.6 / 38.3 / 44.4 / 48.1 | 20.8 s | 4.5 s |
| sleep-paced 4/4 | 52.1 / 42.6 / 53.2 / 55.5 | 12.6 s | 4.5 s |
| sleep-paced 8/4 (hot) | 49.1 / 37.9 / 43.8 / 46.6 | 22.6 s | |
| frame-paced | 50.6 / 36.8 / 47.3 / 54.6 | 16.5 s | 6.3 s |

The price is latency: at the end of the first-visit traverse 4,000-8,900 jobs wait for the budget (26 unpaced)
with about the same textures resident (2,000-2,450 of 3,300); the queue drains within minutes of standing still.

**A texture layer's write cost is its age** (`textureWriteBench`, fixture, ms per whole chain):

| chain | 1st write | 2nd | 3rd | 4th and later |
|---|---|---|---|---|
| 1024 px BC1 | 0.69 | 3.7 | 2.9 | 0.07 |
| 256 px | 0.35 | 2.3 | 2.0 | 0.03 |
| 64 px | 0.26 | 1.5 | 1.4 | 0.02 |

ANGLE's Direct3D 11 back end drops the CPU-side staging image of a (level, layer) after its first use and keeps
it only after recovering it from GPU storage twice: writes 2 and 3 copy the level back and block in `Map` until
the GPU delivers it, write 4 and later are a memory copy plus a queued GPU copy. Any sub-image write counts,
one 4x4 block included; a zero-area write returns early in ANGLE and does not (a write after such passes still
took 3.4 ms, after one-block passes 0.03-0.09 ms, no GL errors). Live the same ages cost 1.4-1.6, 5-6.8, 4 and
0.3-0.6 ms. This is the "reused layers cost several times more" of the rounds before. Three changes, lite only
for the second and third:
- *Seasoned first*: `WorldTextureArrayPage` counts writes per layer and hands out layers written three times
  before never-written ones before freed younger ones (`TryTakeForWrite`, `FindSeasoned`).
- *Seasoning in idle frames* (`SeasonTextureArrayLayers`): with no upload waiting, 60% of a frame's slack to
  15 ms (at most 3 ms) writes one block into each level of a free layer until it has three writes; a pass over
  a layer costs about 10 ms of UI-thread time spread over slack (first call of a frame 1.0-1.3 ms, later ones
  0.5-0.6 ms), 6-12 layers a second. When no free layer is left to do, layers in use get the same passes with
  their own first block of each level (16 bytes a level kept at upload; an occupancy counter ends a pass whose
  texture left meanwhile), so a texture that leaves frees a seasoned layer. Reserve per shape: its uploads so
  far, 32 to 384 (768 took four minutes to build); stop at a quarter of the texture budget and skip layers
  over 200 kB, because the staging copies stay in system memory (84 MB for 1,943 layers).
- *Mip tail*: lite array pages end at 8 px (128 px: 5 levels of 8), three fewer calls per write and per pass.
  No change in the first-write average was measurable (1.08 against 1.18 ms).

| session | FPS | hitch time | layer writes: first / second / seasoned (count x ms) | write time |
|---|---|---|---|---|
| seasoned-first + mip tail | 56.6 / 47.8 / 54.0 / 52.6 | 10.7 s | | |
| + seasoning (4 ms a frame), 50 s rest | 56.0 / 46.3 / 53.8 / 53.4 | 10.5 s | | 9.8 s |
| + seasoning (3 ms a frame), 50 s rest | 55.8 / 45.6 / 51.1 / 52.4 | 11.8 s | 4,673 x 1.37 / 1,016 x 5.08 / 855 x 0.30 | 11.9 s |
| seasoning off, same day | 55.3 / 39.5 / 50.3 / 57.0 | 12.3 s | | 11.4 s |
| off, 4 min rest | 52.2 / 41.3 / 48.9 / 46.9 | 16.8 s | 4,414 x 1.45 / 885 x 6.76 / 0 | 12.4 s |
| on, 4 min rest, reserve 768 | 50.6 / 40.5 / 46.2 / 51.9 | 17.8 s | 3,317 x 1.42 / 436 x 6.10 / 1,731 x 1.06 | 9.3 s |
| on, 4 min rest, reserve 384, in-use passes | 55.4 / 36.7 / 42.9 / 50.4 | 18.9 s | 2,979 x 1.61 / 362 x 5.29 / 2,261 x 0.63 | 8.2 s |

Seasoning takes a quarter to a third off the layer-write time and more than halves the dear second writes; the
hitch time does not follow it within what sessions differ by (compare rows of the same rest only; the 4 min
rows were run later and back to back). Settled, seasoning costs nothing measurable (58.6 / 57.9 FPS on, 59.4 / 57.8 off). The
writes of 16 ms or more (46-76 a session, 2.8-3.5 s, 45-70 ms in a single call) are neither garbage collection
(0-180 ms of pause inside them, `slowWrites.*.gcPauseMs`) nor preemption; they hit every age: 27 first writes
for 1.8 s, 8 second for 0.3 s, 11 seasoned for 0.7 s in the last row (`writesByEarlierWrites.slow`).

**Tooling.** `tools/thread-states.ps1`; `tracewalk -- gc` and the `"!A|B"` filter; `frame-hitches.ps1 -FromNow`;
actions `cpuStress`, `workBudget pacing=`, `liteMode mipTail=`/`layerSeasoning=`/`demandUploads=`/
`deferGeometry=`; `/status` `workBudget.origins`, `loadTimeline.geometryLoads`/`geometryRepeatLoads`/
`geometryLiveReuses`/`geometryLite*`/`meshLodRaises`/`meshLodDrops`, `textureArrays.shapeWrites`,
`workBudget.pacing`, `textureCache.uploadParts`, `textureArrays.writesByEarlierWrites`, `seasoning`,
`slowWrites.*.gcPauseMs`, `shaderVariants.group.compiled`. Scratch-script trap that invalidated one run:
in PowerShell `$x = if (..) { @('a=b') }` unrolls to a string, splatting it passes single characters, and
`| Out-Null` hid the error; type such variables `[string[]]`.

**Upload size by demand.** Texture-size knobs did nothing on a warm cache (`textureScale` 0.5 > 0.25: 512 px
BC1 uploads 1,192 > 1,076 a session; a demand floor at 256 px: 1,261): `DownloadProgressivePreviewAsync` answers
any load with the tier-cap decode when the decoded-texture cache has it, so `/textures` showed 512 px residents
in buckets 2-4 (of 2,654 textures, 12 in the two nearest buckets). Lite now sizes the upload instead
(`LiteDemandUploads`, `SelectLiteUploadCap`): bucket 2 or more, or unsized and used only by world geometry,
uploads from the 256 px mip level; a resident texture is not shrunk, a near one is uploaded again from the
cache. 512 px BC1 uploads 1,192 > 417 a session, BC3 296 > 81; a first-visit traverse adds 1,318 textures for
32 MB (2,689 > 4,007 textures, 204 > 236 MB) where a texture used to cost 178 kB. Layer write time and hitch
time did not change with it (a write's cost hardly depends on its size); the gain is texture memory and the
budget no longer filling after four streets. Per-shape counts (`textureArrays.shapeWrites`) also showed where
the seasoned reserve goes: the three popular shapes spend their 384 in the first traverse and are not
replenished while uploads wait, and the layers left ready sit in some fifty rare shapes.

**Geometry of out-of-range objects.** `workBudget.origins` (new: requests by calling code line) said what the
4,000-8,900 jobs waiting after a first-visit traverse were: all geometry decodes
(`WorldGeometryAssetService.DecodeAsync`). A login plus one 100 m move ran 12,996 of them with 5,240 still
queued, 21,494 thirty seconds later, against 73-126 texture decodes; texture decodes waited 1.6 s on average
and up to 9 s for the slot, static builds up to 9 and 22 s. Every mesh and sculpt of the region and its
neighbours was loaded on arrival and re-decoded at each LOD step, drawn or not, and the 256-entry session
cache made repeats of one asset along a street decode again. Two changes:
- *Lite defers geometry out of range* (`LiteDeferGeometry`): world objects further than the draw distance plus
  32 m are noted (7,534 after a city login, 35,196 over a session of which 7,220 came into range) and loaded by
  the LOD scan when they come in; no LOD requests outside the range.
- *Evicted meshes are reused while alive* (every mode): the service keeps weak references to meshes that left
  its cache; a request for one a scene object still holds gets that instance (6,702 of 18,200 requests in the
  session; 930 loads were true repeats).
Decodes after a 60 s login 4,095; a whole four-traverse session 11,491. The budget is empty at the end of the
first-visit traverse (1 waiting). Session: 55.5 / 45.7 / 54.7 / 55.1 FPS, hitch time 10.1 s (sessions of the
same day before: 10.9-13.8 s); single first-visit traverses afterwards 47.0 FPS with 4.5 s and 54.7 FPS with
2.1 s (9.4 s in the thirteenth round).

*Tried and removed:* keeping a finer mesh LOD instead of dropping it for world objects. LOD drop requests
9,433 > 2,990 a session, but loads 11,491 > 10,962 (drops were live reuses already), static builds 454 > 449
and hitch time 10.1 > 11.7 s: no gain for the extra triangles.

**What a first-visit traverse's hitches are now** (4.5 s case): render callback 1.5 s (upload stage 0.66 s),
UI thread idle until the next frame request 1.7 s, other UI-thread work 0.9 s, toolkit 0.4 s. The UI thread
was runnable without a processor for 1.2 s of stretches, with the runtime's background-collection thread
(normal priority, above the UI thread's below-normal) running 95% of that time, and stopped for collections
for about 1 s. A traced 22 s traverse: 9 stops, 255 ms (four gen0 at 20-44 ms, one gen1 at 64 ms, two
background collections with a 35-40 ms stop each). Session totals after five minutes: 102 gen0, 53 gen1, 36
gen2; managed heap 1.55 GB of which large-object heap 991 MB (324 MB fragmented); working set 3.76 GB. Pool
threads at normal priority ran 4.5 s of 19. Open as LM19.

**Allocation and normal-priority pool work in a first-visit traverse.** `tracewalk -- alloc` now ends with
the large-object share (`GCAllocationTick` kind Large) by type and owner. One 20 s first-visit traverse
allocated 2.9 GB, 1.1 GB of it large objects: static cell assembly 377 MB, decoded-texture cache reads 100 MB,
mesh decode 93 MB plus 50 MB inflating, mesh block cache reads 90 MB. Thread states of the same traverse: pool
threads at normal priority 4.8-8.0 s against 2.8-3.7 s at the budget's lowest priority, above the interface
thread (below normal on two processors). Changes:
- *Mesh blocks decode in place* (`SecondLifeAssetMeshDecoder.DecodeMesh(layout, header, blocks, lod)`,
  `DecodeMeshFaces`, `DecodeSkin`): the block path copied the header and the wanted blocks into a zeroed array
  as long as the asset up to the block's end (the whole asset for the finest LOD) and decoded that; both
  paths then copied the compressed block and inflated it through a growing stream plus an exact copy. Blocks
  are now inflated where they are into arrays rented from the shared pool (`DecompressPooled`; the LLSD reader
  copies binary values out).
- *A block cache read takes one LOD* (`MeshBlockDiskCache.TryReadAsync(assetId, meshLod, token)`): a file
  gathers the block of every LOD an object was seen at and all were read for each decode; now the LOD's block
  and the skin are read and the rest is stepped over. The read that precedes a write of the set stays whole.
- *The resident size is recorded after a load* (`WorldTextureAssetService.CompleteDownloadAsync`): a request
  for 128 px answered by the cached 512 px decode kept `RequestedDimension` 128, so the first demand step up
  read the same file again and republished the same texture.
- *Geometry cache trim once in 64 requests* (`WorldGeometryAssetService.TrimCompletedEntries`): it walked the
  whole cache, thousands of entries while loads are queued, for every request, on the interface thread
  (0.27 s of the traverse).
- *Cache-miss table evicts an eighth at a time* (`ObjectController.EvictCachedRequestsLocked`): with the
  4,096-entry table full and nothing older than 5 s it walked the table for each new miss to drop one entry,
  under the object gate on the packet path (0.3 s of the traverse).
- *Load prefixes run at background priority* (`WorldTextureAssetService.StartLoad`,
  `WorldGeometryAssetService.GetAsync`, sound decodes in `WorldAudioEngine`): the part of a texture or
  geometry load before its first wait, which for a cached asset is all the file work, and Vorbis decodes ran
  on pool threads at normal priority.
- *Decoded face materials are shared by content* (`MainViewModel._sharedFaceMaterials`,
  `FaceMaterialContentKey`): a texture entry without object properties decodes to 45 faces on the interface
  thread, the per-object cache only answers the same array instance, and face materials were a fifth of all
  allocation in the traverse (`SimTextureEntries.Decode`, `ObjectSurfaceFace`, `WorldSurfaceMaterial`: 440 MB
  of 2.3 GB; 63,000 decodes for a login and one traverse). Decodes that depend on nothing but the entry
  bytes, the animation block, the face count and the fallback colour (no PBR render material, no override,
  no legacy material still loading) are kept by those; a session then decodes 35,900 entries and answers
  36,900 from another object's or an earlier arrival's equal bytes, and allocates 11.7 GB instead of 12.7.

Large-object allocation of the traverse 1,118 > 772 MB, all allocation 2.9 > 2.3 GB, gen2 collections 6 > 4.
Pool time at normal priority in the first-visit traverse of a session 8.0 and 5.9 s > 3.4 s (lowest priority
3.7 and 4.7 > 5.8 s), interface thread runnable without a processor 3.4 and 2.2 > 1.7 s. Sessions (FPS of
the four traverses, hitch total): before the priority change 54.5 / 37.3 / 54.9 / 57.3, 12.5 s and 58.2 /
44.8 / 55.0 / 57.6, 8.3 s; with it 55.1 / 47.7 / 56.1 / 56.0, 9.0 s. The fourteenth round began at 15-19 s.

*Tried and removed:* reading a cached texture chain without the levels above 256 px (the top level of a 512
px chain is three quarters of the entry and a large object), with the service's demand upgrade reading the
full chain when a surface comes near. 1,441 of 10,500 cache reads in a session were reduced (192 MB not
read, allocation -5%, working set -180 MB), upgrades 559 > 1,330, and the three sessions had 27.8, 26.7 and
13.3 s of hitches against 12.5 and 8.3 s without: no gain that survives the variance, and a second read and
upload for every near texture. Most cache answers are previews at the requested size already.

**Review item fixed.** `WorldWorkBudgetCore.Release` handed a slot on even when the capacity had been lowered
below the slots in use, so `workBudget capacity=` did nothing while work was queued (RV10 of the code review
in `docs/viewer-todos.md`). Test: `ALoweredCapacityHoldsWhileWorkIsQueued`.

Checks: 2,765 + 49 + 1,409 + 1,051 tests pass; fixture render regression passes (six views); lite fixture
seasons its page (32 of 32 layers, in-use passes included) and renders as before.

### Lite mode, fifteenth round (done 2026-12-23): what the collector costs in a traverse, an outfit drawn in shreds

Same case: London City (128, 128, 25), lite saved (64 m), two processors, a first-visit traverse of 100 m at
8 m/s (17 s of frames, 21.5 s of trace). Tools: `agent-temp`-style session script (restart, two traverses,
each under a `Microsoft-Windows-DotNETRuntime:0x1:4` trace) and the new `tracewalk` modes `survive`,
`gcphases`, `events` and the longer `gc` report (`docs/viewer.md`, "Measuring performance"). Open rest: LM19.

**Where a traverse's late time is** (frame rows classified by the largest stage; 2.0-4.0 s over a frame
period in 17 s): a collection inside the frame 0.5-1.2 s, the toolkit's present 0.4-0.7 s, texture upload
0.35-0.9 s, scene draw 0.25-0.45 s, a frame whose work fits a period and is late anyway 0.07-0.4 s. The
slow presents (11-17 a traverse over 12 ms) follow neither an upload, a cell replacement nor a collection
in the frame before.

**What the collector does there.** 10-31 stops in 21.5 s, 190-800 ms stopped (gen0 16-32 ms each, gen1
55-72 ms promoting 40-84 MB, a background collection's two stops 25-55 ms).
- 38% of the small-object bytes allocated outlive their first collection (793 of 2,108 MB sampled; 576 MB
  outlive the second): decoded texture blocks 121 MB, static object geometry 82 MB, mesh block files 53 MB,
  decoded mesh arrays about 105 MB. They are marked from older generations (cards), not from stacks.
- The stop is not proportional to what is promoted: mark is about 30% of it, relocate 25-30%, compact 15%,
  plan 12%. Halving the promoted bytes (below) left the stopped time where it was. It follows the number of
  surviving objects that hold references and the cards dirtied since the last collection, which is the
  application's own activity however the bytes are sliced.
- *Every* background gen2 collection in a traverse is started by large-object allocation (`AllocLarge`):
  6-8 in 21.5 s, running about 1.1 s of it. Large-object allocation under the verbose trace: 1,579 MB in
  21.5 s, of which static cell assembly 438 MB (28%), mesh decode temporaries about 458 MB (29%), decoded
  texture blocks 136, decoded mesh finals 125, mesh block files 53, asset cache files 52, scene snapshot
  arrays about 65, shader source strings 14-41.

**Tried and removed** (no code left):
- *Young collections in slices at frame end* (`GC.Collect(0/1)` every 48 MB): 83 stops and 935 ms against
  10 and 364 ms, 48.5 FPS, 4.2 s of hitches. A forced collection costs its fixed part every time.
- *Kept arrays on the pinned object heap* (packed vertices, static geometry bytes, decoded mesh and texture
  blocks): survivors 793 > 367 MB out of gen0 and 576 > 259 MB out of gen1, collections 17 > 11, stopped
  time unchanged (794 > 817 ms and 293 > 240 ms), 46.7/55.1 FPS against 50.0/55.4.
- *Mesh block file read in the decode slot instead of ahead of it*: 127 late misses a session had to take
  the slow path, no change in stops.
- *`DOTNET_GCLOHThreshold` 1 MB*: 957 ms stopped against 794, promoted bytes doubled, working set 4.0 GB
  against 3.65; the background collections then start from small-object allocation.

**Kept.**
- *Mesh decode temporaries.* A LOD block's face lists (positions, normals, coordinates, indices, joints)
  are filled into kept lists rented per decode (`SecondLifeAssetMeshDecoder.FaceScratch`, at most four,
  a list over 131,072 elements is let go), the LLSD binaries are read as slices of the inflated buffer
  (`LlsdBinary.ReadShared`) and missing normals are only generated when a normal is missing. Session
  allocation 8.35 > 7.79 GB, background collections in the first traverse 8 > 6; frame times within the
  session variance (52.5/57.8 FPS and 3.1/0.9 s of hitches without, 50.7/56.2 and 3.2/1.4 s with).
  `loadTimeline.meshDecodeScratchRents/Reuses`; `LIBFOPSLOP_MESH_DECODE_SCRATCH=0` for the old path.
- *Disk cache trims by need.* The decoded texture cache and the mesh block cache listed their directory
  once a minute (11.4 MB and 4.7 MB of strings promoted in one traverse, plus the listing's disk time).
  `DiskCacheTrimSchedule` lists once, then again only when the bytes written since reach the room that
  listing left (never more than once a minute, at least every 30 minutes), and a trim cuts to 95% of the
  limit so a full cache is not listed on every write.

**The own avatar's outfit in shreds beyond 24 m (user report: "you do not appear to be wearing a
shirt").** The outfit was on: 19 links in the outfit folder, and a second account saw it. The traverses of
these rounds hold the camera 30-100 m from the avatar, and from 24 m the own avatar's worn meshes fell
through to the per-object LOD choice, where an attachment's prim scale is centimetres: every worn mesh at
its lowest LOD, which for a fitted jacket and trousers is a few shreds over a bare mesh body. Peers had the
per-avatar choice since G18 (parity archive); the own avatar now takes the same one beyond its 24 m of
full detail (`WorldAvatarLodSelector.SelectWornMeshLod`, official `LLVOVolume::calcLOD` rigged branch,
llvovolume.cpp:1536-1568). Captures in Ahern from 12, 23, 30 and 55 m: dressed at every distance after, bare
from 30 m before. Not lite-specific. Left: this outfit's own LOD 2 has a gap at the shoulder that shows the
body from about 10 m on a peer (content; the official shows it from its own LOD 2 distance).

**Who holds the processors when the UI thread cannot run** (`tools/thread-states.ps1` over a traverse; a
stretch is 30 ms or more without the UI thread running). First-visit traverse: 31-34 stretches, 1.6-1.7 s;
0.55-0.7 s of it runnable without a processor, 1.0 s waiting. While it waited the collector's stop threads
ran (78-90% of that time): those are the blocking collections. While it was runnable the background
collector's threads ran 86% of the time, normal-priority pool threads 37%, the tiering compiler 16%. Two
experiments on that, both without a gain:
- *Background-collection threads at the lowest priority* (set from outside the process, scratch script):
  47.6/54.9 FPS, 3.9/1.9 s of hitches, runnable-without-a-processor 558 and 233 ms against 693 and 241 ms;
  the late time moved to other threads' names, not away. A ready thread is queued to one processor and waits
  there for a thread of its own priority or above even while the other processor runs lower-priority work,
  so the list of who ran is a mix (the driver's threads, the toolkit's frame timer thread at the UI thread's
  priority, pool threads), not one culprit. No native priority call is worth adding for this.
- *One collector heap* (`DOTNET_GCHeapCount=1`): 2 background collections a traverse instead of 6, session
  gen0/gen1/gen2 37/18/10 against 67/35/24, but each blocking stop is twice as long on one thread (gen1
  153-223 ms, gen0 65-77 ms; 1,001 ms stopped against 612 ms) and one frame took 310 ms. 50.5/56.6 FPS, 3.3/1.2 s.
- The slow presents (8-15 a traverse, 12-98 ms, 0.3-0.7 s) are not collector stops (no pause inside 34 of 36)
  and do not follow the frame's own uploads or cell replacements; in one traverse the same frames also had a
  25 ms scene draw. In a second traverse the UI thread spent 2.4 s in stretches of 30 ms or more *waiting*
  with nothing of the process running: a wait on the graphics adapter or the system compositor, not on
  processor time. Open in LM19.

**Cache file opens** (new `loadTimeline.cacheFileOpens`: opens, milliseconds, slow ones, those made at normal
thread priority, by cache). The first open of a file since the system started is checked by the on-access
scanner inside the open call: 3.3 ms mean (p90 7.4, worst 20) for a decoded texture entry against 0.15 ms for
the second open and 0.05 ms for its first read (300 files, from outside the viewer). In the viewer, once the
scanner knows the files: 12,687 opens in one 17 s traverse costing 1.09 s of thread time (0.09 ms each; 26
slow ones 320 ms; 118 ms at normal priority), of which mesh block files 5,410, decoded textures 5,141, assets
1,372. The sample profiler shows the open as 63% of out-of-budget pool time; that is the profiler's own
suspension charged to threads returning from a system call, not cost (measure syscall-heavy code with a
stopwatch, not samples). What the count says: a first-visit traverse reads 5,400 mesh block files for 4,800
objects coming into range, and 5,100 texture entries for 650-1,100 uploads. Geometry requests in three
traverses: 6,724 / 2,002 / 979 loads started with 3,079 / 1,091 / 931 more answered by a mesh an object still
held, for 4,813 / 2,464 / 716 objects coming into range: over half of the loads are LOD steps of objects
already loaded. Open in LM19.

**Found on the way.** London City went offline during the session and the login landed in an infohub
elsewhere; the session script now refuses a login whose region is not the one asked for, and the
`teleportRegionByName` failure event carries the simulator's reason (`detail`, `alertId`: `no_host` here).

Checks: 2,778 + 49 + 1,413 + 1,051 tests pass (new: `DiskCacheTrimScheduleTests`, `CacheFileOpenStatsTests`,
shared LLSD read, mesh decode with and without the kept lists, normal fill, own-avatar worn LOD); fixture
render regression passes (six views).

### Lite mode, sixteenth round (done 2026-12-23): evicted texture chains that nothing let go of

Live heap census of a two-processor lite London City session after two first-visit traverses
(`tools/heapwalk <pid> 3 45 --types`, new mode: every live type by bytes): 1,162 MB live in a 2.16 GB heap
(GC committed 2.3 GB, working set 3.85-4.0 GB). By owner: `Byte[]` 450 MB, of which **262 MB were compressed
texture chains while the scene counted 63 MB**: 156 MB reachable only through `WorldMesh.Textures` (every
built mesh keeps the texture map of the snapshot it was built from, and the HUD and avatar meshes live for
minutes), 41 MB only through the texture service's completed results. `WorldScene.EvictIdleInactiveTextures`
had removed 3,805 records (223 MB by its own count) and freed almost none of it.

- *The idle eviction drops the compressed chain in place* (`WorldCompressedTexture.ReleaseLevels`, as the
  post-upload release does) and raises `TexturePayloadReleased` so the service drops its copy. The caller is
  the render thread, the only uploader, so no upload sees a half-released chain. Same session shape after
  the change: 3,899 chains / 202 MB released, live `Byte[]` 450 -> 275 MB, compressed chains 262 -> 65 MB,
  live heap 1,162 -> 1,027 MB, texture service 76 -> 29 MB, GC committed 2.3 -> 2.0 GB. Frames unchanged
  within noise (52.2/53.8 FPS and 2.8/2.3 s hitch before, 51.5/53.6 and 3.0/2.3 s after).
  Revisit check: traverse A, traverse B, 30 s, traverse A again: 1,847 textures reactivated through the
  reload path, 0 upload failures, captures of both visits match (`agent-temp/lowend/shots/return-sheet.png`),
  revisit 54.9 FPS with 1.8 s hitch. `LIBFOPSLOP_EVICTED_TEXTURE_CHAINS=keep` restores the old behaviour;
  `/memory` `scene.idleInactiveChainsReleased`/`idleInactiveChainBytesReleased`.
- *The decoded-texture cache writer reads a chain once.* It validated the levels, then read
  `compressed.Levels` again for the header count and the blocks; a release between the two would have written
  empty levels under a header that promised full ones.
- Not lite-specific: the eviction runs in every mode.

Review of the uncommitted lite work found three defects, fixed the same day:

- *Held uploads never trickled under a frame cap.* The trickle of unseen held textures and the layer
  seasoning were gated on the frame interval being at most 20 ms, and the interval includes a frame cap's
  wait: at a 30 frames a second cap (or on a machine pacing above 20 ms, the one lite is for) both were off
  for good. The gate is now `WorldViewport.HasRoomForOptionalUploads`: on time, or the frame's own work took
  at most 12 ms. Live, Ahern to Dore at `frameCap value=30`: `held` 21 -> 132 and `trickled` 13 -> 120
  (stuck at 13 by the old rule), terrain and trees textured.
- *Terrain detail, particle and projector textures were held as "unseen".* No drawn batch reports them, so
  only the trickle ever uploaded them, and with the gate above closed the ground stayed untextured. Plain 2D
  textures (`_plainTextureIds`) are no longer held.
- *`WorldGeometryAssetService.Forget` left trimmed entries in the live-reuse map*, so an edited local sculpt
  map whose cache entry had been trimmed came back as the old decode. `Forget` now drops them too (not
  exercised live).

Checks: 2,785 + 49 + 1,413 + 1,051 tests pass (new: `AnIdleEvictedTexturesCompressedChainIsDroppedForEveryHolder`,
both settings; `OptionalUploadWorkRunsWhenTheFramesOwnWorkLeftRoom`); fixture render regression passes (six views).

## Avatar render time, second round (done 2026-12-22)

User request: find exactly why avatars take long to render and reduce it. Live Bonifacio (240, 240, 42), Release,
draw distance 256, 14-18 avatars with 5-7 in full detail, throttled laptop (Iris Xe, `% Processor Performance`
39-75 %). All A/Bs back to back in one session unless noted.

**What the time is.** The frame is GPU-bound and the GPU cost of avatars is geometry, not pixels or draw calls:

- GPU busy time per frame (3D engine utilisation x frame interval, `agent-temp`-style counter script): 34-36 ms with
  avatars, 11-13 ms with them hidden (`avatarDebug hideClassic hideWorn`); frame interval 37-40 ms against 17-18 ms.
  CPU render is 12-15 ms, so CPU submission is not what sets the frame rate.
- Remote avatars submit 2.7-2.8 million triangles a frame (`autoTune.remoteTrianglesPerFrame`: opaque 1.32-1.89 M,
  blend 0.19-0.84 M, shadow 0.41 M, glow 0.15 M). Four avatars at 5-11 m carry 0.22-0.85 M triangles each
  (estimated complexity 3-24 million; one impostor-tier avatar 53 million).
- Shader experiments on the world vertex shader, GPU busy per frame, three interleaved rounds: normal 34.0-35.5 ms;
  every skinned triangle clipped after skinning 32.8-34.6 (rasterisation and shading of avatars: 1-2 ms); skinning
  skipped as well 29.4-31.4 (skinning: 4-5 ms); one influence 31.6-33.6; `texelFetch` palette reads 33.1-34.4, and
  35.9-37.6 against 36.2-37.1 in four more rounds (no gain, not kept). With no skinning and nothing rasterised the
  avatars still cost ~17 ms: about 6 ns per triangle of vertex fetch, a trivial vertex shader and clipping.
- Half render scale does not change it (30.0 ms against 33-37 ms with avatars; 7.8 against 12.5 without).
- GPU timer queries (`gpuStagesAverage`) only show this when the GPU is the limiter: scene 21-23 ms with avatars
  against 8 ms hidden in the heavy view, but equal to the CPU scene time in a lighter one. An earlier reading of
  those queries ("the GPU is not the avatar bottleneck") was wrong.
- The official viewer does not draw these avatars in full by default: its feature table sets
  `RenderAvatarMaxComplexity` from 35,000 (Low) to 350,000 (High-Ultra and above) by GPU class
  (`newview/featuretable.txt:34, 99, 140, 183, 225, 267, 309`; `settings.xml` alone says 0). With
  `avatarComplexity limit=350000` here 7 of 17 avatars become jelly dolls and the frame goes from 39.5-50 ms to
  18.0 ms (GPU 36-41 -> 11.8 ms, CPU render 15-18 -> 5.1 ms). The default stays unlimited; see the open item.

- **AR12. Mesh faces are reordered for the GPU vertex cache when decoded.** The official viewer runs
  `LLVolumeFace::cacheOptimize` (meshoptimizer's `meshopt_optimizeVertexCache`) on every face in
  `LLVolume::unpackVolumeFacesInternal` (llvolume.cpp:2846, 5841-6047); this viewer kept asset order.
  `WorldVertexCacheOptimizer` (score-table greedy, 16-entry cache) now runs per render face in
  `SecondLifeAssetMeshDecoder.DecodeMeshFace` (not the physics mesh); `LIBFOPSLOP_MESH_VERTEX_CACHE=0` keeps asset
  order. Remote avatar arena, 2.57-2.59 M triangles: vertex shader runs per triangle for a 16-entry FIFO
  1.41-1.78 -> 0.81 (ideal 0.67). Two restarts minutes apart with identical per-pass triangle counts: GPU busy
  35.6 -> 32.6 ms a frame (avatar share 23.1 -> 20.0 ms, -13 %). Per-triangle work dominates on this GPU, so the
  gain is smaller than the drop in vertex shader runs. Triangle order inside a face changes (blend faces included),
  as it does upstream; it is not guaranteed to be the same order as upstream. Tests:
  `WorldVertexCacheOptimizerTests`, `WorldAssetMeshDecoderTests.MeshFacesDecodeInVertexCacheOrder`.
- **AR10a. Never-drawn faces are left out of remote avatar overlays.** Faces with alpha 0 and glow 0 are in no
  official render pool (llvovolume.cpp ~5990), and `IMG_TRANSPARENT` (indra_constants.cpp:66,
  llviewertexturelist.cpp:172-174) faces show nothing unless they glow or draw opaque without alpha detection.
  `WorldSurfaceMaterial.IsNeverDrawn` covers both; remote builds drop those faces
  (`WorldAvatarOverlayBuilder.RemoveNeverDrawnFaces`), the self overlay keeps them for editing. A/B
  (`avatarDebug keepHiddenFaces`): arena vertices 1,784,675 -> 850,604, indices 8,376,234 -> 3,580,503, batches
  1,230 -> 565, worker `units` stage 28-46 -> 23-25 ms per rebuild. Culling, the shadow pass and the impostor bake use the
  same test (`impostors.bakeInvisibleSkipped`). `LIBFOPSLOP_AVATAR_HIDDEN_FACES=keep` restores them.
- **AR10b. Flexible mesh uploads use a ring of buffer sets.** `glBufferData`/`glBufferSubData` into a STATIC buffer
  the GPU still reads made ANGLE map its Direct3D 11 staging buffer and wait
  (`NtGdiDdDDIWaitForSynchronizationObjectFromCpu` 9.3 % of the UI thread, `GL_BufferData` 10.2 %). Each frame's
  first flexible write now goes to the next of three vertex array/buffer sets
  (`WorldViewport.FlexiblePatch.cs`, `BeginFlexibleBufferWrite`; indices re-upload per set when stale). A/B
  (`flexiblePatch ring=1` against 2/3/4, three rounds, `gpuTiming` off): flexible stage 4.2-5.9 -> 0.45-0.54 ms a
  frame, patch upload 6.8-9.3 -> 0.38-0.46 ms a call, render 15.4-19.6 -> 12.9-14.9 ms; `GL_BufferData` 0.9 % of
  the thread after. With `gpuTiming` on ring 1 does not stall, which hid this.
- **AR10c. One avatar's rigged glow is redrawn after its last rigged face.** The official alpha pool redraws a
  group's emissives after the group (lldrawpoolalpha.cpp:631-639, 803-818, 857-867). Redrawing each glowing face
  right after it switched between the scene and glow-mask programs twice per face (21.5 of the transparent pass's
  32.8 program switches a frame, for about 11 glowing blend faces); the switch now happens once per avatar run.
  The after count was not recorded separately. `LIBFOPSLOP_RIGGED_GLOW=immediate` restores the per-face redraw.
- **AR11a. Uniform sets compare values.** `GlProgramVariantGroup` kept a version per location and replayed every
  newer location on a variant switch. A set whose value equals the logical value no longer bumps the version, and a
  variant receives a value only when it differs from what it last received (`Variant.AppliedValues`). A/B
  (`shaderVariants valueCompare=false|true`, four rounds): replayed writes 1,636 -> 279 a frame (379 skipped), 877 of
  2,470 sets unchanged, draws that switch variant and texture 45 -> 38 us (avatars) and 72 -> 50 us (other),
  avatar draw time 5.0-5.3 -> 4.9 ms in three of four rounds. `LIBFOPSLOP_UNIFORM_VALUE_COMPARE=off` disables it.
- **AR11b. The water refraction copy target was rebuilt every frame.** `EnsureWaterRefractionTarget` compared the
  half-size copy width with the scene width, so both textures and framebuffers were recreated each frame with water
  in view. It now compares the stored source size: `CopySceneForWaterRefraction` 7.9 % -> 0.9 % of render CPU.
- **Moving-object motion walks only moving objects.** `WorldScene.AdvanceMovingObjectMotion` iterated every object
  each frame; a set of moving ids cut the pre-scene stage 2.9 -> 0.22-0.36 ms.
- **Window close no longer throws.** `MainViewModel.DisposeAsync` cancelled and disposed the session lifetime while
  tasks still used it (`ObjectDisposedException`); it now only cancels.

Measured and rejected:

- Wide transparent shader variants (one program for every optional map): 12.3-13.1 against 11.3-11.9 us a draw;
  the sticky policy: 12.0-12.5 against 11.8-12.8. Both reverted.
- 512 extra `vec4` uniforms in the world program: no per-draw gain on the fixture (7.2 against 8.0 us); uniform block size is
  not the per-draw cost.
- `texelFetch` for the skin palette: no GPU change (above).
- Binding several array pages at once: a frame requests 519-730 base-array binds over 48-50 pages of 28-29
  shapes; an LRU set of 4 bound pages would cut 174-264 binds only to 103-157, and one page per shape to 150-228.
- Per-draw cost by uniform writes (`autoTune.drawUniformWrites`): 4.3 us with none, 5.5 with one, 6.5 with two,
  about 7 with three or four. The floor of a draw is ANGLE's draw call itself.

## Avatar render time (done 2026-12-21)

User report: some avatars took up to 30 ms of frame time. Live Ahern, Release, quality 2, draw distance 256,
throttled laptop (Iris Xe). Baseline: render 84 ms CPU, scene 31 (submit 23), directional + spot shadows 33, glow
mask 8.5; 554 remote-avatar draws and 657k triangles per frame; per-avatar CPU 3.7-8.2 ms.

- **AR2a. Avatar, flexible and HUD mesh buffers are STATIC_DRAW (the main fix).** ANGLE's Direct3D 11 backend binds
  only STATIC-usage buffers directly (`Buffer11::supportsDirectBinding`). Every draw from a DYNAMIC_DRAW buffer copied
  its index range and each vertex attribute over that range through ANGLE's streaming buffer, so avatar draws cost
  about 25 ns per triangle on the CPU (de633e6e: 70 us per draw at 250k triangles) and single draws stalled 40-47 ms
  when the streaming discards ran out. ANGLE promotes a dynamic buffer to static only after three buffer-sizes of
  unmodified use, and the arena repack every ~2 s (`BufferData`) reset that. `MeshBufferUsage`
  (`WorldViewport.cs`) now applies to the remote arena, self avatar, flexible (including the patch path), HUD and the
  sorted transparent index buffer; `LIBFOPSLOP_MESH_BUFFERS_DYNAMIC=1` restores DYNAMIC_DRAW. Two back-to-back
  A/Bs (opposite order): interval 78.9 -> 53.3 and 74.2 -> 55.8 ms, p95 183 -> 73 and 168 -> 83 ms, avatar draw
  time 29.7 + 5.0 -> 6.5 + 1.4 and 23.8 + 4.5 -> 7.0 + 1.6 ms (main + shadow), shadow stage 15.3 -> 6.9 and
  14.3 -> 4.1 ms, same batch counts. The GPU-wait stalls (`gpuWaitMs`) disappeared. Fixture render regression
  against a DYNAMIC_DRAW baseline: all six views pass (`reflection` mean 0.18).
- **AR1. Instrumentation and Performance window.** `autoTune.slowest` rows (12) carry `mainMs`, `shadowMs`,
  `gpuWaitMs` (single draws over 2 ms, kept out of the avatar's time), `opaqueDraws`, `blendDraws`, `otherDraws`
  (glow, water mask, reflections, probes), `shadowDraws`, `triangles`, `shadowTriangles`, `textureChanges`,
  `distance`, `meshBatches`, `meshBlendBatches`, `meshTriangles`. Official ART includes shadow passes, so the row
  time is main + shadow. `/frames` gained `avatarMs` and `avatarShadowMs`. The Performance window has a stacked
  graph of the last 180 frames (`FrameStageGraph`: avatars, scene, shadows, uploads, reflections, overlays,
  post/HUD, other, plus grey for time between frames), stage averages, a "largest stage" line, and an avatar
  table with draw/shadow bars, draw counts, triangles, distance and mesh LOD (`WorldViewport.CopyFrameStages`,
  `MainViewModel.PeerMeshLod`). The auto-tune controls moved into a collapsed expander.
- **AR3. LOD is used.** Rigged attachments follow the official rule (`llvovolume.cpp:1536-1643`: radius = avatar
  extents diagonal, distance = avatar camera distance, thresholds 0.03/0.06/0.24 on lodFactor * radius /
  (distance * pi / 3)), G18 in `MainViewModel.RenderWorld.cs`; the Performance window's LOD column shows the chosen
  level per avatar. 409e0f42 at 9.9 m drawing 932k of 1.33M triangles is LOD 3 by that rule (official too).
- **AR5. Avatar small-feature cull uses the attachment's own size.** Batches were tested with the root-based radius
  (at least 1.25 m), so nails or jewellery never fell under the 8 px official cull. The overlay builder now keeps an
  avatar-local size sphere per attachment group (`AttachmentSizeRadius`, merged with `UnionSizeSpheres`) on
  `WorldDrawBatch.SizeRadius`; `CullSizeRadius` drives the main-view pixel cull and the remote shadow sub-texel cull,
  while frustum and distance tests keep the root radius. The cached-fragment path first dropped the sphere (all
  live batches read -1); fixed and covered by `AttachmentBatchesCarryTheirOwnCullSizeThroughTheFragmentCache`.
  Live: 733 of 737 remote batches carry a size (341 under 0.1 m); `autoTune.smallAvatarBatchesCulled` counts drops.
- **AR4. Distant textures use smaller sizes and mips.** Verified: decode size follows the demand bucket from
  projected size (`DemandPriority`: >= 0.25 full cap, >= 0.08 512, >= 0.02 256, else 128; off-screen 4), the
  official desired-discard analogue, and the viewport reports the projected radius of what it drew. Avatar batches
  reported the root radius (1.25 m or more), so every attachment texture of a near avatar asked for full size; they
  now report `CullSizeRadius`. Textures decoded large stay large after they recede until the budget bias needs room
  (official: scale-down only under VRAM pressure). Mips: 987 of 1,000 resident textures in an Ahern sample were
  compressed uploads with their level chains; uncompressed power-of-two textures get generated mips (non-power-of-two
  uncompressed ones get none, which SL assets never are). Resident texture bytes 425 -> 373 MB at the same spot
  (not a controlled A/B).
- **AR6 (part). Shadow and glow cost.** (1) Finer-cascade caster skip: a caster whose sphere lies inside a finer
  cascade's single-sample zone (light-space Chebyshev edge plus radius within 0.8 - 0.05, depth 0-1) is never
  sampled from the coarser cascade, so the coarser capture skips it (`IsInsideCascadeSingleSampleZone`,
  `shadowFinerCascade` action, `shadowCascades.skippedFinerCascade`). A/B: dynamic ms per tile 32.5/32.9 ->
  14.1/19.0, shadow stage 25.8/27.3 -> 13.4/17.5 ms. (2) Opaque glow after the water mask: frames with a water
  exclusion mask redrew every blend face in a separate glow mask pass; scene glow now runs after the mask copy and
  suppresses only the pre-water list (`transparentOrder sceneGlowAfterWaterMask`). Glow mask 10.7 -> 0.1 ms.
  (3) Alpha-0, glow-0 blend faces cast no shadow (`IsShadowExcludedMaterial`; the official viewer leaves them out
  of every pool, G21): mesh-body hidden sections were 233 of one avatar's 324 blend batches; draws per tile
  765 -> 283.
- **AR8. Remote avatar arena uploads are incremental by default.** Ahern, draw distance 256: the remote overlay
  rebuilt about once a second and every rebuild repacked the whole arena (~170 MB, 2.2 M vertices; 92 repacks in
  ~150 s, 21 ms average, 129 ms max), because `repackFraction` defaulted to 0. That default was measured while the
  buffers were DYNAMIC_DRAW (an incremental write stalled 15 ms); on STATIC_DRAW (AR2a) the incremental path does
  not stall. Two alternating 40 s rounds: repack-every-change 54/53 uploads, 19.3/21.6 ms each, ~7.5 GB, 26/29 ms
  of render thread per second; `repackFraction` 0.5 59/53 uploads, 3.0/3.6 ms each, 0.46/0.69 GB, 4.5/4.7 ms per
  second. Default is now 0.5; captures with both settings show the same avatars. New diagnostics:
  `remoteAvatarArena.repackCauses` (the remaining repacks are `nothingReused` and `noVertexSpace`, ~1 per minute),
  segment key/count/material mismatch counters, `topUploadedAvatars`, and `scene` `TopAvatarBumps`. The rebuilds
  themselves come from three avatars: scripted face colour/alpha changes on rigged attachments (~30 per minute
  each) and repeated body-geometry swaps on one of them; see AR9. The GPU-copy repack was not re-measured: the
  remaining repacks have nothing resident to copy.
- **AR9 (part). A rebuilt avatar with unchanged bytes keeps its arena ranges.** Scripted colour/alpha changes
  rebuild an avatar's fragment without moving a vertex (face colour is in the batch material). The build worker now
  compares a rebuilt segment's packed bytes with the bytes its resident segment was written from (exact
  `SequenceEqual`) and hashes each batch's indices relative to the segment start; the arena reuses the resident
  ranges when the bytes are equal and every batch's count and hash agree in draw order (materials may differ, the
  draws take theirs from the mesh), then re-keys the entry to the new fragment (`Plan` `equalResidentKeys`/
  `batchHashes`, `MatchesContent`). Live Ahern, draw distance 256, two alternating 40 s rounds: off 34/40 uploads,
  3.4/3.1 ms each, 306/316 MB, 39/41 avatars written; on 41/40 uploads, 1.4/1.1 ms each, 43/0 MB, 7/0 avatars
  written, 55/41 segments reused by content. Of 17.2 M vertices compared, all but 456 were equal. A/B:
  `contentReuse` on the `remoteAvatarArena` action, `LIBFOPSLOP_REMOTE_CONTENT_REUSE=0`.
- **AR2 (part). Rigged alpha draws merged.** Mesh bodies interleave hundreds of hidden (alpha 0, glow 0) sections
  with visible ones, and each worn attachment's rigged alpha is its own group (O2 render order), so same-material
  neighbours were never adjacent. `ToMesh` now orders fully transparent blend groups after every drawn group (they
  are skipped at draw; only Highlight Transparent shows them) and folds a rigged alpha group into the previous batch
  when it follows it with the same material, skin root, palette base and auto-mask flag (`CanExtendRiggedBlendBatch`):
  one draw of adjacent index ranges is the two draws back to back, so the result is exact. Unrigged blend batches
  stay separate (they are depth-sorted one by one). Live Ahern, draw distance 256, alternating in one session
  (`avatarBlendMerge` action): remote batches 2480 -> 2094; visible blend draws of the 12 slowest avatars 352/352 ->
  258/244; the worst avatar (cca5678b) 217 -> 111 blend draws and 2.15/1.93 -> 1.41/1.21 ms main; render
  34.3/33.1 -> 31.6/30.2 ms. A/B: `avatarBlendMerge enabled=false`, `LIBFOPSLOP_AVATAR_BLEND_MERGE=0`.
- **AR6 (closed). Spot shadow cost.** Re-measured after AR6 part, AR2 part and AR8 (Ahern start point, draw distance
  256, `gpuTiming` on): spot shadows 0.92 ms GPU per frame and 0.73 ms CPU on average (directional 0.86 ms GPU), not
  the 7.5 ms recorded before alpha-0 faces stopped casting. Both spot slots hold projectors 183-185 m away in a
  neighbouring region; upstream would pick them too (visible spot lights by pixel area, `pipeline.cpp:9217-9245`,
  `llvovolume.cpp:3334-3352`), and they are recaptured on about a third of frames (`shadowInterval`) because idle
  avatars stand inside their radius. The impostor question: an avatar marked impostor whose card has not baked yet
  still draws full geometry in the main pass, so its shadow matches what is drawn; too-slow avatars become cards
  (`updateTooSlow`) and lose their shadow with the card, as `lldrawpoolavatar.cpp:381-385` requires.
- **AR7 (closed). The frame interval is vsync-rounded render CPU, not GPU time.** `renderScale` 1/0.5 alternating:
  GPU scene 17.4/16.1 -> 15.7/14.9 ms (the scene is not fill-bound), interval minus render CPU 12.2/12.0 ->
  11.0/9.2 ms. Of 240 frames, 205 took exactly two refreshes (33.3 ms) with render CPU 16.5-31 ms, 33 took three;
  this is the vsync wait already described in `performance-todo.md` (A5 addendum, 2026-12-17). The lever for 60 Hz
  is render CPU under ~14 ms (scene submit ~22-26 ms per frame at draw distance 256), not GPU work.
- **AR9 (part 2). Avatar fragment rebuilds: cache clears, material-only refresh, array reuse.** Instrumented
  first (`overlayStageAllocatedBytes`, cache store/clear counters, an allocation-tick trace parsed with TraceEvent in
  `agent-temp/ar9/allocparse`). Findings and fixes, live, draw distance 256:
  - *Whole-cache clears.* `WorldScene.Remove` bumped the avatar revision of every removed object; a world prim has no
    avatar owner, so the bump advanced the epoch and the next overlay build cleared every cached fragment (an
    attachment whose avatar had already left did the same). Bonifacio: 7 clears a minute, 60-99 fragments
    re-tessellated a minute, every one a first store. Removal now bumps only for avatars and worn objects, and an
    owner-less bump no longer advances the epoch (the epoch was never read by the rebuild gate; the arrival that
    completes an attachment chain bumps its avatar). After: 0 clears, 0-1 full rebuilds a minute.
  - *Material-only refresh.* Groups now carry their face; a cached fragment records what it was tessellated from
    (`FragmentSource`). When every worn prim's tessellation inputs are unchanged (`SameTessellationInputs`: all
    fields but materials, colour, hover text, flags, click action, light, probe, position/rotation and motion; same
    face count and planar flags) and the body, LOD band and worn animesh match, the build copies the fragment and
    resolves group materials again, only for prims that changed or after a texture-alpha or bake change
    (`TryRefreshFragmentMaterials`, `llvovolume.cpp:2350-2373` REBUILD_COLOR). The copy shares vertex, skin, index
    and packed arrays, so the old fragment is dropped instead of parked. Bonifacio, 60 s: 133 refreshed, 0 full
    rebuilds, 0 refusals; overlay-build allocation 196 MB/min (setup 17 MB), process allocation 2.2-2.5 GB/min
    (3.3-4.0 before).
  - *Packed-byte adoption.* A fragment rebuilt without moving a vertex keeps its predecessor's packed array
    (`PackAdoptingEqualBytes`, shared scratch): Ahern 60/60 rebuilt fragments adopted, 352 MB/min saved; the arena's
    content compare short-circuits on the shared array.
  - *Array reuse.* Avatars rebuilt again within 20 s are hot: their fragment stays unpacked and the retired one stays
    parked for the next rebuild (160 MB budget): Ahern 239 hits / 11 misses. Chunk fragments of split avatars come from
    a pool (192 MB, 64 entries) after merging: 1000 of 1409 rents hit.
  - Verified: unit tests for refresh vs a fresh build (indices, batch materials, offsets), texture arrival after a
    refresh, adoption and the removal epoch; Bonifacio capture of the crowd at full detail looked right. With the
    impostor limit raised to 16 the 13 profiled avatars cost 4.1 ms a frame together, the slowest 3.7 ms (mostly GPU,
    alpha layers); render CPU 14 ms, interval 25 ms.
- **AR9 (part 3). Overlay build: avatar bounds cached per fragment.** Stage timing (`overlayStageMilliseconds`:
  setup, units, append, toMesh, prepare) showed a one-avatar material refresh still cost ~125 ms per remote build in
  Bonifacio, 97 ms of it in `ToMesh`: `ComputeAvatarBounds` walked every index of the overlay (3.75 M) through a
  delegate, locating the vertex part and unpacking each packed position, to get each avatar's height range for
  impostor framing. Each fragment now computes that range once over its own group indices (`HeightRange`, kept by
  `with` copies) and `ToMesh` scans only roots with list-built groups. Bonifacio, 60 s: toMesh 97.2 -> 3.7 ms per
  build (overlay 805 k / 3.75 M indices before, 476 k / 2.1 M after: 26 -> 1.8 ms per million indices); whole build
  ~125 -> ~13 ms (setup 3.3, units 3.5, append 2.1, prepare 0.9). Test: bounds equal a walk of the merged mesh.
- **Flaky `ReplayedCachedFragmentsProduceTheSameMeshAsTheFirstBuild` (fixed).** The 2026-12-18 note that "no test
  assigns a static the build reads" was wrong: `WorldAvatarOverlayTests` calls `BumpDebugFilters()`, which bumps the
  static `DebugFilterRevision`, and the next `Build` with any fragment cache clears it (`Prepare`). Run in parallel
  with `WorldAvatarOverlayPackingTests`, a bump between a test's two builds wiped its cache. The new adoption test
  failed 3 of 8 group runs that way; both classes now share the `AvatarOverlayStaticsCollection` xUnit collection
  (10 of 10 clean group runs after).

## Animesh control-avatar gaps (done 2026-12-19)

- **Whole linkset skinned.** `UpdateAnimeshPalettes` collects the linkset (`WorldScene.CollectLinksetMembers`, no
  allocation) and builds one pose per control avatar with the joint overrides of every rigged member
  (`addAttachmentOverridesForObject` recurses into children, `llvoavatar.cpp:6878-6886`), then a palette per rigged
  member. Rigged children are placed by the linkset root, as the control avatar follows `mRootVolp`
  (`llcontrolavatar.cpp:199-240`): `SecondLifeCoordinates.FindLinksetRoot` feeds `ResolveAnimeshRootTransform`
  (region) and the worn dynamic-mesh branch, and `CaptureDynamicBuild` keeps an unrigged worn root's local
  transform when a child has a palette.
- **Default pose.** An animated-object root gets a playback when it enters the scene with the flag set
  (`TrackAnimatedMeshRoot`, a lock-free set so ordinary updates never take `_avatarStateLock`), and keeps it when
  the signalled set empties; with no loaded motion it is skinned in the default pose instead of staying in the
  static build or on the wearer's skeleton. Clearing the flag, or the object leaving the scene with nothing
  signalled, drops it.
- **Constraint fixups.** `AnimeshConstraints` ports `getNewConstraintFixups` (`llcontrolavatar.cpp:100-155`,
  MaxLegalOffset 3 m, MaxLegalSize 64 m). Extents are the pelvis padded by 0.25 m stretched by each rigged joint's
  box (`calculateSpatialExtents` box detail 3, `llvoavatar.cpp:1413-1580`); per-joint mesh boxes are cached per
  decoded mesh, so an update only moves 8 corners per joint. The scale and the pull-back translation are baked into
  the palettes (no render cost); worn objects get the scale limit only. Differences: extents are this update's, not
  the previous frame's; the box is measured in the root's rotated frame. `/animesh` reports `riggedMembers`,
  `constraintTranslation` and `constraintScale`.
- Live in Dore (2026-12-19): badcoder's worn companion has two rigged prims; `/animesh` showed `riggedMembers:2`,
  `animated:true`, 99 palette joints, no fixups, and the capture draws both parts together beside the avatar. The
  palette update allocates about 13 KB per 15 Hz update for that object (two fresh 99-joint palettes for the
  immutable snapshot). The default pose and the fixups were checked by unit tests only (no unsignalled or
  oversized animesh in Ahern/Dore). Tests: `AnimeshGeometryTests` (child placed by the root, fixups, extents).

## Built-in away/breathe/head-rot animations (closed 2026-12-19, no change needed)

- The open item assumed the official viewer builds these from local BVH files. It does not: the official source has
  no `.bvh` files, `app_settings/viewerart.xml` only maps names to asset UUIDs, and `llbvhloader.cpp` is used only for
  uploads. `ANIM_AGENT_AWAY` has no registered motion (`llvoavatar.cpp:1236-1290`), so `LLCharacter::startMotion`
  creates a plain `LLKeyframeMotion` that fetches the asset; when the fetch fails the motion goes to its error state
  and is not played (`llkeyframemotion.cpp:580-612`).
- The public asset CDN refuses `?animatn_id=` for away (`fd037134-…`), breathe_rot (`4c5a103e-…`) and do-not-disturb
  (`efcf670c-…`) with HTTP 403, while dance1 and stand return 200 (2026-12-19). breathe_rot and head_rot are
  procedural (`LLBreatheMotionRot`, `LLHeadRotMotion`) and do-not-disturb is an `LLNullMotion`; ours are
  `SecondLifeIdleMotions` and `SecondLifeHeadMotion`. An away avatar keeping its base pose therefore matches the
  official viewer, and the approved BVH bundling is not needed.

## Performance: draw-submission cost model, static arena and auto alpha masks (2026-12-15)

Where the per-frame submit time actually goes, measured live in Ahern (Debug, ANGLE/D3D11, temporary
per-draw instrumentation since removed). `glDrawElements` CPU time by what changed since the previous draw:

| State change before the draw | CPU per draw |
|---|---|
| nothing / uniforms only | ~2–4 µs |
| any texture binding (1 unit) | ~10–16 µs |
| each extra texture unit in the same draw | +~0.7 µs |
| a VAO change (always together with a texture change) | ~30–40 µs |

The fixed cost of "any texture changed" dominates and barely depends on how many units changed; it matches
ANGLE re-syncing every sampler of the 16-sampler scene program. Uniform changes are cheap because the
material uniform cache already skips ~95% of them. Native WGL (desktop GL 4.0) was A/B tested: ~6–9 µs per
draw, not a clear win, so ANGLE stays. Run-to-run noise is large (background decode/streaming
inflated every stage 2–3× in one run), so A/B within one session.

- [x] **Shared static-geometry arena.** All static cells now live in one VBO/IBO/VAO
  (`WorldViewport.StaticArena.cs`, `WorldRangeAllocator`) instead of a VAO + two buffers per cell. Indices
  are offset by the cell's vertex base at upload and the GPU-side batches carry absolute index starts, so
  scene, shadow, water-mask, transparent-highlight and land-owner paths draw from the arena unchanged.
  Growth copies on the GPU (`glCopyBufferSubData`, 1.5× geometric), a replaced cell frees its range before
  its successor allocates (live: 611k of 1M vertices used, no growth after load), and cells fall back to
  their own buffers when the context lacks `glCopyBufferSubData` or the arena hits its 16M-vertex cap.
  Diagnostics: `meshBuilds.staticArena` (capacity, used, free ranges, growths, fallbacks). Removes the
  ~10 VAO switches per frame (~30 µs each) and is the prerequisite for multi-draw/instanced static
  submission.
- [x] **Cross-cell texture-sorted opaque static submission.** Visible opaque arena batches are collected
  across cells and drawn sorted by near/far band (48 m), base texture, normal map and material identity
  (`DeferredStaticDraw`). A/B (`{"action":"staticDrawSort","enabled":false}`): binds 365 → 345 per frame,
  submit time within noise. Most texture changes are inherent (distinct base textures per frame), so the
  sort is kept for its grouping, not as a large win.
- [x] **Official auto alpha-mask (`RenderAutoMaskAlphaDeferred`, default on) — parity + fewer blend
  draws.** `WorldPixelAlpha.IsAlphaMask` ports `LLImageGL::analyzeAlphaData` (quantized histogram plus a
  2×2 box-filtered copy; >1/48 mid-range or one-sided alpha is not a mask). The verdict is computed on the
  decode worker, cached on `WorldTextureAsset.IsAlphaMask` (survives the RGBA release) and its changes
  advance `TextureAlphaRevision`. `LLFace::canRenderAsMask` gates (`WorldSurfaceMaterial.CanAutoAlphaMask`):
  auto-detected legacy face, face alpha 1, no glow, no PBR, no legacy material; callers exclude rigged
  (animesh, skinned) and HUD faces. Qualifying faces render alpha-tested at the official 0.33 cutoff in the
  opaque pass (static cells via precomputed `MaterialMaskHashes`, dynamic builds, in-place alpha refresh
  for static cells). Live Ahern: 47 of 267 alpha textures are masks; 19 static batches moved from the
  sorted blend pass to opaque. `/textures` rows report `isAlphaMask`.
- [x] Auto-mask for non-rigged worn attachments in `WorldAvatarOverlayBuilder` (`ResolveWornFaceAlpha`:
  worn faces go through the same LLFace::canRenderAsMask gate as in-world prims; rigged faces stay Blend,
  HUDs never reach the overlay). Unit-tested; live verification pending.
- [x] Follow-up: the dynamic/avatar in-place alpha refresh (`RefreshActiveBatchAlphaModes`) resolved
  late-arriving textures to Blend for overlay batches. Done 2026-12-16: `WorldDrawBatch.AllowAutoMask` records
  the context gates at build time (dynamic slots: not animesh/skinned/avatar; overlay groups: not rigged,
  carried through cached fragments, AND-ed on merge; static cells always). The dynamic batch key splits on it so
  rigged and non-rigged faces never share a batch. Overlay packing tests assert the flag.
- [x] **Sampler count measured and trimmed (2026-12-16).** New `/input {"action":"samplerBenchmark"}` (result in
  `renderer.draw.samplerBenchmark`) times 4,000 zero-area draws in the live ANGLE context per program with 1/4/8/14
  active samplers. Per-draw CPU after a texture change grows linearly with the program's *active* sampler count:
  ~1.5–2.8 µs at 1, 2.4–5.2 at 4, 4.6–9 at 8, 6.5–14.8 at 14 (≈0.35–0.9 µs per sampler, three runs); a
  uniform-only change stays ~1–1.6 µs regardless. Unbinding the unused units ("sparse") or pointing every sampler
  at one unit ("aliased units") did **not** help, so only fewer active samplers in the program pays. The terrain
  layer samplers already shared units 0–3 with the material maps (terrain batches bind their layers there), so
  `uTerrain0..3` are now `#define`d to the base/normal/specular/emissive samplers: the main fragment shader went
  16 → 12 samplers (13 with the vertex skin palette) with pixel-identical render regression (6/6 views). Expected
  saving ≈4 × 0.35–0.9 µs on every texture-changing draw (~250–360 per settled Ahern frame ≈ 0.4–1.2 ms).
  Remaining active samplers: 5 material, environment ×2, shadow atlas, spot projector ×2, spot shadow, mirror.
  The other five rarely matter per frame (spot projectors, mirror, second probe), so a frame-level lean program
  variant could reach 7–8, but it needs per-program uniform state (158 cached locations, values per program) —
  tracked below.
- [ ] **Next submission lever: fewer texture-change events.** Options, in order of expected payoff:
  (1) texture arrays for the base-colour unit keyed by (format, size, mip count) — only pays when a few
  large pages hold most visible textures, which costs memory on mobile; (2) split rarely used samplers
  (terrain ×4 — done by aliasing, see above — spot ×3, mirror, second environment map) out of the main
  program into variants so ANGLE re-syncs fewer samplers per change (now measured: ≈0.35–0.9 µs per active
  sampler per texture-changing draw; a lean variant must keep identical uniform locations or carry its own
  location/uniform-value state); (3) `GL_ANGLE_multi_draw`/instancing for same-material static runs now that cells share a VAO.
- Settled live frame (Debug, ~250 visible batches, 60 FPS vsync): render ~10.9 ms, of which scene
  4.5–5.5 ms (submit ~3 ms, setup ~1 ms), particles 0.5–0.9, shadow 0.5, HUD 0.4, uploads ~0.7; the
  pre-sky frame work (camera, motion, build scheduling, clear) is ~0.2 ms.

## Performance audit: parallelism and GPU-offload pass (2026-12-14)

Audit only — no fixes in this pass. Existing parallelism is already meaningful: texture JPEG2000 decode, mip
generation and BC compression run on worker slots in `WorldTextureAssetService`; mesh geometry decodes run in
`WorldGeometryAssetService` (`Task.Run` + semaphore); static, flexible, self-avatar and remote-avatar mesh
builds each run on `Task.Run` (`WorldViewport.cs:6278`, `6413`, `6563`, `6799`); avatar posing already strides
distant/off-frustum peers; GPU path already does skinning, lighting, shadows, probes, water, post-processing and
impostor bakes. GL calls themselves are single-threaded through ANGLE and must stay on the render thread.
The gaps below are where CPU work still blocks the 16.67 ms frame budget or where GPU-native execution would
remove CPU work/bandwidth. Priority: **H** = steady-frame/path hot or startup-hitch source, **M** = heavy
content/mobile win, **L** = opportunistic. Measure against `/status` timings (`animationTickMs`,
`worldTickMs`, `meshBuilds.last*Ms`, `stagesAverage`, `frameLoop`, `loadTimeline`, `gpuStages`) and the fixture
crowd (`-Avatars 16`) before/after each item.

- [x] **Move the 30 Hz avatar animation tick off the UI thread into a worker mailbox.** Impact **H**.
  Done 2026-12-14. `_avatarAnimationTimer` now only calls `PumpAvatarAnimationTick`: it gates
  pause/visibility/inactive cadence, applies the small UI-affine self transform/locomotion/cloud refresh,
  captures the avatar forest and camera/self snapshots, and signals a dedicated background
  `AvatarAnimationWorkerLoop` thread. The worker owns the pose/attachment/morph/physics/constraint work and
  publishes the existing double-buffered `WorldAvatarSkinFrame` under `AvatarSkinFrameLock`; ticks are
  coalesced while the worker is busy (no backlog). Shared animation state is guarded by `_avatarStateLock`
  across UI event handlers (appearance, roster, viewer effects, reset/removal, region/session clears),
  async asset/geometry continuations, and diagnostics; session/region scene swaps bump
  `_avatarSessionEpoch` so a pending tick captured from the old scene is skipped. New diagnostics:
  `animationPumpMs`, `animationPumpAllocatedBytes`, `animationDroppedTicks`. Live Ahern steady state
  (20 avatars, ~1.7k worn objects): worker tick ~9 ms (`animationPumpMs` 0–1 ms, ~200 B pump allocation),
  frame pacing A/B running vs paused: avg render 11.44 vs 11.47 ms, avg frame interval 17.24 vs 17.38 ms,
  p95 interval 18.81 vs 20.38 ms (60 FPS). Fixture `-Avatars 16`: 60 FPS, avg render ~2.6 ms, worker tick
  ~1 ms / 5.4 KB. Full suite 1,165 passed; six-view render regression passed; `/avatars`, `/skeleton`,
  `/animations`, `/lookat` verified live.

- [x] **Parallelize per-avatar posing inside the animation worker.** Impact **M/H**. Done 2026-12-14.
  Added a bounded parallel prepass for the pure per-avatar work: animation sampling/blending and the base
  skeleton pose (`BuildPoseDefaultInto`), written into each avatar's reusable pose buffer and blended-sample
  buffer, with `[ThreadStatic]` sample scratch. The serial tick phase still owns all shared state under
  `_avatarStateLock` (constraints, point-at/look-at, morph geometry, physics, attachment frames, publishing)
  and falls back to inline sampling/pose for any avatar the prepass skipped or failed. Prepass eligibility
  mirrors the stride/frustum/jelly/proxy skips, pre-resolves joint-override cache entries, and pre-warms
  lazily cached animation joint-priority/sample-index arrays before concurrent reads. Concurrency is
  `Math.Clamp(ProcessorCount - 2, 1, 4)` total pose threads (the worker plus up to three dedicated
  `Avatar pose helper` threads parked on a Monitor), leaving two cores for render/UI/GC. An initial
  `Parallel.For` implementation was abandoned because thread-pool starvation during region streaming made
  ticks spike to 100–248 ms (98 dropped ticks); dedicated helper threads removed the dependency (23 dropped
  ticks during startup, 0 in steady state). New diagnostics A/B action: `avatarParallel` with
  `enabled:false` for the serial fallback. Live Ahern A/B (20 avatars, ~1.8k worn objects): tick mean
  **11.46 / 11.54 ms** (median 12.5 / 10.0 ms, p95 18–19 ms) with parallel on vs **13.96 ms** (median 13.5,
  p95 22 ms) serial — ~18% lower worker tick latency; steady tick ~5 ms / ~24.6 KB, 60 FPS, `animationPumpMs`
  0–1 ms. Further extensions (attachment frames/palette evaluation/constraints) remain serial candidates if
  crowded-region tick latency grows. Full suite 1,165 passed; six-view render regression passed; live
  `/animations`, `/skeleton`, `/avatars`, `/lookat` verified with no animation errors.

- [x] **Parallelize static-cell object tessellation with deterministic merge; add a bounded build scheduler.**
  Impact **H**. Done 2026-12-14.
  - `WorldWorkBudget` (`World/WorldWorkBudget.cs`) is the process-wide bounded CPU scheduler:
    capacity `Clamp(ProcessorCount - 2, 1, 12)` leaving two cores for render/UI/GC, priority queue
    (`High`/`Normal`/`Low`, FIFO within priority), cancellable queued waiters, blocking `Enter` for
    dedicated worker threads, and `RunAsync` for thread-pool jobs. `/status` reports `workBudget`
    `{capacity,inUse,waiting}`.
  - Integrated: static mesh build `High`, self-avatar overlay `High`, flexible mesh `Normal`, remote
    avatar overlay `Low` (`WorldViewport.cs`), texture decode/mip/BC compression `Normal`
    (`WorldTextureAssetService`, removed `ProcessorCount-1` `_decodeSlots`), geometry decode `Normal`
    (removed `Clamp(ProcessorCount,4,8)` `_decoderSlots`), static-cell helper workers `High` so visible
    cells run ahead of queued decodes.
  - Static cells (`SecondLifeSceneGeometry.BuildStaticCellObjects`) now pre-resolve whole-cell cache
    hits, `GetObjectCache`/`GetAssembly` snapshots and cell serials serially, then dispatch dirty cells
    nearest-camera-first to a persistent bounded helper set (up to 3 helpers, each leasing from
    `WorldWorkBudget`; caller participates). Each cell builds its fragments/assembled geometry into a
    staged `StaticCellBuildOutcome` using `[ThreadStatic]` object scratch; cache `Store`/`StoreAssembly`/
    `StoreObjectCache` (LRU order), object-cache counters and diagnostics merge serially in cell-index
    order, preserving the old deterministic output. Added `CancellationToken` plumbing through
    `WorldMeshBuilder.Build`/`BuildCore`/`BuildStaticCellObjects` with checks before the cell batch and
    inside cell workers; stale static builds now cancel instead of finishing.
  - Tests: added `WorldWorkBudgetTests` (priority transfer, cancellation, `RunAsync` slot release,
    shared capacity); isolated `WorldWorkBudgetCore` keeps them parallel-safe. Full suite **1,169 passed**;
    six-view fixture render regression **passed**; live Ahern loaded 15k objects with 21 avatars at
    60 FPS steady (~7.7–8 ms CPU render), `workBudget` observed at capacity 6 with static builds
    completing across the helper set; `/status` diagnostics verified.
  - Remaining nice-to-haves: near/far priority for texture decode demand buckets (currently all texture
    decode `Normal`), and a live A/B toggle for cell parallelism (verified by regression/determinism
    tests rather than a switch).

- [x] **Parallelize avatar overlay fragment construction for heavy outfits.** Impact **H**. Done 2026-12-14.
  `WorldAvatarOverlayBuilder.Build` now stages avatar entries serially (visibility/distance filter, root,
  fragment revision, `TryGet` cache hits, `TakeReusable` misses) and splits heavy outfits — worn count >= 2
  and estimated vertices >= 16,384 or worn count >= 48 — into a body unit plus up to 8 weight-balanced
  contiguous attachment chunks; light avatars stay one unit. Units build on pooled scratch `OverlayBuild`
  instances with up to `min(3, WorkBudget.Capacity - 1, units - 1)` helper threads acquiring the work
  budget (`High` for self overlay, `Normal` for remote/all) while the caller participates; per-unit
  pre-sizing limits list doubling, and cancellation checks run per attachment plus queued helper waits.
  Each unit captures a self-contained `AvatarFragment` (or orphan root-relative emitters when a unit has
  emitters but no geometry). A deterministic serial merge appends cached hits and built fragments in
  original avatar order, rebases chunk skin-joint slot offsets when merging chunks into a cached fragment
  or appending uncached split chunks directly, and commits all `AvatarFragmentCache` `Store`/
  `MarkReused` updates serially; `Build` accepts a `CancellationToken` from the viewport build tasks.
  Verification: full suite **1,169 passed**; six-view render regression **passed**; fixture `-Avatars 16`
  remote overlay 45 ms / 1.3 MB / 12 fragments; live Ahern heavy first remote overlay builds **241–247 ms**
  (previously ~420–815 ms for the large outfit), steady remote rebuilds 55–72 ms with 12–30 reused
  fragments, 60 FPS steady; no overlay worker failures in `/events`, `/avatars` and `/skeleton` returned
  200. Follow-up candidates if memory spikes on mobile: pool/reuse chunk fragment arrays and cap chunk
  count more tightly on low-memory devices.

- [x] **GPU particle billboards via instancing; keep CPU physics initially.** Done 2026-12-14.
  ~1–2 ms/frame in live Ahern: `collect` ~0.36, `vertex` ~0.98, `submit` ~0.16 ms). `WorldParticles.CaptureBatches`
  and `AddBillboard` (`World/WorldParticles.cs:441-660`) build six `WorldParticleVertex` entries (12 floats
  each) per particle on the CPU every frame, including normalizing/crossing billboard axes and uploading a
  large dynamic vertex buffer; beams/ribbons are special cases. GLES 3.0 supports instanced rendering
  (`glVertexAttribDivisor`, `glDrawArraysInstanced`) but `OpenGlApi` currently only exposes non-instanced
  draws (`Controls/OpenGlApi.cs:132-133`), so this needs those delegates plus a static unit quad and either a
  per-particle attribute stream or state texture/UBO; expand/rotate/color the quad in the vertex shader and
  keep the existing CPU path as fallback for beams/ribbons or missing instancing. Physics/emission stays on
  the CPU (no compute shaders in the GLES 3.0 baseline); measure `frameLoop.particle*Ms`, upload bytes and
  mobile vertex-shader cost. Later evaluate GPU simulation (GLES 3.1 compute/transform feedback where exposed)
  only after instancing removes the CPU vertex cost.
  - Implemented: `OpenGlApi` loads `glDrawArraysInstanced`/`glVertexAttribDivisor` with
    `ANGLE`/`ARB` fallbacks. `WorldParticles.CaptureBatches` accepts `instancedBillboards` and emits a
    compact `WorldParticleInstance` (Position, half-extent Right, half-extent Up, Color = 13 floats /
    52 bytes, pooled per batch) using the same `ComputeBillboardAxes` as the legacy `AddBillboard` path;
    any batch containing a beam/ribbon falls back to legacy 6-vertex expansion, as do legacy GLSL
    profiles or missing GL instancing entry points. `WorldViewport` owns a static unit-quad VBO and
    dynamic instance VBO/VAO (BufferSubData with capacity growth), reuses existing vertex attributes
    0–7 via per-instance divisors (no new shader attributes; keeps the ES2 8-attribute limit safe),
    and gates a `uParticleInstancing` branch in the modern vertex shader that expands the quad from
    per-instance position/right/up/color with the frame's `uParticleNormal`. Legacy vertex/per-batch
    draw path remains for fallback batches. Diagnostics: `particleInstancingSupported`,
    `particleInstancedBatches`, `particleInstancedParticles`, `particleLegacyBatches`.
  - Verification: 2 new tests in `WorldParticleTests` (instance/legacy quad geometry, UV/color equality
    and 52-byte layout; beam fallback) — full suite **1,171 passed**. Six-view fixture render regression
    **passed**; particle-enabled fixture screenshot visually verified. Fixture particle stress
    (~3,190 particles, 1 batch): instance upload 166 KB instead of 919 KB of legacy vertices; upload +
    instanced draw ~0.10–0.15 ms (`particleSubmitMilliseconds`), CPU capture ~1.5–3.3 ms (physics and
    axis prep unchanged as intended). Live Ahern (15,185 objects / 15 avatars): 1–2 instanced batches,
    ~600–1,470 particles, 0 legacy batches, particle stage average ~1.3–2.2 ms, submit 0.06–0.29 ms,
    frame interval 16.97 ms (~59 FPS, p95 render 12.6 ms). Remaining: CPU particle physics/axis prep
    still dominates capture; GPU simulation (GLES 3.1 compute/transform feedback) remains a later
    option once instancing is in place.

- [x] **Evaluate GPU-deforming flexible prims (section-transform skinning) instead of CPU re-tessellation.**
  Evaluated 2026-12-15 — **not implemented (CPU re-tessellation kept)**. Added per-phase profiling
  (`flexibleEstimateMs`, `flexibleObjectMs`, `flexibleBatchMs`, `flexibleAddMs`, `flexibleSimulateMs`,
  `flexibleAddAllocBytes`, `flexiblePrimitiveCount`, `wornFlexiblePrimitiveCount`,
  `otherDynamicObjectCount` in `/status.meshBuilds`). Live Ahern: 167 flexible prims (163 worn by
  avatars), 8,066 vertices / 4,620 triangles across 14 batches; a flexible rebuild takes 25–61 ms at
  ~5 Hz, of which the per-prim `WorldVolumeMeshBuilder.Add` path is only **4.2–4.9 ms** (simulation
  ~1.2–1.3 ms, geometry/normals ~2.9–3.6 ms) with ~71 KB allocated per build. The dominant cost is the
  scene scan/estimate pass (5–7 ms) and per-object transform/caching/batching phase (13–17 ms), none of
  which GPU deformation removes. The worn prims average ~50 vertices each, so a palette/instance state
  change per prim plus vertex texture fetches would cost more on mobile than the CPU work saved, and
  curved-section normals, picking, shadow casters and proxy/merged dynamic buffers would all need
  GPU-deformed equivalents. Kept the existing CPU path; CPU-side wins for this path belong to the
  coordinate-swizzle/affine-transform and build-loop items in the SIMD pass below. Revisit only if large
  non-worn flexible prims become common or GLES 3.1 compute/SSBO becomes the baseline (then evaluate a
  compute section path).

- [x] **SIMD + chunk-parallel texture mip/BC compression; add mobile GPU texture formats.** Done 2026-12-15.
  Impact **M** (texture-heavy region load/mobile bandwidth). Texture decode/mip/BC already run on worker slots, but each
  large texture's box-filter mip chain (`WorldTextureAssetService.BuildMipLevels`, `:1040-1090`), power-of-two
  downsample (`:978-1033`), and BC1/BC3 block encoder (`World/WorldTextureCompression.cs:76-330`) are scalar
  nested pixel/block loops. Vectorize the row/channel box filters and block endpoint/palette distance searches
  (portable 128-bit lanes), and allow splitting a large level's block rows across the existing decode slots
  when only one large asset is decoding (avoid oversubscription with the scheduler). On mobile, S3TC/BC is
  often unavailable while ETC2/EAC is guaranteed by GLES 3; evaluate an ETC2 (and ASTC where exposed) CPU
  compressor + upload path via `WorldTextureCompressionSupport` feature detection so mobile gets compressed
  VRAM/upload bandwidth, retaining RGBA fallback. Also evaluate whether GPU `glGenerateMipmap` is faster on
  some hardware versus the worker-built mip chain (currently intentionally avoids render-thread stalls).
  Measure `DecodeImageAllocatedBytes`/`DecodeMipAllocatedBytes`/`DecodeCompressAllocatedBytes`, texture settle
  timeline and GPU texture bytes.
  - Implemented: `WorldTextureCompressor` now vectorizes BC1 palette search (rows deinterleaved into four
    RGB `Vector128<int>` lanes) and BC3 alpha search (four alphas × eight `Vector128<short>` entries) with
    the same tie-breaking as the scalar path, bulk-copies 16-byte rows for interior blocks, and splits levels
    with >= 8,192 blocks into independent block rows via `WorldWorkBudget.RunIndexed`; scalar fallback stays
    for non-accelerated hosts and `CompressScalar` is the test reference. `WorldTextureAssetService` uses a
    vectorized 2x2 box filter for mip levels (`(sum + 2) >> 2`) and exact-2:1 `Downsample` (`sum >> 2`) with
    scalar general-ratio/edge fallbacks (`DownsampleRow`, `BuildMipLevelScalar`), row-splitting only when the
    output is >= 524,288 pixels (mip levels stay inline; fork/join cost outweighed small-level savings).
  - `WorldWorkBudget` gained non-blocking `TryAcquire` and `RunIndexed` (caller plus up to three helpers
    that only start on immediately free slots; runs inline when the budget is busy, so a decode job holding
    a slot cannot deadlock against queued waiters). `/status.loadTimeline` reports `textureMipLastMs` and
    `textureCompressLastMs` alongside the existing allocation counters.
  - Evaluated/deferred: mobile ETC2/EAC (GLES 3 baseline) and ASTC (extension) compression needs
    from-scratch encoders (no package additions), new format enums/GL internal formats/disk-cache validation
    and feature detection, and cannot be validated without a mobile GL host; RGBA fallback already uploads
    uncompressed when `BcAvailable` is false. Also note BC encoding currently runs unconditionally, including
    on non-S3TC hosts after GL init, so context-aware skipping belongs with the mobile format work (tracked
    as a follow-up below). GPU `glGenerateMipmap` was evaluated and not adopted: the worker-built 1024 px
    chain now takes ~2.5–3 ms off the render thread and must exist before BC compression anyway, whereas GL
    mip generation would stall the upload path and cannot feed the compressor.
  - Verification: new tests compare SIMD vs scalar byte-for-byte (`WorldTextureCompressionTests`: sizes
    1x1–64x64, flat/gradient blocks, 517x513 parallel path; `WorldTextureFilterTests`: mip/downsample
    including the parallel row-split path and odd/non-power-of-two cases; `WorldWorkBudgetTests`: `TryAcquire`,
    `RunIndexed` completeness/failure). Full suite **1,209 passed**; six-view fixture render regression
    **passed**. Release microbenchmark (1024x1024 RGBA, 8-core host, median of 10): mip chain 5.8–8.7 →
    **3.1–3.9 ms** SIMD (2.0–2.8 ms inline); BC1 (no alpha) 43–66 → **7.6–12.1 ms** SIMD+block rows (inline
    14.9–24.7 ms); BC3 (alpha ramp) 56–97 → **7.7–12.3 ms** (inline 20–35 ms); 2048²→1024² downsample
    20–38 → **1.6–2.8 ms** (inline 5.4–8.9 ms). Output bytes are identical; allocations are unchanged apart
    from the small per-split closure/lease array. Fixture textures are tiny synthetic images (13 KB
    compressed), so no live decode timing was observed; the new status timings cover real region loads.

- [x] **Mobile GPU texture formats: ETC2/EAC and ASTC (where exposed) + skip unused BC compression.** Impact
  **M (mobile)**. Deferred from the texture SIMD/parallel item (2026-12-15). GLES 3 guarantees ETC2/EAC and
  some devices expose ASTC, while S3TC/BC is often unavailable. Add format-aware compression (from-scratch
  encoders since no external packages are used, or confirm a package), extend `WorldTextureCompression`/
  `WorldCompressedTexture`/disk-cache validation and GL internal formats (`GL_COMPRESSED_RGB8_ETC2`,
  `GL_COMPRESSED_RGBA8_ETC2_EAC`, ASTC enums), feature-detect extensions in
  `WorldTextureCompressionSupport`, and retain RGBA fallback when none are available (existing fallback
  works). Also make BC compression context-aware so hosts without S3TC stop paying encode cost and holding
  BC payloads after GL init; validate on a mobile GL host once one exists.
  - Done (2026-12-15), skip-unused-BC part: audit of the decode → apply → upload path found BC chains are
    consumed for every scene texture on an S3TC host (terrain PBR swatches keep RGBA for the atlas but still
    upload BC; reduced-resolution uploads pick a lower BC level instead of the RGBA path; login-time textures
    are compressed speculatively and `WorldScene.ReleaseCompressedTexturePixels` drops their RGBA once BC is
    confirmed, so no deferred compress pass is needed). Sculpt maps (`WorldGeometryAssetService`) and UI
    images never go through this service. Real waste was (a) every texture on hosts without S3TC after GL
    init and (b) sub-block textures (1x1/2x1, BC3 2x2/4x1) whose 4x4 block is not smaller than their RGBA.
    `WorldTextureCompressionSupport.Decide` now skips both (the host verdict survives World-view deinit/loss,
    which only clear `BcAvailable`; before any context reports, compression stays speculative), warm
    disk-cache reads on a no-S3TC host drop the cached BC chain, and `WorldTextureAssetService` exposes
    `BcCompressions`, `BcCompressionSkipsNoBcHost`, `BcCompressionSkipsNotSmaller`,
    `BcCompressionSkipsInvalid` and `BcCompressionMillisecondsTotal` (`DecodeCompressLastMilliseconds` now
    only updates when an encode ran). Remaining small waste: own-wearable textures fetched for CPU
    compositing (`SecondLifeSelfWearableService`) share the cache entry with world faces and are compressed
    even when only the compositor reads them; a purpose flag would be needed to skip those.
  - Done (2026-12-15), ETC2 plumbing: the renderer now calls `WorldTextureCompressionSupport.Configure(Detect(
    extensions, renderer, isEs, major, compressedEntryPoint))`, which records `BcAvailable` (unchanged
    substring check), `Etc2Available` (GLES 3.0 core, `GL_OES_compressed_ETC2_RGB8_texture` or
    `GL_ARB_ES3_compatibility`) and `Etc2Preferred` (ETC2 expected hardware-native and no S3TC). Native means
    a non-ANGLE GLES driver, or ANGLE advertising `GL_ANGLE_compressed_texture_etc` on a non-D3D backend:
    ANGLE on D3D11 (the Windows default) and desktop GL drivers accept ETC2 only by decompressing it to RGBA
    at upload, which costs upload time and saves no VRAM, so they must keep BC/RGBA. GL enums
    `GlCompressedRgb8Etc2` (0x9274) and `GlCompressedRgba8Etc2Eac` (0x9278) are defined. Unit tests cover the
    detection matrix and the skip decision (`WorldTextureCompressionSupportTests`).
  - Remaining for ETC2: (1) a managed ETC2 RGB8 encoder (individual/differential modes are enough for a first
    cut; T/H/planar modes improve gradients) plus EAC alpha for `RGBA8_ETC2_EAC` (the BC3 alpha search ports
    almost directly: base + one of 16 eight-entry modifier tables × a 1–15 multiplier), with byte-exact decode tests against a
    reference decoder written in the test project; (2) `WorldTextureCompression.Etc2Rgb`/`Etc2RgbaEac`,
    format-aware `WorldTextureCompressor` dispatch keyed on `Etc2Preferred`, and a per-format
    `ShouldCompress` so a no-S3TC ETC2 host compresses ETC2 instead of skipping; (3) upload: map the format to
    the internal enums in `UploadCompressedTexture` and gate `NeedsTextureUpload`/apply-time RGBA release on
    "payload format is uploadable" rather than `BcAvailable`; (4) decoded disk cache: add the format byte to
    validation (or bump `LFTEX004`) so a BC entry is not served to an ETC2 host and vice versa; (5) ASTC
    (`GL_KHR_texture_compression_astc_ldr`) is a much larger encoder and should follow only if ETC2 quality is
    insufficient. Validate on a real mobile GLES host before enabling.
  - Done (2026-12-16), ETC2 items (1)–(4): `WorldEtc2Encoder` encodes ETC2 RGB8 blocks in the individual and
    differential modes. Both flips and both modes are tried around the sub-block means, with all eight tables
    searched exactly. Unclamped tables use the identity Q + 3m² ∓ 2mS, clamped tables use exact clamped
    candidates, and both are summed four pixels at a time with `Vector128`, with indices derived only for the
    winning table. Differential deltas are clamped so a block never overflows into T/H/planar. EAC alpha
    searches 16 tables × the multipliers spanning the block range × base ±1, sign-split per pixel; uniform
    blocks are exact. `WorldTextureCompression.Etc2Rgb`/`Etc2RgbaEac` (alpha block first, as
    RGBA8_ETC2_EAC requires) use the BC block sizes, so the size decision is shared.
    `WorldTextureCompressionFamily`, `PreferredFamily` (ETC2 when `Etc2Preferred`), `FamilyOf`, `CanUpload`,
    `GlInternalFormat`, `BlockBytes` and `ContextLost` replace the BC-only assumptions in the decode service,
    upload selection (`CanUploadCompressed`), the compressed upload's internal format, the scene's apply-time
    and post-init RGBA release, and the disk cache. Cached chains of the other family are dropped instead of
    uploaded (`CachedChainStillWanted`). Tests (`WorldEtc2EncoderTests`) use a reference decoder written from
    the spec that rejects T/H/planar blocks: 4000 random and gradient blocks (gradient PSNR > 30 dB), solid,
    two-tone, hand-built differential and EAC words, exact uniform alpha, cut-out alpha preserved across 0.5,
    and the compressor's block layout. Single-threaded 512² encode: ETC2 RGB 42 ms and RGBA 84 ms, against BC
    scalar 7 / 20 ms (decode workers split rows across helpers). Desktop hosts are unaffected (`Etc2Preferred`
    is false under ANGLE/D3D11). Still open: validation on a real GLES device; T/H/planar modes for
    gradients; ASTC.

- [x] **Parallelize/SIMD terrain and foliage generation; cache or template grass.** Done 2026-12-15.
  Impact **M/L**. `BuildTerrainPatch` (`SecondLifeSceneGeometry.cs:2987-3055`) samples five heights and normalizes per vertex
  in nested scalar loops with matrix-based coordinate conversions; patches are independent and cached, so
  generate dirty patches on workers/row batches and SIMD height sampling/normals. `WorldFoliageMeshBuilder`
  builds tree/grass blade matrices with several `Matrix4x4` ops and per-vertex inverse-transpose normals, and
  grass is explicitly excluded from the per-object static cache (`canCacheObject = worldObject.Shape !=
  WorldPrimitiveShape.Grass`, `SecondLifeSceneGeometry.cs:2348`) so it is re-tessellated every static build,
  including per-blade `sqrt(-2 ln u)` gaussians (`WorldFoliageMeshBuilder.cs:328`). Cache deterministic grass
  templates by LOD/object parameters (or generate on workers) and precompute matrix inverses; measure
  foliage/grass counts (`grassObjects`, `grassBlades`), static build phases and camera LOD rebuild cost. Also
  cache parent-chain world transforms (`WorldScene.TryGetRenderTransform`/`ResolveObjectTransform`) per
  snapshot version so parallel cell/overlay workers do not repeat chain multiplies.
  - Terrain: `BuildTerrainPatch` resolves the 3x3 patch neighbourhood once per patch
    (`TerrainPatchGrid3x3`/`TerrainPatchSampler`, dictionary fallback for out-of-range detail steps), writes
    directly into exact-size vertex/index arrays, and runs a `Vector128<float>` row path (four vertices at
    once for difference/normal-length/divide, render-space position and UV; scalar tail/non-accelerated/large
    rows fall back). The redundant post-rotation normal normalize was removed.
    `WorldTerrainGeometryCache.ResolveBatch` builds visible cache misses through `WorldWorkBudget.RunIndexed`
    (up to three helpers when at least eight patches miss) and stores them deterministically; the build loop
    appends resolved geometry in patch order with the same per-patch pick bounds.
  - Coordinate swaps: `SecondLifeCoordinates.ToRenderPosition`/`ToSecondLifePosition`/`ToRenderDirection`/
    `ToSecondLifeDirection` are direct axis swizzles instead of 4x4 transforms (used by terrain, foliage,
    particles and geometry builders); the matrix-conjugation helpers (`ToRenderSpaceTransform`/
    `CreateRenderSpaceRigidDelta`) remain in the SIMD-pass coordinate item below.
  - Foliage: `WorldFoliageMeshBuilder` computes inverse-transpose normal matrices once per branch
    cylinder/leaf cluster instead of per vertex (Cypress LOD0 drops from ~5,296 `Matrix4x4.Invert` calls to
    121), caches slice cos/sin/UV tables, hoists per-branch translation/base rotation, and drops the
    redundant normalize in `AddVertex`. Grass blade placement (Box-Muller gaussian, lean, width/height) is
    cached per object as a deterministic 32-blade template (bounded 1024 entries, thread-safe; LOD prefix
    reuses the same sequence), and each grass object resolves a 3x3 terrain neighbourhood for bilinear
    height sampling instead of doing eight dictionary lookups per blade. Grass is now included in the static
    object cache with a `GrassTerrainRevision` key, and cells containing grass fold `scene.TerrainRevision`
    into their cache serial so terrain edits invalidate both the cell and the grass fragment (also fixing
    stale grass cells after terrain updates).
  - Transforms: `WorldSnapshotIndex` attaches a `ConditionalWeakTable` `TransformCache` to each shared
    snapshot local-id dictionary; `ResolveObjectTransform` reuses memoized parent-chain rigid transforms
    across parallel workers (exact same composition association as the direct recursion, cycle fallback).
    `WorldScene.TryGetRenderTransform`/`TryGetRigidRenderTransform` cache per-object rigid chains per
    objects/transform version. `/status.meshBuilds` adds `grassTemplates`, `grassTemplateHits`,
    `grassTemplateMisses`.
  - Verification: new `WorldTerrainFoliageOptimizationTests` cover exact terrain patch equality against a
    dictionary-sampling reference at detail steps 1/2/4 (including negative patches and mismatched/fallback
    neighbour sizes), `ResolveBatch` vs sequential `Append` with hit/miss/cache-byte parity, coordinate
    swizzles, grass bilinear heights across neighbouring patches, template repeat/prefix determinism, grass
    fragment reuse from the cell object cache and terrain-update invalidation, and snapshot transform cache
    parity with direct resolution. Full suite **1,220 passed**; six-view fixture render regression
    **passed**; `-Foliage` fixture loaded 1 grass object / 4 blades with template counters and terrain
    cache misses/hits. Release microbenchmark (tiered JIT disabled, 16x16 patch region at detail 1):
    dictionary sampling 8.9 ms → sampler+SIMD **5.6 ms** serial and **~2.0–2.7 ms** with `ResolveBatch` on
    free budget slots (~7.9 ms when the budget is busy); Cypress LOD0 0.43 ms and 256 grass objects × 32
    blades 1.98 ms with cached templates/sampler.

- [x] **Evaluate GPU picking / offload CPU-skinned picking.** Impact **L/M** (after CPU skinning fusion).
  **Evaluated 2026-12-15 — GPU ID picking not adopted; CPU path made ray-local instead.** After the CPU
  skinning item below, avatar overlay picks skin only the batches whose render culling sphere the ray
  reaches (`WorldSkinPalette.ResolveAlongRay`), so a pick no longer scales with the crowd. Live Ahern
  (17 avatars, 3 full + 3 impostor tiers, 157k remote overlay indices, Debug build): `/pick` sweeps report
  `skinResolveLastMs` **~0.2 ms** for rays that miss avatar spheres and **4–7 ms** for rays straight through
  the crowd centre, versus a whole-overlay skin + LOH clone on every pick before (Release microbenchmark:
  ~18 ms + 21 MB per 200k vertices). A GPU ID pass would add a render pass plus a synchronous
  `glReadPixels` stall per hover/click — the costly part on mobile GL drivers — for less than what the
  CPU path now costs, and it would still need CPU work for surface ST/UV and transparency-mask results.
  Revisit only if live hover profiles show ray-local skinning above ~2 ms in Release (then: per-avatar
  bone-space AABBs before skinning, or skin only triangles whose bind-pose bounds survive the ray).
  Picking/selection currently switches to CPU paths: `WorldSkinPalette.Resolve` clones and skins the whole
  overlay for pick tests (`WorldAvatarSkinning.cs:312-347`, `WorldViewport.cs:19644`), and
  `WorldSelectionGeometry` extracts packed cell vertices with per-vertex transforms/inverse-transpose. Once
  the CPU fixes land, evaluate a GPU ID/depth picking pass (render low-res object/triangle IDs or a small
  pick region and read back once on click/hover) or GPU transform-feedback caching for skinned vertices,
  weighed against mobile GL readback stalls; otherwise use a BVH/spatial index CPU side. Measure pick latency
  and frame impact only on hover/pick-heavy paths.

- [x] **Offload non-GL render-thread preparation and buffer uploads where safe.** Impact **M/L**.
  **Evaluated and partly done 2026-12-15** with live Ahern stage data (Debug, 17 avatars, `resetPerformance`
  window).
  Stage averages:

  | Stage | ms |
  |---|---|
  | Scene | 16.7 (submit 10.6, setup 3.5, cull 0.56) |
  | Particles | 2.7 |
  | HUD | 2.2 |
  | Shadow | 1.5 |
  | Mesh upload | 1.3 |
  | Texture upload | 0.55 |

  What that showed:
  - **Packing is already off the render thread.** Static/avatar/remote/dynamic `PrepareMesh`/
    `PrepareStaticBuild` run inside the `WorldWorkBudget` build tasks; only the tiny HUD mesh (608 vertices,
    at most 4 Hz) packs on the render thread.
  - **Upload** is the driver's `BufferData` copy. A PBO/`MapBufferRange` path would need new GL bindings for
    about 1.3 ms Debug spread across frames. Not done; tracked as a follow-up below.
  - **Done:** the HUD stage's real cost was name tags. `DrawNameTags` walked the whole avatar forest (every
    worn prim) under the scene lock every frame. It now captures only the avatar roots per frame (the new
    `WorldScene.CaptureAvatarRoots`, so positions stay fresh). The forest used for head-attachment heights is
    re-captured at most every 100 ms or when the skin layout changes, while head heights are still resolved
    per frame from the live palette.
    - Live: HUD stage **1.70–1.77 → 0.75–0.84 ms**; tags alone **1.42 → 0.70 ms**.
    - Screenshot check: self and remote tags correctly placed.
    - New test: root capture matches the forest's avatars and returns current records.
  - Culling was handled under the frustum item (0.71 → 0.39 ms).
  - Particle `Update` + capture could overlap the opaque pass on a worker (Release about 0.4 ms). Left as a
    follow-up because `MoveEmitter`/`SyncEmitters` ordering would need a frame fence.
- [ ] **Follow-up: worker-filled dynamic uploads (PBO / `MapBufferRange`) and overlapped particle capture.**
  Impact **L/M** (mobile). Add feature-guarded `MapBufferRange`/`UnmapBuffer` bindings and double-buffered
  VBOs for the flexible/overlay meshes. Run particle `Update`/`CaptureBatches` on a worker between frame
  start and the particle stage, behind a fence for `MoveEmitter`/`SyncEmitters`. Measure `MeshUploadMilliseconds`
  and `ParticleMilliseconds` on a mobile-class GPU first; desktop drivers already copy `BufferData`
  asynchronously.
  Original notes: GL calls
  must stay on the render thread (~596 `OpenGlApi` sites in `WorldViewport.cs` across partials), and live
  frame samples show scene CPU render ~6–10 ms with draw/submit the largest CPU stage. Parallelize
  GPU-independent preparation: per-frame batch draw centers/model transforms, sort keys, uniform/material
  blocks, shadow-cascade matrices, and color/alpha mode staging on worker threads or cache immutable
  per-revision blocks; avoid redoing matrix/state checks per batch/pass (some already cached). For dynamic
  uploads (flexible/overlay/particle/HUD), evaluate worker-filled double-buffered VBO/PBO uploads so buffer
  packing/transfer leaves the render thread; `OpenGlApi` has no map/PBO bindings today (`BufferData`/
  `BufferSubData` only), so add them feature-guarded and measure `stagesAverage` scene setup/submit/draw and
  `meshUploadMilliseconds`/`textureUploadMilliseconds`. Keep this below geometry/particle/animation since GL
  submission itself remains serialized.

## Performance audit: SIMD / vector-math pass (2026-12-14)

Audit only — no fixes in this pass. The client has **no explicit SIMD intrinsics** (`System.Runtime.Intrinsics`,
`Vector128/256`, `Vector<T>`, `TensorPrimitives`, `AdvSimd`/`Sse`/`Avx`); all CPU vector math goes through
`System.Numerics` (`Vector2/3/4`, `Matrix4x4`, `Quaternion`), and the shader/GPU path does the implicit parallel
math. The items below are places where vector math is either used inefficiently (extra `Matrix4x4` work, full
transforms for axis swaps, per-vertex inversions/sqrts, large struct copies) or is still scalar when a 60 FPS
frame budget (16.67 ms) makes it worth batching with SIMD portably (`Vector<T>` / `Vector128<float>` = ARM64 NEON
and x64 SSE, with guarded paths if needed). Rough priority: **H** = measurable steady-frame or rebuild cost,
**M** = noticeable on heavy content/mobile, **L** = clean up after the H/M items.

- [x] **Coordinate conversions use full `Matrix4x4` transforms for fixed axis swaps.** Impact **H**.
  **Done 2026-12-15.** `ToRenderSpaceTransform` is now the exact signed element permutation of
  `C⁻¹·T·C` (σ = (0,2,1,3), s = (+,+,−,+)), no multiplies, bit-identical to the matrix form (200 random
  matrices). `CreateRenderSpaceRigidDelta` composes `inverse(from)·to` from quaternions
  (`conj(qFrom)` then `qTo`, translation `to − rotate(from)`) and conjugates it the same way, with no
  `Matrix4x4.Invert`; it has no production callers today but stays tested against the matrix reference. The
  reference matrices are kept as `internal ToRenderMatrix`/`ToSecondLifeMatrix` for the tests. Full suite
  **1,225 passed**; six-view fixture render regression **passed**.
  `SecondLifeCoordinates.ToRenderPosition`/`ToSecondLifePosition`/`ToRenderDirection`/`ToSecondLifeDirection`
  (`LibFopSLop.Avalonia/World/SecondLifeSceneGeometry.cs:333-378`) call `Vector3.Transform`/`TransformNormal`
  with a static matrix for what is just `(x, z, -y)` (and its inverse); there are ~74/44/40/9 call sites
  respectively, including per-vertex loops (`WorldAvatarOverlayBuilder.AddBody`, `WorldVolumeMeshBuilder`,
  `WorldParticles.CaptureBatches`, `WorldSkinPaletteState.Advance`) and per-particle capture. Replace with
  direct component swizzles. **Partial (2026-12-15):** the four axis-swap conversion methods are now direct
  swizzles (done with the terrain/foliage item; tests in `WorldTerrainFoliageOptimizationTests`); remaining
  work is the `ToRenderSpaceTransform`/`CreateRenderSpaceRigidDelta` conjugation below.
  `ToRenderSpaceTransform` (`:348`) and `CreateRenderSpaceRigidDelta` (`:357`) also
  do `s_toSecondLife * transform * s_toRender` (two full 4x4 multiplies; the latter even calls
  `Matrix4x4.Invert(s_toRender)` instead of using the cached inverse) on every object/prim/model-batch cache
  miss (`WorldVolumeMeshBuilder.cs:318`, `WorldViewport.cs:5753`); conjugate rows/columns directly or keep
  transforms in render space. Verify with static/flexible/overlay build timing and render regression.

- [x] **Skeleton animation builds full 4x4 matrices for every joint on every tick.** Impact **H**.
  **Done 2026-12-15 (main costs); quaternion pose storage split into a follow-up below.**
  `SecondLifeSkeletonBone.RestRotation` caches `CreateRotation(RotationDegrees)`, so un-animated joints no longer
  build three axis-angle matrices with sin/cos per tick. `WorldMatrices` uses
  `SecondLifeSkeleton.ComposeScaleRotationTranslation`, which scales the rotation rows and adds the translation row
  instead of two general 4x4 multiplies; it is equal to the product form for any matrix (tested with rotations and
  arbitrary matrices). Release microbenchmark, default 159-joint skeleton: **13.3 → 6.1 µs per pose**. The
  `LocalRotations * WorldRotations[parent]` product was left alone: `Matrix4x4.Multiply` is already SIMD
  (`Vector128`) in .NET, and a scalar 3x3 product would not beat it. `WorldSkinPalette.WriteSlots` caches the
  last avatar's pose/body palette across consecutive slots (two dictionary lookups per rigged slot before; same
  fallback order kept). `SecondLifeConstraintSolver.TrySolve` keeps its chain scratch (positions, velocities,
  world rotations/positions) in `stackalloc` spans and refills a per-state `OverrideBuffer`, valid until the next
  successful solve on that state, instead of five allocations per constraint per tick. New
  `SecondLifeSkeletonPoseOptimizationTests`; full suite **1,229 passed** (repeated runs). One full-suite run hit an
  intermittent failure in `BuildPoseDefaultIntoRepeatedCallsDoNotAllocate` (passes in isolation and in 9 other full
  runs; nothing on that path allocates after this change); watch it.
  Original notes: `SecondLifeSkeleton.PopulatePose` (`LibFopSLop.Avalonia/Character/SecondLifeSkeleton.cs:227-278`) does, per
  joint per animation tick (159 joints × active avatars at 30 Hz):
  - `CreateRotation(bone.RotationDegrees)` builds three axis-angle `Matrix4x4`s and multiplies them for every
    un-animated rest joint (`:255`, `:281-287`) — cache the rest rotation matrix per bone instead of rebuilding
    it every tick.
  - `pose.WorldRotations[index] = pose.LocalRotations[index] * pose.WorldRotations[parentIndex]` is a full 4x4
    multiply (`:272`); `WorldPositions` uses `Vector3.Transform` against the full 4x4 world rotation (`:271`).
  - `pose.WorldMatrices[index] = CreateScale(LocalScales) * WorldRotations * CreateTranslation(WorldPositions)`
    is two more full 4x4 multiplies per joint (`:275-277`); compose the affine matrix directly from the
    rotation rows, scale and translation instead.
  Also compare `WorldAvatarRoot.CreateMatrix` (`WorldAvatarSkinning.cs:69-72`), `WorldRigidPose`/`WorldScene`
  transform chains (`WorldScene.cs:843-859`, `:1013-1025`) and `WorldSkinPalette.WriteSlots`
  (`WorldAvatarSkinning.cs:244-265`): the latter runs at 30 Hz per rigged slot and computes
  `InverseBind * pose.WorldMatrices[bone]` with a full 4x4 multiply plus dictionary lookups; cache composed
  matrices per `(attachment, bone)` or use an affine 3x4 multiply/vectorized stores. Pose stores rotations
  only as `Matrix4x4`, so `SecondLifeConstraintSolver` converts them back with
  `Quaternion.CreateFromRotationMatrix` repeatedly and allocates scratch arrays per solve
  (`SecondLifeConstraintSolver.cs:217-343`); keep quaternion rotations/pooled scratch. Measure
  `animationAvatarMs`/`animationTickMs` and CPU frame time before/after.

- [x] **Follow-up: store pose rotations as quaternions alongside (or instead of) `Matrix4x4`.** Impact **L/M**.
  **Closed 2026-12-15: not worth it.** Counting the conversions, constraint solves only run for animations
  carrying IK constraint blocks. Head/eye motion does about five `CreateFromRotationMatrix` per avatar per
  tick: around 2,500/s for 17 avatars at 30 Hz, about 50 µs/s in total. A parallel quaternion array filled in
  `PopulatePose` would add 159 quaternion compositions per pose to save those few conversions, a net loss.
  `WorldAvatarRoot.CreateMatrix` now uses `ComposeScaleRotationTranslation` (one call per avatar per tick); a
  new test shows it is bit-identical to the old scale·rotation·translation product. The `WorldScene` rigid
  chains already go through the cached transform path from the earlier rigid-cache work.
  Original notes: The constraint solver, eye/head motion and `MainViewModel.RenderWorld` still convert world/local rotation
  matrices back with `Quaternion.CreateFromRotationMatrix` (several per joint per solve). A `Quaternion`
  world/local array on `SecondLifeSkeletonPose`, filled in `PopulatePose`, would remove those conversions; measure
  `animationAvatarMs` first. `WorldAvatarRoot.CreateMatrix` and the `WorldScene` rigid chains could use the same
  direct rotation/translation composition as `ComposeScaleRotationTranslation`.

- [x] **Geometry build/baking loops do full transforms, per-vertex sqrt/normalize and 108-byte struct copies.**
  Impact **H**. **Done 2026-12-15** (measured first; the note's premise was partly stale).
  `SecondLifeCoordinates.ToRenderPosition`/`ToRenderDirection` were already plain axis swaps, and the
  remaining per-vertex `Vector3.Transform`s in `WorldVolumeMeshBuilder` place each template vertex by its
  object transform. That work is inherent, and `Vector3.Transform` is already vectorised. A Release benchmark
  (2,000 mixed prims, 719k vertices) showed where the time actually went:
  - **Static cells:** per-object packing (`CreateStaticObjectGeometry`) took about 75 ms of summed worker
    time, the run/bounds loop about 22 ms, and tessellation itself only about 23 ms.
  - **Direct (dynamic) path:** 45 ms.
  Changes:
  - `AppendCachedTemplate` grows the list once (`CollectionsMarshal.SetCount`) and writes in place.
    Template indices are rebased with a `Vector<uint>` add (`WorldVolumeMeshBuilder.OffsetIndices`/
    `AppendOffsetIndices`, shared with `AssembleStaticCell`).
  - `SetObjectId`/`SetMaterialSlot`/the new `SetModelObjectId`, `BakeLegacyTextureTransformVertices` and
    `ApplyPlanarMapping` write through `CollectionsMarshal.AsSpan` refs instead of copying each vertex out of
    and back into the list. `ApplyPlanarMapping` also lost its LINQ `Any` enumerator.
  - The fragment run loop reads vertices by `ref readonly` instead of copying 108 bytes per triangle.
  - Fragment packed buffers and the cell's packed/tags/indices arrays are allocated uninitialised, since
    every element is written.
  - Overlay `AddBody`/`AddAttachment` accumulate a squared radius with one `sqrt`, and update attachment,
    proxy and HUD vertices in place.
  - The packer changes are described under the `WorldVertexPacker` item below.
  Results:
  - Direct build: **45 → 33–36 ms**.
  - Pack: **75 → 41–49 ms**; runs: **22 → 7–12 ms** (summed worker time).
  - Whole parallel static-cell build: 42 → 31–37 ms in most runs. It is noisy: summed `cellPack` swings
    57–188 ms between identical runs, which points at allocation/GC contention across workers. That is
    tracked as a follow-up.
  Full suite **1,237 passed**; six-view fixture regression passed twice.
- [ ] **Follow-up: per-object static fragment arrays contend across build workers.** Impact **M**. Each fragment
  allocates packed bytes (44 B/vertex), face slots, raw indices and a runs list. These are retained in the
  object cache, so they cannot simply be pooled. With parallel cell builds, summed pack time varies about 3×
  between identical runs. Options:
  - pack straight into one per-cell arena, with fragments referencing slices;
  - reuse a retired fragment's arrays when the vertex/index counts match (avatars already do this);
  - batch small prims into a shared slab.
  Measure with `LastCellPackMilliseconds` across repeated builds and with gen0/gen1 counts.
  Original notes: `WorldAvatarOverlayBuilder.AddBody` (`WorldAvatarOverlayBuilder.cs:648-704`) calls
  `ToRenderPosition`/`ToRenderDirection` (matrix transforms), `Vector3.Normalize` on every normal, and
  `position.Length()` (sqrt) for the bounding radius on every vertex (`:676`); `AddAttachment` computes
  `avatarLocal.Length()` per vertex (`:902`) and copies the whole 108-byte `WorldVertex` with `with`
  (`:903`). `WorldVolumeMeshBuilder` has ~26 `Vector3.Transform` sites in tessellation/normal/bbox loops
  (`:218-242`, `:326-330`, `:543-553`, `:1272-1330`, `:1538-1567`), plus coordinate matrix transforms and
  normalizes per vertex; `WorldFoliageMeshBuilder` and `SecondLifeSceneGeometry` do the same per leaf/prim/vertex
  (`:1736`, `:3948`, `:4087`). Use direct axis swaps, affine/3x3 transform helpers, squared-radius accumulators
  with one sqrt, skip redundant normalizes where input normals are already unit, and replace per-vertex `with`
  copies (especially `ObjectId`/`MaterialSlot` assignment) with ref writes or per-range metadata. `WorldVertex`
  itself is 108 bytes AoS (`SecondLifeSceneGeometry.cs:16-33`), which limits cache/SIMD effectiveness; a
  SoA/compact scratch layout for build loops is the enabler for 4–8-vertex SIMD batches. Verify with
  `meshBuilds.lastFlexibleMs`/`lastStaticMs`/overlay build timing and `last*AllocBytes`.

- [x] **Per-vertex matrix inversion for normals in foliage and selection.** Impact **M**.
  **Done 2026-12-15.** Foliage was finished with the terrain/foliage item (inverse-transpose once per
  cylinder/leaf cluster, cached slice tables). `WorldSelectionGeometry`'s builder now keeps a one-entry
  cache of (model object id → model matrix, inverse-transpose, invertible flag), so the `modelTransform`
  delegate and `Matrix4x4.Invert` run once per contiguous object run instead of once per vertex. A new test
  checks positions/normals for rotated, non-uniformly scaled objects and that the delegate ran at most twice
  for two objects across nine vertices. The `AddEllipsoid` sin/cos note stays as low priority (impostor
  baking has not shown it). Full suite **1,226 passed**.
  `WorldFoliageMeshBuilder.TransformNormal` (`WorldFoliageMeshBuilder.cs:287-295`) calls
  `Matrix4x4.Invert(matrix)` + `Matrix4x4.Transpose` + normalize for every leaf/grass vertex, and builds
  several `Matrix4x4` chains per branch/leaf (`:52-55`, `:102-104`, `:124`); precompute inverse-transpose
  once per matrix, use a 3x3/affine normal transform for rigid+scale cases, and hoist per-tree matrices.
  `WorldSelectionGeometry.TransformNormal` (`WorldSelectionGeometry.cs:778-784`) has the same per-vertex
  invert+transpose pattern for moving/model batches; pass precomputed inverse-transpose per matrix. Also
  `WorldAvatarMeshBuilder.AddEllipsoid` calls `Invert` once per part (fine) but uses sin/cos per latitude/
  longitude vertex; lower priority unless impostor baking shows up. Verify with foliage fixture/build and
  selection timing.

- [x] **CPU skinning for picking blends four full `Matrix4x4`s per vertex and clones the whole overlay.**
  Impact **M**. **Done 2026-12-15.** `WorldSkinPalette.SkinVertexFast` blends each influence's three
  palette columns as `Vector4`s (12 floats instead of a 16-float matrix + `Read` copy) and applies the
  blended affine with dot products; parity with the `SkinVertex` reference is tested (random palettes,
  out-of-range joints, zero weights). Picks go through `WorldSkinPalette.ResolveAlongRay`: only batches
  whose culling sphere (presented root + `BoundingRadius`, the same sphere the renderer culls with) the
  ray reaches are skinned and kept, with compacted indices/rebased batches, so stale vertices are never
  referenced. Scratch arrays (vertex buffer, generation-stamped dedupe) live on the viewport's
  `SkinPaletteBinding` and are reused, and the result is cached per (overlay, new
  `WorldSkinPaletteState.Version`, ray), so the hover path's second ray and the diagnostics surface+hull
  picks reuse it. The full `Resolve` also takes optional scratch and uses the fast kernel. Release
  microbenchmark (200k vertices, whole overlay): **18 ms + 21 MB → ~11 ms + 0 B**; live numbers under
  the GPU picking item above. In the picker, model-space batches now compute `IsIdentity` once per batch
  and pass the matrix by `in` instead of comparing 16 floats three times per triangle. Ray-into-model-space
  was **not** adopted: Möller–Trumbore's absolute determinant epsilon would change which triangles of scaled
  models are accepted. `/pick.pickStats` gained `skinResolveHits`/`skinResolveMisses`/`skinResolveLastMs`.
  Full suite **1,224 passed**; live Ahern pick sweep hit self and remote avatars, with surface and hull
  picks agreeing.
  Original notes: `WorldSkinPalette.Resolve` (`WorldAvatarSkinning.cs:312-347`) clones the complete vertex array
  and allocates a `new bool[vertices.Length]` on each pick resolve (`WorldViewport.cs:19644`); `SkinVertex`
  (`:350-381`) accumulates four full 16-float matrices (`Accumulate` `:383-391`), scales the matrix, does full
  4x4 position/normal transforms and coordinate matrix transforms, then normalizes. Blend each influence
  directly into the position/normal (`sum w_i * (M_i * p)`) or precompute `root * inverseBind` per palette
  slot; skin only the picked triangle/surface or cache resolved overlays by palette revision instead of
  resolving everything. In the picker, model-space moving batches transform three vertices per triangle with
  `Vector3.Transform` (`WorldMeshPicker.cs:475-477`, `:777-781`); invert the model matrix once per batch and
  transform the ray into model space instead. Lower priority than steady-frame items, but noticeable on
  hover/pick-heavy workloads.

- [x] **Particle simulation and billboard capture are scalar, class- and branch-heavy.** Impact **H/M**.
  **Done 2026-12-15 (measured; scoped down).** A Release benchmark (40 emitters, 4 textures, 3,200 live
  particles, wind + colour/scale interpolation) put `Update` at only **0.08 ms**, so the SoA simulation
  rewrite was not worth reworking the ribbon parent/child links. Capture was the cost: its per-batch sort
  used a capturing lambda that read `draws[i].DistanceSquared` through the `List` indexer, copying the
  144-byte `ParticleDraw` twice per comparison and allocating a closure and delegate every frame.
  Changes:
  - Capture sorts negated distances with the indices as items (primitive-key `Span.Sort`, reused key
    scratch).
  - Draws are read through `CollectionsMarshal.AsSpan` and passed by `in` to the
    billboard/instance/beam/ribbon writers.
  - Collection remembers the last batch key's group, since consecutive particles share an emitter.
  - Expired particles go to a bounded pool and are fully reinitialised by `Particle.Reset`. A new test
    proves a recycled follow-source particle carries no stale `PositionOffset`; it fails without the
    reset.
  Results:
  - Capture **0.57 → 0.43 ms**; instanced capture **0.50 → 0.36 ms**.
  - Allocation **6.7 KB → 0.66 KB per frame** (the rest is the batch records).
  The remaining capture time is per-particle `ParticleDraw` construction plus billboard axes (about
  130 ns per particle). SIMD/SoA is still an option if crowded particle scenes show it live. Full suite
  **1,238 passed**.
  Original notes: `WorldParticles.cs` holds `List<Particle>` of mutable `Particle` classes (`:1051`), does
  `_emitters.TryGetValue` per particle per update (`AdvanceParticle`, `:887+`), per-flag wind/target/physics
  branches, and `CaptureBatches` (`:441-600`) builds `ParticleDraw` records, sorts indices with a delegate
  per batch, calls `ToRenderPosition` (matrix transform) per particle (`:464`), and normalizes/crosses per
  billboard (`AddBillboard`, `:604-660`). Measured particle capture is ~1–2 ms/frame in live Ahern
  (`collect` ~0.36, `vertex` ~0.98, `submit` ~0.16 ms). Convert the particle pool to SoA arrays
  (positions/velocities/colors/ages/flags), hoist emitter/region-wind lookups, remove branches from the hot
  interpolation, and batch update/vertex expansion with portable `Vector<float>`/`Vector128<float>`; compare
  `frameLoop.particle*Ms` and `CaptureTimings`.

- [ ] **GPU skinning shader does many vertex texture fetches per vertex — measure on mobile before changing.**
  Impact **M (GPU/latency)**. `SkinningShaderSource` (`WorldViewport.cs:7583-7638`) fetches three RGBA32F
  palette texels per nonzero influence (up to four influences) plus three for the root: worst case **15
  vertex texture fetches** and a four-iteration loop per vertex, repeated in shadow and main passes. This is
  parallel GPU math (not an explicit intrinsic misuse), but vertex texture fetch latency/bandwidth is more
  expensive on mobile tile GPUs. Keep as a measured item: compare GPU stage timings on target hardware, and
  only if vertex-bound consider a fast path for one-influence rigid/body vertices, palette packing/UBO
  alternatives, or reducing duplicate root/influence fetches.

- [x] **`WorldVertexPacker` packs the 44-byte GPU vertex format scalar per component.** Impact **M**.
  **Done 2026-12-15.** `Write` now builds an explicit-layout 44-byte `PackedVertex` and stores it with one
  bounds check and one `Unsafe.WriteUnaligned`. It now also writes the 4-byte pad (bytes 40–43), so callers
  can use the new `AllocatePacked` (an uninitialised array).
  - Fast paths: +0 UVs skip the software float→half conversion (−0 still converts, keeping its sign), and
    opaque-white colour packs to `0xFFFFFFFF`.
  - Big-endian hosts keep the byte-wise writer (`WriteBytewise`, now internal).
  - `PrepareMesh` reads vertices by `in` and stores the four skin floats as one `Vector4`.
  - A test proves byte-for-byte parity with the byte-wise reference over random, NaN/Inf, ±0 and
    out-of-half-range values, using garbage-prefilled buffers.
  - Single-threaded Release: **21.5 → 10–11 ns per vertex**.
  The SoA/SIMD multi-vertex pack is still gated on the layout item below. Float→half conversion is the
  remaining per-vertex cost (UV1 is non-zero on baked faces).
  Original notes: `WorldVertexPacker.Write` (`WorldVertexPacker.cs:24-45`) performs 12 `BinaryPrimitives`/half/round writes
  per vertex with slice bounds per call; called for every object fragment in `CreateStaticObjectGeometry`
  (`SecondLifeSceneGeometry.cs:3122`) and for fallback static/upload paths (`WorldViewport.cs:13757`,
  `:13807`). Use direct unaligned/span writes, hoist normalization/rounding, and pack 4–8 vertices at once
  with SIMD once the build layout is SoA/blocked (the 44-byte output stride is only an issue for the final
  scatter). Unpack/read paths (`ReadPosition`/`ReadNormal`/`ReadTextureCoordinate`) are also scalar and used
  by selection/picking; consider a shared packed-vertex read helper if those paths grow. Verify with
  `LastCellPackMilliseconds`/`lastStaticMs` and static build allocation.

- [x] **Texture alpha scan is a strided scalar byte loop.** Impact **M/L**. **Done 2026-12-15.** The new
  `World/WorldPixelAlpha` reads RGBA8 as little-endian `uint`s, where alpha is the top byte:
  - `HasAlphaBelow` is an unsigned `pixel < t << 24` test with `Vector.LessThanAny`;
  - the byte `FillAlpha` is a mask-and-or; the float `FillAlpha` writes each pixel's `Vector4.W`;
  - big-endian hosts keep a scalar loop.
  It replaced five loops:
  - the decoded-texture scan (`TextureImageService`, < 254);
  - the composed-avatar texture scan (`MainViewModel.RenderWorld`, < 255);
  - the terrain PBR atlas base-colour scan (< 255);
  - the two wearable-compositor alpha fills (clear alpha / IMG_INVISIBLE).
  Tests show parity with the strided loops for every lone low-alpha position, odd tails and thresholds
  0/1/254/255, and that fills touch only alpha bytes. Release: an opaque 2048² buffer scans in
  **1.0 ms vs 2.0 ms**; it is memory-bound at that size, and cache-resident textures gain more. Full suite
  **1,249 passed**.
  Original notes: `TextureImageService.CopyToDecodedTexture` (`Services/TextureImageService.cs:207-217`) scans every fourth
  byte of up to multi-megapixel RGBA buffers checking `< 254`; `MainViewModel.RenderWorld.cs:2561` has the
  same alpha pattern for composed avatar textures. Use a portable SIMD scan over 4-byte pixels
  (`Vector128<uint>`/`Vector<T>` masking the alpha lane and comparing `>= 254`, with ARM NEON/x64 fallback) or
  an optimized mask/lookup; `Marshal.Copy`/Skia copies are already bulk paths. Verify with decode timing and
  texture settle timeline.

- [x] **Frustum/culling and per-frame transform lookups are scalar/small-object overhead.** Impact **L/M**.
  **Done 2026-12-15.** The plane math was never the cost: about 1.6 µs per batch in Debug is pointer-chasing
  through `WorldDrawBatch`/`WorldSurfaceMaterial` objects.
  - The scene scan (`DrawOpaque`) now keeps a contiguous `BatchCullEntry[]` per batch list, held in a
    `ConditionalWeakTable` so entries die with their mesh or cell. Each entry holds sort centre, radius,
    skin root, model id and water/exclusion flags. Rejected batches are decided from it without
    dereferencing the batch or material, and only the list's reference slot is read.
  - A slot whose batch was replaced (e.g. the auto-alpha refresh swaps in a `with` copy) is rebuilt on
    reference mismatch. Lists that are neither arrays nor `List<T>` keep the old path.
  - `WorldFrustum` holds its six planes as inline `Vector4` fields: one `Vector4.Dot` per plane and no
    per-frame plane array. The NaN semantics are kept by writing the test as "not below".
  Live Ahern (Debug, same view, about 427 visible batches): `sceneCullMs` median **0.71 → 0.39 ms**, p90
  about **1.0 → 0.6 ms**.
  A new `WorldFrustumTests` checks parity with the per-plane reference over 16,000 random sphere/view
  cases, plus degenerate and non-finite inputs. Full suite and six-view regression passed.
  Not done (no profile evidence yet): caching world transforms in `WorldScene`
  (`TryGetRenderTransform`/`ResolveObjectTransform` parent-chain walks).
  Original notes: `WorldFrustum.IntersectsSphere` (`World/WorldFrustum.cs:35-59`) loops six `WorldFrustumPlane` records with
  scalar dot products per culled batch (live `sceneCullMilliseconds` ~0.25–0.56 ms over ~1,000 batches/frame);
  `FromViewProjection` allocates a plane array each call. Store planes as `Vector4` and test 4/8 lanes with
  `Vector128<float>`/`Vector<T>` (or batch sphere/box tests), and cache the frustum per view. Also cache
  per-frame batch draw centers/model transforms (`WorldViewport.cs:5712-5760`) instead of dictionary lookups
  per pass; consider caching world transforms in `WorldScene` (`TryGetRenderTransform`/`ResolveObjectTransform`
  currently walk parent chains per object/build). Lower priority than geometry/animation/particles until
  profiler shows culling/transform lookup share growing.

- [ ] **Add a SIMD-ready data/layout pass before hand-vectorizing.** Impact **enabler**. Most hot loops are
  AoS record structs (`WorldVertex` 108 B, `Particle` class, `WorldParticleVertex`) with per-item branches, so
  JIT auto-vectorization is limited and portable SIMD gains would be small. Introduce SoA scratch spans for
  positions/normals/colors/ages in geometry/particle/animation loops, prefer `Vector4`/`Vector128<float>` or
  `Vector<T>` with `IsSupported` guards for mobile ARM64 (NEON is baseline) and x64 fallback, keep 128-bit
  lanes as the common denominator (do not require AVX2/AVX-512), and measure each item against the 16.67 ms
  frame budget plus static/flexible/overlay build timings and render-regression captures.

## Performance: shared snapshot lookups and proxy-merge buffer reuse (2026-12-14)

- [x] **Snapshot lookup dictionaries shared per object array.** `WorldSnapshotIndex` kept one
  `ObjectsByLocalId`/`TerrainByCoordinate` dictionary per worker thread, so a `Task.Run` build landing
  on another thread rebuilt a 15k-entry dictionary. It also built a full `ObjectsById` dictionary on
  every static/dynamic build that resolved a particle target. All three now publish an immutable
  dictionary keyed by the snapshot's cached object/terrain array reference, shared read-only across
  concurrent builds; particle-target lookups skip the by-id index when the target id is empty.
  Test: `SnapshotsReuseObjectAndTerrainArraysUntilTheirCollectionsChange` asserts sharing.
- [x] **Avatar proxy builder pools lists and reuses output arrays; merged dynamic buffers recycled.**
  When proxies were present, `WorldAvatarProxyBuilder.Build` grew fresh `List<WorldVertex>`/`List<uint>`
  lists and copied them with `ToArray` every flexible rebuild, and `MergeDynamicMeshes` allocated fresh
  combined arrays because the primary build's retired buffer (the previous merged mesh) never matched
  its own length. Proxy build lists now come from a bounded shared pool, proxy output arrays reuse
  exact-length buffers, and the viewport tracks primary, proxy and merged buffers separately in
  `FlexibleMeshBuildResult` so all three recycle across builds. Fixture `-Avatars 16` (4 proxies + the
  flexible crowd attachment): **15 builds / 3 s allocated 171 KB total (~11.6 KB/build, lastMs 3 ms)**,
  down from **23,019 KB total (~1.47 MB/build)**. Full suite 1,165 passed; six-view render regression
  passed.

## Performance: settling-time flexible deferral and avatar scratch reuse (2026-12-14)

- [x] **Flexible mesh rebuilds deferred while the settling cover hides the world.** Every arriving
  static object bumped the scene revision, and `QueueFlexibleMeshBuild` treated any revision change as
  a structure change, rebuilding the growing dynamic mesh dozens of times behind the settling cover.
  Live Ahern startup before: ~50 flexible builds over ~25 s allocating ~150 MB (individual builds up to
  7.8 MB while topology grew). The queue now skips rebuilds while `IsSettling` is true after the first
  build of the current scene generation (a generation change still builds so the old region's mesh is
  replaced). Fresh live startup after: **1 flexible build (112 KB) during settling**, then the final
  build at reveal; working set at reveal fell from ~4.7–5.3 GB to ~3.3–4.2 GB. Steady state is ~9
  builds/s at ~0.19–0.6 MB each with render ~6.4–10 ms at 60 FPS.
- [x] **Remote avatar overlay revision map captured only on change.** `QueueRemoteAvatarMeshBuild`
  called `CaptureAvatarRevisions()` (dictionary copy under the scene lock) every rendered frame before
  the cheap version/LOD checks; it now captures the map only when the geometry version actually moved
  and avoids the copy entirely when the scene is unchanged. Per-frame renderer allocation settled at
  **6–9 KB/frame** (was 12–20+ KB).
- [x] **Overlay scratch builds pooled across worker threads; fragment arrays reuse grown capacity.**
  The overlay builder's thread-static scratch `OverlayBuild` kept a full overlay-sized vertex/index
  list alive on every thread-pool thread that ran a startup rebuild; it is now rented from a shared
  `ConcurrentBag<OverlayBuild>` and released (references dropped, capacities kept) after each build, so
  only concurrently running builds hold scratch buffers. `AvatarFragment` / `AvatarFragmentGroup` now
  track used counts against grown arrays (`GrowthSize`, 1.5× growth after the exact first allocation),
  so an appearance change whose attachment topology differs slightly reuses the existing multi-MB
  fragment arrays instead of allocating a fresh near-full copy for every streaming update, and stale
  group slots are cleared so `CachedBytes` reports true retained capacity. Remaining startup burst:
  the first build of a ~1M-vertex scripted outfit still allocates ~103 MB and takes ~420–815 ms once
  during settling; keeping the fragment cached makes later rebuilds free until the avatar exits range.

## Performance: skin palette binding cache and volume scratch pooling (2026-12-14)

- [x] **Skinned draw state cached across batches.** `SetSkinUniforms` rebound the palette
  texture on unit 15, re-set the sampler uniform and re-sent `uSkinPaletteSize`, `uSkinBase` and
  `uSkinRoot` on every skinned batch (~140 avatar-overlay batches per frame). Texture-unit
  bindings are shared context state, so the palette handle is now tracked in
  `_boundMaterialTextureHandles[15]` (updated/invalidated by `UploadSkinPalette` and
  `InvalidateMaterialTextureBindings`); palette size is sent only when rows change, and base/root
  only when the slot range/root changes. `SkinLocations.Load` resets those caches per program, and
  the direct `Enabled=0` writes in the HUD/scene epilogue now update `EnabledValue`.
- [x] **Volume builder profile/path lists pooled per thread.** `BuildProfile`/`BuildPath` (including
  the flexible simulation path) allocated a fresh `ProfilePoints`/`PathPoints` list and backing
  array for every dynamic prim (119 calls per flexible rebuild). Both now rent thread-static
  reusable lists (profile's fraction uses the requested point count, not `Capacity`/`Count`) so the
  lists/backing arrays are reused across builds.
- [x] **Baked legacy texture-transform materials cached per source record.** `BakeLegacyTextureTransform`
  cloned the large `WorldSurfaceMaterial` record for every face on every rebuild. All baked variants
  (identity and non-identity transforms alike) now come from a `ConditionalWeakTable` keyed by the
  unbaked source material; already-baked materials are skipped, UV1 still receives the surface
  coordinate for picking, and non-identity transforms still bake vertex UVs as before. Live Ahern
  flexible build allocation dropped further to **~0.37 MB/build** (from ~0.62 MB) with `lastMs` ~13 ms.
- [x] **Flexible path simulation writes into a stack span.** `WorldFlexibleSimulator.Simulate`
  returned a fresh `WorldFlexiblePathPoint[]` and `CreatePath` allocated a `Section[9]` (plus a
  source clone on resolution increase) for every simulated prim. `Simulate` now fills a caller
  stackalloc span and `RemapSections` only clones when source/destination alias; the flexible path
  builder consumes the span directly.
- [x] **Position grids use pooled flat buffers; cap UV scratch on stack.** Replaced the per-prim
  rectangular `Vector3[,]` outer/inner grids in swept prim and sculpt tessellation with a pooled
  flat `PositionGrid` (`ArrayPool<Vector3>`), and `AddPathCap` UV arrays use stackalloc up to 64
  profile points. Swept normals already write flat stack spans. Live Ahern flexible allocation fell
  to **~0.176 MB/build** (`lastFlexibleMs` ~18 ms; +36 builds / 4 s = 1.6 MB/s). The same sample
  caught scripted peers settling shortly after load: 8 remote fragments rebuilt (+12 builds) for
  ~113 MB allocation and frame hitches before settling back to p50 16.76 ms — that startup/settle
  burst remains the next major target.
- [x] **Snapshot object/terrain arrays cached by collection version.** `CreateSnapshotLocked`
  rebuilt `_objects.Values.ToArray()` (~120 KB LOH for 15k objects) and `_terrain.Values.ToArray()`
  whenever any base-key component moved (texture revision, avatar geometry version, water/wind,
  etc.), even though the object and terrain collections were unchanged. `_objectsVersion` now
  increments at every object collection/record mutation and `SnapshotObjectsLocked` /
  `SnapshotTerrainLocked` reuse the immutable arrays until their own version/revision changes,
  matching the existing texture-map snapshot cache. Test:
  `SnapshotsReuseObjectAndTerrainArraysUntilTheirCollectionsChange`.
  Live steady Ahern: flexible builds ~0.22 MB/build, total allocation ~7.4 MB/s (texture/object
  update traffic still moves `_objectsVersion` often), p50 16.67 ms / avg 16.85 ms; full suite
  1,165 passed; six-view render regression passed.
- [x] **Swept-volume side normals write into stack spans.** `BuildSideNormalGrids`/`ComputeSideNormals`
  allocated a jagged array of `Vector3[,]` grids plus local/accumulated/normal grids for every swept
  prim (119 flexible prims per dynamic rebuild). `FillSideNormals`/`ComputeSideNormalsColumns` now
  write flat row-wide normal buffers into stackalloc spans (heap fallback above 1024 vectors), read
  positions directly without the local copy, and index by column offset for flat-profile side faces.
  Live Ahern flexible build allocation fell further to **~0.22 MB/build** (`lastFlexibleMs` ~13 ms;
  `+34` builds in 4 s = ~1.8 MB/s), total steady allocation ~7.8 MB/s; frame p50 16.67 ms / avg
  16.84 ms. Full suite 1,164 passed; six-view render regression passed.
- [x] **Stale avatar fragment arrays recycled on rebuild.** A loaded avatar whose revision/LOD
  changed rebuilt its whole cached fragment into fresh vertex/skin/slot/group-index arrays (a heavy
  176k-vertex outfit allocated ~25–35 MB per rebuild). `AvatarFragmentCache.TakeReusable` now removes
  the invalidated fragment for a loaded avatar and `CaptureFragment` overwrites its arrays in place
  when topology counts still match; clouded avatars keep their cached bind-pose fragment untouched
  for when the cloud clears. Latest live diagnosis confirmed the scripted heavy peers were clouded
  with 0 fragment rebuilds in 12 s once settled; the saved allocation applies whenever an outfit
  peer does change materials or morph geometry.
- [x] **Blend/depth-mask state cached across scene batches.** `DrawBatch` issued `Enable/Disable(Blend)`,
  `BlendFunc` and `DepthMask` on every batch even though runs of opaque/transparent batches share
  identical state. The viewport now tracks blend enable/depth mask/blend function through
  `SetBlendEnabled`/`SetDepthMask`/`SetSceneBlendFunc`, invalidated at the start of each
  `DrawSceneBatches`, before transparent drawing after water-copy/mask passes, and in `DrawHud`.
  Live Ahern after these: `flex +34 / 4 s` at ~0.37 MB/build (`lastFlexibleMs` ~19 ms), remote builds
  2 in 4 s totaling 122 KB with 0 fragments rebuilt, total allocation ~8.3 MB/s; frame p50 16.66 ms /
  avg 16.75 ms, average render 5.58 ms (scene 3.44 ms: setup 0.79 / submit 2.33 / draw 3.12 / cull
  0.34; particles 0.84 ms; HUD 0.62 ms; mesh upload 0.35 ms). Full suite 1,164 passed; six-view
  render regression passed.
  Full suite 1,164 passed; render regression passes all six views. Live Ahern sample after these:
  flexible build allocation ~0.74 MB/build with `lastFlexibleMs` ~12 ms (down from ~0.78 MB / ~19 ms);
  frame p50 16.67 ms / avg 16.83 ms, average render **5.32 ms**, stages scene 3.14 ms, particles
  0.83 ms, HUD 0.61 ms, mesh upload 0.37 ms; scene breakdown setup 0.52 ms / submit 1.53 ms / draw
  2.05 ms / cull 0.25 ms.

## Performance: avatar overlay revision stability and hidden-body morphs (2026-12-14)

- [x] **Metadata-only avatar/attachment updates keep cached fragments.** Any non-motion update to
  an avatar or worn attachment bumped the avatar geometry revision, so flags/click-action/hover
  metadata updates invalidated a peer's whole bind-pose fragment and forced a fresh 100+ MB
  overlay build. `IsAvatarOverlayGeometryUpdate` now compares only fields the overlay fragment
  consumes (geometry, materials by content, parameters, scale/avatar proportions, particles,
  attachment placement, flexible/rigid state); other updates advance only the snapshot revision,
  and a cloud/body visibility flip advances the global overlay version without touching the
  per-avatar revision. Test: `AvatarMetadataUpdateKeepsTheCachedFragmentRevision`.
- [x] **Hidden classic bodies skip blink/hand-pose morph rebuilds.** When a loaded skin-bearing mesh
  body at ATTACH_AVATAR_CENTER (40) hides the classic body, the blink/`Hands_*` morph geometry is
  not rendered, yet each blink still rebuilt the body and invalidated the peer's entire overlay
  (the 97k-vertex mesh-body peer spiked ~20–40 MB per blink). `AvatarShowsClassicBody` mirrors the
  overlay's visibility rule and disables those geometry rebuilds for hidden classic bodies.
- [x] **Combined cloud-toggle fragment reuse covered by test.** Added
  `CloudToggleReusesTheCachedBindPoseAvatarFragment`, exercising `CaptureAvatarOverlay` + fragment
  cache across cloud→loaded toggles (first build 1 fragment built; cloud build emits the cloud
  emitter with no fragment; restored build reuses the cached fragment).
  Full suite 1,164 passed; render regression passes all six views. Live Ahern steady after load:
  remote overlay builds 2/s allocating **159 KB total** (0 fragments rebuilt), flexible builds
  ~0.78 MB each, total steady allocation ~11 MB/s (down from ~54–74 MB/s before the flexible and
  avatar overlay rounds); frame p50 16.72 ms / avg 17.46 ms. Startup still has a burst of heavy
  fragment rebuilds while the scripted outfit peers settle their materials/cloud state.

## Performance: flexible dynamic-mesh build allocations (2026-12-14)

- [x] **Used-face material slot compaction.** Every flexible/worn prim object carries up to 45
  face-material entries, but only a handful of faces emit vertices. The dynamic build materialized
  all 5,400 slots per rebuild (resolving alpha and creating `MaterialSlot` objects), then
  `BakeLegacyTextureTransform` copied and re-baked every face material again (~2 MB). Dynamic builds
  now leave the base slot index untouched during tessellation, scan the emitted vertices for the
  used faces, materialize only those compacted slots, remap vertex `MaterialSlot` values, and bake
  only the compacted range. Live Ahern: 5,400 → 653 slots.
- [x] **Auto-detect-alpha material cache.** `WorldSurfaceMaterial.ResolveTextureAlpha` allocated a
  fresh `with { AlphaMode = Blend }` record per face per build; it now caches the blend variant per
  source material in a `ConditionalWeakTable` (weak keys let replaced materials collect).
- [x] **Canonicalization dictionary sized to use.** `CanonicalizeMaterialSlots` pre-sized a
  `Dictionary<BatchKey, int>` to `slots.Count` even though most slots collapse onto a handful of
  distinct materials; it now grows organically.
- [x] **Flexible output arrays reused.** `WorldMeshBuilder.Build` accepts retired `WorldVertex[]` /
  `uint[]` output arrays and `WorldViewport` retires the previous flexible mesh's arrays at upload;
  when topology lengths match the next dynamic build copies straight into them instead of allocating
  ~0.9 MB per rebuild. Test:
  `DynamicBuildReusesRetiredVertexAndIndexArraysWhenTopologyMatches`.
  Flexible build allocation dropped from ~9.4 MB/build (measured with 119 flexible prims + animesh)
  to ~1.6 MB before output reuse and to **~0.78 MB/build** after reuse (`lastFlexibleMs` ~49 → ~19 ms,
  30 builds / 4 s steady); total suite 1,162 passed and the six-view render regression passes.
  Remaining in that build is ~0.37 MB of temporary tessellation arrays in
  `WorldVolumeMeshBuilder.Add` (119 calls); next target. Remote heavy-outfit builds still spike
  ~100 MB when a scripted 176k-vertex peer clears/recrosses its loading cloud during a sample; the
  next cloud-toggle investigation should confirm the `WorldScene` revision-stability path is reached
  in that live sequence.

## Performance: avatar morph LOD and cloud-toggle fragment stability (2026-12-14)

- [x] **Blink/hand-pose body-geometry rebuilds distance-gated.** Eye blinks and `Hands_*` hand poses
  are small morphs baked into the body mesh, so every blink/fade step synchronously rebuilt and
  re-tessellated the whole body (`TryBuildAvatarGeometry`) and invalidated the avatar's overlay
  fragment; in the Ahern crowd this produced ~2–8 geometry revisions/s and drove remote overlay
  rebuilds and fragment rebuilds around 3/s. Remote peers beyond 16 m now keep their last built
  morph geometry (the self avatar always updates); blink/blend timers keep running so moving into
  range snaps to the current weights and closing the blink later rebuilds the open eyes.
- [x] **Cloud/body visibility toggles keep cached avatar fragments.** `WorldScene` treated an
  `AppearanceLoaded`-only update like any avatar edit and bumped that avatar's fragment revision,
  so a heavily dressed peer that clouded while waiting for new baked textures and then cleared
  re-tessellated a 176k-vertex outfit (~60–100 MB allocation, ~200 ms) every toggle. Those updates
  now advance only the global `AvatarGeometryVersion` (so the overlay rebuilds the cloud/body
  choice) while keeping the per-avatar revision stable; the retained bind-pose fragment is reused
  when the cloud clears. The comparison also ignores transform/motion fields (a cloud refresh can be
  queued from a tick-start forest snapshot that predates a terse motion update) and equal-content
  face-material lists. Test:
  `AppearanceCloudToggleAdvancesOverlayVersionWithoutInvalidatingTheAvatarFragment`.
- [x] **Material-only avatar updates skip body re-tessellation.** `ApplyAvatarAppearance` rebuilt
  body geometry whenever `materialsChanged` was true even though `SecondLifeAvatarGeometryOptions`
  only depends on which body faces carry renderable textures, not which texture ids/colours they
  use. The cached geometry options record is now compared directly and the body mesh is rebuilt
  only when parameters or options change (or no cached geometry exists); baked-texture swaps still
  update the scene avatar's `FaceMaterials` and rebuild the overlay's material groups. Full suite
  1,161 passed; standard render regression passes all six views. Final live Ahern sample: 55 FPS,
  p50 16.66 ms / avg 16.87 ms, avg render 7.27 ms (scene 4.77, particles 0.97, HUD 0.60), remote
  overlay builds only 4 in 12 s with ~1 MB each and 0 fragments rebuilt; geometry revisions slowed to
  ~1/s. Next allocation target observed in the same sample: flexible dynamic-mesh builds run ~8 Hz,
  allocating ~6.7 MB per build (~54 MB/s) for only 7,480 vertices / 3,232 triangles / 5 batches
  (`lastFlexibleMs` 24 ms) — the largest remaining steady allocation source.

## Performance: avatar overlay buffers, capture and emitter fragments (2026-12-14)

- [x] **Retired overlay output arrays reused.** `WorldAvatarOverlayBuilder.Build` now accepts an optional
  `WorldAvatarOverlayBuffers` from the previous uploaded mesh (vertices, skinning, indices, skin-layout
  roots/fallbacks/slots); when the new topology has the same counts the build fills those exact-length
  arrays and leaves them in place for the next upload instead of allocating fresh multi-megabyte arrays.
  `WorldViewport` captures the retired arrays when swapping `_activeAvatarMesh`/`_activeRemoteAvatarMesh`
  and passes them into the next self/remote build. Test: `RetiredOverlayBuffersAreReusedWhenTopologyIsUnchanged`.
- [x] **Avatar overlay capture skips attachment transform maps.** `WorldScene.CaptureAvatarOverlay` shares the
  cached static snapshot and copies only `AvatarAttachmentSkins` plus published poses/lock for the self and
  remote overlay builders; the builders never read `AvatarAttachmentTransforms`/`LocalTransforms`. Test:
  `AvatarOverlayCaptureSharesTheStaticBaseAndSkipsAttachmentTransformMaps`.
- [x] **Cached fragments replay worn particle emitters.** Avatars with a particle attachment were never cached
  (`Emitters.Count` mismatch), so a 363-attachment visitor with one emitter rebuilt 176k vertices (~20 MB of
  output + fragment arrays) every overlay build. `AvatarFragment` now stores its emitters root-relative and
  `AppendFragment` replays them at the current avatar root/rotation and rebuilds `EmitterRoots`, while the
  bind-pose geometry fragment stays cached. Test: `CachedAvatarFragmentReplaysWornParticleEmittersAtTheCurrentRoot`.
- [x] **Overlay pre-sizing estimate bounded.** Pre-sizing walked every avatar (including far/proxied/clouded
  peers and raw source attachment position counts) and could reserve up to 2.5M vertices per thread-static
  `OverlayBuild`; with worker-thread rotation this retained hundreds of MB per thread and produced
  100–250 MB build spikes. The estimate now only counts emitted avatars and caps at 262,144 vertices
  (indices 1,048,576), letting list growth handle genuinely huge crowds. Full suite 1,160 passed; standard
  render regression passes all six views. Final live Ahern check: settled frame p50 16.68 ms / avg 17.75 ms,
  average render 9.1 ms (scene 3.9, particles 0.81, HUD 0.52, mesh upload 0.44, texture upload 0.28),
  working set back to 3.9 GB after the cap; remote overlay rebuilds still run ~3/s in the spawn crowd when
  blink/hand-pose body-geometry updates invalidate avatar fragments (next target: distance-gate those
  morph rebuilds or update morphs without replacing whole body geometry).

## Performance: animation pose publish slimming and tick scratch (2026-12-14)

- [x] **Reusable full pose buffers + matrix-only published poses.** Every animation tick used
  `BuildPoseDefault` to allocate six bone-sized arrays (~42 KB) per avatar even though the renderer,
  overlay builder and HUD builder only read `WorldMatrices` from the published `WorldAvatarSkinFrame.Poses` /
  `WorldSceneSnapshot.AvatarPoses` copy. The tick now builds into a reusable full `AvatarPoseBuffers.Primary`
  (a lazy alternate is allocated only when constraints/point-at/look-at rebuild the pose), copies only
  `WorldMatrices` into a fresh `SecondLifeSkeletonPose.CreatePublished` matrix-only pose for the
  renderer/overlay/HUD, and keeps the full pose in `_avatarSkeletonPoses` for the UI-thread `/skeleton`
  diagnostics. Skipped (strided/proxy) avatars keep their previous published copy. Test:
  `PublishedPoseCopiesOnlyWorldMatrices`. Live Ahern tick (14 avatars): pose allocation 593 KB → 132 KB/tick,
  total animation tick allocation 986 KB → 521 KB/tick; the remaining shares are sample arrays ~130 KB,
  attachment local-transform dictionary ~186 KB and physics ~32 KB.
- [x] **No per-avatar constraint collections when no constraints run.** `ApplyAvatarConstraints` allocated a
  `List` + `HashSet` before checking whether any playing animation has constraints, then allocated
  `pending.ToArray()` on every flush; it now reuses two fields, clears them per call and passes
  `CollectionsMarshal.AsSpan(pending)` straight to `TryBuildPoseWithRotations`. Look-at overrides use a
  stackalloc tuple span, and `TryBuildPoseWithRotations` uses an empty positions array when no blended sample
  exists (PositionFor treats empty as null).
- [x] **Sample joint-index cache.** `SecondLifeAnimation.GetJointPrioritiesCached` now also stores each
  joint's skeleton index alongside the cached priority table, and `Sample` uses the cached indices instead of
  running `skeleton.IndexOf(joint.JointName)` for every joint of every playing animation at 30 Hz.
- [x] **Streaming static-build gate arms on 0.5 s builds.** The deferral threshold for expensive static
  rebuilds while static revisions are still advancing dropped from 1.0 s to 0.5 s, covering the 0.6-0.8 s
  builds a 15k-object Ahern load performs during streaming. Live settled after load: 16.7 ms p50 / 17.4 ms
  avg, scene 5.5 ms, particles 1.3 ms, HUD 0.77 ms, 47 MB/s total allocation (14 avatars).
- [x] **Animation sample buffers pooled.** `SecondLifeAnimation.SampleInto` and `BlendInto` write the
  sampled rotations/positions and the blended result into caller-owned arrays instead of allocating two
  bone-sized arrays per animation sample and two more per multi-animation blend. The tick rents temp sample
  buffers from a reusable per-tick pool and blends into a per-avatar output buffer kept in
  `_avatarBlendedSamples`; writes and `GetAvatarAnimationSample` (diagnostics `/pose`) are synchronized on
  `_avatarSampleLock`, and diagnostics receives an immutable copy. Animesh palette sampling uses the same
  temp pool plus a reused blended scratch sample. Test: `SampleIntoAndBlendIntoReuseArraysWithTheSameResults`
  (bit-identical per-bone rotations/positions versus `Sample`/`Blend`, including stale destination entries).
  Live Ahern (14 avatars): `animationSamplesAllocatedBytes` 130 KB → **256 bytes/tick**; total animation tick
  ~521 KB → ~456 KB/tick (pose copy ~191 KB, attachment local-transform dictionary ~186 KB, physics ~42 KB,
  animesh palette arrays ~23 KB when due).
- [x] **Avatar local-transform dictionary reused through a frame lock handshake.**
  `AdvanceAvatarAnimations` allocated a fresh `Dictionary<Guid, Matrix4x4>` sized to the ~1.7k-entry
  avatar forest every tick (~186 KB/tick, LOH-pressure) because `WorldAvatarSkinFrame.AttachmentTransforms`
  is consumed by the render thread. It now alternates two reusable buffers and publishes the non-published
  one; `WorldScene.AvatarSkinFrameLock` makes the renderer's frame capture + palette advance/renderer emitter
  update atomic against the publish, while the tick's build (including `ResolveAttachmentChildren`) runs
  outside the lock on the unpublished buffer. GL palette uploads stay outside the lock. Test:
  `AttachReusesThePaletteBufferAcrossLayouts` covers the related palette buffer reuse; live Ahern
  `animationPrepAllocatedBytes` 185,728 → **7,944 bytes/tick**. Animation tick total now ~206 KB/tick
  settled (14 avatars; pose copy ~126 KB) / ~280 KB during load (15 avatars; pose ~191 KB), with
  `animationSamplesAllocatedBytes` ~160 bytes.
- [x] **HUD rebuild avoids unchanged meshes and attachment-transform copies.**
  `WorldViewport.UpdateHudMesh` rebuilt and re-uploaded the self HUD mesh whenever the global scene/avatar/
  texture revisions moved, even though peers' geometry churn does not change the HUD; live polling showed
  periodic 342 KB HUD rebuild allocations. It now computes a HUD subtree signature (object references,
  transforms/materials/geometry references, skinned pose/skin inputs) from the captured HUD snapshot and
  skips the builder/upload when unchanged. `WorldScene.CaptureHud` no longer filters/copies the full
  1.3k-entry attachment transform and local-transform maps (the HUD builder only uses object transforms
  plus `AvatarAttachmentSkins`/`AvatarPoses` for skinned HUDs), removing ~230 KB per rebuild. Live polling
  after: no large HUD-mesh allocation frames in the settled loop (only small signature/capture work);
  render regression hud view unchanged.
- [x] **Skin palette fallback buffer reuse.** `WorldSkinPaletteState.Attach` allocated a fresh fallback
  palette float array (~16–160 KB depending on root+slot count, often LOH) plus root positions and LINQ
  temporaries every time a remote overlay rebuilt/re-uploaded; live polling showed 115–166 KB allocated in
  remote-avatar upload frames. `WorldSkinPalette.WriteFallbackPalette` now fills the existing buffer and
  `Attach` reuses `_data`/`_rootPositions` and removes stale presenters without `HashSet`/`ToArray`
  allocations. Test: `AttachReusesThePaletteBufferAcrossLayouts`.
- [x] **Mesh-upload allocation split narrowed; active texture-id set and per-mesh texture sets reused.**
  Added `frameLoop.streamingUploadAllocatedBytesLastFrame`, `skinPaletteAllocatedBytesLastFrame` and
  `alphaModeAllocatedBytesLastFrame` alongside the existing upload splits. Live settled sampling showed
  `AdvanceSkinPalettes`/`RefreshActiveBatchAlphaModes` are ~56/0 bytes and the remaining per-upload spikes
  (self 25 KB, remote 33 KB, flexible 22.6 KB, static 33 KB) were `ActiveTextureIds()` building a fresh
  union `HashSet<Guid>` of all active textures on every mesh upload. `ActiveTextureIds` now alternates two
  reusable union HashSets (the scene only holds the published one under its `_gate`, so the other is safe to
  clear after a swap) and `CollectTextureIds(mesh, previousSet)` clears/refills the per-mesh set in place.
  Render regression passes; no per-frame mesh-upload allocation remains in steady non-upload frames.
- [x] **Dynamic flexible-build snapshot stops copying all attachment transforms.**
  `QueueFlexibleMeshBuild` called `scene.Capture(includeAttachmentState: hasAnimatedWorn)`, which rebuilt a
  full snapshot every flexible cadence (~6 Hz) copying the ~1.3k-entry world and local attachment transform
  maps (~250 KB) plus base collections whenever the scene key moved. `WorldScene.CaptureDynamicBuild`
  shares the cached static base snapshot and builds a filtered local-transform map containing only worn
  dynamic (flexible/glTF) and animesh attachments the flexible builder can read; missing entries still fall
  back through `WorldAttachmentHierarchy.ResolveAvatarLocalTransform`. Test:
  `DynamicBuildSnapshotCopiesOnlyWornDynamicAttachmentTransforms`.
- [x] **Faster login object stream while the settling cover is up.** `SlSessionService` coalesces object
  updates on a 40 ms timer and stops each flush at 8 ms to keep input responsive, but an Ahern login
  queues ~9k updates at once and spent ~70 s streaming the region in. `ObjectFlushBudgetMilliseconds` is
  now raised to 24 ms while `MainViewModel.IsWorldSettling` is true (and at least 16 ms whenever more than
  2048 updates are pending), still leaving time in each 40 ms tick for UI/render work. Live Ahern after:
  region settled **30.7 s** after world select (previously ~70 s), `objectFlushBudgetHits` 635 → 188,
  `deferredObjectUpdates` 5.6M → 1.17M; settled p50 frame interval 16.67 ms, average render 6.46 ms
  (p95 9.5 ms), scene 4.23 ms, particles 1.18 ms, HUD 0.68 ms, animation tick ~181 KB/tick
  (pose copy 130 KB, physics 32 KB, prep 7.9 KB, attachment 8.6 KB, samples 192 B).
- [x] **Published matrix-only poses reuse two buffers under the skin-frame lock, and pose overrides apply
  in place.** `AvatarPoseBuffers.NextPublishedPose` alternates two matrix-only pose buffers per avatar;
  the tick copies `WorldMatrices` under `WorldScene.AvatarSkinFrameLock`; renderer palette advance, overlay
  builder fallback and HUD builder/signature read under that lock via
  `WorldSceneSnapshot.AvatarPoseLock`. `TryBuildPoseWithRotations` composes constraint/point-at/look-at
  overrides in place on the per-avatar sample under `_avatarSampleLock`. Live check: settled p50 16.67 ms,
  average render 5.98 ms (scene 3.88 ms, particles 0.60 ms, HUD 0.52 ms); animation tick ~106–122 KB/tick
  (physics 26–32 KB, prep 7.9 KB, attachment 4–9 KB, publish 2.2 KB, samples ~160 B; ~62–73 KB remains in
  the pose section from constraint/look-at rebuild state, not the published pose copy).
- [x] **No-blend override samples reuse a per-avatar scratch.** `AvatarPoseBuffers.RentOverrideSample`
  clears/reuses a rotation-only sample for look-at/point-at/constraint rebuilds when no animation blend
  exists (all mutations under `_avatarSampleLock`).
- [x] **Pose evaluation allocates zero bytes per call.**
  `BuildPoseDefaultInto` was still allocating 5,824 bytes per call (and `DecodeDefaultWeightsInto` the
  same via physics) because `foreach` over `IReadOnlyList<T>` driver/bone-delta collections allocated an
  enumerator object per driver/parameter. `SecondLifeAvatarDefinition` now exposes concrete internal
  arrays/dictionary for the per-tick loops, and `ApplyDrivers`/`BuildSkeletonOffsets`/
  `FillVisualParameterWeights` use indexed loops over them. Re-measured `BuildPoseDefaultInto`: **5,824 → 0
  bytes/call**; test `BuildPoseDefaultIntoRepeatedCallsDoNotAllocate`. Live Ahern (12 avatars):
  `animationTickAllocatedBytes` **~120–170 KB → 32,760 bytes/tick** (prep 7.9 KB, publish 13.3 KB incl.
  animesh 11.1 KB when due, attachment 8.6 KB, pose 2.2 KB, samples 192 B, physics 48 B); animation tick
  11 ms during load, 3 ms settled.
- [x] **Snapshot texture map shared until textures change.** `WorldScene.CreateSnapshotLocked`
  copied the full ~3k-entry texture dictionary (~150 KB, LOH) whenever the snapshot base key moved for
  object/avatar/terrain revisions, even though no texture arrived or left. `SnapshotTexturesLocked`
  caches the dictionary keyed by `_textureRevision` and snapshots share it; texture applies/forgets still
  force a fresh copy. Test `SnapshotsReuseTheTextureDictionaryUntilTexturesChange`.
- [x] **Closed 2026-12-15 (deliberately not pooled).** `_animeshPalettes` is published as an immutable
  snapshot. Background mesh builds keep the reference for their whole run, which can outlast the 66 ms
  between 15 Hz updates. Double-buffering would mutate a dictionary or arrays a build may be enumerating
  (corruption risk, torn poses) to save about 0.5 MB/s of gen0 garbage. Revisit only if gen0 frequency shows
  up on mobile; a safe version needs reference-counted leases on the published palette set.
  Original note: animesh `UpdateAnimeshPalettes` still allocates a new palette dictionary and
  `WorldMeshSkinPalette.Build` arrays each update (15 Hz, ~23–39 KB measured with a few animated meshes);
  double-buffer the dictionary/palette arrays the same way as avatar skin frames.

## Performance: JPEG2000 fast decode and duplicate texture-apply dedup (2026-12-14)

- [x] **JPEG2000 decode uses CoreJ2K's fast path at every reduction level.**
  `TextureImageService.DecodeJpeg2000`/`DecodeJpeg2000Prefix` called the legacy
  `J2kImage.FromBytes(...).As<SKBitmap>()` path whenever a resolution level was requested, which is
  every normal world texture because `SelectReductionLevel` returns the codestream's decomposition
  count for full resolution too. That path materializes the full-size `int[]` sample buffer on top
  of the backend bitmap (~4× per-sample peak memory). They now pass `res` in a `ParameterList` to
  `J2kImage.DecodeToImage<SKBitmap>(byte[], ParameterList)` and skip the `MemoryStream` allocation
  as well. A local benchmark against CoreJ2K 2.4.2 confirmed bit-identical pixels to the legacy
  decoder (the res parameter matches `J2KDecoderConfiguration.ResolutionLevel`): 512² full
  9.86 → 5.73 MB allocated, 1024² full 38.6 → 22.0 MB, 1024² capped at 512 21.8 → 18.6 MB. Prefix
  decodes keep strict failure behavior (invalid/incomplete headers throw and the caller returns null).
- [x] **`CopyToDecodedTexture` reads the fast decoder's bitmap directly.** `DecodeToImage` returns
  tightly packed Rgba8888/Unpremul bitmaps, so the RGBA `byte[]` is filled straight from
  `SKBitmap.GetPixels()` with `Marshal.Copy` (`GC.AllocateUninitializedArray`), eliminating the
  converted `SKBitmap` (another 4 MB at 1024²) and the second `SKBitmap.Bytes` copy. A different
  color/alpha layout still falls back to the converted-bitmap path.
- [x] **Duplicate texture arrivals no longer bump `TextureRevision`.** Prioritized
  `WorldTextureAssetService.GetAsync` calls return a fresh `texture with { Retain = true }` record
  for the same decoded payload, and `ApplyTextureCore` stores a stripped copy after releasing CPU
  pixels for BC compression; re-applying either was treated as new content, incrementing
  `TextureRevision`/`_releasedTexturePixels` and scheduling a static rebuild for no change. Live
  Ahern startup showed `textureRevisionChanges` 11,265 against 2,263 decodes and 6,284
  `texturesReleased` against 1,439 scene textures, with remote/static builds thrashing during
  streaming. `IsSameTextureVersion` recognizes shared BC payloads (including a stripped resident
  entry versus the original asset) and service copies, touches LRU/retain without bumping revision
  or releasing again. Live startup after: `textureRevisionChanges` ≈ decode count (1,537 vs 1,523,
  then 3,115 vs 3,099), `texturesReleased` ≈ decoded textures (3,087), and the settled scene stays
  at 16.7 ms p50 / 17.8 ms avg (60 Hz) with zero hitches in a 500-frame window. Test:
  `ReapplyingTheSameTextureCopyDoesNotBumpTextureRevisionOrReleaseAgain`.

## Performance: combined sliced LOD/texture-demand scan (2026-12-14)

- [x] **One object walk does both mesh-LOD and texture demand.** `AdvanceRenderObjectLodScan` previously
  walked the scene twice (`objects.Count * 2` steps), and `AddObjectTextureDemand` resolved each object's
  world position independently from the mesh-LOD phase. `ResolveTextureDemandPosition` now runs once per
  step and feeds both `SelectRenderMeshLod` (optional precomputed position) and the demand priority.
- [x] **Skip empty texture slots before drawn-radius lookups.** `AddObjectTextureDemand` evaluated
  `FacePriority(Guid.Empty)` for all six texture slots of every face before `AddTextureDemand` dropped the
  empty id, so ~15k objects × faces paid six guaranteed-miss dictionary lookups every pass; each slot now
  checks `Guid.Empty` first. Live Ahern (~15.4k objects): `worldLodMs` 123 → 56–59 ms, `worldTextureDemandMs`
  118 → 50–52 ms, `worldMeshLodMs` 6 ms; steady frame interval stayed 16.7 ms (60 Hz), render avg 6.65 ms.
- [x] **Pose-offset scratch and animesh priority cache.** `BuildSkeletonOffsets` reuses per-thread
  position/scale offset arrays (both callers feed them straight into `CreatePose`), and
  `UpdateAnimeshPalettes` uses the cached joint priorities and a reused sample list.
- [x] **Thread-local snapshot indices survive repeated builds.** `WorldSnapshotIndex.ObjectsByLocalId`
  and `TerrainByCoordinate` cache the source `scene.Objects`/`scene.Terrain` array reference alongside
  the dictionary and reuse it immediately when the same immutable array is shared by consecutive
  snapshots (static cached capture, flexible/overlay builds from it), instead of re-clearing and
  re-inserting 15k objects on every 8+ Hz rebuild.
- [x] **Per-object unique texture-id cache.** `TextureDemandPosition` now stores the distinct non-empty
  face-material texture ids (and the distinct `Guid[]` is built once per object instance); unchanged
  objects reuse the list instead of walking every face's six texture slots each pass. Also fixed a child
  accuracy issue in the position cache: a child's world position follows its parent chain even when the
  child `WorldSceneObject` instance is unchanged (such as a moving linkset parent), so cached positions
  are used only for roots; children reuse only the radius/texture list and re-resolve their transform.
  Live Ahern verification (~15.5k objects): `worldLodMs` 56–59 → 12 ms (`worldTextureDemandMs` 2 ms,
  `worldMeshLodMs` 9 ms); animesh palettes 226 → 78 KB/tick and animation publish 232 → 83 KB/tick.
  Cached positions are versioned by `ObjectTransformVersion` (now bumped for object transform/linkage
  updates, removals, ReplaceObjects/TranslateAll and moving-object motion), so child objects can also reuse
  cached world positions until any ancestor placement changes rather than re-walking their parent chain on
  every scan pass.
  Steady allocation (~57–74 MB/s) is now mostly remote-avatar overlay rebuilds (~22 MB/s, triggered by
  near-avatar physics morph geometry updates), flexible mesh rebuilds (~11 MB/s, ~7.7 Hz), and the avatar
  animation tick (~33 MB/s: pose arrays ~0.5 MB/tick, animation samples ~0.1–0.3 MB/tick).

## Performance: static update filtering and avatar animation allocations (2026-12-14)

- [x] **Non-geometry object updates no longer rebuild the static mesh.** `WorldScene.AddOrUpdate` compares
  every field the static builder consumes (`StaticGeometryUnchanged`: transform, shape, geometry, parameters,
  materials, particles, light/probe, owner/region metadata, linkset placement, motion membership) and when
  only snapshot/UI fields changed (hover text and colour, flags, click action, appearance state, motion
  bookkeeping) it advances the snapshot revision without bumping `StaticRevision` or marking a cell. Test:
  `NonGeometryObjectUpdatesDoNotBumpStaticRevision`. The content-reuse test now uses a `RegionHandle` update
  (static metadata but not part of the static object key) to reach the rebuild path.
- [x] **Avatar animation tick allocation cut ~63% at steady state.** The 30 Hz tick was allocating 2.8 MB/tick
  (105 MB/s) in a 15-avatar Ahern crowd; the largest source was `CollectAttachmentSkinPalettes` building a
  fresh 110-entry `Matrix4x4[]` per worn rigged mesh per tick. Rigged `WorldSkinSlot`s now carry
  `BindBoneIndex`/`InverseBind`, the tick publishes immutable skeleton poses in `WorldAvatarSkinFrame.Poses`
  (and `WorldSceneSnapshot.AvatarPoses`, consumed by overlay/HUD fallback builders), and
  `WorldSkinPalette.WriteSlots` composes the matrix directly into the palette float buffer in the render
  pass. Also: `BuildPoseDefault` reuses a thread-static visual-weights dictionary, staged parameter lists
  (`OrderedDrivers`/`OrderedBoneDeltaParameters`) replace per-call LINQ in `ApplyDrivers`/`BuildSkeletonOffsets`,
  `SecondLifeAnimation.Blend` uses one stack buffer and in-place insertion sort instead of two Lists and an
  OrderBy per bone, physics reuses a scratch weights dictionary, and joint-priority arrays are cached per
  animation/skeleton. Live Ahern settled (15,667 objects, 60 Hz): tick 4 ms, 1.04 MB/tick allocated
  (pose 0.50 MB, samples 0.11 MB, attachment 4.4 KB, publish 0.23 MB incl. animesh 0.23 MB).
- [x] **Animesh pose scratch.** `SecondLifeSkeleton.PopulatePose` writes into an existing pose object and
  `SecondLifeAvatarGeometryBuilder.BuildPoseDefaultInto` populates a reused scratch pose;
  `UpdateAnimeshPalettes` reuses one scratch pose for every animated animesh object instead of allocating
  six bone-sized arrays (~30 KB) per object per tick. Fresh `BuildPoseDefault` still allocates a new pose
  through `CreatePoseBuffer`. Test: `BuildPoseDefaultIntoReusesThePoseArrays`.
- [x] **Remote avatar physics rebuild pacing and request copies.** Live settled Ahern still churned
  ~22 MB/s of remote-avatar overlay rebuilds because near peers' physics morph geometry updates
  republished the whole body/overlay at up to 2 Hz; the geometry interval is now tiered by distance
  (≤4 m 0.5 s, ≤12 m 1 s, ≤24 m 2 s, >24 m skipped) and the per-request copy of the immutable cached
  wearable weights dictionary was removed. Remaining steady allocation sources in that sample: flexible
  mesh rebuilds ~11 MB/s (~7.7 Hz) and avatar pose/sample arrays ~33 MB/s at 30 Hz.
- [x] **Rigged glTF-animated attachments no longer flag overlays as animated.** `WorldAvatarOverlayBuilder`
  set `HasAnimatedObjects` for any attachment with `GltfAnimation`, including rigged glTF-animated meshes
  that the builder renders in the rigged branch from the avatar skeleton palette with no glTF time input
  (`AddObjectMesh` gets a null animation time). Those attachments are not `IsDynamicAttachment`, so they
  made the remote/self overlay report animated content and rebuild every animation cadence tick (~2 Hz,
  23 MB/build remote) for identical bind-pose vertices. `isAnimated` now excludes rigged meshes (checked
  via `IsRiggedMesh`, so ownerless rigged meshes with no avatar ancestor are excluded too). Live
  Ahern after: remote builds 14 in 12 s (273 MB), self 9 (43 MB), flexible 92 (186 MB), total 71 MB/s,
  p50 16.8 ms; remaining remote builds track the ~1 Hz near-avatar physics geometry updates (last remote
  build allocation reached 64 MB with all avatar overlays merged).
- [x] **Off-screen remote physics geometry updates are deferred.** Remote avatars outside the camera view
  cone (>4 m, existing 60° cone test) stay in `_avatarPhysicsGeometryPending` instead of rebuilding body
  geometry and republishing the remote overlay; the next tick facing them rebuilds immediately. Self
  avatar and nearby peers are unaffected.
- [x] **Sparse animation-sample arrays.** `SecondLifeAnimation.Sample` allocates the nullable rotation and
  position arrays only when the animation actually has that curve type (rotation-only keyframe motions no
  longer allocate an all-null positions array, and `PositionFor`/`Blend` treat an empty array identically).
  Live Ahern steady after all animation/scan work: animation tick 3–4 ms / **0.65–0.70 MB/tick** (pose
  0.37 MB, samples 0.09 MB, attachment 4 KB, publish 67 KB incl. animesh 62 KB), frame interval
  16.7–16.8 ms, render avg 5.5 ms p95 7.3 ms, scene 3.4 ms, particles 0.9 ms, hud 0.47 ms, total steady
  allocation ~55 MB/s.
- [x] **Allocation-free per-tick avatar pruning and attachment-transform comparison.**
  `PruneInactiveAvatarState` and the per-tick removal loops used `Keys.ToArray()` for a dozen
  per-avatar dictionaries every animation tick even when nobody left; they now gather only stale keys
  into reused scratch lists. `SetAvatarAttachmentTransforms`/`SetAvatarAttachmentSkins` use explicit
  early-exit loops instead of capturing LINQ `Any`/`All` lambdas (which allocated delegates/iterators
  at 30 Hz).
- [x] **Cheaper flexible-object classification in scene scans.** `WorldVolumeMeshBuilder.IsFlexible`
  tests the authored `Parameters.PathCurve` directly instead of materializing `EffectiveParameters` and
  comparing an 18-field record for every scene object on each flexible-filter/static scan (8+ Hz); the
  default-parameter substitutions (cylinder profile, sphere path 0x20) can never produce `PathFlexible`.
- [x] **Done (verified 2026-12-15).** The tick path already uses the pooled
  `SecondLifeAvatarGeometryBuilder.BuildPoseDefaultInto` (`MainViewModel.RenderWorld`). `CreatePose` now only
  runs in geometry builds (`BuildCore`), and `BuildPoseDefaultIntoRepeatedCallsDoNotAllocate` guards it.
  The animesh half is closed above.
  Original note: avatar skeleton pose arrays (`CreatePose` ~30 KB/avatar/tick) and animesh palette arrays
  are the remaining animation-tick allocations; pose-array pooling needs the same immutable-publish rule as
  the rigged skin refactor. `animationPublishAllocatedBytes` excluding animesh (~5 KB) is now small.
- [x] Follow-up: remote overlay builds merge every included avatar into one mesh and allocate up to ~64 MB
  per rebuild; per-avatar GPU buffers would make a single avatar's physics/fragment change re-upload only
  that avatar instead of the whole remote overlay.
  *Closed 2026-12-16:* the per-avatar remote arena exists (`remoteAvatarArena`), but on ANGLE an incremental
  `BufferSubData` measured 15.2 ms against 3.8 ms for an orphaning full repack, so always-repack is the
  default, with cached avatars block-copied from pre-packed fragment bytes (performance-todo §10).
- [x] **Animesh palette sampling throttled to 15 Hz.** The 30 Hz animation tick sampled every animated
  animesh object's pose and palette every tick even though the dynamic mesh consumes them at ~8–10 Hz;
  `AdvanceAvatarAnimations` now samples at most every ~66 ms (or immediately when the playback/revision
  changes), halving animesh pose/palette churn with no loss of rendered frame rate.
- [x] **Overlay/fragment output arrays skip zero-fill.** `WorldAvatarOverlayBuilder.ToMesh` and
  `CaptureFragment` allocate their fully-overwritten vertex/skin/slot/index arrays with
  `GC.AllocateUninitializedArray` and `CollectionsMarshal.AsSpan(...).CopyTo`, avoiding zeroing tens of
  MB per remote overlay rebuild (the packed GPU upload buffer already used ArrayPool/uninitialized).
  `WorldMeshBuilder.BuildBatches` and the static base-cell arrays do the same for their copied
  `WorldVertex`/index lists (dynamic-mesh rebuilds copy ~1 MB of 112-byte vertices every ~130 ms), and
  `WorldViewport.MergeDynamicMeshes` allocates its combined flexible+proxy vertex/index arrays
  uninitialized before overwriting them.
- [x] **Overlay builder reuses face maps, index lists and joint maps.** `OverlayBuild` keeps small pools
  for the per-face index `List<uint>`s, face-map dictionaries and rigged-joint maps across builds (the
  thread-static build returns group lists to the pool at `Reset`); body/attachment tessellation and
  `AppendFragment` rent from them instead of allocating and growing fresh lists on every rebuild. Face
  ordering uses a pooled key list + `Sort()` instead of LINQ `OrderBy`, and `MergeGroups` reuses its
  lookup dictionary and merged-group list. Live Ahern steady after these passes: ~48 MB/s total
  allocation (flexible 52 MB/12 s at 8.7 Hz, 0.52 MB / 8 ms per build; remote overlay 246 MB/12 s,
  3.7 MB / 19 ms per build; animation tick 0.79 MB/tick), frame interval 16.7 ms p50 16.7 ms.
- [x] Follow-up: avatar overlay/HUD builders still read `scene.AvatarAttachmentSkins` as fallback when
  `AvatarPoses` has no entry (manual tests, pre-pose avatars); the live tick no longer updates that
  dictionary (`attachmentSkinPalettes` on `/status` is 0 in live runs).
  *Closed 2026-12-16:* kept on purpose. The fallback serves pre-pose avatars and the unit tests, and costs
  nothing live: the dictionary is empty, so its snapshot is an empty copy.

## Performance: per-object static-cell fragments and content reuse (2026-12-14)

- [x] **Cell rebuilds replay per-object fragments instead of re-batching raw vertices.** `StaticObjectGeometry`
  now holds cell-ready packed vertices (44-byte GPU layout), per-vertex face slots, raw object-local indices,
  and contiguous index runs per material slot with precomputed AABB/centroid sums plus precomputed material
  hashes. `AssembleStaticCell` concatenates fragments and merges runs into batch groups (same canonical
  material / blend-bucket grouping and `CompareBatches` ordering as `BuildBatchSet`), so a rebuild no longer
  unpacks 112-byte vertices, walks triangles or re-packs cell vertices. Live Ahern spawn cell (3366–4000
  objects): fragment rebuild 115 ms assembly (copy ~20 ms, material ~70 ms, group ~20 ms, sort ~6 ms) vs the
  previous ~1.2–1.9 s replay (object loop 590 ms, batching 646 ms, packing 440 ms). Whole-cell cache hits still
  bypass the cell loop entirely.
- [x] **Material canonicalization uses precomputed record hashes.** `CreateStaticObjectGeometry` records
  `WorldSurfaceMaterial.GetHashCode()` and the hash of its Blend variant; cell assembly canonicalizes directly
  against `materials` with a `HashedMaterialComparer` instead of allocating a `MaterialSlot` and two terrain
  key joins per face and rehashing the ~50-field record on every dictionary lookup. Measured live: a
  20,301-face cell took 100 ms (~5 µs/face) before; after, a 151,476-face cell took 168 ms (112–148 ms in
  later builds, ~0.8–1.1 µs/face), roughly a 5× per-face reduction. Pick/bounds and
  `StaticCellContentReuseSkipsReassemblyAndTracksTextureAlpha` cover equivalence.
- [x] **Identical-content cell reuse across serial bumps.** `StaticCellAssembly` stores the last fragment
  sequence and assembled geometry per cell. If a scene revision bumps a cell serial (hover text, flags,
  redundant updates) but every object replays the same fragment reference and camera sorting/texture alpha
  cannot change the result, the previous arrays and GPU cell are reused, the entry is marked `Reused` and
  nothing is copied. `TextureAlphaRevision` on `WorldSceneSnapshot` advances only when a texture appears,
  disappears or changes `HasAlpha`, so unrelated texture arrivals do not force reassembly. Live Ahern:
  unchanged-content rebuilds 70–84 ms total (12–14 ms loop, 3.4 MB allocated) vs 200–400 ms / 60 MB after
  the material-hash fix; 2853-object rebuilds after the first alpha-change reassembly then hit content reuse
  (loop 12–14 ms, 3.4 MB allocated). Diagnostics:
  `staticCellsContentReusedLastBuild`, `contentReuseNoPrevious/AlphaMismatch/CameraMismatch/FragmentMismatch`,
  `lastStaticAssembleCopy/Material/Group/Sort/PickMs`, `lastStaticAssembleMaterialAllocBytes/GcPauseMs/Count`.
- [ ] Follow-up: assembly still allocates full cell packed/tags/indices arrays when it does run; dirty-fragment
  patching or pooled per-cell buffers would avoid the remaining ~35 MB LOH write per reassembly. Full initial
  builds are still dominated by object tessellation + fragment packing (`lastStaticPackMs`).
- [x] Follow-up: steady-state draw submission (~500+ static batches/frame) and mobile memory (LOH compaction,
  decode pooling) remain untouched by this round. (2026-12-15: submission cost model measured, static
  arena + sorted opaque submission + auto alpha-mask landed; see the top section. Mobile memory remains.)
  *2026-12-16:* LOH policy landed: `MemoryBudget` compacts after a region change and after 20 s of input
  idle when the LOH holds ≥ 1 GB of free space (live 6.4 → 4.5 GB, 1.07 s, while idle). The 84-byte
  `WorldVertex`, pooled-list trimming and the split overlay pools cut the steady heap 3.9 → 2.6 GB. Further
  submission work is tracked in the "fewer texture-change events" item at the top.

## Performance: static scheduling, overlay cadence and selection caching (2026-12-13)

- [x] **Split the static-content revision from the global scene revision.** `WorldScene.StaticRevision`
  advances only for content the static mesh consumes; avatar/attachment add/remove and `ApplyGeometry`
  still bump the global revision (snapshots/diagnostics) but no longer schedule a region build. Terrain,
  water, face materials, replace/translate/clear and non-avatar object add/remove bump both.
  `QueueMeshBuild` schedules from `StaticRevision`; `meshBuilds.staticRevision` and
  `preparedStaticRevision` expose the lag. Live Ahern with ~15k streaming objects: the 20 s holdoff now
  keeps static builds to one per 20 s instead of ~one per 2 s.
- [x] **Camera builds obey the completion-anchored interval.** A camera move used to bypass every
  interval, so a 2–3 s region build ran back-to-back while walking/zooming. The camera path now uses
  `stationaryInterval = clamp(lastBuildSeconds * 3, 1, 10)` and the streaming holdoff applies with or
  without camera movement.
- [x] **Multiplicative cell-cache reuse band.** `WorldStaticCellCache.IsCameraCloseEnough` reuses a cell
  when the camera distance changes by ≤4 m or stays within 25% (near/far ratio), replacing the additive
  4 m/15% tolerance that invalidated essentially every cell beyond ~27 m on a 48 m margin rebuild.
- [x] **Overlay cadence anchored to completion and build cost.** Remote avatars: the 3×-build minimum
  interval now applies while the camera moves (a 4 m step used to re-arm a 328 ms/171 MB build
  immediately); self overlay: keyed to the self avatar's own revision+epoch instead of the global
  `AvatarGeometryVersion`, so peer streaming no longer rebuilds it; flexible mesh: minimum interval is
  ≥2.5× the last build and camera moves no longer bypass it (a 0.05 s cadence against a 129 ms build ran
  continuously). Live walking: remote ~1/s, flexible ~1.75–2.5/s (now 3× build), self +13 in 8 s
  instead of back-to-back.
- [x] **Selection costs while a selection exists.** `SelectionHighlightLayer` stores an O(1)
  `ModelObjectIdSet` and memoizes its transform hash against object-transform, motion, avatar-geometry,
  mesh-upload and family revisions, with a 250 ms refresh for animation poses; a stationary selection no
  longer takes a scene lock per selected prim per frame. The edit manipulator caches its state and VBO
  with a key over the projection, viewport, selection, tool mode, hover, `_meshUploads`, the selected
  anchor's live transform and (only for moving/attached or multi-root selections) the global object/motion
  revisions. It refreshes at most at 30 Hz while the camera moves, every frame during an active drag, and
  every 250 ms only when a moving root or multi-root selection needs the safety. A settled Ahern selection
  (static single-root cube) measured p50 23.8 ms; enabling the manipulator measured p50 25.1 ms, a 1.35 ms
  overhead (before the anchor key it was 28.4 ms; before any caching, the gizmo rebuilt and uploaded every
  frame).
- [x] **Impostor refresh follows the official staleness rules.** Card pictures refresh on a
  distance-scaled period (~0.45 s at 18 m to 1 s far out) and immediately when the eye-to-avatar direction
  turns >4° or the avatar moves >0.3 m, instead of a flat 2 s timer. A 0.2 s global bake floor caps the
  added cost, bakes are skipped while a static rebuild is in flight, and the oldest stale card is chosen
  so a continuously turning camera does not starve the others. Live forced-impostor Ahern (7 cards):
  216 bakes in 60 s at the same average rate as the old timer, and an 1.8 rad orbit produced 13 extra
  bakes; cards showed real avatar pictures, not blanks.
- [x] **FOV/render-scale-correct pixel culling.** `DrawSceneBatches` computes focal pixels from the actual
  main-view target height and `_currentFieldOfView` instead of a fixed 60°/`Bounds.Height`; zoomed-out
  views no longer submit sub-pixel batches and zoomed-in views no longer cull visibly large geometry.
  Live FOV 15° vs 90°: 403 vs 532 visible batches, p50 30.7 vs 33.2 ms.
- [x] **Texture CPU pixels released at apply.** `WorldScene.ApplyTextureCore` drops `Rgba`+mips as soon
  as a texture arrives with a BC payload (the renderer uploads compressed levels directly), instead of
  waiting for the upload queue to drain. Live Ahern: scene texture bytes 1.01 GB → 236 MB early in a
  streaming session and 435 MB after a full 16.5k-object load (2,609 textures, 444 compressed),
  `inboxPending` reports 0 (the `WriteInbox` counter routes through every ClientSession partial). Decode churn is still the largest load-time allocation source (~15 MB/texture in Ahern), so
  arena/pool work remains a follow-up.
- [x] **Decoded texture cache corruption found and fixed.** A Skia `InstallPixels` conversion experiment
  (writing the destination RGBA array directly into the conversion bitmap) returned success but produced
  an all-zero bitmap for real grid codestreams; CoreJ2K's synthetic test images still decoded correctly,
  so the unit suite missed it. The live Ahern screenshot was black/transparent, and the decoded disk
  cache filled with all-zero `LFTEX002` entries that warm starts served forever. Reverted to the
  allocating `SKBitmap` + `converted.Bytes` path, bumped the cache magic to `LFTEX003` (v2 entries are
  rejected), and relaxed `HasAlpha` to alpha ≥ 254 because CoreJ2K round-trips opaque 255 as 254 (the
  old `!= 255` test routed every texture through the blend path). Tests now assert decode RGB (not just
  dimensions/alpha) and that v2 cache files are rejected. Live after the fix: transparent batches
  542 → 80, opaque 63 → 194, and the Ahern view renders textured terrain, structures and avatars.
- New static-build phase diagnostics: `meshBuilds.lastStaticPartitionMs`, `lastStaticCellLoopMs`,
  `staticCellsReusedLastBuild`, `staticCellsRebuiltLastBuild`. Live Ahern: partition 29–62 ms, cell loop
  1.6–1.7 s, and the loop is dominated by re-tessellating a dense cell (410k vertices/1,122 batches in
  the spawn cell), not by object partitioning or duplicate vertex storage (packed cells already store no
  legacy `WorldVertex` array). Per-object tessellation caching/chunking is the next static-build win.
- [ ] Remaining: scene submission is ~7 ms for ~460 batches and remote-avatar batches dominate crowded
  views; instanced/merged batch submission (persistent arenas, per-instance attributes) is the next
  large CPU win. Settled Ahern soak with corrected textures (16.5k objects, streaming stopped):
  `collectGarbage` reduced a 4.55 GB heap to 2.65 GB live (0.66 GB gen2 + 1.98 GB LOH) with zero
  reported fragmentation, but the process kept ~7.8 GB working set; an automatic
  LOH-compaction/ConserveMemory policy or decode-buffer pooling remains for multi-hour sessions.
  (*2026-12-16:* the automatic LOH policy landed as the idle compaction; see performance-todo §11.) Idle
  p50 34.4 ms (29 FPS); the earlier 43.1 ms sample included the decode/alpha regression. Walking p50
  51.2 ms with one 2.8 s camera build per 8.3 s interval.

## Static texture-transform baking (2026-12-13)

- [x] **Static prim/sculpt legacy base-texture transforms bake into UV0.** `BuildBatchSet` groups
  static faces by material, so a prim face that differs only by its TextureEntry scale/offset/rotation
  stayed its own draw. That transform is the dominant per-face difference: one Ahern cell had 1,021
  static batches but only ~160 distinct texture/state groups once the transform was taken out of the
  key. World-space prim and sculpt faces now use the same bake the model-space/worn path already used
  (`BakeLegacyTextureTransform`): the legacy transform is applied to UV0 at build time, the authored
  surface coordinate moves to UV1, the material transform becomes identity and `TextureTransformBaked`
  marks the convention. Both the flat/non-cell build and the per-cell static loop apply it; cells keep
  the baked packed vertices and normalized materials in the cache. Blended faces bake too: the
  world-space batch still splits on the existing 8 m sort bucket, so a merged transparent batch keeps
  its local back-to-front ordering (583 of 916 sampled static batches were Blend, collapsing to ~94
  texture/state groups once their transforms are baked). Faces with normal/specular/PBR/emissive/occlusion
  maps, planar mapping, texture animation, a non-legacy transform, coordinate set 1 or the
  water/exclusion/terrain materials keep their transform live. Picking now reads UV1 as llDetectedTouchST and UV0 as llDetectedTouchUV in the packed
  static-cell surface picker too (the non-cell path already did); `WorldVertexPacker.ReadTextureCoordinate1`
  reads the half-float UV1, and a new unit test pins a packed-cell pick to baked UV1/UV0. Unit tests also
  cover the flat build, the cell build (packed UVs and normalized batch material), the blend merge and
  the non-bakeable material exclusions.
  Live Ahern at the spawn camera: the first settled sample after the change had 1,061 built static
  batches / 451 distinct materials and 151 visible static-opaque draws (scene 7.3 ms = submit 5.1 +
  setup 2.2 + cull 1.0), versus 2,512 built / 1,164 materials and 828 visible static-opaque draws
  before it; after more content streamed (1,706 built / 724 materials) static opaque stayed at 489
  visible submissions with the scene at 12-36 ms submit on the debug build. The live runs are not a
  controlled A/B (different streamed object counts), but the material count and direct submission
  reduction are. The six-view fixture regression passes (default mean 0.108, water 0.089, mask 0.140,
  hud 0.112, reflection 0.000, beam 0.003; changed pixels ≤0.33%), a live `/pick` on a static prim
  returned authored ST 0.162 with UV 2.44×ST, and 1,141 Avalonia tests pass. Transparent static faces
  merge through the same bake, with the 8 m bucket retaining local sort order.

## Scene submit attribution and alpha batching (2026-12-13)

- [x] **Scene pass sub-stage attribution.** The main view's `sceneMs` is now split into
  `sceneCullMs` (per-batch frustum/distance/pixel scan plus transparent-list collection),
  `sceneOtherMs` (pass setup, parcel owners, water copy, occlusion query issue), `sceneDrawMs`
  (`DrawBatch` submission), `sceneSetupMs` (material uniforms, texture binds, model/skin and
  blend/cull state inside `DrawBatch`), `sceneSubmitMs` (the `glDrawElements` calls), and
  `sceneSortMs` (transparent depth sort). They appear per frame in `/frames` and as the last-frame
  split in `/status.renderer.frameLoop`. Live Ahern (677 visible draws, 620×568 target) measured
  scene 28.5 ms = submit 17.5 + setup 3.9 + cull 2.7 + other 3.9 + sort 0.1, while the GPU scene
  stage was only 14.5 ms. The scene is ANGLE draw-call-bound; cheaper per-batch uniforms cannot
  recover the cost, only fewer draws can.
- [x] **Model-space blended faces merge by material.** `BuildBatchSet` canonicalizes blend slots
  by material, but `GroupSlot` keeps world-space (empty `ModelObjectId`) blend faces one batch
  per slot so each retains its own back-to-front sort key (official per-face alpha draw infos).
  Model-space faces (moving prims, animesh and worn glTF/dynamic attachments) belong to one
  object drawn as a unit, so same-material faces of that object merge into one batch. Ahern had
  636 dynamic-mesh batches, 631 of them blended, spanning two model-object ids and three
  materials: 588+33+10 slots collapsed into individual per-face draws because each slot differed
  only by sort key. Live Ahern after the change: ~650 visible batches instead of ~1,400,
  `sceneDrawMs` 27.7 → 12–14 ms, scene 36.7 → 17–24 ms (streaming dependent), screenshot
  verified, six-view render regression passes, 1,121 Avalonia tests pass.
- [x] **`_movingObjectCount` counted new moving objects.** A brand-new object arriving with
  `IsMoving = true` (scripted movers, animesh) was not counted, so the `AdvanceMovingObjectMotion`
  fast-path gate skipped the whole scan and its prediction never started. `AddOrUpdate` now
  increments for new already-moving objects that are not in a moving parent chain. This surfaced
  as seven failing `WorldSceneMotionTests`; now nine motion tests pass.
- [x] **Remaining per-face dynamic blend draws (UV baking).** Model-space and worn volume prims now
  bake their legacy base-texture transform into UV0 and keep the authored surface coordinate in
  UV1; the material is normalized to identity and flagged `TextureTransformBaked`. Faces of one
  object/texture that differed only by scale/offset now share a batch. Picking reports
  `llDetectedTouchST` from UV1 and `llDetectedTouchUV` from UV0 for baked batches
  (`WorldMeshPicker`), and `/batches` exposes `textureTransformBaked`, `textureCoordinateSet` and
  `planarMapping` for diagnosis. Faces with other texture maps, non-legacy/KHR transforms,
  animation, planar mapping, water or terrain are left untouched. The live Ahern case was a worn
  attachment (avatar-root `ModelObjectId`) rather than a free-moving prim: the first bake only
  covered the `modelSpace` branch, so the worn branch now calls the same helper. Flexible batches
  fell from 138–181 to **23** (12 baked, 7 blend) and visible flexible draws from ~119 to **5**;
  unit tests cover the bake equality and the UV1→ST picker mapping.

## Blend shadows and official input parity (2026-12-13)

- [x] **Alpha-blended faces cast shadows.** The shadow pass used to skip every `AlphaMode.Blend`
  batch, so foliage/curtains/hair cast nothing. Official renders them with
  `ALPHA_BLEND_CUTOFF = 0.598f` through `LLPipeline::renderAlphaObjects`
  (`pipeline.cpp:239,6886-6963,9604-9608`). The shadow shader already had a texture-sampling alpha
  path for Mask materials; Blend casters now bind the base texture and use 0.598 as the cutoff
  (`ShadowBlendAlphaCutoff`). Water and water-exclusion faces stay non-casters. Live Ahern: one
  directional capture submitted **712 blend casters** (`shadowDrawStats.blendCasters`), the scene
  rendered normally and the six-view regression passes. Shadow CPU rose from ~4.3 to ~8.2 ms in a
  heavy streaming window because captures now draw those casters; cascades are cached and refreshed
  one per capture, so this is the official cost of correct alpha shadows.
- [x] **Held jump takes off.** E/PageUp now starts a held `MovementControls.Up` instead of one
  200 ms pulse, is cleared on release, and after 500 ms of holding engages automatic fly
  (`LLViewerInput::agent_jump`, `llviewerinput.cpp:90-115`). Live Ahern: z 40.6 → 62.8 during a
  1.5 s hold, `movement.flying` true, then held controls 0 and the avatar settled at 70.65.
- [x] **Subset modifier matching.** Camera, roll, reset and crouch helpers now match when the
  binding's modifiers are a subset of the pressed ones, like `LLViewerInput`
  (`llviewerinput.cpp:1878-1901`): Ctrl+Alt+Left orbits, Ctrl+Alt+PageUp pitches, Ctrl+Alt+Shift+E
  falls back to Alt+E, Ctrl+Shift+C still toggles crouch, and Ctrl+Shift+Q/E still resets roll.
  Covered by six new `WorldKeyboardBindingsTests` cases.
- [x] **Build accelerators and Link/Unlink.** Ctrl+B toggles the build manipulator, G toggles
  snapping, Ctrl+1 focus / Ctrl+2 move / Ctrl+3 edit open the closest equivalents of
  `menu_viewer.xml`'s Build tools; Ctrl+L links the selected roots and Ctrl+Shift+L unlinks them
  (`llviewermenu.cpp:10150-10151`). Verified with injected `key` events: manipulator/snap state
  toggles and the fixtures' link/unlink events route. Ctrl+4 Create and Ctrl+5 Land have no
  equivalent tool and stay unbound.
- [x] **Modifier changes while a key is held.** The official rescans held keys against the current
  modifier mask every frame (`llkeyboardwin32`/`llviewerinput`), so releasing Shift while A is held
  switches strafe to turn. The World tab now tracks physically held modifier keys independently of
  `KeyEventArgs.KeyModifiers` (synthetic events carry none, and backends disagree on pre/post
  state), keeps a set of held world keys, and rebuilds movement, camera, jump and down holds on
  every Shift/Ctrl/Alt/Meta transition using the same handler priority as key-down. Movement is
  diffed as an aggregate so shared controls cannot be released by one key while another still holds
  them. Alt is consumed while the 3D view has focus so it does not activate the menu bar and steal
  focus from the camera. Live Ahern with injected keys: A 256 (turn) → Shift 4 (strafe) → Shift
  release 256; W 1 → Alt 0 (camera) → Alt release 1; Ctrl+Alt+Left orbits (yaw 0 → −1.717, held
  0) and resume turns on release; Ctrl+Shift+C crouches; E 16 (jump) → Alt 0 → Alt release 16.
- [x] **Probe radiance mips for roughness.** Captured probe cubes were single-level and
  `sampleEnvironment` always returned the sharp level 0, then scaled it down by roughness — official
  reflection maps carry a radiance mip chain sampled by roughness
  (`llreflectionmapmanager.cpp:776-780,1460`, `reflectionProbeF.glsl:531`). Each cube now gets
  `GenerateMipmap` after its sixth face (min filter `LinearMipmapLinear`), the fragment shader
  samples `textureLod(direction, clamp(roughness * uEnvironmentMaxLod, 0, maxLod))` (GLSL ≥130;
  the ES 1.00 fallback keeps plain cube sampling), ambient uses the blurred end (0.9), water
  specular 0.08, and other specular passes the material roughness. A cube's mip flag clears when a
  recapture starts, so level 0 is used until the chain is regenerated and stale mips never mix with
  new faces. `uEnvironmentMaxLod` is zero unless every bound cube is mip-ready. This is the
  radiance-blur half of the official probe model; the remaining gaps are the camera-following
  default probe, a true diffuse irradiance cube (ambient approximates it with the lowest mip),
  rough prefiltering quality, and the 256-probe cap.
  Visual review: the fixture's reflective glass now shows a blurred environment instead of a sharp
  mirrored checkerboard. Baselines were re-saved and the harness changed-pixel tolerance moved from
  0.5% to 1% because incremental probe recaptures give sub-1% variance on reflective views; real
  regressions observed here changed 5%+.
- [x] **Pre-water/post-water alpha split.** Alpha submissions were one globally depth-sorted
  list drawn after the refraction copy, so underwater transparency never entered the refraction
  image and above-water transparency could be tinted by the surface. The main view now partitions
  entries by their sort-center side of the water plane and draws the far-side (pre-water) list
  before the water-exclusion mask and refraction copy, then the near side plus the water surface
  after it (`LLDrawPoolAlpha::renderAlpha`, `lldrawpoolalpha.cpp:592-596`; pool order in
  `pipeline.cpp:4165-4176`). When the eye is below the plane the roles flip, as official does.
  Mirror/probe captures keep the single sorted list because they have no refraction copy.
  `drawStats.transparentPreWaterBatches`/`transparentPostWaterBatches` expose the split; live Ahern
  above water reported 0 pre / 179 post and an underwater camera rendered correctly.
- [x] **Renderer gaps found by the official-source audit:** screen-space reflections. Done 2026-12-16:
  official `RenderScreenSpaceReflections` (default off upstream and here; Preferences > World "Use
  screen-space reflections", `/input {"action":"ssr","enabled":true}`, status
  `renderer.draw.screenSpaceReflections`). The terrain sampler aliasing freed the slots. Like upstream, the
  march reads the previous frame: `copyScreenSpaceReflections` runs first in the post chain and packs the HDR
  scene colour (rgb) and linear view depth (a) into one RGBA16F texture (one extra sampler, 0.03 ms CPU), and
  the world shader ports class3 `screenSpaceReflUtil.glsl` (traceScreenRay with binary search, adaptive and
  exponential steps; tapScreenSpaceReflection's vignette, glossiness gate and four Poisson-jittered rays) in
  world space, with the previous view-projection standing in for `inv_modelview_delta` + projection. It mixes
  into the PBR radiance and both legacy gloss/environment terms before the mirror (hero) probe, as
  `sampleReflectionProbes(Legacy)` does; alpha-blended faces tap at full glossiness and scale by it. Captures,
  probes, mirrors, water reflection and impostor bakes run with it off (`!gCubeSnapshot`). Requires the HDR
  scene target. Forward-pass cost: every shaded fragment traces (upstream: once per pixel), so a guard skips
  fragments the previous frame showed hidden (`occlusionGuard`, default on): fixture GPU scene 8.2 ms off →
  16.0–16.3 ms SSR without the guard → 11.4–14.4 ms with it. Render regression (SSR off) pixel-identical.
  Known difference: the scene depth is 16-bit, so hits beyond ~10 m are less stable than upstream's 24-bit
  depth. (FXAA and SMAA are implemented; the official
  `RenderFSAASamples` selects the SMAA quality preset, not hardware MSAA, and the deferred pipeline
  has no multisampled target path, so MSAA is not an official feature to port.)

## User-requested UI round

- [x] **Object right-click first slice and selection lifetime.** Deep dive done against the official
  object pie/gear/icon menus and handlers (`newview/skins/default/xui/en/menu_object.xml`,
  `menu_inspect_object_gear.xml`, `menu_object_icon.xml`, `llviewermenu.cpp`, `lltoolpie.cpp`).
  Implemented and verified offline:
  - Right-click selects the clicked prim and keeps the transient highlight while the menu is open;
    selection is no longer dropped when a static rebuild excludes the picked prim (merged
    duplicates/outside-cell objects), which was the cause of the highlight vanishing. Clicking
    ground or empty space clears it; selecting another object replaces it. The context silhouette
    color was brightened from the official's near-black emphasis blue to a legible cyan; the
    persistent selection keeps the official yellow.
  - Every world (non-attachment) object now offers "Sit here", matching the official
    `is_object_sittable` (any volume) rather than our previous sit-target-only predicate, and the
    clicked surface point is converted to the prim's local frame and sent with AgentRequestSit
    (`ResolveObjectSitOffset`).
  - Plain left click is touch-only by user request: `TryPerformClickAction` consumes Disabled and
    falls through everything else to the grab/touch path; typed Sit/Pay/Buy/Open/Zoom actions are
    only in the right-click menu. This intentionally diverges from `LLToolPie`'s left-click action
    routing.
  - Added Return… (return-to-owner via `DeRezAsync(ReturnToOwner)`, offered when the current parcel
    is agent-owned and the object is not, with a confirmation) and Mute object / Unmute object
    (`ObjectMuteType.Object`; the label follows `ChatClient.IsMuted`, matching menu_object.xml's
    Object Mute/Object Unmute pair). Derender… hides the clicked object and its observed linkset family
    entirely client-side (no simulator message): the ids feed `WorldViewport.HiddenObjects`, which
    excludes them from the static/dynamic meshes, picking, lights and particles, resets the per-cell
    cache and cancels in-flight builds; the set clears when the region is replaced. The `derender`
    input action takes `id` or `localId` and `clear:true`, `/status.renderer.derenderedObjectCount`
    reports the count, and the fixture verified hide (pick fell through to the object behind, 15% of
    pixels changed) and restore (pick returned to the object). For observed objects the menu adds
    the object-icon navigation trio: Show in Region Objects (opens the region object list filtered
    to the name), Show on Map (opens the world map focused on the object's region position through
    `MapFocusRequested`) and Teleport to Object Location (within-region teleport to a point 1.5 m
    from the object toward the agent, so the avatar does not land inside the prim). `CanNavigate`
    requires an observed position, so the fixture's synthetic prims hide the trio while a live
    Ahern object menu showed all three enabled. The object menu now builds Touch/Sit here/Stand
    up/Buy/Pay/Take/Take copy/Delete/Return/Mute object/Derender/Properties/Zoom/navigation.
  - Diagnostics: `/status.renderer` now reports `selectionContext`, `selectionGeometryIndices`,
    `selectionGeometryLines` and `selectionClearReason` (`scene-missing`, `context-ground`,
    `left-click-miss`), and the existing `context-menu` event carries every entry and enable state.
    The `contextMenu` input action resolves the menu for an observed non-avatar object id without
    opening the UI (`id` -> ordered entries with action/label/enabled/checked), so predicates are
    agent-testable; live Ahern returned the full 11-entry list including the navigation trio.
  - Fixture verification: right-click at a DIP point produced Sit here/Take copy/Delete/Mute
    object/Properties/Zoom, selection stayed `hasSelection:true` with 24 line-indices after 3 s,
    and the cyan box was visible in the viewport capture. 951 Avalonia tests pass.
- [x] **Nested context menus and Put on.** `WorldContextMenuItem` now carries optional `Children`
  (a `Submenu` entry) plus `AttachPoint`/`AddToExisting`; the shell builds recursive Avalonia
  `MenuItem`s and the `context-menu` event plus the `contextMenu` action flatten the tree
  depth-first with each leaf's attachment point named. The object menu offers menu_object.xml's
  "Put on" for owned, non-worn world roots when the agent is not sitting on them
  (`object_is_wearable`): Wear/Add (default point, Add sets ATTACHMENT_ADD) and Attach/Attach HUD
  submenus whose leaves send `ObjectsClient.AttachAsync` -> ObjectAttach. The body-point groups
  (Right Arm, Head, Left Arm, Torso, Left Leg, Right Leg, Enhanced Skeleton) mirror
  `llvoavatarself.cpp buildMenus`; Attach HUD lists the eight screen points. Unit-tested in
  `WorldObjectContextMenuTests`; the live attach path is pending an owned world root under the
  smoke accounts. The new `GET /objects?owned=1&worn=1&name=...` endpoint exposes the region
  object list with owner/worn flags so an agent can locate owned test content first; live Ahern
  confirmed the recursive menu opens and the event flattens correctly (no Put on for unowned
  objects), and `owned=1` returned zero for the 300 nearest roots.
- [x] **Scripts submenu and object Report Abuse.** The object menu now carries a Scripts submenu for
  scripted, modifiable world linksets with menu_viewer.xml Tools > Scripts' three bulk actions (Reset
  Scripts, Set Scripts to Running, Set Scripts to Not Running). Each leaf resolves the observed
  linkset family, applies the action to every scripted, modifiable part (LSL asset types 10/11) via
  the library's ScriptReset/SetScriptRunning APIs, reports applied/failed counts, and surfaces the
  first error (for example `ObjectScriptNotModifiable`). menu_object.xml's Manage > Report Abuse is
  now offered for world objects; the reporter dialog preselects "Object or parcel" and the
  UserReport/SendUserReport payload carries `object_id` with an empty `abuser_id`, using the object's
  region-local position like `LLFloaterReporter::getObjectInfo`. Diagnostics: `/input scripts`
  (`id`, `op=reset|start|stop`) runs the same path, `/parcel` reports build flags, `/objects?observed=1`
  scans every observed object (with `scripted`/`attachmentPoint`/`flags`), and `/input createObject`
  rezzes a cube (optionally with a script) for fixture setup; dispatcher failures now return 500
  `{error,type}` instead of an empty body. Offline: 956 Avalonia tests pass, including the new menu
  shape tests. Live Ahern: contextMenu and a real right-click both list Report Abuse…; a scripted
  attachment correctly has no Scripts submenu, and `/input scripts` reached the permission gate with
  `ObjectScriptNotModifiable` (the body's scripts are no-modify). World-root script execution remains
  blocked: Ahern and Dore are protected welcome-area parcels with `allowsCreateObjects:false`, and
  the user asked us not to use Sandbox Island. The diagnostics `key` action now raises synthetic keys
  on the source control so control-level handlers run (used to verify the world chat bar's Enter).
- [x] **Build primitive submenu.** The ground menu and world-object menu now offer "Build" when the
  current parcel allows the agent to build (`LLViewerParcelMgr::allowAgentBuild` approximation:
  parcel owner, cached group membership on group land, or PF_ALLOW_CREATE_OBJECTS). Its leaves are
  the official build tool's 13 volume shapes in floater_tools.xml order (Cube, Prism, Pyramid,
  Tetrahedron, Cylinder, Hemicylinder, Cone, Hemicone, Sphere, Hemisphere, Torus, Tube, Ring).
  Selecting a leaf rezzes that shape at the right-click surface point through ObjectAdd with
  BypassRaycast (the official land-hit create path, lltoolplacer.cpp:98-148) and reports
  "Created <shape>." or the creation error. `LandInteractionState` now carries `CanBuild`;
  `contextMenu`/`context-menu` flatten leaves with `primitive`; `/input buildPrimitive` (`x`,`y`,`z`,
  `kind`) runs the exact menu path, and `/input createObject` accepts `kind`. Offline: 958 Avalonia
  tests pass, including the 13-shape order and the no-parcel/attachment gates. Live Ahern: ground
  right-click produced About Land/Sit here/Zoom with no Build, matching the protected welcome parcel
  (`allowsCreateObjects:false`); the successful build path still needs build-enabled land (Ahern's
  other parcels could not be reached because same-region teleport was not confirmed, and Sandbox
  Island is off-limits).
- [x] **Multi-object selection and take variants.** Shift+click now extends/toggles one linkset family
  per click (LLToolSelect::handleObjectSelection's extend_select path), a plain click on an already
  selected object keeps the rest of the selection, and right-clicking a selected object preserves the
  multi-selection so the menu can act on it. The highlight extracts every selected family into one
  silhouette and gives selected avatars or non-extractable roots their own bounds boxes. With more than
  one root, Take/Take copy are replaced by Take as combined item, Take copy as combined item, Take as
  separate items and Take copies as separate items (menu_object.xml multiple-selection variants);
  combined sends all roots in one DeRezObject transaction, separate sends one per root, copy uses
  SAVE_INTO_AGENT_INVENTORY. Take now stays visible but disabled without permission (its official
  on_enable), and Take copy follows copy permission (`CanCopy`, ObjectFlags.CanCopy) instead of the
  take predicate. Delete/Return act on the whole selection, and Tools > Scripts walks every selected
  root's scripted, modifiable parts. Diagnostics: `/input select` (`id` or `ids`, `add:true`,
  `clear:true`) selects without pixels, `/status.renderer` reports `selectedObjectIds`/`selectionRootCount`,
  and `/input contextMenu selection=true` builds the menu from the live multi-selection. Offline: 965
  Avalonia tests pass (new family-union, viewport toggle and menu-variant tests); live Ahern: Shift+click
  added a second family, plain click kept both, Shift+click toggled one off, and a real right-click
  preserved both roots with the four combined/separate menu entries (disabled: the welcome-area objects
  are not modifiable or copyable). Success paths for take/delete remain blocked on owned, build-enabled
  land.
- [x] **Packed static-cell selection silhouettes.** Static-builder cells release their full
  `WorldVertex[]` after upload and keep only 44-byte packed vertices plus the pick tags; the selection
  extractor still walked `cell.Vertices`, found nothing, and silently fell back to a bounding box for
  every live prim. `WorldSelectionGeometry` now reads packed positions/normals through
  `WorldVertexPacker` and filters triangles through `PickTags`/`PickVertexObjects`, so live prims draw
  the real two-shell silhouette. The highlight also tracks triangle and line ranges separately now, so
  a mixed selection (prim family + avatar bounds) draws both primitives instead of feeding line indices
  to the triangle pass; `/status.renderer` exposes `selectionGeometryTriangles` and
  `selectionGeometryLineIndices`. Live Ahern: a static box produced 1,728 triangle indices (previously
  24 bounds lines); adding the self avatar produced 1,728 triangles + 24 line indices and the screenshot
  showed the yellow platform silhouette and the avatar's bounds box together.
- [x] **Scoped object Edit window and transform diagnostics.** The object menu now offers Edit for a
  single selected linkset root (menu_object.xml Object.Edit/EnableEdit). The window shows region-local
  position, roll/pitch/yaw degrees via a direct port of LLQuaternion::getEulerAngles and
  LLMatrix3::setRot, and scale; fields are read-only without effective modify rights; Apply sends
  MultipleObjectUpdate through `MainViewModel.ApplyObjectTransformAsync` and refreshes the confirmed
  snapshot. Rotation conversion has round-trip/axis/gimbal tests; field parsing matches the library's
  position/scale limits. The menu is withheld for multi-root selections in this first slice (the full
  build floater/manipulator and multi-object edit remain). Diagnostics: `/input edit` opens the window
  for the current selection (or an `id`) and `/input transform` applies an absolute transform with
  optional `x/y/z`, `rx/ry/rz` degrees and `sx/sy/sz`, returning the confirmed position/rotation/scale
  or a 409 library error; `/objects?observed=1` now includes `parentLocalId`, `rotation` and `scale`.
  Also fixed a library permission bug found during the pass: `SetTransformAsync` used the owner-only
  `EnsureOwnedAsync` gate while `SetTransformsAsync` used the group-aware effective-modify gate, so
  group-owned objects edited under the active group were rejected; `SetTransformAsync` and
  `SetPartTransformAsync` now both use `EnsureCanModifyAsync` (new wire test proves a CanModify update
  no longer triggers an ObjectSelect/property round-trip).
  Offline: 989 Avalonia + 1,213 core tests pass. Live Ahern: Edit appeared for a selected single root
  and the editor showed the observed position (13.691, 13.769, 45.164), rotation (180/0/180) and scale
  (0.5/0.5/0.38) with Apply disabled and the no-modify message; `/input transform` returned 409
  `ObjectNotOwned` without mutating the object. A successful live apply still needs owned or
  group-modified build land.
- [x] **Full object-editor tabs and the Nearby Objects entry point (2026-12-13).** The Edit window is
  now the build floater's five panels in one dialog. Object adds Locked (owner move/modify bits,
  self-owned only), Physical, Temporary, Phantom, Show in search, Click to
  (Touch/Sit/Buy/Pay/Open/Zoom/Ignore/None), surface material and primitive shape beside the
  transform fields; a Shift selection keeps the anchor's displayed values and applies the same
  move/rotation/size delta to every root in one batched MultipleObjectUpdate. Features edits point
  lights and flexible paths (including enable/clear). Texture loads one face through
  GetSurfaceFaceAsync and edits texture UUID, RGBA, glow, fullbright, shiny, bump, mapping, offsets,
  scale and rotation through SetSurfaceFaceAsync. Content opens the task-inventory window. General
  edits name/description through SetNameAsync/SetDescriptionAsync and shows owner/creator/group from
  ObjectProperties; Link selected roots and Unlink use LinkAsync/UnlinkAsync. Field access is now
  per right: position/rotation require the simulator's effective CanMove, size and every other
  property require CanModify, and every selected root must grant it. `ObjectEditPermissions` mirrors
  the flag checks with an owner/group mask fallback; Locked also requires self-ownership. A
  move-only transform sends position/rotation without scale and the library now gates that path on
  `EnsureCanMoveAsync` (new `PositionOnlyTransformUsesMoveRightsWithoutAModifyGate` wire test)
  instead of requiring modify. The General identity section resolves owner/creator UUIDs through
  `ResolveResidentNamesAsync` and renders them as accent-coloured profile links; clicking opens the
  profile and the standard `ResidentMenu` context menu opens on right-click. Actions are recorded as
  `object-edit-action` diagnostics. The Nearby Objects browser's context
  menu now starts with Edit… and double-clicking a row retargets the single open editor (unlike the
  old one-window-per-object behaviour and the official single build floater). Diagnostics:
  `/input openObjects` opens the browser for UI-Automation-driven tests, and `/input transform`
  accepts `ids` for a group delta.
  Live Ahern: a two-root selection showed every tab, loaded face 0 (texture UUID, offset T 655,
  scale 3.02/5, rotation 8192), fetched owner/creator/group, and kept every field read-only with
  Apply disabled. Double-clicking the "Tree" row in the nearby browser retargeted the open editor to
  Tree/local ID 491 and logged the retarget event. The final build showed Governor Linden and
  Alexandre Alexander as resolved link buttons; Shift+F10 on the owner link exposed the full resident
  menu (View profile, IM, Add friend, teleport actions, Report abuse, Block and copy actions), and
  invoking the link opened the Governor Linden profile window. Offline: 1,003 Avalonia + 1,214 core
  tests pass.
- [x] **Build move/rotate/stretch handles with plane drags and snapping (manipulator slices, 2026-12-13).**
  The World view's Move axes toggle (auto-enabled by every object Edit) draws the official gizmo on
  the prim selection. Move: X red, Y green, Z blue 50-pixel screen-constant shafts with cone heads at
  the single-root pivot or selection-bounds centre, a 10-pixel projected-segment hotspot and a
  camera-facing axis drag plane, plus three two-colour plane handles (YZ green/blue, XZ blue/red,
  XY red/green) offset 1.5 arrow lengths, flipped to the camera-facing quadrant, hidden below a 0.25
  camera/normal dot product and hit-tested with a 20-pixel quad hotspot. Rotate (mode box): three
  100-pixel rings with an 8-pixel band, hit-tested by projecting each 64-segment outline; drags orbit
  every root around the shared pivot and apply the world-space rotation after each root's own
  rotation. Stretch (mode box): the oriented selection box in the anchor root's rotation frame,
  unioning every selected prim's **composed world corners** (children store linkset-local transforms,
  so they are composed through the parent chain before the union), drawn as a wireframe with
  11-pixel corner boxes and six axis-coloured face handles. Corner drags use the unclamped
  screen-line parameter from the opposite corner (1 at the corner), clamped to 0.01–64× and applied
  uniformly about that oriented corner. Face drags intersect a camera-facing plane containing the
  face normal, adjust each root's local scale axis nearest the face direction by the world-space
  delta, and shift by half the delta so the opposite face stays fixed. Snap (toggle): move deltas
  quantize to 0.5 m, rotation to 5.625° detents (otherwise 1°), corner-stretch diagonals to the
  0.5 m build grid, and face-stretch sizes to the nearest 0.5 m.
  All modes use a dedicated position/colour program, the official two-pass depth draw (GREATER at
  0.35 alpha for occluded parts, LEQUAL at full alpha for visible parts) and hover/active
  brightening. Pointer press is intercepted before click action/grab/selection; drags update a local
  `RenderScene.AddOrUpdate` preview (position for move, position+rotation for rotate, scale about
  the opposite oriented corner or one local axis about the opposite face). Corner stretch also
  rewrites each linkset child's linkset-local position and size by the factor, because
  `TryGetRenderTransform` composes parent rotation/translation but not parent scale; move and rotate
  leave child locals alone because the parent transform already carries them. Face stretch rewrites
  every family member: its local axis nearest the face direction grows by the delta, and its local
  position shifts by half the delta expressed in its parent's frame (the root uses world space),
  matching `LLManipScale::stretchFace`'s per-node behavior. Release commits through
  `ApplyObjectTranslationDeltaAsync`, `ApplyObjectRotationDeltaAsync`,
  `ApplyObjectScaleDeltaAsync` (corner, with `UniformScale = true` and the library's linked-set
  flag) or `ApplyObjectFaceScaleDeltaAsync`; a rejection restores the preview. Handles are dimmed
  and non-interactive without the mode's rights (move, or modify for stretch). The top-centre
  readout shows X/Y/Z, the anchor Euler rotation in rotate mode, the scale factor and resulting size
  in corner-stretch mode, the face name/signed delta/resulting size in face-stretch mode, and the
  active axis/plane delta. Diagnostics:
  `/input {"action":"manipulator","enabled":true|false,"mode":"move"|"rotate"|"stretch",
  "modeIndex":0|1|2,"snap":true|false,"forceDrag":true?}` (`forceDrag` is a test-only capture
  override; the commit still uses the library permission gate), `/status.renderer.manipulator`
  (mode, snap, enabled/visible/canMove/canModify, hover/drag axes, planes, corners and faces,
  arrow/ring sizes, scale factor, face delta, pivot and pivot screen point, delta/rotation degrees,
  readout, last error, projected axis endpoints, ring aim points, plane centers, corner screen
  points, face screen points and one-metre face aim points, scale diagonal, plus vector fields as
  arrays, the box center/half extents, member count and farthest member), the `manipulator` event
  category, and the frame-loop `manipulator*` fields.
  Tests: 19 `WorldManipulatorMathTests` (screen-constant size, projection, hotspots, drag plane,
  ray/plane, pivot, translation, axis hit, ring hit, angle wrap/quantize, rotate-about-pivot, quad
  distance/snap, unclamped segment parameter, oriented bounds, face-scale clamp/one-sided shift,
  rotated face directions, child world-rotation composition and corner-diagonal snapping). Live Ahern: forced Z move drag showed Z 39.467 -> 39.889 with ΔZ
  0.422 m, then `ObjectNotOwned` and rollback; forced X-ring drag showed R 0/0/225 -> 30/0/225 (30°
  snapped) with a visibly rotated platform and rollback; XY plane drag showed Δ(-0.266, 0.022,
  0.000) m and rollback; snap moved ΔZ to exactly 0.500 m and snapped a 28.1° rotate to 28.125°
  (5×5.625°); a forced corner stretch drag showed S 1.300× and Size 11.86/6.32/0.42, then
  `ObjectNotOwned` and rollback; after the oriented-box rewrite the same camera-framed corner drag
  still previewed S 1.300× / Size 11.86/6.32/0.42 and rolled back. A forced +X face drag to the
  one-metre aim point showed Δ +1.000 m, Size 10.13/4.86/0.32 and a half-delta centre shift along
  the box's rotated +X direction, then `ObjectNotOwned` and rollback; with snap on the same drag
  quantized to Δ +0.875 m and Size 10.00/4.86/0.32. A 38-child Ahern linkset root (local 425) showed
  a compact oriented box (center 13.678/13.685/42.728 SL, half extents 3.317/3.059/3.055, farthest
  member 7.17 m); a forced 1.3× corner drag grew the box to half extents 4.313/3.976/3.971 (exactly
  1.300×), preview-scaled the child linkset-local positions/sizes, then `ObjectNotOwned` and
  rollback restored the exact box. The same root's +X face drag (+0.9997 m) kept Y/Z half extents
  unchanged while X half grew 3.3174 -> 3.8168 (exactly +0.5) and grew the root scale 1.000 ->
  1.9997, shifted the root -0.4998 along the face direction, and changed child 401's local X by
  +0.4998 and its nearest local axis Z from 0.7 to 1.6997; rollback restored everything exactly.
  `/world` now composes child `displayPosition` through the parent chain, so linkset children appear
  at their true distance instead of near the region origin. With snap on, the same corner drag's raw
  1.3 factor quantized to 1.284645: diagonal 10.89795, factor×diagonal = 14.000000 (nearest 0.5 m
  grid, error 8.4e-7), box half extents ×1.2846, then rollback. The first stretch live run exposed two bugs:
  `DistanceToSegment` clamped the factor at 1, and the readout used the unset translation anchor
  (X/Y/Z 0.000); both are fixed. The first face live run exposed a third: the drag plane and dot
  product mixed the SL axis with render-space vectors, so the aim point produced 0.161 m instead of
  1 m; the viewport now stores SL and render face axes separately. The linkset run exposed two more:
  `TryGetRenderTransform` returns an SL-space matrix (converting it again with
  `ToSecondLifePosition` produced a giant misplaced box), it composes parent rotation/translation
  but not parent scale, so corner/face preview must rewrite child linkset-local transforms; a first
  attempt that assumed parent scale would apply produced a box that was only partly scaled; and
  `CollectFamilies` keyed only by local id, so a neighbouring region's prim could join the family.
  Family collection and the box/preview parent lookups now use `(RegionHandle, LocalId)`, and
  unresolved parent chains are skipped instead of placing a child's local position as world space.
  Vector diagnostics also serialized as empty objects; `Pivot`, `DragDelta`, box center/half extents
  and the farthest-member position are now arrays. Near-edge-on rings (Y/Z from the test camera)
  hovered but refused the drag because the ray/plane intersection was unstable. Remaining:
  linked-part editing and Shift-copy; decoded-mesh/planar prims await the simulator echo because the
  dynamic preview path excludes them. Transform batches stay
  root-only with the library's linked-set flag, which is the official
  `SEND_ONLY_ROOTS | UPD_LINKED_SETS` path; the client-side per-child preview follows the official
  local manipulation code, while the simulator's linked-set result remains authoritative.
- [x] **Viewer input-control parity audit (2026-12-13).** Read-only comparison against
  `lltoolpie/lltoolgrab/lltoolfocus/lltoolselectrect/llviewerinput` found ten gaps. Fixed this round:
  first person no longer swallows Alt+WASD in the camera-key path (live: Alt+W moved the avatar
  5.87 m in 1.5 s, `heldCameraInput=None`, matching `key_bindings.xml`'s first-person map);
  entering mouselook clears the world selection and closes the open context menu
  (`LLAgentCamera::changeCameraToMouselook`); avatar/worn-attachment left picks no longer select a
  yellow bounds silhouette (camera tool semantics, `lltoolpie.cpp:433-458`); and a right-click that
  hits neither an object nor a particle owner opens **no** pie (official empty-sky path,
  `lltoolpie.cpp:1895-2018`) — live: sky press produced 0 `context-menu` events while a terrain
  press still produced the land menu. Also fixed: Ctrl now extends the selection like Shift, and
  `CLICK_ACTION_IGNORE` stays pickable while the manipulator/build toolbar is enabled
  (`lltoolselect.cpp:95`; `llvovolume.cpp:4758-4761`). Hover cursor priority now follows
  `LLToolPie::handleHover`: typed action first (Pay requires TakesMoney), physics on the picked part
  **or root without a CanMove gate**, touch on either, Disabled suppresses touch, HUDs show Hand.
  `/status.renderer.frameLoop.hoverCursor`/`hoverObjectId`/`hoverIsLand` expose the result, and
  `WorldViewportHoverCursorTests` pins the rules. Ctrl outside build mode now consumes a failed grab
  instead of falling through to camera focus (live: Ctrl+terrain left the camera focus/orbit
  unchanged, `grabRejection=no-pick`), while build mode still lets Ctrl extend the selection. Ground
  right-clicks resolve the parcel at the clicked point through `Parcels.GetParcelAtAsync` rather
  than always using the agent's current parcel (`LLToolPie::selectParcelAt`). Holding the right
  button during an Alt camera drag now pushes the avatar forward and suppresses the pie
  (`LLToolFocus`); live: `Camera drag forward held/released` pointer events fired, no context-menu
  event, and the movement controller reported stopped after release (the avatar then coasted on the
  downhill slope). Grab auto-rotation now matches `LLToolGrabBase`: while the projected grab point
  is inside width/20 of an edge it turns the avatar (following) or orbits the camera at 30°/s, and
  `ObjectGrabUpdate` is suppressed unless the projected point is inside the 24 px top / 6 px bottom
  band. Live: a forced grab projected at screen x=-13°, 14 edge samples accumulated 9° of rotation
  and the avatar heading changed (`-0.365,-0.931` → `-0.265,-0.964`); diagnostics expose
  `grabAutoRotateDegrees`, `grabSuppressedUpdates`, `grabTarget` and `grabPointScreen*`. Injected
  pointer moves now follow the real third-person grab path too (previously diagnostics could arm a
  grab but never move or rotate it). H/Shift+H focus/zoom-to-selection are bound (live: H moved the
  focus to the selected Box's exact position, Shift+H framed it at ~25 m). Ctrl+Z/Y undo/redo,
  Ctrl+Del delete-with-confirmation, Ctrl+E editor and Ctrl+D duplicate are now routed from the
  world selection; Ctrl+D still disconnects when nothing is selected. Live: Ctrl+E produced the
  `object-edit` window event, and Ctrl+D on a non-owned Box produced a clean
  `Duplicate rejected: ObjectNotOwned` diagnostic instead of a crash.
  The World zoom and flycam-FOV items are now fixed. Ctrl+8/9/0 run the official `LLZoomer` path
  (`menu_viewer.xml:738-764`) — 1.2x steps around 60° with the 5°/175° limits and the
  `LLCamera::getMinView/getMaxView` aspect clamp — instead of orbiting the camera. The flycam keeps
  its own `LLFlycam::mView` and its wheel scales that angle by 0.9 per scroll-up notch
  (`llagentcamera.cpp:2165-2180`); Ctrl+8/9/0 change the main camera angle even while the flycam owns
  the view, matching `setDefaultFOV`. The main pass, sky, water and mirror reflections, SSAO,
  selection outline, name-tag sizing, navigate marker, manipulator handles and click-action framing all
  use the frame's effective FOV. Live: Ctrl+0 60°→50°, Ctrl+8 →60°, Numpad8 →72°, Ctrl+9 →60° and
  effective FOV followed each step; a 170° request reported 126.9° effective under the 1.38:1 viewport
  clamp; the flycam wheel went 60°→54° while the main angle stayed 60°; Ctrl+8 in flycam took the main
  angle to 72° with the flycam still 54°, and exiting flycam restored 72°. Diagnostics: the
  `fieldOfView` input action (`degrees`/`flycamDegrees`/`multiplier`/`reset`), `/status.camera` FOV
  fields and the input response's `fieldOfViewDegrees`/`effectiveFieldOfViewDegrees`.
  The grab/camera cursor item is also fixed. `TryLockDragCursor` hides the cursor, warps it to the
  viewport centre and reads raw cursor deltas scaled back to DIP, matching `LLToolCamera`'s
  hide/moveCursorToCenter (`lltoolfocus.cpp:146,165,398,426,457`) and `GRAB_ACTIVE_CENTER`
  (`lltoolgrab.cpp:257-260,726`). Grabs choose the official mode from the picked flags:
  physical + CanMove → hidden centered grab; non-physical touchable → hand cursor, no hide; physical
  or character without move rights → `GRAB_LOCKED`, which sends no `ObjectGrabUpdate` and shows the
  no-entry cursor after the 2 px slop (`lltoolgrab.cpp:237-286,931-966`); a Ctrl grab on empty space
  holds UI_CURSOR_NO until release (`GRAB_NOOBJECT`, lltoolgrab.cpp:933-936). Arcball mouse steering
  stays on the visible absolute cursor because it uses absolute positions
  (`lltoolpie.cpp:2106-2183`).
  Live on the new offline grab fixture: green physical movable → `ActiveCenter`, `dragCursorLocked`
  true, a real 100.7 px cursor move (1.5 render scale) moved the grab target 0.755 m
  (0.0075 m/px), and release unlocked; orange touchable → `NonPhysical`, no lock; red physical
  without CanMove → `Locked`, no lock, `Grab locked: no move permission.` after 17 px, no updates.
  A Ctrl grab on empty sky reported `no-pick`, held `grabFailureCursor:true` through a move and
  cleared it on release. An Alt camera drag locked the cursor, a 100 px real move orbited the
  focus-local eye (5.544 m focus distance preserved), and release unlocked. The fixture gained
  `LIBFOPSLOP_WORLD_FIXTURE_GRAB=1`
  (launcher `-Grab`) with these three prims (local ids 300-302) so the paths stay testable offline.
  Diagnostics: `grabCursorKind`, `dragCursorLocked`, `grabFailureCursor`, and throttled
  `Locked cursor delta.` events. Injected `move` events bypass the raw path and use their logical
  positions (live: a 20 px injected move moved the active grab 0.15 m with the cursor still locked),
  so existing automation and the streaming-grab observer keep working.
  The right-click HUD/attachment item is fixed. A right-click first runs the screen-space HUD pick
  (when HUDs are visible), then the world pick; an own worn attachment or HUD produces
  `IsSelfAttachment` plus `AttachmentObjectId` and opens the attachment-self menu
  (`LLToolPie::handleRightClickPick`'s avatar/other-attachment/self-attachment order,
  `lltoolpie.cpp:1922-1993`). The executable `menu_attachment_self.xml` subset is Touch item (picked
  part and HUD face/ST/UV), Detach item (`ObjectDetach` on the linkset root via
  `DetachAttachmentsAsync`), Sit/Stand, Fly/Land, Stop animations and the two skeleton resets;
  wardrobe/inventory/favorites/material entries remain out of scope. Attachment selection now stops at
  the prim attached to the avatar instead of selecting the avatar (`ResolveSelectionRoot`). Live
  offline: right-clicking the fixture's top-left HUD requested the self attachment menu with
  `attachmentObjectId` 20202020…, Touch disabled (no handler), Detach enabled and an empty world
  selection. Live Ahern: right-clicking the self right-hand attachment reported
  `isSelfAttachment:true`, `attachmentObjectId` 5b2e78b0…, `selectionRootIds:[5b2e78b0…]` and the
  attachment-self entries; the event now logs both fields. Other residents' attachments still
  resolve to the owner avatar menu.
  The screen-space rectangle selection item is fixed. Build mode's left button now runs the inspect
  select tool instead of the pie/grab paths: a press tracks a pending click, a drag past the official
  5 px `SLOP_RADIUS` starts rectangle selection, a plain drag deselects all first, Shift adds and Ctrl
  (without Shift) subtracts on release (`LLToolSelectRect::handleHover`/`handleMouseUp` and
  `LLToolSelect::handleObjectSelection`; `llglsandbox.cpp`'s inclusive grow/shrink frustum cull). The
  UI overlay draws the official 1 px yellow outline with a 10% fill (red while subtracting), and
  candidates get `LLSelectMgr::updateSilhouettes`' light-blue highlight (red when subtracting).
  Candidates project each prim's oriented bounding box and skip avatars and worn attachments
  (reflection probes are not filtered: `SelectReflectionProbes` only gates picks), honour the 128 m
  `MaxSelectDistance`, and select through occluders. Already-selected roots are excluded from the add highlight, and only
  selected roots highlight while subtracting, like
  `selectHighlightedObjects`/`deselectHighlightedObjects`. Live offline: a 500x350 px plain drag
  highlighted and committed 9 roots (including the fixture's probe prims); a 3 px move released as
  a click selected the picked box on release (5 px slop); a Ctrl drag over a selected grab prim
  reported `subtract: 1 intersecting, 1 removed` with the red overlay; a Shift drag kept the
  existing root and added another. Diagnostics:
  `rectSelectActive`/`Engaged`/`Subtract`/`Candidates`/`Highlighted`/`CandidateIds`/`HighlightIds`/
  `Bounds`/`Commit`, and the press/move/release input actions now accept modifiers; the
  `rectSelect` action pins both corners (with `commit:false` to hold the overlay) so OS mouse
  motion cannot perturb an automated drag.
  The Edit Linked Parts selection item is fixed. The build bar gained an **Edit linked** toggle
  (`WorldViewport.EditLinkedParts`, Tools.EditLinkedParts). Click and rectangle selection then store
  the picked child prim instead of resolving to its linkset root (`LLToolSelect::handleMouseUp` passes
  the setting as `ignore_group` to `handleObjectSelection`); Shift/Ctrl toggle individual parts,
  silhouettes are extracted for exactly the selected parts, and rectangle add/subtract works on parts
  (`LLSelectMgr::updateSilhouettes`/`deselectHighlightedObjects` check `EditLinkedParts`). The
  manipulator box and pivot compose each part's world pose and the move gate now requires move **and**
  modify on the part (`selectGetEditMoveLinksetPermissions`). Move/rotate/stretch send one
  `SetPartTransformAsync` per selected part (parent-relative position/rotation, no linked-set flag;
  the library checks modify on the root), and the Object editor opens on the part with its
  parent-relative fields. `ObjectWorldPoseResolver` converts world deltas into the parent frame, with
  unit tests for rotated/nested parents. Live offline: linked selection of child 102 reported
  `selectedObjectIds`/`selectionFamilyIds` both `[102]`; a 500x350 rectangle selected 10 individual
  prims (including root 100 and child 101) with an identical family list; with the toggle off the same
  child resolved to root 100 with family `[100,101,102]`; the gizmo box/pivot sat on child 203's world
  pose (member count 1) and a forced X-axis drag previewed parent-local X 0.020 -> 0.023 before the
  offline commit reported `Not connected.`; `/input action=edit` opened the editor with roots `[203]`.
  Diagnostics: `editLinkedParts`, `selectionFamilyIds`, and `/input action=linkedParts`.
  The mouselook Alt+click item is fixed. Holding Alt in first person switches `LLToolCompGun` from
  the gun to the grab tool: pointer motion stops turning the view, a left press runs the grab/touch
  path at the free pointer (script-grabbed buttons still send the script click), and the Alt-started
  grab keeps the view frozen until release even if Alt is released first. Injected mouselook moves
  follow the same switch so agents can drag the grab with logical deltas. Live offline: Alt+left on
  the orange grab prim produced `objectGrabActive:true`, `grabCursorKind:NonPhysical`,
  `mouselookAltGrab:true`; the camera focus/orbit stayed at `[129,128,25]`/0/0.245 through an Alt
  move and an Alt-less move kept the grab active; release ended it. Diagnostics:
  `mouselookAltGrab` and `/input action=mouselook`. Remaining: none from the input-control audit.
- [x] **Remaining context-menu parity.** The PBR editor's texture/material pickers landed:
  `InventoryItemPickerWindow` browses the inventory from the system Textures (folder type 0) or
  Materials (57) folder, filters items by asset/inventory type through `InventoryPickerRules`, and
  returns the asset UUID. The PBR tab's four texture rows have **Pick…** buttons and the Base
  material row has Pick material…/Assign (`MainViewModel.AssignPbrBaseMaterialAsync` ->
  `ApplyMaterialAssetsAsync`, replacing the base material and clearing the override); the agent
  write action accepts `materialId` too. Live Ahern inventory: Textures folder 7 items, all
  pickable; Materials folder existed with 0 items for this account. Pathfinding "Show in Region
  Objects"/"Show in characters" is
  implemented: the object menu now offers both when `RetrieveNavMeshSrc` is granted, enabled by the
  `selectGetEditableLinksets`/`selectGetViewableCharacters` gates
  (`MainViewModel.ResolvePathfindingSelectionState`), and opens a read-only `PathfindingWindow`
  backed by RegionObjects/CharacterProperties that marks selected rows with `*`. `GET
  /pathfinding?kind=linksets|characters` exposes the same rows; the `contextMenu` diagnostics action
  reports the entries. Menu order/labels/predicates are unit-tested. Live Ahern: `available:true`,
  9 linksets with use/land impact/phantom/category/walkability fields, 0 characters; the live menu
  click path could not be exercised because the landing view had no pickable scene object at the
  sampled points, so gate behavior is covered by tests. Linkset-use editing and beacons are not
  implemented. Avatar "Dump XML" is now
  implemented: `MainViewModel.DumpAvatarXml` emits the `linden_genepool` document from the received
  appearance (visual-parameter bytes by transmission index plus texture-entry face UUIDs), writes it
  to `ViewerPaths.LogsDirectory/<account>/avatar_<name>_<id8>.xml`, and is offered on the self,
  other-avatar and attachment-self menus (menu_avatar_*.xml "Dump XML"). `GET
  /avatarxml?id=<uuid>&write=1` and `/input action=dumpAvatarXml` expose the same dump to agents,
  with `avatar-dump` diagnostics events. Live Ahern: the self avatar produced 253 parameter rows and
  one texture row and wrote
  `...\viewer\badcoder.resident\logs\avatar_badcoder_(badcoder)_bb20ed0c.xml`. Limitation: the
  client has no LLVisualParam dictionary, so params carry index+u8 instead of the official
  id/name/display/min/max/wearable fields. Build linked-part editing
  landed with the Edit Linked Parts audit item above, and Shift-copy is now implemented:
  Shift+dragging a Move axis (or plane) past the official 2 px slop sends
  `DuplicateObjectsAsync(..., selectCopies:false)` (the official
  `selectDuplicate(zero, select_copy=false)` in `LLManipTranslate::handleHover`'s `MASK_COPY` path),
  then the drag moves the originals and leaves the copies at their pre-drag position. Only translate
  drags copy; a rejected copy is announced and still lets the drag move the originals. Shift on a
  manipulator handle is checked before rectangle selection, so Shift elsewhere still rectangles.
  Live offline: Shift+press on the X axis started the drag with `ShiftCopy:true`; a 20 px move
  emitted `Shift drag copy requested.` for the selected prim; release reset the flags. The actual
  duplicate commit uses the library's existing live-tested duplicate path; a live end-to-end copy
  needs a build-enabled parcel (Ahern and Dore welcome areas are protected, canBuild=false).
  Scoping notes from the
  official tree: "Object profile" is `task_properties`, i.e. the Properties window we already have;
  there is no official Save-as linkset backup (only glTF Save As and save-back-to-task-inventory);
  "Show in …" are pathfinding list shortcuts requiring `RetrieveNavMeshSrc` plus
  `CharacterProperties`/`RegionObjects`; "Dump XML" dumps avatar appearance archetype XML to the
  logs, not prim/scene XML. Shape parameters have now landed too (next bullet); sphere/torus share
  the same volume block, so the remaining Object-tab gap is live write verification, not UI.
  The PBR editor's serialization layer is now implemented. `PbrMaterialOverrideCodec` models a
  complete face override (three-state textures, transforms, factors, alpha mode/cutoff,
  double-sided) and encodes the official document: epsilon-nudged default factors, the
  `ffffffff-…` cleared-texture sentinel, UUID image URIs with textures/images arrays, the
  duplicated occlusion entry for ORM materials, `KHR_texture_transform`, and the
  `override_alpha_mode`/`override_double_sided` extras; decoding snaps the sentinels back and
  preserves whether default OPAQUE/single-sided values were explicit. `PbrMaterialMerge` applies
  the simulator's override delta over a fetched base asset
  (`LLGLTFMaterial::applyOverrideLLSD` semantics). `GET /pbr?object=<uuid>&codec=1` now returns the
  merged `effectiveJson` per face. Eleven unit tests cover encode/decode/merge. The Object editor
  now has a **PBR** tab: it loads the base asset + streamed delta (`MainViewModel.LoadPbrFaceMaterialAsync`),
  edits base color, metallic/roughness, emissive, alpha mode/cutoff, double-sided and the four
  texture slots (Inherit/None/Texture UUID; transforms preserved), applies the encoded document to
  every selected object's face (`ApplyPbrFaceMaterialAsync`) and clears overrides; faces without a
  base material are refused and disable the controls. `POST /input action=pbrOverride` provides the
  same write path for agents with codec validation, and load/apply outcomes are recorded as
  `pbr-material` events. Live write verification for both PBR and shape parameters still needs a
  build-enabled owned object. A live Ahern attempt found the renderer's PBR asset fetches returning HTTP 403
  for the sampled material ids and no editable PBR face under the landing area, so the tab's load
  path ran only against the no-base-material diagnostic in this session.

- [x] **Shape parameter editor (2026-12-13).** The Features tab now edits the complete
  ObjectShape volume block through `MainViewModel.ApplyObjectShapeParametersAsync` ->
  `SetShapeParametersAsync`: path cut begin/end, slice begin/end, hollow, hole shape, twist
  begin/end, taper X/Y, top shear X/Y, hole size X/Y, revolutions, skew and radius offset, plus
  read-only PathCurve/ProfileCurve bytes. `ObjectShapeParameterConversion` maps display values to
  the wire quanta read from `llvolumemessage.cpp`: cut/hollow 0.00002, scale/shear/taper/twist
  0.01, revolutions 0.015, the inverted PathEnd/ProfileEnd packing (`50000 - value/quanta`) and
  the inverted PathScale packing (`200 - value/0.01`); shears are signed bytes stored in the
  unsigned record fields. Twist is a fraction of 180° on linear/flexible paths and of 360° on
  circular paths, and the scale fields are labelled/displayed as top size for box/cylinder/prism
  (1 - scale), dimple for spheres and hole size for torus/tube/ring, matching llpanelobject.cpp.
  The hole-shape combo writes the ProfileCurve high nibble while
  preserving the profile low nibble. The editor reads the observed `snapshot.Shape`, refuses while
  it is absent, disables the block for sculpted prims (the official MI_SCULPT branch hides every
  shape control), and gates every control on effective modify rights. `POST /input
  action=shapeParams` exposes the same display-unit write path to agents (omitted fields keep the
  observed value) and returns the wire block; `/object?id=` reads it back. Nine conversion tests
  (inverted ends, hollow/hole size, top-size inversion, signed shear, twist maxima, taper/skew/radius,
  revolutions, hole nibble) join the Avalonia suite (1,073 passing). Live Ahern: the edit window
  opened on a worn attachment with the new panel; it showed cut 0/1, hole size 1, revolutions 1,
  curves 0x20/0x05 and every shape field read-only, with **Apply shape parameters** disabled
  because the attachment's owner mask lacks Modify (`shapeParams` returned `ObjectNotModifiable`).
  A writable test still needs a modifiable owned object, which Ahern/Dore's protected land prevents
  creating; the write shares the existing ObjectShape edit transaction with the primitive-kind
  switch.

- [x] **Official debug beacons (2026-12-13).** `WorldViewport` now renders
  `LLViewerObjectList::renderObjectBeacons` (`llglsandbox.cpp:706-796`): the depth-disabled
  25%-alpha pass with the 2 m X/Y cross, 50 m Z line and 0.1 m cube, then the depth-tested crisp
  0.5 m cross and cube, plus the LLHUDText label (z-compare off). Lines are camera-facing ribbons
  width-sized in screen pixels and drawn through the selection shader with `uThickness=0`; labels
  reuse the hover-text rasterizer and name-tag batch. The pathfinding window's **Show beacons**
  checkbox feeds matched rows through `MainViewModel.RequestDebugBeacons` (blue linksets, red
  characters). `POST /input action=beacon` adds a marker at region-local `x`/`y`/`z` or an observed
  `objectId` with `label`, `color`/`textColor` (RRGGBB/A), `width`, `seconds` (0 = until cleared)
  and `clear:true`; status exposes `debugBeaconReady/Count/Vertices/Min/Max/CrispNdc*`. Two units
  bugs found during live verification: cross offsets must be converted from SL Z-up to render
  Y-up per endpoint, and `_currentFieldOfView` is radians, not degrees (the first meant a dot,
  the second a sub-pixel ribbon). Fixture A/B at eye (125,128,45): the full magenta cross and
  label appeared, `debugBeaconVertices=180` (15 segments × 6 vertices × 2 passes), and clear plus
  the 1-second expiry returned the count to 0. The six-view render regression still passes with no
  beacons active (largest mean 0.365 on reflection, within tolerance). Five `WorldDebugBeaconTests`
  cover the segment layout, crisp extents, pixel-width ribbon math, degenerate segments and
  defaults; 1,078 Avalonia tests pass. This overlay is the rendering primitive for the Beacons
  window categories, which landed in the next bullet.

- [x] **Beacons floater categories (2026-12-13).** The View > Beacons window (Ctrl+Alt+Shift+N,
  `showBeacons` action) now ports `floater_beacons.xml`/`llfloaterbeacons.cpp`: Beacons master
  switch, width 1–16, and Physical, Scripted, Touch only, Sound sources, Particle sources and Media
  sources checkboxes, with Scripted/Touch mutually exclusive.
  `WorldBeaconCategoryScanner` scans `Objects.GetObserved()` once per world tick while the window is
  open and applies the pipeline predicates (`renderPhysicalBeacons`, `renderScriptedBeacons`/
  `renderScriptedTouchBeacons`, `renderMOAPBeacons`, `renderParticleBeacons`, and the audio-source
  loop): green physical, red scripted/touch, white media, light-blue particles, yellow sound, all
  at alpha 0.5 and no labels (matching `addDebugBeacon(..., "")`). Scripted/touch mark roots only;
  physical/media/particle/sound include linkset children with composed region positions (no
  inherited scale, avatar-parent/attachment subtrees skipped). Beacons exist only while the window
  is open, matching the pipeline's `instanceVisible("beacons")` gate. `beaconCategories` drives the
  same options headlessly and returns the scan count plus up to 32 positions. Rendering
  optimizations after live measurement: ribbons are bucketed by colour/pass (761 scripted beacons
  → 2 draw calls), only beacons inside draw distance and the view frustum are built (unculled cost
  was ~58 ms/frame), and the nearest 256 visible markers are kept. Status exposes
  `debugBeaconRenderedCount/DroppedCount/CulledByDistance/CulledByFrustum/DrawGroups/BuildMs/
  DrawMs`; a live 167-visible-marker frame measured ~8.5 ms build + ~3.5 ms draw. Six scanner tests
  cover category predicates, linkset composition, root-only scripting, avatar/attachment skips and
  disabled states; 1,084 Avalonia tests pass. Live Ahern: the window opened via the action, its
  UIA checkboxes toggled Physical (30 beacons) and Scripted (724 beacons), and the captured
  pavilion view showed the red crosses with two batched draws.

  **Highlights mode (2026-12-13).** The window now also has a Highlights checkbox: it feeds the
  distinct `ObjectId`s carried by the category beacons to `WorldViewport.SetCategoryHighlights`
  (nearest 128), which extracts their triangles with `WorldSelectionGeometry` and draws them
  through the selection shader with `uThickness=0`, 50%-alpha red, LEQUAL depth, depth writes off
  and back-face culling on — the port of `pipeline.cpp` renderHighlights -> `LLFace::renderSelected`
  (`LLGLSPipelineAlpha` only enables blending; the renderer's normal culling still applies). The
  set comparison avoids re-extracting on the once-per-second rescan. Both the highlight and the
  selection static caches now key on the `_meshUploads` serial instead of `WorldMesh.Generation`:
  the generation is the region id and never changes across streaming rebuilds, so an extraction
  made against an early partial mesh stayed pinned (observed as a 216-index highlight in one run).
  The extractor also pre-filters packed cells by their pick tables and matches per-vertex pick tags
  against a precomputed object-index set, so re-extracting after an incremental cell upload does
  not hash a Guid per triangle or scan cells that cannot contain a selected object. The
  bounds-fallback pass captures the scene only when a selected root's own triangles are absent,
  rather than on every re-extraction. Status adds
  `categoryHighlightObjects/categoryHighlightIndices/categoryHighlightStaticExtractions` and
  `beaconCategories` accepts/returns `highlights`. Live Ahern A/B (forced daytime, scripted
  category): 40,218 pixels changed with a visible red tint on the scripted furniture (20,373 after
  the culling fix); physical highlights changed 242,193 pixels at the underwater vehicle view;
  toggling the UIA Highlights checkbox drove `categoryHighlightObjects` 128 → 0 → 128. The
  serial-keyed run kept 128 objects / 35,103 indices through static uploads 73→74, and the
  extraction counter advanced 2→3 exactly with that upload; a selected scripted object kept
  11,880 selection indices across upload 85→86. 1,091 Avalonia tests pass (category beacons now
  carry their object id).

- [x] **Editable object permissions (2026-12-13).** The in-world Object properties window now has
  the official `LLPanelPermissions` edit rows below the read-only matrix: **Share with group**
  (sets Group Move|Modify|Copy together), **Anyone: Move/Copy**, and **Next owner:
  Modify/Copy/Transfer**. `ObjectPermissionEditRules` ports the enable gates: self-owned, or
  group-owned under the active group with GP_OBJECT_MANIPULATE (1 << 38); everyone move needs owner
  move, everyone copy needs owner copy+transfer, next-owner modify/copy need the base mask bits, and
  next-owner transfer needs next-owner copy. Each click calls
  `MainViewModel.ApplyObjectPermissionAsync` -> `Objects.SetPermissionsAsync`
  (`ObjectPermissions`); failed changes re-sync the checkboxes with the last readback. The window's
  rows now carry unique `Change …` automation names so they do not collide with the read-only
  matrix. Diagnostics: `/input showObjectProperties id=` opens the window, and
  `/input setObjectPermission id= field=owner|group|everyone|nextOwner permissions=move,copy,… enabled=`
  drives the same path and returns `permission.updated/error`. Library fix found live: the
  root-object gate rejected every worn attachment because its root is parented to the avatar; the
  controller now accepts a linkset root whose parent is the self avatar (via a new
  `SelfAvatarLocalId` delegate) while still rejecting child prims. Five rule tests (ownership, group
  power, mask gates, group sharing) pass. Live Ahern: the window showed all six editable rows with
  the expected gates for the account's no-modify attachment; enabling everyone move now reaches the
  simulator and times out as `ObjectPermissionsReadbackTimeout` (the item ignores permission
  changes), instead of the old `PermissionsRequireRootObject`. 1,089 Avalonia + 1,225 core tests
  pass.

- [x] **Sale editing in Object properties (2026-12-13).** The properties window now has the official
  sale controls: **For sale**, **Price (L$)**, **Sell as** (Original/Copy/Contents) and **Save
  sale**, backed by `MainViewModel.ApplyObjectSaleAsync` -> `Objects.SetSaleInfoAsync`
  (ObjectSaleInfo). Gates mirror `LLPanelPermissions`: self-owned, or group-owned under the active
  group with GP_OBJECT_SET_SALE (1 << 39), plus owner transfer; this client's library also requires
  owner modify and a root object. The library already rewrites Buy/Touch across the linkset when
  the for-sale state flips and confirms properties. Failed saves re-sync the fields from the last
  readback. Diagnostics: `/input setObjectSale id= type=notForSale|original|copy|contents price=`
  returns `sale.updated/error`. New rule test for the set-sale power. Live Ahern: all four controls
  rendered disabled for the account's no-modify attachment, and `setObjectSale` returned
  `ObjectNotModifiable`; a successful sale needs a modifiable owned object. 1,091 Avalonia tests
  pass.

- [x] **Render allocation profiling and HUD overlay throttle (2026-12-13).** The live Ahern crowd
  frame was profiled at quality 1: render CPU ~40–55 ms, scene ~20–29 ms, mesh upload ~5–8 ms, and
  ~0.5–0.75 MB allocated per frame. `renderScale` (0.5-1.0 scene target) is a new perf A/B action;
  half resolution changed 8.2 → 8.6 FPS in the same view, so the frame is CPU-submission/upload
  bound rather than GPU raster bound (FPS is also compositor-sensitive; foregrounding the window
  roughly doubled it, so benchmarks must activate it). New last-frame stage allocation counters
  (`frameLoop.sceneAllocatedBytesLastFrame`, `meshUpload…`, `particle…`, `hud…`, plus static/self
  avatar/remote avatar/flexible/HUD-mesh upload splits) traced the churn to `UpdateHudMesh`: the
  wide scene revision changed almost every frame, so the HUD overlay rebuilt from a full
  `Scene.Capture()` each time (340–540 KB/frame). Fixes: HUD rebuilds are capped at 4 Hz (immediate
  on a region/self-avatar/aspect change), and `WorldScene.CaptureHud` now captures only the self
  avatar and its HUD attachment subtrees (ancestors included, unrelated prims/avatars/skins
  excluded) instead of the whole scene. Live after: most frames allocate <100 bytes; a rebuild
  frame ~0.33 MB (down from ~0.57 MB), and the worn HUD panel still renders. Hover-text collection
  also had a full-capture-per-revision path; it now rescans ids at most once per second and resolves
  current objects by id (positions still update). New `CaptureHudIncludesOnlyTheSelfAvatarAndItsHudSubtrees`
  test; 1,090 Avalonia tests pass, and all six render-regression views (including `hud`) still
  pass. Deeper CPU-submission/static-batch merging remains open.

- [x] **World chat bar hidden until Enter.** The World tab's nearby-chat bar is now bound to
  `MainViewModel.WorldChatOpen` (false by default), so it no longer covers the bottom of the 3D view
  until needed. Enter from the world sets the property before focusing; a successful send clears the
  line and folds the bar away; Escape folds it away without sending (the draft survives for the next
  open); a property-change hook returns focus to the viewport so movement keys are not routed into
  the hidden text box. `worldChat` reports `open` in addition to `text`/`focused`/`canSend`. Live
  Ahern: initial `open:false`; `key key=Enter` produced `focused:true, open:true`; typing and Enter
  sent "world chat hide live test" (own Nearby line confirmed in `/chat`) and returned
  `focused:false, open:false`; Escape closed with the draft retained. The diagnostics `key` action
  now raises injected key events on the source control — the window tunnel handlers still run first —
  instead of raising only on the window, which previously never reached control-level KeyDown
  handlers such as the world bar's Enter-to-send (the response's `handled` flag had masked this).
- [x] **World-view chat bar at the bottom of the screen.** Implemented a themed nearby-chat bar
  docked to the bottom edge of the 3D World tab (`WorldChatBar`/`WorldChatComposer`, always
  visible). Enter from the world focuses the bar without switching tabs (the old behaviour switched
  to the Chat tab); Enter in the bar sends through the normal nearby-chat path (channels, gestures,
  commands) via `MainViewModel.SendWorldChatAsync`, which saves and restores the selected
  conversation and its draft, then clears the bar. Escape returns focus to the viewport, and the
  window tunnel handler also handles Escape when the bar is focused so injected-key diagnostics
  behave. Typing is gated by the existing text-entry check, so movement/camera/gesture keys do not
  fire. `worldChat` input action: `text` sets the bar, `focus:true` selects the World tab and
  focuses it, `send:true` sends, and the response reports text/focused/canSend. Live Ahern:
  `focused:true` after `key key=Enter`, Escape focused false, sent "world chat bar live test"
  appeared as an own Nearby message and the bar cleared. 941 Avalonia tests pass.
- [x] **Inverted mouse pitch.** Mouselook, flycam and third-person/Alt-drag orbit now raise the view
  when the pointer moves down (`deltaY` positive): the mouselook/flycam pitch terms add the delta,
  the orbit delta is no longer negated, and `WorldSceneTests.FlycamMousePitchIsInverted` pins the
  direction. Yaw and dolly are unchanged; this intentionally diverges from the official mouse
  binding at the user's request.

## Static rebuild invalidation round (2026-12-12)

- [x] **Linked-child updates no longer clear the whole static cache.** `MarkObjectStaticCellsLocked`
  used to treat every child-prim update as unknown (`ParentLocalId != 0`) and bump the static-cell
  epoch, so one child edit forced `WorldStaticCellCache.BeginBuild` to drop all 64 cells. In a busy
  region whose mesh LOD/geometry updates arrive for linkset children, the renderer never converged:
  live Ahern rebuilt 8 cells (~813k vertices, 326 MB, 3.1 s static-object phase) every few seconds.
  The scene now resolves a child's world origin through its parent chain
  (`TryResolveWorldPositionLocked`, the same local*parent composition as
  `SecondLifeCoordinates.ResolveRigidTransform`) and marks only the old and new containing cells.
  Children can stream before their parent, so an unresolved chain marks the linkset-local fallback
  cells the builder uses, and a parent add/remove walks the descendant subtree
  (`MarkChildStaticCellsLocked`) to invalidate the resolved and fallback cells. Only reparenting and
  bulk operations (clear/replace/translate) still clear every cell.
  Diagnostics: `renderer.scene.updates` now carries `StaticCellEpochBumps`,
  `StaticCellUnresolvedChildMarks` and `StaticCellMarks`. Live Ahern after the change: the epoch
  stayed at the two bulk bumps for the whole session (was +99 from late-arriving linksets), the
  static-object phase dropped to ~110–500 ms and cells were reused (4–6 per build); during the
  initial streaming burst the interval was ~86–99 ms and it improved as the region settled. The
  earlier session with only the first half of the fix measured 8.2 → 13.7 FPS and scene CPU
  59.6 → 32.9 ms. The fixture is unchanged (p50 16.69 ms, scene 1.06 ms) and all six regression
  views pass. Tests: `WorldSceneTests` covers cross-cell child resolution, same-cell updates, the
  orphan fallback, parent-arrival subtree invalidation, parent removal and the existing bulk-clear
  paths; 940 Avalonia tests pass.
- [x] **Draw-batch diagnostics for agent triage.** `/batches` accepts
  `?kind=static|self|remote|flexible`, narrowing both the totals and rows to one mesh, and each row
  now carries the material tint colour, texture scale/offset/rotation and normal/specular texture
  ids in addition to the texture/alpha/flags it already reported. This makes it possible to tell
  whether the tiny batches reported by `sort=smallest` share a real material or differ in a field
  the old row hid. Live Ahern sample: 766 flexible batches for 5,476 triangles (239 distinct
  materials, 758 tiny), plus roughly 2.4k static batches. The tiny tail is dominated by Blend
  slots that `BuildBatchSet` intentionally keeps per-slot (each face is an alpha-sort unit, like
  `LLDrawPoolAlpha::renderAlpha`), not an accidental split; several avatar-material texture scales
  are very large (e.g. 8.6e6), which is expected for mesh UV compensation but worth remembering
  when judging merge candidates.

## Renderer parity audit round 2 (2026-12-13)

A second read-only audit compared the main render path against `newview`/`llrender`. One item landed
and four are recorded with source references:

- [x] **Terrain detail is per patch, not per draw distance.** The static build chose one render
  stride for every patch from the draw distance and applied it to the whole region, so at the
  fixture's 128 m draw distance the ground under the camera was built on a 2 m grid (4 m at 192 m),
  flattening small terrain features. `WorldMeshBuilder.TerrainDetailStepForDistance` now ports
  LLPatchVertexArray's render-level table with `DEFAULT_DELTA_ANGLE 0.15` over 1 m per grid
  (llsurfacepatch.cpp:1015-1054): under 26.7 m keeps the 1 m grid, 26.7–53.3 m uses 2 m, and
  beyond that 4 m. The 4 m cap is deliberate until edge stitching exists, because our patch builder
  only welds shared edges at equal steps (the viewer's 8/16 m strides would open T-junctions).
  `WorldTerrainGeometryCache` already keys on the step, so near and far patches cache independently.
  Density-24 fixture: static vertices 248,768 → 239,648, visible static triangles 51,098 → 34,394,
  and the terrain build phase 58 → 44 ms, while the near ground gained detail. All six regression
  views still pass (largest delta: reflection mean 0.365, well under tolerance), so the baselines
  did not need replacing. Tests: `TerrainDetailTests` pins the distance thresholds and the NaN
  fallback, and `WorldSceneTests` covers near detail at long draw distances and far coarsening.
- [x] **Parcel ban/access lines now render.** `ParcelCollisionReceivedEvent` carries the collision
  reply's `RegionHandle` (and the public `ParcelCollisionSequenceIds`), the view model converts the
  64x64 blocked-cell bitmap into a `WorldParcelBanLines` state placed at the region's scene offset,
  and `WorldViewport.BanLines.cs` ports `writeSegmentsFromBitmap` (XOR south/west edges on a 65x65
  grid, shared edges cancel) and `renderCollisionSegments`/`renderOneSegment`: vertical walls from
  the terrain to +50 m, or +5000 m for a banned sequence, with the official 5–13 m alpha ramp
  around the avatar, 2 m UV tiling for the diagonal stripe band, depth test on and depth write off,
  cull off, drawn after particles. The 10-second `ShowBanLines` window is enforced; state clears on
  region transitions and session end. Textures are procedural stand-ins for the viewer's local
  `world/NoEntryLines.png` / `NoEntryPassLines.png` (yellow blocked / green pass, matching the band
  layout; the pass image omits the painted "L$" glyphs). Diagnostics: the `banLines` input action
  injects a synthetic block (`mode=blocked|pass|banned`, `cellX/cellY/cellWidth/cellHeight`,
  `clear=true`) since the fixture has no simulator to refuse entry; `/status.renderer.frameLoop`
  reports `banLineReady/Visible/Banned/Segments/Vertices`. Offline fixture: a 4x4-cell block
  produced 16 boundary segments / 78 visible vertices, yellow blocked, green pass, 5000 m banned
  walls, and expired to invisible after ten seconds; screenshots `agent-temp/ban-lines-*.png`.
  Tests: `WorldParcelBanLinesTests` covers LSB-first packing, one-cell edge extraction, shared-edge
  cancellation and the empty bitmap; 930 Avalonia tests pass.
- [x] **Classic hair/skirt transparent three-pass draw.** Hair and skirt faces are marked
  `WorldSurfaceMaterial.AvatarTransparent`; the main-view transparent pass applies
  LLViewerJoint's sequence (llviewerjoint.cpp:95-130): above `MIN_PIXEL_AREA_3PASS_HAIR` (64x64 px,
  from the batch's projected bounding radius) a colour pass with depth writes and culling off, a
  depth-only pass with the colour mask off, and a second colour pass; below it, an inside
  front-culled pass and an outside back-culled pass that writes depth. `DrawBatch` gained an
  `avatarTransparentPass` override for the blend/depth/cull/colour-mask state, the cull mode is
  restored to back afterwards, and mirror/probe captures keep the single-pass draw like
  `sReflectionRender`. `drawStats.avatarTransparentThreePassBatches`/`TwoPassBatches` report the
  last main pass. Live Ahern: 2 three-pass batches on screen; 933 Avalonia tests pass.
- [x] **Legacy TextureEntry emboss bump.** Materials already carried the `Bump` byte (1-3); the
  shader now uses it for classic materials with no normal map or PBR data. Instead of generating
  separate brightness/darkness textures like LLDrawPoolBump, the fragment shader samples the
  diffuse texture's luminance at four neighbouring texels (using the uploaded texture's texel
  size as `uBaseTexel`) and builds a tangent-space normal, with darkness (2) flipping the polarity
  and both (3) using a softer strength; `cotangentFrame` then maps it into world space, with the
  old profile fallback left untouched. New uniforms are cached through the material-uniform slots.
  Diagnostics: the `legacyBump` input action (`mode` 0-3) forces a mode for A/B captures and
  `drawStats.legacyBumpOverride` echoes it; `/materials?feature=bump` located 54 objects / 2,425
  bump faces in Ahern. Live A/B: brightness vs darkness captures changed 37.75% of pixels
  (mean 30), proving the path is active; mode 0 restores the material's own values.
  933 Avalonia tests pass.
- [x] **HDR scene target and tonemapping.** The official defaults to HDR with ACES tonemapping
  (mix 0.7) and `RenderExposure` (settings.xml:16718/10384/10395, pipeline.cpp:7294-7303,
  postDeferredTonemap.glsl:38-52), so bright surfaces roll off instead of clipping. The scene
  target can now be RGBA16F (`EnsureSceneTarget`/`CreateSceneTarget`), the world and sky shaders
  write linear colour under `uHdrScene`, refraction/water/reflection/probe samples decode the
  scene copy through `decodeSceneColor` (a no-op in HDR), and the post shader applies exposure,
  ACES Hill (mode 1) or Khronos Neutral (mode 2), `tonemap_mix` (0.7) and the sRGB encode when
  `uLinearInput > 0`. Bloom uses the HDR threshold (1.0/0.5) when the target is active and the
  LDR threshold (0.9/0.1) otherwise. The preference is `WorldTonemap` (Preferences > World, off by
  default) and the `tonemap` input action drives enabled/mode/exposure/mix for live A/B; the
  status frame loop reports `hdrTonemapRequested`/`hdrSceneActive`/`tonemapMode/Exposure/Mix`.
  ANGLE finding: `glTexImage2D` with `internalFormat=RGBA16F` and a null data pointer still
  validates the external type on Intel D3D11; passing `GL_UNSIGNED_BYTE` left the texture
  incomplete (`GL_FRAMEBUFFER_INCOMPLETE_ATTACHMENT`, status 0x8CD6) while `GL_HALF_FLOAT`
  succeeds. GPUs that still reject the format fall back to RGBA8 and log "Scene target format
  unsupported". Live Ahern: RGBA16F active, exposure 1 vs 4 moved mean luminance 26.7 → 47.7
  (tonemap off: 30.2), water/reflections intact; fixture regression passes and the LDR path
  stays the default. The HDR encode now uses srgbF.glsl's exact piecewise `linear_to_srgb`
  (1.055·pow(c, 0.41666) − 0.055 with the 12.92 linear toe) instead of the pow(1/2.2)
  approximation; the LDR path keeps the historical approximation so existing baselines hold.
  940 Avalonia tests pass.
- [x] **Dynamic exposure (eye adaptation).** Implemented with the official parameters
  (`generateLuminance`/`generateExposure`, pipeline.cpp:7128-7239, 8054-8056; exposureF.glsl;
  tonemapUtilF.glsl:121-151): coefficient 0.175, speed error 0.1, speed target 2 s, exposure range
  `1/(sqrt(2.2)*2)` … `sqrt(2.2)*2` (≈0.337…2.966). The post tonemap multiplies `RenderExposure`
  (our `uExposure`) by the sampled 1x1 exposure map. ANGLE rejects `glGenerateMipmap` on RGBA16F
  with `INVALID_OPERATION` (0x502), so instead of the official 32x32→mip chain the luminance shader
  averages an 8x8 grid over the same centre-60% window (with the downward nudge and the
  diffuse-luminance 0.5 scale for non-sky pixels) into one 1x1 texel in a single pass; the exposure
  pass ping-pongs 1x1 RGBA16F textures for temporal history and samples the luminance texel
  directly (no mip sampling, so the compatibility shaders stay ES 1.00-safe). Diagnostics:
  `frameLoop.autoExposureActive` and the on-demand `exposure` input action, which requests a
  render-thread `glReadPixels` of the 1x1 map and returns `{active, value}` (the read stalls, so it
  is not per-frame). Live Ahern night: `autoExposureActive:true`, value settled 2.93→2.91 (near
  expMax), screenshot mean luminance 20.2 versus 9.5 with fixed exposure 1 and 24.1 for the LDR
  legacy path; the scene looks properly exposed instead of near-black. The official
  `RenderHDREnabled` still defaults to 1 while our `WorldTonemap` preference stays off by default,
  since making it on would change stored regression baselines.

- [x] **Contrast adaptive sharpening (CAS).** Ported from `LLPipeline::applyCAS`
  (`pipeline.cpp:7477-7529`) and `CASF.glsl`. When the HDR tone-map path is active and the sharpness
  is above zero, the post pass now renders tone-mapped *linear* colour into a full-resolution
  RGBA16F target (`uLinearOutput` skips the sRGB encode, exactly like the official tonemap with
  `gamma_correct=false`); a second pass ports CASF's non-scaling 3x3 filter with
  `CAS_BETTER_DIAGONALS` and the per-channel `CAS_SLOW` weights, the `CasSetup` sharpness curve
  (`sharp = -1/mix(8, 5, sat(sharpness))`), point-sampled texel centres, and then applies
  `linear_to_srgb` itself. The LDR path never CASes, matching the official `hdr` branch. The exact
  reciprocal is guarded for black pixels (0/0), which the reference avoids through its approximate
  reciprocal. Decisions: shipped **off by default** (`ViewerSettings.WorldCasSharpness = 0`) so the
  six stored regression baselines keep their look; the Preferences > World "Sharpening (HDR post)"
  choice offers Off/0.2/Official 0.4/0.7/1.0, and the `cas` input action sets it live
  (`enabled`, `sharpness`; default 0.4). `/status.renderer.frameLoop` reports `casSharpness` and
  `casActive`. Fixture verification: `casActive:true` with `hdrSceneActive:true`, on/off captures
  differ (mean 1.26, 1.3% of samples at 0.4), sharpness 1.0 still renders a full image (mean
  luminance 144.7, no NaN/black), and disabling the tonemap flips `casActive` false. 953 Avalonia
  tests pass.

## Input interaction round (2026-12-13)

A read-only comparison against `newview`'s tools and menus found five gaps. The three small ones
landed:

- [x] **Official global chords.** Alt+Shift+S toggles sit/stand (`LLSelfToggleSitStand`),
  Alt+Shift+A stops the avatar's animations, Ctrl+R toggles always-run and Ctrl+Shift+H teleports
  home, matching `menu_viewer.xml`'s accelerators; the World menu now carries Teleport home and
  Set home to here, the latter writing the current position and heading through
  `AgentClient.SetHomeLocationAsync`. The F1 shortcut list includes the new chords. Preferences
  also accepts the official Ctrl+P accelerator and Exit accepts Ctrl+Q (menu_viewer.xml), while
  Ctrl+, and Ctrl+D remain.
- [x] **Pay is offered for residents and money-taking objects.** Other avatars get the
  `menu_avatar_other.xml` Pay entry, and any part or linkset root with `FLAGS_TAKES_MONEY` gets
  Pay even when its click action is not Pay (`EnablePayObject`, llviewermenu.cpp:7097-7116); the
  dialog action now passes `isObject: false` for avatars.
- [x] **Land context menu.** A ground right-click now resolves the agent's current parcel
  (`MainViewModel.ResolveLandInteraction`, the synchronous stand-in for `LLToolPie::selectParcelAt`)
  and adds About Land…, Buy This Land… (with the sale price) and Buy Pass… (with the pass price)
  when the parcel is not agent-owned and carries the matching flags, before Sit here/Zoom. About
  Land reuses the existing window; the two purchases confirm through `ConfirmAsync` and then call
  `ParcelClient.BuyParcelAsync`/`BuyPassAsync`, so no purchase happens without a dialog. Live Ahern:
  right-clicking protected ground recorded `AboutLand, SitHere, ZoomIn` in the context-menu
  diagnostics (no buy entries on non-sale public land). Tests cover the full entry order, labels and
  the owned/not-for-sale suppressions; 935 Avalonia tests pass.
- [x] **Hover tooltips (LLToolPie::handleToolTip).** The throttled hover pick now publishes an
  object/land target with its pointer position; the view model resolves the official text — object
  name with the `L$price: ` prefix when for sale or `(no name)` (TooltipPrice/TooltipNoName),
  attachment → wearer's resident name, avatar → display name, and `Land: name` / `Owner: owner`
  with Public/(Group) forms for land, gated by `ShowLandHoverTip` (default off). Object identity
  comes from `RequestObjectPropertiesFamily` (cached, one request per object per minute; the old
  radar/observed properties are fallbacks), and resident owner names resolve through the name
  service into a small cache. The shell draws a click-through dark overlay at the pointer (not an
  Avalonia ToolTip: a popup steals pointer-over and broke the hover state) and re-resolves it twice
  a second so late property/name replies replace the placeholder. The real source shows only the
  price prefix + name for objects (not description/owner); `/hover` still reports name,
  description, owner, forSale and salePrice for agents. `hoverTips` (`enabled`, `land`) A/Bs the
  feature and land tips. Live Ahern: "Telehub (Do Not Delete)", "BadCoder (badcoder)", "WA_Floor_Trans",
  "(no name)" → "Object" after the family reply, and "Land: Ahern Welcome Area - Protected Land /
  Owner: Governor Linden (governor.linden)" with the owner resolved asynchronously; overlay
  screenshots `agent-temp/hover-overlay2.png`, `agent-temp/hover-land.png`. The synthetic `move`
  action now also runs the hover path. Tests: `WorldHoverTipTests` pins the price prefix, the
  `(no name)` fallback and the land/owner forms; 933 Avalonia tests pass.

## Performance measurement and particle upload round (2026-12-13)

- [x] **The world-fixture benchmark was reporting the load phase, not steady state.** The script
  warmed up but never reset the frame-timing window, so the 600-frame percentiles still contained
  the one-off static build/upload hitch (dense fixture: `lastStaticMs` 350–390 ms, 85 MB allocated)
  and the reported CPU stage means covered the whole session. It now POSTs `resetPerformance`
  after warmup, samples the reset window, and reports `renderer.stagesAverage` (plus `stagesLast`
  for the single-frame view). `/status` also exposes `renderer.stageSamples` so a reader can tell
  how many frames the average covers. With the fix, the density-24 fixture holds **P50 16.7 ms,
  P95 33.1 ms with 92% of frames under 18 ms, CPU render 3.0 ms** on the Intel Iris Xe host; the
  earlier 32 ms P50 readings were the pre-reset window. A second cause was found in the same run:
  the benchmark did not set an isolated settings file, so it benchmarked the developer's saved
  quality/resolution/window preferences rather than the defaults. It now writes a throwaway `{}`
  settings file exactly like `start-world-fixture.ps1` (and deletes it), so runs are comparable and
  the real settings file is never read or modified. Per-stage means in the steady state: scene
  1.7 ms, particles 0.5 ms, spot shadows 0.2 ms.
- [x] **Particle vertex path: removed the per-frame staging copy.** `CaptureBatches` used to build
  `WorldParticleVertex` pools and `DrawParticles` then copied every vertex into an 18-float
  interleaved `float[]` before upload. Measured at ~2,550 live particles from the fixture's
  stress emitter (`LIBFOPSLOP_WORLD_FIXTURE_PARTICLES`): collect 0.7 ms, vertex/sort 2.3 ms,
  staging 1.2 ms, submit 0.5 ms, simulator 0.8 ms. The vertex struct is now the GPU layout itself
  (position, normal, UV, colour = **12 floats**, normal carried by the vertex instead of a shader
  constant), and each batch's pool uploads directly with `BufferSubData`. Staging is gone, the
  upload is 33% smaller, and there is no growing float buffer. New diagnostics split the capture
  into `particleCollectMilliseconds`, `particleSortMilliseconds` and
  `particleVertexMilliseconds`; `stagesAverage.ParticleMilliseconds` tracks the total. The
  simulator's per-frame `_emitters.Values.ToArray()` was also replaced with a reused snapshot
  list. `CapturedVerticesCarryTheViewNormalInTheGpuLayout` pins the 12-float contract and normal;
  915 Avalonia tests pass and all six render-regression views still match (beam view within the
  0.5% tolerance).

## Viewer parity audit (2026-12-12)

A read-only audit compared the official viewer against our renderer/input and produced this
priority list. Two items were fixed immediately; the rest are open with evidence.

- [x] **Mouselook hides the world avatar; right-click is inert.** First person now builds the self
  overlay with an empty id (LLAgent::needsRenderAvatar hides the body, hair and attachments), and the
  effective id is tracked so toggling mouselook rebuilds the overlay. The right-button branch returns
  early in mouselook (LLToolPie only opens the pie outside mouselook). Live: self overlay
  22,127 vertices / 36,874 triangles → 0/0 in mouselook, right-click left `selectedObjectId` and
  `lastClickAction` null, Escape restored the overlay. Worn flexible/glTF-animated attachments are
  emitted by the dynamic prim mesh, which now takes the mouselook self avatar id and skips that
  avatar's worn dynamic objects; remote residents' flexible attachments stay visible, and toggling
  mouselook is part of the dynamic rebuild key (`WorldMeshBuilder.Build`'s `excludeWornAvatarId`,
  unit test `DynamicBuildCanExcludeOneAvatarsWornObjectsForMouselook`).
- [x] **Seated Ctrl+Alt pitch chords.** key_bindings.xml sitting maps Ctrl+Alt+E/C and
  Ctrl+Alt+PageUp/PageDown to spin_over/spin_under, but `SittingCameraForKey` returned None and the
  handler fell through to jump/down. It now maps those chords to OrbitUp/OrbitDown
  (`OfficialSittingCameraKeysMapToTheOrbitCamera`); 882 Avalonia tests pass.
- [x] **Name tags and hover text are depth-occluded like the official HUD (medium).** Official
  LLHUDNameTag renders with GL_LEQUAL depth test and writes no depth, disabling depth only for a tag
  whose object is below the region's water while the camera is above (NametagOverWater,
  llhudnametag.cpp:294-308); LLHUDText is depth-tested too (llhudtext.cpp:100-107). Our pass now
  depth-tests both. With a scene target, the fragment shader samples the scene target's depth
  (`_sceneDepthTexture`, the same 16-bit target SSAO/water use) because the HUD draws after the scene
  resolves to the backbuffer; without a scene target (Low quality) it falls back to a fixed-function
  GL_LEQUAL test against the backbuffer using the anchor's window depth. Every quad carries its
  anchor's window depth (a camera-facing billboard is a plane of constant view depth), underwater
  resident tags skip the compare (`uDepthTest` = 0, like GL_ALWAYS), and hover text always tests.
  `TryProjectToScreen` gained a window-depth out; `nameTagDepth` A/Bs the test at runtime. Live
  fixture (7 crowd avatars behind the fixture wall): depth on hides all seven
  (`agent-temp/tagdepth-wall-on.png`), off draws them through the wall
  (`agent-temp/tagdepth-wall-off.png`); a clear view renders them (`agent-temp/tagview.png`); the
  live self tag still renders in third person (`agent-temp/live-tagdepth.png`). The six render
  baselines stayed byte-identical; 883 Avalonia tests pass.
- [x] **Name tag distance/range and self tag (small).** Official fades tags at CHAT_NORMAL_RADIUS 20 m
  (5 m fade, indra_constants.h:266; llvoavatar.cpp:3658,3893; llhudtext.cpp:124-135,385), chat bubbles
  at 40 m (llvoavatar.cpp:3822), and fades by apparent angle 5°→2° (llvoavatar.cpp:3618-3636). Ours
  faded only over the last 20% of draw distance, so tags stayed large to ~77-96 m, and self was always
  skipped although official shows the self tag in third person (RenderNameShowSelf=1) and hides it
  only in first person. `WorldNameTags.FadeAlpha`/`ApparentAngleAlpha` now implement the 20/5 m and
  40 m chat ramps plus the 5°→2° angle ramp; `MainViewModel.Roster` adds a self directory entry from
  the self name values, and `WorldViewport.NameTags` draws it in third person only. Live: "BadCoder
  Resident" tag above the avatar in third person (`agent-temp/selftag-thirdperson.png`), absent in
  mouselook (`agent-temp/selftag-mouselook.png`); `NameTagFadeMatchesTheOfficialDistanceAndAngleRamps`
  unit-tested, 882 Avalonia tests pass.
- [x] **Head look-at from incoming LOOK_AT rows (large; eyes open).** `DisableLookAtAnimation`
  defaults to **0** (enabled, settings.xml:14933-14943), contrary to an earlier assumption. Official
  packs 57 bytes of LOOK_AT TypeData (source, target, position, type; llhudeffectlookat.cpp:50-54),
  applies the row every frame, then LLHeadRotMotion turns torso/neck/head with 0.35/0.5 shares,
  0.15 s/0.27 s half-lives and a 72-degree constraint (llheadrotmotion.cpp:42-47,176-255).
  Implemented: `SimMessages.TryReadLookAtEffectData` plus LOOK_AT parsing in
  `TryReadViewerEffects` (a targetless row's position is global and the client converts it to region
  metres); the view model stores per-avatar targets (object target with a local offset rotated by the
  target's orientation, absolute for mouselook/freelook, or a region position) and
  `SecondLifeHeadMotion.TrySolve` reproduces the head/torso/neck split, smoothing and constraint on
  top of the animated pose, composing with the point-at arm overrides in one pose rebuild. A cleared
  row eases the head back for 0.25 s instead of snapping. The torso override replaces the animated
  torso like the official motion, and the neck/head split strips the chest computed with the new
  torso rotation so the final head reaches the constrained target exactly.
  Diagnostics: `/lookat` lists retained rows and whether each is posing; the `lookAt` input action
  injects or clears a row locally (`avatar`, optional `targetId`, `x/y/z`, `type`, `clear`) so the
  path is testable offline. The fixture now starts the animation timer and poses avatars without a
  login (`_renderFixtureActive`). Live fixture verification: injecting a +Y look point turned the
  guest's head to a 71.6-degree yaw (constraint 72), `/lookat` reported `hasHeadMotion: true`, and a
  clear returned the head to identity; the six render baselines still pass (beam mean 0.018,
  within tolerance). Unit tests: 4 head-motion math tests, the LOOK_AT codec, and the receive-side
  session test; 891 Avalonia and 7 effect session tests pass.
  **Sending (mouselook):** the client now has `Effects.LookAtAsync`/`ClearLookAtAsync` with the
  official attention priorities, per-type timeouts, one stable effect id and the 4 Hz / 5 cm gate
  (llhudeffectlookat.cpp:394-466); a targetless row's region position gains the region origin
  because the wire position is global. Entering or moving in mouselook broadcasts
  `LOOKAT_TARGET_MOUSELOOK` with the target capped 2 m from the head (LimitLookAtTarget) and also
  applies the row locally so the third-person self avatar follows; leaving mouselook sends the NONE
  clear row. `WorldLookAtHints` (the official EnableLookAtTarget, default true) gates it. Live:
  entering mouselook produced a `/lookat` self row (targetType 9, `hasHeadMotion:true`) with posed
  neck/head rotations in `/skeleton`, and Escape cleared the row. New session test
  `LookAtSendsGlobalTargetsKeepsTheIdAndHonorsPriority`.
  **Eyes:** `SecondLifeEyeMotion` ports LLEyeMotion (llheadrotmotion.cpp:373-541): the gaze target
  converted to head-local space with roll stripped, the 27-degree eye limit
  (`F_PI_BY_TWO * 0.3`), the interocular vergence minus the 4-degree foveal offset, per-pair
  vergence for the mEyeLeft/Right and mFaceEyeAltLeft/Right joints, and the 0.3-2.5 s jitter /
  5-15 s look-away random motion with its shared timer. The solve runs with the head override so
  the eyes aim with the post-look-at head orientation and composes into the same pose rebuild;
  blinks stay on the existing Blink_Left/Right morph path. Unit tests:
  `EyesTurnTowardASideTargetInsideTheAngleLimit`, `NearTargetsConvergeTheEyesInward`,
  `JitterIsDeterministicForTheSameSeed`, `NoTargetLooksStraightAhead`. Live fixture: a +Y look
  point produced a 26.6-degree left-eye rotation with a smaller right-eye vergence, and a clear
  returned both eyes and the head to identity.
  **Selection look-at:** `SetSelectedObject` now raises a `LookAtChanged` request (independent of
  the point-at refusal rules, so avatars are valid targets), and the view model's
  `UpdateSelectionLookAt` applies it locally and broadcasts `LOOKAT_TARGET_SELECT` with the object
  and its local offset; a cleared selection clears the row, and mouselook keeps ownership while
  active. Live: right-clicking an object produced a self `/lookat` row
  (`targetType:7`, `usesObjectTarget:true`, `hasHeadMotion:true`) and posed head rotation. Note on
  `LimitLookAtTarget`: the official clamp happens on the sender before packing (it resolves the
  object to a position, clamps it to 2 m from the head and sends a targetless row); our mouselook
  target is already capped at 2 m, while Select rows keep the object target (the receiver aims at
  the true position). **Open:** jitter/look-away only run while a look-at row (or its fade) is
  active, so avatars without look-at effects keep the animated eyes (a performance trade-off; the
  official runs the eye motion for every avatar), and the idle/freelook/respond attention choices
  for third person and chat (beyond the new selection path).
- [x] **Picking ignores texture alpha, transparent faces and CLICK_ACTION_IGNORE (medium).** Official
  rejects Ignore objects (llvovolume.cpp:4739-4761), alpha-0 faces (4847-4851) and transparent texels
  (4882-4885), with separate transparent/visible picks for left click (lltoolpie.cpp:106-169) and a
  transparent-refusing right click (183-193). **Done:** `TryPickSurface` takes an `ignoreObject`
  predicate (cached per object so whole-mesh picks do not look up the scene every triangle);
  `WorldViewport.IsPickingIgnored` feeds every interactive surface pick in `TryPickAt` (click
  actions, grab, context menu, double-click navigation, hover/selection), so Ignore objects are
  transparent to the ray and the object behind wins, like the official `lineSegmentIntersect`
  rejection with the build tools closed. Faces whose texture-entry colour alpha is 0 are skipped
  (`material.Color.W <= 0`, the official pre-hit check). `DescribePickAt` intentionally bypasses
  the filter so diagnostics still show why a click was ignored. The decoded texture's pick mask is
  now sampled too: `IsPickMaskOpaque` wraps the post-transform UV, applies the shader's legacy V
  flip, and skips texels with alpha <= 32/255, matching `LLImageGL::getMask` (llimagegl.cpp:2494-2584);
  opaque materials and hits without decoded texture data accept, like the official
  ignore_alpha/no_texture branches. The transparent/visible pick pair is implemented too:
  `TryPickSurface` takes `pickTransparent`, which skips both alpha checks; the left mouse-down path
  (`TryPickForLeftClick`) computes both picks and applies LLToolPie's five-rule priority list
  (`WorldPickPriority`, `lltoolpie.cpp:118-169`), including attachment and resolved-click-action/
  handles-touch tests over the linkset root. Right clicks, hover, selection and double-click
  navigation keep the visible (transparent-refusing) pick like `handleRightMouseDown`
  (`lltoolpie.cpp:183-193`). Unit tests: the three picker cases above plus
  `PickTransparentIncludesTexelsTheVisiblePickSkips` and a five-row
  `TransparentPickPriorityMatchesTheToolPie` theory. **Open:** special-hover-cursor picks through
  transparent faces and the build-tools behavior (we have no build tools, so Ignore/transparent
  rejection is always on).
- [x] **Incomplete avatars show the official loading cloud and tag line (medium).** With
  RenderUnloadedAvatar off the official suppresses a not-fully-loaded avatar's body and draws a
  cloud particle source (llvoavatar.cpp:3436-3497, lldrawpoolavatar.cpp:709-728) plus a "Loading"
  status line (llvoavatar.cpp:3691-3753). Implemented: `WorldSceneObject.AppearanceLoaded` is the
  inverse of `LLVOAvatar::getHasMissingParts` as our data allows (missing visual params or a
  head/upper/lower baked texture id that is empty, invisible or the default avatar). The overlay
  skips the body and attachments for such an avatar and emits the official angle-cone cloud
  (inner π, outer 0, 0.02 s rate, 0.1-1 m/s, 0.8×1.0 → 0.02 scale, white 0.5 → 0 alpha, four-second
  life, TARGET_POS + emissive) using a procedurally generated puff (`WorldCloudParticleTexture`)
  installed once in the scene texture cache. `WorldParticleSimulator` now keeps a self-targeted
  source's target (and existing particles' targets) on the moving source, matching
  llviewerpartsource.cpp:187-190; proxy mannequins are skipped for clouded avatars. The name tag
  gains the official "Loading" status word (joined after Away/Busy) and refreshes when the avatar
  enters or leaves the cloud. `WorldRenderUnloadedAvatars` is the RenderUnloadedAvatar switch
  (default false); the self avatar and the offline fixture always render. Diagnostics: `/avatars`
  rows report `clouded`, and the `avatarCloud` input action forces or suppresses the state for one
  avatar. Live fixture: forcing a guest clouded replaced its body with the puff, tagged it
  "Loading" and reported `clouded:true`/`tier:none`; disabling restored the body and tag
  (`agent-temp/cloud-on2.png`, `cloud-off.png`). Unit tests: loading tag line, cloud overlay
  emitter, moving self-targeted particles; 894 Avalonia tests pass and the six render baselines are
  byte-identical. **Texture-download completeness:** the cloud now also waits for the head/upper/
  lower bakes to be decoded in the scene texture cache, capped at the official
  MAX_TEXTURE_WAIT_TIME_SEC (60 s, llvoavatar.cpp:8647-8697). A 4 Hz `RefreshCloudAppearanceStates`
  pass in the avatar tick re-evaluates every avatar (textures finish outside the appearance event)
  and updates the scene flag/tag line; a per-avatar "textures loaded once" latch keeps a later cache
  eviction from re-clouding a visible avatar, and a changed appearance resets the latch for the new
  bake ids. **Impostor suppression:** `UpdateImpostorBakes` skips clouded avatars and
  `PruneImpostorCards` deletes their cards, so a loading avatar never shows a stale body card
  (lldrawpoolavatar.cpp:709-731). Live fixture: a forced cloud survived the periodic refresh for
  several seconds, disabling restored `tier:full`, and the six render baselines stayed
  byte-identical.
- [x] **Muted residents' particle sources stop emitting (small-medium).** Official skips a source
  when the source avatar is muted or its owner is on the mute list (llviewerpartsim.cpp:736-746).
  `WorldSceneObject` now carries the update's `OwnerId`, `WorldParticleEmitter.OwnerId` is filled
  for scenery and worn attachments (the latter with the avatar's id), and
  `WorldParticleSimulator.SyncEmitters` takes the blocked-resident set and drops matching sources,
  removing their live particles until unmuted. `WorldViewport.SyncParticleEmitters` passes its
  `HiddenAvatars` set on both the static-only and merged paths. Unit test
  `EmittersOwnedByMutedResidentsStopAndResume`; 887 Avalonia tests pass.
  **Block Particle Owner is implemented too:** the right-click ray now runs a particle pick
  (`WorldParticleSimulator.TryPickParticleOwner`) that intersects the live billboards and resolves
  the source's owner, mirroring LLViewerWindow's `mParticleOwnerID`
  (llviewerwindow.cpp:6575-6585); the owner rides on `WorldObjectContextRequest.ParticleOwnerId`
  into the context menu, which appends "Block Particle Owner" for the land, object, avatar and self
  menus when the owner is someone other than self (menu_land.xml:68-76,
  menu_avatar_other.xml:185-193). Choosing it adds that resident's server mute without a dialog
  (LLMuteParticle, llviewermenu.cpp:7495-7520), which the existing mute pipeline applies to both
  avatars and particle sources. The fixture emitter now carries a stable non-self owner so the path
  is testable offline. Unit tests: `ParticleRaysReportTheSourceOwner`,
  `ParticleOwnersGetTheBlockParticleOwnerEntry`; live fixture right-click on the particle burst
  produced `BlockParticleOwner` in the `/events` context-menu row.
- [x] **Reproduce the official cloud state / test look-at etc. with fixtures.** The audit's source
  references above are the starting points; verify each behavior live before changing defaults.
  The fixture now covers the tag depth pass (`nameTagDepth`), crowd name tags, posed avatars,
  look-at head/eye motion (`lookAt` + `/lookat` + `/skeleton`), the loading cloud and its tag line
  (`avatarCloud`), and Block Particle Owner (a stable emitter owner). The remaining audit extras
  are the minor items noted in the look-at/picking entries (idle/freelook/respond attention and
  special-hover-cursor/build-tools pick behavior).

## Texture-queue scratch crash fixed (2026-12-12)

- [x] **Concurrent texture-queue scratch corrupted a HashSet.** Live teleport to Zoobyville crashed the
  viewer with `InvalidOperationException: Operations that change non-concurrent collections must have
  exclusive access` at `HashSet.Add` in `QueueMaterialTexture`. `_queuedTextureScratch` was a single
  reusable instance set, but texture queuing runs both on the UI event pump (material overrides) and
  from background texture-demand callers; concurrent `Clear`/`Add` corrupted the set. It is now a
  `[ThreadStatic]` per-thread scratch rented through `RentTextureScratch()`, keeping the
  allocation-free hot path without sharing. Re-ran the exact teleport: the viewer survived at 615
  frames / 24.5 FPS in Zoobyville with `doctor: PASS`. 877 Avalonia tests pass.
- [x] **Zoobyville worn-animesh check (same run).** 7 ObjectAnimation states, **none worn**; one
  region display object (71 verts, 21 joints) animated with a palette. Combined with the earlier
  Zoobyland result, worn skinned animesh content still has not appeared live; the path remains
  unit-tested only.

## Animation constraints: parsed and solved (2026-12-12)

- [x] **Expose the LLKeyframeMotion constraint block.** The `.anm` parser used to skip the 86-byte
  constraint records. It now decodes chain length, constraint type, the 16-byte source/target volume
  names, their offsets, the target direction and the four ease times into
  `SecondLifeAnimation.Constraints`, and `/animation?id=` reports `constraintCount`/`constraints`.
  Wire layout validated by `DecoderReadsAnimationConstraints` (synthetic constraint round-trip); the
  built-in stand animation reports 0 constraints. 876 Avalonia tests pass.
- [x] **Resolve the constraint chain like the viewer does.** `SecondLifeConstraintChain.TryResolve`
  finds the source collision volume (e.g. `L_HAND`) and walks up `chainLength + 1` parent joints,
  requiring each to be animated by the motion, exactly as `LLKeyframeMotion::deserialize`
  (llkeyframemotion.cpp:1977-2022) builds `mJointStateIndices`. `/animation` now reports each
  constraint's `resolvedChain` (joint names, or null when it cannot resolve against the default
  skeleton). Test `ConstraintChainWalksUpFromTheSourceVolume` covers the wrist/elbow chain and the
  unanimated-parent rejection; 877 Avalonia tests pass.
- [x] **Constraint volume positions.** `SecondLifeConstraintChain.TryFindVolume` resolves a
  collision-volume bone by name and `VolumePosition` ports
  `LLAvatarJointCollisionVolume::getVolumePos` (offset scaled by the volume's scale, rotated by its
  world rotation, added to its world position) against a pose's world matrices. Test
  `VolumePositionAppliesScaleThenRotation` covers the scale-then-rotate order and lookup; 878
  Avalonia tests pass. This is the last primitive the chain solver needs besides the pose/ground
  inputs.
- [x] **Constrained content found, and playback tooling added.** Auditing all 20 built-in animations
  through `/animation?id=` found constraints in the idle stand variants: **stand_2
  (`370f3a20-…`, 2 constraints)** and **stand_3 (`42b46214-…`, 1 constraint)**. Both are chain-length-2
  point constraints aimed at `BELLY`: the right hand (offset 0,0,-1.01 toward BELLY 0,-0.9,-0.2) and,
  in stand_2, the left hand (BELLY 0,+0.9,-0.2), with ease-in 0→0.3 s and ease-out 10→10 s; the
  resolved chains are `mWristRight/mElbowRight/mShoulderRight` and the left equivalents. The other 18
  built-ins report 0 constraints. `/animation` now also reports each constraint's `targetType`
  (ground/body from the `GROUND` target-volume name) and `useTargetOffset` (non-zero target
  direction). New diagnostics `playAnimation`/`stopAnimation`/`stopAllAnimations` queue the real
  AgentAnimation updates and wait for the echoed state; live: `playAnimation` on stand_2 signaled 2
  animations and the pose was captured to `agent-temp/stand2-before-solver.png` for a future
  before/after. 878 Avalonia tests pass.
- [x] **Solve joint constraints.** `SecondLifeConstraintSolver` ports
  `initializeConstraint`/`applyConstraint` (llkeyframemotion.cpp:826-1210). It derives the segment
  lengths from the volume's parent chain (`lengths[0] = dist(stateIndices[1], sourcePos)`,
  `lengths[j] = dist(stateIndices[j], stateIndices[j+1])`, total = sum + dist(source,
  stateIndices[0])), lays out `positions[0]` as the source volume position lerped toward the target
  by the weight, `positions[1..chainLength-1]` as the animated positions plus their share of the
  source-to-target offset (smoothed against the stored pelvis-space history), and
  `positions[chainLength]` as the chain root. The verlet pass (JOINT_LENGTH_K 0.7, 1-20 iterations
  by camera distance, MIN_ITERATION_COUNT 2, velocity damping 0.7) relaxes those positions, then
  rotations are fixed from `chainLength` down to 1 with a shortest-arc from the current child
  direction to the new one, converted to local with the parent world rotation; stateIndices[0]
  restores its old world rotation. Weight = the smoothed reach check (lerp 0.1/0.3) times the
  ease-in/out `clamp_rescale` window, and the `time > easeOutStop` guard deactivates a finished
  constraint. PLANE targets project onto the target/source normal; GROUND targets sample the land
  height and gradient under the source volume through `RenderScene.TryGetLandHeight` and rotate the
  result back into the avatar-local pose frame.
  `MainViewModel.ApplyAvatarConstraints` runs before the point-at/look-at motions, solving each
  chain and rebuilding the pose so a later chain sees the earlier rotations; solver state is keyed
  by (avatar, animation id, constraint index), pruned when a playback changes, and exposed per
  avatar by `/animations` (`constraints`: joints, totalLength, weight, fixupRms, lastSolve).
  tests `SecondLifeConstraintSolverTests` cover chain initialization and rejection, a rest-pose arm
  bent toward the belly (hand distance improves >25%, weight >0.9), the ease-window guards,
  shortest-arc orientation and clamp_rescale. 914 Avalonia tests pass. Live verification (Ahern,
  self playing stand_2 via `playAnimation`, `/skeleton` + the new `constraintsEnabled` A/B):
  both chains initialized with weight 1 on the right/left `mWrist/mElbow/mShoulder` chains and
  fixup RMS 0.0003–0.003; the constrained source-volume points end up 3.6–5.1 cm from the authored
  belly targets versus 8.1–8.2 cm with the solver disabled, and the hand bones 5.2–7.1 cm away.
  Render regression stays byte-identical (the fixture plays unconstrained stand_1).
- [x] **Quaternion composition order bug (found live).** The first live stand_2 run pushed the
  hands *away* from the belly. The fixup assumed `Quaternion.Multiply(a, b)` composes "a then b",
  but System.Numerics applies the right operand first, while LLQuaternion's row-vector `a * b`
  applies the left operand first (`a * b` == `Quaternion.Multiply(b, a)`). The solver now routes
  every composition through `SecondLifeConstraintSolver.ComposeRow`, and `QuaternionConventionTests`
  pins the convention. The same reversed order existed in `SecondLifeEyeMotion`'s
  vergence/jitter/target product; it now also uses `ComposeRow`, matching
  `lleyemotion`'s `vergence_quat * eye_jitter_rot * target_eye_rot`.
- [x] **Agent A/B toggle for the solver.** The `constraintsEnabled` input action
  (`enabled=false`) turns constraint solving off, and `/animations` echoes
  `playback.constraintSolving`. This is how the live before/after above was measured.

## Animesh static-cell reuse and dynamic-build cost (2026-12-12)

- [x] **Static cells reuse while animesh palettes exist.** The static build skipped palette objects, but
  the viewport disabled cell reuse whenever any palette existed and reset the whole cache on every
  palette start/stop, so a region with one animesh object re-tessellated all ~5,600 objects (~2.7-4 s,
  ~190 MB) on every static rebuild — Zoobyland was spending most of a worker thread on this. Palette
  membership is now folded into each cell's cache serial (`cellPaletteSerials` in
  `BuildStaticCellObjects`; only non-worn palette objects, since worn ones never enter static cells),
  the global reset is gone, and `reuseStaticCells` is always on. A palette start/stop rebuilds only the
  affected cell. Test: `AnimeshPaletteChangesInvalidateOnlyTheAffectedStaticCell` (one miss, N-1 hits).
- [x] **Dynamic build no longer sizes and scans for the whole region.** Every 20 Hz flexible rebuild
  summed the vertex count of every region object (548k vertices) to pre-size its pooled lists, and ran
  a region-wide duplicate-primitive scan that the Flexible filter never uses for dedup. The estimate
  now counts only objects the dynamic mesh emits (flexible, moving, animesh, worn dynamic), and the
  duplicate scan is skipped for Flexible builds. Live Zoobyland, same scene: `lastFlexibleMs`
  **185 → 16-23 ms** and `lastFlexibleAllocBytes` **85 MB → 1.8-2 MB** per rebuild, so palettes now
  actually rebuild at the intended ~19-20 Hz instead of 3-5 Hz.
- Context from the live profile: the region is a busy store (6,972 objects, 3,074 textures) on an
  Intel Iris Xe at the Balanced tier; frame time stays high there (7-12 FPS at this camera) with the
  GPU/present path and legitimate streaming cell dirtying dominating, but the per-build CPU and
  allocation costs above are the renderer's own hot spots and are now an order of magnitude lower.
  The six render-regression views still pass byte-identically (one reflection AA pixel); 875 Avalonia
  + 1,209 core tests pass.
- [x] **Shadow caster cull radius follows the configured map size.** `DrawShadowBatches` hardcoded
  `radius / 1024` for the sub-caster threshold even though the Ultra tier doubles the directional map
  to 2048, where it dropped casters that still covered a texel. It now divides by `_shadowMapSize`
  (no change at Balanced/High, both 1024).
- [x] **In-process A/Bs and a per-view pacing harness.** Live feature toggles measured the Zoobyland
  frame at Balanced: directional shadows ~33 ms of the 116 ms frame and spot shadows another ~18 ms
  on the Iris Xe; particles/bloom windows were dominated by streaming noise. Added
  `tools/render-view-benchmark.ps1`: per-view frame pacing on the regression fixture with pinned
  quality, window activation, settle waits, frozen clock, JSON output and `-Compare` deltas. A fixture
  defect found while writing it: benchmarks run without `activateWindow` measure a throttled window,
  and the reflection view must wait for two planar captures or the first sample can be an
  unrealistically cheap pre-capture window.
- [x] **Runtime GPU timing and the real bottleneck. The `gpuTiming` input action enables
  EXT_disjoint_timer_query at runtime** (no restart/env var needed; `/status.renderer.gpuStages`
  then reports real GPU stage costs — on this ANGLE/Iris Xe: fixture ~6-8 ms GPU scene at 60 FPS).
  `render-view-benchmark.ps1 -GpuTiming` enables it for a run and adds a GPU stage table/JSON fields.
  Live Zoobyland with GPU timing: baseline frame ~94 ms = CPU render stage ~79 ms + ~30 ms CPU scene
  submission, while GPU scene is ~29-30 ms; turning directional shadows off drops GPU scene to
  ~21 ms, and turning spot shadows off (both off) drops the frame to ~44 ms with CPU scene 16 ms.
  The live scene is **CPU draw-submission-bound on this ANGLE driver** (hundreds of batches at
  ~100 µs+ per call), with shadow simulation/sampling adding both CPU and GPU cost; this is a
  platform limit rather than a single renderer defect at the current batch counts.
- [x] **Per-batch uniform cache for the model matrix and exclusion-mask flag.** `DrawBatch` uploaded
  `uModel` and the water-exclusion mask flag for every batch even though static batches all share the
  identity transform and the normal pass always passes mask=0. The last uploaded value is now cached
  across frames (`_lastModelUniform`/`_lastWaterExclusionMaskUniform`, invalidated on program
  creation), removing ~2 GL calls per batch. Live Zoobyland: `drawStats.modelUniformSkips=641`,
  `modelUniformCalls=0`, `exclusionMaskUniformSkips=641`, `exclusionMaskUniformCalls=0` for 641
  visible batches in a steady frame. The shadow program received the same cache: the most recent
  directional capture reported `modelUniformSkips=2087`, `modelUniformCalls=0` (`shadowDrawStats`
  gained `modelUniformCalls`/`modelUniformSkips`). The six render-regression views (including the
  mirrored water reflection and planar reflection paths that reuse the same uniforms) stay
  byte-identical; 875 Avalonia tests pass.
- [x] **Value-cache the shadow program's material uniforms.** Each shadow caster previously uploaded
  its texture transform (2 calls), coordinate set, flags, alpha cutoff, material alpha and base
  sampler — seven GL calls per caster, repeated for every cascade and light face. The base sampler is
  now set once per program, and the remaining values follow the main pass's value-tracking approach
  (invalidate on program creation, compare before uploading). Live Zoobyland's most recent directional
  capture: **228 uniform uploads vs 3,312 skips** across 634 casters (≈94% removed), alongside 604
  model-matrix skips; `shadowDrawStats` reports `uniformCalls`/`uniformSkips`. The six regression
  views stay byte-identical (alpha-masked shadow casters included); 875 Avalonia tests pass.
- Dogfooding the new CLI during this round also fixed `tools/sl.ps1 wait`: it now retries `/status`
  while the viewer's diagnostics endpoint is still binding instead of failing on the first transient
  HTTP error during start-up.
- [x] **Track the cull-face capability instead of setting it per batch.** All 36
  `Enable/Disable(CullFace)` sites across the viewport partial classes now go through
  `SetCullFace(api, enabled)`, which skips the GL call when the tracked state already matches; the
  tracked value is cleared on GL context creation/destruction. Single-sided batches dominate most
  runs, so this removes a call for those runs while remaining exact for water, beams, HUD cards and
  other double-sided passes. Live Zoobyland: 814 skips vs 1,228 calls in the sampled window at 583
  visible batches (the counters include the post-scene HUD/effects/reflection passes as well as the
  main scene); `drawStats` reports `cullFaceCalls`/`cullFaceSkips`. Six render-regression views stay
  byte-identical, including water, HUD, beam and planar reflection. **Invariant:** every cull-face
  toggle in the viewport must use `SetCullFace`; bypassing it would desynchronize the tracked state.

## Dense-scene shadow capture check (2026-12-12)

- [x] **Shadow capture observability and a dense-scene measurement.** `renderer.frameLoop` now reports
  `spotShadowCaptures`/`pointShadowCaptures` (cumulative atlas recaptures), `spotShadowSlots` (which of
  the two atlas slots hold a capture) and `spotShadowNeedsCapture` (dirty slots). The density-128 +
  16-avatar offline fixture (32,800 objects, 17 avatars) renders at p50 17.6 ms (~57 FPS) at High; the
  earlier 33.5 ms sample was start-up/upload churn. The spot stage averages 2.34 ms with 350 envelope
  recaptures in 6 s (~58/s): both slots are dirty every other frame because avatars sit inside the
  lights' influence, so the existing every-other-frame throttle is working as designed rather than
  thrashing. No performance change was warranted; sample the counters twice to get a capture rate.

## Official cloud projection (2026-12-12)

- [x] **The cloudsF density model can use the official sky-box UVs (diagnostic, not the default).** The
  cloud layer previously ran the official `cloudsF.glsl` density model only as an A/B diagnostic because
  it sampled a planar ground-plane/dome approximation and turned into a uniform speckle sheet. The
  official sky is a camera-centred **box** whose six faces each carry their own 0..1 `texcoord0`
  (`LLVOSky::updateGeometry`, llvosky.cpp:1000-1055), flipped in X and zoomed by `cloud_scale` in
  `cloudsV.glsl` ("SL-13084 EEP added support for custom cloud textures -- flip them horizontally").
  `cloudCubeUv` derives that UV exactly from the view ray in SL coordinates: the flipped paired
  faces share one projection — X faces `(1-z/|x|, 1+y/|x|)/2`, Y faces `(1-x/|y|, 1+z/|y|)/2`, Z faces
  `(1-y/|z|, 1+x/|z|)/2` — then applies `(uv-0.5)/cloud_scale+0.5`. The authored smoothstep remains the
  default (mode 0): live A/B showed the official cube projection's per-face seams and dense blotches read
  worse with our procedural noise stand-in, so it stays available at `cloudModel` mode 1 (mode 2 is the
  ground-plane comparison). User feedback confirmed the authored look is preferred.
- [x] **Official sun/moon disc geometry.** The heavenly bodies used a fixed tangent-plane disc (0.06 /
  0.05 rad) with no authored scale. `LLVOSky::updateHeavenlyBodyGeometry` (llvosky.cpp:1121-1135) draws
  each body as a camera-aligned billboard (right = at × worldUp, up = right × at) centred on the body at
  `HEAVENLY_BODY_DIST`, with half-extents `sun_scale/moon_scale × HEAVENLY_BODY_FACTOR (0.1) × diskRadius`
  (0.5 sun / 0.45 moon) and a horizon enlargement of 30% horizontally and 20% vertically
  (`1 + (1 - dir.z) × 0.3/0.2`); the body is only drawn while up. `heavenlyBodyOffset` now projects the
  view ray onto that camera-facing quad plane and normalizes by the enlarged extents; `sun_scale` and
  `moon_scale` are parsed from the sky frame (default 1), blended with the day cycle and exposed on
  `WorldEnvironmentLighting`. Test: `ResolveReadsTheSunAndMoonScales`. The six regression views still
  pass (the discs are off-screen in their cameras; max 1 pixel of AA).
- [x] **Fixed-daylight atmosphere defaults.** With no resolved environment the sky's legacy-haze
  uniforms were zero, which turned the official density model's clouds black and starved the
  atmospheric fog. The fixed-daylight path now uses the official default sky's values
  (llsettingssky.cpp:1226-1232): blue_density (0.2447, 0.4487, 0.7599), blue_horizon
  (0.4954, 0.4954, 0.6399), haze_density 0.7, haze_horizon 0.19, density_multiplier 0.0001, ambient
  0.25, max_y 1605, glow (5, 0.001, -0.4799), SunGlowFactor 1 and the default cloud shadow.
- [x] Verification: frozen fixture captures at a sky-facing camera — mode 1 renders white cloud puffs
  on the per-face projection while mode 2 over-magnifies the ground-plane UV; the mode 0/1 comparison
  differs on ~23% of sampled pixels. The default was then switched back to mode 0 after live A/B
  confirmed it looks better (cube-face seams and blotches in mode 1). All six render-regression
  baselines were re-saved with the authored default and a fresh fixture session reproduces them
  byte-identically.


## Gesture input and playback (2026-12-12)

- [x] **Active gesture loading.** `GestureClient.RefreshActiveAsync` unions the login reply's gesture
  list (`LoginData.Gestures`, llstartup.cpp:2360-2390 — already surfaced by
  `Appearance.GetLoginActiveGestures`) with gesture links in the Current Outfit Folder, then downloads
  each owned gesture asset through the item's `asset_id` and parses it with the existing
  `GestureCodec` (LLMultiGesture ASCII packer). A failing item emits `GestureLoadFailedEvent` and is
  skipped, so one broken gesture cannot hide the rest. `InventoryClient.GetGestureItemAsync` returns
  the item metadata (name), asset id and entries from one download. The GUI prefetches once after
  login and `/gestures` (`/gesture` chat command) ensures the set on demand.
- [x] **Chat-token triggers.** `GestureClient.MatchTrigger` ports
  `LLGestureMgr::triggerAndReviseString` (llgesturemgr.cpp:631-722) exactly: only the first
  space-delimited token that matches an active trigger fires; ties choose one randomly; the token is
  replaced by the gesture's replace text, removed when that text is empty, and the user's
  capitalization is preserved when the replacement differs only by case. The composer's send path runs
  this before chat-command parsing, as `LLFloaterIMNearbyChat::sendChat` does
  (llfloaterimnearbychat.cpp:694-712), so triggers such as `/surprise` fire instead of being treated
  as unknown commands. `/say`, `/shout` and `/whisper` also pass through the trigger.
- [x] **Stored function keys.** `MatchKey`/`NotifyKeyReleased` port `triggerGesture`/
  `triggerGestureRelease` (llgesturemgr.cpp:724-780). `GestureKeyboard` maps Avalonia keys to the
  asset's stored KEY codes (ASCII letters/digits, F1–F12 0xA1–0xAC, the special-key block at 0x81+) and
  the MASK_CONTROL/ALT/SHIFT bits (indra_constants.h:69-125); the World tab checks gestures after
  UI/tool handling and before its key bindings (llviewerwindow.cpp:3306-3315), consumes a matched
  key, and releases feed waiting playbacks. **KEY_NONE is 0xFF** (not 0): live assets store 255 for
  every keyless gesture, so a matcher that only special-cased 0 would fire every keyless gesture for a
  0xFF query; keyless gestures now never match (`GestureClient.NoKey`). The numpad divide
  `start_gesture` binding opens chat prefilled with "/" (llviewerinput.cpp:720-740).
- [x] **Step playback.** `GestureClient.PlayAsync` runs the official step list: animation start/stop
  (AgentAnimation queued without waiting for the echo, as `runStep` sends it), sound steps through
  SoundTrigger at volume 1, chat steps as channel-0 nearby chat, and wait steps for time,
  key release (key-triggered gestures only, 600 s deadlock breaker) and all requested animations
  (requested until signaled, playing until gone, 30 s cap) — llgesturemgr.cpp:841-1120 and
  constants at 60-63. Animation steps are tracked per playback exactly as the official
  requested/playing sets. Diagnostics: `GET /gestures` (active set with trigger, key text, parsed
  steps and playing state), `gestureRefresh`/`gesture`/`gestureKey` (with `release`) input actions,
  `sendChat` (drives the composer's real trigger path), and the `gesture` event category
  (loads, trigger fires with the revised line, key fires, playback starts/failures).
- [x] Verification: 1,197 core + 822 Avalonia tests pass, including the trigger revision
  (replacement, empty-replacement removal, first-token-only, capitalization, space collapsing), key
  matching (mask, waiting-release exclusion, KEY_NONE), a playback that asserts AgentAnimation →
  chat → SoundTrigger → 100 ms wait → animation stop → chat ordering, a key-release wait, and the
  Avalonia key-code/mask mapping. Live `gesture-trigger` feature **Passed**: created and activated a
  probe gesture through the COF, loaded the account's active set (21 real Pony expression gestures
  plus the probe), matched the trigger, and observed the gesture's chat step at the peer; the probe
  was deactivated and trashed. Live GUI: `sendChat "-_- hello please"` recorded the trigger fire with
  the revised line, `gesture` played the 3-step "9.6" gesture, `gestureKey` key 172 (0xAC = F12)
  matched the active "Surprise!" gesture, and `/gestures` showed `keyText:"no key"` for the 0xFF
  assets.

## Chat special channels (2026-12-12)

- [x] **The composer speaks on script channels.** `LLFloaterIMNearbyChat::stripChannelNumber`
  (llfloaterimnearbychat.cpp:908-958) parses `/20 text`, `/20text` and `/-5 text` into a nonzero
  chat channel and `//text` repeats the session's last explicit channel; channel parsing runs before
  the gesture trigger, and only channel-zero text runs triggers or chat-type triggers. Previously
  every slash line was a local command, so AO/script menus addressed as `/20 …` were rejected as
  unknown commands. `ChatChannelParser` is the pure port (it follows the function's documented
  `/33foo` intent rather than its off-by-one loop, which drops the first letter of the unspaced
  form); `SendCurrentAsync` parses it only for the Nearby conversation, sends through
  `ChatClient.SendNearbyAsync(text, kind, channel)` (negative channels use the already-tested
  ScriptDialogReply path), skips gesture/command handling for nonzero channels, and records a `chat`
  diagnostics event with the channel. Tests cover the prefix forms, repeat semantics and rejects.
  Live Sandbox Island: `sendChat "/20 LibFopSLop channel probe"` and `"//repeat on channel 20"` both
  recorded `channel:20` with the stripped text. 1,197 core + 834 Avalonia tests pass.
- [x] **AGENT_STATE_TYPING reaches the simulator.** The typing indicator sent CHAT_TYPE_START/STOP and
  played the typing animation, but the AGENT_STATE_TYPING render state was only stored and waited for
  an unrelated movement update. `SendTypingAsync` now queues `MotionCommand.TypingState`, which sets the
  state and sends one AgentUpdate from the session loop (a direct send from the caller thread produced no
  packet in the fixture test — motion sends must run on the session loop); typing does not cancel an
  active WalkTo. Test: `TypingIndicatorsArePublishedAndMutedSourcesAreDropped` asserts the AgentUpdate state byte on start and stop.
  Correction (2026-12-12): the state value was ported as 2, but the official `AGENT_STATE_TYPING` is
  **0x04** (`llagent.cpp:107`), and `AGENT_STATE_EDITING` is 0x10; the simulator only reads the real bit,
  so the grid never marked us as typing even though the local latch and CHAT_TYPE_START indicator worked.
  The AgentUpdate now ORs/clears 0x04 in the byte, and the test asserts 0x04 plus the ANIM_AGENT_TYPE
  start/stop AgentAnimation rows (the typing animation was already sent inside the chat handler).
- [x] **Chat diagnostics and a non-blocking trigger path.** `GET /chat?count=N` returns the open
  conversations with their recent messages (sender, kind, own flag, timestamps), drafts, unread counts
  and typing text, so an agent can verify the transcript after a chat or gesture action (also
  `/status.movement.typing`). The live probe exposed a UX bug: the composer awaited
  `EnsureLoadedAsync` before matching gesture triggers, so the first chat after login could stall for the
  serial gesture downloads (~13 s for the sandbox account). The official matches only the already-loaded
  gestures (llgesturemgr.cpp:631-675), so `ApplyGestureTrigger` is now synchronous over the loaded set and
  chat is never delayed; the background prefetch still fills the set. Live: `sendChat` appears in
  `GET /chat` within 1.5 s with `movement.typing` false.
- [x] **Keyboard input injection for agents.** The diagnostics could inject pointer events but not keys, so
  the World tab bindings (movement, flycam, mouselook, gesture keys, start_gesture) were only testable by
  hand. `/input {"action":"key","key":"W","down":true,"modifiers":"Shift"}` raises a real Avalonia
  `KeyEventArgs` through the window's tunnel handlers with the viewport as the source; the response reports
  the key, modifiers and whether a handler consumed it (`handled`). Key names are Avalonia's (`W`, `F12`,
  `D1`, `OemMinus`, `PageUp`, `Escape`, ...), `down` defaults to true. Live Sandbox Island: injected `W`
  moved the avatar 5.12 m over 1.6 s; `M` toggled mouselook (`/camera.mouselook:true`); `Escape` exited it;
  `F12` fired the active gesture's stored key ("Gesture key triggered."). 1,197 core + 834 Avalonia tests
  pass (diagnostics-only change).


## Directional shadow debug view (2026-12-12)

- [x] **`shadowDebug` paints the directional-shadow factor.** `{"action":"shadowDebug","enabled":true}` outputs
  the exact value the direct lighting multiplies (white = lit by the sun, black = fully shadowed by the
  cascades), applied last so specular, fog and glint cannot mask it. This is the visualization that would have
  made the two-state shadow-cache bug obvious immediately (it shows the stale/mis-centred map and its
  cascade-edge aliasing directly). The harness resets it per view. Verified live: the fixture scene renders as
  a white/black shadow map with the wall's cast shadow and the cascade edge pattern clearly visible.

## Zoom click action framing (2026-12-12)

- [x] **CLICK_ACTION_ZOOM frames the object.** final_click_action's Zoom previously only moved the focus to
  the click point. Ported LLToolPie's framing (lltoolpie.cpp:364-386): resolve the clicked part's world
  transform (`SecondLifeCoordinates.ResolveObjectTransform`), take its world-axis bounding-box extent, and
  place the camera at `extent.magnitude * PADDING_FACTOR(2) / atan(angle_of_view)` with
  `angle_of_view = max(0.1, aspect > 1 ? fov * aspect : fov)`. The orbit camera keeps its view direction and
  disables avatar following (the official `setFocusOnAvatar(false)`). `WorldObjectFraming` is the pure
  formula/extent helper (unit-tested); `WorldViewport.FrameObjectAt` resolves the transform (children by
  local id) and falls back to the click point for unknown objects; both the Zoom click action and the pie
  menu's Zoom In use it. Diagnostics: `/input {"action":"zoomObject","id":<uuid>}`.
- [x] Verification: offline fixture — Zoom on the wall prim focuses (132,128,23) with a 17.56 m eye distance
  (matches the formula for the viewport aspect) and stops avatar following; Zoom on the linked cylinder
  child focuses its resolved world position (130.12,130.12,23) at 8.16 m. 1,190 core + 803 Avalonia tests
  pass; a full six-view regression run passes (camera-only change, no rendering difference). Live GUI
  (2026-12-12): `zoomObject` on a Sandbox Island box (scale 0.74×0.17×4.45, extent 4.51 m) put the focus
  exactly on the object at a 10.62 m eye distance — the official formula predicts 10.60 m — and cleared
  `followingAvatar`.

## Double-click walk and teleport (2026-12-12)

- [x] **walk_to/teleport_to mouse bindings.** The official binds CLICK_DOUBLELEFT to walk_to or
  teleport_to from the Move preferences (llfloaterpreference.cpp:2024-2041; handlers
  lltoolpie.cpp:567-689; LLViewerInput::handleMouse's double_click_sp conversion), default **no action**.
  Added `ViewerSettings.WorldDoubleClickAction` (0 none / 1 walk / 2 teleport), a Preferences > World
  combo, and `/input {"action":"doubleClickAction","mode":N}`. `WorldViewport.TryHandleDoubleClickNavigation`
  consumes the second click (the first keeps its normal click action), crosshair-picks in mouselook, and
  applies the official branch table through the pure `WorldDoubleClickNavigation`: a walk click on yourself
  targets 3 m along the camera's at-axis, a teleport to yourself is ignored, and a teleport to an object
  with a touch handler or click action is ignored. `MainViewModel.WalkToWorldPointAsync` starts the
  live-verified `Movement.WalkToAsync` autopilot (refused while flying/sitting, like the official);
  `TeleportToWorldPointAsync` uses `Movement.TeleportWithinRegionAsync` (TeleportLocal). Diagnostics
  `press` now accepts `clickCount: 2`, and the response reports `WalkTo`/`TeleportTo`/`TeleportToIgnored`
  in `lastClickAction`.
- [x] **Destination blob.** walk_to's LLHUDEffectBlob at the target (lltoolpie.cpp:626-631): a
  camera-facing soft dot 5 px in radius, colour (170,210,190), alpha fading linearly to zero over 3 s
  (`clamp_rescale`, llhudeffectblob.cpp:54-100), drawn with the depth test off like every HUD object
  (llhudobject.cpp:279) so it stays visible through walls. Ported as `WorldViewport.DrawNavigateMarker`
  (procedural radial falloff instead of the Camera_Drag_Dot image, `WorldNavigateMarker` for the
  pixel-vector math and fade) on its own tiny program; the fade follows the render clock so freezeTime
  pins it. Shown for walk requests only — teleport_to shows just the 0.25 s context-menu spiral, which
  this viewer does not render. Diagnostics: `/input {"action":"navigateMarker","x":…,"y":…,"z":…}` /
  `{"clear":true}` and `frameLoop.navigateMarkerActive/target/vertices`.
- [x] Verification: offline fixture — mode 1 double click on the wall → `lastClickAction:"WalkTo"` and a
  surface target; mode 2 → `TeleportTo`; the Open fixture box → `TeleportToIgnored` (interaction); mode 0
  selects normally with no navigation event. The marker renders as a 10 px soft dot (screenshot diff 70
  pixels, bounds 10×9), walk double-click sets `navigateMarkerTarget` to the walk target, teleport leaves
  it clear, and unfreezing the clock expires it. 1,190 core + 797 Avalonia tests pass; six
  render-regression views pass (see the probe-recapture item below). Live GUI on Sandbox Island
  (2026-12-12): double-click walk → `WalkTo`, `renderer.frameLoop.navigateMarkerActive:true` with
  `navigateMarkerVertices:6` (one camera-facing quad) and the target matching the clicked terrain point,
  ended with "Arrived at the clicked point."; double-click teleport → `TeleportTo` and a 34 m same-region
  jump to the clicked point ("Teleported to 120, 177, 26"). Live login used the debug digest hook
  (`LIBFOPSLOP_VIEWER_TEST_*`): the smoke file stores DPAPI-protected raw MD5 digests, and the normal login
  form would hash that again and get `LoginRejected`.

## Left-drag camera steering (2026-12-12)

- [x] **Plain left drag steers the camera around the avatar (official arcball).** LLToolPie::handleHover
  starts camera steering once a left-button drag passes DRAG_N_DROP_DISTANCE_THRESHOLD (3 px, llui.h:54)
  when the press did not start a grab or a click action and the camera focus is on the avatar
  (lltoolpie.cpp:752-770; startCameraSteering/steerCameraWithMouse at 2058-2185). Previously only a
  drag starting on the avatar orbited; dragging ground or a non-grabbable object did nothing. The press
  path now captures the official steering pick (the press pick point; 3 m along the camera's at-axis for
  a press on our own avatar or an attachment; a point 100 m along the mouse ray when the pick is
  invalid), DragCameraTo applies the 3 px threshold, and crossing it shows the steering blob (the same
  destination dot with the official 2 s duration, lltoolpie.cpp:2098-2102). Each sample then runs the
  real `steerCameraWithMouse` math in the pure `WorldCameraSteering` helper: the rotation centre is the
  avatar's vertical axis raised to the pick's height, the sphere radius is the pick's distance clamped to
  0.2× the camera distance, the camera is projected onto the centre's height, both horizontal mouse rays
  are intersected with the sphere (FAR intersection), and the difference of their at/left angles becomes
  the yaw delta, negated when the start-time `mClockwise` dot is negative. There is no pitch component.
  The delta turns the **agent body**, not an orbit offset: the library gained
  `MovementClient.YawAsync`/`MotionCommand.Yaw`, which mirrors LLAgent::yaw (add to body yaw, keep pitch,
  one AgentUpdate) and is a no-op while a script holds either yaw control (bits 8/9,
  llagent.cpp:1524-1530,3502-3506). The GUI applies the delta to a local steering heading immediately
  (camera and self mesh follow it) and pushes the accumulated yaw at most every 50 ms, the same pattern
  as the mouselook look push; releasing flushes the last delta. Like the official, steering has no
  effect when the camera is not following the avatar; unlike a plain orbit drag it leaves
  `orbit.yaw` unchanged.
- [x] Verification (2026-12-12): unit tests cover the sphere angle (a known 3-4-5 ray), identical-ray
  zero, clockwise negation, the official tangent fallback (including the old-ray fallback's
  `mouse_ray`-sign copy/paste in lltoolpie.cpp:2138-2146, reproduced for parity), and vertical-ray
  rejection; library tests cover the AgentUpdate yaw and the script-yaw-grab gate. Live Sandbox Island:
  pressing terrain 13.9 m ahead, then dragging 120 px right, set `frameLoop.cameraSteeringActive:true`
  with the matching `cameraSteerTarget`, turned the body yaw 1.5708 → 1.8631 (+0.292 rad), sent 9
  AgentUpdates, kept `orbit.yaw` at 0 and `followingAvatar:true`, showed the 2 s destination marker at
  the pick, and cleared the steering state on release (`pointer` events record the start/end). 1,192
  core + 809 Avalonia tests pass. The offline fixture has no agent session, so a fixture drag now arms
  steering but cannot turn the body (previous rounds' fixture steering check is superseded); the six
  render-regression views are unaffected (no drag in the harness).
- [x] **Residual regression variance — the two-state bug (fixed).** Some fresh fixture sessions rendered
  the scene in a second, stable state (water view 42,688 px / 5.8 %, mask/hud 5.1 %, default 0.17 %,
  beam 1.1 %; the reflection view was identical). Narrowing chain: the `waterdepth` debug view proved the
  differing pixels were not water-surface pixels; `-Views water,<variant>` A/Bs showed the difference
  disappears only with **directional shadows off** (water fog, point and spot shadows did nothing); the
  cascade count/split/centre/light and `frameLoop` shadow state were identical in both states, so the
  cached directional shadow-map *content* was the variable. Root cause: the cascade cache invalidates
  only on static-scene revision, light direction, centre movement and `_frameHasMovingObjects`, so a map
  captured at an arbitrary earlier moment (e.g., before the freeze-triggered flexible rebuild landed, or
  under another view's camera) stayed in use for the whole session — a dynamic caster (the flexible prim)
  posed differently between sessions. Fixes: swapping the flexible/self-avatar/remote-avatar meshes now
  marks `_shadowNeedsCapture`, and on a frozen clock the cascades refresh continuously (one per frame, so
  both are current within two frames), removing all camera/session-history dependence from captures.
  Verified: two independent fresh sessions produce byte-identical captures for every view, and after
  re-baselining (the old baselines had baked in a history-dependent shadow) two more fresh sessions pass
  with max 0 (beam: the usual tiny AA variance). The `waterdepth` and
  `waterfogoff`/`pointshadowsoff`/`spotshadowsoff`/`dirshadowsoff` investigation views stay available for
  future shadow/water A/Bs.

## Render-regression probe recapture (2026-12-12)

- [x] **Start-up frame timing leaked into the water reflections.** A fixture session failed the
  regression deterministically (`water`/`mask`/`hud` ~5 % of pixels, the failing session's own rerun
  byte-identical) while fresh sessions passed: the reflection-probe cubemaps are captured over the first
  start-up frames at whatever animation phase the frame timing produces, and the water (planar reflection
  disabled) and env-mapped surfaces reflect them. Added `recaptureProbes`, which calls
  `Scene.MarkProbesStale` so the incremental six-faces-per-probe capture re-runs in the current state,
  `frameLoop.probeCaptureCount/probeCapturesPending` for completion, and a harness step that freezes the
  clock at 3.5 s (the views' phase) and waits for pending == 0 before capturing. All six baselines were
  re-saved and two fresh sessions now reproduce the water-affected views with identical means
  (0.076/0.077) — previously one session's start-up phase could shift them by ~5 %.
- [x] Test counts after this round: 1,190 core + 797 Avalonia; six-view regression passes in-session and
  from fresh sessions A/B.

## Open click action and object contents (2026-12-12)

- [x] **Open is a real click action.** final_click_action's CLICK_ACTION_OPEN branch
  (lltoolpie.cpp:345-356) consumed the click but fell through to grab/touch here. It now always consumes
  the click (the official returns true even when the object cannot be opened) and then runs
  `LLViewerObject::allowOpen` (llviewerobject.cpp:7129-7134): the root's flags must not carry
  InventoryEmpty and must show OwnedByYou or CanModify. `WorldObjectOpenRules.CanOpen` is the pure gate
  (the enum bits match object_flags.h exactly); the viewport routes Open like Sit/Pay/Buy, the view model
  re-checks the observed root (`ResolveObservedRoot`, scene flags offline) and raises
  `ObjectContentsRequested`, and MainWindow shows the new `ObjectContentsWindow` (contents read through
  `Objects.GetInventoryAsync` — the same AIS-with-legacy-fallback path live-exercised by
  ObjectInventoryChecks) and re-targets an already-open window. The context menu offers "Open" when the
  gate passes. Play/OpenMedia still need a media engine and keep the documented touch fallback.
- [x] **Agents can test the gate without the UI.** `GET /objectinventory?id=` returns the serial, items
  (name/description/asset/creator, script running/faulted/runtime) and the `canOpen` verdict; `/events`
  records `Open click action` (with canOpen) and `Object contents window requested`. The fixture gained an
  owned Open box at (120,128,22.5), behind every standard regression camera (pose: cameraPose eye
  (124,128,24) focus (120,128,22.5)).
- [x] Verification: offline fixture press on the box → `lastClickAction:"Open"`, `objectGrabActive:false`,
  events `Open click action {canOpen:true}` + `Object contents window requested`; `GET /objectinventory`
  answers 503 offline as designed. 1,190 core + 781 Avalonia tests pass (new CanOpen theories and menu
  entry). The six render-regression views were re-baselined with the new fixture object and pass
  (same-session means 0.000–0.028; the object's contribution is part of the reference now).

## Grab tractor beam (2026-12-12)

- [x] **Selection/grab tractor beam.** The viewer streams glowing dots from the avatar's hand to the
  object being grabbed (`LLVOAvatarSelf::idleUpdateTractorBeam` creating `LLHUDEffectBeam`;
  llhudeffectbeam.cpp:225-347): five dots on staggered 0.075 s flights (0.375 s per cycle), starting at
  the source and fading over the last half of the flight, with the scale pulsing as
  `0.025 + |0.05 sin(2π(frac − t))|`. Ported as a pure `WorldSelectionBeam.Sample` helper (unit-tested
  for stagger, fade, bounds, wraparound and non-finite time) and a `DrawSelectionBeam` pass: camera-facing
  white quads on the depth-tested buffer after the selection silhouette, alpha-blended without depth
  writes, sourced from the presented self root plus a hand-height offset (this renderer exposes no named
  skeleton joints; the official uses the left-wrist joint) and targeted at the current grab point. The
  effect color is the configurable `EffectColor` (white default) in the official; white only here.
  `frameLoop.beamReady`/`beamVertices`/`beamSource`/`beamTarget` report the pass, which made the initial
  wrong-scene debugging cheap.
- [x] **Beam dot fidelity (circular silhouettes).** The official LLHUDEffectBeam draws each dot as an
  unlit sphere (`gSphere.render()`, llhudeffectbeam.cpp:303) — at these scales a flat-coloured disc, not a
  square. The beam vertex layout now carries a quad corner (position, colour, corner = nine floats per
  vertex) and the fragment shader discards outside a smoothly-edged radius, so the dots render as round
  discs matching the sphere silhouette. Verified: consecutive beam captures are identical, the dot is a
  round circle in the frozen beam view, and the beam baseline was re-saved (full six-view regression
  passes).
- [x] Verified live in the offline fixture: Ctrl+grab on a prim reports `beamVertices:30` (five dots) and
  a frozen-clock A/B capture shows the dot stream over the scene; release stops it. Captures:
  `agent-temp/beam3-on.png`, `agent-temp/beam-frozen-on.png`.
- [x] **Six-view baselines pinned at High.** The beam capture needs a dedicated `beam` view (side camera,
  Control+press on the wall). Adding it exposed that the old five baselines came from an unpinned run
  whose quality state changed between views: the `default` baseline shows a water reflection while the
  identical-camera `hud` baseline does not (they differ only in the 28,945-pixel near-water region), so
  every fresh session failed `default` there regardless of the beam. The harness now pins the tier
  explicitly (`-QualityLevel`, default 2 = High — the reflection view and the wall's mirror probe exist
  only at level 2+) and asserts the tier took effect before capturing. All six views were re-baselined at
  High on 2026-12-12: same-session reruns are byte-identical and a fresh fixture session reproduces
  within AA tolerance (means 0.000–0.060, no view over the changed threshold). 1,190 core + 772
  Avalonia tests pass.

## Fixture initialization diagnosis and injected release fix (2026-12-12)

- [x] **The "3D initializing" stall was a red herring.** `/status.renderer.frameLoop` now reports
  `attached`, `renderedFrames`, `renderTimerRunning`, `topLevelKind`, `topLevelHandlePresent` and
  `userInteractive`, and a `renderer` diagnostics event fires once if no frame arrives within 10 s of
  attachment. Reporting showed `attached:false`, `topLevelKind:null` for the "stuck" fixture: it starts
  on the **Chat tab**, so the viewport is not realized until `/input {"action":"selectWorld"}` (the
  render-regression harness always posts it; ad-hoc smokes did not). Selecting World renders normally.
- [x] **Injected releases now run the real release path.** `InjectPointerReleased` only called
  `EndCameraDrag`, so a diagnostics-injected grab (and a script click) never ended; the release logic was
  extracted to `HandlePointerRelease`, shared by the real pointer handler and the synthetic action. The
  `press`/`move`/`release` responses now also report `objectGrabActive`, `grabRejection` and
  `lastClickAction` (documented in the README).
- [x] Verification: in-app diagnostics smoke on a fresh fixture — Ctrl+press on a fixture prim →
  `objectGrabActive:true`, move → still true, release → false; all five render-regression views pass on
  the final build (means 0.001–0.032, zero changed pixels); 1,190 core + 770 Avalonia tests pass.

## Buy flow and object purchase confirmation (2026-12-12)

- [x] **Buy click action and context entry.** The library's `Objects.BuyAsync` (ObjectBuy +
  MoneyBalanceReply, already live-exercised) now has a GUI flow: the context menu offers a `Buy…` entry
  for objects whose observed properties are for sale (labelled with the price, from `SaleType`/`SalePrice`
  on the interaction state), a Buy click action resolves to the same flow (final_click_action), and the
  shell reads the live properties (`GetObjectSaleInfoAsync`), confirms type and price, then sends the
  purchase and reports the balance reply. "Not for sale" announces instead of sending anything.
  Diagnostics: the buy request rides the existing interaction queue; failures report through the normal
  error path.
- [x] Tests: the context-menu suite now covers the Buy primary entry, the priced and free
  `Buy… (L$…)` entries, and that Open/Play/OpenMedia still fall back to Touch. (The earlier "fixture
  refuses to attach" note was investigated in the fixture-initialization section above: the viewport was
  simply never selected onto the World tab. All five regression views pass on the later builds.)

## Object click actions on plain clicks (2026-12-12)

- [x] **Click-action routing (final_click_action).** The viewer runs an object's click action on a plain
  left mousedown before the grab/touch path (LLToolPie::useClickAction/handleLeftClickPick,
  lltoolpie.cpp:280-340,463-497): a typed action on the clicked part wins, the linkset root's action applies
  otherwise, and a disabled root disables the set unless the part defines its own. The renderer now carries
  `WorldObjectSnapshot.ClickAction` on `WorldSceneObject`, resolves the action in the viewport (public
  `ResolveClickAction`, unit-tested) and performs Sit (SitOnObjectAsync, but only when not already seated —
  an already-seated click falls through to touch), Pay (only when the part or root takes money; otherwise
  touch, as the viewer does) and Zoom (camera focus at the click point, the existing context-menu focus);
  Disabled consumes the click without touching. Touch and the not-yet-implemented Buy/Open/Play/OpenMedia
  actions fall through to the grab/touch/selection path. Mouselook skips click actions (they belong to the
  pie tool). Diagnostics: the action name is recorded as a `pointer` event and returned as
  `lastClickAction` from the input endpoint.
- [x] **Enter opens chat; hover cursor feedback.** Enter on the World tab focuses the chat entry
  (`key_bindings.xml start_chat`) and F8 (Focus message box) now switches to the Chat tab before
  focusing the composer, which previously did nothing while World was selected. The viewport also shows
  the viewer's hover cursors: hand over touchable or click-action objects and SizeAll over physical
  movable ones, picked at 20 Hz while hovering, hidden in mouselook/flycam and restored on exit
  (LLToolPie::handleHover, lltoolpie.cpp:700-816). Not unit-tested (UI-level); suites stay green.
- [x] Tests: `ClickActionsResolveLikeFinalClickAction` theories (part action precedence, root inheritance,
  disabled-root rules). The render-regression harness could not be re-run that round because the fixture
  appeared stuck at "3D initializing"; the fixture-initialization section above shows it was only the
  unselected World tab, and later builds pass all five views.

## Official grab tool and click-touch (2026-12-12)

- [x] **Streaming object grab (LLToolGrab).** A plain left press on a physical or touch-handling object now
  starts the viewer grab tool instead of only selecting it: ObjectGrab on the press, ObjectGrabUpdate while
  the pointer moves and ObjectDeGrab on release, which is also the **touch** a scripted object receives for
  a click (lltoolpie.cpp:400-417, lltoolgrab.cpp:216-310,380-423,484-760). The pointer math is the official
  grab plane: camera-left and toward-camera axes at 0.0075 m/px, camera-up for vertical drags, the hidden
  offset measured from the camera, and the point clamped to land height and MAX_OBJECT_Z
  (lltoolgrab.cpp:477-478,596-668,838-876). Ctrl is the grab override (DEFAULT_GRAB_MASK = MASK_CONTROL,
  lltoolpie.cpp:1428-1438): Ctrl+left grabs any object, Ctrl alone drags vertically, Ctrl+Shift runs the
  spin tool (ObjectSpinStart/Update/Stop at 0.01 rad/px, llviewerinput is already in the client library).
  HUD prims keep the existing touch path; avatars, the self avatar and its attachments keep orbit/select;
  non-physical, non-scripted objects still just select.
- [x] **Library API.** New `ObjectGrabSession(Begin/Update/End)` in `ObjectController`/`ObjectsClient`:
  Begin resolves the picked part and linkset root, computes GrabOffsetInitial in the root frame and sends
  ObjectGrab without the selection/property handshake or a readback; Update stamps the elapsed milliseconds
  and sends ObjectGrabUpdate; End sends ObjectDeGrab with the pick surface. The live `object-drag` feature
  gained a streaming-grab phase (`StreamingGrabObserverConfirmed`) that drives Begin + four Updates + End and
  requires both bots to observe the destination; Passed live.
- [x] **GUI wiring.** `WorldSceneObject.Flags` now carries the prim flags from the object update, the viewport
  runs the grab state machine (`TryBeginObjectGrab`, `ApplyObjectGrabDelta`, capture/release/capture-loss
  handling, same-region guard via `ActiveRegionHandle`), and the view model streams updates through a 15 ms
  throttle and owns the session; a spin session ignores positions and sends SpinBy deltas. Window
  deactivation, viewport focus loss and pointer-capture loss end the grab like
  `LLToolGrabBase::onMouseCaptureLost`. Mouselook keeps the script-grab precedence: a script-owned ML button
  consumes the click (no touch), matching LLToolCompGun's grabbed branch; the plain LBUTTON artifacts the
  official grab tool sends in mouselook are not replicated.
- [x] Tests: `StreamingGrabSendsGrabUpdatesAndTheReleaseTouchForTheClickedPart` (ObjectGrab/ObjectGrabUpdate/
  ObjectDeGrab bodies and offsets). 1,190 core + 763 Avalonia tests pass; all five render-regression views
  pass (mean 0.001-0.030, zero changed pixels) on the build carrying this round's renderer code. Live:
  `object-drag` Passed with the streaming-grab phase. The `press`/`move`/`release` diagnostics now report
  `objectGrabActive` and the `grabRejection` reason (`no-pick`, `hud`, `avatar`, `attachment`,
  `not-grabbable`, `other-region`, `root-missing`, ...) so an agent can explain a click that did not grab.
  The earlier in-app smoke failure was the unselected World tab (see the fixture-initialization section);
  with `selectWorld` posted first the grab lifecycle verifies (press/move active, release inactive).

## Official input bindings completion (2026-12-12)

- [x] **Crouch (Shift+C).** The official `toggle_down` action latches `LLAgent::mCrouch`, and while
  `isCrouching` (not flying) the main loop sends a per-frame `moveUp(-1)` (llviewerinput.cpp:124-137,
  llagent.cpp:355-358,787-800,931, llappviewer.cpp:1549-1552). The client now latches the crouch in the
  movement controller and ORs `UP_NEG|FAST_UP` into every AgentUpdate while active; Shift+C toggles it,
  jumping (`moveUp(positive)`) and flying clear it, and `MovementDiagnostics.Crouching` /
  `Movement.Crouching` / `MainViewModel.IsCrouching` report it (the status line shows "crouched").
- [x] **Flycam bindings corrected to key_bindings.xml.** The unmodified arrows were moving the free
  camera; officially they yaw and pitch it. New `WorldKeyboardBindings.FlycamForKey`: W/S move, A/D truck,
  E/C rise/sink, Left/Right yaw, Up/Down pitch, Alt yaw/pitch/forward, Ctrl+Alt+W/S pitch,
  Ctrl+Alt+Shift+A/D/W/S truck and rise/sink, with no modifier-less arrow movement. Z now exits the
  flycam (official `toggle_flycam`) and Home is accepted as `flycam_unroll` (this camera has no roll).
- [x] **Sitting camera keys.** The sitting toolset drives the camera, not the avatar: A/D and Left/Right
  spin around the seated avatar, W/S and Up/Down orbit in/out, E/C and PageUp/PageDown pitch
  (key_bindings.xml sitting; llviewerinput.cpp:418-575). The shell maps those keys through the same
  orbit/dolly/pitch input as the third-person Alt keys, except when a script grabbed the matching
  control (yaw 8/9 for A/D, at-position/at-neg 0/1 for W/S), in which case the keys keep driving the
  avatar as the vehicle-driving fallback does. Shift+A/D stay strafes; seated Shift+C pitches the camera
  (the sitting toolset has no toggle_down), and while seated the unmodified camera keys win over the
  crouch toggle.
- [x] Tests: `CrouchHoldsTheDownControlUntilJumpOrFlightClearsIt` (crouch pulse + persistence + jump/fly
  clears, tolerating reliable retransmissions) and the `FlycamForKey`/`SittingCameraForKey`/
  `IsCrouchToggleKey` theories. 1,189 core + 763 Avalonia tests pass; all five render-regression views
  pass (mean 0.001-0.031, zero changed pixels).

## Mouselook input round (2026-12-12)

- [x] **Edge-safe mouselook turning.** Avalonia exposes neither raw mouse input nor a cursor-warp API, so
  the hidden captured pointer stalled the look once the physical cursor touched a screen edge. The
  viewport now reads the physical cursor through `user32` (`MouselookPointer.GetCursorPos`) each move and
  recenters it on the viewport centre (`ClientToScreen` + `SetCursorPos`), which is the Avalonia
  equivalent of the official raw WM_INPUT deltas plus `LLViewerWindow::moveCursorToCenter`
  (llviewerwindow.cpp:3548-3585, 4151-4170; `LLWindowWin32::gatherInput`). Reading `GetCursorPos` as the
  delta source makes the recenter message an exact zero-delta sample; the client-coordinate fallback
  stays for other platforms. The measurement lives behind `MouselookPointer` so a future raw-input hook
  can replace it without touching the look pipeline.
- [x] **Script-grabbed left clicks.** When a script took the left mouse button
  (`LLAgent::leftButtonGrabbed`, llagent.cpp:3493-3501, including pass-on grabs), an unmodified left
  press in mouselook or third person becomes the one-update `AGENT_CONTROL_ML_LBUTTON_DOWN/UP` or
  `AGENT_CONTROL_LBUTTON_DOWN/UP` control and never reaches picking/selection, matching
  `script_trigger_lbutton` (llviewerinput.cpp:931-967). The library gained
  `Scripts.LeftButtonGrabbed(bool mouselook)`, `Movement.SetMouseButtonAsync(bool down)` and a
  `MouseButton` motion command that ORs the ephemeral flag into exactly one AgentUpdate; the viewport
  consumes the press, captures the pointer for a reliable up edge, and re-checks the grab on release
  like the official key-up handler. `/events.script-controls` unchanged; the click edges are visible in
  the AgentUpdate control bits.
- [x] **Head-relative mouselook eye.** The fixed 1.65 m eye is now a measured, smoothed height: the
  renderer resolves the self avatar's rigid head-attachment height at 20 Hz with the name-tag anchor
  resolver, clamps it to the classic 1.65 m ceiling (a skull-point hat must not lift the eye) and eases
  it like `LLVOAvatar::updateHeadOffset` (llvoavatar.cpp:5117) into `WorldCamera.MouselookEyeHeight`
  (llagentcamera.cpp:1862-1898 places the eye at the animated eye joint). Small/chibi and low mesh-body
  avatars get a correct first-person eye; rigged-mesh-only heads keep the classic fallback. `/camera`
  reports `mouselookEyeHeight` for AI debugging.
- [x] Tests: the AgentUpdate button-pair pulses in both camera modes, the pass-on grab rule via a
  simulated `ScriptControlChange`, and the eye-height clamp/fallback camera test. 1,188 core + 730
  Avalonia tests pass; all five render-regression views pass (mean 0.001–0.031, zero changed pixels).

## Legacy Windlight environment rendering (2026-12-12)

- [x] **Legacy EnvironmentSettings feed the renderer.** A region without the ExtEnvironment capability used
  to fall straight to fixed daylight even when its EnvironmentSettings capability served legacy Windlight
  presets; the official viewer switches to the legacy converter when EEP is unavailable
  (`LLEnvironment::requestParcel` -> `LLEnvironmentRequest`, llenvironment.cpp:1871-1895,
  llwlhandlers.cpp:75-149). Added `EnvironmentSettings.FromLegacy`, a port of
  `LLSettingsVODay::buildFromLegacyMessage` (llsettingsvo.cpp:1320-1374) with
  `LLSettingsSky::translateLegacySettings` (llsettingssky.cpp:989-1118) and
  `LLSettingsWater::translateLegacySettings` (llsettingswater.cpp:164-233): named presets become
  `sky:<name>` frames (colors copied, `legacy_haze` inner map, `star_brightness × 250`, cloud scroll rebased
  on (10,10) with per-axis enable gates, radii/arc scalars), the day-cycle keyframe array becomes the sky
  track (water track at 0), the water map becomes the `water:` frame under EEP key names, and east/sun
  angles become sun/moon quaternions (azimuth = −east angle, moon diametrically opposed). The default
  four-hour day and the effective `{0, 10001, 10002}` altitude thresholds match
  `EnvironmentInfo::extractLegacy` (llenvironment.cpp:2304-2331). `MainViewModel` now tries this path when
  the ExtEnvironment fetch is refused (`TryLoadLegacyEnvironmentLightingAsync`) and records the applied
  frames/day length in `environment` diagnostics; only a missing grant or unusable document falls back to
  fixed daylight.
- [x] **Corrected the legacy document layout.** Live probing showed the capability answers
  `[region info, day cycle array, sky preset map, water map]`, exactly what the official builder consumes
  (entry 1 iterated as the keyframe array, entry 2 as named sky presets, entry 3 as the water map). The
  `LegacyEnvironmentSettings` record had those three payloads mislabeled (water/day/sky); it is now
  `(DayCycle, Sky, Water)` and the live feature asserts the array/map/map shapes instead of just entry
  count. Sandbox Island returns 8 sky presets and 8 day-cycle keyframes.
- [x] Tests: `LegacyEnvironmentDocumentConvertsIntoTheRenderedDayCycle` (protocol converter: track shapes,
  `legacy_haze`, star scaling, scroll rebase, sun/moon directions, water mapping, wrong-region rejection)
  and `LegacyWindlightDocumentDrivesTheResolvedLighting` (Avalonia: `WorldEnvironment.Resolve` on converted
  settings yields the expected sun direction, daylight, water fog/color and star brightness); the
  `environment-legacy` live feature passed with the shape assertions. Full suites: 1,186 core + 729
  Avalonia tests pass.

## Border rendering, real pointer input and seamless crossings (2026-12-12)

- [x] **Real mouse input reaches the 3D view.** Avalonia's composition hit testing is draw-list driven:
  `CompositionDrawListVisual.HitTest` returns false when the visual has no draw list and no custom hit test.
  `OpenGlControlBase` renders through a child composition surface, so `WorldViewport` had no draw list of its
  own and real presses fell through to the tab's background Grid (`InputHitTest` returned the Grid; the
  viewport's own `HitTest` returned null). Diagnostics `press` calls `BeginPointerInteraction` directly, which
  is why injected clicks worked while a real mouse did nothing. Implemented `ICustomHitTest` on
  `WorldViewport` (`new Rect(Bounds.Size).Contains(point)`), restoring hover/press/release/wheel delivery,
  click-to-focus, left-click selection, the right-click object menu and wheel zoom. Added the `hitTest`
  diagnostics action and `pointer` event category (hover throttled to 1/s; presses/releases/wheel always).
- [x] **Neighbouring regions render their contents.** `ViewerSettings.NeighborRegionLimit` defaulted to 0, so
  no child agents were ever opened; the default is now 8 (all surrounding regions), still configurable to
  "None (current region only)". `HandleRenderObjectChanged`, `HandleRenderMaterialOverride` and
  `UpsertRenderAvatar` dropped every entity outside the active region; they now shift adjacent-region entities
  with `WorldTerrainCoordinates.TryGetSceneOffset` (region handles store the SW corner in global metres, so
  the delta is an exact ±256 m vector). Unparented roots carry the offset; linkset children stay parent-local.
  `/status.scene` now reports `connectedRegions` and `neighbourTerrainPatches` for diagnosing border gaps.
- [x] **Crossings keep the streamed world.** Region entry used to call `RenderScene.ClearPreservingSelfAvatar`,
  wiping terrain/objects/textures; simulators do not resend terrain already delivered to the agent's child
  circuit, so the border world stayed empty after a crossing. `WorldScene.TranslateAll` re-bases every root
  object and terrain patch by the 256 m handle delta, and `HandleRegionEntered` uses it when the previous and
  new regions are adjacent (distant teleports still clear). Ahern→Morris walk: terrain stayed 1024 patches
  (768 neighbour), objects 2743, avatars 19, Z≈40 throughout; looking back across the border showed the Ahern
  infohub, terrain and resident tags.
- [x] **Movement works immediately after login.** World hit testing failing kept focus in the hidden Chat
  composer; the window's tunnel key handler treated WASD as text entry and ignored it, while the Jump button
  moved focus out of the composer (the "jump once" workaround). The tab switch now re-focuses `WorldViewport`
  after layout, and a hold set before `MovementConfirmed`/`RegionEntered` is re-sent once movement is ready
  instead of staying swallowed while the key auto-repeat stays suppressed. Live: a real W keydown immediately
  after login (no jump) held Forward and moved the avatar.
- [x] **Per-region SimulatorFeatures across the border (2026-12-12).** Each child region now fetches and stores
  its own SimulatorFeatures document from its EstablishAgentCommunication seed, with the viewer's 30-attempt
  retry policy and a seed re-fetch on 404/410 (`NeighborRegionLink.SimulatorFeatures`,
  `RegionsClient.GetSimulatorFeatures`). Per-object decisions use the owning region's document — the convex-hull
  support check for a neighbour object reads that region's physics shape types. Live Ahern smoke: three child
  documents parsed (`avatarHoverHeight=true`, `pbrTerrain=true`, `physicsShapeTypes=["convex","none","prim"]`,
  `maxMaterialsPerTransaction=50`) and recorded under the `neighbor` `/events` category.
- [x] Diagnostics/tools added: `teleportRegion` (grid indices + region-local position), `hitTest`, `pointer`
  events, `neighbor` feature events, `/status.scene.connectedRegions` and `neighbourTerrainPatches`.
  Verification: 1,167 core + 661 Avalonia tests pass; live border captures in
  `agent-temp/ahern-east-edge-albedo.png`, `neighbour-avatar-across-border.png` and
  `morris-into-ahern-albedo.png`. A daylight border pass (`environmentPosition` 0.5) across Ahern's west and
  south borders found continuous terrain with no visible seams at the welcome-area corner
  (`agent-temp/day-border-west.png`, `day-border-south.png`).
- [x] **Per-region water bodies (2026-12-12).** Each connected region now contributes its own 256 m water
  quad at its handshake height (`WorldWaterBody`, `WorldScene.SetWaterBodies`,
  `SecondLifeSceneGeometry.AddWaterBodies`), and the cells around the camera that no connected region owns
  get hole water at the agent region's height, mirroring `LLWorld::updateWaterObjects`
  (llworld.cpp:945-1005; `LLViewerRegion::getWaterHeight`). `RefreshRenderWaterBodies` rebuilds the list on
  the active handshake, child ready/close, region entry and tracking reset; `/status.scene.waterBodies` and
  `neighbourWaterHeights` expose the state, and a differing neighbour height still records a `neighbor`
  diagnostic. The water shading uniforms still use the agent/camera region height, as the viewer does
  (`LLEnvironment::getWaterHeight`), except for the camera-underwater region case. Tests: 662 Avalonia tests
  pass, including `WaterBodiesRenderEachRegionAtItsOwnHeight`; all five render-regression views pass
  (default 0.084, water 0.090, mask 0.584, hud 0.084, reflection 0.078 mean).
- [x] **Per-region terrain materials from child handshakes (2026-12-12).** Terrain draw pools are per region
  in the viewer (`LLDrawPoolTerrain` resolves `regionp->getComposition()` and is "associated with a single
  region", lldrawpoolterrain.cpp:116-118,647). `WorldTerrainPatch` now carries its source `RegionHandle`,
  `WorldScene.SetTerrainMaterials` maps handles to `WorldTerrainMaterial`, and the mesh builder creates one
  material slot per distinct region material (slot 0 stays the agent default so prim face slots keep their
  order; equal region materials share slot 0, and terrain batches key on the height bands as well as the
  textures). `RegionsClient.GetHandshake` exposes each child's RegionHandshake and `RefreshNeighborTerrainMaterial`
  builds the material from that region's detail textures/height bands plus its SimulatorFeatures PBR flags;
  materials are removed when a child closes and cleared when a non-adjacent region entry discards the patches.
  `/status.scene.regionTerrainMaterials` reports the map size. Tests: `TerrainPatchesUseTheirRegionsMaterial`;
  663 Avalonia tests pass and all five render-regression views pass (default 0.069, water 0.076, mask 0.568,
  hud 0.069, reflection 0.076 mean).
- [x] **Per-region ExtEnvironment documents (2026-12-12).** Each child region now loads its own ExtEnvironment
  document through its seeded capability (with the grid-wide ViewerAsset resolution for external day-cycle
  assets and a seed re-fetch on 404/410), stores it on `NeighborRegionLink` and exposes it through
  `RegionsClient.GetEnvironment(handle)`; `neighbor` diagnostics report the name, default flag, day length,
  day offset, track count and day asset, or the failure code. The active region's last document is kept as
  well. Tests: `NeighbourEnvironmentIsFetchedFromTheChildSeed`; 1,168 core + 663 Avalonia tests pass.
- [x] **Per-region PBR terrain materials (2026-12-12).** Capability sends can now be addressed by region handle
  (`SendRegionCapabilityAsync`/`WithRegionCapabilityAsync`, with object-addressed sends delegating to them), and
  `ObjectsClient.GetTerrainMaterialOverridesForRegionAsync` reads a connected region's ModifyRegion overrides.
  `LoadNeighborTerrainPbrMaterialsAsync` fetches each neighbour's terrain detail GLTF materials (grid-wide
  ViewerAsset, cached) plus that region's overrides and updates the region's `WorldTerrainMaterial` only while
  its detail set is unchanged. Offline: `TerrainMaterialOverridesForANeighbourRegionUseItsOwnCapability`;
  1,169 core + 663 Avalonia tests pass.
- [x] **Per-region environment rendering (2026-12-12).** The active region's ExtEnvironment document now
  drives the sky through the official transition: on a region entry the presented light sample blends to the
  destination region's own document over `TRANSITION_DEFAULT` (5 s) for a walk or `TRANSITION_FAST` (1 s)
  during a teleport (`LLEnvironment::updateEnvironment`, llenvironment.cpp:812,1498-1520, with the request
  callback's teleport choice at 1879-1900). `WorldEnvironmentLighting.Lerp` mirrors `LLSettingsSky::blend`:
  numeric settings (sunlight/horizon/zenith, water fog and Fresnel, cloud layer, moisture/ice/droplet and
  the atmospheric coefficients) interpolate linearly, sun and moon directions normalize after the blend, and
  texture ids switch at the blender's strict 0.5 break point (llsettingsbase.cpp:336,391). The outgoing
  sample stays on screen until the new document is available, both sky frames' textures are requested when
  the blend starts, and the environment is re-resolved on a 66 ms fade timer while blending (the 1 s world
  timer otherwise). The destination region's child ExtEnvironment document — already fetched through its
  child seed — is captured before `CloseAllNeighbors` and retained as the active environment across the
  promotion, so the border blend starts immediately instead of after the agent capability round trip;
  identical child/agent parses do not restart the blend (`EnvironmentDocumentsMatch`). A region entry can be
  delivered before the client session's `Connected` task completes, so a not-ready environment request is
  retried on the world tick instead of leaving the old sky frozen. A live walk from Dore into Bonifacio
  captured the switch from `Region (legacy)` to that region's `3 hr day / 1 hr night #4` document with
  `environmentTransition` rising 0.048 → 0.922 over five seconds and the direct-light colour moving
  (0.9, 0.887, 0.883) → (0.9, 0.893, 0.900) through the intermediate samples
  (`agent-temp/env-blend-mid.png`, captured at 0.416); the cross-region teleport to Dore showed the 1 s
  blend at 0.514. Diagnostics: `/status.renderer.environmentName`, `environmentRegionHandle` and
  `environmentTransition`. Tests: `LerpBlendsTheEnvironmentSampleLinearly`,
  `LerpKeepsOppositeDirectionsUnitLength`, `EnvironmentDocumentsMatchComparesIdentityAndKeyframes`;
  666 Avalonia + 1,170 core tests pass and all five render-regression views pass (default 0.084, water
  0.090, mask 0.584, hud 0.084, reflection 0.078 mean). The same live run also exposed and fixed a separate
  movement bug: a cross-region teleport that the simulator completes as a `CrossedRegion` handoff left the
  TeleportStart movement gate set, suppressing every later AgentUpdate; `RunTeleportAsync`'s region-entry
  pump now clears it, covered by `TeleportCompletedByACrossedRegionResumesMovement`.
- [x] **Parcel environment selection (2026-12-12).** The viewer selects a parcel's own ExtEnvironment
  document over the region's (`LLEnvironment::getSelectedEnvironmentInstance` walks ENV_PARCEL before
  ENV_REGION), and clears the parcel layer when the response says the parcel inherits
  (llenvironment.cpp:1790-1810 requires a non-null `day_cycle` with both the water and ground-level sky
  tracks; `parcel_id` must name the parcel). `RefreshRenderParcelEnvironment` runs from every agent
  `ParcelProperties` (`parcelid` query through the ExtEnvironment capability), classifies the response
  with `ParcelEnvironmentDefinesItsOwnDayCycle`, keeps the previous parcel document while a new one loads,
  and retries a not-ready request on the periodic parcel refresh. `ApplyEnvironmentSelection` installs
  parcel-over-region through the same 5 s transition, and `EnvironmentDocumentsMatch` now compares frame
  values structurally — a parcel can reuse the region's keyframe names with different sky colors, and
  `LlsdXml` map record equality is reference-based, so the old layout-only check would have skipped the
  parcel sky entirely. A new `environment` diagnostics category records each parcel document (requested
  id, document id, frames/tracks, whether it owns an environment) or its failure code, and
  `/status.renderer` gained `environmentSource` (`parcel`/`region`) and `environmentParcelId`;
  `/environment` now returns the current parcel's document and `activeSource`. Logout clears all
  environment tracking so a later login to the same region refetches instead of freezing the previous
  session's sky. Live Ahern: parcel 2's document reports `parcelId=2` with zero frames/tracks, so the
  selection correctly stays on `Region (legacy)` (`environmentSource=region`), matching the official
  clear-ENV_PARCEL path; the request is re-issued on parcel changes. Tests:
  `EnvironmentDocumentsMatchComparesFrameValues`,
  `ParcelEnvironmentDefinesItsOwnDayCycleRequiresTheParcelIdAndBothTracks`; 668 Avalonia + 1,170 core
  tests pass and all five render-regression views pass (default 0.087, water 0.092, mask 0.586, hud 0.087,
  reflection 0.077 mean).
- [x] **`/events` category filtering (2026-12-12).** A streaming region records thousands of frame-hitch
  and texture rows, so the diagnostics endpoint now accepts `?category=<name>&count=<n>` in addition to
  `?after=<sequence>`: the category match is case-insensitive and `count` keeps the most recent N matching
  entries. Live Ahern: `?category=environment&count=5` returned only the parcel-environment row and
  `?category=neighbor&count=3` only the child region feature/environment rows.
- [x] **Experience-pushed environments (2026-12-12).** `PushExpEnvironment` generic messages are now
  parsed (`ClientSession.ParseEnvironmentPush`) into action, transition time, settings asset and inline
  settings instead of being surfaced raw. The viewer's selection order is ENV_PUSH before ENV_PARCEL
  before ENV_REGION (llenvironment.cpp:858,1474): a full push fetches its sky/water/daycycle settings asset
  through ViewerAsset and replaces that layer statically while keeping the other track from the base; a
  partial push merges its keys into every base frame so the authored animation continues under the
  overrides; a clear removes only the pushing experience's layer (llenvironment.cpp:3301-3373). Pushes
  apply over parcel/region changes and use the pushed `transition_time` for the blend (clamped to 0–30 s);
  a newer push or clear supersedes an asset still downloading. Diagnostics: `/status.renderer`
  `environmentSource` can now be `experience` and `environmentExperienceId` names the pushing experience;
  `/environment` reports `activeExperienceId`; the `environment` event category records each push with
  its action, transition, asset and sky/water presence. A new `environmentPush` input action drives the
  whole path without a script (`pushAction` clear/full/partial, `transitionSeconds`, `settings` as LLSD
  notation, `assetId` for full pushes) for AI A/B captures. Live Ahern: a partial sky push changed
  `environmentSource` to `experience` and the direct light from (0.9, 0.895, 0.9) to (0.9, 0.488, 0.457);
  a full push of the default day-cycle asset `5646d39e-…` blended over the requested 3 s
  (`environmentTransition` 0.238 → 0.511 → 0.762 → settled); clear returned both to `Region (legacy)`.
  Tests: `EnvironmentPushesArePublishedFromReliableGenericMessages` (parsed fields),
  `PartialEnvironmentPushCarriesTheSkyAndWaterSettings`,
  `PushedSkyEnvironmentReplacesTheSkyAndKeepsTheBaseWater`,
  `PartialPushedSkyMergesOverridesIntoEveryBaseFrame`; 670 Avalonia + 1,171 core tests pass. Multiple
  simultaneous experiences are not layered (the newest push replaces the previous one).
- [x] **Experience permission pump (2026-12-12).** The viewer's `experience_permission` pump clears an
  experience's push when the resident blocks it (instant) or forgets the preference (TRANSITION_FAST, 1 s)
  (llenvironment.cpp:2612-2621). `SetExperiencePreferenceAsync`/`ForgetExperiencePreferenceAsync` now
  publish `ExperiencePermissionChangedEvent` with the applied server permission, and the renderer clears
  an active matching push with the official transition; a different experience's block leaves the push in
  place. The `experiencePermission` diagnostics action simulates the pump locally (no grid write) so the
  path is testable without the experiences UI. Live Ahern with a synthetic push from experience 4444…:
  blocking experience 5555… left `environmentSource=experience`; blocking 4444… cleared it instantly back
  to `Region (legacy)`; a fresh push cleared by `permission=Forget` faded over one second
  (`environmentTransition` 0.353 → 0.731 → settled). Test:
  `ExperiencePreferenceChangesArePublishedForTheEnvironmentPump` (the NameGrid fixture now grants and
  routes `ExperiencePreferences` when a handler is set).
- [x] **Fixture HUD moved out of the way (2026-12-12).** The offline fixture's worn HUD panel was a
  HUD-Center attachment at half-viewport size, so its checker texture covered the middle of every
  not-logged-in capture and hid the scene under test. It is now anchored at HUD Top Left, inset 0.12 HUD
  units, at 0.2×0.2 units (about 20% of viewport height), with the child prim and the red/green
  indicator spheres scaled down inside it. All five `tools/render-regression.ps1` baselines were
  re-saved, and a verification run matches them exactly (mean 0.000, 0.0000 changed pixels). The
  fixture HUD test became `FixtureHudMeshSitsSmallInTheTopLeftCorner` (top-left inset, on-screen bounds,
  under half the viewport height, depth/indicator batches unchanged); capture
  `agent-temp/hud-top-left.png`.
- [x] **Altitude-selected sky tracks (2026-12-12).** Day cycles can author up to four sky tracks selected
  by altitude: the viewer picks the first of {0, `track_altitudes[0..2]`} the agent's region-local Z does
  not exceed, else track 4, then walks down to the nearest non-empty track
  (`LLEnvironment::calculateSkyTrackForAltitude`/`onAgentPositionHasChanged`, llenvironment.cpp:2415-2425,
  and `LLTrackBlenderLoopingTime::selectTrackNumber`, 2810-2825). The renderer previously always used the
  first track with sky keyframes. `WorldEnvironment.CalculateSkyTrackForAltitude`/`SelectSkyTrack` now
  implement the official selection (day-cycle track list is `[water, sky 1..4]`, so sky track N is
  `Tracks[N]`; a document whose selected and lower tracks are empty falls back to the first sky track
  instead of resolving an empty one). `Resolve` takes the agent altitude, `RefreshEnvironmentLighting`
  passes `Avatar.Location.Position.Z` and re-resolves when the selected track changes even if the
  day-cycle position barely moved, and `/status.renderer.environmentTrack` plus `/environment`
  `altitude`/`track` expose the state. Tests: `SkyTrackSelectionMatchesTheViewerAltitudeThresholds`,
  `ResolveSelectsTheAltitudeSkyTrack`,
  `ResolveFallsBackToTheFirstSkyTrackWhenTheSelectedAndLowerTracksAreEmpty` (673 Avalonia tests pass).
  Live Bonifacio (`track_altitudes` 1000/2000/3000, data on track 1): ground `environmentTrack=1`,
  a same-region teleport to Z≈3336 moved it to `track=4` and re-resolved the lighting (same authored
  frames via the walk-down), and returning to the ground restored track 1. A track change now also
  blends like the viewer's `LLTrackBlenderLoopingTime::switchTrack`: `TRANSITION_ALTITUDE` is 5 s, so
  the presented sample fades from the outgoing track to the incoming one instead of snapping. The same
  live run measured the blend in both directions: climbing, `environmentTransition` ran 0.162 → 0.923
  and settled; descending, 0.007 → 0.770 and settled, with `environmentTrack` flipping 1↔4. All five
  render-regression views pass (default 0.001, water 0.001, mask 0.001, hud 0.001, reflection 0.000
  mean).
- [x] **Task inventory and task-notecard capabilities follow the object's region (2026-12-12).** The
  viewer reads a task's inventory through `obj->mRegionp->getCapability("RequestTaskInventory")`
  (llviewerobject.cpp:3071,3135) and the script editor saves task notecards through
  `prim->getRegion()->getCapability("UpdateNotecardTaskInventory")` (llscripteditorws.cpp:1862-1900);
  our client still resolved both through the agent region. `ReadObjectInventoryAsync` now uses
  `SendObjectCapabilityAsync` and gates on `TryGetObjectRegionCapabilities`, so a neighbour object whose
  child region has no grants falls back to the UDP `RequestTaskInventory` on that region's circuit (the
  viewer's empty-capability path); `SaveObjectNotecardCoreAsync` uploads through the object region's
  `UpdateNotecardTaskInventory` for a cross-border object while a local object keeps the preview
  notecard's agent-region path and both-grants gate. The NameGrid fixture's child seed gained
  `RequestTaskInventory` and `UpdateNotecardTaskInventory` endpoints; new test
  `TaskNotecardSaveForANeighbourObjectUsesItsRegionsCapabilities` covers two child-region inventory GETs,
  the previous-asset transfer, the uploader and the embedded-item round trip (`TaskNotecardSaveFor...`
  asserts `NeighborTaskInventoryRequests=2`, `NeighborNotecardUploadRequests=1`).
  `TaskScriptTransferForANeighbourObjectUsesTheNeighbourCircuit` now serves the inventory over UDP,
  proving the no-grant fallback. 1,173 core tests pass; `docs/coverage-todos.md` regenerated (the
  script-editor notecard-save "Remaining" note is closed).
- [x] **Particles sample the owning region's wind (2026-12-12).** The viewer splits wind sources:
  particles use the region that owns their emitter (`regionp->mWind.getVelocity(regionp->getPosRegionFromAgent(...))`,
  llviewerpartsim.cpp:347), while flexible prims always sample `gAgent.getRegion()->mWind`
  (llflexibleobject.cpp:534). Our renderer kept only the agent region's lattice for both. `WorldScene`
  now stores a per-region wind map (`SetRegionWind`/`RemoveRegionWind`, cached `GetRegionWinds()`), the
  view model records every connected region's `RegionWindReceivedEvent` and still sets the primary field
  for the agent region (flexi), closed neighbours are pruned, `WorldSceneObject.RegionHandle` and
  `WorldParticleEmitter.RegionHandle` carry the owner, each spawned particle remembers its emitter's
  region, and `WorldParticleSimulator.Update(delta, agentWind, regionWinds)` samples the owning lattice
  with the agent field as fallback. Sources with no region (fixtures/local content) keep the old
  behaviour. Test: `ParticlesSampleTheirOwnRegionsWindLattice` (a neighbour-region emitter drifts with a
  strong +X neighbour wind while the agent field is zero). `/status.scene.windRegions` reports how many
  connected regions delivered a wind layer; live Ahern showed 4 connected regions and 4 wind fields with
  4,532 objects rendered and no handler errors. 674 Avalonia + 1,173 core tests pass; all five
  render-regression views pass (default 0.003, water 0.003, mask 0.003, hud 0.003, reflection 0.000
  mean).
- [x] **`/environment` reports the rendered environment (2026-12-12).** The endpoint resolved `current`
  from a fresh region document, so with an active parcel environment or experience push it described a
  sky that was not on screen. It now resolves `current` from the VM's active document (experience push
  over parcel over region) and reports `activeEnvironmentName`, `activeDocumentFrames` and
  `activeDocumentTracks` alongside `activeSource`; the `region` and `parcel` sections remain for
  comparison. Live Ahern: baseline `activeSource=region` with `current.sunlightColor`
  `(0.734, 0.782, 0.9)`; after a partial green-sky push both `activeSource` and `current.sunlightColor`
  followed the push (`(0.1, 1, 0.2)`), matching the renderer's `environmentLightColor`
  `(0.125, 0.9, 0.251)`.
- [x] **Environment changes recapture reflection probes (2026-12-12).** The viewer resets its reflection
  maps whenever the sky/water environment changes (`gPipeline.mReflectionMapManager.reset()` from
  `LLEnvironment::setEnvironment` and `DayTransition`/`DayInjection` sky animations,
  llenvironment.cpp:1240,2859-2869,3467) and pauses updates during the transition. Our static probe
  cubemaps were captured once and kept the old sky after a region/parcel/experience change. `WorldScene`
  now has a probe revision (`MarkProbesStale`/`GetProbeRevision`); the viewport includes it in
  `ProbeCaptureKey`, so stale probes recapture the six faces once while the previous cubemap stays bound.
  The view model marks probes stale when an environment document has no fade, when a transition settles,
  when the time preset or the diagnostics `environmentPosition`/`atmosphereOverrides`/`sunTexture`
  overrides change the lighting, and the viewport marks them on `atmosphereGradient` A/B. Steady
  day-cycle ticks do not recapture. `/status.scene.probeRevision` exposes the counter. Live Ahern:
  steady `2 → 2` over three seconds, `environmentPosition` `2 → 3`, instant experience push `3 → 4`,
  clear `4 → 5`. Test: `MarkingProbesStaleBumpsTheCaptureRevision` (675 Avalonia + 1,173 core tests
  pass); all five render-regression views pass (default 0.007, water 0.007, mask 0.007, hud 0.007,
  reflection 0.000 mean).
- [x] **Live inventory mutations: item flags and folder moves (2026-12-12).** The `[inventory]` live
  coverage TODO listed ChangeInventoryItemFlags and MoveInventoryFolder as having no live assertions.
  New live feature `inventory-flags-folders` (`InventoryFlagsFolderChecks.cs`): on Sandbox Island it
  creates a landmark item with `LLTransactionID::tnull` (the viewer's `createLandmarkHere` path,
  lllandmarkactions.cpp:306-330), sets `II_FLAGS_LANDMARK_VISITED` (1) through `ChangeItemFlagsAsync`
  and reads the flag back from AIS (before 0, after 1); then creates two folders, moves one under the
  other with `MoveFolderAsync` and confirms AIS lists the child under the destination; probe folders are
  moved to Trash afterwards. The run also showed the dataserver ignores the same flag write on a
  notecard, matching the viewer's landmark-only use. Live output: `ItemFlagsChanged`, `FolderMoved`,
  `result=Passed`. `docs/coverage-deficiencies.json` entries moved to Verified with this feature and
  `docs/coverage-todos.md`/`udp-message-coverage.md` regenerated (the `[inventory]` gap list now only
  covers Remove*/SaveAsset notifications, DeRezAck rejection, detach-from-inventory and
  UpdateAvatarAppearance).
- [x] **Live outfit-driven UpdateAvatarAppearance (2026-12-12).** New live feature `outfit-update`
  (`OutfitUpdateChecks.cs`): logs in, waits for the login AgentAppearance, finds a gesture in the
  agent's gesture folder and adds its link to the Current Outfit Folder through `Appearance.AddItemAsync`.
  That edit posts the new `cof_version` to the region's UpdateAvatarAppearance capability, and the check
  polls `Appearance.Self` until the simulator's AgentAppearance carries the same COF version. Live
  Sandbox Island: before 27666, added 27667, confirmed 27667 (`bakeStage=BakeAccepted`); removing the
  link bumped to 27668 and the simulator confirmed that too. This closes the last outfit-driven
  appearance live gap; `docs/coverage-deficiencies.json` now marks UpdateAvatarAppearance Verified and
  the `[inventory]` gap list is down to inbound Remove*/SaveAsset notifications, DeRezAck rejection and
  detach-from-inventory. Docs regenerated (0 message / 1 capability TODOs).
- [x] **Detach-into-inventory API and live verification (2026-12-12).** The outfit runtime translated
  DetachAttachmentIntoInv into ObjectDetach whenever the item was observed, so the official
  detach-into-inventory path was never exercised. `ObjectsClient.DetachAttachmentIntoInventoryAsync(itemId)`
  now sends the exact message keyed by the attachment's inventory item id
  (LLVOAvatarSelf::detachAttachmentIntoInventory, llvoavatarself.cpp:1305-1340) and is never translated.
  Offline test `DetachIntoInventorySendsTheItemIdMessageWithoutObjectMapping` checks the 32-byte
  AgentID+ItemID body and the empty-id rejection. New live feature `inventory-detach-inv`
  (`DetachInventoryAttachmentChecks.cs`): copies an object, attaches it at TailTip, detaches it by item
  id, waits for the worn object to disappear and confirms the inventory item kept its folder
  (`DetachIntoInventoryConfirmed`; live Sandbox Island, result Passed; the copy helper then removes the
  test item). The DetachAttachmentIntoInv coverage entry is Verified and the `[inventory]` live gap list
  now only holds inbound Remove*/SaveAsset notifications and DeRezAck rejection. 1,174 core + 675
  Avalonia tests pass; all five render-regression views pass (default 0.004, water 0.004, mask 0.004,
  hud 0.004, reflection 0.000 mean).

- [x] **Live DeRezAck rejection and the PermissionAlert signal (2026-12-12).** `ClientSession` now publishes
  every DeRezAck as `ObjectDeRezAcknowledgedEvent(TransactionId, Success)` (the official viewer ignores
  Success entirely, llviewermessage.cpp:531-533); the pending take-copy still fails on Success=false, and
  `ObjectTakeCopyRequiresNewMatchingItemAndOwnedInventoryReadback` asserts both event shapes. New live
  feature `object-derez-reject` has bot B attempt `ReturnToOwner` on bot A's freshly rezzed cube (the only
  destination that skips the viewer's local permission preflight). Second Life rejects it with an
  AlertMessage containing "permission" (surfaced as `SimulatorAlertEvent`) and never sends a DeRezAck; the
  owner still sees the object. Live Sandbox Island: `ForeignReturnRejectedAndObjectRetained`,
  `signal=PermissionAlert`, result Passed, then the lifecycle harness deleted the cube and saw it in Trash.
  Coverage docs regenerated: the last message TODO is gone (0 message / 1 capability TODOs) and the
  DeRezAck row is Verified `object-derez-reject`. 1,174 core + 675 Avalonia tests pass.

- [x] **AgentPreferences live verification (2026-12-12).** New 2-bot live feature `agent-preferences`
  (`AgentPreferencesChecks.cs`) covers the capability's two writes, both through server state because the
  capability has no read operation. Hover: after `SetHoverHeightAsync(0.75)` the peer's
  `AvatarAppearance` carried an `AppearanceHover` block of 0.75, confirming the simulator rebroadcast
  (`HoverHeightPropagatedToObserver`). Default object permissions: a probe cube first records the
  account's current masks (group 0, everyone 0, next owner Move|Transfer), then the check posts the only
  shapes the viewer's Permissions tab can produce — group Copy/Move/Modify, everyone Copy, next owner
  Copy/Modify/Transfer/Move (`llfloaterperms.cpp:61-95`) — and a second cube comes back from the
  simulator with exactly those masks, read identically by both bots
  (`DefaultObjectPermissionsAppliedToNewObject`). A first attempt posted everyone Modify and the
  simulator normalized it to 0, explaining why the viewer UI only offers everyone Copy. The check
  restores the probe masks and hover afterwards and deletes both cubes; live Sandbox Island result
  `Passed`. `docs/coverage-todos.md` regenerated (0 message / 1 capability TODOs; 90 missing live
  checks).

- [x] **Pathfinding capability reads live-verified; empty-answer parser fix (2026-12-12).** New live feature
  `pathfinding-reads` (read-only, 1 bot) closed five capability audit entries. It exercises AgentState,
  NavMeshGenerationStatus, CharacterProperties, RegionObjects and TerrainNavMeshProperties, reporting any
  grant the region does not offer instead of failing. Live testing found that a region without pathfinding
  data answers `<llsd><undef /></llsd>` for CharacterProperties and RegionObjects, and the client threw
  `InvalidCapabilityResponse`; the official viewer builds an empty character/linkset list from an empty
  result and defaults the terrain linkset to unknown use with zero coefficients. Those three parsers now
  accept the undefined answer (offline tests `CharacterPropertiesTreatsAnUndefinedAnswerAsNoCharacters`,
  `RegionObjectsTreatsAnUndefinedAnswerAsNoLinksets`,
  `TerrainNavMeshPropertiesUsesDefaultsForAnUndefinedAnswer`). AgentState is verified by comparing the
  library parse with an independent raw GET and `FeaturesClient.CanModifyNavmesh`: Omidyar reports false for
  the ordinary resident, matching the handshake estate flag, while Sandbox Island reports true for the same
  account (the sandbox has a built navmesh, version 396), so the check logs both values rather than assuming
  estate semantics. NavMeshGenerationStatus parsed on both regions (version 0 / 396), with the region id
  supplied from the current region because the GET body omits region_id. Coverage docs regenerated: 236
  live-test TODOs (87 missing, 42 blocked), 0 message / 1 capability; 1,177 core + 675 Avalonia tests pass.

- [x] **InventoryThumbnailUpload live-verified; uploader diagnostics (2026-12-12).** New live feature
  `inventory-thumbnail` uploads an embedded 64×64 JPEG2000 checkerboard for a probe landmark and polls
  AIS until the item's `thumbnail_id` equals the returned `new_asset`, proving the server binds the
  thumbnail server-side (`ThumbnailUploadedAndBoundToItem`; probe folder trashed afterwards).
  `UploadThumbnailAsync` now mirrors the viewer's retry loop more closely: every attempt re-requests a
  fresh one-time uploader, and a non-complete uploader response (or stage-2 HTTP failure) records
  `state`/`message`/status in `AssetUploadException.Detail` instead of throwing a bare
  `ThumbnailUploadFailed`. That detail immediately paid off: the first attempt used the grid's default
  plywood texture and the grid answered `state=failure message=Invalid width: Value too large` — the
  uploader enforces the viewer's 64-256 px snapshot limits (llfloatersimplesnapshot.cpp:46-48), so the
  check now embeds a correctly sized codestream. Coverage docs regenerated (235 live-test TODOs, 86
  missing; 0 message / 1 capability); 1,177 core + 675 Avalonia tests pass.

- [x] **RenderMaterials capability live-verified (2026-12-12).** New live feature `render-materials` (2 bots,
  object lifecycle fixture): PUTs a distinctive legacy bluff material on face 0 of an owned cube —
  plywood normal and specular maps, 1.5/0.75 repeats, offsets/rotations, specular 12,34,56,200, exponent
  77, environment intensity 8, alpha mode 2, mask cutoff 128 — then waits for the simulator-assigned
  material id to appear in both clients' texture entries (the PUT carries the object local id, not a
  material id; the simulator hashes the definition and stamps the TE). The second bot POSTs that id to
  RenderMaterials and reads the definition back exactly (`ProbeMaterialRelayedToSecondBot`), including
  the 1/10000 wire-scaled offsets/repeats. The face is cleared with a null material and both clients see
  the empty id; the lifecycle harness deletes the cube. Coverage docs regenerated (234 live-test TODOs,
  85 missing; 0 message / 1 capability).

- [x] **GetMetadata live-verified; undefined answers mean "no experience" (2026-12-12).** New live feature
  `script-metadata` (object lifecycle fixture): creates an LSL script item in the owned cube, uploads a
  plain source with no experience functions, then calls `Objects.GetScriptExperienceAsync`. The grid
  answers `<llsd><undef /></llsd>`, which the client previously rejected as `GetMetadataResponseInvalid`;
  the official viewer only checks `result.has("experience")` (llexperiencecache.cpp:571-620), so the
  parser now resolves an undefined or map-without-experience answer to null. Live result
  `PlainScriptHasNoAssociatedExperience`, Passed; the lifecycle harness deletes the cube and the script
  with it. Offline `GetMetadataResolvesTheAssociatedScriptExperience` now also covers the undefined
  answer. Coverage docs regenerated (233 live-test TODOs, 84 missing; 0 message / 1 capability);
  1,177 core + 675 Avalonia tests pass.

- [x] **LibraryAPIv3 live-verified through the AIS COPY route (2026-12-12).** New live feature `library-copy`
  (1 bot) reads the Library skeleton and a leaf folder through LibraryAPIv3 GET, picks a small non-empty
  leaf (preferring Eyes/Head/Hair/Photo Album/Sculpted names, at most 16 folder reads), then copies it
  with `CopyLibraryFolderAsync(source, probe, copySubfolders: false)` — the AIS COPY with the Destination
  header and `,depth=0`. Live Sandbox Island: the "Addams // Skipper Outfit // Option2 - FINAL ALPHA"
  leaf (6 direct items) copied to a new category listed under the personal probe folder with the same
  name and all 6 items; the probe folder went to Trash afterwards (`LibraryFolderCopiedThroughAis`).
  Noted in the audit that `WearLibraryItemAsync` copies through the legacy UDP CopyInventoryItem, not this
  capability. Coverage docs regenerated (232 live-test TODOs, 83 missing; 0 message / 1 capability).

- [x] **AttachmentResources live-verified with a scripted attachment (2026-12-12).** New live feature
  `attachment-resources` (2 bots, lifecycle fixture) adds an `llRequestURL` script to the cube, takes a
  copy into inventory, attaches it at TailTip, starts the copy's script, and GETs the capability. Live
  Sandbox Island: the attachment is reported at `ATTACH_TAIL_TIP` with 65,536 bytes of script memory; the
  summary carries memory used 458,752 (available -1, the server's value) and the URL quota row
  (available 38, used 0). The per-object `urls` count stayed 0 even with `llRequestURL`, so the check
  asserts the summary quota row instead of a non-zero allocation; the attachment is detached and the
  copy removed afterwards. Coverage docs regenerated (231 live-test TODOs, 82 missing; 0 message /
  1 capability); 1,177 core + 675 Avalonia tests pass.

- [x] **DeclineFriendship capability live-verified (2026-12-12).** New live feature
  `offline-friendship-decline` (2 bots): logs the peer out, waits 8 s so the simulator observes the
  logout, sends an offer while it is offline, reconnects the peer, and requires the offer to appear in
  the reconnected offline messages (dialog 38) before calling `DeclineOfflineOfferAsync`. The
  capability accepted the decline and neither buddy roster contains the other
  (`DeclinedOfferFormedNoFriendship`, offererBuddies 1, peerBuddies 1, result Passed). The check now
  fails when the offer is not queued instead of silently passing, and tolerates the reconnected
  region's capability-not-ready window; an earlier run showed the offer race against an unpropagated
  logout. Coverage docs regenerated (230 live-test TODOs, 81 missing; 0 message / 1 capability);
  1,177 core + 675 Avalonia tests pass.

- [x] **InterestList 360 mode live-verified (2026-12-12).** New live feature `interest-list` (2 bots,
  lifecycle fixture): the observer teleports 100 m from the owner and turns to face away, so a control
  cube created near the owner is frustum-culled by the default interest list. Setting 360 makes the
  simulator answer `{"mode":"360","previous_mode":"360"}`, and a cube created after the switch reaches
  the observer (`Full360StreamedFarObject`, result Passed). A 197 m separation stayed culled even under
  360 mode — the server's full-region mode still appears bounded by an interest radius below the region
  diagonal — so the check uses the 100 m frustum setup; the mode is reset, the observer returned, and
  both probe cubes deleted afterwards. Coverage docs regenerated (229 live-test TODOs, 80 missing;
  0 message / 1 capability); 1,177 core + 675 Avalonia tests pass.

- [x] **Legacy EnvironmentSettings parse fix and live verification (2026-12-12).** New live feature
  `environment-legacy`: Second Life grants the legacy EnvironmentSettings capability even with
  ExtEnvironment present, and the region answers with a **bare LLSD array** whose first map carries
  `regionID`, followed by the water/sky/day-cycle payloads. Our reader expected the viewer-adapter's
  wrapped `{content:[...]}` form and published `EnvironmentSettingsRequestFailed`; `GridHttp` now
  accepts both the bare array (what the grid sends; `llcorehttputil.cpp:433-440` wraps non-map bodies
  under `content` for the viewer) and the wrapped form. Offline
  `LegacyEnvironmentParserChecksTheRegionIdentity` now covers the bare-array body. Live Sandbox Island:
  `LegacyEnvironmentRead` named the current region with 4 entries, result Passed. (The entry order was
  mislabeled here; the 2026-12-12 legacy Windlight section above has the corrected
  [region, day cycle, sky, water] order.)
  Coverage docs regenerated (228 live-test TODOs, 79 missing; 0 message / 1 capability);
  1,177 core + 675 Avalonia tests pass.

- [x] **CopyInventoryFromNotecard live-verified with real embedded-item support (2026-12-12).** The audit
  had no notecard containing an embedded item, so `notecard-copy` builds one: a landmark is created in a
  probe folder, its viewer-style legacy `inv_item` block is synthesized (permissions/sale/flags/name/
  desc/creation_date), and the block is embedded in a notecard saved with the new
  `Inventory.SaveNotecardAssetAsync` (raw bytes, `LLEmbeddedItems` preserved). Reading it back exposed
  two live facts: the grid re-serializes embedded items with **indented braces** (our strict codec
  rejected the stored form; brace checks now trim whitespace, offline
  `ServerNormalizedEmbeddedItemIndentationParses`), and the grid assigns the embedded copy a **fresh item
  UUID** different from the source inventory item, so the capability must be called with the notecard's
  decoded row id. After that, `CopyFromNotecardAsync` copied the embedded landmark into the folder; AIS
  showed the new item with the source asset id and the agent as owner
  (`EmbeddedItemCopiedFromNotecard`, result Passed). Also added `Inventory.GetNotecardAssetAsync` for raw
  readback. Coverage docs regenerated (227 live-test TODOs, 78 missing; 0 message / 1 capability);
  1,179 core + 675 Avalonia tests pass.

- [x] **ObjectDetach live-verified (2026-12-12).** New live feature `object-detach` (2 bots, lifecycle
  fixture): attaches an inventory copy at TailTip, detaches the worn object by its object id through
  `Objects.DetachAttachmentAsync` (ObjectDetach), and requires both clients to see the avatar parent
  clear while the inventory item stays owned in its folder (`DetachedByObjectIdAndItemRetained`, result
  Passed; the copy helper removes the test item). A first attempt attached a world object via
  `ObjectAttach`: the simulator removed it on ObjectDetach with no inventory item, so ObjectDetach only
  restores item-backed attachments and world-object probes are killed — recorded in the coverage note.
  Also hit the harness's silent-pass gotcha again (feature missing from the lifecycle dispatch guard);
  coverage docs regenerated (226 live-test TODOs, 77 missing; 0 message / 1 capability); 1,179 core +
  675 Avalonia tests pass.

- [x] **ObjectGroup live-verified; harness no longer silently passes experiment-less features (2026-12-12).**
  New live feature `object-group` (2 bots, lifecycle fixture) exercises ObjectGroup in both directions.
  New objects inherit the agent's active group, so the fixture cube was already in Bad Coders; the check
  clears it to none, verifies through the observer's server-side `GetPropertiesAsync`, sets Bad Coders
  back, and verifies again (`GroupClearedAndObservedByPeer`, `GroupSetAndObservedByPeer`, result Passed).
  Finding: the directory search returns a *different* group also named "Bad Coders"
  (`ad04b1dc-...`) than the membership roster's sanctioned fixture (`79f9ab8a-...`), so the check selects
  the group from `Groups.Memberships`. Also added the dispatch guard that throws
  `FeatureExperimentMissing` when an object-dependent feature has no experiment (only `objects` is
  allowed to omit one) — this fixes the repeated silent-pass gotcha. Coverage docs regenerated (225
  live-test TODOs, 76 missing; 0 message / 1 capability); 1,179 core + 675 Avalonia tests pass.

- [x] **Group read messages live-verified (2026-12-12).** New live feature `group-reads` (1 bot) closes ten
  message entries: GroupProfileRequest/Reply (name, founder, owner role, 4 members, 8 roles, enrollment),
  GroupRoleDataRequest/Reply (9 roles; the Everyone role is encoded with a **null role id**, not the group
  id), GroupTitlesRequest/Reply (Owner/A/Member, selected "A"), GroupRoleMembersRequest/Reply (only
  assigned roles are listed — no Everyone rows; role ids cross-check against GroupRoleDataReply and
  badcoder appears in two roles) and GroupNoticesListRequest/Reply (a page with 12 notices). The group is
  selected from the membership roster because the directory has same-named impostor groups. The
  pre-existing `active-group` feature already exercises ActivateGroup live, so that entry moved to
  Verified as well. Coverage docs regenerated (214 live-test TODOs, 66 missing, 99 weak; 0 message /
  1 capability); 1,179 core + 675 Avalonia tests pass.

- [x] **TrackAgent/FindAgent live-verified (2026-12-12).** New live feature `friend-tracking` (2 bots):
  become friends, the target grants map rights (bit 2), and `Friends.TrackAsync` queues FindAgent then
  TrackAgent. The FindAgent reply arrived as `FriendLocationEvent` with **distance 0** against the
  target's region origin plus local position; untracking and friendship termination followed
  (`TrackAgentAndFindAgentLocationConfirmed`, result Passed). The viewer's 29.7 s FindAgent refresh is
  left to the caller, as documented. Coverage docs regenerated (212 live-test TODOs, 64 missing;
  0 message / 1 capability); 1,179 core + 675 Avalonia tests pass.

- [x] **Group mutations live-verified; GroupNoticeRequest investigated (2026-12-12).** New live feature
  `group-mutations` (1 bot, Bad Coders as badcoder/owner): UpdateGroupInfo rewrote the profile's exact
  charter/flags/enrollment settings and the re-read profile matched every field; GroupRoleUpdate created a
  temporary `LibFop <nonce>` role, changed its description/title (verified through GetRolesAsync), deleted
  it, and confirmed removal; GroupTitleUpdate selected another membership title (Owner) and restored the
  original Officers title. Result Passed; three message entries moved to Verified. Separately tried
  GroupNoticeRequest against four Bad Coders notices (all with attachments) using the viewer's exact
  AgentData+GroupNoticeID layout — no IM_GROUP_NOTICE_REQUESTED reply arrived within 30 s, while
  GroupNoticesListRequest returned 12 notices; the finding is recorded in that entry (still Missing).
  Coverage docs regenerated (209 live-test TODOs, 61 missing; 0 message / 1 capability); 1,179 core +
  675 Avalonia tests pass.

- [x] **ObjectDuplicateOnRay live-verified (2026-12-12).** New live feature `object-duplicate-ray` (2 bots,
  lifecycle fixture): creates a target cube three metres from the fixture cube and duplicates the source
  along a **vertical** ray aimed at the target (start hit+5 z, end hit-5 z). The copy is a new root owned
  by the agent, 0.5 m from the target position, and the observer reads the same position/owner/creator
  (`RayCopyObservedNearTarget`, result Passed); the copy and target are deleted afterwards. A first
  attempt used a horizontal ray above the target and timed out after 20 s with no copy — the server needs
  an actual raycast hit. Coverage docs regenerated (208 live-test TODOs, 60 missing; 0 message /
  1 capability); 1,179 core + 675 Avalonia tests pass.

- [x] **AgentPause/AgentResume live-verified (2026-12-12).** New live feature `agent-pause` (2 bots,
  lifecycle fixture): pauses the fixture owner, drains in-flight updates, then has the other bot move a
  probe cube every 250 ms for 6 s. The paused client received **zero** ObjectChangedEvents for the probe
  (`PausedAgentReceivedNoProbeUpdates`); after AgentResume the next moves reached it again
  (`ResumedAgentReceivedProbeUpdates`). The check resumes in a finally so a failure cannot leave the
  client paused, and deletes the probe afterwards. Coverage docs regenerated (206 live-test TODOs,
  58 missing; 0 message / 1 capability); 1,179 core + 675 Avalonia tests pass.

- [x] **OfflineNotification live-verified (2026-12-12).** New live feature `friend-offline` (2 bots): two
  bots become friends, the peer logs out (`PeerConfirmed`), and the tracker receives `FriendOfflineEvent`
  carrying the peer id while the buddy stays in the roster with `Online=false`. The friendship is then
  terminated from the tracker and removed from its roster; the feature returns the peer's logout outcome
  so the harness does not disconnect it twice (`FriendOfflineEventAndRosterApplied`,
  `FriendshipCleanedUp`, result Passed). Coverage docs regenerated (205 live-test TODOs, 57 missing;
  0 message / 1 capability); 1,179 core + 675 Avalonia tests pass.

- [x] **GroupRoleChanges live-verified (2026-12-12).** New live feature `group-role-changes` (2 bots):
  badcoder creates a temporary role in Bad Coders, adds nopbot with SetRoleMembershipAsync, confirms the
  new role/member row through GroupRoleMembersRequest (rows 3→4), removes nopbot and confirms the row is
  gone (4→3), then deletes the role (`RoleAssignmentObserved`, `RoleRemovalObserved`, result Passed).
  nopbot's Bad Coders membership is checked first; the role and assignment are reverted in a finally.
  Coverage docs regenerated (204 live-test TODOs, 56 missing; 0 message / 1 capability); 1,179 core +
  675 Avalonia tests pass.

- [x] **SetAlwaysRun live-verified via server movement speed (2026-12-12).** New live feature
  `set-always-run` (2 bots): simulators do not broadcast other avatars' built-in locomotion animations,
  so the second bot measures the server-authoritative speed from position updates instead. A 3 s forward
  hold walked at **2.53 m/s** with always-run off and **3.61 m/s** with it on (ratio 1.43), measured by
  the observer, then the flag was restored (`RunSpeedExceedsWalkSpeed`, result Passed). Coverage docs
  regenerated (203 live-test TODOs, 55 missing; 0 message / 1 capability); 1,179 core + 675 Avalonia
  tests pass.

- [x] **TeleportFailed live-verified (2026-12-12).** New live feature `teleport-failed` (1 bot): a
  teleport request to a handle 4096 grid cells into empty space made the simulator answer TeleportFailed
  with reason/alertId **"no_host"**. The client threw `RemoteTeleportException(RemoteTeleportFailed,
  no_host)`, published `RemoteTeleportCancelledEvent(TeleportFailed)` for that handle, and stayed in the
  origin region (`SimulatorReportedTeleportFailed`, `CancellationEventPublished`, result Passed). Coverage
  docs regenerated (202 live-test TODOs, 54 missing; 0 message / 1 capability); 1,179 core + 675
  Avalonia tests pass.

- [x] **TeleportCancel live-verified (2026-12-12).** New live feature `teleport-cancel` (2 bots): starts a
  teleport to Omidyar and cancels the caller token after 150 ms. The call throws
  `OperationCanceledException`, `RemoteTeleportCancelledEvent(TeleportCancelledByCaller)` is published for
  the destination handle, the owner stays in the origin region, and the second bot observes it move at
  local `<172,154>` inside the origin (`OwnerStayedInOriginRegion`, result Passed). Coverage docs
  regenerated (201 live-test TODOs, 53 missing; 0 message / 1 capability); 1,179 core + 675 Avalonia
  tests pass.

- [x] **TeleportLandmarkRequest live-verified (2026-12-12).** New live feature `teleport-landmark` (2
  bots): creates a landmark at the owner's position, moves 12 m away, then teleports by the landmark
  asset id. The same-region request completes through **TeleportLocal**, which the remote-teleport pump
  reports as a RegionEnteredEvent for the origin; the arrival was **0.05 m** from the marker and the
  second bot observed the owner at the same position (`LandmarkTeleportCompletedLocallyAndObserved`,
  result Passed). The probe folder is trashed afterwards. Coverage docs regenerated (200 live-test
  TODOs, 52 missing; 0 message / 1 capability); 1,179 core + 675 Avalonia tests pass.

- [x] **TeleportLureRequest live-verified (2026-12-12).** New live feature `teleport-lure` (2 bots): B
  offers a same-region lure; A receives `TeleportMessageEvent(Offer)` with the transaction id and the lure
  bucket region handle/position `<172,156,29>`, accepts with `Teleport.ToLureAsync` (ViaLure), and arrives
  **2.21 m** from B while B observes the arrival. The same-region lure completes through TeleportLocal
  (`LureOfferReceived`, `LureTeleportArrivedNearPeer`, result Passed). Coverage docs regenerated (199
  live-test TODOs, 51 missing; 0 message / 1 capability); 1,179 core + 675 Avalonia tests pass.

- [x] **PreloadSound and AttachedSoundGainChange live-verified (2026-12-12).** The existing
  `sound-observation` feature's scripted cube now calls `llPreloadSound`, `llPlaySound`,
  `llAdjustSoundVolume(0.25)` and `llTriggerSound` on touch. The feature subscribes to
  `SoundPreloadRequestedEvent` and `AttachedSoundGainChangedEvent` before the touch and asserts the
  preload carries the sound asset plus the scripted object id and the gain change is absolute 0.25 for
  that object (`preloadObserved=true`, `gainChangeObserved=true`, result Passed). The script also now runs
  `llLoopSound` + `llStopSound`, and both bots must observe the `AttachedSoundEvent` for the loop start
  and the null-sound stop (`attachedStopObserved=true`), closing AttachedSound as well. Coverage docs
  regenerated (196 live-test TODOs, 49 missing; 0 message / 1 capability); tests pass.

- [x] **UseCachedMuteList live-verified (2026-12-12).** New live feature `use-cached-mute-list` (1 bot):
  logs in, adds a probe mute (rewriting the per-account `<agent>.cached_mute` cache), reconnects; the
  simulator answered the cached CRC with a MuteListUpdate file carrying the probe, and a second reconnect
  after the client cached that canonical file was answered with **UseCachedMuteList**, restoring the probe
  via `MuteListCachePreferredEvent` + `MuteListCacheLoadedEvent` (`branch=file-offered-then-preferred`,
  `probePresent=true`). The probe (including leftovers from failed runs) is removed afterwards. This also
  fixed the mute-file round-trip so the client's cache CRC matches the server's: legacy by-name lines parse
  without a flags field and are written as `0 <null> Name|`, and entries are serialized in the viewer's
  order (legacy by upper-case name, then regular by big-endian UUID bytes), keeping the cache byte-identical
  to LLMuteList::saveToFile. Coverage docs regenerated (195 live-test TODOs, 48 missing; 0 message / 1
  capability); tests pass.

- [x] **Coarse-location EventQueue form investigated live (2026-12-12).** `CoarseLocationsUpdatedEvent`
  now carries `FromEventQueue` (set by the EventQueueGet dispatch; the UDP path leaves it false), with
  offline assertions for both forms. The `coarse-location` live feature now requires the UDP-form peer
  sighting and logs the EQ form; over 45 s the sandbox delivered **only** the UDP form
  (`udpFormObserved=true`, `eventQueueFormObserved=false`), so the simulator still uses the legacy
  message here and the EQ dispatch stays offline-covered. The coverage note records the attempt.

- [x] **AbortXfer live probe (negative finding, 2026-12-12).** New `xfer-abort` feature requests a
  nonexistent simulator file: Second Life neither serves nor aborts it — the request timed out after
  30 s (`outcome=timed-out`), matching the viewer's own note that the server sends no callback for
  missing files (llmutelist.cpp:927-929). Inbound AbortXfer/TransferAbort would need an interrupted
  real transfer, which is not reliably provocable, so both stay offline-covered; the feature now
  documents the missing-file behavior and passes on abort or timeout.

- [x] **ChatterBoxSessionAgentListUpdates live-verified (2026-12-12).** `group-chat` now asserts the
  peer's join and leave via the owner's `ChatSessionParticipantsChangedEvent`: the ENTER row arrives as a
  ChatterBoxSessionAgentListUpdates body and LeaveChat produces the LEAVE row
  (`participantEnterObserved=true`, `participantLeaveObserved=true`); the owner's participant list holds
  both agents. The same run attempted a moderated-voice update, which the chat server rejected with HTTP
  500 — no ChatterBoxSessionUpdate or failed ChatterBoxSessionEventReply, so those two remain missing.
  Fixed the feature's dead wait helpers (the timeout token was never bound to the enumerator, so a
  missing event hung until harness shutdown). Coverage docs regenerated (194 live-test TODOs, 47 missing;
  0 message / 1 capability); tests pass.

- [x] **ParcelObjectOwnersRequest live-probed (2026-12-12).** New `parcel-object-owners` feature sends the
  request for the current sandbox parcel: Second Life answered with **two valid ParcelObjectOwnersReply
  pages carrying zero Data rows** — the documented land-rights gate, since the smoke accounts do not own or
  manage the parcel. The request entry is now Verified; the reply is Weak (context matching live, row
  decoding including DataExtended timestamps remains offline-covered). Coverage docs regenerated (193
  live-test TODOs, 45 missing; 0 message / 1 capability); tests pass.

- [x] **CameraConstraint live-verified (2026-12-12).** New `camera-constraint` feature plus a new
  `CameraClient.CenterOffset` API: AgentUpdate's CameraCenter is now avatar-relative (the official viewer
  reports its real third-person camera there) instead of always the avatar body position. The feature
  moves the probe cube into a 4×0.25×3 m slab south of the avatar and sets a camera offset through it; the
  simulator answered **CameraConstraint** with the slab face plane `{0, 1, 0, w=151.59}` (matching the wall
  centre + half thickness), and both the event and the cached `ConstraintPlane` matched. Coverage docs
  regenerated (192 live-test TODOs, 44 missing; 0 message / 1 capability); tests pass. A viewer-side todo
  was added to feed the real Avalonia camera position into the offset.

- [x] **Viewer camera centre and constraint plane wired (2026-12-12).** `RefreshRenderCamera` now publishes
  `client.Camera.CenterOffset = pose.Eye - cameraPosition` every frame, so AgentUpdate.CameraCenter carries
  the real third-person camera the way the official viewer does (the live `camera-constraint` check proved
  the simulator computes CameraConstraint from it). `WorldCamera.ConstraintPlane` ports
  LLAgentCamera's collision clamp (llagentcamera.cpp:1940-1979: CAMERA_COLLIDE_EPSILON 0.1 m, minimum
  camera distance 0.1 m): the view model feeds `client.Camera.ConstraintPlane` unless seated (the official
  skips constraints while sitting), and the eye is pulled inside the half-plane before being used for
  rendering and object-view updates. New test `CameraConstraintPlanePullsTheEyeInsideTheHalfPlane`;
  1,182 core + 676 Avalonia tests pass.

- [x] **Official third-person keyboard bindings (2026-12-12).** Deep-dived `app_settings/key_bindings.xml`
  against `WorldKeyboardBindings`/`MainWindow` key handling and brought the map to parity: W/S and
  Up/Down move, A/D and Left/Right turn, Shift+those strafe, E or PageUp jump, C or PageDown descend
  (held), F or Home toggle flight, and Space stops movement (focused buttons keep Space so the
  accessible D-pad still activates). Keys are tracked per key with their control mapping, so releasing
  one of two keys bound to the same control keeps it held. Fixed a bug where PageUp/PageDown were
  consumed outside the World tab and stole transcript scrolling (they are now tab-gated like the other
  movement keys); PageUp is jump and PageDown is descend per the official map. Binding tests updated
  and expanded; README documents the keys; 1,182 core + 687 Avalonia tests pass.

- [x] **Official keyboard camera controls (2026-12-12).** The third-person camera bindings from
  `key_bindings.xml` are now implemented: Alt+Left/Right (or A/D) orbit the camera (`spin_around_cw/ccw`),
  Alt+Up/Down (or W/S) dolly in/out (`move_forward/backward`), Alt+PageUp/PageDown (or E/C) pitch
  (`spin_over/under`), Ctrl+Alt+W/S or Up/Down pitch, and Ctrl+Alt+Shift+WASD/arrows pan. Held keys are
  aggregated per key (Alt+W must not fall through to movement) and applied by the render loop at the
  official rates from llagentcamera.cpp:1301-1351 — orbit/pitch 90°/s, pan 5 m/s, and the dolly zoom at
  the focus distance per second. New `WorldCameraInput`, `WorldCamera.ApplyCameraInput`,
  `WorldViewport.SetCameraInput`; mapping and rate tests added; 1,182 core + 709 Avalonia tests pass.

- [x] **Official tap-tap-and-hold run (2026-12-12).** The viewer now implements the official
  `AllowTapTapHoldRun` behavior (default on): pressing the same direction key twice within NUDGE_TIME
  (0.25 s) while walking engages a temporary run through SetAlwaysRun, and releasing the key that
  started it returns to walking (llviewerinput.cpp:137-174). `MainViewModel.SetRunningAsync` exposes the
  run state the Run button already toggled; double-tap state clears on tab switch and window
  deactivation. 1,182 core + 709 Avalonia tests pass.

- [x] **Original camera roll (2026-12-12).** Shift+Q/E now roll the third-person camera at the official
  45°/s (Ctrl+Shift+Q/E resets), completing the third-person key_bindings map. `WorldCameraPose` carries
  a Second Life-space `Up` axis (default (0,0,1)); `WorldCamera` tracks the roll angle, rotates the up
  axis around the view direction, and `CreateViewProjection` converts it with the same rotation as the
  eye/focus — so rendering, picking (which reuses the rendered view-projection) and name tags all follow.
  Also verified the mouse camera chords against lltoolfocus.cpp: Alt+Ctrl orbit 360°/screen width,
  Alt+Ctrl+Shift pan 3·distance/screen width, Alt-drag `0.99^dy` dolly with horizontal orbit, and the
  wheel's `2^0.25` step (the Win32 handler negates the wheel delta, so wheel-up zooms in, as ours does).
  Roll mapping and pose tests added; 1,182 core + 716 Avalonia tests pass. Mouselook is now the main
  remaining input gap and has a todo.

- [x] **Mouselook (first-person camera) (2026-12-12).** M toggles first person and Escape returns, as the
  official View.Mouselook action and AVATAR_ACTION_ESCAPE do. The library gained
  `MovementClient.SetLookAsync(yaw, pitch)` (MotionCommand.SetLook): it sets the body yaw and look pitch
  (clamped to the official 89°), publishes the heading, and sends one AgentUpdate; the offline test checks
  the BodyRotation quaternion and the heading readback. `WorldCamera.Mouselook` places the eye at the
  avatar's head (1.65 m, the official head-joint offset) looking along the heading including pitch, skips
  the orbit constraint plane, and snaps between modes; pointer motion over the viewport raises
  `MouselookLookRequested` with per-pixel deltas (0.0025 rad/px, NOMINAL_MOUSE_SENSITIVITY), the view
  turns immediately while the network facing is pushed at most every 50 ms, A/D and Left/Right strafe
  (first-person bindings), the self avatar and its attachments are hidden, and the cursor hides over the
  viewport. Leaving the World tab or deactivating the window exits mouselook. Refinements (wheel FOV zoom,
  zoom-to-enter, crosshairs, pointer clipping, ML button controls) are listed as follow-up todos.
  1,183 core + 723 Avalonia tests pass.

- [x] **Mouselook wheel-enter and crosshair (2026-12-12).** Turning the wheel in while the third-person
  camera is at the official minimum follow distance now enters mouselook, matching scrollCamera's
  MIN_ZOOM_FRACTION transition (llagentcamera.cpp:1021-1025); `WorldCamera.WheelZoom` reports the
  transition and the viewport raises `MouselookZoomInRequested`. A centered crosshair overlay shows while
  mouselook is active. Confirmed by source review that mouselook has no FOV wheel zoom officially
  (`calcCameraFOVZoomFactor` returns 0 in mouselook), so the earlier todo text was corrected. Wheel-enter
  test added; 1,183 core + 724 Avalonia tests pass.

- [x] **Shift/Ctrl+wheel rear-view offsets and mouselook pointer capture (2026-12-12).** Matching
  llagentcamera.cpp:2184-2204, Shift+wheel raises or lowers the third-person focus point and Ctrl+wheel
  raises or lowers the camera relative to it, 0.1 m per notch (session-local; the official persists
  FocusOffsetRearView/CameraOffsetRearView). `WorldCamera.AdjustFocusHeight/AdjustCameraHeight` apply the
  offsets to the follow-camera pose (ignored for a focused object, as in the viewer). In mouselook the
  viewport now captures the pointer on the first motion so the hidden cursor keeps delivering deltas when
  it leaves the window bounds, and capture loss restarts from a fresh reference point instead of applying
  a jump. Height-tweak test added; 1,183 core + 725 Avalonia tests pass.

- [x] **Focused-object camera tracking (2026-12-12).** Alt/Ctrl-focus now keeps the picked object
  centred while it moves, the official LLAgentCamera `mTrackFocusObject` behavior.
  `WorldCamera.TranslateFocus` moves the focus (and eye) by the object's frame delta while keeping the
  orbit offset, so the clicked surface point stays fixed on the object; the viewport records the pick,
  applies the delta each frame before `Advance`, returns to the avatar when the object dies, and clears
  tracking on Escape, mouselook entry and plain selection presses. Test added; 1,183 core + 726 Avalonia
  tests pass.

- [x] **MOUSELOOK control flag (2026-12-12).** The official viewer keeps
  `AGENT_CONTROL_MOUSELOOK` (0x00040000, indra_constants.h) set in AgentUpdate while the camera is in
  first person. The library now has `MovementClient.SetMouselookAsync` (new `MotionCommand.SetMouselook`)
  which ORs the flag into the AgentUpdate controls; the viewer pushes it on mouselook enter/exit, so the
  simulator sees the same control state as the official viewer. Offline test
  `MouselookTogglesTheAgentUpdateControlFlag` asserts the flag on and off; 1,184 core + 726 Avalonia
  tests pass. (`performance-todo.md` was also audited: every item is closed, so the loop now pursues
  parity and measured wins rather than known performance debt.)

- [x] **`/camera` diagnostics inspector (2026-12-12).** New AI-facing endpoint reporting the live camera
  state in one request: eye/focus/up pose, avatar position and heading, orbit yaw/pitch/distance,
  following-avatar vs focused-object mode with the tracked object id, both mouselook flags, held keyboard
  camera input, the simulator's constraint plane, roll, and the Shift/Ctrl wheel height offsets.
  `WorldViewport.CaptureCameraState` snapshots the camera and viewport state; `WorldCamera` gained
  `RollAngle`/`FocusHeightOffset`/`CameraHeightOffset` getters. Covered by
  `CaptureCameraStateReportsTheLiveCamera`; 1,184 core + 727 Avalonia tests pass.

- [x] **Free-fly camera (flycam) (2026-12-12).** Alt+Shift+F toggles a free camera — the official
  joystick-flycam shortcut. The camera eye and orientation detach from the avatar (`WorldCamera.EnterFlycam`,
  the viewer's LLFlycam): WASD/arrows move, E/C rise and sink, Alt+arrows/WASD yaw and pitch,
  Ctrl+Alt+W/S pitch, pointer motion over the viewport looks, and Escape returns to third person.
  Movement uses the official rates from LLAgentCamera::updateFlycam: MAX_FLYCAM_SPEED 10 m/s,
  YAW_RATE_FACTOR 0.9 rad/s, PITCH_RATE_FACTOR 0.75 rad/s, pointer sensitivity 0.0025 rad/px. Mouselook
  and flycam are mutually exclusive and the avatar stays visible from the free camera. `/camera` reports
  `flycam` and `heldFlycamInput`. Covered by `FlycamFreesTheCameraAndMovesAtTheOfficialRates`; 1,184 core
  + 728 Avalonia tests pass. Also fixed a flaky foliage test that seeded its gaussian blade spread from a
  random object id (now a fixed id).

- [x] **Idle Away (AFK) state (2026-12-12).** LLAgent::setAFK sets `AGENT_CONTROL_AWAY` (0x08000000) plus
  the stop control after `AFKTimeout` (300 s default), and clearAFK drops the bit on activity. The library
  gained `MovementClient.SetAwayAsync` (new `MotionCommand.SetAway`, sending the away bit and a stop
  pulse); the Avalonia shell starts a 300 s timer when the window is deactivated, sets away if it is still
  unfocused, and clears it on activation. Offline test asserts the away and stop bits. 1,185 core + 728
  Avalonia tests pass. A density-24 fixture benchmark run for this iteration measured P50 33.2 ms with
  4.15 ms render CPU; the 33 ms interval is the host display/vsync rate at measurement time (the 30 FPS
  ceiling seen elsewhere when a session runs at 30 Hz), not renderer work — first build 400 ms, 92 visible
  batches, 140k triangles, 11 MB/s allocation, 7 released textures.

- [x] **Camera roll propagates to the sky and mirror (2026-12-12).** The main sky pass and the mirror
  reflection built their view basis from world-up, so a rolled camera left the sky and the mirrored up
  axis unrolled while the world rolled. Both now take the camera's rolled up axis (the mirror reflects it
  across the mirror plane before building its look-at); the water-reflection sky keeps its previous
  orientation. 1,185 core + 728 Avalonia tests pass.

- [x] **Render-regression verification and harness fix (2026-12-12).** All five deterministic
  `tools/render-regression.ps1` views pass after the camera-roll, sky and mirror changes (default/water/
  mask/hud mean 0.009–0.026 with zero changed pixels, reflection 0.000). The harness also selects the
  World tab itself now — the fixture starts on Chat, and `/screenshot` refused with "did not render a
  capturable frame" unless the caller had selected the tab first.

## Grass and tree species rendering (2026-12-11)

- [x] Replace the placeholder grass crossed-planes with the official species path. The official grass
  pool plants `GRASS_MAX_BLADES` (32) blades per object from `grass.xml` species data — each blade is a
  single quad with UVs (0,0)-(1,0.98), width `GRASS_BLADE_BASE` (0.25) × `blade_size_x` × a random
  width mod, height `GRASS_BLADE_HEIGHT` (0.5) × `blade_size_y` × the same mod, spread by the object's
  scale, drawn from both sides with the geometric normal's Z forced to 0.75
  (llvograss.cpp:430-575). `WorldFoliageSpecies` carries the six official species (texture UUID and
  blade sizes); `ToRenderObject` now gives grass objects the species texture as an alpha-blended,
  double-sided face material instead of their texture entry, and `WorldFoliageMeshBuilder.AddGrass`
  plants the 32 blades with a deterministic per-object xorshift so rebuilds and captures are stable.
- [x] Grass generator now matches `LLVOGrass::initClass`/`plantBlades` exactly (2026-12-11). The blade
  spread is Box-Muller gaussian with `GRASS_DISTRIBUTION_SD` (0.15) times the object X/Y scale (was a
  uniform unit-prim fill), the lean is a positive 0..`GRASS_BLADE_BASE * 0.25` offset (was ±0.125),
  and each blade base corner samples the terrain height with bilinear interpolation (like
  `LLSurface::resolveHeightRegion`) from the scene's terrain patches instead of the prim box — grass
  objects placed above the ground now plant on the surface. The blade edge, UVs and winding follow
  the shipped source, including its `y - xf` second-corner quirk, the duplicated front/back vertices
  and the (0,2,4)/(2,6,4)/(1,5,3)/(3,5,7) index order. The object rotation and Z are ignored, as in
  the official generator. The terrain lookup is built lazily only when a grass object is tessellated
  (both static build paths); worn HUD/avatar grass falls back to the object Z. Tests: grass blades at
  a 50 m-high object over flat 5 m terrain have all bases at 5 m and tops below 6.02 m, and all
  vertices stay within a metre of the object origin. 649 Avalonia tests pass; the foliage capture
  `agent-temp/grass-terrain.png` shows a planted gaussian tuft, and the five render-regression views
  still pass (default 0.027, water 0.025, mask 0.027, hud 0.027, reflection 0.002, 0.0000 changed).
- [x] Grass blade LOD (2026-12-11). `WorldMeshBuilder.SelectGrassBladeCount` ports
  `LLVOGrass::updateLOD` (llvograss.cpp:339-392): the ideal count is
  `clamp(trunc(scale.x * scale.y / distance * 5), 1, 32)` and the shipped object keeps a power-of-two
  count — starting from the constructor's 32 blades, the official halving loop settles on the highest
  power of two at most the ideal up to 16 and stays at 32 above that (the grow rule needs double the
  current count). Both static build paths pass the selected count to the grass generator, which emits
  a prefix of the same deterministic blade sequence, so LOD changes never reshuffle the visible
  blades. `meshBuilds.grassObjects` and `meshBuilds.grassBlades` report what the last static build
  tessellated (reused cells are not counted). Tests: selection at 2/5/11/45/100 m for a 3×3 object
  gives 32/8/4/1/1, and the builder emits 8 vertices / 12 indices per blade (32 → 256/384,
  4 → 32/48). The legacy species-geometry test now scales its grass patch so the near-camera LOD
  keeps all 32 blades, since a unit-scale patch at 2 m now correctly emits 2. Live foliage fixture:
  the grass object at (122,120,20.4) reports 8 blades at 3.6 m (4,728 whole-scene vertices), 4 at
  5.9 m (4,696), and 1 at 60 m (3,097); moving back near from far restores 8. 655 Avalonia tests and
  all five render-regression views pass (default 0.027, water 0.024, mask 0.027, hud 0.027,
  reflection 0.003, 0.0000 changed).
- [x] Foliage uses the official alpha-mask path (2026-12-11). `WorldFoliageSpecies.FaceMaterial` now
  returns `WorldAlphaMode.Mask` with `AlphaCutoff` 0.5 and back-face culling for both grass and
  trees, matching the deferred pools: the grass pool binds the alpha-mask diffuse shader with a 0.5
  minimum alpha (lldrawpoolsimple.cpp:135-147) and `treeF.glsl` discards below `minimum_alpha` and
  writes the GBuffer. Previously the species textures were alpha blended and double sided, which
  could not write depth, made the foliage a transparent batch, and double-blended the already
  duplicated front/back leaf and blade quads. Masked foliage is now an opaque batch with depth
  writes, back-face culling relies on the duplicated official windings, and the shadow passes draw
  cutout foliage instead of skipping it as blended. Live foliage fixture: the tree crown renders as a
  solid masked canopy, the spot-shadow pass reports 4,714 triangles, and the opaque batch count
  absorbs the foliage (`agent-temp/tree-mask.png`). Alpha-blended prims also cast alpha-tested
  shadows now (2026-12-13, see the top section), so `skippedBlend` stays zero rather than counting
  them. 655 Avalonia tests and all five render-regression views pass
  (default 0.027, water 0.025, mask 0.027, hud 0.027, reflection 0.003, 0.0000 changed).
- [x] Debug render views for AI inspection (2026-12-11). The diagnostics `debugView` action
  (`{"mode":N}`) sets a global `uDebugView` uniform on the main scene program: 1 outputs the
  world-space vertex normal as RGB (n·0.5+0.5, so inverted windings, mismatched normals or an
  unflipped normal map are unmistakable) and 2 outputs the unlit base texture colour without
  lighting, fog or emissive. 0 restores normal shading; `meshBuilds.debugView` in `/status` reports
  the active mode. The uniform is set once per frame by the main scene setup, so it applies to every
  static/avatar/flexible/terrain/water batch and does not interact with the per-material uniform
  cache. Captures `agent-temp/debug-normals.png` (ground green = up-facing, leaf crown multi-coloured)
  and `debug-albedo.png`/`debug-albedo-ground.png` (base textures only) verify both modes; with mode 0
  the five render-regression views are unchanged (default 0.028, water 0.024, mask 0.028, hud 0.028,
  reflection 0.003, 0.0000 changed). 655 Avalonia tests pass.
- [x] llSetText hover text rendering (2026-12-11). The library already parsed the ObjectUpdate Text
  and TextColor blocks (with the official un-flipped alpha); `WorldSceneObject` now carries
  `HoverText`/`HoverTextColor`, `ToRenderObject` maps them, and the screen-space name-tag pass draws
  them without a second GL program. Placement follows the official viewer:
  `LLViewerObject::updateText` anchors at the render position + `scale.z * 0.6`, and LLHUDText's
  default fade distance/range (8 m / 4 m) drives the alpha, so text fades out by 12 m like the
  shipped viewer. `WorldHoverTextTextureFactory` rasterizes the colored text with a black drop
  shadow into a premultiplied bitmap; textures are keyed by (text, RGBA), pruned after 60 s idle and
  released on context teardown. Avatars, HUD and worn attachments are excluded; the object list is
  rebuilt only when the scene revision/generation changes. Diagnostics: the `hoverText` input action
  toggles the pass, and `/world` rows report `hoverText`/`hoverTextColor`. Verified with the foliage
  fixture's Oak (`HoverText = "Fixture Oak"`, pale green): `agent-temp/hovertext-on.png` vs
  `hovertext-off.png` show the text appear/disappear, and the five render-regression views are
  unchanged (default 0.028, water 0.024, mask 0.028, hud 0.028, reflection 0.003, 0.0000 changed).
  655 Avalonia tests pass.
- [x] Port the official `LLVOTree` generator (llvotree.cpp:880-1115). All 21 `trees.xml` species now
  carry droop/twist/branches/depth/scale_step/trunk_depth/branch_length/trunk_length/leaf_scale/
  trunk_aspect/branch_aspect/taper/repeat_z/noise_mag/noise_scale. The mesh starts from
  `getScale().magVec() * 0.05`, rotates 90° about local Z and then by the object rotation, and plants
  the tree 0.1 m into the ground. Each recursion emits the nearest-LOD (10-slice) tapered cylinder with
  peaking caps, the z=0.66 bulge, trunk UVs in the left texture half with `repeat_z`, and then either
  `(S32)branches` child branches (20° pitch, droop, alternating twist, `constant_twist` still computed
  from the unrounded XML value) plus the 70.5° trunk continuation, or the official 16-vertex leaf mesh
  at depth 0: two perpendicular double-sided quads with the official slanted normals sampling the
  0.52..0.98 / 0.52..1.0 leaf region. `WorldFoliageNoise` ports `noise.cpp`'s `noise3`/`turbulence3`
  including the MSVC `rand()` gradient tables seeded with `srand(42)`, so branch radii carry the species
  turbulence exactly like the reference mesh. Trees also use the species texture as their face
  material. Tests cover noise determinism/bounds and the perturbed trunk ring, and the foliage test
  asserts the official geometry counts (Palm 1: 486 trunk indices + 3×24 leaf indices + 384 grass
  blade indices).
- [x] Fixture foliage: the opt-in `LIBFOPSLOP_WORLD_FIXTURE_FOLIAGE=1` / `-Foliage` switch adds a grass
  object (synthetic tapered alpha blade) and an Oak (species 1, scale 16) with a synthetic bark/leaf
  species map. The leaf mask had to move to the source image's top rows: the upload flips V, so the
  official leaf V range samples the top half, not the bottom. Captures now show a dense green crown of
  crossed leaf quads above the trunk (`agent-temp/tree-noise-wide.png`, `tree-noise-south.png`).
  Verification: the five `tools/render-regression.ps1` views pass against the existing baselines with
  foliage disabled (default mean 0.027, water 0.024, mask 0.027, hud 0.027, reflection 0.002, 0.0000
  changed fraction). The fixture view is cluttered by nearby prims, so the live-species look still
  needs a real foliage region for final judgement. 636 Avalonia tests pass.
- [x] Tree LOD selection (2026-12-11). `WorldMeshBuilder.SelectTreeLod` ports
  `LLVOTree::idleUpdate` (llvotree.cpp:345-405): the angular radius from `getMaxScale`/range picks the
  first `sLODAngles` threshold {30°, 20°, 15°, ~0°}, then the projected billboard size
  (`billboard_scale * billboard_ratio * diameter`, the 64 px factor, π/3 distance) clamps it through
  `getDetailFromTan`'s thresholds {0.03, 0.06, 0.24, 3.0}. The species table now carries
  `billboard_scale`/`billboard_ratio`, and the shared cylinder generator emits the official
  `sLODSlices = {10, 5, 4, 3}` grids (the 3-slice LOD keeps the official `z_inc = 1` quirk); leaves
  stay full-detail at every LOD because `calcNumVerts` always passes stop_level 0. Both static build
  paths select the LOD from the build camera, and the level is recorded in the cell cache's existing
  camera-tolerance reuse, so moving far enough rebuilds the tree's cell once. `meshBuilds.treeLods`
  in `/status` reports trees tessellated per LOD in the last static build. Tests: `SelectTreeLod`
  at 2/55/200 m returns 0/1/3, and Cypress 1's exact geometry is asserted per LOD (40 cylinders:
  (40 × 100 + 81 × 16) vertices at LOD0 vs (40 × 9 + 81 × 16) at LOD3; 21,384 vs 2,904 indices).
  Live foliage fixture: the Oak near the camera reports treeLods [1,0,0,0] and 4,920 whole-scene
  vertices; at 65 m (LOD2) the counts become [0,0,1,0] / 3,156; at 80 m (LOD3) [0,0,0,1] / 3,009;
  moving back restores [1,0,0,0] / 4,920. The diagnostics `hud` action was added meanwhile to hide the
  fixture's checker HUD, which otherwise covers the view centre in distant captures. 648 Avalonia
  tests and all five render-regression views pass (default 0.026, water 0.023, mask 0.026, hud 0.026,
  reflection 0.004, 0.0000 changed). `mTrunkBend` is described as accumulated wind, but this source
  tree never assigns it, so the official trees do not sway either.

## Verification sweep (2026-12-11)

- [x] Full-solution verification after the avatar-appearance rounds (blocked residents, per-avatar render
  settings, complexity-mode friends gating, jelly shadows/animations, hover height, sculpt areas, and the
  AI prompt/offer/inventory diagnostics): `dotnet build` of `LibFopSLop.slnx` is clean, `dotnet test` passes
  **1,162 core tests + 634 Avalonia tests**, and the deterministic `tools/render-regression.ps1` fixture
  passes all five views against the existing baselines — default mean 0.018 / max 9, water 0.016 / max 13,
  mask 0.018 / max 9, hud 0.018 / max 9, reflection 0.002 / max 2, with 0.0000 changed-pixel fraction in
  every view. No baseline update was needed; the script-reported status confirms the renderer's output did
  not drift through these changes.

## Avatar hover height (2026-12-11)

- [x] Render the official avatar hover offset. The library already parsed the AppearanceHover block for
  every avatar (`SimMessages.TryReadAvatarAppearance` → `SimSelfAppearance.HoverHeight`) and exposed the
  local AgentPreferences hover, but the renderer dropped both. `LLVOAvatar` adds the hover to the rendered
  root without changing the simulator position (llvoavatar.cpp:4803 `root_pos += AVATAR_HOVER`, 4829
  `root_pos += getHoverOffset()`, 4897 the drawable position), clamped to `MIN_HOVER_Z..MAX_HOVER_Z`
  (−3..3 m; llvoavatar.cpp:128-129). `WorldSceneObject.AvatarHoverHeight` now carries it,
  `WorldScene.SetAvatarHoverHeight` stores it without touching the simulator position,
  `WorldAvatarRoot.FromObject` offsets the render root (so the overlay, skin palette, name-tag head anchor,
  impostor card and worn particle roots all move together), and the view model applies the remote
  AppearanceHover, the self appearance and `HoverHeightUpdatedEvent`; the self hover is re-applied each
  tick so a late-arriving self entity still picks it up. A hover jump also bumps the object's
  `MotionTimestamp`: the skin-frame motion predictor only adopts a new root position when its version
  (that timestamp) changes, which the first live run exposed as a hovered frame root but a grounded
  presented root. Diagnostics: the `hoverHeight` action posts AgentPreferences (official
  `AvatarHoverOffsetZ`), and each `/avatars` row now carries `hoverHeight`, `frameRoot` (last published
  skin-frame root) and `renderRoot` (presented root) in render space. Tests:
  `AvatarHoverHeightRaisesTheRenderRootWithoutMovingTheSimulatorPosition` (offset + clamp); 633 Avalonia
  tests pass. Live Sandbox Island with nopbot posting hover 1.5: badcoder's row went 0 → 1.5, `frameRoot`
  and `renderRoot` vertical components both rose 26.82 → 28.32 while the simulator `position` z stayed
  26.82, and the day capture showed nopbot floating above the self avatar; resetting to 0 grounded it
  again. Note: the simulator delivers the appearance hover to observers asynchronously (the first change
  did not arrive until a second change was posted), so a live A/B should re-post the height if the row
  still reads the old value.
- [x] Skip hover while seated and harden the self hover source. Official only adds the hover when
  `!isSitting()` (llvoavatar.cpp:4827-4829), so a hovered resident must not float above a seat. The self
  root sync now applies `IsSeated ? 0 : hover` every tick. The self hover is owned by AgentPreferences:
  the sim can echo a self appearance with hover 0 after sit/stand even while the saved preference is
  nonzero, so only a non-zero appearance value updates the self preference; explicit preference changes
  (including 0) go through the `HoverHeightUpdatedEvent` path. The diagnostics `stand` action predated the
  main input switch and called `client.Movement.StandAsync` directly, leaving the view model's `IsSeated`
  stuck true forever; it now runs the view-model `StandCommand` on the dispatcher, and a new `sitGround`
  action exercises the sit path. Live Sandbox Island (nopbot, World tab visible, hover 1.5):
  standing hover 1.5 → seated `seated=True` with hover 0 (suppressed) → `stand` returned `Stood up.`,
  `seated=False` and hover restored to 1.5; the hover was then reset to 0. 634 Avalonia tests pass.
- [x] Apply hover to the self presentation and expose the self render root. The self skin presenter draws
  the avatar directly at `WorldScene.CaptureSelfAvatarPresentation()`, so the scene root's hover was never
  seen on the local body (the remote presenter reads the skin frame instead). `SyncSelfAvatarRenderTransform`
  now folds `IsSeated ? 0 : hover` into the published presentation, remembers the un-hovered presented
  position so the 30 Hz tick can re-publish it when only the hover or seat state changed, and the movement
  path adds the same offset to the camera position — matching `HoverHeightAffectsCamera`, whose default is
  1 (settings.xml:16388-16398; `LLAgentCamera::getAvatarRootPosition`). `/avatars` `renderRoot` now covers
  the self skin layout as well as the remote one. Live (badcoder, World visible, posZ 26.76): standing
  hover 1.5 gave `renderRoot` Y 28.26; sitting suppressed it to 26.76; standing restored 28.26; hover 0
  returned 26.76. 634 Avalonia tests pass.

## Per-avatar render settings and the official jelly grey (2026-12-11)

- [x] Add the official per-avatar visual-mute setting and correct the jelly-doll colour. The official
  viewer stores an `LLRenderMuteList` visual-mute setting per resident and resolves the overall appearance in
  priority order (`LLVOAvatar::getOverallAppearance`, llvoavatar.cpp:12077-12110): self is normal, a blocked
  resident is `AOA_INVISIBLE`, `AV_ALWAYS_RENDER` is normal, `AV_DO_NOT_RENDER` is `AOA_JELLYDOLL`, and only
  then `isTooComplex()`/`isTooSlow()` decide. The enum values are `AV_RENDER_NORMALLY=0`,
  `AV_DO_NOT_RENDER=1`, `AV_ALWAYS_RENDER=2` (llvoavatar.h:517-522) and the setting is persisted per agent
  (llmutelist.cpp:1134-1162). The viewer now has the matching `WorldAvatarRenderMode`; the 3D avatar
  right-click menu offers Render normally / Always render / Never render as radio entries (fed into
  `WorldObjectContextMenu`), and `SetAvatarRenderMode` persists the map in `ViewerSettings`.
  `RefreshJellyAvatars` applies the official priority (blocked skipped first, AlwaysRender exempt, NeverRender
  always jelly, then the complexity limit) and now runs even when the global limit is 0 so a NeverRender
  resident is still flattened. A source check found our previous jelly tint was wrong: `calcMutedAVColor`
  only uses the UUID spectrum under `#ifdef COLORIZE_JELLYDOLLS`, and the released source tree never defines
  it — the official look is `LLColor4::grey4` (0.3, 0.3, 0.3, v4color.cpp:61), and the AV_DO_NOT_RENDER
  branch forces grey4 even in a colourised build. Jelly dolls are now grey by default; the spectrum is an
  opt-in Preferences checkbox ("Colour jelly dolls with the muted-avatar spectrum") and the `jellyColorize`
  diagnostics A/B. `/avatars` rows carry `renderMode`, `/status.renderer` reports `avatarRenderModes` and
  `colorizeJellyDolls`, and `avatarRenderMode` (with `agent`, `mode` = normal/always/never) drives the
  setting from diagnostics. Tests: `WorldAvatarMutingTests` (priority and both colour paths) and the updated
  context-menu tests; 624 Avalonia tests pass. Live Sandbox Island with badcoder + nopbot (524,512 estimated
  cost): NeverRender turned nopbot into a flat grey body with a name tag and no attachments/hair; enabling
  colourise kept that NeverRender body grey (official first branch) while a 50,000 complexity limit drew
  nopbot's over-limit Normal-mode body in its UUID magenta; colourise off returned the official grey, and
  AlwaysRender kept nopbot full while a 173k resident stayed jelly. The saved settings JSON round-tripped
  `worldAvatarRenderModes` and the mode count (0 after restoring).
- [x] Add the official attachment surface-area mute limit. `LLVOAvatar::isTooComplex`
  (llvoavatar.cpp:8823-8845) treats an avatar as too complex when `RenderAvatarMaxComplexity > 0` and
  either the render cost exceeds it **or** `RenderAutoMuteSurfaceAreaLimit > 0` and the attachment
  surface area exceeds that limit (settings.xml:10194-10206, default 1000 m²); with the complexity limit
  0 the whole test is skipped, matching the official "unlimited disables the area rule too" comment.
  `WorldAvatarComplexityEstimator.AttachmentSurfaceArea` ports
  `LLViewerObject::recursiveGetScaledSurfaceArea` (llviewerobject.cpp:4235-4258): every worn linkset
  primitive contributes `LLVolume::getSurfaceArea() * max(scale axis)`, and `mSurfaceArea` is 1 for every
  prim and mesh (llvolume.cpp:1969), while sculpts carry the measured unscaled map area
  (llvolume.cpp:3360-3368) — `SculptSurfaceArea` generates the sculpt mesh from the object's own map and
  sums its triangle areas, so the sculpt term is no longer approximated by the unit factor.
  The jelly scan checks cost first and then area only when the cost limit is set and area limit is
  non-zero; `ViewerSettings.WorldAvatarMaxAttachmentArea` defaults to the official 1000 (0 disables),
  `avatarSurfaceArea` sets it for A/B runs, `/status.renderer.avatarSurfaceAreaLimit` reports it, and
  `/avatars?complexity=1` rows now carry `attachmentSurfaceArea` (official-style area) alongside the
  existing bounding-box `surfaceArea`. Tests: `AttachmentSurfaceAreaFollowsTheOfficialScaledVolumeSum`,
  `SculptSurfaceAreaUsesTheGeneratedMapAreaScaledByTheLargestAxis` (gradient sculpt map; the scaled
  contribution is the largest axis times the generated map area) and
  `SurfaceAreaLimitMutesNormalAndSparesAlwaysRender`; 634 Avalonia tests pass. Live Sandbox Island
  after the sculpt term: self cost 390,755 / attachment area 7.29 m² over 16 worn objects, the other
  resident 15,336 / 3.43 m² over 14 — finite and sane at the default 1000 m² limit. Live Sandbox Island:
  nopbot cost 524,512 / attachment area 7.0 m², peanut 57.5 m²; with the complexity limit at 1,000,000
  (nobody over cost) an area limit of 1.0 made all three in-range remote avatars jelly, area limit 0
  disabled the rule (0 jelly), the official 1000 muted nobody, and a complexity limit of 0 with area 1000
  also muted nobody (area ignored when the limit is unlimited).
- [x] Add the official `RenderAvatarComplexityMode` friends gating. `LLVOAvatar::isTooComplex`
  (llvoavatar.cpp:8823-8845) and `isTooSlow` (8848-8872) exempt a buddy when the mode is
  `AV_RENDER_ALWAYS_SHOW_FRIENDS` (1) or `AV_RENDER_ONLY_SHOW_FRIENDS` (2); mode 2 additionally marks
  every non-friend too complex even when the cost is below the limit (llvoavatar.h:506-513). The viewer
  now has the matching `WorldAvatarComplexityMode` enum and a Preferences > World "Complexity limit
  applies to" selector (Everyone / Always show friends / Only show friends, persisted as
  `WorldAvatarComplexityMode`). `WorldAvatarMuting.IsJellyDoll` takes `isFriend` + `complexityMode` with
  the official priority: AlwaysRender exempts, NeverRender always jellies, mode 2 jellies non-friends
  regardless of limits, mode ≥1 exempts friends from both the cost and the area rule. The jelly scan
  reads `MainViewModel.IsFriend` (the buddy map), runs even at an unlimited complexity limit for mode 2,
  folds the mode into the scan key, and resets the scan when the friends list gains or loses an entry.
  The separate legacy `RenderAvatarFriendsOnly` setting is unpersisted and has no UI in the official
  source, so it is not exposed. Diagnostics: `avatarComplexityMode` (mode 0/1/2),
  `/status.renderer.avatarComplexityMode`, and every `/avatars` row carries `friend`. Tests:
  `AlwaysShowFriendsExemptsAFriendFromBothLimits` and `OnlyShowFriendsJelliesNonFriendsEvenBelowBothLimits`
  (628 Avalonia tests pass). Live Sandbox Island with three remote non-friends and an unlimited complexity
  limit: mode 2 turned all three into jelly dolls while the self avatar stayed normal; mode 1 at the
  50,000 limit jellied the 524k and 232k non-friends but not the 12k resident, and mode 1 at unlimited
  cleared the set — matching the official gate that only mode 2 mutes without a cost limit.
- [x] Jelly dolls cast no shadow. `LLDrawPoolAvatar::renderShadow` (lldrawpoolavatar.cpp:372-385) returns for
  any avatar whose overall appearance is not `AOA_NORMAL` — jelly dolls and invisible avatars included — and
  also for too-slow and impostored avatars. Our shadow passes already skipped impostor cards and blocked
  residents (whose overlay geometry is absent), but a jelly-dolled avatar's flat body still cast shadow
  batches. The remote shadow loop now tests each batch's skin root against the jelly-colour set and drops it,
  with a new `meshBuilds.shadowDrawStats.skippedJelly` counter. Live Sandbox Island at sunset with nopbot
  forced NeverRender: `skippedJelly` went 0 → 1 while the flat grey body and its name tag still drew in the
  main view, and returned to 0 when the mode was restored. The official `isTooSlow()` shadow skip is not
  ported because the renderer does not measure per-avatar GPU render time (avatars share merged material
  batches, so a per-avatar ART budget would need per-avatar draw splits and timer queries).
- [x] Jelly dolls shelve their animations. `LLVOAvatar::processAnimationStateChanges`
  (llvoavatar.cpp:6233-6241) clears every playing animation for an avatar whose overall appearance is
  not `AOA_NORMAL`, and the impostor bake represents the body without further posing. The 30 Hz
  `AdvanceAvatarAnimations` tick now skips a remote avatar that is in the jelly-colour set once it has
  a published attachment frame: the flat body and root keep their last pose and root updates, physics
  and attachment-frame work stop, and no new animation requests start. `timers.animationJellySkipped`
  counts the skips in each pass. Live Sandbox Island with mode 2 making two of the three in-range
  remotes jelly: `animationJellySkipped` read 2 every tick, the avatar stage stayed at
  `animationAvatarMs` 1–2 ms versus 2–3 ms with the same two posing, and the frozen grey bodies still
  rendered with their name tags in a capture. The first pass still poses each avatar so its body
  palette exists before the freeze; exiting jelly resumes normal posing on the next tick.

## Blocked-resident invisibility (2026-12-11)

- [x] Render grid-muted residents as the official `AOA_INVISIBLE`. The official viewer's
  `LLVOAvatar::getOverallAppearance` returns `AOA_INVISIBLE` when `isInMuteList()` is true
  (`llvoavatar.cpp:12094-12097`), and `LLMuteList::isMuted` matches Agent-id entries only — legacy
  by-name mutes do not hide avatars (`llmutelist.cpp:787-813`). The view model now derives a
  `HiddenAvatars` set from `ChatClient.ServerMutes` plus `AppliedServerMutes` (Agent entries), refreshed on
  `MuteListEntryUpdated`/`Removed`/`Downloaded`/`CacheLoaded`/`Cleared`, and the viewport filters that set
  everywhere an avatar is drawn: the remote avatar overlay skips the body and its worn attachments (the
  fragment cache shares the jelly filter revision so cached fragments drop), the LOD selector excludes them
  before ranking (a blocked resident does not consume one of the 12 full-body slots), the proxy builder
  emits no stand-in, the dynamic `WorldMeshBuilder` pass skips their flexible/glTF-animated attachments and
  any avatar root, the name-tag pass skips the tag, and the impostor candidate/card sets prune them. The self
  avatar is always exempt (a client never blocks itself, and the self overlay must keep drawing). Diagnostics: the `blockAvatar` input action
  (with `agent`, optional `name`, `block:false` to unblock) drives the real mute list for A/B runs,
  `/status.renderer.hiddenAvatars` counts the set, and every `/avatars` row carries `hidden`. Tests cover the
  overlay body+attachment skip with self exemption, the LOD/proxy slot behaviour, and the world-mesh avatar
  skip (618 Avalonia tests pass). Live Sandbox Island with two logged-in smoke accounts 3.7 m apart:
  `blockAvatar` moved `hiddenAvatars` 0 → 1, the `/avatars` row flipped to `hidden=true` and the capture
  lost both the resident's body and the "Beep Boop" name tag; `block:false` restored `hiddenAvatars` 0 and
  the body, tag and tier all returned.

## Screen-space ambient occlusion (2026-12-11)

- [x] Add the official deferred SSAO kernel to the forward pipeline. The scene depth texture is
  reconstructed through the inverse main projection and run through the `aoUtil.glsl`
  `calcAmbientOcclusion` / `sunLightSSAOF.glsl` kernel: 8 exponentially spread screen samples reflected around a
  per-pixel hash rotation, the `dot(samppos - 0.05·norm - pos, norm) > 0` tangent-plane test, `1/dist²` falloff
  clamped by `1/factor`, and samples closer to the camera treated as "no data". View-space normals are
  reconstructed from the four depth neighbours (closer sample per axis, so silhouettes fall back to a one-sided
  difference) because the forward path has no normal buffer. Parameters match the official settings
  (`RenderSSAOScale` 500, `RenderSSAOMaxScale` 200, `RenderSSAOFactor` 0.3). The factor renders to a
  half-resolution target and is smoothed by a separable 5-tap Gaussian (the official pipeline also blurs its AO
  buffer) before the post pass multiplies the scene colour at 0.8 strength after FXAA, with bloom left additive.
  This is a forward-pipeline approximation of the official ambient-only application: it darkens the final scene
  colour rather than only the sky/ambient term, and it applies to the water surface as well. Active on the
  scene-target tiers (Balanced and above; Low has no scene target or depth texture). Diagnostics: `ssao`
  A/B toggles the pass, `ssaoDebug` shows the raw factor (white = unoccluded, which also confirmed no silhouette
  halos), and `meshBuilds.ssao` reports enabled/debug/active/size/lastMs. Frozen fixture A/B at the default view:
  mean 7.47/765, 275,609 pixels >12, max 261 before the blur; after the separable blur the pass is artifact-free
  and all five `tools/render-regression.ps1` views were re-baselined and then matched exactly. Live Sandbox
  Island at the auto-selected Balanced tier: 465×426 half-res target, 0.11 ms pass, post stage
  0.092 → 0.121 ms, P50 16.7 ms and average render 9.0 ms unchanged across on/off benchmark windows.
  604 Avalonia tests pass.

## Atmospheric fog round (2026-12-11)

- [x] Port the official EEP atmospheric fog into the world fragment pass. The simple square-exponential
  `mix(rgb, horizon, 1 - exp(-(dist·density)²))` fog is replaced, when a resolved sky exists, by a faithful
  port of `atmosphericsFuncs.glsl` `calcAtmosphericVars` plus the deferred pipeline's `atmosFragLighting`
  (`atmosphericsF.glsl:35-42`): the eye ray is camera-relative with the official `max_y` altitude clamp;
  sunlight is attenuated by `(blue_density + haze_density·0.25)·density_multiplier·max_y` divided by the
  light direction's elevation; the per-channel haze integral is
  `exp(-combined_haze · |rel_pos| · density_multiplier · distance_multiplier)`; `atten` multiplies the lit
  colour (official uses `atten.r`), the anti-solar haze-glow tower
  (`glow.x` width, `glow.z` falloff, the +0.25 floor and `sun_moon_glow_factor`) shapes the additive term, and
  `additive = (blue_horizon·blue_weight·(sunlight·(1-cloud_shadow) + ambient + (1-ambient)·cloud_shadow·0.5) +
  haze_horizon·haze_weight·(…)) · (1-atten)` is added as `srgb_to_linear(additive·2)`, clamped to 10. This is
  the same linear-space application as `fullbrightF.glsl:83-92` and `waterFogF.glsl:115-144`, so the shader's
  existing linear lighting pipeline and final `linearToSrgb` are untouched.
  `legacy_haze.distance_multiplier` (official default **0.8**, `llsettingssky.cpp:1226`) is now parsed and
  blended with the frame values; `/environment` exposes `AtmosphereDistanceMultiplier`, and the other raw
  coefficients already surfaced (`AtmosphereBlueDensity/Horizon`, `HazeDensity/Horizon`, `DensityMultiplier`,
  `MaxY`, `Glow`, `Ambient`, `Sunlight`, `SunGlowFactor`, `CloudShadow`) are uploaded as `uAtmos*` uniforms.
  The legacy fog stays for the fixture (no resolved environment), region transitions and underwater water fog,
  and the `atmosFog` diagnostics action (default enabled) A/Bs the two. Live Sandbox Island, forced day
  position 0.5 and a frozen clock: the far-terrain crop (0,330 400×200) changed by mean **13.76/765** with
  **17,620 pixels > 12** and max 218 when the atmospheric fog was switched off, while the whole frame changed
  by mean 6.79/70,207 pixels (the rest is the still-animating avatar); the atmospheric path fades the
  draw-distance terrain into the sky's horizon haze instead of leaving the legacy fog's harder cut. Offline,
  all five `tools/render-regression.ps1` views still match their baselines (fixture keeps the legacy path,
  shader compiles on ANGLE). 599 Avalonia tests pass, including the new shader-port and
  `distance_multiplier`-parse tests.
- [x] Attenuate direct sunlight through the atmosphere's zenith path. `calcAtmosphericVars`
  (`atmosphericsFuncs.glsl:62-76`) multiplies `sunlight` by
  `exp(-(blue_density + haze_density·0.25)·(density_multiplier·max_y)/max(1e-6, light elevation))`, so the direct
  light reddens and dims as the sun or moon approaches the horizon (the blue channel is absorbed most). The
  viewport now feeds `WorldEnvironment.AttenuateSunlight(lighting.LightColor, lighting)` into the direct-light hue
  before the existing LDR intensity scaling; the sky/ambient/fog models already used the same coefficients. The
  effective colour is exposed as `renderer.environmentLightColor` in `/status`. Unit test
  `AttenuateSunlightWarmsTheLightTowardTheHorizon` covers overhead versus low-sun extinction. Live Sandbox Island:
  day position 0.5 gives a near-neutral (0.894, 0.897, 0.900), sunrise 0.24 gives a strongly warm
  (0.523, 0.114, 0.001) and sunset 0.75 a warm (0.785, 0.632, 0.160); the dawn capture shows warm direct
  highlights over cool blue ambient. 607 Avalonia tests pass.

## Streaming-performance round (2026-12-08, later)

- [x] Fix the root cause of stalled animation, LOD and texture sweeps: Avalonia 12's `DispatcherTimer` defaults to `Background`, below `Input`, `Default` and `Render`, so every timer with the default priority starves while a region streams events or the world view composites. The world timer, avatar animation timer, avatar-dispatch timer and viewport frame-scheduling timer now use explicit priorities (`Default` for workload timers, `Normal` for scheduling). Live `/status` ticks went from 0 over 90 s to 1/s world and ~10/s animation while the world view was open.
- [x] Drive the viewport render loop on demand. `ScheduleAnimationFrame` now invalidates before arming `RequestAnimationFrame`, and the early-return paths (no geometry, settling cover) count rendered frames. Previously the viewport rendered only when unrelated code invalidated it, and `/status` showed zero frames even though frames were being produced.
- [x] Cull and pace directional shadow cascades. The near and far cascades each redrew the entire static, self and remote overlay geometry. Cascades now refresh one per capture (each every six frames), clear only their own atlas region with a scissor, bisect against the cascade volume, and skip work entirely when directional shadows are off.
- [x] Upload the static mesh in bounded chunks instead of one giant `glBufferData`. The mesh is double-buffered (standby VAO/VBO/IBO) and `glBufferSubData` moves at most 8 MB per frame; the previous mesh keeps rendering until the new one is complete. Builds are blocked while an upload is in flight so continuous streaming cannot restart uploads forever and leave the active mesh permanently stale.
- [x] Anchor static and remote-overlay rebuild throttles to build completion and scale them by measured build cost (static: 3× last build, 1–10 s; remote overlay: 3× last build, 0.15–10 s). Flexible prims no longer bypass the throttle, which previously made crowds rebuild a 1.0–1.3M-vertex remote overlay back-to-back forever. Texture-only static rebuilds moved from 4 s to 30 s because arriving textures now upload through a live scene lookup.
- [x] Record per-build allocation diagnostics (`lastStaticAllocBytes`, `lastAvatarAllocBytes`, `lastRemoteAvatarAllocBytes`) and per-stage UI timings (`worldTickMs`, `animationTickMs`, event time/count, render frame loop state). At Lusk, remote overlay builds peaked at ~2.3 GB allocation and 5.5 s per build, the dominant cost.
- [x] Spread avatar animation and body-geometry work by distance. Distant peers update poses/palettes on a staggered 1/2, 1/4 or 1/8 of ticks, and their background body geometry rebuilds are paced (0.25/0.5/1/3 s by distance) instead of rebuilding every avatar on every 33 ms tick. The local avatar still updates every tick.
- [x] Cache material texture bindings within each batch pass. Every batch bound five texture units, and most materials only have a base texture; the repeated checker-texture binds dominated draw submission for 1,500–2,000 visible batches. Combined with per-unit active-texture tracking this roughly halved the measured render-callback time at the same batch counts.
- [x] Cache material uniform values within each batch pass. `DrawBatch` issued about 45 `glUniform` calls per batch (coordinate sets, flags, default texture transforms, terrain constants, model matrix); those are now written only when the value changes. Sampler-unit bindings moved from per-batch to pass setup.
- [x] Give the animation tick a lighter snapshot. Avatar posing now captures only the object list and generation (`WorldScene.CaptureObjectList`) instead of copying the texture dictionary, terrain, water and wind every 33 ms, and stage timings (`animationPrepMs`, `animationAvatarMs`, `animationPublishMs`) are exposed in `/status` for further tuning. The avatar loop remains the dominant tick stage (roughly 3–30 ms, with occasional 100 ms+ spikes).
- [x] Skip batches whose projected bounding radius is under roughly 1.5 pixels. Dense regions otherwise submit full draw calls for subpixel decor.
- [x] Add a teleport/settling cover. On region entry (including login), the World tab shows an opaque cover with the region name and streamed-object count. While it is up, the viewport keeps queueing mesh builds, spreading static uploads and uploading textures but skips the world draw, shadow, probe and mirror passes. The cover lifts after the object stream is stable for 1.5 s or at 25 s. Live Lusk runs showed the cover active through the churn and the renderer leaving standby cleanly afterwards.
- [x] Verification: 312 Avalonia tests and 1,133 core tests pass; the solution builds with zero warnings. Remaining limits at the dense Lusk location: 1,500–2,000 visible batches still cost ~100–170 ms of draw submission per frame, GC allocation during streaming reaches several hundred MB/s, and the remote overlay is still CPU-skinned and fully rebuilt. A GPU-skinned per-avatar overlay and batch/atlas merging are the next structural steps.

## Performance and worn-mesh repair verification (2026-12-08)

- [x] Stop rebuilding the static region mesh for animated avatar content. Updates to avatars and worn linksets now advance `AvatarGeometryVersion` instead of `Revision`; worn face-material overrides and attachment transforms follow the same path. Light, light-image and reflection-probe changes on worn objects still advance the static revision because the static builder collects them. Live verification: with eight avatars animating, the static revision stayed frozen at 2,572 and the static build count stayed at 18 while the avatar overlay rebuilt continuously.
- [x] Split texture arrivals into a separate `TextureRevision` and coalesce them to one static rebuild every four seconds; structural changes still rebuild within one second and camera movement bypasses both throttles. Previously every downloaded texture rebuilt the entire 1M-vertex region mesh.
- [x] Fix the worn-mesh transform fallback that shrank the Zoe mesh body into a floating suit. `CollectAvatarJointOverrides` ran outside the animation tick's try block and skin-palette collection could abort the tick, leaving `AvatarAttachmentSkins` empty (a live run reported 0 palettes for 918 skinned attachments). Skinned attachments then took the rigid path and multiplied their vertices by the prim scale (0.308, 1.278, 0.613). The tick now catches and logs those failures; `/world` reported 922 palettes for 922 skinned attachments and the live front/back captures show the suit fitted to the body with the pants covering it.
- [x] Stop clothing from vanishing during attachment LOD changes. `QueueRenderGeometry` cleared the loaded mesh before requesting the new LOD; worn hair and pants disappeared for the length of each download while walking. The scene now retags the requested LOD but keeps the previous geometry visible, and `ApplyGeometry` swaps it once the matching LOD arrives.
- [x] Give fitted clothing pieces the same LOD. Mesh LOD was selected from each attachment's arbitrary prim scale, so the body and pants could land in different LODs and the body surface poked through the pants as skin patches. Worn attachments within 32 m now use LOD 3 together, matching the outfit's highest-detail mesh.
- [x] Anchor held items to the same frame as the body. Rigid attachment transforms now use the pose of the body geometry that is actually on screen (the applied pose), not the newest animation pose, and are stored avatar-local and rebased onto the avatar's current transform during the overlay build. Previously a held sword led or trailed the hand by one pose tick plus the avatar's movement between the tick and the overlay snapshot.
- [x] Allow a texture upload to exceed the GPU budget when every resident texture is active. Dropping it left the material without its texture until another rebuild re-queued it; `TrimGpuTextures` now reclaims memory once textures go inactive instead of refusing the upload.
- [x] Stop static rebuilds from starving avatar textures. `UploadMesh` used to clear the upload queue and refill it with the entire scene texture dictionary on every region rebuild, discarding or delaying worn-clothing uploads. The queue is no longer cleared, is de-duplicated, queues only textures referenced by active batches, and refills when the avatar overlay uploads.
- [x] Adapt the stationary static-rebuild interval to build cost: at least `3 ×` the last build time, clamped to 1–10 s, so a heavy region spends at most about a third of its time rebuilding. Camera movement still bypasses the throttle.
- [x] Choose one mesh LOD per avatar from the avatar root's distance instead of per attachment prim scale: the local avatar keeps LOD 3 within 24 m, other avatars use 6/15/40 m thresholds. This keeps fitted clothing aligned while cutting crowded-region overlay vertex counts.
- [x] Frustum- and shadow-cull self-avatar batches using their per-frame model transform. The overlay mesh's batch centres are baked at build time while the rendered self batches are moved each frame by the dead-reckoning delta; a stale centre fell outside the close camera frustum as the avatar walked away from the build anchor, so individual batches (pants, part of a held sword) and eventually the whole avatar were skipped until the next overlay upload. Culling and transparent depth sorting now use the transformed centre.
- [x] Stop rebuilding the animated avatar overlay for avatar motion. `SetAvatarTransform` and world-space attachment-transform refreshes no longer advance `AvatarGeometryVersion`; the presentation delta moves the self overlay and local-space attachment transforms feed the builder. Only pose/geometry, local mount and skin-palette changes trigger a rebuild now, instead of a full overlay rebuild on every walking tick.
- [x] Group worn objects by owner avatar once per animation tick. The transform, joint-override and skin-palette collectors used to scan every scene object for every avatar (`O(avatars × objects)` at 30 Hz); each avatar now visits only its own worn objects.
- [x] Split the animated overlay into a local-avatar mesh and a remote-avatar mesh with separate vertex buffers. The local overlay contains only the self avatar and its worn objects, so it rebuilds independently (measured ~18 body-geometry updates/s and ~8 overlay builds/s in a Debug build) while remote avatars update on a capped cadence (minimum interval derived from the last build time, 0.15–2 s). Remote attachment LOD is 3/2/1/0 at 2/5/10 m, so crowded regions no longer inflate the local rebuild cost. Both meshes draw in the main, shadow, probe and mirror passes, participate in picking, texture residency and particle emitters.
- [x] Remove the O(objects²) work from area loading. `QueueRenderGeometry` captured and indexed the entire scene three times per object and `SelectRenderMeshLod` captured it again for every mesh object; object lookups now use `WorldScene.TryGetObject`/`TryGetObjectByLocalId` and the parent-chain resolver, so a region with thousands of streamed meshes loads in linear time.
- [x] Parallelize the asset pipeline. Geometry downloads run up to 16 at a time and decode on up to `ProcessorCount` (4–8) workers instead of two serialized download+decode slots; texture downloads run 12 at a time (was 4). Sculpt-map cache keys no longer include the per-prim render LOD, so the same sculpt map is decoded once. In-memory geometry cache 64→256 entries and texture cache 96 entries/96 MB→256/256 MB.
- [x] Make the disk cache usable at scale. Cached file reads and SHA-256 verification now run outside the cache's global lock (only scan/bookkeeping is serialized), so warm-cache area loads read many assets in parallel. The client is created with a 5 GB asset-cache budget (the previous 2 GB cache was already full at 12,212 files), and the HTTP response buffer now accepts the same 64 MB per asset the disk cache does instead of rejecting anything above 4 MB.
- [x] Fix the texture residency bottleneck found at the saved Lusk location. The scene texture cache count was capped at **192**, so a region with thousands of objects kept evicting and blanking textures; the evicted ids were never re-requested, and the renderer uploaded only 2 textures per frame, so a 500-entry backlog took minutes at loading frame rates. The scene cache now holds up to 4,096 textures / 1 GB, the GPU cache 1,024 / 1 GB, uploads adapt up to 16 per frame while a backlog exists, and a five-second sweep re-requests any material texture missing from the scene cache (per-id 60 s backoff so 403/hidden assets do not hammer the grid).
- [x] Lusk live verification (7,599 streamed objects, 1,705 worn): geometry resolved ~10 s after entry; the scene texture dictionary grew past the old 192 cap to 473; GPU textures went from ~81 to ~660 (queue drained to 0 by ~65 s) instead of crawling for minutes. A handful of textures return HTTP 403 from the grid and remain unavailable; they are retried on the slow backoff. Streaming frames are still the main limit (the scene is reassembled/uploaded while objects arrive), not the asset cache.
- [x] Verified warm-cache area entry: after connecting to Sandbox Island (471 objects, 242 worn), all geometry assets were resolved ~10 s after entering the world, textures streamed to steady state afterward, and the frame rate ramped from the initial uploads to ~20 FPS on the validation host. 312 Avalonia and 1,133 core tests pass.
- [x] Hide the classic avatar body when a rigged mesh is worn at Avatar Center (attachment point 40). The official viewer hides it with an alpha layer; without one the classic skin z-fights with the mesh body's clothing.
- [x] Rebuild worn particle emitters into the avatar overlay and merge them with static emitters, preferring the posed overlay copies. `SyncEmitters` now preserves live particles when only `StartAge` advances instead of restarting the source on every resync.
- [x] Select sculpt grid density from projected size in the static builder (32×32 close, 6×6 distant) instead of regenerating a full 32×32 grid for every instance.
- [x] Coalesce exactly coincident identical prims at build time and compensate their alpha with source-over accumulation, `1 - (1 - a)^N`, so stacked blended copies occupy the same pixels once. This targets the Sandbox object-spam pile; instances with distinct rotations are still drawn individually.
- [x] Keep referenced textures resident: raise the CPU and GPU texture budgets to 512 MB, retry a texture that cannot fit instead of dropping it from the upload queue, and refill missing active textures when the queue drains. This removes the untextured-clothing window seen after cache eviction.
- [x] Add renderer diagnostics for static/avatar build counts, build milliseconds, vertex/triangle counts, rebuild reason, texture-cache state, particle counts, scene update classification, revision sources, and attachment skin-palette IDs.
- [x] Verification: 311 Avalonia tests and 1,133 core tests pass; the app and full solution build without warnings. A live Sandbox Island session with 1,085 streamed objects and eight avatars rendered at 60 FPS (p50 16.7 ms, p95 36–39 ms) with shadows, FXAA and bloom. A 15-second walk at ~45 FPS kept the jacket, pants and hair attached throughout, and the pants no longer showed the body's skin patches. While walking, `/status` reported the worn-object, attachment-transform and skin-palette counts steady (1,297/1,297/580) and close captures showed the sword seated in the hand. In the dense grief-pile scene, static rebuilds stopped once streaming finished but frame rate remains limited by ~15,000 individually rotated sculpt planes; that is region content, not rebuild churn.

## Rendering repair verification (2026-12-08)

- [x] Decode the mesh extra-parameter alias `0x60` as sculpt/mesh data, matching `LLViewerObject::unpackParameterEntry`. Earlier scans that reported no classic meshes were incorrect: the decoder silently treated these meshes as ordinary prims.
- [x] Retain the production grid's HTTP `ViewerAsset` CDN grant for bodyless GETs only; login, other capabilities, and mutations remain HTTPS-only. Read/write binary LLSD dates in the viewer's little-endian format and accept the terminating NUL in material assets.
- [x] Restore COF attachments with the add flag instead of replacing other objects at the same saved attachment point. Live verification restored the full worn mesh avatar, including head, hair, body, hands, and clothing, rather than only the last jacket/boot loaded at avatar center.
- [x] Select attachment and linked-object LOD from their world/posed position, not their local offset. Nearby self attachments now remain at high LOD (3), instead of collapsing to lowest LOD (0) after arrival. Preserve loaded geometry across ordinary object updates.
- [x] Include the skeleton's 26 collision volumes for fitted-mesh skinning. Prioritize self/outfit, bake, and terrain texture downloads, including promotion of queued requests, and retain priority textures within the bounded scene cache. Live captures show the complete textured outfit rather than a grey or flattened mesh.
- [x] Decode per-face PBR material assignments (`0x80`), load their material assets, and merge streamed overrides without shifting sparse texture slots. Respect explicit opaque/mask/blend modes, linear glTF factors, independent texture transforms, and texture-clearing overrides.
- [x] Correct legacy nonuniform UV transform ordering, planar mapping, glTF UV-origin/rotation handling, and attachment fallback double-scaling.
- [x] Draw opaque world and avatar batches before globally depth-sorted transparency in the main, mirror, and probe passes. Apply alpha masks and double-sided culling to shadow passes, clear the directional atlas once for both cascades, and preserve shadow/mirror resources when no reflection probes exist.
- [x] Build the full solution without warnings and pass the existing 306 frontend and 1,133 client/protocol tests. Live Sandbox Island verification rendered the textured outfit and terrain with directional/spot/point shadows, FXAA, and bloom at approximately 34 FPS on the validation host.

These are verified repairs, not a claim of full viewer parity. PBR terrain, GLTF animation, per-section flexible simulation with region wind, and avatar-wide arbitration of mesh joint overrides have since been implemented against the viewer source; their remaining approximations are listed with each item below. Unavailable grid assets can still return HTTP 403; diagnostics now distinguish those failures from decode/capability failures.

## Implementation

- [x] Add an optional World tab in the center pane with Chat as the default, retaining both side panels and existing chat state.
- [x] Reuse the logged-in avatar position and heading for the camera; keep the existing movement controls authoritative.
- [x] Render tracked avatar proxies with decoded rotations, seated transforms, and add/update/remove handling; match the official rear-view camera offsets.
- [x] Integrate the Avalonia OpenGL framebuffer, pace rendering with presentation callbacks instead of a 30 Hz UI timer, and skip rendering when the tab is hidden.
- [x] Follow the avatar on presentation frames and smooth camera offsets in avatar-relative space. Orbit around the actual focus; add picked-surface Alt zoom/orbit, Ctrl+Alt orbit, Ctrl+Alt+Shift pan, Ctrl-drag aliases, wheel zoom, and Escape/movement return to avatar follow.
- [x] Check lightweight scene versions before copying snapshots, pack vertex uploads on workers, and move animated body skinning into one bounded background batch with scene-generation and appearance checks.
- [x] Dead-reckon the local avatar between sparse simulator updates (`interpolateLinearMotion` integration, 2–3 s phase-out, ground clamp, one-second region-crossing limit) and apply `LLDrawable::updateXform`'s 0.06 s damping; the camera follows the presented position and self body/attachment batches carry a per-frame `uModel` rigid delta. Benchmark 2026-12-07, Release, `LIBFOPSLOP_WORLD_FIXTURE_DENSITY=24` (1,159 objects, 256 patches, ~410k triangles), 60 Hz orbit input for 10 s, two runs each: HEAD averaged 28 FPS with p50/p95/p99/max frame intervals of 37.4/48.7/50.3/57.4 ms; the new loop averaged 143 FPS at 7.0/7.5/8.0/14.1 ms with no hitches. A synthetic 3.2 m/s walk with 0.5 s updates cut per-frame avatar step deviation from 188 mm (99% frozen frames, 1.6 m jumps) to 1.4 mm (no frozen frames, 2.8 cm maximum step).
- [x] Add GLSL ES and desktop compatibility shader variants, with graceful initialization failure reporting. The live failure path was exercised when an invalid fragment shader was reported as **3D unavailable** without disturbing Chat, the map, or the side panels.
- [x] Keep scene models and geometry independent of Avalonia/OpenGL; cover coordinate conversion, winding, rotated prims, linked children, and object updates.
- [x] Render nearby terrain and basic prims; support decoded classic mesh/sculpt geometry and bounded texture/material handling.
- [x] Decode sculptie topology and invert/mirror flags with viewer-style boundary stitching; decode static Second Life GLTF geometry, external buffers, node transforms, and Y-up conversion.
- [x] Bound draw distance, cache and GPU texture memory, limit texture uploads per frame, and avoid rebuilding unchanged scene meshes.
- [x] Continue accepting renderer snapshots from the current scene generation while newer revisions arrive. Strict revision matching discarded every build under continuous terse updates and left a stale checkerboard on screen; the live region then rendered 805,886 triangles from a 3,267-batch mesh.
- [x] Discard snapshots across `Clear`/teleport/region generations and disconnect/teardown work.
- [x] Add renderer-neutral ray picking, selection feedback, and per-batch frustum culling.
- [x] Add deterministic terrain/prim/particle fixtures and regression tests for shader variants, scene geometry, picking, frustum behavior, particle decoding, and emission.
- [x] Document the optional renderer and its current limitations in the Avalonia README.
- [x] Decode `ObjectUpdate` particle systems, including the legacy compressed 86-byte form, optional glow/blend blocks and the zero-CRC empty source; store them on the observed object and scene model.
- [x] Simulate scripted particle sources on the render thread: drop/explode/angle/cone emission, burst rate/count/radius, speed ranges, angular source rotation, acceleration, wind, follow-source, target-position/linear interpolation, bounce, colour/scale/glow interpolation, blend functions and age/max-age bounds. Emit camera-facing billboards with a bounded 4,096-particle budget and per-texture draw batches.
- [x] Isolate particle material state from previous surfaces, preserve blended texture/vertex alpha, group emissive/fullbright and lit particles separately, use camera-facing lighting normals, and sample wind at each particle. Neighbouring-region particles use the owning region's wind lattice as of 2026-12-12 (see the per-region wind item below); flexible prims keep sampling the agent region's field, matching `gAgent.getRegion()->mWind`.
- [x] Decode object `Light` extra parameters into up to eight nearest local point lights and evaluate them with the viewer's legacy distance-attenuation curve in the material shader.
- [x] Draw a procedural sky gradient and the region's water plane; the water uses a blended, double-sided material at the handshake's water height and follows the camera's local region extent.
- [x] Decode `Flexible` extra parameters and bend flexible prim volumes toward gravity, wind and user force with a bounded vertex approximation.
- [x] Select classic mesh LODs from estimated projected object size and discard geometry completions from an obsolete LOD or scene generation.
- [x] Add an opt-in loopback diagnostics server: status, scene/world summaries, event polling, PNG framebuffer capture, synthetic pointer/key-like input, teleport/turn, and walk/stop actions. It is disabled unless `LIBFOPSLOP_DIAGNOSTICS`, a port, or a log path is set; ordinary clients never start it.
- [x] Render animated avatars in a separate overlay vertex buffer so animation frames do not rebuild the region's static mesh. The same-scene frame rate went from 8 FPS with full rebuilds to 26 FPS with the overlay.
- [x] Fix LayerData patch coordinates by reading the viewer's 10-bit patch ID as an 8-bit low chunk followed by a 2-bit high chunk (`LLBitPack` packs fields in little-endian byte-sized pieces, not as one contiguous MSB-first field). The old read produced patch coordinates outside 0..15 and broke terrain placement; a regression test covers ID `(10 << 5) | 9` decoding to patch (10, 9).
- [x] Fix the terrain IDCT normalization. The decompressor applied the viewer's `2/size` scale on both separable passes; `patch_idct.cpp` applies it once. The extra factor flattened every patch by 8× at 16×16 and 16× at 32×32, so hills were almost absent. A reference-IDCT test now checks a DC coefficient plus five coefficient positions against the viewer's de-copy/zigzag order. Live Sandbox Island heights changed from 24.9–31.1 m to 14.3–61.4 m, and distant hills became visible.
- [x] Read word-sized DCT coefficient magnitudes with LLBitPack's byte order. `LLBitPack::bitUnpack` fills the low byte first, so a 10-bit magnitude is `low8 | (high2 << 8)`; the decoder assembled the bits contiguously, which swaps bytes above eight bits. Regions whose quantizer used a word size above 8 decoded garbage coefficients: Bonifacio produced heights from -981 m to +1209 m, giant terrain spikes, and a view that was almost entirely water. After the fix Bonifacio decodes -2.3 m to 69.7 m with a coherent landscape. `LayerDataReadsWordSizedCoefficientsAsLittleEndianByteChunks` covers a ten-bit magnitude.
- [x] Treat the flexible path curve type (`0x80`, `LL_PCODE_PATH_FLEXIBLE`) as `LLDynamicPath`'s initial straight line instead of a circular sweep. Flexi skirts and flexi hair strands were being revolved around a circle, producing the balloon skirt and spiralled hair. Live Bonifacio/Sandbox captures after the fix show the polka overskirt draped over the sari and the ponytail hanging down the back. `FlexiblePathCurveIsAnOpenLineBeforeSimulation` compares the 0x80 and 0x10 meshes.
- [x] Load the region's four terrain detail textures. The handshake texture fetches were tied to a scene generation captured during region entry and were discarded when the scene cleared, leaving every terrain texture unloaded and the checker fallback in use. Texture application is now generationless and the world timer retries any terrain texture missing from the scene cache. Live Sandbox Island reported 4/4 terrain textures loaded and the scene texture count rose from 34 to 98; mesh and attachment textures benefit from the same fix.
- [x] Match terrain surface shading to the viewer: neutral vertex colour (no green tint), the default 12 m `RenderTerrainScale` for detail UVs, render-stride terrain normals, and the viewer's four-slot composition scale with low-frequency value noise plus two turbulence octaves instead of hard texture bands. The diagnostics `water` action can hide the water plane while inspecting terrain.
- [x] Match `LLProfile::genNGon` for the legacy profile shapes. Square profiles now use the viewer's √2/2 corner radius, so prims fill their one-metre cross-section instead of rendering at 71% size; triangles use the viewer's 0°/120°/240° orientation for all three triangle curve types; the half-circle profile runs from (-0.5, 0) through (0, -0.5) to (0.5, 0), which restores sphere volume; and path texture coordinates use the actual path parameter rather than a normalized index. A bounding-extent regression test covers sphere, square, and triangle profiles.
- [x] Rebuild sculpt/volume geometry from the prim path and profile the way `LLVolume` does: official sculpt topology sampling, invert/mirror handling, mesh resolution derived from sculpt detail, continuous path/profile texture coordinates with the viewer's flat-profile repeats (including sculpted square and triangular profiles), and smooth vertex normals. Primitive sides now map their textures continuously instead of repeating each quad.
- [x] Cross-check the classic mesh asset decoder against `LLVolume::unpackVolumeFacesInternal`, including the deprecated `<? LLSD/Binary ?>` header form; a regression fixture covers that legacy header.
- [x] Apply classic mesh sculpt flag bits the way `LLVolume` does: mirror (0x80) reflects local X positions and normals, invert (0x40) flips normals, and each flag reverses triangle winding so setting both cancels the winding reversal. A regression test covers plain, mirrored, inverted, and combined meshes.

## Scene and avatar parity still open

- [x] Decode static GLTF material assignments, `COLOR_0` vertex colors, UUID-based base-color/normal/metallic-roughness/emissive textures, alpha and double-sided settings, per-map texture transforms, and `KHR_materials_unlit`; use the bounded scene texture cache and GPU upload path.
- [x] Decode indexed and unindexed GLTF triangle strips and fans, retaining winding and per-vertex attributes. Like the viewer, unroll faces with no authored normals for flat shading, including when animating; use the default GLTF material for unassigned primitives rather than the first authored material. Point and line primitives remain unsupported.
- [x] Render low-poly humanoid avatar proxies; retain self/peer AvatarAppearance texture entries and visual parameters, route baked head/upper/lower textures to proxy parts.
- [x] Decode viewer-ordered Height, Thickness, Shoulders, Hip Width/Length, Torso Length, Leg/Arm/Neck Length, Neck Thickness, Head Size/Length, Hand Size, Foot Size and Belly Size weights and apply them to proxy proportions.
- [x] Render attachments as worn through the avatar parent local ID; a regression test covers the composed avatar/attachment transform.
- [x] Implement true skinned avatar meshes, morph targets, skeleton transforms, and animation playback using the viewer's `avatar_skeleton.xml`, `avatar_lad.xml`, and `avatar_*.llm` resources. The LGPL 2.1 assets and provenance notice live under `LibFopSLop.Avalonia/Character/Assets/`; `SecondLifeAvatarGeometryBuilder` decodes visual parameters and driver curves, applies morphs and skeletal distortions, and skins the head/upper/lower/eyes/hair/skirt parts. `.anm` downloads are decoded, sampled, priority-blended, and applied to the overlay at 20 Hz; live walking kept ~27 FPS in the dense spawn view and moved the avatar 8 m in three seconds.
- [x] Request and retain the appearance service's baked head, upper, lower, eyes, hair, and skirt textures. Bakes are downsampled to at most 512 pixels and kept through region crossings; sentinel default/invisible textures are never rendered.
- [x] Derive locomotion animations locally from region position updates, because simulators do not broadcast other avatars' walk/run built-ins. The viewer measures observed horizontal speed, requests the built-in walk (`6ed24bd8-91aa-4b12-ccc7-c97c857ab4e0`) or run (`05ddbff8-aaa9-92a1-2b74-8fe77a29b445`) animation, and falls back to stand after 0.7 seconds without movement. Teleport-sized jumps are ignored.
- [x] Follow animated skeleton joints for worn attachments. The renderer decodes each object's attachment state, parses the viewer's `avatar_lad.xml` attachment points, composes the attachment-point/joint/object transform, adds attachment geometry to the animated avatar overlay, and keeps shadow/probe rendering and picking on the same buffer. Overlay batches are merged by material (except blended faces, which remain per object), and a diagnostics `attachmentBones` action toggles pose-following for A/B captures. HUD points without a skeleton joint fall back to the avatar root.
- [x] Treat `.anm` position keys as the joint's absolute parent-relative position, replacing the rest position, matching `llkeyframemotion.cpp`. The earlier additive interpretation left animated joints displaced by their rest offsets (sunk bodies and displaced attachments); live walking after the fix kept an upright, correctly jointed avatar.
- [x] Apply loaded texture alpha to animated avatar bodies and worn attachments in the overlay. Live baked head/upper/lower textures reported `hasAlpha: true`; the overlay previously used the opaque face material directly, while only the static mesh resolved texture alpha. The overlay now promotes opaque materials with alpha textures to blended rendering.
- [x] Compose the self avatar's wearable layers client-side from the Current Outfit Folder and run soft-body/soft-skirt physics. `SecondLifeWearableCompositor` ports `LLTexLayer`'s color/alpha compositing (global colors, param colors, alpha params, static color and mask TGA layers, visibility masks, `IMG_INVISIBLE` hiding), publishes six 512-pixel region textures, and routes them to the self avatar's baked faces without touching peers. The physics port registers all six `LLPhysicsMotion` motions, tracks avatar-space joint motion, drives parameters 1200–1207 (including the skirt morph 1203), clamps driven weights to their declared ranges, and runs on the 20 Hz animation tick. Live 2026-12-07: the classic Girl Next Door avatar wore a Library "Female Bollywood Sari Skirt" added through `WearLibraryItemAsync`; composition produced head/upper/lower/eyes/hair/skirt regions and the skirt face used the composed texture. With the worn physics item's Max Effect = 3, walking 14.9 m moved every driven parameter (clamped maximum 3.0) and the skirt mesh's Z span changed by 1.29 m.
- [x] Bakes-on-Mesh texture substitution. Worn meshes that use the viewer's `IMG_USE_BAKED_HEAD/UPPER/LOWER/EYES/SKIRT/HAIR` sentinels (`indra_constants.cpp:80-90`) now resolve each sentinel to the owning avatar's baked or client-composed face in the avatar overlay, matching `LLViewerObject::getBakedTextureForMagicId`; sentinel ids are no longer downloaded as placeholder assets. A regression test covers the upper-body sentinel.
- [x] Fix classic-mesh skinning for full mesh bodies. The skin block's `alt_inverse_bind_matrix` translations are the bind-pose joint positions, so `WorldMeshSkinPalette` poses a bind skeleton from them instead of treating them as offsets; `pelvis_offset` shifts the avatar root, `lock_scale_if_joint_position` keeps the bind scale, bind-shape normals use the inverse-transpose, and the palette is capped at the viewer's 110 joints with joint indices clamped. The Senra body's spiral had the same root cause; live mesh-body verification resolved 2026-12-08 (mesh assets load and skin palettes fit the worn Zoe suit; `PARAMS_MESH` 0x60 and the ExtraData-clearing finding are recorded in the round memory).
- [x] Follow the whole worn linkset, not just attachment roots. Rigid child prims are placed by the composed attachment transforms and skinned child prims use the same avatar-local palette; the static mesh builder skips the entire worn subtree so children cannot stay at their stale region transform. Regression tests cover rigid and skinned children.
- [x] Match `LLVolume` face geometry more closely: per-face material slot ordering (begin cap, four box sides or one swept side, inner face, end cap, profile cuts), cap UVs derived from the profile points with the bottom cap mirroring v, profile-cut UVs that use s = 0/1 across the cut and the path's texture T as v, shared per-face side normals with the viewer's doubled quad-diagonal contribution and T/S seam wrapping, the half-circle profile treated as open (it uses angular scale 0.5), and degenerate cap/cut quads skipped. Regression tests cover face slots, cap and cut UVs, outward side normals and winding.
- [x] Stitch sculpt side normals the way `LLVolumeFace::createSide` does: double the triangle contribution at the shared quad corner, average the normal across sphere poles, wrap normals across the S seam for sphere/torus/cylinder sculpts, and wrap T for tori.
- [x] Decode texture-entry rotation as a signed 16-bit fraction of a full turn. `llprimitive.cpp` packs `rotation / 2π` with `TEXTURE_ROTATION_PACK_FACTOR` 0x8000 and unpacks with the same factor; the renderer previously divided by 32767 and multiplied by π, halving every rotated prim texture. A regression test covers a quarter turn and the wrap value.
- [x] Decode and animate prim texture animations. The 16-byte `TextureAnim` block is parsed from full `ObjectUpdate` rows into `WorldObjectSnapshot.TextureAnimation` (compressed and terse updates preserve it; an empty full block clears it). `WorldTextureAnimation` ports `LLViewerTextureAnim::animateTextures`' loop, reverse, ping-pong, smooth, rotate and scale modes, and the renderer applies the per-frame legacy texture transform only to the selected face(s). The offline fixture's foreground box animates a 4x4 tile grid; captures three seconds apart changed 22,647 of 465,972 sampled pixels with the tiles visibly shifted. A core test covers the full-update set, compressed preserve and full-update clear paths.
- [x] Match the legacy texture transform's pivot and direction. `LLVOVolume::animateTextures` builds `translate(-0.5) * rotate(-rot about Z) * scale * translate(offset + 0.5)`, so texture entries scale and rotate about the texture centre and positive rotation is clockwise. The shader previously scaled/rotated around the UV origin with the opposite direction; `GetShaderTextureTransform` now converts legacy transforms and leaves KHR_texture_transform maps origin-pivoted. Regression tests cover scale-only and quarter-turn cases.
- [x] Blend animation joint states by weight and priority. `SecondLifeAnimation.GetBlendWeight` applies the viewer's cubic ease-in and one-shot ease-out (`LLMotionController::updateMotionsByType`), and `Blend` folds states from highest priority down with `LLJointStateBlender`'s weight-sum rule, so a fading gesture blends over the stand pose instead of snapping. Regression tests cover the ease curves and a half-weight gesture.
- [x] Decode and apply static GLTF skins (joints, inverse bind matrices, JOINTS_0/WEIGHTS_0) so rigged attachments render in their authored bind pose. Avatar bodies are skinned to the imported skeleton, and classic mesh skin blocks are now driven by the animated pose; a GLTF attachment's own internal skin still renders in its authored bind pose.
- [x] Decode the `AvatarAppearance` VisualParam list in the viewer's wire order. `LLCharacter::addVisualParam` keys a `std::map` by parameter id, so `parseAppearanceMessage` consumes one byte per group-0/3 parameter in ascending id order; the library's transmitted list is the same projection and a live 2026-12-07 message carried 253 rows, matching the definition count. The earlier suspicion that byte order should follow XML creation order was wrong, but the count check made the diagnosis conclusive.
- [x] Use the worn wearables' saved parameters as authoritative for the self avatar, as `LLWearable::writeToAvatar` does. The self wearable service returns every worn item's raw parameters (including texture-less hair/skirt items) and the geometry builder merges them over the appearance bytes before running drivers, so driven hair, skirt and body parameters recalculate from local outfit values.
- [x] Wear the Current Outfit Folder's object links at login. `LLAppearanceMgr::wearItemsOnAvatar` rezzes each COF object (`llappearancemgr.cpp:1569-1578`); the outfit initialization now sends `RezMultipleAttachmentsFromInv` for them with attachment point 0 and duplicate suppression. Live 2026-12-07: the ponytail hair, polka flexi skirt and both wedge shoes attached at points 2, 10, 7 and 8, which was the actual cause of the missing hair and shoes.
- [x] Compose attachment linkset transforms without inheriting the root prim's scale. SL linksets apply each prim's own scale and compose only rotation/translation down the chain; the hair root's 0.02 scale had been shrinking every linked strand to 2–3 cm. After the fix the ponytail spans about 0.4 × 0.8 m and the flexi skirt panels about 0.9 m. Regression tests cover rigid and skinned child prims.
- [x] Simulate flexible prims with the viewer's per-section `LLFlexibleObject` model. `WorldFlexibleSimulator` keeps per-object section chains (`1 << SimulateLod` sections), steps them at 1/30 s with the viewer's tension, air friction, gravity, wind and user-force terms, and remaps the chain to the render resolution as the prim path. Wind comes from the region's `LayerData` wind layer (`LLWind::decompress`/`getVelocity`, including the 2x scale hack) via `RegionWindReceivedEvent`. Static flexi prims rebuild at 5 Hz and worn ones with the 20 Hz avatar overlay.
- [x] Decode and sample GLTF occlusion maps with per-map transforms and strength, applying occlusion to ambient lighting.
- [x] Decode and render UV0–UV3 with independent per-texture-channel selection and KHR_texture_transform overrides.
- [x] Apply a lightweight Cook–Torrance/GGX direct-light model to GLTF metallic-roughness materials, using the current camera and bounded ambient occlusion.
- [x] Approximate environment lighting with a procedural sky/ground gradient used for ambient and Fresnel-weighted specular reflections.
- [x] Decode reflection-probe objects into the scene and apply the four nearest probes' ambiance with clip-distance falloff to ambient and specular environment lighting.
- [x] Capture 64×64 cubemaps from the two nearest reflection probes with a shared depth attachment, sample both for environment ambient/specular lighting with influence-weighted blending, and recapture dynamic probes every two seconds. The fixture reported **probe cubemaps x2** at 30 FPS.
- [x] Apply oriented box volumes to the two nearest reflection probes, using the probe object's scale and rotation instead of a clip-distance sphere.
- [x] Implement mirror probe volumes and planar reflections. The nearest mirror-flagged probe defines a reflection plane; a reflected camera renders a 512² planar target, and fragments inside the probe volume sample it projectively and blend it into environment specular by material roughness. The mirror probe's own volume is skipped during its reflection pass so it cannot occlude its own reflection. Probes beyond the two nearest still contribute only sphere-based ambiance. Only one mirror probe is active at a time, matching the viewer's singular nearest-hero path.
- [x] Decode `LightImage` projector parameters and render the two nearest as spot cones pointing along the object's local -Z axis, using fov, focus and ambiance plus the scripted light colour/radius/falloff.
- [x] Project the resident `LightImage` texture through the spot cone with a per-light projector matrix and fall back to an untextured cone when the texture has not loaded.
- [x] Add a directional-light shadow map: a 1024² depth texture is captured from the sun direction and sampled with a 9-tap PCF filter on direct lighting. The fixture reports **shadow map** at 32 FPS.
- [x] Add two 512² spot/projector shadow faces packed into the bottom half of a shared 1024² shadow atlas, using each light's projector view-projection and a 9-tap PCF filter on the spot contribution. The fixture reported **spot shadows x2** at 31 FPS. **`shadowUtil.glsl` parity 2026-12-11:** spot shadow sampling now applies the official normal offset (`pos += norm * 0.04`, `RenderSpotShadowOffset` default in `settings.xml`), with a `spotShadows` diagnostics toggle (also `renderer.shadowsEnabled`) for A/B captures. A ground-facing fixture view shows mean 8.868 / 296,669 pixels >12 / max 239 when spot shadows are toggled; the default view is unaffected because the fixture's spot cones do not reach its visible surfaces.
- [x] Split directional sunlight into two 1024² cascades (near/far) with a distance-based shader selection. The fixture reported **shadow cascades x2**. **`shadowUtil.glsl` parity 2026-12-11:** the fragment lookup now offsets the shadow position along the sun direction by `(1 - N·L) * 0.02`, matching the official `sampleDirectionalShadow` slope-scaled offset (`shadowUtil.glsl:105-109`, `RenderShadowOffset` default 0.01 × 2) instead of relying only on a constant depth bias, and the two cascades are blended across a ±15% transition band around `uShadowSplit` (the official samples up to four cascades with weighted transitions), so a hard resolution seam cannot appear at the split. The fixture still shows a clear directional-shadow A/B (mean 2.145, 69,394 pixels >12, max 80), `shadowDrawStats` reports 8 batches / 1,016 triangles / 1 blend + 1 invisiprim skipped, and all five render-regression views remain byte-identical across runs.
- [x] Add point-light shadow cubes. The nearest point light renders six 256² faces into the top half of the shared shadow atlas, while the two spot faces occupy the bottom half; the shader selects a cube face from the light-to-fragment direction and applies 9-tap PCF to light 0. The fixture reported **point shadow** at 31–32 FPS. A diagnostics `pointShadows` action can disable it for A/B captures.
- [x] Refactor the sampler budget instead of splitting the pipeline: the two directional cascades now render into one 2048×1024 depth atlas sampled through a single `uShadowMapAtlas` sampler. That freed one texture unit, which now carries the planar mirror texture; the point-light shadow reuses the spot shadow atlas. The fragment shader is still exactly at 16 samplers.
- [x] Render particle beams as stretched source-to-target quads, and orient follow-velocity particles along their screen-space motion.
- [x] Link ribbon particles using the viewer's per-emitter parent chain (`LLViewerPartSourceScript::mLastPart` / `LLVOPartGroup::getGeometry`). Each segment now joins the particle to its next emitted particle or emitter anchor, uses each endpoint's own axis and half-width, and interpolates endpoint colour/glow rather than drawing a velocity-oriented billboard. Broken links are patched when particles expire.
- [x] Animate flexible prims continuously: meshes containing flexible prims rebuild at 5 Hz with a time-driven wind/gravity bend, while static scenes keep their existing on-demand rebuild policy. The fixture's flexible prim reported ~8 uploads/s at 31 FPS while idle.
- [x] Correct the color pipeline: decode base, emissive, mirror, and environment textures from sRGB, evaluate ambient/direct/local lighting and fog in linear space, and encode the final color back to sRGB. Directional sun, water reflection, and the world-space sky now agree on the same sun direction.
- [x] Add atmosphere and surface detail: world-space procedural sky with a sun disc, glow, and FBM clouds; distance fog; animated multi-directional water ripples with Fresnel reflection and a sun glint; and mipmaps for uploaded power-of-two textures.
- [x] Render through an offscreen scene target and an FXAA post-process before presenting, and report **FXAA** in the renderer status once the target is active.
- [x] Add a half-resolution bright-pass and separable Gaussian blur bloom pass, composited into the FXAA shader. The status line reports **bloom**, and a diagnostics `bloom` action toggles it for A/B captures.
- [x] Raise probe cubemaps from 64² to 128² and draw animated avatar batches into both environment probes and the directional/spot/point shadow passes so avatars ground correctly.
- [x] Add a PBR fixture object with generated base, normal, metallic-roughness, emissive, and occlusion textures to exercise the GLTF material path offline.
- [x] Fix self appearance application when the event arrives before the view model has copied `SelfId`: fall back to the client's agent id, record self appearance/outfit diagnostics, and retain appearance caches across region entry instead of clearing them so re-observed avatars do not fall back to untextured proxies. In the live smoke account the classic body is intentionally hidden by sentinel textures and a red-tinted mesh avatar attachment renders instead; the diagnostics now distinguish this from a missing appearance.
- [x] Add nearby-object face materials/texture-loaded state to `/world`, which confirmed the self mesh attachment's red face tint and loaded white texture were authored content rather than a missing-texture renderer bug.
- [x] Decode classic mesh skin data (`Weights`, `JointNames`, and the skin block) and drive it from the avatar's animated pose. `SecondLifeAssetMeshDecoder` reads the asset's zlib-compressed skin block into `WorldObjectMesh.Skin` (joint names, inverse bind matrices, bind-shape matrix) and decodes the per-vertex `Weights` byte stream into four influences per vertex. The view model builds `inverseBind * posedWorld` palettes per attachment, the scene stores them without advancing the static revision, and the avatar overlay applies the normalized weighted skin matrix in avatar space while ignoring the attachment model matrix, matching the viewer's rigged-mesh path. Offline tests cover skin-block decode, weight decode, and palette-driven placement. Live deformation remains unverified: a Sandbox Island scan found 48 attachments but no classic type-5 rigged mesh, and the library has no mesh uploader.
- [x] Render neighbouring-region terrain. LayerData from child circuits is now published with its source region handle, and `WorldTerrainCoordinates` offsets those patch coordinates into the current region's scene space using the handles' global metre halves. Adjacent patches stitch through the existing neighbour checks. Live 2026-12-07 at Sandbox Island/250/128: one "Sandbox Island Extension" neighbour connected, sent 47 LayerData messages, and the scene grew from 256 to 512 patches with Y range -16..15 while the camera remained in Sandbox Island; the neighbour ground rendered continuously.
- [x] Render PBR terrain materials. Each handshake detail asset is fetched as both a texture and a GLTF material, and the region's `ModifyRegion` overrides (`ObjectsClient.GetTerrainMaterialOverridesAsync`) are applied per swatch. As in `LLTerrainMaterials::getMaterialType`, any loaded detail texture keeps legacy texture terrain; otherwise the swatches render with the `pbrterrain` shader math: the 0.1 ramp-mix threshold, three-plane triplanar sampling with blend factor 8 and the 0.01 threshold, the viewer's per-plane UV orientation, `terrain_texture_transform` with `RenderTerrainPBRScale` (8 m), base-colour/ORM/emissive factors, flat-normal and white fallbacks, and the MASK minimum-alpha discard. Because the world shader is already at the 16-sampler limit, the four swatches of each channel are packed into 2x2 atlases with independent per-cell mip chains. Explicit-LOD profiles sample with a mip-scaled half-texel inset; legacy profiles now use the same inset while relying on implicit LOD. Tangent frames come from screen-space derivatives per plane rather than the viewer's normal-swizzle hack. The paint map is a local bake of the viewer's height/noise weights (`LLTerrainPaintMap::bakeHeightNoiseIntoPBRPaintMapRGB`), not a region asset/capability; custom local painted weights cannot be retrieved from the simulator.
- [x] Play GLTF animations. `WorldGltfAnimation` samples the first animation of a GLTF asset on the shared render clock, wrapping time like `LL::GLTF::Animation::apply`, and re-poses node and skinned vertices. Static objects rebuild at 5 Hz and worn ones with the avatar overlay. STEP and CUBICSPLINE interpolation follow the glTF spec, which goes beyond the viewer's linear-only sampling.
- [x] Arbitrate mesh joint overrides avatar-wide. `SecondLifeJointOverrides` collects position overrides above the 0.1 mm threshold from every rigged attachment with alternate bind matrices, picks the largest mesh UUID per joint as `LLJoint::findActiveOverride` does, locks scale for overridden joints, and applies the winning pelvis offset. The skeleton pose, attachment points and skin palettes all use the same overridden pose.
- [x] Legacy `LLMaterial` glossiness and environment intensity. `ApplyLegacyMaterial` now maps the material fields
  the way the official viewer does: specular color RGB from the material color, glossiness from
  `SpecularExponent / 255` (the official `specular_color.a` uniform, `llvovolume.cpp:5578-5581`), and
  environment intensity from `EnvironmentIntensity / 255` as a separate value (`llvovolume.cpp:5583`) instead of
  summing both into `SpecularStrength`. The shader multiplies glossiness by the normal map's alpha
  (`materialF.glsl:223-227`), evaluates the official Blinn-Phong specular LUT analytically instead of sampling a
  1,024×256 texture (`pipeline.cpp:1464-1486`: `n = glossiness³·368`,
  `pow(N·H, n)·(n+2)(n+4)/(8π(2^(-n/2)+n))`), applies the `min(N·L·6,1)·shadow·Fresnel·LUT·G/(N·H·N·L)` highlight in
  place of the GGX specular term, and scales the environment reflection by `environmentIntensity × specularMap.a`
  (`materialF.glsl:306,367-402`). Specular map RGB is still applied per channel. `materialChannels` isolates each
  channel; a forced-daylight A/B with the normal channel disabled changed **15,416 pixels in the avatar region**
  (mean 7.44/765, max 261) and the specular-channel A/B changed **13,799 pixels** (mean 6.31, max 241), confirming
  both live legacy maps. `/materials?feature=specular` finds the avatar's 6 legacy-material mesh objects with 270
  specular-mapped faces (also normal-mapped, white specular color, glossiness 0.2) and now reports
  `specularGlossiness`/`environmentIntensity` separately. `WorldMaterialLegacySpecularTests` covers the mapping;
  528 Avalonia tests pass.
- [x] Screen-space water refraction. Water was shaded as `mix(uWaterColor, sampleEnvironment(reflect(...)))`
  with the EEP normal maps, Fresnel and a sun glint, but never sampled the rendered opaque scene. The renderer now
  copies the opaque scene colour to a half-resolution refraction target after the opaque batches and before the
  transparent pass (`glBlitFramebuffer`, ~0.1–0.6 ms at 824×565 on the Iris Xe, only when a water batch is visible),
  binds it to the occlusion sampler unit for water batches (water has no occlusion map, so the 16-sampler budget is
  unchanged), and samples it at `gl_FragCoord * texelSize + normal.xz * 6 * scale_above / sqrt(distance)` — the official
  `waterF.glsl:244-280` distortion. The water track's `scale_above` is parsed (default 0.0299) and the surface
  outputs alpha 1 while refracting so the seabed is not blended twice. The refracted seabed carries the official
  water fog (see below) rather than the earlier authored-colour approximation. `waterRefraction` input action and
  `meshBuilds.waterRefraction` diagnostics provide an on/off A/B (fixture: mean 24.7 diff, 864,657 pixels changed;
  live Sandbox Island over open water: mean 2.96, 154,648 pixels changed, copy 0.19 ms, render 1.5–2.5 ms and frames
  ~16.6 ms, so pacing is unaffected).
  **Official water fog (2026-12-11):** every submerged fragment, viewed from above or below, is now fogged by
  `waterFogF.glsl` `getWaterFogViewNoClip`: the eye ray's path from the water-plane intersection to the fragment
  gives `F=0.98`, `t1 = -kd·F^(ks·e0)`, `t2 = kd + ks·es`, `t3 = F^(t2·l) - 1`,
  `L = pow(min(t1/t2·t3, 1), 1/1.7)` and `D = 0.98^(l·kd)`, so the colour becomes
  `color·D + linear(water_fog_color)·L` (waterFogF.glsl:40-74). The shader derives the official camera-relative
  plane from a world-space `uWaterPlane`, `uWaterFogKS = 1/max(light elevation, 0.3)` (`llsettingsvo.cpp:1123`), and
  the fog density uses `LLSettingsWater::getModifiedWaterFogDensity`: `pow(density, underwater_fog_mod)` while the
  eye is under water (mod clamped 0–10, negative-density guard, `llsettingswater.cpp:378-401`); the water track's
  `underwater_fog_mod` (default 0.25) and the official `water_fog_density` default (2.0) are parsed, the raw
  `water_fog_color` is used instead of the daylight-scaled surface tint, and the water surface (render mode 2) and
  HUD are excluded. The refraction copy now contains fogged seabed, so the surface no longer mixes 35% authored
  water colour over it (`waterF.glsl` takes the copied colour directly). `waterFog` input action
  (`meshBuilds.waterRefraction.fogEnabled`) A/Bs it: frozen fixture water view changed by mean 7.19,
  491,111 pixels >12, max 143, with the seabed fading into the authored water colour; live Sandbox Island changed
  the visible water band by mean 2.22 / 17,049 pixels (the region has no seabed below its water plane, so the
  fixture is the submerged reference). `GetModifiedWaterFogDensity` and the `underwater_fog_mod` parse are covered
  by tests; 601 Avalonia tests pass.
  **Official water Fresnel (2026-12-11):** the surface's standard Schlick curve (0.02 + 0.98·(1−N·V)⁵) is replaced
  by `waterF.glsl` `calculateFresnelFactors` (lines 162-179): three ripple layers (the two scrolling normal-map
  layers and their 50/50 blend) each contribute `clamp01(dot(eye→fragment, wave)·fresnel_scale + fresnel_offset)`;
  the squared sum is the refraction/reflection mix weight (`df2.x`, capped at 1) and the un-squared wavef term
  (`df2.y`) scales the reflected radiance. `wavef` is the official
  `normalize((wave1 + wave2·0.4 + wave3·0.6)·0.5)` shading normal. The water track's `fresnel_scale`/`fresnel_offset`
  (defaults 0.3999/0.5) are now parsed and uploaded; the legacy Schlick curve remains behind the `waterFresnel`
  diagnostics action (`meshBuilds.waterRefraction.fresnelOfficial`, default on). Frozen fixture A/B at the water
  view: mean 18.82/765, 834,174 pixels >12, max 106 — the official water is visibly softer and less mirror-like at
  grazing angles, matching the official reflection scaling. The five regression views were re-baselined to the
  official look and then matched exactly across consecutive runs; 602 Avalonia tests pass.
  **Underwater surface (2026-12-11):** the water track's `scale_below` (default 0.2) is now parsed, and the
  refraction distortion switches from `scale_above` to `scale_below` while the camera is under the surface, as
  `lldrawpoolwater.cpp:283-290` does. The surface seen from below no longer mixes the environment/planar
  reflection: it shows the wave-distorted refraction copy and then receives the official water fog over the
  distance to the surface, matching `class3/environment/underWaterF.glsl` (`fb = screenTex(distort)` followed by
  `applyWaterFogViewLinearNoClip`). The generic fog branch applies water fog to render-mode-2 fragments only when
  the eye is below the water plane (above water the surface stays excluded). Fixture verification with
  `cameraPose` eye (130,128,19.2) below the water plane (water height 20): the upward view shows the teal water
  volume with the HUD unaffected, the level view shows the underwater terrain with the distorted, fogged surface
  band above it, and a frozen `waterFog` A/B changed 61,064 pixels (mean 4.73, max 26 — short 0.8 m path, so the
  fog is physically light). 605 Avalonia tests pass.
  **Water track blending (2026-12-11):** `TryReadWater` used to take the first water keyframe that had any
  recognized field, so a day cycle with several water keyframes never followed the clock. It now resolves the
  water track at the active day position through `BoundingKeyframes` and blends the bounding frames exactly as
  `LLSettingsWater::blend` (`llsettingswater.cpp:235-266`) does: fog colour, fog density, `underwater_fog_mod`,
  `fresnel_scale`/`fresnel_offset` and `scale_above`/`scale_below` are all lerped, and the dominant keyframe's
  `normal_map` is used (texture ids cannot blend). `ResolveBlendsTheWaterTrackBetweenKeyframes` covers a
  0.25-position blend across two water frames; 606 Avalonia tests pass. The fixture regression is unchanged
  (the fixture has no environment).
  **Fixture determinism fix:** the fixture viewer was reading the developer's saved preferences
  (`worldQualityLevel`, draw distance, ...), so a saved High/4×-anisotropy profile produced different captures
  than default settings (the visible deltas were anisotropic-filtered angled textures). `tools/start-world-fixture.ps1`
  now launches the fixture with `LIBFOPSLOP_WORLD_FIXTURE=1`, a fresh `{}` settings file via
  `LIBFOPSLOP_VIEWER_TEST_SETTINGS`, and the diagnostics port; the baselines are captured under those defaults
  (Balanced, 2× anisotropy) and a restarted fixture session passes all five views (mean ≤ 0.023, no pixels over
  12/765).
  The half-resolution refraction copy's grazing-angle aliasing is filtered (2026-12-11) with a 4-tap cross at the
  copy's texel size (`uWaterScreenTexelSize * 2`): the water branch averages four taps of the refraction copy and
  uses the result for the refracted colour, while the exclusion mask keeps sampling the single distortion
  coordinate. `waterRefractionBlur` A/Bs the filter and `meshBuilds.waterRefraction.refractionBlur` reports it;
  frozen-time fixture A/B changed 747 pixels (mean 0.22, max 41), but the fixture's smooth seabed limits how
  visible the shimmer is — live grazing water is the better reference. The whole-scene planar
  water reflection is implemented (2026-12-11): a 512² RGBA+depth target renders the above-water scene from a
  camera mirrored across the water plane. Geometry below the plane is discarded through a capture-only
  `uWaterClip` uniform in the world shader, water faces are skipped in the capture, and the sky is drawn from
  the mirrored camera. Water fragments sample the target projectively with the reflection camera's
  view-projection (`uWaterReflectionViewProjection`) through the water faces' unused specular sampler unit
  (2), so the 16-sampler budget is unchanged; the sample replaces the environment reflection inside the
  Fresnel mix. Captured in the High/Ultra reflection stage window (mirror + water), disabled
  below quality 2, while the camera is underwater, while it looks away from water, and on frames whose
  predecessor exceeded 20 ms; at most every eighth frame, culled to 96 m with a 2× minimum-pixel radius.
  Diagnostics: `waterReflection` A/B, `waterReflectionDebug`
  shows the raw reflection image on the water surface, and `meshBuilds.waterRefraction` reports
  reflectionEnabled/Supported/Captured/Captures/lastReflectionMs/size. Offline fixture: a red pylon and the
  flexible/green prims show correct inverted reflections in the water; the debug view displays the mirrored
  scene (inverted objects under the reflected horizon). Live cost (Sandbox Island, 99 visible batches,
  quality 2, camera facing water): every-third-frame capture averaged a 1.33 ms mirror stage and raised
  average render CPU 8.66 → 9.83 ms; the capture's own DrawSceneBatches costs 5–9 ms because it re-submits
  the reflected scene and switches render targets (a fixed per-capture flush the 8-batch fixture does not
  show). At the final cadence the mirror stage averaged 0.20–0.70 ms (0.8–9 captures/s under load), and
  reflection-off windows still showed the compositor's bistable 16.7/33.3 ms cadence. **Capture-staleness bug
  found and fixed 2026-12-11:** the slow-frame backoff (`previous frame > 20 ms → skip`) combined with the
  compositor's 30 FPS lock (every frame ~33 ms) could skip the capture indefinitely, leaving the reflection
  texture from an older camera pose — this is what made the render-regression `reflection` view alternate
  between two stable states. The capture now always refreshes when the last capture is 500 ms old (a ≥2 Hz
  floor) and exposes `waterRefraction.reflectionBatches` (batches drawn by the last capture; 0 would mean a
  broken reflection frustum). With the fix, all five regression views match exactly across consecutive runs.
  The same session exposed an unrelated pre-existing cost: a scripted emitter with 2,662 particles measured a 13 ms particle
  stage while the scene stage was 4.5 ms — particle simulator/geometry attribution is the next investigation.
  `WaterShaderSupportsThePlanarReflection` covers the shader wiring; 595 Avalonia tests pass.
- [x] Water shoreline fade. The official `waterF.glsl` samples the scene depth at the refracted coordinate and fades
  the refraction over the last 10 m of water depth. Implemented: the scene target's full-resolution 16-bit depth is
  copied beside the colour (1:1 `glBlitFramebuffer` with `GL_DEPTH_BUFFER_BIT`, ~0.3–0.5 ms; depth blits cannot be
  scaled portably), the water shader reconstructs view distances from `gl_FragCoord.z` and the sampled depth with the
  main projection's near/far (`uCameraNearFar`), scales the distortion by `min(1, fade*10)` and dissolves the surface
  into the raw scene colour at `min(1, fade*60)`, matching `waterF.glsl:258-341`. The depth copy is bound to the normal
  sampler unit for water faces and validated once with `glGetError`; if the blit is unsupported the fade disables and
  refraction keeps working. `waterShoreline` input action and `meshBuilds.waterRefraction.depth*` diagnostics provide
  an A/B (fixture: mean 15.1 diff, 476,845 pixels changed). The per-pixel exclusion mask removes the last known
  discrepancy: a distorted sample can still pull above-water terrain into the surface, and the depth fade reduces
  but does not remove that.
  **Invisiprim exclusion detection and water mask (2026-12-11):** texture-entry faces using the `IMG_INVISIBLE`
  sentinel now decode to `WorldSurfaceMaterial.WaterExclusion` with the sentinel texture id cleared, so they are no
  longer rendered as texture-less white surfaces. The renderer skips them in the main, probe and mirror passes and
  in every shadow caster loop (`shadowDrawStats.skippedInvisible`); picking/selection still sees the geometry.
  `/materials?feature=exclusion` finds live content (Sandbox Island: 6 objects / 60 faces, including the self
  avatar's 32-face body layer).
  The official water-suppression mask is implemented on the refraction copy's otherwise-unused alpha channel:
  after the four opaque passes and before `CopySceneForWaterRefraction`, a mask pass clears the target alpha to 1
  with `glColorMask(a)` and draws only `WaterExclusion` batches double-sided with `uWaterExclusionMaskPass` set, so
  the fragment shader outputs alpha 0 (depth testing still applies, so faces hidden behind other geometry do not
  mask water). The copy carries the mask, and water samples it at the same distorted coordinate as the refraction
  (`waterMask = TEX(uOcclusionTexture, distortionUv).a`) and sets `outputAlpha = waterMask`, so the surface is
  suppressed exactly where an invisiprim covers the screen. The scene target's alpha is restored to 1 right after
  the copy so later blending and the window composite never see masked pixels. The pass is folded into the existing
  copy (no extra sampler: the 16-sampler budget is unchanged) and only runs when a visible exclusion face and water
  are both present. Diagnostics: `waterExclusion` A/B (mask off vs on), `waterExclusionDebug` tints the sampled
  mask magenta/cyan over the water surface, and `meshBuilds.waterRefraction` reports `exclusionEnabled`,
  `exclusionBatchesSeen/Visible`, `exclusionMaskValid`, `exclusionMaskDraws/Triangles` and pass count. An offline
  fixture panel at (134.5, 132.5, 21) straddles the waterline; with the mask on the debug view shows the magenta
  panel silhouette at the distorted sample position and the A/B screenshots show the surface removed inside it.
  `WaterShaderSupportsTheExclusionMask` and `InvisibleTextureFacesBecomeWaterExclusionSurfaces` cover the shader
  wiring and decode; 594 Avalonia tests pass.

## Interactive validation

- [x] On a desktop live session, verify Chat → World → Chat, resizing, and avatar movement while World is selected. The live viewport reported OpenGL ES 3.0, 805,886 triangles, 2,150/3,267 visible batches and 23–26 FPS in Sandbox Island on 2026-12-06.
- [x] Re-verify terrain live on 2026-12-07 after the IDCT and texture fixes. Sandbox Island reported 512 patches with heights from 14.33 to 61.44 m (previously 24.92–31.12), distinct distant hills appeared, all four terrain detail textures loaded, and the scene texture cache reached 98 entries. The terrain composition debug view showed the height band varying across the surface rather than sitting at a clamped value.
- [x] Verify terrain and sculpt rendering live on 2026-12-06. After the patch-ID fix the region reported 256 terrain patches with X/Y ranges 0..15, the camera's sampled ground height was 26.225 m under an avatar at z 26.556, and a capture showed textured ground instead of the previous floating strips. A nearby sculpted ring showed its authored "BAKED" texture after the path/profile UV rewrite.
- [x] Verify the shader-compatibility failure path: an invalid fragment shader produced **3D unavailable** with the compile log while Chat, the map, and both side panels remained usable. After the fix the same context compiled the GLSL ES 3.00 variant.
- [x] Verify live scene loading with the fixture and a real region; the live status reported 10 particle sources and the fixture rendered a 200-particle burst, sky gradient, water plane, local light and checker texture uploads.
- [x] Confirm the left/right panels and chat input/history remain available across tab switches with the live scene loaded.
- [x] Verify left-click selection, right-drag orbit, and wheel zoom through the diagnostics server's synthetic viewport input. On 2026-12-06 a live Sandbox Island session selected an avatar by its true mesh, right-drag changed orbit yaw from 0 to -0.56 and pitch from 0.24 to 0.42, wheel zoom changed camera distance from 3.09 m to 3.99 m, and reset restored all three. The normal selection path now compares static-scene and animated-avatar hit distances instead of preferring the static mesh whenever it intersects.
- [x] Verify baked avatar textures in a live region. The session applied 512×512 head, upper, lower, eyes, hair, and skirt bakes through the login-provided appearance service, and live captures showed textured avatars with visible eyes and hair.
- [x] Verify walking animation transitions in a live region. On 2026-12-06 the `gui-peer-walk` live fixture connected as the second smoke account, walked back and forth beside the GUI session, and the viewer observed speeds of 0.9–2.8 m/s. The walk asset (`6ed24bd8-91aa-4b12-ccc7-c97c857ab4e0`, 0.93 s, 251 rotation keys) was decoded and applied, live captures showed alternating leg/arm poses, and the avatar returned to the stand asset after the peer stopped. Synthetic forward input also moved the viewer's own avatar at spawn (172,154 to 172,160.7). A local-teleport bug found during this check was fixed: a `TeleportStart` preceding `TeleportLocal` left the teleport gate set, suppressing every later `AgentUpdate`; `TeleportLocal` now clears it, a regression test covers the sequence, and live forward input moved the avatar from 40,40 to 44.1,44.1 after a local teleport.
- [x] Verify a simulator-signaled gesture while an avatar is visible. The GUI session was not subscribed to `AvatarAnimationStateEvent` at all, so the main view model's animation-state case was dead code and only locally requested stand/walk played. After adding the subscription, a peer's hello state arrived with stand plus two idle animations, the viewer decoded the hello asset (priority 2, 1.77 s, 4 joints), and a live capture showed the peer's raised arm. The hello state also confirmed that observed animation broadcasts include built-ins and gesture assets.
- [x] Verify a full projected-size mesh LOD sweep in a live region. At Straits of Shermerville on 2026-12-11 the
  self avatar's 11 worn classic meshes were all at `geometryLod 3` at the 3.09 m follow distance; after 14 wheel-out
  notches (distance 24.74 m) `/world.geometryObjects` reported **9 at LOD 0 and 2 at LOD 1**, and 14 notches back in
  restored all 11 to LOD 3. The far capture shows the avatar still correctly placed on the bridge with no LOD
  artifacts. A threshold mapping (3 notches at a time) stayed at LOD 3 through 5.20/8.75/14.71 m and switched to
  0/1 at 24.74 m; two reads 3 s apart at every stop were identical, so the hysteresis band does not flap live. The
  hysteresis and selector tests cover the remaining levels; LOD 2 was not observed on this avatar's small parts.
- [x] Verify controlled GLTF PBR texture views in a live region. Sandbox Island now hosts live PBR content: 3 worn
  attachments / 8 PBR faces on the remote avatars. `materialDebug {"pbr":true}` (new input action) tints PBR faces
  magenta and made the PBR mesh head unmistakable (345 sampled magenta pixels in a close capture);
  `/materials?feature=pbr` reports the face's base colour, metallic/roughness and base-colour/metallic-roughness/
  emissive/occlusion texture ids; `/material?id=` (new endpoint) returns the raw GLTF asset. The check exposed and
  fixed a classification bug: `uPbrFactors.z` was set only when a metallic-roughness texture existed, so
  textureless PBR materials fell into non-PBR branches; it now follows the material identity
  (`PbrMaterialId != Empty || PbrMetallicRoughnessTextureId != Empty`), and the fixture's PBR box is now found by
  `/materials` too. The live head's material is genuinely authored as
  `{"asset":{"version":"2.0"},"materials":[{"pbrMetallicRoughness":{"roughnessFactor":0.65}}]}` — no textures,
  default white base colour, default metallic 1 — so the gray metallic head is authored content, not a PBR
  parser/loader failure. The follow-up investigation below confirms the official viewer does not replace it with a
  BoM bake either. Offline fixture PBR tint and live `/material` fetch verified; 536 Avalonia tests passed at the time.
- [x] Bakes-on-Mesh on PBR-material mesh faces, investigated 2026-12-11. The official viewer has no automatic
  "textureless material uses the bake" path: `getBakedTextureForMagicId` is only consulted when a texture slot
  itself holds a bake sentinel, and `LLViewerObject::updateTEMaterialTextures` (`llviewerobject.cpp:5453-5500`)
  applies it to the base-color, normal, metallic-roughness and emissive PBR slots. `refreshBakeTexture`
  (`llviewerobject.cpp:5505-5537`) re-resolves those four slots when a bake updates. Live Sandbox Island evidence
  settled the open head question: Peheroes' mesh head (`localId 606302315`, material `2a553be3-…`) has
  `materialOverride: null`, no bake sentinel in any of its 45 TextureEntry faces or composed material slots, and
  renders its authored `{"metallic":1,"roughness":0.65}` textureless material — the gray head is authored content,
  not a missing BoM substitution. The same session showed real BoM wear resolving normally: celestia's four
  head-point attachments carry `BakedHead` and render a skinned face, and both avatars' upper/lower body linksets
  carry `BakedUpper`/`BakedLower`. Our overlay now also resolves sentinels in the normal, metallic-roughness and
  emissive slots (previously base color only), matching the official four-slot behavior; a new overlay test pins
  per-slot resolution (556 Avalonia tests pass). New debugging surface: `/avatars?worn=1` lists each avatar's worn
  objects and composed face slots, and `/object` reports the parsed glTF material override plus composed
  `faceMaterials`, so the next BoM/material question can be answered without a client rebuild.
- [x] Verify the quality pass live in Sandbox Island on 2026-12-06: the status line reported **FXAA**, the water showed animated ripples with sky reflection and fog, and the open-water view ran at ~38 FPS with 400,538 triangles. In the dense avatar area all 894 batches were visible and the rate fell to ~12 FPS. A live self-appearance event was keyed to the real avatar id, and `/world` showed the self mesh attachment's 45 red-tinted faces with their white texture loaded; the classic body remained empty because the outfit uses sentinel textures, so this is authored content rather than missing geometry.
- [x] Verify baked avatar alpha live on 2026-12-06. The loaded head, upper, and lower baked textures for a nearby avatar all reported `hasAlpha: true`; after the overlay alpha fix, the peer avatar rendered solidly in a close capture while a second avatar remained visible behind it. A new overlay test covers promoting an opaque avatar face to blend when its texture has alpha, and another verifies that an opaque material without alpha stays opaque.
- [x] Verify attachment joint following live on 2026-12-06. The self avatar's four worn items resolved to their neck, left-hand, left-ear, and chest points and moved with the avatar while walking; a peer fixture in Sandbox Island showed an upright body and a raised arm during the hello gesture, then walked across the view. Before batch merging, the attachment overlay produced 1,685 visible batches and dropped a dense view to 7 FPS; merging overlay batches by material reduced the same spawn view to 82–103 visible batches at 33–38 FPS.
- [x] Verify bloom live on 2026-12-06: the status line reported **bloom**, an on/off A/B pair differed by a mean 1.66/255 luma (108,510 of 492,340 sampled pixels differed by more than 2), and the view ran at ~41 FPS with the effect enabled. The captures were one second apart, so animated water and clouds contribute to the difference.
- [x] Verify the mirror and point-light shadow output in the offline fixture. The fixture reported **mirror map** and **point shadow**; a mirrored box and sky were visible in the mirror plate, and an on/off point-shadow A/B capture differed by about 3,948 sampled pixels against a ~1,009-pixel animation baseline. The live region loaded at ~20 FPS with point shadows and ~23 FPS without.
- [x] Confirm an incoming chat message is received while World is selected. On 2026-12-06 the GUI selected the World tab, a second smoke client sent `GUI live smoke shout <nonce>` as a nearby shout, and switching back to Chat showed that exact line in the transcript. No message was dropped while the OpenGL viewport was active.
- [ ] Verify the 3D-unavailable path on an unsupported or unavailable OpenGL host beyond the deliberate shader-failure test. **Blocked on access to an unsupported host;** the deliberate shader-failure path already exercises the UI fallback.
- [ ] Record results across additional desktop GPU vendors; Android, iOS, and WebAssembly rendering are not validated or claimed supported. **Blocked on additional hardware.**
- [x] Mouselook pointer, script clicks and the head-relative eye (2026-12-12). The cursor is captured and
  hidden; the physical pointer now recenters on every look sample through Win32 `GetCursorPos`/
  `ClientToScreen`/`SetCursorPos`, so turning no longer stalls at a screen edge. Avalonia has no raw-input
  or warp API, so the equivalent of the official raw WM_INPUT deltas (`LLWindowWin32::gatherInput`) is a
  screen-space delta read from the cursor itself; the warp event then reads as exactly a zero delta. The
  path is Windows-only and falls back to logical pointer deltas elsewhere. A script that took the left
  mouse button (`LLAgent::leftButtonGrabbed`, including passed-on grabs) now receives the click as the
  one-update `AGENT_CONTROL_ML_LBUTTON_DOWN/UP` (mouselook) or `AGENT_CONTROL_LBUTTON_DOWN/UP` control
  instead of a world selection, with the official grab re-check on the up edge; the session tracks the
  grab (new `Scripts.LeftButtonGrabbed`) and `Movement.SetMouseButtonAsync` sends the pulse. The mouselook
  eye height now follows the self avatar's posed head: the renderer measures the rigid head-attachment
  height at 20 Hz, clamps it to the classic 1.65 m ceiling, smooths it like `updateHeadOffset`
  (HEAD_MOVEMENT_AVG_TIME) and publishes it through `WorldCamera.MouselookEyeHeight`; `/camera` reports
  `mouselookEyeHeight`. Tests: AgentUpdate button-pair pulses for both camera modes, the pass-on grab
  rule, the eye-height camera test; 1,188 core + 730 Avalonia tests pass and all five render-regression
  views pass. Live GUI verification (pointer edge, a script grab in-world) still needs a real session.
  (Wheel zoom inside mouselook is a no-op in the official viewer as well: `calcCameraFOVZoomFactor`
  returns 0 there.)
- [x] Receive and render the official ViewerEffect HUD trails (2026-12-12). The simulator broadcasts
  ViewerEffect (Medium 17) rows to nearby viewers; we previously dropped them. The library now parses the
  variable effect blocks (LLHUDObject type ordinals: BEAM 7, POINT 9, SPHERE 11, SPIRAL 12, EDIT 13,
  LOOKAT 14, POINTAT 15, BLOB 18, RESET_SKELETON 19) on both the agent and child-agent circuits, converts
  the 56-byte spiral-family TypeData (source UUID, target UUID, global position) and exposes
  `ViewerEffectReceivedEvent`; `client.Effects.SendPointAsync`/`SendBeamAsync` pack the same rows for
  emission. The viewer simulates LLViewerPartSourceSpiral/Beam: a 40 Hz one-metre helix with `-0.5..+0.5`
  vertical travel and 1 s particle life for the spiral family, and a source-to-target 0.5 s stream for BEAM,
  with source/target UUIDs re-resolved from the scene every frame. Diagnostics: `/effects`,
  `spawnEffect`, `frameLoop.viewerEffect*`. Verified with the `viewer-effects` live feature (two colocated
  bots observed the peer's POINT row at the packed global position and a BEAM with both UUIDs) and in the
  fixture (a 40-particle point helix and a visible source-to-target beam; 1,199 core + 839 Avalonia tests
  pass; six render-regression views unchanged). The look-at deep dive found that this source tree defaults
  `DisableLookAtAnimation` to true (`llhudeffectlookat.cpp`), so head-rotation tracking is intentionally
  not ported.
- [x] Emit the TeleportEnd POINT spiral automatically (2026-12-12). On TeleportFinish the session marks an
  arrival effect pending and, once the destination region's AgentMovementComplete supplies the position,
  sends LL_HUD_EFFECT_POINT (cyan EffectColor, 0.5 s) through the new simulator, matching
  `llviewermessage.cpp:2942`. The departure spiral (`llviewermessage.cpp:2847`) is sent through the old
  circuit at TeleportStart when a remote teleport begins moving, before promotion; the login spiral
  (`llstartup.cpp:1916`) fires on the first region ready of a session. The remote-teleport test asserts
  the login spiral, the departure POINT on the origin simulator, and the arrival POINT on the
  destination circuit at the new region's origin; a live GUI capture received a peer's login spiral
  (`pointEffect ... pos=172,154,28.05`). The official code skips this spiral only for a first-ever
  login (`gAgent.isFirstLogin()`, "because you can't see your avatar then"); the client has no such
  flag and emits it once per session.
- [x] **AGENT_STATE_TYPING is 0x04, not 2 (2026-12-12).** While auditing AgentUpdate against
  `llagent.cpp:107-108`, the typing implementation turned out to write state byte 0x02. The official
  render-state bits are `AGENT_STATE_TYPING = 0x04` and `AGENT_STATE_EDITING = 0x10`; the simulator reads
  only the real bit, so the grid never saw us as typing even though CHAT_TYPE_START/STOP and the typing
  animation worked. `MotionCommand.TypingState` now ORs/clears 0x04 (preserving other bits), and the
  typing test asserts 0x04 plus the ANIM_AGENT_TYPE start/stop AgentAnimation rows that the chat handler
  already sent. The old unchecked-value claim is corrected in the entry above.
- [x] **Mouselook sends the camera basis as AgentUpdate.HeadRotation (2026-12-12).** `LLAgent::getHeadRotation`
  (llagent.cpp:3270) returns the body rotation outside mouselook and the camera look/left/up basis inside
  it (relative to the avatar's parent); our writer left HeadRotation equal to the body yaw, so
  head-attached objects did not aim with the first-person view. `SimMessages.Update` takes an optional
  head quaternion, the movement controller builds the camera basis from yaw/pitch when `_mouselook` is
  set (independent of the level-flight movement override), and a new test rotates UnitX by the sent
  quaternion and compares it with the look direction.
- [x] **AvatarAnimation carries the locomotion base; the derived base is now a fallback only (2026-12-12).**
  The renderer used to prepend a locally selected stand/walk/run animation to every signaled set because an
  earlier round concluded simulators did not broadcast locomotion. Live `GET /animations` (new endpoint)
  showed the opposite: AvatarAnimation is a full state and modern sims include the base, often as a
  server-side asset outside the viewer's built-in table — the self walking signalled `dda575d1`, idle
  `684e7eec`, flying `bb5ed57c`/`cafe6921`, while a peer walking signalled the built-in walk. The old base
  therefore blended two equal-priority walks for the self (and a run under the server fly asset). Playback
  now mirrors the signaled set exactly, as the official viewer does; `AnimationsClient.NeedsBaseAnimation`
  returns true only for an empty state so the speed heuristic still covers an avatar with no animation
  state. `GET /animations` lists each avatar's raw signals, playback entries with a `base` flag,
  locomotion, pending/in-flight state and the packet counters, so a pose can be traced to the simulator,
  an attachment script, or our fallback. Live verified: walking the self with no derived base still shows
  the server walk cycle (arm/leg frames differ across 350 ms captures).
- [x] **AFK sends the away animation and name tags show the official status line (2026-12-12).**
  `LLAgent::setAFK/clearAFK` (llagent.cpp:1583-1610) start/stop `ANIM_AGENT_AWAY` in addition to the
  AgentUpdate AWAY control; `LLVOAvatar::idleUpdateNameTagText` (llvoavatar.cpp:3678-3745) derives the
  "Away"/"Do Not Disturb" tag states from the **signaled animations**, not the control flag, so the old
  control-only AFK was invisible to other viewers. `SetAwayAsync` now sends the animation start/stop
  around the control update (test asserts both AgentAnimation rows and the AWAY/STOP control), and name-tag
  entries carry away/busy from `_avatarAnimationSignals`; the texture factory draws the joined status line
  above the name. Diagnostics: the `away` input action drives the state without the 300 s idle timer, and
  a new `gui-peer-away` live fixture steps aside and holds AFK for 30 s. Live verified: the peer's tag
  rendered "Away" above "Beep Boop"/"ryuuroli.cern"; 1,201 core + 841 Avalonia tests pass; six views pass
  byte-identical.
- [ ] Play the built-in away/breathe/head-rot BVH animations locally. The grid refuses the away asset
  (`fd037134-…`) with HTTP 403, so although the sim echoes it and other viewers can build it from their
  installed `viewerart.xml` BVH files, our avatar keeps its base pose. Bundling the viewer's LGPL BVH
  files (avatar_away.bvh, avatar_breathe*.bvh, …) and porting `LLKeyframeMotion`'s BVH loader would close
  this, and would also enable the procedural editing/head-rot motions later.
- [x] **Full-update name-value pairs reach the scene tracker; name tags can draw the group title (2026-12-12).**
  `SceneEvents.ObserveFull` built its `SceneEntity` without `entry.NameValues`, so the parsed
  FirstName/LastName/Title block of a full ObjectUpdate was dropped (only later NameValuePair messages
  were tracked; `CallingCardsClient` worked because it used those). The snapshot now carries
  `NameValues`/`ReadOnlyNameValues`, `AvatarClient.TryGetNameValues` exposes them, and `GET /avatars`
  reports each avatar's `nameValues`. Name tags gained a `TitleLine` drawn between the status line and the
  name (official `RenderGroupTitles = Always`), sourced from the `Title` pair by the roster and included
  in the texture cache key. Tests: full avatar-update NVs, GroupTitlesReply codec with non-zero role ids,
  title tag creation and directory invalidation; 1,203 core + 843 Avalonia tests pass, six views pass.
- [x] **The simulator publishes `Title` in the full avatar ObjectUpdate; the title line renders live
  (2026-12-12).** The previous round's "no Title NV" observation was a diagnostics artifact:
  `AvatarInspectionRow` gained a `NameValues` field but the `/avatars` response projection never included
  it, so the API always reported an empty value. With the projection fixed and the scene tracker
  retaining full-update NVs, `/avatars` now shows the self (`DisplayName=BadCoder … Title=A`), the peer
  (`Title=Member`) and the other residents' FirstName/LastName pairs. A live capture renders the
  "Member" title line above "Beep Boop"/"ryuuroli.cern", matching the official name tag. The other fixes
  stand: full-update NVs are retained by the scene tracker, `AvatarClient.TryGetNameValues` exposes them,
  and the title line is drawn between the status line and the name and keyed in the texture cache.
- [x] **Broadcast selection/grab point-at hints (LL_HUD_EFFECT_POINTAT, 2026-12-12).** Matching
  `LLSelectMgr::updatePointAt` and `LLToolGrabBase::handleObjectHit`, a left-click selection and a grab
  now send ViewerEffect type 15 with the official 57-byte TypeData: source avatar, target object, an
  object-local offset (the scene hit converted by the target's inverse rotation) and the point-at type
  (SELECT 1, GRAB 2). The effect id is stable across target changes and clears, position-only updates
  follow the official 4 Hz / 5 cm rule, and a clear is the official NONE row (type 0, null target, zero
  position, duration 0). `WorldSelectionHints` (the official `EnableSelectionHints`, default true) gates
  it; the `pointAt` diagnostics action drives it directly. Tests: 57-byte codec layout, the stable id /
  throttle / clear sequence, and the viewport request rules (avatars, attachments and HUDs clear rather
  than point). Live verified in Sandbox Island: a `gui-peer-pointat` peer received the GUI's SELECT row
  (source, target, offset 0.5/0.9/1, duration 8.507 e37) and then the NONE clear with the same id; the
  region's other official viewers emit the same 8.507 e37 MAX_TIMEOUT duration, confirming the layout.
- [x] **Render incoming POINTAT as the editing pose with the pointing arm (2026-12-12).**
  `LLHUDEffectPointAt` starts `ANIM_AGENT_EDITING` (a procedural `LLEditingMotion`) on the source avatar
  and feeds a `PointAtPoint` datum that aims the left arm. The new `SecondLifeEditingMotion` solves the
  left shoulder→elbow→wrist chain with a two-bone analytic IK (law-of-cosines elbow angle, the official
  pole vector `(-1, 1, 0)` rotated by the shoulder parent, shortest-arc joint rotations, wrist reset to
  rest) and ports `onUpdate`'s edit-plane reflection for targets behind the avatar (reflect across the
  torso-rotated `(1,1,0)/√2` normal, lift by up to 5 m, re-reach). Accepted POINTAT rows are stored per
  source avatar and the target resolves each tick from the scene (objects by render position + rotated
  offset; avatars at a 1.6 m head height, the official `mHeadp` aim point), so a moving target stays
  aimed at. A missing target drops the pose like `unpackData`. Diagnostics: `/animations` adds each
  avatar's `pointAt` target/offset/type, `solved`, and a `status` reason (`target-missing`,
  `solve-failed`). Tests: `SecondLifeEditingMotionTests` puts the solved hand on a reachable target
  within 3 cm, checks the behind reflection aims up/left, keeps out-of-reach targets finite, and checks
  the shortest-arc helper. Live verified in Sandbox Island with `gui-peer-pointat-send`: the GUI's
  `/animations` showed the peer `solved: true`, a screenshot showed the peer's left arm raised toward
  the GUI avatar, and after the NONE clear the state was removed and the arm returned to the base pose.
- [x] **Blend the editing pose and apply our own selection hint locally (2026-12-12).** The solve now
  smooths its target with `LLSmoothInterpolation::getInterpolant`'s 0.1 s half-life
  (`SecondLifeEditingMotion.SmoothingInterpolant` = `1 - 2^(-dt/halfLife)`) and, when the hint
  disappears (clear or a missing target), blends the last shoulder/elbow/wrist solve toward the current
  animated rotations over 0.5 s with LLMotionController's cubic step, then drops the blend state. The
  point-at request path also stores the hint against the self avatar immediately, matching
  `LLAgentCamera::setPointAt`'s local application, so our own third-person arm points at the selection
  instead of only the simulator relay doing it. Tests cover the interpolant and cubic-step helpers;
  live verified in Sandbox Island: the self avatar's left arm raised with `solved: true` when
  `/input pointAt` targeted its own avatar, and captures 0.12 s / 0.4 s / 0.9 s after the clear showed
  the arm partway down, nearly down, and back at the base pose.
- [x] **Apply animation hand poses to the body morphs (2026-12-12).** `.anm` files carry a U32
  `hand_pose` header (LLKeyframeMotion::load); `SecondLifeAnimation.HandPose`/`HandPoseNames` parse and
  name it, and `GET /animation?id=` exposes it with the joint curve counts (the builtin stand
  animation, 2408fe9e-…, reports `handPose: 1` relaxed). The animation tick now picks the winning pose
  with the viewer's rule — the animation with the highest `mMaxPriority` (base priority raised by its
  joint priorities, `SecondLifeAnimation.GetMaxPriority`) wins, later motions win ties, and no motion
  leaves LLHandMotion's relaxed default — and applies the matching `Hands_*` visual param
  (avatar_lad.xml ids 101/102/103/666-672/766/791/792) as a weight override, clearing every other hand
  morph and overriding the appearance packet. Hand poses are mesh morphs, so a changed pose rebuilds the
  body synchronously from the cached appearance/options through `TryBuildAvatarGeometry` (once per
  gesture start/stop, not per frame); the physics-driven background rebuild also merges the current
  pose weights. A unit test caught a real mapping bug (salute_right 10 and typing 11 were swapped in the
  param table). `/animations` reports each avatar's `handPose`/`handPoseName`. Tests: header parsing,
  max priority, pose→morph selection, spread/out-of-range clearing and physics-weight preservation.
  Live verified in Sandbox Island: every avatar's `handPose` matched its winning animation (self spread
  from a priority-5 server animation; peers relaxed or spread).
- [x] **Editing-motion hand pose override (2026-12-12).** While a POINTAT hint is active the animation
  tick forces HAND_POSE_RELAXED_R (7, `Hands_Relaxed_R`) as the body morph, matching
  `LLEditingMotion::onUpdate`'s `Hand Pose`/`Hand Pose Priority` data; the pose returns to the winning
  animation's value when the hint clears. Live verified in Sandbox Island: the self avatar's reported
  `handPose` went spread (0) → relaxed_right (7) while a selection was active → spread (0) after the
  clear, alongside the solved pointing arm.
- [x] **Hand pose morph cross-fade (2026-12-12).** LLHandMotion ramps incoming/outgoing Hands_*
  weights over `HAND_MORPH_BLEND_TIME` (0.2 s). Because the morphs are baked into the body geometry,
  a pose change now starts a per-avatar blend that rebuilds the body at ~40 ms steps with
  `BlendHandPoseWeights(from, to, progress)` (linear weight interpolation, matching the viewer's
  ramp), applying the outgoing pose on the first build and the target at completion. A winner change
  mid-fade restarts from the last completed pose. `/animations` reports `handPose` (target),
  `handPoseApplied` and `handPoseBlending`. Tests cover the blend endpoints, midpoint, clamping and
  the one-hot clearing rules. Live verified in Sandbox Island: selecting raised `handPose` to
  relaxed_right with `handPoseApplied` still spread and `handPoseBlending: true`, then applied caught
  up within the fade; clearing blended back the same way.
- [x] **Reset Skeleton / Reset Skeleton and Animations (ViewerEffect type 19, 2026-12-12).** The official
  avatar menu (`LLAvatarResetSkeleton`/`LLAvatarResetSkeletonAndAnimations`, llviewermenu.cpp) resets an
  avatar's skeleton; self broadcasts `LL_HUD_EFFECT_RESET_SKELETON` so nearby viewers reset too, with the
  reset-animations flag stopping every motion through the simulator (`gAgent.stopCurrentAnimations`),
  while another resident is reset locally. Ported end to end: the 17-byte TypeData (target UUID +
  flags byte, `SimMessages.ResetSkeletonEffectData`/`TryReadResetSkeletonEffectData`), the
  `client.Effects.SendResetSkeletonAsync` API, the owner-only check from
  `LLHUDEffectResetSkeleton::update` on receive, and the two resident context-menu entries. Applying a
  reset drops point-at state and the derived pose caches; with animations it flushes the playback and
  restarts the simulator's signaled set for a peer, or stops all animations for self; a skeleton-only
  reset leaves the current motions running. Diagnostics: the `resetSkeleton` input action (`objectId`,
  `animations`) and an `avatar-reset` event. Tests: codec round-trip/size, the sent packet's type,
  duration, agent id, target and flag, and the avatar menu entries. Live verified in Sandbox Island
  with `gui-peer-reset`: the peer received the row (`agentId == target == bb20ed0c…`,
  `resetAnimations: true`, duration 1) while the GUI's self playback changed from two long-running
  entries to a single freshly started one; a skeleton-only reset left the same entry running (1.32 s →
  8.34 s instead of restarting).
- [x] **Context-menu Take, Take copy and Delete (2026-12-12).** The official object pie menu
  (menu_object.xml) exposes Take (visible only when enabled by `Object.VisibleTake`), Take copy and
  Delete (visible with their enable predicates). The resident right-click menu now mirrors that:
  `ObjectInteractionState` derives `CanTake` from transfer plus modify/ownership and `CanDelete` from
  modify/ownership for a non-character root (LLSelectMgr::enable_take / getFirstDeleteableObject);
  attachment linksets never offer them. Take uses the existing confirmed `TakeObjectAsync`, Take copy
  sends `DeRezAsync([id], SaveIntoAgentInventory)` without removing the object, and Delete sends
  `DeRezAsync([id], Trash)`, both with confirmation dialogs. Disabled entries stay visible; Take is
  hidden without permission. Tests cover the three entries, their order/labels and the attachment
  exclusion; the offline fixture's context-menu event confirmed the live menu builds "Take copy" and
  "Delete" (disabled for its permission-less box) with Take hidden.
- [x] **Avatar context menu social actions and attachment-to-avatar resolution (2026-12-12).** The
  official avatar menu (menu_avatar_other.xml) offers View Profile, Add Friend, IM, Block and Report;
  our resident menu had only Profile, Zoom and the render/skeleton entries. It now adds IM
  (`OpenDirectMessage`), Add Friend (`OfferFriendshipAsync`, disabled when `IsFriend`), Block
  (`BlockResidentAsync`) and Report… (the existing abuse-report window), keeping the official order
  around the render-mode and skeleton groups. The live probe also exposed a real input bug: right-
  clicking a worn attachment opened the attachment's object menu because `IsAvatar` only checked
  `Shape == Avatar`. `LLToolPie::handleRightClickPick` resolves any avatar-owned object through
  `find_avatar_from_object`, so the right-click now walks the linkset parents (`ResolveAvatarOwner`)
  and targets the owner avatar; the picked prim still becomes the selection/focus. Tests cover the new
  menu order/labels and the disabled Add Friend for an existing friend. Live verified in Sandbox
  Island: right-clicking the self avatar's worn prim (selected Box local ID 606730019) produced the
  avatar menu with `isAvatar: true` and `objectId` = the self avatar, listing Profile, IM, Add Friend
  (enabled), Zoom, render modes, Reset Skeleton, Block and Report.
- [x] **Reload Avatar texture restart (2026-12-12).** `LLVOAvatar::reloadAvatar` restarts the baked and
  attachment texture fetches, re-applies the last appearance and is refused for self
  (`LLAvatarEnableReload`). The resident menu now offers Reload Avatar (disabled for the self avatar).
  `MainViewModel.ReloadAvatar` gathers the avatar and its worn objects from the avatar forest, drops
  every face texture (base/normal/specular/metallic-roughness/emissive/occlusion) from the scene cache
  through the new `WorldScene.ForgetTexture` and from the in-memory asset cache through
  `WorldTextureAssetService.Forget`, re-queues the assets and marks the avatar for a body-geometry
  rebuild from the still-cached appearance. The missing-texture sweep is the safety net if the scene
  cache was already cold. Diagnostics: the `reloadAvatar` input action and an `avatar-reload` event
  with object/texture/forgotten counts. Menu tests cover the entry and its self-disable. Live verified
  in Sandbox Island against the `gui-peer-away` resident: the event reported 10 objects / 37 textures /
  32 forgotten, and a capture after the reload showed the avatar fully textured again.
- [x] **Self avatar menu variant and live frame-rate diagnosis (2026-12-12).** Right-clicking your own
  avatar now opens the official self-variant menu (`menu_avatar_self.xml`) instead of the resident
  menu: Sit/Stand and Fly/Land with labels from the live state, Stop animations
  (`gAgent.stopCurrentAnimations` via `AnimationsClient.StopAllAsync`), Zoom In, the render-mode group
  and the two skeleton resets; wardrobe actions stay in the inventory/outfit windows. The context-menu
  info carries `IsSelf`/`IsSeated`/`IsFlying` from the view model, and the menu model has
  `SitStand`/`FlyLand`/`StopAnimations` actions. Tests cover the self-menu order and labels for seated
  and flying states. The live probe also added an `activateWindow` diagnostics action: the renderer
  presents at 4 FPS while its window is inactive, which made earlier frame samples misleading. With the
  window active, Sandbox Island (998 objects, 5 avatars) sampled 600 frames at 16.72 ms average
  (59.8 FPS), P95 17.57 ms, zero hitches, 3.43 ms average render (6.04 ms P95), with the scene stage
  1.93 ms, mesh upload 0.54 ms, texture upload 0.48 ms, HUD 0.41 ms and particles 0.22 ms. Live
  verified: right-clicking the self avatar's worn prim opened the self menu with Sit, Fly, Stop
  animations and the render/skeleton groups.
- [x] **Render animesh/ObjectAnimation (2026-12-12).** The library already parsed the simulator's
  per-object animation state (`client.Animations.GetObjectStates()`, `ObjectAnimationSignaledEvent`);
  the renderer now consumes it. `MainViewModel.HandleObjectAnimationSignal` keeps a per-object playback
  (signals ordered by sequence, restarted when the set changes; states seeded on region entry), loads
  the `.anm` assets through `WorldAnimationAssetService`, and every animation tick priority-blends and
  samples them into a default-skeleton pose (no AvatarAppearance packet), builds a
  `WorldMeshSkinPalette` and publishes an immutable palette snapshot plus a revision when the animated
  object set changes. The viewport forwards the snapshot to `WorldMeshBuilder.Build`: the dynamic
  (Flexible-filter) mesh includes palette objects and skins them through `AddObjectMesh`'s
  `skinPalette` path at `AvatarFlexibleRebuildSeconds` (20 Hz), while the static build and static cell
  partition exclude them, reset the cell cache on a palette-set change and rebuild immediately so the
  bind-pose copy never lingers. `GET /animesh` now reports `animated`/`paletteJoints` beside the
  animation state and scene mesh. Tests: a synthetic skinned quad proves the dynamic mesh applies the
  palette (bounding-box delta equals the joint translation in render space) and the static mesh excludes
  it, plus an empty-appearance pose build. Live smoke in Sandbox Island (no animesh content there)
  stayed at 60 FPS / 0 hitches / 13.5 KB per frame after settling.
- [x] **Live verification in Zoobyland, and two playback bugs found (2026-12-12).** Reached public
  animesh content with the new `teleportRegionByName` action (Zoobyland, the animesh pet/plant store):
  26 ObjectAnimation states, including four standing animesh plants with skinned geometry (77-142
  vertices, 78 joints). Live rendering initially stayed `animated:false` for every object and the
  investigation found two real bugs: `ObjectAnimationSignaledEvent` was handled in the view model but
  never subscribed by `SlSessionService`, so only the region-entry seed ever applied; and the playback
  restarted only when the animation id *set* changed, ignoring the sequence id the simulator bumps on
  replay, with the clock started at signal time so a slow asset load could consume a short
  non-looping animation. `AnimeshPlaybackState` now applies the official rule (a different sequence
  restarts that animation, llvoavatar.cpp:6263) and starts each animation's clock when its asset
  arrives; only start/stop bumps the mesh revision. After the fix all four plants reported
  `animated:true paletteJoints:78` and a 1 s close-up A/B diff isolated both swaying plant silhouettes
  and their shadows while the roots stayed fixed. The World tab must be selected for the tick to run
  (the viewer starts on Chat, where `/animesh` shows states with no playback). `/animesh` rows now
  report `signaledAnimations`/`loadedAnimations`/`loadingAnimations`; unavailable assets record an
  `animesh` event. The dense region (5,633 objects, 3,180 textures) ran 25 FPS active-window at the
  test camera. Tests: 4 `AnimeshPlaybackStateTests` (sequence restart, load-time start, stop cleanup,
  late asset discard); 873 Avalonia + 1,209 core pass; six-view regression byte-identical.
- [x] **Worn animesh attachments render from the dynamic mesh (2026-12-12).** Animated mesh
  attachments cannot use the avatar overlay's skeleton palette (that would draw them in bind pose or
  deform them with the wearer's bones). They now render from the dynamic prim mesh like other
  self-animating worn linksets: `SecondLifeSceneGeometry`'s worn branch treats an object with an
  ObjectAnimation palette as dynamic, skins it with `skinPalette: animeshPalette` and re-bases the
  vertices into avatar space so the avatar root places it; `WorldAvatarOverlayBuilder` skips palette
  objects (both overlays treat the palette revision as a structure change, including the remote
  fragment cache key and its pacing bypass, so a start/stop swaps the attachment between the two
  meshes promptly). Test: `WornAnimeshAttachmentsRenderFromTheDynamicMeshAndLeaveTheOverlay` proves
  the overlay drops the bind-pose copy and the dynamic vertex delta equals the palette translation.
  `/animesh` rows now report `worn` and `avatarId`. Live Zoobyland: the two animated display pets
  (44 verts/15 joints and 102 verts/13 joints) skinned correctly; the only worn ObjectAnimation state
  in the region is a scripted box prim with no mesh, so live *worn skinned* animesh content was not
  present to capture — the path is unit-tested and awaits such content.
- [ ] Live-verify a worn skinned animesh attachment in a region that has one. Zoobyland's wearers do
  not currently carry animated mesh pets (the animated pets there are region display objects; its one
  worn animation state is a HUD/attachment box prim with no mesh), and Zoobyville's 7 states are all
  region objects too. `/animesh` `worn`/`avatarId` makes such content identifiable when it appears.
- [x] **Skeleton pose inspector (2026-12-12).** The avatar tick now retains the last fully composed
  `SecondLifeSkeletonPose` per avatar (animation blend + point-at IK), and `GET /skeleton?id=` returns
  every joint's world/local position, world/local rotation quaternion and local scale, plus the applied
  hand pose and any active point-at hint; omitting `id` lists the avatars with a captured pose. Poses
  are dropped with the rest of the avatar's animation state on leave. Live verified in Sandbox Island:
  the self skeleton reported 159 bones with plausible hip/head positions, and activating a point-at
  hint moved `mWristLeft` from z ≈ -0.09 to 0.94 while the hand pose switched to relaxed_right; the
  JSON made the IK change directly inspectable without screenshots.
- [x] **Avatar eye blinks (LLHeadRotMotion, 2026-12-12).** The official viewer blinks every avatar on a
  random 0.5–8 s schedule regardless of look-at: both eyes close over `EYE_BLINK_SPEED` 0.015 s with
  the right eye `EYE_BLINK_TIME_DELTA` 5 ms behind, hold closed for `EYE_BLINK_CLOSE_TIME` 0.03 s, then
  open (llheadrotmotion.cpp:60-64,494-520). Blinking is a `Blink_Left`(58)/`Blink_Right`(59) head-morph
  change; our geometry builder bakes morphs, so the tick now runs the blink schedule per avatar
  (`UpdateAvatarBlink`, `BlinkMorphWeights`) and rebuilds the body at ~20 ms steps while a blink runs,
  merging the blink weights with the current hand pose (including mid-fade interpolation) and
  physics-driven weights. Blink state is dropped with the avatar's animation state; `/animations`
  reports `blinkLeft`/`blinkRight`. Tests cover the close/lead/hold/open curve. Live verified in
  Sandbox Island: a poll caught the closed-hold weights (1/1) and the client stayed at ~59.6 FPS with
  zero hitches while blinking.

- [x] **Select Face build tool (2026-12-13).** Ports `LLToolFace` (`lltoolface.cpp`): the build bar's
  **Select face** toggle routes left clicks through `WorldViewport.TrySelectFaceAt`, storing
  `(object id, texture-entry index)` pairs. A plain click replaces the face set; Shift/Ctrl toggles one
  entry; clicking an avatar is consumed; an empty pick clears the selection unless Shift is held.
  The object selection stores the exact picked prim (`selectObjectOnly(hit_obj, face)`), and disabling
  the tool clears only the TE-level set, matching `setTEMode(false)`. Selected faces are filled with
  the official 50%-alpha white (`pipeline.cpp` renderHighlights -> `renderSelectedFaces`; the
  official samples the `IMG_FACE_SELECT` stipple texture, this port uses a flat tint); the shader
  reuses the selection geometry layer and `WorldSelectionGeometry.ExtractFaces` filters triangles by
  object id plus texture-entry index on both flat/dynamic vertices and packed static cells (relative
  face slot `tag & 0xFF`), with the same mesh-upload-serial cache invalidation as the other
  selection passes. This surfaced a pre-existing pick bug: `WorldSurfacePick.FaceIndex` returned the
  global/cell material slot, so every object after the first in a cell/mesh reported the wrong face
  (Touch/face selection included). `WorldMesh.MaterialFaceIndices` now maps flat/dynamic slots to
  texture entries, packed cells resolve `tag & 0xFF`, legacy cell vertices subtract the object's
  `FirstMaterialSlot`, and `MergeDynamicMeshes` gives the avatar proxy a disjoint slot range with a
  combined map. Opening the Object editor with exactly one face selected retargets the Texture tab
  and pre-fills both face boxes. Diagnostics: `/input action=faceMode` and `faceSelect` (`id`, `face`,
  `extend`, `clear`), plus `/status.renderer.faceSelection`, `selectedFaces`, `selectedFaceCount`,
  `faceHighlightIndices` and `faceHighlightStaticExtractions`. Tests: face extraction for legacy and
  packed cells (including the first-material-slot offset) and viewport face select/extend/toggle/clear
  semantics; 1,099 Avalonia tests pass. Live offline fixture: a real centre click selected the box's
  face 0 with 216 tint indices, a Shift click toggled it off and cleared the selection with reason
  `face-deselect`, the UIA **Select face tool** toggle drove `faceSelection` on/off while retaining
  the object selection, and the object editor opened on the Texture tab with "Texture face index" = 0
  (verified through Windows UI Automation).

- [x] **Show Property Lines (2026-12-13).** Ports `LLViewerParcelOverlay::renderPropertyLines`
  (`newview/llviewerparceloverlay.cpp`): ownership-coloured boundary ribbons that follow the terrain,
  built from the simulator's ParcelOverlay cells. `WorldParcelPropertyLines` reproduces the official
  west/south flag scan plus the derived east/north edges from the outside neighbour flags, the
  0.0625 m `LINE_WIDTH`, and the `PropertyColor*` palette (green self, cyan group, red other, orange
  for sale, purple auction, alpha 0.4). Water/unknown-height points clamp to the water surface, the
  draw reuses the selection shader with a `uModel` camera pull of 1 cm per metre of camera height
  plus 1 cm vertical (no z-fighting), depth test LEQUAL with depth writes off and culling off, and
  at most five colour-grouped draws share one buffer. `WorldViewport.PropertyLines.cs` rebuilds only
  when the overlay `Revision` or `WorldScene.TerrainRevision` changes. The library snapshot now
  exposes `Cells`, `CellsPerEdge`, per-chunk `Revision` and a public `FromCells` factory;
  `MainViewModel` publishes the current region's overlay through `ParcelOverlayUpdatedEvent`.
  Diagnostics: `/input action=propertyLines` (`enabled`), `parcelOverlay` (synthetic self/group/
  for-sale blocks around the avatar for offline checks, `cellX`/`cellY`/`clear`), status
  `showPropertyLines`, `propertyLineOverlayAvailable/Revision/Chunks/...Vertices/Indices/Groups`,
  and the persisted World-tab **Property lines** toggle. Tests: empty/public skip, west/south and
  derived east/north edges, the five colour groups, terrain-slope sampling, below-water clamping,
  missing-terrain fallback and the snapshot factory; 1,107 Avalonia tests pass and the core parcel
  overlay tests pass. Neighbour regions' overlays are not drawn yet (the official keeps one per
  region); adding them needs the child-region scene offsets. Live offline: a seeded 3-block overlay
  built 400 vertices / 960 indices / 3
  groups; a top-down A/B changed 1,382 sampled pixels with visible green self and cyan/orange
  neighbour boxes, and the UIA **Show property lines** toggle drove `showPropertyLines` off/on.

- [x] **Land Owners terrain tint (2026-12-13).** Companion to Show Property Lines, porting
  `LLDrawPoolTerrain::hilightParcelOwners` and `LLViewerParcelOverlay::updateOverlayTexture`
  (`newview/lldrawpoolterrain.cpp`, `llviewerparceloverlay.cpp`). `WorldParcelOwnershipTexture`
  builds the 64x64 RGBA image — one texel per 4 m ParcelOverlay cell, PropertyColor* palette, alpha
  0.4, public land transparent. `WorldViewport.ParcelOwners.cs` compiles a dedicated small shader
  (ES 3.00/1.00 and desktop 1.50/1.20 fallbacks) that derives region UV as `vec2(x, -z) / 256` and
  samples the texture with a camera-pull vertex offset (1 cm per metre of camera height + 2 cm up),
  depth LEQUAL, depth writes off, alpha blending and no culling. It runs inside `DrawSceneBatches`
  for the main view right after the opaque terrain/objects and before the transparent pass (as the
  official deferred terrain pass does), so water and glass blend over the tint; the material texture
  bind cache is invalidated afterwards. It re-draws only the terrain
  batches (`batch.IsTerrain`) from each static cell (or the flat mesh), so one terrain batch is one
  draw; the texture re-uploads only when the overlay revision changes. Toggle: persisted
  `WorldShowParcelOwners`, World-tab **Land owners**, `/input action=parcelOwners` (`enabled`);
  status `showParcelOwners`, `parcelOwnersTextureReady`, `parcelOwnersTerrainBatches`,
  `parcelOwnersOverlayRevision`. Tests pin the RGBA palette/transparency output; 1,108 Avalonia
  tests pass and the render regression passes with the toggle off. Live offline (seeded overlay,
  top-down camera): the green self-parcel block tinted the terrain clearly, the A/B changed 56,800
  sampled pixels (mean delta 23.2) with one terrain batch drawn, and the UIA **Show land owners**
  toggle drove the state off/on. Neighbour-region tints still need the child-region offsets.

- [x] **RenderHiddenSelections (2026-12-13).** Ports the hidden-selection branch of
  `LLSelectMgr::renderOneSilhouette` (`newview/llselectmgr.cpp:7337-7356`, preference
  `RenderHiddenSelections`, default off). With `WorldViewport.ShowHiddenSelection` on, the committed
  selection's already-cached silhouette geometry is drawn a second time after the normal visible
  pass: depth test `GEQUAL` (so only fragments behind scene depth pass), blend
  `SourceColor`/`One` (additive) and the yellow parent colour, using the thin 0.35 shell for
  triangles plus the bounds-box lines. The rectangle highlight does not get the pass, matching the
  official transient-selection skip. Chose the official additive X-ray over a plain depth-disable so
  the occluder stays readable. Diagnostics: persisted `WorldShowHiddenSelection`, World-tab
  **Hidden sel.** toggle, `/input action=hiddenSelection` (`enabled`) and
  `/status.renderer.showHiddenSelection`. No unit test (GPU state), verified live offline: selecting
  the 1.2 m box at (120,128) behind the big wall showed no silhouette with the toggle off and a
  bright yellow outline through the wall with it on (A/B 491 sampled pixels, mean delta 0.79); the
  UIA toggle drove the state off/on. 1,108 Avalonia tests pass; render regression passes with the
  pass off. The official also disables hidden silhouettes while dragging/hovering transient
  selections; our rectangle layer already matches by omission.

- [x] **Sun/Moon direction beacons (2026-12-13).** The Beacons window's official "Show direction to:
  Sun / Moon" checkboxes were missing. Ports `LLSky::addSunMoonBeacons` / `LLSky::renderSunMoonBeacons`
  (`newview/llsky.cpp:231-245`, `newview/llglsandbox.cpp:798-825`): from the agent position a 50 m
  line along the current sky sun/moon direction (the renderer's converted environment directions),
  a 0.5 m three-axis cross at the agent and a 2 m cross at the end, drawn depth-disabled with
  screen-space ribbons at the official colours (sun 1/0.5/0/0.25, moon 1/0/0.8/0.25). The agent
  position falls back from the self presentation pose to the self scene object when the fixture has
  no login pose. Both markers are persisted `WorldSunBeacon`/`WorldMoonBeacon` settings (official
  `sunbeacon`/`moonbeacon`) backed by Beacons-window checkboxes, and render even while the window is
  closed. Diagnostics: `/input action=skyBeacons` (`sun`, `moon`; omitted fields keep) and frameLoop
  `showSunBeacon/showMoonBeacon/skyBeaconEnabled/skyBeaconVertices/skyBeaconGroups/
  skyBeaconSunDirection/skyBeaconMoonDirection`. Live offline: with the camera aimed along the sun,
  the A/B changed 571 sampled pixels and the screenshot showed the orange cross at the avatar, the
  50 m line and the 2 m cross centred on the sun disc; the moon group also built (48 vertices /
  2 groups when both are on). 1,108 Avalonia tests pass; six-view render regression passes with the
  markers off.

- [x] **Highlight Transparent (2026-12-13).** Ports View > Highlight Transparent (Ctrl+Alt+T,
  `LLDrawPoolAlpha::sShowDebugAlpha` / `renderDebugAlpha`, `newview/llviewermenu.cpp:9310-9320`,
  `lldrawpoolalpha.cpp:281-330`): a main-view pass after the transparent batch loop repaints
  alpha-blended faces red and invisiprim/water-exclusion faces green at 50% alpha, so transparent
  and invisible geometry is visible (and remains pickable through the existing transparent left-click
  pick pair). The pass reuses the selection shader with flat tints over static cells, the flat mesh
  and the flexible mesh (per-batch uModel), culling by frustum/draw distance/projected radius; the
  official smoke texture is not replayed, and GPU-skinned avatar batches are skipped. Toggle is
  session-only like the official flag, with the World-tab **Transparent** toggle, the
  Ctrl+Alt+T shortcut (also added the official Ctrl+Alt+Shift+P for Property Lines), and
  `/input action=highlightTransparent`; status `highlightTransparent` and
  `transparentHighlightBatches`. The first live attempt drew nothing because the pass never set
  `uViewProjection`; the fix was confirmed live offline: the fixture's invisiprim wall turned bright
  green (A/B 8,612 sampled pixels, mean delta 11.16, 1 batch) and both Ctrl+Alt+T injection and the
  UIA toggle drove the state. 1,108 Avalonia tests pass; six-view render regression passes with the
  pass off.

- [x] **Show Light Radius for Selection (2026-12-13).** Ports View > Show Light Radius for Selection
  (official `RenderLightRadius`, `llviewerwindow.cpp:4418-4455`): while the build manipulator is
  active, every selected root with a `WorldLocalLight` draws a translucent sphere at its position,
  scaled to the light radius and tinted by the light colour at alpha 0.5. The official draws the
  sphere twice (outside then inside with front culling); this pass disables culling for the same
  visible result. `WorldLightRadiusSphere` builds the interleaved position/normal unit sphere (12
  stacks × 24 slices) and is unit-tested. Toggle: persisted `WorldShowLightRadius`, World-tab
  **Light radius**, `/input action=lightRadius`; status `showLightRadius` and `lightRadiusSpheres`.
  **Crash found and fixed during the first live run:** the interleaving loop iterated
  `positions.Count` (floats) instead of vertex count and threw `ArgumentOutOfRangeException` out of
  the render callback, killing the process; moving generation into the tested builder fixed it.
  Live offline: selecting the 10 m-radius light on the fixture box showed the orange influence
  sphere around it (from outside), UIA **Show light radius** drove it off (0 spheres) and on
  (1 sphere), and the camera-inside case correctly tints the view. 1,110 Avalonia tests pass;
  six-view render regression passes with the option off.

- [x] **Show Reflection Probe Volumes (2026-12-13).** Ports View > Show Reflection Probe Volumes
  (official `RenderReflectionProbeVolumes`, session-only, `pipeline.cpp:4830-4845`): draws every
  active `WorldMesh.ReflectionProbes` entry from its position, oriented axes and half extents as a
  depth-disabled camera-facing wireframe box, coloured yellow for box probes, cyan for sphere probes
  and magenta for mirrors (the official deferred debug pass tints the volumes screen-space; this
  outlines the same volume directly). Toggle: World-tab **Probe volumes**, `/input action=probeVolumes`
  (`enabled`); status `showReflectionProbeVolumes` and `reflectionProbeVolumeCount`. Live offline:
  the fixture's 3 probes appeared (magenta mirror box around the wall, yellow box around the main
  box; A/B 3,049 sampled pixels, mean delta 3.29) and the UIA toggle drove off (0 volumes) / on
  (3 volumes). 1,110 Avalonia tests pass; six-view render regression passes with it off.

- [x] **Selection outline and beam toggles (2026-12-13).** Added the two remaining official View
  checkboxes: **Show Selection Outlines** (`RenderHighlightSelections`, default on, session-only,
  `WorldViewport.ShowSelectionOutlines`) gates the committed silhouette, the hidden-selection pass
  and the rectangle highlight; **Show Selection Beam** (`ShowSelectionBeam`, default on, persisted
  `WorldShowSelectionBeam`, `WorldViewport.ShowSelectionBeam`) gates the grab particle trail at the
  top of `DrawSelectionBeam`. Both have World-tab toggles, `/input action=selectionOutlines` /
  `selectionBeam` (`enabled`) and status `showSelectionOutlines`/`showSelectionBeam` (also echoed in
  input responses). Live offline: silhouettes disappeared with outlines off (A/B 1,610 sampled
  pixels, mean delta 1.18) while the selection geometry count stayed cached; the beam action flipped
  the persisted setting and the UIA toggles drove both fields. 1,110 Avalonia tests pass; six-view
  render regression passes at their defaults.

- [x] **Moving-prim motion interpolation (2026-12-13).** Ordinary moving prims previously snapped at
  every terse update: `ToRenderObject` dropped the velocity/acceleration/angular-velocity fields, so
  `WorldSceneObject` never carried them for non-avatars. Ports the viewer-side prediction in
  `LLViewerObject::idleUpdate` → `applyAngularVelocity` + `interpolateLinearMotion`
  (`newview/llviewerobject.cpp:2499-2530,7351-7370`): `WorldScene.AdvanceMovingObjectMotion` runs
  every rendered frame after `Camera.Advance`, integrating velocity and the `1/45 s` physics-timestep
  acceleration correction for roots only (children compose the parent), applying angular velocity
  to every moving prim including children and attachments (a local rotation, matching the official
  `applyAngularVelocity` before its attachment early-out), skipping avatars and selected roots
  (`!isSelected()`), phasing linear prediction out between 2 s and 3 s without an update (stopped
  after 3 s), and keeping `llTargetOmega` spins running indefinitely (the official applies them
  before the linear phase-out). It mutates the presented
  scene transform without bumping `_revision`; a separate `_motionRevision` joins the snapshot cache
  key so `/world` and selection captures see live positions without triggering static rebuilds (the
  dynamic mesh resolves model transforms per draw). Diagnostics: `/input action=objectMotion` injects
  `vx/vy/vz`, `ax/ay/az`, `wx/wy/wz`; `objectState` reads back the live transform, velocity,
  angular velocity, `motionAgeSeconds`, `sceneRevision` and `movingInterpolatedObjects`; frameLoop
  exposes `movingInterpolatedObjects`. Tests: velocity advance without a revision bump, acceleration
  correction, angular spin (including children/attachments), selected/parent linear skips, 2–3 s
  phase-out/stop, angular continuing past the stop, and snapshot freshness after interpolation;
  1,119 Avalonia tests pass. Live offline (render pump on): the box at 2 m/s read 129.27 at 0.62 s,
  131.03 at 1.51 s (both `/world` and `objectState`), then stopped at 133.01 with 0 interpolated
  objects after 3 s; an angular-only injection kept spinning past 3.6 s. Live Ahern: a linkset
  child prim first showed no rotation (children were skipped entirely), which led to the
  angular-only sub-prim path; after the fix the child's rotation advanced with its position
  unchanged, a root prim translated 0.56 m in 0.7 s at the injected 0.5 m/s, and
  `movingInterpolatedObjects` reported both. Six-view render regression passes.

- [x] **Per-frame diagnostic timeline extended (2026-12-13).** `GET /frames` already preserved frame
  order (interval/render/scene/upload/gen0) but hid the stages agents need to attribute a hitch.
  `RecordFrameTimeline` now also stores sky, shadow (directional+spot), particle, mesh-upload and
  texture-upload (with their sum), post and HUD milliseconds, the frame's managed `allocatedBytes`,
  `visibleBatches` and `movingObjects`; the main render path computes its allocation total before
  recording, so the sample matches `_renderAllocatedBytesPerFrame`. JSON adds `skyMs`, `shadowMs`,
  `particleMs`, `meshUploadMs`, `textureUploadMs`, `postMs`, `hudMs`, `allocatedBytes`,
  `visibleBatches`, `movingObjects` (existing fields unchanged, so
  `tools/benchmark-world-fixture.ps1` keeps working). Live fixture sample:
  `{renderMs 99.56, sceneMs 20.05, skyMs 4.31, shadowMs 8.12, particleMs 4.32, meshUploadMs 28.65,
  textureUploadMs 2.28, postMs 3.29, hudMs 4.57, allocatedBytes 2411664, visibleBatches 8,
  movingObjects 0}`. 1,119 Avalonia tests pass; docs updated.

- [x] **World-space alpha sort batching (2026-12-13).** `BuildBatchSet` kept every world-space blend
  slot as its own batch so each face had an individual back-to-front key. Live Ahern showed the cost:
  845 visible static alpha draw calls for 14.2k triangles in one frame (plus 1,443 blend shadow
  casters), each a full `glDrawElements`, in a region where the scene pass was already draw-call
  bound (~26-45 µs per submission on ANGLE). World-space blend faces now merge by canonical material
  within `BlendSortBucketSize` (8 m) spatial sort buckets keyed by the object's origin: all faces of
  one prim share a batch (a face straddling a bucket boundary cannot split), nearby same-material
  prims merge, and the batch center remains a meaningful sort key. Buckets are built in both the
  static-cell path (per rebuilt cell, from each object's resolved origin) and the legacy non-cell
  build path. Model-space batches keep their existing whole-object merge. Fixture regression passes
  (default mean 0.201, water 0.151, mask 0.156, hud 0.276, reflection 0.000, beam 0.003); live Ahern
  at the same spawn camera dropped static transparent batches from 845 to 11 in the last frame, static
  draws from 1,516 to 433 and visible batches from 1,556 to 586, with the scene pass falling from
  roughly 50-150 ms to 11-27 ms. The two live runs are not a controlled A/B (the scene had streamed
  16,284 objects in the first and 6,135 in the second), but the batching change is direct: `/batches`
  now shows 327 static blend batches covering 4,672 triangles, and the pre-change layout submitted
  one draw per blend face regardless of triangle count. Tests cover one object
  merging into one batch and two same-material objects in different 8 m buckets staying separate;
  1,130 Avalonia tests pass.

- [x] **Merged opaque shadow caster runs (2026-12-13).** The depth-only shadow program ignores the base
  texture and material alpha for opaque materials (`uAlphaCutoff < 0` skips the texture/discard branch
  in the shadow fragment shader), so every opaque static caster is state-identical except its cull
  facing. Static-cell shadow submission previously issued one draw per material batch: a live Ahern
  directional capture drew 2,547 batches (plus 647 blend casters) even though the broad far cascade
  culled nothing. `DrawShadowBatches` now accumulates contiguous visible opaque static batches
  (`ModelObjectId == Guid.Empty`, `AlphaMode == Opaque`) into index runs, flushing on a culling skip,
  a material/alpha-test switch or a double-sided cull-state change, and submits each run with one
  `SetShadowBatchState` + `glDrawElements`. Blend and masked casters keep their per-batch texture and
  cutoff state. Stats: `shadowDrawStats.batches` now counts submissions, and the new `mergedOpaqueRuns`
  field records how many were merged runs. Live Ahern: the directional capture now reports 480-512
  submissions (18-30 merged runs) for ~385k caster triangles; the pre-change run reported one
  submission per material batch (2,547 batches for ~514k triangles with a larger streamed scene), and
  `shadowMs` on capture frames measured 4-11 ms after the change versus 14-19 ms in the earlier,
  larger scene. The live runs were not a controlled A/B, but the draw-call reduction is direct: the
  same per-cell index ranges are submitted, just coalesced. Six-view fixture
  regression passes; 1,130 Avalonia tests pass.

- [x] **SMAA anti-aliasing (2026-12-13).** The official viewer supports three AA filters
  (`RenderFSAAType` 0 none, 1 FXAA, 2 SMAA) and ships the full SMAA 1x chain; this client only had the
  single-pass FXAA built into the post shader. Ported the official pipeline
  (`LLPipeline::generateSMAABuffers`/`applySMAA`, `pipeline.cpp`) with its shaders
  (`deferred/SMAAEdgeDetect*`, `SMAABlendWeights*`, `SMAANeighborhoodBlend*`, shared `SMAA.glsl`) and
  the embedded area/search lookup tables (`SMAAAreaTex.h`, `SMAASearchTex.h`; 160x560 RG and 64x16 R,
  row-flipped and expanded to RGBA8 on upload so both the ES and desktop paths use core formats). The
  three programs are assembled in the official file order with `SMAA_GLSL_3`, `SMAA_PRESET_HIGH`,
  `SMAA_PREDICATION 0` and `SMAA_REPROJECTION 0`; the vertex entry shaders were adapted from the
  official `position` attribute to our `aPosition` full-screen triangle. Two ES 3.00 incompatibilities
  surfaced live and were fixed: the official `SMAATexture2DMS2`/`SMAALoad` macros pull in the unused
  SMAA 2x helper whose `sampler2DMS` type ES 3.00 rejects (macros omitted, helper skipped), and the
  official prelude's `srgb_to_linear`/`linear_to_srgb` helpers are now supplied from
  `environment/srgbF.glsl` (SMAA blends in linear space). The post pass gained `uFxaaEnabled` and,
  when SMAA is active, writes the tone-mapped LDR image into an output-sized target (through the CAS
  pass when sharpening is on) before edge detection, blend weights and neighborhood blending. A
  context whose SMAA programs or targets fail falls back to FXAA and logs `SMAA shaders unavailable`.
  Setting: persisted `WorldAntiAliasing` (default 1 = FXAA so existing baselines keep their look),
  Preferences > World **Anti-aliasing**, diagnostics `/input action=antiAliasing` with
  `mode` none/fxaa/smaa, `/status.renderer.meshBuilds.antiAliasing`
  (`mode`, `value`, `smaaAvailable`, `smaaProgramsCompiled`), and the status line now appends
  `SMAA` instead of `FXAA`. Fixture verification: the ES 3.00 programs compile on ANGLE, the SMAA
  status flips and the screenshot renders correctly; SMAA vs FXAA A/B changed 90,998 pixels (mean
  5.09) with visibly smoother edges; the HDR tone map + CAS + SMAA combination also renders
  correctly; the six-view regression passes in the default FXAA mode. 1,131 Avalonia tests pass.

- [x] **SMAA buffer debug view (2026-12-13).** Agent feedback for the new SMAA pass: the edge-detect
  and blend-weight buffers can be presented fullscreen instead of the final image, so a live agent can
  see whether SMAA is finding geometry edges and producing sensible subpixel weights. `DrawSmaa` runs
  a small passthrough program after the first two passes when a debug mode is set (edge buffer as
  white, blend weights as R=horizontal/G=vertical) and skips neighborhood blending. Diagnostics:
  `/input action=antiAliasingDebug` with `mode` `off`/`edges`/`blend` (or 0/1/2, session-only) and
  `meshBuilds.antiAliasing.debugMode`; it has no effect unless the SMAA mode is active. Fixture
  verification: the edge view showed clean white outlines on the pillars, wall, checker box grid and
  terrain creases over black; the blend view showed red/green weight fringes on those edges with the
  dense checker grid resolving into distinct weights. Debug source tests added; 1,132 Avalonia tests
  pass, and the six-view regression is unaffected (debug off by default).

- [x] **Camera-following default reflection probe (2026-12-13).** The official
  `LLReflectionMapManager` always keeps a default probe at index 0: `touch_default_probe` places it
  64 m above the camera origin, updates one face at a time, and refreshes it every
  `RenderDefaultProbeUpdatePeriod` (2 s), with a 12-pass radiance+irradiance cycle. This client only
  captured region probes, so a region without reflection probes fell back to the analytic sky
  gradient. Added a built-in default probe in `WorldViewport`: a 64² cube 64 m above the render
  camera with its own depth renderbuffer/framebuffer (the region probe framebuffer's attachments are
  128/256²), captured one face per frame, mipmapped with `GenerateMipmap`, and refreshed when the
  camera crosses a 16 m origin cell, the environment revision changes, or 30 s pass (a compromise
  between the official 2 s cadence and the six-scene-pass cost). It only supplies the environment
  and ambient fallback while `uEnvironmentMapCount == 0`, so regions with reflection probes keep
  their existing look. To stay within the ES 3.0 16-sampler budget the fallback reuses
  `uEnvironmentMap0`'s sampler unit (free while no region probe is bound) rather than adding a
  seventeenth sampler; `uDefaultEnvironmentEnabled`/`uDefaultEnvironmentMaxLod` select the cube and
  its roughness mip. Ambient uses `sampleEnvironment(direction, 0.9)`, i.e. the radiance cube's
  blurred end as the diffuse approximation (a true irradiance convolution remains open). Also
  relaxed the probe-capture flexible-rebuild guard: it still waits for the canonical rebuild after a
  frozen clock (fixture determinism), but live captures no longer require a completely idle flexible
  mesh — live Ahern previously captured zero region probes because the dynamic mesh rebuilt
  continuously. Diagnostics: `frameLoop.defaultProbe` (`enabled`/`ready`/`mipReady`/`face`/
  `captures`/`pending`), `/input action=defaultProbe` (`enabled`) for A/Bs, and the default probe
  reports a `renderer` event when a cube completes. Fixture: captured six faces with mips, and the
  six-view regression passes unchanged because the fixture's region probe still takes precedence.
  Live Ahern (no region probes): the cube completed within ~9 s while the scene was still streaming;
  enabling/disabling it changed 472,480 sampled pixels (mean 59.8) and visibly lifted the night
  scene's ambient/reflection level; the captures counter reached 12 (a second six-face refresh had
  run) during the session. 1,133 Avalonia tests pass (new default-probe sampler-budget test
  included).

- [x] **Non-finite material transforms: render fix and /batches robustness (2026-12-13).** While
  profiling live Ahern, `GET /batches?kind=flexible` returned a serialization error instead of rows:
  39 flexible batches (all worn by one resident) carried a non-finite TextureEntry repeat, and
  System.Text.Json refuses NaN/infinity. The root cause is also a rendering bug — `ToWorldMaterial`
  copied the raw `ScaleS`/`ScaleT` into `WorldSurfaceMaterial`, so those faces' UVs became NaN in the
  shader. `ToWorldMaterial` now clamps a non-finite repeat to 1, offset to 0 and rotation to 0;
  `ApplyPbrOverride`/`OverrideTransform` sanitize non-finite LLSD glTF scale/offset/rotation against
  the previous material value, so malformed material overrides cannot produce NaN UVs either. The
  `/batches` diagnostic now sets a per-row `nonFinite` flag and emits sanitized zeroes for bound/material
  values instead of failing the whole response, so an agent can still fetch the batch list and locate
  the bad geometry/material. Live verification: the same Ahern flexible list returned 238 rows with
  0 `nonFinite` batches after the fix (39 before); the endpoint is usable for flexible-batch analysis
  again. Unit test `NonFiniteTextureEntryTransformsAreSanitized` pins the neutral transform; 1,134
  Avalonia tests pass.

- [x] **Probe diffuse irradiance convolution (2026-12-13).** The official reflection manager renders
  a separate irradiance cube in its 12-pass update cycle and ambient samples it; this port previously
  approximated it with the radiance cube's lowest mip (a directionless average). The world shader is
  exactly at the ES 3.0 16-sampler limit, so an extra irradiance sampler is not available. Instead,
  after a captured probe's six faces are mipmapped, a dedicated convolution program copies level 0
  into a scratch cube (sampling the captured cube while writing a different texture) and then
  cosine-convolves it into the three smallest mip levels of the captured cube itself: 64
  cosine-weighted hemisphere samples per output texel, sampled at a blurred LOD
  (`topLevel - 4`). Ambient calls `sampleEnvironment(direction, 0.9)`, which lands in those levels, so
  it now receives direction-aware irradiance (up-facing surfaces see sky, undersides see ground)
  without a new texture unit; rough reflections also sample the convolved end, which is close to the
  radiance blur they expect. The convolution runs for region probes and the default probe, has its
  own FBO/program/scratch cube, and is skipped when the context cannot compile it. Diagnostics:
  `/input action=probeIrradiance` (`enabled`, default true) and `frameLoop.probeIrradiance`
  (`enabled`/`available`/`programCompiled`/`updates`/`lastMs`); note that toggling it does not restore
  a cube's old mips, so an A/B needs a `recaptureProbes` after each toggle. Fixture verification: the
  program compiled and ran for both the region and default probe, and an off/on A/B with forced
  recaptures changed 3.6% of sampled pixels (mean 3.186) with no artifacts. The irradiance change
  invalidated the stored render baselines, which were re-saved after visual review; the six-view
  regression then passes (default mean 0.160, water 0.159, mask 0.218, hud 0.217, reflection 0.000,
  beam 0.022). 1,135 Avalonia tests pass.

- [x] **GPU stage averages and quality-scaled shadow PCF (2026-12-13).** GPU timer queries
  (`EXT_disjoint_timer_query`) were already implemented and toggleable, but only the instantaneous
  last sample was exposed, which is dominated by scene streaming and is useless for effect-by-effect
  A/Bs. `BeginGpuStage` now accumulates per-stage totals and sample counts into the same reset window
  as the CPU timings; `/status.renderer.gpuStagesAverage` (and the `benchmark` action's
  `gpuStagesAverage`) reports the means, `gpuTiming.samples` the per-stage counts, and
  `resetPerformance` clears both CPU and GPU windows. Live Ahern confirmed the queries work through
  ANGLE (`usingExt:true`, begins/results counters advancing) and exposed the current split: at
  Balanced quality roughly 11-18 ms GPU scene versus 20-30 ms CPU scene, with shadow-map rendering
  under 1 ms GPU. The world shader's shadow PCF was a fixed 9-tap 3x3 kernel for the directional
  cascades, both spot slots and the point light; it now takes `uShadowTapCount`: 3 = 3x3 (9 taps, the
  High/Ultra default), 2 = a 5-tap cross (Balanced/Low default), 1 = single tap (diagnostics). The
  loop shape is unchanged and the unused taps `continue` before their texture fetch, so only sample
  cost is removed; `SetShadowTapCountOverride` plus `/input action=shadowTaps` (`taps` 0-3, 0 =
  quality default) enables live A/Bs, and `shadowDrawStats.tapCount`/`tapOverride` report the mode.
  Averaged live A/Bs at Balanced: at equivalent scene sizes, 5 taps saved ~1.4 ms GPU scene versus a
  single tap, and 9 taps cost ~1.7 ms more than 5 (a ~3 ms spread from 9 to 1); the CPU scene and
  draw counts did not change. A live capture showed no shadow artifacts, and the six-view fixture
  regression (quality pinned to High, still 9 taps) passes unchanged. 1,136 Avalonia tests pass
  (new shadow-tap shader test included). Further CPU-side draw reduction remains the dominant lever
  in crowded Ahern (scene CPU 20-30 ms for 570-770 visible batches).

- [x] **Depth of field (2026-12-13).** The official viewer has `RenderDepthOfField` (default off)
  implemented in `LLPipeline::renderDoF` with `deferred/cofF.glsl`, `postDeferredF.glsl` and
  `dofCombineF.glsl`; this client had no DoF at all. Ported the three passes:
  - **CoC**: reconstruct view-space depth through the inverse scene projection, convert the camera
    circle of confusion with the official `focal_length² / (f-number · (subject − focal_length))`
    model (`CameraFNumber` 9, `CameraFocalLength` 50 mm, `CameraFieldOfView` 60° reference), clamp
    to `CameraMaxCoF` (10 px) and store `sc/maxCof*0.5+0.5` in alpha.
  - **Bokeh blur**: the official circular sample loop (`dofSample`/`dofSampleNear`, weights
    `0.25 + r + g + b`, rotary perturbation) at `CameraDoFResScale` (0.7), sampling the full-res CoF
    texture with normalized pixel offsets.
  - **Combine**: mix sharp and blurred by `abs(a*2−1)*maxCof*resScale²`, with the official
    four-sample transition band; `debug` shows the CoC map.
  The subject distance follows the camera focus point (alt-zoom target / avatar focus) with the
  official 0.5 s smoothing; diagnostics can pin a focus distance. The effect runs in the official
  order — the post pass writes the LDR image into the DoF input, the CoC/blur/combine chain follows,
  and a standalone FXAA pass (or SMAA) consumes the DoF result before presentation; when AA is off
  the combine writes straight to the window. (The first port ran DoF after AA; that was corrected the
  same day to match the official `renderDoF` → FXAA/SMAA order.) Persisted `WorldDepthOfField` (default false), Preferences > World
  "Use depth of field", diagnostics `/input action=dof` (`enabled`, `focus`, `autoFocus`, `fnumber`,
  `focalLength`, `maxCof`, `resScale`, `debug`), and `frameLoop.dof`
  (`enabled`/`available`/`autoFocus`/`focusDistance`/lens/frames/lastMs). Fixture verification: the
  three ES 3.00 programs compiled, the CoC debug map showed the expected depth ordering (far sky
  ~0.35 at f/2, closer wall darker), a wide-aperture capture (f/2, maxCoF 16) changed 10.2% of
  pixels versus DoF off (mean 4.37) with no artifacts, pinned focus reported
  `autoFocus:false, focusDistance:4`, and DoF combined with SMAA rendered correctly. The default
  f/9/50 mm lens produces the subtle effect the official defaults imply. The six-view regression
  passes with DoF off (the default and baseline state); 1,137 Avalonia tests pass (new DoF shader
  source test included).

## Start-up: shader program binary cache (2026-12-16)

- [x] **The world program took 10-40 s to link on every start.** ANGLE translates GLSL ES to HLSL and runs the
  D3D compiler at link time; the ~116 KB world fragment shader dominated (`Slow shader program link.` events
  showed 10.3 s idle, 32 s under load, and the pre-parity build was the same order). `GlProgramBinaryCache`
  stores every linked program with `glGetProgramBinary` (retrievable hint set before the link; file write off the
  render thread) under `%LOCALAPPDATA%\LibFopSLop\viewer\shader-cache`, keyed by GL_RENDERER + GL_VERSION and
  the exact sources, and loads it with `glProgramBinary` on the next start (rejected binaries are deleted and
  rebuilt). Fixture: first frames after `selectWorld` 11.9 s cold -> 0.7 s warm; 19 programs load in ~9 ms;
  render regression byte-identical with the cached binaries. `frameLoop.shaderProgramCache` reports the counters.

### Protocol flakes under parallel load: fixed (2026-12-18)

- `BalanceQueryRequiresNewOwnPureReplyRatherThanAckOrCachedState(timeout)` advanced the fake clock before the
  receive loop applied reply 1006; it now waits on `ObservedBalance.PacketSequence` (1006 repeats a transaction id,
  so it raises no event).
- `ExplicitSelectionBatchesByRegionPersistsAndDeselects` (and `SessionTests.Objects.cs:369`, same pattern) waited
  for the active region's ObjectChangedEvent and then the neighbour's. The two circuits are processed
  independently, so under load the neighbour's event came first, was skipped by the first wait, and the second
  wait timed out (`OperationCanceledException` at the 30 s watchdog). Both now use `ExpectObjectChangesAsync`
  (any order). Three full-solution runs clean afterwards.

### Static fragment pack cost: material hashing, not arrays (2026-12-18)

The open item said per-object fragment arrays (packed bytes, face slots, indices, runs) contended across build
workers, with summed pack time varying about 3x. London City, 60 s from `selectWorld`, sampled builds
(`agent-temp/dv2/pack.ps1`):
- New `meshBuilds.lastStaticPackAllocBytes` and `lastStaticPackGcPauseMs`: pack allocated about 9 KB per
  object, and GC pauses overlapped only 33 ms of 2.2 s of pack time, so the arrays were not the cost.
- Offline, `CreateStaticObjectGeometry` packs at 35-90 ns per vertex on 1 or 8 threads, even while retaining
  400 MB. Live it was 137 us per object, more than tessellation itself.
- A temporary live split (alloc, write, runs, bounds, materials) gave 50, 239, 114, 27 and 2,679 ms for 930k
  vertices. The materials phase hashed each face material up to three times with the generated record
  `GetHashCode`, which visits ~55 fields (336 ns offline, ~1 us live): 1.66 s for ~776k materials.
- Fix: `WorldSurfaceMaterial` caches its hash per instance (`CachedHashCode`) and the static-pack blend/mask
  variant hashes (`StaticPackHashes`). The cache slot compares equal and hashes to 0, so record equality is
  unchanged, and a `with` clone recomputes because the slot records its owner. The assembly merge-key
  dictionary uses `CachedHashComparer`. `WorldMaterialHashCacheTests` cover it.
- Result: pack 137 -> 41 us and object loop 259 -> 145 us per tessellated object. The runs were not throttle
  matched (processor performance 62% vs 111%), but pack relative to tessellation in the same run fell from 1.12x
  to 0.39x. What remains of pack is the vertex write and run scan.

### Worn animesh live check: placement, prim scale and joint overrides (2026-12-19)

Checked on badcoder's "Tiny Donkey Companion (Add)": a mesh pet worn on Avatar Center (point 40) at
(0, 0.73, -1.02) with prim scale (0.63, 0.40, 0.88), ExtendedMesh flag 1 and a 99-joint full rig with alternate
inverse binds. Compared with the official viewer's capture (`agent-temp/meshpet/meshpet.jpg`), three bugs showed:

- **The prim scale squashed the skin.** Rigged vertices were placed with `scale * rigid * root`.
  LLControlAvatar::matchVolumeTransform never applies the prim scale. For an attachment it puts the control avatar root
  at `joint_pos + joint_rot*obj_pos` with `obj_rot*joint_rot` (`llcontrolavatar.cpp:176-197`). For a region object it
  puts the root at `vol_pos` with `bind_rot*obj_rot` (`:203-246`). Worn animesh now uses `rigidLocal * root`. Region
  animesh uses `SecondLifeCoordinates.ResolveAnimeshRootTransform`, which applies the bind shape's unscaled rotation,
  then the object's rigid transform. The donkey went from a stretched stick figure to its proper shape.
- **The wearer took the pet's joint overrides.** `CollectAvatarJointOverrides` took every worn rigged mesh, so the
  donkey's 98 bone positions (mPelvis at 0.165, …) rebuilt badcoder's skeleton: a hunched child-sized avatar. Attached
  animated objects affect only their own control avatar (`llvoavatar.cpp:6723-6727`). The new
  `WorldSceneObject.IsAnimatedMesh` (from ExtraParams ExtendedMesh) marks the root, and
  `MainViewModel.IsInWornAnimatedLinkset` keeps the root and its children out of the wearer's overrides and their
  signature. The wearer now has 0 overrides.
- **The animesh pose had no overrides of its own.** The control avatar applies its root volume's overrides
  (`llvoavatar.cpp:6698-6708`). The animesh pose now uses
  `SecondLifeJointOverrides.Build` over the root mesh, cached per playback until the mesh or skin changes.
- Result: the donkey stands on the ground 0.73 m to badcoder's left at about hip height and animates (99-joint
  palette, 1 animation loaded), as in the official capture. `/animesh` rows gained `missingAnimations`,
  `hasPlayback`, `paletteUpdates`, `skinnedBounds` (skeleton space) and `attachmentWorldPosition`. `/object` gained
  `extendedMeshFlags` and `scene.isAnimatedMesh`.
- Tests: `AnimeshGeometryTests.WornAnimeshSkinsWithoutThePrimScale`,
  `RegionAnimeshSkinsWithoutThePrimScaleAndTurnsByTheBindShapeRotation` and
  `AnAnimatedWornLinksetIsLeftOutOfTheWearersJointOverrides`.
- Also changed: region entry no longer clears every animesh playback. The clear-and-reseed reseeded the same set, and
  it would have dropped every signal if the reseed threw before the session counted as connected.
- Gotcha: a viewer that has not had `selectWorld` runs no animation tick (`timers.worldViewVisible` false,
  `animationTicks` 0), so an animesh looks stuck with `paletteUpdates` 0.


### Native heap growth while the world loads (D6, traced 2026-12-19)

- [x] **D6. Native heap growth while the world loads.** Impact **low–medium** (investigate; needs heap tracing).
  The process's main Win32 heap is ~270 MB at the login screen (driver, ANGLE and Skia start-up) and 540–570 MB
  after three minutes in London City. GL buffers total only 75 MB (`/nativememory` `glBuffers`), so ANGLE copies
  of our vertex/index buffers are not the cause. Candidates: ANGLE per-program state for the shader variants,
  driver command/staging memory for texture uploads, Skia glyph caches. Attribution needs the WPR heap provider
  (built into Windows; enabling heap tracing for a process needs an elevated prompt). **User approved WPR heap
  tracing with an elevated prompt (2026-12-19).**
  Traced 2026-12-19 (`wpr -heaptracingconfig` + `-start Heap`, 7 min London City, 11 GB ETL under
  `D:\temp\libfopslop`; scripts in `agent-temp/d6`; `xperf -a heap -symbols -images/-frames/-stacks` with
  ntdll/CRT/driver frames culled). WPR heap *snapshots* deadlocked the viewer during login; use tracing.
  - **Start-up heap was the Intel driver's shader cache.** 556 of 949 MB outstanding came from the driver
    (`igd10um64xe.dll`) inside Avalonia's one-time `D3D11CreateDevice` (`AngleWin32EglDisplay.CreateD3D11Display`).
    The per-application cache `%USERPROFILE%\AppData\LocalLow\Intel\ShaderCache\1ad62570…` had grown to 190 MB
    because every shader edit adds variants and the driver never evicts. Start-up heap: 621 MB with that file,
    67 MB with it moved aside, 86 MB after one London City session rebuilt it (8–10 MB file). Development churn
    only; a player's cache holds one version's shaders. Fix on a dev machine: delete that file (the old one is in
    `D:\temp\libfopslop\shadercache-backup`).
  - **Load-time growth remains: 115 MB at connect → 686 MB after 4 min in London City** (warm 10 MB cache, 26 FPS;
    1st run on an empty cache reached 786 MB). Outstanding by module in the trace: Intel driver ~116 MB outside
    device creation, ANGLE 113 MB, coreclr native 78 MB (scales with the 2.8 GB managed heap), `igdgmm64` 31 MB,
    `igc` shader compiler 26 MB, Skia 17 MB (glyph caches ruled out), `d3d11` 8 MB.
  - Our callers into ANGLE/driver: `UploadCompressedTextureLayer` 50 MB in 308k live allocations and
    `UploadCompressedTexture` 43 MB in 146k (~160–300 B each: ANGLE's D3D11 backend keeps an image object per
    level × layer written, plus driver per-subresource info in `igdgmm64`), `GlProgramBinaryCache.TryLoad` 8.6 MB,
    shadow-arena/shadow draws 5.8 MB, `DrawElementsRouted` 6.4 MB. Two unknown-module allocations of 40 MB and 11 MB
    (`0x7ff8f0253826`, likely ANGLE's own allocator) need symbols.
  - Follow-up (same day, no new trace needed): the 308k array records are ANGLE images created per layer × level
    when `TexStorage3D` allocates a page (page creation runs inside `UploadCompressedTextureLayer`). London City
    after 4 min: 101 pages, 10,320 layers of capacity, 6,010 written; 85,630 layer-levels allocated against 50,207
    written, so ~3.6 small allocations per layer-level and ~20 MB of the 50 MB sit in never-written capacity. Not
    worth a page-sizing change on its own.
  - The 40 MB (one live of three growing allocations, 116 MB total) and 11 MB blocks are single retained ANGLE
    buffers allocated from a window-message dispatch; coreclr's two 51 MB blocks are GC bookkeeping that scales with
    the managed heap. Free space inside the heap: 437 MB committed vs 377 MB allocated in a later run.
  - Conclusion: after the shader-cache start-up bloat, the load-time native heap is spread over per-resource driver
    and ANGLE state (textures, buffers, programs) plus GC bookkeeping; no leak or single fixable owner. Runs vary:
    437–686 MB committed after 4–5 min in London City. Levers if memory gets tight: fewer live GPU textures (texture
    budget) and a smaller managed heap (fewer large-object-heap buffers).

## Lite mode, seventeenth round (2026-12-25): LM5, LM14

- **LM5.** Preferences, World has the lite mode box. It is applied after everything else in the window: turning it on remembers
  the graphics settings just saved, turning it off brings the earlier ones back (fixture: draw distance 96 > 64 > 96, tier 1 > 0 > 1).
- **LM14.** The detail level works with the dynamic resolution off. A second `DynamicResolutionController` with its scale fixed at 1
  (`_fixedResolution`, `/status` `dynamicResolution.fixedScale`) takes the same GPU queries and feeds `LiteDetailController`. Fixture,
  `gpuStress ballast=60`: detail 1 > 0, back to 0.75 within 15 s of head-room.
  Without timer queries frames over 2.5 times the target for 2 s take one step down (`slow-frames`); a step up then waits 20 s, because
  it is a try. Twice the target is no evidence: the fixture runs at 28-38 ms intervals with 1.5-2.5 ms of GPU work (compositor lock).
  Fixture with `source=cpu`, `ballast=9` (58-159 ms frames): 1 > 0.875 > 0.75 > 0.625.
- The `dynamicResolution` action no longer demands `source`.

## Object cache clean-up (2026-12-25, part of LM8)

Ahern with three neighbours held 204 thousand rows in memory for about 27 thousand real objects: rows never left the files.

| Ahern sign-in, 30 s | rows in memory | restored from cache | asked for again |
|---|---|---|---|
| before | 203,975 | 11,149-11,360 | 2,379-3,241 |
| after | 26,849-27,256 | 13,506-13,513 | 9-10 |

- The misses: a `KillObject` for an object that is not live deleted its row just before the simulator named it (see
  `protocol-notes.md`). The roots went, and their children could not be restored without a parent.
- Temporary and worn objects are not stored. A killed root takes its children's rows.
- Rows record the day they were last sent or confirmed. Reading a file (`ObjectDiskCache.SelectUsable`) drops rows older than 30 days,
  second rows of one object, rows without their parent, and all but the newest 40,000. Rows from before get a week.
- A region whose circuit closed leaves memory 60 s later, once saved (`Release`): Ahern to Sandbox Island, 226 > 22 thousand rows.
- Writes cut off by an ended process left `.tmp` files for ever: 96 files, 436 MB here. Deleted after an hour.
- `/status` `objectCache` has `regionsInMemory` and `rowsInMemory`.

## Lite memory, materials and held textures (2026-12-25, part of LM8)

London City (128, 128, 25), lite, about two minutes after arrival, `tools/heapwalk --types`:

| | live heap | `WorldSurfaceMaterial` |
|---|---|---|
| before | 724 MB | 260,476 (105 MB) |
| materials shared | 736 MB, 181 MB of it held textures | 39,144 (16 MB) |
| held textures let go of | 618 MB | 40,601 (16 MB) |

- *Materials.* `LoadRenderMaterialAsync` and `LoadRenderPbrMaterialAsync` rebuilt every face of an object (up to 45) when its
  material arrived, past `WorldSurfaceMaterialInterner`. Now through `WorldSurfaceMaterialInterner.Map`: once per run of equal faces, shared.
- *Held textures.* `LiteVisibleUploads` keeps textures nobody has drawn waiting with their decoded chain, and its trickle hardly
  runs when frames are late: 1,781 textures. Under memory pressure they now let go of it (`HeldPayloadSeconds`).
- *Reloads.* A texture whose pixels had to be loaded again (any mode, for example after a GPU eviction) waited for a fixed 5 s timer
  even when they came back at once. It now uploads on arrival (`_textureReloadWaits`, `visibleUploads.reloadsArrived`). Looking at a side
  of London City not seen before: 34 to 87 textures missing, all there after 1 to 2 s; until then those faces are plain, which is why
  the pixels stay while memory is not short.

## Long run and what kept old scenes alive (2026-12-26, part of LM8)

*Long run.* A viewer (outside lite, about twelve avatars) stood in Ahern for two hours, `/memory` and its handles read every two minutes.
Handles rose from 1,409 to about 1,900 in the first 24 minutes and stayed there (1,872 to 1,916). Generation 2: 212 MB at 24 minutes, then
between 241 and 292 MB, 274 MB at the end. No leak seen. That build was older than the fixes below.

`tools/heapwalk` on it found objects of old scenes:

- *Idle helper threads.* `WorldHelperThreads.HelperLoop` never ends, so the last work stayed in a local variable of it until the thread got
  another one, with the scene and the avatar build it was for. The idle ones are a stack: the least used kept theirs longest. The work now
  runs in a method of its own (`RunOnce`). Test `AnIdleHelperKeepsNothingOfItsLastWork`, which fails with the old loop.
- *Caches by object id.* `_textureDemandPositions` and `_renderMaterialCache` were emptied only on entering a region: 1,961 objects that
  were gone or replaced after 100 minutes. `RemoveFromRenderScene` takes them out of both; a scan that ran meanwhile can add one again, which
  its end sorts out. Live: 15,020 entries for 15,020 objects.
- *After leaving a region* (not one next to it, those stay in the scene: Dore and Ahern are neighbours) the scene was let go of, but nothing
  collected it: the compaction asked for is skipped, because its measure is free space, which exists only after a full collection.
  `MemoryBudget.NoteRegionReleased` has one run in the background after 30 s.

One trip each, Ahern to Sandbox Island, world view shown, 210 s after the teleport:

| | heap | committed | gen2 collections since Ahern |
|---|---|---|---|
| before | 842 MB, rising | 1,308 MB | 0 |
| after | 385 MB | 1,169 MB | 3 |

## Avatar build scratch and unused committed memory (2026-12-26, part of LM8)

- *Scratch.* The pool of work-unit scratch (`s_unitScratchPool`) kept one set per worker, up to about 30 MB each, for the whole
  session; 146 MB in 5 sets was seen in Ahern. `PoolDemand` counts how many are rented at once, and every 5 s the pool lets go of those not
  needed together for 30 to 60 s; all of them go with a view that is out of sight for long. Live in Ahern: 4 sets, 29 MB after 30 s, one set of
  6 MB from 60 s on, and still one after 195 refreshed avatars, so nothing is rented in vain.
  `/memory` `renderer.pooledOverlayUnitScratchBytes`, `pooledOverlayUnitScratchDropped`.
- *Unused committed memory.* The quiet round compacted only when the large object heap had 128 MB of free space in it. Regions the
  collector emptied and keeps are not in that figure: after Ahern to Sandbox Island 1,168 MB were committed for a heap of 385 MB. 512 MB of
  that are now worth a compaction too, at a quiet moment only (`QuietUnusedWorthwhileBytes`). A crowd in view needs about 250 MB.
  The same trip, one each: committed 298 MB instead of 1,169, working set 1,631 MB instead of 2,125, 210 s after the teleport.

## Clothing textures and the chat-only mode (2026-12-26, part of LM8)

- `SecondLifeSelfWearableService` kept the decoded textures of the worn clothing for the appearance editor, about 38 MB, and the compositor
  18 MB of skin images, from sign-in on. Both go after a minute without use. Live with NopBot in Dore: head, upper and lower body composed by the
  editor with one slider moved were the same files, byte for byte, before and after a release; not released while the editor was open for 70 s.
- The decoder's buffers were trimmed only by a drawn frame, so never in a chat-only session. `MemoryBudget` does it now, every 10 s.
- A quiet round compacts for 128 MB of unused committed memory too, if that is at least the size of the heap.
- Chat-only session in Ahern: live managed data 198 > 123 MB; one quiet compaction, committed 290 > 191 MB, working set 826 > 728 MB,
  later 761-772 MB. The whole viewer there: about 2.1 GB. A smaller draw distance saves nothing in this mode, the region sends the same objects.

## Disk and idle memory (2026-12-26, part of LM8)

- The folder of linked shader programs was never emptied: 744 MB in 4,036 files after ten days of development, and for a player another set with each version or driver. Now 128 MB and
  60 days without use. Live: 3,243 files (645 MB) deleted, a session asks for 35 programs, all 34 that were there before still loaded from it.
- The two large caches did not look at the disk. They leave 4 GB free now (`DiskRoom`). Live in Ahern with empty folders and a pretended reserve: decoded textures stopped at 121 to 126 MB of the
  allowed 128, the plaza was complete. The downloads reached only 60 MB, so their smaller limit has a unit test for the sum and was not seen live.
- Chat-only session in Sandbox Island: 0.9 to 2.2% of a core, private memory 637 MB, after the quiet compaction 503 MB (84 MB managed). About 200 MB of that are the Intel driver's own shader cache of this
  development machine; the sign-in form alone takes 381 MB with it. Nothing to gain without the driver.

## Textures start at the size they need (2026-12-26)

A texture the demand scan had not seen yet started in bucket 0: in front of everything that was sized already, and whole. While a region streams in that is a steady flow, so about 1,000 of 6,000 textures
were fetched and decoded at 1024 px for some 200 that needed it. `MainViewModel.FirstTextureBucket` now gives them the bucket the scan would, from the object that asks (position through its parents, size, view cone); a texture
without an object starts at bucket 2. The own avatar's attachments, the sky and terrain still load in full at once.

London City 128/128/25, NopBot, empty caches, 180 s in the world view, one run each (the crowd differs a little):

| | data in all | whole textures | decoded at 1024 px | decode allocations |
|---|---|---|---|---|
| before | 703 MB, still rising | 1,975, 591 MB | 1,141 | 1,772 MB |
| only for objects within 24 m | 577 MB, still rising | 1,521, 471 MB | 999 | 1,475 MB |
| all objects | 322 MB, 295 MB of it in the first 60 s | 841, 182 MB | 246 | 956 MB |
| all objects, saving data | 209 MB | 372, 86 MB | 0 | 583 MB |

The rule for 24 m was not the cause (175 loads). Pictures after 180 s look the same as before; saving data is visibly softer on the ground.

Textures behind the camera now start small, so a turn asks for more upgrades: 350 for half a turn. Two at a time took about 30 s; `UpgradeConcurrency` 8, nearest first, takes 12 s, and the view is as good as at the end after 3 s.
`loadTimeline.textureUpgradesPending` counts what waits.

## Textures of far objects held back outside lite (2026-12-26, LM3b, tried and removed)

An object further away than the draw distance and half of it again (32 to 128 m) loaded no textures until it came nearer. London City 128/128/25, empty caches, 180 s, one run each: 314 MB in all without it, 346 MB with it,
6,110 and 6,284 textures decoded, and the median texture arrived after 43.5 s instead of 16.3 s (the runs differ too much to say why). Only 37 objects were ever held back: the simulator sends what is within the draw distance and little
more, so there is nothing to save by distance. What is loaded and never drawn is near but small, hidden or worn; only waiting for the mesh, as lite does, would reach it, at the price of plain surfaces first.

## Shapes that failed in the queue, and assets of avatars that are not drawn (2026-12-26)

Found with the new diagnostics action `idleTextures`, which counts what is loaded and never drawn. London City 128/128/25, about 65 avatars, empty caches, 180 s in the world view, NopBot.

- **A shape's 45 s limit included its wait for a slot.** In a crowd thousands of worn shapes queue for 8 slots, so at 45 s all that still waited failed together (2,287 in one second), each counted as a bad connection and narrowed the
  download window, and the three retries of `RetryMissingWornGeometry` were used up while the first request still waited: 18,867 retries in three minutes, and 33 avatars that stayed incomplete for the whole visit. The limit is now per
  transfer, a shape on its way is not asked for again, the nearest waiting shape goes first (`AdaptiveDownloadGate`, `DownloadUrgency`), a teleport drops the old place's queue (`WorldGeometryAssetService.DropWaiting`), and the
  lane of worn shapes grows from 8 to 24 while transfers are quick. Now 0 to 34 retries, no failure.
- **The first 4 KB of a mesh asset hold more than the header.** Of 1,972 assets the coarsest level (and the skin) lay whole in them for 74%, the next for 61%, the third for 29%. They are read from there
  (`SecondLifeAssetMeshDecoder.TakeBlock`; the official viewer does so through its cache, `mLodInCache`, `llmeshrepository.cpp:2042`), and a header on disk is used for another level instead of being fetched again. About 3,000 of
  4,700 blocks in a visit needed no request.
- **Only the nearest 24 other avatars are drawn with what they wear**, the rest are stand-in figures, but everyone's shapes, materials, textures and bakes were loaded. Beyond the nearest 32 (one that was near stays until 40) they now
  wait until the avatar comes nearer (`MainViewModel.FarAvatars.cs`, `WorldScene.DressedAvatars`); their particles and lights still load. Their flexible parts, which hung beside the stand-in figure outside lite mode, are left out too.
- **Textures of faces that do not exist.** A TextureEntry decodes to 45 faces whatever the object; about 480 textures belonged to faces past the last one (`WorldVolumeMeshBuilder.TexturedFaceCount`; `llvovolume.cpp:2101`).
  This caught only part of them: eight faces are assumed for a mesh whose shape is not here yet. The next section has the rest.

| run | data in | textures decoded | whole files | decode allocations |
|---|---|---|---|---|
| before | 350 MB | 6,878 | 794, 202 MB | 1,122 MB |
| before | 350 MB | 6,482 | 802, 200 MB | 1,098 MB |
| existing faces only | 345 MB | 6,423 | 826, 196 MB | 1,033 MB |
| all of it | 332 MB | 5,305 | 759, 195 MB | 918 MB |
| all of it | 284 MB | 5,133 | 707, 161 MB | 864 MB |

As many textures were drawn as before (3,544-3,779 uploads before, 3,613-3,810 after). Jumping the camera 88 m into the crowd, 26 heavy avatars at once: every shape there after 84 s with 8 slots, after 53 s with up to 24; the
textures of the nearest 14 after about a minute. That jump is the price of not loading ahead.


## Textures of a mesh wait for its shape (2026-12-26)

`idleTextures` still counted about 475 colour textures of faces that do not exist and about 170 of invisible faces after the round above (same place and method: London City, about 70 avatars, empty caches, NopBot).

- A mesh's textures and material documents are asked for when its shape is in the scene (`MainViewModel.QueueSurfaceAssets`, `IsShapeMissing`): only the shape says how many faces there are, and nothing shows before it.
- A face with alpha 0, no glow and blending (`WorldSurfaceMaterial.IsFullyTransparent`) asks for no textures until an update makes it visible. A legacy material cannot make it opaque (`ApplyLegacyMaterial`), and a PBR
  material asks again once applied. The price: something a script fades in for the first time loads its texture only then.

| run | textures asked for | decoded | uploaded | decode allocations | data in |
|---|---|---|---|---|---|
| before | 5,372 | 5,478 | 4,076 | 1,014 MB | 344 MB |
| waits for the shape | 4,878 | 4,904 | 3,999 | 1,000 MB | 402 MB |
| and no maps for unseen legacy materials | 4,624 | 4,651 | 4,135 | 923 MB | 417 MB |
| the same again | 4,614 | 4,666 | 3,996 | 964 MB | 336 MB |

About 15% fewer textures decoded for as many drawn. **No saving in data is shown:** texture bytes on disk stayed the same (210 to 229 MB), and the total follows which avatars were near (19 to 83 MB of shapes a run; one high level of
detail is up to 4.7 MB).

Does the wait delay pictures? Two pairs of cold starts, back to back, with a temporary switch; textures uploaded after 10, 20, 30, 40 and 55 s:

| run | 10 s | 20 s | 30 s | 40 s | 55 s |
|---|---|---|---|---|---|
| waits, 1 | 155 | 478 | 1,002 | 1,452 | 1,894 |
| does not wait, 1 | 120 | 408 | 731 | 1,026 | 1,559 |
| waits, 2 | 135 | 250 | 437 | 594 | 852 |
| does not wait, 2 | 23 | 60 | 121 | 222 | 521 |

Not later in either pair. The second pair was slower as a whole, so how much sooner is not settled.

## Memory over many teleports (2026-12-26, checked, nothing to fix)

One Release viewer (NopBot), 18 teleports to and fro between Dore and Sandbox Island, about 45 s in each place, `collectGarbage` before each
reading. MB of live heap / private bytes, then handles / threads, for every arrival of the last 16:

| place | heap | private | handles | threads |
| --- | --- | --- | --- | --- |
| Dore, first of 8 | 622 | 1128 | 1298 | 60 |
| Dore, last of 8 | 632 | 1152 | 1316 | 57 |
| Sandbox Island, first of 8 | 380 | 1096 | 1367 | 64 |
| Sandbox Island, last of 8 | 360 | 984 | 1305 | 59 |

Between the two the values went up and down without a trend. Small caches still filled (avatar geometry 0.8 to 2.0 MB, then level). Before the
first teleport Sandbox Island took 294 MB: the caches are empty after a start, so compare from the second visit on. Not covered: crowds, and
hours of standing in one place.

## Geometry arenas held twice (2026-12-26)

Forty minutes were planned in one place (Ahern, 15,000 objects, 12 avatars, a full collection every five minutes), 31 were run: live heap 526-585 MB from minute 10 on, following the
number of objects, no cache grows. Hours were not run. But the process held 2.1 GB, 850 MB of it neither heap nor GC. The new census of textures and buffers by owner (`/nativememory` `glBuffers`) against the
sizes of the allocations showed every arena buffer twice (104, 46, 34 and 17 MB), and both arenas a third full.

- ANGLE (Direct3D 11) has a buffer that is written before it was ever drawn from in memory of the processor, and keeps that beside the one of the graphics card. Every later partial write takes the
  whole buffer through it. Counting on ANGLE to drop it after some draws did not work for the avatar arena (twelve invisible draws after the copy: still two).
- `glCopyBufferSubData` goes straight to the graphics card only if the target has memory there, which it gets with its first draw. `MoveArena` makes new buffers, draws one triangle without colour and
  depth from them, then copies: one copy each. Static arena: with the frame after it was made or grew. Both: after 30 s without a write, into a size of contents + 1/8.
- Writes go through a buffer of their own size (`WriteArenaRange`). That was rejected on 2026-12-15, because the stall moved into the next draw; the arena had not been drawn from first then. Draw distance
  40/200 m four times over, alternating, 3 runs each without the warm-up run: vertex write 0.42-0.51 -> 0.12-0.24 ms, 99 % of the frame intervals 47-52 -> 33-34 ms, frame after an upload 8.2-11.4 -> 6.6-8.3 ms.
- "Other" private memory in Ahern after a minute or two: 1,000-1,180 -> 740 MB. `verifyStaticArena` finds no difference, the render regression passes before and after settling.
- Left: a repack of the avatar arena (somebody arrives and there is no room) writes the old way and has two copies until the next quiet 30 s.

## LM7: a colour-animated attachment (2026-12-26, already mended)

LM7 said that a worn prim with a fading face rebuilds its avatar's whole fragment. The material refresh of AR9 took care of
it: in Ahern such an item caused 48 refreshes in 100 s, no rebuild and no upload; each takes ~4 ms on a worker and allocates
~0.6 MB. What still rebuilds everything is a changing body: AR16.

## Ultra-lite: the still world, the world layer, the mode (UL1-UL3, 2026-12-27)

London City, lite, 930 x 853 window, 60 FPS, `perf-ab.ps1` with 3 interleaved rounds; how it works is in `viewer.md`.

| what | GPU busy | render CPU | process CPU | draws |
|---|---|---|---|---|
| UL1, still camera, off -> on | 6.32 -> 4.16 ms (-34%) | 6.01 -> 4.12 ms (-33%) | 85 -> 53% (-35%) | 865 -> 154 |
| UL2, camera turning 15 degrees/s and moving 1 m/s, 4 slices | 7.15 -> 5.50 ms (-23%) | 6.70 -> 5.63 ms (-12%) | noise | 612 -> 211 |
| the same, 8 slices | 7.43 -> 4.85 ms (-35%) | 7.15 -> 5.12 ms (-27%) | 109 -> 77% (-27%) | 748 -> 222 |
| UL3, the whole mode against lite, same camera | 7.29 -> 5.35 ms (-26%) | 6.92 -> 4.93 ms (-27%) | 112 -> 85% (-24%) | 734 -> 170 |

- Bound beforehand by skipping the static list (`opaqueStaticExperiment mode=3`): GPU -31%, render CPU -27%.
- Still picture against the real one: mean difference 0.20 against 0.18 between two real ones; the same share of pixels changed.
- 4 slices, not 8: at 30 FPS or less a picture of 8 slices would be up to half a second old. Warp checked with a frozen picture
  (`layerFrozen`) up to 0.4 m and 5 degrees away, and in a sweep of 45 degrees/s: no holes, soft texture at most.
- With tone mapping off lite draws straight into the window; both need the scene target, so they ask for it.
- The offline render regression passes. Water, a render scale of 0.9 (`gpuStress`) and the switch were tried; not tried: a region
  crossing, and a real old computer.

## Ultra-lite: the processor, standing camera (UC1 in part, UL6 in part, 2026-12-27)

London City, ultra-lite, sampled stacks over 20 s (`dotnet-trace`, `ui-thread-profile.py`), then `perf-ab.ps1` with 3 rounds.

| what | before -> after |
|---|---|
| layer seasoning off: render CPU a frame, GPU busy | 3.79 -> 2.11 ms (-44%), 4.18 -> 3.73 ms (-11%) |
| 30 frames a second at rest: process CPU | 54 -> 27% of a processor; GPU 3.6 ms x 60 -> 3.9 ms x 30 |
| detail scan / attachment capture on the UI thread, per 20 s | 413 -> 95 ms / 358 -> 176 ms |
| UI thread in all, per 20 s | 7.0 -> 2.5 s |

- Seasoning (writing array layers ahead of use, on in lite until now) had taken 21.3 s of UI-thread time for 2,069 layers, most of them in some 45
  shapes with one or two textures each; 41 uploads had used one. Earlier measurements already showed no change in hitches.
- Going from 30 back to 60 frames: 58 in the first half second of a camera movement.
- Tried, no use: hiding the controls that lie over the 3D view (the composition thread stays within its noise of 0.4-1.1 s in 8 s).

## Ultra-lite: loading on two processors, sculpt maps, the animation tick (UC1, UC2 in part, UL6, 2026-12-27)

London City from a warm disk cache, ultra-lite, `DOTNET_PROCESSOR_COUNT=2` and an affinity of two, first 90 s: 29 FPS (the cap at rest),
45-54 s of processor time: UI thread 15-16 s, JIT 6.7-7.9 s, window composition 5.6-6.2 s, thread pool 7-13 s, avatar animation 3.7-4.5 s.

- The profiler's samples count time, not work: a thread that lowers its priority is made to wait at once, so `set_Priority` had 1,922
  samples on the way down and 7 on the way up. `WaitForFrameWindow` waits on purpose. What is left of the static cell builds is
  spread over dozens of methods, none above 5%.
- Sculpt maps are kept finished on disk (`SculptMapDiskCache`, 16 kB for 64 x 64, 128 MB at most). 474 of them from this machine's cache:
  1.1 s of processor time to decode in a process just started, 0.45 s once compiled, 0.02-0.03 s to read finished. In a whole sign-in
  that is below the noise (thread pool 7.3 and 11.1 s with, 7.4 s without; a fourth run was throttled and does not count).
- Animation tick, 53 avatars with 1,134 worn parts, about 2 of them posed a tick (`agent-temp` script, 4 interleaved rounds):

| what | lite | ultra-lite |
|---|---|---|
| worn objects grouped anew every tick -> only after a new capture (`avatarParallel reuse=`) | 1.58 -> 1.06 ms | 1.66 -> 1.16 ms |

  Without a switch, so not compared alone: avatars listed once instead of six passes over all worn objects, the placement dictionary
  handed to the scene instead of copied, bone offsets of a shape kept with its pose buffer (`SecondLifeSkeletonShape`), helper threads
  from 4 avatars on instead of 2. The "Avatar animation" thread in a resting scene: 0.5 -> 0.2 s in 10 s; the process 27 -> 22-24%.
- UL6 asked for a lower rate for far avatars: they have had one all along (every 2nd, 4th and 8th tick from 8, 24 and 48 m).

## Ultra-lite: a moving camera (UC1, UL7 in part, 2026-12-27)

London City, 1062 x 973, `cameraSweep turn=15 speed=1 period=8`, 60 FPS.

- Window composition modes, GPU 3D use (viewer + desktop compositor): `lowlatency` 28-29 + 0.5%, `dcomp` 27-28 + 8%, `winui` 27-29 + 7%.
  `lowlatency` stays. The framework draws into a layer of its own and copies that, because the swap chain does not promise to keep the last
  frame (`ServerCompositionTarget.Render`, `needLayer`); no option changes that.
- Depth pre-passes tried again in ultra-lite: without the masked one +6% GPU, without both +8.9%. They stay.
- UI thread, profiler samples in 25 s (one run each, 6.7 s before and 6.0 s after in all):

| what | before | after |
|---|---|---|
| Nearby map: names shaped once (`MapTileView.ShapeText`) instead of twice in each of 10 drawings a second | 644 ms | 108-129 ms |
| detail scan: far objects sleep (`WorldFarObjectSleep`) | 604 ms | 308-355 ms |

- Detail scan, three interleaved rounds, one pass a second over some 15,000 objects of which 12,500 sleep: 9.8 -> 4.9 ms for positions and
  mesh detail, 4.0 -> 1.9 ms for texture demand.
- The search for drawn textures that are gone took its full 4 ms every second. It now asks the scene for them first and walks the objects only
  for one the detail scan does not know: 0-0.3 ms.

## Blended static faces of several textures in one draw (UC1 in part, 2026-12-27)

In an ultra-lite frame of London City 140 of 210 draws were blended static faces, 5,000 triangles in all: sorted runs split at every texture.

- Faces whose materials differ only in the base texture now share a run when their textures lie in one array page (`WorldBlendLayerKeys`). The
  slot by which a vertex finds its layer comes from the texture's id (runs mix cells) and sits in the three free bits of the byte the opaque
  merge groups use: 7 slots. A clash gives the texture a second key. It is written for opaque faces too; written only for blended ones, a
  texture that turned out to have alpha changed the vertices of its cell, which then had to be uploaded again.
- Lite mode also leaves the order open between surfaces whose distance differs by less than a tenth of it.
- Static blend draws, moving camera, three interleaved rounds (ultra-lite): 123 one texture each, 98 with pages, 48 with the open order, 41 with
  a fifth instead of a tenth. Scene draw time 0.95 -> 0.52 ms. Counted for 14 views beforehand: pages alone 79% of the draws, all blended
  textures in one page of one size 33% (with 1 m of open order); not built, it needs copies of the textures.
- `perf-ab`, pages and open order, four rounds, before the slots went from 32 to 7: lite render CPU 4.38 -> 3.98 ms (-10.7%, resolved);
  ultra-lite 2.51 -> 2.31 ms (-8.6%, one round of four without a gain).
- Pictures of standing views: pages alone are identical where nothing moves, the open order changes 0.03% of the values by more than 8 there.

## Meshes kept unpacked and sorted (UC2 in part, 2026-12-27)

Decoding the finest cached level of 1,201 meshes (1.06 M vertices, 1.64 M triangles) took 711 ms on one thread: 107 ms inflating, 530 ms
`WorldVertexCacheOptimizer`, whose result was the same at every visit and thrown away.

- `PreparedMesh`: the unpacked 16-bit numbers, bad triangles dropped, the rest sorted, faces behind one another with a fixed header. It replaces
  the asset's block in the `.meshblocks` file under the same name and is told from zlib by its first bytes, so old files stay valid and are
  rewritten one at a time as they are used. Skins likewise (names and matrices instead of LLSD). Every decode goes through it. Unpacking uses
  `Vector128` (SSE2, NEON; scalar otherwise) with the scalar formula's operations.
- Checked with SHA-256 over all arrays of 4,804 decoded levels of real meshes, before against after: all equal.
- Reading and decoding 166 finest levels (615,000 vertices): 407-483 ms -> 111-128 ms warm, 600 -> 180 ms for the first pass of a new process,
  allocation 125 -> 102 MB. Files 36.4 -> 49.9 MB for 1,500 meshes (+37%); the folder's limit went from 512 to 768 MB.
- The sorting loop without bounds checks (indices are verified once before): 530 -> 310 ms for the same meshes, same order. For first visits.
- Live, London City in lite, processor time 100 s after start: 67-78 s in four runs with prepared files, 74-112 s in five with files not yet
  prepared. Those were fresh copies (all but the first two), whose first opening costs too, so the gain of the format alone is not settled by it. Lite loads
  mostly the lowest levels: only 12 MB of the folder had been prepared after two visits.

## Avatar animation worker and avatar skins (UC3 in part, 2026-12-27)

London City with about 60 avatars: 2-3 of them get a new pose in a tick, yet every tick copied the transforms of all 3,700 worn things into two
dictionaries, compared one with the scene's, copied the other there, and grouped and signed the worn objects again whenever an avatar moved.

- `AvatarAttachmentFrame` has a version, `AvatarTransformTable` takes over only frames whose version changed and is filled anew when an object has
  to leave it (other avatars, other things worn, something the scene removed). The scene takes both tables by reference; two take turns.
- `CaptureAvatarForest` says whether anything but the avatars' own records changed; only then are worn objects grouped and the joint
  override signatures taken again. The animated-linkset test looks the parent up instead of searching all worn objects.
- Milliseconds per tick, old and new interleaved in one session, four rounds of 10 s each (`avatarParallel reuse=`): lite 1.63 -> 0.87, full
  mode 2.02 -> 1.44, every round resolved. The old side already has the scene's side of the change, so against the code before it the gain is
  larger (2.65 in an earlier session, not comparable one to one). Avatars copied per tick 57 -> 5. The same 3,711 worn things in the table either way, no
  further apart than two readings of the new way are from each other (people move).
- JPEG 2000 at sign-in was 15-18 skins of avatars, 1024 and 2048 px sources up to 2.4 MB, 200-500 ms each at 512 px. Lite mode now asks for 256 px,
  512 for one's own avatar and the three within 8 m.
- A texture or skin wanted smaller than it is stored comes from the smaller levels of the stored chain (`TryReadLargerAsync`) instead of a download
  and a decode: 426-486 textures per sign-in there. Entries written before the context reported its formats still have pixels, which
  are scaled along (without that 76 skins were decoded on the first visit, with it 21).
- Decode time in the first 70 s of a sign-in: 1.8-7.3 s in three runs before (other people each time); after, 4.0 s with no 256 px skin stored
  and 0.8 s on the visit after one. One run each, so an indication, not a measurement.

## JPEG 2000: files that break off, and only the start of a skin (2026-12-27)

- **Wrong pictures from partial files.** At a cut inside a packet OpenJPEG's non-strict mode drops every code-block whose newest data is missing, with
  all that earlier layers brought (`opj_t2_read_packet_data`: `numchunks = 0`). The files of Second Life begin a layer near 8, 32 and 128 KB, so a
  start of exactly 8 or 32 KB, which is what distant textures fetch, lost the blocks of the coarsest level. The port did the same. Now the block stops
  where it is (`DropsCutBlocks` false; the conformance tests ask for OpenJPEG's way). 225 real files at 128 px from 8 KB, mean error against the
  whole file (of 255): median 7.7 -> 1.3, worst tenth 57.7 -> 4.0, and longer starts are never worse than shorter ones any more.
- Previews stored until then (`*-preview.rgba`) are deleted at start-up; new ones are called `-start`.
- The fifth component of a skin (relief) is no longer decoded: nobody read it.
- Skins in lite mode read the first 64 KB for 256 px and 256 KB for 512 px instead of the whole file (0.7 MB on average, up to 2.5). Decoding at
  256 px: 14.7 ms whole, 9.3 ms from 64 KB, error median 0.2, worst tenth 0.9. The appearance service honours the range: of 79 skins 60 came in part, the other
  19 are smaller than that.
- Not the cause of slow decodes at sign-in: the JIT. The first 60 decodes of a new process take 1.18 s, 1.06 s with loops compiled fully at once.
- The first visit as a whole is not shown to be faster: how many textures are decoded after 60 s varied between 150 and 2,100 before as after, because
  writing the mesh cache holds everything up (UC4).

## UC4: pack files instead of a file per mesh, texture and asset (2026-12-27)

- Found on a first visit to London City with two processors: `MeshBlockDiskCache.WriteAsync` took 13.9 of 56 s of thread time in 25 s (`MoveFileEx` 6.0,
  opening 3.3, `CreateDirectory` 2.4). The download cache wrote every asset under one lock, SHA-256 included.
- `PackStore` (`LibFopSLop.Client`): files of up to 64 MB that are only appended to, an index in memory, a list at the end of a full file, a walk through the
  records where there is none (after a crash or a kill). Every record has a CRC-32C (`BitOperations.Crc32C`: the processor's instruction or a table). At the limit the
  oldest file goes as a whole; what is read from the oldest quarter of a store three quarters full is appended again first. Two processes write to
  files of their own.
- Used by all four caches: mesh blocks (a record per block, so nothing is read and merged to add one), decoded textures, downloads, sculpt maps.
- 3,000 real meshes (80 MB), two processors, three rounds: write 7.2-8.7 s -> 0.13-0.15 s (processor time 3.9-4.2 -> 0.14-0.20), read 0.19-0.32 -> 0.07-0.21 s.
- First visit, two processors, empty caches: 2,156 and 2,230 textures decoded after 45 s with none waiting (two runs); earlier the same day
  150-2,100 after 60 s. No build of the old and new code was run alternately, and the grid differs from run to run. File work is gone from the samples; JPEG 2000 leads.
- Files of the old layout (`OldCacheFiles`) move into the store when they are read and go first at the limit. The first sign-in after the change opened
  7,287 of them (1.2 s), the second 123.
- Limits are not applied when a store is opened but with the first write or `SetLimit`: the limit from the settings comes later than the opening.

## UC5: textures come coarse first (2026-12-27)

- The slowness was the order. London City on two processors, downloads and meshes stored, no decoded textures: of 3,200 textures 246 at 512 px took
  13.6 s of decoding and the skins 3-4 s, on the one background slot and first in line; 2,500 at 128 px, 7 s together, stood behind them.
- Lite mode (`WorldTextureAssetService.CoarseFirst`): while a region is entered, or 32 loads wait, a texture wanted at 512 px or more comes at 128 px
  from its first 8 KB. The demand scan sharpens those it knows; the others (terrain, worn things) follow on their own (`CoarseUse`). A skin likewise, from
  the start of the file already in memory. Everything that sharpens has low priority, so nothing without a picture waits for it.
- Run alternately, coarse / off / coarse: 23-24 s after the start 551-664 textures against 150, half of them at 38.3 / 47.7 / 29.6 s, 95% at
  42.4 / 53.9 / 33.7 s, everything sharp at about 60 / 55 / 52 s. The laptop's speed drifts between runs; the order of the two ways never changed in ten
  runs. Pictures taken at the same moment: nearly every surface has its texture, against half of them grey.
- 256 px too was worse: 5 ms coarse and 21 ms for the whole file later, against 9 ms from the start of the file, and sharp only at 66 s.
- Rejected: no pauses for frames and a second slot while the cover hides the world. Both processors were full, yet half the textures were there at 33.6 and
  34.5 s against 35.7 and 34.2 s without, and the last came later.

## UL4: average colours instead of grey (2026-12-27)

- The item asked for far buildings without textures. Looked at first (London City, ultra-lite, 2,688 textures, 140 MB on the GPU): 936 belong to surfaces of
  at most some 30 pixels, and those are 128 px already; opaque walls share their draws. Leaving such textures out would save an estimated 2 s of decoding on a
  first visit and 15 MB, and nothing per frame. Not built.
- What the average colour is good for is the time before the texture: `TextureColors` (id and colour, 20 bytes, 100,000 at most, kept on disk),
  `TextureColorPalette` (2,016 fixed colours, 252 where an array has only 256 layers, one pixel each in one texture array). A surface whose texture is missing draws with
  the layer of the nearest colour (`WorldViewport.TryGetBaseTexture`): no upload, no bookkeeping, and all of them share an array page.
- The colour comes from a 16 px decode of the first 1 KB as soon as the file is there. 874 real files, one thread, warm: 128 px from 8 KB 1.08 ms, 64 px 0.54,
  32 px from 2 KB 0.19, 16 px from 1 KB 0.11. For a texture out of the decoded cache it is read from the smallest mip level.
- Fetches no longer wait for decodes in lite mode (4,096 files or 32 MB may wait, before 48 files), and what waits is decoded in the order of its
  importance at that moment (`PriorityLine`), so that a turn of the camera counts.
- London City, two processors, downloads stored, run alternately with everything of UC5 and UL4 off: 95% of the textures at 39.3 -> 33.6 s and
  56.6 -> 42.5 s; 95% of the colours at 21-24 s. On the next visit all colours are known from the start.
- Not tried on a graphics chip whose arrays have only 256 layers.

## UL5: world meshes simplified by distance: measured, not built (2026-12-27)

- London City, ultra-lite, standing: 968 static batches within 64 m hold 402,316 triangles. Reducing every batch to at most 0.05 triangles per pixel it can cover
  would take off 27,417 (7%), to 0.1 16,692 (4%). A rough estimate from the bounding spheres (`agent-temp/feather/dens.py`), which overstate the pixels, so the true
  share is higher, but most of the triangles are large simple surfaces or already the creator's lower levels.
- What fewer triangles bring: `WorldVolumeLodBias` 1 against 0.5, lite, camera moving, `perf-ab -Ballast 6`, 3 rounds: static triangles in all 418 > 394
  thousand, GPU busy 14.8 > 14.4 ms (-2%), draws and render time within the noise of the moving view. In ultra-lite nothing (the world layer hides most of it).
- So up to a few percent for a clusterer pass over every mesh, a second cache and visible changes. Worn meshes were another matter (100 triangles per pixel).

## UC6: memory on a computer with 4 GB (2026-12-27)

- Ultra-lite in London City held 2.6 GB on the development machine: 547 MB of live objects in 1,266 MB of collector heap, 440-485 MB native heap (traced in D6),
  some 600 MB of graphics memory. The budget of a 4 GB computer is 2 GB (`LIBFOPSLOP_MEMORY_BUDGET_MB=2048`): there the level stays Elevated.
- Every 10 s that meant a round through all caches (53 MB released in 22 rounds) and a full background collection, 2% of the processor time used. Now the
  interval doubles when a round finds nothing: 10 rounds instead of 22 in 280 s, and further apart the longer it lasts.
- The largest single owner of live memory was the sounds: 69 decoded clips, 67 MB, 62 of them held by no source; the cache was not known to the budget. Now 19-26 MB with
  the small budget and 34-36 MB with the ordinary one (still under the 64 MB cap, where it used to end up). They come back from the disk cache: 405 sounds triggered, none failed.
- The heap after the first compaction: 605 > 456 MB, but the first figure is lite and the second ultra-lite, so not all of it is due to this.
- Not tried: a real computer with 4 GB, where the rest of the system competes for the memory.

## UL8: the skyline (2026-12-27)

- Ultra-lite ends the world at 48 m: a street in London City ended in bare sky, a view from a roof showed one house in the void. The objects beyond are known
  anyway (the simulator and the object cache give them): around the middle of the region some 1,700 with a radius over 5 m between 48 and 256 m, of 15,000.
- Not a renderer of its own but a longer distance for large opaque objects in the tests that exist (`WorldSkyline`): cell build, batch cull, geometry load of lite mode,
  far plane. The haze of the region's sky is independent of the draw distance, so nothing had to change there. The pictures look much like 192 m.
- Cost, London City, ultra-lite, camera moving, `-Ballast 6`, 3 rounds: at street level GPU busy +0.3 ms, processor within the noise; from 60 m up, where
  it fills the picture, render callback 1.65 > 2.20 ms, GPU busy 12.3 > 12.7 ms. Static triangles 425 > 509 thousand, graphics memory of the textures 112 > 135 MB.
- Trap: a texture without an entry in the demand list loads at full size. Leaving the skyline out of the list doubled the decodes at 512 px
  (247 > 512, 8.6 > 16.5 s). They now stand at the end of the list (`OffScreenPriority`): 240 against 277-285. Loading on two processors stays within the noise between runs
  (95% of the textures, of which there are 600-1,000 more, at 27-38 s without and 32-43 s with it).
- Under GPU pressure it goes first: below detail 0.8 the picture of the world layer took 128 draws instead of 881 in the view from above.
- A draw distance of 32 m with the skyline against 48 m: no difference that stood out from the noise, so 48 m stays.
- Aurora keeps one small mesh per region seen before (`far_objects.rs`); that would add regions beyond the neighbours.

## UL9: fewer draws for the skyline, rejected (2026-12-27)

- The merge census from 60 m up: 881 draws, 478 merge groups, 60 without an array layer. Gaps that break a run: 67 another texture shape, 38 another page. Letting a gap
  bridge over members of the skyline changed nothing (881). If everything of one cell and page that differs only in texture and tint were one draw, 701 would be left.
- The slices of the world layer take 14% of the UI thread with a moving camera, so half the draws would be some 3% of the program. Not worth larger cells for the skyline.

## The detail level sank while the camera stood (2026-12-27)

- Found with the census above: in ultra-lite the level went from 1 to 0 within 30 s after arriving with a standing camera, and stayed there until the camera moved.
  Frames at the resting rate were left out of the judgement, slow ones were not, so only the hitches of a loading region were ever judged and nothing let it recover.
  Draws of the world layer 866 > 17: most of the city was gone.
- Now ten slow frames in a row are needed. The same start holds 1.0, also with two processors; `gpuStress ballast=120` still takes it to 0 while standing,
  and it is back at 1 when the camera moves.
- The skyline has a hysteresis now (goes below 0.7, returns at 0.95): it came and went with each step around 0.8.

## The controls over the world keep a picture (2026-12-27)

- The compositor draws everything over the world again with each frame of it: five boxes, a button and the status line, with outlines, arrows and text. A quarter of
  its thread's time (`RenderDataStream.Visit` 720 of 3,107 ms, `DrawPath` 379).
- `BitmapCache` on each small one. `overlayCache` off against on, ultra-lite, London City, camera moving, 60 FPS, 6 rounds of 14 s: compositor thread 2.7 > 1.5 ms a frame, the
  whole process 9.7 > 8.3 ms of processor time a frame. Better in 5 of 6 rounds; two runs with nothing changed can differ by as much, so do not judge from one pair.
- Same picture at 150% display scale (`PrintWindow` of the viewer's window; `RenderTargetBitmap` does not use the cache), and a box whose value changes is redrawn.
- The detail scan was looked at too: 11,700 of 15,000 objects sleep, about 12 ms once a second are left. The contended lock in `Dispatcher.Signaled` is Avalonia's own post after each frame.

## World layer pictures that last (UL10, 2026-12-27)

A moving camera started a new picture of the static world every 4 frames, however slowly it moved, though each picture has a 7% margin and is
warped to the camera anyway. Now it lasts until the camera is 6 cm or 0.04 radians from the picture's own, and is drawn over 4 to 12 frames by speed.

- London City, ultra-lite, 60 FPS, `cameraSweep`, three interleaved rounds each (`liteMode layerKeep=`), scene time per frame on the UI thread:

| camera | before | after | pictures a second |
|---|---|---|---|
| turn 8 degrees/s | 1.25 ms | 0.65 ms | 15 > 3.4 |
| turn 20 degrees/s | 1.31 ms | 1.06 ms | 15 > 8 |
| 1 m/s, turn 5 degrees/s | 1.70 ms | 1.48 ms | 15 > 10 |
| 3.2 m/s, turn 10 degrees/s | 1.63 ms | 1.65 ms | 15 > 15 |
| 2 m/s, turn 60 degrees/s (with a limit of 10 cm) | 1.29 ms | 1.17 ms | 15 > 13 |

- Processor time of the whole program was too noisy (3 to 11 ms a frame in both states) to show it. GPU time was not measured.
- Picture at the limit against a fresh one, street level: a turn of 0.04 radians differs only in thin fences. A step of 10 cm broke a near fence and
  the edge of a half-hidden sign, so the limit is 6 cm. Walking gains nothing: it crosses 6 cm in about a frame.

## One uniform for the material values, rejected (UC1, 2026-12-27)

Texture transform, colour, flags, rotation, alpha cutoff and glow packed in one `mat4` instead of up to six uniforms.

- Uniform calls per frame 820 > 592 (350 draws, ultra-lite, moving camera). Fixture pictures passed.
- Time per draw that changes only uniforms (`perfTune profiling=true`, `autoTune.drawUniformWrites`, some 470,000 draws a run, old and new build
  alternating): 1.97 and 1.79 us before, 1.83 and 1.79 us after. Draws with a texture change 4.04 and 3.87 against 4.03 and 3.88 us.
  A larger uniform costs about what the smaller ones it replaces did. Taken out again.
- Runs of the two builds in full lite and at medium quality say nothing: the program was still loading (17 to 130 ms a thread and frame).

## Name tags in one draw, not built (UL7, 2026-12-27)

Measured by switching (`nameTags mode=`, `hoverText enabled=`, three rounds, ultra-lite, London City): one name tag 0.015 ms a frame, all floating
text 0.11 ms, the rest of the HUD stage 0.12 ms, of some 2.3 ms for all stages. What a profile showed under `DrawNameTags` is mostly floating text, and there
mostly the search for the visible ones. Not measured with many tags in view.

## Floating text too far away to show (UL7 in part, 2026-12-27)

Every frame worked out the place of every floating text of the region. One out of range is now passed over until the camera has come half the missing way,
for half a second at most (`HoverTextRest`, all modes; `hoverText rest=false` for a comparison; `/status` `hoverTextsKnown`, `hoverTextsResting`).

- London City, 145 texts of which 142-145 rest, camera moving, four interleaved rounds: HUD stage 0.232, 0.255, 0.454, 0.446 ms without and 0.172, 0.378, 0.383,
  0.378 ms with it. The laptop slowed down after the first round; three of four rounds gain 0.06-0.07 ms, one lost.
- The three labels in range at one place were the same in both states, with 130 of 137 at rest.

## Texture reads that fit (UC2, 2026-12-27)

A repeat visit to London City in ultra-lite read 550-600 MB from the decoded cache for some 3,000 textures in the first 30 s, of which the card got about 160 MB.
On this SSD that is 0.5-1.1 s of thread time in all; a hard disk would need several seconds for the bytes alone (not tried).

| step | MB per visit |
|---|---|
| before | 557-599 |
| entries with uncompressed pixels (400, some 1 MB each) lose them when read only for uploads; a size cut out of a larger entry gets its own | 338-368 |
| the same for those read during sign-in, before the graphics card has said what it takes (skins): remembered, done afterwards | 277-311 |
| lite modes read a texture at the size they upload, not at 512 px (`FittingReads`) | 186-193 |

- `FittingReads` alone, off / on / off / on after the entries had been written: 298, 292 against 186, 193 MB. Near and large surfaces at 512 px: 109, 107 off and 115, 128 on;
  graphics memory 165 against 163 MB. Same picture at street level.
- The first visit after the change writes the smaller entries (some 1,400 in all here). The old records stay in their pack file until the limit drops it.
- A reader that needs pixels (3 per visit) finds an entry without them and decodes the file again.
- An entry without a compressed chain is now written back with one. Coded for the leftovers, which turned out to have another cause; no such entry was seen.

## Name tags and particles nobody sees (UC1 in part, 2026-12-27)

All modes; the picture stays the same.

- **Tags**: every frame looked for the head of every avatar of the region through all their worn objects (6,500 for 53 avatars), with no tag in range. Now only for avatars
  within 40 m of the camera, the own one, and all when chat bubbles, "Show briefly" or a voice dot need it; the head attachments are listed once per refresh of the worn objects.
  London City, five interleaved pairs each: HUD stage 0.160 > 0.122 ms on the street, 0.309 > 0.250 ms beside a group; every pair gained. Tags drawn in quick alternation: 12.6 on average
  against 12.4, going both ways as people walked. (`nameTags near=false`.)
- **Particles outside the view** were collected, sorted, grouped and drawn like the others. Beside a crowd, camera turning, five pairs: particle stage 0.93-1.34 > 0.57-1.07 ms (typically 0.93 > 0.63),
  batches 32-39 > 2-22. Ribbons are kept, as one reaches to its neighbour. Only the main view draws particles, so reflections lose nothing. (`particleView enabled=false`.)
- The search for how far draw groups may ignore their order began at zero each frame, up to eight passes. It begins at half of what the last frame needed.

## Fewer particles in ultra-lite (2026-12-27)

- 1,024 instead of 4,096 (the official viewer: none on Low, 2,048 on Medium Low). Beside a crowd, four pairs: 3,040-3,390 against 760-850 alive, particle stage 0.57 > 0.21 ms, moving them 0.21 > 0.10 ms.
- With the official throttle a limit this low wiped out small effects: 20 particles became 1, 5 became 0 or 1, and a pair of glowing wings was gone from the picture, while the cloud of 572 kept 146.
  Hence the fair share: the largest number that lets all sources together fit 80% of the limit, some 35 here. The wings stay.
- What a source would have alive is computed (bursts, part count, life, distance throttle) and came out 30% high; a correction from the number really alive takes that up.

## Joined draws (UC1, 2026-12-27)

Lite and ultra-lite; the picture stays the same (viewer.md, "Joined draws").

- Why: a world layer picture of London City was 1,020-1,380 batches in 810-1,160 draws, but only 22-27 pairs of texture page and culling. 700-840 of the batches were
  kept apart by nothing but the placement of their texture. Now some 80 draws for 1,000-1,250 batches, and 50-80 by themselves (24-78 have no array page).
- Colour part of a picture on the UI thread, camera turning, six interleaved pairs from two views: 2.6-3.4 > 1.8-2.1 ms, every pair gained.
- Processor time (`ab-cycles.py`, ms a second, B - A with standard error). Ultra-lite, 90 pairs: process -31 +- 8, UI thread -14 +- 1.5, driver threads -26 +- 0.6, compositor +2.3 +- 0.5.
  The cleaned-up build again, 40 pairs: -33 +- 16, -16 +- 2, -27 +- 1, +4 +- 1. Lite, 40 pairs: -41 +- 13, -10 +- 3, -34 +- 3, +1.8 +- 0.8. GPU 27.7 against 27.5% (+- 0.4).
- Windows of 12-15 s with `thread-cpu.ps1` had first shown three of three pairs worse (6.9 > 8.7 s) and then no difference in 16: the laptop's clock. Hence `tools/ab-cycles.py`.
- Pictures without avatars, five views in each mode, off/off against off/on: the same share of changed pixels; the one view without movement differs by 1 of 255 at most.
- A material keeps its number when a cell is assembled again; otherwise one new material would renumber the vertices of the whole cell and upload them.
- No difference: a ring of 8 index buffers, `glBufferData` in place of `glBufferSubData`, dynamic usage. Leaving out the drawing altogether saves only 5 more on the UI thread and 3.5 in the driver.
- Taken out again for want of a gain: not binding the normal, gloss and occlusion maps that lite shading does not read (lite: UI thread -4.7 +- 3.0), and sorting by page alone.
- Not tried: another graphics chip or driver, a phone, arrays of 256 layers (more pages, so more draws).

## Joined see-through draws: rejected (UC1, 2026-12-27)

The material table for blended static faces as well, neighbours in the depth order sharing a draw by page and way of shading instead of by material.

- London City, camera turning, ultra-lite: 73-83 > 55 draws for some 210 faces. The depth order breaks the rest apart.
- `ab-cycles.py`, 110 pairs: UI thread -2.4 +- 1.2 ms a second, driver threads -2.6 +- 0.5, compositor +0.9 +- 0.5, process +5.3 +- 8.2 of 556. Lite, 90 pairs: -1.8 +- 2.2,
  -2.3 +- 0.8, -0.6 +- 0.6, process -4.1 +- 9.7. Under 1%, not worth a second way through the sorted list.
- The picture was right: with 25 snapshots in the order off, off, on, on no byte followed the switch. (Snapshots spaced unevenly in time had shown a false difference.)
- Kept: the table is looked through for changed rows only when something was written (`WorldMaterialTable.IsDirty`).

## Object cache files in binary (LM18 in part, 2026-12-27, every mode)

The rows of a region were gzipped JSON, written whole each time the region had been quiet for 5 s. Now a binary file in which each distinct shape, texture
entry, owner and set of extra parameters occurs once (`ObjectCacheFile`); objects read from it share them in memory. Not compressed, with a CRC.

| largest files here (Release build, best of 7) | gzipped JSON | binary |
|---|---|---|
| London City, 25,341 objects: size | 5.49 MB (36 MB of text) | 4.23 MB |
| read | 203 ms, 42 MB allocated | 10.5 ms, 13.5 MB |
| write | 142 ms | 12 ms |
| live in memory after reading | 18.7 MB | 13.1 MB |
| 19,891 objects: read / write | 160 / 116 ms | 5 / 8 ms |

- 25,000 objects have 448 shapes, 9,204 texture entries and 6,006 sets of extra parameters.
- All 310,968 rows of 41 files compared by field after a round trip: equal. 62.2 > 48.7 MB for all of them.
- Live: London City read the old file (18,376 hits, 64 misses), wrote the new one and deleted the old; the next start had 18,362 hits and 19 misses from it.
- With writes this cheap an append-only file is not worth its upkeep. A whole load on two processors was not timed again.

## First start without compiled shaders (LM18 in part, 2026-12-27, every mode)

The first start after an installation, a driver update or a changed shader waited for the whole world shader (131 KB of source), and then compiled some 35-60 variants
at 4-8 s of processor time each. "At most four at once" was four new ones per frame. Now a stand-in with lite shading alone, a limit on running compiles, the most wanted first
(`docs/viewer.md`, "First start"). London City, `LIBFOPSLOP_SHADER_CACHE=0`, warm asset caches, laptop.

| | before | after |
|---|---|---|
| world program at start, 8 processors | 14.8 s, window blocked | 0.43-0.48 s |
| full quality, 2 processors: longest frame | 15.1 s (also 12.6 and 6.5) | 0.26-1.5 s in three runs |
| full quality, 2 processors: variants compiling at once | 16 driver threads, 94 of 140 s of processor time | 1 |
| ultra-lite, 2 processors, 60 s | not measured | 29.0 FPS (cap 30), 49% of one processor, longest frame 200 ms; 13 variants ready after 11 s |

- The "before" of full quality had 20 of its variants still to compile, the "after" all of them. After: 20-29 FPS in the first 60-90 s, 49-71 s of frames over 33 ms: not smooth, but no freeze.
- Order: with the most wanted first, draws by the stand-in fell from 118,000 in 5 s to none after 59 s (14 of 37 variants ready). In order of arrival 473,548 stand-in draws in 90 s, and 17 of 60 ready.
- Fixture from no shader cache: the six regression views equal the baselines once nothing is pending (62 variants). `render-regression.ps1` now waits for that.
- Reflection probes are captured once and would have kept the stand-in's shading; found by the regression views.
- The first frame drew probes before lite shading was set and so compiled two full variants (1.2 s each) that lite mode never used.
- Not tested: a graphics driver without `GL_CHROMIUM_bind_uniform_location` (the old way is unchanged but for being called from `CreateWorldProgram`), another graphics chip, a phone.
- A trap: `WorldUltraLite` in a settings file counts only together with `WorldLiteMode`. A start with the first alone is a full-quality one.
  Even both together leave out what the switch in the menu also sets (quality level, render scale 0.75, shadows, FXAA and bloom off), so the two-processor row above is heavier than what users get.

## The world picture without copies on its way to the window (UL7, 2026-12-27, every mode)

Per frame the framework (Avalonia 12.2.1) copied the finished picture into a new texture (`GlSkiaImportedImage.CopyToNewTexture`), drew that into a layer as large as the
window, and copied the layer to the window's buffer. Now the window's thread draws from our own texture (`LentPictures`), and in the low-latency mode straight into a
swap chain whose buffers keep their pictures (`RetainedSwapChain`). See `docs/viewer.md`, "The picture's way to the window".

London City, ultra-lite, moving camera, 60 FPS, `tools/ab-cycles.py` way of measuring (random switching, thread cycles; ms of processor time a second):

| old to new | whole process | compositor thread | driver | GPU |
|---|---|---|---|---|
| same setting twice | +24 +- 26 | -1.5 +- 1.3 | 0.0 +- 1.1 | |
| low latency: lent picture alone | 557 to 501 (-56 +- 12) | 133 to 91 | 103 to 93 | 24.2 to 21.8% |
| low latency: both | 561 to 495 (-65 +- 10) | 144 to 104 | 101 to 92 | 26.1 to 22.0% |
| low latency: both, two processors | 532 to 481 (-51 +- 16) | 130 to 93 | 99 to 92 | |
| framework's default mode: lent picture | 653 to 556 (-97 +- 13) | not told apart | 114 to 99 | 25.5 to 21.8% |

- GPU as the limit (`gpuStress ballast` 12 / 24): default mode 47.5 to 50.6 and 25.4 to 26.5 FPS; low latency 58.4 to 58.8 (within the error) and 29.0 to 29.9.
- The swap chain alone, without the lent picture, only took GPU time off (-2.8 points) and cost the compositor 5 ms/s.
- Checked live: 60 resizes in 2 s, maximised, minimised for 5 s, tab changes, 20 switches of both ways, a pretended graphics loss of the view and of the window, a second window;
  a pretended failure went over to copies.
- Not tested: another graphics chip, 100% and 200% scale (this one is at 150%), two screens, a real device removal, systems other than Windows (they take the copies).
- `RetainedSwapChain` needs the framework's internal window surface factory, by reflection. When that is gone it reports so in `framePriority`'s `windowPresent.state` and the framework's own surface is used.

## Frames in between (2026-12-27, ultra-lite only, not official behaviour)

While the camera moves every second frame is made from the one before by its depth, with one full-screen pass (`docs/viewer.md`, "Ultra-lite mode"). London City, moving
camera (`cameraSweep`), random switching, +- one standard error:

| off to on | whole process, ms/s | UI thread | driver | compositor | GPU |
|---|---|---|---|---|---|
| 60 FPS, eight processors | 508 to 448 (-60 +- 14) | 210 to 165 | 93 to 73 | 93 to 98 | 23.2 to 16.4% |
| 60 FPS, two processors | 455 to 411 (-44 +- 17) | 204 to 168 | 85 to 67 | 85 to 89 (+4.6 +- 6.6) | |

GPU as the limit (`gpuStress ballast`; the ballast is drawn in whole frames only, as it stands for the cost of drawing the world, so these are an upper bound: a slow card also pays more for the
between pass than this one does):

| ballast | eight processors, FPS | two processors, FPS |
|---|---|---|
| 0 | 59.9 to 60.2 | 58.5 to 58.7 |
| 16 | 58.0 to 59.8 | |
| 30 | 29.2 to 51.5 | 31.2 to 55.4 |
| 60 | 11.6 to 21.8 | |

- Intervals: at 60 FPS the spread went from 0.6 to 1.4 ms; at ballast 30 from 14.2 to 7.7 ms; at ballast 60 whole and between frames alternate at about 49 and 16 ms (UL8).
- Pictures compared: a turn of 2.5 degrees with 0.22 m of movement (more than a usual step) against the real frame, walking with one frame of age, and walking into bushes on a picture several frames old.
- Not tested: a film of the motion judged by eye, turning the avatar while walking, flying, a vehicle (whole frames by rule, not watched), another graphics chip, a phone.
- A trap: a processor affinity set on a viewer that was started for eight processors is not a two-processor test. Its frame threads keep their high priority and busy-wait for each other
  (25-34 FPS, 1,170-1,430 ms/s, with this feature on or off). Start with `DOTNET_PROCESSOR_COUNT=2`, then set the affinity to 5 (two cores; 3 is one core with two threads).

## The world layer's slices in the frames in between (UL8, UC1, 2026-12-27, ultra-lite)

Whole frames carried the live scene and a slice of the layer, frames in between almost nothing. Now the slices, with the scan that begins each picture, are drawn in the frames in between
(`liteMode betweenLayer=false` for the old way). London City, moving camera, 60 FPS, eight processors:

| graphics time of a frame, ms | p10 | median | p90 | p97 | mean |
|---|---|---|---|---|---|
| slices in whole frames | 0.38 | 0.45 | 3.01 | 3.56 | 1.51 |
| slices in frames in between | 1.28 | 1.56 | 1.93 | 2.18 | 1.60 |

- Totals did not change: whole process +1 +- 14 ms/s, driver +2.4 +- 0.8, compositor +2.2 +- 1.1, GPU 17.7% both. Render callback p95 3.81 to 3.18 ms, but p99 4.97 to 5.59 and another sample had p95 3.82 to 4.05:
  no clear gain on the processor.
- `gpuStress ballast` shows no difference (40: 33.0 and 32.1 FPS), as its load is in whole frames only. The unevenness it shows (49 and 16 ms at 60) is of its own making for that reason;
  holding frames in between back to even it out would leave the graphics card idle meanwhile, and was not tried.
- Same picture: a layer drawn in either kind of frame, shown from a camera at rest, against the real thing: mean difference 5.1 (between) and 5.9 (whole); two real ones 0.15.
- **UC1 closed**: the start of a layer picture (scan and depth) fell from 440 to 154 ms in 20 s, as there are half as many pictures; the UI thread from 4.2 to 3.5 s. Under 1% of a processor is left to win.
- **Looked at and left alone: pausing sound outputs that play silence.** The sampling profiler showed 440 ms in 20 s for the two WASAPI threads; thread cycle counters show 5.7 ms/s, 1.3% of the process.
  Bluetooth and HDMI outputs may sleep without a stream and swallow the start of the next sound. Trust cycle counters, not `dotnet-sampled-thread-time`, for threads that wake often and briefly.
- The avatar animation and flexible builds keep their own clocks (about 30 Hz), so frames in between waste nothing there.
- Where the time goes now, ms/s of 456: UI thread 169, compositor 107, driver 81, thread pool 47, avatar animation 19, static cells 10, background GC 8, sound 6, JIT 4.

## Cut-out textures (2026-12-27, ultra-lite only, not official behaviour)

See-through drawing was the largest part of the graphics time in ultra-lite (about half of the scene's), and it is drawn anew in every whole frame. Many of those faces have a texture that is
nearly all solid or clear, but not enough for the official 1-bit rule. They are alpha-tested now (`docs/viewer.md`, "Ultra-lite mode").

| London City, blended static faces / draws in view | before | after |
|---|---|---|
| four directions | 216 / 63, 230 / 83, 110 / 37, 502 / 135 | 175 / 48, 121 / 37, 45 / 18, 300 / 80 |

| moving camera, 60 FPS, 8 pairs | street | trees |
|---|---|---|
| graphics time of the scene, ms a frame | 1.279 to 1.027 (-0.252 +- 0.003) | 1.587 to 1.550 (-0.036 +- 0.007) |
| of which see-through | 0.446 to 0.175 | 0.321 to 0.276 |
| whole process, ms/s | 461 to 454 (-7 +- 15) | 432 to 440 (+8 +- 13) |
| driver threads, ms/s | -5.0 +- 1.1 | -1.2 +- 1.0 |

- Trees of Second Life's own kind were alpha-tested before, so a wood gains little. Pictures before and after are hard to tell apart; window frames are a little crisper.
- Not tested: places with much lace or hair-like mesh, avatars' unrigged attachments up close (the rule holds for them too), ETC2 on a real phone (only the block arithmetic, by a test).
- **Texture uploads looked at, nothing changed.** 358 ms in 20 s of UI-thread time, a minute after arrival: textures kept back until a drawn face asks for them. Each is uploaded once, nothing
  is evicted. 0.85 ms for a chain of some 50 KB, in ANGLE's path for compressed layers, which makes a staging texture for each level; the known way round it, seasoning, cost more than it saved (above).

## Skewed and flickering things in ultra-lite (2026-12-27)

Reported: trees flicker, fences, lamps and letter boxes lean with the camera or lose parts, a column trails. Four causes:

- *The search began at the horizon only.* Two or three steps from there miss a thin thing close by. Now also from the nearest depth around, and from between.
- *Every second frame was softer.* It is resampled twice, a whole frame once. Seen only with `frameBurst`, as a screenshot is always of a whole frame.
- *Quality stayed at the minimum at rest*, as the controllers were not fed there.
- *A torn fence is the creator's medium model*, in the exact drawing too (UL11).

| camera 2 m/s and 20 degrees/s, patches clearly unlike the exact picture | before | after | exact twice |
|---|---|---|---|
| street, 12 FPS / 25 FPS | 21.2% / 9.1% | 3.0% / 3.8% | 0.0% / 0.0% |
| trees, 12 FPS / 25 FPS | 37.6% / 24.7% | 18.6% / 9.5% | 3.9% / 0.0% |

| flicker of crispness (second difference over frames, patches of 16 pixels), 60 FPS | exact | before | after |
|---|---|---|---|
| trees, walking / and turning | 1.72 / 2.50 | 3.92 / 4.87 | 2.46 / 2.81 |

Cost, graphics time a frame: street 1.55 to 2.12 ms, trees 1.86 to 2.23, column 1.37 to 2.13, of which the filter 0.12-0.22. (Taken before frames in between searched the middle distances too beyond 5 cm,
which at 60 FPS and a walk they do not reach.)

- The map in one large reduction (729 reads a pixel) cost 0.4 ms more than in two small ones and a spread.
- Rejected: a fixed limit of 12 cm on one picture (3.3 ms a frame); 0.6 and 0.35 times the measured limit (no better until nearly every frame is whole); accepting only places within 1 pixel (thin bars dotted);
  filling holes in steps (repeats the lamp once a step). Leaf thinning and cut-out textures were not the cause.
- Traps: `gpuStress` drives quality to the minimum, which looks bad by itself; warm up before the exact burst, or it shows another detail level; switching `nearSearch` for a measurement shows the old faults.
- The window's own share of the graphics time (about 1.35 ms a frame at 17% load) was looked at: without the world picture and the present 0.45 ms less, the rest mostly a clocked-down chip's fixed cost. Nothing
  worth changing; not measured at full load.
- Not tested: judged by eye in motion, another graphics chip, a phone, a real slow computer (low frame rates were simulated).

## A cheaper map of near depths, whole railings, the detail scan's repeats (2026-12-27, ultra-lite)

- **UL10, the map.** A tile of 16 by 16 pixels reads 16 of them, one in each row and column, instead of all in two passes: the map from 0.24 to 0.10 ms a frame (all stages, street 2.11 to 1.97 ms, trees 2.27 to 2.06).
  The picture is as good: patches unlike the exact picture, old and new, mean of 4 bursts: column 12 / 25 FPS 4.0 / 5.1% and 4.1 / 4.8%, trees 21.4 / 11.0% and 22.7 / 10.0%, street 11.0 / 6.2% and 10.7 / 5.2%.
  Single bursts differ by up to 2 points: take several.
- **UL11, railings.** A finer mesh level of up to 8 KB replaces the coarser one the official rule picks. London City: 473 of 4,681 loads, about 370 KB more to fetch once, 497,000 to 600,000 triangles in the scene (avatars
  differ by a few thousand); graphics time of the scene in a street +0.1 ms a frame, trees and column no difference beyond that between sessions. With the whole world drawn in every frame (two sessions each):
  street 2.84 to 2.80 ms, trees 4.38 to 4.60, column 2.66 to 2.86. 4 KB left the railing in question torn.
- **UC4, closed without a change.** `meshLodDrops` counts what far, undressed avatars wear, once a scan; `DeferAssetsForFarAvatar` turns each away. 0.4 ms in 15 s standing, 2.0 ms walking.

## Cell arrays that fit, and copies nobody needed (2026-12-27, LM19)

Two processors, ultra-lite, London City, camera at 8 m/s (`agent-temp/feather/trav.py`, `pab.py`).

- **Cell arrays.** `StaticCellBufferPool` gave out only arrays of exactly the length asked for: 123 of 1,016 MB retired were used again. The vertex and index counts now stand beside the arrays (`VertexCount`,
  `IndexCount` of `WorldStaticCellGeometry`, `WorldStaticCellLayout`, `WorldPickTable`), new large arrays are rounded up by an eighth at most, and a rent takes the shortest that has room, up to half as long again:
  1,743 of 2,346 MB. **Never take a count from the length of such an array**: what lies behind the count is another cell's. After 10 s without a rebuild the pool lets everything go (it can hold 128 MB, and 256 MB pending).
- **Sorted blend faces** point into the cell's own indices instead of a copy (`StaticBlendFaceTable.Indices`).
- **Whole lists for one question:** each material message made a list of every object on the interface thread to find one (32 MB in 26 s); terrain checks took a snapshot of the scene; `HashSet.UnionWith` on an emptied set
  takes over the other's small tables, so the active texture set grew anew each time; the Nearby map indexed every part instead of the roots.
- **Mesh levels:** with the finer level where small (UL11) a mesh was read at two levels; the level is chosen from the header now (`MeshBlockDiskCache.TryRead` with `chooseLod`).
- **LLSD:** one strict UTF-8 decoder instead of one a string, and repeated map keys come from a table of 256.

| first visit, 11 s each, new session, mean of two | reuse off: allocated / collection stops | on |
|---|---|---|
| north | 2,208 MB / 512 ms | 2,108 MB / 573 ms |
| west | 1,025 MB / 246 ms | 780 MB / 187 ms |
| east | 1,118 MB / 256 ms | 748 MB / 163 ms |

Traced over ground seen before (two traverses, 26 s): 2,741 to 1,211 MB, of which large objects 1,224 to 597 MB (one trace each, the amount of work differs between them).

- **Not shown: smoother movement.** Hitch time off 3.5 / 2.9 s and on 2.1 / 5.3 s (north), the last at 37 FPS with the laptop slowed down. A first pair of single runs looked like 3.0 to 0.8 s and was chance.
- The graphics card's copy of 232 cells (57 MB) equals the arrays (`verifyStaticArena`); no array was given out while in use (`lifetimeViolations` 0).
- `WorldMeshClusterSimplifier` shows 118 MB in a first-visit trace: its pools filling for the first time, not waste.

## Textures past ANGLE, maps nobody reads, and meshes stuck at their lowest level (2026-12-27, LM19)

Ultra-lite, two processors, London City, new session with three first-visit traverses (`agent-temp/feather/dtab.py`).

- **Textures past ANGLE** (`DirectTextureWriter`). `textureWriteBench`, 256 px BC1 chain: through ANGLE 0.55 ms the first time and 2.3-2.7 the second; directly 0.12 and 0.013-0.025. 1024 px: 0.9-1.3 / 3.8 to 0.25 / 0.05-0.08.
  Finding a page's texture costs 0.2-0.28 ms once. The active texture unit must be set for it: from the cached one a third of the pages were not found in some sessions.
- **Maps nobody reads.** Lite's shading has no normal, specular, roughness or occlusion maps, but they were loaded: 1,271 to 88 data textures, graphics memory 531 to 476 MB, disk reads 625 to 560 MB.
- **Both together, three pairs of sessions:** upload time 7,070 / 7,349 / 8,400 to 787 / 2,969 / 802 ms (the second had a page that was not found, since fixed). Hitch time north 2.3 / 3.5 / 2.3 to 1.6 / 2.0 / 2.2 s, west 0.7 / 1.1 / 1.4 to
  0.7 / 1.2 / 0.6, east 0.9 / 1.0 / 0.9 to 0.5 / 0.7 / 0.9: a tendency, no more; later sessions with it had 2.6, 0.8 and 1.8. Stutter on two processors is mostly collections (LM19, (5)).
- **Meshes stuck at their lowest level**, an old fault in every mode, seen as a fence without its lattice, a parasol of sticks and one quad. The band against flicker between levels (10%) held a rising mesh at the level it *had*:
  one at level 0 that came near in one step and landed in the band under level 3 (tangent 0.25-0.26) stayed at 0. A mesh rises at the official boundary now, and the band is on the way down only.
  Tree trunks missing at 30-35 m are how those meshes were made: the level the official rule picks there has none.
- **Cells with something high in the sky** kept the detail they were built with: the distance was taken to the cell's centre, 623 m up for one with an object at 1,200 m. Measured at the cameras' own heights now (`IsCameraCloseEnough`).
  Found by reading; the pictures did not show it.
- Traps: `/objects?near=` compares positions inside their region, so it lists the neighbours' objects too (113 "missing" shapes were 140 m and more away); `/pick` takes window units, a screenshot has 1.5 times as many pixels here;
  `/cells?stale=1` answers whether built cells are up to date.

## What a detail step costs, and shapes kept finer on the move (2026-12-28, LM19 (6))

Ultra-lite, two processors, London City, three traverses of 11 s and the same three again (`agent-temp/feather/repab.sh`). The network was poor (sign-ins failed for minutes), so there are few pairs.

- **A level asked for is not a change.** The request alone (`GeometryLod`) marked the cell and was part of the object's key, so a step built the cell and the object twice, the first time with the shape it had. Only the mesh counts now
  (`StaticGeometryUnchanged`, `StaticObjectCacheKey.GeometryIndices`).
- **Levels made of the same block share their mesh** (`LevelsWithSameBlock`, `ShareWithOtherLevels`): where lite takes the finer level, or a mesh lacks one, the step to it read and decoded the same bytes again.
  Both together, first pass: geometry loads 4,987 / 6,196 to 2,768 / 4,764 / 3,838 / 3,459, objects tessellated 20,800 / 21,300 to 17,900-19,400. Second pass: no difference (about 3,000 loads, 19,000-20,000 objects).
- **Textures asked for twice.** The repair scan runs right after the reload queue is emptied and found those textures missing still; it also started the ones held back until the detail scan had sized them, at a guessed size.
  Repairs per reload 1,573 of 1,671 to 346 of 7,754. What it saves in decodes was not measured (the session to compare with lost its region).
- **A prim sent again unchanged** came with an equal face list in another instance and counted as changed. The stored list stays now (`AddOrUpdate`). Hardly any tessellation came from it (1-7 of 17,000).
- **Why objects are tessellated** (`staticTessellationReasons`), per pass: mesh of another level 6,000, prim at another detail 6,500, came into range 6,500, everything else under 100.
- **Tried and removed: shapes kept finer while the camera moves**, put right after two seconds at rest (meshes in the detail scan, prims and sculpts in the cell build). Second pass: tessellated 20,000 to 10,800, mesh loads 2,800 to 440.
  But the static mesh held 1.43-1.64 million triangles in place of 0.59, and the first pass allocated more. Only shapes up to 128 triangles: 13,000-14,000 tessellated, triangles +0-29%.
  And the time said it is not worth having: **19,000 tessellations are 0.7 s of the 16-18 s of processor time** of a pass, cells put together 1.1 s; with it 0.65 / 0.90 s and 1.1 / 1.0 s. For the same reason a store of
  tessellated objects that left the range was not built. Count milliseconds (`staticObjectMsTotal`, `staticAssemblyMsTotal`), not objects.
- Where it stands: a pass runs 55-60 FPS at about 40% of one processor, with 0.1-0.7 s of hitches in 11 s. No single method stands out in the sampled time; the static build as a whole is about a tenth.
- Trap: a script that searches the status for a name finds the first of that name (`detail`, `materials` exist elsewhere), which sent this round after the wrong cause for an hour.

## Ultra-lite on one core (2026-12-28)

London City, camera moving 8 m/s, runtime started for two processors, affinity changed while running (`agent-temp/feather/thr.py`).

- Two cores 48.7 FPS (first flight after the sign-in), one core with its two hardware threads 55.1, one hardware thread 48.7. Standing 28-31, which is the rest rate. Ten seconds of flight take 8.4-12.3 s of processor time: interface thread
  3.4-4.4, compositor 1.0-2.3, graphics driver 1.3-2.0, pool 1.3-2.7. An older dual-core has room for it.
- On one hardware thread the interface thread is runnable without a processor 42% of the time, mostly behind the driver's threads (normal priority) and the compositor (its own).
- `DOTNET_PROCESSOR_COUNT=1` is no test of a slow machine: the runtime then takes the workstation collector, 468 young collections in place of about 65, 3 GB of working set and 8-10 FPS with the interface thread idle in the gaps.
  No machine that matters has one processor. Limit the affinity and leave the count at 2.

## Smaller texture pages in the lite modes (2026-12-28, LM8)

- Texture array pages double up to 64 MB, so the last page of each shape is half empty on average, and a new one must fit the texture budget (512 MB in lite) as a whole. The lite modes stop
  at 16 MB (`WorldTextureArrayAllocator.LitePageBytes`, `PageByteLimit`); the other modes keep 64 MB.
- London City, ultra-lite, two processors, told it has 4 GB (`DOTNET_GCTotalPhysicalMemory=0x100000000 LIBFOPSLOP_MEMORY_BUDGET_MB=2048`), six flights of 11 s a session, four sessions each, order 64 16 16 64 16 64 64 16.
  After the second round: unused page memory 165-273 MB with 64 MB pages, 58-80 MB with 16 MB; textures evicted 3,656-4,442 against 11-57; pages 74-88 against 97-99.
- The working set does not show it: 2.2-2.5 GB either way, and it swings by 0.7 GB with the last collection. The gain is that the budget holds the textures of the way back.
- Speed: hitches 0.48-0.73 s a flight with 64 MB, 0.67-0.87 s with 16 MB and one session of 2.05 s; submission 0.34-0.39 against 0.36-0.42 ms a frame. The slow session lost its time in `sceneOther` (one
  stall of 1.15 s), not in uploads or submission, and the two later sessions did not repeat it; its cause was not found. A small cost of the smaller pages is not ruled out.
- Rejected: a texture budget of 256 MB. One session: 21,947 textures decoded against about 8,100, the reduction counter at 2-3 steps, 6,459 evictions. No picture was taken of it.
- The driver's shader cache on the development machine had grown to 133 MB again and stood for some 320 MB of native heap (586 > 184-262 MB after moving it away; see D6). Look at its size before measuring memory.
- Checked along the way: the measuring flights sink with the view direction and pass under the street near their end. It does not matter: level 57.6 FPS and 0.54 s of hitches, tilted 57.1 and 0.64 s (nine flights each, one session).
- Trap: `bash` started from Python on Windows is the one of the Linux subsystem; it failed and wrote its error over the head of the log. Name Git's `bash.exe` in full.

## Texture data that evictions did not free, and smaller pick masks (2026-12-28, LM8)

- `tools/heapwalk` in ultra-lite (London City, told it has 4 GB, after six flights): 756 MB live. Compressed texture chains 62-86 MB, of which the scene counted 14-16 MB: the rest was reachable only through the texture
  map of the snapshot a built mesh came from. The idle eviction already released such chains in place; the memory trim (the one that runs on a computer with little memory), the store limit and the replacement by another
  version did not, so the budget believed it had freed them.
- Now they are noted (weakly) and released on the render thread with the next idle scan, since the trim runs on a timer thread where an upload could be reading the chain. One that is back in the scene is left alone; one
  drawn without a scene record waits. `/memory` `scene.orphanedChainsReleased`, `orphanedChainBytesReleased`. Compare with `LIBFOPSLOP_EVICTED_TEXTURE_CHAINS=keep` (turns the idle release off as well).
- Chains alive at the end: 15.7, 18.3 and 16.0 MB against 58.9 MB with `keep` (and 61.9 and 86.0 before the change); 134 MB released over a session. Reloads of released textures 2,966 against 3,233, so nothing is loaded more often.
- Pick masks have a bit for every second texel of every second row, the texels the official viewer samples (llimagegl.cpp:2512). Older cache entries are halved when read. Arrays held directly by texture records
  22.6 > 10.4 MB; what remains was not taken apart (masks and the pixels of uncompressed textures).
- The process's working set does not show either: 2.6-3.0 GB at the end, it swings with the last collection.
- Left in the heap, largest first: sculpt maps 22-24 MB (450-506), static cell layouts 20-25 MB, overlay build scratch ~40 MB, font tables 15-33 MB (Avalonia's), `WorldSurfaceMaterial` 45 MB (110,000), `WorldObjectSnapshot` 40 MB (113,000),
  `WorldSceneObject` 22 MB (60,000), simplify cache 22 MB.

## The memory trim that made garbage (2026-12-28, LM8)

- A computer with 4 GB stays at the Critical level, where every cache is trimmed every 4 s. The static cells' object caches (some 40 MB) were emptied each time, cells in use included, and the next build tessellated
  everything in reach anew: 135,576 of 193,464 tessellations in a session had the reason `newCell` (`/status` `meshBuilds.staticTessellationReasons`).
- Now a trim, Elevated or Critical, leaves the 64 MB used last (`WorldStaticCellCache.ObjectCacheBytesUnderPressure`; Elevated left 48 MB before), and the pooled assembly arrays go only when they hold more than that.
- London City, ultra-lite, two processors, told it has 4 GB, six flights a session, three sessions each, order old new new old old new (Critical at 64 MB): tessellations 216,000 177,000 177,000 > 93,000 96,000 95,000; time
  in them 6.4 5.7 9.8 > 3.4 3.8 5.4 s; allocated 10.2 9.7 9.0 > 8.8 9.3 9.2 GB; hitches a flight 1.55 1.65 2.47 > 1.35 0.98 2.27 s (better in each neighbouring pair). With 48 MB (one session): 104,000, `newCell` 14,700
  instead of some 4,800.
- Memory is the same: 2.5-3.1 GB at rest either way. The heap is 0.75 GB of live objects in 1.4-1.9 GB committed.
- Large objects made in 45 s of flight (`tracewalk alloc`): 1.7-2.2 GB, of which `AssembleStaticCell` 0.9-1.0 GB (packed vertices, pick tags, indices); next the snapshot's object array and dictionary 0.1 GB, mesh decoding 0.1-0.2 GB. The array pool of the
  cells serves 0.4-1.2 GB a session. What is left to do is the number of cells put together from nothing: some 4,500-5,000 in 98 builds, 230-500 patched.
- `staticAssembly.pooledBytes` is what the pool holds now, not what it served; that is `rentedBytes`.

## One object built the whole world again (2026-12-28, LM8)

- `WorldScene.AddOrUpdate` marked every static cell as changed (`MarkAllStaticCellsLocked`) whenever an update moved, turned or scaled an object and changed something else about it as well (one that only
  moves joins the moving prims and never did this). In London City most builds started from
  nothing that way: 15,500-24,000 cells without an entry in some 85 builds, empty ones included. Now only the cells that the object and its children leave and enter are marked: those of the children before the object is
  replaced (afterwards nobody can tell) and again after it. Relinking still marks all.
- The skyline's far edge moved with each step of the camera, and there was always some large object crossing it whose cell was put together again. It is measured from the middle of the camera's 48 m cube now
  (`WorldSkyline.BuildCentre`).
- London City, ultra-lite, two processors, told it has 4 GB, six flights a session. Cells assembled from nothing: before 5,240 4,990 5,400 5,350 5,220; first change alone 4,800 4,890; both 4,210 (one session).
  Time putting cells together 4.8-5.0 > 3.9 s. **Frame rate and hitches: no difference that stood out** (55.8 against 55.0 FPS, 0.90 against 1.06 s, three sessions each).
- Tried and left out: objects just beyond the ring stay in their cell for another 24 m while nothing else changes it. 2% fewer cells with the second change in place (4,117, one session of its own kind 4,498 without it).
- What is left, by what differs from the cell's last assembly: meshes that arrived 1,400-1,700 cells and 1.3-1.5 GB (nearly half), objects that came into range 900-1,300 and 0.7-0.8 GB, objects that left 800-1,300 and
  0.4-0.5 GB, prim detail 350-750 and 0.1-0.2 GB. The assembling itself is 2% of the processor time in flight, so more of this is not worth much.
- Standing still there: 24-63 builds a minute for two or three changed cells each, 65 ms and 12 MB a build, 1.75 of 13 s of processor time a minute. Half of a build is the walk over all 56,000 objects.

## Signs that blink left the static mesh (2026-12-28, LM8)

- Standing still in London City, some ten objects whose scripts change a colour, a texture or a light caused nearly all static builds. An object whose look changes four times within 45 s is now marked
  (`WorldSceneObject.IsRestyled`) and drawn from the dynamic mesh for the rest of its life, like a moving prim; its children stay where they are. Not worn ones, trees, flexible or animated ones, nor meshes over 5,000 vertices.
- What changes only the look of such an object, of a moving prim or of a flexible prim no longer counts as a static change (`IsLookOnlyChange`). Particles, links and placement still do.
- The static build leaves out the lights of objects drawn apart; `WorldScene.CaptureApartLights` reads them as they are, at most 20 times a second. A moving lamp's light used to stay where the last static build saw it.
  Covered by unit tests, not looked at on the grid.
- London City, ultra-lite, two processors, 90 s standing still, two sessions each, order old new new old. (128,128): static builds 36 37 > 16 11, time in them 815 845 > 332 194 ms. (60,200): 35 36 > 26 30, 2,256 2,281 > 1,486 1,408 ms.
  Allocated 997 872 > 887 630 MB and 1,350 1,602 > 1,246 1,455 MB. **Processor time as a whole did not fall:** 14.0 14.7 > 15.0 15.9 s and 24.9 24.2 > 26.2 23.6 s; what is saved is less than the sessions differ by.
- A window of 10 s, and leaving out large objects, was not enough (35 and 41 builds): one large lamp changed once a second, and several signs every five to ten seconds.
- Tried and left out: passing over changes beyond the reach of the static build. 0 or 1 of some 40 builds; what changes is near.
- Fixture: `-Blink` shows it (one box changes size and tint every 2 s, no static build after the fourth); `-Edit` moves its box a little as well now, so that it still forces static builds.
