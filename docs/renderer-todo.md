# World renderer TODO

Open renderer and performance work only. Completed rounds, measurements, rejected approaches and
verification notes are in `docs/archive/todo/` (`renderer-todo.md`, `performance-todo.md`,
`viewer-todo.md`, `appearance-todo.md`, `parity-todo.md`, `jpeg2000-port-todo.md`); search there before
re-trying an idea.

Live numbers on the development laptop swing 3–4x with package throttling (check
`% Processor Performance`); compare builds back to back or on the offline fixture
(`tools/start-world-fixture.ps1`, `tools/render-regression.ps1`).

## Ultra-lite and other ways to draw less (2026-12-27, user request; work on these first)

The user wants a mode beyond lite for older (not ancient) computers and newer phones that may leave Second Life's way of
drawing behind, plus processor work (vector instructions that .NET picks by itself: `Vector128/256`, `Vector<T>`, never one
instruction set alone) and better cache formats. One item at a time; measure with `perf-ab.ps1`; finished ones go to the archive.
Lossless ones belong in lite, visible ones in ultra-lite only. Done: UL1 the still world, UL2 the world layer, UL3 the mode (archive, "Ultra-lite").

- [ ] **UL8. Frames in between: other avatars** (the rest is done: archive, "Frames in between"). They change at half the rate while the camera moves; they could be moved
  by their own movement as the own one is, for the nearest few.
- [ ] **UL9. What see-through things are left** (nearly-solid textures are cut out: archive, "Cut-out textures"): panes and faces with an alpha of their own, 0.18 ms of 1.03 ms of scene
  time a frame in a London City street, and particles about half of that. A picture of the far ones in the world layer would be warped by the depth behind them and swim.
- [ ] **UL10. The warps' search costs 0.3-0.5 ms a frame** (archive, "Skewed and flickering things"): the map of near depths 0.1, the search 0.26, the filter 0.16 in woods. The 20% of
  patches unlike the exact picture in woods at 12 FPS are leaves a pixel off; side by side the two cannot be told apart.
- [ ] **UC3. Sign-in, what leads now** (London City, lite, first 40 s, 62 s of thread time sampled, 2026-12-27): the avatar animation worker
  and avatar skins are done (archive). Taken again: 36 s of processor time in 40 s: UI thread 12.1, JIT 5.2 (a precompiled build did not help),
  compositor 5.2, pool 5.2, driver 3.5. Sound clips and name tags no longer stand out. Settled: 44% of one processor, of which UI 16, compositor 12, driver 7.

## Lite mode (2026-12-22; deliberately not official, see `viewer.md` "Lite mode is not the official viewer")

Done parts and measurements are in `archive/todo/renderer-todo.md` ("Lite mode"). Open:

