# Viewer rendering, HUD and input TODO

Started 2026-12-09. Work top to bottom; check items as they are verified. Mark anything needing a new NuGet/package
or new installed software as **BLOCKED** and report it instead of installing.

Reference material: `last.jpg` (official viewer, HUDs attached, saved location), `hud.jpg` (HUDs against sky), official
viewer source at `D:\libs\viewer\indra`.

## A. Draw distance control

- [x] Add an explicit persisted draw distance option independent of quality: 32, 64, 96, 128, 192, 256, 512, 1024
  (labelled Unlimited). Default 96.
- [x] Feed the chosen distance into static mesh building, avatar overlays, terrain patches, culling, shadows, probes,
  particles and LOD selection (all currently use `WorldViewport.GetDrawDistance`).
- [x] Add the control to the World tab and show it in diagnostics.
- [ ] Verify a dense region with tens of thousands of objects can be capped to 32 m and that low distances stop building
  far geometry.

## B. HUD rendering (attachments on HUD points 31–38)

Research notes from `D:\libs\viewer\indra`:
- HUD points are attachment points 31–38 parented to the avatar's virtual `mScreen` joint. From
  `newview/character/avatar_lad.xml`: 31 Center2 `(0,0,0)`, 32 TopRight `(0,-0.5,0.5)`, 33 Top `(0,0,0.5)`,
  34 TopLeft `(0,0.5,0.5)`, 35 Center `(0,0,0)`, 36 BottomLeft `(0,0.5,-0.5)`, 37 Bottom `(0,0,-0.5)`,
  38 BottomRight `(0,-0.5,-0.5)` in HUD space (x = depth toward screen, y = horizontal with +left, z = vertical with +up).
- HUD objects are drawn in a separate pass (`LLViewerDisplay::render_hud_attachments`,
  `llviewerdisplay.cpp:1266`) with an orthographic camera looking down +X, origin `(-1,0,0)`, axes
  `(1,0,0),(0,1,0),(0,0,1)`. Only HUD render types are enabled; normal world/water/atmosphere stages are skipped.
- Projection from `get_hud_matrices` (`llviewerdisplay.cpp:1399`):
  `ortho(-0.5*aspect, 0.5*aspect, -0.5, 0.5, 0, hud_depth)` with `proj[2][2] = -0.01`, then scaled/translated by the
  screen region. Model = `OGL_TO_CFR_ROTATION * translate(-hud_bbox.center.x + hud_depth*0.5, 0, 0) * scale(zoom)`.
  `hud_depth = max(1, hud_bbox.extent.x * 1.1)`. HUD zoom comes from `LLAgentCamera::mHUDCurZoom`
  (0.1–1.0, selection can scale it).
- `LLViewerJointAttachment::setupDrawable` marks every face of a HUD attachment and its children `HUD_RENDER`
  (`llviewerjointattachment.cpp:129`). HUDs exist only on the self avatar (`initAttachmentPoints` skips HUD joints for
  other avatars). HUD textures use `BOOST_HUD` and always highest detail (`llvovolume.cpp:843,1632`).
- `LLToolPie` handles HUD picks separately; hover tips are suppressed for HUDs (`lltoolpie.cpp:436,1047`).

Implementation plan:
- [x] Add the HUD point table and HUD-space → render-space mapping (`WorldHudLayout`) plus
  `WorldAttachmentHierarchy.TryFindAttachmentRoot` to group HUD linksets. Builds and tests green.
- [x] Identify self-avatar HUD linksets/roots from `WorldScene` (attachment points 31–38) instead of skipping them in
  `WorldAvatarOverlayBuilder`.
- [x] Build a HUD mesh in HUD space: `WorldHudOverlayBuilder` maps each HUD object's avatar-local transform plus the
  attachment-point offset into orthographic render space (x horizontal scaled by aspect, y vertical, z depth), with
  alpha-resolved batches. `WorldHudOverlayTests` verifies centre and top-right placement.
- [x] Draw a HUD pass after post-processing with an orthographic projection over the whole viewport, depth cleared,
  blending/culling matching world materials, sorted opaque then depth-sorted transparent. `WorldViewport` now builds and
  uploads the HUD mesh when the scene/attachment version, self avatar or aspect changes, and draws it after
  `CompleteFrame` with lighting, fog, shadows, probes and skinning disabled. HUD root transforms rebuild from the scene
  each time attachment poses change.
