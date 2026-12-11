# FopSLop Viewer

FopSLop Viewer is a modern Second Life client built with Avalonia and LibFopSLop. It is designed
for keyboard-only use and for people who use a screen reader. The optional **World** tab provides a
desktop OpenGL view of nearby terrain, prims, supported mesh/sculpt/GLTF geometry, and skinned avatar
meshes with baked appearance textures, morph targets, and animation playback; Chat remains the default
center tab. Profile pictures and Second Life map tiles are shown as images, while conversations and
actions are also presented as text.

The main window puts the two things that matter most in the centre of the experience:

- The **conversation area** is one large, continuously selectable transcript in the centre with a
  message box at the bottom. There is no per-conversation tab strip or transcript header; the
  selected chat is shown in the left list. Find is on demand via the Find button or Ctrl+F.
- The **left rail** is the chat list plus a compact menu for Friends, Groups, World, Inventory, Map,
  Objects, My profile, Preferences, and the Mute list. Friends, groups, and world information open
  in a separate People and world window.
- **Nearby people** are a permanent right-hand panel with names, distances, chat and profile
  actions, and a filter. A live local map above the list shows you and nearby avatars, and the
  movement controls remain expanded at the bottom of that panel.

## Features

- Sign in with account name, password, and any start location (`last`, `home`, or
  `Region/X/Y/Z`); optional remembered account and password encrypted with Windows DPAPI.
- Nearby chat, whispers, shouts, direct instant messages, group chat, and conferences with
  unread counts, typing indicators, timestamps, transcript find, and transcript copy. Every chat
  uses one selectable text surface, so a mouse drag or Ctrl+A selects and copies text across
  multiple messages. Messages name the actual speaker (including you) and show scripted-object
  names with an `(object)` marker so objects cannot impersonate residents.
- Click a sender name (the cursor changes over it) to open that resident's profile. Right-click the
  chat, or press Shift+F10 on the focused transcript, for sender actions: View profile, Send IM, Add
  friend, Teleport to, Offer teleport, Request teleport, Report abuse, Block, Copy name/URL/mention
  URI, and a People in this chat menu for keyboard and screen-reader access. Object rows target the
  owner's profile.
- Conference chats are named from the invitation's session name or its initiator, and each
  conference row carries that name as context.
- Friends roster seeded from the login buddy-list, with presence, IM, profiles, tracking, rights
  editing, friendship offers, and friend removal. The roster includes offline friends, not only
  friendships formed during the current session.
- Groups with activation, chat, information, members, notices, notice sending, invitations, and
  leaving. People and world → Groups shows group pictures with a right-click menu for Activate, View
  Info, Copy SLurl, Chat, Voice call, and Leave. Group Info has General, Members & Roles, Notices,
  Land & L$, and Experiences sections in a higher-contrast card layout with clear tab selection,
  automatically loaded members, role administration, the group account summary, and experience
  profiles. The description is selectable text rather than a read-only text box, My group settings
  is a compact bordered section, and opening the Notices tab loads notices automatically. A notice
  attachment stays available without accepting it: Show attachment reveals its name and type, and
  Receive attachment opens the normal inventory offer. Group member rows have the resident context
  menu.
- Resident profiles with profile and first-life pictures decoded from SL textures, about text, first
  life, groups, picks, private notes, and a standard editor for your own profile. **My profile** is
  in the toolbar, the View menu, and Ctrl+Shift+P. Privacy saving skips a hide-age setting that the
  current grid does not advertise, saves the search-visibility setting, and explains what happened
  instead of failing the whole save. Click any profile, group, or pick picture to open
  a large aspect-preserving viewer with dimensions, asset UUID, available identity metadata, and a
  profile button when the owner is known.
- Profile Groups and Picks tabs with selectable lists and detail panes: group pictures, charters,
  membership, join/leave/chat/active actions, and pick snapshots, descriptions, locations, and
  teleport. Leave is enabled only for groups the account has joined, and a pick's Teleport becomes
  available as soon as the pick data loads, even if its snapshot fails. You can create, edit, and
  delete picks on your own profile.
- Configurable resident names: legacy names, display names with the legacy username, or display
  names only. Display-name lookups resolve in the background without hiding the legacy fallback.
- Profile pictures and first-life pictures can be uploaded from local images; oversized images are
  resized with their aspect ratio preserved and encoded as JPEG 2000. Raw JPEG 2000 codestreams are
  accepted without recompression when they already fit; larger codestreams are decoded and resized,
  and JP2 containers are recompressed to the codestream form the uploader accepts.
- Inventory browser with one Second Life style tree containing folders and items, lazy folder
  loading, 200-row paging, worn badges, type colours, one search box, a type filter, Expand loaded
  and Collapse all, and right-click context menus for only the actions that apply: open, wear/add,
  wear/replace, attach, rez, rename, move, copy, offer, trash, outfit actions, and Properties.
  Empty loaded folders are hidden while filtering, and notecards and scripts remain read/write.
  Folder rows report recursive subfolder and item totals, so the My Inventory and Library roots show
  real counts. Newly created folders, notecards, and scripts are inserted immediately. Folders
  receive an expander immediately, even before their items have loaded, so item-only
  folders no longer look empty until a manual refresh. Item rows show permission restrictions such
  as (No Copy), (No Transfer), and (No Modify), and the context menu can copy the item UUID or the
  asset UUID.
- Item properties is an editable form rather than a text dump: name, description, item/asset UUIDs,
  creator, owner, creation date, sale information, and permission checkboxes for you and the next
  owner. Saving updates the item through AIS and polls the readback so a delayed permission update
  is not reported as a failure. In-world object properties use the same checkbox presentation for
  object flags and the you/everyone/next-owner permission masks.
