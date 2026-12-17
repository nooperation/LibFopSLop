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
