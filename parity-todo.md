# Rendering and scene parity todo (audit of 2026-12-15)

Source of truth for behaviour: the official viewer source (`D:\libs\viewer\indra`). A Rust/Vulkan
viewer at `D:\libs\Aurora-Viewer` is a compact secondary reference, and other open viewer forks are an
alternate area to look for Second Life logic. Paths below: `AV` = `LibFopSLop.Avalonia`, `OFF` =
`D:\libs\viewer\indra`.

Status: `[ ]` open, `[x]` done and verified (say how), `[~]` partly done (say what is left).
Performance rule for every item: the frame budget is 16-33 ms on integrated graphics through ANGLE.
No per-frame allocation, no extra full-screen pass and no extra texture sampler without a measured
reason; prefer changes that only replace arithmetic inside an existing pass.

## S. Scene and object logic

- [x] **S0. Neighbour-region local ids collide.** The scene kept one table keyed by the simulator's
  local id for the agent's region and its eight neighbours, so a neighbour's child prim resolved an
  unrelated parent and landed at a random place. Fixed with `AV/World/WorldSceneLocalIds.cs`:
  scene ids are unique across regions, `WorldSceneObject.SimulatorLocalId` keeps the wire id for
  anything sent to a simulator. Verified live at the Ahern four-corner (misplaced Dore roof gone) and
  by `WorldSceneLocalIdsTests`.
- [ ] **S1. Orphans are drawn in the region frame.** A child, attachment or seated avatar whose
  parent has not arrived is treated as a root, so it renders near region (0,0,0) with only its local
  rotation. Ours: `SecondLifeCoordinates.ResolveRigidTransform` (`AV/World/SecondLifeSceneGeometry.cs`
  ~439), `WorldSnapshotIndex.TransformCache.TryComputeRigid` (~103), `WorldScene`
  `ResolveRigidRenderTransformLocked` (~977) and `MarkObjectStaticCellsLocked` (~2000). Official:
  `OFF/newview/llviewerobjectlist.cpp` `orphanize` (hides with FORCE_INVISIBLE) and `findOrphans`
  (re-parents and shows when the parent arrives). Fix: compute "parent chain complete" in the scene
  and exclude incomplete objects from the static partition, the dynamic build, picking, lights and
  probes; when a parent is added, dirty its children's cells.
- [ ] **S2. Parent->children index is dropped when a parent is removed.** `WorldScene.Remove`
  (~2191) deletes `_childIdsByParentLocalId[removed.LocalId]` while the children stay in the scene,
  and nothing rebuilds it; afterwards attachments drop out of the avatar forest, child cells are not
  invalidated and children stay static while their root moves (linksets tear apart). Fix: keep the
  list until its children are removed or re-parented (or rebuild it when a parent is added), and only
  touch it when `_objectIdsByLocalId` maps that id to the removed object; same for the local-id
  rename branch of `TrackParentLocked`.
- [ ] **S3. Terse TextureEntry keeps its 4-byte length prefix.** `TryReadSceneDeltas`
  (`LibFopSLop.Protocol/Wire/SimMessages.AttachmentObjects.cs` ~400) stores the raw field, the
  decode throws and the object falls back to one plain colour; the bad entry is also written to the
  object cache. Official: `LLVOVolume::processUpdateMessage` (terse branch) reads an S32 length
  first. Fix: when the field is >= 4 bytes and the little-endian int32 at 0 is in
  `[0, length - 4]`, store the slice after it; otherwise empty. Update the synthetic tests to send
  the prefix and bump the object cache `FormatVersion`.
- [ ] **S4. Every terse-updated prim spins forever.** `U16ToFloat` (same file ~410) has no zero
  snap, so an encoded zero decodes to about -0.001 and `AdvanceMovingObjectMotion`
  (`WorldScene` ~1054) treats it as spinning; the object also stays on the dynamic mesh. Official:
  `llquantize.h` `U16_to_F32` snaps `|v| < range/65535` to zero; `applyAngularVelocity` spins only
  above `0.00001` squared magnitude. Fix both sides.
- [ ] **S5. ObjectUpdateCompressed drops texture animation and new-format particles.**
  `ReadCompressedObjectDetails` stops after the texture entry. Official
  (`OFF/newview/llvovolume.cpp` ~486-533): flag `0x40` = S32 length + 16 bytes of texture animation
  (absent flag clears it); flag `0x400` = `[S32 sysSize][sys][S32 partSize][part]`.
