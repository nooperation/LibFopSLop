> Archived 2026-12-16: completed work log, kept for history (measurements, rejected approaches,
> verification notes). Items still open on that date were moved to `../../parity-todo.md`.

# Rendering and scene parity todo (audits of 2026-12-15 and 2026-12-16)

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
- [x] **S1. Orphans are drawn in the region frame.** A child, attachment or seated avatar whose
  parent has not arrived is treated as a root, so it renders near region (0,0,0) with only its local
  rotation. Ours: `SecondLifeCoordinates.ResolveRigidTransform` (`AV/World/SecondLifeSceneGeometry.cs`
  ~439), `WorldSnapshotIndex.TransformCache.TryComputeRigid` (~103), `WorldScene`
  `ResolveRigidRenderTransformLocked` (~977) and `MarkObjectStaticCellsLocked` (~2000). Official:
  `OFF/newview/llviewerobjectlist.cpp` `orphanize` (hides with FORCE_INVISIBLE) and `findOrphans`
  (re-parents and shows when the parent arrives). Fix: compute "parent chain complete" in the scene
  and exclude incomplete objects from the static partition, the dynamic build, picking, lights and
  probes; when a parent is added, dirty its children's cells.
  Done: `WorldSnapshotIndex.IsOrphan` (orphan set computed once per snapshot index) hides orphans from the flat, dynamic and static-cell builds, so they get no geometry, picks, lights, probes or particles; the scene no longer marks fallback cells, and a parent add re-marks its children's resolved cells. Verified by `WorldSceneParityTests.OrphansAreHiddenFromBuildsUntilTheirParentArrives` and `OrphanDetectionCoversMissingAncestorsAndCycles`; three cell-marking tests updated.
- [x] **S2. Parent->children index is dropped when a parent is removed.** `WorldScene.Remove`
  (~2191) deletes `_childIdsByParentLocalId[removed.LocalId]` while the children stay in the scene,
  and nothing rebuilds it; afterwards attachments drop out of the avatar forest, child cells are not
  invalidated and children stay static while their root moves (linksets tear apart). Fix: keep the
  list until its children are removed or re-parented (or rebuild it when a parent is added), and only
  touch it when `_objectIdsByLocalId` maps that id to the removed object; same for the local-id
  rename branch of `TrackParentLocked`.
  Done: `Remove` keeps the list (it is keyed by the children's declared ParentLocalId), and the local-id rename branch no longer moves or overwrites lists. Verified by `RemovingAParentKeepsTheChildIndexSoAReturningParentFindsItsChildren` and `ALocalIdChangeDoesNotStealTheChildrenListOfTheNewId`.
- [x] **S3. Terse TextureEntry keeps its 4-byte length prefix.** `TryReadSceneDeltas`
  (`LibFopSLop.Protocol/Wire/SimMessages.AttachmentObjects.cs` ~400) stores the raw field, the
  decode throws and the object falls back to one plain colour; the bad entry is also written to the
  object cache. Official: `LLVOVolume::processUpdateMessage` (terse branch) reads an S32 length
  first. Fix: when the field is >= 4 bytes and the little-endian int32 at 0 is in
  `[0, length - 4]`, store the slice after it; otherwise empty. Update the synthetic tests to send
  the prefix and bump the object cache `FormatVersion`.
  *Done:* `TerseTextureEntry` strips the S32 prefix (bad/zero length = no change); object cache `FormatVersion` 2. Verified by `TerseTextureEntryIsReadAfterItsS32LengthPrefix` and the terse TE tests, whose helper now sends the prefix.
- [x] **S4. Every terse-updated prim spins forever.** `U16ToFloat` (same file ~410) has no zero
  snap, so an encoded zero decodes to about -0.001 and `AdvanceMovingObjectMotion`
  (`WorldScene` ~1054) treats it as spinning; the object also stays on the dynamic mesh. Official:
  `llquantize.h` `U16_to_F32` snaps `|v| < range/65535` to zero; `applyAngularVelocity` spins only
  above `0.00001` squared magnitude. Fix both sides.
  *Decode side done:* `U16ToFloat`/`U8ToFloat` snap |v| < range/65535 (255) to zero, also used by the packed terse quaternion; `QuantizedZeroDecodesToExactlyZero`.
  *Viewer side done:* `AdvanceMovingObjectMotion` spins only above `SpinThresholdSquared = 0.00001` (`QuantisationNoiseAngularVelocityDoesNotSpin`).
- [x] **S5. ObjectUpdateCompressed drops texture animation and new-format particles.**
  `ReadCompressedObjectDetails` stops after the texture entry. Official
  (`OFF/newview/llvovolume.cpp` ~486-533): flag `0x40` = S32 length + 16 bytes of texture animation
  (absent flag clears it); flag `0x400` = `[S32 sysSize][sys][S32 partSize][part]`.
  *Done:* volume rows read the TE, then 0x40 (S32 + 16 bytes; other sizes = stopped, absent = cleared), then 0x400 (`SimParticles.TryDecode` on the PSBlock bytes; failure removes the source). Verified by `CompressedNewFormatParticlesFollowTheTextureAnimation` and the updated texture-animation test.
- [x] **S6. Trees and grass sent compressed are invisible.** The non-prim branch (~269-286) never
  sets `Pcode` or reads the species byte (flag `0x2`).
  *Done:* every pcode now goes through the generic compressed tail (species/scratchpad, text, media, particles, extra params, sound, NV) with `Pcode` set; only pcode 9 reads the volume tail. Grass species stays the State byte. Verified by `CompressedTreesAndGrassCarryPcodeSpeciesAndState`.
- [x] **S7. Cache-miss bookkeeping can drop objects for good.** `ObjectController` ~3305 abandons the
  rest of a cached-update packet once 4096 requests are tracked (global, never expiring) and ~3361
  never re-requests a row already tracked, even after a failed send. Fix: timestamp entries,
  re-request after ~5 s, evict the oldest instead of breaking, drop a batch's entries when its send
  throws.
  *Done:* `_cachedRequests` stores a TimeProvider timestamp; rows unanswered after 5 s are re-requested, a full table evicts expired (else the oldest) entries instead of breaking, and rows whose send throws are forgotten. Verified by `CacheMissesAreRetriedEvictedAndForgottenWhenTheSendFails`.
- [x] **S8. Compressed scratchpad (flag 0x1) is parsed 4 bytes short** (`unpackU32(size)` then a
  length-prefixed binary block), misaligning everything after it.
  *Done:* flag 0x1 reads U32 size, then S32 length + bytes. Verified by `CompressedScratchpadIsSizeThenBinaryBlock` (text after it decodes).
- [x] **S9. `SimTextureEntries.Decode` is stricter than `LLPrimitive::parseTEMessage`.** It throws
  when the material-id section is absent and on trailing bytes; used for avatar bakes, so a throw
  means a cloud. Read glow unterminated, leave materials zero when absent, ignore trailing data.
  *Done:* `Decode` mirrors parseTEMessage: truncate to 4095, append a zero, need value+1 bytes, unterminated lists end, absent/short materials = zero, trailing bytes ignored. Verified by `TextureEntryDecodeIsAsLenientAsParseTEMessage`.
- [x] **S10. llTargetOmega rotation snaps back on unrelated updates.** Official
  (`llviewerobject.cpp` ~2372) re-applies the accumulated spin when omega is unchanged on a
  non-physical object. Keep a per-object accumulated spin quaternion in the scene.
  Done: per-object `SpinState` (simulator rotation + accumulated spin) in `WorldScene`; an update repeating the simulator rotation re-applies the spin, a new rotation (or an omega change on a physical object) resets it. Verified by `TargetOmegaSpinSurvivesUpdatesThatRepeatTheSimulatorRotation` and `PhysicalObjectsResetTheSpinWhenOmegaChanges`.
- [x] **S11. Stale transform kept across a re-parent.** `ObjectController` ~3120 `transformIsOlder`
  keeps the previous position even when the row's parent differs (another coordinate frame).
  *Done:* a full row whose parent differs from the stored one always takes its own transform (null when absent). Verified by `ReparentingFullUpdateReplacesANewerTerseTransform`.
- [x] **S12. A malformed RenderMaterial extra param rejects the whole full-update packet**
  (`SimExtraParams.cs` ~290); skip that one param instead.
  *Done:* a malformed RenderMaterial param is skipped; other params still apply. Verified by `MalformedRenderMaterialParameterOnlyDropsThatParameter`.
- [x] **S13. Terse updates ignore the State byte** (official sets the attachment state from it).
  *Done:* `SimSceneDelta.AttachmentState` from the State byte, applied on every terse row. Verified by `TerseUpdatesApplyTheStateByteAsTheAttachmentState`.
- [x] **S14. Full ObjectUpdate ObjectData of 48/32/16 bytes is not decoded** (other grids only).
  *Done:* 32/48-byte (U16) and 16-byte (U8) ObjectData decode with the old viewer ranges (256 m region assumed, Z -256..4096, motion +/-256). Verified by `QuantizedFullUpdateObjectDataIsDecoded`.
- [x] **S15. A prepared static build can be overwritten before the render thread consumes it**
  (`AV/Controls/WorldViewport.cs` ~6351 gate does not test `_pendingStaticBuild`); the next build
  then marks those cells reused and the GPU keeps older geometry. Suspicion, cheap to close.
  The build gate also waits on `_pendingStaticBuild`; build plus full test suite, fixture render.
- [x] **S16. Motion-tolerant basis reuse** (up to 0.5 s) lags flexible/animated/animesh prims under a
  moving root; refuse reuse when a mover or descendant is one of those.
  Done: motion frames that move a flexible/rigged/glTF-animated prim or a root carrying one bump a counter that blocks the dynamic build's motion-tolerant reuse (the overlay's reuse is unaffected). Verified by `DynamicBasisIsNotReusedWhileAMovingRootCarriesAFlexiblePrim`.
- [x] **S17. Static cell buffer pool / arena lifetime (suspicion).** A reader holding an older
  mesh's packed vertices, or a pass drawing a freed arena range, would show garbage geometry. Rule
  out with `staticAssemblyPool` off and `staticArenaUploads` off; add an assertion or generation tag.
  Investigated: retire/release ordering in `StaticCellBufferPool`/`StaticAssemblyReleaseSchedule` is sound (arrays retired at S are released only after a build newer than S has been activated on top and all uploads drained; out-of-order activations reset). Added a cheap guard in `WorldStaticCellCache`: a published assembly holding a pooled array is counted, and a retire while another cell still references the array is refused and counted, in `AssemblyPoolLifetimeViolations` (Debug.Fail in debug). `StaticCellRebuildsNeverPublishPooledArrays` passes. The counter is exposed as `meshBuilds.staticAssembly.lifetimeViolations`. *Live 2026-12-16 (Ahern):* pool+arena on, off (two forced rebuilds) and back on (two rebuilds) give identical geometry at a fixed camera pose, with no garbage triangles and 0 violations across 25 releases.

## G. Geometry

- [x] **G1. Volume, sculpt and mesh LOD measure distance to the parent-relative position.** Every
  linkset child and worn prim gets the lowest detail (6-sided cylinders, 8x8 sculpts) unless the
  camera is near the region origin. Ours: `SelectVolumeLod` / `SelectMeshLod`
  (`SecondLifeSceneGeometry.cs` ~483, ~598). Official: `LLVOVolume::calcLOD` uses the drawable's
  world distance; worn volumes use the avatar's distance; HUD attachments are always LOD 3. Fix:
  pass a world position (the bucket origin is already computed at the call sites).
  Done: prims and sculpts measure from their resolved world position (static cells: the bucket origin; dynamic: the world position), worn volumes from the wearer's root; meshes already got world positions from the caller. Verified by `LinkedChildLodUsesItsWorldPositionNotTheParentRelativeOne` (flat and static-cell builds).
- [x] **G2. LOD radius and thresholds differ from `calcLOD`.** Official radius is
  `|bias * scale|` with bias (0.5,0.5,0.5) by default, (0.6,0.6,0) for a line path with a circle
  profile and (0.6,0.6,0.6) for circle paths (`LLVolume::generate`); with
  `d = world distance; if (d < 2*factor) d = d*d/(2*factor); d *= PI/3`,
  `tan = round(factor * round(radius,0.01) / round(d,0.01), 0.01)`, LOD 0 if `tan <= 0.03`, 1 if
  `<= 0.06`, 2 if `<= 0.24`, else 3 — for prims, sculpts and meshes alike. Ours keeps prims at high
  detail ~2x too far (wasted triangles) and decimates meshes at about half the official distance.
  Done: one shared `WorldMeshBuilder.VolumeLodTangent`/`ComputeVolumeLod` with the official radius bias, ramp, PI/3 and 0.01 rounding for prims, sculpts and meshes (mesh hysteresis kept, now in tangent space). Verified by `LodRadiusUsesTheOfficialScaleBias`, `LodFormulaFollowsCalcLodIncludingTheFactorTerms`; four LOD tests updated to the official maths.
- [x] **G3. Path cap face numbers are swapped.** Face 0 is the path-end (+Z) cap in the official
  viewer (`LL_FACE_PATH_BEGIN` gets `TOP_MASK`); ours gives slot 0 to the path-start cap
  (`AV/World/WorldVolumeMeshBuilder.cs` ~272, ~519), so top and bottom textures swap on every box
  and cylinder.
  Done: LLProfile face order ported (path-begin cap = TOP from the last path row is face 0); `WorldVolumeMeshBuilderTests.BoxFaceZeroIsThePathBeginTopCap`.
- [x] **G4. Sculpt maps are read top-down.** Official raw images are bottom-up; flip rows when
  building the sculpt map (`AV/World/SecondLifeAssetMeshDecoder.cs` ~257) and restore the official
  per-quad winding in the builder.
  Done: `DecodeSculptMap` stores rows bottom-up, builder uses official createSide winding; `SculptMapIsStoredBottomUp`, `SculptSideTrianglesFaceOutward` (updated to +Z).
- [x] **G5. Cut flat profiles lose their corners.** Port `LLProfile::genNGon` (corner points kept,
  lerped begin/end points, the small-polygon scale table, open when `(end-begin)*ang_scale < 0.99`).
  Done: `LLProfile::genNGon` port (lerped begin/end, table scale, open rule); `CutBoxNumbersItsKeptSidesConsecutivelyAndKeepsCorners`.
- [x] **G6. The hollow is sampled at the outer profile's fractions.** Port `addHole`: an
  independent ring with its own side count and offset, flat-shaded when the hole is square or
  triangular, with the `createCap` two-pointer triangulation for caps.
  Done: `addHole` ring + `createCap` two-pointer triangulation; `HollowBoxAddsTheInnerFaceBeforeTheBottomCap`, winding theory test.
- [x] **G7. Side face numbers are absolute instead of consecutive on cut flat profiles.**
  Done: consecutive `addFace` numbering; `CutBoxNumbersItsKeptSidesConsecutivelyAndKeepsCorners`.
- [x] **G8. Twisted closed paths are treated as closed.** Official opens the path when
  `twist != twistBegin`, which adds both caps and shifts later face numbers.
  Done: `twist != twistBegin` opens the path; `TwistedTorusOpensItsPathAndAddsBothCaps`.
- [x] **G9. Inner (hollow) face U is mirrored per quad**; use the hole vertex's own t.
  Done: inner U is the hole vertex t (scaled by hollow); `HollowCircleInnerFaceUsesTheHoleVertexTextureCoordinate`.
- [x] **G10. The profile-begin cut face is wound inward with U mirrored.**
  Done: END faces via createSide (wrap index, ss 0/1); `ProfileBeginCutFacesOutOfTheSolid`, `ProfileCutUvsFollowThePath...` (updated).
- [x] **G11. The sculpt grid is one vertex short per axis** (sizes are side counts: 33x33 at full).
  Done: official sculpt path/profile generation gives 33x33 at full detail; `FullDetailSculptGridIsThirtyThreeByThirtyThree`.
- [x] **G12. Tessellation counts differ**: circle profile `6*detail` sides, half circle
  `floor(3*detail)`, line path `floor(|twistBegin-twist|*3.5*(detail-0.5)) + 2` points, circle path
  `floor(floor(6*detail + twistMag*3.5*(detail-0.5)) * revolutions)` sides.
  Done: LLProfile/LLPath::generate counts and split; `LowestDetailCylinderUsesSixSidesAndTheSmallPolygonScale`.
- [x] **G13. No degenerate-sculpt placeholder** (area < 0.002 or > 384 becomes a 0.3 m sphere).
  Done: area test (detail > 1) and 0.3 m sphere placeholder; `DegenerateSculptBecomesTheSpherePlaceholder`.
- [x] **G14. `PATH_CIRCLE2` (0x30) is treated as a plain circle.**
  Done: PATH_CIRCLE2 genNGon + X toggle; `PathCircle2DiffersFromACirclePath`.
