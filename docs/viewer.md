# FopSLop Viewer: agent guide

Condensed working knowledge for `LibFopSLop.Avalonia` (Avalonia 12 desktop viewer on LibFopSLop; OpenGL
World tab through ANGLE/D3D11 on Windows). Where code lives: `docs/agent-source-map.md`. Completed work
history with measurements: `docs/archive/todo/`. Open work: `docs/renderer-todo.md`, `docs/parity-todo.md`,
`docs/viewer-todos.md`.

## Rules that are decisions, not accidents

Keep these unless the user changes them.

- **Parity source.** Behaviour follows the official viewer (`D:\libs\viewer\indra`, read-only; secondary:
  `D:\libs\Aurora-Viewer`; other open viewer forks are an alternate area to look for Second Life logic).
  Use LibFopSLop only for grid communication; extend the library instead of working around it.
- **Dialog parity.** A new or changed dialog offers every option the official dialog offers; ours may add
  hierarchy, larger targets, keyboard flow and text alternatives. If the library blocks an option, extend
  the library rather than dropping it (About Land, Group Info, item/object properties follow this).
- **Accessibility is first-class.** Every control has a UIA name and help text; chat, IMs, notifications
  and system messages go to polite/assertive UIA live regions and optional SAPI self-voicing; the
  transcript is one selectable text surface; permission-granting buttons start off, closing a permission
  dialog denies, destructive confirmations focus **No**; image elements have accessible names; maps are
  visual companions whose actions are also reachable from lists and fields.
- **Deliberate divergences from the official viewer:**
  - A plain left click is touch/grab only. Typed click actions (Sit/Pay/Buy/Open/Zoom) are offered from the
    right-click menu instead, so a click never sits, pays or buys by accident. A disabled click action
    swallows the click.
  - Pointer pitch is inverted in mouselook, flycam and drag-orbit (by request); yaw and dolly are not.
  - The World tab's nearby-chat bar is hidden until Enter; a send or Escape folds it away.
  - Middle-drag pan is a non-official convenience.
  - Default sky clouds use the authored `cloud_id`/procedural smoothstep; the official `cloudsF.glsl`
    density model is `cloudModel` mode 1 (A/B only). The authored sky palette is the default; the full
    per-pixel atmosphere is the `atmosphereGradient` A/B.
  - Off by default (as upstream or by choice): HDR tone mapping, CAS, depth of field, SSR. FXAA is the
    default AA; SMAA is selectable; MSAA is not upstream.
- **Known limits:** no voice; no MFA/terms-acceptance flow (reported with an explanation); uploads take
  caller-encoded assets only (JPEG2000, Ogg Vorbis, `.anim`), apart from profile pictures, which are
  resized to ≤256 px power-of-two and encoded losslessly in-tree; no chat history from before connect;
  group administration covers everyday membership, notices and chat; passive URLs/objects never open
  without confirmation.

## Build, run, settings

```powershell
dotnet build LibFopSLop.Avalonia/LibFopSLop.Avalonia.csproj
dotnet run --project LibFopSLop.Avalonia/LibFopSLop.Avalonia.csproj
```

- .NET 11 SDK; Windows 10+ is primary (SAPI self-voicing, DXGI VRAM query, Win32 cursor recentering).
- Settings: `%LOCALAPPDATA%\LibFopSLop\viewer\settings.json` (camelCase; loader also accepts PascalCase).
  `LIBFOPSLOP_VIEWER_TEST_SETTINGS=<path>` swaps in a throwaway file (deleted on exit).
- Remembered passwords use DPAPI. Chat logs: `%LOCALAPPDATA%\LibFopSLop\viewer\<account>\logs`.
- Auto-login (Debug builds, or Release with diagnostics opted in; `ViewerTestHooks`): `LIBFOPSLOP_VIEWER_TEST_USER`, `_DIGEST` (base64 of the 16-byte legacy MD5
  digest, fed through `LoginCredential.FromDigest`; typing it into the login form double-hashes it and the
  grid answers `LoginRejected`), `_START`, plus `_SETTINGS`, `_THEME`, `_DISCONNECT`, `_NEIGHBOR_REGIONS`.
  Smoke accounts live DPAPI-protected in `%LOCALAPPDATA%\LibFopSLop\smoke-test.json`; never print or commit
  credentials or digests. `tools/start-live-viewer.ps1 -Start 'Ahern/128/128/30' -WaitConnected`
  launches a live viewer on diagnostics port 18767 and prints its pid (`-ClientIndex 1` for the peer
  account, `-SettingsJson` to preload preferences, `-LogOutput` for stdout/stderr in `agent-temp/`).
