> Archived 2026-12-16: completed work log, kept for history (measurements, rejected approaches,
> verification notes). Every item was closed on that date, so there is no active copy; the remaining open renderer and performance work is in `../../renderer-todo.md`.

# Viewer rendering, HUD and input TODO

Started 2026-12-09. Work top to bottom; check items as they are verified. Mark anything needing a new NuGet/package
or new installed software as **BLOCKED** and report it instead of installing.

Reference material: `last.jpg` (official viewer, HUDs attached, saved location), `hud.jpg` (HUDs against sky), official
viewer source at `D:\libs\viewer\indra`.

## Reported user issues (2026-12-11) — all fixed and live-verified 2026-12-12

- [x] **Region-border rendering / airborne teleport.** Walking across a simulator border sometimes teleports the
  avatar high into the air in an apparently empty place. Adjacent regions should render their terrain, objects,
  avatars and attachments while we are near the border, like the official viewer. Investigate whether the render
  scene drops object/avatar updates whose RegionHandle is not the active region
  (`HandleRenderObjectChanged` returns when `changed.Object.RegionHandle != location.RegionHandle`), whether the
  neighbour terrain offset path (`WorldTerrainCoordinates.TryGetPatchOffset`) renders neighbour ground without its
  contents, and whether CrossedRegion/teleport arrival applies region-local coordinates without the 256 m grid
  offset or before neighbour terrain heights are known.
  **Root causes fixed:**
  1. **Neighbour regions were disabled by default.** `ViewerSettings.NeighborRegionLimit` defaulted to 0, so the
     client never opened child circuits: no neighbour terrain, prims, avatars or residents ever streamed (terrain
     offsets were correct all along — `region_x/y` really are global metres in the handle halves). The default is
     now 8 (all surrounding regions), with "None (current region only)" still selectable in Preferences.
  2. **Neighbour objects and avatars were dropped by region filters.** `HandleRenderObjectChanged`,
     `HandleRenderMaterialOverride` and `UpsertRenderAvatar` returned whenever the entity's RegionHandle was not
     the active region. They now shift adjacent-region entities into the current region's frame with the new
     `WorldTerrainCoordinates.TryGetSceneOffset` (unparented roots only; linked children store linkset-local
     positions and follow their translated roots). Texture/geometry assets keep fetching through the grid caps.
  3. **Region entry cleared the streamed world.** `HandleRegionEntered` called
     `RenderScene.ClearPreservingSelfAvatar`, wiping terrain, objects and textures; simulators do not resend
     terrain they already delivered to the agent as a child, so the border world stayed empty after a crossing.
     Adjacent crossings now call the new `WorldScene.TranslateAll` to re-base every root and terrain patch by the
     256 m handle delta; distant teleports still clear.
  **Live verification (Ahern ↔ Morris, 2026-12-12):** connected regions (997,1002)/(997,1001)/(996,1002)/(996,1001);
  1024 terrain patches (768 neighbour), 2743 objects, 19 avatars while walking; crossing at Ahern Y=0.84 → Morris
  Y=253.66 kept 1024 patches/2743 objects and Z stayed ≈40 (no airborne jump); looking back into Ahern showed the
  infohub dome, terrain and many resident name tags across the border. Sandbox Island's south edge is a void-edged
  grid boundary (grid Y=0) and is additionally under spammer/pusher attack — the earlier "empty place" report was
  tested there but is not representative.
- [x] **No movement until the first jump.** WASD/forward-left-right-back does nothing right after login until the
  avatar jumps once. Investigate movement gating and focus state (viewport focus, seated/movement-enabled flags,
  the jump handler clearing a stuck state) and make movement work immediately after region entry.
  **Fixed:** the broken world hit testing (below) kept focus in the hidden Chat composer, so the window's tunnel
  key handler classified every WASD press as text entry and ignored it; clicking the Jump button moved focus out
  of the composer, which is why a jump appeared to unlock movement. The tab switch now also re-focuses the
  viewport after layout, and a hold set in the MovementConfirmed/RegionEntered gap is re-sent when movement
  becomes ready instead of staying swallowed while the key auto-repeat remains suppressed. Live check: a real
  W keydown right after login (no jump) set `HeldControls=Forward` and moved the avatar Y=154.0→163.0; keyup
  cleared the hold.