- [x] **G15. Mesh mirror flag negates X only**; official negates the whole position and normal.
  Helper `SecondLifeAssetMeshDecoder.ApplyMeshSculptFlags`/`MeshSculptFlagsReverseWinding` added and tested (`MeshMirrorNegatesTheWholePositionAndNormal`); left: `SecondLifeSceneGeometry.AddObjectMesh` (~3418) must call it instead of negating X only (other agent's file).
  *Wired:* `AddObjectMesh` calls `ApplyMeshSculptFlags` (whole position/normal negated, as `unpackVolumeFacesInternal`).
- [x] **G16. Attachment-point offset ignores the parent joint's scale**
  (`AV/World/WorldAttachmentTransforms.cs` ~33; `LLXformMatrix::update` scales a child's position).
  Done: attachment-point offset scaled by the joint's LocalScales; `AttachmentPointOffsetIsScaledByTheParentJoint`, updated `AttachmentTransformFollowsThePosedBone`.

- [x] **G17. LOD ignores `RenderVolumeLODFactor`** (official tiers use 1.125-2.0) and the
  `distance *= (1 - 0.1*F)` factor; expose one factor and apply it in the shared formula (G2).
  Done in the formula: `RenderVolumeLodFactor` (default 1.0 as in settings.xml) scales the tangent, the ramp and `distance *= 1 - 0.1*F`. Left: `MainViewModel` must publish the user setting to `WorldMeshBuilder.RenderVolumeLodFactor` (mesh asset LOD requests read it; prim builds already get the viewport factor); FOV-zoom term not ported.
  *Wired:* `MainViewModel` publishes `WorldVolumeLodBias` to `WorldMeshBuilder.RenderVolumeLodFactor` at startup and on change. FOV-zoom term still not ported.
- [x] **G18. Remote avatars' worn meshes drop to the lowest LOD beyond 10 m**
  (`MainViewModel.RenderWorld.cs` ~7482 hard-codes 2/5/10 m). Official (`calcLOD` 1536-1568): rigged
  attachments use the camera-to-avatar distance with the avatar's bounding-box diagonal as radius,
  which holds LOD 3 to ~10 m, LOD 2 to ~39 m and LOD 1 to ~78 m. One value per avatar.
  *Done:* `WorldAvatarLodSelector.SelectRiggedAttachmentLod` (official formula, RenderVolumeLODFactor) used
  for every remote avatar; the extents diagonal is estimated from height. `WorldAvatarParityTests`.
- [x] **G19. Grass species is read from `GenericData[0]`**; official uses the ObjectUpdate State byte
  for grass (`llvograss.cpp` `updateSpecies`), `mData[0]` only for trees.
  Helper `WorldFoliageSpecies.SpeciesByte(shape, state, genericData)` added and tested. Left: `MainViewModel.RenderWorld.cs` (~9138) must call it with `worldObject.AttachmentState ?? 0`.
  *Wired:* `ToRenderObject` uses `WorldFoliageSpecies.SpeciesByte(shape, AttachmentState, GenericData)`.
- [x] **G20. Mesh faces whose texture entry is plywood lose their texture** (`WorldScene.cs` ~2748,
  ~2832 treat the plywood id as "no override"; blank is `5748decc-...`). Always take the TE texture
  for SL mesh assets.
  No bug for SL mesh: their assets carry no material definitions, so `ComposeMeshMaterials` returns the TextureEntry list (plywood included) as-is; only glTF assets compose. Pinned by `SecondLifeMeshFacesKeepAPlywoodTextureEntryTexture`.
- [x] **G21. Fully transparent faces (alpha 0, glow 0) are still built and sorted as blend
  geometry**; official skips them (`llvovolume.cpp` ~5990). Keep them only for the transparent
  highlight overlay.
  `WorldSurfaceMaterial.IsFullyTransparent` added (blend, alpha 0, glow 0, not water/invisiprim), tested. Left: the viewport must skip such batches in the colour and shadow passes (like `WaterExclusion`) and keep them for the Highlight Transparent overlay; geometry stays in pick tables, which matches the official special-cursor picking.
  *Wired:* `BatchCullEntry.InvisibleFlag` (from `IsFullyTransparent`) skips those batches in the scene scan; the transparent-highlight overlay still draws them and they stay pickable.
- [x] **G22. Draw-distance cull tests the object origin only**; subtract `0.5*|scale|`.
  Done: `IsBeyondDrawDistance` culls by horizontal distance minus `0.5*|scale|` in the dynamic and static-cell builds (square root only past the origin test). Verified by `DrawDistanceCullUsesTheBoundingSphere`.
- [x] **G23. Tree LOD ignores `RenderTreeLODFactor`; grass blade normals are normalised before the
  `z = 0.75` step** (`llvograss.cpp` ~540).
  Grass normal fixed (`GrassNormalTakesZBeforeNormalising`); `WorldFoliageMeshBuilder.SelectTreeLod(scale, variant, distance, treeLodFactor, volumeLodFactor)` added and tested; left: `SecondLifeSceneGeometry.SelectTreeLod` call sites must use it with a RenderTreeLODFactor setting (default 0.5).
  *Wired:* `WorldMeshBuilder.SelectTreeLod` delegates to `WorldFoliageMeshBuilder.SelectTreeLod` with `DefaultTreeLodFactor` 0.5 (official default tiers) and the volume factor; foliage test updated.
- [x] **G24. `WorldTextureTransform.Apply` is wrong for glTF transforms** (touch UVs only):
  `offset + R(-r) * (scale * uv)`.
  Done: `WorldTextureTransform.ApplyGltf` (`offset + R(-r) * (scale * uv)`, textureUtilV.glsl) is used by `SurfaceToTexture` for non-legacy transforms. Verified by `GltfTextureTransformMatchesKhrTextureTransform`.
- [x] **G25. Texture-entry decode failure paints a per-physics-material tint**; fall back to white
  with the default texture.
  `WorldSurfaceMaterial.TextureEntryDecodeFallback` (white, default texture) added. Left: `MainViewModel.DecodeFaceMaterials` (~9290, ~9308) must use it instead of `fallbackColor`.
  *Wired:* `DecodeFaceMaterials` uses `TextureEntryDecodeFallback` for empty and undecodable entries.

## A. Avatars

- [x] **A1. Avatars stay clouds: appearance state is pruned before the avatar enters the scene.**
  `PruneInactiveAvatarStateCore` (`AV/ViewModels/MainViewModel.RenderWorld.cs` ~3448) runs every
  animation tick and deletes appearance for ids not in that tick's forest, while the avatar's scene
  entry is held back up to 300 ms; the simulator does not resend. Fix: prune only after a real
  absence (tens of seconds, and not while the id is pending), and when an avatar has had no
  parameters for 60 s send the `avatartexturesrequest` GenericMessage, as the official viewer's ruth
  timer does. *Done in code:* prune after 60 s absence (1 Hz scan); raw AvatarAppearance kept and re-applied
  when an avatar re-enters without decoded state; early-appearance re-request; ruth timer 60/120 s via
  `RequestAvatarTexturesAsync`. Left: live check of the five clouded neighbour avatars.
  *Live 2026-12-16 (Ahern):* the last 4 clouded avatars had a null head bake (agents that never bake). Official `isTextureDefined` treats null as defined, so `IsBakeDefined` now does too and a null bake needs no download; 13/13 avatars render (new `/avatars` `cloudReason` field). Ruth timers fired (4 requests), 0 subscription faults.
- [~] **A2. Rigged attachments blow up into scene-sized walls when the avatar has no published
  pose.** Seen live: a quadruped body rigged to collision volumes drawn as a 15 m wall; `/skeleton`
  lists no pose for that avatar. Rigged slots then use an identity fallback, which leaves the mesh in
  its (often centimetre-scaled) bind space. Fix: find why some avatars never get a pose; never draw a
  rigged batch through an identity palette (use the rest pose). *Done in code:* the tick ranked proxies over
  all avatars while the overlay ranks visible in-range ones, and stride/cone gates also skipped first poses;
  never-posed avatars now bypass those gates, and the slot fallback is the default-skeleton rest pose.
  Left: live check with the quadruped.
  *Live 2026-12-16:* 12 first-pose bypasses, no walls seen at the Ahern corner; the quadruped owner was not present, so the specific case is unconfirmed.
- [x] **A3. Bakes that are `IMG_INVISIBLE` count as missing**, so those avatars cloud forever;
  official `isTextureDefined` rejects only the two default ids. *Done:* `IsBakeDefined`; an invisible bake also
  counts as loaded. `WorldAvatarParityTests`.
- [x] **A4. `UpsertRenderAvatarCore` resets `AppearanceLoaded` to true and the parent to 0** on
  every avatar update: clouded avatars flash a body and seated avatars do not follow a moving seat.
  *Done:* AppearanceLoaded is carried; the parent stays 0 (roots are region-frame), and the animation pump
  re-places seated peers from the seat's scene transform each tick. Live check of a moving seat pending.
- [x] **A5. Baked textures get no download priority** (official: BOOST_AVATAR_BAKED). *Done:* bakes queue at
  priority -1, ahead of every world texture.
- [x] **A6. A typed event pump that falls behind dies for the session.**
  `LibFopSLop.Client/EventSubscription.cs` ~95 removes a subscriber whose bounded channel is full and
  `AV/Services/SlSessionService.cs` ~523 only logs `SubscriptionFaulted`. A lost appearance pump
  (capacity 512) clouds every avatar; a lost object pump leaves children without parents. Fix:
  resubscribe and resync on fault (replay observed objects, re-request appearances) or make these
  pumps coalescing. First check live whether `SubscriptionFaulted` fires. *Done in code:* viewer pumps use
  `BufferOnOverflow` (ordered, never dropped below 262k); a fault resubscribes and resyncs objects,
  avatars and appearances; counters in the avatar memory diagnostics (`/memory` avatars). *Live 2026-12-16 (Ahern):* after a 150 s login settle, subscriptionFaults/resubscriptions/overflowedEvents are all 0, so the overflow buffer absorbs the login burst.
- [x] **A7. The object disk cache never validates the region CacheID** (`ObjectCache.cs`,
  `ObjectController.cs` ~3326): rows restore on (localId, crc) alone, including a stale parent id.
  Official: `llviewerregion.cpp` ~3043 discards the file when the handshake CacheID differs. Persist
  the CacheID per region and reject restored rows whose parent does not resolve.
  *Done:* `IObjectCacheStore.HasEntries(handle, cacheId)` binds the handshake CacheID (main and neighbour circuits); a different id drops the region rows before the reply; the file stores the id (`FormatVersion` 2). A restored row whose parent is neither live nor cached is requested (`Contains`). Verified by `RowsStoredUnderAnotherRegionCacheIdAreDiscarded` and `CachedRowsWhoseParentCannotResolveAreRequested`.
- [x] **A8. One bad face fails the whole mesh** (`AV/World/SecondLifeAssetMeshDecoder.cs` ~381,
  ~437, ~726, ~210). Official `unpackVolumeFacesInternal` skips an empty face (it still consumes its
  material slot), drops a bad triangle, and only rejects a face above 65,535 vertices.
  Done: empty/malformed faces skipped (slot consumed), bad triangles dropped, only >65535 vertices fails; `OneBadMeshFaceDoesNotFailTheMesh`.
- [x] **A9. `WorldAvatarArenaResidency.Matches` compares per-batch index counts only**; two batches
  with equal counts that swap order draw with the wrong material. Compare first index or material.
  *Done in the residency:* batches carry an optional material and reuse requires it to match (tested).
  Left: `WorldViewport.RemoteAvatars.cs` ~384 must pass `batch.Material` (not in this area's files).
  *Wired:* `WorldViewport.RemoteAvatars` passes `batch.Material` into `WorldAvatarBatchRange`.
- [x] **A10. Rigged joint clamp ignores the 110-joint cap** (`WorldAvatarOverlayBuilder.cs` ~1634).
  *Done:* clamp to min(joints, 110) - 1, as LLSkinningUtil.
- [x] **A11. Self attachments can lose their parent during a crossing**: the avatar root maps its
  scene id with the current region handle while its attachments map with their own region handle
  (`MainViewModel.RenderWorld.cs`, S0 follow-up). *Done:* the self root maps with the entity's region handle.
- [x] **A12. Per-message scene capture in `ApplyAvatarAppearanceCore`** (~2690; use `TryGetObject`)
  and a per-vertex bind-shape inverse in `AddObjectMesh` (`SecondLifeSceneGeometry.cs` ~3437).
  *Done:* keyed `TryGetObject`; the inverse-transpose is computed once per mesh.

## T. Textures

- [x] **T1. A failed download or decode is cached as null for the session.** Remove the entry and
  retry with backoff (5 s, 15 s, 60 s). *Done:* failures are dropped and retried on request/demand (bakes up
  to 5 times on the sweep), results published via TextureUpgraded. `WorldTextureRetryTests`.
- [x] **T2. The 45 s texture timeout also covers queue wait and decode**, so a decode starved during
  login is cancelled; scope the timeout to the fetch. *Done:* only the (range) fetch is bounded.
- [x] **T3. Normal, specular and ORM maps are block-compressed with a luminance-endpoint encoder**,
  which facets lighting; upload those uncompressed.
  Data-map ids are collected per frame and upload RGBA while resident (BC only after release);
  unit-tested (`WorldViewportLightingTests`).
- [x] **T4. Bakes and world textures share one cache key**; key by (id, isBake). *Done:* in memory and on disk. `WorldTextureRetryTests`.
- [x] **T5. sRGB is decoded in the shader after filtering and mips are box-filtered in gamma
  space**; use sRGB internal formats where ANGLE allows.
  *Closed, matches official:* the official viewer uploads world textures as RGBA8 and calls
  `srgb_to_linear` after the fetch (`pbropaqueF.glsl:73,104`, `materialF.glsl:314`); only cube maps use
  `GL_SRGB8_ALPHA8` (`llcubemap.cpp:84`). Switching formats would change filtering relative to the
  official viewer. sRGB formats stay an option only as a mobile ALU saving, behind a capability check.
- [x] **T6. JPEG2000 streams with 1, 2 or 5 components** may lose alpha or throw (suspicion).
  *Done:* 1/2/5+ component streams decode with the official channel mapping (L, LA, first four).
  `Jpeg2000ComponentTests`.

## L. Lighting, shading and frame composition

The official viewer has two looks per sky (`llsettingsvo.cpp` ~810): *classic* when the sky has no
`reflection_probe_ambiance` (lighting composed in sRGB space, no tone map, no exposure) and
*probe-ambiance* otherwise (linear lighting, exposure, ACES at mix 0.7). We implement neither and do
not read `reflection_probe_ambiance` or the sky `gamma`.

- [x] **L1. Sun and ambient use an invented model** (flat, low contrast, blue cast). Port
  `calcAtmosphericVars`: `sunlight *= exp(-light_atten / max(1e-6, lightnorm.y))`,
  `amblit = pow(ambient + (1-ambient)*cloud_shadow*0.5, 0.9) * 0.57`, the `ambientLighting()`
  normal term, and the `softenLightF` composition (classic: `sunlit *= 1.35`, `da = pow(da,1.2)`,
  `srgb_to_linear(irradiance*0.9 + linear_to_srgb(min(da,scol)) * sunlit * 0.7)`, final `*1.1`;
  otherwise `irradiance + min(da,scol)*sunlit`). New uniforms: sunlit, amblit, classic mode, probe
  ambiance. Drop the haze-coefficient gradient as an ambient source.
  Ported with the RenderSkySunlightScale/AmbientScale 1.5 factors; uAmblit/uLightModel uniforms; unit tests for amblit/sunlit; fixture rendered.
- [x] **L2. The default sky is not the official sky.** Make the existing `skyF` port the default;
  remove its in-shader exposure and tone map; fix the double square root (`1 - T^0.25`) and the
  `+vec3(0,50,0)` eye offset; output `clamp(color,0,1)` for classic skies and
  `srgbToLinear(color) * 2*sqrt(gamma)` for probe-ambiance skies.
  skyF port is the default (dome ray, T^0.25, x2 clamp 0..5, optics before the doubling); sky_hdr_scale uniform; shader tests; fixture rendered.
- [x] **L3. Tone mapping does not follow the per-sky rule.** HDR target on by default where RGBA16F
  exists; tone-map mix 0 with exposure 1 for classic skies plus `legacyGamma`
  (`1 - pow(1 - c, gamma)`) after the sRGB encode; ACES at 0.7 for probe-ambiance skies; exact sRGB
  transfer instead of pow 2.2.
  HDR on by default (settings migration); per-sky display transform with legacyGamma; auto-exposure range [1/hdr, hdr], off for classic; tests + fixture (hdrSceneActive true).
- [x] **L4. Bloom is a brightness threshold; official glow comes only from per-face glow and PBR
  emissive.** Remove the `baseColor * uGlow` surface term and feed the blur from glow only.
  Glow-mask pass writes alpha*glow / max(emissive)*glow; official 8-tap blur x0.325, 4 passes, added after the display transform; base-colour glow term removed.
- [x] **L5. PBR image-based specular and F0 are wrong** (metals near black, ORM multiplied into F0).
  `specularColor = mix(vec3(0.04), base, metallic)`, `diffuseColor = base*(1-0.04)*(1-metallic)`,
  environment term `radiance * (specularColor*A + B) * ao` with the analytic environment BRDF, sun
  term times 3.0, `ao` on both IBL terms.
  Official calcDiffuseSpecular/pbrIbl/pbrBaseLight (classic and probe); Karis environment BRDF; shader tests.
- [x] **L6. Legacy shiny (low/medium/high) does nothing.** Table `{0, 0.25, 0.5, 0.75}` sets
  glossiness, specular colour and environment intensity; implement `applyGlossEnv` and
  `applyLegacyEnv` against the probe cube.
  Shiny table plus applyGlossEnv/applyLegacyEnv against the probe cube; unit + shader tests.
- [x] **L7. Legacy specular exponent is cubed** (official `g*g*368`) and the specular colour is not
  linearised.
  Exponent g*g*368 and linearised specular colour; shader tests.
- [x] **L8. Local lights are too small and too dim**: upload `radius*1.5` and `falloff*0.5`; legacy
  faces `color*nl*atten*albedo` (no 1/PI, no Fresnel); PBR faces times 3.25; no cutoff rejection.
  radius*1.5 / falloff*0.5 uploads; legacy col*nl*atten*albedo, PBR x3.25, no cutoff; shader tests.
- [x] **L9. With anti-aliasing None or SMAA the post pass drops bloom and SSAO**
  (`finalColor = rgbM`).
  AO and glow apply in every AA mode; shader test.
- [x] **L10. SSAO darkens direct light, fullbright and emissive**; official applies it to ambient
  irradiance only.
  Still applied to the whole lit colour in post; the world pass has no spare sampler (16/16) to apply it to irradiance only.
  Done with R18: the main pass applies `adjustIrradiance` to the ambient irradiance only (previous-frame SSAO on unit 14) and the post multiply is off while that path is active.
- [x] **L11. Fog lacks `sky_hdr_scale` and the night light factors differ.**
  Fog additive x sky_hdr_scale; night sky sunlight x0.7 without moon brightness; fog glow factor moon_brightness*0.25; unit tests.
- [x] **L12. Legacy "emissive mask" alpha mode is mapped to opaque.**
  *Done:* `WorldSurfaceMaterial.EmissiveMask` (mode 3 while not blended) sets `uMaterialFlags.w = 2`, and
  the shader takes `emissive = diffuse.a` (materialF.glsl getEmissive). That drives scol, the unlit mix and
  the local-light suppression exactly like fullbright. No new uniform or sampler.
  `EmissiveAlphaModeIsOpaqueWithAnEmissiveMask`.
- [x] **L13. Water waves and sun glint are approximations** (three official wave samples, PBR glint).
  Glint is the official waterF punctual term (sun-derived specular colour, 0.08 roughness, bent normal). The
  waterV.glsl wave model is ported: sweeping x offset, big wave (0.04, waveDir1 * t * 0.055) and two little
  waves ((0.45, 0.9) on waveDir2 * 0.13, (0.1, 0.2) on waveDir1 * 0.1), t = elapsed * 0.5, unnormalized
  tangent samples into the official wavef/Fresnel mix. `wave1_direction`/`wave2_direction` are read from the
  water track (defaults 1.05,-0.42 / 1.11,-1.16, keyframe-blended) into `uWaterWaveDirections`. Single
  normal_map only (the bumpMap2 blend is the same map with blend 0 unless a transition is running). The
  analytic ripples stay as the fallback until the map is resident. `WorldShaderSamplesTheOfficialThreeWaterWaves`,
  environment tests; render regression unchanged; live Ahern water verified 2026-12-16.
- [x] **L14. Suspicions to check:** normal-map green channel with flipped V; FXAA running on linear
  HDR before the tone map; ambient double counting in the default probe capture; legacy materials
  without a specular map should use the shiny table; spot cone edge; four shadow cascades with
  `min(da, scol)`.
  Legacy materials without a specular map now use the shiny table. FXAA (official order: after the tone map)
  now detects edges and blends on reversibly tone-compressed taps (`c/(1+e*luma)`, edge luma sqrt), expanded
  before the display transform; live Ahern verified (no render errors). Normal-map V flips: the tangent frame is
  derivative-based (`cotangentFrame` on the sampled UV), so a flipped V flips the frame with it. Spot cone edge:
  the invented smoothstep cone is replaced by the official projector frustum (`setupSpotLight` origin/near/far/
  aspect, `WorldMeshBuilder.CreateSpotLight`), focus-based LOD sampling with the `getTexture2DLodDiffuse` edge
  fade, `getProjectedLightAmbiance` with the radially faded ambient sample, and only textured projectors are
  spotlights (`isLightSpotlight`); `SpotLightUsesTheOfficialProjectorFrustum`, `ProjectorWithoutATextureIsAPointLight`.
  Ambient double counting: none. The main pass replaces amblit with the probe irradiance
  (`mix(amblit, probe, ambiance)`, reflectionProbeF tapIrradianceMap) rather than adding it, and the default-probe
  capture shades surfaces with amblit only (no probe sampling), the same single bounce as the official irradiance
  pass. `min(da, scol)`: already used in every sun term (softenLightF:229/236). Cascades: two cascades with a
  blended split are kept on purpose (shadow-pass cost on mobile); the official four is a quality option, not a
  correctness gap.

## R. Rendering audit round 2 (2026-12-16, read-only comparison, nothing implemented)

Method: the whole main world shader (`AV/Controls/WorldViewport.cs` ~8112-10188), the sky/post shader
(~10242-10780), the display transform and the exposure shaders were read against the official
shaders under `OFF/newview/app_settings/shaders` and the C++ that feeds them. `SH` below =
`OFF/newview/app_settings/shaders`. Each item says how sure the finding is: **confirmed** = both
sides read line by line; **likely** = official side read, ours inferred from a grep; **design gap** =
a known simplification that is listed so nobody mistakes it for parity.

Checked and found matching (no work needed): `softenLightF` legacy and PBR composition,
`pbrPunctual`, `calcDiffuseSpecular`, `applyGlossEnv` / `applyLegacyEnv`, legacy local-light
formula and the 3.25 PBR factor, `calcAtmosphericVars` haze/additive, `atmosFragLighting`,
`skyF` haze model, tone mapping (`tonemapUtilF`, mix 0.7, ACES Hill default), `exposureF`,
`legacyGamma`, water Fresnel factors and `wavef` mix, water fog, alpha cutoffs (auto mask 0.33,
grass/tree 0.5, blend shadow 0.598), the auto-alpha-mask gates (`LLFace::canRenderAsMask`,
rigged faces excluded), light colour (wire colour is already linear, times intensity),
light size `radius*1.5` and falloff `*0.5`, terrain detail scale 1/12 and noise frequencies.

### R-A. Wrong results (fix first)

- [x] **R1. Sun and ambient are 1.5x too bright. (confirmed, high impact)** The shader multiplies
  `uSunColor` by 1.5 (`WorldViewport.cs:9743`, and `:10097` for the water glint) and `amblit` by 1.5
  (`:9749`). Those factors are `RenderSkySunlightScale` / `RenderHDRSkySunlightScale` /
  `RenderSkyAmbientScale`. The `1.5f` in `OFF/newview/llsettingsvo.cpp:804-806` is only the
  fallback of `LLCachedControl`; `OFF/newview/app_settings/settings.xml:9695-9727` defines all three
  as **1.0**, and that is what ships. (The Aurora source also uses `sunlit * 1.35` with no extra
  scale.) Fix: replace the three 1.5 factors with 1.0 (keep the classic-sky 1.35). Then re-check
  L1's unit tests, the default-probe capture and auto exposure, and re-save the regression
  baselines after looking at them. Free in GPU time. This probably explains any "washed out /
  over-exposed daylight" impression, and it also feeds R2-R4 because every later term is balanced
  against it.
  Done: sunlit uSunColor*(classic ? 1.35 : 1.0), amblit unscaled, water glint uSunColor (settings.xml:9695-9727 ship 1.0; the 1.5 is only the LLCachedControl fallback). Verified by shader tests and the fixture: all six regression views darker and no longer clipped; baselines re-saved.
- [x] **R2. Local lights are not scaled by 0.9 under classic skies. (confirmed)**
  `SH/class3/deferred/multiPointLightF.glsl` (end of `main`), `pointLightF.glsl:153-156`,
  `spotLightF.glsl:271-275` and the forward `calcPointLightOrSpotLight` in
  `SH/class2/deferred/alphaF.glsl` all end with `final_scale = classic_mode > 0 ? 0.9 : 1.0`.
  Ours adds `localLighting + spotLighting` unscaled (`WorldViewport.cs:9944`). Fix: multiply
  the local/spot sum by `classicSky ? 0.9 : 1.0`. Note the official "classic" test for the light
  shaders is `psky->canAutoAdjust()` (`OFF/newview/pipeline.cpp` ~8713), the same condition we use.
  Done: (localLighting + spotLighting) * (classic ? 0.9 : 1.0). Verified by shader tests and fixture.
- [x] **R3. Legacy faces multiply colour in linear space; the official multiplies in sRGB and
  then linearises. (confirmed, small but everywhere)** Official legacy shaders do
  `diffcol.rgb *= vertex_color.rgb` on the sRGB texture sample and convert once
  (`SH/class3/deferred/materialF.glsl` main, `class1/deferred/fullbrightF.glsl`,
  `class2/deferred/alphaF.glsl` `diffuse_srgb.rgb *= vertex_color.rgb`, `softenLightF` then
  `srgb_to_linear(baseColor.rgb)`). Ours computes
  `srgbToLinear(texture) * srgbToLinear(uMaterialColor) * srgbToLinear(vColor)`
  (`WorldViewport.cs:9552-9557`). These are not equal: texture 0.5 with tint 0.5 gives 0.0458
  ours vs 0.0509 official (10% darker); every tinted prim is slightly too dark and too saturated.
  Fix: when `uLinearColorFactors` is false, use
  `srgbToLinear(sampled.rgb * uMaterialColor.rgb * vColor.rgb)`. This also removes two `pow`
  calls per fragment, so it is a small GPU win. PBR faces (linear factors) stay as they are.
  Done: legacy faces srgbToLinear(texture * colour * vertex colour); PBR unchanged, terrain keeps its linear samples. Verified by shader tests and fixture.
- [x] **R4. Opaque fullbright faces get haze and the classic x1.1; the official gives them neither.
  (confirmed)** Plain fullbright faces render in the post-deferred pass
  (`OFF/newview/lldrawpoolsimple.cpp:156-180`, `SH/class1/deferred/fullbrightF.glsl`): the haze
  pass (`SH/class3/deferred/hazeF.glsl`) has already run, and the shader applies
  `applySkyAndWaterFog` only under `#ifdef IS_ALPHA`, so opaque and alpha-masked fullbright faces
  have **no atmospheric haze** and no `final_scale`. Ours mixes fullbright into `shadedColor`,
  multiplies the result by 1.1 under classic skies (`WorldViewport.cs:9878-9881`) and then fogs
  everything that is not `uUnlit` (`:10107-10130`). Result: distant fullbright signs, windows and
  light sources fade into the haze instead of staying crisp, and are 10% too bright up close.
  Fix: for `fullbright == 1` on a non-blend, non-material face skip the 1.1 and the atmospheric
  fog (keep water fog). Exceptions that *do* go through the lit path and keep both: a face with a
  legacy material where `fullbright` and (`envIntensity > 0` or shiny) (`llvovolume.cpp`
  ~6672-6700, registered as a material pass and written to the G-buffer as emissive), and the
  emissive-mask alpha mode. Alpha-blended fullbright keeps the fog but not the lighting.
  Done: fullbright-pass faces (opaque without a legacy env/shiny material, blend without a legacy material) skip final_scale and local lights; the haze is KEPT because the official doAtmospherics runs at POOL_ALPHA_POST_WATER, after POOL_FULLBRIGHT, over the shared depth (pipeline.cpp:4160-4220, 887). Emissive-mask and material faces now take local lights in full (multiPointLightF ignores emissive). Verified by shader tests and fixture (red fullbright pylon).
- [x] **R5. A manual probe's ambiance replaces the sky ambiance instead of raising it; values
  above 1 are clamped; the irradiance is not scaled. (confirmed)** Official
  (`OFF/newview/llreflectionmapmanager.cpp:1131,1210`): each probe's ambiance is
  `max(sky reflection_probe_ambiance, probe ambiance)`, and
  `SH/class3/deferred/reflectionProbeF.glsl` `tapIrradianceMap` returns
  `mix(amblit, irradiance * a, min(a, 1))`. Ours (`WorldViewport.cs:9774-9778`) uses
  `ambiance = probeInfluence > 0 ? probeInfluence : sky`, where `probeInfluence` is the probe's
  own ambiance clamped to 1 **times a linear distance falloff** (`probeInfluence`, `:8635-8666`),
  then `mix(amblit, irradiance, ambiance)`. Consequences: (a) inside a manual probe whose ambiance
  is below the sky's, indoor ambient goes *down* toward flat `amblit`; (b) ambient light changes
  abruptly at the probe boundary because the falloff drives the ambiance to 0 at the edge and the
  sky value takes over one pixel later; (c) probes with ambiance above 1 (interiors authored to be
  bright) are too dark. Fix: `a = max(uLightModel.y, probeAmbiance)` (no falloff in the ambiance
  itself), `irradiance = mix(amblit, sample * a, min(a, 1.0))`, and use the falloff only to blend
  the manual probe's sample against the default probe's. No new sampler.
  Done: per-probe weight (unit-ambiance probeInfluence) and a = max(sky, probe ambiance), irradiance = amblit*(1-min(a,1)) + sample*a*min(a,1) per probe, manual probes mixed over the default by min(sum w, 1); probeInfluence itself unchanged (R26 owner). Verified by shader tests only: the fixture sky is classic; needs a live check under a probe-ambiance sky.
- [x] **R6. Screen-space reflections run on far too many PBR fragments. (confirmed, GPU cost)**
  `doProbeSample` (`reflectionProbeF.glsl`, `#if defined(SSR)`) taps SSR for PBR surfaces only when
  `glossiness >= 0.9`. Ours calls `screenSpaceReflection(normal, 1.0 - roughness)` for every PBR
  fragment (`WorldViewport.cs:9789`) and relies on the vignette (`glossiness*3 - 1.7`, zero only
  below 0.567). Fix: return early for PBR when `roughness > 0.1`. The legacy path has no such gate
  upstream (ours already skips when both glossiness and environment intensity are 0). This should
  recover a good part of the 8.2 -> 11-16 ms GPU cost measured with SSR on.
  Done: the SSR tap returns early for PBR fragments (and PBR terrain) with glossiness < 0.9, as doProbeSample; the legacy path stays ungated. Verified by WorldViewportShaderTests.ScreenSpaceReflectionsSkipRoughPbrSurfaces and the fixture regression; the fixture has too little PBR to show the GPU saving (SSR on vs off 17.2 vs 15.4 ms there), so measure live on a PBR region.
- [x] **R7. The mirror (hero probe) ignores glossiness. (confirmed)** `tapHeroProbe`
  (`reflectionProbeF.glsl`) weights the mirror by
  `clamp(w * 10 * clipDist, 0, 1) * clamp(glossiness - 0.75, 0, 1) * 4`, so only surfaces with
  glossiness above 0.75 show the mirror image and it reaches full strength at glossiness 1; the
  legacy environment term calls it with glossiness 1. Ours uses `mirrorWeight = influence`
  for every surface inside the mirror volume (`WorldViewport.cs:9751-9767`, used at `:9790`,
  `:9860`, `:9871`), so rough walls near a mirror prim also show the reflection. Fix: multiply
  `mirrorWeight` by `clamp((gloss - 0.75) * 4, 0, 1)` for the PBR radiance and the gloss
  environment, keep 1 for the legacy environment term.
  Done: `heroProbeWeight` ports tapHeroProbe (box `d`/sphereWeight * 10 * clip-plane falloff) and `heroGlossWeight` ramps the mirror over glossiness 0.75..1 (PBR 1-roughness, legacy gloss env legacySpecular.a, legacy env 1); the hero box keeps its thickening so a mirror prim that is its own probe still weights its faces. Verified by SkyAndProbeParityTests shader checks and the fixture beam/default views (mirror image crisp at 68% on the 0.08-roughness panel).
- [x] **R8. Alpha-blended legacy materials lose their reflections (`glare`). (confirmed)**
  `SH/class3/deferred/materialF.glsl` (blend branch) raises the output alpha where the surface
  reflects: `glare = clamp(max3(legacyenv), 0, 1) * env`, `glare *= 1 - emissive`,
  `alpha = max(diffuse.a, glare) * vertex_color.a`; the forward point lights add their specular to
  `glare` too. Ours outputs `baseColor.a` unchanged (`WorldViewport.cs:10145`), so the reflection on
  glass with low alpha is blended away almost entirely. Fix: for blend faces with environment
  intensity, `outputAlpha = max(baseColor.a_texture, glare) * colorAlpha`. Arithmetic only.
  Done: blend legacy-material faces output max(texture alpha, glare) * colour alpha with glare = clamp(max3(legacyenv)) * env * (1 - fullbright). Left: the forward point-light specular contribution to glare (localLight returns colour only). Verified by shader tests.
  Done (follow-up): `forwardLightTerm` adds each forward light's clamped specular to a shader-global glare exactly as materialF (`glare = max(glare, spec.r) + max3(spec)`), seeded with the environment glare; `glare *= 1 - emissive` is applied after the light loops. Verified by `WorldShaderMatchesOfficialClassicScalesAndPassRouting` string checks and the fixture (shader links, regression unchanged).
- [x] **R9. Water refraction can pull foreground objects into the water. (confirmed)**
  `SH/class3/environment/waterF.glsl` re-reads the depth at the distorted coordinate and falls back
  to the undistorted one when that sample is in front of the water
  (`if (pos.z < refPos.z - 0.05) distort2 = distort;`). Ours samples the refraction at
  `distortionUv` unconditionally (`WorldViewport.cs:10025-10051`), so a pier post or an avatar
  standing in the water smears sideways into the surface. Fix: one extra depth tap at
  `distortionUv` (the depth copy is already bound for the shoreline fade) and the same reject.
  Done: depth re-read at the distorted UV; falls back to the undistorted UV when the sample is 0.05 m in front of the surface. Verified by shader tests and fixture water view.
- [x] **R10. Water output is not clamped. (confirmed, minor)** `waterF.glsl` ends with
  `frag_color = min(vec4(1), max(vec4(color, ...), vec4(0)))`: the surface colour, including the sun
  glint, is clamped to 1.0 in linear HDR before exposure and tone mapping. Ours leaves the glint
  unbounded (up to 10 x sunlight), which over-drives auto exposure and blows the glint out to a
  larger white patch. Fix: `litColor = min(waterColor + glint, vec3(1.0))` in render mode 2. The
  official also multiplies the glint by the haze attenuation `atten` (ours does not); add it while
  there.
  Done: glint * atmospheric transmittance (atten), glint added before the shoreline fade, water colour clamped to [0,1]. Verified by shader tests and fixture reflection/water views.
- [x] **R11. Blended faces apply the classic x1.1 before the fog; the official applies it after.
  (confirmed, minor)** `alphaF.glsl`, `pbralphaF.glsl:214-220` and `materialF.glsl` (blend) compute
  `applySkyAndWaterFog(...)` and then `color * final_scale`, so the haze colour is also scaled by
  1.1 on blend faces. Opaque faces get 1.1 before the haze (soften pass). Ours always scales before
  the fog. Fix: for `uAlphaMode == 2`, move the 1.1 after the fog call.
  Done: blend faces take final_scale after the fog (lights and emissive included); opaque before. Verified by shader tests and fixture.
- [x] **R12. PBR emissive is not scaled by the classic 1.1. (confirmed, minor)** `pbrBaseLight`
  adds `colorEmissive` and `softenLightF` then multiplies the whole colour by `final_scale`. Ours
  adds emissive after the scale (`WorldViewport.cs:10100-10106`). Fix: add the emissive before the
  1.1 for PBR faces under classic skies.
  Done: PBR and terrain emissive multiplied by the opaque final_scale. Verified by shader tests.

### R-B. Shadows

- [x] **R13. No fade at the end of the shadow range. (confirmed)** `sampleDirectionalShadow`
  (`SH/class1/deferred/shadowUtil.glsl`) adds
  `max((pos.z + shadow_clip.z) / (shadow_clip.z - shadow_clip.w) * 2 - 1, 0)` in the last cascade,
  which fades shadows to fully lit over the second half of the last split. Ours returns 1.0 the
  moment a coordinate leaves the last cascade (`shadowCascade1`, `WorldViewport.cs:8919-8946`),
  which draws a hard line across the ground where shadows stop. Fix: in the last cascade add
  `clamp((cameraDistance - 0.5*(split + far)) / (0.5*(far - split)), 0, 1)` to the result (needs the
  shadow far distance as a uniform; pack it with `uShadowSplit`).
  Done: the last cascade adds the official fade (fully lit over the second half of the last split interval, ShadowRangeFadeStart), also when it is blended in from the previous cascade. Verified by shader tests and fixture shadowDebug captures.
- [x] **R14. PCF is 9 manual taps on a plain depth texture; the official uses 5 hardware-compared
  taps. (confirmed; performance and quality)** `pcfShadow` uses `sampler2DShadow` (bilinear
  hardware comparison): centre x4 plus four rotated taps at (1.5,0.5), (0.5,-1.5), (-1.5,-0.5),
  (-0.5,1.5) texels, divided by 8, with a per-row X jitter. Ours reads `.r` and compares in the
  shader, 9 taps (High/Ultra) or 5 (Balanced), with hard-edged samples. ES 3.0 has
  `sampler2DShadow` and `TEXTURE_COMPARE_MODE`, so the official pattern is available: 5 fetches
  with smoother penumbrae than our 9. Expected saving: the earlier `shadowTaps` A/B measured ~3 ms
  GPU between 9 and 5 taps. Watch: ANGLE needs `GL_LINEAR` filtering on the depth texture for
  hardware PCF, and the spot/point atlases share the same code. `pcfSpotShadow` is 5 taps / 5 with
  offsets (2,1.5), (1,-1.5), (-1,1.5), (-2,-1.5) texels.
  Done: directional, spot and point shadow maps are DEPTH_COMPONENT16 with COMPARE_REF_TO_TEXTURE + LINEAR, sampled as sampler2DShadow with the official pcfShadow (centre x4 + 4 rotated, /8) and pcfSpotShadow (centre + 4, /5) taps; GLSL ES 1.00 keeps a single manual compare. The official per-row X snap jitter is left out because without the R17 blur it shows as sawtooth edges. shadowTaps 1 vs 5 in the fixture: within noise (~0-1.7 ms GPU scene with another fixture sharing the GPU). Verified by shader tests, fixture regression and composites.
- [x] **R15. Shadow bias model differs. (confirmed; check here first on an acne or peter-panning
  report)** Official `pcfShadow`: `stc.z += shadow_bias * 2` in the light's clip space, with
  `RenderShadowBias = -0.002`, plus the normal-dependent position offset
  `(1 - N.L) * RenderShadowOffset(0.01) * 2` that we already port. Ours subtracts a constant
  0.0015 (near cascade) or 0.0025 (far cascade) from the receiver depth. The two are not directly
  comparable because the cascade depth ranges differ, so this is not a known bug.
  Done: per-cascade receiver bias of one shadow texel + 2 cm converted to window depth (ShadowCascadeDepthBias), slope-scaled up to 5x at grazing angles, on top of the ported (1 - N.L) * 0.02 light offset. Fixture: the box-base peter-panning gap of the old constants is gone; back faces still show acne in shadowDebug but are unlit by N.L. Verified by unit tests and fixture composites.
- [x] **R16. Two cascades instead of four (design gap, already recorded under L14).** Official
  split distances come from `RenderShadowClipPlanes` with exponent `RenderShadowSplitExponent`
  (3,3,2) and each cascade blends with its neighbours over 0.75x-1.25x of the split. Keep two on
  mobile; consider four as the Ultra tier only.
  Done: four cascades on High/Ultra (two on Balanced/Low) in one depth-only 2x2 atlas, extents far*((i+1)/4)^2 (min 6 m, each >= 1.5x the previous; not the exact RenderShadowClipPlanes curve), the next cascade blended in over the outer 20% of each, one dirty cascade recaptured every third frame (cascade 0 every capture frame). shadowCascades 4 vs 2 in the fixture: GPU scene 18.7 vs 18.2 ms, shadow pass 0.06 vs 0.05 ms, CPU shadow 0.25 vs 0.22 ms (within noise). Verified by unit tests, shadowCascades A/B and regression.
- [x] **R17. No shadow/SSAO blur pass (design gap).** The deferred viewer blurs the light map with
  a depth- and normal-aware separable kernel (`SH/class1/deferred/blurLightF.glsl`,
  `RenderShadowBlurSize 1.4`, `RenderShadowGaussian (3,2,0)`). That is where the official soft
  shadow edge comes from. A forward renderer cannot do it without a screen-space shadow buffer;
  R14 is the affordable substitute.
  Left: no screen-space shadow buffer or blur pass; a separate shadow target plus two blur passes plus a main-pass sampler was judged unaffordable for a forward renderer on integrated GPUs. Closest affordable equivalent landed: bilinear hardware PCF (R14) and cascade blending (R16); all directional shadow sampling costs ~0.2 ms GPU in the fixture (shadows on vs off 15.1 vs 14.9 ms).
  Closed as a deliberate deviation: the blur needs the shadow term in a screen-space buffer before the main pass. This renderer has no depth pre-pass, and reusing the previous frame's buffer (as SSAO does) would trail moving objects and the camera by a frame on hard shadow edges. Revisit only if a depth pre-pass is added for other reasons.

### R-C. Ambient occlusion

- [x] **R18. SSAO still darkens the whole lit colour (was L10). (confirmed)** `adjustIrradiance`
  (`softenLightF.glsl`): `irradiance = mix(ssao_effect_mat * min(irradiance * 0.6, 0.18),
  irradiance, ambocc)` with `RenderSSAOIrradianceScale 0.6`, `RenderSSAOIrradianceMax 0.18`,
  `RenderSSAOEffect (0.8, 1.0)`. So occlusion only pulls the *ambient irradiance* toward a capped,
  slightly desaturated value; the sun, local lights, fullbright and emissive are untouched. The
  blocker noted under L10 (no free sampler) is gone: terrain sampler aliasing left the main shader
  at 13 of 16 fragment samplers. Option that costs one sampler and no extra pass: render SSAO from
  the *previous* frame's depth (already kept for SSR as linear depth in the alpha channel) into a
  half-resolution R8 target and sample it in the main pass, applying `adjustIrradiance` to
  `irradiance` only. Also port the official kernel while there: 8 taps with radii
  `(i/8)^2`, reflected by a 128x128 noise texture, `scale = min(ssao_radius / -z, ssao_max_radius)`,
  `angle_hidden += (dot(sample - 0.05*n - pos, n) > 0) * min(1/dist2, ssao_factor_inv)`,
  result `1 - min(ssao_factor * angle_hidden / points, 1)` (`SH/class1/deferred/aoUtil.glsl`).
  Done: the main pass reprojects the previous frame's SSAO map (unit 14, 14 of 16 samplers) and applies adjustIrradiance (0.6 scale, 0.18 max, effect 0.8) to the ambient irradiance only; blended faces skip it; the post multiply is disabled while that path is active (ssao.irradianceOnly). SSAO on vs off in the fixture: GPU scene +0.8 ms, post +0.3 ms (noisy). Verified by shader tests, fixture regression and ssao diagnostics.

### R-D. Local lights

- [x] **R19. Only the 8 nearest point lights and 2 spotlights exist for the whole frame, chosen
  by raw horizontal distance at mesh-build time. (confirmed, visible)** Ours:
  `SecondLifeSceneGeometry.cs:2393-2409` (`.Take(8)`, `.Take(2)`, ordered by the candidate's
  `HorizontalDistanceSquared` to the camera position of that build). Official deferred lighting
  uses every light in range up to `RenderLocalLightCount` 256
  (`OFF/newview/pipeline.cpp` ~8650-8760), each drawn as a box or batched 16 at a time full-screen.
  What goes wrong for us: a lit room 30 m away is dark when 8 nearer lights exist; lights pop as
  the camera moves because the set is only refreshed when the dynamic mesh rebuilds; a big, bright
  light just behind a small dim one loses. Cheap first step (no shader change): rank per frame on
  the render thread with the official priority, `dist = max(distance - radius, 0)` and for lights
  on moving objects `max(dist - radius*0.25, 0)` (`calc_light_dist`, `pipeline.cpp:5540-5561`),
  drop lights with intensity below 0.001 or colour magnitude squared below 0.001, and drop lights
  whose `radius*1.5` box is outside the frustum (`AABBInFrustumNoFarClip`) before taking 8. Real
  fix: per-cell light lists. Static cells are already spatial buckets; store up to 8 light indices
  per cell (lights whose `radius*1.5` sphere touches the cell bounds) and upload only when the cell
  changes, or put all lights in one small RGBA32F data texture (one sampler, we have 3 spare) and
  loop over a per-batch index list. Budget rule: the loop must stay bounded at 8 per fragment.
  Done: the mesh keeps up to 256 light candidates with object id and moving flag; every frame WorldLocalLightSelector ranks them by calc_light_dist, drops no-colour, no-radius, beyond-draw-distance and off-frustum (radius*1.5 box, no far clip) lights and fills 8 point and 2 projector slots shared by every pass of the frame (projector slots are stable for their shadow tiles). Per-cell light lists are not done. Verified by WorldLocalLightSelectorTests and /lights selection in the fixture.
- [x] **R20. Lights do not fade in or out. (likely)** `LLPipeline::calcNearbyLights` /
  `setupHWLights` (`pipeline.cpp:5564-5900`) fade a light's colour over `LIGHT_FADE_TIME` when it
  enters or leaves the nearby set. Ours switches instantly. Only matters once R19's ranking is
  per-frame; add a 0.2 s colour ramp keyed by the light's object id.
  Done: selected lights ramp their colour over 0.2 s in and out keyed by object id (instant while time is frozen); an outgoing light keeps its slot until faded. Verified by unit tests and /lights selection visibility in the fixture (0.75 one poll after turning away, then dropped).
- [x] **R21. Blend faces use the deferred light model; the official uses the fixed-function style
  one. (confirmed, low priority)** `calcPointLightOrSpotLight` in `alphaF.glsl`:
  `inverted_la = (12*fa - 9) / la`, `dist /= inverted_la`,
  `atten = clamp(1 - (dist - (1 - fa)) / fa, 0, 1)^2 * 2`, `lit = clamp(da * atten, 0, 1)`, no
  specular (plain alpha faces pass glossiness 0 and env 0 to the probes, so they have no
  gloss/environment reflection either). Only the 7 nearest lights apply. Visible as slightly
  different light pools on glass and hair. Leave until R1-R5 are done.
  Done: non-PBR blend faces use the forward point-light model (lit = clamp(da*atten, 0, 1); specular only for legacy materials, clamped to 1); plain blend faces get no shiny/env/specular. Left: spot lights on blend faces still use the projector model (forward is cone^2 without projector), 8 lights not 7, point shadow on light 0. Verified by shader tests.
  Done (follow-up): non-PBR blend faces (`forwardBlend`) take spotlights through `forwardSpotLight` (GL_SPOT_EXPONENT 2 cone, no projector texture, ambiance or shadow), use at most 7 - spots point lights, and skip the light-0 point shadow. Verified by shader string tests and the fixture.

### R-E. Sky bodies and stars

- [x] **R22. Sun disc is tinted and has an invented glow lobe. (confirmed)** Official
  `SH/class1/deferred/sunDiscF.glsl` outputs the sun texture as is (blend between current and next
  texture), flagged `SKIP_ATMOS`, so the final colour is `srgb_to_linear(texture) * sky_hdr_scale`;
  the vertex shader drops the quad by 50 m and nothing multiplies it by the sunlight colour. Ours:
  `color += sunSample.rgb * sunSample.a * uSunColor * 1.5` plus an extra
  `uSunColor * pow(sunDot, 12.0) * 0.12` halo that has no official counterpart
  (`WorldViewport.cs:10711-10719`). The haze glow around the sun already comes from the `skyF`
  model (`glow` term). Fix: sun = texture rgb, alpha-blended, no tint, no extra lobe; verify at
  noon and at sunset against the official viewer.
  Done: sun quad perpendicular to the sun direction (hb_right/hb_up), texture as is alpha-blended (uv offset*0.5+0.5), no tint, `pow(sunDot,12)` halo removed; untextured fallback disc only. Verified by SkyAndProbeParityTests and fixture views; noon/sunset against the official viewer still to check live.
- [x] **R23. Moon is tinted by `uMoonColor * 2`; official is `texture * moon_brightness` with an
  alpha fade. (confirmed)** `SH/class1/deferred/moonF.glsl`: discard when texture alpha is below
  2/255, `rgb *= moon_brightness`, `a *= clamp(moon_dir.z^2 * 4, 0, 1)` when the moon is above the
  horizon (fades the disc near the horizon). Ours: `moonSample.rgb * moonSample.a * uMoonColor * 2.0`.
  Done: moon = texture rgb * moon_brightness, discard alpha <= 2/255, alpha * clamp(z^2*4) above the horizon, extra lobe removed; moon_brightness plumbed (default 0.5). Verified by SkyAndProbeParityTests; live moon texture look still to check.
- [x] **R24. Stars are procedural; official stars are a fixed set of textured points that twinkle.
  (design gap)** `LLVOWLSky` builds star quads once from a seeded random set (count from
  `star_brightness`), `starsF.glsl` multiplies alpha by `smoothstep(0, 0.9, custom_alpha) * 32`
  and a twinkle term. Cosmetic; only worth doing if the night sky is reported as wrong.
  Done: WorldViewport.SkyStars.cs ports LLVOWLSky initStars/updateStarGeometry (1000 seeded quads on the 15000 m upper dome, colours 0.75..1), starsF alpha `smoothstep(0,0.9,star_brightness/500)*32*twinkle` with twinkle `fract(screenpos.x+screenpos.y)`, additive after the sky triangle (one extra draw, same program), rotated 0.01 deg/s, hidden by the sun quad/moon texels, under clouds, never in probe captures; bloom_id parsed with the IMG_BLOOM1 default and queued for download (soft-dot stand-in until resident); daylight gate removed (official has none). Verified by unit tests and a fixture capture with stars forced on; the textured bloom stars need a live night check.

### R-F. Reflection probes (design gaps, in priority order)

- [x] **R25. Manual probes have no parallax correction.** `tapRefMap`: box probes use
  `boxIntersect` (the reflection ray is intersected with the probe box in the probe's local space
  and the cube is sampled along `hit - probeCentre`), sphere probes `sphereIntersect`. Ours samples
  both cubes by the raw reflection direction (`sampleEnvironment`, `WorldViewport.cs:8667-8711`), so
  reflections in a room slide with the camera instead of sticking to the walls. The probe axes and
  box extents are already uniforms (`uProbeAxis*`, `uProbeBox*`); the intersection is ~12 ALU ops
  for the two cube-backed probes and needs no sampler.
  Done: `probeParallax` intersects the reflection ray with the box probe's unit box (boxIntersect, scale 1 radiance / 3 overload) or the sphere (sphereIntersect) and samples the cube along hit - centre. Verified by SkyAndProbeParityTests shader checks and the regression fixture (box probe cube).
- [x] **R26. Probe weights.** Sphere probes: `sphereWeight` = `1/d * fadeIn * atten`, where
  `atten = 1 - max(d - 0.5r, 0) / (0.5r)` (full strength inside half the radius); box probes:
  `w = 1 - max(|local|)` (distance to the nearest wall). Manual probes then replace the automatic
  ones by `mix(auto, manual, min(dwsum, 1))`. Ours uses a linear falloff from the centre for both
  shapes and takes the maximum. Replace `probeInfluence` with the two official weights.
  Done: official sphereWeight (1/d * atten, dw = w*atten*max(r,1)*4) and box weight 1 - max|local|; manual probes averaged by weight, inside a box only manual, else mix(auto, manual, min(dwsum,1)) with the nearest cube along the raw direction standing in for automatic probes; `probeInfluence` kept for the ambiance lines. Verified by shader checks and fixture regression.
- [x] **R27. `glossenv` is not clamped to [0, 10]** (`sampleReflectionProbesLegacy` last line).
  One `min` on the legacy gloss environment sample; prevents fireflies from HDR probe texels.
  Done: legacy gloss environment clamped to [0,10]. Verified by SkyAndProbeParityTests.
- [x] **R28. Irradiance capture differences (verify).** During an irradiance (ambient) probe
  update the official sets the sky ambient to zero and desaturates the sky colours
  (`llsettingsvo.cpp` `applySpecial` `irradiance_pass`, `draw_color` `RenderDesaturateIrradiance`),
  and halves the radiance scale of other probes (`radscale 0.5`,
  `llreflectionmapmanager.cpp:1137`). Check what the default-probe capture in
  `WorldViewport.ProbeIrradiance.cs` does; a blue cast on shadowed surfaces under
  probe-ambiance skies would come from here.
  Left: sky texels are now desaturated to HSL lightness in the irradiance convolution (sky writes alpha 0 in probe captures; geometry 1), which is the RenderDesaturateIrradiance part. Not done: zero sky ambient and radscale 0.5 for geometry, which needs a separate irradiance capture per probe (one capture serves both radiance and irradiance here).
  Done (follow-up): each region probe slot and the default probe now run 12 capture steps, one face per frame: six radiance faces into the probe cube, then six irradiance-pass faces (`uIrradiancePass`: ambient zeroed like AMBIENT = 0 / ambscale 0, `sampleEnvironment` scaled by radscale 0.5) into a per-probe mip-mapped cube that the cosine convolution reads (sky texels still desaturated there). The radiance cube's interim convolution keeps ambient valid during the extra six frames; `probeCapturesPending` counts a mid-capture default probe; `probeIrradiance.irradiancePassFaces` reports the pass. Verified by `IrradiancePassCapturesWithoutAmbientAndHalfProbeRadiance` and the fixture regression (66 irradiance faces, all views pass). Not ported: the `RenderReflectionProbeMaxLocalLightAmbiance` local-light cap during the irradiance pass.

### R-G. Scene content and CPU-side rules

- [x] **R29. Texture resolution is chosen from the object's bounding radius; the official uses
  each face's on-screen area and texture repeats. (confirmed, memory and sharpness)** Ours:
  `AddObjectTextureDemand` (`AV/ViewModels/MainViewModel.RenderWorld.cs` ~7754) buckets
  `radius / distance` into 4 priorities (`WorldTextureAssetService.DemandPriority`), refined by the
  drawn projected radius. Official: `LLFace::getTextureVirtualSize` (`OFF/newview/llface.cpp:2225`)
  = face pixel area divided by `clamp(texel_area, 1/64, 128)` where `texel_area` is the area of
  the UV range the face actually uses (so a texture repeated 8x8 needs 64x fewer pixels, and a face
  showing a quarter of an atlas needs 4x more), zero when the face is outside the frustum; then
  `LLViewerLODTexture::processTextureStats` (`llviewertexture.cpp:3035`):
  `discard = floor(log4(full_texels / virtual_size)) + bias`, capped by
  `RenderMaxTextureResolution`, and a virtual size of 10 px or less drops to the smallest level.
  Cheap step toward it: scale our projected size by `1 / sqrt(max(repeatU * repeatV, 1/64))` per
  face (repeats are already in the material). That alone stops tiled floor and wall textures being
  held at full resolution.
  Done: the cheap step - each texture's demand size is scaled by `TextureRepeatDemandScale` (sqrt of the official texel area, `pi * |repeats/2|^2` clamped to [1/64, 128], largest over the faces using it). Verified by `TextureDemandScalesWithTheTexelAreaAFaceCovers` and `TextureDemandScaleIsClampedLikeTheOfficialTexelArea`.
  Left: the per-face screen area and the official `log4(texels / virtual size)` discard choice.
  Done (follow-up): the drawn projected size is scaled by focal pixels / 736 (an 850 px, 60 degree view), so demand follows screen pixels like the virtual size and a larger window or zoomed FOV asks for sharper levels. At that reference the four buckets (cap/512/256/128 px at 0.25/0.08/0.02 radius/distance) sit at the official floor(log4) level or one above it (official: smallest power of two >= 1.77 * projected * focal), so the discard choice is matched within one level, erring sharp. Deliberate deviation: the drawn size is per submitted batch (merged static batches carry their merged bounds), not per face; it only overestimates, never blurs. The 128 px floor is kept (the official can drop to 32 px; the saving is negligible with BC compression).
- [x] **R30. Particle emission and draw culling rules are missing. (likely; a perf item too)**
  Official source-side rules (`OFF/newview/llviewerpartsource.cpp:243-300`): a source whose largest
  particle short side covers under 0.25 px (`max_short_side * pixel_meter_ratio < 0.25`) emits
  nothing; past that distance each particle of a burst is emitted only when
  `rand < max(1 - burstRate, limited_rate)` with
  `limited_rate = (dist - max_dist) * rate / max_age`, and nothing is emitted once
  `(dist - max_dist) * rate > max_age - 0.2`; the global burst rate adapts to stay under the
  particle cap (`llviewerpartsim.cpp:821-866`). Draw-side (`llvopartgroup.cpp:326-347`): particles
  more than 5 m away whose `scaleX * scaleY / dist^2` is below `0.005^2` are skipped, and a group
  stops adding particles once its accumulated area exceeds `maxParticles * 0.02`.
  `WorldParticles.cs` has the 4096 cap, but a search found no pixel-ratio or distance terms, so
  read that file before porting. The two draw-side tests are a few lines and remove sub-pixel
  particles from the sort and the upload.
  Done: source pixel-size gate, distance throttle/stop, adaptive burst rate (every 16 updates, 8192 cap; starts at 1 instead of 0.5 so a fresh scene is not halved) and the >5 m sub-pixel draw cull in `WorldParticles.cs`; the group area cap is not ported because it compares the largest single particle (llmax) against 81.92 m^2 and packed particle scale is under 8 m, so it never triggers. Verified by WorldParticleParityTests (throttle, stop, cull, steering) and the fixture.
- [x] **R31. Legacy terrain blend uses a linear ramp; the official samples an alpha-ramp texture.
  (confirmed, verify visually)** `SH/class1/deferred/terrainF.glsl`:
  `mix(mix(c3, c2, a2), mix(c1, c0, a1), aFinal)` with `a1/a2/aFinal` read from
  `alpha_ramp` (`IMG_ALPHA_GRAD_2D`) at the composition value, value-2 and value-1. Ours:
  `mix(first, second, fract(band))` (`WorldViewport.cs:9542-9546`). If the ramp image is not a
  plain linear gradient the transition bands have a different width. Check the asset once; if it
  is linear, close this. The composition noise itself cannot match bit-for-bit (the official tables
  come from `rand()`, `OFF/newview/noise.cpp`), so the patch *shapes* will always differ; note that
  the official evaluates the noise on **global** coordinates including the height as a third
  axis, per composition texel, not per fragment.
  Done: the ramp is not linear (each of the 256 rows falls from 254 to ~4 along its own curve). The viewer's own `alpha_gradient_2d.j2c` is embedded (`Shaders/alpha_gradient_2d.bin`), decoded once into a clamped 256x256 texture and bound on the occlusion unit for legacy terrain; the blend reads it at (composition fraction, noise row with the official 0.2222/34.45 frequency). Verified by `TerrainAlphaRampDecodesTheViewerRamp` and the shader string test; the fixture shows no legacy terrain, so the transitions need a live look.
- [x] **R32. Faces under 8 px of screen area are dropped by the official at build time
  (`FORCE_CULL_AREA`, `OFF/newview/llvovolume.cpp:94,7004`). (verify)** We have a per-batch
  `SelectQualityMinimumPixelRadius` cull at draw time; confirm it removes the same faces and that
  the threshold is not higher than the official 8 px area on the High tier (popping) or lower
  (wasted draws).
  Done: Low to High now cull at the official 8 px area (radius `sqrt(8/pi)` ~ 1.6 px, `OfficialCullPixelRadius`); Ultra keeps its finer 0.25 px. Culling stays per merged batch, so it can only drop fewer faces than the official. Verified by `MinimumBatchPixelRadiusMatchesTheOfficialCullArea` and `UltraKeepsSmallerDetailsThanTheOfficialCull`.

### R-H. Performance notes from this audit (no behaviour change intended)

- R3 removes two `pow` per legacy fragment; R6 removes most SSR rays; R14 halves shadow fetches
  on High/Ultra. Do these three before any new feature work.
- R1 lowers scene luminance by a third, which lowers how often bright pixels hit the 11.2 clamp
  and how hard auto exposure works; re-tune nothing until it is in.
- The main fragment shader is at 13 samplers after terrain aliasing. R18 (SSAO in the main pass)
  and the R19 light data texture each need one; that leaves one spare. Do not spend it without a
  measurement (`renderer.samplerBenchmark`).

- [x] **O15. Particles and classic hair/skirt do not suppress glow behind them.** Official blends particles
  with their custom colour factors plus the alpha-pool suppression factors `ZERO, ONE_MINUS_SRC_ALPHA`
  (`OFF/newview/lldrawpoolalpha.cpp:774`), and avatar alpha goes through the same pool, so both dim the glow
  behind them. Ours skip particles and `TransparentPhaseAvatarJoint` entries in both glow paths (the in-pass
  path keeps alpha with `ZERO, ONE` for them). Adding it to the in-pass path is free, but the separate
  water-exclusion fallback would need matching redraws so glow does not change when the mask toggles (see
  renderer-todo E8).
  *Done 2026-12-17 for the in-pass glow path:* particle draws and the classic hair/skirt joint colour passes now use
  `SetSceneBlendFuncSuppressingGlow` (their own colour factors plus alpha `ZERO, ONE_MINUS_SRC_ALPHA`), at no extra
  draw cost. Verified live in London City: in-pass glow active, in-pass vs fallback screenshots differ by mean
  1.0/0.46 (inside the animation noise of 2.29 measured for E7). Water-exclusion frames still use the separate
  glow pass without particle/hair suppression; that is folded into renderer-todo E8.

### Suggested order

1. R1 (brightness), R3 (colour multiply), R2 (0.9), R4 (fullbright haze): four small shader edits
   that change the look of every scene; re-save baselines once, after all four.
2. R5 (probe ambiance), R7 (mirror gloss), R8 (glare), R6 (SSR gate).
3. R13 + R14 (shadow fade and hardware PCF).
4. R19 (light selection), then R18 (SSAO on irradiance).
5. R9/R10 (water), R22/R23 (sun and moon), R25/R26 (probe parallax and weights).
6. R29/R30 (texture demand, particle culling).

## O. Object rendering audit round 3 (2026-12-16, read-only comparison, nothing implemented)

Scope: how faces are sorted into passes, alpha blending and its draw order, texture coordinates
and texture state. Lighting maths is section R. Official files read: `OFF/newview/llvovolume.cpp`
(`rebuildGeom` 5760-6060, `registerFace` 5440-5600, `genDrawInfo` 6273-6960, `animateTextures` 605),
`pipeline.cpp` (`getPoolTypeFromTE` 1781, `postSort` 3655-3740), `lldrawpoolalpha.cpp` (whole file),
`llspatialpartition.cpp/.h` (group depth, comparators), `lldrawable.cpp:871` (`updateDistance`),
`llface.cpp` (`canRenderAsMask`, `planarProjection`, `getGeometryVolume` 1470-1990),
`llviewertextureanim.cpp`, `lldrawpoolbump.cpp`, `lldrawpoolwaterexclusion.cpp`,
`OFF/llrender/llimagegl.cpp` (`analyzeAlphaData`). Ours: `AV/Controls/WorldViewport.cs`
(`DrawSceneBatches` 16575-17100, `DrawBatch` state 17590-17670, `DrawHud` 16122, `DrawParticles`
17892, `DrawGlowMask` 12219), `AV/World/WorldMaterials.cs`, `AV/ViewModels/MainViewModel.RenderWorld.cs`
(`ToWorldMaterial` 9785, `ApplyLegacyMaterial` 9820, `ApplyPbrOverride` 9856),
`AV/World/SecondLifeSceneGeometry.cs` (alpha resolve 4602, planar 5365, transform bake 5325).

Checked and found matching (no work needed): the colour-alpha threshold (byte < 255 equals the
official `< 0.999`); the 1-bit mask verdict (`WorldPixelAlpha.IsAlphaMask` is `analyzeAlphaData`
line for line, including `length / 48`); the auto-mask gates (never rigged, never HUD, face alpha 1,
no glow, no material in blend mode); cutoffs (auto mask 0.33, grass/tree 0.5, material cutoff/255,
glTF cutoff); `DIFFUSE_ALPHA_MODE_EMISSIVE` and `NONE` ignoring texture alpha; a blended face with
alpha 0 and no glow being skipped (G21); specular colour / environment taken from the material only
when it has a specular map, otherwise from the shiny table (`SelectLegacySpecular`); planar mapping
(`ApplyPlanarMapping` equals `planarProjection` with the scaled position); the legacy centred
transform (`CenterLegacyTextureTransform` equals `xform`); the texture-animation frame counter
(`ComputeFrame` equals `animateTextures`, all modes); glTF `doubleSided` disabling culling; particles
drawn without culling and with their own blend factors; HUD drawn opaque first, then blended faces
back to front; a glTF face ignoring the TextureEntry alpha when choosing its pass. A fully opaque
texture that merely has four channels is "alpha" officially but then qualifies as a mask, so our
pixel-based `HasAlpha` gives the same picture except on rigged faces, where ours (opaque) is the
better result.

### O-A. Wrong results

- [x] **O1. A legacy material in blend mode on a texture without alpha is drawn as a sorted
  transparent face. (confirmed, high impact)** `ApplyLegacyMaterial`
  (`MainViewModel.RenderWorld.cs:9822-9831`) maps `DiffuseAlphaMode == 1` straight to
  `WorldAlphaMode.Blend`. Blend is the *default* mode of `LLMaterial`
  (`OFF/llprimitive/llmaterial.cpp:108`), so most faces that only got a normal or specular map carry
  it. Official (`getPoolTypeFromTE`, `pipeline.cpp:1781`): the mode is only looked at when the face
  is already alpha, i.e. `te alpha < 0.999` or the diffuse texture has 4 (or 2) components; an
  opaque texture goes to the material pass, where `genDrawInfo` (`llvovolume.cpp` ~6745, "HACK")
  rewrites blend to none. Effect in ours: opaque walls, floors and furniture with materials lose
  depth writes, are depth-sorted against each other and against glass (popping, wrong overlaps,
  things showing through), skip the opaque shadow/SSAO path and cost a sort entry each. Fix: for mode
  1 keep `AlphaMode = Opaque` and set a new flag (for example `BlendWhenTextureHasAlpha`) that
  `ResolveTextureAlpha` / the cell resolve at `SecondLifeSceneGeometry.cs:4602` /
  `WorldViewport.cs:15916` turn into Blend once the texture is known to have alpha (never into
  an auto mask: `canRenderAsMask` returns false for a blend-mode material). Colour alpha below 1
  still forces Blend, as now. While the texture is not loaded the face stays opaque, as in the
  official viewer. Performance: fewer blend batches, more early-Z; a pure win.
  Done: mode 1 now stays `Opaque` with `AutoDetectAlpha`, so `ResolveTextureAlpha` and both cell resolves turn it into Blend only once the texture has alpha (never an auto mask: the legacy id blocks `CanAutoAlphaMask`); colour alpha below 1 still forces Blend, modes 0/2/3 unchanged. Verified by `WorldMaterialParityTests.BlendModeMaterialOnAnOpaqueTextureStaysOpaque` and the updated `WorldMaterialLegacySpecularTests`.
- [x] **O2. Rigged (worn mesh, animesh) alpha faces are sorted with a tie and never write depth.
  (confirmed, visible as flicker and wrong layering on avatars)** Ours puts every blend batch in one
  list sorted by `Depth` only (`WorldViewport.cs:16762`, `:16804`); a skinned batch's depth is the
  avatar root (`:16991`, `BatchCenter` 6095), so all alpha layers of one avatar have the same key and
  `List.Sort` (unstable) orders them arbitrarily, changing as other entries come and go. Official:
  1. rigged alpha is a separate pre-pass, drawn **before** all other alpha, with **depth writes on**
     (`LLDrawPoolAlpha::renderPostDeferred` -> `forwardRender(true)`, `lldrawpoolalpha.cpp:203-207`,
     `write_depth = rigged || ...` `:239`);
  2. its groups are not distance-sorted: `CompareRenderOrder` (`llspatialpartition.h:240`) orders by
     avatar, then by `mRenderOrder` descending, where `mRenderOrder` counts attachments in
     attachment-point-id order, then list order (`llvoavatar.cpp:3190-3262`);
  3. inside a group rigged faces keep their build order (linkset order, then face number): "alpha
     sort rigged faces by maintaining original draw order" (`llvovolume.cpp:6341-6350`).
  Fix: give skinned blend batches a stable key (avatar, attachment order, link index, face index),
  draw them first in that order with depth writes on, then draw the non-rigged list as today. The
  wearer's layering (hair over head, clothing over body) then follows attachment order like the
  official viewer, and world glass or particles behind an avatar stop bleeding through worn alpha.
  Fragments below alpha 0.004 must be discarded in this pass (O10) or fully clear texels punch
  holes into what is behind them. Cost: none (same draws, one state change).
  Done: rigged blend batches (skinned, avatar-volume picked) form a pre-pass phase of each water pool drawn before all other alpha with depth writes and the 0.004 discard, ordered by avatar root depth then batch build index (stable, no tie flicker; `TransparentPhaseRigged`, `WorldViewport.TransparentOrder.cs`). Verified by `WorldTransparentOrderTests.AlphaListOrdersPoolsPhasesThenDepthWithStableTies`, fixture crowd + render regression. Left: the exact official attachment order (attachment-point id, then list order) needs the avatar overlay builder to keep per-attachment blend groups instead of merging per material (avatar code); live check of worn alpha layering on a real outfit.
  Done (follow-up): the overlay builder tags rigged worn faces with `AttachmentRenderOrder` (attachment point, then the linkset root's local id as the list-order proxy), keeps each attachment's rigged blend faces in their own group, and emits one avatar's rigged blend batches in descending order, so the viewport's build-order rigged pass is CompareRenderOrder. Opaque/mask geometry still merges across attachments. Verified by `RiggedBlendAttachmentsStayApartInDescendingAttachmentOrder` and the fixture regression. Not yet checked live on a layered outfit.
- [x] **O3. Water exclusion uses the wrong texture id. (confirmed)** `ToWorldMaterial`
  (`MainViewModel.RenderWorld.cs:9790`) treats `IMG_INVISIBLE` (`3a367d1c-...`) as the exclusion
  surface. Official: a face is an exclusion surface (`PASS_INVISIBLE`, drawn only into the water
  mask by `LLDrawPoolWaterExclusion`) when its texture's GL format is `GL_ALPHA`, which is true only
  for the two built-in ramps `IMG_ALPHA_GRAD` `e97cf410-8e61-7005-ec06-629eba4cd1fb` and
  `IMG_ALPHA_GRAD_2D` `38b86f85-2575-52a9-a531-23108d8da837` (`llviewertexturelist.cpp:181-188`,
  `llvovolume.cpp:6833-6881`), and only when the face is not alpha (colour alpha >= 0.999), is not an
  attachment and is not rigged mesh. The build tool's "hide water" option sets `IMG_ALPHA_GRAD`
  (`llpanelface.cpp:1146,3241`). `IMG_INVISIBLE` on a prim is an ordinary (transparent) texture
  there. Effect in ours: boats and docks that hide water show a striped gradient texture and the
  water inside them, and prims textured with `3a367d1c` wrongly cut holes in the water. Fix: test the
  two ramp ids (add the three context conditions), stop treating `3a367d1c` specially on prims, and
  on attachments / rigged meshes draw nothing for those faces. Neither id needs a download.
  Done: `IsAlphaRampTexture` (IMG_ALPHA_GRAD / IMG_ALPHA_GRAD_2D) marks a face with colour alpha 255 as the exclusion surface and drops its texture (alpha ramp faces are never fetched); `3a367d1c` is an ordinary, fetched texture; worn and rigged avatar meshes no longer draw into the water mask. Verified by `AlphaRampTexturesBecomeWaterExclusionSurfaces`; fixture mask view unchanged.
- [x] **O4. Texture animation is ignored on PBR faces. (confirmed)**
  `GetShaderTextureTransform(float)` (`WorldMaterials.cs:384`) returns the static transform when
  `UsesCenteredTextureTransform` is false. Official: the animation matrix is `texture_matrix0` and
  `texture_transform()` (`SH/class1/deferred/textureUtilV.glsl:62`, used by `pbropaqueV.glsl:85-88`)
  applies it **first**, in SL's bottom-left UV space, then the KHR transform of each of the four
  maps. The matrix is built in `LLVOVolume::animateTextures` (`llvovolume.cpp:605-675`) from the
  animated channel(s) plus the *Blinn-Phong* TextureEntry scale/offset/rotation for the channels
  the animation does not drive: translate(-0.5), rotate, scale, translate(offset + 0.5). Fix: for a
  PBR face with an animation compute that centred legacy transform and apply it to the surface UV
  before the existing glTF transform path (one extra `vec4` + rotation uniform, or bake it into the
  existing per-map transforms on the CPU). Animated PBR water, screens and conveyor belts are
  currently frozen.
  Done: PBR faces keep the TextureEntry transform and animation (`TextureEntryTransform`, `TextureAnimation`); `TryGetPbrTextureAnimationTransform` builds the centred animated matrix and the shader applies it to UV set 0 before the KHR transforms (`uTextureAnimation` vec4 + `uTextureAnimationRotation` vec3, both through the material uniform cache; no sampler). Verified by `PbrTextureAnimationUsesTheAnimatedTextureEntryTransform` and `ShaderCarriesTheMaterialParityTerms`; needs a live look at an animated PBR face.
- [x] **O5. Normal and specular maps do not follow a texture animation. (confirmed)** Ours uses
  `material.NormalTextureTransform ?? baseTransform` (`WorldViewport.cs:17518`), so a legacy
  material's own normal/specular repeats stay fixed while the diffuse scrolls. Official
  (`llface.cpp:1660-1664`, `:1848`, `:1867`, "texture animation is in play, override specular and
  normal map tex coords with diffuse texcoords"; `materialV.glsl:91-98` multiplies all three
  texcoords by `texture_matrix0`): when the **prim** has a texture animation, every face's normal
  and specular coordinates use the diffuse transform (animated on animated faces, the plain diffuse
  TextureEntry transform on the others) and the material's normal/specular repeat, offset and
  rotation are ignored. Fix: when `TextureAnimation` is set on the prim, pass the animated base
  transform for the normal and specular samplers; this needs the "prim has an animation" fact on
  faces the animation does not target (today only targeted faces get `TextureAnimation`,
  `MainViewModel.RenderWorld.cs:9735`).
  Done: every face of a prim with a texture animation gets `PrimTextureAnimated`; `MapsFollowBaseTransform` (legacy material, centred UVs) makes DrawBatch pass the base (animated) transform for the normal and specular maps. Verified by `AnimatedPrimsMakeLegacyMapsFollowTheDiffuseTransform`.
- [x] **O6. Standard legacy bump maps (codes 3-17) are not drawn, and code 3 is misread.
  (confirmed)** `WorldViewport.cs:17528-17535` enables the shader's emboss only for `Bump` 1-3 and
  the shader treats 3 as "both" (`:9591`). Official (`lldrawpoolbump.cpp:93-165`, `:443-470`): 1 =
  brightness and 2 = darkness, generated from the face's own diffuse texture; 3-17 are fixed
  textures from `OFF/newview/app_settings/std_bump.ini`, in this order:
  3 woodgrain `058c75c0-a0d5-f2f8-43f3-e9699a89c2fc`,
  4 bark `6c9fa78a-1c69-2168-325b-3e03ffa348ce`,
  5 bricks `b8eed5f0-64b7-6e12-b67f-43fa8e773440`,
  6 checker `9deab416-9c63-78d6-d558-9a156f12044c`,
  7 concrete `db9d39ec-a896-c287-1ced-64566217021e`,
  8 crustytile `f2d7b6f6-4200-1e9a-fd5b-96459e950f94`,
  9 cutstone `d9258671-868f-7511-c321-7baef9e948a4`,
  10 discs `d21e44ca-ff1c-a96e-b2ef-c0753426b7d9`,
  11 gravel `4726f13e-bd07-f2fb-feb0-bfa2ac58ab61`,
  12 petridish `e569711a-27c2-aad4-9246-0c910239a179`,
  13 siding `073c9723-540c-5449-cdd4-0e87fdc159e3`,
  14 stonetile `ae874d1a-93ef-54fb-5fd3-eb0cb156afc0`,
  15 stucco `92e66e00-f56f-598a-7997-048aa64cde18`,
  16 suction `83b77fc6-10b4-63ec-4de7-f40629f238c5`,
  17 weave `735198cf-6ea0-2550-e222-21d3c6a341ae`.
  Each is turned into a normal map once
  (`generateNormalMapFromAlpha`, `:809-851`: height = the image's last channel, neighbours wrap,
  `RenderNormalMapScale` 64, sum of the four cross products) and sampled with the face's diffuse
  texture coordinates (`bumpF.glsl:57`). Fix: map 3-17 to those ids, generate the normal map on the
  CPU when the texture decodes (cache it like any data map, keep it uncompressed per T3) and set it
  as the face's `NormalTextureId` with the base transform; then the existing normal-map path draws
  it and no shader change or sampler is needed. For 1 and 2 the official formula is
  `normgenF.glsl`: luminance weights (0.2995, 0.5875, 0.1145) on the **sRGB** texel (ours linearises
  first), darkness = `1 - l`, height differences times 512 against `norm_scale` 64, with mipmaps;
  ours uses strengths 4 and 3 on a 4-tap gradient at a fixed `1/64` texel. Generating these two on
  the CPU as well would remove four texture fetches per fragment from every bumped face.
  Done: codes 3-17 map to synthetic normal-map ids (`WorldStandardBumpMaps`); the std_bump.ini texture is fetched through `WorldTextureAssetService`, `GenerateNormalMap` ports generateNormalMapFromAlpha (last channel, wrap, scale 64, four cross products) and the result is applied as an uncompressed mipmapped texture on the face's `NormalTextureId` (a legacy material's own normal map still wins); code 3 is no longer "both"; the shader emboss for 1/2 now uses normgenF's weights on the stored sRGB texel, darkness = inverted, strength 4. Verified by `StandardBumpCodesReferenceGeneratedNormalMaps`, `StandardBumpNormalMapFollowsGenerateNormalMapFromAlpha`, `StandardBumpNormalMapAssetIsMipmappedAndUncompressed`.
  Live look (2026-12-19, follow-up closed): `--feature gui-peer-bump-maps` (NopBot) rezzed seventeen white 1 m
  cubes in Sandbox Island with bump codes 1-17 on every face and deleted them after 300 s; the badcoder viewer
  showed each std_bump.ini pattern (suction, siding, discs, stone tile, stucco, ...) tiled once per face, with
  relief strongest on the faces the sun rakes and faint on sunlit tops, and no seams or broken normals. Codes 1-2
  on a flat white texture correctly show no relief. Not compared side by side with the official viewer (not
  installed).
  Left: codes 1/2 are still sampled in the shader at a fixed 1/64 step instead of CPU-generated per-texel maps with mips (memory per bumped diffuse texture vs four fetches); std bump appearance needs a live check (fixture is offline).
  Done (follow-up): no CPU map is needed for 1/2. normgenF's four cross products reduce exactly to normalize(4 (hL - hR), 4 (hU - hD), 1) per texel, which the shader already evaluates with a one-uploaded-texel step (`uBaseTexel`; 1/64 is only the fallback before upload). The remaining difference was minification: the official samples a mipmapped normal map (average slope), while ours flattened as the taps fell inside one blurred mip texel. The step now follows the pixel footprint (at least one texel) and the difference is rescaled to a per-texel slope, so distant faces keep their bumps without the per-texture memory of a generated map. Verified by the `WorldMaterialParityTests` shader checks. Standard bumps 3-17 are still unchecked on live content.

### O-B. Draw order and blending

- [x] **O7. Particles are drawn after all world transparency instead of being sorted with it.
  (confirmed)** `DrawParticles` runs after `DrawSceneBatches` and the impostor cards
  (`WorldViewport.cs:5371-5406`). Official: particle groups are ordinary entries of the alpha group
  list, sorted by depth with every other alpha group (`pipeline.cpp:3732`) and split by the water
  plane like them. Effect in ours: smoke or sparks behind a window, behind water or behind a
  transparent prim are painted over it. Fix: add each particle group to the transparent list as one
  entry (depth = group centre) whose draw issues that group's batches; the list is already
  sorted every frame.
  Done: particle runs are ordinary entries of the sorted alpha list (and of the pre/post water pools by their height range); particle simulation/capture/upload moved before the scene pass, particle state switches go through the uniform/texture/blend caches. Verified by fixture `-Alpha 1` (particles between the panes are dimmed by the panes in front, `transparentOrder particleInterleave=false` shows them painted over), unit tests, render regression. Cost (Debug fixture, interleaved A/B medians): particle submit 0.46 -> 0.66 ms, scene draw +0.3 ms with 17 particle runs among 30 alpha draws.
- [x] **O8. Blended world faces sort per merged batch, the official per face. (design gap)**
  Static cells merge blend faces of the same material inside an 8 m bucket into one batch and sort
  by the batch centre (`Vector3.Dot(sortCenter - eye, forward)`, `WorldViewport.cs:17063`). Official:
  faces of a spatial group are sorted far-to-near by `LLFace::mDistance` =
  `dot(faceCentre - eye, at) - 0.25 * dot(|faceExtent|, |at|)` component-wise, i.e. toward the
  front of the box (`lldrawable.cpp:905-919`), groups by the same formula on the group bounds
  (`llspatialpartition.cpp:680-692`), and faces are re-sorted only when the camera has moved enough
  to mark the group `ALPHA_DIRTY`. Two interleaved materials in one bucket (window panes with
  different tints, layered foliage cards) therefore draw in the wrong order in ours. Options: do
  not merge blend faces across objects (keep per-object batches, the count is small after O1), or
  sort the triangles' index ranges per face inside the cell when the camera moves more than a
  threshold. Measure blend batch count after O1 before choosing.
  Done: per-face sort of visible static blend faces (face table per cell from pick-tag runs, official `mDistance`), greedy runs of one material that only skip a run they do not overlap on screen (projected bounding spheres, 24-run lookback, 16 m depth span), drawn through a sorted VAO over the arena vertices with a dynamic index buffer; re-sorted only when the face set changes or the eye moves 0.1 m / turns 1 degree. Verified by unit tests (run builder, face depth, sphere projection) and fixture `-Alpha 8`: overview 18 runs vs 18 merged batches, spawn view 29 runs vs 27 batches (scene draw median 2.21 -> 2.36 ms Debug), re-sort 0.13-0.32 ms + upload 0.1-0.24 ms Debug.
- [x] **O9. The water split uses the batch centre and no clip. (confirmed, minor)** Ours sends a
  blend batch to the pre- or post-water list by its centre height (`WorldViewport.cs:16736-16750`).
  Official (`lldrawpoolalpha.cpp:584-603`, `prepare_alpha_shader` `:113-121`): a group is drawn in
  **both** passes when its bounds straddle the water height, and the alpha shaders discard the
  fragments on the wrong side of the water plane (`waterSign`, `waterPlane`); the pre-water pass
  also writes depth ("needed for accurate water fog", `:243`). Ours: the underwater half of a
  straddling object is missing from the refraction copy and gets no water fog. Fix: add
  straddling batches to both lists and reuse the existing `uWaterClip` discard with a sign.
  Done: bounds-based split like the official group test (straddling entries draw in both pools with a signed `uWaterClip` discard), the pre-water pool writes depth, the water surface opens the post-water list (POOL_WATER before POOL_ALPHA_POST_WATER). Verified by `WaterPoolsFollowTheOfficialGroupBoundsTest`, the order test and render regression (water view unchanged).
- [x] **O10. No minimum-alpha discard on blended fragments. (confirmed, small GPU win)** Official
  alpha shaders discard below `MINIMUM_ALPHA` 0.004 (`lldrawpoolalpha.cpp:64,131`), 0.1 while
  rendering an impostor, and 0 when the draw has a custom blend function whose factors are not
  source alpha (particles with additive-style blends, `:742-750`). Ours only discards in mask mode
  (`WorldViewport.cs:9654`). Needed by O2 and by any pass that writes depth for blended faces (the
  classic hair depth-only pass currently writes depth for fully clear texels); also saves blending
  work on the large clear areas of foliage and hair cards.
  Done: blend fragments discard below `uAlphaCutoff` = 0.004 (0 for water and the emissive/glow pass, 0.33 in the DoF depth pass); particle runs whose blend uses no source alpha discard at 0. Verified by shader string test and render regression. Left: the 0.1 threshold while capturing avatar impostors (impostor capture is avatar code).
  Done (follow-up): `RenderAvatarBake` draws its blended batches with `ImpostorMinimumAlpha` 0.1 (MINIMUM_IMPOSTOR_ALPHA) and restores 0.004 afterwards.
- [x] **O11. Glow is not attenuated by transparent surfaces in front of it. (confirmed, minor)**
  Official blends alpha with `(ZERO, ONE_MINUS_SRC_ALPHA)` ("glow suppression",
  `lldrawpoolalpha.cpp:249-252`), so a 60 % opaque window removes 60 % of the glow already written
  behind it, then adds the blended face's own glow per group (`:757-833`). Ours rebuilds the glow
  mask after the scene, depth-tested only (`DrawGlowMask`, `WorldViewport.cs:12219`); blend faces
  do not write depth, so a glowing sign behind dark glass blooms at full strength. Fix inside the
  existing pass: after the opaque glow batches, draw the visible blend batches into alpha with
  `glBlendFuncSeparate(ZERO, ONE, ZERO, ONE_MINUS_SRC_ALPHA)`, then the blend faces' own glow.
  Only worth it if someone notices; it costs one more submission of the blend list.
  Done: after the opaque glow in `DrawGlowMask`, every sorted blend entry nearer than the farthest glow batch multiplies the glow alpha by (1 - alpha) (`glowAttenuate`, blend ZERO/ONE_MINUS_SRC_ALPHA), then blended glow faces add their own glow in order; skipped when no glow is visible. Verified by fixture `-Alpha 1`: the glowing block behind six 45 % panes no longer blooms (`transparentOrder glowSuppression=false` for the old look).

### O-C. Texture state

- [x] **O12. A face whose texture has not arrived is white; the official shows mid grey.
  (likely)** Ours binds a fallback and samples `vec4(1.0)` when the texture is missing
  (`BindTexture` `WorldViewport.cs:18250`, shader `:9548`). Official binds
  `LLViewerFetchedTexture::sDefaultImagep`: `0x77` grey (`llviewertexture.cpp:373`) replaced by the
  `IMG_DEFAULT` asset once that loads (`:415`, `:833-836`). White faces at login are roughly twice
  as bright as the official grey and flash when the texture lands. Fix: make the fallback sample
  sRGB `0x77` (opaque) for the base map only.
  Done: a set but not resident base, specular/ORM, emissive or terrain texture binds a 1x1 `0x77` grey (`LLViewerTexture::bindDefaultImage`, which the official uses for every unit); empty ids keep white / bare factors; a pending normal map stays flat. Verified by `PendingTexturesUseTheOfficialDefaultGrey`, build and fixture regression (fixture textures are resident); the login grey needs a live look.
- [x] **O13. PBR occlusion comes from a separate texture slot. (verify)** Official PBR materials
  have four textures; ambient occlusion is the **red channel of the metallic-roughness (ORM)
  texture** (`pbropaqueF.glsl:40`, `specularMap` = "Packed: Occlusion, Metal, Roughness"). Ours has an `OcclusionTextureId` with its own sampler and
  transform (`WorldViewport.cs:17400`). Confirm that for Second Life material assets the occlusion
  slot is always the ORM texture (then the fifth sampler is only needed for imported glTF scenes and
  could be dropped from the common path).
  Done: closed by M5 - Second Life material assets take occlusion from the ORM red channel; the separate occlusion sampler is only used by imported glTF mesh materials (an empty id costs no bind). Verified by `MaterialAssetsReadOnlyTheOfficialGltfFields` and the shader string test.
- [x] **O14. Depth of field ignores transparent faces. (confirmed, only with DoF on)** After the
  alpha pass the official redraws alpha faces depth-only with a 0.33 cutoff
  (`lldrawpoolalpha.cpp:209-226`), so mostly opaque glass and foliage focus at their own distance.
  Ours leaves the depth of what is behind them.
  Done: with DoF on, post-water non-rigged sorted alpha entries redraw depth-only at a 0.33 cutoff after the glow mask, before the DoF pass reads scene depth. Verified by fixture (`dof enabled=true`, `depthOfFieldAlphaDraws`=6 for the pane stack).

### Suggested order

1. O1 (one material rule; removes most false transparency), then re-measure blend batch counts.
2. O3 (two ids) and O12 (fallback colour): small and isolated.
3. O2 + O10 together (rigged alpha order, depth and the 0.004 discard).
4. O4 + O5 (texture animation on PBR and on normal/specular maps).
5. O6 (standard bump maps), O7 (particles in the sorted list), O9.
6. O8 only if layering errors remain after O1; O11, O13, O14 last.

## V. Avatar rendering audit round 3 (2026-12-16, read-only comparison, nothing implemented)

Scope: textures, alpha, visibility and draw order of avatars (not lighting). The official side was
read by a helper agent; items marked **re-checked** had our side (and the key official lines) read a
second time while writing this list, the others rest on the helper's reading of both sides and
should be opened before porting. Rigged-attachment alpha order and depth is O2 (add to it: the
overlay's `MergeGroups`, `AV/World/WorldAvatarOverlayBuilder.cs:1887-1900`, merges blend faces per
material within one avatar root, which also has to stop for the official attachment order to hold).

Checked and found matching (no work needed): body, head and eyes alpha-tested at 0.2 with depth
writes (`ApplyAvatarFaceAlpha`); the hair/skirt pass sequence (3 passes above 64x64 px, inside then
outside below) apart from V7; parts hidden by an `IMG_INVISIBLE`, `IMG_DEFAULT_AVATAR` or null bake,
skirt only with a skirt bake; loading cloud and the 60 s texture wait; jelly-doll selection, colour,
hidden attachments and no shadow; blocked avatars hidden; impostors cast no shadow; rigged faces
never auto-mask, non-rigged worn faces mask at 0.33; mouselook hides the self body and all non-HUD
attachments; hover height; bake download priority and separate bake cache; no avatar-specific mip
or anisotropy rule on either side.

- [x] **V1. The classic body is hidden by a heuristic instead of the Bakes-on-Mesh rule.
  (confirmed, re-checked, high impact)** Ours: `HidesClassicBody`
  (`WorldAvatarOverlayBuilder.cs:364-395`, applied ~578) drops the whole system body (head, eyes,
  hair, skirt included) when any skinned mesh is worn on attachment point 40 (Avatar Center).
  Official: `LLVOAvatar::updateMeshVisibility` (`OFF/newview/llvoavatar.cpp:8979-9076`) scans every
  attachment's root and children for faces textured with an `IMG_USE_BAKED_*` id and hides only the
  matching part: HEAD hides head and eyelashes, EYES both eyeballs, HAIR the hair, UPPER, LOWER,
  SKIRT their meshes; LEFT_ARM, LEFT_LEG and AUX1-3 hide nothing; applied only when the avatar's
  overall appearance is normal. A rigged mesh without such a face hides nothing: the body then
  disappears only through its bake (alpha wearable -> 0.2 cut, or an invisible bake). Effects in
  ours: a classic avatar with rigged clothing on Avatar Center loses head and hair; a Bakes-on-Mesh
  body worn on any other point keeps the system body underneath (z-fighting), because those users
  wear no alpha layer. Fix: build six per-avatar "bake in use" flags from the worn objects' face
  texture ids and pass them to `CreateAvatarGeometryOptions`
  (`AV/ViewModels/MainViewModel.RenderWorld.cs:3242-3255`); delete the attachment-point rule (keep
  "wait for pending mesh pieces" only as a load-time nicety if still wanted).
  Done: per-avatar bake mask from every worn root/child face (HUDs and hidden objects included, universal bakes ignored, a still-downloading mesh piece defers only its own bakes) hides classic slots in the overlay body (`WorldAvatarBakeVisibility`, `AddBody` vertex compaction); the Avatar Center rule is gone; jelly avatars ignore it. Verified by unit tests (`WorldAvatarOverlayTests`, `AvatarBakeParityTests`); live Bakes-on-Mesh avatars not checked (no login).
- [x] **V2. A remote avatar goes back to the loading cloud on every outfit change. (confirmed,
  re-checked)** `ApplyAvatarAppearanceCore` removes the avatar from `_avatarTexturesEverLoaded`
  when its bake ids change (`MainViewModel.RenderWorld.cs:2925-2930`), and
  `IsAvatarAppearanceCloudedCore` (~5839) then clouds it until the three new bakes decode (up to
  60 s), hiding body and attachments. Official: after the first full load only `rez_status == 0`
  can cloud an avatar again (`llvoavatar.cpp:8650-8661`), and `updateMeshTextures` keeps the previous
  bake on the meshes until the new one has reached discard 5 (`SWITCH_TO_BAKED_DISCARD`, `:189`,
  `:9190-9220`). Fix: never re-cloud a loaded avatar; keep the previous face material until the new
  texture is resident.
  Done: a revealed avatar never re-clouds; bake faces keep the previous resident bake until the new one is resident (`HoldPreviousBakes`, swapped by the 4 Hz load pass). Verified by unit tests; live outfit change not checked.
- [x] **V3. Universal bake slots are unsupported. (confirmed, re-checked)** `TryGetBakedFaceIndex`
  (`AV/Character/SecondLifeAvatarGeometryBuilder.cs:74-110`) and the bake name table
  (`MainViewModel.RenderWorld.cs:1214-1223`) know six bakes. Official has eleven: add
  `IMG_USE_BAKED_LEFTARM ff62763f-d60a-9855-890b-0c96f8f8cd98`,
  `LEFTLEG 8e915e25-31d1-cc95-ae08-d58a47488251`, `AUX1 9742065b-19b5-297c-858a-29711d539043`,
  `AUX2 03642e83-2bd1-4eb9-34b4-4c47ed586d2d`, `AUX3 edd51b77-fc10-ce7a-4b3d-011dfc349e4f`
  (`OFF/llcommon/indra_constants.cpp:86-90`), avatar texture-entry faces 40-44
  (`TEX_LEFT_ARM_BAKED` .. `TEX_AUX3_BAKED`, `OFF/llappearance/llavatarappearancedefines.h`) and bake
  names `leftarm`, `leftleg`, `aux1`, `aux2`, `aux3`. Today a face using one of these downloads the
  sentinel itself, which is the placeholder image with "BAKED" written on it.
  Done: the five universal ids map to faces 40-44 with names leftarm..aux3; a universal bake downloads only once a worn face references it. Verified by unit tests; live universal-bake content not checked.
- [x] **V4. A Bakes-on-Mesh face whose bake is invisible or missing draws wrongly. (confirmed for
  the invisible case)** Official `getBakedTextureForMagicId` (`OFF/newview/llviewerobject.cpp:5339-
  5370`): an undefined bake gives `IMG_DEFAULT`; an `IMG_INVISIBLE` bake is used as it is, so the
  face is fully transparent; animesh roots and HUD attachments keep the sentinel texture. Ours:
  `TryResolveBakedTexture` (`WorldAvatarOverlayBuilder.cs:1870-1884`) copies the avatar face's
  texture id, which `ToWorldMaterial` already turned into `Guid.Empty` for an invisible bake, so the
  face is drawn untextured in its face colour. Only the overlay path resolves these ids; worn
  flexible or animated linksets built by the dynamic mesh do not (inferred: no other caller).
  Fix: carry "invisible" through and drop the face; map undefined to the default image; resolve
  in the dynamic path too. Do this together with O3, which changes what `IMG_INVISIBLE` means.
  Done: an invisible bake (the `IMG_INVISIBLE` id or the empty water-exclusion form) makes the face fully transparent (culled); an undefined bake shows `IMG_DEFAULT`; worn flexible/glTF linksets on the dynamic mesh resolve through the same function, animesh keeps the sentinel. Verified by unit tests.
- [x] **V5. Avatars past the full-detail limit are white mannequins. (confirmed by the helper)**
  Official: every avatar ranked beyond `RenderAvatarMaxNonImpostors` is an impostor of its real
  appearance (`shouldImpostor`, `llvoavatar.cpp:11168-11178`), except closer than
  `1 + bounding half size` metres (`:4521`). The card is drawn in the avatar pool's opaque pass with
  alpha test 0.01 and depth writes (`lldrawpoolavatar.cpp:498,557`), from albedo/normal/specular
  targets, so it is relit and fogged each frame; its resolution is the next power of two of the
  on-screen size, at most 512 (`pipeline.cpp:11003`). Ours: beyond the nearest 12
  (`WorldAvatarOverlayBuilder.cs:43`) avatars are untextured white low-poly proxies
  (`AV/World/WorldAvatarProxyBuilder.cs:104,129-141`); cards exist for at most 4-8 of the farthest
  full avatars beyond 18 m (`AV/Controls/WorldViewport.Impostors.cs:24-32`), fixed 256x256 with
  baked lighting, alpha-blended without depth writes (discard 0.02, `:630-632`, `:850`) and drawn
  after the whole scene pass (`WorldViewport.cs:5381`), so a card paints over nearer glass, water
  and particles. Fix in two steps: (1) draw cards in the opaque phase with depth writes and a 0.01
  cutoff (cheap, fixes the overdraw); (2) use cards instead of white proxies for over-limit avatars,
  sized from projected size up to 512, refreshed round-robin within the existing bake budget.
  Done: step 1, cards drawn inside the scene pass after the opaque batches (before transparency) with depth writes and a 0.01 cutoff. Verified by the fixture crowd (`-Avatars 12`, 5 cards drawn, regression passes). Left: step 2 (cards for over-limit avatars, projected-size resolution, relighting from G-buffer-like targets).
  Done (follow-up): step 2. The nearest 24 remote avatars get full geometry built (`DefaultMaximumBuiltRemoteAvatars` = 12 full + 12 card) and are posed. Every built avatar ranked past 12 is a forced card (`ShouldForceImpostor`, two-rank hysteresis) unless it is within 2.5 m of the camera; only avatars past 24 stay proxies. The card pool grew to 20. The bake floor shrinks with the active count and is capped at a 5% duty cycle after a slow bake. Two pre-existing starvation bugs fixed along the way. (a) Bakes waited for any static build or its upload; animesh regions rebuild continuously, so live Ahern never baked. Now only remote-overlay uploads defer a bake. (b) A never-baked active avatar without uploaded batches won the oldest-first pick every frame and blocked all others; candidates without batches are now skipped during selection. Live Ahern: 2-3 forced cards, ~290 bakes in a few minutes, impostors on/off within noise. Fixture `-Avatars 16`: 4 forced + 4 preferred cards drawn. Verified by `AvatarsPastTheFullDetailRankAreForcedCardsWithHysteresis`; regression passes. Deliberate deviations: cards stay 256 px with baked lighting (no relit G-buffer card). Bakes right after a remote-overlay upload can still stall 15-50 ms on ANGLE (`lastSlowBake` diagnostics).
- [x] **V6. Eyelashes are never drawn. (confirmed, re-checked)** `IncludeEyelashes = false` is
  hard-coded (`MainViewModel.RenderWorld.cs:3252`); the geometry builder already supports them
  (`SecondLifeAvatarGeometryBuilder.cs:335`). Official `renderTransparent`
  (`llvoavatar.cpp:5555-5563`): drawn whenever the head bake is visible, with the head bake,
  blending on, one pass, discard below 0.2; hidden together with the head (V1).
  Done: eyelashes built whenever the head is (hidden with the head by V1). They share the head material slot, so they are alpha-tested at 0.2 with depth writes instead of blended (official blends one pass with a 0.2 discard; visually the same at the 0.2 edge). Verified by unit tests; not checked on a live classic avatar.
- [x] **V7. Hair and skirt write depth for fully clear texels. (confirmed)** The official
  transparent sequence runs under the avatar alpha shader with `minimum_alpha` 0.2
  (`lldrawpoolavatar.cpp:239`, `SH/class1/deferred/alphaF.glsl:226-230`), so the depth-only pass
  writes only where alpha >= 0.2. Ours gives hair and skirt `AlphaCutoff = 0`
  (`MainViewModel.RenderWorld.cs:9772-9779`) and blend mode never discards
  (`WorldViewport.cs:9654`), so pass 2 (`:17629-17634`) writes depth across the whole card and clips
  anything blended that is drawn later inside the hair volume (lashes, glasses, alpha head parts).
  Fix: a 0.2 discard in all hair/skirt passes (see O10). Also: the 3-pass threshold should use the
  avatar's pixel area, not the batch's own radius (`:16866`).
  Done: hair and skirt carry cutoff 0.2 and the world shader now discards below the cutoff in blend mode too (only these materials have a non-zero blend cutoff). Verified by unit tests and the regression. Left: the 3-pass threshold still uses the hair/skirt batch's own radius, not the avatar's pixel area.
  Done (follow-up): the threshold uses `AvatarPixelArea` at the avatar root (LLViewerObject::setPixelAreaAndAngle for the default 0.45 x 0.6 x 1.9 agent scale). Verified by `HairThreePassThresholdUsesTheAvatarPixelArea`.
- [x] **V8. The self composite uses different alpha rules from server bakes. (confirmed by the
  helper)** Composition overrides set Mask 0.5 or Opaque for the body and plain Blend without
  `AvatarTransparent` for hair and skirt (`MainViewModel.RenderWorld.cs:3148-3159`). Official
  composites go through the same passes as bakes. Fix: route them through `ApplyAvatarFaceAlpha`.
  Done: self composites go through `ApplyAvatarFaceAlpha`. Verified by build and unit tests; self appearance needs a live look.
- [x] **V9. Remote avatars probably cast no shadow while in mouselook. (likely, early return
  re-checked)** The shadow pass returns before the remote-avatar loop when `_avatarIndexCount == 0`
  or the self mesh generation is stale (`WorldViewport.cs:13378-13384`); mouselook builds an empty
  self overlay. Official skips only the self avatar (`llvoavatar.cpp:5463-5466`). Fix: skip the self
  block instead of returning. Check live in mouselook first.
  Done: the self-avatar block in the shadow pass is skipped instead of returning, so remote avatars still cast when the self mesh is empty or stale. Verified by build, tests and regression only; mouselook not checked live.
- [x] **V10. Jelly dolls differ in form. (confirmed by the helper, low priority)** Official: always
  an impostor card, baked from head/upper/lower/eyes only (drawn even when their bake is invisible,
  hair excluded) with minimum alpha 0, filled with the muted colour and lit through the impostor
  normals, refreshed every 64 frames (`lldrawpoolavatar.cpp:746-788`, `pipeline.cpp:11036-11105`,
  `llvoavatar.cpp:4517-4520,5493-5513,5564`). Ours: a live 3D body with one fullbright material
  (`WorldAvatarOverlayBuilder.cs:1002-1015`) built from the normal geometry, so hair is included and
  invisible-bake parts are missing. Minimal fix: force head/upper/lower/eyes on and hair off for
  jelly geometry, and drop `Fullbright`.
  Done: the minimal fix (jelly geometry forces head/upper/lower/eyes on, hair/skirt/eyelashes off, rebuilt when the jelly set changes; the jelly material is no longer fullbright). Verified by unit tests. Left: the official impostor-card form.
  Done (follow-up): jelly avatars join the V5 forced-card set (always a card beyond 2.5 m, regardless of rank), baked from the jelly geometry (head/upper/lower/eyes, muted colour). Fixture: `avatarComplexity limit=1` on a 6-avatar crowd gives 6 forced cards, bakes 0.16-2 ms, no render errors. Deviation: the card's lighting is baked rather than relit through impostor normals, and it refreshes on staleness rather than every 64 frames.
- [x] **V11. Bake resolution is capped at 512. (cap confirmed; benefit to verify)**
  `MaximumAvatarBakedDimension = 512` (`AV/Services/WorldTextureAssetService.cs:22`). Official sizes
  bakes from the avatar's pixel area with no fixed cap (`llvoavatar.cpp:5944-5949,6050-6064`). Check
  what size the bake service actually sends before changing; if larger, allow full size for self and
  the nearest few avatars only.
  Done: the server bake utility composes at 512, or 1024/2048 when an input texture is larger (eyes always 512); self bakes now decode up to 1024 (the official self bake is never clamped), remote bakes stay at 512 (a 1024 bake is ~5.3 MB with mips, eleven slots per avatar), and every bake download records its source size (`avatar-texture` diagnostics). Left: confirm live what sizes arrive, then decide on the nearest few remote avatars.
  Done (follow-up): live Ahern bakes arrive at 512, 1024 and 2048 (23 sources: 5/8/10). The nearest 3 remote avatars within 8 m of the camera now decode at 1024 like self, picked at the end of each texture-demand pass and released beyond 16 m (hysteresis). A cached bake at another cap is re-decoded only when that changes the texels (`ShouldRedecodeBake`). Live: moving the camera next to three avatars applied 1024x1024 bakes; moving 40 m away restored 512. Verified by `BakesRedecodeOnlyWhenTheWantedSizeAddsOrDropsTexels`.
- [x] **V12. The first reveal does not wait for attachments. (likely)** Official also waits for
  pending attachments and meshes and for the simulator's attachment count, up to 60 s, then holds
  3-15 s (`llvoavatar.cpp:8659-8692,8742-8759`). Ours looks only at parameters and the three bakes
  (`MainViewModel.RenderWorld.cs:5806-5858`), so a bare system body can show briefly before a mesh
  body arrives. With V1 in place this matters more, because the body is no longer hidden by the
  attachment-point rule.
  Done: the first reveal also waits for the simulator's non-HUD attachment count (60 s since the last change) and for worn mesh downloads (shares the 60 s cap), then holds 3 s. Verified by unit tests; live first reveal not checked.
- Decision recorded, no work: the official classic-body shadow ignores bake alpha (a body hidden by
  an alpha wearable still casts a full shadow, `lldrawpoolavatar.cpp:308-318`); ours alpha-tests it,
  which avoids a double shadow under mesh bodies. Keep ours.
- Not present in ours, both off by default officially: `RenderAvatarFriendsOnly`,
  `FirstPersonAvatarVisible`. Not audited: texture priority of rigged attachment faces (the official
  sizes them from joint-rigged extents, `llface.cpp:2290-2345`); overlaps R29.

Suggested order: V1 with V3 and V4 (one Bakes-on-Mesh change), V2, V6 + V7 (with O10), V5 step 1,
V8, V9, then V5 step 2, V12, V10, V11.

## X. Glow, capture passes and transparent shader output, round 4 (2026-12-16, read-only, nothing implemented)

Read by a helper agent (both sides for every item); **re-checked** = our side and the key official
lines read a second time while writing this list. `SH` = `OFF/newview/app_settings/shaders`,
`WV` = `AV/Controls/WorldViewport.cs`.

Checked and found matching (no work needed): the lit blend path's sun/ambient structure and output
alpha `tex.a * colour.a` (remaining differences are R1, R3, R8, R11, R21, O10); PBR blend structure;
emissive-mask mode (`max(diffuse alpha, emissive_brightness)`); fullbright-shiny opaque; the HUD pass
(no fog, lights, probes, shadows or glow; depth cleared; HUD PBR maths); no alpha-to-coverage on
either side; glow pass state (alpha only, additive, depth-tested, no depth writes; the official
`-1,-1` polygon offset is not needed with our identical vertices and `LEQUAL`);
`RenderReflectionProbeShowTransparent` only affects the transparency debug view. The official has no
planar water reflection any more (probes and SSR only), so our water mirror pass is a deliberate
superset.

- [x] **X1. Reflection probes are captured without a sky. (confirmed, re-checked, high impact)**
  `CaptureProbeFace` clears to a constant `(0.58, 0.72, 0.86)` and calls only `DrawSceneBatches`
  (`WV:14160-14169`); it serves region probes and the default probe. `DrawSky` is called for the main
  view, the water mirror and the mirror probe, never here. Official: each probe face is a full
  render including sky; the default probe renders only sky, water, clouds and terrain
  (`OFF/newview/llreflectionmapmanager.cpp:803-805`). Effect: every probe reflection, and the
  ambient light convolved from the default probe, sees fixed day-blue at night, at sunset and under
  any custom sky. Fix: call `DrawSky` for the face after the clear (eye = probe position, 90 degree
  FOV, aspect 1), then rebind the world program and the per-capture uniforms. One full-screen
  triangle per 64x64 face.
  Done: CaptureProbeFace draws the sky (sun, moon, clouds; no stars, as gCubeSnapshot) before the scene for region and default probes, with a per-face frustum. Verified by fixture regression (probe-lit and water views changed from the flat day-blue to the sky) and unit tests.
- [x] **X2. Glow uses the wrong alpha. (confirmed, re-checked)** Official legacy glow written to
  the glow buffer is `texture alpha * glow` in every alpha mode (`SH/class1/deferred/emissiveF.glsl:36`;
  the vertex colour there is the emissive attribute `(0,0,0,glow)`, `OFF/newview/llface.cpp:2143`),
  with no discard and without the face colour alpha. Ours computes
  `baseColor.a = tex.a * colour.a`, forces it to 1 for opaque and mask faces (`WV:9658-9661`) and
  only then takes `baseColor.a * uGlow` (`WV:9662-9672`), after the mask discard (`WV:9654`).
  Effects: opaque or masked faces whose texture alpha is a glow mask (very common) glow over the
  whole face; a 20 % alpha glowing halo blooms at 20 % strength; a face with alpha 0 and glow (kept
  by G21) does not glow at all. Fix: in the glow branch use `sampled.a` (1 when the face has no
  texture) for legacy faces and evaluate the branch before the mask discard. No cost.
  Done: glow branch evaluated before the mask discard; legacy glow = texture alpha * glow in every alpha mode. Verified by shader tests (fixture has no glowing prim).
- [x] **X3. Particle glow never reaches the glow buffer. (confirmed, re-checked)** Ours multiplies
  the particle colour by `1 + 2 * glow` on the CPU (`AV/World/WorldParticles.cs:706-708`, also ~728
  and ~778 for ribbons), sets `uGlow = 0` when drawing them and never adds them to the glow list.
  Official: the colour is unchanged; glow is a per-vertex emissive value and the group is redrawn
  with the emissive shader (`OFF/newview/llvopartgroup.cpp:613-644`,
  `lldrawpoolalpha.cpp:792-833`), so the glow buffer gets `texture alpha * glow`. Effect: glowing
  particles are up to 3x too bright with hard edges and do not bloom. Fix: drop the factor; carry
  glow per particle (one float) and resubmit the groups that have glow inside `DrawGlowMask`.
  Done: colour factor removed; glowing particles get a separate glow stream (colour 0,0,0,glow; ribbon parent glow) redrawn inside `DrawGlowMask` with the existing glow-mask branch (`WorldViewport.Particles.cs`), no shader change. Verified by WorldParticleParityTests and the fixture (soft bloom, particleGlowParticles in /status).
- [x] **X4. The PBR glow ignores the emissive texture. (confirmed, re-checked)** Official
  `pbrglowF.glsl:50-65`: `max3(emissiveColor * srgb_to_linear(emissiveMap)) * glow`, after the
  `minimum_alpha` discard. Ours: `max3(uEmissive) * uGlow` (`WV:9667-9670`); the map is already bound
  on unit 3 and its UV computed. A PBR face whose emissive map lights only a screen or LEDs blooms
  over the whole face. Fix: one extra fetch in the glow branch only.
  Done: PBR glow = max3(emissive factor * srgb emissive map) * glow after the base-texture-alpha mask test. Verified by shader tests.
- [x] **X5. The mirror capture has no clip plane. (confirmed by the helper)** Official scene
  shaders call `mirrorClip`, discarding everything behind the mirror plane while the hero probe
  renders (`SH/class1/deferred/globalF.glsl:35-44`; plane from `OFF/newview/llheroprobemanager.cpp:188`).
  Ours only skips batches whose centre is inside the mirror volume (`WV:14236-14280`, `:17014`), so
  the wall behind a mirror, or the next room, can cover the reflection. Fix: turn `uWaterClip` into
  a general `vec4` plane plus enable flag (same single dot product and discard) and set it for this
  capture. The same change gives O9 its signed water clip.
  Done: `uMirrorClipPlane` (fragment-only vec4, zero = off) discards behind the mirror plane during the mirror capture (plane through the probe with its Z axis, one-sided like the official); uWaterClip left untouched for O9. Verified by shader checks and the fixture mirror views.
- [x] **X6. Probe captures draw the wrong content. (content confirmed; brightness effect likely)**
  Official: the default probe holds sky, water, terrain and clouds only; other probes leave out
  avatars, animesh and particles unless the probe is flagged dynamic
  (`OFF/newview/llviewerwindow.cpp:5768-5786`, `llreflectionmap.cpp:72,242-250`); far clip is
  `RenderReflectionProbeDrawDistance` 64 m (`llviewerdisplay.cpp:210-213`); alpha faces on the far
  side of the water are skipped (`lldrawpoolalpha.cpp:145-148`); no SSAO and no SSR, but the sun
  shadow **is** applied (`pipeline.cpp:8524-8531`). Ours: `DrawSceneBatches(mainView: false)` draws
  static geometry, the self avatar, remote avatars, flexible prims and every blend batch
  (`WV:16703-16732`) with no frustum and the full draw distance (`WV:14169`, `:16652`), with
  shadows off (`WV:13922`, `:14079`). Effects: the user's own avatar and every object are drawn six
  times per capture and smear into reflections; unshadowed captures make interior probes too bright
  where the sun is blocked. Fix, all of it cheaper than today except the shadow lookup: a per-face
  frustum and a 64 m cap; skip skinned batches for non-dynamic probes; default probe = terrain and
  water batches plus the X1 sky; keep the main view's cascades bound during region-probe captures.
  Done: ProbeCapture.cs rules: default probe = terrain + water (+ sky), static probes skip self/remote avatars, dynamic (0x2) keep them, 64 m far clip, near clip = max(ClipDistance, 0.1) (default probe 1 m), blend faces on the far side of the water skipped, per-face frustum, sun shadow cascades kept bound, region captures sample the default probe. Verified by SkyAndProbeParityTests and fixture regression.
- [x] **X7. Fullbright blended faces without a legacy material get the classic x1.1 and a shiny
  reflection. (confirmed by the helper)** Official uses `fullbrightF` with `IS_ALPHA` for them
  (`lldrawpoolalpha.cpp:685-722`): `srgb_to_linear(tex * colour)`, fog, alpha `tex.a * colour.a`,
  nothing else (`SH/class1/deferred/fullbrightF.glsl:68-98`). Ours runs the common path: environment
  reflection whenever the shiny table is non-zero, then x1.1 (`WV:9867-9881`). R4 covers only the
  opaque case and R11 would move a factor that should not be there. Fix: for blend + fullbright +
  no legacy material, skip the environment block and the 1.1.
  Done: blend faces without a legacy material get no shiny/env and, when fullbright, no final_scale or lights. Verified by shader tests.
- [x] **X8. Legacy-material alpha mask has no half-step bias. (confirmed, minor)** Official
  `materialF`: `if (alpha < minimum_alpha - 1.0/512.0) discard` on the texture alpha
  (`SH/class3/deferred/materialF.glsl:253-262`). Ours: `baseColor.a < uAlphaCutoff` (`WV:9654`).
  Texels whose 8-bit alpha equals the cutoff flip, which speckles gradients. Fix: subtract
  `1/512` for faces with a legacy material.
  Done: non-fullbright legacy-material masks test texture alpha < cutoff - 1/512. Verified by shader tests.
- Notes, no work: the HUD's legacy colour multiply becomes exact once R3 is applied before the
  unlit branch. Without the RGBA16F target (fallback path only) blending happens in sRGB space; the
  official always blends linear values. Record that in the fallback's documentation if it is kept.

Suggested order: X1, X2, X3 + X4 (one glow change), X6 (saves work), X5 with O9, X7 with R4/R11, X8.

## M. Material data and binding, round 4 (2026-12-16, read-only, nothing implemented)

Read by a helper agent (both sides for every item); **re-checked** = read a second time while
writing this list. `RW` = `AV/ViewModels/MainViewModel.RenderWorld.cs`, `WV` =
`AV/Controls/WorldViewport.cs`.

Checked and found matching (no work needed): glTF material asset defaults (base colour 1, metallic 1,
roughness 1, emissive 0, opaque, cutoff 0.5, single sided, identity transforms); the white
metallic-1 placeholder while an asset is fetching or failed; override field semantics (`tex` null
keeps, all-`f` id removes; `bc`, `ec`, `mf`, `rf`, `ac`, `am` 0/1/2 = opaque/blend/mask, `ds`,
per-slot `ti`; faces absent from the message cleared; 45-face cap); TextureEntry colour, alpha,
fullbright, shiny, bump and legacy material ignored on PBR faces; PBR uniforms (linear base-colour
factor after sRGB decode, emissive factor times decoded map, cutoff only in mask mode, double sided
disables culling and flips the normal, metallic = blue, roughness = green); legacy material field
defaults and scales, normal-map alpha as gloss and specular-map alpha as environment mask; the
TextureEntry codec (inverted colour bytes, offset /0x7FFF, rotation, glow /255, bump/fullbright/shiny
bits, media bit, texgen bits, material-id section); a legacy-material face being a plain face until
the material arrives.

- [x] **M1. TextureEntry glow is lost on PBR faces. (confirmed, re-checked)** `DecodeFaceMaterials`
  replaces the whole TextureEntry-derived material with the PBR asset material or a placeholder
  (`RW:9690-9703`; also `LoadRenderPbrMaterialAsync`, `RW` ~8104-8113), so `Glow` is always 0 there
  and the face never enters the glow pass. Official: glow stays a TextureEntry property; a non-blend
  PBR face with glow is registered in `PASS_GLTF_GLOW` (`OFF/newview/llvovolume.cpp:6940-6944`) and
  a blended one glows through the alpha pool. Fix: copy `Glow` from the TextureEntry material into
  the PBR material in both places and into the placeholder. Then X4 (emissive map in the glow value)
  matters.
  Done: `WithTextureEntryState` copies `Glow` (with planar mapping, TE transform and animation) onto PBR asset materials and placeholders in `DecodeFaceMaterials` and `LoadRenderPbrMaterialAsync`. Verified by `PbrFacesKeepTextureEntryGlowPlanarMappingAndAnimation`; the glow shader term is the light agent's.
- [x] **M2. Planar mapping is lost on PBR faces. (confirmed, re-checked: same replacement as M1)**
  Official reads `texgen` from the TextureEntry whatever the material; a planar face gets planar UVs
  and only the legacy scale/offset/rotation is skipped (`OFF/newview/llface.cpp:1475,1651,1704`); the
  KHR transform is applied on top. Fix: copy `PlanarMapping` into the PBR material with M1.
  Done: with M1 (`PlanarMapping` carried by `WithTextureEntryState`). Verified by `PbrFacesKeepTextureEntryGlowPlanarMappingAndAnimation`.
- [x] **M3. Material overrides are never removed and are applied to faces that have no PBR
  material. (confirmed, re-checked)** `_materialOverrides`
  (`LibFopSLop.Client/ClientSession.ObjectMaterials.cs:187,202`) only grows; nothing removes an entry
  when the object is killed, and `DecodeFaceMaterials` applies `ApplyPbrOverride` to any face index
  (`RW:9706-9719`). Official: an override is accepted only when the face has a base glTF material
  that has finished fetching (`OFF/newview/llviewerobject.cpp:5925-5940`) and the stored copy is
  erased on kill (`llviewerregion.cpp:1165`). Effects: a reused local id inherits the old object's
  override, so a plain face gets its colour replaced by an override base colour and is switched to
  linear factors and glTF UV rules; the table grows for the whole session. Fix: remove on object
  removal and when a local id is reassigned; apply only where `PbrMaterialId` is set.
  Done: `ForgetMaterialOverrides` drops the session entry (and the persisted copy) for every KillObject local id in the agent and child regions; `DecodeFaceMaterials` applies overrides only to faces with a `PbrMaterialId`. Verified by `SessionTests.KilledObjectsDropTheirMaterialOverride`. A local id reused without a kill is not detected.
- [~] **M4. Overrides are not restored for objects that come from the object disk cache.
  (likely; needs one live check)** Official stores each override per region and local id, persists
  it with the object cache and re-applies it when a cached object is created
  (`OFF/newview/llgltfmateriallist.cpp:205-246`, `llviewerregion.cpp:796,826,3864-3884`).
  `LibFopSLop.Client/ObjectCache.cs` persists object rows only. After a relogin, cache-hit objects
  would show the base material without scripted or user overrides (tints, swapped textures). Check
  first whether the simulator resends overrides for cache hits; if not, persist the raw override
  next to the row, seed on a hit and erase with the row.
  Done: the latest override message is persisted per region/local id with the object cache (`IObjectCacheStore.StoreMaterialOverride`, optional list in the cache file, cleared with the row, on cache-id change and corrupt load) and seeded into the session when `ObjectController` restores a cache hit. Verified by `CacheRestoredObjectsGetTheirPersistedMaterialOverride` and `ObjectDiskCacheMaterialOverrideTests`.
  Left: live check whether the simulator resends overrides for cache hits (if it does, this only fills the gap until it arrives).
- [x] **M5. Occlusion keeps the base asset's texture after an override (closes the "verify" in
  O13). (confirmed)** Official has four texture slots; the occlusion slot **is** the
  metallic-roughness slot (`OFF/llprimitive/llgltfmaterial.h:101-106`) and `setFromModel` never reads
  a separate `occlusionTexture` (`llgltfmaterial.cpp:249-256`). `ApplyPbrOverride` changes slot 2 for
  the metallic-roughness id and transform but not `OcclusionTextureId` / its transform
  (`RW:9904-9925`), and an asset without `occlusionTexture` gets no occlusion. Fix: for Second Life
  material assets take occlusion from the ORM slot (same id, transform, red channel) and drop the
  separate fields from this path; that also frees sampler unit 4 on the common path.
  Done: `ToMaterialAssetSemantics` drops the separate occlusion texture/strength for material assets and the shader takes occlusion from ORM red when no separate map is bound, so overrides of the metallic-roughness slot move occlusion with it. Verified by `MaterialAssetsReadOnlyTheOfficialGltfFields` and `ShaderCarriesTheMaterialParityTerms`.
- [x] **M6. A PBR emissive or ORM map that has not arrived counts as "no texture". (confirmed for
  ours)** `BindTexture` returns false for a pending id (`WV:18244-18253`), so the emissive term is
  the bare factor (`WV:10100-10103`): a material with emissive factor 1 and an emissive map is fully
  white-emissive until the map lands, and ORM falls back to the bare factors (typically metallic 1).
  Official binds white only when the id is null; a pending texture shows the default grey (see O12).
  Fix: tell "id empty" from "id set, not resident"; for the latter use black for emissive and the
  grey for the others.
  Done: `BindTexture` tells empty ids (factor only) from set-but-pending ones, which bind the `0x77` default grey like the official `bindDefaultImage` (not black: the official binds the same grey on every unit). Verified by build/tests; needs a live look at a loading emissive material.
- [x] **M7. An opaque or masked PBR face with base-colour alpha 0 is hidden. (confirmed, rare)**
  `IsFullyTransparent` (`AV/World/WorldMaterials.cs:329`) is true for any non-mask material with
  alpha 0 and no glow. Official skips only blend-mode faces (`OFF/newview/llvovolume.cpp:5982-5990,
  6027-6031`); opaque mode ignores alpha. Fix: require `AlphaMode == Blend`.
  Done: `IsFullyTransparent` requires `AlphaMode == Blend`. Verified by `AlphaZeroOpaqueFacesStayVisible`.
- [x] **M8. The material-asset decoder honours glTF fields the official ignores. (confirmed, low
  visibility)** `ReadMaterial` (`AV/World/SecondLifeGltfMeshDecoder.cs:301-353`) keeps
  `normalTexture.scale`, per-slot `texCoord`, `KHR_materials_unlit` and occlusion strength and does
  not clamp `alphaCutoff`, metallic or roughness. Official `setFromModel`
  (`OFF/llprimitive/llgltfmaterial.cpp:239-283`) reads none of the first four and clamps the three
  scalars to 0..1. A non-zero `texCoord` on a prim selects UV1-3, which hold other data. Fix: in the
  material-asset entry point only, force coordinate sets to 0, normal scale 1, unlit off, and clamp.
  Done: the material-asset entry point (`DecodeMaterial`) forces UV set 0, normal scale 1, unlit off and clamps cutoff/metallic/roughness to 0..1; mesh glTF decoding is unchanged. Verified by `MaterialAssetsReadOnlyTheOfficialGltfFields`.
- Missing feature, no work now: media faces. While media plays the official replaces the diffuse map
  (and on a PBR face both base colour and emissive) with the media texture, which never counts as
  alpha (`OFF/newview/llviewertexture.cpp:3571-3605`, `llfetchedgltfmaterial.cpp:84-86`,
  `pipeline.cpp:1795`). Ours decodes the media flag and does not use it; the not-playing state
  matches.

Suggested order: M1 + M2 (one copy of two fields), M3, M7, M5 + M6, M8, then M4 after its live check.

## P. Particles, hover text, name tags and other non-prim content, round 4 (2026-12-16, read-only, nothing implemented)

Read by a helper agent (both sides for every item); **re-checked** = read a second time while
writing this list. Particle glow is X3; particle order against world transparency is O7; emission
and draw culling is R30.

Checked and found matching (no work needed): particle billboard basis, follow-velocity up vector and
billboard UVs; ribbon fallbacks for position, axis, scale, colour and glow; particle state (no
culling, no depth write, default blend, blend enum mapping, emissive flag = fullbright); particle
simulation (wind, bounce, follow source, linear target, colour/scale/glow interpolation); emission
patterns (drop, explode, angle, cone, `USE_NEW_ANGLE`, burst radius rules, the per-burst angular
velocity quirk, source max age, muted owners); the avatar loading cloud's parameters; trees (branch
recursion, twist and droop, no sway because the official never writes the bend, LOD slices, leaf
quads duplicated per side, cutoff 0.5, species table, shadows); grass (blade geometry, UV 0..0.98,
blade count, terrain placement, cutoff 0.5, no wind on either side); hover text fade 8 m + 4 m,
`scale.z * 0.6` anchor, depth test without depth write, back-to-front order; name-tag fade
20 m + 5 m (40 m with chat), 25 px offset; ViewerEffect spiral and beam trail rates, lifetimes and
sizes; water drawn with blending off and culling off. There are no cloud objects in the official
viewer any more (sky shader only).

- [x] **P1. Particles without a texture draw as a grey checkerboard square. (confirmed,
  re-checked)** Official: a null particle image id uses `pixiesmall.tga`, the soft round sprite
  (`OFF/newview/llviewerobject.cpp:6437-6447`; default source image `pixiesmall.j2c`,
  `llviewerpartsource.cpp:117-119`), with clamped edges. Ours passes the empty id through
  (`AV/ViewModels/MainViewModel.RenderWorld.cs:9607`) and `BindTexture` falls back to the 2x2 checker
  (`AV/Controls/WorldViewport.cs:18250`). Fix: register one synthetic soft-dot texture under a fixed
  id (as `AV/World/WorldCloudParticleTexture.cs` does) and substitute it when the id is empty; bind
  the same dot, or skip the particle, while a real particle texture is still loading. Also note the
  official clamps particle textures (`TAM_CLAMP`): ours samples them with repeat, which can show a
  line of the opposite edge on a quad; inset the particle UVs by half a texel if that is seen.
  Done: official pixiesmall.j2c embedded and decoded with the in-tree JPEG2000 decoder (`WorldDefaultParticleTexture.cs`, procedural dot only if decoding fails), clamped and mipmapped; bound for empty ids and for particle textures that are not resident yet. Real particle textures still repeat (no edge line seen). Verified by WorldParticleParityTests and a fixture screenshot.
- [x] **P2. Ribbon particles have wrong triangles and transposed texture coordinates. (confirmed,
  re-checked)** `AddRibbon` (`AV/World/WorldParticles.cs:783-788`) emits (P+, P-, C+) and
  (P+, C+, C-): the two triangles split the quad along different diagonals, so a quarter of every
  segment is missing and a quarter is blended twice; its UVs run U across the ribbon. Official
  (`OFF/newview/llvopartgroup.cpp:465-513,708-731`): vertices parent+, parent-, current+, current-,
  indices (0,1,2),(1,3,2), UVs (0,1),(0,0),(1,1),(1,0), so U runs along the ribbon. Fix: emit
  (P+, P-, C+) and (P-, C-, C+) with UVs P+ (0,1), P- (0,0), C+ (1,1), C- (1,0).
  Done: ribbon triangles (P+,P-,C+),(P-,C-,C+) with official UVs. Verified by WorldParticleParityTests.
- [x] **P3. Hover text on linked child prims is at the wrong place, and worn objects have none.
  (confirmed, re-checked)** `CollectHoverTextItems` uses the raw `worldObject.Position`
  (`AV/Controls/WorldViewport.NameTags.cs:784-785`), which is parent-relative for children, so
  child text lands near the region origin; the scan also drops every object with an attachment
  point (`:762-764`). Official `updateText` (`OFF/newview/llviewerobject.cpp:6337-6362`) anchors at
  the object's render position for any object, child or attachment; only HUD-attachment text goes to
  the separate no-depth pass, and text of a muted wearer is hidden. Fix: take the translation from
  the scene's resolved transform (`WorldScene.TryGetRenderTransform`, or the avatar attachment
  transform for worn objects); skip only HUD attachments and muted wearers.
  Done: hover text anchors at the resolved render transform (attachment transform for worn objects, wearer position fallback) + scale.z*0.6; HUD attachments skipped, hidden (muted) wearers skipped. Verified by build/tests and the fixture oak tag; child/worn text needs a live look.