- **LM1. The lite frame is at this laptop's measurable floor.** Bonifacio in lite holds 60 FPS with the GPU at
  58-68% and 2.5-3 ms of render CPU; the frame's own GPU time by stage queries (`gpuTiming`) is Scene 6.8-7.5 ms,
  Sky 0.7, HUD 0.1 at a 1770 x 1140 px client. The scene figure does not move with anything but pixels (numbers
  in the archive, "Lite mode, second round"): not lighting, not 37% fewer triangles, not draw distance 32, not
  water, not a 12 px small-object cull, not volume LOD bias 0.5; a 29% smaller window takes 16% off. With head-room
  under vsync the GPU most likely clocks down, so stage times stretch to the same share, and the dynamic
  resolution (budget 14.2 ms) correctly stays at scale 1. Further GPU work in lite cannot be judged on this
  machine at 60 FPS: it needs a capture on a genuinely weak GPU, or a load that pushes this one past vsync.
  `gpuStress` is that load (archive, fifth round): at full clock the lite scene pass costs about 5 ms a repeat
  in Bonifacio, roughly half of it proportional to pixels (render scale 0.5 / 0.75 / 1.0: 18.6 / ~26 / 35.3 ms
  at repeat 5) and half of it the static opaque geometry (16.8 ms without it). The earlier "nothing but pixels"
  readings were taken with the GPU clocked down and should not be trusted; the small-object cull re-measured at
  most -15% at 48 px (not resolved), the depth pre-pass is worth keeping (28.4 against 24.2 ms without).
  CPU is the measurable part: UI/render thread ~18% of a core, Avalonia's compositor thread ~16-19%
  (`SurfaceRenderTarget.Blit`, `GlSkiaImportedImage.TakeSnapshot`, `WrapDirect3D11Texture` plus native
  composition work every frame; it is half of the fixture's 39%), one native thread ~11%, workers ~20%.
  Tenth round (archive): the "half of it the static opaque geometry" above was a geometry shader that ANGLE
  added for one `flat` varying; with it gone the lite frame's own GPU work in the Bonifacio crowd view is
  about 2.5 ms at full clock (scene 1.85, scene alpha 0.39, post 0.13, HUD 0.07) and follows pixels again
  (1600 x 1000 against 800 x 500: scene pass 2.4-2.8 > 1.2-1.4 ms). Measure GPU changes under
  `gpuStress ballast=8` (`perf-ab.ps1 -Ballast 8`), not `repeat`. What a weak machine is short of next is
  CPU and memory, not this GPU time: the UI thread is busy 21% at 60 FPS here (render callback 2.7 ms a frame,
  a third of it inside the driver's draw calls, ~340 draws), the compositor thread 15% (LM9, LM8, LM10).
- **LM18. Two-processor cold start: what still hitches.** After the eleventh round (archive: object cache read
  outside its lock, dynamic PGO off) the first minute in lite Bonifacio on two processors is 54-56 FPS with
  4.9-8.6 s of hitches, 4.3-6.8 s of them in the first 15 s, against 0.5-1.7 s on eight processors. Measure
  with `tools/frame-hitches.ps1 -ThreadCpu` right after `selectWorld`, untraced (the sample profiler alone
  suspends a two-processor process for a third of the time). Seen in the traces, not yet worked on:
  - the JIT is still 11-14 s of CPU in that minute (`runtime.jit.compileMs`), about half on the tiering
    thread at normal priority and half as first-call compiles on whatever thread calls, the UI thread
    included. ReadyToRun did not help. Fewer distinct generic instantiations and less start-up code on the UI
    thread would;
  - the UI thread waiting for the scene lock in `WorldScene.TryGetObject < QueueRenderAssets` (0.8 s in one
    trace): find the holder (`tracewalk -- stacks <trace> 20 WorldScene`), likely a batch insert;
  - `EglContext.MakeCurrent` 0.7-2 s summed and Avalonia's `Monitor.Enter < Win32Platform.WndProc` 0.5-1 s:
    the UI and composition threads handing the context to each other while both run below normal;
  - `RefreshMissingTextures` (0.9 s summed over one trace's stalls although each call has a 4 ms budget:
    either the trace's own distortion or single slow `QueueRenderTexture` calls; check untraced first);
  - the Intel driver's two threads, 7-8 s at normal priority (shader compiles and command translation; the
    program binary cache is already on).
- **LM19. A busy city on two processors: moving into ground that is not loaded.** London City (128, 128,
  25), lite saved (64 m draw distance), two processors, after the thirteenth round (archive): settled the scene
  holds the frame cap (58.6 FPS at 83-88% of 200%, render callback 5.1-5.3 ms, detail 1) and the first 90 s
  run 57.9 FPS with 4.6 s of hitches on a warm texture cache. Earlier numbers for this item (twelfth round)
  were taken at 128 m by a scratch-script mistake; start sessions without a `perfTune drawDistance` when lite
  is meant. What is left is movement: the camera at 8 m/s over 100 m runs 56 FPS with 1.5 s of hitches along a
  street whose textures are resident, 24-30 FPS with 10-12 s of hitches in 17 s (CPU 167-177%) along one not
  visited yet, and 36-44 FPS with 6-10 s along one left half a minute earlier. With the corrected hitch tool
  (archive: it used to charge the frame after the slow one, as "outsideRender") a first-visit traverse's 9.4 s
  are render callback 4.3 s, other UI-thread work 2.7 s, UI thread idle 1.8 s, the toolkit 0.6 s, with 1.0 s
  of garbage-collection pauses inside. By size:
  - *Texture layer writes: done on Windows* (archive, "Textures past ANGLE"): 7-8 s of a three-traverse session to 0.8 s.
    Left: plain 2D textures (full mode's data maps, about 1 ms each) go through ANGLE still: write them directly or give
    them arrays; static cell buffer uploads (0.33 ms each, 3,900 a session). What follows is for systems without it:
    The upload stage is the array layer writes, and a write's cost is the layer's age under ANGLE (fourteenth
    round, archive): first 1.4-1.6 ms, second 5-6.8 ms, fourth and later 0.3-0.6 ms. Lite takes seasoned
    layers first, seasons free and in-use layers in idle frames and ends array mip chains at 8 px; that takes
    a quarter to a third off the write time (12.4 > 8.2-9.3 s) without a drop in hitch time that sessions
    could show. The slow single calls are the driver blocking (not garbage collection, not preemption) and
    hit every age. Lite also uploads at 256 px unless a surface is near, which ended the budget filling (a
    texture added in a traverse costs 24 kB, was 178 kB). Next: (1) first writes stay at 3,000-4,400 a
    session: the three popular shapes spend their seasoned reserve (384 each) in the first traverse and
    seasoning stops while uploads wait, and what is left ready sits in some fifty rare shapes
    (`textureArrays.shapeWrites`); size the reserve by a shape's share of recent uploads and lower the 32
    floor of rare shapes; (2) season new pages while the settling cover is up, and pages created during a traverse
    ahead of their first use; (3) one upload a frame while the last frame was late, since a slow call can
    follow any write; (4) uploads through a second GL context on a worker, if ANGLE does not serialise it
    behind the same lock; (5) the mip tail's gain is unproven: measure it on its own or drop it.
  - *Other UI-thread work, 2.7 s of the hitch time*, is not broken down: the dispatcher jobs between two
    frames (object updates and their material decode, texture demand, the LOD scan, radar). `gapBusyMs` says
    how much; a per-job timer around `HandleClientEvent` and the dispatcher timers would say which.
  - *Allocation, lock waits and the remaining normal-priority work.* After the fourteenth round (archive)
    the background budget no longer falls behind (lite loads geometry only in range), cache reads and sound
    decodes run below the frame's threads, and a first-visit traverse is 45-55 FPS with 2-5 s of hitches; a
    four-traverse session has 8-12 s. What a first-visit traverse still shows (20 s, `tracewalk`):
    (1) *static cell arrays*: done (archive, "Cell arrays that fit"): three quarters of the retired bytes are used
    again. What is left of them is growth: a cell that is still loading needs a longer array every time;
    (2) *face materials*: half of the texture entry decodes are now answered by equal bytes seen before
    (archive); the other 36,000 a session still decode 45 faces each on the interface thread for objects
    that are mostly never drawn. Decode on first use for objects out of lite's geometry range;
    (3) *the interface thread waits about 1 s in 20 for locks*: the scene lock against pool continuations
    (`WorldScene.ApplyGeometry`, `MarkTextureReloadable`, `SetAvatarTransform`, `IsMotionOnlyUpdate`),
    `MapObjectSceneLocalId`, and 0.4 s with no viewer frame on the stack (the toolkit's own lock). Apply
    finished geometry and textures in batches from the frame instead of one lock entry per asset on pool
    threads;
    (4) `WorldScene.CaptureAvatarForest` from the animation tick is 0.4 s of interface-thread time in 20 s;
    (5) collections (fifteenth round, archive: what was measured and the four things tried and removed):
    10-31 stops and 0.2-0.8 s stopped per traverse, not proportional to promoted bytes, and every
    background gen2 collection is started by large-object allocation (6-8 per traverse, 1.6 GB of large
    objects in 21 s). Largest sources left (first visit, 15 s, 962 MB of large
    objects): static cell arrays 136 MB (growth), mesh decode finals about 100 MB and decoded texture blocks
    69 MB (kept data: only smaller content helps), `MeshBlockDiskCache.TryRead` 59 MB (decode straight from
    `PackStore.TryRent`), scene snapshot reference arrays about 65 MB (`WorldScene.SnapshotObjectsLocked`,
    `BuildFullSnapshotLocked`, `WorldSnapshotIndex.ObjectsById`: reuse or stop taking full snapshots for
    partial questions, with item 4), shader source strings 14-41 MB (`GlProgramVariantGroup.
    SpecializeFragment` builds each variant's source again). The slow presents of a traverse (11-17 over
    12 ms, 0.4-0.7 s) follow no upload, cell replacement or collection in the frame before; whether the
    interface thread is waiting behind the background-collection thread (normal priority, above it) is
    not measured yet (`tools/thread-states.ps1` during a traverse would show it);
    (6) mesh LOD steps: the request no longer builds anything and levels of the same block share a mesh (archive,
    "What a detail step costs"). Tessellating is 0.7 s and putting cells together 1.1 s of a pass's 16-18 s of
    processor time, so only the loads (3,000 a pass) are worth more work. Candidates: choose the LOD for the nearest distance the camera's motion will bring the
    object to in the next seconds (one load instead of two or three); a coarser ladder in lite (no LOD 3
    beyond a few metres); the texture side reads 5,100 cache entries for 650-1,100 uploads (a lower-size
    stand-in, then the real size: read the stand-in only when the real entry is not in the cache);
    (6b) slow presents, 0.3-0.7 s a traverse: the UI thread waits 30-100 ms with nothing of the process
    running (not a collection, not the frame's own uploads). Find what the wait is on: the graphics
    adapter's queue after uploads (`gpuStages`, utilisation), a shader the driver compiles at first use
    (`frameLoop.shaderVariants.group.compiled` across the frame, ANGLE's own lazy variants), or the system
    compositor;
    (7) 450-580 progressive refinements a session each download and decode a whole texture (277 JPEG2000
    decodes, 11 s of processor time, for a login and one traverse on a cache that has been here before):
    find why the decoded cache does not answer them (the entry's dimension differs from the one asked for,
    or the trim removes them).
  Still open from before, all smaller at 64 m: the dynamic mesh build walks the whole scene (13-15 ms, twice
  a second) for a dozen flexible and moving prims plus three animesh members with 11,900 vertices
  (`meshBuilds.dynamicCensus`); the avatar animation tick's prep stage (0.8-0.9 ms of 2.6-2.8) and the
  UI-thread `CaptureAvatarForest` behind it; draws split by cell and array page (about 200 of 843 would merge
  at 128 m, archive); outside lite the flexible refresh still re-sends the whole dynamic buffer every frame.
- **LM17. The default composition mode wastes a GPU-bound frame outside lite too (user decision).** Lite
  sessions start on the low-latency swap chain because the default compositor path makes a GPU-bound frame over
  one refresh take two (archive, tenth round: fixture GPU busy 65-69% against 97%, about 1.4x the frame rate
  for the same GPU cost; live 83-88% against 96%). The default tier in a crowd is in the same regime (40-50 ms
  frames in Bonifacio), so `lowlatency` for every session would probably gain there as well; it was left alone
  because the earlier decision was to keep the framework's default for window transparency
  (`performance-todo.md` A5, measured then only where the frame fit one refresh or was CPU-bound). Measure it
  with `agent-temp/lowend/presentcost.ps1 -Live -NoLite -Modes default, lowlatency`, compare the GPU busy
  share, and decide. Open in lite: the mode follows the saved setting, so the first session after switching
  lite on still runs on the default path (say so next to the switch, or offer the restart); frames still land
  on refresh multiples, so a frame cap matched to what the GPU can hold (30/40/45) may pace more evenly than
  the one-and-two-refresh mix.
- **LM3. Texture decode cost of the drawn textures.** Lite loads a texture only when a built mesh uses it, legacy
  normal and specular maps included, starts the first decode at the demand bucket, waits for the scan when the
  bucket is not known yet, and halves the demanded texels per pixel (archive, third to fifth rounds). A cold lite
  Bonifacio session then decodes ~460 textures into 44 Mpx against 41 Mpx demanded, and is quiet afterwards.
  Still open:
  - Off-screen textures of built meshes (demand bucket 4) are 182-226 of 404-524 resident textures, each decoded
    at 256 px so a camera turn has something to show. Decoding them at 128 px, or only when the camera has been
    still for a while, would cut the decode count of a session's first minute by up to 45%; measure what a
    turn then looks like.
  - Prioritized near/own-attachment loads (84-103 a session, `textureLoadSources.facePrioritized`) and particle
    and light textures (56-67) still start at the cap.
  - No decode time saving has been shown for any of the sizing changes: JPEG2000 time follows the machine's
    thermal state (36 to 140 s for the same ~460-570 decodes). Compare `textureDecodeAllocatedBytes` per decode
    (0.45 MB now, 0.70 before the scan wait and the half scale) and upgrade counts, not seconds.
  Demanding normal/specular/occlusion maps at a quarter resolution was tried and removed (archive).
- **LM4. Tier changes while walking.** Each avatar re-clusters its attachments when the camera distance moves
  it to another cell tier (1.5x apart). The cache makes returning to a tier free, but a first visit costs a
  fragment rebuild; watch `renderer.liteMode.simplify.milliseconds` while flying through a crowd.
- **LM6. Flexible and animated attachments are not clustered** and count against the avatar budgets at full
  detail.
- **AR16. A body that keeps changing rebuilds the whole outfit.** When only the body geometry of a remote avatar changes
  (physics jiggle, blink, lip-sync, hand pose, LOD), `TryRefreshFragmentMaterials` refuses with `body` and all worn objects
  are tessellated again, ~7 MB allocated each time. Ahern, 2026-12-26: 0-6 refusals per 5 min, once 139. Copying the kept
  arrays and replacing the body's part would do. Nobody present caused it when looked for; needs a trigger first.
- **LM8. Memory in lite.** (*2026-12-26:* a viewer left alone tidies its heap now, archive round 112; old scenes are let go of, archive "Long run and what kept old scenes alive". The
  pooled build scratch is trimmed and unused committed memory given back at a quiet moment, archive "Avatar build scratch and unused committed memory"; the own clothing's
  textures and the decoder's buffers go when unused, archive "Clothing textures and the chat-only mode";
  the geometry arenas are held once and in their size, archive "Geometry arenas held twice";
  *2026-12-28:* texture pages stop at 16 MB in lite, archive "Smaller texture pages in the lite modes"; evicted
  texture chains and pick masks, archive "Texture data that evictions did not free", with the list of what is left;
  the trim of the static cells, archive "The memory trim that made garbage". cells marked as changed for nothing, archive "One object built the whole world again"; blinking signs and lamps, archive "Signs that blink left the static mesh".
  Open: a static build walks all 56,000 objects for two or three changed cells; at rest the dynamic mesh (1.7-3.9 s in 90 s) and the other
  avatars' build (up to 3.7 s) now cost more than the static one.) Working set 2.7 GB, GC heap 0.85 GB live (1.2-1.4 GB before a gen2), in a lite session
  at 64 m. `tools/heapwalk` owners: pooled overlay build scratch 165 MB (6 `OverlayBuild` of ~330k vertices,
  sized by the attachments before clustering; `UnitScratchTrimVertices` 262,144), compressed texture payloads
  kept beside the GPU copy 70 MB, mesh assets on scene objects 50 MB, `WorldMeshSimplifyCache` 45 MB, array
  pools 55 MB, the region's object disk-cache rows 22 MB. A lite trim threshold for the scratch pool and a
  smaller simplify cache are the cheap candidates; the rest of the working set is native (driver, ANGLE, Skia)
  and GC head-room, not attributed.
  With the budget forced to 1.6 GB (a 4 GB machine would get the 2 GB minimum) the lite process stays at
  2.3-3.3 GB and the level stays Critical for the whole session: only ~50 MB is trimmable, GC committed is
  1.1-1.4 GB and `/nativememory` shows 0.5 GB of Win32 heaps plus 0.7-1.1 GB of other private commit, of which
  ~0.5 GB lies inside the GC's reserved range without counting as GC committed. The futile compactions are
  backed off now (archive, third round) but the floor itself is unchanged, and this cannot be judged properly
  on a 16 GB machine with eight GC heaps: measure on a real 4 GB machine (or a VM) before cutting.
  Workstation GC is not the answer (`DOTNET_gcServer=0`: GC committed 3.0 GB against 2.0 GB, 555 gen0s).
  Census after two London City traverses on two processors (2026-12-23, `tools/heapwalk --types`, after the
  evicted-chain release, archive sixteenth round): 1,027 MB live in a ~2.0 GB committed heap, working set
  3.6-3.7 GB. What is left, largest first:
  - Surface materials (~100 MB), object cache rows (~110 MB) and held textures (~180 MB on a machine behind its frame
    rate) are fixed (2026-12-25, archive "Object cache clean-up" and "Lite memory, materials and held textures"): 618 MB
    live after two minutes in London City. The numbers below are older than that.
  - Small and fixed: the wearable textures kept for the appearance editor 31 MB, the character's TGA files 18 MB.
  - Decoded mesh arrays on scene objects ~130 MB (`Vector3[]` 55, indices 40, skin weights 19, `Vector2[]` 18):
    working data for objects in range (stale holders fixed 2026-12-26).
  - Sound clips 33 MB of `Int16[]` (34 cached, 20 playing); pooled `Int32[]` 30 MB in one configurable pool
    (the JPEG 2000 decoder's, dropped after 15 s without a decode); static cell buffer pool 33-42 MB; RGBA-only texture records 27 MB in old
    mesh texture maps (cannot be released in place: the record is immutable).
  - The large object heap is 1.06-1.3 GB for roughly half that live, 0.41 GB of it free-list fragmentation.
  - `/nativememory?blocks=1` lists that heap by block size (2026-12-26). At the sign-in form it holds 250 MB, 185 MB of it in 1,700 blocks of 64-256 KB: the Intel driver's shader cache again (72 MB on the
    disk after ten days of shader edits, archive D6). A player has the shaders of one version, so nothing to do.
  - Of the other private commit 16-18 blocks of 16,576,512 bytes (300 MB) appear within seconds of the first frame, whatever the scene. Not ours by the texture and buffer census
    (`/nativememory`: 207 MB textures and targets, 100 MB buffers in Ahern), so probably pools of the driver; not looked into.
  - Native: one Win32 heap holds 743 MB allocated and another 0.98 GB is other private commit
    (`/nativememory`); neither is attributed. A block-size histogram of that heap would say whether it is
    the driver's system-memory copies of textures and buffers.
- **LM9. One processor.** With a single processor the lite fixture runs at 9.6 FPS with the low frame
  priorities (3.1 without); one thread still spins at 93%. Two processors are fixed (archive, third round).
  The composition mode is not the lever: `lowlatency` 9.6, `swapchain` 9.7, `redirection` 8.8 FPS (fourth round).
- **LM12. Foliage, what is left.** The masked depth pre-pass and the pressure-driven leaf thinning are done
  (archive, seventh round). Open:
  - Sparse trees (under 48 leaf sets) are only thinned below detail 0.7; if that still looks bare, enlarge the
    sets that stay instead of dropping them.
  - The detail level drops during login load (it read 0.5 on arrival), so the trees are tessellated thinned
    and again in full ~35 s later. Hold the governor off while the scene is still settling.
  - Levels 2 and 3 are the same mesh for three-branch species: make the counter independent of the branch count
    if a real fourth level is wanted.
  - Leaf thinning outside lite is a user decision (it is a visible divergence); the masked pre-pass already
    applies everywhere.
  - After the pre-pass the masked colour pass is still ~1.1 ms a pass in lite Bonifacio for a quarter of the
    screen: fragments of nearer cards' transparent texels run the full shader up to the discard. A base-alpha
    test at the very top of the fragment shader for masked batches would bound that; measure with
    `perf-ab.ps1 -Split`.
  - Cut, hollow and twisted boxes (133k of 261k static triangles): a lite volume LOD bias can now be judged
    with the split (`StaticOpaque` + `StaticDepth`). See LM16 for what a different tessellation risks.
- **LM15. Lite shading, what is left.** The lite shading path and the 4-light limit are done (archive, eighth
  round). After them the lite Bonifacio crowd view under `gpuStress repeat=5` splits: static opaque 5.8 ms
  (28%), remote avatars 4.1-6.4 (20-30%, by how many are near), static masked 3.5 (17%), avatar blend 1.0-1.8,
  masked depth 1.5, static depth 1.2, water 0.9, blend 0.8, terrain 0.6. Open:
  - Texel-only shading (`liteMode shading=2`) is still 16% under lite on the scene pass (static opaque -24%,
    masked -34%). Candidates: sun and ambient per vertex (they depend on the normal alone; needs the light
    uniforms in the vertex stage with explicit matching precision, and the lite level and light slots
    specialised in `SpecializeVertex`); the haze's uniform-only terms (sun attenuation `exp`, the two weights)
    computed once on the CPU; the haze itself per vertex.
  - Per-pixel local lights could be culled per static cell (a light mask per batch) instead of limited per
    frame; only worth it if night scenes with many lights matter more than the uniform traffic it adds.
  - Remote avatars were the largest or second largest part and not shading-bound; most of that was the
    geometry shader (archive, tenth round). They are 0.14-0.32 ms a frame at full clock now, 6-12% of the pass.
  - The split to work from now (tenth round, ballast 8, ms a frame): static opaque 0.67-0.82, static masked
    0.42-0.55, masked depth 0.28-0.34, static depth 0.23-0.29, remote avatars 0.14-0.26, avatar blend
    0.10-0.22, blend 0.12, water 0.11, sky 0.09, terrain 0.06-0.10. The opaque and masked colour passes are
    the pixel-bound half, so the per-vertex sun/ambient/haze candidates above are what would still show.
  - Water keeps the official shader (0.9 ms a pass for a sliver of screen here; a lite water path is open).
  - Shiny and metallic faces show plain base colour in lite. If that reads too flat, a sky-colour tint by
    view angle is two instructions.
- **LM16. Fewer prim triangles: flat faces need a stable coplanar resolve first.** The ninth round read the
  lite frame as triangle-bound; that was ANGLE's geometry shader for a `flat` varying (archive, tenth round),
  and with it gone a triangle costs about a third of what these measurements saw, so re-measure before
  spending effort here: the flat-face saving (-8.8% static opaque then) is probably under 3% now. Open:
  - Flat faces (`liteMode flatFaces=1`, off): -24k of 412k static triangles in Bonifacio, static opaque GPU
    -8.8%, but a far wall strip and a floor line changed, in the pattern of coplanar prims resolved by depth
    rounding. It could become the default if such pairs were resolved the same way whatever the triangulation:
    e.g. depth writes off in the colour pass of pre-passed batches with a one-unit polygon offset towards the
    camera, so both surfaces of a pair within a depth step pass and draw order decides. Check that against
    trim a millimetre in front of a wall at 50 m, where draw order may pick the wall. Trace the two Bonifacio
    cases first (view from (200,200,45) towards (215,212,41), strip at the horizon right of centre; view from
    (226,220,42) towards (241,230,41.5), line across the floor) to confirm they are coplanar pairs.
  - The same reasoning applies to any lite prim LOD bias: it changes triangulation, so judge it on captures of
    layered builds, not on a single prim.
  - Where the static triangles are (`/cells?census=1` `prims`, lite Bonifacio, 406-410k static triangles in
    built cells, ~150k in view): trees 214 objects / 160.6k (751 each: leaf sets are two crossed quads drawn
    from both sides, 8 triangles; a three-slice trunk is a flat double-sided diamond with 4 of its 8
    triangles degenerate); straight boxes (line path, square profile) 2,004 / 55.4k (28 each, largest 108);
    cylinders 843 / 25.8k; tubes and rings (circle path, square profile, tapered) 317 / 25.8k (81 each,
    largest 576) and with a path cut 328 / 24.0k; tori 238 / 14.4k; spheres 383 / 14.0k; meshes ~50k.
    Candidates if triangles matter again: split 0 for straight-edged profiles on circle paths (tubes ~50k to
    ~22k; the profile edges are straight, only the path is curved), flat faces (55k to 24k, the item above),
    one path step on untwisted line paths, leaf quads drawn once with back-face culling off instead of twice,
    dropping the degenerate trunk triangles.
  - Triangles per pass in the lite crowd view: 250-310k, of which remote avatars are the part with no LOD
    below the cluster simplifier (AR13).
- **LM13. Finer cells near a border mean more draws.** With neighbour regions in their own cells (sixth round)
  the same lite view draws 183-191k triangles instead of 306k but 213-230 opaque draws instead of 140 (static
  sorted opaque calls 118 against 57). Render callback time is unchanged on eight processors at full clock
  (2.2-2.6 ms); not measured on two. If it shows there, merge same-material batches of adjacent small cells or
  use 64 m cells in the neighbour ring.
- **LM10. Transparent batches are half of the lite scene's draw CPU.** UI thread samples in lite Bonifacio:
  `DrawSceneBatches` 18.9% of the thread, `DrawTransparentList` 9.2% for 92 blended batches against 7.5% for all
  opaque and deferred static draws. Looked at in the twelfth round (archive): the blended draws are real
  translucency, not masks. `drawStats.transparentOrder.staticKeys` names them; in three Bonifacio views (58, 100
  and 132 static blended draws) nearly all were the pavilion's glass roof, two visually identical 512 px
  translucent pane textures (soft alpha, face alpha 1), so an alpha test or a dither would change the look.
  Relaxing the face sort gains nothing either (`transparentOrder faceSort=false`: render 2.70 against 2.76 ms,
  580 against 586 draws; the sorted runs already equal the unsorted batch count). What is left is merging
  blended runs across textures: a run key of material-minus-texture plus array page, with the layer in the
  vertex's slot byte as the opaque layer merge does. Estimated at about 100 fewer draws in the glass-roof view
  (131 runs over 13 material keys); not started.

## Avatar render time (2026-12-21, user report; do these first)

Done items (AR1-AR8, AR9 parts 1-3, AR10a-c, AR11a-b, AR12) are in `archive/todo/renderer-todo.md` with
measurements. State after them (live Bonifacio at 240, 240, 42, draw distance 256, 14-18 avatars, 2026-12-22):
the frame is GPU-bound. GPU busy 32-36 ms a frame with avatars against 11-13 ms without, frame interval 37-40 ms
against 17-18 ms, CPU render 12-15 ms. Avatars submit 2.7-2.8 million triangles a frame and cost about 6 ns of GPU
time per triangle before skinning (4-5 ms) and shading (1-2 ms). Measure with utilisation x interval
(`viewer.md`, "Measuring performance"), not CPU timers.

- [ ] **AR13. Decide the default avatar complexity limit (user decision).** The official viewer never draws this
  crowd in full by default: `RenderAvatarMaxComplexity` is 35,000-350,000 by GPU class
  (`newview/featuretable.txt:34, 99, 140, 183, 225, 267, 309`, applied over the `settings.xml` 0 by
  `llfeaturemanager.cpp:596-621, 672-676`), and the Bonifacio avatars estimate at 2.6-53 million. Ours defaults to
  0 = unlimited (`ViewerSettings.WorldAvatarMaxComplexity`). Measured with `avatarComplexity limit=350000`: 7 of
  17 avatars jelly, frame interval 39.5-50 -> 18.0 ms, GPU 36-41 -> 11.8 ms, CPU render 15-18 -> 5.1 ms. Options:
  keep unlimited; default by quality level like the feature table; or turn the existing auto-tune
  (`perfTune enabled=true`, PF1) on by default. Related official defaults that differ: `RenderAvatarMaxNonImpostors`
  3-16 by class (ours 12 full + 12 cards).
- [ ] **AR14. Triangle-proportional GPU cost that is left.** A large part of the avatar geometry cost these
  items were measured against was ANGLE's geometry shader for a `flat` varying in the world program (archive,
  "Lite mode, tenth round"): remote avatars 1.95-2.06 > 0.83-0.87 ms and avatar blend 0.87-0.89 > 0.30-0.32 ms
  at the default tier in the Bonifacio view. Re-measure before starting any of these. The shadow program has
  no flat varying, but its vertex stage still reads all four texture coordinate sets behind a uniform select
  and is not specialised (`GetShadowShaderSources`): a set-0 variant is the same cut the world program got
  (`PlainCoordinatesBit`), for shadow passes outside lite. Tried 2026-12-26 and taken out again: a program of its own
  for solid casters (position and skin only, empty fragment stage, as `gDeferredShadowProgram`). Bonifacio crowd,
  320,000-640,000 shadow triangles, `gpuTiming` under ballast 6, alternating 10 times: 0.41 > 0.42 ms GPU a frame with
  the static shadow cache, 0.84-0.85 > 0.75 ms without it, for 0.05-0.09 ms more CPU (program switches). The pictures
  were identical. In size order, none started: (a) the shadow pass
  resubmits 0.40-0.42 M avatar triangles a frame (15 % of the total; upstream has no directional shadows below
  High); a lower rigged LOD or a triangle budget for casters would cut it. (b) The skinned vertex is 60 bytes
  and every vertex reads 15 palette texels (4 influences x 3 + 3 root rows); folding the root matrix into the
  palette saves 3 reads but touches CPU picking, shadow and bake consumers (estimate under 1 ms). (c) One
  influence instead of four measured about 2 ms less GPU; a per-avatar "max influences" by distance would need a
  second vertex stream or shader variant.

- [ ] **AR2. Fewer opaque draws per avatar** (C2 below). Rigged alpha merging is done (archive, AR2 part). Opaque
  and mask groups already merge per material; what is left differs by texture (31-45 distinct textures per
  avatar), so only a texture-array layer merge (as static, see `viewer-static-layer-merge`) would cut them. The
  worst avatar after the merge still has 111 visible blend draws of many distinct textures. Census 2026-12-22
  (Bonifacio): 178-274 opaque remote draws a frame would become 133-208 with the static layer-merge rule and
  103-151 if colour and texture transform were baked into vertices too; 132 rigged blend entries become 124 runs
  (104 ignoring colour). That is 0.3-0.8 ms of CPU on a GPU-bound frame, and baking material data into avatar
  vertices conflicts with the material-only refresh (`TryRefreshFragmentMaterials`). Low value until the GPU
  cost is down.
- [ ] **AR15. Base array page binds.** 149 of 163 texture-changing draws a frame change only the base array page
  (unit 5): 519-730 page requests over 48-50 pages of 28-29 shapes. Sorting opaque avatar draws by page inside an
  avatar, or packing an avatar's textures into fewer pages, would cut them; several bound pages at once would not
  (archive, "Measured and rejected").
- [ ] **AR9. Blinks still re-tessellate an avatar.** Cache clears, material-only changes, array churn and the
  per-build bounds walk are done (archive, AR9 parts 2-3; a one-avatar refresh build is ~13 ms in Bonifacio). Left:
  a classic-body blink (`UpdateAvatarBlink` swaps the body geometry at 20 ms steps) fails the refresh's body check
  and rebuilds the avatar's fragment, attachments included (Ahern f94d59cf ~30 a minute; none in the Bonifacio
  crowd, which wears mesh bodies). Upstream morphs only the head mesh. Refresh only the body's vertex range (same
  topology) and repack those bytes, or split the classic body into its own cached unit. Counted 2026-12-26 in 43
  minutes at Ahern (`/memory` `avatarFragmentRefreshRefused`): body 9, against 1601 material refreshes. Mesh bodies
  do not blink this way, so do this only when `body` grows by tens a minute.
  - Done 2026-12-30: blink and lip steps are not built while the camera is behind the head (`MainViewModel.IsFaceTowards`:
    more than 120 degrees off the body's facing and off the look-at direction; seated avatars are never ruled out; the
    blink clock runs on, so coming round shows the current eyelids). One's own avatar, which the camera follows from
    behind, was the worst case: a system head with a mesh outfit was built again about once a second on the desktop
    (Dore, alone: 57 `blink` bumps a minute, each a whole self overlay) and 7 to 9 times a minute on a Pixel 7 Pro (18 MB
    each). Now 0 in two minutes on both; with the camera turned to the face the builds come back. `TopAvatarBumps` in
    `/status` names the last cause (`blink`, `lipSync`, `expression`, `handPose`, else `bodyGeometry`).

## Performance audit 2026-12-16 (measured; do these first)

Measured on the development laptop (i7-1165G7, 4C/8T, 16 GB, Iris Xe, ANGLE/D3D11), window 1658×988,
quality 2 (High), draw distance 96. Fixture = `-Density 24 -Avatars 16`; live = Ahern, 15.6k objects,
18 avatars, Debug build. Raw captures and the scripts used are in `agent-temp/perf-audit/` (gitignored):
`measure-gpubound.ps1` derives GPU ms per frame from the `\GPU Engine(pid_*engtype_3D)\Utilization Percentage`
counter × frame interval, which works while vsync-locked and without `gpuTiming`.

Items are ordered by expected payoff. "Verified" means measured in this audit; "Investigate" means the
number is real but the cause was not traced in code.

### A. GPU: the frame is fill-bound, not compositor-bound

A1 (shader variants) and A2 (secondary passes) are done: archive `performance-todo.md` section 12, with the
measurements and the ANGLE active-sampler rules that decide what a variant saves. A3 (static depth pre-pass),
A4 (closed: dynamic resolution stays opt-in) and A5 (composition modes) are archived in the same file.

### B. Measurement

B1 is done (tools default to Release; see `docs/archive/todo/performance-todo.md` section 12). Numbers above
this line that are not marked Release were taken on the Debug build.


### C. Remote avatars dominate geometry, uploads and memory

Live Ahern, 17 remote avatars: 1,831,508 vertices / 2.77 M triangles, against 369,997 vertices for the whole
static world. Remote avatars were 897k of the 1.15 M opaque triangles drawn per frame.

- C1 (remote-avatar arena re-uploads) is done; see the archive. Watch `remoteAvatarBuildReasons` and
  `remoteAvatarArena.repacks` if a crowd shows repack churn again.
- C2 (open, measured 2026-12-18 with the PF1 profile bake): one London City avatar drew 35 opaque and **573
  alpha-blended batches**. Its CPU cost: opaque 1-2 ms, total 10-27 ms on one bake, against 0.7 ms on the GPU.
  Check whether the main pass merges that avatar's blend batches (`/status renderer.autoTune.slowest` `cpuMs`
  is its per-frame CPU draw time); if not, merge same-material blend faces per avatar as the static alpha path
  does. With auto-tune or a render-time cap, avatars like this become impostor cards.

### D. Build pipeline allocation and memory footprint

Live process: working set 6.38 GB, managed heap 2.72 GB (3.35 GB committed; LOH 2.62 GB with 588 MB
fragmented), machine at 13.2 of 16 GB, memory budget level Elevated with 11 trims. GC pause 4.3% of wall time
(7.0 s in ~160 s), one blocking gen2 of 763 ms and one pressure compaction of 789 ms. Allocation rate
390 MB/s while streaming, 104 MB/s settled.

No open items: D6 (native heap growth) was traced and closed 2026-12-19, see the archive. If start-up native heap
looks large on a dev machine, delete the viewer's file in `%USERPROFILE%\AppData\LocalLow\Intel\ShaderCache` first.

### E. UI-thread and render-thread CPU

Rendering runs on the Avalonia UI thread (`GlSurfaceControl`), so everything below competes with the frame.

- [ ] **E3. Shadow passes.** Impact **low–medium** (re-measured 2026-12-17: London City, Release, CPU 1.2 ms
  directional, 0.7 ms spot/point and 1.1 ms probe capture per frame; earlier CPU 5.1 ms directional + 2.8 ms
  spot/point per frame on Debug). Cascades were captured 660 times in 1,094 frames and the point cube 368 times in a mostly
  static scene; the point pass drew 137 batches / 352k triangles. Tighten the "caster moved" test (avatars
  idling should not dirty far cascades), refresh far cascades less often, and skip avatar casters beyond a
  screen-size threshold.
  *Attributed 2026-12-17* (London City, Release, Balanced = two cascades, throttled laptop; `/frames`
  `shadowTiles`/`shadowFills`/`spotShadowMs`, `frameLoop.shadowCascades.staticCache`): directional work happens on
  one frame in three and costs 8–11 ms there; frames that refill a tile's static depth (~9% of frames) cost
  14–17 ms (peaks 40–58 ms). Per fill the static layer is ~8.6 ms CPU for ~2,400 draws / 540k triangles; the
  dynamic layer (avatars, flexi, moving prims) is ~6.5 ms for ~1,370 draws on every tile capture. Fills come from
  static cells re-uploading several times a second while textures stream (~3,400 cell installs and ~1,500
  faces turning alpha-masked in 4 minutes), not from camera or sun motion. Per-frame capture
  (`shadowCadence` 1) costs +5–10 ms, so the cadence stays.
  Done: bounded invalidation (a changed cell stales only the tiles whose static cull sphere it reaches; ~18% of
  tile invalidations avoided, `tileInvalidations`/`tilesKept`; the 144 m outer cull sphere covers most of a
  region) and opaque arena casters as coalesced multi-draws per cull mode (`shadowMultiDraw`; 7:1 fewer GL
  calls but CPU-neutral on ANGLE, which still issues one D3D11 draw per range).
  Measured without effect and reverted: multi-drawing masked/blend casters that share an interned material, and
  a 4x larger small-caster cull (noise-level). The cost is per physical D3D11 draw, so what is left is reducing
  physical draws: order cell batches so a cell's opaque single-sided casters are one contiguous range and skip the
  per-batch cull inside arena ranges; give masked casters a per-vertex array layer so a texture page draws once;
  or move avatars beyond the near tile to a slower-refreshing layer.
  *Avatar sub-texel cull 2026-12-17* (`shadowAvatarSmallCull`): remote-avatar casters now get the same sub-texel cull as
  static and flexible ones; London City dynamic draws per tile capture 1,212/1,150/1,154 → 1,183/1,133/1,009 (small).
  *Refill pacing landed 2026-12-17* (`shadowStaticRefill`, default 2000 ms): bounded static changes are batched and
  applied to the tiles at most every 2 s (immediately when the pending list is half full or the clock is frozen), so
  new static casters cast up to 2 s late. London City A/B, three 20 s rounds each: fills 45/48/37 → 20/19/19;
  directional ms per frame 5.3/6.4/2.4 → 6.1/3.5/2.3 (throttled, within noise), so the per-frame win is small next
  to the dynamic layer that runs on every tile capture.
  *Avatar opaque runs 2026-12-18* (`shadowAvatarRuns`, default on): opaque remote-avatar casters sharing skin
  root/base, model and cull mode whose arena index ranges touch draw as one range (batch order cached per mesh,
  grouped by palette, per-batch culls unchanged). London City A/B, three 20 s rounds: dynamic draws per tile capture
  415/283/233 → 345/185/190, dynamic ms per capture 1.67/1.28/1.98 → 1.52/1.30/1.85 (noise level; the layer is now
  ~1.3–2 ms per capture against the 6.5 ms above). Merges stay limited because rigged mesh bodies and clothing
  each carry their own skin base. What is left is per-frame directional cost (~0.6–1.1 ms average), so E3 is low.
  *GPU attribution 2026-12-18* (London City settled, `gpuStagesAverage`): GPU scene 13–15 ms of ~20 ms GPU; hiding
  every avatar (`avatarDebug` hideClassic+hideWorn, 77k remote vertices since most are cards) saves only 1.2–2.4 ms,
  so skinning is not the GPU cost; `renderScale` 0.5 takes the scene from 15.3 to 7.7 ms, i.e. ~10 ms is per-pixel
  shading of the forward world shader (the A3 depth pre-pass already removes opaque overdraw). *Rejected:* skipping
  the cascade PCF lookup for legacy fragments facing away from the sun (exact, since their sun term is
  min(da, scol) with da = 0): ABBA sessions measured GPU scene 15.6/14.5 ms with the branch vs 12.9/12.0 ms without,
  so the dynamic branch around the PCF loop costs more on ANGLE/D3D11 than the taps it saves. Feature A/B in one
  settled session (each 8 s window between baselines): directional shadows off, single-tap PCF, spot or point
  shadows off and SSR off all moved the GPU scene by less than the baseline-to-baseline spread (10.1–14.5 ms), so
  no single feature owns the per-pixel cost; it is the base forward shader as a whole.
### F. Loading

- [ ] **F1. Texture residency lags.** Impact **medium** (re-measured 2026-12-17). The per-upload cost this item
  was opened for is gone: London City (Release) averaged 0.83 ms per compressed upload with plain 2D textures
  and 1.13 ms with texture arrays (`textureCache.compressedUploadMsAverage`, the array figure includes page
  creation), against 3.6–5.9 ms before, and `queuedUploads`/`deferredUploads` were 0 in settled windows. What
  is left of the lag during streaming is fetch and JPEG2000 decode (G1 item 4). Array page creation is
  negligible (`textureArrays.pageCreateMs` 29.5 ms in total for 28 pages); the difference is the per-layer
  write (`layerWriteMsAverage` 1.17 ms in a throttled run), i.e. ANGLE's `CompressedTexSubImage3D` path. Since
  slim `LFTEX005` cache entries (archive, 2026-12-17) a warm London City login finishes every texture load by
  ~80 s (`texturesPending` 0) where it still had ~26k pending; the cold path is unchanged. Next: attribute a
  cold-cache arrival from request to residency with the load timeline.
  *GPU budget cliff fixed 2026-12-17* (archive): over the quality-1 1 GB GPU texture budget, London City halved every
  texture twice or three times within 30 s (1024 → 256/128 px scene-wide, ~1,500–5,000 payload reloads). An
  official-style discard bias now shrinks off-screen textures first and near ones last; no global reductions in a
  320 s run. Remaining: the budget fills again as arrivals continue (bias reached 3 by 200 s, back to 2 at 320 s),
  so a smarter per-texture target (desired dimension from screen size each pass, downgrading as well as upgrading,
  like `LLViewerFetchedTexture` desired discard) is the next step if near textures still soften. It is also the
  only lever left on the ~30% of texture memory outside the array pages: those are normal/specular maps at their
  real compressed size (`textureArrays.plainCensus`, London City: 232 of 241 MB, 325 of them 1024 BC), with no
  page slack to reclaim. Downgrading without budget pressure is a deliberate divergence for now: the official
  viewer scales a texture down on the GPU whenever its desired discard rises (`llviewertexture.cpp:3121-3127`,
  `LLImageGL::scaleDown`), but this ANGLE build has no `EXT_copy_image`, so each downgrade is a disk-cache reload
  plus an upload; the discard bias already shrinks textures by demand bucket under pressure.
  *Arrival attributed 2026-12-17* (archive "Texture arrival latency"): warm-cache loads are fixed (disk-cache lane,
  per-dimension index, smaller cached decodes first, 4 GB decoded cache). Cold loads still wait ~67 s (p50) for a
  download slot because JPEG2000 decode (~75 decodes/s) is the bottleneck (F2 audit in the archive; what is left is
  tier-1, `docs/jpeg2000-port-todo.md`); and
  both cold and warm arrivals then wait for geometry (`textureLoadTrace` `referenced`, warm p50 ~70 s), which is
  object/static-cell streaming, not the texture pipeline. Pending: a cool-machine A/B of the fetch-only download
  slots (`LIBFOPSLOP_TEXTURE_FETCH_SLOTS=legacy` vs default; three throttled pairs were order-dominated).
  *Load failures fixed 2026-12-17* (archive F1b): a decode-buffer pool bug failed ~270 decodes per 150 s, 403s were
  retried on the short backoff, and small whole-asset decodes were never disk-cached.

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
  nothing, so it is CPU-bound. The render thread was also losing its core: raising it to AboveNormal halved
  the mean frame (archive section 12), and with a crowd the laptop pages (13–19 GB committed on 16 GB), which
  is now the largest stall source, so memory is a frame-time problem here. Remaining sources, in order:
  1. **Remote avatar overlay (C1).** Done (archive section 12): the overlay references cached fragments
     (G1.1), group indices are virtual, settled fragments keep only packed GPU bytes (C3), and uploads read
     fragment bytes directly. *C1 done 2026-12-18* (archive): region animesh churn no longer rebuilds the crowd;
     settled London City repacks 18-20 → 0-1 per 15 s.
  2. **Static arena uploads scale with arena size.** Re-measured 2026-12-17 (E4 archive): the cost grows
     sub-linearly with the buffer (8x larger arena, 1.0 → 2.6 ms average per cell write) and is ~1 ms per write
     at the default 48 MB in London City, so paging is not worth it there. The Lusk numbers (76 ms average with a
     ~120 MB arena, Debug, 2026-12-16) predate the release-build and upload changes; re-measure in a region whose
     arena grows past 100 MB before paging the arena (one VAO per page, page ahead of texture in the sort key).
  3. **Draw count.** 2,750 visible batches at 20–25 µs each was 55–70 ms; with the A1 variants the submit
     cost is ~13–16 µs per draw (London City scene 39–54 ms for ~2,100–2,300 batches). Batches differ mostly
     by diffuse texture (texture binds 1,177 vs material uniform calls 6,393 skipped 43,975 per frame). Only 9%
     of sorted static draws share a material with their neighbour, and this ANGLE build has no multi-draw
     (archive section 12), so merging needs 2D array textures per (size, format) with a per-vertex texture
     slot, a material table instead of per-draw uniforms, coarser far-cell merging or instancing for repeated
     prims. *2026-12-17:* the per-vertex slot landed (archive "Static layer merging"): sorted opaque calls
     1,766 → 1,281, scene −2 ms median.
  4. **Texture decode throughput.** While a region streams in, JPEG2000 decoding uses ~3.7 cores (398 decodes
     and 73.7 s of decode time per 20 s wall, 185 ms and 3–4 MB per decode, 2.6 decodes per uploaded texture).
     Profile the decoder (tier-1 and inverse DWT), pool the decode/mip buffers, and check the requested
     dimension against what the screen needs. Every whole-asset decode and progressive preview is now written
     to the decoded disk cache per dimension, so repeat visits skip most of this.
     *Re-measured 2026-12-17 (Release, cold then warm cache, 240 s each):* 9,360 decodes for 7,042 uploads cold
     (1.3 per upload, was 2.6; 8,025 are progressive prefix previews, 114 refinements) at ~50 ms each, i.e. ~1.9
     cores; warm 4,922 decodes for 8,854 uploads with 5,140 preview cache hits. The extra decodes were mostly the
     F1b failures (decode-buffer pool, 403 retries), now fixed. *F2 audit 2026-12-17 (archive):* BC1 encoding
     1.8x faster, no decoder helper threads while the budget is saturated. What is left is decoder speed itself
     (tier-1 is ~1.2x native, see `docs/jpeg2000-port-todo.md`, needs an ETW profile).
  5. **Other per-frame stages:** mesh upload 52 ms average (self avatar 28 ms, remote 42 ms, flexible 12 ms
     per upload), HUD 10 ms (*fixed 2026-12-17*, archive "HUD capture"), flexible rebuilds 2.6/s at 22 MB each (15 MB in the object phase,
     `meshBuilds.flexiblePhaseAllocBytes`), static builds 0.8/s (G2). *2026-12-17:* flexible upload 5–10 → 0.3 ms
     and alpha-mode refresh 0.2–3.2 → 0.04–0.1 ms per frame (archive "Texture refill and alpha refresh").
     Rebuilt static cells now patch their arena range in place (settled cell upload 2.6 → 0.55 ms, archive
     "In-place static cell patches"). Static build applies 5.5 → 1.1 ms (texture ids collected on the build
     thread). What remains of `meshUploadMs` is streaming-phase full cell uploads and remote overlay uploads (C1); of `textureUploadMs` (4–9 ms
     while streaming) ~95% is the upload loop itself (the 6 ms / 32 MB per-frame budget of ANGLE texture
     writes), which `textureUploadSplitMs` separates from refill and trimming.
  Heap dump method: `dotnet-gcdump collect -p <pid>` then `dotnet-gcdump report`; the report's first column is
  the size of one object, so multiply by the count.
## Performance (earlier open items)

- [ ] **Next submission lever: fewer texture-change events.** Base-colour texture arrays landed (archive
  section 12: London City scene 16–18 → 11–12 ms, render ~30 → 22–24 ms, binds 1,640 → ~885 per pass), and on
  2026-12-17 every power-of-two shape from 4 to 1024 a side joined them (rare shapes start with 1 MB / 32-layer
  pages): unit-0 binds 334 → 69, but base-array page binds rose 362 → 501 (pages 31 → 99), net 1,070 → 942
  binds per pass (`agent-temp/survey/census1`, `census2`; `LIBFOPSLOP_BIND_CENSUS=1` now reports base, normal
  and specular shapes and whether each is arrayed). What remains:
  Census4 (same spot) counts what ANGLE pays for: 768 material draws changed any texture binding
  (`drawStats.textureChangeDraws`), and only 87 of them kept the base binding
  (`textureChangeDrawsWithoutBase`), so arrays for normal/specular maps can save at most ~87 change events
  (~1 ms at 10–16 µs). Opaque draws make 161 of the 619 page binds (`opaqueTextureBindCallsByUnit`); the rest come
  from the depth-sorted blend list plus its glow-suppression and water-mask sweeps (334 transparent batches).
  (1) normal (174 binds) and specular (183) maps (low value, see above). They are all BC and mostly 256/512/1024 squares, so they fit
  the existing pages (a page is a plain GL texture any unit can bind). The constraint is samplers: the world
  uber program already declares 15 fragment samplers and D3D11 allows 16 per stage, and variants link in the
  background while it or its stand-in serves their draws, so both must sample arrayed maps too. Options: arrays for normal
  maps only (uses the last slot); one shared "data array" sampler used only when a material's normal and
  specular maps sit in the same page (otherwise both stay 2D); or free slots (the two spot projector samplers
  and the spot shadow map are rarely live).
  (2) Page switches: 501 unit-5 binds across 99 pages. The opaque sort is Band, MapClass, ArrayPage, TextureId,
  so each (band, map class, page) group binds once; depth-sorted blend draws (274 batches) switch pages freely.
  Measure the opaque/blend split before changing the sort.
  (3) Done 2026-12-17 (archive "Static layer merging"): same-page arena batches that differ only in base texture
  now draw as one call with per-vertex layer slots; London City sorted opaque calls 1,766 → 1,281. What is left
  of this lever: ~230 calls lost because a group's members interleave with members in another page of the same
  texture size (`mergeCensus.memberRunDraws` vs `groupPages`) and ~280 because one group spans several pages
  (`groupPages` vs `groups`).
  (4) *2026-12-17 (archive "Material uniform calls", "Program switches from 2D base textures").* Material uniforms
  9,171 → 3,528 per frame; opaque-white maps left unbound so transparent program switches fell from 40% to 24.5% of
  draws. The ~22 per frame data maps also used as a base (`plainCensus.drawnReasons`) still switch to the 2D
  variant; a second, array copy of such textures would remove that (low value).
  *Attributed 2026-12-17* (archive "Merge-group page affinity"): of ~1,190 runs, ~145
  break where a member of another texture shape sits in the index gap and ~60 where a same-shape member sits in
  another page; ~95 more are same-shape page splits. A merge-group page affinity allocator was tried and reverted
  (no change). What is left needs shapes fixed before assembly: the uploaded size differs from the asset's (demand
  cap, discard bias), so the build cannot order members by their final page. A per-slot material table (scalar
  shading inputs per vertex slot instead of in the merge key) would merge only ~72 more groups (821 → 749
  (cell, page, key) groups, `mergeCensus.relaxedGroups`), so the floor is the number of pages a cell's textures span.
- [ ] **Instanced/merged batch submission.** Scene submission was ~7 ms for ~460 batches, and remote-avatar
  batches dominate crowded views; instanced/merged submission (persistent arenas, per-instance attributes)
  is the next large CPU win. Overlaps option (3) above. *Re-measured 2026-12-18* (London City settled): remote
  avatars are no longer the driver (22 opaque + 7 transparent remote batches; the rest are impostor cards); static
  is 1,985 of ~2,060 batches (207 transparent), submit 9.9 ms (~4.8 µs per batch on a throttled run) with 365
  texture-change draws and 3,680 material uniform calls. What is left is the static merge floor described in (3).
- [ ] **Worker-filled dynamic uploads (PBO / `MapBufferRange`) and overlapped particle capture.**
  Impact **L/M** (mobile). Add feature-guarded `MapBufferRange`/`UnmapBuffer` bindings and double-buffered
  VBOs for the flexible/overlay meshes. Run particle `Update`/`CaptureBatches` on a worker between frame
  start and the particle stage, behind a fence for `MoveEmitter`/`SyncEmitters`. Measure `MeshUploadMilliseconds`
  and `ParticleMilliseconds` on a mobile-class GPU first; desktop drivers already copy `BufferData`
  asynchronously. GL calls must stay on the render thread.
- [ ] **GPU skinning shader does many vertex texture fetches per vertex — measure on mobile before changing.**
  Impact **M (GPU/latency)**. `SkinningShaderSource` fetches three RGBA32F palette texels per nonzero
  influence (up to four influences) plus three for the root: worst case **15 vertex texture fetches** and a
  four-iteration loop per vertex, repeated in shadow and main passes. Vertex texture fetch latency/bandwidth
  is more expensive on mobile tile GPUs. Compare GPU stage timings on target hardware, and only if
  vertex-bound consider a fast path for one-influence rigid/body vertices, palette packing/UBO
  alternatives, or reducing duplicate root/influence fetches. *Desktop 2026-12-18:* hiding every avatar in
  settled London City (12 full avatars, the rest cards) saved only 1.2–2.4 ms of GPU scene time, so this stays a
  mobile-only question.
- [ ] **Add a SIMD-ready data/layout pass before hand-vectorizing.** Impact **enabler**. Most hot loops are
  AoS record structs (`WorldVertex` 84 B, `Particle` class, `WorldParticleVertex`) with per-item branches, so
  JIT auto-vectorization is limited and portable SIMD gains would be small. Introduce SoA scratch spans for
  positions/normals/colors/ages in geometry/particle/animation loops, prefer `Vector4`/`Vector128<float>` or
  `Vector<T>` with `IsSupported` guards for mobile ARM64 (NEON is baseline) and x64 fallback, keep 128-bit
  lanes as the common denominator (do not require AVX2/AVX-512), and measure each item against the 16.67 ms
  frame budget plus static/flexible/overlay build timings and render-regression captures.
