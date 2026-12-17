# Avatar billboard impostors: design memo

Status: **partially implemented.** Written 2026-12-11 from a deep dive into the official viewer at
`D:\libs\viewer\indra` and the current renderer. Line references were accurate for that day's tree; treat them as
starting points, not guarantees. The tracking item lives in `docs/archive/todo/performance-todo.md` section 6 ("Avatar impostors and
complexity limits") and `docs/archive/todo/renderer-todo.md`'s avatar section.

Progress 2026-12-11: the selection layer landed. `WorldAvatarLodSelector` (with `WorldAvatarLodSelection`) is the
single tested place that splits remote avatars into the nearest-N full set and the proxy set, within draw distance +
the 32 m margin, always excluding the self avatar. The overlay builder and proxy builder now both use it instead of
duplicating the sort; the fixture crowd (16 synthetic peers) still yields 12 full overlays + 4 proxies, and
`WorldAvatarLodSelectorTests` covers the caps, range, self exclusion and stability (522 Avalonia tests pass). The
animation tick still applies its own nearest-N cap; folding it into the selector comes with the impostor tier.

Progress 2026-12-11 (bake pipeline): `GET /impostor` now renders the self avatar overlay into a 256×256 FBO with the
world program, avatar VAO and self skin palette, reads it back and returns it as a PNG with a transparent
background. This is the bake half of the billboard path, validated live (front view of the avatar, pacing
unaffected). The bake currently frames from the camera focus with a 1.5 m half-height, so the full body can be
slightly cropped depending on pitch; that framing will be replaced by avatar-bounds framing.

Progress 2026-12-11 (remote bake): `?id=<uuid>` bakes an avatar from the current remote overlay instead of the self
overlay. The bake picks `_activeRemoteAvatarMesh`/`_remoteSkin`, keeps only batches whose `SkinRoot` maps to that
avatar in `WorldSkinLayout.Roots`, and frames the avatar's presented root (from `WorldSkinPaletteState.TryGetRootMatrix`
plus 1 m) rather than the camera focus. The endpoint now parses and validates the id and maps not-ready/not-in-overlay
failures to 409/503 instead of 500. The fixture crowd exercises this path offline (`LIBFOPSLOP_WORLD_FIXTURE_AVATARS=16`
gives 12 full remote overlays to bake).

Progress 2026-12-11 (billboard tier): the `impostors` input action (`enabled`, `limit` default 4, `minimumDistance`
default 18 m) switches the farthest remote avatars in the overlay to a baked camera-facing card.
`UpdateImpostorBakes` runs after the scene uniforms are bound, selects the farthest candidates by their presented
root, and bakes at most one per frame into a per-avatar 256² texture from a small card pool (cap 8, LRU eviction,
rebake when older than 2 s). `RenderAvatarBake` is shared with the diagnostic PNG bake; both now use a 0.01 rad
minimum FOV so a distant avatar still fills the target (the old 0.25 rad floor shrank an 82 m bake to ~30 px).
`DrawImpostorBillboards` draws a 3 m × 3 m vertical card per baked avatar after the scene pass (alpha blend, depth
test, no depth write), and `IsImpostorBatch` suppresses that avatar's full remote batches in both the opaque and
transparent scene paths only once a bake exists, so enabling the tier never leaves a hole. Picking still uses the
full overlay mesh. The re-upload of the main view-projection after the bake calls fixes a state leak in the original
diagnostic path (the presented frame used to inherit the bake's projection for that frame). Shadow passes now skip a
card avatar's full batches too (`IsImpostorShadowBatch`, using the main camera distance), matching official parity
(official impostors cast no shadow); the main-pass skip is gated on `mainView`, so mirrors and reflection-probe
captures keep drawing the full avatar instead of hiding it without a card. `meshBuilds.impostors` reports cards,
bakes, last bake ms, skipped batches and drawn cards.

Live validation 2026-12-11 (Sandbox Island, `last`, one remote avatar at ~82 m): enabling the tier at the default
18 m minimum replaced 19 remote batches / 6,526 triangles with one card (remote draw stats fell to 0 batches /
0 triangles), the bake took 0.64 ms, and `?id=` showed the whole real avatar in frame after the pelvis-centre
fix. A deliberate close test (minimumDistance 1, explicit `cameraPose` eye 6 m from the avatar) rendered the full
skinned avatar from its card with a transparent background (the large black area was a world wall behind it).
Offline fixture crowd (16 avatars): 4 cards, remote batches 12 → 8 and triangles 144 → 96, 0.1 ms bakes, A/B crops
showed the same avatars as cards versus full boxes with no missing figures, and raising minimumDistance to 30
restored all 12 batches. Cleanup frees the card textures/program/VAO on GL teardown.

Progress 2026-12-11 (bounds framing): the overlay builder now records `WorldMesh.AvatarBounds`, the bind-pose local
vertical extent per palette root, in one pass over the merged indices. The impostor bake and card resolve the
vertical centre and half-height from those bounds scaled by the root's vertical scale with an 8% margin (fallback:
the old 3 m window / 0.1 m centre), so the card covers the avatar from feet to head including worn attachments
instead of a fixed pelvis-centred window. `ResolveImpostorBounds` is shared by the pool bake, the `?id=` diagnostic
bake and the card draw, and each card stores the extent used at its last bake so the texture and billboard always
agree. `WorldAvatarOverlayTests` verifies the recorded bounds equal the emitted geometry; 536 Avalonia tests pass.
Fixture smoke: 8 cards, 0.15 ms bakes, no visual regressions.