- Live testing happens in Ahern or Dore. Stop only processes you started, by PID.

## Diagnostics server

Opt-in and loopback-only (`127.0.0.1`); normal clients never open it.

- Enable: `LIBFOPSLOP_DIAGNOSTICS=1` (default port 46290, or give a port number),
  `LIBFOPSLOP_DIAGNOSTICS_PORT=<port>`, `LIBFOPSLOP_DIAGNOSTICS_TOKEN=...` (then `?token=`, `X-Diagnostics-Token`
  or bearer), `LIBFOPSLOP_DIAGNOSTICS_LOG=<file>` (appends JSON events).
- Source of truth: `Services/DiagnosticsServer.cs` — `RouteAsync` holds the GET routes, `HandleInputAsync`
  the `POST /input {"action":...}` dispatch (early-return blocks, then `switch (action)`). Read the handler
  for exact parameters. Unhandled route failures answer HTTP 500 `{error, type}`.
- `tools/sl.ps1` is the CLI: `status [dot.path]`, `get <endpoint> [path]`, `do <action> key=value ...`
  (values auto-typed; raw `{json}`/`[json]` allowed), `key key=W down=true`, `wait <path> <op> <value>`,
  `watch <path>`, `events [-Category x] [-Count n] [-Follow]`, `perf [-Seconds n] [-GpuTiming]`, `doctor`,
  `shot <file>`. Default port 18767 (live); `-Port 18766` for the fixture. Exit codes: 0 ok, 1 wait
  timeout/doctor failure, 2 request/usage error.

### GET endpoints

| Endpoint | What it answers |
| --- | --- |
| `/status` (`/`, `/health`) | Everything: `renderer.*` (frameTiming, stages, stagesAverage, gpuStages(Average), frameLoop, meshBuilds, drawStats, textureCache, loadTimeline, dynamicResolution, qualityResources), `runtime.window`, `timers`, `scene`, `camera`, movement, animations, objectCache. |
| `/events` (`/logs`) | Event ring (`?after=&category=&count=`). Categories include `trace` (Trace warnings/GL problems), `frame-hitch`, `pointer`, `context-menu`, `neighbor`, `environment`, `gesture`, `manipulator`, `asset-cache`, `avatar-texture`, `renderer`. |
| `/world`, `/objects`, `/object?id=\|localId=` | Scene summary; region object list (`owned=1`, `worn=1`, `observed=1`); one object's full wire + scene state (volume params, TextureEntry faces, glTF overrides, composed `faceMaterials`, skin). |
| `/avatars` | Render tier per avatar (`self/full/impostor/proxy/none`), `clouded`, `jelly`, `hidden`, `renderMode`, hover/`renderRoot`; `worn=1` lists worn objects with composed face slots; `complexity=1` adds ARC-style costs and surface area. |
| `/animations`, `/animation?id=`, `/pose`, `/skeleton?id=`, `/overrides`, `/lookat`, `/animesh`, `/gestures` | Signaled vs played animation sets, `.anm` header/constraints, blended sample, composed skeleton, joint overrides, LOOK_AT rows, animesh states, active gestures. |
| `/batches`, `/cells`, `/frames?count=`, `/lights`, `/textures`, `/materials?feature=`, `/material?id=`, `/pbr?object=` | Built draw batches (`sort`, `kind`); static cell storage; per-frame timeline with every CPU stage; light/probe/shadow selection; texture residency and demand buckets; region-wide material discovery (pbr, normal, bump, blend, mask, exclusion, ...); raw glTF; per-face PBR base + override (`codec=1` gives the merged document). |
| `/pick?x=&y=`, `/hover`, `/hudpick`, `/hudmesh`, `/camera`, `/ui?name=\|id=`, `/chat` | Pick without selecting (per-mesh candidates, `pickStats`; x/y are viewport DIPs); tooltip target; HUD picks/mesh; camera state; Avalonia visual tree with bounds/text/focus; open conversations and drafts. |
| `/screenshot`, `/texture?id=`, `/sculptmap?localId=`, `/impostor?id=` | PNG framebuffer (physical pixels); decoded texture; sculpt position map; one-avatar 256² impostor bake. |
| `/environment`, `/parcel`, `/pathfinding`, `/inventory`, `/objectinventory?id=`, `/offers`, `/scriptprompts`, `/avatarxml`, `/effects` | Active EEP document and resolved sky (`?position=`); current parcel and `canBuild`; pathfinding rows; inventory folders; task inventory with `canOpen`; pending offers; pending script dialogs/permissions; appearance XML dump; ViewerEffect rows. |
| `/memory`, `/allocations?seconds=&top=`, `/config` | Heap/working set; sampled allocation types/threads over a window; server config. |

