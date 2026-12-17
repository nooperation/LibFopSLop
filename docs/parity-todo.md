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

## Notes for agents

- Tick items here as they land, with one line on how they were verified.
- The regression baselines under `tools/` are pinned images; lighting and geometry fixes legitimately
  change them. Re-save only after looking at the new images.