Progress 2026-12-11 (active set and hysteresis): the card tier now maintains an explicit active set instead of
treating every cached card as active. The nearest `limit` remote avatars by distance enter immediately, and an
already-active avatar is retained until it falls `ImpostorRankHysteresis` (2) ranks out of the set, so small camera
or avatar motion does not toggle between full geometry and a card. Cards baked for avatars that leave the active set
stay in the pool for reuse but are neither drawn nor hidden; `meshBuilds.impostors.active` reports the set.
Fixture limit 4: active stayed 4 through a camera move while the pool grew to 7 cards, remote batches stayed 8 and
4 cards were drawn. `WorldImpostorTests` covers the rank predicate's boundary (543 Avalonia tests pass).

Next: jelly-doll simplification and an animated impostor pose cadence; card picking already works through the
retained full overlay mesh, so no separate pick volume is needed.

## What the official viewer actually does

`LLVOAvatar::sMaxNonImpostors` = 12 (`newview\llvoavatar.cpp:601`, setting
`newview\app_settings\settings.xml:10059-10072`). `isImpostor`/`shouldImpostor` are visibility-rank tests
(`llvoavatar.cpp:11163-11179`), and rank is assigned in cull order (`:10866`). An impostor is drawn as a
camera-facing quad with width/height `mImpostorDim` (`renderImpostor`, `:5616-5657`) sampling a per-avatar render
target generated by `LLPipeline::generateImpostor` (`newview\pipeline.cpp:10798-11160`): the avatar's own drawables
are rendered from the main camera eye, resolution is the projected extent in next-power-of-two pixels capped at 512,
RGBA plus deferred normal/specular attachments (`pipeline.cpp:11014-11032`, `:358-381`). Rebake triggers are view
angle (`|Δ| > π/512·distance·updatePeriod`), distance >10%, extents >5 cm (`:3274-3327`), fully-loaded transition
(`:8795-8799`), appearance/mute changes (`:11938`, `:12023`); cadence is 32/48/64 frames plus a forced 4 s maximum
(`:4494-4549`, `:4912-4925`). Impostors draw in avatar pass 0 with the full body skipped
(`newview\lldrawpoolavatar.cpp:745-790`), cast no shadows (`:381-385`), and are generated just before the main pass
(`newview\llviewerdisplay.cpp:820-830`). Single-angle bake; no multi-angle atlas.

## 1. Bake and update approach