### Input actions (`POST /input`)

Toggles take `{"enabled":bool}` and report their state under `/status.renderer.*`; omitted fields keep
their value. Main groups:

- **Navigation/UI:** `selectWorld`, `selectChat`, `activateWindow`, `key` (raises a real Avalonia key event;
  `sourceId`/`sourceName` retarget), `uiFocus`, `composer`, `worldChat`, `sendChat`, `say`, `hitTest`.
- **Pointer/camera:** `press`/`move`/`release`/`wheel` (with `modifiers`, `clickCount:2`), `rectSelect`,
  `orbit`, `zoom`, `resetCamera`, `focusCamera`, `cameraPose`, `look`, `zoomObject`, `fieldOfView`,
  `mouselook`, `pickAvatar`, `doubleClickAction`, `navigateMarker`.
- **Objects/editing:** `select`, `edit`, `transform`, `manipulator`, `linkedParts`, `faceMode`, `faceSelect`,
  `contextMenu`, `scripts`, `derender`, `touchObject`, `touchHud`, `createObject`, `buildPrimitive`,
  `setObjectPermission`, `setObjectSale`, `shapeParams`, `pbrOverride`, `objectMotion`, `objectState`,
  `objectFlags`, `textureEntry`, `showObjectProperties`, `openObjects`.
- **Movement/teleport:** `walk`, `turn`, `stopWalking`, `stand`, `sitGround`, `teleport`, `teleportLocal`,
  `teleportRegion`, `teleportRegionByName`, `hoverHeight`, `away`.
- **Social/prompts:** `scriptDialog`, `scriptPermission`, `friendOffer`/`friendRespond`/`friendRemove`,
  `inventoryOffer`/`inventoryRespond`/`inventoryTrash`, `teleportOffer`/`teleportRespond`, `blockAvatar`,
  `gesture`, `gestureKey`, `gestureRefresh`, `playAnimation`/`stopAnimation`/`stopAllAnimations`.
- **Avatars:** `impostors`, `avatarComplexity`, `avatarSurfaceArea`, `avatarComplexityMode`,
  `avatarRenderMode`, `jellyColorize`, `avatarCloud`, `avatarDebug` (filters incl. `uvChecker`),
  `avatarAnimation`, `avatarParallel`, `constraintsEnabled`, `attachmentBones`, `physicsTest`, `lookAt`,
  `pointAt`, `resetSkeleton`, `reloadAvatar`, `dumpAvatarXml`, `remoteAvatarArena`.
- **Render A/B toggles:** `bloom`, `tonemap`, `cas`, `antiAliasing`, `antiAliasingDebug`, `dof`, `ssr`,
  `ssao`, `ssaoDebug`, `debugView` (1 normals, 2 unlit albedo, 3 plain albedo), `materialChannels`,
  `materialDebug`, `legacyBump`, `pointShadows`, `spotShadows`, `directionalShadows`, `shadowTaps`,
  `shadowCascades`, `shadowDebug`, `defaultProbe`, `probeIrradiance`, `recaptureProbes`, `water*`
  (refraction, shoreline, blur, fog, fresnel, reflection, exclusion and their debug views), `atmosFog`,
  `atmosphereGradient`, `atmosphereOverrides`, `cloudModel`, `sunTextureOverride`, `environmentPosition`,
  `environmentPush`, `experiencePermission`, `transparentOrder`, `staticDrawSort`, `hud`, `hoverText`,
  `chatBubbles`, `chatBubble`, `nameTagDepth`, `particles`, `spawnEffect`, `freezeTime`, `renderScale`, `workBudget` (`capacity`, `lowPriority`),
  `dynamicResolution`, `frameCap`, `renderPump`, `jpeg2000Decoder`.