- [ ] **S6. Trees and grass sent compressed are invisible.** The non-prim branch (~269-286) never
  sets `Pcode` or reads the species byte (flag `0x2`).
- [ ] **S7. Cache-miss bookkeeping can drop objects for good.** `ObjectController` ~3305 abandons the
  rest of a cached-update packet once 4096 requests are tracked (global, never expiring) and ~3361
  never re-requests a row already tracked, even after a failed send. Fix: timestamp entries,
  re-request after ~5 s, evict the oldest instead of breaking, drop a batch's entries when its send
  throws.
- [ ] **S8. Compressed scratchpad (flag 0x1) is parsed 4 bytes short** (`unpackU32(size)` then a
  length-prefixed binary block), misaligning everything after it.
- [ ] **S9. `SimTextureEntries.Decode` is stricter than `LLPrimitive::parseTEMessage`.** It throws
  when the material-id section is absent and on trailing bytes; used for avatar bakes, so a throw
  means a cloud. Read glow unterminated, leave materials zero when absent, ignore trailing data.
- [ ] **S10. llTargetOmega rotation snaps back on unrelated updates.** Official
  (`llviewerobject.cpp` ~2372) re-applies the accumulated spin when omega is unchanged on a
  non-physical object. Keep a per-object accumulated spin quaternion in the scene.
- [ ] **S11. Stale transform kept across a re-parent.** `ObjectController` ~3120 `transformIsOlder`
  keeps the previous position even when the row's parent differs (another coordinate frame).
- [ ] **S12. A malformed RenderMaterial extra param rejects the whole full-update packet**
  (`SimExtraParams.cs` ~290); skip that one param instead.
- [ ] **S13. Terse updates ignore the State byte** (official sets the attachment state from it).
- [ ] **S14. Full ObjectUpdate ObjectData of 48/32/16 bytes is not decoded** (other grids only).
- [ ] **S15. A prepared static build can be overwritten before the render thread consumes it**
  (`AV/Controls/WorldViewport.cs` ~6351 gate does not test `_pendingStaticBuild`); the next build
  then marks those cells reused and the GPU keeps older geometry. Suspicion, cheap to close.
- [ ] **S16. Motion-tolerant basis reuse** (up to 0.5 s) lags flexible/animated/animesh prims under a
  moving root; refuse reuse when a mover or descendant is one of those.
- [ ] **S17. Static cell buffer pool / arena lifetime (suspicion).** A reader holding an older
  mesh's packed vertices, or a pass drawing a freed arena range, would show garbage geometry. Rule
  out with `staticAssemblyPool` off and `staticArenaUploads` off; add an assertion or generation tag.

## G. Geometry

- [ ] **G1. Volume, sculpt and mesh LOD measure distance to the parent-relative position.** Every
  linkset child and worn prim gets the lowest detail (6-sided cylinders, 8x8 sculpts) unless the
  camera is near the region origin. Ours: `SelectVolumeLod` / `SelectMeshLod`
  (`SecondLifeSceneGeometry.cs` ~483, ~598). Official: `LLVOVolume::calcLOD` uses the drawable's
  world distance; worn volumes use the avatar's distance; HUD attachments are always LOD 3. Fix:
  pass a world position (the bucket origin is already computed at the call sites).
- [ ] **G2. LOD radius and thresholds differ from `calcLOD`.** Official radius is
  `|bias * scale|` with bias (0.5,0.5,0.5) by default, (0.6,0.6,0) for a line path with a circle
  profile and (0.6,0.6,0.6) for circle paths (`LLVolume::generate`); with
  `d = world distance; if (d < 2*factor) d = d*d/(2*factor); d *= PI/3`,
  `tan = round(factor * round(radius,0.01) / round(d,0.01), 0.01)`, LOD 0 if `tan <= 0.03`, 1 if
  `<= 0.06`, 2 if `<= 0.24`, else 3 — for prims, sculpts and meshes alike. Ours keeps prims at high
  detail ~2x too far (wasted triangles) and decimates meshes at about half the official distance.