**Single camera-facing bake per avatar**, matching the viewer. Multi-angle (8-way) baking would trade 8× resident
textures and interpolation blur for fewer rebakes; at 32–256 px this is not worth it.

**Texture:** RGBA8, `res = clamp(nextPow2(2 * projectedPixels), 32, 256)` (512 on High/Ultra), separate pow2
width/height from the avatar's projected box; the 2× supersamples for the downfilter. Reuse one 512² depth
renderbuffer across bakes. No mips, linear filtering.

**Bake:** render the avatar into its FBO with the existing world program and `DrawBatch`
(`LibFopSLop.Avalonia\Controls\WorldViewport.cs:9453-9579`), binding the avatar's source VAO and palette through
`SetSkinUniforms` (`:2726-2742`). Set `uFogDensity` to 0 (`:552-553`, the same trick as the HUD at `:8842`) so fog
is applied once at draw time; clear to transparent black; draw opaque then alpha-sorted batches; restore scene
FBO/viewport/projection. This is literally "the existing avatar draw into another target", so materials, alpha and
textures behave identically.

**Source geometry, phase 1:** reuse the existing remote overlay itself. `_activeRemoteAvatarMesh`
(`WorldViewport.cs:3296-3410`) already holds the nearest 12 as GPU-skinned bind-pose geometry; its
`WorldSkinLayout.Roots` (`LibFopSLop.Avalonia\World\WorldAvatarSkinning.cs:88-96`) maps `batch.SkinRoot` to avatar
id, so the bake can draw only that avatar's batches with `_remoteSkin`. No new mesh, no animation change. This is
the cheap proving ground.

**Source geometry, phase 2:** a dedicated `_impostorSourceMesh` built by `WorldAvatarOverlayBuilder.Build` with a
new filter/ID set, reusing `AvatarFragmentCache` (`LibFopSLop.Avalonia\World\WorldAvatarOverlayBuilder.cs:907-958`)
so fragments are tessellated once. Its own layout gives dead-reckoned, damped presented roots every frame
(`WorldSkinPaletteState.Advance`, `LibFopSLop.Avalonia\World\WorldSkinPaletteState.cs:97-163`), so movement never
rebakes. Crucially, without any pose work the fallback palette is the bind pose: body slots fall back to identity
(`WorldAvatarOverlayBuilder.cs:484-489`) and `CreateFallbackPalette` writes those fallbacks
(`WorldAvatarSkinning.cs:215-231`). The first slice can therefore be static bind pose; posed bakes can come later.

**Update triggers:** per-avatar scene revision (`WorldScene.CaptureAvatarRevisions`,
`LibFopSLop.Avalonia\World\WorldScene.cs:1495`) and texture-ready/full-load state → rebake; distance change >10% →
resolution check/rebake; camera-to-avatar direction or avatar yaw change >~12° → rebake; pose refresh at most every
4 s only once posing is enabled. Budget 1 bake/frame (2 on High), nearest first, skip during the settling cover;
expose `impostorBakeMs`. Cache `bakedAngle`, `bakedDistance`, `bakedRevision`, `bakedSize`.

## 2. Integration with our draw passes

**Selection:** one new pure `WorldAvatarLodSelector` returning Full / Impostor / Proxy ID sets, replacing the three
duplicated distance sorts in the overlay builder (`WorldAvatarOverlayBuilder.cs:340-368`), proxy builder
(`WorldAvatarProxyBuilder.cs:40-52`) and animation tick
(`LibFopSLop.Avalonia\ViewModels\MainViewModel.RenderWorld.cs:1727-1735`). Self exempt; horizontal distance; draw
distance + 32 m margin (`WorldAvatarProxyBuilder.cs:14,30`); ±2-rank hysteresis so the threshold does not flap. Full
cap becomes a quality value (4/6/8/12); impostor cap ~32–64; proxies remain for overflow and pre-bake fallback.