- **Overlays:** `beacon`, `showBeacons`, `beaconCategories`, `skyBeacons`, `banLines`, `propertyLines`,
  `parcelOwners`, `parcelOverlay`, `hiddenSelection`, `highlightTransparent`, `lightRadius`,
  `probeVolumes`, `selectionOutlines`, `selectionBeam`, `hoverTips`, `performanceOverlay`.
- **Measurement/maintenance:** `resetPerformance`, `benchmark`, `gpuTiming`, `samplerBenchmark`,
  `invalidateStaticCells`, `staticArenaUploads`, `staticAssemblyPool`, `collectGarbage`, `traceProbe`.

## Tools and fixture

- **Offline fixture:** `tools/start-world-fixture.ps1 -Port N` (default 18766; isolated `{}` settings).
  Switches/env: `-Avatars N` (`LIBFOPSLOP_WORLD_FIXTURE_AVATARS`, crowd arc 10–45 m; nearest wears a
  flexi), `_DENSITY` (N×N prim pairs, ≤128), `_PARTICLES`, `-Foliage`, `-Grab` (green/orange/red prims 300–302
  for ActiveCenter/NonPhysical/Locked), `-Alpha N` (glass pane stacks), `_MOVING`, `_EDIT`, `_UNIQUE_TEXTURES`.
  The fixture starts on the Chat tab and renders nothing until `selectWorld` (+ `activateWindow`).
  Blinks are held open so captures stay deterministic.
- **Render regression:** `tools/render-regression.ps1 -BaseUrl http://127.0.0.1:18766` captures six views
  (`default`, `water`, `mask`, `hud`, `reflection`, `beam`) with a frozen clock, particles off and a forced
  probe recapture, and compares with `agent-temp/render-baseline/`. `-UpdateBaseline` only after looking at
  the images; `-QualityLevel` (default 2) is part of the baseline; `<view>-alt.png` is an optional second
  accepted baseline.
- **Benchmarks:** `render-view-benchmark.ps1` (per-view pacing, `-Compare`, `-GpuTiming`),
  `benchmark-world-fixture.ps1`, `benchmark-live.ps1` (one JSON object; `-ColdObjectCache`, `-ColdDiskCache`,
  `-Location`), `interaction-benchmark.ps1`, `capture-ab.ps1` (before/after pixel diff around an action).