- [x] **P4. Name tags shrink with distance. (confirmed by the helper)** Official tags are a fixed
  pixel size at every distance; only alpha changes (`OFF/newview/llhudnametag.cpp:276-312`). Ours
  projects a 0.28 m world height clamped to 20-52 DIP (`AV/World/WorldNameTags.cs:246-250,393-406`),
  so a tag is full size only within about 5 m. Fix: draw at the bitmap's native size, as hover text
  does.
  Done: tags keep the bitmap's native pixel size; distance-scaled height code removed. Verified by tests and the fixture.
- [x] **P5. Hover text and name tags are not pushed toward the camera by the object radius.
  (confirmed by the helper)** Official moves the text position toward the camera by the object's
  radius (or to just past the near plane) and measures the fade distance from that point
  (`OFF/newview/llhudtext.cpp:367-385`). Ours uses the raw anchor (`WorldViewport.NameTags.cs:786`),
  so text over a large object fades metres too early and is hidden by the object itself more often.
  Fix: subtract `0.5 * |scale|` along the view ray before computing distance and depth.
  Done: `WorldAvatarNameTagLayout.TryPushTowardCamera` (radius push or near+0.1) used for tags (avatar radius) and hover text (0.5*|scale|); fade from the pushed point. Verified by WorldNameTagLayoutParityTests.