- Double-click an inventory item to open its kind-specific window: textures use the shared image
  viewer, sounds have in-world and local preview controls, gestures open an editor, animations have
  play/stop controls, landmarks open the world map with a marker, and other items open Properties.
  Library items can be worn, attached, or rezzed by copying them to My Inventory first, and Library
  items and folders have an explicit Copy to My Inventory action.
- Current Outfit tab with take-off, replace-with-selected, gesture activate/deactivate, saved-outfit
  wear/add, and automatic refresh after every outfit change.
- Notecard reading accepts version 1 and version 2 headers, leading UTF-8 BOMs, missing trailing
  braces, larger embedded-item blocks, and damaged embedded-item records (the readable text is
  recovered, and saving is disabled when the embedded inventory cannot be preserved).
- Pannable and zoomable world map using the Second Life map tile service, with region labels,
  current-region inclusion, avatar dots, search, click-to-target, and teleport. The map fills a
  maximized window, loads exactly the regions intersecting the current viewport, and draws a label
  for every region name in view. Region metadata is cached for ten minutes and anonymous resident
  dots for sixty seconds, so panning and zooming keep known names and dots while only missing
  regions refresh. Anonymous green resident dots are requested for every visible region, including
  regions the account has never entered. Double-click either the world map or the compact local map
  to teleport to that point.
- Clickable toolbar region and position opens About Land with General, Covenant, Objects, Options,
  Media, Sound, Access, Experiences, and Environment tabs. The owner is an inline profile link, and
  the tabs expose the official viewer's parcel options: terrain, flight, build and script
  permissions for everyone or the group, object entry, safe/no-push, search listing, maturity,
  cross-parcel visibility, snapshot, landing point set/clear/teleport and routing. Media settings
  include type, home page, description, replacement texture, auto-scale, size, and loop. Sound
  settings include music URL, parcel-local gesture/object sounds, avatar sound audiences, voice, and
  MOAP restriction. The L$ balance refreshes when clicked, and the top-right parcel music controls
  play or stop the stream and change its volume; they are disabled when the parcel has no stream.
- Nearby people radar with profiles, IM, and a filter. A dedicated nearby-objects browser reads the
  full simulator snapshot and filters by distance, name, clickable, scripted, and sittable, with
  owner profiles and only the applicable touch/sit/take/pay actions. A separate attachments browser
  lists what nearby avatars are wearing and filters by just me, just others, one avatar, distance,
  or name.
- Movement uses a D-pad: turn left and turn right sit above forward, with strafe left, backward, and
  strafe right below. Directional controls hold while the pointer or Space/Enter is held and send a
  stop on release; jump, fly, run, stand, sit, local teleport, region/SLURL teleport, home, teleport
  offers and lures, and script teleport requests remain available. While the World tab is selected,
  W/S hold forward/backward, A/D turn left/right, and E jumps; the viewport takes keyboard focus
  when the tab opens, and text fields keep their normal typing behavior.
- Landmark items open the world map at their stored position with a landmark marker, and the
  inventory context menu can teleport to them. A stale landmark whose region no longer exists
  reports a clear failure instead of silently doing nothing.
- Region, parcel, position, SL time, sim statistics, economy, and script-control status.
- Money balance, payments to residents or objects with confirmation, uploads with cost
  confirmation, map, directory search, and the server mute list.
- Script dialogs, per-permission script consent, simulator alerts, URL requests, and unsolicited
  offers each have an accessible window with explicit accept, decline, mute, or ignore actions.
  Script text dialogs use the official viewer's azure surface with near-black text, wide reply
  buttons, and small Block and Ignore buttons.
- Unexpected disconnects show a **You have been disconnected** window. Keeping the chat open leaves
  the transcript readable with a reconnect banner; sending and in-world actions stay disabled until
  reconnecting.

## Dialog parity

The official Second Life viewer dialogs are the baseline for option coverage. A new or changed
dialog must include every option the corresponding official dialog offers; this viewer may add
clearer hierarchy, larger targets, better keyboard flow, and text alternatives on top. If an option
is blocked by the client library, extend LibFopSLop rather than dropping the option. About Land,
Group Info, inventory/item properties, and in-world object properties follow this rule.

## Accessibility

FopSLop Viewer treats UI Automation as a first-class output, not an afterthought.

- Every input, button, list, tab, and dialog action has an automation name and help text.
- New chat, instant messages, notifications, and system messages are written to UIA live regions
  (polite and assertive) and can also be self-voiced on Windows.
- Announcement categories, the "only when inactive" option, typing announcements, and self-voicing
  voice/rate/volume are configurable in Preferences.
- The transcript is one focusable selectable text surface. Drag across messages or press Ctrl+A,
  then Ctrl+C to copy; **Ctrl+Shift+C** copies the whole conversation. The transcript exposes its
  full text to UI Automation.
- **F8** focuses the message box, **Ctrl+F** opens transcript find, **Ctrl+Shift+F** opens directory
  search, **F1** opens the shortcut list, and **Ctrl+U** selects the next unread conversation.
- The chat context menu is reachable with Shift+F10 and includes a People in this chat submenu, so
  sender profiles and actions remain accessible without a mouse. Profile pictures are buttons.
- Font scaling (100%–200%) and a high-contrast mode are in Preferences.
- Dialog buttons that grant permissions start off; closing a permission dialog denies rather than
  grants. Destructive confirmations focus **No** by default.

See [docs/viewer-accessibility.md](../../docs/viewer-accessibility.md) for the full guide,
including a screen-reader walkthrough and known limitations.

## Requirements

- Windows 10 or later is the primary supported platform because self-voicing uses SAPI. The UI,
  live-region announcements, and the client itself are cross-platform Avalonia code.
- The .NET 11 SDK for building.
- A Second Life account and network access to the grid.

## Build and run

```powershell
dotnet build LibFopSLop.Avalonia/LibFopSLop.Avalonia.csproj
dotnet run --project LibFopSLop.Avalonia/LibFopSLop.Avalonia.csproj
```

