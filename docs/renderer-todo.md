# World renderer TODO

Open renderer and performance work only. Completed rounds, measurements, rejected approaches and
verification notes are in `docs/archive/todo/` (`renderer-todo.md`, `performance-todo.md`,
`viewer-todo.md`, `appearance-todo.md`, `parity-todo.md`, `jpeg2000-port-todo.md`); search there before
re-trying an idea.

Live numbers on the development laptop swing 3–4x with package throttling (check
`% Processor Performance`); compare builds back to back or on the offline fixture
(`tools/start-world-fixture.ps1`, `tools/render-regression.ps1`).

## Performance

- [ ] **Next submission lever: fewer texture-change events.** Options, in order of expected payoff:
  (1) texture arrays for the base-colour unit keyed by (format, size, mip count) — only pays when a few
  large pages hold most visible textures, which costs memory on mobile; (2) split rarely used samplers
  (terrain ×4 is already done by aliasing; spot ×3, mirror, second environment map) out of the main
  program into variants so ANGLE re-syncs fewer samplers per change (measured: ≈0.35–0.9 µs per active
  sampler per texture-changing draw; a lean variant must keep identical uniform locations or carry its own
  location/uniform-value state); (3) `GL_ANGLE_multi_draw`/instancing for same-material static runs now
  that cells share a VAO.
- [ ] **Instanced/merged batch submission.** Scene submission was ~7 ms for ~460 batches, and remote-avatar
  batches dominate crowded views; instanced/merged submission (persistent arenas, per-instance attributes)
  is the next large CPU win. Overlaps option (3) above.
- [ ] **Worker-filled dynamic uploads (PBO / `MapBufferRange`) and overlapped particle capture.**
  Impact **L/M** (mobile). Add feature-guarded `MapBufferRange`/`UnmapBuffer` bindings and double-buffered
  VBOs for the flexible/overlay meshes. Run particle `Update`/`CaptureBatches` on a worker between frame
  start and the particle stage, behind a fence for `MoveEmitter`/`SyncEmitters`. Measure `MeshUploadMilliseconds`
  and `ParticleMilliseconds` on a mobile-class GPU first; desktop drivers already copy `BufferData`
  asynchronously. GL calls must stay on the render thread.
- [ ] **Per-object static fragment arrays contend across build workers.** Impact **M**. Each fragment
  allocates packed bytes (44 B/vertex), face slots, raw indices and a runs list. These are retained in the
  object cache, so they cannot simply be pooled. With parallel cell builds, summed pack time varies about 3×
  between identical runs. Options:
  - pack straight into one per-cell arena, with fragments referencing slices;
  - reuse a retired fragment's arrays when the vertex/index counts match (avatars already do this);
  - batch small prims into a shared slab.
  Measure with `LastCellPackMilliseconds` across repeated builds and with gen0/gen1 counts.
- [ ] **Static cell reassembly still allocates full cell arrays.** Assembly allocates the full cell
  packed/tags/indices arrays when it runs; dirty-fragment patching or pooled per-cell buffers would avoid
  the remaining ~35 MB LOH write per reassembly. Full initial builds are still dominated by object
  tessellation + fragment packing (`lastStaticPackMs`).
- [ ] **GPU skinning shader does many vertex texture fetches per vertex — measure on mobile before changing.**
  Impact **M (GPU/latency)**. `SkinningShaderSource` fetches three RGBA32F palette texels per nonzero
  influence (up to four influences) plus three for the root: worst case **15 vertex texture fetches** and a
  four-iteration loop per vertex, repeated in shadow and main passes. Vertex texture fetch latency/bandwidth
  is more expensive on mobile tile GPUs. Compare GPU stage timings on target hardware, and only if
  vertex-bound consider a fast path for one-influence rigid/body vertices, palette packing/UBO
  alternatives, or reducing duplicate root/influence fetches.
- [ ] **Add a SIMD-ready data/layout pass before hand-vectorizing.** Impact **enabler**. Most hot loops are
  AoS record structs (`WorldVertex` 84 B, `Particle` class, `WorldParticleVertex`) with per-item branches, so
  JIT auto-vectorization is limited and portable SIMD gains would be small. Introduce SoA scratch spans for
  positions/normals/colors/ages in geometry/particle/animation loops, prefer `Vector4`/`Vector128<float>` or
  `Vector<T>` with `IsSupported` guards for mobile ARM64 (NEON is baseline) and x64 fallback, keep 128-bit
  lanes as the common denominator (do not require AVX2/AVX-512), and measure each item against the 16.67 ms
  frame budget plus static/flexible/overlay build timings and render-regression captures.

## Validation (blocked on content or hardware)

- [ ] Verify the 3D-unavailable path on an unsupported or unavailable OpenGL host beyond the deliberate
  shader-failure test. **Blocked on access to an unsupported host;** the deliberate shader-failure path
  already exercises the UI fallback.
- [ ] Record results across additional desktop GPU vendors; Android, iOS, and WebAssembly rendering are not
  validated or claimed supported. **Blocked on additional hardware.**
- [ ] Play the built-in away/breathe/head-rot BVH animations locally. The grid refuses the away asset
  (`fd037134-…`) with HTTP 403, so although the sim echoes it and other viewers can build it from their
  installed `viewerart.xml` BVH files, our avatar keeps its base pose. Bundling the viewer's LGPL BVH
  files (avatar_away.bvh, avatar_breathe*.bvh, …) and porting `LLKeyframeMotion`'s BVH loader would close
  this, and would also enable the procedural editing/head-rot motions later.
- [ ] Live-verify a worn skinned animesh attachment in a region that has one. Zoobyland's wearers do
  not currently carry animated mesh pets (the animated pets there are region display objects; its one
  worn animation state is a HUD/attachment box prim with no mesh), and Zoobyville's 7 states are all
  region objects too. `/animesh` `worn`/`avatarId` makes such content identifiable when it appears.