- [ ] **G3. Path cap face numbers are swapped.** Face 0 is the path-end (+Z) cap in the official
  viewer (`LL_FACE_PATH_BEGIN` gets `TOP_MASK`); ours gives slot 0 to the path-start cap
  (`AV/World/WorldVolumeMeshBuilder.cs` ~272, ~519), so top and bottom textures swap on every box
  and cylinder.
- [ ] **G4. Sculpt maps are read top-down.** Official raw images are bottom-up; flip rows when
  building the sculpt map (`AV/World/SecondLifeAssetMeshDecoder.cs` ~257) and restore the official
  per-quad winding in the builder.
- [ ] **G5. Cut flat profiles lose their corners.** Port `LLProfile::genNGon` (corner points kept,
  lerped begin/end points, the small-polygon scale table, open when `(end-begin)*ang_scale < 0.99`).
- [ ] **G6. The hollow is sampled at the outer profile's fractions.** Port `addHole`: an
  independent ring with its own side count and offset, flat-shaded when the hole is square or
  triangular, with the `createCap` two-pointer triangulation for caps.
- [ ] **G7. Side face numbers are absolute instead of consecutive on cut flat profiles.**
- [ ] **G8. Twisted closed paths are treated as closed.** Official opens the path when
  `twist != twistBegin`, which adds both caps and shifts later face numbers.
- [ ] **G9. Inner (hollow) face U is mirrored per quad**; use the hole vertex's own t.
- [ ] **G10. The profile-begin cut face is wound inward with U mirrored.**
- [ ] **G11. The sculpt grid is one vertex short per axis** (sizes are side counts: 33x33 at full).
- [ ] **G12. Tessellation counts differ**: circle profile `6*detail` sides, half circle
  `floor(3*detail)`, line path `floor(|twistBegin-twist|*3.5*(detail-0.5)) + 2` points, circle path
  `floor(floor(6*detail + twistMag*3.5*(detail-0.5)) * revolutions)` sides.