Settings are stored in `%LOCALAPPDATA%\LibFopSLop\viewer\settings.json`. Remembered passwords are
protected with DPAPI for the current Windows user. Optional chat logs are written under
`%LOCALAPPDATA%\LibFopSLop\viewer\<account>\logs` unless another folder is chosen.

An alternate Second Life viewer source tree under `D:\libs` may be used as read-only reference for
UI and protocol behaviour; see [docs/secondlife-reference.md](../docs/secondlife-reference.md).

## Live test harness

`tools/gui-live-smoke.ps1` reads the same DPAPI-protected smoke accounts as the library live tests
(`%LOCALAPPDATA%\LibFopSLop\smoke-test.json`), launches the Debug viewer with a developer-only
digest auto-login hook, and drives the real UI through Windows UI Automation. It verifies:

1. Real grid login and the connected main window (including the region summary).
2. Movement pad controls, inventory tree with (No Copy)/(No Transfer)/(No Modify) tags and Copy
   UUID, the item properties form, nearby-objects and attachments browsers, self-profile editor,
   world map, and Preferences.
3. Outgoing nearby chat typed through the real composer, received by the second account.
4. Copy transcript, selecting and copying the whole chat surface, and the on-demand transcript find
   box, including Escape restoring the transcript.
5. Incoming nearby chat and a direct IM from the second account, including selecting the unread
   conversation from the left chat list.
6. The chat-wide sender context menu and mention URI copying, plus the People and world window.

```powershell
./tools/gui-live-smoke.ps1
```

Focused checks are available for features that need a fixture or repeated setup:
`-OnlyScriptDialog` (a temporary scripted object sends a dialog and text box), `-OnlyInventoryCreate`,
`-OnlyPickTeleport`, `-OnlyGroupLeave`, `-OnlyGroupInfo`, `-OnlyGroupModeration`, `-OnlyGroupNotice`,
`-OnlyAboutLand`, `-OnlyMap`, `-OnlyLibraryActions`, `-OnlyLandmarkTeleport`, `-OnlyStaleLandmark`,
`-OnlyProfileLeave`, `-OnlyProfileImage`, and `-OnlyDisconnect`. `-OnlyMap` maximizes the map,
checks that the drawable surface grows, and verifies labels and resident dots at two zoom levels.
`-OnlyStaleLandmark` expects the Derpyland Square landmark in the primary smoke account's Landmarks
folder. The script-dialog and group-notice fixtures live in `LibFopSLop.LiveTests`
(`gui-script-fixture` and `gui-group-notice-fixture`); they create their own objects or notices and
clean up after the check where possible. The library live tests also expose `script-dialogs`,
`script-permissions`, `group-notice-detail`, `cleanup-gui-fixtures`, and `notecard-recovery` for
direct protocol checks. `gui-peer-walk` logs the second smoke account in at a requested start
location, plays the built-in hello gesture, and then walks it back and forth for animation
observation; an optional `--target` UUID also logs that resident's observed positions:

```powershell
dotnet run --project LibFopSLop.LiveTests -- --feature gui-peer-walk --location 'Sandbox%20Island/172/150/26'
```

It prints status lines and saves screenshots to `%TEMP%\fopslop-live-*.png`. Credentials and the
digest are never printed. The Debug-only auto-login hook is compiled out of Release builds; it is
driven by `LIBFOPSLOP_VIEWER_TEST_USER`, `LIBFOPSLOP_VIEWER_TEST_DIGEST`, and
`LIBFOPSLOP_VIEWER_TEST_START`, which the script sets only on the child process.

If the incoming-checks fail, make sure the first account has not muted the second account: open
**View → Mute list** in the viewer and unmute it. Server mutes suppress both nearby chat and IMs by
design.

## Renderer diagnostics

The viewer has an optional diagnostics server for renderer feedback. It is off by default; normal
clients and bots never open a socket or keep event history. Set any of these environment variables
before starting the viewer:

- `LIBFOPSLOP_DIAGNOSTICS=1` enables it on the default loopback port, or set it to a port number.
- `LIBFOPSLOP_DIAGNOSTICS_PORT=46290` selects another port and also enables it.
- `LIBFOPSLOP_DIAGNOSTICS_TOKEN=...` requires `?token=...`, `X-Diagnostics-Token`, or a bearer token.
- `LIBFOPSLOP_DIAGNOSTICS_LOG=...` appends JSON events to a file and also enables it.

