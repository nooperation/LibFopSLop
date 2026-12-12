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
texture), `/material?id=<uuid>` (the raw GLTF JSON of a PBR material asset, showing authored texture UUIDs,
factors and extensions — use it to tell a parser bug from authored content when a live PBR face looks wrong),
`/textures?limit=N&sort=bytes|demand|size|id&preview=1&resident=1&bucket=N` (texture residency
inspector: every scene-cache texture joined with its current demand bucket, GPU residency/uploaded dimension,
preview flag and byte counts, plus totals and a demand-bucket histogram; use `?preview=1` to find soft progressive
previews awaiting refinement and `?sort=demand` to see what the loader considers on-screen; buckets for textures
whose geometry was actually submitted last second come from the drawn projected size, and
`/status.loadTimeline.textureDemandDrawn` counts them),
`/avatars?limit=N&worn=1&complexity=1` (avatar render-state inspector: every scene avatar's tier — `self`/`full`/`impostor`/`proxy`/`none`,
nearest first — with full-overlay batches/indices, impostor bake count and age, proxy vertices, worn-object count,
name, position and camera distance; `worn=1` adds each avatar's worn objects with their composed face texture slots,
which is how a Bakes-on-Mesh sentinel or a PBR material face is traced to its attachment; `complexity=1` adds an
ARC-style estimated render cost per avatar — total, body-part share, drawn triangles, scaled surface area and the
per-attachment costs sorted highest first, following `LLVOVolume::getRenderCost`'s multipliers/additive costs and
texture formula on our decoded geometry, plus `attachmentSurfaceArea`, the official
`recursiveGetScaledSurfaceArea` estimate the `RenderAutoMuteSurfaceAreaLimit` rule compares (sculpt volumes
use the generated map mesh's measured area, other prims and meshes the official unit volume × largest axis);
use it to find which
outfit or attachment makes an avatar heavy, and as
the basis for a jelly-doll limit; each row also carries `hidden`, which is true when the resident is blocked
through the grid mute list and therefore not drawn, `renderMode`, the saved per-resident visual-mute
setting, `hoverHeight` (the rendered AppearanceHover offset in metres), and `renderRoot`/`frameRoot`, the
presented and last-published render-space avatar roots — comparing them with the simulator `position` shows
exactly what hover, dead reckoning and the self presentation moved), `/scriptprompts` (the script dialogs and script-permission prompts currently waiting for an
answer, with request id, object, visible buttons or requested permission flags, channel and expiry; the
`scriptDialog`/`scriptPermission` input actions answer them, so an agent can drive `llDialog` and
`llRequestPermissions` content without clicking a modal window), `/offers` (friendship, inventory and teleport
offers waiting for an answer: friendship sender/transaction/message/offline, inventory transaction/sender/
source/asset/item, and teleport transaction/sender/region/position/maturity flags; the `friendRespond`,
`inventoryRespond` and `teleportRespond` actions answer them, `friendOffer`/`teleportOffer` send them, and
`friendRemove` ends an existing friendship without the UI confirmation), `/inventory` (one inventory folder's
folders, items and links with their UUIDs, asset/inventory types, descriptions, flags and asset ids; the root
is the default, `?folder=<uuid>&limit=<n>` pages any folder and `?tree=1` adds every skeleton folder, so an
agent can find the item ids the inventory actions need), `/object?id=<uuid>` or `/object?localId=<n>` (one object's full observed wire state plus its
scene state: decoded path/profile volume parameters, a `shapeIsDefault` flag, the sculpt extra
parameter with topology/mirror/invert, flags, click action, attachment/owner ids, transform, decoded
TextureEntry faces, the parsed glTF material override faces, and whether the renderer has geometry/skin — with
the composed `faceMaterials` texture slots and factors — including the rigged mesh skin's joint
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
`/batches?limit=N&sort=triangles|index|smallest` (the built world draw batches — static cells, self/remote avatar
overlays and flexible prims — with material identity, triangle/index counts, bounds and object ids, plus totals for
batch count, distinct and shared materials, tiny batches and batches without an object id, broken down per kind;
`smallest` lists the tiny batches first. Use it to explain draw-call counts and find merge candidates),
`/cells` (the active static mesh's per-cell storage: vertex/index/batch counts, packed-GPU vertex bytes,
4-byte pick tags, pick-object counts, legacy vertex arrays for the terrain base, and camera-tolerance
reuse state, with totals — the quickest audit of the packed-cell memory floor and cache reuse),
`/pick?x=<pixels>&y=<pixels>` (the nearest world or HUD hit at a viewport point without changing
selection: object id, region-space hit position, ray distance, face/ST/UV, the observed object's
local id/flags/name values, and each candidate mesh's own pick — static, avatar surface and hull,
remote avatar, flexible — so an agent can see which mesh won and why a click missed; `pickStats`
reports the static-cell pass's cells/batches/triangles tested and elapsed milliseconds, which exposes
whether the per-object pick table and distance pruning are doing their job; `x`/`y` are
viewport DIPs, whose size `/status.renderer.bounds` reports while `/screenshot` is in physical
pixels), `/lights` (the scripted point/spot lights and reflection probes submitted for the scene, with
region-space positions, camera distances, cone/focus/falloff parameters and the spot/point shadow
capture state — use it to explain lighting and shadow-pass cost), `/frames?count=N` (the most recent N
rendered frames in chronological order: interval, render/scene/upload milliseconds and the process gen0
count at each frame; unlike the 600-frame percentiles this exposes periodic, phase-locked or
collection-clustered 33 ms frames, default 120, max 240),
`/materials?feature=pbr|normal|specular|bump|glow|fullbright|blend|mask|planar|legacy|animation|exclusion&count=N`
(region-wide material discovery: scans every scene object — not just the nearest set — and returns per-feature
face totals plus matching objects ordered by posed distance with face indices and a sample material; use it to
find live content for a renderer path, for example PBR or bump-mapped faces, before trying to verify it visually),
`/impostor` (diagnostics: renders one avatar overlay into a 256×256 offscreen target with the world program,
avatar VAO and skin palette — the same path billboard impostors will use — and returns it as a PNG on a transparent
background; the presented frame is unaffected. Without `?id=` the self overlay is baked; `?id=<uuid>` bakes that
avatar from the current remote overlay, filtering the overlay's batches to the avatar's skin root and framing its
bind-pose local bounds centred on the presented root, the same window the billboard card uses),
`/environment` (the region's ExtEnvironment document as parsed by the client: day length/offset, every
day-cycle track keyframe, the inline sky frame settings — sun rotation, sunlight color, haze and
cloud parameters — and the resolved `current` sun direction/colors/daylight plus the evaluated
`atmosphericHorizonColor`/`atmosphericSunHorizonColor`/`atmosphericZenithColor`; `?position=0..1` resolves
an arbitrary day-cycle time for A/B captures), `/config`, `/health`, and `POST /input`. `/events` also carries
`Trace` warnings and errors under the `trace` category — shader-compile fallbacks, renderer warnings and GL
problems reach an agent without a debugger or stderr capture; the listener deduplicates and rate-limits them,
and the `traceProbe` input action emits one synthetic warning as an end-to-end self-test. A world right-click
also records a `context-menu` event with the target object (or null), the focus point and the built menu items
with their enabled state, so object/ground/sky menus can be verified without UI Automation. Frames that miss
vsync are recorded under the `frame-hitch` category (at most one per second) with the interval, render/scene/upload
milliseconds, GC gen0/1/2 and allocated-byte deltas since the previous reported hitch, visible batches, texture and
upload counters, and the animation-frame latency, so a hitch can be correlated with a collection or a streaming
upload instead of being inferred from a 600-frame average. Synthetic input actions are `selectWorld`,
`selectChat`, `press`, `move`, `release`, `wheel`, `orbit`, `zoom`, `resetCamera`, `focusCamera`
(takes region-space `x`/`y`/`z` and re-centres the orbit camera there, which frames a peer avatar
without driving the UI), `cameraPose` (takes region-space `eyeX`/`eyeY`/`eyeZ` and
`focusX`/`focusY`/`focusZ` and places the eye and focus directly, bypassing avatar follow and orbit
smoothing — use it for repeatable captures from viewpoints the UI cannot reach), `look` (resolves an object `id` or `localId` to its live posed attachment or
composed linkset position and focuses the camera there; avatars aim 1.4 m above their root, so an agent
can frame any object or avatar in one call), `teleport`, `turn`,
`walk`, `stopWalking`, `stand`, `pickAvatar`, `pointShadows`, `spotShadows`, `directionalShadows`, `terrainDebug`,
`bloom`, `hud` (with `enabled`; hides the worn HUD overlay so world captures are not covered by HUD
panels — the fixture's checker HUD otherwise sits across the view centre), `hoverText` (with
`enabled`; A/Bs the llSetText hover-text pass, which draws each object's Text in its TextColor above
the object using LLViewerObject::updateText's scale.z*0.6 anchor and LLHUDText's 8 m/4 m fade),
`debugView` (with `mode`:
1 renders world-space vertex normals as RGB, 2 renders the unlit base texture colour, 0 restores
normal shading; `meshBuilds.debugView` reports the active mode — use it to audit windings, normal
maps and material tints), `ssao` (with `enabled`, default true; A/B toggles screen-space ambient occlusion, active on the
scene-target tiers; `meshBuilds.ssao` reports enabled/debug/active/size/lastMs), `ssaoDebug` (with `enabled`;
shows the raw occlusion factor in grayscale, white = unoccluded, so contact shading and silhouette halos can be
inspected directly), `gpuTiming` (enables/disables the per-stage `EXT_disjoint_timer_query` timers at runtime with
`enabled`; the same path as `LIBFOPSLOP_GPU_TIMING=1`, and it must stay off for pacing measurements because
query result reads stall ANGLE and inflate the frame interval), `frameCap` (sets the persisted
frame-rate cap from `value`; 0 is unlimited), `renderPump` (with `enabled` and an optional
`milliseconds` interval, 1–33 ms, default 16, forces the dispatcher-timer invalidation pump on or off; it can
break a 30 Hz Avalonia compositor cadence lock, but an interval sweep showed the lock flips on its own and 4/8/12/16 ms
all produced both 16.7 and 33 ms p50 runs, so pacing stays a manual A/B probe; `frameLoop.renderPumpEnabled` and
`renderPumpIntervalMs` report the state), `impostors` (with `enabled`, switches the farthest `limit` remote avatars — default 4 —
beyond `minimumDistance` metres — default 18 — to a baked camera-facing card instead of their full skinned
batches; the tier is on by default and this action overrides it for A/B runs; a candidate keeps its full
geometry until its first bake lands (a card is not created until the avatar has drawable overlay batches),
cards are rebaked about every 2 s from
the current camera eye, and the farthest `limit` candidates form the active set with ±2-rank hysteresis so small
distance changes do not flap; a baked card that leaves the active set stays pooled but is neither drawn nor hidden,
and `meshBuilds.impostors` reports cards, active cards, bakes, skipped batches and drawn cards),
`avatarComplexity` (with `limit`; sets the jelly-doll complexity limit — 0 = unlimited — for A/B runs;
`/status.renderer.avatarComplexityLimit`/`jellyAvatars` report it and each `/avatars` row carries `jelly`),
`avatarSurfaceArea` (with `limit`; sets `RenderAutoMuteSurfaceAreaLimit` in square metres — default 1000,
0 disables, ignored while the complexity limit is 0; `/status.renderer.avatarSurfaceAreaLimit` reports it),
`avatarComplexityMode` (with `mode` = 0 everyone, 1 always show friends, 2 only show friends; ports
`RenderAvatarComplexityMode`, and mode 2 jelly-dolls every non-friend even with an unlimited complexity
limit; `/status.renderer.avatarComplexityMode` and each `/avatars` row's `friend` flag report the inputs),
`avatarRenderMode` (with `agent` and `mode` = `normal`/`always`/`never`; sets the official per-resident
visual-mute setting — Always render exempts the resident from the complexity limit, Never render always draws
a jelly doll — persisted across runs; `/avatars` rows carry `renderMode`),
`jellyColorize` (with `enabled`; A/Bs the optional COLORIZE_JELLYDOLLS spectrum against the official grey4),
`blockAvatar` (with `agent` and optional `name`/`block`; blocks the resident through the real grid mute list —
or unblocks with `"block": false` — so the official blocked-resident invisibility path can be A/B captured;
`/status.renderer.hiddenAvatars` and each `/avatars` row's `hidden` flag report the result),
`materialChannels` (each of `normal`, `specular`, `emissive`, `occlusion` set to true
disables that material texture channel by binding the flat fallback, for channel-isolation A/B captures;
absent flags stay enabled and `meshBuilds.materialChannels` reports the state),
`materialDebug` (with `pbr`; tints every PBR-material face magenta in the world pass so live PBR content is
findable in a capture even when its shading looks ordinary; `meshBuilds.materialChannels.pbrTinted` reports it),
`water` (with `enabled`),
`waterRefraction` (with `enabled`; toggles the screen-space water refraction copy and sampling, for A/B captures;
`meshBuilds.waterRefraction` reports the copy target size, copy count, last copy ms and whether the frame sampled it),
`waterShoreline` (with `enabled`; toggles the depth-based shoreline fade while refraction stays on, so the fade can be
captured independently),
`waterRefractionBlur` (with `enabled`; toggles the 4-tap cross filter on the half-resolution refraction copy,
turning it off to isolate the raw grazing-angle sampling),
`waterFog` (with `enabled`, default true; A/B toggles the official water fog applied to submerged fragments from
`waterFogF.glsl` `getWaterFogViewNoClip`, with the LLSettingsWater underwater density modifier;
`meshBuilds.waterRefraction.fogEnabled` reports the state),
`waterFresnel` (with `enabled`, default true; selects the official `waterF.glsl` Fresnel factors
(`fresnel_scale`/`fresnel_offset` over three ripple layers, reflection scaled by `df2.y`) or the legacy
Schlick curve for A/B captures; `meshBuilds.waterRefraction.fresnelOfficial` reports the state),
`waterExclusion` (with `enabled`; A/B toggles the invisiprim/water-exclusion mask while refraction stays on, so a
capture isolates what the exclusion faces remove),
`waterExclusionDebug` (with `enabled`; tints the sampled exclusion mask over the water surface: magenta where the
surface is suppressed, cyan where it draws, so the mask's landing position after distortion is visible),
`waterReflection` (with `enabled`; A/B toggles the whole-scene planar water reflection rendered from a camera
mirrored across the water plane),
`waterReflectionDebug` (with `enabled`; shows the raw planar reflection texture on the water surface instead of the
Fresnel-weighted mix, so its content and alignment are directly visible),
`attachmentBones`, `physicsTest`, `touchHud`, `touchObject`,
`scriptDialog` (answers a pending script dialog by `id`: a `button` label or `buttonIndex`, `text` for a
text-box dialog, or `dismiss:true`/`mute:true`; GET `/scriptprompts` lists the open prompts),
`scriptPermission` (answers a pending permission prompt by `id`: `granted` names/aliases such as
`["animation","attach"]` or `deny:true`, with optional `mute:true`; the answer is clamped to what the
script requested), `friendOffer` (sends a friendship offer to `agent`, optional `message`/`name`),
`friendRespond` (accepts or declines a pending offer by `agent` with `accept` true/false; GET `/offers`
lists them), `friendRemove` (ends an existing friendship by `agent` without the UI confirmation, for
relationship-test cleanup), `inventoryRespond` (accepts into the inventory root or declines a pending
inventory offer by `transactionId` with `accept` true/false), `inventoryOffer` (offers the inventory item
`item` to `agent`, so the shipping helper and the offer flow can be exercised end to end),
`inventoryTrash` (moves item `item` to Trash; `purge:true` deletes it, for cleaning up test items),
`teleportRespond` (accepts — teleports to the
lure — or declines a pending teleport offer by `transactionId`), `teleportOffer` (offers the current
location to `agent`, optional `message`), `hoverHeight` (with `height`; posts the local avatar's hover
offset through AgentPreferences, clamped to the official −3..3 m, and the effect can be read from every
`/avatars` row's `hoverHeight`/`renderRoot`), `sitGround` (sits the local avatar on the ground),
`stand` (stands it up through the view-model command so the seated state updates), `environmentPosition` (forces a
day-cycle position 0..1 for sky/lighting captures; omit or send null to resume the region clock),
`freezeTime` (with `enabled`, optional `time` seconds; freezes the render clock so water ripples, cloud drift,
texture animation and the particle step stop advancing, making A/B captures pixel-stable; the sky shares the
same clock, and enabling it also resets flexible prims to their rest pose and pauses their rebuilds;
`frameLoop.timeFrozen`/`shaderTimeSeconds` report the state),
`particles` (with `enabled`; false clears live particles and stops the particle simulation and draw, for
deterministic captures and particle-cost isolation; `frameLoop.particlesEnabled` reports the state),
`objectFlags`, `textureEntry`,
`traceProbe` (emits a Trace warning with an optional `message` so the `/events` trace capture can be
self-tested), `atmosphereGradient` (switches the sky base between the authored `legacy_haze` palette and the
per-pixel `skyF.glsl` atmosphere with the Khronos Neutral tonemap at `exposure`, default 0.5; use exposure 1.0 for
day/dusk A/B captures), `atmosphereOverrides` (forces the rainbow/halo optics with `moisture`, `ice` and
`droplet`, each null to resume the frame's authored values; `/environment` reflects the override),
`atmosFog` (with `enabled`, default true; switches world fragments between the EEP atmospheric fog
(`atmosphericsFuncs.glsl` `calcAtmosphericVars`: per-channel haze transmittance plus the sun-ward additive
glow applied like the deferred `atmosFragLighting`) and the legacy square-exponential distance fog toward the
horizon colour; the fixture and underwater rendering always use the legacy path),
`cloudModel` (`mode` 0 = authored cloud_id smoothstep, 1 = official `cloudsF.glsl` density model on the
cloud-dome planar UV, 2 = the same density model on the perspective ground-plane UV; mode 1 is only
well-conditioned near the zenith because the official dome is a 22.5° cap, while mode 2 reads naturally
across the sky; `/status.renderer.cloudModel` reports the active mode),
`sunTextureOverride` (forces the `sun_id` texture via `id`, null to resume; the frames usually leave
it null, so this A/Bs the authored sun disc),
`resetPerformance` (starts a fresh frame-timing/stage-average and managed-allocation measurement window;
`/status.runtime.window` then reports elapsed seconds, allocated bytes and bytes/second, and gen0/1/2
collections since the reset),
`benchmark` (resets the window, optionally orbits the camera for `seconds` when `orbit` is true, then returns
`frameTiming`, `stagesAverage`, `gpuStages` and `allocationWindow` in one response — a single-call live
benchmark for agents),
`avatarDebug`, and `water`; the toggle actions
take `{"enabled":false}` for A/B captures. `avatarAnimation` pauses or resumes the 30 Hz avatar pose
tick (with `enabled`) while the 3D view keeps rendering, so frame pacing can be compared with and
without posing; `/status.timers` reports `worldViewVisible`, `windowActive` and
`avatarAnimationPaused`, and `animationJellySkipped` counts the jelly dolls whose animations the
tick shelved this pass (official non-normal appearances play no animations). `/world` also reports
each avatar's driven physics morph weights.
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

### Agent debugging workflows

These are the shortest request sequences for the questions an agent most often needs to answer. Assume `$base` is
the diagnostics URL.

- **Is the frame rate actually bad, and where does the time go?** `POST /input {"action":"resetPerformance"}`, run
  the scenario for 5–10 s, then read `/status.renderer.frameTiming` (600-frame p50/p95/hitches),
  `/status.renderer.stagesAverage` (mean CPU per stage), `/status.runtime.window` (allocated bytes/s and gen0/1/2),
  and `GET /frames?count=240` (ordered intervals with render/scene/upload milliseconds and the gen0 count per
  frame). `/events` carries a `frame-hitch` entry for every missed vsync (throttled to one per second) with the GC
  and upload deltas since the previous one. Do not measure pacing with `gpuTiming` enabled: query result reads stall
  ANGLE and can lock the view to 30 FPS. The `benchmark` action resets, orbits for `seconds` and returns the same
  data in one call.
- **Why are some frames 33 ms when rendering is cheap?** Check `/status.renderer.frameLoop`. An
  `animationFrameIntervalMilliseconds` above 20 with a tiny `animationFrameCallbackMilliseconds` and a small
  `frameTiming.AverageRenderMs` means the Avalonia compositor cadence dropped to 30 Hz, not a renderer cost; the
  `frames` timeline shows the bistable 16.7/33.3 ms runs. The `renderPump` action can break a lock but stays a manual
  probe; `frameCap` values of 57/58 make pacing worse because their target exceeds a 60 Hz vsync. Dynamic resolution
  (`renderResolutionScale` in the same block) is driven by `dynamicRenderStageMilliseconds`, not the frame interval,
  specifically so a cadence lock does not shrink the render scale; `dynamicRenderScaleAdjustments` counts the steps.
- **How do I test a persisted preference without touching my saved settings?** Launch the Debug viewer with
  `LIBFOPSLOP_VIEWER_TEST_SETTINGS=<path>`; the viewer loads and saves that file instead of
  `%LOCALAPPDATA%\LibFopSLop\viewer\settings.json` and deletes it on exit. The on-disk format is camelCase (for
  example `"worldDynamicRenderResolution": true`); the loader also accepts PascalCase, so hand-written diagnostic
  files in either spelling work.
- **Where is live content for a renderer feature?** `GET /materials?feature=pbr|normal|specular|bump|glow|fullbright|blend|
  mask|planar|legacy|animation|exclusion&count=32` scans every scene object and returns resolved positions (posed attachments,
  composed linkset children), matching face indices and a sample material. Follow with `/object?id=` for the wire
  state, then `/pick` and `/screenshot` to see it. The `exclusion` filter finds legacy invisiprim/water-exclusion
  faces (the `IMG_INVISIBLE` sentinel): they render invisible, cast no shadows, are skipped by probe/mirror passes,
  and feed the water-exclusion alpha mask (the refraction copy's alpha) that suppresses the water surface over
  their silhouette; `waterExclusionDebug` tints that mask for a capture.
- **How do I frame a specific object or avatar?** `POST /input {"action":"look","id":"<uuid>"}` (or `localId`)
  resolves the live posed attachment/composed linkset position and focuses the orbit camera there — one call
  instead of `/world` plus `focusCamera`. Follow with `/screenshot` or `/pick`.
- **Is a worn or child object where I think it is?** `/materials` and `/world` report posed attachment positions and
  composed linkset transforms; `/overrides` explains alternate bind/joint overrides, `/pose` shows the blended
  animation sample, and `/hudmesh` shows the HUD-space build.
- **Why does a texture look wrong?** `/texture?id=` returns the decoded PNG and `/sculptmap?localId=` the sculpt
  position map; the `avatarDebug` `uvChecker` flag renders texture-space coordinates on every surface. `/textures`
  lists the scene cache with demand buckets and GPU residency, so a soft preview (`preview: true`), an evicted
  texture (`resident: false`) or a texture still waiting on the downsampled upload is visible without guessing.
- **Which avatars are drawn how?** `/avatars` lists every avatar with its render tier (`self`, `full`, `impostor`,
  `proxy`, `none`), full-overlay batch/index counts, impostor bake age and proxy vertex count. Use it to verify LOD
  transitions, catch avatars stuck as `none`, or see which candidates actually baked. Add `?worn=1` to list each
  avatar's worn objects and their composed face texture slots; `/object?localId=` then shows the parsed material
  override next to the stored asset slots, which tells a Bakes-on-Mesh sentinel apart from a textureless authored
  PBR material (the official viewer only substitutes sentinels that appear in a texture slot). The remote overlay
  only rebuilds when an avatar it actually includes changes (or the avatar count/camera/self changes); a change to a
  proxy or impostor-tier peer is skipped because the cached fragments would merge to the same mesh.
- **Why are there N draw calls?** `GET /batches?limit=64` lists the built draw batches (static cells, self/remote
  avatar overlays, flexible prims) with material identity, triangle counts, bounds and object ids. `sharedMaterials`/
  `sharedMaterialBatches` show how many batches share an identical material (merge or instancing candidates);
  `tinyBatches` counts batches at or below 8 triangles; `batchesWithoutObject` counts merged static prim runs whose
  per-object identity the pick table still recovers; `byKind` splits the batch/triangle/shared/tiny totals by kind
  (static, self, remote, flexible), and `?sort=index|smallest` walks a cell's draw order or lists tiny batches first.
- **Does a material map actually contribute?** The `materialChannels` action disables any of the normal, specular,
  emissive or occlusion channels (flat fallback + cleared shader flag), so a screenshot pair isolates that channel's
  contribution — for example confirming the avatar's legacy-material normal maps actually perturb the shading.
  `materialDebug {"pbr":true}` tints PBR faces magenta to locate live PBR content; `/materials?feature=pbr` then
  reports each face's base colour, metallic/roughness, and base-colour/metallic-roughness/emissive/occlusion
  texture ids, while `/material?id=` returns the raw GLTF JSON to separate authored textureless materials from
  parser/loader failures.
  For legacy `LLMaterial` faces, `/materials` reports `specularGlossiness` (the specular exponent byte / 255) and
  `environmentIntensity` separately; the shader uses glossiness × normal-map alpha for the official normalized
  Blinn-Phong highlight and suppresses the environment reflection when the intensity is zero.
- **What does an impostor billboard sample?** `GET /impostor` bakes one avatar overlay with the world program,
  avatar VAO and skin palette into a 256×256 transparent PNG — the same path the live billboard impostors use —
  without touching the presented frame. `?id=` bakes a remote overlay avatar (the batch filter is its skin root),
  so a fixture crowd (`LIBFOPSLOP_WORLD_FIXTURE_AVATARS=16`) exercises the remote path offline. Use it to check
  bake lighting, alpha and framing directly.
- **Pixel A/B without an image tool.** `tools/capture-ab.ps1 -BaseUrl http://127.0.0.1:46520 -Action '<json>'
  -RestoreAction '<json>' -RegionX 700 -RegionY 600 -RegionWidth 260 -RegionHeight 540` captures the framebuffer
  before and after posting the action, writes `<Name>-before.png`/`<Name>-after.png` to TEMP, and prints the mean
  absolute per-pixel difference, pixels changed above 12/765, the maximum and a region breakdown. Use it for
  `materialChannels`, `bloom`, shadows, `avatarDebug` filters or `environmentPosition`; use a static camera,
  `POST /input {"action":"freezeTime","enabled":true}` to stop water/cloud/texture/particle animation, and a forced
  environment, so only the effect under test changes between captures.
- **Render regression against baselines.** Start the fixture with `tools/start-world-fixture.ps1` (isolated
  `{}` settings, so captures do not depend on saved quality/draw-distance preferences), then
  `tools/render-regression.ps1 -BaseUrl http://127.0.0.1:18766` captures
  the fixture's `default`, `water`, `mask`, `hud` and `reflection` (raw planar reflection) views with fixed camera
  poses, a frozen clock and particles disabled, then compares them pixel-by-pixel with the baselines in
  `agent-temp/render-baseline`. `-UpdateBaseline` accepts the current output, `-Views` picks a subset, and
  `-MeanTolerance`/`-ChangedTolerance` tune the pass rule. A per-view warm-up pass plus a wait for two planar
  reflection captures since the camera change make all five views byte-identical across consecutive runs in the
  fixture (and across fixture sessions started by the launcher).
- **Which lights and shadows are active?** `/lights` lists scripted point/spot lights, reflection probes and the
  point/spot shadow capture state; `pointShadows`, `spotShadows` and `directionalShadows` A/B them
  (`renderer.shadowsEnabled` reports the active toggles).
- **Where do the allocations come from?** After `resetPerformance`, the timer counters
  (`worldTickAllocatedBytes`, `lodScanAllocatedBytes`, `radarTickAllocatedBytes`, `animationTickAllocatedBytes`) plus
  `frameLoop.frameUpdatingAllocatedBytes`/`renderAllocatedBytesPerFrame` split the process rate by subsystem.
  Load-time churn is attributed separately: `loadTimeline.textureDecodeAllocatedBytes` covers worker-thread JPEG2000
  decode/downsample/mips/BC, and `meshBuilds.staticBuildAllocatedBytes`, `avatarBuildAllocatedBytes`,
  `remoteAvatarBuildAllocatedBytes` and `flexibleBuildAllocatedBytes` are cumulative per build kind (the
  `last*AllocBytes` fields are only the most recent build). A live Sandbox 60 s sample attributed 9.29 GB to 5.17 GB
  texture decode (444 decodes) and 2.56 GB geometry builds (1.84 GB of it remote avatar overlays).
  `textureDecodeImageAllocatedBytes`, `textureMipAllocatedBytes` and `textureCompressAllocatedBytes` split the
  decode figure, and `texturePreviewDecodeAllocatedBytes`/`textureFullDecodeAllocatedBytes` separate progressive
  previews from whole downloads. Be aware that CoreJ2K allocates near-full-size working buffers even for a reduced
  preview (a 512² codestream at 128 px allocated 4.9 MB versus 4.6 MB for a capped full decode), so preview
  decodes cost about as much as full ones; `smallAssetPreviewSkips` counts the refine-aware shortcut where a
  ≤48 KB asset the demand pass will refine downloads whole instead of paying two decodes.
- **How many draw calls, and of what?** `/status.renderer.meshBuilds.drawStats` breaks the last main-view pass down
  by kind, opacity and material feature; `meshBuilds` also reports build time, last-build allocation and cache reuse.
  `drawStats.materialUniformCalls`/`materialUniformSkips` and `textureBindCalls`/`textureBindSkips` count the GL
  submissions that survived the per-slot uniform and per-unit bind caches, which is the evidence for whether a
  batching or UBO change would remove real work. Shadow work is separate: `meshBuilds.shadowDrawStats` reports
  the most recent capture pass (`pass` = directional/spot/point), submitted batches/triangles, and skipped
  casters by reason (blended, sub-texel, frustum/cone-culled, impostor card, jelly doll, invisiprim). Shadow maps
  are cached, so these counters describe the last capture, not the last frame.

Pitfalls: the status line's FPS is a 600-frame mean, not an instantaneous counter; `drawStats` describes the last
main-view pass (not shadow, probe or mirror passes); `renderer.stages` is the last frame while `stagesAverage` is the
reset window; GPU stage numbers are the last available sample per stage and are not a frame total unless every stage
has a reading.

## Asset caching

Asset downloads persist across restarts in `%LOCALAPPDATA%\LibFopSLop\assets\v1` on Windows, with a default 2 GiB least-recently-used budget. Textures (including avatar bakes), meshes, GLTF materials, animations and sounds use the library cache before downloading. A second-tier `decoded-textures-v1` cache stores decoded RGBA, the mip chain and the BC1/BC3 payload, keyed by texture id and decode dimension, so warm starts skip the JPEG2000 decode, mip generation and recompression; it trims to 512 MiB least-recently-used and still reads version-1 RGBA-only entries. An opt-out progressive preview (on by default; `LIBFOPSLOP_PROGRESSIVE_TEXTURES=0` or `false`/`off` disables it) fetches an 8/32/64 KB codestream prefix for demand-capped textures (128/256/512 px), strict-decodes it and returns it, falling back to the whole-asset download for a 200, an undecodable prefix or a transport error; `=2` forces it for every surface as a diagnostics stress mode. Live Moose Beach validation in default mode produced 85 previews, 0 fallbacks and 3 refinements with crisp captures and no renderer warnings. Previews in demand buckets 0–1 are refined in the background by the normal whole-asset download at their demand dimension (one per texture, published through the usual texture-upgrade path); distant/tiny buckets keep their preview. The preview path checks the decoded disk cache first, so warm full assets are never replaced by a prefix. `loadTimeline.progressivePreviews`/`progressiveFallbacks`/`progressiveRefinements` count the outcomes. After a compressed GPU upload the scene drops its own RGBA and mip copy, keeping the BC levels for re-upload after eviction (terrain PBR swatches and non-S3TC hosts keep their pixels). Full and compressed object updates also persist per region in `viewer/object-cache/v1` as gzipped JSON keyed by local id and CRC; RegionHandshakeReply advertises the cache only when rows exist, and matching `ObjectUpdateCached` probes restore objects without a simulator request. In-memory and GPU budgets bound live use. Corrupt entries are fetched again and disk-cache failures appear in diagnostics under `asset-cache`; `/status.objectCache` reports hits, misses and probed rows.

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
  Remote overlays keep fully skinned bodies and garments for only the nearest 12 peers (self is
  exempt); the rest of the in-range crowd is drawn as merged low-poly proxy stand-ins. On top of that,
  the farthest remote avatars past 18 m (up to four) are cached as per-avatar 256² billboard
  impostors on a roughly 2 s rebake cadence, replacing their skinned draw calls with one camera-facing
  card each. The tier is on by default and can be turned off in Preferences > World or overridden by
  the diagnostics `impostors` action; a candidate keeps its full geometry until its first bake lands.
  Preferences > World also has a **Maximum avatar complexity** selector (Unlimited by default, matching the
  official `RenderAvatarMaxComplexity` 0): residents whose estimated ARC-style cost exceeds the limit render as
  flat-coloured jelly dolls with every attachment hidden, in the official `LLColor4::grey4` that
  `calcMutedAVColor` produces (the released viewer is built without `COLORIZE_JELLYDOLLS`); the optional
  **Colour jelly dolls** checkbox draws the UUID-derived muted spectrum instead. The official
  `RenderAutoMuteSurfaceAreaLimit` rule is also ported (default 1000 m², 0 disables, ignored entirely while
  the complexity limit is Unlimited): a resident whose worn linksets exceed that summed primitive area turns
  into a jelly doll even when the render cost is under the limit. A **Complexity limit applies to** selector
  ports `RenderAvatarComplexityMode`: Everyone (default), Always show friends (friends exempt from both
  limits), or Only show friends (friends exempt, everyone else a jelly doll even below the limits). The self
  avatar is never muted.
  Right-clicking a resident in the 3D view offers the official per-resident render setting — Render
  normally, Always render (exempt from both limits) and Never render (always a jelly doll) — persisted
  like `LLRenderMuteList`; blocking still hides the avatar regardless, matching `getOverallAppearance`'s
  priority order. The `avatarComplexity` action sets the limit, `avatarSurfaceArea` the area limit,
  `avatarComplexityMode` the friends mode and `avatarRenderMode` one resident's mode for A/B runs.
  Residents blocked through the grid mute list render as the official `AOA_INVISIBLE`: their body,
  attachments, name tag and impostor card disappear entirely (Agent-id mutes only, matching
  `LLMuteList::isMuted`; the self avatar is exempt). The hidden set is rebuilt from
  `MuteListEntryUpdated`/`Removed`/`Downloaded`/`CacheLoaded`/`Cleared` events and includes mutes applied this
  session; the `blockAvatar` diagnostics action blocks or unblocks a resident by UUID for live A/B runs.
  Avatar hover height is rendered: the AppearanceHover block and the local AgentPreferences offset raise
  the render root of remote and local avatars (body, attachments, name tag and impostor card) by up to the
  official ±3 m while the simulator position used for movement, picking and radar stays unchanged
  (llvoavatar.cpp:4803, 4829, 4897). The self hover is folded into the published self presentation and the
  camera position (matching the default `HoverHeightAffectsCamera`). Seated avatars skip the offset like the
  official `!isSitting()` gate. A hover jump presents as a fresh motion sample so the root predictor adopts
  it immediately.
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
  the grid supplies one), Fresnel-weighted environment reflection, a sun glint, and screen-space refraction.
  The water track is resolved at the active day position and its bounding keyframes are blended
  (`LLSettingsWater::blend`), so fog colour/density, Fresnel and distortion scales follow the environment clock.
  The Fresnel follows the official `waterF.glsl` `calculateFresnelFactors`: the two ripple layers and their
  blend each contribute `clamp01(dot(eye→fragment, wave) · fresnel_scale + fresnel_offset)`, the squared sum
  is the reflection mix weight, and the reflected radiance is scaled by the un-squared `wavef` term; the water
  track's `fresnel_scale`/`fresnel_offset` are parsed (`waterFresnel` A/Bs the legacy Schlick curve). Under the
  surface the refraction switches to the water track's `scale_below` (default 0.2, `lldrawpoolwater.cpp:283-290`),
  the surface shows the wave-distorted scene through it without a reflection mix, and water fog is applied over
  the distance to the surface, matching `underWaterF.glsl`. The
  opaque scene colour is copied to a half-resolution target before the transparent pass and sampled at a
  wave-distorted position (the official waterF.glsl distortion with the water track's `scale_above`), so the
  seabed seen through the surface ripples with it. Submerged fragments (from either side of the surface) are
  fogged by the official `waterFogF.glsl` `getWaterFogViewNoClip` model: the eye ray's path below the water plane
  tints the colour by the water track's `water_fog_color`/`water_fog_density` and attenuates it by
  `0.98^(length·density)`, while the density is raised to `underwater_fog_mod` (default 0.25) when the eye is
  under water (`LLSettingsWater::getModifiedWaterFogDensity`) and `waterFogKS = 1/max(light elevation, 0.3)`.
  Because the refraction copy already carries that fog, the surface takes the copied colour directly as
  `waterF.glsl` does; `waterFog` A/Bs it (`meshBuilds.waterRefraction.fogEnabled`). A full-resolution
  scene-depth copy drives the official
  shoreline fade (the surface dissolves into the raw scene colour over the last 10 m of water depth); the
  refraction copy is sampled with a 4-tap cross at its texel size to suppress grazing-angle shimmer
  (`waterRefractionBlur` A/B). The `waterRefraction` action A/Bs the copy, `waterShoreline` the fade, and
  `meshBuilds.waterRefraction` reports their cost. Legacy invisiprim faces (`IMG_INVISIBLE`) feed the official water-exclusion mask: a
  colour-masked alpha-only pass draws them into the scene target just before the copy, the copy's alpha carries
  the mask, and the water shader samples it at the distorted coordinate to suppress the surface exactly where
  the invisiprim covers the screen (`waterExclusion` A/B, `waterExclusionDebug` magenta/cyan mask tint,
  `meshBuilds.waterRefraction.exclusion*` counters). The surface reflection is whole-scene planar: on the
  High/Ultra tiers a 512² pass re-renders the above-water scene from a camera mirrored across the water plane
  (below-plane fragments clipped via a capture-only shader uniform, water itself skipped) at most every eighth
  frame and at least twice a second — skipped while water is off-screen or the camera is underwater, and backed
  off on frames over 20 ms unless the last capture is already 500 ms old —
  and culled to 96 m with a doubled minimum-pixel radius; water fragments sample it projectively through their
  unused specular sampler unit, replacing the sky/probe reflection inside the Fresnel mix (`waterReflection` A/B,
  `waterReflectionDebug` raw-image view; `/status` `waterRefraction.reflection*` tracks captures and cost). Particle sources emulate drops, explosions, angle/cone emission, bursts,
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
  surfaces inside its volume. Spot and point shadows recapture on a moving-scene cadence, but each spot
  atlas slot and the point-light cube keep their capture while the light/static mesh are unchanged and
  no moving, flexible or animated avatar caster is inside the light's influence (`/lights` reports
  `spotShadowCache` and `pointShadowCache` with the capture counters). A live Sandbox Island window with
  five avatars and 18 dynamic batches captured the point cube once in 8 s and drove the spot/point stage
  average to 0.04 ms. Scene textures use mipmaps when they are uploaded, and the frame is
  rendered through an offscreen target, a half-resolution bright-pass/blur bloom pass, and an FXAA
  post-process before presentation. A half-resolution ambient-occlusion pass reconstructs view positions from
  the scene depth and runs the official `aoUtil.glsl` 8-sample kernel with depth-reconstructed normals; a
  separable blur smooths the factor, which multiplies the scene colour after FXAA (bloom stays additive).
  The diagnostics `bloom` input toggles bloom for A/B captures, and `ssao`/`ssaoDebug` A/B and inspect the
  occlusion pass (`meshBuilds.ssao` reports its size and cost).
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
  (`LLSettingsSky::getLightDirection`/`calculateLightSettings`), and the directional shadow follows the
  same active light, so moon shadows render while the moon is above the horizon instead of switching off
  at sunset. The direct-light hue also follows `calcAtmosphericVars`' zenith-path extinction
  (`exp(-(blue_density + haze_density·0.25)·density_multiplier·max_y / light elevation)`), so a low sun
  reddens and dims the light; `/status.renderer.environmentLightColor` reports the effective colour. The haze
  colors become the sky gradient dimmed toward a moonlit floor at night. The sky also evaluates the
  EEP atmospheric haze color for the active frame (`skyF.glsl`'s transmittance, sun-elevation attenuation and
  azimuthal glow) and blends it into the horizon near the sun, so the glow follows the sun's position while the
  base gradient keeps the authored palette. The `atmosphereGradient` action additionally evaluates the full
  per-fragment atmosphere with the Khronos Neutral tonemap for A/B captures; the authored palette remains the
  default because the atmospheric palette shift is a subjective look choice. World fragments use the same
  `legacy_haze` coefficients for the official atmospheric fog: `distance_multiplier` is parsed (default 0.8,
  `llsettingssky.cpp:1226`), the haze line integral attenuates the lit colour per channel by
  `exp(-combined_haze · distance · density_multiplier · distance_multiplier)`, and the sun-ward additive glow
  is added in linear space exactly as the deferred `atmosFragLighting` does (`light *= atten.r;
  light += srgb_to_linear(additive * 2)`). The legacy square-exponential fog remains the fallback for the
  fixture, region transitions and underwater rendering, and the `atmosFog` action A/Bs the two. The sky frame's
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
  frames) plus `renderer.stages` CPU milliseconds per render stage. The status line's FPS is derived from
  the same 600-frame mean interval, not a one-second frame-count delta, so a single hitch or the status
  update's own cost cannot report 45 FPS while the measured interval is a steady 16.7 ms. `renderer.stagesAverage` is the mean CPU
  stage cost since the last `resetPerformance` input action (which also clears the frame-timing window and
  the GPU stage smoothing), giving agents a reproducible measurement window: reset, run the scenario, then
  read `/status`. Set `LIBFOPSLOP_GPU_TIMING=1` (or pass
  `-GpuTiming` to `tools/benchmark-world-fixture.ps1`) to add `renderer.gpuStages` from
  `EXT_disjoint_timer_query`, with `renderer.gpuTiming` reporting extension/API availability and query counts.
  The fixture benchmark also accepts `-RenderPump -RenderPumpIntervalMs` and emits a 240-frame `frameTimeline`
  (p50/mean interval, fast <18 ms %, slow >20 ms %, render mean) plus `frameLoop`, so the bistable 16.7/33 ms
  compositor cadence cannot masquerade as one steady result; use it whenever comparing pacing changes.
  Timer queries are opt-in because some drivers serialize them: on ANGLE the result read blocks, which
  raised the render callback from ~2.2 to ~7.7 ms and locked heavy views to 30 FPS in a 2026-12-11 sector
  sweep. Leave GPU timing off for any visual or pacing measurement; `renderer.frameLoop.gpuTimingEnabled`
  reports the live state, and the `gpuTiming` input action toggles it without a relaunch (turn it on for a
  short GPU-only capture, then off again). `renderer.frameLoop` also reports the animation-frame interval,
  callback duration, `FrameUpdating` duration and the per-thread bytes allocated by the update and render
  halves, which separate scheduler stalls, GC churn and render cost. `renderer.timers` attributes allocation
  per periodic task (`worldTickAllocatedBytes`, `lodScanAllocatedBytes`, `radarTickAllocatedBytes`,
  `animationTickAllocatedBytes`); a settled Shermerville window measured world 24 KB/s, LOD 0, radar 82 KB/s and
  the 30 Hz avatar pose tick 6.1 MB/s of a 7.3 MB/s process total, with 0 hitches. Object updates are attributed
  separately: `objectUpdates` counts the window and `objectDecodeMs`/`objectDecodeAllocatedBytes`,
  `objectApplyMs`/`objectApplyAllocatedBytes` and `objectAssetQueueMs`/`objectAssetQueueAllocatedBytes` report
  per-update averages for material decode, scene apply and asset queueing since the last `resetPerformance`.
  A live Sandbox Island window measured decode 0.008 ms/392 B, apply 0.022 ms/2.2 KB and asset queue
  0.015–0.024 ms/776 B per update (the queue phase spikes during region entry while genuinely new textures are
  fetched; the 576 B steady-state figure below includes the material-queue dedupe). The window also keeps the
  largest asset-queue update with its object: `objectAssetQueueMaxMs`, `objectAssetQueueMaxAllocatedBytes`,
  `objectAssetQueueMaxObjectId`, `objectAssetQueueMaxLocalId`, `objectAssetQueueMaxShape` and
  `objectAssetQueueMaxFaces`, which exposed a 45-face Box bursting at 818 KB/update before cached PBR
  documents and duplicate legacy material ids stopped being re-requested per face (now 144 KB once, then
  576 B steady). The World tab's **Perf** toggle opens an overlay
  with frame p50/p95, CPU and GPU stage costs, draw counts, resident textures and GC counts (`renderer.performanceText`
  in `/status`; the `performanceOverlay` input action toggles it). Preferences > World can pick Low/Balanced/High
  automatically from the reported `GL_RENDERER` (opt-in; software and Intel HD/UHD parts get Low, other integrated
  GPUs Balanced, NVIDIA/AMD discrete parts High, with a discrete part under 2 GB VRAM dropping to Balanced). GLES
  exposes no VRAM total, so on Windows `GraphicsMemoryQuery` reads the adapter memory from DXGI and estimates the
  budget like the official viewer (Intel shared-memory parts cap at 25% of physical memory); `/status`
  `renderer.qualityResources` reports the adapter name, vendor, dedicated/shared/budget/physical megabytes and a
  `vramQuery` result string, and the preference exposes a 0.5×–2× volume-detail bias (the viewer's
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
  its cell while the rest keep drawing (`renderer.meshBuilds.activeStaticCells`/`staticCellsReused`). Each built
  cell retains its vertices in the 44-byte GPU layout plus one 4-byte pick tag per vertex (object index and
  face-relative material slot) instead of the 112-byte `WorldVertex` array, so the upload copies the retained
  bytes directly and picking reads positions/UVs from them; this halved the density-128 build allocation
  (1,464 → 716 MB) and cut the working set from 1,697 to 1,042 MB.
  `renderer.meshBuilds.drawStats` breaks the last main-view pass's submissions down by kind (static/cell,
  self avatar, remote avatar, flexible) with drawn batches and triangles, opaque versus transparent totals,
  and how many draw calls use normal maps, PBR materials, emissive maps, glow, bump, fullbright or terrain
  swatches — the unit that shader-permutation and instancing work can remove.
  Setting `LIBFOPSLOP_WORLD_FIXTURE_DENSITY=N` with the fixture fills all 256 terrain patches and
  adds an N×N grid of textured linked prim pairs for frame-pacing measurements (clamped to 128, which is
  16,384 pairs / 32,780 scene objects for tens-of-thousands draw-distance checks). `LIBFOPSLOP_WORLD_FIXTURE_AVATARS=N`
  adds N synthetic remote avatars in an arc 10–45 m in front of the fixture camera, each with a neutral box body and
  scene avatar geometry, so the remote overlay, proxy and impostor billboard paths can be exercised without a login:
  16 avatars produce 12 full overlays and 4 proxy mannequins, verified in the offline fixture. `tools/benchmark-live.ps1`
  runs the same metrics against a live login through the smoke auto-login and prints exactly one JSON object, so
  `benchmark-live.ps1 ... | ConvertFrom-Json` works directly; pass `-ColdObjectCache` for a disposable empty object
  cache, `-ColdDiskCache` to isolate the asset/decoded-texture caches for a fully cold run, `-Location` to start at a
  named region without changing the profile, or `-GpuTiming` for GPU stage timers (not for pacing measurements).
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
  results. A water-exclusion (invisiprim) panel at (134.5, 132.5, 21) straddles the waterline on the
  left of the view, so the water-mask pass, its A/B (`waterExclusion`) and its debug tint
  (`waterExclusionDebug`) are checkable offline; a bright red pylon at (136, 134, 24) and the green
  flexible prim give the planar water reflection (`waterReflection`, `waterReflectionDebug`) clear
  mirrored shapes to verify. `LIBFOPSLOP_WORLD_FIXTURE_PARTICLES=N` drives the emitter at ≈N live
  particles (up to the 4096 cap) so `frameLoop.particleUpdateMilliseconds` (simulator + wind) and
  `particleCaptureMilliseconds`/`particleStagingMilliseconds`/`particleSubmitMilliseconds`
  (CaptureBatches, float staging, GL upload+draw) can attribute particle cost offline.
  The nearest crowd avatar (`LIBFOPSLOP_WORLD_FIXTURE_AVATARS=1` or more) wears a flexible attachment, so the
  worn-flexi dynamic path is checkable offline: `meshBuilds.flexibleBatches` becomes 2 (static + worn) and
  `/batches` shows the worn batch carrying the avatar root's `ModelObjectId`.
  `LIBFOPSLOP_WORLD_FIXTURE_MOVING=1` adds a transform-updated green prim for the per-object
  `uModel` path, and `LIBFOPSLOP_WORLD_FIXTURE_EDIT=1` retints a static prim every five seconds so
  stationary-camera rebuilds exercise the per-cell static geometry cache (see
  `renderer.meshBuilds.staticCellCacheHits/Misses/Cells` in `/status`).
  `LIBFOPSLOP_WORLD_FIXTURE_FOLIAGE=1` (the launcher's `-Foliage` switch) plants one grass object with
  the official species texture, 32 alpha blades and a synthetic tapered blade image at (122, 120), plus
  an Oak (tree species 1) with the official recursive branch generator and a synthetic bark/leaf species
  map at (126, 118), so the species/foliage paths can be inspected offline without changing the five
  regression views. The grass and tree meshes follow the official `LLVOGrass`/`LLVOTree` generators:
  32 blades per grass object from `grass.xml` with the official gaussian spread (σ 0.15 × object
  scale), positive lean, width/height mod and per-corner terrain-height sampling (blades plant on the
  ground instead of the prim box), the official blade-count LOD (32 down to 1 by projected size;
  `meshBuilds.grassObjects`/`grassBlades` report the last build), and the tree branch recursion (tapered cylinders
  with Perlin-noise radii from `trees.xml` `noise_mag`/`noise_scale`, droop/twist/taper, and 16-vertex
  crossed leaf quads with the official slanted normals). Both foliage types use the official alpha-mask
  path (0.5 cutoff, back-face culling, depth writes), so they render as opaque cutout batches and cast
  cutout shadows; the species-quad windings already provide both faces. Trees pick their branch-cylinder LOD from the
  official apparent-angle and projected-size rule (10/5/4/3 slices); `meshBuilds.treeLods` reports how
  many trees were tessellated at each LOD in the last static build, and the fixture Oak drops from
  4,920 to ~3,000 whole-scene vertices at 65–80 m with the same crown.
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