- [ ] **G13. No degenerate-sculpt placeholder** (area < 0.002 or > 384 becomes a 0.3 m sphere).
- [ ] **G14. `PATH_CIRCLE2` (0x30) is treated as a plain circle.**
- [ ] **G15. Mesh mirror flag negates X only**; official negates the whole position and normal.
- [ ] **G16. Attachment-point offset ignores the parent joint's scale**
  (`AV/World/WorldAttachmentTransforms.cs` ~33; `LLXformMatrix::update` scales a child's position).

- [ ] **G17. LOD ignores `RenderVolumeLODFactor`** (official tiers use 1.125-2.0) and the
  `distance *= (1 - 0.1*F)` factor; expose one factor and apply it in the shared formula (G2).
- [ ] **G18. Remote avatars' worn meshes drop to the lowest LOD beyond 10 m**
  (`MainViewModel.RenderWorld.cs` ~7482 hard-codes 2/5/10 m). Official (`calcLOD` 1536-1568): rigged
  attachments use the camera-to-avatar distance with the avatar's bounding-box diagonal as radius,
  which holds LOD 3 to ~10 m, LOD 2 to ~39 m and LOD 1 to ~78 m. One value per avatar.
- [ ] **G19. Grass species is read from `GenericData[0]`**; official uses the ObjectUpdate State byte
  for grass (`llvograss.cpp` `updateSpecies`), `mData[0]` only for trees.
- [ ] **G20. Mesh faces whose texture entry is plywood lose their texture** (`WorldScene.cs` ~2748,
  ~2832 treat the plywood id as "no override"; blank is `5748decc-...`). Always take the TE texture
  for SL mesh assets.
- [ ] **G21. Fully transparent faces (alpha 0, glow 0) are still built and sorted as blend
  geometry**; official skips them (`llvovolume.cpp` ~5990). Keep them only for the transparent
  highlight overlay.
- [ ] **G22. Draw-distance cull tests the object origin only**; subtract `0.5*|scale|`.
- [ ] **G23. Tree LOD ignores `RenderTreeLODFactor`; grass blade normals are normalised before the
  `z = 0.75` step** (`llvograss.cpp` ~540).
- [ ] **G24. `WorldTextureTransform.Apply` is wrong for glTF transforms** (touch UVs only):
  `offset + R(-r) * (scale * uv)`.
- [ ] **G25. Texture-entry decode failure paints a per-physics-material tint**; fall back to white
  with the default texture.

## A. Avatars

- [ ] **A1. Avatars stay clouds: appearance state is pruned before the avatar enters the scene.**
  `PruneInactiveAvatarStateCore` (`AV/ViewModels/MainViewModel.RenderWorld.cs` ~3448) runs every
  animation tick and deletes appearance for ids not in that tick's forest, while the avatar's scene
  entry is held back up to 300 ms; the simulator does not resend. Fix: prune only after a real
  absence (tens of seconds, and not while the id is pending), and when an avatar has had no
  parameters for 60 s send the `avatartexturesrequest` GenericMessage, as the official viewer's ruth
  timer does.
- [ ] **A2. Rigged attachments blow up into scene-sized walls when the avatar has no published
  pose.** Seen live: a quadruped body rigged to collision volumes drawn as a 15 m wall; `/skeleton`
  lists no pose for that avatar. Rigged slots then use an identity fallback, which leaves the mesh in
  its (often centimetre-scaled) bind space. Fix: find why some avatars never get a pose; never draw a
  rigged batch through an identity palette (use the rest pose).
- [ ] **A3. Bakes that are `IMG_INVISIBLE` count as missing**, so those avatars cloud forever;
  official `isTextureDefined` rejects only the two default ids.
- [ ] **A4. `UpsertRenderAvatarCore` resets `AppearanceLoaded` to true and the parent to 0** on
  every avatar update: clouded avatars flash a body and seated avatars do not follow a moving seat.
- [ ] **A5. Baked textures get no download priority** (official: BOOST_AVATAR_BAKED).
- [ ] **A6. A typed event pump that falls behind dies for the session.**
  `LibFopSLop.Client/EventSubscription.cs` ~95 removes a subscriber whose bounded channel is full and
  `AV/Services/SlSessionService.cs` ~523 only logs `SubscriptionFaulted`. A lost appearance pump
  (capacity 512) clouds every avatar; a lost object pump leaves children without parents. Fix:
  resubscribe and resync on fault (replay observed objects, re-request appearances) or make these
  pumps coalescing. First check live whether `SubscriptionFaulted` fires.
- [ ] **A7. The object disk cache never validates the region CacheID** (`ObjectCache.cs`,
  `ObjectController.cs` ~3326): rows restore on (localId, crc) alone, including a stale parent id.
  Official: `llviewerregion.cpp` ~3043 discards the file when the handshake CacheID differs. Persist
  the CacheID per region and reject restored rows whose parent does not resolve.
- [ ] **A8. One bad face fails the whole mesh** (`AV/World/SecondLifeAssetMeshDecoder.cs` ~381,
  ~437, ~726, ~210). Official `unpackVolumeFacesInternal` skips an empty face (it still consumes its
  material slot), drops a bad triangle, and only rejects a face above 65,535 vertices.
- [ ] **A9. `WorldAvatarArenaResidency.Matches` compares per-batch index counts only**; two batches
  with equal counts that swap order draw with the wrong material. Compare first index or material.
- [ ] **A10. Rigged joint clamp ignores the 110-joint cap** (`WorldAvatarOverlayBuilder.cs` ~1634).
- [ ] **A11. Self attachments can lose their parent during a crossing**: the avatar root maps its
  scene id with the current region handle while its attachments map with their own region handle
  (`MainViewModel.RenderWorld.cs`, S0 follow-up).
- [ ] **A12. Per-message scene capture in `ApplyAvatarAppearanceCore`** (~2690; use `TryGetObject`)
  and a per-vertex bind-shape inverse in `AddObjectMesh` (`SecondLifeSceneGeometry.cs` ~3437).

## T. Textures

- [ ] **T1. A failed download or decode is cached as null for the session.** Remove the entry and
  retry with backoff (5 s, 15 s, 60 s).
- [ ] **T2. The 45 s texture timeout also covers queue wait and decode**, so a decode starved during
  login is cancelled; scope the timeout to the fetch.
- [ ] **T3. Normal, specular and ORM maps are block-compressed with a luminance-endpoint encoder**,
  which facets lighting; upload those uncompressed.
- [ ] **T4. Bakes and world textures share one cache key**; key by (id, isBake).
- [ ] **T5. sRGB is decoded in the shader after filtering and mips are box-filtered in gamma
  space**; use sRGB internal formats where ANGLE allows.
- [ ] **T6. JPEG2000 streams with 1, 2 or 5 components** may lose alpha or throw (suspicion).

## L. Lighting, shading and frame composition

The official viewer has two looks per sky (`llsettingsvo.cpp` ~810): *classic* when the sky has no
`reflection_probe_ambiance` (lighting composed in sRGB space, no tone map, no exposure) and
*probe-ambiance* otherwise (linear lighting, exposure, ACES at mix 0.7). We implement neither and do
not read `reflection_probe_ambiance` or the sky `gamma`.

- [ ] **L1. Sun and ambient use an invented model** (flat, low contrast, blue cast). Port
  `calcAtmosphericVars`: `sunlight *= exp(-light_atten / max(1e-6, lightnorm.y))`,
  `amblit = pow(ambient + (1-ambient)*cloud_shadow*0.5, 0.9) * 0.57`, the `ambientLighting()`
  normal term, and the `softenLightF` composition (classic: `sunlit *= 1.35`, `da = pow(da,1.2)`,
  `srgb_to_linear(irradiance*0.9 + linear_to_srgb(min(da,scol)) * sunlit * 0.7)`, final `*1.1`;
  otherwise `irradiance + min(da,scol)*sunlit`). New uniforms: sunlit, amblit, classic mode, probe
  ambiance. Drop the haze-coefficient gradient as an ambient source.
- [ ] **L2. The default sky is not the official sky.** Make the existing `skyF` port the default;
  remove its in-shader exposure and tone map; fix the double square root (`1 - T^0.25`) and the
  `+vec3(0,50,0)` eye offset; output `clamp(color,0,1)` for classic skies and
  `srgbToLinear(color) * 2*sqrt(gamma)` for probe-ambiance skies.
- [ ] **L3. Tone mapping does not follow the per-sky rule.** HDR target on by default where RGBA16F
  exists; tone-map mix 0 with exposure 1 for classic skies plus `legacyGamma`
  (`1 - pow(1 - c, gamma)`) after the sRGB encode; ACES at 0.7 for probe-ambiance skies; exact sRGB
  transfer instead of pow 2.2.
- [ ] **L4. Bloom is a brightness threshold; official glow comes only from per-face glow and PBR
  emissive.** Remove the `baseColor * uGlow` surface term and feed the blur from glow only.
- [ ] **L5. PBR image-based specular and F0 are wrong** (metals near black, ORM multiplied into F0).
  `specularColor = mix(vec3(0.04), base, metallic)`, `diffuseColor = base*(1-0.04)*(1-metallic)`,
  environment term `radiance * (specularColor*A + B) * ao` with the analytic environment BRDF, sun
  term times 3.0, `ao` on both IBL terms.
- [ ] **L6. Legacy shiny (low/medium/high) does nothing.** Table `{0, 0.25, 0.5, 0.75}` sets
  glossiness, specular colour and environment intensity; implement `applyGlossEnv` and
  `applyLegacyEnv` against the probe cube.
- [ ] **L7. Legacy specular exponent is cubed** (official `g*g*368`) and the specular colour is not
  linearised.
- [ ] **L8. Local lights are too small and too dim**: upload `radius*1.5` and `falloff*0.5`; legacy
  faces `color*nl*atten*albedo` (no 1/PI, no Fresnel); PBR faces times 3.25; no cutoff rejection.
- [ ] **L9. With anti-aliasing None or SMAA the post pass drops bloom and SSAO**
  (`finalColor = rgbM`).
- [ ] **L10. SSAO darkens direct light, fullbright and emissive**; official applies it to ambient
  irradiance only.
- [ ] **L11. Fog lacks `sky_hdr_scale` and the night light factors differ.**
- [ ] **L12. Legacy "emissive mask" alpha mode is mapped to opaque.**
- [ ] **L13. Water waves and sun glint are approximations** (three official wave samples, PBR glint).
- [ ] **L14. Suspicions to check:** normal-map green channel with flipped V; FXAA running on linear
  HDR before the tone map; ambient double counting in the default probe capture; legacy materials
  without a specular map should use the shiny table; spot cone edge; four shadow cascades with
  `min(da, scol)`.

## Notes for agents

- Tick items here as they land, with one line on how they were verified.
- The regression baselines under `tools/` are pinned images; lighting and geometry fixes legitimately
  change them. Re-save only after looking at the new images.
