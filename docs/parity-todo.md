# Rendering and scene parity todo

Source of truth for behaviour: the official viewer source (`D:\libs\viewer\indra`). A Rust/Vulkan
viewer at `D:\libs\Aurora-Viewer` is a compact secondary reference, and other open viewer forks are an
alternate area to look for Second Life logic. Paths below: `AV` = `LibFopSLop.Avalonia`, `OFF` =
`D:\libs\viewer\indra`.

Status: `[ ]` open, `[x]` done and verified (say how), `[~]` partly done (say what is left).
Performance rule for every item: the frame budget is 16-33 ms on integrated graphics through ANGLE.
No per-frame allocation, no extra full-screen pass and no extra texture sampler without a measured
reason; prefer changes that only replace arithmetic inside an existing pass.

The audits of 2026-12-15 and 2026-12-16 (sections S, G, A, T, L, R, O, V, X, M and P) are complete
except the two live checks below. Their findings, fixes and verification notes are in
`docs/archive/todo/parity-todo.md`; check it before reporting a parity gap as new.

## Open

- [~] **A2. Rigged attachments blow up into scene-sized walls when the avatar has no published
  pose.** Seen live: a quadruped body rigged to collision volumes drawn as a 15 m wall; `/skeleton`
  lists no pose for that avatar. Rigged slots then use an identity fallback, which leaves the mesh in
  its (often centimetre-scaled) bind space. Fix: find why some avatars never get a pose; never draw a
  rigged batch through an identity palette (use the rest pose). *Done in code:* the tick ranked proxies over
  all avatars while the overlay ranks visible in-range ones, and stride/cone gates also skipped first poses;
  never-posed avatars now bypass those gates, and the slot fallback is the default-skeleton rest pose.
  Left: live check with the quadruped.
  *Live 2026-12-16:* 12 first-pose bypasses, no walls seen at the Ahern corner; the quadruped owner was not present, so the specific case is unconfirmed.
- [~] **M4. Overrides are not restored for objects that come from the object disk cache.**
  Official stores each override per region and local id, persists it with the object cache and
  re-applies it when a cached object is created (`OFF/newview/llgltfmateriallist.cpp:205-246`,
  `llviewerregion.cpp:796,826,3864-3884`).
  Done: the latest override message is persisted per region/local id with the object cache (`IObjectCacheStore.StoreMaterialOverride`, optional list in the cache file, cleared with the row, on cache-id change and corrupt load) and seeded into the session when `ObjectController` restores a cache hit. Verified by `CacheRestoredObjectsGetTheirPersistedMaterialOverride` and `ObjectDiskCacheMaterialOverrideTests`.
  Left: live check whether the simulator resends overrides for cache hits (if it does, this only fills the gap until it arrives).
- [ ] **O6 follow-up. Look at standard legacy bump maps 3–17 live.** The maps and the footprint-aware
  emboss step are in and unit-tested; they have not been compared against the official viewer on real
  content.

## FX. Flexible prim audit (2026-12-17; FX1 and FX2 done, see the archive)

Official: `OFF/newview/llflexibleobject.cpp`. Ours: `AV/World/WorldFlexibleSimulator.cs`, cadence constants in
`AV/Controls/WorldViewport.cs:120,132`. Section counts (`updateRenderRes`, `12 * scale.z / distance`, clamped to
`simulateLOD - 1 .. 3`) match.

- [ ] **FX3. Worn flexies still force the 20 Hz full dynamic build to follow their joints.** Impact **low**
  (measured 2026-12-17, live Ahern after FX2: 7.6-8.2 dynamic builds/s, 6-8 ms each on a build worker, 0.1-0.2 MB
  allocated per build; the render thread only pays the orphan upload). Following joints per frame would move work
  from the worker onto the render thread (re-tessellation is 0.018 ms per flexie; a rigid re-transform of the
  stored vertices is cheaper), so do this only if build workers become the bottleneck in crowds. FX2 refreshes worn flexies between builds relative to the wearer's presented root, but
  their anchor (`Scale * rigidLocal` from `WorldAttachmentHierarchy.ResolveAvatarLocalTransform`) is the build-time
  joint pose, so `AnimationCoveredByFlexiblePatches` is false and the dynamic mesh keeps
  `SelectAnimatedOverlayRebuildSeconds` (0.05-0.2 s; 4-9 ms per build live in Ahern with 54 worn flexies). Official
  reads the flexie's base frame from its drawable's render position/rotation on every update
  (`LLVolumeImplFlexible::doFlexibleUpdate`, `OFF/newview/llflexibleobject.cpp:112-120,472-473`). Proposal: resolve each worn patch's joint-local transform from the published
  pose each frame (cheap: one joint matrix per patch), draw worn flexies with their attachment joint as model
  transform or refresh every worn patch whose joint moved, and then let worn-only dynamic meshes take the 2 s
  safety cadence. Measure full builds/s and render time in London City back to back.

## QS. Settings defaults and graphics tiers (2026-12-17; QS1, QS2 and QS4 done, see the archive)

- [ ] **QS3. The rest of our quality levels do not follow `featuretable.txt`.** Impact **medium (parity of what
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

## DV. Develop-menu render views (round-7 scan, 2026-12-18)

Developer aids from the official Develop menu with no counterpart here. Impact **low** (not seen by residents);
useful when debugging content. All items from this scan (CB1, HT1, LI1, DV1-DV3) are done (archive).

## R11. Official-source scan round 11 (2026-12-18)

The official `Render*` settings read by the pipeline, draw pools, shader manager, avatar, sky, water, terrain and
window code (188 names) were checked against our code and docs. 117 never appear in either. Most are internal
knobs, legacy paths, or values we already implement under other names: hero probes, screen-space reflections,
dynamic exposure, PBR terrain triplanar, glow extraction (minimum luminance 9999 zeroes the luminance term) and
shadow cascades. The four `RenderHighlight*` values are loaded but never used upstream (`pipeline.cpp:1096-1142`).
The feature-level gaps:

## Notes for agents

- Tick items here as they land, with one line on how they were verified.
- The regression baselines under `tools/` are pinned images; lighting and geometry fixes legitimately
  change them. Re-save only after looking at the new images.