- [x] Add HUD picking/click pass-through: `TryPickAt` tests the HUD mesh first with the orthographic HUD projection, so
  clicking a HUD selects the HUD object rather than the world behind it.
- [x] Rigged HUD mesh parts: skinned HUD attachments now use their avatar attachment palette on the CPU
  (`scene.AvatarAttachmentSkins`) when the HUD mesh is built; HUDs do not enter the animated overlay/palette-texture path.
- [x] **HUD textures were never uploaded**: every HUD and its child prims rendered as white rectangles. The texture
  upload/active-set path only tracked the static, self-avatar, remote-avatar and flexible meshes, so a HUD-only texture
  dequeued by `UploadPendingTextures` failed the "used by an active mesh" check and was dropped; `DrawBatch` then bound
  the white fallback for every HUD face. `WorldViewport` now collects `_activeHudTextureIds` when the HUD mesh uploads
  (and rebuilds the HUD mesh when the texture revision changes so alpha-resolved materials refresh), includes the HUD
  set in `ActiveTextureIds`, `ResolveActiveTexture`, the upload check and the VRAM trim, and refills missing HUD
  textures after the HUD upload. The demand pass also treats HUD attachments as `BOOST_HUD` (priority 0) so their
  textures decode at the quality tier's cap instead of the distant/tiny 128 px bucket. `/status`
  `renderer.textureCache.hudTextures` / `hudTexturesResident` expose the set.
  The offline fixture now wears a HUD panel plus a child prim on HUD Center using a HUD-only checker texture, so the
  whole path is checkable without a grid login: `renderer.meshBuilds.hudBatches/hudVertices` show the screen mesh and
  `hudTextures/hudTexturesResident` show the upload. Doing this exposed a diagnostics bug: `CompletePendingCapture` ran
  inside `CompleteFrame`, before `DrawHud`, so `/screenshot` never contained HUDs; captures now happen after the HUD
  pass (the settling branch captures the cover after `CompleteFrame`, since it skips the HUD draw). Verified in the
  fixture: the magenta/green HUD checker renders over the scene for both single- and double-sided materials. A live
  recheck with a real HUD-wearing avatar remains.
- [x] Live recheck with real HUDs at Moose Beach (2026-12-09): `/status` reported 51 HUD textures with 50 resident, and
  the viewport screenshot showed the central control panel ("Action / Animation / Delay / Sound / Reset / Test / Build"),
  the pony icon HUD and the right-edge hands HUD fully textured over the scene — no white rectangles.
- [x] **HUD toggle-sphere colours**: the round indicators next to Action/Animation/Delay/Sound/Deferred/Link/Displayname
  now render green/red exactly as in `hud.jpg` (Action green, Animation red, Delay green with the red slider fill, Sound
  red, Deferred red, Link red, Displayname green); the Delay slider fill (red at 0–2) and the atlas panel are visible too.
  Root cause: the HUD overlay builder mapped HUD-local depth to absolute render z, so the panel sat nearest the camera
  and the button children floated behind it. `WorldHudOverlayBuilder` now mirrors the depth and pushes the whole mesh in
  front of the near plane, matching the official camera's bounding-box depth normalization
  (`llviewerdisplay.cpp:get_hud_matrices`, bbox extent × 1.1, bbox centre at depth/2). The 45 TextureEntry faces are a
  decode artifact (the client decodes the protocol maximum of 45); the root is still a six-face classic box, and its
  seven toggle indicators are child sphere prims with TE colours, not atlas art. The children are rendered at their
  unscaled linkset-local positions, which are metres relative to the root (the X offsets around −1.46 are the layering
  depth that puts them in front of the panel).
