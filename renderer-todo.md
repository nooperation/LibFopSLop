# World renderer TODO

## Implementation

- [x] Add an optional World tab in the center pane with Chat as the default, retaining both side panels and existing chat state.
- [x] Reuse the logged-in avatar position and heading for the camera; keep the existing movement controls authoritative.
- [x] Render tracked avatar proxies with decoded rotations, seated transforms, and add/update/remove handling; match the official rear-view camera offsets.
- [x] Integrate the Avalonia OpenGL framebuffer, cap rendering at 30 FPS, and skip rendering when the tab is hidden.
- [x] Add GLSL ES and desktop compatibility shader variants, with graceful initialization failure reporting.
- [x] Keep scene models and geometry independent of Avalonia/OpenGL; cover coordinate conversion, winding, rotated prims, linked children, and object updates.
- [x] Render nearby terrain and basic prims; support decoded classic mesh/sculpt geometry and bounded texture/material handling.
- [x] Decode sculptie topology and invert/mirror flags with viewer-style boundary stitching; decode static Second Life GLTF geometry, external buffers, node transforms, and Y-up conversion.
- [x] Bound draw distance, cache and GPU texture memory, limit texture uploads per frame, and avoid rebuilding unchanged scene meshes.
- [x] Reject stale scene work across generation changes, disconnects, and teleport/region transitions.
- [x] Add renderer-neutral ray picking, selection feedback, and per-batch frustum culling.
- [x] Add deterministic terrain/prim fixtures and regression tests for shader variants, scene geometry, picking, and frustum behavior.
- [x] Document the optional renderer and its current limitations in the Avalonia README.

## Scene and avatar parity still open

- [x] Decode static GLTF material assignments, UUID-based base-color/normal/metallic-roughness/emissive textures, alpha and double-sided settings, and per-map texture transforms; use the bounded scene texture cache and GPU upload path.
- [x] Select classic mesh LODs from estimated projected object size and discard geometry completions from an obsolete LOD or scene generation.
- [x] Render low-poly humanoid avatar proxies; retain self/peer AvatarAppearance texture entries and visual parameters, route baked head/upper/lower textures to proxy parts, and apply viewer-ordered Height and Thickness parameters as bounded proxy scales.
- [ ] Apply remaining avatar visual parameters and true mesh morphs; render rigged meshes, skeleton transforms, wearable layers, attachments as worn, and animation data.
- [x] Decode and sample GLTF occlusion maps with per-map transforms and strength, applying occlusion to ambient lighting.
- [x] Decode and render UV0–UV3 with independent per-texture-channel selection and KHR_texture_transform overrides.
- [x] Apply a lightweight Cook–Torrance/GGX direct-light model to GLTF metallic-roughness materials, using the current camera and bounded ambient occlusion.
- [ ] Complete viewer lighting parity with environment maps, reflection probes, and per-region light sources.

## Interactive validation

- [x] On a desktop live session, verify Chat → World → Chat, resizing, and avatar movement while World is selected. The live viewport reported OpenGL ES 3.0, 338,700 triangles, and 445/1,004 visible batches.
- [ ] Verify left-click selection, right-drag orbit, and wheel zoom in a live region.
- [ ] Verify baked avatar textures, GLTF PBR textures, and projected-size mesh LOD changes in a live region.
- [x] Confirm the left/right panels and chat input/history remain available across tab switches with the live scene loaded.
- [ ] Confirm an incoming chat message is received while World is selected.
- [ ] Verify the 3D-unavailable path on an unsupported or unavailable OpenGL host, and confirm Chat, map, and side panels remain usable.
- [ ] Record results across additional desktop GPU vendors; Android, iOS, and WebAssembly rendering are not validated or claimed supported.