- [x] **P6. Hover text is left-aligned and cut at 240 px. (confirmed by the helper)** Official
  centres every line, wraps on word boundaries at 1000 px with no ellipsis, 1 px drop shadow at the
  text alpha (`OFF/newview/llhudtext.cpp:55,79,211-214,254-281`). Ours draws each line at the left
  padding, trims at 240 DIP with an ellipsis, shadow alpha 0.8x
  (`AV/World/WorldHoverTextTextureFactory.cs`). Fix: centre each line, raise the limit to 1000 and
  wrap.
  Done: centred lines, word wrap at 1000 px without ellipsis, shadow at the text alpha. Verified by a fixture screenshot.
- [x] **P7. Particles of different textures or blend modes are not interleaved by depth.
  (confirmed by the helper; do with O7)** Official sorts all particle faces of a group far to near by
  view depth and starts a new draw only when texture, glow, fullbright or blend factors change
  between neighbours (`OFF/newview/llvopartgroup.cpp:783,801-805,860-893`). Ours buckets by
  (texture, blend, fullbright) across the whole scene and sorts only inside a bucket
  (`AV/World/WorldParticles.cs:512-524,609,619-634`), so interleaved fire and smoke draw as two
  whole layers. Fix: one depth-sorted index list cut at key changes; buckets that are purely
  additive may stay merged because their order does not matter.
  Done: `CaptureBatches` sorts all particles far to near by view depth and cuts runs at key changes, letting a particle join its key's previous run only across runs it does not overlap on screen; when overlapping emitters alternate, the slab inside which order is ignored widens (0.125 m doubling) until runs fit 24 draws (hard cap 64); single-key captures skip the screen bounds. Verified by unit tests (interleave, side-by-side merge) and fixture `-Alpha 1` (16-17 runs). Capture cost (Release micro-benchmark, ~1,500-1,800 particles, min): 0.25-0.48 ms vs 0.13-0.28 ms before.