- [ ] **HUD clicks trigger the scripted buttons**: the touch SurfaceInfo convention is now the official viewer's:
  ST is the raw picked face surface coordinate (bottom-left origin, no V flip) and UV is `LLFace::surfaceToTexture(ST)`
  (the face's legacy centred texture transform applied; identity equals ST). `WorldMeshPicker.TryPickHud` culls back
  faces like the HUD pass, reports ST/UV, and now picks the visible button child instead of the panel (an Action-sphere
  click selects that sphere's local id). `TouchSurfaceInfo` carries the picked face/ST/UV. Opened with
  `WorldSceneTests.SurfaceToTextureMatchesTheViewerPickTransform` and two picker tests; `touchHud`/`objectFlags`/`hudmesh`
  diagnostics are documented in the Avalonia README. *Remaining live issue:* the HUD still does not react — no
  ObjectImage, no TE colour/texture change, no sound/chat — even though every point-35 prim reports
  `Scripted, HandlesTouch, OwnedByYou, clickAction=Touch`, the outbound `ObjectGrab`/`ObjectDeGrab` are confirmed on the
  wire with the correct local ids, and the sweep covered faces 0/2/4/5, raw/flipped U/V ST, explicit ST/UV, surface
  face 0/1/2, menu touches, and the region-position SurfaceInfo. Next hypothesis: the script gates touch on a condition
  this client does not satisfy (e.g. a specific link/prim, an internal state set elsewhere, or touch_start/touch_end
  timing); it needs in-world script instrumentation rather than another surface variant.
- [ ] Verify against `last.jpg` and `hud.jpg` (blocked on the exact Bonifacio top-right spawn; see Blockers).
- [x] **Compose glTF mesh materials with the prim's TextureEntry tint**: `WorldScene.AddOrUpdate` and `ApplyGeometry`
  used to replace `FaceMaterials` with `geometry.Materials` whenever the mesh asset had materials, discarding the
  prim's TE colour/alpha/fullbright. `WorldScene.ComposeMeshMaterials` now overlays one material per overlapping face:
  the mesh keeps its normal/specular/PBR/emissive/occlusion maps and glTF conventions; the TE contributes only the
  diffuse state it explicitly carries (a real texture and its transform/animation, non-white RGB, non-opaque alpha,
  fullbright, glow, shiny, bump, planar, legacy material). Neutral TE faces return the original mesh list (no churn);
  composed arrays that compare equal reuse the stored list so identical updates stay no-ops. Covered by five
  `WorldSceneTests` (437 Avalonia tests in Release). Live visual check with tinted mesh prims/HUD faces still open.
- [x] Diagnose silent protocol drops: standalone `ObjectExtraParams` is now applied — its rows replace/clear the
  stored light, flexible, light image, sculpt, extended-mesh, reflection-probe and render-material parameters and
  publish an `ObjectChangedEvent`, so script-driven changes reach the scene (`SessionTests` inbound test plus a
  decoder test for every encodable parameter type). Classic `ObjectMaterial` (legacy wood/metal/glass byte) and
  `ObjectShape` remain unapplied; the official viewer in `D:\libs\viewer\indra` only writes them outbound, so they
  are counted instead: `ObjectsClient.UnhandledMessages` exposes `UnhandledObjectMessages(ObjectMaterial, ObjectShape)`
  with a `SessionTests` counter test, and `/status` reports the counts as `unhandledObjectMessages`.
- [x] **HUD clicks reach the scripts**: an unmodified left click on a HUD prim now selects it and sends
  `ObjectGrab`/`ObjectDeGrab` carrying the picked face and llDetectedTouch* coordinates through
  `MainViewModel.TouchObjectAsync(..., announce: false)`, so `touch_start`/`touch_end` fire without transcript spam.
  `WorldViewport.ResolveLeftPressAction` keeps avatar drag-orbit and modified-left camera focus unchanged;
  `TryPickAt` reports the HUD pick, and `WorldMeshPicker.TryPickHud` prefers smaller coincident surfaces and returns
  the face + interpolated UV. Live diagnostics confirm `HUD click touch requested` and `Touch request sent` with the
  picked object, face and UV. Covered by `WorldViewportTouchTests` (6 gesture cases) and the picker tie-break test.
  *Remaining live issue:* every pointer position over this HUD resolves to its root panel prim (attachment point 35),
  not the visible child buttons, and the HUD's state does not change after the touch; see the toggle-sphere item.
- [ ] Verify against `last.jpg` and `hud.jpg` (blocked on the exact Bonifacio top-right spawn; see Blockers).

## C. Main player walking animation

- [x] Track self locomotion from `client.Avatar.Motion.Velocity` each animation tick and request the built-in walk/run
  animation (the roster path only tracked other residents, so the self avatar kept its stand pose while moving).
- [x] Verify live: `/status` during the walk probe reports `selfLocomotion = Walk` and the self animation list includes the
  built-in walk id `6ed24bd8…` (plus the signalled animations), so the local avatar is animating while moving.
- [x] Investigate the missing-clothing capture: it is not a walking-animation regression. The capture at 5 s of walking still
  shows the jacket and hair; the avatar then fell off the platform (z 60 → 26) and crossed into the neighbouring region
  (x 256 → 5). `InitializeOutfit` does re-rez the COF attachments on every region entry, so the white mesh-body gap is
  attachment-restore latency after a crossing, not a permanent loss.
- [x] Keep the previous self avatar and worn linksets visible until the new region's copies arrive:
  `WorldScene.ClearPreservingSelfAvatar` (called from `HandleRegionEntered`) drops region objects but re-adds the self
  avatar and its attachment subtrees under local ids above the simulator's range, preserving their geometry, attachment
  transforms/skins and referenced textures. The first update that carries the same object id replaces the preserved copy.
  Covered by two `WorldSceneTests`; live crossing verification still pending (see Blockers).
- [x] Confirm walk/run blends with idle and stops cleanly while attachments stay on the body. Live Moose Beach
  verification with the diagnostics movement controls: holding Forward moved the avatar (65.27 → 65.70, 67.55) and
  `animationPlayback.selfLocomotion` reported **Walk** with the walk animation playing; releasing it returned to
  **Idle**, `HeldControls` 0, and the worn attachments stayed put (581 worn objects / 581 attachment transforms before
  and after, same 5 pending mesh assets). The first pass exposed a real bug: locomotion was derived only from the
  simulator's returned velocity, which is not echoed promptly for a client-driven agent, so the avatar slid in its
  stand pose (selfLocomotion Idle while HeldControls = Forward). `TrackSelfLocomotion` now falls back to the held
  movement controls (Forward/Backward/Strafe/Up/Down) plus the run toggle when the reported speed is idle, so the walk
  pose starts immediately on keypress. Screenshots in both states show the body and attachments intact.

## D. Mouse camera controls (official Second Life parity)

Official mapping verified in `newview/lltoolfocus.cpp` (`LLToolCamera`) and `newview/lltoolpie.cpp`:
- Alt + left press focuses the picked world/ground point; dragging orbits horizontally and zooms vertically (`pow(0.99, dy)` imperial zoom feel).
- Ctrl + Alt + left drag orbits around the picked point; Ctrl + Alt + Shift + left drag pans with `3 * distance / width` metres per pixel.
- Plain left click selects; a plain left drag that starts on the agent avatar or one of its attachments is mouse steering and orbits the view around the avatar.
- Right click is the object/context action, not a camera orbit.
- Wheel zooms in/out along the camera focus.

- [x] Match the official Alt orbit/zoom, Ctrl+Alt orbit-around-point, Ctrl+Alt+Shift pan, click-to-focus and wheel zoom
  behaviours (existing implementation confirmed against the source; plain left drag on the self avatar/attachments now
  enters orbit/mouse-steering instead of only selecting).
- [x] Decide about the extra right-drag orbit and middle-drag pan: the non-official right-drag orbit is removed — the right
  button now selects and opens an object/ground context menu (Touch, Sit On, Properties, Profile for avatars, Zoom In),
  matching the official right-button pie-menu role. Middle-drag pan is kept as a documented convenience because it does
  not overlap any official gesture. `WorldViewport.ObjectContextRequested` carries the picked object and focus point and
  `MainWindow` shows the menu on button release.
- [ ] Test every gesture against the official viewer behaviour, including sky/ground picks (live verification blocked).

## E. Rendering and input optimization sweep

Large structural items (detail and measurements live in `performance-todo.md`; this is the implementation checklist):
- [x] Spatial cells with per-cell static buffers, so an object change rebuilds only its cell (P7/section 1).
  Per-cell change serials and a CPU-side per-cell geometry cache are in: unchanged cells replay their vertices,
  indices and materials into the static build, so a static edit only tessellates its own cell. The static build now
  emits contiguous per-cell index/batch runs (`WorldMesh.StaticCells` with bounds and reuse flags), and the viewport
  owns one VAO/VBO/IBO per cell: reused cells keep their buffers while only changed cells pack and upload in the
  background, and draw/shadow/probe/mirror passes cull per cell. Each cached cell stores its batched local indices
  and batch runs too, so reused cells skip regroup/sort as well as packing. The static CPU mesh is segmented per cell
  (the merged vertex/index arrays are gone), and picking walks each cell's own arrays. The terrain/water base is
  cached under a generation/terrain-revision/texture-revision/draw-distance/quantized-camera key and replays with its
  GPU buffer. Dense fixture warm rebuilds are **~3–5 ms** (from ~447 ms) with per-rebuild allocation down to ~1 MB,
  all 61 layouts reused; `activeStaticCells`/`staticCellsReused`/`pendingStaticCellUploads` are in `/status`.
  Cell-level occlusion culling remains a separate item.
- [x] Per-object primitive geometry cache: texture-free prim-local templates keyed by effective parameters + detail,
  shared by static, attachment and HUD builds; instances only transform and remap material slots.
- [x] Flexible/moving prims on a separate dynamic mesh path, so they stop forcing full static rebuilds. Flexible prims
  and transform-only-updated prims render from the dynamic mesh; the latter are marked `IsMoving` with a transition
  revision so the static copy is dropped exactly once. Terse motion rebakes only the small dynamic mesh at its cadence.
- [x] Per-object `uModel` matrices for moving prims: their dynamic-mesh geometry is baked object-local (scale only) and
  each frame draws with the scene's current rigid render transform (`TryGetRigidRenderTransform` → render space), so a
  fast mover no longer needs a dynamic rebuild at all. Batches carry `ModelObjectId`; culling, picking, shadows and
  material bounds all apply the same per-frame matrix. `ReplaceObjects` now normalizes `MovingSinceRevision` from the
  source scene's timeline so captured scenes (offline fixture) also join the dynamic build. Fixture screenshot shows
  the moving green box at its updated transform (`modelBatches=1`); 331 tests pass.
- [ ] Avatar impostors / complexity limits for crowds (P5/section 6). The 12-nearest full-avatar limit, matching animation
  cap and low-poly proxy mannequins for the rest are in; pre-rendered billboard impostors and jelly-doll simplification
  remain.
- [ ] Material uniform buffers instead of per-batch uniform calls (section 5).
- [x] Compact vertex format (packed normals/colors, half UV1–3, float UV0 and position; 44 B / 60 B skinned instead of
  72 B), verified in fixture and live avatar rendering.
- [ ] Shader permutations per material/feature instead of the uber-shader (section 3).
- [x] Render resolution scale and dynamic resolution targeting frame time (section 3): fixed 50–100% scales plus an
  Auto mode that adapts the scale to the observed frame time, fixture-verified.
- [ ] Progressive/Range texture fetch (section 4). Projected-radius prioritization and off-screen deprioritization are implemented.
- [x] Persistent per-region object cache advertising `ObjectUpdateCached` (section 4). Terse transforms and lazily fetched properties are not merged into the cached rows.
- [ ] Apply object updates off the UI thread with a per-frame budget (section 7).
- [x] GPU-compressed textures (BC1/BC3) with disk-cached compressed payloads (section 4). ETC2 for hosts without S3TC remains open.

- [x] P3 CPU-RGBA release, per-cell static rebuilds, and the flexible/moving dynamic path (performance-todo sections 1 and 4). Remaining items stay tracked in `performance-todo.md`.
- [ ] Audit every frame stage for remaining allocation and draw-call cost (batch sorting/state keys, material UBOs,
  particle buffers, post-processing, shadow/probe scheduling).
- [x] Audit input path: pointer/keyboard event allocations, dispatcher priorities, redundant camera updates. Key handlers
  reuse a `HashSet<Key>` and switch-based bindings (no per-event allocations); the only pointer-path allocation is the
  occasional right-click context record. Dispatcher timers now use explicit Normal/Default priorities, and camera
  refresh runs once per animation frame rather than per rendered frame.
- [ ] Draw-distance-driven LOD/culling and adaptive quality for weak GPUs.
- [ ] Investigate progressive/streaming asset priorities and background-window throttling.

## F. Blockers

- [ ] **BLOCKED — live verification spawn.** The user asked for the Bonifacio top-right spawn near the people from
  `last.jpg`, and prohibited Lusk. The smoke accounts' saved locations are Sandbox (`smoke-test.json`) and the viewer's
  last-location setting now resolves to Morris. Need the exact Bonifacio/xxx/yyy/zzz coordinate (or log the account in
  there once) before HUD/draw-distance/walking screenshots can be verified against `last.jpg`/`hud.jpg`.
- [ ] Do not install packages/software; mark here and ask first.