**Phase 1 draw:** in `DrawSceneBatches` (`WorldViewport.cs:9251-9391`) skip remote batches whose `SkinRoot` resolves
to an impostor ID, in both the main and shadow loops (`:6888-6901`). Draw billboards after the scene pass (the
particle call site is `:2186`), depth-tested, depth-write off. Add draw kind 4: `_drawKindBatches` is `new int[4]`
(`:632`) and diagnostics enumerate kinds at `:1317-1346`.

**Billboard geometry:** reuse the particle billboard math (`LibFopSLop.Avalonia\World\WorldParticles.cs:405-444`):
4 vertices/6 indices per avatar, centred at root + 0.9 m (`WorldAvatarProxyBuilder.cs:83`) with half extents from the
avatar box, right = cross(world up, forward), up = cross(forward, right). One draw call per impostor; an atlas is a
later optimization.

**Texture binding:** `BindTexture` takes a `Guid` (`WorldViewport.cs:9458-9467`), so add a raw-handle bind (as
`SetSkinUniforms` does at `:2734-2735`). Draw with the world program, Fullbright=1 so baked lighting is not doubled,
normal fog on (`:7434`), alpha blend, premultiplied colour to avoid dark fringes, V flipped for FBO orientation.

**Picking:** `TryPickAvatarAt` (`:1697-1721`) and the two surface-pick paths (`:10693-10730`, `:10894-10932`) cannot
see a billboard. Add a ray-vs-avatar capsule/OBB test for impostor IDs and merge it by distance with the existing
picks; no GL readback. **Shadows:** skip, official parity (`lldrawpoolavatar.cpp:381-385`); billboards are not in
`DrawShadowBatches` (`:6799-6901`). **Probes/mirror:** skip in slice 1 (`DrawSceneBatches` with `mainView=false`,
calls at `:7247` and `:7350`); add later with per-pass orientation. **HUD** is self-only, unaffected. **Name tags:**
keep anchoring to the root; in phase 1 `_remoteSkin` still measures head heights (`WorldViewport.NameTags.cs:177-195`);
in phase 2 fall back to `EstimateHeadHeight` (`:227-230`) or store the height beside the RT.

**Proxies:** remain the fallback until a bake exists and the overflow beyond the impostor cap. They already merge into
the dynamic mesh (`WorldViewport.cs:3494-3501`, `:3538-3582`); exclude impostor-ready IDs from the proxy build so the
mannequin cannot poke through the card.

## 3. Memory/GPU cost and where time is saved

**Resident:** RTs are 4 KB (32²) to 256 KB (256²); 32 impostors at 128² ≈ 2 MB, at 256² ≈ 8 MB, plus a 1 MB shared
depth buffer. The official 512² target with deferred attachments costs 1.75–2.5 MB each (`pipeline.cpp:358-381`); one
colour target is deliberately much smaller. A resident phase-2 source mesh costs ~44k vertices/avatar
(`485k/11`, `docs/archive/todo/performance-todo.md`) × 60-byte skinned stride (`docs/archive/todo/performance-todo.md`) ≈ 2.6 MB; 32
avatars ≈ 85 MB, so prefer bake-then-release or keep the source set bounded.

**Saved:** each avatar removed from the drawn-full set removes ~44k verts/69k triangles from the main pass, every
cascade/spot/point shadow capture, the probe and mirror passes, and four palette fetches per vertex. F=6 of 11
removes ~221k verts/343k tris per pass (overlay falls from 485k/757k to ~264k/414k). Phase 2 lowering the build cap
also cuts the paced build (~0.8 s / 168 MB at 11, `docs/archive/todo/performance-todo.md`) roughly with the avatar count and
cuts the animation pose work (`MainViewModel.RenderWorld.cs:1757-1779`, `:1893-1898`). Proxies cost 819 verts/1,248
tris/1 batch each (13 ellipsoids, `LibFopSLop.Avalonia\World\WorldAvatarMeshBuilder.cs:139-193`); 88 of them ≈ 72k
verts/110k tris, whereas billboards are 4 verts/2 tris and remove proxy geometry from the dynamic-mesh cadence.