- [x] **P8. `LL_PART_BEAM_MASK` draws an invented beam. (confirmed, re-checked: the flag is only
  declared, `OFF/llmessage/llpartdata.h:111`, and nothing reads it)** Ours stretches a quad from
  source to target (`TryAddBeam`, `AV/World/WorldParticles.cs:710-713,811-839`) and forces the batch
  off the instanced path. Fix: delete the branch; such particles are ordinary billboards.
  Done: `TryAddBeam` and the beam flag removed; such particles are billboards and stay instanced. Verified by WorldParticleTests.
- [x] **P9. No water beyond the nearby regions. (confirmed by the helper)** Official surrounds the
  hole-water box with 8 edge water objects, each extended 2048 m outward
  (`OFF/newview/llworld.cpp:976-1037`). Ours fills 256 m cells within the draw range only
  (`AV/World/SecondLifeSceneGeometry.cs:5553-5582`), so from altitude the sea ends in a square edge.
  Fix: 8 quads (4 sides, 4 corners) outside the box, same material; 16 triangles.
  Done: `WorldMeshBuilder.AddEdgeWater` adds 8 quads (16 triangles) reaching (512 - range) + 2048 m past a hole box grown over all connected water bodies. Verified by WorldNameTagLayoutParityTests and a fixture altitude screenshot.
