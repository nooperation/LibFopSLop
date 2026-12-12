# World renderer TODO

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
  solid masked canopy, the spot-shadow pass reports 4,714 triangles with only the one remaining
  blended prim in `skippedBlend`, and the opaque batch count absorbs the foliage
  (`agent-temp/tree-mask.png`). 655 Avalonia tests and all five render-regression views pass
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
- [x] Isolate particle material state from previous surfaces, preserve blended texture/vertex alpha, group emissive/fullbright and lit particles separately, use camera-facing lighting normals, and sample wind at each particle. Neighbouring-region particles still use the agent region's wind lattice.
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
