> Archived 2026-12-16: completed work log, kept for history (measurements, rejected approaches,
> verification notes). Every item was closed on that date, so there is no active copy; the remaining open renderer and performance work is in `../../renderer-todo.md`.

# Client-side wearable layers and soft-body physics

Goal: compose the self avatar's wearable textures in the client from the Current Outfit Folder
instead of relying entirely on the appearance service's server bake, and run the viewer's
spring/damper avatar physics so breasts, butt, belly and the soft skirt respond to motion.

## 1. Appearance definition data

- [x] Parse `avatar_lad.xml` `<layer_set>` entries: body region, composite width/height, clear-alpha and static alpha.
- [x] Parse each `<layer>`: local texture name, global color name, `write_all_channels`, `visibility_mask`, static image/mask, and ordered params.
- [x] Parse `<param_color>` and `<param_alpha>`: id, operation, value keys, TGA mask file, domain, multiply blend, skip-if-zero.
- [x] Parse `<global_color>` parameter tables used to tint skin and hair.
- [x] Map texture names to `ETextureIndex` values and baked regions (`head`, `upper_body`, `lower_body`, `eyes`, `hair`, `skirt`); the parser finds all 11 layer sets and 3 global colors.

## 2. Wearable assets

- [x] Decode the `LLWearable version` text asset: name, description, type, saved visual params, texture-index/UUID pairs.
- [x] Validate type, parameter and texture counts and tolerate extra blank lines like `getNextPopulatedLine`.
- [x] Map wearable types to the texture indices used by each baked region, using the current viewer enum (`llwearabletype.h`: skirt is 12, alpha 13, tattoo 14, physics 15, universal 16).
- [x] Expose decoded wearables for tests and diagnostics; parser tests cover a shirt asset and an out-of-range texture index.

## 3. Load the self outfit

- [x] Read the self avatar's Current Outfit Folder wearable links in COF order, including multiplicative and additive layers.
- [x] Download each clothing asset through the existing ViewerAsset/inventory asset path.
- [x] Download each layer texture and the static color and alpha TGA files from the embedded LGPL viewer assets.
- [x] Cache decoded wearables and textures per asset UUID; the COF is fetched fresh whenever its version or the visual parameters change.
- [x] Keep the server bake as the fallback whenever a wearable or texture is missing; already-composed faces keep the client texture.

## 4. Client-side compositor

- [x] Allocate an RGBA composite for each baked region at the layer-set dimensions.
- [x] Apply layers in viewer order, with global color tinting and per-param color operations.
- [x] Apply alpha params and static alpha masks, including multiply blend, visibility masks, skip-if-zero and `IMG_INVISIBLE` hiding.
- [x] Composite head, upper body, lower body, eyes, hair and skirt.
- [x] Downsample composites to the existing 512-pixel avatar texture budget.
- [x] Publish composites as scene textures and route them to the self avatar's face materials, using an atomic face override that movement updates cannot drop.
- [x] Recompose when the COF version or visual parameters change; compose only the self avatar, so peer bakes are never overwritten.

## 5. Soft-body / soft-skirt physics

- [x] Implement the viewer's `LLPhysicsMotion` spring/damper model with the shipped default controller values.
- [x] Register breast in/out, breast up/down, breast left/right, butt up/down, butt left/right and belly up/down motions.
- [x] Drive `Belly_Physics_Skirt_UpDown_Driven` from belly physics so the skirt mesh follows the soft-body response.
- [x] Track each motion's avatar-space joint position, local velocity and smoothed acceleration across frames.
- [x] Apply the driven visual-param overrides before skeleton/morph generation, for self and peer avatars.
- [x] Clamp parameters to their declared ranges, reset on NaN, and respect the viewer's time-step subdivision.
- [x] Keep physics updates on the 20 Hz animation tick and avoid rebuilding unchanged poses.

## 6. Verification

- [x] Unit-test layer-set/global-color parsing, wearable decoding, color/alpha compositing, TGA decoding and physics stepping.
- [x] Offline fixture or synthetic test proving a composed texture replaces the bake for the self avatar only.
- [x] Live check that the self avatar's clothing renders from client composition: on 2026-12-07 the classic Girl Next Door avatar reported head/upper/lower/eyes/hair/skirt regions, and the composed IDs replaced the bake on faces 8/9/10/11/19/20.
- [x] Live check that walking changes breast/butt/belly/skirt visual parameters and moves the skirt mesh: the worn physics item reported Max Effect 3 on every motion, all eight driven parameters (1200–1207) moved while walking 14.9 m, the clamped maximum was 3.0, and the skirt mesh's Z span changed by 1.29 m. The classic skirt was added from the Library via `WearLibraryItemAsync`.
- [x] Update `renderer-todo.md`, the Avalonia README, `docs/protocol-notes.md` and the renderer memory with the results.