- [x] **P10. Name-tag background is too opaque; tags do not avoid each other. (opacity confirmed
  by the helper)** Official: black at `ChatBubbleOpacity` 0.5 times the fade
  (`OFF/newview/llhudnametag.cpp:266-268`), overlapping tags pushed apart by a few spring iterations
  while the camera is still (`:54-60`), and tags kept inside the view when their anchor is off
  screen. Ours: alpha 204/255 plus a border and band
  (`AV/World/WorldNameTagTextureFactory.cs:44-46`), no overlap handling, off-screen anchors skipped.
  Fix: alpha 128; optionally a few rectangle-separation iterations over the already sorted list.
  Done: bubble alpha 128, no border/band; tags clamped inside the view, fully off-screen tags kept only with a chat bubble; spring separation (0.7, 2 px buffer, 10 iterations) while the camera is still with 0.2 s damped offsets. Verified by WorldNameTagLayoutParityTests; overlap behaviour needs a live crowd look.
- [x] **P11. The grab/selection beam is depth-tested; the official one shows through everything.
  (confirmed by the helper)** `LLHUDObject::renderAll` disables the depth test
  (`OFF/newview/llhudobject.cpp:279`) and the beam never re-enables it
  (`llhudeffectbeam.cpp:246-305`). Ours enables it (`AV/Controls/WorldViewport.Beam.cs:276-280`,
  whose comment says the opposite). Fix: disable the depth test for that pass.
  Done: beam pass disables the depth test and restores it after. Verified by the regression beam view (0.07% pixels changed, within tolerance).
- [x] **P12. Particle acceleration is rotated by the object when `LL_PART_SRC_OBJ_REL_MASK` is
  set; the official ignores that flag. (confirmed by the helper)** Official copies the acceleration
  unconditionally (`OFF/newview/llviewerpartsource.cpp` ~349). Ours transforms it by the object
  rotation (`AV/World/WorldParticles.cs:905-909`). Fix: remove the transform.
  Done: acceleration copied unrotated. Verified by WorldParticleParityTests.
- Minor: grass shadows use cutoff 0.598 officially (`OFF/newview/pipeline.cpp:239,9621-9627`), ours
  0.5; particles from HUD attachments are drawn in HUD space officially and not at all in ours
  (rare); the target-position pull uses the remaining life before adding the time step officially,
  after in ours (negligible).

Suggested order: P2 and P8 and P12 (small particle fixes), P1, P3, P4 + P5 + P6 + P10 (text and
tags together), P11, P9, then P7 with O7.

## TR. Terrain audit round 5 (2026-12-17)

Official: `OFF/newview/llvlcomposition.cpp:461-556`, `llsurfacepatch.cpp:203-242`, `noise.cpp` + `noise.h`,
`lldrawpoolterrain.cpp:236-260`.