**Bake cost:** one avatar's material batches (O(50–100) draw calls because overlay batches merge per material per
root) into a tiny target, at most once or twice per frame; at the 4 s cadence and 32 impostors this is ~8 bakes/s,
negligible against the removed per-frame work. Measure it; skip while streaming.

## 4. Minimal offline-testable first slice

Scope: selector + phase-1 bake from `_activeRemoteAvatarMesh` + billboards + skip in main/shadow + capsule picking +
diagnostics + fixture. No new source mesh, no animation change, no proxy changes.

**A synthetic crowd fixture is required.** `WorldSceneFixture.Create` adds only the self avatar
(`LibFopSLop.Avalonia\World\WorldSceneFixture.cs:206-214`) and no remote geometry, so nothing would bake. Add
`LIBFOPSLOP_WORLD_FIXTURE_AVATARS=N` (default 0) plus `..._FULL_AVATARS=F` (default 2) and optional
`..._IMPOSTOR_AVATARS`; place N peers in a 10–45 m arc in front of the fixture camera at (128, 128, 24), each with a
neutral `AvatarGeometry` (the tests' 6-vertex geometry, `LibFopSLop.Avalonia.Tests\WorldAvatarOverlayTests.cs:849-865`,
or a small humanoid) installed via `scene.SetAvatarGeometry` (`:18`) and checker face materials. Hook it into `Create()`
near line 206; the init path already copies objects (`MainViewModel.RenderWorld.cs:713-725`), so the overlay, bake,
billboards and proxies all run offline.

**Tests:** `WorldAvatarLodSelectorTests` (self exempt, tier caps, disjoint sets, distance ordering, margin,
hysteresis). `WorldImpostorTests` (pow2 sizing/clamps, rebake predicate for revision/distance/angle, billboard
axes/UVs, batch grouping by `SkinRoot`, proxy exclusion/fallback). A fixture test for crowd count/positions/geometry.
Diagnostic action `impostors` following the `pointShadows`/`gpuTiming` pattern
(`LibFopSLop.Avalonia\Services\DiagnosticsServer.cs:2142-2170`), with `/status` counters (`active`, `baked`,
`bakesLastFrame`, `bytes`) and `drawStats.impostorBatches` (kind 4). Live: `LIBFOPSLOP_WORLD_FIXTURE=1
LIBFOPSLOP_WORLD_FIXTURE_AVATARS=16`, capture, orbit and walk; verify baked count ramps in <1 s, billboards track
motion, `remoteAvatarTriangles` is ≈F/11 of baseline, and picking/name tags still resolve. Then a live crowd at
Moose Beach.

## 5. Risks, regressions, non-goals

**Risks:** popping at the full/impostor boundary (hysteresis, proxy until baked, optional alpha fade); stale
lighting/textures on cards (revision and full-load rebake keys, cap texture age); gamma/fog/V-flip errors (bake fog
at 0, keep RGBA8 linear, premultiply, flip V); close-range "cardboard" (never impostor inside ~8–12 m, floor the
resolution); transparent sorting/halos against blended prims; no crowd shadows and skipped mirror/probe cards
(official shadow parity, but a visible regression); missing flexible/glTF worn attachments and worn particles in the
bake; FBO unavailable on some GLES/ANGLE hosts — fall back to proxies when `api.GenFramebuffers is null`
(`WorldViewport.cs:5910`, `:5987`); GL state restoration and bake hitches; RT lifetime/eviction on avatar and region
removal (track bytes separately from `_gpuTextures`); phase 1 still pays the full overlay build and pose cost, so
build-time savings need phase 2; one draw call per impostor unless atlased.

**Non-goals:** jelly-doll/complexity limits (`RenderAvatarMaxComplexity`, `RenderAutoMuteSurfaceAreaLimit`,
AOA_INVISIBLE), friends-only/mute rules, animesh/control avatars, self-avatar impostors, impostor shadows/blob
shadows, mirror/probe fidelity, multi-angle or octahedral impostors, animated poses for impostors in slice 1 (static
bind pose), per-joint pixel-area animation LOD (separate section 6 item), atlas/instancing, and any change to the
appearance wire path.