The server binds only to `127.0.0.1`. Endpoints are `/status`, `/world`, `/events` (or `/logs`,
optionally `?after=<sequence>`), `/screenshot` (PNG), `/texture?id=<uuid>` (PNG for a loaded scene
texture), `/object?id=<uuid>` or `/object?localId=<n>` (one object's full observed wire state plus its
scene state: decoded path/profile volume parameters, a `shapeIsDefault` flag, the sculpt extra
parameter with topology/mirror/invert, flags, click action, attachment/owner ids, transform, decoded
TextureEntry faces, and whether the renderer has geometry/skin, including the rigged mesh skin's joint
names and alternate-inverse-bind state — use it instead of joining `/world` with `/input textureEntry`),
`/sculptmap?localId=<n>` (PNG of the decoded RGB position map one sculpted prim's surface is generated
from, which separates "wrong map sampling" from "wrong texture mapping"), `/overrides?id=`/`?localId=`
(the worn-mesh joint position overrides, scale locks and attachment-point position overrides currently
applied to an avatar — a wrong override deforms the skinned body against rigid prim attachments),
`/pose?id=<uuid>` or `/pose?localId=<n>` (the blended animation sample most recently posed for an
avatar: every animated joint with its rotation/position, plus a `tail` list that shows whether
`mTail1`–`mTail6` carry animation; an unknown joint name here is scrubbed to `mPelvis` during skinning),
`/hudpick?x=<pixels>&y=<pixels>` (every HUD triangle under a viewport
point with its face, surface coordinate ST, texture coordinate UV, and front/back facing), `/hudmesh`
(the built HUD mesh grouped by object and material slot, with HUD-space bounds and batches),
`/pick?x=<pixels>&y=<pixels>` (the nearest world or HUD hit at a viewport point without changing
selection: object id, region-space hit position, ray distance, face/ST/UV, the observed object's
local id/flags/name values, and each candidate mesh's own pick — static, avatar surface and hull,
remote avatar, flexible — so an agent can see which mesh won and why a click missed; `x`/`y` are
viewport DIPs, whose size `/status.renderer.bounds` reports while `/screenshot` is in physical
pixels), `/lights` (the scripted point/spot lights and reflection probes submitted for the scene, with
region-space positions, camera distances, cone/focus/falloff parameters and the spot/point shadow
capture state — use it to explain lighting and shadow-pass cost),
`/environment` (the region's ExtEnvironment document as parsed by the client: day length/offset, every
day-cycle track keyframe, the inline sky frame settings — sun rotation, sunlight color, haze and
cloud parameters — and the resolved `current` sun direction/colors/daylight plus the evaluated
`atmosphericHorizonColor`/`atmosphericSunHorizonColor`/`atmosphericZenithColor`; `?position=0..1` resolves
an arbitrary day-cycle time for A/B captures), `/config`, `/health`, and `POST /input`. `/events` also carries
`Trace` warnings and errors under the `trace` category — shader-compile fallbacks, renderer warnings and GL
problems reach an agent without a debugger or stderr capture; the listener deduplicates and rate-limits them,
and the `traceProbe` input action emits one synthetic warning as an end-to-end self-test. A world right-click
also records a `context-menu` event with the target object (or null), the focus point and the built menu items
with their enabled state, so object/ground/sky menus can be verified without UI Automation. Synthetic input actions are `selectWorld`,
`selectChat`, `press`, `move`, `release`, `wheel`, `orbit`, `zoom`, `resetCamera`, `focusCamera`
(takes region-space `x`/`y`/`z` and re-centres the orbit camera there, which frames a peer avatar
without driving the UI), `teleport`, `turn`,
`walk`, `stopWalking`, `stand`, `pickAvatar`, `pointShadows`, `directionalShadows`, `terrainDebug`,
`bloom`, `attachmentBones`, `physicsTest`, `touchHud`, `touchObject`, `environmentPosition` (forces a
day-cycle position 0..1 for sky/lighting captures; omit or send null to resume the region clock),
`objectFlags`, `textureEntry`,
`traceProbe` (emits a Trace warning with an optional `message` so the `/events` trace capture can be
self-tested), `atmosphereOverrides` (forces the rainbow/halo optics with `moisture`, `ice` and
`droplet`, each null to resume the frame's authored values; `/environment` reflects the override),
`sunTextureOverride` (forces the `sun_id` texture via `id`, null to resume; the frames usually leave
it null, so this A/Bs the authored sun disc),
`resetPerformance` (starts a fresh frame-timing/stage-average measurement window),
`avatarDebug`, and `water`; the toggle actions
take `{"enabled":false}` for A/B captures. `/world` also reports each avatar's driven physics morph
weights.
`touchHud` touches the front-facing HUD surface under `x`/`y` with the same face and
llDetectedTouchST/UV values a real click sends. Diagnostics callers can vary the convention with
`stFlipU`, `stFlipV`, `uvFlipU`, `uvFlipV`, explicit `stU`/`stV`/`uvU`/`uvV`, a `face` filter,
`surfaceFace` to send a face other than the picked one, `includeBackFaces` to pick a culled surface,
or `menuTouch` to send the viewer's uninitialized pick instead of a surface. `touchObject` takes the
same surface fields but targets one object directly by `id` (UUID) or `localId`, without a viewport
pick; it reaches scripted prims that a worn HUD keeps stacked off-screen before its own layout script
runs. `unknownSurface` sends the same empty SurfaceInfo as the viewer's menu touch. `objectFlags` reports
the observed ObjectUpdate flags (including `HandlesTouch`), click action, attachment item id and
name-value pairs for an object id. `textureEntry` decodes an observed object's raw legacy
TextureEntry (`objectId`, optional `faces`) and returns every face's texture, colour, scale, offset,
rotation, bump/shiny/fullbright, glow and material id, so texture transforms can be checked against
the rendered result. `avatarDebug` rebuilds the avatar overlays with diagnostic filters for A/B
captures (`hideClassic`, `hideWorn`, `hidePoint`, `hideLocalId`, `hideTexture=<uuid>`, `hideWhiteCards`,
`soloLocalId` to build only one worn object, `ignorePosePositions` to drop .anm position curves,
`showPoint`, `flipWornV`, `resetWornTransform`,
`doubleSidedMode` 1–5, `sculptDetail` 1–4, `uvChecker`); all
filters default off and are not persisted. `uvChecker` replaces every base texture with a repeating
nearest-filtered UV checkerboard (red U=0 band, green V=0 band) while keeping each material's
texture-entry transform, so a screenshot shows exactly which texture-space region a surface samples;
it is the fastest visual check for a transposed or mis-scaled UV mapping.
`press` and `move` accept a `modifiers` string, for example `"Alt, Control"`, to exercise picked-point
camera controls. Camera status includes the rendered `eye`, `focus`, `focusDistance`, and
`followingAvatar` state; `distance` retains the avatar-follow zoom setting.
`pickAvatar` tests
the animated avatar layer alone, which is useful when an attachment or transparent object intercepts
a normal click. Screenshots are raw framebuffer captures at the viewport's device resolution.

```powershell
$env:LIBFOPSLOP_DIAGNOSTICS = '1'
curl.exe 'http://127.0.0.1:46290/status'
curl.exe -X POST 'http://127.0.0.1:46290/input' -H 'Content-Type: application/json' -d '{"action":"selectWorld"}'
curl.exe -o view.png 'http://127.0.0.1:46290/screenshot'
```

The `/world` summary includes each avatar's face textures, material faces, vertex geometry hash, and
the avatar geometry version, plus nearby objects' face materials and texture-loaded state, so animation
and missing-texture checks can be done without comparing pixels. The
`/status` movement block includes the held controls and AgentUpdate send/teleport-suppression
counters, which help separate local input state from simulator movement. Its `animations` block
counts received and filtered avatar-animation broadcasts. When a token is configured, append
`?token=...` to every request. The diagnostics log never contains account credentials.

## Asset caching

Asset downloads persist across restarts in `%LOCALAPPDATA%\LibFopSLop\assets\v1` on Windows, with a default 2 GiB least-recently-used budget. Textures (including avatar bakes), meshes, GLTF materials, animations and sounds use the library cache before downloading. A second-tier `decoded-textures-v1` cache stores decoded RGBA, the mip chain and the BC1/BC3 payload, keyed by texture id and decode dimension, so warm starts skip the JPEG2000 decode, mip generation and recompression; it trims to 512 MiB least-recently-used and still reads version-1 RGBA-only entries. After a compressed GPU upload the scene drops its own RGBA and mip copy, keeping the BC levels for re-upload after eviction (terrain PBR swatches and non-S3TC hosts keep their pixels). Full and compressed object updates also persist per region in `viewer/object-cache/v1` as gzipped JSON keyed by local id and CRC; RegionHandshakeReply advertises the cache only when rows exist, and matching `ObjectUpdateCached` probes restore objects without a simulator request. In-memory and GPU budgets bound live use. Corrupt entries are fetched again and disk-cache failures appear in diagnostics under `asset-cache`; `/status.objectCache` reports hits, misses and probed rows.

Grid HTTP uses a bounded connection pool (32 per server, HTTP/2 preferred with an HTTP/1.1 fallback) and 10-minute pooled connections; the texture-CDN fallback and map tiles use smaller pools. Texture and mesh downloads start at 12 and 16 requests and adapt between 4–16 and 4–24 with a latency/failure-driven window. Preferences > World sets the total simulator bandwidth (500–10000 Kbps, default 3000), which scales the viewer's default Resend/Land/Wind/Cloud/Task/Texture/Asset shares at login.

## Deliberate limits

- The optional desktop OpenGL World tab renders nearby terrain, water, sky, prims, flexible prims,
  scripted particle systems, skinned avatar meshes, classic mesh and sculpt geometry, and GLTF
  mesh primitives with node transforms and animation. Terrain is assembled from decoded LayerData patches for the
  current and adjacent announced regions, using the viewer's 8+2-bit patch-ID field order, the single
  `2/patchSize` IDCT normalization, LLBitPack's low-byte-first ordering for DCT coefficient magnitudes
  wider than a byte, a neutral surface colour, the default 12 m detail-texture scale,
  render-stride normals, and the viewer's four-slot height composition with low-frequency value noise
  and two turbulence octaves blending the four legacy detail layers. The four handshake detail
  textures are fetched as region assets, survive scene-generation changes, and are retried until
  cached. Neighbour patch coordinates are offset into the current scene space from the region handles'
  global metre values, so adjacent terrain stitches at the border. Legacy prim profiles follow
  `LLProfile::genNGon` (√2/2 square corners, canonical triangle orientation, and the half-circle sphere
  profile). Sculpted
  prims are generated from their prim path and profile with the viewer's sculpt topology,
  invert/mirror handling and sculpt-derived mesh resolution, continuous path/profile texture
  coordinates, and smooth normals. Prim, sculpt and worn-sculpt LOD use `LLVOVolume::calcLOD`'s
  exact dynamic-LOD selection (near distance ramp inside `sLODFactor * 2`, PI/3 factor,
  `getDetailFromTan` thresholds 0.03/0.06/0.24/3.0, detail scales 1/1.5/2.5/4 → 6/8/16/32
  sides) with the user's volume-detail bias scaling the tangent, so facial prims built at a
  normal distance do not bulge past the skinned head and distant prims drop segments the
  official viewer also drops; the avatar fragment cache includes a coarse camera-distance LOD
  band so crossing a band refreshes cached fragments. The flexible path curve type (0x80) is generated as
  `LLDynamicPath`'s initial open line, so flexi skirt panels and ponytail strands are not revolved
  into circular sweeps. Prim side faces use `LLVolumeFace::createSide`'s per-face
  shared normals (with the doubled quad-diagonal contribution and seam wrapping), flat profiles
  keep one hard-edged face per profile side, material slots follow the viewer's face order, cap
  UVs come from the profile points with the bottom cap mirroring v, and profile cuts take
  s = 0/1 across the cut and the path's texture T as v. Texture-entry rotation uses the
  viewer's 0x8000 full-turn packing, so authored rotations are not halved, and legacy texture
  transforms scale/rotate about the texture centre in the viewer's clockwise direction while
  glTF KHR transforms keep their origin pivot. Prim texture animations decode from the 16-byte
  `TextureAnim` block and run the viewer's loop, reverse, ping-pong, smooth, rotate and scale
  modes on the selected face each frame. Sculpt normals average
  sphere poles and wrap their sphere/torus/cylinder seams; degenerate cap and cut quads are
  skipped. Classic mesh assets are decoded from the compressed LLSD LOD blocks,
  including the deprecated binary header form, and the prim sculpt type's mirror/invert flag bits are
  applied to positions, normals, and winding. Classic mesh LOD is selected from an estimated projected
  object size. Avatar geometry comes from the viewer's LGPL-licensed skeleton and body definitions; visual
  parameters decode in the viewer's wire order (ascending parameter id across the transmitted groups 0
  and 3), and for the self avatar the parameters saved in the worn wearables override the appearance
  message before the driver pass, matching `LLWearable::writeToAvatar`. Driver curves, morph targets, and
  skeletal distortions are applied, head/upper/lower/eyes/
  hair/skirt faces use the appearance service's baked images when the region supplies them, and the
  stand animation plus simulator-signaled animations are sampled at 20 Hz, blended by joint weight
  and priority with the viewer's cubic ease-in/ease-out curves. Walk and run are
  selected locally from observed avatar speed, because simulators do not broadcast other residents'
  locomotion animations. The self avatar's wearable layers are also composed client-side from the
  Current Outfit Folder: `SecondLifeWearableCompositor` applies the `avatar_lad.xml` layer sets
  (global and parameter colors, alpha parameters, static color and mask TGA layers, visibility masks,
  and the `IMG_INVISIBLE` sentinel), publishes head/upper/lower/eyes/hair/skirt composites at up to
  512 pixels, and routes them to the self avatar's baked faces without touching peers. The viewer's
  `LLPhysicsMotion` spring/damper model runs for self and peer avatars at 20 Hz, driving parameters
  1200–1207 including the soft-skirt morph; the diagnostics `physicsTest` input can force maximum
  effect for A/B captures. The Current Outfit Folder's object links are worn as attachments during
  outfit initialization with `RezMultipleAttachmentsFromInv`, as `LLAppearanceMgr` does, so
  attachment-only items (hair, flexi skirts, shoes) exist in the region instead of only being
  composited as wearables. Worn attachments follow their viewer attachment-point joint and the
  animated skeleton; the diagnostics `attachmentBones` input toggles that pose following for A/B
  captures. HUD attachment points fall back to the avatar root. Rigid child prims of a worn
  linkset follow the same composed transforms, and rigged children use the owning avatar's skin
  palette; the static mesh skips the whole worn subtree. Linkset transforms are rigid: each prim
  contributes its own scale and never inherits the root prim's scale, so a tiny hair anchor prim
  cannot collapse the strands linked below it. Bakes-on-Mesh `IMG_USE_BAKED_*`
  sentinels resolve to the owning avatar's baked or client-composed face, matching
  `LLViewerObject::getBakedTextureForMagicId`, and the sentinel placeholders are never
  downloaded. Avatar overlay batches resolve loaded texture alpha, so masks present in the
  server-baked body textures blend like static materials instead of rendering as opaque faces.
  Static GLTF materials load UUID-based base-color, normal, metallic-roughness, emissive, and occlusion
  textures, including texture transforms, occlusion strength, alpha mode, double-sided state, and
  independent UV0–UV3 selection per texture channel. GLTF `COLOR_0` values are decoded as linear
  vertex colors, including normalized integer encodings. Derivative-based tangent-space normal mapping is
  enabled where standard derivatives are available, with a visual fallback on older GLES profiles.
  GLTF triangle strips and fans render as triangle lists; meshes without normals use flat face normals,
  and primitives without a material use the GLTF default. Point and line primitives are not rendered.
  Direct lighting uses a lightweight Cook–Torrance/GGX approximation with a directional light, a
  procedural sky/ground environment term, and up to eight scripted local point lights with the viewer's
  legacy distance attenuation. Lighting is evaluated in linear space: base, emissive, and environment
  textures are decoded from sRGB, and the final color is encoded back to sRGB. A world-space procedural
  sky adds a sun disc, glow, and FBM clouds; when the EEP sky frame carries a `cloud_id` the sky pass
  samples that authored tiling cloud map instead (white-cloud smoothstep, procedural noise as the
  fallback). The official cloudsF.glsl density model and its parsed parameters were evaluated but turn
  into a uniform speckle sheet under our planar cloud projection (it needs the official dome UVs), so the
  authored-map look is kept; distance fog blends geometry into the same atmosphere.
  Water uses animated multi-directional ripples (or the region water track's authored `normal_map` when
  the grid supplies one), Fresnel-weighted environment reflection, and a sun
  glint. Particle sources emulate drops, explosions, angle/cone emission, bursts,
  wind, gravity, source-following, target interpolation, bounce, colour/scale/glow interpolation and the
  common blend functions; ordinary particles are camera-facing billboards, beams stretch from source to
  target, and follow-velocity/ribbon particles orient along their motion. Particles sample the region
  wind at their own positions; only emissive particles are fullbright, while ordinary particles use
  camera-facing lighting normals. Particle alpha and UV state are independent of previously drawn
  materials. Wind for neighbouring-region particles still uses the agent region's lattice. Scripted reflection probes
  contribute their ambiance with clip-distance falloff for the four nearest probes; the two nearest
  probes' captured 128×128 cubemaps are blended by influence, and dynamic probes recapture periodically.
  Directional sunlight uses two 1024² shadow cascades packed into one 2048×1024 depth atlas with a
  9-tap PCF filter; the two nearest spot/projector lights use 512² shadow faces in the bottom half of
  a shared 1024² shadow atlas, and the nearest point light uses six 256² cube faces in its top half.
  The nearest mirror-flagged reflection probe renders a 512² planar reflection and applies it to
  surfaces inside its volume. Spot and point shadows recapture on a moving-scene cadence, but a stationary
  point light over a static scene with no animated caster in range keeps its captured cube (`/lights`
  reports the cache guards and capture counter). Scene textures use mipmaps when they are uploaded, and the frame is
  rendered through an offscreen target, a half-resolution bright-pass/blur bloom pass, and an FXAA
  post-process before presentation. The diagnostics `bloom` input toggles bloom for A/B captures.
  Static GLTF bind-pose skinning applies joints, inverse bind matrices and vertex weights; avatar
  bodies are skinned to the imported viewer skeleton, and worn attachments are rebuilt in the
  animated avatar overlay at their attachment-point joint. Classic mesh assets with a skin block use
  their `joint_names`, inverse bind matrices, alternate bind translations, pelvis offset, bind-shape
  matrix and four-influence vertex weights to follow the animated skeleton in avatar space; like the
  viewer, the attachment model matrix is ignored for those rigged meshes, bind-shape normals use the
  inverse-transpose, and the palette is capped at 110 joints. A GLTF attachment's own internal skin
  still renders in its authored bind pose. `LightImage`
  objects render as textured
  spot cones using their fov/focus/ambiance parameters and projector matrix. Box-shaped probes use
  oriented box volumes. PBR terrain renders when the region's detail assets are GLTF materials:
  the `ModifyRegion` overrides are applied, the four swatches are blended with the viewer's ramp
  threshold, triplanar mapping and `RenderTerrainPBRScale`, and each channel is packed into a 2x2
  atlas with per-cell mips to stay within the sampler budget. Atlas coordinates are inset on legacy
  GLSL paths too, reducing swatch bleed; those paths still rely on implicit mip selection. The
  viewer's paint map is a local height/noise bake and isn't transmitted by the region, so custom
  per-viewer painted weights aren't available to this renderer. Neighbouring-region terrain uses
  the current region's detail layers. Flexible
  prims run the viewer's per-section `LLFlexibleObject` simulation driven by the region wind
  layer, GLTF assets play their first animation, and rigged attachments' joint overrides are
  arbitrated avatar-wide as `LLJoint::findActiveOverride` does. Multiple simultaneous mirror probes
  are not captured concurrently, matching the viewer's single nearest-hero path; complete
  transparency/material parity remains unsupported. GLTF `KHR_materials_unlit` materials bypass
  lighting and fog while preserving their base color and emissive contribution.
  The camera follows the avatar with frame-rate-independent offset smoothing and presentation-paced
  updates, rather than a 30 Hz render timer. Alt+left-drag focuses the clicked surface and combines
  horizontal orbit with vertical dolly (the official `0.99^dy` curve, so dragging down zooms in);
  Ctrl+left-drag also focuses the picked world point and orbits around it, Ctrl+Alt+left-drag orbits
  that point, and Ctrl+Alt+Shift or Ctrl+Shift with the left button pans. Modified camera drags wait
  for the official 4-pixel slop before moving, so a click that only focuses does not nudge the view.
  The wheel zooms by the official `2^0.25` distance step per notch. The right button selects the
  clicked object (or ground) and opens the object/ground context menu; middle-drag pan is a
  non-official convenience. Escape or resuming movement returns to avatar following, and a plain
  left drag that starts on the self avatar enters mouse steering (follow plus orbit). Plain left-click
  still selects objects. Right-clicking selects the whole linkset family and draws an official-style
  selection silhouette: `WorldSelectionGeometry` extracts the family's triangles from the built static
  and dynamic meshes, and a two-shell, depth-tested, depth-write-off alpha pass outlines it (yellow for
  a normal selection, dim cyan for the transient right-click context selection; avatars and skinned
  attachments use a bounds box). The right-click menu is built by `WorldObjectContextMenu` from the
  object's flags and click action: Touch (with the picked face/ST/UV), Sit here, Stand up when seated
  on the selection, Pay for objects that take money, Properties, Profile for avatars, and Zoom In;
  ground and sky offer Sit here and Zoom In. Region environment lighting comes from the EEP day cycle:
  the viewer reads ExtEnvironment, resolves the active sky frame (sun rotation/direction, sunlight
  color, legacy haze colors, water fog color) with the official time formula, and feeds the main lighting, sky and
  directional-shadow passes; the direct light switches to a dim moonlight fill when the sun is down
  (`LLSettingsSky::getLightDirection`/`calculateLightSettings`), directional shadows stay sun-only,
  and the haze colors become the sky gradient dimmed toward a moonlit floor at night. The sky also evaluates the
  EEP atmospheric haze color for the active frame (`skyF.glsl`'s transmittance, sun-elevation attenuation and
  azimuthal glow) and blends it into the horizon near the sun, so the glow follows the sun's position while the
  base gradient keeps the authored palette. The sky frame's
  authored `cloud_id` texture is loaded through the normal texture cache and sampled as the cloud layer
  (falls back to procedural clouds until it uploads or when the frame has none), and a resident `moon_id`
  texture replaces the procedural moon disc with the authored surface; an authored `sun_id` disc is
  sampled the same way, with the procedural sun as the fallback. The frame's `moisture_level` and
  `ice_level` drive the EEP atmospheric optics: a rainbow centred on the antisolar point samples
  `rainbow_id` with the frame's `droplet_radius`, and a 22° halo around the active light samples
  `halo_id`; both are occluded by clouds and zeroed when neither sun nor moon is up. Sky/water frames
  that reference external settings assets are fetched through the `ViewerAsset` capability, and a
  region with no inline day cycle loads the viewer's default day-cycle asset. Below the region
  water plane the fog switches to the water track's color/density and the sky is drawn as a flat
  water tint, so the scene reads as underwater. The World tab's
  **Environment time** selector follows the estate clock by default and can fix the time to Sunrise, Day,
  Sunset or Night for visibility or screenshots; the choice is persisted and the `environmentPosition`
  diagnostics action still overrides it temporarily. Scene-version checks avoid unchanged
  snapshot copies, mesh upload packing runs on workers, and animated body skinning is bounded to one
  background batch instead of blocking camera input on the UI thread.
  The local avatar is dead-reckoned between simulator updates the way `LLViewerObject::interpolateLinearMotion`
  does: full and terse self updates now carry velocity, acceleration and time dilation, the position is
  integrated every rendered frame (phased out between 2 s and 3 s only while the circuit is silent, and
  clamped above the ground), and then eased with the viewer's 0.06 s drawable damping. The camera follows
  that presented position, and the self body and its attachments are moved on the GPU each frame by a
  rigid model transform, so they track the camera without re-skinning.
  `/status` reports `renderer.frameTiming` (frame-interval p50/p95/p99/max and hitches over the last 600
  frames) plus `renderer.stages` CPU milliseconds per render stage. `renderer.stagesAverage` is the mean CPU
  stage cost since the last `resetPerformance` input action (which also clears the frame-timing window and
  the GPU stage smoothing), giving agents a reproducible measurement window: reset, run the scenario, then
  read `/status`. Set `LIBFOPSLOP_GPU_TIMING=1` (or pass
  `-GpuTiming` to `tools/benchmark-world-fixture.ps1`) to add `renderer.gpuStages` from
  `EXT_disjoint_timer_query`, with `renderer.gpuTiming` reporting extension/API availability and query counts.
  Timer queries are opt-in because some drivers serialize them. The World tab's **Perf** toggle opens an overlay
  with frame p50/p95, CPU and GPU stage costs, draw counts, resident textures and GC counts (`renderer.performanceText`
  in `/status`; the `performanceOverlay` input action toggles it). Preferences > World can pick Low/Balanced/High
  automatically from the reported `GL_RENDERER` (opt-in; software and Intel HD/UHD parts get Low, other integrated
  GPUs Balanced, NVIDIA/AMD discrete parts High), and exposes a 0.5×–2× volume-detail bias (the viewer's
  `RenderVolumeLODFactor`) that changes prim tessellation without moving the draw distance. `renderer.loadTimeline`
  records region-entry milestones (first terrain, objects, 90% of the settled object count, texture decode, texture
  upload) and live pending/decoded/uploaded counts. The viewer sends the effective world draw distance in the
  first `AgentUpdate` and updates it when the setting changes, so the simulator can prioritize that range
  instead of using the library's 256 m default. During region streaming, the viewer coalesces object updates
  by ID and applies attachments and objects within the camera's draw distance ahead of distant scenery, while
  reserving time for the distant backlog. This lets nearby meshes and textures start loading sooner without
  increasing the UI dispatch budget. World textures decode at the JPEG2000 discard level matching the 1024 px (512 px on Low) cap,
  are BC1/BC3-compressed on the decode workers, and upload with `glCompressedTexImage2D` when the context
  exposes S3TC; otherwise the renderer uses RGBA.
  `renderer.textureCache.compressedTexturesSupported` reports the capability and
  `compressedTextures`/`compressedTextureBytes` the resident compressed set. GPU world textures use a fixed
  per-tier byte budget (512 MiB Low, 1 GiB Medium, 2 GiB High/Ultra), not a texture count ceiling. The
  renderer evicts unreferenced entries first, then reduces upload resolution for both BC and RGBA if
  the referenced set needs more room. Resident textures remain drawable while replacements upload.
  Watch `activeTexturesResident` versus `activeTextures`, `gpuTextureEvictions`,
  `gpuTextureResolutionReductions`, `deferredUploads` and `gpuTextureUploadFailures` in `/status`.
  Static geometry is split into
  32 m region cells with per-cell VAO/VBO/IBO buffers; a static object edit re-tessellates and re-uploads only
  its cell while the rest keep drawing (`renderer.meshBuilds.activeStaticCells`/`staticCellsReused`).
  Setting `LIBFOPSLOP_WORLD_FIXTURE_DENSITY=N` with the fixture fills all 256 terrain patches and
  adds an N×N grid of textured linked prim pairs for frame-pacing measurements. `tools/benchmark-live.ps1`
  runs the same metrics against a live login through the smoke auto-login; pass `-ColdObjectCache` for a
  disposable empty object cache or `-GpuTiming` for GPU stage timers.
  Unsupported OpenGL hosts show a **3D unavailable** message; Android, iOS, and WebAssembly hosts are not
  validated. Profile pictures, group insignias, pick snapshots, and map tiles are decoded and shown. Sound
  assets can be previewed
  locally and played in world, and animations can be played or stopped. Some regions do not grant
  ViewerAsset, so textures fall back to the public Second Life asset CDN by UUID, and personal/Library
  assets fall back to the authorized inventory transfer path where the grid allows it.