- [x] **TR1. Composition noise is not the official noise, so texture layout differs everywhere.** Impact **high
  (visible on every region)**. Official terrain uses `noise2`/`turbulence2` from `newview/noise.cpp`: classic 2D
  Perlin gradient noise over a 256-entry permutation and `g2` gradient table filled by `rand()` after `srand(42)`
  (`noise.h:216-245`), lattice offset `NF32` 4096 with `U8` wrap (`fast_setup`, `noise.h:131-141`). Windows builds
  get the MSVC CRT LCG (`state = state * 214013 + 2531011`, `(state >> 16) & 0x7FFF`). Ours is a sin-hash value
  noise (`terrainHash`), so which detail texture appears where never matches the official viewer. Port the table
  and `noise2` exactly (C#, unit-tested against values computed from the C source) and use it for both the
  composition twiddle (`noise2(g * 0.2222/4.9215) * 6.5 + turbulence2(g / 4.9215, 2) * 2.25`, times 2) and the
  ramp row (`noise2(g * 0.2222/34.45) * 0.75 + 0.5`, clamped).
  Done: `AV/World/SecondLifeTerrainNoise.cs` ports `init`/`noise2`/`turbulence2` with the MSVC LCG. Verified by
  `WorldTerrainCompositionTests.NoiseMatchesTheOfficialMsvcBuild`: ten points against the official C code built with
  the installed MSVC (`agent-temp/terrainnoise/noise_ref.cpp`, its CRT `rand()`), equal to 6 decimals.
- [x] **TR2. Composition is evaluated per fragment in render space; official evaluates it per vertex in global
  space.** Impact **high** (with TR1). Official computes the composition value on the 1 m region grid from *global*
  coordinates (`origin_global + location`) and the start-height/range corners bilinear over the grid
  (`llvlcomposition.cpp:520-554`), stores it per vertex in texcoord1.x and the ramp noise (global, per vertex) in
  texcoord1.y (`llsurfacepatch.cpp:229-240`); the fragment only interpolates. Ours evaluates four noise octaves
  per fragment from `vPosition` (render space, so not global) and maps corners with `vPosition / 256` clamped,
  which is wrong for neighbour regions drawn outside 0..256. Fix with TR1: compute (composition, ramp noise) per
  terrain vertex in `BuildTerrainPatch` (vectorised, cached with the patch geometry), carry them in a spare vertex
  attribute (UV1 is free for terrain), and drop the per-fragment noise and `uTerrainHeightStarts/Ranges` uniforms.
  This also removes four noise evaluations per terrain fragment. Note: official samples composition at the patch's
  LOD stride (coarse far patches interpolate composition linearly between their vertices); match it with the same
  per-vertex value. Region-edge vertices take the neighbour's value with the fractional-match rule of
  `LLViewerRegion::getCompositionXY` (`llviewerregion.cpp:1985-2060`).
  Done: `BuildTerrainPatch` writes UV1 = (composition, ramp row) per vertex; the shader reads `vTextureCoordinate1`
  (legacy and PBR terrain both, matching `pbrterrainV.glsl:197-200`); `terrainNoise2`/`terrainHash` and the
  `uTerrainHeightStarts/Ranges` uniforms are gone. `WorldTerrainCompositionResolver` derives each region's global
  origin (handle), scene frame, bands (missing bands take `TerrainColorStartHeight`/`HeightRange` 20/60 m) and
  east/north/north-east neighbours; the patch cache key includes the composition. The corner weighting follows the
  official `bilinear` (wire index 2 "10" at x=1,y=0; ours had 1 and 2 swapped). Height-independent noise
  (twiddle 256x256, ramp 257x257) is filled once per region origin into `WorldTerrainNoiseField` (bounded at 32
  regions, ~0.5 MB each), so per-vertex work is two table reads: composition for a 66k-vertex region 14-24 ms ->
  0.7-1.8 ms, region build 31-40 ms -> 13-19 ms after the first fill (scratch benchmark, Release). Because bands
  no longer reach the GPU, regions with the same detail assets now share one terrain slot and draw
  (`TerrainMaterialsEqual`, `BatchKey` lost the height key; `WorldDrawBatch`/`MaterialSlot` lost the band fields).
  Verified: edge rule, corner order, resolver and reference-builder equality tests; live Ahern `terrainDebug`
  captures show Perlin-shaped layer regions with no patch seams and continuous composition across the east border.
- [x] **TR3. Detail texture phase ignores the global origin.** Impact **medium (visible shift, possible region-edge
  seams)**. Official texgen is `uv = pos_agent * (1 / RenderTerrainScale) + fmod(agent_region_origin_global,
  RenderTerrainScale) / RenderTerrainScale` (`lldrawpoolterrain.cpp:241-248`), i.e. global metres / 12. Ours uses
  region-local metres / 12 (`BuildTerrainPatch` `uvX = globalX * TerrainDetailScale`); 256 is not a multiple of 12,
  so the pattern is shifted against the official viewer and, if neighbour regions build their own local UVs, seams
  at region borders. Verify on a region border, then add the region origin modulo 12 m when building UVs.
  Done: `WorldTerrainComposition.DetailOffset` = `fmod(agent region global origin, 12) / 12`, added to UV0 in both
  vertex loops. Verified by `ResolverDerivesFramesOriginsAndTheDetailPhase` and the reference-builder tests.
- [x] **TR5. Null detail ids drew the fallback checker.** Found live 2026-12-17: the region east of Ahern sends four
  null `TerrainDetail` ids; our slot kept `Guid.Empty`, so units 0-3 bound the missing-texture checker. Official
  `LLVLComposition::setDetailAssetID` returns on a null id (`llvlcomposition.cpp:578-583`), keeping the constructor's
  dirt/grass/mountain/rock defaults (`:416-437`, `indra_constants.cpp:68-71`). Done:
  `WorldTerrainMaterial.ResolveDetailTextureIds` substitutes them on the agent and neighbour handshake paths; the
  defaults are skipped by the terrain PBR material fetch. Verified live with the new `/batches?kind=terrain`
  `terrainTextures` states (the east slot went from four `empty` to the default ids, then `bound`) and a screenshot,
  plus `NullDetailIdsKeepTheDefaultTextures`.
- [x] **TR4. Check the remaining terrain inputs once TR1-TR3 land.** Compare against the official viewer on the same
  region (screenshot from the same camera): the alpha-ramp formulation (`terrainF.glsl` samples the ramp at x, x-1
  and x-2 with clamp; ours selects two layers and samples once), `RenderTerrainScale` (12) and PBR
  `RenderTerrainPBRScale` handling (`lldrawpoolterrain.cpp:446-476`). The fixture baselines did not change with TR1
  (its views show almost no terrain); a terrain-facing regression view would guard this work.
  Done as a code comparison (2026-12-17): the official ramp reads `A(x)`, `A(x-2)`, `A(x-1)` with clamping and
  `mix(mix(c3, c2, A(x-2)), mix(c1, c0, A(x)), A(x-1))`; inside each band interval two of those reads saturate, so
  it reduces to blending the two adjacent layers by `A(fract(band))`, which is our two-layer select (the only extra
  term is `A(1) * A(0)` at whole-number boundaries, from the ramp's end texels). `RenderTerrainScale` 12 m and the
  PBR `RenderTerrainPBRScale` 8 m folded into the swatch scale (offsets unscaled) match ours
  (`WorldTerrainPbrAtlas.DetailScaleMeters`). Not done: a same-camera screenshot against the official viewer (not
  installed here; installing it needs the user's approval).

## AL. Avatar mesh LOD audit (2026-12-17)

- [x] **AL1. System avatar meshes always draw LOD 0.** Impact **medium (crowd CPU/GPU) + parity**. Official picks
  each body part's LOD by the avatar's pixel area: `LLAvatarJoint::updateLOD` enables the first child mesh whose
  `min_pixel_area` (from `avatar_lad.xml` `min_pixel_width`^2) the area reaches, and the rest as alternatives
  (`OFF/llappearance/llavatarjoint.cpp:170-198`, `LLViewerJointMesh::updateLOD` `llviewerjointmesh.cpp:418`,
  driven from `LLVOAvatar::updateLOD` with `mAdjustedPixelArea`, `llvoavatar.cpp` ~3460/7497). We parsed every
  `<mesh>` entry but only built the `Lod == 0` mesh.
  *Done 2026-12-17.* `AV/Character/SecondLifeAvatarLod.cs` ports the area maths: `calcPixelArea`
  (`OFF/newview/pipeline.cpp:2209`, `d^2/16` near ramp, `atan(|halfsize| / d) * pixels-per-radian`, `pi r^2`; the
  half size is the 0.25 m padded joint box, about 1.3 m scaled by avatar height) and `updateJointLODs`
  (`area * 0.16 * lod_factor^2 * crowd^2`, `lod_factor = 0.65` at `RenderAvatarLODFactor` 0.5, crowd factor
  `clamp_rescale(visible, 8, 25, 1, 0.425)`; self `area * 0.16`, mouselook full detail). The area picks one of six
  buckets (the `min_pixel_width` levels 320/160/80/40/20/0 px); each part draws its finest mesh the bucket reaches.
  Official draws that mesh plus every coarser LOD as alternates over the same vertices, which looks the same as
  drawing the chosen one. Parts with no mesh at the bucket are not drawn (eyes below 80 px, eyelashes below
  320 px), as official enables none of their meshes. LOD `.llm` files with a `reference` are index lists over the
  reference mesh's morphed vertices (`llpolymesh.cpp:768-777`): the builder morphs the base mesh as before and emits
  only the vertices the LOD uses (cached per LOD file, skin weights compacted to match). The 80 px eyes have no
  reference and build as complete meshes. Deliberate divergence: a 1.25x area hysteresis band, because each bucket
  change is a CPU body rebuild here, where official switches index ranges on already-built buffers. The view model
  resolves buckets every avatar tick, before the stride and view-cone gates, from the viewport's pixels-per-radian
  and last tick's in-front avatar count. A changed bucket stores new options and queues a body rebuild outside
  the physics distance tiers, at most 8 per tick.
  Verified: `SecondLifeAvatarLodTests` (area formula, self/crowd scaling, hysteresis, per-part selection, compacted
  LOD topology, hidden eyes/lashes); render regression passed; live Ahern with `/status` `scene.lod` and the
  `avatarLod` A/B: 16 avatars resolved to buckets `[1,1,1,1,4,8]`, system body triangles 35,304 (LOD on) vs 72,639
  (off) vs 42,471 (on again, avatars moved), with no visible difference in screenshots at 3, 15 and 25 m. Total
  remote-avatar triangles there are about 3.3M, almost all worn rigged mesh (already on the G18 rigged-volume
  LOD), so the system-body share of the crowd cost is small where mesh bodies dominate.

## FX. Flexible prim audit (2026-12-17)

- [x] **FX1. World flexibles all update together at 5 Hz; official schedules each by pixel area.**
  Official `doIdleUpdate` (`OFF/newview/llflexibleobject.cpp:345-415`) gives each flexible an update period of
  `screen_pixel_area * 0.01 / (pixel_area * (sUpdateFactor + 1))` virtual frames (`SEC_PER_FLEXI_FRAME` 1/60,
  `RenderFlexTimeFactor` 1), clamped to 1..32, staggers objects by root id (`(virtual_frame + id) % period`), and
  does not update flexies at or under 256 px.
  *Done 2026-12-17.* `WorldFlexibleSimulator` keeps each object's last frame-local path and a `LastFlexiFrame`.
  Per request it computes the `LLFace::calcPixelArea` circle (`OFF/newview/llface.cpp:2370-2392`, half size from the
  scale, distance from the near side) and freezes the object at or under 256 px. Otherwise it applies the official
  period, stagger (linkset root local id) and missed-frame/overflow rules (`IsUpdateDue`). A skipped object
  returns its cached path, so it follows its frame rigidly like an official drawable that was not rebuilt. When
  it next steps, the elapsed time is clamped to 0.2 s as official `secondsThisFrame` is. The viewport publishes
  pixels per radian and the window area each frame (`SetViewport`); with no viewport (tests, headless) every
  request steps as before.
  Measured live in Ahern before: 58 flexible prims (54 worn), 4-9 ms per whole-mesh build at ~8 builds/s, of
  which the simulation is 0.1-0.2 ms. The schedule therefore does not change build cost. After: about a third
  of simulator requests are frozen (small hair on distant avatars), and skipped is 0 because our whole-mesh
  rebuild already calls less often than any visible flexie's period. The higher-rate update of large near flexies
  is FX2 (open).
  Verified: `WorldFlexibleScheduleTests` (pixel area, period, stagger/missed/overflow, freeze vs near motion,
  unscheduled without a viewport); render regression passed; `/status` `renderer.meshBuilds.flexibleSchedule`
  live: stepped 22,727 / frozen 11,941 / skipped 0 after ~2 minutes.
- [x] **FX2. Near flexies updated at the whole dynamic-mesh cadence (~8 Hz); official reaches 60 Hz.**
  Official `doIdleUpdate` marks only the due flexie for `REBUILD_POSITION` (`OFF/newview/llflexibleobject.cpp:345-415`).
  *Done 2026-12-17*, as a CPU per-flexie refresh rather than the proposed GPU path palette: measured live, one
  flexie's re-tessellation costs 0.012 ms (0.018 ms with packing), so a vertex-shader deformer was not needed.
  The dynamic (Flexible filter) build records a `WorldFlexiblePatch` per flexible-path prim (loose ones in region
  space; worn ones with the wearer id, `Scale * rigidLocal` and the build root). The ranges stay contiguous through
  batching, the proxy merge (flexible first) and packing. The packed bytes of the uploaded mesh are kept as a mirror
  while it has patches. Each frame, on the render thread after the mesh upload stage and only while no dynamic build
  is in flight or pending (builds reuse the active CPU arrays), `PatchFlexibleVertices` asks
  `WorldFlexibleSimulator.IsStepDue` (state-free period test; most flexies are not due on a given frame), and for a
  due one `WorldVolumeMeshBuilder.RebuildFlexible` re-tessellates it alone. Position, normal and texture coordinate
  are copied into the CPU mesh (worn prims are taken into the wearer's presented root frame, texture coordinates
  left baked) and packed into the mirror. The buffer is then orphaned and refilled once for the frame. A changed
  vertex count (section count moved with distance) requests a full build. 2 ms frame budget with a round-robin
  cursor; frozen time, skinned dynamic meshes and missing mirrors skip.
  Upload strategy, live Ahern (54 worn flexies, 522 KB buffer, refreshes landing in 7-10 frames/s), upload CPU per
  frame: orphan 0.02 ms, one union `glBufferSubData` 0.52-0.61 ms, per-range `glBufferSubData` 0.50-0.79 ms. Scene
  time showed no orphan cost once run order was reversed. ANGLE turns sub-data into a still-referenced buffer into a
  staging copy (same finding as the remote avatar arena); orphan is the default, the others stay as A/B modes.
  When every animated object of the dynamic build is a patched loose flexie (`AnimationCoveredByFlexiblePatches`),
  the timed full rebuild slows from 0.2 s to a 2 s safety period. Worn flexies, glTF-animated prims, animesh and
  proxy avatars keep their cadence. Worn flexies still need it to follow their joints (FX3).
  Measured: fixture (one loose flexie, wind 6,2), full dynamic builds 4.75-4.88/s off vs 0.50/s on, while the
  flexie refreshes 60/s (was ~5 Hz); render 2.07-2.23 ms both ways. Live Ahern: 72-84 worn flexie refreshes/s
  between 20 Hz builds, patch CPU 0.08 ms/frame with orphan, 0 mismatches; render differences stayed within
  throttling noise.
  Verified: `WorldFlexiblePatchTests` (loose and worn refresh equal a full build at the same time, not-due left
  alone, coverage flag true for loose and false for worn); full suites and render regression passed; fixture
  screenshots show the flexie bending with an intact shadow. Diagnostics: `flexiblePatch` action (`enabled`,
  `uploadMode`), `/status` `renderer.meshBuilds.flexiblePatch`.

## QS. Settings defaults and graphics tiers, round 6 (2026-12-17)

Method: every `LLCachedControl` in `OFF/newview/*.cpp` whose code fallback differs from its `settings.xml` value
(the fallback only applies to a missing key, so the running viewer uses settings.xml), and `featuretable.txt`
per-tier values against ours. Our quality levels map to official tiers as Low = Low, Balanced = Mid, High = High,
Ultra = Ultra.

- [x] **QS1. Auto exposure divided luminance by 0.175; the running viewer uses 0.5.** `pipeline.cpp:7184` passes
  0.175 as the `LLCachedControl` fallback, but `settings.xml` ships `RenderDynamicExposureCoefficient` 0.5 with
  `Persist 0`. The coefficient is `max_L` in `exposureF.glsl` (`L = clamp(L, 0, max_L) / max_L`), so at 0.175 any
  daylight scene saturated to the minimum exposure. *Fixed 2026-12-17* (`WorldViewport.AutoExposure.cs`). Live
  London City with a pushed EEP sky (`environmentPush` partial, `reflection_probe_ambiance` 1): exposure settles at
  1.98 (scene luminance ~0.31), where 0.175 gives the 0.337 minimum, about 6x darker. Classic skies have no eye
  adaptation (unchanged), so the fixture baselines did not move. The other fallback/settings mismatches were
  already right here (`RenderDiffuseLuminanceScale` 0.5, SSAO irradiance 0.6/0.18, sky sunlight/ambient scales 1,
  `RenderTonemapMix` 0.7) or do not apply (sky auto-adjust is off by default; our occlusion queries are a
  different design from `RenderOcclusionTimeout`). The mouselook look-at comment wrongly cited `LimitLookAtTarget`
  (off by default, never for the self avatar); corrected, behaviour unchanged.
- [x] **QS2. Avatar and tree LOD factors ignored the graphics tier.** `featuretable.txt` sets
  `RenderAvatarLODFactor` Low 0, Mid and above 1.0, and `RenderTreeLODFactor` Low 0, Mid-High 0.5, Ultra 1.0; AL1 used
  the settings.xml 0.5 and trees a fixed 0.5. *Fixed 2026-12-17:* `SecondLifeAvatarLod.RenderLodFactor` and
  `WorldFoliageMeshBuilder.RenderTreeLodFactor` follow the viewport's quality level (a tree factor change
  invalidates the static cells). Live Ahern at High: system bodies 66,556 triangles (LOD on) vs 82,618 (off), buckets
  `[3,1,1,2,9,0]`. Tested by `GraphicsTiersSetTheFeatureTableFactors`.
- [x] **QS3. The rest of our quality levels do not follow `featuretable.txt`.** Impact **medium (parity of what
  each tier shows; some are large performance trades)**. Official per tier (Low / Mid / High / Ultra) against ours
  (Low / Balanced / High / Ultra):
  - `RenderVolumeLODFactor` 1.125 / 1.25 / 1.5 / 2.0. Ours is one user slider, `WorldVolumeLodBias`, default 1.0 on
    every tier, so the official viewer never runs our value. Most triangles and the static rebuild size depend on it.
  - `RenderFarClip` 64 / 128 / 128 / 256. Ours is a user setting, default 96 on every tier.
  - `RenderAvatarMaxNonImpostors` 3 / 7 / 11 / 16. Ours is 12 full + 12 cards on every tier.
  - `RenderLocalLightCount` 8 / 512 / 2048 / 8192. Ours is 256 candidates.
  - `RenderMaxPartCount` 0 / 4096 / 4096 / 8192. Ours is a fixed 4096.
  - `RenderShadowDetail` 0 / 0 / 1 / 2: Mid has no sun shadows, High has sun only, Ultra adds projectors. Ours has
    no shadows on Low; Balanced already draws sun shadows (2 cascades) and spot projector shadows; point-light cube
    shadows start at High.
  - `RenderDeferredSSAO` on from High. Ours is on from Balanced.
  - `RenderFSAAType` none / FXAA / SMAA / SMAA. Ours defaults to FXAA everywhere.
  - `RenderTransparentWater` on from High; `RenderReflectionProbeLevel` 0 / 1 / 2 / 3;
    `RenderGlowResolutionPow` 8 on Low.
  - Anisotropy already matches.
  - Found in the round-7 scan: `RenderAvatarMaxComplexity` 35k / 200k / 300k / 350k (LowMid 100k, MidHigh 250k);
    ours defaults to Unlimited (`WorldAvatarMaxComplexity`, from the settings.xml 0 that the tier table always
    overrides). `RenderMaxTextureResolution` 512 on Low, 1024 LowMid, 2048 above. `RenderFlexTimeFactor` 0 on Low
    (flexies do not animate). `RenderAvatarPhysicsLODFactor` 0 / 1.0 (0.75 LowMid). `RenderTerrainLODFactor`
    1 / 2.0. `RenderCASSharpness` 0.4 from High (ours: CAS off). `RenderReflectionProbeCount` 1 / 64 / 128 / 256.

  Decide per setting whether the tier should drive it, keeping user overrides. Draw distance, volume LOD and
  impostor counts change frame cost a lot, so measure each in London City (back to back, throttling) and ask the
  user before raising defaults that cost frame time.
  *Closed by decision (2026-12-19):* the user does not want 1:1 tier values; tiers use whatever works well on
  low-end machines like the development laptop (Intel iGPU through ANGLE). The current tiers stay: Low drops effects,
  shadows and decode to 512; Balanced is the tuned default (96 m, volume LOD 1.0, 12 + 12 avatars, 256 light
  candidates, 2 shadow cascades); High adds 160 m, 4 cascades, point shadows, mirror probes and transparent water;
  Ultra 256 m, doubled shadow/probe maps and 2048 decode. The official values above stay as a reference only.
- [x] **QS4. Probe irradiance captures darken local lights for high-ambiance probes (done 2026-12-17).**
  `LLReflectionMapManager::updateProbeFace` (`llreflectionmapmanager.cpp:790-795`) sets `mLightScale =
  RenderReflectionProbeMaxLocalLightAmbiance / ambiance` for irradiance (non-radiance) passes of probes above the
  maximum. Both local light setups multiply light colours by it under `gCubeSnapshot` (`pipeline.cpp:5770-5773`,
  `8487-8490`). The maximum is 4.0 in settings.xml; the code fallback of 8 never applies.
  - `WorldViewport.ProbeLocalLightScale` drives `_localLightScale`, which `SetLightUniforms`/`SetSpotLightUniforms`
    multiply into the point and spot colours. It is set per region-probe irradiance face (R28 steps 6-11) and
    restored to 1 after each face. The upload happens only when the scale changes, so normal frames cost nothing.
    The default probe has ambiance 0 upstream (no viewer object), so it never scales.
  - Diagnostics: the `probeLightScale` action (`enabled`, forces a recapture) and
    `frameLoop.probeIrradiance.localLightScale {enabled, scaledFaces, lastScale}`.
  - Verified: unit test `HighAmbianceIrradiancePassesDarkenLocalLights`. On the fixture, with a temporary edit
    raising its lit probe to ambiance 40, 6 irradiance faces were captured at scale 0.1. With the A/B off, the
    recapture ran unscaled. The fixture view did not frame the lit probe's surroundings, so no visual difference
    was captured.

## AM. Procedural avatar motions (2026-12-17)

- [x] **AM1. Walk cycles matched to ground speed (done 2026-12-17).** `Character/SecondLifeWalkAdjust.cs` ports
  `LLWalkAdjustMotion` + `LLKeyframeWalkMotion` (`OFF/llcharacter/llkeyframewalkmotion.cpp:104-311`): planted-foot slip
  against the horizontal velocity, `speed / foot_speed` clamped to [`clamp_rescale(speed,0,1,0,0.1)`, 1.5], 0.1 s
  smoothing (`1 - 2^(-dt/tc)`, `llcriticaldamp.cpp:117`), 2.0/s rate limit, times the velocity's forward component in
  avatar space (backwards plays in reverse); standing eases to 1 (0.2). Activation starts at 0 like `onActivate`.
  - Active while a generic `AGENT_WALK_ANIMS` id is signalled; peers drop it like `updateTimeStep`
    (`llvoavatar.cpp:4729-4756`: more than ten avatars and under 5000 px). Inactive means Walk Speed 1.
  - Each `LLKeyframeWalkMotion` id (`llvoavatar.cpp:1238-1280`) carries a `SecondLifeWalkMotionClock` on its playback
    entry, kept across playback reloads; negative time wraps as `duration + fmod`. Ease weights stay on real time.
  - Ankles come from the pose just built (avatar-local, turned by the avatar rotation); the root's movement over
    the step is `velocity * dt`, which equals the dead-reckoned root upstream and ignores network position steps.
    The self scene object has no velocity, so self reads `Avatar.Motion.Velocity`. The update runs after the pose
    is built (one tick behind, like upstream's previous-frame ankles), so the prepass gets the speed via
    `AvatarParallelWork.WalkSpeed`; no extra pose rebuild.
  - Found on the way: we never applied `LLVOAvatar::remapMotionID` (`llvoavatar.cpp:6384-6433`, `UseNewWalkRun` on).
    `Character/SecondLifeMotionRemap.cs` now maps walk/run to the new cycles (female variants for female shapes)
    and sit to `sit_female`; sex is the "male" parameter (id 80) from the worn shape for self, else the transmitted
    byte. An appearance change that flips the sex re-requests the animations.
  - Diagnostics: `/animations` `walkAdjust {active, walkSpeed, adjustedSpeed}`; event `avatar-animation` rows now
    carry ids.
  - Verified: 9 + 2 unit tests; render regression passed; live Ahern self walk plays `d60c41d2` (female walk new),
    servo 0 → 1.13 → 1.15–1.48 at ~3.2 m/s, back to inactive/1 when stopped.

- [x] **AM3. Idle body noise and self breathe (done 2026-12-17).** `Character/SecondLifeIdleMotions.cs`.
  - `LLBodyNoiseMotion` (`llvoavatar.cpp:169-175, 277-379`): HIGH priority ADDITIVE torso `setQuat(rx, ry, 0)` with
    `rx/ry = 1 deg * noise2(t*0.2 on one axis) / 0.42` (newview noise.h, ported as `SecondLifeTerrainNoise.Noise2`).
    Every avatar runs it unless an `AGENT_GUN_AIM_ANIMS` id is signalled (`llvoavatar.cpp:6198-6213`).
  - `LLBreatheMotionRot` (`llvoavatar.cpp:385-480`): MEDIUM priority NORMAL chest rotation `0.05 * sin(t)` about Y,
    self only (camera reset starts it, `llagentcamera.cpp:2417/2460`; mouselook stops it, `:2326`).
  - Both need 10,000 px (`getMinPixelArea`); our area is last tick's LOD pixel area (`_avatarPixelAreas`), about
    16.6 m at default FOV.
  - Blending follows `LLJointStateBlender` (`llpose.cpp:255-390`). Additive states take the weight left over by
    normal states sorted ahead of them; newer motions sort first within a priority and additive motions update last,
    so the noise weight is `1 - min(1, sum of torso weights at priority >= 2)`, and the joint ends at
    `added * blended` (row order). Breathe is an order-0 chest-only sample, so newer motions at MEDIUM win ties.
  - Motion time is one shared clock plus a per-avatar phase from the id (upstream starts the motion at avatar
    creation), so there is no per-avatar state. No extra pose rebuild: noise is folded into the blended sample on
    both the serial and the parallel prepass paths.
  - Diagnostics: action `idleMotions` (`enabled`); `/animations` per avatar `idle {flags, pixelArea,
    torsoPriorities, chestPriorities}`.
  - Verified: 4 unit tests (Euler = Hamilton qx·qy·qz, sway bounded and continuous, breathe axis, additive weight).
    Live Ahern self on the default stand (priority 0): torso varies about 0.5 deg and the chest is pure-Y within
    ±0.025 half-angle; off returns the stand's static values. Avatar stage 0.8 → 1.0 ms. In London City the self
    avatar had a priority-3 torso/chest animation, which hides both, as upstream would.

- [x] **AM2. Fly banking (done 2026-12-17).** `SecondLifeWalkAdjust.FlyTargetRoll/NextFlyRoll` port
  `LLFlyAdjustMotion` (`OFF/llcharacter/llkeyframewalkmotion.cpp`, `llkeyframewalkmotion.h:38,150-162`): roll toward
  `clamp(yaw rate, -4, 4) * clamp_rescale(|velocity|, 7, 15, 0, -0.6)` through a 100 ms interpolant, applied as a
  HIGHER-priority additive pelvis rotation about its own Z (`added * blended`, so it banks around the flight axis
  once a fly pose pitches the pelvis forward).
  - Active while in the air, not sitting and no `AGENT_WALK_ANIMS` signalled (`llvoavatar.cpp:6177-6190`). In the air
    means the feet more than 0.25 m over the land under the avatar (`FOOT_GROUND_COLLISION_TOLERANCE`; object ground
    is not sampled). Area gate 20 px. Activation starts at roll 0.
  - Library: `SceneEntity.AngularVelocity` now carries the full/terse angular velocity. The view model keeps avatar
    angular velocity in a side table so the renderer does not dead-reckon avatar root rotation from it.
  - Verified: unit tests (speed ramp, clamp, 100 ms halving, convergence). Live Ahern: flying with W+A gives
    `flyRoll` −0.7 to −1.5 rad, back to 0 within about 0.5 s of releasing the turn. The account's simulator
    signals a priority-3 fly override (`cafe6921`, no source object) that claims the pelvis at full weight, so the
    bank is hidden on screen, exactly as upstream's blender would hide it (`/animations` `idle.flyRoll`).

- [x] **AM4. Gun-aim torso targeting (done 2026-12-17).** `Character/SecondLifeTargetingMotion.cs` ports
  `LLTargetingMotion` (`OFF/llcharacter/lltargetingmotion.cpp:100-160`, `.h:37-86`): aim and right-wrist (−Y)
  basis rotations with sky up, `(torso * ~hand) * aim * ~torso` in row order, nlerp from the previous additive at a
  0.25 s half-life, torso total constrained to 72 deg (`SecondLifeHeadMotion.Constrain`). It is a HIGH additive on
  mTorso, from 1000 px.
  - Active while an `AGENT_GUN_AIM_ANIMS` id is signalled; it replaces body noise there, and they share the
    leftover-weight rule. It runs in mouselook (only body noise and breathe stop there).
  - `LookAtPoint` is our resolved LOOK_AT direction (`TryResolveLookAtDirection`, head to target, avatar frame);
    without a row the rotation holds, like upstream's early return.
  - The update measures the pose just built (the torso world rotation includes the applied additive, as upstream's
    joint world rotation does), so it settles at half the aim angle, as upstream does.
  - Built-in aim animations (e.g. `aim_r_rifle`) claim the torso at HIGH themselves. Upstream inserts additive
    states after equal-priority normal ones, so the targeting has zero leftover weight outside their ease-in/out.
    Ours matches: the rotation is computed (`/animations` `idle.targetingDegrees`) but invisible with those
    animations.
  - New diagnostics action `playAnimation` (`id`, `playing`).
  - Verified: 4 unit tests (aim basis, half-angle settling, cone limit, hold without look-at). Live Ahern:
    `aim_r_rifle` played, flags `Targeting` without `BodyNoise`, state about 15 deg for a target 45 deg left and
    about 48 deg for 45 deg right (the rifle's hand offset); cleared when the aim stopped.

- [x] **AM5. Standing feet planted (done 2026-12-17).** `Character/SecondLifeStandMotion.cs` ports
  `LLKeyframeStandMotion` (`OFF/llcharacter/llkeyframestandmotion.cpp:40-335`) for stand, stand_1-4 and crouch
  (`llvoavatar.cpp:1237-1267`), with `LLJointSolverRP3::solve` (`lljointsolverrp3.cpp:141-330`, b-axis mode, pole
  +X, b-axes (±0.05, 1, 0), no twist) and `LLQuaternion::shortestArc` (`llquaternion.cpp:452-492`).
  - `GO_TO_KEY_POSE` is 1 (`llkeyframestandmotion.cpp:38`): the chain uses the stand motion's own keyframe
    hip/knee/ankle rotations, not the final joints. Frames 0-1 are skipped; frame 2 captures the hip and knee base
    rotations every later solve restarts from (`setupJoints`).
  - `mTrackAnkles` is only ever set true, so the ankles are regrounded every frame. The target is
    `LLVOAvatar::getGround` (`llvoavatar.cpp:7215`) over `LLWorld::resolveStepHeightGlobal` (`llworld.cpp:532-590`):
    the land under the ankle with its normal, unless the avatar's simulator foot plane is hit first. In that case
    the hit is at the plane's distance measured as if vertical, plus 0.05 m (Havok allowance), with the plane
    normal. The ankle is then turned so its up is the ground normal and it keeps its heading.
  - The foot plane is the avatar's CollisionPlane, which we previously skipped. It is now decoded from terse rows
    and from 76/140-byte full updates (`SimSceneDelta`/`SimSceneObject.FootPlane`, `SceneEntity.FootPlane`) and
    shifted into the scene frame by the region offset.
  - Integration costs no extra pose rebuild. The sampling pass (possibly an animation worker) records the stand
    keyframe leg rotations and substitutes the last solve into the stand motion's own sample before
    `BlendInto`, so priorities and fades blend the planted legs exactly as upstream's joint states do. The solve
    runs on the main thread after the pose is built (ground lookups stay off workers), using that pose's pelvis
    and hips, and is consumed on the next tick.
  - Diagnostics: `/animations` per avatar `stand {standId, frame, solved, leftDrop, rightDrop, footPlane}`;
    `idleMotions` `stand` toggles it.
  - Verified: 7 unit tests (exact reach with a perpendicular b-axis, within 3 cm with upstream's skewed b-axes,
    unreachable goals straighten toward the goal, ankle up = ground normal with its forward on the ground plane,
    shortestArc cases, land vs foot plane), plus a protocol terse foot-plane decode test.
  - Live Ahern: self and 7 others solved. Ankles sat 1-7 cm above their ground targets on the plaza (plane
    z 38.9-39.6). One avatar on a planter rim reported a steep contact plane (normal 0.10, 0.96, 0.26), so the
    target rose 0.27/0.60 m and its knees bent visibly. Upstream's vertical plane-distance math gives the same.
  - Cost: avatar stage 0.75 ms off vs 0.80-1.05 ms on (noise-level, 8 standing avatars).

- [x] **AM6. Standup rises out of the ground tilt (done 2026-12-17).** `Character/SecondLifeFallMotion.cs` ports
  `LLKeyframeFallMotion` (`OFF/llcharacter/llkeyframefallmotion.cpp:60-148`), registered for standup only
  (`llvoavatar.cpp:1268`). The audit's description ("blends out of the fall orientation") was imprecise.
  - On activation it captures the rotation from upright to the ground normal under the character position
    (getGround, so the foot plane counts), in the avatar frame, with forward = +X projected onto the slope.
  - Each update post-multiplies the standup's pelvis state by `slerp(clamp_rescale(t/d, 0.5, 0.75, 0, 1), tilt,
    identity)`, so the avatar starts aligned to the slope and is upright by 75% of the motion.
  - Ease-in is `getPreferredPelvisHeight() / -velocity.z`. `mPreferredPelvisHeight` is never assigned
    (`llcharacter.cpp:50`), so it is 0.4 s when the vertical velocity is exactly 0 and 0 otherwise
    (`SecondLifeAnimation.GetBlendWeight(elapsed, easeIn)` overload).
  - The main thread prepares the state when a standup entry first appears (ground lookup and velocity); samplers
    only apply it. No extra pose rebuild.
  - Diagnostics: `/animations` `fall {easeIn, tiltDegrees}`.
  - Verified: 3 unit tests (basis up = normal with forward on the slope, slerp window and end pose, ease-in rule).
    Live Ahern: flew up about 20 m and dropped. On landing the server swapped falldown (666307d9) for standup
    (3da1d753) and the state captured ease-in 0.4 s and 0 deg tilt on the flat plaza. The slope tilt itself is
    covered by the unit tests only.

## R7. Official-source scan round 7 (2026-12-18)

Script debug output (SD1-SD3) is archived in `docs/archive/todo/viewer-ui-verification.md`; the extra tier keys went
into QS3 (open).

- [x] **CB1. Chat bubbles were always on; official `UseChatBubbles` defaults to off.** With it off the official
  viewer shows neither nearby-chat bubbles nor the typing "..." under name tags (`OFF/newview/llvoavatar.cpp:3574-3576`,
  `app_settings/settings.xml` UseChatBubbles 0). Done: persisted `WorldUseChatBubbles` (default off, Preferences >
  World), and the view model publishes an empty bubble directory while it is off, so no bubble text is rasterized.
  Verified on the fixture: an injected bubble gave 0 directory entries by default, 1 with the setting on, 0 after
  turning it off again (`chatBubbles` action `setting`, `/status` `renderer.chatBubbles`).
- [x] **HT1. llSetText on the agent's HUD attachments was never drawn.** The official viewer keeps HUD text always
  visible and draws it after the HUD with the depth test off (`llhudtext.cpp:353-359,571-584`, `pipeline.cpp:3892-3895`),
  anchored at the HUD-space render position + scale.z * 0.6 (`llviewerobject.cpp:6351-6356`), one text pixel per
  screen pixel (`llhudrender.cpp:76-80`). Done: the hover-text scan keeps own HUD objects with their attachment point;
  `AddHudHoverTextItems` maps the anchor through the HUD pass's orthographic camera each frame (parent chain resolved
  through the local-id index, so scripted HUD moves do not wait for the 1 s rescan) and adds unoccluded quads sorted
  after world text, in the existing tag pass. Verified on the fixture with the new `setHoverText` action: the HUD
  child's label is drawn above it at the computed position; the root's anchor lands on the top edge, off screen, as
  the official geometry puts it.
- [x] **LI1. The Edit window had no land impact.** The build floater shows "[OBJ_COUNT] objects selected, land impact
  [LAND_IMPACT]" (`llfloatertools.cpp:484-544`, `floater_tools.xml` status_selectcount): the sum of each selected
  non-attachment root's GetObjectCost `linked_set_resource_cost`, truncated (`llselectmgr.cpp:8069-8096`), re-requested
  when an object's cost goes stale on a full update (`llviewerobject.cpp:1336,1775,4022-4030`). Done: `ObjectEditWindow`
  shows the same line under the header, requesting in chunks of 16 roots; the answer is reused while the roots'
  prim count, size and shape are unchanged, and an identical request in flight is not repeated. `object-edit` events
  record each load. Live Ahern: one root read land impact 1, three selected roots read 3, one request each.
- [x] **VE1. User-action viewer effects were never sent.** The official viewer broadcasts (and draws locally) a
  spiral-family ViewerEffect for user actions (`VEFFECT` sites): SPHERE 0.25 s at the pick point when the land or
  object pie opens and on walk_to/teleport_to (`lltoolpie.cpp:636,685,1919,1992,2014-2021`); POINT 1 s at each taken,
  copied or returned object (`llviewermenu.cpp:5164-5168`); POINT at the selection centre for delete, 0.5 s +
  prims/64 (`llselectmgr.cpp:4278-4290`); BEAM 1 s from self to an inventory recipient (`llgiveinventory.cpp:411-416`)
  and to the rez point (`lltoolplacer.cpp:431-436`). Colour is `EffectColor`, which `colors.xml` maps to White
  (`llagent.cpp:500`); the default duration is 1 s (`llhudeffect.cpp:42`). Done: `client.Effects.SendSpiralAsync`
  takes a caller-chosen effect id; `MainViewModel.BroadcastSpiralEffect` adds the local copy and sends under that id
  (the simulator echoes a sender's own rows, and the store dedupes by id); `EmitDeRezEffects` runs before every
  derez. The library's teleport/login spirals were cyan and 0.5 s and are now White and 1 s (pinned in the
  remote-teleport test). Live Ahern with the new `gui-peer-effects` watcher: the peer received the GUI's pie SPHERE
  (same effect id, 0.25 s, white, at the picked point) and its own login POINT echo (1 s, white). Not peer-checked:
  derez/give/rez beams (Ahern objects are not ours to take; no build rights), drag-and-drop beams (no drag-drop
  onto objects here yet), and getSelectionCenterGlobal is approximated by the mean root position.
- [x] **DV1. Avatar draw info text** (`llvoavatar.cpp:11319-11397`). View menu "Avatar draw info" (session-only like
  the official debug mask) shows complexity, visibility rank, VisTris and attachment m^2 over each remote avatar.
  Complexity and area run green-to-red against `RenderAvatarMaxComplexity`/`RenderAutoMuteSurfaceAreaLimit` (grey
  with no limit); rank/VisTris are grey for impostor cards; fade 20 m over 5 m; anchor is the LLHUDText one (root +
  scale.z * 0.6, pushed toward the camera). Each line is its own cached hover-text quad, so no per-run colour
  bitmap was needed. `MainViewModel.RefreshAvatarDrawInfo` rescans at most once a second, only when the scene,
  avatar geometry or limits changed, and only while the toggle is on; the viewport pass is skipped while the set
  is empty. Left out: EstMaxTris (we have loaded geometry, not per-LOD mesh triangle estimates), the bold weight
  and the yellow animesh rank (control avatars are not in the remote avatar set). `WorldAvatarDrawInfoTests` pin
  the colours, `getReadableNumber` format, fade and line order. Live Ahern: 17 avatars, 48 lines drawn, 0 after
  toggling off (`agent-temp/standik/drawinfo.ps1`).

- [x] **DV2. Wireframe (Ctrl+Shift+R)** (`gUseWireframe`, `llviewermenu.cpp:1350-1365`; `glPolygonMode(GL_LINE)` in
  `pipeline.cpp:4015,4138,4151,4282`; grey clear in `llviewerdisplay.cpp:917-920,971-975,1238-1241`; occlusion off in
  `pipeline.cpp:1078`).
  - GLES has no polygon mode, so `OpenGlApi.Wireframe.cs` routes `BufferData`, `BufferSubData`, `CopyBufferSubData`
    and `DeleteBuffers`. While the view is on, each element buffer gets a CPU shadow and a GL_LINES twin in which
    triangle t's edges are indices 6t..6t+5. A triangle draw (s, c) becomes the line draw (2s, 2c) on the twin, so
    every path (static arena multi-draws, avatars, flexies, sorted alpha) needs no changes.
  - Buffers filled before the toggle are read back once (`MapBufferRange`) at their first draw. Later uploads are
    mirrored range by range. Turning the view off deletes every twin and shadow; while it is off, each route is one
    null check.
  - `WorldViewport.Wireframe.cs`: grey clear, sky skipped, scope set around the main-view `DrawSceneBatches`, cell
    occlusion queries and skips off. HUD, shadows, probes and post effects are untouched.
  - View menu checkbox, Ctrl+Shift+R, `wireframe` diagnostics action; `/status` renderer reports `wireframe`,
    `wireframeActive`, `wireframeBuffers` and `wireframeLineBytes`. `WireframeLineExpansionTests` pin the edge
    layout and the 2x range mapping.
  - Fixture: edges over grey with the HUD intact; 2 buffers, 33.6 MB; off restores the frame and frees everything;
    render regression passed.
  - Live Ahern: 5 buffers, 192 MB of line indices; render about 39 ms vs about 20 ms off (dense line
    rasterization; debug only).
  - Divergence: avatar impostor cards (`DrawArrays` billboards) keep their picture instead of a quad outline, and
    particles stay filled.
- [x] **DV3. Physics shapes render view** (`RENDER_DEBUG_PHYSICS_SHAPES`; `renderPhysicsDisplay`,
  `pipeline.cpp:4368-4420`; `renderPhysicsShape(s)`, `llspatialpartition.cpp:2151-2560`).
  - `SecondLifePhysicsShapes` ports `determinePhysicsShape` (llphysicsshapebuilderutil.cpp), `LLVolumeParams::isConvex`
    (llvolume.cpp:4784-4860), `get_physics_detail` and the ObjectCost Low/Mid/High colour ramp
    (`1 - exp(-cost / 50)`).
  - `ConvexHull3D` stands in for the closed-source decomposition library's single-hull builder. It is used for prim
    convex hulls, mesh decomposition hulls and the mesh base hull.
  - `SecondLifeAssetMeshDecoder.DecodeDecomposition`/`DecodePhysicsMesh` port `Decomposition::fromLLSD`
    (llmodel.cpp:1842-1940) and the `physics_mesh` faces. `WorldGeometryAssetService.LoadMeshPhysicsAsync`
    range-fetches `physics_convex`, plus `physics_mesh` when there are no hulls.
  - `WorldPhysicsShapeBuilder` emits each kind as the official does:
    - box from the spec, keeping the official centre-in-metres quirk;
    - unit sphere/cylinder at detail 3;
    - prim volume at physics detail;
    - hulls, physics mesh or base hull;
    - yellow, magenta or cyan 0.25 box outlines when data is missing;
    - sculpts not drawn (official TODO);
    - implicit shapes left out of the wireframe pass.
    Unit shapes are cached per shape, detail and asset.
  - `MainViewModel.PhysicsShapes.cs` runs only while the view is on. It takes non-attachment, non-flexible prims
    within draw distance (nearest 4096) and fetches shape types (GetObjectPhysicsData, agent region, 256 per
    request), costs (GetObjectCost, 4x16 per tick) and mesh physics (4 in flight). It rebuilds on a background
    thread only when the static revision, the fetched data or the agent's 8 m cell changes.
  - `WorldViewport.PhysicsShapes.cs` re-uploads only when a new overlay arrives and draws the official three passes:
    depth fill, alpha colour fill, then half-colour lines. Divergences: a small fill polygon offset against
    coplanar z-fighting, and 1 px lines (GLES has no wide lines or line polygon offset).
  - Library fix found live: GetObjectCost rows are now read like `asReal()` (strings parse, missing reads 0).
    Before, whole 16-id batches failed as `InvalidCapabilityResponse`.
  - View menu checkbox; `physicsShapes` diagnostics action; `/status` renderer counts; `physics-shapes` events.
    `PhysicsShapeTests` cover hull, classification, decomposition and builder; `ObjectMetricsTests` cover lenient
    costs.
  - Live Ahern: 3,580 prims; 785k fill and 617k line vertices; 1,022 shape types and 1,022 costs fetched; 3 mesh
    decompositions; up to about 700 colour runs. A rebuild takes 33-65 ms on the background thread; frame time on
    vs off is within noise. Turning the view off clears every cache.
- [x] **AL1. Attached Lights / Attached Particles toggles** (round-11 scan; `RenderAttachedLights` and
  `RenderAttachedParticles`, both default on and persisted, `llviewermenu.cpp:8521-8546`; skips at
  `pipeline.cpp:5620` and `llviewerpartsim.cpp:756`).
  - `WorldPointLight`, `WorldSpotLight` and `WorldParticleEmitter` carry `IsAttachment`, the source prim's own
    attachment state like `LLVOVolume::isAttachment` (`llvovolume.cpp:4033`). It is set where scene lights and
    emitters are collected, on worn-overlay emitters, and through the cached fragment emitters. The avatar's
    loading-cloud source is not an attachment.
  - With lights off, an attachment light gets a negative selection priority and fades out of its slot: one branch
    per candidate per frame. With particles off, the emitter merge drops attachment sources. A toggle resyncs on
    the render thread with the last generation, so surviving sources keep their particles and dropped sources'
    particles expire, as officially.
  - View menu checkboxes; persisted `WorldRenderAttachedLights`/`WorldRenderAttachedParticles`; diagnostics
    actions `attachedLights`/`attachedParticles`; `/status` `renderer.attachedEffects`; `/lights` rows carry
    `objectId`/`isAttachment`. `WorldParticleTests.LightsAndParticleSourcesOnAttachmentsAreFlagged`.
  - Live Ahern: 4 attachment light candidates. Eligible point lights went 32 -> 28 with lights off and back to 32
    on. Live particle sources went 2 -> 0 with particles off (live particles 116 -> 9 as they expired) and back to 2.
    None of the 4 attachment lights (radius 0.6 m) won one of the 8 point slots in this scene, so the slot-level
    fade was not observed live.
- [x] **NT1. Name tag "Show briefly" mode** (round-11 scan; `AvatarNameTagMode` Off/On/Show briefly,
  `panel_preferences_general.xml:244-269`; `RENDER_NAME_FADE` with `RenderNameShowTime` 10 s and
  `RenderNameFadeDuration` 1 s, `llvoavatar.cpp:3570-3628`; timer resets `:3921`, `:4970-4974`).
  - Preferences replace the name-tag checkbox with an Off/On/Show briefly box (`WorldShowNameTags` plus the new
    `WorldBriefNameTags`); the viewport has `BriefNameTags`.
  - The tag pass keeps one timestamp per avatar. It runs while the tag anchor projects on screen (even after the
    tag has faded or while distance hides it) and restarts when the avatar leaves view or its tag text changes
    (record equality, so rebuilt directory snapshots do not restart it). Visible chat keeps the tag, as officially.
    Cost: one dictionary update per tag in view and a sweep of stale entries, with no per-frame allocation.
  - `WorldAvatarNameTagLayout.BriefAlpha` holds full alpha to 9 s and fades to 0 at 10 s
    (`WorldNameTagTests.ShowBrieflyHoldsForNineSecondsThenFadesOverOne`). Diagnostics action `nameTags` (`mode`
    0/1/2); `/status` renderer `nameTagMode`, `nameTagsDrawn`, `briefNameTagTimers`.
  - Live Ahern: 7 tags with mode On. In Show briefly, 7 at ~3 s and ~8 s and 0 at ~12 s. After turning the camera
    away (timers 14 -> 1) and back, 6 tags showed again; back to On, 7.
- [x] **SN1. Snapshot to disk (round 11, 2026-12-18).** Official `llfloatersnapshot.cpp` and
  `LLViewerWindow::rawSnapshot` (`llviewerwindow.cpp:5274`).
  Done:
  - `WorldViewport.Snapshot.cs`: `CaptureSnapshotAsync(WorldSnapshotOptions)` makes `OnOpenGlRender` run one extra
    pass of the normal frame code into a temporary RGBA8 + DEPTH24 FBO at the requested size, before the presented
    frame. It reads the pixels back and deletes the target, so nothing is held or rendered while no snapshot is pending.
  - The snapshot frame renders at scale 1.0 whatever the dynamic or fixed render scale, keeps the vertical FOV, and
    skips GPU timer queries, dynamic resolution and the frame timeline, so interactive timing stays clean.
  - Interface overlays (name tags, rectangle selection) and HUD attachments are left out unless asked, matching
    RenderUIInSnapshot and RenderHUDInSnapshot 0. Snapshot frames read brief name-tag timers without starting or
    ending them.
  - `SnapshotEncoder` writes PNG and JPEG through SkiaSharp (already a dependency) and its own 24-bit BMP; alpha
    is forced opaque because the scene alpha holds render masks.
  - File > Snapshot (Ctrl+Shift+S) opens `SnapshotWindow`: a size preset or custom size, format, JPEG quality,
    interface/HUD toggles and a preview. Encoding runs off the UI thread; Save asks for a file.
  - The diagnostics route `GET /snapshot?width=&height=&ui=&hud=&format=&quality=` records `renderMs`/`encodeMs`
    in the `snapshot` category. Tests: `SnapshotEncoderTests` (row order, opaque alpha, BMP layout).
  - Measured. Fixture: window-size render 10 ms, 3840x2160 115 ms, 4K PNG encode 600 ms off-thread; the presented
    frame afterwards is unchanged.
  - Live Ahern: window 17-25 ms, 4K JPEG 127 ms render + 227 ms encode; `ui=1` adds the name tags; brief tags still
    faded on schedule after two snapshots.
  - Divergences:
    - Sizes are capped at 4096 a side in one pass; tiling up to 7680 is open as SN2.
    - Saving to inventory or the profile feed is left out (it costs L$ or posts publicly).

- [x] **PF1. FPS auto-tune and avatar render-time cap (round 11, 2026-12-18).** Official
  `LLPerfStats::StatsRecorder::updateAvatarParams` (`llperfstats.cpp:329-530`, constants `llperfstats.h:50-60`),
  `LLVOAvatar::updateTooSlow` (`llvoavatar.cpp:8878-8945`), `LLPipeline::profileAvatar` (`pipeline.cpp:10728`)
  and `llfloaterperformance.cpp`.
  Done:
  - `World/WorldPerformanceTuner.cs` ports `updateAvatarParams` allocation-free:
    - RENDER_FRAME smoothed over 50 periods, and the median of the last 50 as the mean frame time;
    - slept frames, and the `target*5` frame wait after them;
    - 10% hysteresis; draw distance steps of 10 m at most once per `max(fps,50)` frames;
    - the ART cap stepping down (≥0.01 ms, 0.1 ms floor) and up (0.005/0.01 ms);
    - switching off after 3x the change interval unless locked;
    - strategies 0/1/2 and impostor-by-distance (`NON_IMPOSTORS_MAX_SLIDER` 66).
    10 tests (`WorldPerformanceTunerTests`).
  - `Controls/WorldViewport.AutoTune.cs` measures per-avatar render time, but only while tuning, a manual cap or
    the Performance window is active:
    - CPU: a `DrawBatch` wrapper attributes remote-avatar draw ticks to their skin root in every pass (bakes
      excluded), as a 10% moving average over the frames the avatar was drawn.
    - GPU: one avatar is drawn alone into the impostor bake target under GL_TIME_ELAPSED, only when no other
      timer query is open. It is re-profiled every 5 s scaled by its cost, up to 60 s, at most one per 100 ms.
  - ART is max(CPU, GPU). Avatars at or over the cap (with at least 10 samples, not Always-render) join the forced
    impostor set. Impostor-by-distance lowers the full-detail rank limit.
  - The tuner runs at frame end. Draw-distance steps and switching off go to the view model on the UI thread,
    persisted and sent to the simulator like RenderFarClip; the tuned cap is echoed at most 2 Hz like
    `updateSettingsFromRenderCostLimit`.
  - Settings: TargetFPS 15, TuningFPSStrategy 1, AutoTuneLock (auto-tune starts only when locked),
    AutoTuneImpostorByDistEnabled off and AutoTuneImpostorFarAwayDistance 64 persist. Session only: AutoTuneFPS,
    draw-distance range 32-256 and RenderAvatarMaxART.
  - World > Performance window: FPS, tuner state, controls and avatars by render time; 1 s timer only while open.
    `perfTune` diagnostics action, `/status renderer.autoTune`, `perfTune` events. `/ui` now walks owned tool
    windows.
  Measured, live London City (`agent-temp/pf1/live.ps1`):
  - With profiling only, CPU-attribution builds had no measurable cost (37.2 → 37.6/37.1 FPS at a similar CPU
    clock). The first build timed the whole profile bake on the CPU: an avatar with 573 blend batches cost 10-27 ms
    per bake and frames fell 35 → 24 FPS (renderer-todo C2).
  - Auto-tune runs:

    | Target | Start FPS | Draw distance | Cap | Cards | Result |
    |---|---|---|---|---|---|
    | 51 | 34 | 96 → 32 m | 0.38 ms | 5 | Switched off; held 54-59 FPS, no oscillation |
    | 50 | 32.7 | 96 → 32 m | not needed | 0 | Reached 57-59 FPS. Before the restore-test fix below it never switched off |
    | 50 | (CPU clock at 39%) | 96 → 32 m | 0.26 ms | 7 | Switched off; held 53-59 FPS |

  - Setting back draw distance 96 and cap 0 returned 40-43 FPS.
  - The Performance window was checked on the fixture through `/ui`.
  Divergences:
  - ART includes the CPU submit time, not just GPU time: our frames are bound by draw submission on ANGLE.
  - Enabling auto-tune seeds an unlimited cap at 49.999 ms. `handleAutoTuneFPSChanged` means to, but its setting
    write mixes ns and us and leaves the cap at 0, which makes the first step jump to the 0.1 ms floor.
  - The restore test treats that untouched seed as 0, as the official 0 cap does; otherwise reaching the target by
    draw distance alone never switches tuning off.
  - The display rate is assumed to be 60 Hz (or the frame cap) where the official reads the monitor refresh rate.
  - The self avatar is not profiled; it counts as scene time.
  - Tuned settings stay after tuning stops, as in the official.

- [x] **SN2. Snapshots larger than 4096 px (round 11, 2026-12-18).** The official renders one pass whenever
  the image fits `GL_MAX_TEXTURE_SIZE`: it reallocates its screen buffers at the image size after a memory check
  (`LLViewerWindow::rawSnapshot`, `llviewerwindow.cpp:5281-5375`), up to `MAX_SNAPSHOT_IMAGE_SIZE` 7680
  (`llviewerwindow.h:152`). Sub-frustum tiling (`:5452-5530`) only runs above the texture limit, which modern GPUs
  never reach at 7680, so the tiling plan in the todo was dropped as not parity.
  - `WorldViewport.SnapshotSizeLimit` is now 7680, still capped by `GL_MAX_TEXTURE_SIZE`.
  - The GL error queue is drained before allocating. `GL_OUT_OF_MEMORY` after allocation or after the frame
    fails the request with a clear message instead of returning a partial image.
  - The Snapshot window gains a 7680 × 4320 preset; custom sizes go up to 7680.
  - Fixture, frozen clock:
    - 3840 × 2160: render 133 ms, PNG 609 ms.
    - 7680 × 4320: render 372 ms, PNG 2.1 s, no render errors.
    - The 7680 image downscaled 2× against the native 3840 one: mean difference 1.7/255, 2.3% of pixels changed
      (resampling and anti-aliasing at edges).
    - The presented frame was back to 16.67 ms average (p95 17.06) right afterwards, so the enlarged scene
      targets are freed.

## Notes for agents

- Tick items here as they land, with one line on how they were verified.
- The regression baselines under `tools/` are pinned images; lighting and geometry fixes legitimately
  change them. Re-save only after looking at the new images.

- [x] **M4. Overrides are not restored for objects that come from the object disk cache.**
  Official stores each override per region and local id, persists it with the object cache and
  re-applies it when a cached object is created (`OFF/newview/llgltfmateriallist.cpp:205-246`,
  `llviewerregion.cpp:796,826,3864-3884`).
  Done: the latest override message is persisted per region/local id with the object cache (`IObjectCacheStore.StoreMaterialOverride`, optional list in the cache file, cleared with the row, on cache-id change and corrupt load) and seeded into the session when `ObjectController` restores a cache hit. Verified by `CacheRestoredObjectsGetTheirPersistedMaterialOverride` and `ObjectDiskCacheMaterialOverrideTests`.
  *Live 2026-12-26, Ahern, 13,561 cache hits:* 50 overrides came from the cache; in two minutes the simulator sent 3 of them again, all unchanged. So it does not resend them, and the cache is needed (`/status` `objectCache.materialOverrides`).