- [x] **Pointer clicks do not reach the world through the UI.** Diagnostics-injected presses open the object
  context menu, but a real mouse click in the app does not. Compare the real pointer path with the diagnostics
  injection path (hit testing, focus capture, a parent/overlay consuming the event, `PointerPressed` vs `Tapped`)
  and verify left-click selection, the right-click linked-set menu, HUD picking and avatar clicks in the app.
  **Root cause:** Avalonia's composition hit testing is draw-list driven; `OpenGlControlBase` renders through a
  child composition surface and has no draw list of its own, so `InputHitTest` fell through to the tab's
  background Grid and `OnPointerPressed` never ran. Synthetic diagnostics input called the interaction method
  directly and hid the bug. **Fixed** by implementing `ICustomHitTest` on `WorldViewport` (claims its full bounds
  as the official viewer's world view does). Verified with real OS input: right-click opened the object menu
  (Touch/Properties…/Zoom In), left-click selected, wheel zoomed the camera, hover/press/release now appear in
  the new `pointer` diagnostics category, and the window focuses the viewport on click. Added the `hitTest`
  diagnostics action (reports the control Avalonia hits at a viewport point) to catch regressions.

## 0. Straits of Shermerville: furry avatar rendering and nametags (2026-12-10)

New live location: `Straits of Shermerville`, login position `last`. A furry avatar (Nop / kyomuno.tsuki) stands in
front of the spawn; `nopfront.jpg` shows how it looks in Second Life.

- [x] Investigate why the furry avatar renders incorrectly compared with `nopfront.jpg`. Log in at `last`, capture the
  same view through the diagnostics screenshot endpoint, and compare body/head/fur/eyes/hair/vest/jeans/paws, alpha
  cutouts, skinning, normals and lighting against the official image. Identify the root cause(s) and fix them.
  **Root causes found and fixed (2026-12-10):**
  1. **Sculpted-prim triangle winding was inverted.** `WorldVolumeMeshBuilder.AddSculptGrid` emitted the side
     triangles as `(BL,TR,TL)/(BL,BR,TR)`, which is the order `AddSideQuad` uses for swept prims. A sculpt map
     transposes the path/profile axes relative to a swept prim, so that order faced the sculpt surface inward;
     back-face culling then removed the visible surfaces of every worn sculpt piece (ears, muzzle, mane). This is
     why the point-17 Nose linkset (95 sculpted/sculpt-mapped pieces forming the head/mane shell) rendered as a
     white/brown shard patchwork and why the point-2 hair seemed to smear the face. A/B evidence: forcing the same
     pieces double-sided or reversing only the sculpt grid winding produced a coherent fox head; the shipped fix
     reverses the grid winding (normals follow the emitted triangles), with the regression test
     `WorldAssetMeshDecoderTests.SculptSideTrianglesFaceOutward`. The point-17 root (`86747601`, Nose) plus points
     13/14 (ears), 15/16 (eyes) and 2 (skull hair) are the intended head; the painted textures are 5de4a749 (fox
     face atlas, TE-cropped with scaleT ±0.484/offsetT 0.25 and per-piece S/T crops) and 7be650f4 hair cards.
  2. **Classic body stayed visible under the mesh body.** `pendingMeshBodyGeometry` treated a *decoded* mesh piece
     at Avatar Center that carries no skin (a rigid accessory in the same linkset, local `86747410`) as still
     downloading, so `HidesClassicBody` never became true for this avatar. The classic head/eyes then interpenetrated
     the prim head (a further source of white shards). Pending state now requires `Geometry is null`; covered by
     `WorldAvatarOverlayTests.LoadedSkinlessMeshAtAvatarCenterDoesNotHoldTheClassicBodyOpen`.
  Diagnostic added and documented in the Avalonia README: `POST /input {"action":"avatarDebug",...}` (hide classic
  body / worn attachments / an attachment point / a local-id subtree / white cards, show only one point, flip worn
  V, reset worn TE transforms, force double-sided by sculpt flag, set sculpt detail) and `textureEntry` (raw
  TextureEntry faces incl. colour, scale, offset, rotation, bump/shiny, material id).
  Verification: 458 Avalonia tests pass in Release. Live before (`%TEMP%\v2-before.png`, camera eye
  189.144/106.600/49.118, focus 189.350/108.212/49.059) and after (`%TEMP%\final-after.png`, same pose ±1 cm):
  ears now show their pink inner and white tufts, the muzzle is a coherent fur surface with the white band, and the
  face is no longer covered in culled-surface shards. A third root cause, the sculpt base texture-coordinate
  orientation, was investigated: an earlier A/B swapped the sculpt UVs to `(path, profile)` and appeared to fix
  the muzzle at the time. **Corrected 2026-12-10:** the official viewer's sculpted/swept faces use
  `LLVolumeFace::createSide` with `tc.set(ss, tt)`, where `ss` is the profile texture coordinate and `tt` the path
  coordinate (`worldSurface` S=profile, T=path). `AddSculptGrid` now emits `(u, v)` again, matching every swept
  prim and the texture-entry `scaleS/scaleT` authoring axes. Live A/B at the same close-up: the transposed build
  rendered a grey/white "metal mask" over the whole face (the atlas's white region wrapped around the head), while
  the official order renders the orange fur face with a white muzzle/cheek region and the black nose area
  (`%TEMP%\uv-focus2.png`, default view `%TEMP%\uv-default.png`). `WorldAssetMeshDecoderTests.SculptMapBuildsPath
  ProfileGeometryWithContinuousTextureCoordinates` asserts X (profile) in 0..4 and Y (path) in 0..1.
  **Fourth root cause, found in the Second Life source dive (2026-12-10): sculpted objects were losing their
  volume parameters on the wire.** `LLVOVolume::processUpdateMessage` (`llvovolume.cpp:446-464`) always unpacks
  the packed volume parameters from a compressed update and *then* the texture entry, before `setSculptID`
  applies the sculpt extra parameter. Our `SimMessages.ReadCompressedObjectDetails` skipped the packed shape
  whenever the object had sculpt parameters, and the full-update path nulled it too, so every sculpted prim kept
  the default line/square curves. Those curves drive the sculpted surface's UV parameterization and face-slot
  layout in `WorldVolumeMeshBuilder.AddSculpt`, so every worn sculpt sampled its texture-entry crop with the wrong
  S/T mapping — the muzzle-white/black ribbon patchwork. Fixed by always decoding the packed shape and keeping the
  decoded shape on the snapshot; `ObjectController` still suppresses the editable `Kind` for sculpted objects.
  Live proof: before the fix `/world` reported every fox-head sculpt as `path=16 prof=1` (defaults); now they
  report `path=32 prof=0` (the real sphere-style volume params), and the face renders as a coherent fox face with
  orange fur, white muzzle, black nose and white inner ears (`agent-temp/sculptfix-face2.png`). Tests updated:
  `SessionTests.ObjectShapes.CompressedRootShapeReadbackKeepsVolumeParametersForSculpts`; 1152 client/protocol
  tests and 463 Avalonia tests pass. Earlier investigation notes that remain true: the TE transform math matches
  `LLFace::xform` exactly (negative scaleS/T and ±90° rotations included), double-siding does not change the
  (former) patchwork, each piece's TE crops are identical across faces, and the eye textures 652e0bfa/c88ee0ba
  (blue-tinted fur strips), e1964ad7 (sclera) and d525e070 (pale-violet iris) are all loaded — the violet eyes are
  authored content, not a missing texture. Final live capture:
  `%TEMP%\final-after2.png` / `final-after2-crop.png` (same camera pose, eye 189.143/106.600/49.117, focus
  189.350/108.212/49.058); side-by-side with `nopfront.jpg`: `%TEMP%\shermerville-before-after-ref.png`
  (left = `%TEMP%\v2-before.png`, middle = final, right = reference crop). Remaining differences: the muzzle is
  brighter/glossier than the reference (the white atlas band catches the daylight) and the eyes render dark violet
  rather than blue; the eye meshes at points 15/16 use the blue-tinted fur textures `652e0bfa`/`c88ee0ba` with the
  `e1964ad7` sclera and carry no PBR material, so this is lighting/texture tint, not a material-fetch failure.
  Hair/lighting are cooler because the capture is daylight rather than the reference's sunset. The four PBR material
  403s logged at login (`ca2a983a...`, `11d28ca3...`, `e4cb0581...`, `f333864e...`) are **terrain detail textures
  fetched as GLTF materials, which is the official behavior**: `LLTerrainMaterials::setDetailAssetID`
  (`llvlcomposition.cpp:180-193`) calls `gGLTFMaterialList.getMaterial(id)` with the same UUID as the detail texture,
  so the viewer asks for an `AT_MATERIAL` asset at each detail texture's id. These four ids are exactly the
  handshake's detail texture ids (`/world` terrainMaterial.textureIds) and they load fine as textures; the grid has
  no material asset for them, so it returns 403. The official viewer logs `LL_WARNS("GLTF") "Error getting material
  asset data"` and falls back to the legacy texture terrain path (`getMaterialType()` → `Type::TEXTURE`); ours does
  the same (the materials resolve to null and `PbrMaterials` stays empty, textures still render). Not a bug and
  unrelated to the face; one diagnostics event per region entry is expected.
- [x] Name tags above avatar heads: the display name on the first line and the username on the second, drawn in screen
  space above each rendered avatar's head like the official viewer (see `nopfront.jpg`), with distance fade/occlusion
  behavior matching the reference. Add a Preferences > World option to show them, default **on**, persisted like the
  other viewer settings.
  - Implementation (2026-12-10, unit tests and live verified at Straits of Shermerville):
    - `LibFopSLop.Avalonia/World/WorldNameTags.cs` holds the tag text resolver, the immutable id→name directory the
      viewport queries, and the pure projection/distance math. Display names come from the existing display-name
      capability (`FetchDisplayNamesAsync`/`ApplyDisplayName` into `RadarAvatarViewModel`); the legacy name and
      `first.last` username are the fallbacks. Tags start as one legacy line and gain the username line when the
      display name resolves; a default display name equal to the legacy/account name suppresses the second line.
      Roster refreshes call `RequestNameTagDisplayNames` (throttled to 10 s) so tags get display names even when the
      avatar was already named; `RefreshNameTagDirectory` reuses the previous snapshot when no tag text changed, so
      cached GL textures survive the 2 s radar tick.
    - `LibFopSLop.Avalonia/World/WorldNameTagTextureFactory.cs` rasterizes each tag once with Avalonia
      RenderTargetBitmap into premultiplied RGBA: black 0.8-alpha rounded bubble, subtle 1 px border and faint top
      band, display name `#CCE5A0` centered at 15 DIP, username `#AABE8D` (the official 0.83 dim) at 12 DIP.
    - `LibFopSLop.Avalonia/Controls/WorldViewport.NameTags.cs` (new partial of `WorldViewport`) draws one billboarded
      screen-space quad per remote resident after the HUD pass, using the presented/dead-reckoned root and the
      measured head height (see the anchor bullet below; a fixed 1.95 m for full character geometry or the scaled
      proxy head is the fallback). A fixed 0.28 m world height is clamped to 20–52 DIP (≈52 DIP at 3 m, matching
      `nopfront.jpg`), the tag's bottom edge sits `WorldAvatarNameTagLayout.VerticalScreenOffsetPixels` (25 px, the
      official `NAMETAG_VERTICAL_SCREEN_OFFSET`) above the projected anchor, the last fifth of the draw distance fades
      to zero, and the self avatar, behind-camera points and off-screen points are skipped. Textures are cached per
      avatar and only re-rasterized when the lines or render scaling change; GL program, VAO, buffer and textures are
      released with the other passes on context loss.
    - Head-anchor fix (2026-12-10): the earlier pass anchored tags at a fixed 1.95 m above the root, which floated far
      above compact/mesh-body avatars like the Shermerville furry (its rigid head attachments sit only ~0.7 m above
      the root, while the fixed height put the tag near the top of the frame when zoomed). `WorldNameTags.cs` now has
      `WorldAvatarNameTagAnchorResolver`: one pass over the avatar forest maps each rigid attachment on a head
      attachment point (skull 2, mouth 11, chin 12, ears 13/14, eyes 15/16, nose 17) to its palette slot, takes the
      highest posed attachment above the presented root, and `WorldAvatarNameTagLayout.WithHeadClearance` adds
      0.2 × that height (the official viewer's 0.17 × body-height ellipsoid). The rigid-slot index is rebuilt only when
      the skin layout changes; rigged/skinned head meshes and avatars with no rigid head attachment fall back to the
      old estimate. Live: `%TEMP%\anchor-shot1.png`, `%TEMP%\anchor-wide1.png`, `%TEMP%\anchor-close1.png` show the
      tag directly above the furry's ears at follow, wide and close zoom. Also verified the Preferences > World
      checkbox live through UI Automation: off removes the tag and on restores it (`%TEMP%\tags-off-wide.png`,
      `%TEMP%\tags-on-wide.png`).
    - Preference: `ViewerSettings.WorldShowNameTags` (default true), Preferences > World checkbox, bound to
      `WorldViewport.ShowNameTags` so the running viewport changes immediately and the setting persists on save.
    - Occlusion by world geometry is **not** implemented (the official viewer draws name tags with depth testing
      effectively disabled/over the scene); the tag pass draws after the HUD with depth test disabled. If this should
      match geometry occlusion later, it needs a scene depth sample in the tag shader.
    - Tests: `LibFopSLop.Avalonia.Tests/WorldNameTagTests.cs` covers name-line selection and fallbacks, directory
      reuse/revisioning, projection (including behind-camera rejection), distance height clamp, fade ramp,
      premultiplied-pixel copying, the shader dialect variants, `WithHeadClearance` scaling and the measured-anchor
      resolver (head points chosen over linkset children/non-head points and rigged slots); the settings
      default/JSON round-trip is pinned too.
    - Live check (2026-12-10, final Debug build as badcoder at `last`): `%TEMP%\final-shot.png` shows the tag above
      Nop/kyomuno.tsuki as a dark rounded bubble with the pale-green display name "Nop" over the dimmed-green username
      "kyomuno.tsuki", centered above the head at the reference proportions; the self avatar has no tag. The
      preference defaults on and is bound to the running viewport, and the Preferences > World checkbox was toggled
      live through UI Automation (off/on screenshots above) with the setting persisting through save.
  Spec pinned from the reference and the viewer source: both lines are pale green (sampled
  display name `#CCE5A0`; username is the same color × 0.83, sampled `#AABE8D`, smaller font — `LLVOAvatar::idleUpdateNameTagText`
  llvoavatar.cpp:3765-3791), inside a black rounded-rect background at ~0.8 alpha with a slightly lighter top label
  band (`NameTagBackground` 0 0 0 1 in `skins/default/colors.xml`; `llhudnametag.cpp:247-320`), centered above the head.
  There is no red line in the reference.
- [x] Verify the fixed avatar rendering and nametags against `nopfront.jpg` at Straits of Shermerville and record the
  screenshots/measurements here. Final source rebuilt and relaunched as badcoder at `last` (2026-12-10): the avatar
  renders with its intended fur head/ears/hair rather than culling shards, and the name tag renders above it with the
  reference text and colors (`%TEMP%\final-shot.png`, `%TEMP%\final-face-close3.png`), now anchored to the measured
  head instead of a fixed height (`%TEMP%\anchor-shot1.png`, `%TEMP%\anchor-wide1.png`, `%TEMP%\anchor-close1.png`),
  with the official sculpt surface coordinate order and the compressed-update volume-parameter fix: the face now
  renders as a coherent fox face (`agent-temp/sculptfix-face2.png`, default view `agent-temp/sculptfix-default.png`).
  1152 client/protocol tests and 463 Avalonia tests pass. Remaining fidelity gap (tone/layering, not mapping):
  hiding the point-2 skull/fur tufts removes the pale band above the eyes and the forehead shows the hull's orange
  fur; those tufts use the fur texture 46877f17 (orange with a white fade along its bottom edge) tinted 0.82 grey,
  so under daylight their fade reads much brighter than the reference's sunset brow. The eyes render violet
  rather than blue because the authored iris texture d525e070 is pale violet (near-opaque Blend) over the sclera;
  all eye textures are loaded. Eye A/B (2026-12-10): hiding the d525e070 iris-overlay object (local ids
  86747344/86747345, Blend, near-opaque TE alpha) reveals a **bright blue iris** from the 652e0bfa/c88ee0ba
  blue-tinted pieces behind it (`agent-temp/eye-no-iris-overlay.png`), matching the reference; with the overlay
  shown the iris is lavender. The overlay texture's decoded alpha averages only 29/255 (100% partial), and the
  material alpha math is correct, so the remaining suspects are the texture's alpha decode/upload or the draw
  order/depth of the coincident eye layers (the transparent overlay draws after the opaque blue pieces and wins
  the depth test in our pass). Three-way comparison in `%TEMP%\shermerville-before-after-ref.png`.
  Debug tooling added for this class of issue (2026-12-10, user-approved): `GET /object?id=<uuid>` or
  `?localId=<n>` returns one object's full observed wire state plus scene state in a single call (decoded
  path/profile volume parameters, `shapeIsDefault` flag, sculpt topology/mirror/invert, flags/click action,
  attachment/owner ids, transform, decoded TextureEntry faces and renderer geometry/skin presence). The
  `avatarDebug` action gained `hideTexture=<uuid>`, which hides worn objects whose faces use a stable texture id
  (unlike per-login local ids), and `uvChecker`, which replaces every base texture with a repeating UV checkerboard
  (red U=0 band, green V=0 band) while keeping the texture-entry transform, so a screenshot shows the actual
  sampled texture space. Both are documented in the Avalonia README. Scratch artifacts now live in the
  gitignored `agent-temp/` folder; final face captures `agent-temp/sculptfix-face2.png`/`sculptfix-face3.png`,
  UV checker demo `agent-temp/uvchecker-face.png`.
- [x] Follow-up: "clothing bits peeking" and the nose (2026-12-10, later round). Live re-verification findings:
  - **Tail**: the orange fur at the hip is the point-44 tail mesh (`ead6c223`, worn root `86747336`, 6 joints
    `mTail1`–`mTail6`, texture `5ebf9314`). It is not a clothing clip. `/pose` (new endpoint) shows the blended
    animation sample carries `mTail1`–`mTail6`: `805024a7` (priority 5) sets `mTail1`'s position, `1deefde8`
    (priority 5) sets a −40° yaw, `ba4ea064` (priority 2, 5 joints, 14 keys) wags `mTail2`–`mTail6` with constant
    custom joint positions, and `e14fee5f` (**128 joints, per-joint priority 6**) pins every tail rotation to
    identity. Reimplementing `LLJointStateBlender` priorities against those files reproduces our result: rotation
    from `e14fee5f`, positions from `ba4ea064`, so the tail lies in a static sideways-tail pose whose fur pokes
    around the left hip. This is the animation's authored pose, not a skinning failure; the skeleton mapping
    (`/object` now returns `skinJointNames`) is exactly `mTail1`–`mTail6`. Side/back captures show the tail
    hanging correctly behind the legs (`agent-temp/nop-full-now.png`, `back-view.png`); the reference has the same
    small left-hip tuft. No viewer change made; if the pose should differ, the AO/animation state must differ.
  - **Nose**: the large black area between the eyes is painted by the point-17 rigid sculpt overlays, not the
    body face. Hiding all of point 17 reveals the mesh body's own face (large white muzzle, big violet eyes,
    `agent-temp/face-hidepoint17.png`). The two mirrored overlays `86747591`/`86747594` (sculpts `315c9a46`/
    `43cdcd22`, cylinder topology with invert/mirror, texture `5de4a749`, TE scaleS −0.4839/scaleT 0.3026) each
    paint half of the black mass; hiding either removes its half (`agent-temp/facehide-86747591.png`,
    `facehide-86747594.png`). The sculpt sampling (`sculptGenerateMapVertices` XOR, cylinder stitching), the
    createSide `(profile,path)` UV order, the TE crop math, all 45 TE faces (identical crops), and the material
    alpha mode (Opaque; atlas alpha is 255 throughout the nose crop) were re-checked against
    `llvolume.cpp`/`llface.cpp` and match. The remaining difference from the reference therefore comes from the
    authored overlay geometry (a 13 cm-wide nose pair on a ~22 cm prim head) or a different worn state/AO at the
    time of the reference, not from a mapping bug. No speculative transform hack was applied.
  - **New diagnostics** (documented in the Avalonia README): `GET /pose?id=`/`?localId=` (blended animation
    sample with per-joint rotations/positions and a `tail` section), `GET /sculptmap?localId=` (PNG of the
    decoded RGB sculpt position map), `avatarDebug` `soloLocalId` (build one worn object only),
    `ignorePosePositions` (drop `.anm` position tracks), and `focusCamera` input (region-space eye/focus control
    for close inspection without UI automation). `/object` scene state now includes `skinJointNames`,
    `hasSkinWeights`, `pelvisOffset` and `hasAltInverseBindMatrices`. The `Decoded avatar animation.` event now
    logs every joint name. Animation downloads no longer stay cached as null after a transient failure
    (`WorldAnimationAssetService` evicts failed tasks so the next animation-state update retries), which could
    previously leave a part in its bind pose for the whole session.
  - Tests after this round: 464 Avalonia and 1152 client/protocol tests pass (Debug).
  - **Eye colour follow-up (2026-10, later):** `d525e070` decodes to a 256×256 **pure-white alpha glint mask**
    (RGB 255 everywhere, alpha mean 29/255, max 199, BC3 with alpha) — it is not the iris texture. The blue-violet
    iris colour is the **TextureEntry colour tint** of the `652e0bfa` eye pieces: `/object` face colour bytes
    `6D 73 E5 FF` = (109,115,229), a blue-violet; the tinted pieces are Fullbright + Glow 3. The grey iris/sclera
    textures (`652e0bfa`, `c88ee0ba`, `e1964ad7`) carry no blue themselves, so the reference's bluer eyes versus
    our lavender come from lighting/tone on the authored tint plus the white glint layer, not a missing colour.
    `hideTexture` works (verified live by hiding `d525e070-8767-bc2d-f05a-6dd3d636a9f0`); the earlier "texture
    hides changed nothing" result meant those textures belong to small overlays, not the visible face.
  - **Attachment placement re-verified against source (later):** child prim positions are parent-relative
    (`llviewerobject.cpp:4991 setPositionParent` → `5017 setPositionRegion` exact math), and the point-17
    attachment offset (0.1, 0, 0.05) composes in the `mHead` joint frame (`WorldAttachmentTransforms.Compose`),
    so the nose overlay placement matches the wire data. Sculpt maps here are natively 64×64
    (JPEG2000 SIZ marker: Xsiz=Ysiz=64), so the official `sMaxSculptRez = 128` cap does not apply; our decode
    is already full-resolution.
  - **Animation tie-break note:** the official `LLJointStateBlender` keeps an *earlier-activated* motion's state
    ahead of a later one at equal joint priority (`llpose.cpp:213-229`), while `SecondLifeAnimation.Blend`
    currently lets the later entry win ties. Face bones are only animated by `e14fee5f` in the current set
    (hand-pose and idle animations do not carry `mFace*` channels), so this does not explain the face; it is a
    general blend-fidelity item for a later pass (would need activation-order tracking, not list order).
  - **WorldAnimationAssetService retry fix verified live:** the playback now contains every animation in the sim
    state (9/9, including the two priority-3 hand gestures and the priority-0 idle), confirming failed downloads
    are retried instead of staying null.
  - **Nose bridge root cause: worn-sculpt LOD (resolved).** The black bridge comes from the point-17 face
    shell `86747594` (sculpt `43cdcd22`, cylinder+invert+mirror, texture `5de4a749`, TE scaleS −0.4839 /
    scaleT 0.3026). Reliable solo captures (2 s settle) show `86747594` renders the small nose + white muzzle
    shell, while its neighbour `86747591` is a thin sliver and the muzzle pieces `86747587`/`86747595` are
    separate layers. Hiding `86747594` removes the bridge mass and leaves the reference-style face
    (`agent-temp/iter3c-hide-94.png`). The bridge is the shell's upper surface bulging past the skinned head
    **because our worn sculpts were always tessellated at maximum detail**. The official viewer picks sculpt
    LOD per object (`LLVOVolume::calcLOD`: near ramp `sLODFactor*2`, `distance *= PI/3`,
    `LLVolumeLODGroup::getDetailFromTan` thresholds 0.03/0.06/0.24/3.0, detail scales 1/1.5/2.5/4 →
    `sculpt_calc_mesh_resolution` 6/8/16/32 sides). At the reference's ~3.5 m viewing distance the nose prim is
    LOD 1 (8 sides), whose surface stays inside the head; our 32-side surface poked through. Fixed:
    `WorldAvatarOverlayBuilder.ComputeSculptDetail` applies that exact formula per worn prim, the debug
    `sculptDetail` override still forces a level, and the per-avatar fragment cache now folds a coarse
    camera-distance LOD band into its key so crossing a band refreshes fragments. Live: at ~5 m the remote
    overlay drops from 191,614 to 119,002 vertices (−38%) and the reference-distance face crop shows a clean
    orange bridge with a small nose (`agent-temp/lod-ref-face-crop.png`); the debug override reproduces the old
    maximum-detail face. Tests: `SculptLodMatchesTheViewerDetailThresholds`,
    `SculptLodFallsBackToMaximumDetailForUnknownGeometry`; 470 Avalonia tests pass.
  - **Diagnostics cache fix discovered during the hunt:** the per-avatar fragment cache keys only on the
    avatar's own revision, so `avatarDebug` filters were silently ignored whenever a fragment was reused
    (every 900 ms A/B capture could show the previous state, and the paced remote-overlay cadence could delay
    rebuilds up to 10 s). `WorldAvatarOverlayBuilder.BumpDebugFilters` now changes the cache epoch, and
    `WorldViewport.RequestImmediateAvatarOverlayRebuild` bypasses the paced cadence for diagnostic captures;
    regression test `AvatarDebugFilterChangesInvalidateCachedFragments`. This is why the earlier piece
    attribution flip-flopped; the numbers above come from captures after the fix.
  - **Worn meshes carry no joint overrides:** the new `/overrides?id=` endpoint reports 0 position overrides,
    0 scale locks and 0 attachment-point overrides for this avatar (pelvisFixup 0), so the skinned head pose is
    standard and the fragment overlay mismatch was entirely the sculpt LOD.
  - **Face state after the LOD fix (2026-12-10, live frontal at ~3 m):** the reference comparison
    (`agent-temp/iter4-compare.png`) now shows the black bridge gone and a compact nose at the muzzle top, matching
    `nopfront.jpg`'s nose region. **Eye A/B resolved (later):** close inspection (`agent-temp/iter6-eye-close.png`)
    shows the eye already has a white sclera and dark pupil; hiding the `5de4a749` face shell **`86747587`** opens
    the eye to a large white sclera (`agent-temp/iter6-zmontage.png`, right panel), so the violet iris ring in the
    normal render is painted by that shell's atlas crop, not by a missing sclera or the `d525e070` glint (hiding
    `86747585`/`86747586` or `d525e070` changes the eye only subtly). The eye prims (`e1964ad7` sclera,
    `652e0bfa`/`c88ee0ba` iris strips) are present and visible under the shell. The reference's blue-grey eyes
    therefore reflect a different eye-colour texture state on the avatar (furry eye HUDs commonly swap the
    texture/tint), not a viewer rendering defect; the violet is authored. The muzzle "checker" at distance is the
    low-detail shell's surface/UV sampling, not z-fighting between the duplicate muzzle shells: hiding either
    duplicate (`86747587`/`86747595`) does not remove it from the other's surface, and the face appearance changes
    with the debug sculpt detail level.
  - **Direct texture evidence for the eyes (2026-12-10, offline decode of the viewer's decoded-texture cache):** the
    shell atlas `5de4a749` is a 512×1024 **opaque** face sheet (`agent-temp/tex-5de4a749.png`) whose only eye-area art
    is a pink/lavender oval (bottom right); `652e0bfa`/`c88ee0ba` are grey fur strips (`agent-temp/tex-652e0bfa.png`),
    `e1964ad7` is a white sclera with a black rim (`agent-temp/tex-e1964ad7.png`), and `d525e070` is a white glint
    mask (`agent-temp/tex-d525e070.png`). There is no blue iris anywhere in this avatar's eye textures: the
    blue-violet in our render is the TextureEntry tint (109,115,229) on the grey strips plus the shell's lavender
    oval. The reference's blue-grey eyes are therefore a different authored eye-colour/tint state, not a decode or
    lighting bug.
  - **Side-by-side face check under the EEP dusk (2026-12-10):** `agent-temp/face-side-by-side.png` (reference crop
    left, our render right at 2.96 m with `environmentPosition=0.4`, lavender dusk) shows the same head structure and
    materials: ears, hair bangs, white muzzle band, dark nose area, vest/shirt. Remaining differences are the reference's
    blue-grey eyes (authored violet tint in this session's state, per the texture evidence above) and the reference's
    warm frontal sunset light; this region's sky track has a neutral high sun and a cool lavender ambient, so the face
    is sky-lit rather than sun-lit. The close view also shows the shell's dark nose/bridge art more strongly than the
    reference; the geometry/LOD/texture mapping was re-checked in the earlier rounds and matches the official
    `calcLOD`/createSide rules, so this is authored shell artwork, not a renderer defect.
  - **HUD placement (§B) reconciled:** the official `LLViewerJointAttachment::setupDrawable`
    (`llviewerjointattachment.cpp:104-126`) composes to `pointOffset ⊙ (1, aspect, 1) + pointRotation * local`
    (`mScreen` at the origin, identity rotation, `(1, aspect, 1)` scale; `llvoavatarself.cpp:328-341`), and the
    HUD pass only translates depth by the bbox centre (`llviewerdisplay.cpp:1399-1425`). Our builder's
    `pointOffset + world*inverseAvatar` recovers exactly the wire point-relative local before adding the point,
    so it matches; the center panel's off-screen position comes from its authored child offsets (z ≈ 1.758), not
    a frame bug. §B closed without a rewrite; hands/pony unchanged and still matching the reference.

## A. Draw distance control

- [x] Add an explicit persisted draw distance option independent of quality: 32, 64, 96, 128, 192, 256, 512, 1024
  (labelled Unlimited). Default 96.
- [x] Feed the chosen distance into static mesh building, avatar overlays, terrain patches, culling, shadows, probes,
  particles and LOD selection (all currently use `WorldViewport.GetDrawDistance`).
- [x] Add the control to the World tab and show it in diagnostics.
- [x] Verify a dense region with tens of thousands of objects can be capped to 32 m and that low distances stop building
  far geometry.
  *Partial verification 2026-12-10 with the offline density-64 fixture (8,204 prims, 64 static cells; fixture density
  is clamped to 64, so a true tens-of-thousands region still needs a live location): a DEBUG viewer launched with a
  test settings file `worldDrawDistance=32` vs `96`, same fixture and camera, 12 s settle.*
  - DD 32: `activeVertices` **746,338**, static batches **1,152**, visible batches **104**, frame P50 **16.69 ms**
    (60 FPS), average render 2.74 ms.
  - DD 96: `activeVertices` **1,627,330**, static batches **3,096**, visible batches **433**, frame P50 **49.97 ms**,
    average render 20.29 ms.
  So the 32 m cap more than halves the built geometry (−54%) and restores 60 FPS on 8k prims; the mechanism (low
  distance stops building far geometry) is verified. The remaining question is scale only, not behavior.
  **Completed 2026-12-11 at 32k objects:** the fixture density clamp was raised to 128, giving 16,384 linked pairs
  (**32,780 scene objects**), and the same DD 32 vs 96 A/B ran on a Debug build with a camelCase settings file:
  - DD 32: **33 active static cells, 2,931,082 active vertices, 1,575 static batches, 197 visible**, frame P50
    16.73 ms / average render 3.72 ms, 5 hitches.
  - DD 96: **65 cells, 6,450,290 vertices, 3,816 batches, 672 visible**, P50 16.67 ms / render 3.33 ms, 4 hitches;
    the initial static build took 5,075 ms.
  The 32 m cap halves the built geometry and visible draw calls at tens-of-thousands scale, and the scene still runs
  at 60 FPS. Caveat: this is the synthetic fixture, not a live region; the initial DD-96 build allocated **3.72 GB**
  (see the allocation-free-builders item in `performance-todo.md`). That allocation was then cut to **1.63 GB**
  (−56%) by reusing one per-cell vertex/index scratch list instead of growing a new one per cell; the remaining
  large cost is the retained per-cell arrays the GPU upload needs.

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
- [x] **HUD clicks trigger the scripted buttons**: the touch SurfaceInfo convention is now the official viewer's:
  ST is the raw picked face surface coordinate (bottom-left origin, no V flip) and UV is `LLFace::surfaceToTexture(ST)`
  (the face's legacy centred texture transform applied; identity equals ST). `WorldMeshPicker.TryPickHud` culls back
  faces like the HUD pass, reports ST/UV, and now picks the visible button child instead of the panel (an Action-sphere
  click selects that sphere's local id). `TouchSurfaceInfo` carries the picked face/ST/UV. Opened with
  `WorldSceneTests.SurfaceToTextureMatchesTheViewerPickTransform` and two picker tests; `touchHud`/`objectFlags`/`hudmesh`
  diagnostics are documented in the Avalonia README. **Resolved 2026-12-10:** the viewer-side path is complete and the
  protocol is proven by the live `ObjectTouchChecks` script (a freshly uploaded `touch_start`/`touch_end` reports the
  exact face, UV, ST, position, normal and binormal we send). A new diagnostics action `touchObject` (touch by
  `id`/`localId` without a viewport pick) then touched every one of the gesture panel's 29 child links plus the root
  directly. The next login showed the scripts did respond: the point-34 linkset had left its authored stacked layout
  (children at local z≈1.76, toggle layers at (2,−0.28,1)) and built the **color-picker panel** on screen — children
  now sit at z≈2.0–2.12 (e.g. local 86753589 at (−0.1635,−0.2846,2.0), scale 0.4067), and `/hudmesh` reports the
  visible groups at HUD x 0.32–0.72 / y 0.05–0.46. The screenshot `%TEMP%\verify-base.png` shows the SAVE COLOR /
  USE HE… panel, swatches and gradient rendered over the scene. So HUD clicks and `touch_start`/`touch_end` work
  end-to-end; the earlier "scripts don't react" conclusion was a too-early position comparison (the built layout
  arrived later). The panel is partially clipped at the right edge because its script-authored screen position is
  wider than this aspect; the official math uses the same `mScreen` aspect mapping.
- [x] Verify against `last.jpg` and `hud.jpg`: superseded — the HUD/draw-distance/walking checks were live-verified at
  Moose Beach (see the Blockers note and the HUD round above); the old Bonifacio spawn is no longer needed.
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
  The remaining non-reaction is script-side (see the item above): direct `touchObject` touches of every child link are
  delivered on the wire, and the live script test confirms they reach running scripts with the exact SurfaceInfo.
  The `touchObject` diagnostics action (by `id`/`localId`, optional surface fields or `unknownSurface`) was added for
  this and is documented in the Avalonia README.
- [x] **HUD elements must not stretch with the window aspect** (reported 2026-12-10): the HUD items may scale
  with the viewport but must keep their aspect ratio on any window shape. `WorldHudOverlayBuilder` baked the
  viewport aspect into the HUD horizontal axis for every vertex, so on a wider-than-square window every element
  (panels, toggle spheres, hands icons) was stretched by width/height while heights stayed put. The point anchor
  should still spread to the screen edges, but element geometry and its local offset must stay in uniform HUD
  units (official `ortho(-0.5*aspect, 0.5*aspect, -0.5, 0.5)` scales a HUD unit to the viewport height). Fixed by
  using that uniform mapping and adding the aspect correction to the attachment-point anchor only; regression
  test `HudElementKeepsItsAspectRatioOnAnyViewport` pins mesh X/Y extents equal at several aspects.
  - Live check (2026-12-10, Debug build, same session): resizing the viewer window from 1538×587 (aspect 2.6) to
    300×587 (aspect 0.5) and back to 1648×1195 (aspect 1.38) with `/screenshot` after each resize. The hands HUD
    tiles keep their square proportions and stay at the right edge in every shape (`%TEMP%\hud-wide.png`,
    `%TEMP%\hud-narrow.png`; enlarged edge crops `hud-wide-crop.png`, `hud-narrow-crop.png`), and the pony HUD now
    matches `hud.jpg`: ~64-65% across at 1.38 aspect instead of the previous aspect-stretched ~91%, with uniform
    icon proportions (`%TEMP%\hud-normal.png`).
- [x] **HUD placement uses the wrong frame? (center panel off-screen) — hypothesis refuted by source, 2026-12-10.**
  The 106-prim point-34 panel is built at mesh Y 0.37..2.23, above the viewport. The earlier hypothesis that
  `WorldHudOverlayBuilder` double-counts the attachment-point offset does not hold: the builder's `translation` is
  `worldTransform * inverseAvatar`, and `ResolveObjectTransform` composes the object's point-relative wire position
  through its parent chain back to region space, so multiplying by `inverseAvatar` recovers exactly the wire
  point-relative local transform (verified against the wire data: the panel root is `(0, -0.926, -0.079)` in the
  TopLeft frame and its children are at z ≈ 1.758 relative to it). Official composite placement is
  `pointOffset ⊙ (1, aspect, 1) + pointRotation * local` (`LLViewerJointAttachment::setupDrawable`,
  llviewerjointattachment.cpp:104-126; `mScreen` at the origin with identity rotation and `(1, aspect, 1)` scale in
  `llvoavatarself.cpp:328-341`/`updateCharacter`), and the HUD pass's model matrix
  (`llviewerdisplay.cpp:1399-1425`) only translates along depth by the HUD bbox centre and scales by
  `HUDScaleFactor` (default 1.0) — it does not re-centre vertically. Under that math the panel's children land at
  HUD z ≈ 2.18, i.e. above the viewport in the official viewer as well; the hands (point 38, root
  `(0.25, 0.02, 0.484)`) and pony land on-screen and already match the reference. So the builder matches the
  official frame; the panel is authored mostly off-screen (or `hud.jpg` shows a different HUD/state). No placement
  rewrite was made — a rewrite would have regressed the hands/pony. Remaining: confirm against `hud.jpg` that this
  linkset is the intended visible panel.
- [x] Verify against `last.jpg` and `hud.jpg`: superseded — the HUD/draw-distance/walking checks were live-verified at
  Moose Beach (see the Blockers note and the HUD round above); the old Bonifacio spawn is no longer needed.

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
  Covered by two `WorldSceneTests`; the live crossing attempt on 2026-12-11 is blocked by region geography:
  teleported to the east border of Sandbox Island (250,128,30, facing +X) and walked east for two minutes with
  `LIBFOPSLOP_VIEWER_TEST_NEIGHBOR_REGIONS=8`; the avatar oscillated between x≈255.5 and x≈256.7 without a
  simulator handoff, `scene.terrainPatches` stayed 256 and `/events` recorded no region change, so the GUI
  session had no connected east neighbour. The crossing behavior needs a GUI session whose adjacent region is
  connected (the library-level cross-region feature exercised Ahern/Dore). See Blockers.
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
- [x] **Camera feel parity pass (2026-12-10)**, after re-reading `lltoolfocus.cpp`, `llagentcamera.cpp`,
  `lltoolgrab.h` and `llwindowwin32.cpp`:
  - Wheel zoom now uses the official third-person amount: each notch scales the eye-to-focus distance by 2^0.25
    (`LLAgentCamera::scrollCamera`, wheel-up zooms in). It was a fixed 0.88 curve.
  - Alt/Ctrl-drag dolly now uses the official `0.99^dy` curve and, critically, **dragging down now zooms in**
    (`LLToolCamera` `cameraZoomIn(pow(0.99, dy))`); the previous sign zoomed the wrong way. Orbit pitch and vertical
    pan signs were also inverted and are fixed (`cameraOrbitOver(-dy)`, `cameraPanUp(-dy)`).
  - Modified camera drags now wait for the official 4-pixel per-axis slop before moving, so Ctrl/Alt-click focuses a
    point without nudging the view; the accumulated motion is applied when the slop is crossed.
  - Focus limits: a pick very close to the eye is accepted (min 0.02 m) instead of being rejected below 0.2 m; the
    focused camera range is 0.02–240 m (the official region-width cap). The follow distance is clamped to 0.25×–8×
    the default rear-view offset (`MIN/MAX_ZOOM_FRACTION`) instead of 1–40 m, and focused orbit elevation is clamped
    to ±89°.
  - Plain left drag on the self avatar now calls `FollowAvatar` before orbiting, matching the official mouse-steering
    transition. Region-space conversions use a new `SecondLifeCoordinates.ToSecondLifePosition`.
  - Tests: `WheelZoomUsesTheOfficialQuarterPowerOfTwoStep`, `DollyMatchesTheOfficialAltDragZoomCurve`,
    `FocusAtAcceptsAPointCloseToTheEyeLikeTheOfficialCamera`,
    `FocusedOrbitClampsElevationJustInsideThePoles`; the existing bounds test now pins 0.25×/8×.
  - Remaining deviations: mouse steering orbits the camera but does not yaw/pitch the agent (the official viewer turns
    the avatar); the Alt-drag `cameraZoomIn` 4× per-drag cap and the per-focus-kind minimum (0.02 object / 0.15 land /
    0.5 avatar) are not modeled, and the camera does not know the draw-distance cap beyond the 240 m region cap.
- [x] Decide about the extra right-drag orbit and middle-drag pan: the non-official right-drag orbit is removed — the right
  button now selects and opens an object/ground context menu (Touch, Sit On, Properties, Profile for avatars, Zoom In),
  matching the official right-button pie-menu role. Middle-drag pan is kept as a documented convenience because it does
  not overlap any official gesture. `WorldViewport.ObjectContextRequested` carries the picked object and focus point;
  the menu now opens on right-button **down** like the official viewer (`LLToolPie` opens the context menu on down so
  the pointer can drag over the items). The menu is built by the testable `WorldObjectContextMenu` model from the
  object's flags/click action: Touch (label follows the click action when executable), Sit here, Stand up when seated
  on the selection, Pay when the object takes money, Properties…, Profile for avatars, and Zoom In; ground/sky gets
  Sit here + Zoom In. Touch carries the picked face/ST/UV through the existing `TouchObjectAsync` surface overload.
- [x] **Object selection highlighting (2026-12-10):** right-clicking (and left-clicking) an object now draws the
  official-style selection silhouette. `WorldSelectionGeometry` extracts the selected linkset family's triangles
  CPU-side from the static cells/flat mesh by `WorldVertex.ObjectId` and from dynamic prim batches by
  `ModelObjectId` (transformed by the live model matrix), caches them by selected id, mesh generations, family hash
  and transform hash, and falls back to a 12-line bounds box for avatars, GPU-skinned attachments and extraction
  failures. `WorldViewport.Selection.cs` draws two depth-tested, depth-write-off, alpha-blended outward shells with
  front-face culling, thickness `max(0.02, distance(eye,center) * 0.01)`, after the scene and particles: yellow
  `(1,1,0,0.8)` for a normal selection and dim cyan `(0.15,0.41,0.5,0.5)` for the transient right-click context
  selection (`LLSelectMgr::renderSilhouettes`, `ContextSilhouetteColor`). Live at Shermerville: a right-click on the
  bridge glass box highlighted the whole linked set in cyan and opened the context menu (UI Automation saw
  `Touch | Properties… | Zoom In`); a left-click on a bridge railing highlighted the entire railing linkset in yellow
  (`%TEMP%\verify-highlight.png`, `%TEMP%\verify-yellow.png`), proving family extraction and both colors. Clearing the
  selection removes the pass; frame P50 stayed at 16.7 ms with no selection and showed no highlight-attributable cost.
  Tests: `WorldSelectionGeometryTests`, `WorldObjectContextMenuTests`, `WorldViewportSelectionTests`, three surface-pick
  tests and the selection shader dialect check; 501 Avalonia tests pass. Deviations: avatar highlight is a proxy box,
  the menu is flat rather than a pie, and no Open/Buy/Play action is offered until those flows exist.
- [x] **Camera controls live-verified (2026-12-10):** diagnostics at Shermerville confirmed the official numbers:
  one wheel notch changed the follow distance 3.0923293 → 2.6003287, ratio 0.840896 (2^-0.25), and back on the
  inverse notch; Ctrl+left at a 2D point moved the focus to the picked surface (184.995,103.442,48.142) and switched
  to focused mode, a 2 px move changed nothing (4 px slop), and a 28 px move orbited the eye while the focus stayed
  fixed; Alt+left drag down 30 px scaled the eye-to-focus radius by 0.742 (0.99^30 with the remaining easing), i.e.
  drag-down zooms in. Frame P50 was 16.69 ms during the checks.
- [x] Test every gesture against the official viewer behaviour, including sky/ground picks (live verification 2026-12-10):
  wheel/Ctrl-focus/slop/Alt-zoom were verified numerically (previous item). Right-click menus are now observable through
  the `context-menu` diagnostics event (target, focus point, built items with enabled flags). At Shermerville a right-click
  on the avatar area hit a worn attachment (`Touch|Properties|ZoomIn`), the bridge deck hit its prim object
  (`Touch|Properties|ZoomIn`), and the sky produced no target with `SitHere|ZoomIn` where `ZoomIn` is disabled because
  there is no focus point — matching the implemented ground/sky menu model. 513 Avalonia tests.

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
- [x] Avatar impostors / complexity limits for crowds (P5/section 6). The 12-nearest full-avatar limit, matching animation
  cap and low-poly proxy mannequins for the rest are in; per-avatar 256² billboard impostors for the farthest remote
  avatars are now on by default (Preferences > World toggle, `WorldAvatarImpostors`; the diagnostics `impostors`
  action overrides them). Live Sandbox Island replaced one avatar's 47 batches / 3,020 triangles with a single
  card. A true jelly-doll simplified bake source remains an optional refinement; implementation history is in
  `docs/avatar-impostors-design.md` and `performance-todo.md` section 6.
- [x] Material uniform buffers instead of per-batch uniform calls (section 5). Investigated 2026-12-11: the existing
  per-slot uniform cache already collapses ~40 touched slots to ~2.7 driver calls per batch (5,451 skips), so a UBO
  would add buffer upload/bind work without removing meaningful cost. New `drawStats.materialUniformCalls`/
  `materialUniformSkips` and `textureBindCalls`/`textureBindSkips` counters record the submission floor for future
  batching work; skinned-state uniforms are cached per program as well.
- [x] Compact vertex format (packed normals/colors, half UV1–3, float UV0 and position; 44 B / 60 B skinned instead of
  72 B), verified in fixture and live avatar rendering.
- [x] Shader permutations per material/feature instead of the uber-shader (section 3). Investigated and scoped
  2026-12-11: the expensive blocks are already uniform-branched and skipped at runtime, per-tier render deltas in
  the fixture are post-processing/FXAA (render 1.54/1.78/2.07/2.06 ms Low–Ultra), and a real permutation needs a
  relink refactor of `InitializeResources` plus weak-GPU access to justify it; see performance-todo section 3.
- [x] Render resolution scale and dynamic resolution targeting frame time (section 3): fixed 50–100% scales plus an
  Auto mode that adapts the scale to the observed frame time, fixture-verified. **Corrected 2026-12-11:** Auto now
  adapts to the measured render-stage cost instead of the frame interval alone, because Avalonia's compositor can
  lock at 2× the display period (33.3 ms) while the render callback takes 2–3 ms; the old logic lowered the scale
  every second down to 0.5 during such a lock and could never raise it. `ShouldLowerDynamicRenderScale` requires the
  stage cost near/above the target (or a long interval plus a stage cost above 75% of target), and
  `ShouldRaiseDynamicRenderScale` raises at stage < 60% of target. `frameLoop.dynamicRenderStageMilliseconds` and
  `dynamicRenderScaleAdjustments` expose the driver; `DynamicResolutionTests` covers the lock false-positive, real
  render pressure, the 0.5 floor and the raise threshold. Live fixture with Auto + frame caps 57/58 kept scale 1.0
  with 0 adjustments at P50 16.7 ms (the cadence stayed in its fast state during the check).
- [x] Progressive/Range texture fetch (section 4). Projected-radius prioritization and off-screen deprioritization are implemented.
  Feasibility and implementation plan: `docs/progressive-textures-design.md` (2026-12-11) — CDN Range verified live,
  CoreJ2K prefix decode measured, checkpoint sizes, touch points, tests and risks. `Content-Range` is captured by the
  HTTP layer and parsed by `ViewerAssetRange`; `TextureImageService.DecodeTextureToRgbaPrefix` is the strict prefix
  decoder. Demand-capped previews (8/32/64 KB for 128/256/512 px) and the background refine loop are now **on by
  default**; `LIBFOPSLOP_PROGRESSIVE_TEXTURES=0`/false/off opts out and `=2` forces full-detail surfaces as a
  diagnostics mode. Live Moose Beach at 65/64/23: 85 previews, 0 fallbacks, 3 refinements, 0 warnings, textures
  settled, crisp captures; counters in `loadTimeline.progressivePreviews`/`progressiveFallbacks`/`progressiveRefinements`.
- [x] Persistent per-region object cache advertising `ObjectUpdateCached` (section 4). Terse transforms and lazily fetched properties are not merged into the cached rows.
- [x] Apply object updates off the UI thread with a per-frame budget (section 7). Closed 2026-12-11 with the
  budget in place and a measured decision against threading: per-object coalescing + the 8 ms soft flush budget
  bound the login flood, and the measured per-update UI cost is decode 0.008 ms/392 B, scene apply
  0.022 ms/2.2 KB, asset queue 576 B/0.016–0.02 ms (see performance-todo section 7).
- [x] GPU-compressed textures (BC1/BC3) with disk-cached compressed payloads (section 4). ETC2 for hosts without S3TC remains open.

- [x] P3 CPU-RGBA release, per-cell static rebuilds, and the flexible/moving dynamic path (performance-todo sections 1 and 4). Remaining items stay tracked in `performance-todo.md`.
- [x] Audit every frame stage for remaining allocation and draw-call cost. Steady-state allocations are attributed
  by `frameLoop.frameUpdatingAllocatedBytes`/`renderAllocatedBytesPerFrame` (render ~1.0 KB/frame, update 232 B/frame)
  and per-timer counters (`worldTickAllocatedBytes` 24 KB/s, `lodScanAllocatedBytes` 0, `radarTickAllocatedBytes`
  82 KB/s, `animationTickAllocatedBytes` ~204 KB per 33 ms tick = 6.1 MB/s of a 7.3 MB/s total); draw calls are
  broken down by kind, opacity and material features in `renderer.meshBuilds.drawStats` (live Shermerville: 149
  calls, 45 of them transparent for only 5% of triangles — 43 static batches drawing just 674 triangles plus 2
  avatar batches drawing 5,627). During streaming the rate rises to 13–19 MB/s from object/mesh/texture churn, and
  every missed-vsync frame is now a `frame-hitch` `/events` entry with GC/upload deltas for correlation. Details in
  `performance-todo.md` section 5. Material UBOs and shader permutations stay tracked there.
- [x] HUD draw-call culling (2026-12-10): `DrawHud` drew every batch, and large worn HUD linksets (the Shermerville
  gesture panel has ~100 prims positioned off-screen) cost a draw call each. Batches whose bounding sphere lies
  entirely outside the HUD orthographic range (x ±aspect/2, y ±0.5) are now skipped. Measured live in Shermerville:
  HUD stage 4.74 ms → 0.45 ms average over samples, average frame interval 22.64 → 18.95 ms and average render
  10.97 → 4.71 ms; the hands/pony HUDs are unchanged (`agent-temp/hud-cull-check2.png`).
- [x] Audit input path: pointer/keyboard event allocations, dispatcher priorities, redundant camera updates. Key handlers
  reuse a `HashSet<Key>` and switch-based bindings (no per-event allocations); the only pointer-path allocation is the
  occasional right-click context record. Dispatcher timers now use explicit Normal/Default priorities, and camera
  refresh runs once per animation frame rather than per rendered frame.
- [x] Draw-distance-driven LOD/culling and adaptive quality for weak GPUs. Closed 2026-12-11: LOD is driven by
  projected size at every level — volume prims use the official LLVOVolume thresholds (detail 1/1.5/2.5/4),
  sculpts and mesh assets use their detail selectors, terrain steps its patch tessellation by draw distance,
  trees select the official 10/5/4/3-slice branch cylinders from apparent angle and projected size, and grass
  reduces 32→1 blades via LLVOGrass::updateLOD. Culling combines the draw-distance cell ring, per-tier
  minimum-pixel-radius batch culling and automatic avatar impostors. Adaptive quality has four presets
  auto-detected from GL_RENDERER + DXGI VRAM (with a sub-2 GB discrete demotion), dynamic render-resolution
  scaling against a frame-time target, and per-tier draw distances, culling radii and decode caps; per-tier
  fixture costs are recorded in performance-todo section 3.
- [x] Progressive/streaming asset priorities and background-window throttling. Demand buckets and off-screen
  deprioritization are implemented (section 4); the render loop already dropped to 4 FPS unfocused, and the avatar
  pose tick now pauses entirely while the World tab is hidden and caps at 5 Hz while the window is inactive
  (live: Chat-tab process allocation 6.05 → 0.19 MB/s, avatar tick 204 KB → 0, gen0 7 → 0). The `avatarAnimation`
  diagnostics action A/Bs posing while the World tab stays visible.

## F. Region environment / EEP-Windlight lighting (missing, discovered 2026-12-10)

The renderer hard-codes its sun and sky: `WorldViewport` uses sun direction `(0.4, 0.8, 0.7)` in the sky shader
(`_skySunDirectionLocation`, line ~6491) and the shadow pass (line ~5502), and `environmentColor()` is a fixed
procedural gradient. The client, however, already speaks EEP: `client.Environment.GetRegionAsync` reads the
`ExtEnvironment` capability and `GetLegacyAsync` reads the Windlight fallback (`ClientSession.Environment.cs`,
`EnvironmentSettings.cs`). Nothing in the Avalonia viewer consumed it until the new `GET /environment` diagnostics
endpoint, which now dumps the parsed region document and the day cycle's inline frame settings.

Live Shermerville data (2026-12-10, badcoder):
- `Name: "Region (legacy)"`, `IsDefault: false`, `DayLength: 14400 s` (4 h), `DayOffset: 57600 s`, 8 sky keyframes
  at positions 0, 0.125 … 0.875 plus a water keyframe; all frames carry inline `type: "sky"` settings (`AssetId` null).
- Each frame has the full EEP sky parameters: `sun_rotation` (quaternion), `sunlight_color`, `legacy_haze`
  (`blue_horizon`, `blue_density`, `haze_horizon`, `haze_density`, `density_multiplier`, `distance_multiplier`),
  `cloud_*`, `rayleigh_config`, `mie_config`, `absorption_config`, `star_brightness`, `dome_offset/radius`,
  `sky_top/bottom_radius`, `planet_radius`, `moon_rotation/brightness`, etc.
- Official current position: `fmod(epochSeconds + dayOffset, dayLength) / dayLength`
  (`LLEnvironment::DayInstance::getProgress`, llenvironment.cpp:2758-2767). At 2026-12-10 23:xx UTC the position was
  **0.935**, i.e. between the 0.875 and 0.0 frames, whose sun directions are below the horizon — the region was at
  **night** while our viewer drew daylight. The day cycle advances one keyframe every 30 real minutes, so the
  reference `nopfront.jpg` (dusk) was captured near a sunrise/sunset frame, not at a fixed default.
- Official math: sun direction = `LLVector3::x_axis * sun_rotation`, normalized
  (`LLSettingsSky::calculateHeavenlyBodyPositions`, llsettingssky.cpp:1335-1350); sun up when `dir.z >= 0`; light
  direction switches between sun and moon; sky colors blend between the bounding keyframes by track position
  (`LLEnvironment::getCurrentSky` and `LLSettingsBlender`). `RenderSkySunDisc`/atmospherics use the blended values.

- [x] Implement current-frame resolution and blending from `EnvironmentSettings`: `WorldEnvironment.TrackPosition`
  matches `LLEnvironment::DayInstance::getProgress`, and `WorldEnvironment.Resolve` finds the sky track, wraps the
  bounding keyframes, parses each inline frame's `sun_rotation` (→ `x_axis * q`, normalized), `sunlight_color`,
  `legacy_haze.blue_horizon`/`blue_density`, and lerps them (`WorldEnvironmentLighting.cs`). `GET /environment` now
  reports the resolved `current` block and accepts `?position=` for arbitrary times. Tests:
  `WorldEnvironmentTests` (formula, exact frames, blending, wrap-around, no-sky fallback).
- [x] Apply the resolved environment to the renderer: `WorldViewport` gained an `EnvironmentLighting` styled property
  (bound to `MainViewModel.RenderEnvironmentLighting`); `MainViewModel` fetches the environment once per region entry
  (`client.Environment.GetRegionAsync`), re-resolves from the cached document on the 1 s world timer when the position
  moves by ≥0.0005, and exposes `SetForcedEnvironmentPosition` through the new `environmentPosition` diagnostics action
  for A/B captures. The main shader's `uSunDirection`/`uSunColor`/`uSkyHorizon`/`uSkyZenith` replace the hard-coded
  sun `(0.4,0.8,0.7)`, direct color `(0.9,0.88,0.82)` and sky gradient; the sky pass and the directional shadow pass
  use the same sun direction, and directional shadows are disabled while the sun is below the horizon. The EEP sunlight
  color is normalized to its hue and scaled by the sun-elevation daylight factor; the legacy haze colors become the
  sky gradient, dimmed toward a `0.22` moonlit floor at night. The EEP path raises the ambient scale to 0.9
  (`uAmbientScale`) because `legacy_haze` colors are atmospheric coefficients rather than final radiance; the
  no-environment fallback keeps the previous 0.45, so regions without ExtEnvironment look unchanged. Live: the region clock (position ≈0.96) renders a dark
  night sky/clouds with the bridge silhouetted; `environmentPosition 0.75` renders a cool teal dusk; `0.4` renders the
  lavender/pink dusk that matches `nopfront.jpg`'s palette; P50 stayed 16.68 ms and the GL error counter stayed 0.
  Captures: `%TEMP%\env-now.png`, `env-sunset.png`, `face-env-0_4.png`, `face-env-0_5.png`.
- [x] External frame `AssetId` references and the no-inline-day-cycle default asset are resolved through
  `ViewerAssetType.Settings` (see the external asset-backed environment entry below).
- [x] **Moon light at night**: `WorldEnvironmentLighting` now parses `moon_rotation`/`moon_brightness`, blends them,
  and exposes `LightDirection`/`LightColor` exactly like `LLSettingsSky::getLightDirection`/`calculateLightSettings`
  (sun while up, else the moon, else straight down; moonlight = sunlight color × moon brightness). The viewport's
  direct-light direction/color and the sky's sun/moon disc use this switch; the moon fill is deliberately dim
  (`0.9 × clamp(0.25 × moonBrightness, 0.04, 0.5)`). Live at the region clock (position ≈0.015, moon up at
  z≈0.996): `/environment` reports `MoonIsUp true`, `lightColor ≈ (0.19,0.19,0.36)`, and the night screenshot shows a
  faint blue-grey moonlight fill instead of the previous black scene (`%TEMP%\env-night-moon.png`). Tested by
  `ResolveUsesTheExactFrameAtAKeyframe` (sun→ moon light switch and color).
- [x] **Stars and environment fog color**: the sky shader now has a procedural star field driven by `star_brightness`
  (scaled by `1/500`, visible only when daylight < 0.5); the lower hemisphere and clouds follow the frame brightness
  (`uSkyBrightness`, `0.22 + 0.78 × daylight`) instead of a bright fixed grey/white; the world fog color uses the
  environment horizon color (fog density still comes from the draw distance). Live night capture
  `%TEMP%\env-stars-night.png` shows faint stars and dark clouds; the forced 0.4 dusk (`env-dusk-fog.png`) keeps the
  lavender palette with the fog blending into the horizon. P50 16.69 ms.
- [x] **User-facing environment time override (2026-12-10, user request)**: the World tab now has an
  **Environment time** combo box beside the quality/draw-distance/frame-rate/render-scale selectors:
  `Use estate time` (default), `Sunrise` (0.25), `Day` (0.5), `Sunset` (0.75) and `Night` (0.0). The choice is
  persisted as `ViewerSettings.WorldEnvironmentTime` (0–4, clamped), applied immediately through the same
  `WorldEnvironment.Resolve` path, and the diagnostics `environmentPosition` action still overrides it temporarily.
  `/status.renderer` reports `environmentTime`, `environmentPosition` and `environmentDaylight`. Live via UI
  Automation: selecting Day → `time=2, position=0.5, daylight=1`; Night → `time=4, position=0, daylight=0`;
  Use estate time → `time=0, position=0.099` (region clock); P50 16.7 ms, no GL errors throughout.
  Changing the preset also invalidates the directional shadow cascades: `UpdateDirectionalShadowMaps` now marks them
  dirty when the environment light direction moves more than ~1° (`_shadowCapturedLightDirection`), so Day→Sunset
  switches immediately recapture shadows instead of showing the previous sun's cascades. Live captures:
  `%TEMP%\shadow-day.png` (overhead sun) vs `shadow-day-low.png`/`shadow-sunset.png` (low sun).
- [x] **Separate sun and moon discs**: the sky pass now draws the actual sun (`uSunDirection`/`uSunColor`) and moon
  (`uMoonDirection`/`uMoonColor`) discs independently of which one lights the scene, using the EEP sun/moon rotations
  and `moon_brightness`. The preset scenes render with the correct body visible (e.g. Day shows the sun, Night the
  brighter moon); `_environmentLightDirection` remains the light/shadow direction.
- [x] **Moon shadows (2026-12-11)**: the directional-shadow capture and cascade count are gated by the active
  light being above the horizon (`HasDirectionalShadowLight`, render-space Y) instead of `_environmentDaylight`,
  so the cascades follow the moon after sunset exactly as they follow the sun. Live Sandbox Island at
  `environmentPosition=0` (moon at the zenith, `daylight=0`): the status line reported `shadow cascades x2`, and an
  A/B with `directionalShadows` off changed 62,261 pixels (avatar-region 15,188, max 186 at the avatar) —
  `agent-temp/moonshadow-night-*.png`. `ShadowCasterCullingTests` pins the light-direction gate.
- [x] **Environment water color and glint**: `WorldEnvironment.Resolve` now reads the water track's
  `water_fog_color` (track 0, e.g. Shermerville `(0.016, 0.149, 0.251)`), and the main shader's water branch uses it
  as the base water color (dimmed with the daylight factor) instead of the fixed `baseColor × 0.55`; the specular
  glint uses the current direct-light color (`uSunColor`) so it follows the sun/moon. Live at `environmentPosition=0.5`
  looking down from the bridge (`%TEMP%\water-down.png`) the sea renders as the official dark blue with the wave
  normal texture; P50 16.66 ms, GPU scene 6.9 ms with `LIBFOPSLOP_GPU_TIMING=1`. Tested by
  `ResolveReadsTheWaterFogColor`.
- [x] **Underwater fog from the water track**: the region water height is now a `WorldViewport.WaterHeight` binding
  (`MainViewModel.RenderWaterHeight`, set from the handshake/fixture). When the camera eye is below that plane the
  renderer switches the fog to the water track's `water_fog_color`/`water_fog_density` (visibility ≈5 m), clears to the
  water color, and draws a flat water-tinted sky without sun/moon/stars/clouds. Live: teleporting the avatar off the
  bridge to z≈0.96 with `waterHeight 20` produces the dark-blue underwater scene (`%TEMP%\underwater.png`), P50
  16.69 ms; returning to the bridge restores the normal atmosphere. Tested by `ResolveReadsTheWaterFogColor`
  (fog density included).
- [x] **Textured cloud layer (2026-12-10)**: `WorldEnvironment.Resolve` now reads the bounding sky frames'
  `cloud_id` (first non-empty) into `WorldEnvironmentLighting.CloudTextureId`; `RefreshEnvironmentLighting` loads it
  through the normal texture-cache path (`prioritize: true`), and the viewport keeps it resident by including it in
  `ActiveTextureIds` (`_activeEnvironmentTextureIds`). The sky pass binds it as `uCloudTexture`/`uCloudTextured` and
  samples the authored tiling grayscale field (white = cloud), with the previous procedural `cloudNoise` kept as the
  fallback until the upload lands or on grids without a cloud id. The compatibility GLSL path is rewritten to
  `texture2D` like the other shaders. Live at Shermerville: forced `environmentPosition=0.5` and `0.73` both show the
  region's baked cloud shapes (`agent-temp/cloud-test-noon.png`, `cloud-test-dusk.png`), confirming the map replaced
  the procedural noise; P50 ~16.7 ms, 43–46 FPS, no GL errors (509 Avalonia tests pass).
- [x] **Textured moon disc (2026-12-10)**: `WorldEnvironment.Resolve` reads the bounding sky frames' `moon_id` into
  `WorldEnvironmentLighting.MoonTextureId` (same path as `cloud_id`: VM `QueueEnvironmentTexture` → texture cache →
  `_activeEnvironmentTextureIds` residency). The sky pass projects the view direction onto the moon's tangent plane
  and samples the inner 90% of the authored disc (its alpha masks the limb) instead of the procedural
  `pow(moonDot, 512)` disc; the procedural disc remains the fallback when no `moon_id` is present. A debug overlay of
  the clip circle and branch threshold exposed a dark seam where the textured disc and the old fallback glow met;
  the authored disc now replaces the procedural disc entirely when resident. Live at Shermerville forced to
  `environmentPosition=0.8` (night, moon 15° up): `agent-temp/moon-texture-fixed2.png` shows the cratered moon with a
  soft glow and the EEP night cloud layer, no ring; 61 FPS, ~176k triangles, 510 tests pass.
- [x] **Authored water normal map (2026-12-10)**: `WorldEnvironment.TryReadWater` now reads the water track's
  `normal_map` UUID into `WorldEnvironmentLighting.WaterNormalTextureId`; the VM queues it through the same texture
  cache path and the viewport keeps it resident in `_activeEnvironmentTextureIds`. The world shader is already at the
  16-sampler GLES 3.0 budget, so water batches alias the normal map onto the **emissive sampler** (unit 3, unused for
  water faces) in `DrawBatch`, with the bind-cache entry invalidated for the next batch; the water branch samples two
  scrolling tiled layers (`uWaterNormalTextured`) and keeps the cosine fallback when no map is resident. Live from
  below the bridge deck at Shermerville (`environmentPosition=0.5`, `agent-temp/water-normal-check4.png`) the sea
  reflection shows the authored irregular ripple bands; 59 FPS, 510 tests pass.
- [x] **EEP atmospheric haze model (2026-12-10, first stage)**: deep dive of `class1/deferred/skyF.glsl` (the model the
  current viewer renders) and `atmosphericsFuncs.glsl` showed the current EEP sky does **not** use the legacy C++
  dome-projection/gamma path: it clamps the ray height to `max_y`, applies `density_multiplier` attenuation with the
  sun-elevation `off_axis` factor, Beer's-law transmittance, the sun-azimuth haze glow (`glow.x`, `glow.z` exponent,
  zeroed when the glow factor < 1 so nights have no glow), the below-cloud ambient/cloud-shadow blend and a final ×2
  clamp. `WorldEnvironment` now parses `legacy_haze` (`blue_density`, `blue_horizon`, `haze_density`, `haze_horizon`,
  `density_multiplier`, `ambient`) plus `max_y`, `glow`, `cloud_shadow` with the `LLSettingsSky` defaults, blends them
  across the bounding frames, and evaluates `AtmosphericHorizonColor`/`AtmosphericSunHorizonColor`/
  `AtmosphericZenithColor` with a new `ResolveComputesTheLegacyAtmosphericColors` test (sun-ward horizon brighter than
  the anti-sun horizon). The sky pass gained `uSunHorizonColor` and blends it over `uHorizonColor` near the horizon by
  the sun's azimuth (`sunSide^3 * horizonBand`). Live A/B at Shermerville: consuming the atmospheric color as the whole
  gradient washed out the day sky and turned the reference-matched 0.4 lavender palette blue-grey, so the base
  gradient keeps the authored `legacy_haze` palette and only the sun-ward horizon glow uses the physical color; the
  0.75 sun-ward capture (`agent-temp/atmo3-sunward-0_75.png`) shows the setting-sun haze glow over a teal horizon,
  while 0.4 stays lavender (`atmo3-0_4.png`) and 0.5 keeps the authored clouds (`atmo3-0_5.png`). 511 Avalonia tests.
- [x] **Above-water fog density investigated (2026-12-10)**: the official viewer's fog distance is
  `mFogRatio * drawDistance` (`LLAtmospherics::updateFog`, lllegacyatmospherics.cpp:474) — a viewer setting, not an
  EEP frame value; `legacy_haze.density_multiplier`/`distance_multiplier` only feed the atmospheric *color* model, and
  our fog already takes the horizon color. The frames' only fog density is the water track's `water_fog_density`,
  which the underwater path already uses. No separate above-water frame parameter to wire, so this item is closed as
  investigated rather than implemented.
- [x] **External asset-backed environment frames (2026-12-10)**: `ClientSession.GetEnvironmentAsync` now resolves
  external settings assets through the `ViewerAsset` capability (`ViewerAssetType.Settings`). A frame map that is an
  asset reference (`{type, asset_id}` with no inline `sun_rotation`/`water_fog_color`) is fetched, decoded with
  `SettingsCodec.Decode` and substituted into `settings.Frames`; when the document has no inline day cycle the client
  loads `day_asset` (or `LLSettingsDay::DEFAULT_ASSET_ID`, `5646d39e-d3d7-6aff-ed71-30fc87d64a91`) and parses it with
  the new `EnvironmentSettings.ReadDayCycle`, using the viewer defaults 14400/57600 when the document carries no
  authoritative day length/offset (llenvironment.cpp:1757-1777, llsetsettingsdaycycle.cpp:108-122). All resolution is
  best-effort and region-only, so a refused asset keeps the parsed document. Tests: `ExternalSkyFrameAssetsAreResolved
  ThroughViewerAsset`, `RegionWithoutInlineDayCycleLoadsTheDefaultDayCycleAsset`; 1,154 client/protocol + 510
  Avalonia tests pass, and a live Shermerville relaunch still resolves the inline cycle (position 0.24 → daylight
  0.58, forced 0.5 renders the authored clouds with shadows).
- [x] **EEP cloud-layer model investigated, then reverted (2026-12-10)**: deep dive of
  `class1/deferred/cloudsF.glsl`/`cloudsV.glsl` showed the official model uses two tiled noise layers (large + 16×
  small) with authored scale/offsets/scroll, `cloud_shadow` density, light-offset self-shadowing and `(1-density²)²`
  smoothing; the default cloud asset is a density map whose **dark** areas are cloud (samples below ~0.46 opaque),
  so our white-puff smoothstep is a different convention. The model was implemented with parsed `cloud_color`,
  `cloud_scale`, `cloud_pos_density1/2`, `cloud_scroll_rate`, `cloud_variance` and `cloud_shadow` (all blended and
  exposed in `/environment`), but the live A/B (forced 0.5 and 0.75) showed our **planar cloud projection** turns
  the density model into a uniform speckle sheet rather than large cloud bodies — the official dome UV mapping is
  what makes the model read well. Per user feedback the visible cloud pass was reverted to the previous authored-map
  smoothstep (white = cloud, half-scale sampling, slow drift), which looked much better at this scale; the parsed
  parameters and uniforms remain for a future dome-projection port. 514 Avalonia tests (`ResolveReadsTheCloudLayerParameters`).
  **Follow-up (2026-12-11):** the density model now has a real implementation behind the `cloudModel` diagnostics
  action (`POST /input {"action":"cloudModel","mode":0|1|2}`, `/status.renderer.cloudModel`). Mode 1 is the official
  `cloudsV.glsl` dome UV (planar unit-direction projection, horizontally flipped per SL-13084, zoomed about the
  center by `cloud_scale`) and mode 2 reuses the same density/self-shadow/color math on our perspective
  ground-plane UV (`direction.xz / (direction.y + 0.18)`). The color path is now faithful: the atmosphere
  attenuates the cloud lighting by `sqrt(transmittance)`, the skyF below-cloud haze color is added unattenuated
  and untinted by `cloud_color`, and clouds are **not** dimmed by `cloud_shadow` themselves (only the below-cloud
  haze is). Mode 1 confirms why the first attempt failed: the official dome only spans a 22.5° cap (the viewer
  renders it as a 3D cap), so its planar UV is only well-conditioned near the zenith; applied to our full-screen
  sky it produces radial streaks toward the horizon. Mode 2 gives natural, shaded cloud bodies at day and dusk
  (`agent-temp/live-day4-mode2.png`, `live-dusk4-mode2.png`; mode 1 streak comparison `live-day4-mode1.png`).
  The default remains mode 0 (the authored-map smoothstep) pending a visual preference decision; `/environment`
  now also reports `cloudTextureId`/`moonTextureId`/`waterNormalTextureId` and the raw atmosphere
  ambient/sunlight/blue/haze/glow values used by these models. 584 Avalonia tests pass.
- [x] **Authored sun disc (`sun_id`, 2026-12-10)**: the sky frame's `sun_id` is parsed into
  `WorldEnvironmentLighting.SunTextureId`, loaded through the texture cache and kept resident; the sky pass projects
  the view direction onto the sun's tangent plane and samples the inner 90% of the authored disc (same path as the
  moon), falling back to the procedural `pow(sunDot, 256)` disc when the frame has no `sun_id` (Shermerville null).
  Diagnostics: the `sunTextureOverride` input action forces a texture id for A/B captures and `/environment` reports
  the effective `sunTextureId`. Verified live at 0.75 by forcing the moon texture as the sun disc: the raw-sample
  debug rendered it white inside the clip circle and the final additive disc is white over the sunset glow
  (`agent-temp/sun-textured.png`, full-resolution crop `sun-crop.png`). 513 Avalonia tests.
- [x] **Rainbow and halo layers (2026-12-10)**: `WorldEnvironment` now parses `rainbow_id`, `halo_id`,
  `moisture_level`, `droplet_radius` and `ice_level` (clamped to the LLSettingsSky ranges 0..1/5..1000/0..1) and
  blends them across the bounding frames; the VM queues both textures and the viewport keeps them resident, binding
  them on sky units 2/3. The sky shader ports `rainbow()`/`halo22()` from `skyF.glsl:79-103`: the rainbow remaps
  the antisolar cosine (`clamp(-0.575 - d)`, interior ×4.2857, `pow(rgb, 1.8)`, `droplet_radius` as the u
  coordinate) and the halo samples column 0 at `v = sin(angle)`; both are scaled by `moisture_level`/`ice_level`
  and attenuated by cloud coverage, and the viewport zeroes them when neither sun nor moon is up
  (lldrawpoolwlsky.cpp:197-202). Diagnostics: `atmosphereOverrides` forces moisture/ice/droplet for captures and
  `/environment` reports the ids and levels (including the override). Live at Shermerville (authored levels are 0):
  `ice=1` renders the authored rainbow-coloured halo ring around the setting sun (`agent-temp/halo-sunward.png`),
  `moisture=1` renders the classic antisolar rainbow arc with the moon inside (`rainbow-antisolar.png`), and
  `moisture=ice=0` removes both (`optics-off.png`). 513 Avalonia tests.
- [x] Remaining environment work: the full per-pixel `skyF.glsl` atmosphere with exposure/tonemapping is implemented
  (2026-12-11) as the diagnostics `atmosphereGradient` mode. The raw `legacy_haze` coefficients
  (`blue_density`/`blue_horizon`/`haze_density`/`haze_horizon`/`density_multiplier`/`max_y`/`glow`/`ambient`/
  cloud-shadow/sun-go-light factor) come from `WorldEnvironmentLighting`, the sky shader evaluates the official
  transmittance, haze glow and below-cloud blend per fragment, and applies the Khronos Neutral tonemap
  (`tonemapUtilF.glsl`) at a configurable exposure before compositing clouds/optics. The default remains the authored
  `legacy_haze` palette because the atmospheric A/B is a subjective palette change: live captures at exposure 1.0
  showed a rich day blue with a bright horizon (close to the authored sky), a blue dusk with a distinct pink horizon
  band versus the softer lavender legacy dusk, and a near-black night; exposure 0.5 was too dark and exposure 2–3
  washed out at day (`agent-temp/perpixel-*.png`). The CPU `WorldEnvironment.TonemapNeutral` mirrors the GLSL curve
  and is unit-tested; `POST /input {"action":"atmosphereGradient","enabled":true,"exposure":1.0}` toggles it for A/B.
  The rainbow/halo layers remain as before.
- [x] Verify against `nopfront.jpg`: a side-by-side face crop at `environmentPosition=0.4` (`agent-temp/face-side-by-side.png`)
  confirms the head structure and material match; the environment tone is the same lavender dusk. The remaining
  differences are the authored violet-vs-blue eye tint and lighting/exposure, not geometry or mapping.
- [x] Full live GUI smoke (2026-12-11): `tools/gui-live-smoke.ps1 -TimeoutSeconds 180` passed end-to-end as badcoder
  in Sandbox Island (`GUI_LIVE_SMOKE_PASSED`) after harness fixes for real automation failure modes found in this
  environment: (1) with a 3.9k-item tree the first permission-tagged row can be realized far below the viewport, so
  the script now prefers an on-screen row inside the inventory window, calls `ScrollItemPattern.ScrollIntoView`, and
  rejects off-screen click points; (2) a right-click can land on an unrelated foreground dialog (an IDE file dialog
  did), so `ProcessAtPoint` now verifies the viewer owns the click point and reports a distinct `SMOKE_BLOCKED`
  instead of a false missing-menu regression; (3) the item properties check opens `Properties…` from the context
  menu (double-click is type-dependent: textures/sounds/animations/landmarks open previews, worn objects toggle) and
  matches the accessible name by prefix because the ellipsis may be three periods. The run covered login, toolbar,
  parcel audio, movement pad, Nearby menu/filter, mini-map zoom/dots/pan, friends rights, group members/info/people,
  attachments shortcut, inventory counts/permissions/UUID/properties/outfit filter/cache, objects and object
  properties, attachment rows/properties, profile map/details, About Land, map dots, preferences, outbound chat,
  transcript copy/selection/find, nearby chat/IM, the chat menu and the persistent inventory cache.

## G. Blockers

- [x] **Live verification spawn.** Superseded as the general blocker on 2026-12-10: the user set the account's last
  location to `Straits of Shermerville` and asked for login start `last`, with a new reference `nopfront.jpg` (see
  section 0). The HUD/draw-distance/walking checks were live-verified at Moose Beach; the old request for the exact
  Bonifacio top-right coordinate from `last.jpg` is no longer needed unless those specific screenshots are revisited.
  Closed 2026-12-12: live checks now use the smoke location or `teleportRegion`, and the Ahern/Morris border
  provides a reliable neighbour-crossing spawn.
- [x] **Live GUI region-crossing check.** Needs a GUI session with a *connected* adjacent region. A 2026-12-11
  attempt at Sandbox Island's east border walked the avatar for two minutes with no handoff and no neighbour
  terrain (256 patches), with or without `LIBFOPSLOP_VIEWER_TEST_NEIGHBOR_REGIONS=8`; use a location whose sim
  links a neighbour, or drive the crossing through a region known to hand off.
  **Done 2026-12-12 at the Ahern/Morris welcome-area border** via the new `teleportRegion` diagnostics action:
  child agents connected to Ahern, Morris, Dore and Bonifacio (1024 terrain patches, 768 neighbour, 2743
  objects, 19–23 avatars); a normal held walk crossed Ahern Y=0.84 → Morris Y=253.66 in one second with no
  settling cover, kept all terrain/objects/avatars and stayed at Z≈40; looking back rendered the Ahern infohub,
  terrain and resident tags across the border. Sandbox Island (grid 992,0) is a void-edged south boundary and
  cannot exercise a handoff, which is why the 2026-12-11 attempt there failed.
- [ ] Do not install packages/software; mark here and ask first.

## Round 21: quality of life (2026-12-24)

Deliberate additions the official viewer lacks. Everything that acts on its own is off by default except the taskbar flash.

- [x] **QL1 Quick switcher (Ctrl+K).** Conversations, friends, people nearby, groups and menu commands by a few letters.
  Live: opened a conversation by the resident's private label and cleared its unread count.
- [x] **QL2 Attention.** The taskbar button flashes on an IM, mention or alert text while another program is in front (the
  official viewer flashes only when minimized, `llimprocessing.cpp:1536`); the window title carries the unread count.
- [x] **QL3 Automatic answers** to people who are not friends. Live with a second account: teleport and friendship offers
  declined without a prompt, and one answer sent for two messages, shown by the peer as an automatic reply. Declining
  items and group invitations uses the same path and was not tried live.
- [x] **QL4 Search saved chat.** Live: 478 lines in 12 files; the selected line shows with the chat around it.
- [x] **QL5 Arrival alerts.** Live: entering and leaving chat range each reported once.
- [x] **QL6 Private labels and colours.** Live on the name tag, nearby list, map, chat sender and conversation tab.
- [x] **QL7 Settings file.** Live: saved, changed, loaded. A test found the first version would have written the account
  name and password digest, because the file uses camelCase names; the exclusion now follows the naming policy.
- [x] **QL8 Lasting derender.** Live: both kinds vanish from the view; after a region change only the kept one is listed.
  With a box in Sandbox Island: 8 of the sampled view points hit it, 0 once hidden, 0 after a trip to Dore and back,
  8 again when shown.

### Teleport faults found on the way (2026-12-24)

- [x] **Silent event queue after returning to a far region.** `done: true` on the last poll ended the queue for good: no
  parcel, no later teleport. Never sent now.
- [x] **Stuck teleport.** A refused or unfinished teleport left every later one refused until relog. A move within
  the region that the caller gives up opens the gate before the caller hears of it.
- [x] **Empty region after returning within 50 s.** Everything the object cache accounts for was missing, neighbours
  included. The regions left behind now keep their circuit and objects until their simulator lets go, and the renderer
  takes known objects over again after it cleared its scene. Facts in `docs/protocol-notes.md`.

### Mesh upload (2026-12-24)

- [x] **MU1 Import, levels of detail, physics shape, price.** glTF, COLLADA and OBJ readers, a quadric edge-collapse
  simplifier, convex hulls and a mesh asset writer, all in `LibFopSLop.Client/Models`; the window is File, Upload mesh
  model. Offline: written assets read back through the viewer's own decoder at every level and with every physics kind.
  Live: the region priced all five physics kinds (L$13-16) and, from the window, a 5,312-triangle vase with a texture
  (L$29, land impact 9). The paid step is MU2.
- [x] **MU4 Own files for the levels and the physics shape, textures in the preview.** Parts pair up by name with or
  without `_LOD2`/`_LOD1`/`_LOD0`/`_PHYS`, else by order (`llmodelpreview.cpp:339-441`); `default_physics_shape` fits any
  part; faces follow the full model's materials (`llmodel.cpp:1490`). Differences from the official window: a part without
  a match gets a generated level instead of an error, a turn between the two files counts, and files beside the model with
  those endings are found by themselves. Live in Dore: the region priced all nine physics kinds with own low and lowest
  levels (free `model-quote` check), and from the window a textured vase with four files (L$12, land impact 1.7).
  `ModelLevelFileTests`, `ModelUploadWindowTests`.
- [x] **MU3 Rigged mesh upload.** Skins of glTF and COLLADA files with "Include skin weights", "Include joint positions" and
  "Lock scale if joint position defined". `ModelRig` maps the file's bones to the avatar's; facts and differences from the
  official loaders are in `docs/protocol-notes.md` (Mesh models). Offline: files with twisted bones, a scaled armature, y up,
  another facing and a posed rest are written as assets, read by the viewer's own decoder and bent by its own skinning;
  every corner lands where the file has it (`RiggedModelTests`). Live in Dore: the region priced a figure on 21 bones with
  joint positions (L$17). Never worn on the grid, as both accounts lack the upload right (MU2).

### Teleport strip and arrival faults (2026-12-24)

- [x] **Teleport strip.** While a teleport to another region is under way a small panel over the view shows its stage and
  "Cancel teleport"; the official viewer covers the screen instead (`llviewerdisplay.cpp:315-409`). Late messages after a
  cancel are ignored for 10 s. Live: Dore to Ahern, and a cancel that kept the avatar in Dore. `TeleportStageTests`.
- [x] **Teleport to a point in the current region** from the map, teleport history or "Teleport to…" ended in
  "Use the same-region teleport for this handle". `ToRegionAsync` takes any region now. Live in Dore.
- [x] **Inventory edits failing after a teleport to a neighbour.** The new region had not granted the inventory service yet
  and was never asked again; the outfit check was skipped as well. Facts in `docs/protocol-notes.md`. Live: item moved to
  Trash four seconds after arriving.
- [x] **Disconnected a minute or two after hopping between neighbours.** An announcement of the agent's own region opened a
  second circuit that took over its datagrams, and the main circuit timed out. Before: lost at hop 4 to 6 between Dore and
  Ahern. After: 12 hops, no loss.

### Favourite places, reconnecting, notification area (2026-12-24)

- [x] **QL9 Favourite places.** Live in Dore: added from the menu's action, teleported from the menu and the quick switcher.
- [x] **QL10 Reconnecting.** Live with a simulated loss: by hand, by itself after 5 s, and stopped. Not seen: a real network
  loss, a refusal while the
  grid still has the avatar signed in, and the grid's own words for a refused sign-in, which are now shown.
- [x] **ST1. sitting through the right-click menu misplaces the avatar on objects with a sit target.**
  Reported by the user 2026-12-18. The official placement comes from AvatarSitResponse
  (`process_avatar_sit_response`, `llviewermessage.cpp:4218`): the sit position and rotation relative to the seat.
  The simulator then sends the avatar's ObjectUpdate with ParentID set to the seat and a seat-local position. Our
  library raises `AvatarSitResponseEvent` (`ClientSession.Seating.cs`). Check:
  - that the rendered avatar uses the parent-relative position and rotation, including the seat's rotation and
    linkset-child seats (the root versus the child prim);
  - that the official sit-target offset applies to the pelvis, not the feet: the avatar's height and hover
    adjustments (`LLVOAvatar::getVisualParamWeight`, `mPelvisToFoot`, `LLVOAvatar::sitOnObject`);
  - that the sit animation override is not lost.
  Reproduce on a known sit-target object in Ahern; compare against the official viewer or a peer's view.
  Findings 2026-12-18:
  - The sit flow matches `process_avatar_sit_response` and `near_sit_object`. Autopilot to seat position plus
    rotated sit position, then AgentSit only when the approach ends within 0.5 m (`llagent.cpp:1824`). A blocked
    approach fails in both viewers.
  - The seated root is the rigid parent chain times the seat-local pose, as `LLVOAvatar::sitOnObject` slaves mRoot.
    Pelvis fixup applies only to unseated roots.
  - One divergence fixed: seated hover is now added in the avatar's frame, not world Z (`llvoavatar.cpp:4893-4899`).
  - New diagnostics:
    - `sitOn` reports the seat-local pose, parent, parent world position and rendered root, plus the last
      AvatarSitResponse (the `seating` event);
    - `walkTo`;
    - `/objects` filters `click=Sit` and `near=x,y,z,r` (region-local, so neighbours' objects match too) and
      reports `regionHandle`.
  - Not reproduced: Ahern has no observed Sit-click objects, and sit targets are invisible to the viewer. The test
    stools turned out to be in the southern neighbour, where the sit failed with RegionUnavailable.
  - The user does not remember the object (2026-12-19). Keep this open; it needs a better way to reproduce, for
    example a sit-target test object rezzed in Sandbox Island with a script that sets `llSitTarget`.
  - Earlier next step: get the object the user used. The two other leads were fixed by US1 (2026-12-19, archive): a child
    simulator refuses the sit, so a neighbour-region sit now walks into that region first, and AvatarSitResponse and
    alerts arriving on neighbour circuits now reach the view model.
  - Reproduced the setup in Sandbox Island (2026-12-19) with `--feature gui-peer-sit-targets` (NopBot rezzes, holds 420 s,
    deletes; `gui-peer-sit-targets-cleanup` removes leftovers): seat A unrotated with `llSitTarget(<0,0,0.6>,
    ZERO_ROTATION)`, seat B turned 90 degrees with `<0.4,0,0.6>` and a 90-degree target, seat C a two-prim linkset with
    the target in the 45-degree child. badcoder sat on each through `sitOn` (the menu path). AvatarSitResponse gave
    (0,0,0.95), (0.4,0,0.95) and, for the child, the root with (0,1.5,0.95); the rendered root landed at the seat-rotated
    offset each time (B at y+0.4 facing 180 degrees, C over the child facing 45 degrees) and side captures show the
    avatar sitting on each top surface. The self avatar is placed from `CurrentLocation` (seat world transform times the
    seat-local offset, recomputed each read, so moving seats carry it) and `_selfSeatedRotation` (seat then local
    rotation, per frame). Not reproduced; kept open by the user's decision (2026-12-19). Next: the user's object, or
    a tilted seat (non-Z rotations) and a moving vehicle seat.
  - **Found and fixed 2026-12-24.** Furniture with poses moves its sitter after the sit (`llSetLinkPrimitiveParamsFast` on
    the avatar's link). The grid sends that as a terse update, and `ClientSession.ObserveAvatar` ignored terse updates while
    seated: the avatar took the new rotation and stayed at the sit target's position. Now the seat-relative position follows.
    Fixture seat D (`gui-peer-sit-targets`) moves its sitter by `<1,0,1.5>` and 90 degrees after 8 s: before the fix
    (166,154,27.0), after it (167,154,27.55), seen in captures. Seat E, tilted 30 degrees, was right all along. The user's
    own object was never named, so reopen this if it is still wrong there.
- [x] **Folder dropped or pasted on My Outfits.** It makes an outfit of links and leaves the folder alone
  (`AppearanceClient.CreateOutfitFromFolderAsync`; it moved or copied the folder before). Folders with something that is no
  part of an outfit are refused with the item's name. Live: four items linked, source unchanged; a folder with a notecard
  refused; copy and paste of the folder gave the same outfit.
- [x] **LG1 Sign-in with an authenticator app, new terms, critical messages.** Accounts with multi-factor sign-in could not
  use the viewer at all. Protocol and dialogue tested offline, the windows live through diagnostics. **Not proven against
  the grid**: needs an account with multi-factor sign-in.
- [x] **QL11 Notification area.** Live: minimised window gone from the taskbar, restored as it was. The icon itself was not
  looked at.
- [x] **Items in Lost And Found, Received Items, Favorites and outfits could not be moved, renamed, copied out or rezzed**:
  the client library took only ordinary and asset-type folders. Now it does, with the official rules for what goes in
  (`llinventorybridge.cpp:5848-5912`). A drop on an outfit links, a landmark dropped on Favorites is copied, and nothing is
  dragged out of the current outfit. Live: an item in Lost And Found renamed and back, socks linked into an outfit, a
  landmark copied to Favorites and moved from there to Trash. Not tried live: Received Items.
- [x] **The inventory did not notice an object going on or coming off.** After "Wear" or "Attach To" the row kept offering "Wear"
  until something else refreshed it: the outfit link is written seconds later, in the background. The session now reports it
  (`CurrentOutfitChangedEvent`). Live: "Detach From Yourself" within 10 s; it was still "Wear" after a minute before.
- [x] **Double-click on an object with "Wear (removes attachment at that point)" chosen** always failed ("Replace is only
  supported for clothing"). It now sends a replacing attach. Not seen live.
- [x] **Nearby left out everyone in this region beyond the draw distance.** `HandleCoarseLocations` dropped the current region's
  coarse positions because "the active region already has full avatar updates", which holds only within the draw distance
  (64 m in lite mode). `LLWorld::getAvatars` adds them too. The list, the local map's dots, and arrival alerts for the whole
  region all miss nobody now. Live in Dore: five residents 97 to 180 m away listed, none before. Diagnostics: `/nearby`.
- [x] **Adding people to a conversation** (`LLFloaterIMSession::onAddButtonClicked`, `llpanelpeople.cpp` multi-selection):
  "Add people…" on an instant message (starts a conference with everyone) and on a conference (invites), "New…" over the
  chat list, "Start conversation" and "Offer teleport" for several selected friends. The instant message stays open, where the
  official viewer closes it. One picker (`ResidentPickerWindow`): friends and nearby at once, filtered while typing, everyone
  else by search. Live with NopBot: conference started, both sides read each other, NopBot left, was invited back and got it.
  The grid delivers an invitation with the next line said, so the transcript says so. Starting conferences too often answers
  HTTP 429. Not seen live: the menu for several friends (the test account has one friend).
- [x] **Group invitations for several people, with a role** (`llpanelgroupinvite.cpp`): the button asked for one name and always
  used Everyone. Roles offered follow the assign powers; members are left out; inviting an owner asks first. Live: nine roles
  of Bad Coders offered. No invitation with a role was sent.
- [x] **Preferences pages ran under their scroll bar** on the right; they keep clear of it now. Seen in a picture.

## Round 22: features other viewers have (2026-12-24)

- [x] **QL12 Animation overrider.** Engine with 21 tests, sets per account, import from a notecard and from the folder other
  forks use. Live in Dore and Sandbox Island: stands, a timed change every 8 s, next, walking, ground sit, a sit on a box
  (built-in until "Replace sits" was on), still on after signing in again, everything stopped when turned off. Found live:
  `IsSeated` is also true on the ground; a time set while its state plays was ignored; the own avatar counted as part of the
  seat. Not seen live: a seat that animates the avatar, swimming, and the import from the `#AO` folder (the account has none).
- [x] **QL13 Event reminders**, "Remind me" on an event, `secondlife:///app/event/<number>/details` and `notify`. Live in Dore:
  set, still there after signing in again, cancelled, still gone after another sign-in. The notice was seen with a made-up
  event; its Teleport was not tried.
- [x] **Search never found an event.** It sent the bare word; the grid wants `date|category|text`. It also asked for General
  only, for places and classifieds too. Now by day, with or without a word, in the ratings the account chose. Live: 0 before,
  166 to 178 for "music" after.
- [x] **Content ratings could not be chosen** in the viewer (`maturity_desired_combobox`). Live: General found no event for
  "music", Adult 178; put back to Moderate.
- [x] **QL14 Chat text size**, with Ctrl and the wheel. Live: 14 to 18 and back.
- [x] **QL15 Nearby sounds.** Live in Sandbox Island with a box that loops one sound and triggers another: both listed, the loop
  silenced and heard again in the mixer.
- [x] **QL16 Quick settings:** dropped as a window. The world view already has quality, draw distance, frame rate and sky; the
  missing part was the volume of each kind of sound, now "Levels" in the status bar.

## Round 23: features other viewers have (2026-12-24)

- [x] **QL17 Several saved accounts** (`llpanellogin.cpp` username combo). Seen with two made-up accounts: choosing, forgetting.
  Keeping one after a real sign-in is covered by tests only.
- [x] **QL18 Song title** (`ShowStreamMetadata` in other forks). Live with a public station: title shown beside the buttons, the
  sound decoded on without a break.
- [x] **QL19 Inventory search tab**, in place of the official Recent tab (Worn is our Current Outfit tab). Live: 0.5 to 2 ms per
  search over the whole inventory. Deleted items filled the newest rows (155 of 257), so Trash is left out by default.
- [x] **QL20 Back, `/height`, `/dd`, `/calc`.** Live: Dore to 492 m and back, Dore to Ahern and back.
- [x] **QL21 My land** (`llfloaterlandholdings.cpp`). Live: the test account owns none, so only the empty window was seen.
- [x] **QL22 Saved camera views** (`LLFloaterCameraPresets`). Live: saved, rear view, back to the same eye point.
- [x] **QL23 Quiet group chat.** Live with NopBot in Bad Coders: no conversation while quiet, back with the next line once
  switched on. Rejected: leaving the invitation unanswered; the grid did not ask again, and the group stayed silent.
- [x] **An incoming group chat took the selection** and with it the chat box. Live: Nearby stays selected.
- [x] **Cut-off buttons** in the side bar (Conversation log, Teleport history, Landmark here, Display exceptions): shorter words.

## Round 24 (2026-12-24)

- [x] **QL24 Friends coming online** (`FriendOnlineOffline`, `llcallingcard.cpp:700-787`) were never reported, although the
  official viewer does so by default. Now a line in nearby chat and in the open conversation; Preferences > Chat. Live with
  NopBot signing in and out. The two test accounts were friends for that only.
- [x] **Script dialogs of one object piled up.** The official viewer shows only the newest (`llscriptfloater.cpp:453-477`), and
  so do we now. Checked with made-up dialogs in the live viewer, not with a real script.
- [x] **QL25 Floods.** Live: 100 made-up lines (30 shown, 70 counted), 20 dialogs from 20 objects (5 shown), and 30 real
  instant messages from NopBot (hiding began after 12). Items, teleports, pages and permission questions use the same check
  and were not flooded live.
- [x] **QL26 Filter for friends and groups.** Live: 4 of 26 groups for "source".
- [x] **QL27 Grid status** (`llfloatergridstatus.cpp`), without a browser. Read from the real feed before signing in. The button
  beside a sign-in error was not seen.

## Round 25 (2026-12-24)

- [x] **QL28 Sent lines with Ctrl+Up and Ctrl+Down** (`llchatentry.cpp:132-240`). Live in the main chat box.
- [x] **QL29 Windows remember place and size** (the floaters' `save_rect`). Live: a window closed and opened again, and the main
  window maximised, closed, started again and restored, all to the pixel. A screen that is gone is covered by tests only.
- [x] **QL30 Second Life time** (`llstatusbar.cpp:300-320`).
- [x] **QL31 When a ban or an access entry ends**, in About Land (`llfloaterland.cpp:2500-2590`). Not seen live: it takes land
  with such an entry. Our About Land still only lists the entries; adding and removing them is open (QL34).
- [x] **QL32 Order of Nearby people** (`menu_people_nearby_view.xml`; recent speakers left out). Live.
- [x] **QL33 Moderating text in a group chat** (`LLIMSpeakerMgr::toggleAllowTextChat`, `llfloaterimsession.cpp:1051-1069`), both
  sides, live in Bad Coders with NopBot: the muted one's line never arrived. In one run the muted viewer did not notice the
  first mute. It was not reproduced; the likely cause, a list written late over a newer one, is fixed. Voice moderation is
  not in the menu.

## Round 26 (2026-12-24)

- [x] **QL34 Editing a parcel's rules, access and ban lists** (`LLPanelLandAccess`, `llfloaterbanduration.cpp`; a ban for 1 hour
  to 1 year or always). Live in Dore only the read-only view: the account has no land, so no list was ever sent. Tests cover
  the lists, the rules and the messages.
- [x] **A long access list was cut to its first packet.** They come without a count; the viewer adds them up
  (`llparcel.cpp:662-687`). Now read until none has come for 0.5 s. With editing, the rest would have been deleted.
- [x] **QL35 Recent people** (`llrecentpeople.cpp`). Live with NopBot, by instant message and in Bad Coders.
- [x] **QL36 Nearby people by who spoke last.** Chosen live; the order itself was not seen, nobody spoke.
- [x] **QL37 Copy all / Paste all for position, rotation and size.** Live between two boxes in Sandbox Island.
- [x] **The object window never turned an object that could be resized.** Found by QL37. The grid ignores a rotation in the
  same row as a scale, and Apply sent both, then waited for a confirmation that never came. The rotation now goes by itself in
  all three library paths (`llpanelobject.cpp:1611, 1642`). Live: 30 degrees and a new size in one Apply.

## Round 27 (2026-12-24)

- [x] **QL38 Payments list**, kept between sessions, with totals, a filter and copying as CSV. Live: L$1 to NopBot and an upload
  fee, one line each, both still there after a restart. The first upload was missed: the grid sent a new balance and no
  transaction, hence `BalanceReconciler`. Not seen live: money coming in.
- [x] **QL39 Protected inventory folders.** Live on a test folder: Trash, Cut and Ungroup refused, allowed again afterwards.
- [x] **QL40 Hidden chat.** Live with NopBot in Bad Coders, also for the first line, which comes with the invitation, and with
  made-up object lines. An instant message with the same word was shown. Not tried: conferences.

## Round 28 (2026-12-24)

- [x] **QL41 Region watch** (`SIM_ACCESS_DOWN`, `llcommon/indra_constants.h:165`; `LLSimInfo::isDown`, `llworldmap.h:118`). Live:
  adding Dore and Ahern, an unknown name refused, the check against the map. No region went down meanwhile; the notice was
  seen with a made-up answer (`actOut`).
- [x] **QL42 Snap to grid and Line up** (`LLToolsSnapObjectXY`, `llviewermenu.cpp:5951-5996`; lining up is not in the official
  viewer). Live with three boxes in Sandbox Island: centres, even gaps, side by side and snap, positions read back. Not tried
  live: turned prims (tested offline) and linksets (no test).
- [x] **QL43 Playing animations.** Live: a worn sword's animation with the item's name, the built-in ground sit, and Stop, after
  which the simulator no longer listed the animation. No name came for the worn object in the first run, so worn
  objects are now named by their inventory item.

## Round 29 (2026-12-24)

- [x] **QL44 Own objects in a file** (`BlueprintsClient`, `ObjectBlueprint`). Not in the official viewer; other open viewer forks
  have it. Live in Sandbox Island: a file with a hollow twisted lit box, a sculpt, a flexible prim, a child without physics
  shape and a phantom prim; built, saved, recoloured with a bumpy and a PBR material, built again and saved again. Both files
  were equal. Also live: the window, cancelling after the first part (nothing was left), refusing mesh and another
  resident's object. Not tried: linksets of more than four parts, a build refused by the land, the two file dialogs.
  - The region makes no prim in mid-air (`BypassRaycast` with an airborne point), so each part starts on the ground and moves.
  - It reports only the physics shape type of linked children, no density or friction.
  - Children are written by local id, which is taken to be link order. Only the order of names was compared, not `llGetLinkNumber`.
- [x] **Zooming to an object threw while the World tab was hidden** (`FieldOfViewForAspect` with a view of no width).
- The test peer can no longer send bursts of messages; floods are acted out with the `flood` action.

## Round 30 (2026-12-24)

Live in Sandbox Island and Dore with both smoke accounts, except where noted.

- [x] **QL45 Keep trying a full region.** The strip, its three buttons, the countdown, a real repeat (Sandbox Island to Dore, arrived)
  and another teleport ending the tries were seen after a made-up refusal. A real full region was not: the refusal and the
  repeat are covered by a session test, a second refusal in a row by nothing.
- [x] **QL46 Turn to someone.** The second viewer saw the avatar turn to two different people.
- [x] **QL47 Delete Scripts…** Asks; No keeps the script, Yes removes it (contents read back); another object kept its own.
  Tried with one script in one object, not with a linkset or several selected objects.
- [x] **QL48 Restart everyone's animations.** 43 loops of 8 avatars restarted; no couple was there to look at.
- [x] **QL49 Select only copyable or locked objects.** Filter covered by a unit test; the settings reach the view live.
- [x] The `window` diagnostics action finds menu entries by their text, and prefers a control that is shown.

## Round 31 (2026-12-24)

Live in Sandbox Island with one smoke account.

- [x] **QL50 Search inside scripts and notecards.** 1,763 items took 96 s the first time and 0.6 s the second; 17 scripts with
  `llSay`, 15 unreadable (3 without permission, 12 the grid refused with "unknown source"). The grid hides the asset of a script
  (null id), so texts are remembered by item and forgotten when the editor saves; that forgetting was not tried live.
- [x] **QL51 Find dead landmarks.** 7 of 21, all of one region that is gone. The Trash button was tried on a copy: No kept it, Yes
  moved it and took the row away. A region that is offline, and one without any answer, were not met.
- [x] **QL52 Pinned chats.** A group and a resident opened at sign-in below Nearby, those of another account did not; pinning and
  unpinning moved the row and kept the selection. The menu entry itself was not clicked.
- [x] A region handle request without an answer no longer blocks later requests for the same region.

## Round 32 (2026-12-24)

Live in Sandbox Island with both smoke accounts, except where noted.

- [x] **QL53 A chat in its own window.** Sending and receiving, unread count (counts behind another window, not in front), link
  and name rows, unsent line there and back, `/close`, Keep on top (window style read back), and use while the main window
  was minimised were seen. Not tried: a link question over the chat window, group and conference chats, the emoji picker.
- [x] **QL54 Sit where I last sat.** Again after standing, and after a new sign-in; a deleted seat gives a message. The message
  for a seat in another region was not seen.
- [x] **QL55 Copy a link to this place.** Clipboard read back. Under `@showloc` not tried.
- [x] **QL56 Fewer frames on battery power.** With a pretended battery the cap went to the chosen one and back; not on a real one.
- [x] **QL57 Inventory list in a file.** 3,575 items. The account has a folder that is its own parent; paths end there.
- [x] Library codes such as `InventoryItemNotFound` are put into words when shown.

## Round 33 (2026-12-24)

Found by going through the controls of the official `panel_preferences_*.xml` files. Live in Sandbox Island.

- [x] **QL58 Away while the viewer is in front.** The avatar only went away when another program was in front; the official viewer
  counts idle time (`llappviewer.cpp`). Pretended idle time, the six seconds and coming back were seen; not a real wait.
- [x] **QL59 Name tag contents.** Usernames off was seen. No friend was near, so the friends' colour is only covered by a unit
  test; group titles were not seen changing, because nobody near wore one.
- [x] **QL60 Mouselook and view angle.** 100 pixels at 200% turned 28.6 degrees, inverted as well. The body showed the inside of the
  neck until the eye moved forward as in `llagentcamera.cpp:1570`. The angle was kept over a sign-in. Jump without taking off was
  not tried.
- [x] **QL61 Sounds for messages.** Instant message, object chat and teleport offer were seen in the `audio` events. Group chat,
  conference, item offer and voice call were not tried.
- [x] **QL62 Space on disk.** Measured 668 MB and deleted 738 MB of a throwaway cache in use; the scene stayed. The smaller limit is
  covered by a unit test.

## Round 34 (2026-12-24)

Found by going through the official floaters and the people and chat menus. Live in Sandbox Island with both test accounts.

- [x] **QL63 Mentions while typing.** `llchatmentionhelper.cpp`, `llfloaterchatmentionpicker.cpp`. The second viewer received the
  address and marked the chat as one that mentions it. Seen in an instant message and in the world view's box; not in a group.
- [x] **QL64 Long lines in parts.** 1,504 characters arrived as 1,016 and 487. 6,000 characters were refused and stayed in the box.
- [x] **QL65 Picks were in the wrong place.** "New pick" sent the position in the region as PosGlobal, and Teleport used the global
  position of everybody's picks as one in the region, so it always asked for the corner at 255, 255. After the fix a pick at
  60, 190 led to 60, 190. In Ahern the region chose its own landing point. New: a pick from a place, from here, and moving
  one. Picks made here before have to be moved or made again. All test picks were deleted.
- [x] **QL66 Favourites in the inventory search.** One item and one folder were found; both stars were taken off again.
- [x] **QL67 Voices in a group call.** `llspeakers.cpp:841-960`. One person and everyone, off and on, in Bad Coders with two viewers.
  A neighbouring region's server can no longer mark someone as stopped (`llvoicewebrtc.cpp:3522-3541`, unit test).
  Moderating nearby voice (`SpatialVoiceModerationRequest`) needs a parcel or estate of one's own, so it was left out.

## Round 35 (2026-12-24)

Found by comparing the profile panels and the preference controls (`control_name`) with ours. Live in Sandbox Island.

- [x] **QL68 Classified ads.** `llpanelprofileclassifieds.cpp`. Reading was checked on ads of the live search: window, link and profile
  tab. The editor was followed up to the confirmation and cancelled there. Publishing, editing and deleting an ad cost L$ to try
  and have only a unit test for what is sent; nobody was teleported to an ad's place either.
- [x] **QL69 Pictures of picks.** Editing a pick could not touch its picture, and a new one had none. One was made with a picture from the
  inventory, then edited to have none, then deleted. The read-back now waits for the text and picture, not only the name.
- [x] **QL70 Classified search rows** said "expires 12/31/1969", and details were bare text without a way to go there.
- [x] **QL71 Moving and writing.** `CameraOffsetScale`, `LetterKeysFocusChatBar`, `ArrowKeysAlwaysMove`, `PlayTypingAnim`. With key messages
  posted to the window: "we" landed in the chat box, Up held for 1.5 s then moved the avatar 4.8 m and left the text alone. At
  200% the camera stood 6 m behind instead of 3 m. The typing animation was in the list of playing ones only when switched on.

## Round 36 (2026-12-24)

Found by comparing the build floater, the block list and the gesture floaters with ours. Live in Sandbox Island on own boxes.

- [x] **QL72 Features tab.** `llpanelvolume.cpp`. Projector, flexible softness and force, physics, reflection probe, animated mesh. The
  region's values were read again after selecting another object. "Apply flexible" used to send a force of zero and so removed
  one that was set. Animated mesh was not tried: the test account has no mesh of its own to switch.
- [x] **QL73 Copy and paste of parts.** Light with projector, features, colour and texture. Tried: one face to all six, one to one, six to six,
  features and light to another box. Not tried: a source with normal maps or PBR, and linked parts (unit tests only).
- [x] **QL74 Mute list.** Each channel was switched on NopBot and the grid's flags read back; the last box removed the entry. Two faults:
  muting text also silenced everything else from that resident, and allowing it again had no effect until the next sign-in.
  Stopping particles has a unit test only.
- [x] **QL75 Gestures window and editor.** Made, edited, played from the list and by Shift+F9, stopped, renamed, activated, moved to
  Trash. The local inventory cache kept items that were gone from the grid (opening one gave HTTP 404); it now forgets them
  when their folder is read again, and folders the sign-in list no longer has.
- [x] **Property reads collided.** Opening the object window started two reads of one object and the second failed with
  `ObjectPropertiesRequestInProgress`, so the face values stayed empty. Reads of one object now wait for each other. They are not
  shared, because a running read may answer with values from before an edit.

## Round 37 (2026-12-24)

- [x] **QL76 Find objects.** The objects window searched names only. Ahern: 363 objects named in about 4 s; London City: 5,038 in about 50 s,
  18,725 with parts. Refreshing held the UI for about 40 ms with 19,000 objects, now about 4 ms, as the work runs on another
  thread. Tried: sorting, price range, creator search, CSV, beacon, look at, details. Not tried live: teleport, touch, edit, return,
  delete and buy from the window. A "behind the camera" option was rejected: interest mode `360` brought no further objects.
- [x] **QL77 Links from a web browser** (`llappviewer.cpp:3106`, `installer_template.nsi:530-535`). Tried live: a second start with a link handed
  it to the running viewer in 0.3 s and the place window opened; before the sign-in the place became the start location. The
  Windows registration was only tested below a scratch registry key, not with a real browser click.
- [x] **QL78 Nearby map** (`llnetmap.cpp`): objects, parcel borders, view cone, camera at top, menu, hover text. Seen in Ahern with four regions,
  both orientations. Frame interval while the camera turned: 16.7-17.1 ms average without layers, the same with them, 16.7-17.6 ms with
  the map turning along. A refresh took 3-23 ms, painting on another thread. Hover text and picking a menu entry were not tried live.

## Round 38 (2026-12-24)

- [x] **QL79 360° pictures** (`llfloater360capture.cpp`). Ahern: 4096 wide took 115 ms to render, 0.5 s over `/snapshot`; no seams seen. In the
  window 0.9-1.5 s for 4096 and 3.2 s for 8192. A PNG preview alone took 2.5 s, so previews are JPEG. Three 8192 pictures in a row
  raised the working set from 3.0 to 4.2 GB, back to 2.9 GB 40 s later. The metadata has a unit test; no photo site was tried.
- [x] **QL80 Start places on the sign-in form** (`llpanellogin.cpp:343`). A landmark was made in Dore, the viewer restarted without signing in,
  and the menu put `Dore/128/128/42` in the field. The sign-in itself with a chosen place was not repeated.
- [x] **QL81 Unsaved changes.** Four editors closed without a word. Tried live: Save, Don't Save and Cancel in the gesture editor; Discard and
  Keep editing in the appearance editor; opening the day cycle editor over a changed sky.
- [x] **QL82 Snapshot window.** Changing the size left the old picture, and Save took a new one instead of the one shown. Copy puts the picture on
  the clipboard (read back at 1920 × 1080).

## Round 39 (2026-12-24)

- [x] **QL83 Particle editor.** Sandbox Island: all five templates and a hand-set system (ribbon, additive blend, glow, owner as target,
  wind) came back from the region in 1.5-1.8 s; End particles removed them in about 2 s; a linked part works as well. Not
  tried live: Copy script, the texture and colour pickers, the menu entry itself, attachments.
- [x] **QL84 SOCKS 5 proxy** (`llproxy.cpp`, `llstartup.cpp:3527`). Signed in to Dore and teleported to Ahern through a small local proxy with a user
  name and password: 1,880 datagrams in, 565 out, and login, capabilities, textures and map all through it. With the proxy
  stopped the viewer noticed a lost connection after 107 s, and signing in again named the proxy as the reason. The proxy ran
  on the same computer, so the delay of a distant one was not measured, and music through it was not tried.
- [x] **Preferences, Network.** Nearby regions, bandwidth and the proxy moved out of the long World page.
- [x] **Flaky selection tests.** `WorldViewport.EnsureUiThread` asked `Dispatcher.UIThread`, which belongs to whichever test thread touched it
  first; nine tests failed in two of three full runs. It asks the control's own dispatcher now: eight full runs passed.
- [x] The `window` diagnostics action printed the text of password boxes; it answers `(hidden)` now.

## Round 40 (2026-12-24)

- [x] **QL85 Camera controls window** (`llfloatercamera.cpp`). Each direction held for half a second and clicked once in Sandbox Island; Reset goes
  back to the start. Held with the space bar through the new `hold` of the `window` action, not with a real mouse.
- [x] **QL86 Size of worn HUDs** (`llagentcamera.cpp:854`). A box at Top Left covered 138, 66 and 282 px at 100, 50 and 200 %, in the picture and in
  click tests alike, always from the corner. Two versions were rejected: scaling around the attachment point moved HUDs that hang
  far from it (three icons halfway up the right edge, attached at Bottom Right), and placing each HUD by itself tore those three
  apart. Hover text on a resized HUD was not looked at.
- [x] **QL87 Particle limit.** One snow source: 384 particles as usual, 0 with None, 131 with 256, 960 after going back. The gain in frame time was
  not measured.
- [x] **QL88 Snapshots without avatars.** Ahern, flat and 360 degrees: no avatar, tag or shadow left, and all back in the next picture. Lamp and
  projector shadows were not checked.

## Round 41 (2026-12-24)

- [x] **QL89 Chat translation** (`lltranslate.cpp`, `llviewermessage.cpp:2577`, `llimview.cpp:1809`). Tested live against a made-up Azure server on this
  computer: wrong key, test button, lines translated by themselves, lines already in the language, only links, only digits, server gone.
  **Never tested with a real service**, since there is no account: the requests for Google and DeepL are only checked against the
  source and the public documentation in unit tests. The official Chinese code `zh-CHT` was replaced by `zh-Hans` and `zh-Hant`.
- [x] **QL90 Several copies.** Four copies of a box by 0.5, 0, 0.25 m in Sandbox Island stood where they should. The full-parcel case was not
  provoked.
- [x] **QL91 On this parcel** in Find objects: 327 of 363 objects in Ahern.

## Round 42 (2026-12-24)

- [x] **QL92 Holding back strangers** (`VoiceCallsFriendsOnly`). Two test accounts that are not friends: two messages and the bot notice were held with one
  line in nearby chat, shown on opening the chat, and the next message came through. Calls, conferences and teleport requests use the
  same check but were not tried live.
- [x] **QL93 No land plants.** Fixture with a tree and grass: both gone and back at once. The gain in frame time was not measured.
- Diagnostics: `sendChat` and `say` refuse to speak in public while others are in the region. Checked in Ahern.
- Checked and not missing: friends-only avatars, chat bubbles, name tag options, look-at privacy, typing animation, hover tips, land holdings.

## Round 43 (2026-12-24)

- [x] **QL94 Pay window.** `RequestPayPrice` was in the library, but the viewer never sent it: a price set by a script was not shown. Live with a scripted
  prim of the second account (123, buttons 10/20/300/5000): prices and owner shown, 300 refused at a balance of 247, 10 asked first and was
  cancelled. No money was moved, so the payment itself was not repeated.
- [x] **QL95 Distance of floating text.** None, 8, 20, 50 and 100 m. Captures at 15 m: none at 0, readable at 50.
- [x] **QL96 Sitting while away.** Ground sit with the away animation, up again on return; a seat is kept.
- [x] **QL97 Permission of furniture.** `llGetPermissions` after standing up: 16 with the setting off (twice), 0 with it on.
- Checked and not missing: contact labels, arrival alerts, silenced sounds, saved camera views, payments list, protected folders, region watch.

## Round 44 (2026-12-24)

All live checks in Bad Coders with both test accounts; everything was put back.

- [x] **QL98 Group information.** Charter with two lines saved, read by the second account, and emptied again. Picture, search, rating, enrollment and fee
  use the same message but were not changed.
- [x] **QL99 Roles.** Made, changed (title and ban ability), copied and deleted; the second account read each step but the copy. New and Copy are off
  at 10 roles. The warning and the unsaved-changes question were answered No.
- [x] **QL100 Ban list.** The second account was banned, ejected, unbanned and invited back. Two faults found: the library reported every ban as failed
  (HTTP 201 without LLSD), and Ban did not eject.
- [x] **QL101 Income and payments.** The group has none, so only the empty weeks were seen; the wording of payments is checked in a unit test.
- [x] **QL102 Ejected from a group.** The group left the ejected account's list within 2 s. A forged message changes nothing (`EjectionMessageCountsOnlyWhenTheRosterAgrees`).
- Choosing the own title is coded and was not saved live.
- Four roles named "Smoke ..." in Bad Coders are left over from early runs of our own live checks.

## Round 45 (2026-12-24)

Checked live in Sandbox Island with a scripted prim and both test accounts; all test prims were deleted.

- [x] **QL103 Group of an object.** Set, shared and deeded to Bad Coders; the second account read each step. Faults found: the library waited for the
  group as owner and so reported every deed as failed (the grid sends a null owner); `DeleteAsync` refused group-owned objects; "Created" in the
  properties window was always blank (microseconds read as seconds).
- [x] **QL104 Traffic.** 3,500 shown for the sandbox parcel.
- [x] **QL105 Language for scripts.** `llGetAgentLanguage` gave en, then fr, then nothing when not shared.
- [x] **QL106 View angle and window size.** `llGetCameraFOV` followed 60 and 40 degrees, `llGetCameraAspect` gave the window's 930/853. That the next
  region is told too is a unit test only.
- [x] **QL107 Touch again.** The script counted the second touch. The key itself was not pressed.
- [x] **QL108 Quiet a group for a while.** Quiet for 6 s, then back by itself. No group message was sent for the check.

## Round 46 (2026-12-24)

Checked live in Sandbox Island with one account and a test prim, since deleted. A script in the prim read the values back.

- [x] **QL109 Sums in number fields.** `2*0.5`, `=SX/2` and `pz+0.5` gave size 1 x 0.5 and 0.5 m more height.
- [x] **QL110 Texture tab in official units.** It showed raw packed numbers before (offset -32768 to 32767, rotation likewise, glow 0-255). Offset 0.25,
  rotation 45, half transparent and glow 0.2 read back the same. Repeats per metre 4 gave 4 x 2 on two faces of the 1 x 0.5 x 0.5 prim.
- [x] **QL111 Scripts in another program.** A test program put a broken script in the file (saved, message in the `.log`), then a good one (compiled and
  ran). With no program set, Windows asks what to open `.lsl` files with. Choosing the program with the file picker was not clicked through.
- [x] **QL112 Lists of friends.** Made, renamed (a taken name is refused), shown, and "Online now". The right-click menus were not clicked through.
- [x] **QL113 Notecards: Ctrl+S and Find.** Ctrl+S did nothing in a notecard before. Replace All could have broken the names of embedded items and so
  dropped the items; now it passes them over. Saved with Ctrl+S and read back with both items.
- Checked and not missing: chat on one line per message, a switch for the camera moving while editing (ours never moves).

## Round 47 (2026-12-24)

Checked live in Sandbox Island; the second account took part where people are involved. The test prims and probe items were deleted.

- [x] **QL114 Normal and shine maps.** Before, only pasting a copied face could set them. A script read back map, scale 6 x 1, offset 0.25, rotation 45,
  colour 0.2, glossiness 200 and environment 30; the same on every face; masking with cutoff 120 on a picture with alpha; and nothing after both maps
  were taken off. Planar mapping shows doubled scale.
- [x] **QL115 Lines in a chat.** "New messages" seen above missed lines in nearby chat and in a direct chat. The date line is a unit test only, because
  all history at hand was of the same day.
- [x] **QL116 Dropping items on people and objects.** Two notecards dropped on the second account's chat arrived as offers there; the same two went into a
  prim through the Content tab; a texture went into the normal map field. Nearby chat and the Object tab refuse. The drags came from the diagnostics
  action, not from a mouse. Fault found: giving an item showed "You paid ... L$0."
- [x] **QL117 Undo change of outfit.** All clothes off, then undone: the three pieces were back in the current outfit (18 links). The Missing list and
  several steps are session tests.
- [x] **QL118 Data used.** 2.4 MB in, 278 kB out after a short stay. Not compared with a meter outside the viewer.
- [x] **QL119 Friends told about.** Unit test only: neither test account has a friend who signs in.
- Checked and not missing: undo and redo of object edits (Ctrl+Z, Ctrl+Y), events in search.
- Still missing, found on the way: aligning planar faces, a picture in an abuse report (the library has it; a check would file a real report).

## Round 48 (2026-12-24)

Checked live in Sandbox Island; test prims deleted, the test outfit is in Trash.

- [x] **QL120 Line up faces.** Two linked boxes, one turned by 90 degrees and moved: a texture at 3 x 2 repeats, turned 30 degrees, and a normal map turned
  45 degrees went on over the seam (pictures before and after). Unit tests compare with the official projection at shared points for several turns.
- [x] **QL121 Reload textures.** The first version came back after 21 ms: it had read the downloaded asset from the client's own disk cache. That copy goes
  too now; both files were new after the reload.
- [x] **QL122 Search by maker, id and permissions; saved searches.** 8,931 items to copy, 51 not; 133 names of makers came within a second; 2,017 items by the
  account itself. Saved, changed, used again and deleted.
- [x] **QL123 Inventory in the quick switcher.** A hat shown in its folder, a saved outfit worn. Teleporting by a landmark found this way was not run.
- [x] **QL124 Mark all as read.** With messages from the second account; the action, and the menu entry.
- [x] **Fault: worn marks stayed after Take off from the Avatar menu.** The viewer handled `CurrentOutfitChangedEvent` but never subscribed to it, and
  ordinary edits did not publish it. Both fixed. All other handled events are subscribed. `InventoryObjectsRemovedEvent` was not handled at all and now
  refreshes the inventory like its two relatives; the region did not send one during the check.

## Round 49 (2026-12-24)

Compared with the settings and menus of other open viewer forks. Selection filters for copyable and locked objects were already there.
Checked live in Sandbox Island; the test object is deleted.

- [x] **QL125 Emotes.** The transcript showed "Alex: /me waves". It now reads "Alex waves", also in logs, bubbles and spoken text; whispers lean and
  shouts are bold as in the official viewer. Two emotes sent as instant messages between the test accounts arrived; the look was checked with
  made-up lines (`hearChat`), because other people were in the region. Bubbles were not looked at. Lines in older logs stay as they were saved.
- [x] **QL126 New objects.** A box of 2 x 1 x 0.25 m, metal, blank and phantom: all read back from the region. Physical and temporary were not run.
- [x] **QL127 Distance in name tags.** "4 m" over the second account.
- [x] **QL128 Recent songs.** One title from a public station's stream.
- [x] **QL129 Open the last chats again.** An instant message and a group chat opened at sign-in, that of another account did not; closing one took it off the
  list.

## Round 50 (2026-12-24)

Compared with the official preferences and context menus. Checked live in Sandbox Island; test objects deleted, test outfits in Trash, the original clothes on.

- [x] **QL130 Outfits window.** Saved as new twice, took one off (19 links to 5) and wore it again (all 18 items back), favourite, rename, picture set and
  removed, saved over, shown in the inventory, deleted. "Add" was not run, and saving over was only run without a difference.
- [x] **QL131 The inventory window follows outside changes.** Fault: `InventoryVersion` was counted and never read. A deleted box reached Trash on the grid (214 to
  215 rows), the open window kept 214. After the fix it follows, also when the window was closed meanwhile (219 to 220) and for a renamed and a deleted
  outfit. The library's folder list was the one of the login for the whole session; it is live now. A gift from another person was not run.
- [x] **QL132 Undo and redo of linked parts.** A child moved and stretched in the Object window: Ctrl+Z put it back, Ctrl+Y did it again, the root stayed.
- [x] **QL133 Rename saved outfits.** The library refused type 47. The inventory menu no longer offers Rename for system folders, which the library refuses.
- [x] **QL134 Search age "Since I last signed out".** With a time two days back: 122 items, between "Last day" (96) and "Last week" (178). Signing out writes the time.
- Not done: Restore to Last Position. The official viewer has it commented out (llinventorybridge.cpp:7421) and `RezRestoreToWorld` is deprecated.

## Round 51 (2026-12-24)

Compared with the official pathfinding floaters, mute list and alert handling. Checked live in Sandbox Island; test objects deleted, the content rating back at
Moderate.

- [x] **QL135 Pathfinding window.** It was a text dump. Two test boxes: Walkable with A at 40, and an exclusion volume (asked, then phantom), both read back
  from the region. "Rebuild the map" was not pressed, because it concerns the whole shared region. The list of characters was only seen empty.
- [x] **QL136 Unblocked by itself.** The second account, blocked, was given a notecard: unblocked, and the chat said so. Payments and instant messages only
  against the test grid.
- [x] **QL137 Gestures that did not load** are named together. Only the text has a test; not seen live.
- [x] **QL138 Region alerts, and places refused for their rating.** With the preference at General, London City (Moderate) refused the teleport. "Yes" saved
  Moderate and arrived; "No" changed nothing. Refusals on foot and hidden alerts were made up with `regionAlert`. The adults-only text has only a unit test.
- [x] **Fault: alert parameters of live regions were lost.** They come with the header `<? LLSD/XML ?>`, which the XML reader refused; a teleport refusal was
  read as notation only. Found because the first version of QL138, written from the source alone, did nothing on the grid.
- [x] **Fault: a refused move within the region could fail the next teleport.** Its caller heard of it before the state of the other teleport was read. Found
  by a test that failed once.

## Round 52 (2026-12-24)

Checked live in Sandbox Island; the original clothes are on again. Two uploads were paid, L$10 each; `LFS crawl test` and `lfs-odd` stay in the test inventory.

- [x] **QL139 Animation files.** Three real `.bvh` files opened, two unusable ones were refused with the reason. A front crawl played on the own avatar, looped,
  with settings changed meanwhile. Uploaded with priority 3 and loop, then played from the grid: 19 joints, 1.4 s, priority 3, loop. "Save a copy" was not run,
  and no second person looked on during a try.
- [x] **QL140 Faces of the system head.** Teeth and tongue seen on the own avatar with the mesh body off; smile, surprise and tongue arrived from the second
  account in order, whose mesh head shows nothing. A unit test moves the head with each of the 19.
- [x] **QL141 Pictures in "Upload asset".** A PNG of 300 x 200 went up as 256 x 128. JPEG, BMP and TGA were not run in this window.
- [x] **Fault: animation uploads never worked.** The asset type was `animation` instead of `animatn`, in all upload windows. The library also threw the grid's
  reason away; it is shown now.
- [x] **Fault: the own system body did not follow a change of clothes until the next sign-in.** The composed skin keeps its id and size, and the renderer compared
  only sizes. An alpha taken off left the body invisible, one put on left it visible. `WorldTextureAsset.Revision` now tells them apart; both ways seen live.

## Round 53 (2026-12-24)

Checked live in Sandbox Island. L$20 was paid for two textures; `lfstest (Brick)` and `lfstest (Dark brick)` stay in the Materials folder, the test box is deleted.

- [x] **QL142 Materials from a file.** A `.glb` with three materials, two of them sharing a picture: priced and paid as two textures, three items made. Read back
  from the grid on a box, with the right textures and values, and seen on it (at night). Not run: a `.gltf` with pictures beside it (unit test only), normal and glow
  pictures, an upload that fails half way.
- [x] **QL143 Mute list to and from a file.** Two entries added from a file, one of them with a bar in its name; the own name in the file was refused. Both were
  still there after a new sign-in, then removed. The system's file dialogs were passed over with `muteFile`.
- [x] **QL144 More inventory windows.** An item moved from one window to a folder in the other; both showed it. With the first window closed, the second took its
  place. The move was made with `inventoryWindows`; a real drag with the mouse between two windows was not run.
- [x] **QL145 Fixed port.** The first viewer used the port that was set, a second one with the same setting took 13000 and said so.
- [x] **Fault: muted names with a bar in them were cut short** when the list came from the server, so such an object was not muted after a new sign-in.
- [x] **Fault: legacy materials could be lost at a region crossing** when the request fell between the start of the crossing and the end of the old region. Found by
  a test that failed now and then; it is asked again now.

## Round 54 (2026-12-24)

Checked live in Sandbox Island, Dore and Ahern. Nothing was paid; the test box is deleted.

- [x] **QL146 Age of accounts.** Real ages shown for four people. A made-up date for the second account gave the line in chat, once. No really new account
  was met, and nobody whose profile hides the age.
- [x] **QL147 Camera while editing.** From behind the avatar to a box 5 m away and back on closing. The appearance camera moved as before, and stayed with the
  switch off. A camera the user had placed first, HUDs and RLV camera locks were not tried live.
- [x] **QL148 Simulator version.** Sandbox Island to Dore, same version: silent. Dore to Ahern, a release candidate: said so.
- [x] **QL149 Dropped files.** One picture, two pictures, a `.glb` both ways, an `.obj` and an unusable file, each to the right window or refused. Sent through the
  toolkit's drag device with `dropFiles`; a real drag from the file manager, a folder, an animation and saved objects were not run.
- Looked for and found present: lists of friends, following a person, earlier lines with Ctrl+Up, saving group members.

## Round 55 (2026-12-24)

- [x] **QL150 Sounds from `.wav`.** A Vorbis encoder of our own. Checked offline with the official viewer's libvorbis as decoder: 21 made and system sounds, no
  gaps, right lengths. Compared with libvorbis at the official quality (0.05), noise is lower or equal in most bands of the five sounds measured by band.
  Sizes: speech of 6.2 s 30 KB (33), a ring tone of 12.8 s 90 KB (70), pure tones about half. About 0.1 s of work for 13 s of sound.
  - What mattered: more precision at low frequencies, where close tones look like noise (chord 13 to 22 dB, speech 9 to 12); a cautious threshold of hearing
    (speech 12 to 17 dB); short blocks where a loud part stops, not only where it starts (4.8 times too loud after it, then 2.0 to 2.5); 4 dB more precision in
    short blocks (then 1.5 to 1.8; libvorbis 1.8 to 2.2).
  - Live: a chord of 2 s, 48 kHz stereo, uploaded for L$10; the second account got it from the grid and played it (2.0 s, mono, 44.1 kHz). That was before the last
    change (precision of short blocks), which leaves the format as it was. Too long and wrong files were refused with the reason. A paid bulk upload of sounds and
    playing one in the world were not run.
- [x] **Fault: some sounds played up to 10 ms too long**, which leaves a gap in looped ones: the decoder package does not always cut the last block (39 of 400
  files made with libvorbis, 56 of 400 of ours; libvorbis itself reads all of them right). `AudioClip` cuts to the length in the last Ogg page.
- [x] **Fault: a second file chosen in "Upload asset" kept the name of the first** and would have been uploaded under it.

## Round 56 (2026-12-24)

- [x] **QL151 Paste into "Upload asset".** Live: an empty clipboard, a picture and a copied sound file; the temporary folder was gone after closing. Pasting from a
  browser or a paint program was not run.
- [x] **QL152 Materials in bulk upload.** Live, L$20: a folder with a `.glb` (two materials, one shared texture, paid once) and a sound in a subfolder that was taken
  away before the upload. It failed with its reason, and "Try the failed ones again" uploaded only that one into the folder already made. Not run: loose `.glb`
  files without a folder, a material that fails after its textures were paid for.
- [x] **QL153 Names between sessions.** Live: names heard in one session were known right after the next sign-in, by sign-out and by closing the window.
- [x] **Fault: one resident without a name cost all others theirs**, for instance in the friend list: the whole request failed after 20 s. Those that answer are used now.
- [x] **Fault: a changed display name was not taken into the client's cache**, so the old one came back until it ran out.
- [x] **Fault: textures of a material were paid for even where the region cannot store materials.** It is checked first now. Not met live.
- Looked at and left as it is: `LocalImageDecoder.Scale` keeps the colours under alpha 0 (now with a test).

## Round 57 (2026-12-24)

- [x] **Fault: accepted items went to the top of the inventory**, also those the grid had already put in the folder of their type. They go to that folder now
  (`InventoryClient.FindFolderForType`; `llimprocessing.cpp:776,941`). Live: a notecard and a texture from NopBot, a script from NopBot's object.
- [x] **QL154 "Accept and open", and accepting without asking.** Live: the notecard and the script opened, the texture was taken without a question.
  Not run live: a group notice's attachment, a folder from an object, landmarks, sounds and animations, the button in the notification list.
- [x] **QL155 Detail of selected meshes.** Live in Ahern, one mesh: 3164 (high), 3164, 1639, 745 (lowest) triangles, and back by distance once deselected.
  Left: prims and sculpts, whose detail is chosen when the static cells are built.
- [x] **Diagnostics: `window` `click` ran a menu item's command twice** (two Preferences windows). The click event runs it already.
- Checked and not gaps: undo and redo while building (Ctrl+Z, Ctrl+Y), the official main menu apart from what is left out on purpose.

## Round 58 (2026-12-24)

Compared `llimprocessing.cpp` with our message handling, and sent every kind of message to a signed-out account.

- [x] **QL156 Messages from while signed out, blocking, Do Not Disturb.**
  - **Fault: group invitations and friendship offers received while signed out were lost.** The grid sends them without the ids we required. Live: both
    arrived, were accepted in their windows, and the group membership and the friendship were there on both sides. The friendship was removed again.
  - **Fault: an invitation that came in during the sign-in lost its window and its place in the notification list**, which was cleared after it (seen once, in
    the chat log's order). Such messages wait now. That order did not come up again in five more sign-ins, so the waiting itself was not seen live.
  - An invitation kept from an earlier session can be answered; the client had forgotten it. Not run live.
  - Do Not Disturb declines voice calls. Live, with the line in the chat and the answer to the caller, who keeps hearing it ring until it times out.
  - Do Not Disturb drops what other people's objects write, and automatic answers of blocked people are hidden. Unit tests only.
- [x] **QL157 Item with a group notice.** Live: chosen, dragged, removed and sent; the notice reached the other account while signed out. Taking the item out of
  the received notice was not run.
- [x] **QL158 Search in the item picker.** Live.
- Looked for and found present: groups of people, a branch for every kind of instant message, offer windows that close when answered in the notification list.

## Round 59 (2026-12-24)

- [x] **QL159 Save an inventory folder on this computer.** Live: 1602 of 1615 scripts in 104 s, 31 notecards, 13 textures, landmarks, a sound and an animation of
  one's own, subfolders, stopping half-way. 12 scripts are gone from the grid's database and 1 may not be read; all 13 are in the list. Not run: the folder
  picker itself, an RLV lock, a whole inventory at once.
- [x] **QL160 Home before a region restarts, and back.** Live with an announced restart made up by the diagnostics: left 60 s before, came back 92 s after the
  time of the restart; "Stay here", "Go home now", and a home in the same region. Leaving home meanwhile (to Dore) called it off. Not run: a real restart.
- [x] **QL161 Buy window.** Live up to the Buy button, with an object of the second account for its contents (L$5) and for itself at more than the balance.
  Nothing was bought.
- [x] **QL162 A group notice that is not sent** is asked about before the window closes. Live.
- [x] **QL163 Time signed in**, in the tip of the clock. Live.
- [x] **Fault: "Copy SLurl" of a landmark whose region is gone** gave an address with "grid 821, 1154" as the region. It says now that the map does not show it.
- [x] **Fault: an item missing from the grid's database** gave an internal code as the reason.
- Looked for and found present: reading chat aloud (self-voicing).

## Round 60 (2026-12-24)

- [x] **QL164 Translate what I wrote.** Live against a made-up Azure server on this computer: "/me" and a link kept, put back, a command left alone, a refused
  key. Nothing was sent. **Never tested with a real service.** Words around a link or mention are translated on their own, so their order may be odd.
- [x] **QL165 Distance between two selected objects.** Live: boxes 3 and 4 m apart gave 5 m. Across a region border only in a unit test.
- Looked at and rejected: InterestList mode 360 while a 360° picture is taken (`llfloater360capture.cpp:71`). It brought no further objects in Ahern or
  London City (`docs/protocol-notes.md`, InterestList).
- Looked for and found present: 360° pictures, SOCKS proxy, fixed port, all controls of the official Preferences pages (round 33).

## Round 61 (2026-12-25)

- [x] **QL166 Unsent messages** for the next session. Live: nearby and an instant message were back after a restart with the saved settings; an emptied box
  removed its text. A crash was not provoked; the text is in the file two seconds after typing.
- [x] **QL167 Hold still.** Live: started, ended, ended by stopping all animations, and kept while the appearance editor was open and closed.
- [x] **QL168 Friends in a file.** Live with the one friend of the account.
- [x] **QL169 Translate what I wrote in the chat bar of the world view.** Live against the made-up server; nothing was sent.
- [x] **Fault: after the appearance editor closed, `ANIM_AGENT_CUSTOMIZE_DONE` was signalled until something stopped it.** The viewer has to tell the region
  when an animation that does not loop has ended (`llagent.cpp:2675`). Live: gone after 2 s.

## Round 62 (2026-12-25)

- [x] **QL170 Warnings before deleting or taking objects** (`llselectmgr.cpp:4155`, `llviewermenu.cpp:5376`). Live with an own locked object: named in both
  questions, "No" kept it, "Yes" deleted it. Objects that cannot be copied or belong to somebody else, and several at once: unit tests only.
- [x] **QL171 Links to what goes to Trash.** Live with a linked sound. The links of a folder that was never read are not known, and what is inside a folder
  is not looked at. The official viewer has the question, but skips it with inventory linking on (`llinventorybridge.cpp:2237`).
- [x] **Fault: own animations that do not loop never ended for the region**, so others and scripts saw them as playing, and a gesture that waits for one waited
  30 s. Live: hello ended after 1.6 s (still signalled after 20 s before), a smile, `dance1` and the end of the appearance editor too; a looping one went on.
  The animation overrider does not start one again that ran out (unit test only). A gesture with a waiting step was not run live.
- [x] **Fault: the Locked box of the object editor never worked.** The library refused every change of the owner row. The box was also disabled on a locked
  object, so nobody could have unlocked it, and showed the old state after a change. Live: locked, unlocked and locked again.
- [x] **Fault: "Delete ?"** when the object's name had not arrived yet.
- Looked at and left out: graying out "Create landmark" where one exists already (`llviewermenu.cpp:8730`); it needs every landmark's asset.

## Round 63 (2026-12-25)

The object editor was gone through control by control on boxes in Sandbox Island.

- [x] **QL172 Contents window of an object** can change the contents (it only listed them). Live: new script, new notecard, rename, properties, filter, copy one,
  copy all into a folder, add from inventory, open and save a notecard, open a script, delete with "No" and "Yes". Not run live: an item that
  cannot be copied (move question), playing a sound, opening a texture, the Lua button.
- [x] **Fault: PBR changes on an object were never shown when its message had a double-sided setting.** The region writes `0`, the reader took only
  `true`/`false`, and the whole message was lost. Live: every field of the PBR tab came back.
- [x] **Fault: a face without a PBR material could not be given one** (Assign was disabled). With it: Blank, Remove, Every face, and fields that are read again
  after "Clear override".
- [x] **Fault: PBR changes on objects with a local id above 2^31 were ignored.** Unit test only.
- [x] **Fault: the number of parts stayed after an unlink.** Live, also after signing in again.
- [x] **Fault: Search in the inventory did not find what had just arrived** in a folder the window had not opened. Live with items taken out of a box.
- [x] **Fault: the item picker offered items from folders inside the Trash.** Live.
- [x] **Fault: a notecard in an object that was never saved could not be opened.** Live.
- Passed without a change: move, rotate, size, physical, temporary, phantom, name, description, click action, material, shape, light, projector, physics,
  reflection probe, flexible, colour, transparency, glow, shine, bump, fullbright, mapping, repeats, normal and shine maps, media, copies, line up, link,
  copy and paste, snap.

## Round 64 (2026-12-25)

Gestures, animation overrider, outfits, block list, default permissions and item properties were gone through control by control.

- [x] **QL173 Give to…** with a picker, for several items, folders and people, and for items that cannot be copied. Live between both accounts: two
  items at once, a no-copy item with its warning, accept and decline. Several people at once and folders with no-copy items: unit tests only.
- [x] **Fault: a name that fitted nobody was taken for the first person the search found.** `/im` sent the message there at once. Live: "nopbo" finds nobody.
- [x] **Fault: an item accepted from another resident did not show in the inventory** or its Search until the folder was read again. Live.
- [x] **Fault: "Could not save item properties" at the first change of the next owner's rights**, although it was saved. Live.
- [x] **Fault: an item that was purged or moved stayed in Search** under its old folder while the window had not opened that folder (often Trash): the
  cache dropped it from the item index but not from the folder's own list (`InventoryCacheService.ForgetItem`, `RememberItemInFolder`). Unit test failed
  before the fix; live, 12 purges with Trash unopened were gone from Search within about 2 s of the last one. Folder reads after outside changes also run
  one after another now, as a precaution: overlapping reads were suspected first, but never shown to be a cause.
- [x] **Fault: the block list got the shown name of a resident** instead of the account's.
- [x] **Gestures:** a step that is not complete is named and selected when saving fails; text with a line break could not be saved; the carriage return
  that old viewers left in animation names is dropped (`llmultigesture.cpp:270`). Live.
- [x] **Opening an item twice** gave two editors that saved over each other. Live with a gesture and a notecard.
- Passed without a change: new, rename, activate and delete a gesture; animation sets with their order and options; save, rename, favourite and delete an
  outfit; block and unblock by name.

## Round 65 (2026-12-25)

The gift paths left open in round 64, then profile, search, map and snapshot windows control by control.

- Gifts, live between both accounts: a folder (accepted), a folder with an item that cannot be copied (named in the question, gone from the giver, the rest
  stays), drops on a nearby row and on an open chat, "Add friend" with the picker (offer sent and declined). With an item that cannot be copied only one
  person can be picked, so a gift of it to several people does not come up.
- [x] **QL174 Inventory Search** lists folders by name, reads folders that arrived during the session and follows changes. Before, the contents of a folder
  that was given could not be found until it was opened, and deleted items stayed listed. Live.
- [x] **QL175 More than 100 results** in the directory search; the 101st row was shown as a result. Live in every category.
- [x] **QL176 People in a region** in the map's region list. It said "No agents" for every region. Live: London City 65.
- [x] **Fault: People search called everybody offline.** Live with an account that was signed in.
- [x] **Fault: the snapshot window waited 20 s and gave up** when the World tab was not open. It opens the tab now. Live. The first picture right after that
  can show the sky only, since the world is still being built; Refresh preview takes another.
- [x] **Fault: deleting a pick showed "Deleting…" for 20 s.** It goes at once and comes back if the grid still has it. Live (the way back: not seen).
- [x] **Fault: each "My profile" or name click opened another window** of the same person. Live.
- Passed without a change: new and edited picks. Only opened and read, not operated: attachments, chat log, saved chat search, region watch, region
  details, beacons, display name, About Land without rights. Not tried: moving a pick.

## Round 66 (2026-12-25)

Chat logs, attachments, payments and group windows were gone through control by control; then the library's calls were compared with what the windows use.

- [x] **QL177 Objects on land** (About Land): counts, owners, return time, Show and Return. Live without rights: the counts and "180 minutes" on a sandbox
  that says it cleans every 3 hours. With rights: not tried, see LO1 in the active list.
- [x] **QL178 Order of clothing layers.** Live with three alpha layers: moved, read back from the grid, moved back.
- [x] **QL179 About** with support details and the page about the simulator version. It still said the viewer had no 3D view. Live.
- [x] **QL180 Land of a group** with teleport and map. Live: 74 parcels of one group; the teleport button was not used.
- [x] **QL181 Transcripts over several days**, with day headings. Live over three days.
- [x] **Fault: chat with one person went to several files**, by whichever name was shown at the time. Live.
- [x] **Fault: the attachments filter did not find own attachments** whose names were looked up. Live.
- [x] **Fault: a payment reported again after sign-in became an invented fee** in the money log. Unit test only.
- [x] **Fault: the group window showed an old title and other member and role counts** than its own lists; a member on two pages of the roster was listed
  twice. Titles and member counts live, the rest by unit test.
- [x] **Fault: a worn item lost its selection** whenever the outfit list was read again or filtered. Live.
- Passed without a change: beacons, teleport history, payments list, my land, camera controls, find objects, my environments, region watch.

## Round 67 (2026-12-25)

The windows that no round had opened before were gone through, and the editors compared with the official ones.

- [x] **Fault: saving a script in an object always sent "no experience"**, which should take away the one it had (not observed). The editor reads and keeps it now. Live: a script
  without one, before and after a save. With one: see XP2 in the active list.
- [x] **QL182 Use experience** in the script editor. The switch is off with a reason for an account without experiences. Live.
- [x] **QL183 Land type and rating** in About Land, General. Live.
- [x] **QL184 Colour swatches and texture pickers** in personal lighting and the sky, water and day cycle editors, which had three sliders for each colour
  and ids typed by hand. Live: a picked, a cancelled and an accepted colour, the texture picker opening, a refused id.
- [x] **QL185 Cloud and water image** in personal lighting. Live: the water image set.
- [x] **QL186 Keyboard shortcuts** with headings and a search. The list had left out walking, the camera and most of building. Live.
- [x] **QL187 Kept messages.** Live: kept, found, copied, there after a restart, removed.
- [x] **Fault: scroll bars lay over the ends of lines** in scrolling pages and long texts, such as the numbers in personal lighting. One style for all. Live in
  personal lighting, preferences and the shortcut list.
- [x] **Fault: the particle editor kept showing a colour or id it had not taken.** It goes back to the one in use and says so. Unit test; leaving the box
  was not tried live.
- [x] The texture buttons of the appearance editor tell a screen reader which texture they are for.
- Passed without a change: particle editor (all six templates, saving into an object, read back from the region), day cycle and fixed sky editors. Only opened
  and read: recent people, nearby sounds, payments, teleport history, hidden objects, playing animations, camera controls, grid options, default
  permissions, new objects, grid status, debug settings, RLV, quick switcher, display name, window size, script debug, recent songs, beacons, my land,
  lag meter, auto-replace, experiences, bumps, exceptions, script info, emoji.

## Round 68 (2026-12-25)

More windows operated, with two boxes in Sandbox Island (deleted afterwards).

- [x] **Fault: a screen reader read the rows of more than 20 lists as program text** (type names, or every field with its ids), among them script errors, the contents of an
  object, buying, attachment points and settings. Every row has a text now, and a test looks through all lists. Live for the lists that had rows.
- [x] **QL188 Exact numbers** beside the sliders of personal lighting and the sky, water and day cycle editors. Live in personal lighting: Enter, Escape,
  out of range, no number, leaving the box.
- [x] **QL189 Room on the land** in the edit window, after the land impact. Live.
- [x] **QL190 Dragging out of an object** into an inventory folder. Live, also with the real mouse; outfits, Favorites and Landmarks refuse a notecard. Several
  items at once and a no-copy item were not tried.
- [x] **QL191 Copies on a surface.** Live: on the ground, on top of and beside a box, turned like a tilted box, and a point where nothing is. "Rotate Copy"
  gives the copy the rotation of the object it is put on, not that of the surface.
- [x] **Fault: auto-replace lost the entry being typed** with Enter or Save, which closed the window. Live.
- [x] **Fault: bulk permissions cut off the line with the result.** Live.
- [x] **Fault: object details cut off the creation date.** It and the teleport history use the computer's date format now, as other windows do. Live. The
  events of experiences too, not seen live.
- [x] Local textures says what to do while the list is empty. Live.
- Passed without a change: object weights, pay (nothing paid), statistics, script queue, link rules, attach to a point, change thumbnail, item properties,
  replace links (the last four opened and read only).

## Round 69 (2026-12-25)

- [x] **QL192 Color of a list of friends.** Live: name tag, nearby map, Nearby and the friends list. The menu entry itself was not clicked, the color was set through
  diagnostics; the world map and chat were not looked at.
- [x] **QL193 Tidy up** in the inventory search. Live: copies among 3,659 items in about 10 ms, two of them thrown away together; a link to something in Trash. A
  link without any original could not be made, since the grid takes links away with their original; an unknown item answers 404, which is what counts as gone.
- [x] **QL194 Size of notecards and scripts.** Live with notecards of 60,000, 65,536 (read back) and 70,000 bytes; scripts by unit test only.
- [x] **Fault: a link to a folder could not be deleted**, since it was removed as a link to an item. Live.
- [x] **Fault: deleting a link promised that it stays in Trash.** The grid removes links at once; the question says so. Live.
- [x] **Fault: "Paste as link" of a notecard that was never saved failed without a reason.** The grid refuses it (400); the message says why. The refusal was seen
  live, the new message was not.

## Round 70 (2026-12-25)

- [x] **QL195 Script preprocessor.** Live: an included inventory script, macros, `switch` and list brackets in a script in a box that then said the right values; the source
  came back as written; a compiler error and a preprocessor error on the right line; a changed library through the recompile queue; a broken library left the script
  running. Includes from a notecard and from the folder were not tried live.
- [x] **QL196 Pose an avatar.** Live: arms out, hands on the hips, sitting, a joint on both sides, a pose kept and deleted, NopBot with the arms up, letting go.
- [x] **QL197 Facing a direction.** Live: `/face 135` read back as (0.707, -0.707).
- [x] **QL198 Dice.** Live in a message to NopBot, who got the emote.
- [x] **QL199 Lines for pictures.** Live in the window: thirds and square.
- [x] **Fault: scripts in objects had no colors, completion or Insert list**, since loading ended before the keywords were asked for. Live.

## Round 71 (2026-12-25)

- [x] **QL200 Try a model.** Live: an OBJ of three shapes on a box, whole and in parts, with both sizes; saved taller (followed), damaged (the shape stayed, the window
  said why), mended; a rigged glTF on a worn item bent with the arms; both taken off again. The file picker and the object menu entry were not clicked.
- [x] **QL201 People in the world view.** Live: "Only friends" hid NopBot with the name tag, "Everybody" brought both back. "Nobody but me" by unit test only.
- [x] **QL202 Typing in the name tag.** Live, appearing and going.
- [x] **QL203 `/map`, `/offer`, `/key`.** Live; NopBot got the offer. `/map` with a friend's name was not tried.

## Round 72 (2026-12-25)

- [x] **QL204 Camera path.** Live: three views, played once and looped, Escape with the window hidden, kept and deleted. The third-person smoothing first put the camera
  2 m beside the path; it is off on a path. By unit test only: the shorter turn, equal places, the free camera kept afterwards. Not tried: a region crossing, "Look from there".
- [x] **QL205 Teleport offers accepted for a list.** Live with NopBot on a test list, set by `rosterFilter along`; the menu entry was not clicked.
- [x] **QL206 Closing brackets.** Live in an instant message to NopBot.
- [x] **QL207 Music fade.** Live: 0 to 0.3 in half a second, and down and up with mute.
- Not a gap: flying on after a teleport comes from the simulator's teleport flags (`ClientSession.Movement.cs`, llviewermessage.cpp:3110); seconds in chat times exist.

## Round 73 (2026-12-25)

- [x] **QL208 Film the world view.** Live, each file decoded again: 24 s along a camera path (718 pictures, none left out, 33 ms apart), name tags in and out, 480 lines at 60,
  a sound of the interface, the world tab left for 3 s, the viewer closed while filming. First version hung: with the view hidden only sound came, the sink writer held it
  back, and the one thread that writes both waited for ever. It repeats the last picture now, and a watchdog gives an encoder up after 15 s. Microsoft's software encoder
  costs 2.8 s of processor time for 20 s at 930 x 852; Intel's hardware one 3.9 s, so it is not used. Not tried: a full disk, another graphics card, long films, the
  folder picker, resizing the window meanwhile.

## Round 74 (2026-12-25)

- [x] **QL209 Parts of an object** with link numbers, renaming and editing several. Live: three prims selected C, A, B and linked gave B, A, C as 1, 2, 3; renamed to
  Leaf 01 to 03 and two of them to Petal 1 and 2; a name of 80 characters was refused; "Edit part" opened the third part; list copied.
- [x] **QL210 Copies in a ring.** Live: seven copies, 0.9 m on and 0.2 m up, 45 degrees each: positions and turns read back as a spiral; an object of three parts turned by 90.
- [x] **QL211 Replace a texture in the whole object.** Live: 30 faces of 5 parts.
- [x] **Linking made an arbitrary object the root.** The selection was handed over sorted by id. It keeps its order now, the last one first.
- [x] **Link order was taken from local ids**, which is wrong for objects linked since they were rezzed: "Select next part" and object files used it. The live feature
  `link-order` compares the library with a script for linked, joined, unlinked, duplicated and rezzed objects. Not measured: unlinking the root, what another resident links.
- [x] **"3 gestures you made active could not be loaded"** at every sign-in: the login reply named them by their links. They load now, 24 instead of 21.

## Round 75 (2026-12-25)

- [x] **QL212 Reopen a closed chat.** Live from the menu: an instant message (87 lines back) and a group chat (its session and participants too). The key Ctrl+Shift+T was
  not pressed live: the diagnostics cannot send a window-wide shortcut.
- [x] **QL213 Moderators marked in group chat.** Live with made-up lines on one computer; the grid's list named badcoder as moderator of the test group.
- [x] **QL214 Moving and scripted objects on the Nearby map.** Live: a physical box of ours, and the scripted buildings of Sandbox Island. A choice made while the map
  was being painted showed only at the next round; it is painted again at once now, not timed live.
- [x] **QL215 Time-lapse film.** Live: 21 pictures in 20.6 s at one a second, 0.7 s of film, none left out. By unit test: ten minutes at one every five seconds. Not tried: hours.
- [x] **Link order after unlinking the root**, left open in round 74: measured with `link-order`, the library agrees with the script. What another resident links is still not measured.

## Round 76 (2026-12-25)

- [x] **QL216 Notes**, also about places. Live: written, found, deleted, `/note`; told once after signing in and once after a teleport from Dore with the note's own button.
- [x] **QL217 Sign out when away.** Live with a pretended time: a regular logout, the notice, and signing in again from it.
- [x] **QL218 Do Not Disturb by the clock.** Live with a pretended 22:05, and off again at the real time a second later. By unit test: changes by hand, midnight.
- [x] **QL219 Script count.** Live: a made-up 9,000, then the simulator's real 476. No real jump was seen.
- [x] **Away survived the session.** After reconnecting, the viewer still called itself away though the new session was not, until the next key or click.

## Round 77 (2026-12-25)

- [x] **QL220 Picture viewer.** Live: own, library and transparent textures; zoom keeps the middle, 16:9, saved as a 512 x 512 PNG, copied. The wheel, dragging and keys share that code
  but were not tried by hand, nor was a texture without full permissions. The picture had no name for screen readers when its description was empty.
- [x] **QL221 Recent searches.** Live: listed newest first and once, searched again from the menu, emptied.
- [x] **QL222 Keeping the computer awake.** Live: Windows accepted it, and it ended with the session. No night was waited for.
- [x] **QL223 Own beginning for new scripts.** Live: an inventory script had the text with name and date; one in an object ran at once, its floating text seen by the other account;
  the usual text came back afterwards. Lua was not tried.

## Round 78 (2026-12-25)

- [x] **QL224 Category, ratings and order in the directory search.** Live for places, events, ads and groups: categories from the grid, no rating at all is refused, least and most
  first, more pages. The account may not see Adult, so that box was not seen. Land for sale stays out: the grid does not answer `DirLandQuery`.
- [x] **QL225 Menus and Enter in the search results.** Live: every kind's menu, the place window from Enter and from Details, a place on the map, a copied link.
- [x] **QL226 Quote.** Live in the main window with a made-up group line; the chat windows share the code and were not tried.
- [x] **QL227 Menu entries for what was only on the World tab**, and World, Environment. Live: all six windows, the five times by menu and shortcut.
- [x] **The time of day ignored `@setenv=n`.** The box in the world view changed the sky although a script had locked it. Live: refused while locked, free afterwards.
- [x] **A long description of a place** took the room of its picture; it scrolls now.
- Tried without a fault: the experiences window with its search, the inventory folder window, the inventory settings.

## Round 79 (2026-12-25)

- [x] **QL228 Heavy objects.** Live in Sandbox Island: 256 objects measured in 25 ms (off the UI thread). Hiding the first three took the loaded textures from 274 to 226 MB
  about two minutes later, showing them again brought them back.
- [x] **Hidden objects still asked for textures and meshes.** They were left out of the drawing only, so their textures were loaded and kept in step with the distance. The demand
  scan skips them now.
- [x] **QL229 See-through chat windows.** Live: a capture of the screen shows the main window through the chat window, text at full strength; solid while in use. Two layers of
  background showed only a quarter through at "half", so the inner one goes; that last change was built but not captured again.
- [x] **QL230 Favourites to wear.** Live: a tail (attachment) and an undershirt (clothing) starred, worn and taken off from the menu. A body part was not tried.
- Checked from round 78: Quote in a chat window works; the reminder entry of an event shows only while the event has not begun.

## Round 80 (2026-12-25)

- [x] **QL231 New chat lines over the world view.** The world view showed nothing of what was said. Live in Sandbox Island (capture of the screen): an instant message and an
  object's line at the lower left, gone after 23 s, nothing new during Do Not Disturb.
- [x] **QL232 Answer from the world view (Alt+R).** Live between the two test accounts: the answer arrived, the unread count went; a half-written nearby line and a half-written
  answer each stayed where they belong.
- [x] **`/reply` answered the wrong person.** It took the last chat of the list, not the one with the latest message. It also skipped the splitting of long lines. Live.
- [x] **QL233 Recent script menus.** Live with a menu of a test cube: answered, opened again from the menu, answered with another button, and the script heard both.
- [x] **Script menus and permission questions vanished after two minutes.** Now half an hour; the official viewer keeps them until answered. A full list (64) refused new ones, now
  the oldest goes. Unit tests only. Each answered menu also left a line "A script dialog closed: ReplyQueued" in the chat; only one that ran out is told now.
- [x] **QL234 Font of the interface.** Live with Georgia (capture of the screen), without a restart.

## Round 81 (2026-12-25)

- [x] **QL235 Own keys.** Live in Sandbox Island: walking with T and with Z, W doing nothing once given up, flying with E, mouselook with I, inventory with F6, "Teleport back" with F7
  (refused with a notice when there is nowhere to go back to), the new key in the menu, a key taken from another action, typing in the chat box unchanged, keys read at the start.
  All through the `key` action of the diagnostics; a French keyboard itself was not tried.
- [x] **Ctrl+Shift+S did nothing.** The File menu showed it beside Snapshot, but nothing handled it. Live.
- [x] **QL236 What they wear.** Live: the seven objects of the second test account with their makers.

## Round 82 (2026-12-25)

- [x] **QL237 Reading further up in a chat.** Every new line pulled the transcript to its end. Live with made-up lines: it stays, the button counts and names, the line in view did not move
  while 20 of the oldest went at the limit of 1000, "New messages begin further up" leads to the line.
- [x] **QL238 The transcript was laid out as a whole for every message.** Measured live with short made-up lines: 208 ms each at about 590 messages (12 ms with the chat hidden, 14 ms for a
  request alone), now 14 ms at 622 (4 ms for a request alone). Live: links and badge, selection across lines, words and lines by double and triple click, Ctrl+A, a click on a
  name, the menu, text size, a chat in its own window. All through the diagnostics, not with a hand on the mouse. Dragging past the edge to scroll was not tried.
- [x] **QL239 Card of a person.** Live on a row of the nearby list (with picture) and on a name in the chat. On friends, participants and chats it is the same property, not tried.
- [x] **The profile showed the birthday in local time**, a day early or late for some; the official one is in UTC (`panel_profile_secondlife.xml:17-21`).

## Round 83 (2026-12-25)

- [x] **QL240 Typing in a long script or notecard hung the window.** Measured live with `uiStalls` in a script of 63,782 characters, one character at line 500: 680 and 158 ms, now below the
  15 ms the watch reports from; at the second line 21 ms. A notecard of 62,000: 330-410 ms, now at most 28. Two causes in the trace: the framework's text source goes through all colour spans for every run,
  and nothing shaped was kept between the layouts. The layout equals the framework's, line by line with runs and widths, also after an opened and closed comment and with Hebrew, Arabic,
  Chinese and tabs.
- [x] **QL241 `uiStalls` and `tools/ui-thread-profile.py`.** All 33 windows of the menus opened twice in Sandbox Island: only the inventory (80-155 ms) and the first opening of Preferences (147 ms, mostly
  JIT) are above 60 ms. Text size with 800 messages about 55 ms, first opening of an instant message 94 ms, first visit to the World tab 147 ms (JIT).
- [x] **QL242 Repeated lines of objects as one with a count.** Live with made-up lines.
- [x] **QL243 Ctrl+Tab and Ctrl+Shift+Tab** go through the list of chats (View menu; own keys `next-chat`, `previous-chat`). Live from the chat and from the world, through the diagnostics `key`.
- [x] **A chat chosen after an instant message was not shown from its end** (a fault of round 82): the view grows without the row above it, its place moves up by that, and this counted as scrolling up.

## Round 84 (2026-12-25)

- [x] **QL244 What is this ID?** Live with a resident, a group, the plywood texture (also the objects with it), a mesh, a sound, an object's part, an inventory item, a link and an ID of nothing;
  Profile, Group, View and Show in inventory opened the right window, "Look at" moved the camera to the object, 433 m away.
- [x] **QL245 Less motion.** Test scene with particles and moving textures: 0 % of the pixels change in 2 s, 0.9-1.2 % without it. Live in Sandbox Island 2.3 % (the avatar) against 10 %. The held spin and the
  calm of flexible objects are unit-tested only.
- [x] **QL246 Save this chat to a file**, and "Copy this chat" in the menu, which only had a key. Live without the file picker.
- [x] **QL247 Self-timer in the Snapshot window.** Live: started, stopped, taken once. Its width and height boxes cut off their numbers.

Already there, so not to look for again: signing out after being away, saved camera views, saving a folder of scripts to disk.

## Round 85 (2026-12-25)

- [x] **QL248 Last seen online.** Unit tests of the file and the wording. Not seen live: the only friend of the test account was offline throughout.
- [x] **QL249 Several groups at once.** Live with Bad Coders alone: notices off and on, profile listing on and off, still set after signing in again. Live with two groups: the menu and the question before
  leaving, answered No. Changing or leaving several was not tried.
- [x] **QL250 My stations.** Live: a wrong address refused, a station added, the move to another host asked about, played with title, stopped.
- [x] **QL251 Fewer frames while another program is in front.** Live with Notepad in front: cap 5 and back. Minimised 5.0 a second.
- [x] **The frame cap was not kept.** Live in Sandbox Island on a 60 Hz display: a cap of 20 drew 32-35 a second, since finished meshes and the 250 ms watch asked for frames between the paced ones. Now 10.0,
  19.9, 29.9, 41.8 (cap 45) and 58.6 (cap 60). Pacing from the last frame alone gave 25.4 for 30: every wait for the display added up. The old rule of 4 FPS for a main window without the focus is
  gone; it also slowed the view while a chat window of the viewer was in front.
- [x] **QL252 Chat range rings on the Nearby map** (10, 20 and 100 m). Live, seen on a capture.

## Round 86 (2026-12-25)

- [x] **QL253 Empty folders.** Live: 24 found; those inside `#RLV` and another viewer's own folder are left out since, 12 remained. Three folders of our own old checks went to Trash through the button.
- [x] **QL254 Compare two folders.** Live with saved outfits: two with the same 26 things, two with nothing in common; show in inventory, copy the list, the picker opened and cancelled.
- [x] **QL255 Outfit by chance.** Live from the Outfits window with a filter. The Avatar menu entry shares the code and was not tried.
- [x] **QL256 Data limit.** Live with pretended amounts: told at 8.2 of 10 GB and at 10.5, silent in between and after.
- [x] **QL257 Own stations follow their own site.** Live: somafm.com went on to ice6.somafm.com without a question.
- [x] **Things stayed on after a quick change of outfit.** The region ignores a detach for an object it has not attached yet. Live: undoing an outfit 5 s after wearing it left 8 of its things on. Such an
  object is detached now when it arrives (`ClientSession.AttachmentsUnderWay.cs`). Live with 1, 5, 8 and 12 s: the earlier outfit exactly, though the last things can take over 15 s to go.
- [x] **Undo during a change of outfit said that there was nothing to undo.** It waits for the change now. Live.

## Round 87 (2026-12-25)

- [x] **QL258 Side panels** can be hidden one by one and keep their widths. Live: both hidden and shown; hiding all controls and coming back leaves a hidden one hidden; widths and choice read from the settings
  at the start. Writing the widths on closing was not tried (the live viewer throws its settings away).
- [x] **QL259 Choice of side buttons**, seven new ones among them. Live: one off, two on.
- [x] **QL260 What came in while away.** Live with made-up lines: group with a link, nearby chat, object lines left out, switched off in Preferences.
- [x] **QL261 Copy the nearby list.** Live: three people, read back from the clipboard.
- [x] **QL262 Camera views as text.** Live: copied, pasted twice, looked from there.
- [x] **"Away from keyboard." stayed in the movement panel** after coming back. Live.
- [x] Diagnostics: a click on a menu entry with a check mark did not switch it, unlike a real one (`InventoryWindow.SwitchCheckMark`).

## Round 88 (2026-12-25)

- [x] **QL263 Earlier versions of scripts and notecards**, with a comparison by lines. Live with a probe script: two saves and the text before them, compared, put back into the editor. The button for notecards
  shares the code and was not tried.
- [x] **QL264 Block for a while.** Live with NopBot: blocked for an hour, "until" in the mute list, ended by a pretended time; the list was empty after signing in again. The menu entry itself was not picked.
- [x] **QL265 Shortcut that signs in to a saved account.** Live: made, started from it, name filled in and the password asked for. Signing in with a saved password is only in a unit test, as the smoke
  accounts keep a digest.

## Round 89 (2026-12-25)

- [x] **QL266 Snapshot to disk** (llviewermenufile.cpp:1082). Live: by the menu and by Ctrl+` from the message box, two JPEG files; the snapshot window opens with the kept choices. The folder picker and the
  sound were not checked.
- [x] **QL267 Find a setting** (llfloaterpreference.cpp:3538). Live: words of names and explanations, Enter goes to the page and frames the setting, Escape empties the box without closing the window.
- [x] **QL268 Another theme at night.** Live with pretended times: dark at 23:00, light at 12:00. A real evening was not waited for.
- [x] Menus wrote Ctrl+` as "Ctrl+Oem3"; they now use the viewer's own key names.

## Round 90 (2026-12-25)

- [x] **QL269 World map: finding.** Every region a name begins (llfloaterworldmap.cpp:1394, 1708), addresses, friends (1082), landmarks (1109). Live: "Sandbox" 33 regions, "Dore" 2, an address to its point, a
  landmark. No friend of the test account was online and shared their place, so only the empty friends menu was seen.
- [x] **QL270 World map: the chosen point.** Show selection, Copy the address, distance and direction, the menu with "What is here" and watching the region, Home. Live, except Home and "Teleport here".
- [x] **QL271 Places I have been** on the map. Live: marks from the teleport history, their names and dates, and a teleport to one in Ahern.
- [x] The map hid everybody else's dot from the time a landmark was shown until it was closed.

## Round 91 (2026-12-25)

- [x] **QL272 Stretch both sides** (llmanipscale.cpp:1230, 1329). Live in Sandbox Island: the middle stayed for a face, a corner and a snapped face drag, and moved by half the growth with the choice off.
- [x] **QL273 Stretch textures** (LLSelectMgr::adjustTexturesByScale, llselectmgr.cpp:3116). Live readback from the region: a cube resized from 0.5 m to 1 by 2 by 3 m went from 1 to 2, 4 and 6 repeats with the
  choice off; planar faces went from 4 to 3.223 at 1.241 m with it on; both parts of a linkset; glTF placements. Not seen live: normal and specular maps, a worn object.
- [x] **QL274 Inventory search by "Made by me" and "Made by others".** Live: 2,034 and 6,967 items; 83 + 6,060 of 6,143 with an "a".
- [x] **QL275 World > Close all script windows** (menu_script_chiclet.xml). Live with a menu and a question for permissions, which counts as denied.
- [x] A material override lost the repeats of a texture that came from the base material (PbrMaterialOverrideCodec); a denied question read "You denied for".

## Round 92 (2026-12-25)

- [x] **QL276 Animations from poses**, with a height for held poses. Live in Sandbox Island: "Arms up" and "Sitting" in a loop of 2.5 s (1,582 bytes) was uploaded for L$10, played from the inventory, and the
  second account's viewer showed the avatar moving between the two. Trying a sitting pose with only its turned joints lowered the hips and left the back to the other animation. Not seen by a second viewer: the height.
- [x] **QL277 Own notes on inventory items.** Live: typed in the properties, saved on closing, found by "harbour animation" (a word of the note and one of the name), and taken away by emptying the field.
- [x] A held pose stood 1.067 m above the ground, because the skeleton's pelvis rested at the height in the file (llavatarappearance.cpp:878 sets it to 0). Avatars that play nothing with a pelvis position had
  the same fault. Live: before and after pictures of a held pose; the fixture's six views are unchanged.

## Round 93 (2026-12-25)

- [x] **QL278 Slider numbers to and from a file** (LLVOAvatar::dumpArchetypeXML, llvoavatar.cpp:10553). Live: 83 numbers of the worn shape saved, the height changed in the file, loaded, the avatar grew in the
  preview, and Revert took it back. The shape was not saved to the grid with it, and the file pickers were not used by hand. No file from the official viewer was at hand; its form is covered by a unit test.
- [x] **QL279 Speed and mirror for animation files.** Live, on the own avatar only: a stance made with "Hold as now" played, then mirrored, and its length went from 1 to 2 and 10 seconds at 50 and 10 percent.
  Not uploaded.
- [x] **QL280 Participants: search and last speakers first** (LLSortRecentSpeakers, llspeakers.cpp:158). Live in Bad Coders with made-up local lines.
- [x] Left over from QL276: animations from "Hold as now" poses, and Up, Down, Replace, Show and Remove in the animation maker, now used live.

## Round 94 (2026-12-25)

- [x] **QL281 Colours for colour-blindness.** Live in Sandbox Island, all six settings: without green the grass and the soil look the same, and the help for green takes them apart. 0.02 to 0.03 ms on the render
  thread (the GPU's share was not measured), nothing when off. A snapshot taken meanwhile had the true colours; the HUD-only view changes too. A film was not tried. Nobody who is colour-blind has judged it.
- [x] **QL282 Grid coordinates on the world map** (grid_coords_chk, floater_world_map.xml:289). Live.
- [x] **QL283 Closing read instant messages.** Live with made-up chats: the chosen one and the one with half a line stayed. The menu entry itself was not clicked, only its command.
- Looked at again and there already: help that follows the cursor in the script editor (`KeywordHelp`).

## Round 95 (2026-12-25)

- [x] **QL284 Lag history.** Live through three regions: the answer time jumped at each teleport (991 ms) and the chart shows it; light and dark looked at; the table saved. The file picker, the pointer over the chart
  and the longer ranges were not tried live.
- [x] **QL285 Nearby chat without objects.** Live with made-up lines and old ones from the log. The menu entry of Nearby was not clicked.
- [x] **QL286 Parcel on entering.** Live in Sandbox Island, Dore and Ahern, once each. Only by teleport, not on foot across a border.
- [x] Fixed: a reply about any parcel that was asked for (right-click on the ground, About Land) became the current parcel, with its name, music and environment, until the next refresh. Now only if the user stands on
  it. Checked in Ahern and Dore by asking for parcels in the corners.

## Round 96 (2026-12-25)

- [x] **QL287 Who was here.** Live in Sandbox Island and Ahern: seven people in two regions, the table saved, the list emptied. The file picker and a person coming back were not seen live (unit tests).
- [x] **QL288 Windows left out of screenshots and shared screens.** Live on Windows 10 19045: the same part of the screen, taken with the window left out and not, differed in 42 percent of the pixels (5 percent without
  a change); menus follow their window. A menu that is open while the setting changes keeps the old state. Not tried with a program that shares the screen.
- [x] **QL289 Move to favourite places, Move to Landmarks.** Live with one landmark, there and back.
- Looked at again and there already: showing friends only (RenderAvatarComplexityMode), favourite outfits first, translating what one writes. "Restore to Last Position" is commented out upstream and its message is
  blocked over UDP.

## Review of rounds 21 to 96 (2026-12-25)

- [x] A settings file could name the external editor (a program that is run) and where chat and the translation key are sent. Both, the web address rules and three folders are no longer written or read.
- [x] `/im First Last text` sent the text to whoever was called "First" when the full name was not found. Now only to a friend or into an open chat. Live.
- [x] Held messages of people who are not friends were gone after signing out unread. They go to the chat log at once, and the user is told when there is no more room (`HeldMessages`). Live with NopBot.
- [x] A closed chat that was opened again did not show the messages held meanwhile. Live.
- [x] Calling off the teleport back after a region restart only put it off. Not seen live: it takes a restart.
- [x] Names in the object search were not asked for again after a failure. Now after 20 seconds, and with Refresh. Not seen live.

## Creating a group (2026-12-25, part of UL1)

- [x] `CreateGroupWindow` from the Groups panel and from `secondlife:///app/group/create` (official: LLPanelGroupCreate). Live with NopBot up to
  the question with the fee (L$100) and cancelled there; with a balance of L$7 the window says that it is not enough.
- [x] A real group, with the user's leave: "FopSLop Viewer Testing" (`27b840ce-a16b-7b59-a23e-3830a2ecc7ae`), made by badcoder for L$100. The grid confirmed it within 1 s, the balance fell to L$67, NopBot was
  invited and joined, and both accounts list it. General, by invitation, not in search. Both have to stay in it, or the grid deletes it.
- [x] **Fault: the ban list said that the roles do not allow it, also to an owner**, after each load of the group window until the list was opened. Repaired and seen live: no refusal, and the count stays after a refresh.
- [x] **Fault: the read after saving a classified ad gave up at the first request without an answer.** It now asks again for up to 30 s, and the ad's id is in the diagnostics
  (`classified`, "Classified ad sent."). Placing an ad itself is open: CA1 in `docs/viewer-todos.md`.

## Chats of another viewer (2026-12-25)

- [x] `ChatLogImport`. Live with NopBot: 241,922 made-up lines over 261 days in 3.5 s, a second run added none, found by the saved chat search and
  shown in the conversation log (test lines removed again); then a real folder of another viewer, 2 messages, second run none.
  A line with only a time takes the day of the line before; lines before the first date are left out and counted.

## Round 100: small official settings that had no counterpart (2026-12-25)

- [x] **Fault: Unlink took only the root off.** The other parts stayed linked to each other (live before the fix: 6 parts became 1 and 5, 24 became 1 and 23). `ObjectDelink` has
  to name every part. Live with 6 and 24 parts, all apart after about a second; with Edit linked only the selected part leaves. Not tried live: more than 254 parts, a part
  without a physics shape in a whole linkset.
- [x] Unlinking asks from six parts on (`MinObjectsForUnlinkConfirm`). Live, with No and Yes.
- [x] Flying again after signing in (`FlyingAtExit`). Live: after a lost connection at 107 m, and from a sign-out at 81 m to 84 m in a new process. The first version waited for the parcel and fell from about 90 m to 31 m.
  **Fault with it:** after a lost connection the Fly button stayed on while the avatar stood on the ground.
- [x] The L$ balance can be hidden (`ObscureBalanceInStatusBar`). Live, on and off.
- [x] Hands that move with speech can be turned off (`PlayChatAnim`). Unit test against the fixture only: other people were near, so nothing was said live.
- [x] Items accepted without asking open right away (`ShowNewInventory`, off here). Live with a notecard and a landmark from badcoder; both deleted again. The limit of five in ten seconds is a unit test.
- Looked at and there already: searching the menus (Ctrl+K), preferences search, a full Trash, double-click to teleport.

## Round 101: music that goes on, music keys, combat settings (2026-12-25)

- [x] **Fault: a station that broke off left the viewer silent** with Stop still lit; nothing listened to the end of the stream. It connects again now, up to five times. Live with a real station whose
  connection was cut: music again after 19 s, 17 of which were the player's own wait. A connection that sends nothing for 20 s counts as ended (not tried live).
- [x] The keyboard's music keys. Live: all four held while music plays (another program got error 1409 for the key), given back after Stop and with the preference off. Window messages of the play key paused
  and resumed; next and previous through the diagnostics action. No physical key was pressed.
- [x] Region details: a Combat tab (`floater_combat_settings.xml`) and the chat distances. Live in Sandbox Island. The parser missed combat settings behind an empty chat block (unit test).
- Looked at and there already: own objects in a file, health beside the damage mark and its sound, revoking animation permissions with Stop animations.

## Round 102: compared with the official viewer's changes of the last year (2026-12-25)

- [x] Older instant messages from the grid, and the chats it remembers. Live with NopBot: four pages of 100 above an open chat, the place held each time (the offset grew by what the text grew); seven chats
  in the log where the local file had three; a whole chat of 1,328 messages saved. The library refused the list before, because the grid sends a row with the account itself.
- [x] **Fault: a closed conference stayed joined.** Closing asks now and leaves. Live: the question, and No. Leaving itself was live before.
- [x] **Fault: a friend's right to edit objects changed nothing until the next sign-in**, and nobody was told. Live between both accounts with a cube in Sandbox Island (deleted again): CanModify came and went.
  The first version asked the simulator too early and got the old flags.
- [x] **Fault: ending a friendship oneself also said "… ended your friendship".** Live.
- [x] Friends' dots lie on top of others on the maps, and the own dot on top of all. Not looked at with overlapping dots.
- Looked at and there already: Reload Avatar for others, name tags through the water, only the own group title, picture proportions, shared environment after a teleport, seat velocity for the listener, light
  fades, particles of a following source, stopping the microphone when muted, the content rating question, the ability to post links.
- Left out on purpose: star pictures that blend between two skies (nearly every sky has the same one); refusing malformed sculpts (taken back officially).

## Round 103: the nearest seat, and avatars that were looked for among the objects (2026-12-25)

- [x] Sit on the nearest seat. Live in Sandbox Island with two cubes, back and forth between them.
- [x] **Fault: the viewer looked for avatars among the observed objects, which hold none.** The library has a list of avatars for it now (`client.Avatar.GetObserved`, `FindSeat`, `FindLocation`). What did not work because of it:
  - "Stand up" was never in the menu of the user's own seat. Live before and after.
  - RLV: `@touchattachother:<wearer>` blocked nothing, and `@fartouch` did not count for what others wear (unit test).
  - The sounds of the user's own vehicle went silent over parcels that keep their sounds in, and got a Doppler shift. Round 102 counted that shift as there already; it was not. Not tried live.
  - The animation overrider took every sit for one on the ground when the seat plays the ground sit. Not tried live.
  - After events were lost, avatars were not brought up to date again (not tried live).
- [x] **Fault: from one seat to another gave the error "SitApproachAvatarParented:…"**, although the simulator did move the avatar. Live: 0.4 s, four times. Errors of sitting down are in plain words now.
- [x] Group tags by place. Live with NopBot: no tag in Sandbox Island, the group again in Dore, a parcel before its region, the usual tag back after removing the places.
- [x] `/timer`. Live: due after 5 s, listed, stopped, and one from before the start told late.
- Compared with the official viewer and there already: Enter sends the chosen gesture, the lag and distance limits of the scripted camera, the offset of PBR textures when an object is resized.
- Looked at and there already: items that are there more than once, landmarks of regions that are gone.

## Round 104: sleep, the sound device, and the rest of the official changes (2026-12-25)

- [x] **Fault: sounds and music stayed on the old device** when Windows got another default one (headphones plugged in), as long as the old one still existed. Voice too. Live only with a pretended change,
  because the test computer has one output: the stream opened again.
- [x] **Fault: the sounds of the world went to the default device for calls** instead of the ordinary one.
- [x] **Fault: a chosen voice device that was missing for a moment was not used again** until the next start. Not tried live.
- [x] A device for sounds and music. Live: chosen and back to the default, music went on after 3 s each time.
- [x] Signing out before the computer sleeps. Live with the window message alone: the region confirmed after 0.12 s, and the avatar was back 6 s after the message for waking. No computer was put to sleep.
- [x] The notice about a lost connection stayed open after signing in again with the bar. Live.
- [x] Blocked people are left out of the conversation log. Live with badcoder, blocked and let go again.
- Compared and there already: the axes of GLB models and their collision volumes, the smoothing of a camera that follows an object, the distance of the follow camera, look-at at objects that are turned, five digits
  for texture transforms, uploading a folder with its subfolders, links that block somebody, reporting an object, fall-off and Doppler of sounds.

## Round 105: the 3D view out of sight (2026-12-25)

- [x] **Fault: a look at the chat threw the whole 3D view away.** The tab control took it out of the window and its OpenGL context went with it. Measured in London City: 7,246 textures were loaded again over 8 s
  after 2 s in the chat. Now none, and it draws at once. After 5 minutes the memory is given back (tried live with 5 s).
- [x] **Loading for the 3D view went on behind the Chat tab and in a minimised window.** Measured with NopBot in London City, `% of one core`, 30 s each: Chat tab 254, 333 and 189 before (43 to 139 within the
  session of the comparison, it depends on what is left to load), 5 to 7 now; minimised 106 to 156 before, 6 now. Working set hardly changes.
- [x] A teleport from Dore to Ahern with the chat in front: loaded for 30 s, then rested, and the plaza was complete 1.5 s after opening the World tab.
- [x] HUD-only turned on and off while the chat was in front; the keyboard leaves the hidden view.
- Found on the way: a hidden OpenGL control is still drawn when it asks for a frame, and every finished mesh asks for one. Hiding alone left it at 20 frames a second and 147% of a core.

## Round 106: the taskbar, and which window is really in front (2026-12-26)

- [x] The number of unread messages on the taskbar button, buttons under the window's preview (all sound, Do Not Disturb, music) and the progress of a bulk upload (`TaskbarButton.cs`, ITaskbarList3).
  Live: a real message counted, sound and Do Not Disturb switched by the window message a click sends, no call refused. The pictures were looked at as files at 16 pixels; the taskbar itself was not, and
  no button was clicked with the mouse. The progress was only set by hand, without an upload.
- [x] **Fault: a viewer that opened behind another program counted as in front until the first click on it.** Avalonia's `IsActive` is only about the program's own windows. Because of it the open chat
  got no "missed" mark, "Announce only when not in front" stayed silent, the taskbar did not flash and the lower frame rate did not come. `ForegroundWindow` asks Windows. Live: the open chat of a
  viewer behind others counts its messages. Coming back to it was not tried live (unit test).
- [x] **Fault: the grid's notice "You are chatting with a bot" was shown as a message of that bot**: it counted as unread, made a sound and could be translated. Now a line of "Second Life"
  (`llimprocessing.cpp:622-627`). Live with NopBot, a declared scripted agent.
- Looked at and there already: lists of friends, less motion, fonts and text size, quiet hours.

## Round 107: messages in the corner of the screen (2026-12-26)

- [x] A small window with the message and a box to answer, while another program is in front (opt-in). Live with real messages from NopBot and made-up nearby lines: shown without taking the keyboard,
  joined by chat, stacked, gone after its time, kept with an answer begun, the answer arrived at NopBot, Open brings the chat to the front, nothing in Do Not Disturb, with the preference off or with
  the viewer in front. Not tried: over a full-screen program or a presentation, alert texts, a second screen, more than three chats. No unit tests: the tests have no windows.
- Looked for gaps by listing the library's events and calls the viewer never uses: what is left is estate, land and marketplace tools (left out on purpose or without rights to test), and calls that
  have a newer one beside them.

## Round 108: memory behind the Chat tab, and regions that do not let you in (2026-12-26)

- [x] **A viewer used only for chat kept 1.8 GB.** Found with a two hour run in Ahern with the Chat tab in front: loading had stopped, but 2,567 decoded textures stayed, and the freed space was never given
  back. Now, 5 minutes after the 3D view went out of sight (measured with 20 s, private memory):

  | | before | after | World tab opened again |
  | --- | --- | --- | --- |
  | Ahern, view never opened | 2,093 MB | 908 MB | 437 textures in 4.2 s |
  | Dore, view opened before | 1,352 MB (graphics memory already free) | 778 MB | 1,046 textures in 6.9 s |
  | Dore, view never opened | 1,029 MB | 603 MB | |

  The compaction pauses the program for 125 ms. Pictures before and after are the same. A compaction was needed: a background collection alone left the process as large as it was. 101 MB were buffers of the
  JPEG 2000 decoder, which only the renderer gave back.
- [x] **Fault: signing in gave up when the region failed to answer once.** The official viewer asks five times and then signs the session out (`llstartup.cpp:1586-1614`). Same now, with the attempt on the
  sign-in form, a sign-out also when the user cancels at that moment, and a text that says what helps. Live: five attempts against a region that answered 404. That the simulator takes the sign-out was not seen.

## Round 109: accounts in the taskbar menu, one window for each account (2026-12-26)

- [x] **Saved accounts in the menu of the taskbar button** (off at first, because Windows stores the names). Live with made-up accounts under a test application: the file Windows writes had both lines with
  their `--account`, one after one was taken out, and was gone after switching it off. 57 ms the first time, under 3 ms later. Not clicked in the real taskbar.
- [x] **Fault: a shortcut to an account that is already signed in threw that session out.** Now its window comes to the front. Live: the second viewer ended after 0.12 s and the first came back from the
  notification area, still signed in; for another account a window of its own opened.
- [x] **Fault: a link from a browser made a maximised viewer that was minimised come back small.** It comes back as it was (same code as for the account; the maximised case was not tried live).
- [x] **What is in the native memory** (`/nativememory?blocks=1`): `docs/renderer-todo.md`. Gotcha: `HeapWalk` holds the lock that the runtime itself allocates with. A collection or the compiler would then
  wait for ever, so the walk runs once on a small heap first and in a region without collections. The first version did hang the viewer.

## Round 110: sleep timer, two hour memory run (2026-12-26)

- [x] **Sleep timer.** Live with a station at 2% volume: 0.0179, 0.0132, 0.0085, 0.0038 every 14 s, then stopped. "30 more minutes" and stopping the timer brought the volume back at once; with "out" the
  viewer signed out at the end. Fault found on the way: the notice stayed open after its time.
- [x] **Two hours in Ahern on the Chat tab, no leak** (build of round 106, 14 to 33 avatars around). Mean of minutes 10-40 against the last 30:

  | private | managed heap | large objects | handles | threads |
  | --- | --- | --- | --- | --- |
  | 1,812 to 1,745 MB | 1,154 to 1,199 MB | 915 to 959 MB | 1,267 to 1,300 | 55 to 55 |

  The level itself was the decoded textures, fixed in round 108. Not covered: a long run with the 3D view drawing.

## Round 111: warning at the sign-in form (2026-12-26)

- [x] **The sign-in form knows when the account is open in another window of the viewer** and says that signing in ends that session; the second press signs in. Live: warned, nothing sent, the first window
  stayed signed in. Signing in again by itself was right already: never after the grid ended the session, so two windows do not throw each other out in turns.
- [x] A shadow program of its own for solid casters was measured and rejected: `docs/renderer-todo.md`, AR14.

## Round 112: a viewer left alone tidies its memory (2026-12-26)

- [x] **`MemoryBudget.TidyWhileQuiet`.** The idle compaction waited for 1 GB of free space in the large object heap, a figure from the time of 6 GB heaps, and ran once per idle period. A viewer left alone in Ahern
  (3D view open, 120 min) grew from 2.2 to 3.3 GB private and never compacted, with up to 530 MB of its 1.45 GB heap free space. Now: 2 minutes without input, a background collection, 15 s later a compaction if
  128 MB are free, again every 10 minutes (doubling to an hour when not worth it).
  Measured beside the old build, same place and minutes (38 min, 10 avatars): private 2.83 > 2.48 GB on average, heap 1.29 > 0.97 GB. The first round after arriving: 3.44 > 2.55 GB. Pauses 0.32-0.67 s.
  The builds are not equally old, and both also compacted under memory pressure (3 and 2 times) while the test suite ran.
- Rejected: a plain `Forced` compaction for this. Pauses 0.12-0.23 s against 0.20-0.27 s, but private memory stayed (2350 > 2345 MB); `Aggressive` gave back 490 MB, 200 MB of it still 20 s later.
- **The 120 minutes with the 3D view open** end at 2.96 GB, below the 3.34 GB of minute 60. Slowly rising: generation 2 242 > 299 MB (minutes 39-120), handles 1680 > 1904, not explained; threads, GDI and user objects level.
- [x] The coverage list's entry for `NewFileAgentInventory` knew nothing of mesh uploads (MU1). No message or capability is listed as missing now.

## Round 113: times in Second Life time (2026-12-26)

- [x] **QL290 "8pm SLT" in the reader's own time**, with a reminder (`Services/GridTimes.cs`, 40 cases in `GridTimesTests`). Live in Dore with made-up chat lines (`hearChat`): ranges, two times in a line, the
  menu, a reminder ten minutes before. The menu was opened through the diagnostics (`chatLinks menu`, `pick`), not with the mouse. `docs/viewer.md`, "Times in Second Life time".
- [x] **QL291 Notices of all groups in one window** (`AllNoticesWindow`). Live with NopBot: 2 of 2 groups answered, 5 notices, periods, filter, two texts read. The button for an attached item was shown, not pressed.
- [x] **QL292 Settings by place** (`PlaceSettingsWindow`). Live with NopBot: draw distance 96 > 64, music 30 > 15 and "Only friends" in Dore, back in Ahern, again in Dore; changed and removed in the window;
  music set to 22 by hand stayed 22 after leaving; a session that began in Ahern with loans from Dore gave them back.
- [x] **QL293 Reading saved chats by person and day, also before signing in** (`SavedChatsWindow`). Live with NopBot's chats: signed in, and on the sign-in form with two remembered accounts; days, filter, search in all of them.
  Fixed on the way: "Search saved chat" on the sign-in form looked in the folder of no account, and offered to copy chats there.
- [x] **QL294 "3D world" on the sign-in form**: everything, lite, or chat only (`LoginViewModel.WorldIndex`). Both modes existed, but only in menus reached after a busy region
  had loaded. Live on the form: all three, and a change from the menu shows there. The sign-in button itself was not pressed (test accounts have no password to type); the same setting
  was measured from sign-in on, see "HUD-only World view" in `docs/viewer.md`.
- [x] **QL295 Reading aloud that keeps up** (`SpokenText`, `SpeechQueue`). The voice existed, but read web addresses letter by letter, said the time before
  every line, and queued without end in a busy chat; it could be turned on only in Preferences and not be silenced. Now View > Read messages aloud, and
  Ctrl+Shift+M to stop. Live with NopBot and made-up chat lines (`hearChat`): twelve lines at once left some out and said so, stop emptied the queue, the
  next line was read again. The state of the voice was read back, the sound itself was not listened to.

- [x] **QL296 Scripts and objects in Visual Studio Code** (`EditorLink/`). The official viewer's script editor server, for Linden Lab's extension. Live in Sandbox Island (NopBot, 2026-12-26) with a home-made
  client, not with VS Code itself: a connection with an `Origin` got 403; create, read, save (compiler error at 5:21, then a good save), start, stop, reset, rename, next-owner rights, notecards, recompile, a linked
  part, a run-time `Math Error`; a script through its file with `script.compiled`; the port closed after unpublish, the button, deletion of the object. Lua creation was refused (the region has none), so Lua
  only the choice of target and the reading of errors are tested, offline. Keeping a script's experience is untested. Tests: `EditorLinkServerTests`, `EditorLinkContentTests`.
- [x] **QL297 Renaming several inventory items.** Live with four probe notecards through the menu for several rows (the first try showed that this menu had no such entry). F2 was not pressed live.
- [x] **Fault: names with accents.** Found by it: making a notecard "café" said it had failed although it was made, a folder silently became "caf", an object in the world "caf??". Now "cafe", and a sentence for
  letters without a plain form (Cyrillic, Japanese). Live for notecards, renames and objects; uploads only offline.
- [x] **QL298 Portable mode.** Live as NopBot from a copy of the program with an empty data folder: settings, chats, mute list and downloads all went there and nothing in the usual folder changed. The menu entry and
  its question were run live, the copying of old files only in a test. Notices now also show in the status bar while signed out, where the sign-in form hides the chat.
- [x] **QL299 Saved chats: delete, keep out, keep for a time.** Live as NopBot with a log folder of its own: a day, a chat and everything deleted, a file the writer had open too, a day too old deleted at sign-in with a note file beside it
  left alone, nearby chat kept out and let in again. "Everything" first missed a chat that began after the window had read the folder. The entry in the right-click menu calls the same method and was not clicked.
- [x] **QL300 Saving data on a metered connection.** Live with a pretended metered line in Ahern: no whole texture while saving, 121 sharpened within 10 s after it. Windows answered "not metered" on this computer; a line that really is one was
  not at hand. Measurements, and a fault found by them that cost every arrival twice the data, are in the renderer archive ("Textures start at the size they need").
- [x] **QL301 Notes on the world map.** Live as badcoder: a note made in the window and one written from the map's menu both got a mark, also after a restart; the layer switched off and on; the menu's teleport
  arrived at the exact point in the neighbouring region. The mark first covered the own dot and is drawn under people now. A region the grid no longer has was not tried.
- [x] **QL302 One sound quieter.** Live with a sound looping in Sandbox Island: the box sets it, the engine source follows (`Level`), "Hear all again" resets it. The same sound played 3 m away peaked at 0.11 to 0.17
  in full, 0.085 at 50, 0.041 at 25 and 0.016 at 10 percent (another passage of it each time).
- [x] **QL303 Warning about a full Trash.** From 5,000 items and folders on (`InventoryTrashMaxCapacity`, `LLInventoryModel::checkTrashOverflow`, `llinventorymodel.cpp:4762`) a notification and a chat notice say that signing in may
  suffer; again only after it was below. "Empty Trash" says how much it deletes. Live as NopBot with the limit lowered to 57: silent at 55 and 56, one warning at 57, none more at 58. Seen on screen in the chat overlay and the notification list. Not tried with 5,000.
- [x] **QL304 Skies fade into each other.** While one sky or water setting turns into the next (day cycle, region crossing, other parcel, other height) the clouds, sun, stars and waves are drawn from both textures (`cloudsF.glsl:73`,
  `sunDiscF.glsl:41`, `starsF.glsl:53`, `waterF.glsl:153`; `LLSettingsSky::blend`, `llsettingssky.cpp:677`). Before, a day cycle kept the first keyframe's textures until the next keyframe and then jumped, and a crossing jumped halfway.
  Clouds that stand still do not blend, as in the official viewer; the moon, rainbow and halo have one texture there too. Of two blends at once only the stronger texture of each is used. Found in the official commit log
  (`783fc024bc`, stars). Live as NopBot in Sandbox Island with `environmentTextureBlend` and stopped shader time: at 0 and after it ended bit-identical to before, at 0.5 both pictures at once, for all four. A real day cycle
  with different cloud pictures was only unit tested.
- [x] **QL305 Readable renderer name.** The line under the world says "OpenGL ES 3.0" instead of the raw version record.
- Checked against the official commits of July to November 2026 and not missing: seat speed for the Doppler effect, burst radius of particles that follow their source, reload another avatar, combat settings of the region, microphone off while
  muted, links that block people or come from script dialogs, Enter in the gesture list, light fades once a frame, the look-at point on turned objects, folder upload with subfolders, the grid's own message history.
- [x] **QL306 Quitting waits for files still being written.** The inventory cache counted as saved from the moment its save had a snapshot, so quitting during a save (up to every 30 s while folders load) ended it halfway and the folders
  were read again next time (`InventoryCacheService.FlushAsync` waits now; its test failed before). Notifications of the last second and the teleport history were not waited for either (`FinishSavesBeforeExit`, at most 3 s).
  Found by a test that failed only in the full run. Live: a notification added right before closing the window is in the file.
- [x] **QL307 The camera no longer stays with an object that is gone.** A scripted camera ended only by message; with the vehicle deleted or returned it stayed locked. Now a source that was in the scene and is missing for 3 s loses
  it (`FollowCameraSourceWatch`; `0f7c18e4ef` and `d02b164e2d` in the official log). In that time the camera stays as it is, because a vehicle can be missing for a moment at a border. A source never seen is left alone, and a teleport
  starts the count anew. Live as NopBot in Sandbox Island with an own prim as the source (`scriptedCamera`): missing 0.15 s after deleting it, free after 3.14 s. No real vehicle and no border crossing were tried.
- [x] **QL308 Sculpts made of noise are not drawn** (`validate_sculpt_geometry`, `7a82e26195`): a face with more than 16 times the area of the box around it hides the object. Unlike there, a face without area does not hide it, or a flat
  sculpt on a box path would vanish for its end caps. Live with a local picture on an own prim: the known 0.3 m sphere up close, nothing from 3 to 8 m, the coarse shape of the lowest level (a few dozen triangles) farther away.
- Checked against the official commits of February to November 2026 (up to `8d33f67151`, by title, the promising ones in the code) and there already: repeats of turned PBR textures when stretching, name tags of people under water, the
  region's sky after a teleport, the question to raise the content rating, newest notifications kept, the mute list from the cache and asked for again, gestures switched off through a link. Start the next comparison after that commit.
- [x] **QL309 A question before a friend may edit the user's objects** (`GrantModifyRights`, `llpanelprofile.cpp:657`). One click on a box in the People window gave the right to change, delete and take everything in the world. Taking it back does
  not ask. A friend who may not see that the user is online loses the map right with it, and cannot get it alone (`FriendRights`, `llpanelprofile.cpp:669-691`). Live as NopBot: asked, answered No, the box empty again and no right sent; Yes was
  not tried. The first version left the tick after No, because a box does not take back a value that never changed.
- [x] **QL310 A question before something worn is dropped** (`AttachmentDrop`, `llviewermenu.cpp:7725`), with the warning for what cannot be copied. Live with an own prim: No keeps it on, Yes puts it down.
- [x] **QL311 A note when a click is set to Pay without a script that takes money** (`ClickActionNotPayable`, `llpanelpermissions.cpp:1343`), in the status line of the object window. Live.
- [x] **QL312 "Caps Lock is on."** under the password at sign-in (`CapsKeyOn`). Live with `capsLock`, which pretends the key.
- Looked through the names of the official notifications that are not in this source. There already under other words: deleting, taking and giving what cannot be copied, high payments, debit permission, dangerous group abilities, gestures with the
  same trigger, blocking a Linden. Left out: the warning about paying during Do Not Disturb, because offers wait here until it ends.
- [x] **QL313 The quick switcher knows other words, shortcuts and settings** (`CommandWords`, `AddWorldViewEntries`). Live as NopBot: "busy", "derender", "fps" and "windlight" find their commands and say why; "shadows" goes to the quality
  list and "wireframe" to its box in the World view options, neither changed; the last row opened Preferences with the text in its search. Before, nothing in the viewer found the quality, draw distance or frame rate lists.
- [x] **QL314 A test never reads the usual settings.** With a `LIBFOPSLOP_VIEWER_TEST_SETTINGS` file that did not exist, `ViewerSettings.Load` fell back to the former settings folder, which on Windows is the usual one (`Viewer`, `viewer`), and the
  sign-in form had the accounts of the person at the computer. Saving went to the test file. Live: the form is empty now.
- Looked for and there already: region watch, 360 degree pictures, restart countdown, land holdings, lag meter, battery and metered connections, quiet hours, high contrast, search inside notecards.
- [x] **QL315 Old shader programs are deleted**, and **QL316 4 GB of the disk stay free** whatever the caches may take. Measurements in `renderer-todo.md`, "Disk and idle memory".
- [x] **QL317 Fault: a moment without a network ended the session.** Windows refuses to send while there is no route (`NetworkUnreachable`), and one refused packet counted as `CircuitSendFailed`. The official viewer logs it and goes on
  (`send_packet`, `llmessage/net.cpp:336`); only 100 s of silence end the session (`circuit_timeout`, `llstartup.cpp:714`). A neighbour region's link was worse: its send loop died and the link stayed open. While a sign-in is still under way
  a refusal still ends it at once. From 12 s of silence a strip says how long there is left (`ConnectionSilence`), and both ends are announced. Live with the new `networkOutage`, as NopBot: before, 3 s ended the session; now 30 s and 80 s
  passed and a teleport worked after each, 125 s ended it with the question to reconnect. The neighbour's link has a unit test that fails without the change. Not tried: a real loss of Wi-Fi, and one after which the computer has another address.
- [x] **QL318 Fault: what failed to load during a network loss stayed missing.** World objects never asked again for a failed shape, worn ones three times, faces never for a material; own clothes without a texture kept lacking it. `AssetRetries`
  lists what failed and who lacks it: again after 20, 40 and 60 s, then every 10 minutes, and all at once when the simulator is heard again. Ahern with empty caches as NopBot: 80 s without a network left 2,379 objects and 339 worn pieces
  without a shape two minutes later (undisturbed: none). Now 60 s: 2,802 failures, all there within 30 s; one PBR material that the grid refuses (403) stays on the list. Not tried: a refused own outfit item.
- [x] **QL319 Fault: neighbouring regions had no normal and specular maps, and the own region's came late.** Every material was asked of the agent's region, one per request, at about four requests a second. Ahern before: 605 requests in 150 s,
  19 materials, 569 unknown, 17 refused with 503. Now each object's region is asked for all it knows, then in groups of 50: 949 materials with 5 requests within seconds. Changing the maps of an object next door went to the agent's region as well,
  where its local id is another object's; `LegacyFaceMaterialUpdate.RegionHandle` names the region (unit test only, no live change next door). Cost, 60 s after arrival, old and new in turn, average render time per frame (first 12 s window):
  3.35 and 3.16 ms against 6.75 and 3.54 ms, median interval 16.7 ms in all; the 6.75 ms run calmed down but is not explained. Texture memory varied more between equal runs (172 and 292 MB old, 329 and 187 MB new).
- [x] **QL320 A line that was not confirmed says so and can be sent again.** The library named no text (`ChatDeliveryUnconfirmedEvent` was empty), so the viewer said "The simulator did not confirm a recent chat delivery" in nearby chat,
  wherever the line had been said, and also for an automatic request nobody had made. The event now carries text, kind, target and channel; the line in its chat gets "This may not have arrived. Send again" (also in its menu, and spoken), a line
  on a channel is quoted, and the saved file gets a note. Sent again it moves to the end. Live, NopBot to badcoder with `networkOutage`: two lines marked after about 4 s, one sent again and received once; Second Life's own history had
  only what had arrived. The user decides about sending again, because the confirmation may be what was lost. Not covered: a line on its way during a region change (`_chatInFlight` is cleared there), group and conference chat live.
- [x] **QL321 Teleports and neighbouring regions on a poor network.** Measured with the new `packetLoss` action. Sign-in and the scene in Ahern were complete with 10 and 25 percent of packets lost. Teleports were not: with 25 percent the fourth
  of a row signed the viewer out (`CircuitAckTimeout`), because `UseCircuitCode` was tried four times at 5 s and its expiry ended the session although 55 s are allowed. Now 2 s apart, and at a teleport until that limit: two rows of six
  teleports all arrived, in 1.1 to 11.1 s (before 8.9 to 11.1 s for the three that arrived). From reading: `NeighborRegionLink` never took expired packets out of its circuit, so after 256 undelivered ones every send to that neighbour failed for
  good ("The reliable UDP send window is full"), and a neighbour whose first packets were all lost stayed open and empty; it is now closed (`NeighborCircuitTimeout`), so a later announcement opens it. Repeats follow the ping as in the
  official viewer (were 1 s fixed, so a ping above 1 s repeated everything). Stopping needs nothing: the neutral `AgentUpdate` is repeated.
- [x] **QL322 Web requests are repeated after passing troubles.** Measured with the new `webFaults` action, NopBot in Sandbox Island: with 40 percent of the web requests failing in the first minute, 24 of 60 active gestures, 4 worn wearables, the parcel's
  sky and the profile picture were missing, the gestures for the whole session. The library gave up at the first failure where the official viewer repeats everything (protocol-notes.md). With `WebRetryHandler` the same minute lost
  one gesture (59 repeats, 40 requests saved). For longer troubles: the active gestures are asked for again after 1, 3 and 10 minutes (only the missing ones; the message waits for the second round), and so is the sky of a region and
  of a parcel after a minute; live with every request failing for 50 s all 60 gestures came back, and both skies with `only` ExtEnvironment. Found by reading: active gestures were loaded only at the first sign-in of a run
  (`_gesturePrefetchStarted` was never reset). Not covered: an answer that breaks off in the middle is not repeated by the handler (the texture and shape services ask again on their own).
- [x] **QL323 Another account in the same run.** The official viewer ends at sign-out; here the sign-in form comes back, and what was open stayed for whoever signed in next. Live (badcoder, then NopBot): the private chat with its unread line, nearby chat,
  offers not yet answered, the inventory tree and an editable profile ("Save description" would have written the first account's text into the second one's profile) were still there, and the second account's own nearby history was
  missing. Now `MainViewModel.AccountChange.cs` closes the chats and `MainWindow` the windows (not Preferences) when the account differs; for the same account everything stays, as after a lost connection. Script dialogs and
  permission questions end with every session. The account's folder is set before the first line of chat. QL322's gesture fix is live verified with it (23, 23 and 60 gestures in three sign-ins of one run). Also: the text box was
  emptied after sending had finished, so text typed meanwhile, or the kept draft of a chat opened with `/im name`, was lost; now only what was sent goes.
- [x] **QL324 A new pick names the right parcel.** It took the parcel id from a list by local parcel number, which was never emptied; the numbers repeat in every region, so after About Land in one region a pick made in
  another could name a parcel of the first. `ResolvePickParcelIdAsync` now asks `RemoteParcelRequest` for the parcel at the pick's own position. Live: About Land in Dore, then a pick in Sandbox Island: its parcel is the sandbox
  (looked up through the parcel link); the pick was deleted. Likewise a script's experience is asked of the region its object is in (`llpreviewscript.cpp:2329-2335`); unit tested with a neighbour region.
- [x] **QL325 "What is this ID?" knows places and experiences** and opens them. Live with the sandbox parcel, an experience from the search, and an ID nobody has. The place window opened by a parcel link has the place's name
  as its heading instead of the link.
- [x] **QL326 Two viewers, one settings file.** Each save wrote all settings from memory, so of two viewers the last to save undid what the other had saved since its start: accounts, link rules, labels, timed blocks,
  drafts, timers. Now a three-way merge (last known file, own settings, file now) per setting, and per entry in lists and maps; for one value changed in both the later save counts. Live with both accounts and one file: timers set
  in turn in both, one stopped, and both sign-out times were all right. The first live run lost an entry although the unit tests passed: a setting the file does not name yet looked like an own change. A settings file that
  could not be read at the start for a moment is no longer replaced by the usual settings either, and a save that changes nothing no longer writes. Not done: showing the other viewer's changes without a restart.
- [x] **QL327 The 3D view survives a graphics card that drops out** (driver update or crash, change of card, remote desktop). By the code (the old state was not run): a loss reported "3D unavailable"
  until a new context came, and nothing asked again if none came at once. Now it comes back by itself, asks again for about a minute and a half if the card is away longer, and has a Try again button after that. Tested with the pretended loss `loseGraphics`, not with a real
  driver restart: fixture (view, whole window, 14 s and over 100 s away, six in a row), live in Sandbox Island and Ahern (665 textures back within 5 s, still signed in). The pictures before and after showed a second fault:
  a fixed reflection probe was taken only once, so one taken while the scene was still loading stayed half empty for good; now taken again after the loading (`ProbeRounds.cs`). Six render-regression views unchanged.
- [x] **QL328 A full disk loses nothing.** Chat log lines were dropped without a word, settings that could not be saved were not tried again, and some files were overwritten in place, so that a full disk could leave half of them.
  Now one way to write them (`OwnFiles`), kept and written later, with a notice, and a question before closing. Tested with the pretended `diskFull`, not with a real full disk. Live: chat lines (acted out on this computer), settings
  and the teleport history came into their files afterwards, in order; a teleport to Ahern with a full disk loads as usual, the caches go without. Also: Windows sometimes refuses for a moment to replace a file that was just
  written, seen once in a script here; up to four tries now.
- [x] **QL329 A failed sign-in says why.** Everything that was not an answer of the grid ended in "The login service could not be reached". Now `SignInTrouble` tells apart: no network, a network without internet, address not
  found, no answer in time, service down (5xx), a page in place of the answer (Wi-Fi sign-in), somebody else's certificate, a certificate that does not fit this computer's date, a region that never answers by UDP (firewall, with the
  ports) and one that answers but does not let in. `CertificateWatch` only notes why a certificate was refused and accepts nothing that was refused before (tested with a real TLS server on this computer: it gets no byte of the
  request). A clock that is off by two minutes or more is told after signing in, and the Second Life time in the status bar goes by the grid's clock. Each text seen in the running viewer with the pretended `signInTrouble`; not tested
  with a real Wi-Fi page, firewall or wrong clock. Signing in again and again for this showed three more faults, all older: an avatar whose own clothing layers came before its appearance got faces without a material, which threw
  (three crash reports since 2026-12-24); the first region's `RegionEnteredEvent` could be read before the session counted as connected, and its handler then stopped half-way (one report); the red text of a failed sign-in stayed
  in the status bar after the next one worked. Afterwards three sign-outs and sign-ins without a fault; the race itself was not provoked.
- [x] **QL330 A change of network is noticed.** Another Wi-Fi, a VPN or a new address from the provider makes the region deaf (protocol-notes.md, "Change of address"), and the viewer waited the whole 100 s with "You stay signed in if it
  comes back". Now it announces the circuit again after 10 s of silence, or after 3 s when this computer's own address is another one, and when only pings answer for 10 s the session ends with the reason, open web connections are given
  up, and the usual ways to sign in again follow. Live with `changeAddress` (another port, not a real change of Wi-Fi or VPN): ended after 20 to 26 s, automatic sign-in back after 27 s. No false alarm with a 35 s loss, an 8 s loss with
  another local address, and three teleports. Not seen live: giving up dead web connections (unit tested).
- [x] **QL331 A wrong or changed clock does no harm.** About 230 places used the computer's clock, for the time of day and for waits of seconds: one that was set back mid-session (flat battery, two systems on one computer) would have
  stopped waits for hours, set forward it would have ended all timers and pauses at once (by reading, not run before). Now `TrueTime` (`LibFopSLop.Protocol`): it follows the computer while that is within two minutes of what the grid said
  at sign-in, else it goes on evenly by the grid. File times and caches still use the computer's clock. This also mends QL329, whose correction of the Second Life time would have been wrong once the clock was set right. A time zone
  changed while the viewer runs is taken over (`WM_TIMECHANGE`; .NET keeps the first one it finds). Live with the pretended `clock`: a 40 s timer came after 41 s with the clock 8 h back, one of 30 s was not early with it
  8 h ahead, a sign-in with a clock 8 h fast shows the right times, and setting it right moves nothing. A real change of clock or time zone was not made.
- [x] **QL332 Fault: "Take copy" took nothing, "Take" forgot the folder.** The viewer ordered copies with destination 0 (save over the item) and no folder: the grid answered nothing, no item came, and the chat said "Check your
  inventory". `handle_take_copy` (`llviewermenu.cpp:5238`) uses 1 and the Objects folder. A taken object went to Objects; `handle_take` (`:5369`) puts it back into the folder it was rezzed from when all taken objects agree on one that
  still exists outside Trash and Received Items. Now `DeRezObjectsAsync` fills in the folder (`TakeDestination`). Live: new check `object-take` (before: copy nowhere, taken object in Objects; after: Objects, source folder), and both
  menu entries in the viewer. "Take copies" of several objects goes the same way and was not tried live.
- [x] **QL333 Lost items come back.** Items that are in no folder were shown nowhere. 20 s after signing in the viewer asks for them (`/orphans`) and moves them to Lost And Found, with a message, as `findLostItems` does
  (`llstartup.cpp:2474`). The reader refused the whole list because such items have no parent. Live: badcoder had five, all left from RLV test runs of 2026-12-23 (most likely the folder of a worn test object was purged by a failed run).
- [x] **QL334 Fault: worn HUDs were missing from the menus.** Take off > HUD was always grey, and so was Detach All with only HUDs on: both read the appearance message, which has no HUDs. `Appearance.GetWornAttachments` reads the
  objects themselves. Live: Top Right took the HUD there off.
- [x] **Live checks repeated (2026-12-26).** 82 features of `LibFopSLop.LiveTests` ran, for the first time since early December for most. Faults found: QL332-QL334. The checks `rlv` (time limit; a skating HUD of the account glides the
  avatar 3.3 m after every teleport), `calling-card` (offered before the peer saw the sender) and `region-reads` (lost items) were mended.
- [x] **QL335 Take and Delete ask only with a reason, and say what came.** The viewer asked before every take, copy and delete, then said "Requested ... Check your inventory", which hid QL332. As in `handle_take` (`llviewermenu.cpp:5376`) and
  `selectDelete` (`llselectmgr.cpp:4155`) a copy is not asked about, the others only for what is locked, somebody else's or (delete) cannot be copied. Divergence: deleting several objects always asks. Afterwards the chat names the item that
  arrived, as a link, with its folder, or says after 15 s that nothing came. "Take" in the properties of a worn object takes it off.
- [x] **QL336 Fault: items of several objects could not be rezzed.** The library refused them (`CoalescedInventoryObjectRezUnsupported`), so "Take as combined item" was a one-way street. `RezInventoryObjectsAsync` returns all of them.
  Live check `object-rez-together`: both come, arranged and turned as before.
- [x] **QL337 Fault: rezzing from inventory did not name the active group**, which group land asks for (`lltooldraganddrop.cpp:1935`); building did. Unit tested, not tried on group land. A refusal ("Can't rez object: ...") now ends the
  wait at once instead of after 20 s (live 1.3 s).
- [x] **QL338 Put back what was taken or deleted.** Build > "Put back ..." in the context menu and an entry in the World menu, the last ten of a session, in the region where it happened. The item is rezzed below the old place (or beside the
  avatar when nothing is below) and moved. Live: single, in mid-air, two as one item, taken and deleted: the same place to the centimetre and the same rotation. Several taken as separate items with the same name are not offered.
- [x] **QL339 A damaged entry does not hide its folder.** One entry without an id, twice in the answer or with a folder that is not in it made the whole inventory folder unreadable. It is left out and counted (`InventoryContents.Damaged`).
  The Current Outfit stays strict, since it is changed by what was read; but a link there whose target is a lost item is now read. Unit tested only.
- [x] **QL340 Script queue windows** ("Reset Progress" ...) that are finished make room for the next one.
- [x] **QL341 Fault: materials and settings of the inventory could not be opened.** "New material…" made an item nothing could fill, and sky, water and day cycle items opened their properties although their editors exist
  (`LLMaterialBridge::openItem`, `LLSettingsBridge::openItem`, `llinventorybridge.cpp:7951,8041`). Both have "Open" now, also in the library. New `MaterialItemWindow`: colour, glow, four textures, metal, roughness, transparency, both sides,
  Save and Save as. Live: changed, saved, read back, saved under another name, put on a cube, one of the library saved as an own one.
- [x] **QL342 Fault: day cycles were called "Material" and materials "Item (57)"** in search results and descriptions; materials had no letter of their own. The type lists of the inventory have Materials and Settings, after the others so that saved
  searches keep their type.
- [x] **QL343 Repeated lines in turn.** An object that says two lines in turn never repeated its last one, so the counting did nothing and shouting objects filled the chat. A line also counts into one up to 12 lines above, from the third
  time on and within 30 s. The chat over the world counts as well. Seen live with a shouting object in a sandbox.
- [x] **QL344 A permission request names the object as an object.** An object called like the user asked for permissions, and the window said "Permissions requested by" and the user's own name. It says "The object … asks for permissions", and warns when
  somebody else's object has the user's name.
- [x] **QL345 The day cycle editor keeps to the RLV environment restriction** like the sky and water editor: it does not open, and closes when the restriction comes.

- [x] **QL346 Blocking a resident ends what their objects ask.** Somebody with many new objects could go on asking for permissions after being blocked: `ScriptQuestion` has only the owner's name, and the official viewer looks at the object alone (`llviewermessage.cpp:5781`), though for dialogs also at the owner (`:6559`). The name is now compared with the blocked residents (`ClientSession.IsOwnerMuted`), open requests of theirs close, and the window has "Block owner…" beside "Block object". Live with the two accounts: asked, blocked, nothing for 25 s, unblocked, asked again. The region holds back repeated requests of a script itself, 20 to 60 s.

- [x] **QL347 The menu of an object's chat line said the object's name for its owner.** "Block" blocked the owner while the question named the object, "Send IM to owner…" named the chat after the object, and the object alone could not be blocked. Now "Block object" and "Block owner…", every owner entry looks up the owner's name (`MainViewModel.OwnerNameAsync`), and "Report abuse…" reports the object. The menu of an object link has "Block Owner..." too. Live: question and chat title named the owner of an object called like somebody else. Not tried live: sending a report.

- [x] **QL348 One sentence of many objects of one owner is one line.** A crowd of objects named after everybody near shouted the same, each with another id and name, so nothing was counted. The same sentence (24 characters or more) from objects of one owner now counts together, with the name of the last; one's own objects keep their lines apart. Seen live with such a crowd.
- [x] **Inventory menu gone through (2026-12-26)** for every kind of item, own and of the library: create, rename, copy, cut, paste, links, favourites, wear, take off, activate, protect, trash, restore, save. Nothing else was wrong. "Paste as link" of a
  notecard that was never saved is refused by the grid, and the window says so.
- [x] **QL349 Materials, gestures, settings, sounds and animations open from an object's contents** (`Services/ObjectItemTarget.cs`; `llpanelobjectinventory.cpp:748-1214`). Materials, gestures, sky, water and day cycles are saved there with the right to
  change item and object; "Save as" of a material makes an item in the inventory (`llmaterialeditor.cpp:1903-1965`). Settings go beyond the official viewer, whose `LLTaskSettingsBridge` only shows properties. Live: each kind changed, saved, read back;
  a sound and an animation opened. An item without the right to change it was not opened live in an editor, only unit tested.
- [x] **QL350 Fault: settings inside an object could not be saved.** The library posted to `UpdateSettingsAgentInventory`, as `llsettingsvo.cpp:262-292` does, which nothing in the official viewer calls; the grid answers error 500. Now
  `UpdateSettingsTaskInventory`. Live: `task-special-save` and all three editors.
- [x] **QL351 Fault: scripts without copy and modify could not be put into an object**, so most bought ones (`OwnedCopyableModifiablePersonalScriptRequired`). They are confirmed by the object's contents alone. An added script that gets a number because its
  name is taken no longer ends in a timeout. Live: a no-modify script twice, a no-copy one once.
- [x] **QL352 Fault: an item that cannot be copied stayed in the inventory window** after it moved into an object; opening it then failed. The library reports it as removed (`lltooldraganddrop.cpp:2028-2036`). Live with a script; the same for other items is unit tested.
- [x] **QL353 Objects of others ask one at a time.** Nine windows for permissions lay on top of each other in a sandbox with asking objects. One is shown, with how many more wait, "Show all" and "Deny all"; the newest comes next. One's own objects always
  get their window. Seen in the fixture with made-up questions (`hearQuestion`), not with real ones.
- [x] **QL354 One menu for a person.** Lists and windows had copies that differed, and offered to add friends and to block the blocked. All use `ResidentMenuRules` now. New in most places: saved chats with them, zoom in, give item, pay, invite to group, remove
  friend, unblock, freeze and eject, copy UUID, map; the chat list has the person's entries as a submenu. Live between the two accounts: zoom, timed block, unblock, profile, saved chats, a notecard given, friendship made and ended, the menus of nearby
  people, friends and the chat list. Not tried live: pay, invite, freeze and eject from this menu, the map entry (nobody shares their place), voice call.
- [x] **QL355 The menu of an avatar in the world** says "Unblock" for a blocked resident and has "Give Item…".
- [x] **QL356 Fault: "look at it" did nothing while the chat tab was in front** and the world had not been shown yet (object search, heavy objects, pathfinding, ID lookup, `zoomin` links). The world tab comes to the front first. Live with "Zoom in".
- [x] **QL357 Fault: "Voice call" in the groups list said there were no group calls**, long after they were built (V11). It joins the call now. "Voice call" for people and groups no longer needs voice on the parcel, like the button of a chat. Live: a call in our test
  group joined from Sandbox Island, where the parcel has no voice.
- [x] **QL358 One menu for a group** (`GroupMenuRules`), with notices, taking the tag off, copy name and UUID as new entries; the times to quiet a chat are a submenu. Groups in profiles and the conversation log had no menu at all.
- [x] **QL359 Right-click menus for the mute list, the conversation log and the teleport history** (`menu_people_blocked_gear.xml`, `menu_conversation_log_gear.xml`, `menu_teleport_history_item.xml`), and group members have the full menu of a person. The teleport
  history has "About this place". All opened live; leaving a group, giving and paying were not tried from them.
- [x] **QL360 Fault: pictures with much detail could not be uploaded.** Textures were encoded only without loss, and the library refused more than 1 MB: a 1024 x 1024 screenshot took 1.24 MB. Now 8:1 like the official viewer (encoder: `docs/jpeg2000-upstream.md`), so
  the same picture takes 393 KB and loads faster for everybody. The library's limit is 16 MB, for normal maps; what the grid refuses is not known.
- [x] **QL361 Snapshot to inventory** (`llpanelsnapshotinventory.cpp`). Live: 1024 x 1024, cut to shape, 305 KB, L$10 paid by badcoder, opened again from the Photo Album folder.
- [x] **QL362 Snapshot by email** (`llpanelsnapshotpostcard.cpp`). Live only up to the check of the address; **no email was sent**, because that needs an address whose owner agreed.
- [x] **QL363 Three faults a review found.** A paid upload under way during a change of network could be sent twice (`RenewableHandler` now says `ResponseEnded`). "Put back" moved the item to the Trash although some objects had not come, and tried again after silence, which could
  leave a copy; it now tries again only when the region refuses, and says when it did not answer. Unit tests for the first; the others were not tried live.