- **Window/UI helpers:** `tools/ui-window.ps1 list|read|invoke|capture` (list a process's windows, dump a
  dialog's controls or select a tab, invoke a control by automation name, desktop screenshot) for Avalonia UI
  the diagnostics server does not expose; `tools/image-diff.ps1` compares two existing PNGs.
- **GUI smoke:** `tools/gui-live-smoke.ps1` drives the real window through UI Automation with two smoke
  accounts; focused `-Only*` checks (ScriptDialog, InventoryCreate, PickTeleport, GroupLeave, GroupInfo,
  GroupModeration, GroupNotice, AboutLand, Map, LibraryActions, LandmarkTeleport, StaleLandmark, ProfileLeave,
  ProfileImage, Disconnect, GroupChat, Presence, PictureInfo). Fixtures live in `LibFopSLop.LiveTests`
  (`gui-script-fixture`, `gui-group-notice-fixture`, `gui-peer-walk`, `gui-peer-away`, `gui-peer-pointat`,
  `gui-peer-reset`). If incoming checks fail, check the first account has not muted the second.

## Measuring performance

- Reset, run 5–10 s, read: `do resetPerformance` → `/status.renderer.frameTiming` (600-frame p50/p95),
  `stagesAverage` (check `stageSamples`), `runtime.window` (alloc/s, GC), `/frames?count=240`, `frame-hitch`
  events. `benchmark` does it in one call; `sl.ps1 perf` too.
- The development laptop (Intel Iris Xe) throttles: live numbers swing 3–4x with `% Processor Performance`.
  Compare builds back to back or on the fixture.
- Foreground the window first: inactive windows present at ~4 FPS.
- Never measure pacing with `gpuTiming` on: ANGLE blocks on query reads (render 2.2 → 7.7 ms, 30 FPS lock).
  Use `gpuStagesAverage` over a reset window for GPU A/Bs.
- 33 ms frames with a cheap CPU render usually mean the GPU cost is over one refresh (check the counter below), less often the compositor
  (`animationFrameIntervalMilliseconds` > 20); `renderPump` is only a manual probe; `frameCap` 57/58 makes it
  worse.
- ANGLE cost model: a texture-binding change costs ~10–16 µs inside the next draw vs ~2–4 µs for uniforms only,
  and each active sampler adds ≈0.35–0.9 µs per texture-changing draw. Drive down `drawStats.textureBindCalls`.
- `renderScale 0.5` barely changing FPS means CPU-submission/upload bound, not raster bound.
- Crowd/streaming performance is measured in **London City (128,128,25)**: ~60 avatars, 7,500+ objects
  (`teleportRegionByName {name, positionX, positionY, positionZ}`). A fresh arrival keeps streaming for
  minutes; compare the same seconds-after-arrival window. Check `% Processor Performance` first.
- Environment switches for A/B: `LIBFOPSLOP_KEEP_TEXTURE_PAYLOADS=1` (keep CPU texture payloads after upload),
  `LIBFOPSLOP_IDLE_TEXTURE_SECONDS` (idle GPU texture eviction, 0 off), `LIBFOPSLOP_AUX_PASS_SHARE=1` (no
  probe/spot-shadow duty cycle), `LIBFOPSLOP_WORK_PRIORITY=low` (background jobs below normal priority).
- GPU-bound check that works under vsync: GPU ms per frame ≈ `\GPU Engine(pid_<pid>_*engtype_3D)\Utilization Percentage` × frame
  interval. On the Iris Xe laptop the fixture is fill-bound (scene pass ~20 ms GPU): uniform branches in the uber
  fragment shader do not skip work under ANGLE/D3D11, so feature toggles barely change GPU cost (`docs/renderer-todo.md`, A1).
- `start-world-fixture.ps1`, `start-live-viewer.ps1` and `benchmark-world-fixture.ps1` launch the Release build
  (`-Configuration Debug` to override); rebuild Release before measuring. A running viewer locks its exe, so
  stop it before building.
- Memory: `/memory` for the budget and cache sizes, `dotnet-gcdump collect -p <pid>` + `dotnet-gcdump report`
  for a type census (first column is one object's size; multiply by the count), `/allocations?seconds=&top=`
  for allocation rate by type.
- Pitfalls: the status-line FPS is a 600-frame mean; `drawStats` covers the last main-view pass only;
  `renderer.stages` is the last frame, `stagesAverage` the window; shadow stats describe the last capture.

## Renderer architecture (facts worth knowing before changing it)

- **Pipeline:** forward GLSL ES 3.00 uber-shader (inline sources in `WorldViewport.cs`), offscreen scene target
  (RGBA16F when HDR), opaque → pre-water alpha → water copy/surface → post-water alpha (particles interleaved
  far-to-near with face runs) → glow → post (bloom, tone map, CAS, DoF, FXAA/SMAA, SSAO multiply). The main
  shader is at the ES 3.0 16-sampler limit; new samplers need a measured reason (`samplerBenchmark`).
- **Program binary cache** (`GlProgramBinaryCache`) speeds start-up; shader-compile fallbacks surface as
  `trace` events.
- **Static geometry:** 32 m cells assembled from per-object cached fragments (44-byte packed vertices + 4-byte
  pick tags, no `WorldVertex` array retained); cells share one arena VBO/IBO/VAO; opaque draws are texture-sorted
  across cells; legacy texture transforms are baked into UV0 (authored ST in UV1 for picking). The static
  revision advances only for content the static mesh consumes; builds are completion-anchored (3× last build,
  1–10 s; ≥1 s builds hold off 20 s while content still streams). Cell reuse uses a 25% camera-distance band.
- **Dynamic geometry:** flexible prims (`LLFlexibleObject` simulation, region wind), moving/animesh objects,
  self/remote avatar overlays (per-avatar GPU arena; repack on change because incremental `BufferSubData`
  stalls ANGLE), HUD (rebuilt ≤4×/s, signature-checked). Mesh upload packing runs on workers.
- **Avatars:** official skeleton/LAD/LLM assets; visual params in wire order; client-side wearable compositor for
  self; Bakes-on-Mesh sentinels resolve to baked/composited faces (never downloaded); LLPhysicsMotion; .anm
  priority blending, hand poses, blinks, constraint solver, head/eye/editing motions. Tiers
  (`World/WorldAvatarOverlayBuilder.cs`, `Controls/WorldViewport.Impostors.cs`): 12 full-detail remote
  avatars (`RenderAvatarMaxNonImpostors`); ranks 13–24 are forced impostor cards (256² bakes of their real
  overlay, ±2-rank hysteresis); distant full avatars may also be carded (preferred-card limit); jelly dolls are
  always cards; past the 24 built avatars, merged proxies. Card bakes are duty-capped to ~5% of wall time (the next
  bake waits 20× the last bake's duration) and skip avatars without uploaded batches. Loading cloud until shape + head/upper/lower
  bakes decode (60 s cap). Bakes decode at 512 (remote), 1024 for self and the 3 nearest within 8 m (released
  beyond 16 m). Rigged attachments never draw through an identity palette (rest-pose fallback). Avatars are
  picked by their 26 collision volumes, never by rigged meshes.
- **Textures:** in-tree JPEG2000 (`LibFopSLop.Jpeg2000`) decodes at the discard level for the demand cap (1024
  px, 512 on Low); BC1/BC3 compressed on workers and uploaded compressed when S3TC exists; RGBA dropped after
  compression (1-bit pick mask kept). Opaque means alpha ≥ 254. GPU budget per tier (512 MiB/1/2 GiB) with
  eviction then resolution reduction. Pending textures render mid-grey. Progressive HTTP Range previews
  (8/32/64 KB prefixes) for demand-capped textures, refined later (`LIBFOPSLOP_PROGRESSIVE_TEXTURES=0` off).
- **Transparency:** official alpha rules (blend faces without alpha draw opaque; 1-bit alpha → alpha-mask pass;
  faces under 8 px dropped); static blend faces re-sorted far-to-near per face into material runs; rigged alpha is
  a depth-writing pre-pass ordered by avatar then attachment point; hair/skirt use LLViewerJoint's 3-pass/2-pass
  sequence by pixel area.
- **Lighting:** EEP day cycle (region/parcel/experience-push layers, altitude tracks, 5 s / 1 s transitions);
  8 point lights + 2 projectors chosen per batch by the official priority; directional cascades (4 on High/Ultra,
  2 below) with hardware-compared PCF; spot/point shadow atlases cached until a caster moves; reflection probes
  (two nearest cubes blended, radiance mips, irradiance in the top mips) plus a camera-following default probe;
  SSAO darkens ambient only; legacy emboss bump with a footprint-aware step; standard bump maps 3–17.
- **Water:** official 3-wave ripples or authored normal map, `waterF.glsl` Fresnel, half-res refraction copy with
  distortion and shoreline fade, invisiprim exclusion mask, planar reflection (High/Ultra, 512², ≤ every 8th
  frame), underwater fog model, pre/post-water alpha split.
- **Motion:** self and moving prims are dead-reckoned per frame (`interpolateLinearMotion`, 2–3 s phase-out;
  angular velocity spins indefinitely) without bumping the static revision.
- **ANGLE/Intel gotchas:** allocate RGBA16F with `GL_HALF_FLOAT` even for null data (else 0x8CD6 incomplete);
  `glGenerateMipmap` on RGBA16F is rejected; duplicate cross-stage uniforms with different precision fail to
  link (pass via varyings).
- **Animation tick** (30 Hz) only runs while the World tab is selected.

## Caches and networking

- Asset disk cache: `%LOCALAPPDATA%\LibFopSLop\assets\v1` (2 GiB LRU) for textures, bakes, meshes, glTF,
  animations, sounds. Decoded-texture cache `decoded-textures-v1` (`LFTEX003`, 512 MiB; v2 rejected because
  a Skia `InstallPixels` experiment wrote zero RGBA). Object cache: `viewer/object-cache/v1` (gzipped JSON per
  region keyed by local id + CRC, with persisted material overrides); `ObjectUpdateCached` hits restore objects
  without a simulator request. Overrides: `LIBFOPSLOP_ASSET_CACHE_DIR`, `_OBJECT_CACHE_DIR`,
  `_MESH_BLOCK_CACHE_DIR`, `_DECODED_TEXTURE_CACHE_DIR`.
- HTTP: 32 connections per server (HTTP/2 preferred), texture/mesh download windows adapt 4–16 / 4–24.
  Regions without ViewerAsset fall back to the public asset CDN by UUID.
- Login object updates are coalesced on a 40 ms timer (8 ms budget; 24 ms while the settling cover shows).
  The first AgentUpdate carries the real draw distance.