- For an offline visual check, start the viewer with `LIBFOPSLOP_WORLD_FIXTURE=1` and open the
  World tab. The fixture draws terrain, water, the sky gradient, linked prims, a local light, a
  radial particle burst and a screen-space HUD panel with a child prim (both using a HUD-only
  checker texture) plus red/green face-coloured indicator spheres without signing in;
  `renderer-todo.md` records the interactive validation
  results. `LIBFOPSLOP_WORLD_FIXTURE_MOVING=1` adds a transform-updated green prim for the per-object
  `uModel` path, and `LIBFOPSLOP_WORLD_FIXTURE_EDIT=1` retints a static prim every five seconds so
  stationary-camera rebuilds exercise the per-cell static geometry cache (see
  `renderer.meshBuilds.staticCellCacheHits/Misses/Cells` in `/status`).
- No voice. Some region assets and visual effects remain unsupported as listed above.
- No MFA or terms-acceptance flow. Those logins are reported with an explanation.
- Uploads accept caller-encoded assets only: JPEG2000 for textures and snapshots, Ogg Vorbis for
  sounds, and Second Life `.anim` for animations. The viewer does not convert images or capture
  snapshots.
- Chat history before the viewer connects is not available; the library and grid do not replay it.
  Offline IMs delivered by the grid are shown.
- Group administration is limited to everyday membership actions, member lists, notices, and chat.
  Full role and land-administration editing is not exposed.
- The maps are visual companions; every map action is also available from the region list, nearby
  list, summaries, and coordinate fields.
- Passive URLs and objects are never opened without explicit confirmation.
