# FopSLop Viewer

FopSLop Viewer is a modern Second Life client built with Avalonia and LibFopSLop. Its rendering,
input, avatar and environment behavior are based on the official Second Life Viewer source code;
see [../THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md) for attribution and license terms. It is
designed for keyboard-only use and for people who use a screen reader. The optional **World** tab provides a
desktop OpenGL view of nearby terrain, prims, supported mesh/sculpt/GLTF geometry, and skinned avatar
meshes with baked appearance textures, morph targets, and animation playback; Chat remains the default
center tab. Profile pictures and Second Life map tiles are shown as images, while conversations and
actions are also presented as text.

The main window puts the two things that matter most in the centre of the experience:

- The **conversation area** is one large, continuously selectable transcript in the centre with a
  slim one-line chat bar at the bottom (no title or instructions). The bar grows up to five lines;
  Enter sends and Ctrl+Enter starts a new line. `/<number> ` speaks on that chat channel, and emoji
  shortcodes/emoticons (`:)`, `:smile:`, `<3`, …) expand before sending. There is no
  per-conversation tab strip or transcript header; the selected chat is shown in the left list.
  Find is on demand via the Find button or Ctrl+F.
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
  names with an `(object)` marker so objects cannot impersonate residents. While you type, the
  client sends the official CHAT_TYPE_START/STOP rows, starts/stops the typing animation and sends
  an AgentUpdate carrying AGENT_STATE_TYPING (0x04, the bit `LLAgent::startTyping`/`stopTyping` set;
  the simulator reads this byte, so any other value leaves the grid unaware that we are typing). Nearby chat input also
  supports the official special-channel forms (`/20 text` and `/20text` speak on channel 20,
  `/-5 text` on channel -5, and `//text` repeats the last explicit channel) as well as active-gesture
  triggers (see the gesture bullet below).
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
  object flags and the you/everyone/next-owner permission masks. The properties window also exposes
  the official editable rows (share with group; everyone move/copy; next-owner modify/copy/transfer)
  with `LLPanelPermissions`' gates: self-owned, or group-owned under the active group with the
  object-manipulate power; everyone move needs owner move, everyone copy needs owner copy and
  transfer, next-owner modify/copy need the base mask, and next-owner transfer needs next-owner
  copy. Failed changes re-sync the checkboxes with the last readback. The Sale panel edits
  for-sale, price (L$) and sale type (Original/Copy/Contents) through `ObjectSaleInfo`; it requires
  owner transfer and modify (group-owned objects use the active group's set-sale power), and the
  library rewrites Buy/Touch across the linkset when the for-sale state flips, matching
  `llpanelpermissions.cpp`.
- Double-click an inventory item to open its kind-specific window: textures use the shared image
  viewer, sounds have in-world and local preview controls, gestures open an editor, animations have
  play/stop controls, landmarks open the world map with a marker, and other items open Properties.
  Library items can be worn, attached, or rezzed by copying them to My Inventory first, and Library
  items and folders have an explicit Copy to My Inventory action.
- Current Outfit tab with take-off, replace-with-selected, gesture activate/deactivate, saved-outfit
  wear/add, and automatic refresh after every outfit change.
- Gesture input and playback follow LLGestureMgr: the active set loads from the login gesture list and
  Current Outfit Folder gesture links, a chat line whose first space-delimited token matches an active
  trigger starts that gesture and replaces the token with its replace text (or drops it), a gesture's
  stored function key triggers it and consumes the key, and the numpad divide key opens chat with the
  slash prefix (`start_gesture`). Steps play animations (start/stop), one-shot sounds and nearby chat,
  with time, key-release and all-animations waits at the official 30 s / 600 s limits. Trigger matching
  runs before chat-command parsing, so triggers such as `/surprise` fire. Diagnostics: `GET /gestures`
  lists the active set with parsed steps, `gestureRefresh`/`gesture`/`gestureKey` input actions drive
  loading, playback and stored-key presses, and `sendChat` sends through the composer's real trigger path.
  `worldChat` drives the World tab's bottom nearby-chat bar without UI automation: `text` sets its
  draft, `focus:true` selects the World tab, reveals the bar and focuses it, `send:true` sends through
  the normal nearby path, and the response reports `text`, `focused`, `open` and `canSend` (pair it
  with `key key=Enter` to verify the Enter-from-world focus path). The bar is hidden by default so the
  3D view keeps the full height; Enter reveals it, and a successful send (or Escape) folds it away
  again, returning keyboard focus to the viewport. The bar keeps a hidden draft across Escape.
- ViewerEffect HUD trails (ViewerEffect, Medium 17) arrive on the agent and child-agent circuits and are
  rendered with the official LLViewerPartSourceSpiral/Beam particle behavior: the one-metre helix of a
  teleport point spiral and the source-to-target stream of an inventory/texture beam, for the whole
  spiral family (types 7 beam, 9 point, 11 sphere, 12 spiral, 13 edit). Source and target UUIDs are
  re-resolved from the scene every frame so a spiral follows a moving avatar, packed global positions
  are shifted into the region scene frame, and a source that is unknown with no position drops the
  effect as `LLHUDEffectSpiral::unpackData` does. LOOK_AT rows (type 14) instead drive the source
  avatar's head: the target object/local offset or global position is stored per avatar and
  `SecondLifeHeadMotion` turns the torso/neck/head with LLHeadRotMotion's shares, half-lives and
  72-degree constraint, easing back when the row clears. Diagnostics: `GET /effects` lists the live
  rows with the renderer's particle/vertex counts, `GET /lookat` lists the retained LOOK_AT rows and
  whether each is posing a head, `spawnEffect`/`lookAt` inject rows locally for a capture. The
  library exposes `client.Effects.SendPointAsync`/`SendBeamAsync`; the `viewer-effects` live feature
  verifies a colocated peer receives both rows from the simulator. The client emits the official
  teleport POINT spirals automatically: the departure spiral on TeleportStart through the origin
  simulator, the arrival TeleportEnd spiral through the destination simulator once the new region's
  `AgentMovementComplete` supplies the arrival position, and a login spiral on the first region ready
  of a session (cyan EffectColor, 0.5 s, matching the official `LLTeleportHandler`/`LLStartUp` calls).
  Selection and grab hints (LL_HUD_EFFECT_POINTAT, type 15) are broadcast with the official 57-byte
  TypeData (source avatar, target object, object-local offset, point-at type), one stable effect id and
  the 4 Hz / 5 cm update rule; clearing sends the NONE row with a zero duration. `WorldSelectionHints`
  (the official `EnableSelectionHints`, default true) gates it. The hint also applies to our own avatar
  locally, as `LLAgentCamera::setPointAt` does, so the third-person view shows our arm pointing.
  Incoming rows pose the source avatar's left arm with a two-bone shoulder/elbow IK port of
  `LLEditingMotion`: the target object (or an avatar's head) resolves in the scene every tick, the
  0.1 s target-lag half-life and 0.5 s cubic ease-out match the official motion, the edit-plane
  reflection handles targets behind the avatar, and the wrist resets to its rest rotation;
  `/animations` reports each avatar's live `pointAt` state and whether the solve applied.
  Mouselook broadcasts LL_HUD_EFFECT_LOOKAT (type 14) with `LOOKAT_TARGET_MOUSELOOK` and the same
  stable-id / 4 Hz / 5 cm gate (`LLAgentCamera::setLookAt`, `LLHUDEffectLookAt`'s attention table);
  the wire target is capped at 2 m from the head like the official `LimitLookAtTarget`, and
  `WorldLookAtHints` (the official `EnableLookAtTarget`, default true) gates it. The row also drives
  our own avatar's head locally; leaving mouselook sends the NONE clear row. Selecting an object in
  third person broadcasts `LOOKAT_TARGET_SELECT` with the object and its local offset and applies it
  locally (cleared with the selection; mouselook keeps ownership while active). Incoming rows turn
  remote avatars' heads with the `LLHeadRotMotion` port and their eyeballs with the `LLEyeMotion`
  port (head-local gaze, roll stripped, 27-degree limit, interocular vergence and the periodic
  jitter/look-away motion; `/lookat` lists the retained rows and `/skeleton` shows mEyeLeft/Right
  rotations).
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
  W/S or Up/Down move, A/D or Left/Right turn, Shift+those strafe, E or PageUp jumps, C or PageDown
  descends, Shift+C toggles the crouch (cleared by jumping or flying), F or Home toggles flight, and
  Space stops movement, matching the official third-person
  bindings in `app_settings/key_bindings.xml`; Alt+Shift+S sits or stands, Alt+Shift+A stops the
  avatar's animations, Ctrl+R toggles always-run, and Ctrl+Shift+H (or World &gt; Teleport home)
  goes home, while World &gt; Set home to here writes the current position and heading through the
  HomeLocation capability (`AgentClient.SetHomeLocationAsync`); tapping a direction key twice quickly holds a temporary
  run (the official `AllowTapTapHoldRun`); M enters first-person mouselook and Escape (or M again)
  returns, with pointer motion turning the view and A/D strafing (on Windows the hidden pointer is
  recentred each move so the view keeps turning at a screen edge, and the eye follows the avatar's
  measured head height); first person keeps the official key map, so Alt+WASD/arrows still move the
  avatar instead of being consumed by the third-person camera bindings, and entering mouselook
  clears the world selection and closes any open context menu. Left-clicking an avatar or worn
  attachment takes the camera tool without painting a selection silhouette, and a right-click that
  hits neither an object nor a particle source opens no menu (the official empty-sky path).
  Holding Alt in mouselook switches the gun tool to the grab tool
  (`LLToolCompGun::handleHover`): the view stops turning, the pointer aims freely, and a left press
  grabs/touches the target; the grab keeps the view frozen until release even if Alt is released
  first. `/input action=mouselook` enters or leaves first person without the M key route, and input
  responses report `mouselookAltGrab`.
  While in mouselook the AgentUpdate HeadRotation carries the camera basis
  (`LLAgent::getHeadRotation`) rather than the body yaw, so head-attached objects aim with the view; a script that took the left mouse button receives the click as the
  `AGENT_CONTROL_ML_LBUTTON_DOWN/UP` (mouselook) or `AGENT_CONTROL_LBUTTON_DOWN/UP` control instead of a
  world selection, as the official `script_trigger_lbutton` does; a plain left click is touch-only by
  design: a disabled click action swallows the click, and every other typed click action
  (Sit/Pay/Buy/Open/Zoom) falls through to the grab/touch path, so a plain click never opens a
  dialog, purchases, or sits by accident; those actions are offered from the right-click context
  menu instead (this deliberately diverges from LLToolPie's left-click action routing), and the left button takes both a transparent and a visible surface pick,
  choosing by LLToolPie's priority list (transparent attachment, transparent actionable, visible
  attachment, visible actionable, otherwise transparent) so glass and alpha-masked surfaces stay
  clickable. Shift **or Ctrl** extends the selection; `CLICK_ACTION_IGNORE` objects are only
  click-through while the build toolbar/manipulator is closed; and hover uses the official cursor
  order (typed action, then physics on the part or its root without a CanMove requirement, then
  touch; HUDs show the hand, Disabled suppresses it), exposed as
  `frameLoop.hoverCursor`/`hoverObjectId`/`hoverIsLand` for diagnostics. Right clicks and hover use
  the visible pick and refuse transparent surfaces; `CLICK_ACTION_IGNORE` objects stay click-through
  until the build toolbar/manipulator opens. Otherwise a plain click on a physical or scripted
  object grabs it (the release touches it, and
  dragging moves it, with the viewer's tractor beam streaming dots from the avatar to the object).
  While the grab point is projected inside the left/right 20th of the viewport, the avatar turns (or
  the camera orbits when not following) at 30°/s, and grab updates are suppressed outside the
  official 24 px top / 6 px bottom vertical band (`frameLoop.grabAutoRotateDegrees` and
  `grabSuppressedUpdates` report the result);
  a left drag that does not grab steers the avatar's body once it passes the
  3 px drag threshold (the official arcball mouse steering: the pressed point fixes a rotation sphere
  around the avatar's vertical axis, the old and new mouse rays' sphere angles become a yaw delta that
  turns the body like `LLAgent::yaw` and is blocked while a script holds a yaw control, and the pressed
  point is marked with the 2 s destination dot; there is no pitch component, and a drag while the camera
  is focused on an object keeps that focus; diagnostics `renderer.frameLoop.cameraSteeringActive`/
  `cameraSteerTarget`/`cameraSteerClockwise` and `pointer` start/end events);
  the same throttled hover pick drives the tooltip: an object shows its name (with the official
  `L$price: ` prefix when for sale) or `(no name)`, an attachment resolves to its wearer, a resident
  shows their display name, and land shows `Land: parcel` / `Owner: owner` when `ShowLandHoverTip`
  is enabled (off by default). Object identity comes from RequestObjectPropertiesFamily, requested
  once per hovered object, and the click-through overlay beside the pointer refreshes twice a second
  so late names replace the placeholder; `GET /hover` returns the target and structured identity;
  a double click on land or an object runs the configured walk_to/teleport_to action (World preferences,
  default no action: walk to the clicked point with the client autopilot, or teleport within the region
  to it; a walk click on your own body targets 3 m ahead and a teleport to yourself or to an object with
  its own touch/click action is ignored, as the official does);
  an outgoing nearby chat line whose first space-delimited token matches an active gesture trigger starts
  that gesture and is sent with the token replaced by the gesture's replace text, and a gesture's stored
  function key triggers it and is consumed by the viewer (both outrank the chat-command and key bindings,
  as the official's tool/gesture ordering does);
  Ctrl+left grabs any object,
  Ctrl+Shift spins it and Ctrl alone drags it vertically, matching the viewer grab tool; while seated,
  A/D spin the camera
  around the avatar, W/S orbit it in and out and E/C pitch it (vehicle and script-grabbed controls still
  drive the avatar); the pointer turns into a hand over touchable or click-action objects and a move
  cursor over physical movable ones, and Enter reveals and focuses the nearby-chat bar docked at the
  bottom of the World tab (the bar is hidden until then; Enter there sends nearby chat and folds the
  bar away, Escape folds it away without sending, and F8 focuses the main Chat composer from any
  tab); pointer pitch is inverted by request in mouselook, flycam
  and drag-orbit (moving the pointer down raises the view), while yaw and dolly are unchanged;
  Alt+Shift+F toggles the free-fly camera, where W/S move, A/D truck, E/C rise and
  sink, the arrows yaw and pitch, Alt+arrows/WASD yaw and pitch, Ctrl+Alt+W/S pitch, Ctrl+Alt+Shift
  pans, the pointer looks, and Z or Escape returns to third person. Alt+arrows/WASD orbit, dolly and pitch
  the camera, Ctrl+Alt+W/S or Up/Down pitch it, and Ctrl+Alt+Shift+arrows/WASD pan it; the viewport takes
  keyboard focus when the tab opens, and text fields keep their normal typing behavior.
- Avatar name tags render the official status line above the display name: "Away", "Do Not Disturb" or
  "Away, Do Not Disturb", derived from the signaled ANIM_AGENT_AWAY / ANIM_AGENT_DO_NOT_DISTURB
  animations like `LLVOAvatar::idleUpdateNameTagText`, not from a message flag. Going away (the 300 s
  window-idle timer, or the diagnostics `away` input action) now also sends the away animation request
  and the AWAY control flag as `LLAgent::setAFK` does, so official viewers show our own "(Away)" tag and
  slump pose; this viewer's animated tag comes from the signaled set, but the built-in away animation
  asset itself is not fetchable from the grid (403), so our own avatar keeps its base pose. The resident's
  active group title (the avatar's `Title` name-value pair) is drawn between the status line and the name,
  matching the official `RenderGroupTitles = Always` default. Full ObjectUpdate name-value pairs are now
  retained by the scene tracker (they were parsed but dropped), and `GET /avatars` reports each avatar's
  `nameValues`; the simulator includes the `Title` pair in those updates (live: the self carried
  `Title=A`, and a peer holding the Bad Coders "Member" title rendered "Member" above its name).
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
optionally `?after=<sequence>&category=<name>&count=<n>`: `category` matches the event category and `count`
keeps only the most recent N matching entries, so a busy region's thousands of frame-hitch/streaming rows do
not bury the category under investigation), `/chat?count=<n>` (the open conversations with their recent
messages, drafts, unread counts and typing text, so an agent can verify what the GUI transcript actually
shows after a chat/gesture action), `/ui?name=<contains>&id=<automation-id-or-x:Name>&limit=<n>` (the main
window's visual tree with control type, automation name/id, x:Name, focus state, visibility, top-level
`bounds` in DIPs and TextBox/TextBlock `text`, plus the currently `focused` control — this is how an agent
finds and verifies UI elements such as the slim composer at ~34 DIP high without external UI Automation), `/animations` (per-avatar raw simulator-signaled animation sets
and the playback entries chosen from them, with the locally selected stand/walk/run base marked and the
packet reception counters; compare it when a pose looks wrong to tell a signaled animation such as a
custom AO or server-side fly asset from our speed heuristic. Each avatar also reports its incoming
`pointAt` target/offset/type and whether the editing-pose solve applied, with `status` naming the
failure reason), `/animesh` (the simulator's ObjectAnimation states joined with each object's scene
mesh — local id, position, skin joint count, skin-weight presence and vertex count — plus whether the
object is worn and its avatar, whether the renderer is currently skinning it, the palette joint count,
and the playback's signaled/loaded/loading animation counts so a missing asset is distinguishable from
a missing signal), `/animation?id=<uuid>` (loads one .anm through the viewer asset capability and
reports its header — base priority, duration, loop window, ease durations, the parsed `handPose` value
and name, joint count and per-joint rotation/position key counts — to separate a parser problem from
authored content; it also reports the LLKeyframeMotion `constraintCount`/`constraints` block — chain
length, type, source/target volume names, target type (ground/body), the `useTargetOffset` flag,
offsets, target direction, ease windows and the `resolvedChain` joint names derived from the source
collision volume — and the live solver applies those chains every avatar tick; `/animations`
reports each avatar's solved chains), `/skeleton?id=<avatar-uuid>` (the last fully composed skeleton pose: every joint's
world/local position, rotation and scale, plus the applied hand pose and any active point-at hint, so
animation, point-at and attachment-anchor problems can be inspected without a capture; omit `id` to
list the avatars with a captured pose), `/effects` (the received ViewerEffect spiral/beam rows in scene
coordinates with the renderer's live particle and vertex counts; `spawnEffect` adds one and the six
spiral-family types are rendered), `/lookat` (the retained LOOK_AT rows: avatar, target object (or
empty for a region-space position), attention type and whether the head motion is posing; pair it
with `/skeleton` to read the resulting mTorso/mNeck/mHead rotations), `/screenshot` (PNG), `/texture?id=<uuid>` (PNG for a loaded scene
texture), `/material?id=<uuid>` (the raw GLTF JSON of a PBR material asset, showing authored texture UUIDs,
factors and extensions — use it to tell a parser bug from authored content when a live PBR face looks wrong),
`/pathfinding?kind=linksets|characters` (RegionObjects/CharacterProperties rows: linkset use, land
impact, phantom/category, walkability A-D, position, or character CPU/horizontal/length/radius;
`available` reports whether the region granted RetrieveNavMeshSrc; the object menu's Show in entries
open the same data in a read-only window that marks the selection),
`/pbr?object=<uuid>&asset=1&codec=1` (per-face base PBR material ids, the blank-material flag, typed
override fields with the glTF alpha enum name (OPAQUE=0/BLEND=1/MASK=2), an `overrideOnlyFaces`
list, and, with `asset=1`, each face's raw glTF. With `codec=1` the endpoint loads the base asset,
applies the simulator override delta with `PbrMaterialMerge`, and returns `effectiveJson` — the
official-shaped override document produced by `PbrMaterialOverrideCodec` (epsilon-nudged defaults,
`ffffffff-…` cleared textures, `extras.override_alpha_mode`/`override_double_sided`), plus
`hasOverride`/`codecError`. This is the read path for the planned PBR editor and shows the
base-material gate that overrides require; the codec's encoder is the document the editor will send
back). The matching write action is
`POST /input {"action":"pbrOverride","objectId":"<uuid>","face":0,"json":"<gltf material>"}` (or
`"clear":true`, or `"materialId":"<asset uuid>"` to assign a base material), which validates the
document with the codec before sending `ModifyMaterialParams`
and returns the decoded fields; read the result back with `/pbr?codec=1`. The object editor's PBR
tab uses the same load/apply path.
`POST /input {"action":"shapeParams","objectId":"<uuid>","pathCutEnd":0.8,...}` is the matching
volume-parameter writer: fields use the editor's display units (cut/slice begin and end 0-1,
hollow 0-1, holeShape 0-3, twist degrees with the shape's 180°/360° maximum, taper, shear, scale
shown as top size/dimple/hole size for the selected shape, revolutions, skew, radius
offset) and any omitted field keeps the observed value, so one parameter can be changed per call.
It converts through `ObjectShapeParameterConversion` and sends `SetShapeParametersAsync`; the
response echoes the wire block plus `display` in editor units, and `/object?id=<uuid>` reads the
observed wire values back with a `shapeDisplay` block and its shape-dependent `scaleLabel`.
`/textures?limit=N&sort=bytes|demand|size|id&preview=1&resident=1&bucket=N` (texture residency
inspector: every scene-cache texture joined with its current demand bucket, GPU residency/uploaded dimension,
preview flag and byte counts, plus totals and a demand-bucket histogram; use `?preview=1` to find soft progressive
previews awaiting refinement and `?sort=demand` to see what the loader considers on-screen; buckets for textures
whose geometry was actually submitted last second come from the drawn projected size, and
`/status.loadTimeline.textureDemandDrawn` counts them),
`/avatarxml?id=<uuid>&write=1` (the avatar's appearance genepool XML — received visual-parameter
bytes by transmission index plus texture-entry faces; `write=1` saves it under the account logs
directory; `/input action=dumpAvatarXml` is the action form and the avatar/attachment menus' "Dump
XML" uses the same writer; the client has no LLVisualParam dictionary, so params carry index+u8, not
names/min/max),
`/avatars?limit=N&worn=1&complexity=1` (avatar render-state inspector: every scene avatar's tier — `self`/`full`/`impostor`/`proxy`/`none`,nearest first — with full-overlay batches/indices, impostor bake count and age, proxy vertices, worn-object count,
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
exactly what hover, dead reckoning and the self presentation moved), `/objects?limit=N&owned=1&worn=1&name=...`
(the region object list the Objects window shows: id, local id, name, owner id/name, `ownedBySelf`,
`wornBySelf`/`wornByOther`, clickable/sittable/takesMoney, distance and position; `owned=1` finds the agent's
own world roots — e.g. content to exercise the Put on/Attach menu — and `worn=1` the worn attachments;
`observed=1` abandons the radar's 300-row window and scans every observed object, adding `scripted`,
`attachmentPoint`, `parentLocalId`, the raw `flags`, `rotation` (x/y/z/w) and `scale` so an agent can
find owned or scripted content anywhere in the region and read the values the Edit window shows), `/parcel` (the agent's current parcel with its `flags`, `canBuild` (the same owner/group/
PF_ALLOW_CREATE_OBJECTS gate the Build menu uses) and `allowsCreateObjects` — protected infohub
parcels deny PF_ALLOW_CREATE_OBJECTS, which makes `createObject` time out rather than fail
explicitly),
`/scriptprompts` (the script dialogs and script-permission prompts currently waiting for an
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
`/objectinventory?id=<uuid>` (the object's task inventory through the same AIS-with-legacy-fallback
path the contents window uses: serial, each item's name/description/asset and creator ids, script
`running`/`faulted`/`runtime`, plus the `canOpen` verdict from `LLViewerObject::allowOpen` so the Open
click gate is testable without the UI),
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
`/batches?limit=N&sort=triangles|index|smallest&kind=static|self|remote|flexible` (the built world draw
batches — static cells, self/remote avatar
overlays and flexible prims — with material identity (texture, tint colour, texture scale/offset/rotation,
normal/specular maps), triangle/index counts, bounds and object ids, plus totals for
batch count, distinct and shared materials, tiny batches and batches without an object id, broken down per kind;
`smallest` lists the tiny batches first and `kind` narrows rows and totals to one mesh. Use it to explain
draw-call counts and find merge candidates; a large tiny-batch count under `kind=flexible` is usually
the Blend-slot tail (world-space alpha faces merge by material inside 8 m back-to-front sort buckets,
so remaining tiny batches are usually distinct materials or separate buckets), not a missing material
merge. Rows whose bounds or material carried NaN/infinity (for example a malformed attachment's
TextureEntry repeat) set `nonFinite` and report sanitized zeroes instead of failing the whole response;
the renderer clamps non-finite TextureEntry/glTF texture transforms to neutral values at material
conversion so those faces render with a valid UV transform rather than NaN UVs),
`/cells` (the active static mesh's per-cell storage: vertex/index/batch counts, packed-GPU vertex bytes,
4-byte pick tags, pick-object counts, legacy vertex arrays for the terrain base, and camera-tolerance
reuse state, with totals — the quickest audit of the packed-cell memory floor and cache reuse),
`/pick?x=<pixels>&y=<pixels>` (the nearest world or HUD hit at a viewport point without changing
selection: object id, region-space hit position, ray distance, face/ST/UV, the observed object's
local id/flags/name values, and each candidate mesh's own pick — static, avatar surface and hull,
remote avatar, flexible — so an agent can see which mesh won and why a click missed; `pickStats`
reports the static-cell pass's cells/batches/triangles tested and elapsed milliseconds, which exposes
whether the per-object pick table and distance pruning are doing their job, and
`skinResolveHits`/`skinResolveMisses`/`skinResolveLastMs` report the avatar overlay CPU skin resolves
(only batches whose culling sphere the ray reaches are skinned; a hit reuses the resolve for the same
overlay, palette version and ray); `x`/`y` are
viewport DIPs, whose size `/status.renderer.bounds` reports while `/screenshot` is in physical
pixels), `/camera` (the live camera state: eye/focus/up pose, avatar position and heading, orbit
angles, following or focused-object state with the tracked id, mouselook flags and the measured
`mouselookEyeHeight`, held keyboard camera input, the simulator's constraint plane, roll and the
Shift/Ctrl wheel height offsets), `/lights` (the scripted point/spot lights and reflection probes submitted for the scene, with
region-space positions, camera distances, cone/focus/falloff parameters and the spot/point shadow
capture state — use it to explain lighting and shadow-pass cost), `/frames?count=N` (the most recent N
rendered frames in chronological order: interval, render and per-stage milliseconds (`sceneMs`,
`skyMs`, `shadowMs`, `particleMs`, `meshUploadMs`/`textureUploadMs`/`uploadMs`, `postMs`, `hudMs`),
managed `allocatedBytes`, `visibleBatches`, `movingObjects` and the process gen0 count at each frame;
unlike the 600-frame percentiles this exposes periodic, phase-locked or collection-clustered 33 ms
frames, default 120, max 240). The main view's scene cost is split further into `sceneCullMs` (the
per-batch frustum/distance/pixel scan and transparent-list collection), `sceneOtherMs` (pass setup,
land-owners and water-copy passes, occlusion query issue), `sceneDrawMs` (DrawBatch submission),
`sceneSetupMs` (material uniforms, texture binds, model/skin and blend/cull state inside DrawBatch),
`sceneSubmitMs` (the `glDrawElements` calls themselves) and `sceneSortMs` (the transparent
back-to-front sort); the same last-frame split is under `/status.renderer.frameLoop`. Use it to tell
a draw-call-bound scene from a culling-bound one before changing renderer structure: on ANGLE, a
measured Ahern frame had scene 28.5 ms = submit 17.5 + setup 3.9 + cull 2.7 + other 3.9 + sort 0.1,
while the GPU scene stage was only 14.5 ms, so fewer draw calls (not cheaper uniforms) is the
effective lever),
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
`atmosphericHorizonColor`/`atmosphericSunHorizonColor`/`atmosphericZenithColor`; `current` is resolved
from the document actually driving the renderer — experience push, parcel or region — with
`activeSource`/`activeEnvironmentName`/`activeDocumentFrames`/`activeDocumentTracks` describing it,
while `region` and `parcel` still return those documents for comparison; `?position=0..1` resolves
an arbitrary day-cycle time for A/B captures), `/config`, `/health`, and `POST /input`. A route failure
that escapes the dispatcher answers HTTP 500 with `{error, type}` instead of closing the connection with
an empty body, so grid and protocol exceptions are agent-visible. `/events` also carries
`Trace` warnings and errors under the `trace` category — shader-compile fallbacks, renderer warnings and GL
problems reach an agent without a debugger or stderr capture; the listener deduplicates and rate-limits them,
and the `traceProbe` input action emits one synthetic warning as an end-to-end self-test. A world right-click
also records a `context-menu` event with the target object (or null), the focus point and the built menu items
with their enabled state and attachment point, flattened depth-first through nested submenus, so object/ground/sky
menus can be verified without UI Automation; the `contextMenu` input action returns the same flattened list for
any observed object id. Real pointer input is
recorded under the `pointer` category (hover samples at most once per second, every press/release/wheel notch
with the viewport-relative point, pointer type and event source); no `pointer` record while clicking means the
event never reached the viewport's hit-testing, not that picking failed. Child-region SimulatorFeatures
documents and ExtEnvironment day cycles are recorded under the `neighbor` category (parsed
AvatarHoverHeight/PBR-terrain/GLTF flags, physics shape types, material limits, and the environment's
name/default flag/day length/day offset/track count, or the failure code), so per-region feature and
environment support across a border can be read from `/events`; `RegionsClient.GetSimulatorFeatures(handle)`,
`GetHandshake(handle)` and `GetEnvironment(handle)` expose the same documents. `/status.scene` reports
`connectedRegions` (the current and child-agent grid cells, as `x`/`y`) and `neighbourTerrainPatches` (terrain
patches outside the active region's 0..(256/size) grid), `waterBodies` (how many connected-region water
quads the scene built), `neighbourWaterHeights` (each child handshake's water height; every connected
region renders its own water body at that height, while holes around the camera use the agent region's
height) and `regionTerrainMaterials` (how many child-region terrain materials the scene maps; each child
region's patches use its own handshake detail textures and height bands), so a border-rendering gap can be
told apart from a missing child connection, missing neighbour `LayerData`, or an unexpected water-height or
terrain-material difference. Frames that miss
vsync are recorded under the `frame-hitch` category (at most one per second) with the interval, render/scene/upload
milliseconds, GC gen0/1/2 and allocated-byte deltas since the previous reported hitch, visible batches, texture and
upload counters, and the animation-frame latency, so a hitch can be correlated with a collection or a streaming
upload instead of being inferred from a 600-frame average. Synthetic input actions are `selectWorld`,
`selectChat`, `press`, `move`, `release`, `wheel`, `key` (raises a real Avalonia key event on its source
control, so the window's tunnel handlers run first and the control's own KeyDown handlers run after —
the same path a focused control sees from real keyboard input; takes an Avalonia `key` name such as
`W`, `F12`, `D1`, `OemMinus`, `PageUp`, `down` defaulting to true, and the same `modifiers` string;
optional `sourceId`/`sourceName` retarget the event source to a control found through `/ui`, for
example `{"action":"key","key":"Enter","sourceId":"WorldChatComposer"}`, while the default source stays
the World viewport and a detached source falls back to the window; the response reports `handled` and
the resolved `source`), `uiFocus`
(focuses the first control matching `id` (automation id or x:Name) or `name`, returning whether focus
succeeded), `composer` (drives the main Chat composer: `text` sets `InputText`, `focus:true` focuses the
MessageComposer text box, `send:true` runs SendCommand; the response reports text/focused/canSend — pair
`text`+`focus` with the key action above to exercise the Enter tunnel path), `derender` (takes `id`
or `localId` and hides that object's observed linkset family client-side, or `clear:true` to restore
everything; the response and `/status.renderer.derenderedObjectCount` report the hidden count), `select` (selects world objects by `id` or `ids` array without a pointer pick; `add:true` extends/toggles the selection exactly like Shift+click, `clear:true` deselects everything; the response and `/status.renderer.selectedObjectIds`/`selectionRootCount` report the selected linkset roots — use it with `contextMenu.selection=true` to verify the combined/separate take menu), `edit` (opens the build-floater-style object editor for the current selection roots or an explicit `id`; returns the target, name, roots and selection count; the Object tab shows region-local position, roll/pitch/yaw degrees and size plus Locked, Physical, Temporary, Phantom, Show in search, Click to, Surface and shape; Features edits light and flexible paths; Texture loads and edits one face (texture UUID, RGBA, glow, fullbright, shiny, bump, mapping and transforms); Contents opens the task-inventory window; General edits name/description and shows identity; all fields disable without effective modify rights, and Apply sends MultipleObjectUpdate — a Shift selection applies the anchor's delta to every selected root), `openObjects` (opens the Nearby Objects browser so its Edit/Properties context menu and double-click editor can be driven through UI Automation), `transform` (applies an absolute linkset-root transform: `id` plus optional `x`/`y`/`z`, `rx`/`ry`/`rz` degrees or `sx`/`sy`/`sz`; an `ids` array applies the anchor's delta to a whole Shift selection; omitted groups keep the observed values; returns 200 with the confirmed snapshot fields or 409 with the library error, for example `ObjectNotOwned`), `contextMenu` (resolves the object right-click menu for an observed non-avatar `id` without opening the UI and returns the ordered entry list with actions, labels, enabled, checked state and `attachPoint` and `primitive`, flattened depth-first through nested submenus; add `selection:true` to feed the viewport's current multi-selection into the menu — use it to verify menu predicates from an agent), `scripts` (runs the Tools > Scripts bulk action on every scripted, modifiable part of every selected root: `op` is `reset`, `start` or `stop`; reports `parts`/`scripts`/`applied`/`failed` and the first `error`, e.g. `ObjectScriptNotModifiable`), `buildPrimitive` (runs the exact right-click Build leaf path: `x`/`y`/`z` is the surface point and `kind` one of the 13 build shapes; returns the new `id` or 409 on failure), `createObject` (agent fixture setup: rezzes an owned prim of `kind` (default Cube) at optional `x`/`y`/`z` (default two metres in front of the avatar) through a Raycast from above; optional `script` creates an enabled task script inside it and returns the new `id`/`scriptId` — the region still enforces build rights, so check `/parcel` first), `orbit`, `zoom`, `resetCamera`, `focusCamera`
(takes region-space `x`/`y`/`z` and re-centres the orbit camera there, which frames a peer avatar
without driving the UI), `cameraPose` (takes region-space `eyeX`/`eyeY`/`eyeZ` and
`focusX`/`focusY`/`focusZ` and places the eye and focus directly, bypassing avatar follow and orbit
smoothing — use it for repeatable captures from viewpoints the UI cannot reach), `fieldOfView` (sets
the camera FOV without the keyboard: `degrees` sets the main camera angle, `flycamDegrees` the free
camera angle, `multiplier` scales the main angle, or `reset:true` restores 60°; responses and
`/status.camera` report the requested and active angles plus `fieldOfViewDegrees`/
`effectiveFieldOfViewDegrees` on the input response, where effective is after the viewport's
aspect-ratio clamp), `look` (resolves an object `id` or `localId` to its live posed attachment or
composed linkset position and focuses the camera there; avatars aim 1.4 m above their root, so an agent
can frame any object or avatar in one call), `touchObject` (sends the real click/touch a script
receives to an object `id` or `localId` without picking it on screen — use it to drive gift boxes,
vendors and scripted click handlers that hold content not standing in the region), `teleport` (within
the current region; region-local
`x`/`y`/`z`), `teleportRegion` (cross-region verification: `gridX`/`gridY` are region grid indices
as shown on the map, `positionX`/`positionY`/`positionZ` are region-local metres, optional
`lookAtX`/`lookAtY`/`lookAtZ`; waits for the TeleportFinish handoff and reports the entered region),
`teleportRegionByName` (the same teleport but taking a plain `name`, resolved through the viewer's
ordinary map name lookup with the same `positionX`/`positionY`/`positionZ` and `lookAt` fields, so an
agent can reach named public content without knowing its grid coordinates),
`hitTest` (takes viewport-relative `x`/`y` and reports what Avalonia's hit testing returns: hit
control type/name, whether it is the 3D viewport, its ancestors, the viewport's
`IsHitTestVisible`/enabled/bounds origin and every visual at the point — use it when a real mouse
click does not reach the world), `turn`,
`walk`, `stopWalking`, `stand`, `pickAvatar`, `pointShadows`, `spotShadows`, `directionalShadows`, `terrainDebug`,
`bloom`, `tonemap` (with `enabled`, plus optional `mode` — 1 = ACES Hill (the official mix-0.7 fit),
2 = Khronos Neutral — `exposure` 0.05–8 and `mix` 0–1; renders the scene to an RGBA16F target,
switches the world/sky shaders to linear output and applies exposure + tonemap + sRGB in the post
pass, falling back to the LDR target when the GPU rejects RGBA16F; the same state is persisted by
the Preferences > World "Use HDR tone mapping" checkbox, and `frameLoop.hdrTonemapRequested`/
`hdrSceneActive`/`tonemapMode`/`tonemapExposure`/`tonemapMix` report it; HDR also enables dynamic
eye adaptation — an 8x8 centre-window luminance average drives a temporally smoothed 1x1 exposure
map between `1/(sqrt(2.2)*2)` and `sqrt(2.2)*2`, matching the official exposureF.glsl range, and
`frameLoop.autoExposureActive` plus the on-demand `exposure` action (`{active, value}`, a
render-thread 1x1 readback) report it), `cas` (with `enabled` and optional `sharpness` 0–1,
default 0.4; AMD FidelityFX contrast-adaptive sharpening after the HDR tone map, matching the
official `RenderCASSharpness`: the tone-map pass writes linear colour to an RGBA16F intermediate,
CAS sharpens a 3x3 neighbourhood with the `CAS_BETTER_DIAGONALS`/`CAS_SLOW` weights and then
applies `linear_to_srgb`; only active while HDR tone mapping is on, as in the official `hdr`
branch; persisted by the Preferences > World "Sharpening (HDR post)" choice and reported as
`frameLoop.casSharpness`/`casActive`), `antiAliasing` (with `mode` `none`/`fxaa`/`smaa` or 0/1/2;
the official `RenderFSAAType`. FXAA is the single-pass post filter this client has always used.
SMAA runs the official three-pass chain — edge detection, blending weights from the embedded
160x560 area and 64x16 search tables, and neighborhood blending — on the tone-mapped LDR image
(after CAS when sharpening is on), and disables the post shader's FXAA branch. Persisted by
Preferences > World "Anti-aliasing" and reported as `meshBuilds.antiAliasing.mode`/`value`/
`smaaAvailable`/`smaaProgramsCompiled`; a context that cannot compile the SMAA programs or targets
falls back to FXAA), `antiAliasingDebug` (with `mode` `off`/`edges`/`blend` or 0/1/2, session-only;
presents the SMAA edge-detect buffer as white edges, or the blend-weight buffer as R=horizontal/
G=vertical, instead of the final image — use it to verify the pass is finding geometry edges and
producing sensible weights; only visible while SMAA is active, and `meshBuilds.antiAliasing.debugMode`
reports it), `dof` (with `enabled`; the official `RenderDepthOfField` post chain — a
circle-of-confusion map from the scene depth, a circular bokeh blur and a combine pass focused on
the camera focus point. Optional `focus` (metres), `autoFocus` (default true; set false to pin
`focus`), `fnumber`, `focalLength` (mm), `maxCof` (pixels), `resScale` (0.25–1) and `debug` (show
the CoC map). Persisted by Preferences > World "Use depth of field" and reported as
`frameLoop.dof` with the effective focus/lens parameters), `ssr` (with `enabled`, optional
`occlusionGuard`; the official `RenderScreenSpaceReflections` — glossy surfaces march the previous
frame's HDR colour and linear depth, packed into one RGBA16F copy taken at the start of the post chain.
Needs the HDR scene target; persisted by Preferences > World "Use screen-space reflections" and reported
as `renderer.draw.screenSpaceReflections`. `occlusionGuard:false` traces every forward fragment, including
ones the previous frame showed hidden), `samplerBenchmark` (no arguments; times zero-area draws after a
texture change in programs with 1/4/8/14 active samplers and reports `renderer.draw.samplerBenchmark` —
the per-draw driver cost grows with the active sampler count), `hud` (with `enabled`; hides the worn HUD overlay so world captures are not covered by HUD
panels — the fixture's checker HUD sits in the top-left corner, and the toggle removes it entirely),
`hoverText` (with
`enabled`; A/Bs the llSetText hover-text pass, which draws each object's Text in its TextColor above
the object using LLViewerObject::updateText's scale.z*0.6 anchor and LLHUDText's 8 m/4 m fade),
`chatBubbles` (with `enabled`; A/Bs the nearby-chat bubble pass above avatars — bubbles use the
same black-outlined text texture path as hover text, expire after 24 s and show "..." while the
speaker types), `nameTagDepth` (with `enabled`, default true; A/Bs the official HUD depth test for
name tags and hover text — with `enabled:false` tags draw through walls, terrain and bodies, which
makes occlusion changes comparable in captures; tags below the water render over it like
`NametagOverWater`), `lookAt` (injects or clears a LOOK_AT row locally without a simulator round
trip: `avatar` = source UUID, optional `targetId` + object-local `x`/`y`/`z`, or a region-space
`x`/`y`/`z` when no target object; `type` is the ELookAtType byte (default 8 = focus) and
`clear:true` drops the row and eases the head back; verify the result with `/lookat` and
`/skeleton?id=`), `avatarCloud` (forces the loading-cloud state for one avatar with `avatar` and
`enabled:true`, or a loaded body with `enabled:false`, without waiting for real appearance data;
`/avatars` rows report `clouded`, and the name tag gains the official "Loading" word),
`banLines` (injects a synthetic parcel-collision wall set for offline/live visual checks: `mode` =
`blocked` (yellow, 50 m), `pass` (green, for a pass-selling parcel) or `banned` (yellow, 5000 m),
with `cellX`/`cellY`/`cellWidth`/`cellHeight` in 4 m cells around the avatar, or `clear:true`;
`/status.renderer.frameLoop.banLineVisible/banLineSegments/banLineVertices` confirm the pass. Real
simulator collision replies drive the same renderer for ten seconds after a collision),
`propertyLines` (the official ShowPropertyLines view toggle: ownership-coloured parcel boundary
ribbons that follow the loaded terrain, ported from `LLViewerParcelOverlay::renderPropertyLines` —
green self, cyan group, red other, orange for sale, purple auction, `PropertyColor*` 0.4 alpha. The
source cells come from ParcelOverlay chunks; the library snapshot now exposes `Cells`,
`CellsPerEdge` and a per-chunk `Revision`. Set `enabled`, and read
`/status.renderer.showPropertyLines`, `propertyLineOverlayAvailable/Revision/Chunks`,
`propertyLineVertices/Indices/Groups`. The `parcelOverlay` action seeds a synthetic self/group/
for-sale block around the avatar (`cellX`/`cellY`, `clear:true`) so the pass is testable offline;
the World-tab **Property lines** toggle drives the same persisted `WorldShowPropertyLines` setting),
`parcelOwners` (the official ShowParcelOwners view toggle: tints terrain with the ParcelOverlay
ownership image, `LLDrawPoolTerrain::hilightParcelOwners` -> `LLViewerParcelOverlay::
updateOverlayTexture`. `WorldParcelOwnershipTexture` builds the 64x64 RGBA image with the same
PropertyColor* palette and transparent public land; the pass samples it in region space over the
already-built terrain batches with a small camera pull, depth LEQUAL and alphablending. Set
`enabled`; status adds `showParcelOwners`, `parcelOwnersTextureReady`,
`parcelOwnersTerrainBatches`, `parcelOwnersOverlayRevision`, and the World-tab **Land owners**
toggle drives the persisted `WorldShowParcelOwners` setting; the `parcelOverlay` seed makes it
testable offline),
`beacon` (LLViewerObjectList::addDebugBeacon markers: a depth-disabled 25%-alpha 2 m X/Y cross and
50 m Z line, plus the depth-tested 0.5 m cross and 0.1 m cube, with an HUD label. Give region-local
`x`/`y`/`z`, or `objectId` of an observed non-attachment; optional `label`, `color`/`textColor` as
`RRGGBB` or `RRGGBBAA`, `width` in pixels (default 6), `seconds` expiry (default 30, 0 = until
cleared), or `clear:true`. Calls append; read back `beacon.count` and
`/status.renderer.frameLoop.debugBeaconReady/debugBeaconCount/debugBeaconVertices/debugBeaconMin/
debugBeaconMax/debugBeaconCrispNdcMin/debugBeaconCrispNdcMax`. The pathfinding window's **Show
beacons** checkbox feeds the same overlay for its matched rows),
`showBeacons` (opens the Beacons window from the View menu or Ctrl+Alt+Shift+N),
`beaconCategories` (headless control of the Beacons window categories: `enabled`, `physical`,
`scripted`, `touch`, `sound`, `particles`, `media`, `width` 1-16 and `highlights`; omitted fields
keep their value, `clear:true` hides the overlay. The window scans `Objects.GetObserved()` once per
world tick and draws the official colours — green physical, red scripted/touch-only, white media,
light-blue particles, yellow sound. Scripted/touch mark roots only; physical/media/particle/sound
include linkset children at composed region positions, while avatars and worn attachments are
skipped. Beacons render only while the window is open, matching `instanceVisible("beacons")`.
**Highlights** paints the matching faces with the official 50%-alpha red fill
(`pipeline.cpp` renderHighlights -> `LLFace::renderSelected`), reusing the selection geometry
extractor and shader; the nearest 128 objects keep the pass bounded. The extractor's static cache
is keyed by the mesh-upload serial (not the region generation, which survives streaming rebuilds)
and pre-filters cells by their pick tables, so highlights refresh after every whole-mesh or
incremental cell build instead of staying pinned to an early partial mesh. The response returns the
scan count, up to 32 positions, `highlights`, `highlightObjects`/`highlightIndices` and the viewport
count; status adds `debugBeaconRenderedCount/DroppedCount/CulledByDistance/CulledByFrustum/DrawGroups/
BuildMs/DrawMs` and `categoryHighlightObjects/categoryHighlightIndices/
categoryHighlightStaticExtractions` (the last advances whenever a static upload forces a fresh
extraction). Only the nearest 256 visible markers are built and colours are batched into one draw
per colour/pass, so a 700-scripted-object view stays at two draws),
`skyBeacons` (the Beacons window's "Show direction to: Sun / Moon" checkboxes, porting
`LLSky::addSunMoonBeacons` / `renderSunMoonBeacons`: a 50 m line from the agent position along the
current sky sun or moon direction, with a 0.5 m three-axis cross at the agent and a 2 m cross at the
end, drawn depth-disabled in screen-space ribbons at the official half-alpha colours — sun
`(1, 0.5, 0, 0.25)`, moon `(1, 0, 0.8, 0.25)`. Set `sun` and/or `moon` (omitted fields keep their
value); both persist as `WorldSunBeacon`/`WorldMoonBeacon` (official `sunbeacon`/`moonbeacon`) and
render independently of whether the Beacons window is open. Status:
`/status.renderer.frameLoop.showSunBeacon/showMoonBeacon/skyBeaconEnabled/skyBeaconVertices/
skyBeaconGroups/skyBeaconSunDirection/skyBeaconMoonDirection`),
`showObjectProperties` (opens the in-world Object properties window for `id`),
`setObjectPermission` (`id`, `field` = `owner`/`group`/`everyone`/`nextOwner`, `permissions` =
comma-separated `move`/`copy`/`modify`/`transfer`, `enabled` default true; returns
`permission.updated/error`). The library now accepts an attachment's linkset root (parented to the
avatar) for `ObjectPermissions`, while still rejecting child prims; a no-modify freebie attachment
still gets its change ignored by the simulator and the library reports
`ObjectPermissionsReadbackTimeout`),
`setObjectSale` (`id`, `type` = `notForSale`/`original`/`copy`/`contents`, `price` ≥ 0; sends
ObjectSaleInfo and returns `sale.updated/error`. The library requires self-ownership, modify and a
root object, and rewrites the linkset's Buy/Touch click actions when the for-sale state flips),
`hoverTips` (with `enabled`, default true — the mouse-over tooltip: object name with the official
`L$price: ` prefix for for-sale items or `(no name)`, resident name for avatars and attachments, and
`Land: name` / `Owner: owner` for land; `land` enables land tips, which default off like
`ShowLandHoverTip`. Object identity is fetched with RequestObjectPropertiesFamily once per hovered
object and the open tooltip refreshes twice a second, so a late name replaces the placeholder;
verify the text and structured fields with `GET /hover`),
`chatBubble` (injects one live bubble for a capture: `avatar` = resident UUID,
`text`), `say` (sends nearby chat as the signed-in resident: `text`, optional `kind` =
`normal`/`whisper`/`shout`; pair it with a second viewer to verify chat and bubble delivery),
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
`renderPumpIntervalMs` report the state; `frameLoop.attached`, `renderedFrames`,
`renderTimerRunning`, `topLevelKind`, `topLevelHandlePresent` and `userInteractive` are the first
things to read if `/status.renderer.status` says "3D initializing" — the offline fixture starts on the
Chat tab, so the viewport only attaches after `{"action":"selectWorld"}`, and a `renderer` event fires
once if no frame arrives within 10 s), `impostors` (with `enabled`, switches the farthest `limit` remote avatars — default 4 —
beyond `minimumDistance` metres — default 18 — to a baked camera-facing card instead of their full skinned
batches; the tier is on by default and this action overrides it for A/B runs; a candidate keeps its full
geometry until its first bake lands (a card is not created until the avatar has drawable overlay batches),
cards are rebaked on a distance-scaled period
(roughly 0.45-1 s) and immediately after a >4° view turn or >0.3 m avatar move, with a 0.2 s global
bake floor, and the farthest `limit` candidates form the active set with ±2-rank hysteresis so small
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
`defaultProbe` (with `enabled`; A/Bs the camera-following default reflection probe that supplies the
environment and ambient where no region reflection probe is bound; `frameLoop.defaultProbe` reports
`enabled`/`ready`/`mipReady`/`face`/`captures`/`pending`),
`probeIrradiance` (with `enabled`, default true; A/Bs the cosine convolution that overwrites captured
probe cubes' top mips with diffuse irradiance. Toggling only affects the next capture, so post
`recaptureProbes` after switching for a meaningful A/B; `frameLoop.probeIrradiance` reports
`enabled`/`available`/`programCompiled`/`updates`/`lastMs`),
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
`environmentPush` (drives the experience-push path without a script: `pushAction` clear/full/partial,
optional `transitionSeconds` (default 5), `settings` as an LLSD-notation sky/water map for partial pushes,
and `assetId` for a full settings-asset push; `environmentSource`/`environmentName` on `/status` show the
result), `experiencePermission` (simulates the local experience permission pump with `experience` and
`permission` = Allow/Block/Forget: blocking clears a matching pushed environment instantly, forgetting
over one second; it does not write the grid),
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
`cloudModel` (`mode` 0 = the default authored cloud_id/procedural smoothstep, 1 = the official
`cloudsF.glsl` density model on the sky box's per-face UV, 2 = the density model on a perspective
ground-plane UV for A/B comparison; `/status.renderer.cloudModel` reports the active mode),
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
`spawnEffect` injects a received viewer-effect trail into the renderer without another avatar: `kind` is
`point`, `beam`, `sphere`, `spiral` or `edit`; `source`/`target` are UUIDs resolved from the scene
(including the self avatar); `position` is a region-local `[x,y,z]` for effects with no source object;
and `r`/`g`/`b`/`a` are 0–255. `GET /effects` shows the active rows plus `viewerEffectParticles` and
`viewerEffectVertices` from `/status.renderer.frameLoop`. `away` takes `{"enabled":true|false}` and runs
`LLAgent::setAFK`/`clearAFK` (AWAY control plus the ANIM_AGENT_AWAY start/stop) without waiting for the
300 s idle timer; pair it with `/animations` and the `gui-peer-away` live fixture (which steps aside and
goes AFK for 30 s) to verify the name-tag status line.
`pointAt` broadcasts the selection/grab hint through the simulator for another viewer to observe:
`objectId` (or `target`) is the scene object, `x`/`y`/`z` are the object-local offset, `grab: true`
uses the drag variant, and an absent/empty objectId clears it; the response reports the stable
`effectId`. Pair it with the `gui-peer-pointat` live fixture (`--target <avatar-uuid>` selects whose
rows to assert) to verify the target row and the clear row.
`resetSkeleton` runs the avatar menu's skeleton recovery for `objectId`/`target` (default: self);
`animations: true` also stops/restarts the motions. Pair it with the `gui-peer-reset` live fixture to
observe the type-19 row on another viewer.
`reloadAvatar` runs the menu's Reload Avatar for `objectId` (self is refused): it drops the resident's
baked and attachment textures from the scene/asset caches, re-queues them and rebuilds the body; the
`avatar-reload` event reports the object/texture counts.
`playAnimation` and `stopAnimation` (`id` = animation asset UUID) queue the same AgentAnimation
start/stop the animation window uses and wait for the simulator's echoed state; the response reports
the signaled animation count. `stopAllAnimations` stops every signaled self animation like the avatar
menu's Stop animations (without revoking region permissions). This drives content playback from the
CLI — e.g. the built-in constrained stand variants `370f3a20-…` (stand_2) and `42b46214-…` (stand_3)
— and pairs with `/animation?id=` to compare parsed constraint data with the rendered pose.
`teleportLocal` teleports within the current region (`x`/`y`/`z`) through
`MovementClient.TeleportWithinRegionAsync` so an agent can explore a region's content without a remote
teleport.
`activateWindow` brings the viewer window to the foreground; the renderer presents at 4 FPS while the
window is inactive, so live frame-rate and input-focus measurements need it.
`press` and `move` accept a `modifiers` string, for example `"Alt, Control"`, to exercise picked-point
camera controls; `press` also accepts `clickCount: 2` to replay the second click of a double click, which
runs the configured `doubleClickAction` (`mode` 0 none / 1 walk / 2 teleport, the same setting as the
World preferences) and reports `lastClickAction` `WalkTo`/`TeleportTo`/`TeleportToIgnored`;
`navigateMarker` shows the walk destination dot at `x`/`y`/`z` region coordinates (or clears it with
`{"clear":true}`), `zoomObject` with `id=<uuid>` frames an object exactly like the Zoom menu action
(resolved world transform, official bounding-box distance), and `recaptureProbes` forces the
reflection-probe cubemaps to recapture in the current
frame state (`frameLoop.probeCapturesPending` reaches zero when the incremental six-faces-per-probe capture
finishes). `release` runs
the same release path as a real pointer, ending an injected object grab
(ObjectDeGrab) and script click. The `press`/`move`/`release` responses report `objectGrabActive`, the
`grabRejection` reason when a grab did not start (`no-pick`, `hud`, `avatar`, `attachment`,
`not-grabbable`, `other-region`, `root-missing`, …), `grabCursorKind`
(`ActiveCenter`/`NonPhysical`/`Locked` while a grab runs), `dragCursorLocked` for the hidden
recentered grab/camera-drag cursor, `grabFailureCursor` for the held NO cursor after a grab on empty
space, and `lastClickAction` from the click-action routing. Injected `move` events carry logical
positions and deliberately bypass the raw OS cursor path, so automation can drag a locked grab or
camera drag without moving the physical cursor; real pointer input still uses the recentered raw
deltas.
Camera status includes the rendered `eye`, `focus`, `focusDistance`, and
`followingAvatar` state; `distance` retains the avatar-follow zoom setting.
`pickAvatar` tests
the avatars alone, which is useful when an attachment or transparent object intercepts a normal click.
Avatars are picked like LLVOAvatar::lineSegmentIntersect: the ray against each avatar's 26 collision volumes
(posed skeleton, presented root), never against the body or rigged meshes (pick_rigged is false); only rigid
attachments are mesh-picked, and they keep the pick when within 0.1 m behind the volume hit
(ATTACHMENT_OVERRIDE_DIST). In `/pick`, `avatarHull` is the volume hit and `avatarSurface`/`remoteAvatar` are
rigid-attachment surface hits. Screenshots are raw framebuffer captures at the viewport's device resolution.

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
  `/status.renderer.stagesAverage` (mean CPU per stage; `stageSamples` says how many frames it covers),
  `/status.runtime.window` (allocated bytes/s and gen0/1/2),
  and `GET /frames?count=240` (ordered intervals with every CPU stage, upload split, allocated bytes,
  visible batches, moving-object count and the gen0 count per frame). `/events` carries a `frame-hitch`
  entry for every missed vsync (throttled to one per second) with the GC
  and upload deltas since the previous one. Do not measure pacing with `gpuTiming` enabled: query result reads stall
  ANGLE and can lock the view to 30 FPS. The `benchmark` action resets, orbits for `seconds` and returns the same
  data in one call. When particles dominate, `/status.renderer.frameLoop` splits the frame into
  `particleUpdateMilliseconds` (simulator), `particleCollectMilliseconds` (grouping and distance),
  `particleVertexMilliseconds` (depth sort + billboard/beam/ribbon geometry), `particleSubmitMilliseconds`
  (buffer upload and draw submission) and `particleDrawMilliseconds` (the whole stage).
- **Why are some frames 33 ms when rendering is cheap?** Check `/status.renderer.frameLoop`. An
  `animationFrameIntervalMilliseconds` above 20 with a tiny `animationFrameCallbackMilliseconds` and a small
  `frameTiming.AverageRenderMs` means the Avalonia compositor cadence dropped to 30 Hz, not a renderer cost; the
  `frames` timeline shows the bistable 16.7/33.3 ms runs. `renderGapMilliseconds` is the smoothed time from
  the end of one render callback to the start of the next: roughly one display period (16.7 ms at 60 Hz) with an
  over-budget render means the next frame missed a vsync and is waiting for the following one, while a large gap
  with a short render points at non-render UI work. The `renderPump` action can break a lock but stays a manual
  probe; `frameCap` values of 57/58 make pacing worse because their target exceeds a 60 Hz vsync. Dynamic resolution
  (`renderResolutionScale` in the same block; `dynamicRenderScaleAdjustments` counts the steps) is GPU-aware: while it
  is active and EXT_disjoint_timer_query exists, a ring of four whole-frame GL_TIME_ELAPSED queries is read three
  frames late without waiting (disjoint results are dropped; with the `gpuTiming` stage queries on, their per-frame sum
  is used instead because timer queries cannot nest). `World/DynamicResolutionController` targets 85% of the frame
  budget (frame cap, else 60 Hz) from an EMA of GPU ms with a scale-squared cost model, quantized to 0.05 levels in
  [0.5, 1.0]: down at most one level per 250 ms, up one level only after the predicted cost has stayed under 90% of
  the budget for a second, and never down while CPU-bound (CPU render over budget, GPU under 80% of it). Each level
  change reallocates the scene target, which the quantization and rate limits keep rare. Without fresh GPU results
  for a second it falls back to the original CPU stage heuristic (driven by `dynamicRenderStageMilliseconds`, not the
  frame interval, so a cadence lock does not shrink the scale). `/status` `renderer.dynamicResolution` reports scale,
  target, mode, reason, gpu source and smoothed GPU/CPU ms; `POST /input {"action":"dynamicResolution",
  "enabled":true}` overrides the saved setting for the session (`"clear":true` reverts, `"source":"cpu"` pins the
  fallback, `"targetFps":60` sets the budget).
- **How do I test a persisted preference without touching my saved settings?** Launch the Debug viewer with
  `LIBFOPSLOP_VIEWER_TEST_SETTINGS=<path>`; the viewer loads and saves that file instead of
  `%LOCALAPPDATA%\LibFopSLop\viewer\settings.json` and deletes it on exit. The on-disk format is camelCase (for
  example `"worldDynamicRenderResolution": true`); the loader also accepts PascalCase, so hand-written diagnostic
  files in either spelling work.
- **How do I drive a live GUI session without typing credentials?** Debug builds auto-login when
  `LIBFOPSLOP_VIEWER_TEST_USER`, `LIBFOPSLOP_VIEWER_TEST_DIGEST` (base64 of the 16-byte legacy MD5 credential
  digest) and optionally `LIBFOPSLOP_VIEWER_TEST_START` are set (`App.TryAutoLogin`). The digest is
  password-equivalent and is fed through `LoginCredential.FromDigest`; feeding it to the normal login form instead
  would hash it a second time and the grid answers `LoginRejected`. The local smoke-credential file stores
  DPAPI-protected digests (not plaintext), so decrypt it in memory and pass the bytes — `agent-temp/start-live-viewer.ps1`
  does exactly that against the first smoke client.
- **How do I test gesture input without the UI?** `POST /input {"action":"gestureRefresh"}` then poll
  `GET /gestures` until `loaded` is true. `{"action":"gesture","selector":"<name|trigger|index|uuid>","fromKey":false}`
  plays one, `{"action":"gestureKey","key":<stored byte>,"mask":<0-7>}` presses a stored key (`release:true`
  unblocks a key-release wait), and `{"action":"sendChat","text":"<trigger> hello"}` drives the composer's
  chat-trigger rewrite. Stored keys use the official KEY codes: F1–F12 are 0xA1–0xAC, letters/digits are
  ASCII, and 0xFF (`KEY_NONE`) means no key; the mask is Ctrl 1 / Alt 2 / Shift 4. The `gesture` event
  category records loads, trigger fires, key fires and playback starts.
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
  `proxy`, `none`), `clouded` (the appearance is incomplete, so the loading cloud replaces the body; `tier` is then
  `none`), full-overlay batch/index counts, impostor bake age and proxy vertex count. Forcing `clouded` with the
  `avatarCloud` action is the fastest way to check the cloud and its "Loading" tag line. Use it to verify LOD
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
  Static prim/sculpt batches also report `textureTransformBaked`: the legacy base-texture scale/offset/rotation is
  baked into UV0 at build time (the authored surface coordinate moves to UV1 and picking reports it as
  llDetectedTouchST), so faces that share a texture and the remaining material state merge into one draw even when
  their texture repeats differ. Blended faces bake the same way; the world-space 8 m sort bucket keeps a merged
  transparent batch locally ordered. Materials with extra maps or planar/animated transforms, water and terrain
  keep their transform live and stay separate.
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
- **One-line diagnostics CLI.** `tools/sl.ps1` wraps the diagnostics server for terminal/agent use:
  `status [dot.path]` (e.g. `status renderer.frameTiming.AverageIntervalMs`), `get <endpoint> [path]`,
  `do <action> key=value ...` (values are typed automatically; numbers, `true`/`false` and raw
  `{json}`/`[json]` embed correctly), `key key=W down=true`, `wait <path> <op> <value> [-Timeout s]`
  (poll until a status value matches — ideal for "wait until connected/frame attached/probes idle"),
  `events [-Category x] [-Count n] [-After seq] [-Follow]`, `perf [-Seconds n] [-GpuTiming] [-Json]`
  (selects World, activates the window, resets the timing window, samples and prints FPS,
  percentiles, CPU stages and — with GPU timer queries — GPU stages), `doctor [-Json]` (one-shot
  health check of the connection, renderer attachment, render errors, upload failures, scene counts
  and animesh states; exits 1 on failure), `watch <dot.path> [-Timeout s]` (print a status value
  whenever it changes, for state-machine debugging), and `shot <file>`. It defaults to the live
  viewer port 18767; pass `-Port 18766` for the fixture. Exit codes: 0 success, 1 wait timeout or
  failed doctor check, 2 request/usage failure. Example:
  `tools/sl.ps1 do teleportRegionByName name=Zoobyland positionX=141 positionY=123 positionZ=21` then
  `tools/sl.ps1 wait renderer.frameLoop.attached eq true` and `tools/sl.ps1 perf -GpuTiming`.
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
  the fixture's `default`, `water`, `mask`, `hud`, `reflection` (raw planar reflection) and `beam` (tractor
  beam during a Control+grab) views with fixed camera poses, a frozen clock and particles disabled, then compares
  them pixel-by-pixel with the baselines in `agent-temp/render-baseline`. `-UpdateBaseline` accepts the current
  output, `-Views` picks a subset, `-QualityLevel` pins the quality preset (default 2 = High: the reflection view
  and the wall's mirror probe only exist at level 2+; the harness asserts the tier took effect before capturing),
  and `-MeanTolerance`/`-ChangedTolerance` tune the pass rule. A per-view warm-up pass plus a wait for two planar
  reflection captures since the camera change make the views byte-identical across consecutive runs in the
  fixture; before capturing, the harness also freezes the clock and forces a reflection-probe recapture
  (`recaptureProbes`, waiting for `frameLoop.probeCapturesPending` to reach zero and for the frozen flexible
  rebuild to settle), because the probe cubemaps the water reflects are otherwise captured over the first
  start-up frames at whatever animation phase the frame timing produces. On the frozen clock the
  directional-shadow cascades also refresh continuously (swapping a dynamic mesh — flexible prims,
  self/remote avatar overlays — marks them dirty), so a capture never inherits a shadow map cached from an
  earlier camera or animation pose; that cache was the root cause of the two-state regression that made
  sessions disagree by ~5 % of the water view. Each view may still define an optional `<view>-alt.png`
  accepted baseline for future bimodal cases. The pinned tier
  is part of the baseline definition, so changing `-QualityLevel` invalidates every baseline.
- **Per-view frame-pacing benchmark.** Against the same running fixture,
  `tools/render-view-benchmark.ps1 -BaseUrl http://127.0.0.1:18766` measures the regression cameras
  (`default`, `water`, `reflection`, `beam`) with the quality tier pinned: it activates the window
  (the renderer presents at a reduced rate when inactive), warms up each view, waits for probe
  captures, static-cell uploads and queued textures to reach zero, freezes the clock, resets the
  performance window, then records `frameTiming` (average/p50/p95/p99/hitches), `stagesAverage` and
  the mesh-build counters into a table and `agent-temp/render-benchmark.json`. `-Compare <previous>`
  prints per-view interval deltas and fails beyond `-MaxRegressionPercent` (default 30; the reflection
  view re-renders scene into its planar target every 8th frame, so compare whole runs rather than
  isolated windows). `-GpuTiming` enables `EXT_disjoint_timer_query` through the runtime `gpuTiming`
  action (no restart or environment variable needed) and adds a GPU stage table plus
  `gpuSceneMs`/`gpuShadowMs`/`gpuSpotShadowMs`/`gpuPostMs` fields to the JSON — use it to tell a
  CPU-submission frame from a GPU-bound one. `resetPerformance` starts a fresh window, and
  `renderer.gpuStagesAverage` gives per-stage means over that window; prefer it over the
  instantaneous `renderer.gpuStages` (and the `sample.gpuStages` returned by the `benchmark` action)
  for effect-by-effect A/Bs, since single samples are dominated by scene streaming. `tools/benchmark-world-fixture.ps1` and
  `tools/benchmark-live.ps1` remain the self-contained single-scene benchmarks (density fixture and
  live region respectively).
- **Which lights and shadows are active?** `/lights` lists the scripted point/spot light candidates (up to 256,
  nearest to the build camera first), reflection probes and the point/spot shadow capture state; its `selection`
  block is what the renderer uploaded this frame: the eight point lights and two projectors picked per frame by
  the official calc_light_dist priority (max(distance - radius, 0), moving lights favoured; no colour, no radius or
  an off-screen radius × 1.5 box excludes), each with its `visibility` (0..1 during the 0.2 s fade in/out) and
  `wanted` flag. `pointShadows`, `spotShadows` and `directionalShadows` A/B them
  (`renderer.shadowsEnabled` reports the active toggles). Shadow maps are hardware-compared depth textures
  sampled with the official PCF taps (directional: centre ×4 plus four rotated taps, /8; spot/point: centre plus
  four, /5); `{"action":"shadowTaps","taps":1|0}` drops to a single compare (1) or restores the default (0) for
  a GPU-cost A/B (`meshBuilds.shadowDrawStats.tapCount`). Directional shadows use four cascades on High/Ultra
  and two below (one depth-only 2×2 atlas, the next cascade blended in over the outer 20% of each, the last
  faded out over the second half of its split); `{"action":"shadowCascades","cascades":4|2|0}` overrides the
  layout (0 = quality default) and `renderer.frameLoop.shadowCascades` reports layout, extents, dirty/captured
  cascades and atlas size. SSAO (`ssao`) darkens only the ambient irradiance in the main pass
  (softenLight adjustIrradiance) by reprojecting the previous frame's SSAO map; `/status` `ssao.irradianceOnly`
  reports when that path is active instead of the post-pass multiply. `{"action":"shadowDebug","enabled":true}` paints every
  fragment with its directional-shadow factor (white = lit by the sun, black = shadowed by the cascades), so a
  stale, mis-centred or misaligned shadow map is visible directly. `renderer.frameLoop.spotShadowCaptures`/
  `pointShadowCaptures` are cumulative atlas recapture counters, and `spotShadowSlots`/`spotShadowNeedsCapture`
  show which of the two spot slots currently hold a capture and which are dirty (a dynamic caster inside a
  light's influence re-renders only that slot, throttled to every other/third frame); sampling the counters
  twice shows the actual recapture rate.
- **Where do the allocations come from?** After `resetPerformance`, the timer counters
  (`worldTickAllocatedBytes`, `lodScanAllocatedBytes`, `radarTickAllocatedBytes`, `animationTickAllocatedBytes`) plus
  `frameLoop.frameUpdatingAllocatedBytes`/`renderAllocatedBytesPerFrame` split the process rate by subsystem.
  `frameLoop.sceneAllocatedBytesLastFrame`, `meshUploadAllocatedBytesLastFrame`,
  `particleAllocatedBytesLastFrame` and `hudAllocatedBytesLastFrame` split the last render callback,
  and the mesh-upload stage is split further into `staticUploadAllocatedBytesLastFrame`,
  `selfAvatarUploadAllocatedBytesLastFrame`, `remoteAvatarUploadAllocatedBytesLastFrame`,
  `flexibleUploadAllocatedBytesLastFrame` and `hudMeshUploadAllocatedBytesLastFrame`, with
  `streamingUploadAllocatedBytesLastFrame` (static/streaming cell upload),
  `skinPaletteAllocatedBytesLastFrame` and `alphaModeAllocatedBytesLastFrame` splitting the rest.
  `ActiveTextureIds()` reuses two alternating active-texture union sets and `CollectTextureIds`
  clears/refills the owning mesh's set in place, so mesh uploads no longer allocate a fresh
  multi-hundred-entry `HashSet<Guid>` per flexible/remote/self/static upload.
  A live Ahern sample traced ~0.4–0.5 MB per upload frame to the HUD overlay: the wide scene
  revision changes almost every frame, and the HUD mesh rebuilt from a full capture each time.
  `UpdateHudMesh` now rebuilds at most 4×/s (immediately on region/avatar/aspect changes), and
  `WorldScene.CaptureHud` returns only the self avatar and its HUD attachment subtrees instead of
  every object, texture and avatar skin; most frames then allocate <100 bytes and a rebuild
  ~0.33 MB. `POST /input {"action":"renderScale","scale":0.5}` sets the scene-target scale for a
  pixel-count A/B: in the live Ahern crowd view 1.0 vs 0.5 changed only 8.2 → 8.6 FPS, showing the
  frame was CPU-submission/upload bound rather than GPU raster bound (the renderer also presents at
  a reduced rate while its window is inactive, so foreground the window before trusting an FPS
  number).
  Load-time churn is attributed separately: `loadTimeline.textureDecodeAllocatedBytes` covers worker-thread JPEG2000
  decode/downsample/mips/BC, and `meshBuilds.staticBuildAllocatedBytes`, `avatarBuildAllocatedBytes`,
  `remoteAvatarBuildAllocatedBytes` and `flexibleBuildAllocatedBytes` are cumulative per build kind (the
  `last*AllocBytes` fields are only the most recent build). A live Sandbox 60 s sample attributed 9.29 GB to 5.17 GB
  texture decode (444 decodes) and 2.56 GB geometry builds (1.84 GB of it remote avatar overlays).
  `textureDecodeImageAllocatedBytes`, `textureMipAllocatedBytes` and `textureCompressAllocatedBytes` split the
  decode figure, and `texturePreviewDecodeAllocatedBytes`/`textureFullDecodeAllocatedBytes` separate progressive
  previews from whole downloads. Historically (CoreJ2K) a reduced preview allocated near-full-size working buffers;
  the in-tree OpenJPEG port decodes reduced resolutions with reduced buffers, but a preview is still thrown
  away once the full asset arrives; `smallAssetPreviewSkips` counts the refine-aware shortcut where a
  ≤48 KB asset the demand pass will refine downloads whole instead of paying two decodes. Both decode paths
  use CoreJ2K's `DecodeToImage<SKBitmap>(byte[], ParameterList)` fast path with the legacy `res` parameter
  (no intermediate `int[]` buffer; output is already Rgba8888/Unpremul, copied straight from pixel memory into
  the managed RGBA array after skipping the converted bitmap and `SKBitmap.Bytes` copy): 512² full decode
  9.86 → 5.73 MB allocated, 1024² full 38.6 → 22.0 MB, 1024² capped at 512 21.8 → 18.6 MB.
  `WorldScene.ApplyTexture` also recognizes equivalent texture versions: prioritized service requests return
  a fresh `texture with { Retain = true }` record sharing the same decoded payload, and a stripped resident
  entry (RGBA released after BC compression) matches the original asset's BC payload. Such re-applies only
  update the LRU/retain state instead of bumping `TextureRevision`, re-releasing pixels and triggering a
  static rebuild; live Ahern startup `textureRevisionChanges` fell from 11,265 (2,263 decodes, 1,439 scene
  textures) to matching the decode count.
  The 30 Hz avatar animation tick is split further: `timers.animationPrepAllocatedBytes`,
  `animationAvatarAllocatedBytes` and `animationPublishAllocatedBytes`, with
  `animationSamplesAllocatedBytes`, `animationPoseAllocatedBytes`, `animationAttachmentAllocatedBytes`,
  `animationPhysicsAllocatedBytes` and `animationAnimeshAllocatedBytes` inside the loop/publish. Rigged
  attachment slots compose `inverseBind * pose.WorldMatrices[bone]` in the render frame from the
  immutable per-avatar poses published in `WorldAvatarSkinFrame.Poses` (also exposed on
  `WorldSceneSnapshot.AvatarPoses` for overlay/HUD fallback builds), so the tick no longer allocates a
  fresh palette array per worn rigged mesh: a settled live Ahern crowd (15,667 objects) dropped the tick
  from ~2.8 MB to ~1.0 MB allocated (attachment section ~1.1 MB → 4.4 KB, animation tick 4 ms), with the
  pose and animation-sample arrays now the remaining shares. Published poses are now matrix-only copies
  (`SecondLifeSkeletonPose.CreatePublished`) of reusable per-avatar full pose buffers, since the renderer,
  overlay builder and HUD builder only read `WorldMatrices`; the full pose stays in `_avatarSkeletonPoses`
  for the UI-thread `/skeleton` diagnostics. In a 14-avatar live sample this cut pose allocation 593 KB →
  132 KB/tick and total tick allocation 986 KB → 521 KB/tick. `SecondLifeAnimation` also caches each
  joint's skeleton index alongside the priority table for `Sample`, look-at overrides use a stackalloc span,
  and the constraint override collectors are reused fields instead of per-avatar `List`/`HashSet`.
  `SampleInto`/`BlendInto` write into caller-owned sample arrays: the tick rents temp buffers from a
  reusable pool and blends into per-avatar output buffers (with diagnostics taking a locked immutable copy),
  and animesh sampling reuses the pool plus one blended scratch sample. Live Ahern
  `animationSamplesAllocatedBytes` fell from ~130 KB to 256 bytes/tick. Published matrix-only pose buffers
  alternate two per-avatar buffers (copied under `WorldScene.AvatarSkinFrameLock`; renderer/overlay/HUD
  readers use `WorldSceneSnapshot.AvatarPoseLock`), and constraint/point-at/look-at overrides compose in
  place on the per-avatar sample under `_avatarSampleLock`. The attachment-local-transform dictionary
  (~1.7k entries) is also reused via two alternating buffers: the tick fills the unpublished one and swaps
  under `WorldScene.AvatarSkinFrameLock`, which the renderer holds while capturing the skin frame and
  advancing the palette; animation prep allocation fell
  ~186 KB → ~8 KB/tick. `BuildPoseDefaultInto` / `DecodeDefaultWeightsInto` now allocate zero bytes per
  call (previously 5.8 KB from interface enumerator allocations while iterating `IReadOnlyList` drivers/bone
  deltas; the tick loops concrete internal arrays with indexed loops), bringing the live animation tick to
  ~33 KB/tick (prep 7.9 KB, publish 13.3 KB incl. animesh, attachment 8.6 KB, pose 2.2 KB, samples 192 B,
  physics 48 B). `UpdateHudMesh` now compares a HUD-subtree signature before rebuilding/uploading
  (peers' geometry churn no longer re-uploads an unchanged HUD) and `CaptureHud` no longer copies the full
  attachment transform maps; `WorldSkinPaletteState.Attach` reuses its fallback palette float buffer across
  overlay rebuilds instead of allocating up to ~160 KB per remote-avatar upload. Login object updates are
  coalesced by `SlSessionService` on a 40 ms timer with an 8 ms flush budget; while the settling cover is
  shown the budget rises to 24 ms (and at least 16 ms when >2048 updates are queued), cutting a live Ahern
  region settle from ~70 s to ~31 s without changing steady-state input responsiveness. The dynamic
  flexible/moving/animesh build captures through `WorldScene.CaptureDynamicBuild`, which shares the cached
  static base snapshot and copies only the worn dynamic/animesh attachment-local transforms it can read
  instead of the full world+local transform maps (~250 KB per flexible rebuild). Snapshots also share one
  texture dictionary across object/avatar/terrain revision changes until `TextureRevision` moves, avoiding
  a ~150 KB LOH copy of the ~3k-entry texture map per snapshot base rebuild. Object updates that change only hover
  text/colour, flags, click action or appearance/motion bookkeeping no longer bump the static revision
  or invalidate a static cell; the snapshot still carries the new values for UI/hover/pick passes.
  Self and remote avatar overlay builds recycle their retired output arrays (`WorldAvatarOverlayBuffers`:
  vertices, skin weights, indices and the skin-layout roots/slots when the topology length matches), so a
  rebuild at the same vertex count copies straight into the previous GPU-uploaded arrays instead of
  allocating multi-megabyte buffers; `WorldScene.CaptureAvatarOverlay` shares the cached static snapshot and
  copies only the rigged skin palette map, skipping the two ~1.3k-entry attachment transform maps the overlay
  builder never reads. Avatar fragments now also cache worn particle emitters (stored root-relative and
  replayed at the appended avatar root), so one particle attachment no longer forces a heavily dressed
  avatar's entire bind-pose mesh to rebuild on every overlay pass. The fragment output pre-sizing estimate
  only counts avatars actually emitted and is capped at 262,144 vertices: source attachment position counts
  can far exceed tessellated output, and these lists are thread-static, so the old 2.5M-vertex reservation
  could retain hundreds of megabytes per worker thread and trigger multi-hundred-millisecond build spikes.
  Blink (`Blink_*`) and hand-pose (`Hands_*`) body-morph rebuilds are distance-gated to 16 m for remote
  peers (the self avatar always updates): these tiny head/hand morphs otherwise synchronously re-tessellated
  whole bodies and invalidated overlay fragments several times per second in a crowd. An
  `AppearanceLoaded`-only cloud/body toggle now advances the global avatar overlay version without bumping
  that avatar's per-avatar fragment revision, so a peer that clouds while waiting for new baked textures
  and then clears reuses its retained bind-pose fragment instead of re-tessellating a heavy outfit; the
  comparison ignores transform/motion fields and compares face-material lists by content. An avatar
  appearance update that only swaps baked texture ids/colours no longer re-tessellates the body geometry
  either: geometry options are compared directly and rebuilt only when the visual parameters or included
  face set change. Dynamic flexible builds compact per-object material slots to only the faces their
  vertices use (prim face lists carry up to 45 entries; a live Ahern crowd build materialized 5,400 slots
  for 653 used faces), resolve auto-detected alpha through a per-material weak cache instead of allocating
  a record per face per build, let the canonical-material dictionary grow only to the distinct materials
  it sees, and reuse the retired flexible mesh's vertex/index arrays when topology counts match; live
  flexible build allocation fell from ~9.4 MB/build to ~0.78 MB/build and build time from ~49 ms to ~19 ms.
  Non-motion avatar/attachment updates only bump the avatar geometry revision when they change an
  overlay-relevant field (geometry, materials by content, parameters, scale, particles, placement,
  flexible/rigid state); flags, click actions, hover text and similar metadata advance only the snapshot
  revision, so heavy cached fragments survive. A loaded skin-bearing mesh body at attachment point 40
  hides the classic body mesh; blink and `Hands_*` morph geometry rebuilds are skipped for those avatars
  since the morph is not rendered, preventing the near mesh-body peer's 97k-vertex fragment from being
  rebuilt on every blink. Skinned batches cache the skin-palette texture binding on its own texture unit
  alongside the per-program palette-size/base/root uniform values, so an avatar's material batches only
  switch palette textures when the palette actually changes; the volume tessellator also reuses
  thread-static profile/path point lists across dynamic prim builds. Identity legacy texture transforms
  reuse a cached `TextureTransformBaked` material variant (UV1 still carries the surface coordinate for
  picking) instead of cloning the material record per face. A live Ahern sample after these changes
  measured 16.78 ms average / 16.67 ms p50 frame intervals with 6.27 ms average render time and ~0.74 MB
  per flexible rebuild (~16 ms). The flexible simulator now writes path points into a caller stackalloc
  span (`Simulate(..., Span<WorldFlexiblePathPoint>)`) with stack-allocated section scratch and aliasing-
  only clone in `RemapSections`. Baked legacy texture-transform material variants (identity and
  transformed alike) are cached per source material in a `ConditionalWeakTable` and already-baked
  materials are skipped, bringing a live sample to **~0.37 MB/build** at ~13–19 ms. Blend enable,
  depth-mask and blend-function state are cached across scene batches (invalidated around water/
  highlight/HUD passes), removing per-batch state calls; a later sample measured p50 16.66 ms / avg
  16.75 ms, average render 5.58 ms (scene 3.44 ms: setup 0.79 / submit 2.33 / draw 3.12 / cull 0.34).
  When a loaded avatar's cached overlay fragment is rebuilt after a material/morph change,
  `AvatarFragmentCache.TakeReusable` hands the invalidated fragment's vertex/skin/slot/group-index
  arrays to `CaptureFragment` for in-place overwrite when topology counts match; clouded avatars keep
  their bind-pose fragment until the cloud clears. Swept-volume side normals are written into flat
  stackalloc spans (`FillSideNormals`/`ComputeSideNormalsColumns`) instead of jagged `Vector3[,]` grids,
  bringing a live Ahern sample to **~0.22 MB per flexible rebuild** (~13 ms). Snapshot
  `Objects`/`Terrain` arrays are also cached per collection version (`_objectsVersion` /
  `_terrainRevision`), so texture arrivals and avatar-geometry revisions reuse the same immutable
  object arrays instead of re-copying 15k references on every base snapshot rebuild. Swept prim and
  sculpt position grids use a pooled flat `PositionGrid` buffer and cap UV scratch uses stackalloc,
  bringing a live Ahern sample to **~0.176 MB per flexible rebuild** (~18 ms). The flexible mesh is not
  rebuilt behind the settling cover after the first build of a scene generation (a generation change
  still replaces the previous region's mesh), eliminating ~150 MB of repeated growing-mesh allocations
  during region entry; fresh live startup showed one 112 KB settling build. The remote overlay
  scheduler captures the avatar revision dictionary only when the geometry version actually changed
  (steady renderer allocation 6–9 KB/frame), pools its `OverlayBuild` scratch across worker threads
  instead of one oversized copy per thread, and lets cached avatar fragments reuse arrays with grown
  capacity (tracked by used counts) across topology changes that fit the existing arrays.
  `WorldSnapshotIndex` publishes its local-id, by-id and terrain lookups once per cached snapshot array
  and shares them read-only across all worker threads, and proxy-avatar dynamic meshes pool their build
  lists and recycle primary/proxy/merged vertex and index buffers separately (fixture `-Avatars 16`:
  proxy-overlay dynamic rebuilds fell from ~1.47 MB to ~11.6 KB per build).
- **How many draw calls, and of what?** `/status.renderer.meshBuilds.drawStats` breaks the last main-view pass down
  by kind, opacity and material feature; `meshBuilds` also reports build time, last-build allocation and cache reuse.
  `drawStats.materialUniformCalls`/`materialUniformSkips` and `textureBindCalls`/`textureBindSkips` count the GL
  submissions that survived the per-slot uniform and per-unit bind caches, which is the evidence for whether a
  batching or UBO change would remove real work. Static cells share one vertex/index buffer and VAO;
  `meshBuilds.staticArena` reports its capacity, used vertices/indices, free ranges (fragmentation), GPU growth
  copies, cells that fell back to their own buffers, and `lastSortedOpaqueDraws` (visible opaque static batches
  submitted in the cross-cell texture-sorted order). `{"action":"staticDrawSort","enabled":false}` switches that
  order off for an A/B. Alpha ordering (`drawStats.transparentOrder`): visible static blend faces are re-sorted
  far to near per face (official face `mDistance`) and drawn as runs of one material through a separate dynamic
  index buffer over the arena vertices; consecutive faces of a material share a run unless a different run
  that overlaps them on screen lies between (`staticRuns`, `staticPulledForward`, last re-sort `staticSortMilliseconds`/
  `staticUploadMilliseconds`, re-sorts only when the face set changes or the eye moves 0.1 m / turns 1°).
  Particle runs (one texture/blend key, depth-sorted, `particleEntries`) and these face runs are entries of
  the same far-to-near list, rigged alpha is a depth-writing pre-pass, the water surface opens the post-water
  list and groups straddling the water plane draw in both pools clipped at it (`straddlingEntries`). After the
  glow mask, blended faces in front of glow attenuate it (`glowSuppressionDraws`), and with depth of field on
  post-water alpha writes depth at a 0.33 cutoff (`depthOfFieldAlphaDraws`). `{"action":"transparentOrder",
  "faceSort":false}` draws static blend batches whole, `"particleInterleave":false` draws particles last,
  `"glowSuppression":false` skips the attenuation; `resortDistance`/`resortAngle` tune the re-sort thresholds.
  On ANGLE/D3D11 any texture-binding change costs ~10–16 µs inside the next draw versus
  ~2–4 µs for a uniform-only change, so `textureBindCalls` is the number to drive down. `/textures` rows carry
  `isAlphaMask` (the official 1-bit alpha verdict that sends legacy faces to the alpha-tested opaque pass).
  Upload stalls: `frameLoop.selfAvatarUpload`/`remoteAvatarUpload`/`flexibleUpload`/`staticCellUpload` report
  count, last/max/average milliseconds and last bytes per dynamic or static upload, and
  `staticArena.uploadSplit` splits arena writes into vertex `BufferSubData`, CPU index offset and index
  `BufferSubData`. `{"action":"invalidateStaticCells"}` forces every static cell to rebuild and re-upload (a
  repeatable upload workload) and `{"action":"staticArenaUploads","enabled":false}` gives new cells their own
  buffers for an A/B.
  Remote avatars live in a per-avatar GPU arena: unchanged avatars keep their ranges and only changed ones are
  written (`frameLoop.remoteAvatarUploadDetail`: mode `incremental`/`repack`/`legacy`, avatars uploaded vs
  reused, bytes; `meshBuilds.remoteAvatarArena`: occupancy, pending frees and cumulative counters, with
  `remoteAvatarUpload.lastBytes` now the bytes actually written). A mostly-changed overlay repacks the whole
  arena. `{"action":"remoteAvatarArena","enabled":false}` restores the whole-buffer upload for an A/B;
  `repackFraction` (0–1, default 0: any change repacks, because an incremental `BufferSubData` stalls ANGLE
  longer than an orphaning full upload) tunes the repack threshold. Cached avatars are block-copied from
  pre-packed bytes (`blockCopiedVertices`, `latePackedVertices`).
  Static assembly buffers are pooled: `meshBuilds.staticAssembly` reports full/patched/shared cells, pool
  pending/pooled/rented bytes, the released build sequence (released one activation late) and
  `lifetimeViolations` (retires refused because another published cell still references the array; must be 0);
  `{"action":"staticAssemblyPool","enabled":false}` stops new retirements for an A/B.
  Selection: `renderer.selectionTiming` attributes each click's cost (pick, commit, events, JIT, layout,
  first/next frame, GC; `first`, `worst`, last 16 samples) and reports the overlay program warm-up
  (`LIBFOPSLOP_OVERLAY_WARMUP=0` disables it); `renderer.pickStages` splits the last interaction pick into
  static, self-avatar, remote-avatar and flexible milliseconds plus memo hits; `avatarVolumesMs` is cumulative
  through the collision-volume pass.
  Memory: `GET /allocations?seconds=10&top=25` samples managed allocations for the window through the runtime's
  GCAllocationTick events (no profiler needed) and returns the top types, threads (`render`, `ui`, `other`) and
  thread/type pairs by sampled bytes, plus the real allocation rate; it shows what produces garbage, not what is
  alive. `{"action":"collectGarbage"}` runs a blocking compacting collection including the LOH and returns heap
  and working-set figures before and after, so `/memory` readings reflect live data. `scene.dynamicBasisReuses`
  counts dynamic builds that reused a snapshot differing only by interpolated motion.
  Shadow work is separate: `meshBuilds.shadowDrawStats` reports
  the most recent capture pass (`pass` = directional/spot/point), submitted batches/triangles, `blendCasters`
  (alpha-blended faces drawn with the official 0.598 cutoff), `mergedOpaqueRuns` (how many of the submitted
  draw calls were contiguous opaque static index runs merged into one submission; opaque casters are
  state-identical in the depth-only program, so only culling breaks a run), and skipped casters by reason
  (sub-texel, frustum/cone-culled, impostor card, jelly doll, invisiprim). Shadow maps are cached, so these
  counters describe the last capture, not the last frame.
- **Why does the static mesh rebuild while avatars stream?** It no longer should.
  `meshBuilds.staticRevision` advances only for content the static mesh consumes (object add/remove, face
  materials, terrain, water, static geometry), while `meshBuilds.preparedStaticRevision` is the revision of
  the last published build. Avatar/attachment add, remove and mesh-LOD updates still advance the global scene
  revision for snapshots and diagnostics but no longer schedule a region build. Scheduling is
  completion-anchored: an expensive build (`lastStaticMs`) scales the interval (3× the last build, clamped
  1–10 s), a camera move no longer bypasses that interval, and while the static revision is still advancing
  a ≥1 s build holds off for 20 s. `staticCellCacheHits`/`staticCellCacheMisses` show cell reuse; cells are
  reused across a 25% multiplicative camera-distance band (LOD hysteresis) instead of the old additive
  4 m/15% test. Remote-avatar overlays are paced from completion at 3× their last build even while the camera
  moves; the self overlay is keyed to the self avatar's own revision+epoch (not the global avatar version);
  the flexible mesh is paced at ≥3× its last build, camera moves included. The edit manipulator reuses its
  state and VBO while stationary (30 Hz cap while the camera moves, every frame during a drag). Its cache
  key follows the selected anchor's live transform and, for a single static root, ignores the global
  object/motion revisions; only moving/attached roots or multi-root selections keep the 250 ms safety
  refresh. The selection transform hash is memoized against object/transform/motion revisions (250 ms for
  animation poses) with an O(1) model-id set. Live Ahern: static builds fell to one per 20 s while 15k
  objects streamed; remote overlays ran ~1/s and flexible ~1.75/s instead of back-to-back.

Pitfalls: the status line's FPS is a 600-frame mean, not an instantaneous counter; `drawStats` describes the last
main-view pass (not shadow, probe or mirror passes); `renderer.stages` is the last frame while `stagesAverage` is the
reset window (`stageSamples` is the frame count behind it, so read it before trusting the means); GPU stage numbers
are the last available sample per stage and are not a frame total unless every stage has a reading — use
`gpuStagesAverage` over a `resetPerformance` window when comparing effects.

## Asset caching

Asset downloads persist across restarts in `%LOCALAPPDATA%\LibFopSLop\assets\v1` on Windows, with a default 2 GiB least-recently-used budget. Textures (including avatar bakes), meshes, GLTF materials, animations and sounds use the library cache before downloading. A second-tier `decoded-textures-v1` cache stores decoded RGBA, the mip chain and the BC1/BC3 payload, keyed by texture id and decode dimension, so warm starts skip the JPEG2000 decode, mip generation and recompression; it trims to 512 MiB least-recently-used and still reads version-1 RGBA-only entries. An opt-out progressive preview (on by default; `LIBFOPSLOP_PROGRESSIVE_TEXTURES=0` or `false`/`off` disables it) fetches an 8/32/64 KB codestream prefix for demand-capped textures (128/256/512 px), strict-decodes it and returns it, falling back to the whole-asset download for a 200, an undecodable prefix or a transport error; `=2` forces it for every surface as a diagnostics stress mode. Live Moose Beach validation in default mode produced 85 previews, 0 fallbacks and 3 refinements with crisp captures and no renderer warnings. Previews in demand buckets 0–1 are refined in the background by the normal whole-asset download at their demand dimension (one per texture, published through the usual texture-upgrade path); distant/tiny buckets keep their preview. The preview path checks the decoded disk cache first, so warm full assets are never replaced by a prefix. `loadTimeline.progressivePreviews`/`progressiveFallbacks`/`progressiveRefinements` count the outcomes. A texture that already carries a BC payload drops its RGBA and mip copy at apply time (the renderer uploads the compressed levels directly, and alpha-aware picking reads a packed 1-bit-per-texel pick mask built before the release); the BC levels stay resident for re-upload after eviction (terrain PBR swatches and non-S3TC hosts keep their pixels). This keeps a busy region's scene texture bytes near the compressed size instead of pinning decoded pixels for textures referenced by built cells but not yet uploaded. The decoded disk cache is `LFTEX003`; version-2 entries are rejected because a Skia `InstallPixels` conversion experiment silently wrote all-zero RGBA into them (real codestreams rendered black/transparent while synthetic test images still decoded). A texture is opaque when alpha ≥ 254: CoreJ2K round-trips opaque alpha 255 as 254, and the old `!= 255` test classified every decoded texture as alpha-bearing, routing all materials through the blend path. Full and compressed object updates also persist per region in `viewer/object-cache/v1` as gzipped JSON keyed by local id and CRC; RegionHandshakeReply advertises the cache only when rows exist, and matching `ObjectUpdateCached` probes restore objects without a simulator request. In-memory and GPU budgets bound live use. Corrupt entries are fetched again and disk-cache failures appear in diagnostics under `asset-cache`; `/status.objectCache` reports hits, misses and probed rows.

Grid HTTP uses a bounded connection pool (32 per server, HTTP/2 preferred with an HTTP/1.1 fallback) and 10-minute pooled connections; the texture-CDN fallback and map tiles use smaller pools. Texture and mesh downloads start at 12 and 16 requests and adapt between 4–16 and 4–24 with a latency/failure-driven window. Preferences > World sets the total simulator bandwidth (500–10000 Kbps, default 3000), which scales the viewer's default Resend/Land/Wind/Cloud/Task/Texture/Asset shares at login.

Linked shader programs are cached as GL program binaries in `%LOCALAPPDATA%\LibFopSLop\viewer\shader-cache`, keyed by GL_RENDERER + GL_VERSION and the exact shader sources. ANGLE compiles the world shader to HLSL at link time (10-40 s on integrated GPUs); a cached binary links in milliseconds, so only the first start after a shader edit or driver update pays. A binary the driver rejects is deleted and rebuilt. `/status.renderer.frameLoop.shaderProgramCache` reports hits/misses/stores/rejected; `LIBFOPSLOP_SHADER_CACHE=0` disables the cache.

## Deliberate limits

- The optional desktop OpenGL World tab renders nearby terrain, water, sky, prims, flexible prims,
  scripted particle systems, skinned avatar meshes, classic mesh and sculpt geometry, and GLTF
  mesh primitives with node transforms and animation. Terrain is assembled from decoded LayerData patches for the
  current and adjacent announced regions, using the viewer's 8+2-bit patch-ID field order, the single
  `2/patchSize` IDCT normalization, LLBitPack's low-byte-first ordering for DCT coefficient magnitudes
  wider than a byte, a neutral surface colour, the default 12 m detail-texture scale,
  per-patch render strides from each patch's camera distance (the official 0.15 rad delta-angle
  table: 1 m within ~27 m, 2 m to ~53 m, 4 m beyond; capped there until patch edge stitching lands),
  render-stride normals, and the viewer's four-slot height composition with low-frequency value noise
  and two turbulence octaves blending the four legacy detail layers. The four handshake detail
  textures are fetched as region assets, survive scene-generation changes, and are retried until
  cached. Neighbour patch coordinates are offset into the current scene space from the region handles'
  global metre values, so adjacent terrain stitches at the border. Parcel collision replies also draw
  the official ban/pass walls: the simulator's 64x64 blocked-cell bitmap loses its internal edges
  through the viewer's XOR rule, each surviving boundary edge becomes a terrain-height wall to +50 m
  (+5000 m when banned) with diagonal yellow stripes (green for a pass-selling parcel), the alpha
  ramps over 5-13 m around the avatar, and the walls hide ten seconds after the collision. Legacy prim profiles follow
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
  classic hair and skirt joints use LLViewerJoint's transparent sequence: above 64x64 projected
  pixels a colour pass (depth writes off, culling off), a depth-only pass and a second colour pass;
  below that an inside front-culled pass and an outside back-culled pass that writes depth. The
  sequence is skipped in reflection/probe captures, as `sReflectionRender` does; drawStats reports
  `avatarTransparentThreePassBatches` and `avatarTransparentTwoPassBatches` for the last main pass.
  The
  stand animation plus simulator-signaled animations are sampled at 20 Hz, blended by joint weight
  and priority with the viewer's cubic ease-in/ease-out curves. AvatarAnimation is a full state and
  modern simulators include a server-side locomotion base in it (often an asset outside the viewer's
  built-in stand/walk/run table, such as the server walk and fly assets), so playback mirrors the
  signaled set exactly, as the official viewer does; only an empty state falls back to a locally
  selected stand/walk/run base from the observed avatar speed. `GET /animations` reports both sets so
  a pose can be traced to the simulator, an attachment script, or the fallback. The winning keyframe
  animation's `hand_pose` header is applied as the `Hands_*` morph weights using the viewer's rule
  (highest animation priority wins, LLHandMotion's relaxed pose by default; while a POINTAT hint is
  active LLEditingMotion's relaxed right hand wins); pose changes cross-fade over LLHandMotion's 0.2 s
  by rebuilding the body at several steps through the fade, the upper-body geometry is rebuilt from
  the cached appearance, and `GET /animations` reports each avatar's
  `handPose`/`handPoseName`/`handPoseBlending`. Avatars also blink on LLHeadRotMotion's random
  0.5–8 s schedule (Blink_Left/Blink_Right head morphs: 15 ms per eye movement with the right eye 5 ms
  behind, 30 ms closed hold, then opening); the blink curve is reported as `blinkLeft`/`blinkRight` in
  `/animations`. LLKeyframeMotion joint constraints are solved on the posed skeleton before the
  editing/look-at motions: `SecondLifeConstraintSolver` ports
  `initializeConstraint`/`applyConstraint` (fixed segment lengths from the resolved chain, the
  pelvis-space position history and interpolant, the 0.7-damped verlet relaxation with 1–20
  iterations by distance and its MIN_ITERATION_COUNT early-out, shortest-arc rotation fixup from the
  chain root down to the volume, and the reach/ease weight windows). Body targets read the target
  collision volume from the same pose; ground targets sample the land height and gradient under the
  source volume. Chains that move disjoint joints share one pose rebuild; a chain that touches
  joints an earlier chain rotated flushes those rotations first, so the sequential composition
  matches the viewer's in-place joint updates. `/animations` reports each chain's resolved joints,
  total length, reach weight, fixup distance and last solve time, and the `constraintsEnabled`
  input action (`enabled=false`) turns the solver off for a keyframe-only A/B capture. Blinks are held open when `LIBFOPSLOP_WORLD_FIXTURE=1` so render-regression captures
  stay deterministic. The self avatar's
  wearable layers are also composed client-side from the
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
  Animesh (animated mesh) objects consume the simulator's ObjectAnimation states through the live
  `ObjectAnimationSignaledEvent` stream (the region-entry seed alone missed states that arrived
  later): their `.anm` assets are priority-blended and sampled into a default-skeleton pose, a
  per-object skin palette is built every animation tick and the object renders through the dynamic
  mesh at 20 Hz with that palette; static cells exclude it while it is animated, so no bind-pose copy
  lingers. A replay (a larger sequence id for an already-signaled animation, the official
  `processAnimationStateChanges` rule) restarts that animation, and each animation's clock starts when
  its asset arrives rather than when the signal arrived, so a slow download cannot consume a short
  non-looping clip. Animated mesh attachments worn on avatars are skinned by their own palette too:
  the worn-object branch of the dynamic mesh build places them in avatar space under the avatar root,
  while the avatar overlay skips any object with an active palette (so the bind-pose copy does not
  double-draw), and a palette start/stop swaps the attachment between the two meshes on the next
  build. Static cells keep being reused while palettes exist: an object's palette membership is folded
  into its cell's cache serial, so only the cell whose static contents changed is re-tessellated. The
  dynamic build sizes its buffers from the dynamic content only and skips the static duplicate-prim
  scan, which keeps the 20 Hz rebuild cheap at mesh-heavy regions. `GET /animesh` reports each state
  with its scene mesh, palette, signaled/loaded/loading animation counts and `worn`/`avatarId`. The
  World tab must be selected for the animation tick to run (the viewer starts on Chat).
  Remote overlays keep fully skinned bodies and garments for only the nearest 12 peers (self is
  exempt); the rest of the in-range crowd is drawn as merged low-poly proxy stand-ins. On top of that,
  the farthest remote avatars past 18 m (up to four) are cached as per-avatar 256² billboard
  impostors, replacing their skinned draw calls with one camera-facing card each. The picture period
  scales with distance (about 0.45 s at 18 m to 1 s far out), and a card is rebaked immediately when
  the eye-to-avatar direction turns more than 4° or the avatar moves more than 0.3 m; a 0.2 s global
  floor bounds the added render cost, and bakes pause while a static rebuild is in flight. The tier is on by default and can be turned off in Preferences > World or overridden by
  the diagnostics `impostors` action; a candidate keeps its full geometry until its first bake lands.
  A remote avatar whose appearance data or bakes have not arrived renders the official loading cloud
  particle source instead of a default body, carries the "Loading" name-tag line and never gets a
  proxy or impostor card; the cloud lifts once the shape and head/upper/lower bakes are present and
  the bakes have decoded (the official 60 s cap applies, and a 4 Hz refresh re-evaluates the state
  as downloads finish). `WorldRenderUnloadedAvatars` (RenderUnloadedAvatar) draws a default body
  instead, and the `avatarCloud` action forces either state for one avatar.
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
  priority order. The avatar menu also carries the official Reset Skeleton / Reset Skeleton and
  Animations recovery actions (`LLHUDEffectResetSkeleton`): self broadcasts the type-19 row so nearby
  viewers reset too and, with animations, stops every motion through the simulator
  (`gAgent.stopCurrentAnimations`); another resident resets locally and restarts its signaled motion
  set. The `avatarComplexity` action sets the limit, `avatarSurfaceArea` the area limit,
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
  Legacy TextureEntry emboss bump (the `Bump` byte, values 1-3) is applied to classic materials that
  have no material normal map or PBR data: the shader samples the diffuse texture's luminance at four
  neighbouring texels and perturbs the tangent-space normal, with darkness (2) flipping the polarity
  like the viewer's generated brightness/darkness maps (LLDrawPoolBump). The `legacyBump` input action
  forces a mode on every classic material for A/B captures (`drawStats.legacyBumpOverride` echoes it,
  and `/materials?feature=bump` finds real bump content).
  GLTF triangle strips and fans render as triangle lists; meshes without normals use flat face normals,
  and primitives without a material use the GLTF default. Point and line primitives are not rendered.
  Direct lighting uses a lightweight Cook–Torrance/GGX approximation with a directional light, a
  procedural sky/ground environment term, and up to eight scripted local point lights with the viewer's
  legacy distance attenuation. Lighting is evaluated in linear space: base, emissive, and environment
  textures are decoded from sRGB, and the final color is encoded back to sRGB. A world-space procedural
  sky adds a sun disc, glow and clouds; the default cloud layer is the authored `cloud_id` map (or
  procedural noise) through the earlier white-cloud smoothstep, which reads better with our noise stand-in
  than the official density model. The official `cloudsF.glsl` density model is implemented behind
  `cloudModel` mode 1 on the sky box's per-face UVs (`cloudsV.glsl`: each of the six camera-centred box
  faces carries its own 0..1 UV, X-flipped and zoomed by `cloud_scale`); its cube-face seams and blotchy
  procedural-noise pattern made it the A/B option rather than the default, with the ground-plane UV
  comparison at mode 2. When no environment is resolved, the sky uses the official default sky's
  legacy-haze coefficients (blue/haze densities, ambient, `max_y` 1605 and glow) instead of zeros, so the
  official model and the atmospheric fog have real data. Distance fog blends geometry into the same atmosphere.
  The sun and moon discs follow `LLVOSky::updateHeavenlyBodyGeometry`: a camera-aligned billboard with an
  angular radius of `0.1 × sun_scale/moon_scale × diskRadius` (0.5 sun / 0.45 moon, so 0.05/0.045 rad at
  scale 1), enlarged 30% horizontally and 20% vertically toward the horizon, drawn only while the body is
  above the horizon. The sky frame's `sun_scale`/`moon_scale` are parsed and blended with the day cycle.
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
  scene colour is copied to a half-resolution target after opaque geometry and the pre-water alpha
  pool, then sampled at a wave-distorted position (the official waterF.glsl distortion with the
  water track's `scale_above`), so the seabed seen through the surface ripples with it. The
  `LLDrawPoolAlpha` pre/post-water split (`lldrawpoolalpha.cpp:592-596`, `pipeline.cpp:4165-4176`)
  is matched: alpha batches sorted on the far side of the water plane draw before the copy, so
  underwater transparency is included in the refraction and tinted by the water, while the near
  side and the water surface itself draw after it; the roles flip when the eye is underwater.
  `drawStats.transparentPreWaterBatches`/`transparentPostWaterBatches` report the split. Submerged
  fragments (from either side of the surface) are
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
  materials. Particles sample the wind lattice of the region that owns their emitter, so border sources
  react to their own simulator's wind (flexible prims keep the agent region's field, matching the
  viewer's `gAgent.getRegion()->mWind`). Received viewer effects use their own trail simulator with the
  same camera-facing soft-dot draw: `LLHUDEffectSpiral` spawns at 40 Hz (spiral family: a 0.25 m dot on
  a one-metre helix with `-0.5..+0.5` vertical travel, one second of life, alpha fading to zero; BEAM:
  a 0.1 m dot interpolating source to target over half a second, alpha ending at 40%). Effects are
  drawn on the scene depth buffer inside the particle stage, so the frozen-clock and particles-disabled
  diagnostics keep regression captures deterministic; `/status.renderer.frameLoop` reports
  `viewerEffectReady`, `viewerEffectCount`, `viewerEffectParticles` and `viewerEffectVertices`.
  Scripted reflection probes
  contribute their ambiance with clip-distance falloff for the four nearest probes; the two nearest
  probes' captured 128×128 cubemaps are blended by influence, and dynamic probes recapture periodically.
  Each captured cube carries a radiance mip chain generated after its sixth face, and materials sample
  it with `textureLod(roughness × maxLod)` — smooth surfaces stay mirror-sharp while rough ones blur.
  While a recapture is replacing faces the base level is used until the new chain is generated, so
  stale mips are never blended with new faces.
  A camera-following **default probe** covers surfaces with no region reflection probe: it sits 64 m
  above the render camera, captures a 64² cube one face per frame, mipmaps it, and refreshes when the
  camera crosses a 16 m origin cell, the environment changes or 30 s pass. It supplies the environment
  and ambient fallback only while no region probe cube is bound (the official `mDefaultProbe` model).
  After every completed probe cube is mipmapped, a cosine-weighted hemisphere convolution overwrites
  the three smallest mip levels with diffuse irradiance (the official separate irradiance cube's
  result, stored in place because the world shader is at the 16-sampler limit); ambient samples those
  levels, so it is direction-aware (sky-lit tops, ground-lit undersides) without another sampler.
  It reuses
  `uEnvironmentMap0`'s sampler unit so the shader stays within the ES 3.0 16-sampler budget.
  `frameLoop.defaultProbe` reports `enabled`/`ready`/`mipReady`/`face`/`captures`/`pending`, and the
  `defaultProbe` diagnostics action toggles it for A/B captures. Probe captures after a frozen clock
  wait for the canonical flexible rebuild; live captures are allowed across the continuously
  rebuilding flexible mesh (requiring a fully idle mesh starved live probes entirely).
  A settled sky/water environment change (region/parcel/experience selection, time preset, forced
  environment position or atmosphere gradient) also recaptures the static probes, matching the viewer's
  reflection-map reset on sky changes; `/status.scene.probeRevision` reports the capture counter.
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
  rendered through an offscreen target, a half-resolution bright-pass/blur bloom pass, and an
  anti-aliasing post-process before presentation: FXAA in the single post shader (the default) or,
  when `RenderFSAAType`-style SMAA is selected, the official three-pass SMAA 1x chain (edge detect,
  blend weights from the embedded area/search tables, neighborhood blend) on the tone-mapped LDR
  image; `meshBuilds.antiAliasing` reports the mode and whether the programs compiled. With
  `RenderDepthOfField` enabled, a circle-of-confusion pass reconstructs view depth through the scene
  projection, a circular bokeh blur runs at `CameraDoFResScale` and a combine pass mixes sharp and
  blurred pixels by CoC, auto-focused on the camera's focus point (the official `renderDoF`, applied
  before FXAA/SMAA like the official; a standalone FXAA pass consumes the DoF result when FXAA is
  selected). The effect stays off by default.
  A
  half-resolution ambient-occlusion pass reconstructs view positions from
  the scene depth and runs the official `aoUtil.glsl` 8-sample kernel with depth-reconstructed normals; a
  separable blur smooths the factor, which multiplies the scene colour after FXAA/SMAA (bloom stays additive).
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
  that point, and Ctrl+Alt+Shift or Ctrl+Shift with the left button pans. A focused object keeps moving
  with its target while it is alive (the official `mTrackFocusObject`). Modified camera drags wait
  for the official 4-pixel slop before moving, so a click that only focuses does not nudge the view.
  The wheel zooms by the official `2^0.25` distance step per notch; Shift+wheel raises or lowers the
  focus point and Ctrl+wheel raises or lowers the camera (0.1 m per notch, the viewer's rear-view offset
  tweaks). The flycam keeps its own view angle, and its wheel zoom scales that angle by 0.9 per
  scroll-up notch (the official `LLFlycam::mView` path, `llagentcamera.cpp:2165-2180`). Ctrl+8/Ctrl+9/
  Ctrl+0 zoom out, restore the default angle and zoom in by changing the camera's vertical FOV, not the
  orbit distance (`menu_viewer.xml` / `LLZoomer`, 1.2x steps from 60° with the official 5°..175° and
  aspect-aware clamps); the renderer, sky, water/mirror reflections, SSAO, selection outline, name tags,
  navigate marker, manipulator handle sizing and picking all share the frame's effective FOV. Shift+Q/E roll the camera 45°/s
  (Shift+E rolls right) and Ctrl+Shift+Q/E resets the roll, matching the official third-person
  bindings; the rolled up axis feeds the view matrix, picking, and name-tag projection.
  The right button selects the
  clicked object (or ground) and opens the object/ground context menu; a ground pick resolves the
  parcel at the clicked point (`LLToolPie::selectParcelAt`) rather than the agent's standing parcel,
  and an empty-sky pick opens no menu. H focuses the camera on the current world selection and
  Shift+H frames it (`View.Focus`/`View.Zoom`); Ctrl+Z/Y undo or redo the selected objects'
  edits, Ctrl+Del deletes them after confirmation, Ctrl+E opens the object editor, and Ctrl+D
  duplicates the selection (with no selection it falls back to the existing Disconnect action).
  Ctrl outside build mode always takes the grab tool and never falls through to camera focus. An
  active centered grab (a physical movable object, or Ctrl-grab on a non-physical movable in third
  person) hides and recenters the cursor and consumes raw cursor deltas, so the drag never stalls at
  a screen edge (`LLToolGrabBase`'s `GRAB_ACTIVE_CENTER`); touch grabs keep the hand cursor visible;
  a locked grab without move rights sends no `ObjectGrabUpdate` and shows the no-entry cursor after
  the 2 px slop (`GRAB_LOCKED`), and a Ctrl grab that starts on empty space keeps the NO cursor until
  release (`GRAB_NOOBJECT`). Alt/Ctrl camera drags hide and recenter the same way
  (`LLToolCamera::handleMouseDown`/`handleHover`), while arcball mouse steering keeps the visible
  cursor because its math uses absolute positions. Holding the right button during an Alt camera drag pushes the
  avatar forward and suppresses the menu, as `LLToolFocus` does. Middle-drag pan is a non-official
  convenience. Escape or resuming
  movement returns to avatar following, and a plain
  left drag enters the official arcball mouse steering on any surface, turning the avatar's body rather
  than orbiting the camera. Plain left-click
  still selects objects. Right-clicking selects the whole linkset family and draws an official-style
  selection silhouette: `WorldSelectionGeometry` extracts the family's triangles from the built static
  and dynamic meshes (static-builder cells keep only GPU-packed vertices, so extraction reads positions,
  normals and object ids through the cell's pick tags), and a two-shell, depth-tested, depth-write-off
  alpha pass outlines it (yellow for a normal selection, bright cyan for the transient right-click
  context selection; avatars and skinned attachments use a bounds box). The right-click selection persists while the context menu is open and
  across static rebuilds (merged-duplicate or out-of-cell prims fall back to the bounds box); clicking
  ground or empty world clears it, and plain-clicking an unselected object replaces it. Shift+click
  (or Ctrl+click when the grab tool does not claim it) adds or toggles one linkset family, so
  multiple roots can be selected at once
  (`LLToolSelect::handleObjectSelection`'s extend_select path); the highlight extracts every selected
  family, and selected avatars or non-extractable roots get their own bounds boxes. Plain-clicking an
  object that is already selected keeps the rest of the selection and only moves the focus, and
  right-clicking a selected object opens the menu without collapsing the multi-selection.
  With the build manipulator enabled the left button follows the official inspect/select tool
  instead (`LLToolCompInspect` -> `LLToolSelectRect`): a click selects on release, and a drag that
  leaves the 5 px `SLOP_RADIUS` becomes screen-space rectangle selection. The drag replaces the
  selection, Shift adds and Ctrl (without Shift) subtracts; it draws the official 1 px yellow
  outline with a 10% fill (red while subtracting) and gives candidates light-blue highlight
  silhouettes (red while subtracting). Avatars and worn attachments are skipped (the
  `SelectReflectionProbes` setting gates picks, not the rectangle cull), candidates are capped at
  the 128 m `MaxSelectDistance`, and each prim's oriented bounding box is projected, so partially
  overlapping and occluded objects are selected like the official inclusive frustum test. `/status.renderer`
  and `/input` report `rectSelectActive`/`Engaged`/`Subtract`, `rectSelectCandidates`/`Highlighted`,
  `rectSelectCandidateIds`/`HighlightIds`, `rectSelectBounds` and `rectSelectCommit`; the
  diagnostics press/move/release actions accept `modifiers`, release accepts `x`/`y`, and the
  `rectSelect` action pins both corners (with optional `commit:false` to hold the overlay for a
  screenshot) so real mouse motion cannot perturb an automated drag.
  The build bar's **Edit linked** toggle (`WorldViewport.EditLinkedParts`, the official
  Tools.EditLinkedParts) makes click and rectangle selection store the picked child prim instead of
  resolving to its linkset root: the selection and silhouette cover exactly the selected parts,
  Shift/Ctrl toggle individual parts, and the manipulator box and pivot use each part's composed
  world pose. Move/rotate/stretch then send one `SetPartTransformAsync` per selected part
  (parent-relative position/rotation, no linked-set flag, root modify permission), matching
  `LLToolSelect::handleObjectSelection`'s ignore_group path and
  `LLSelectMgr::selectGetEditMoveLinksetPermissions`' move+modify gate; the Object editor opens on the
  part and writes its parent-relative fields. Turning the toggle clears the selection so root/part
  topology cannot mix. Diagnostics: `/input action=linkedParts`, `editLinkedParts` and
  `selectionFamilyIds` in `/status.renderer` and input responses.
  The build bar's **Select face** toggle (`WorldViewport.FaceSelectionEnabled`, the official
  Tools.SelectFace / `LLToolFace`) makes clicks select one texture entry instead of the whole
  object: plain click replaces the face set, Shift/Ctrl toggles entries (`pickCallback`'s
  `MASK_SHIFT` path), and the selection stores the exact picked prim rather than its linkset root
  (`selectObjectOnly(hit_obj, face)`). Selected faces are filled with the official 50%-alpha white
  from `pipeline.cpp` renderHighlights -> `renderSelectedFaces` (the official also samples the
  `IMG_FACE_SELECT` stipple texture; this pass uses a flat tint); `WorldSelectionGeometry.ExtractFaces`
  filters triangles by object id plus texture-entry index, mapping each flat/dynamic vertex's global
  material slot through `WorldMesh.MaterialFaceIndices` and reading the relative face slot from a
  packed cell's `tag & 0xFF`. Picks resolve the same way, so a multi-material prim reports its real
  face instead of the mesh/cell material slot (the pre-existing pick bug this surfaced). Clicking an
  avatar is consumed without changing the
  selection, and clicking empty space clears it unless Shift is held. Leaving the tool clears the
  face set but keeps the object selection (`setTEMode(false)`). Opening the Object editor with exactly
  one face selected retargets its Texture tab and face boxes to that face. Diagnostics:
  `/input action=faceMode` (`enabled`) and `faceSelect` (`id` defaults to the current selection,
  `face`, `extend:true`, `clear:true`), plus `/status.renderer.faceSelection`, `selectedFaces`,
  `selectedFaceCount`, `faceHighlightIndices` and `faceHighlightStaticExtractions`.
  The build bar's **Hidden sel.** toggle (`WorldViewport.ShowHiddenSelection`, the official
  `RenderHiddenSelections` preference, default off) adds `LLSelectMgr::renderOneSilhouette`'s hidden
  pass: the committed selection's silhouette geometry is drawn again with a GEQUAL depth test and
  additive source-colour blending, so a selected prim behind a wall or terrain still shows a dim
  yellow outline through the occluder. It applies only to the committed selection, not the transient
  rectangle highlight. Diagnostics: `/input action=hiddenSelection` (`enabled`) and
  `/status.renderer.showHiddenSelection`; the persisted `WorldShowHiddenSelection` setting backs the
  toggle.
  **Highlight Transparent** (Ctrl+Alt+T, `WorldViewport.HighlightTransparent`; the World-tab
  **Transparent** toggle) ports `LLDrawPoolAlpha::sShowDebugAlpha` /
  `LLDrawPoolAlpha::renderDebugAlpha`: a main-view pass after the transparent geometry paints
  alpha-blended faces red and invisiprim/water-exclusion faces green at 50% alpha, so transparent
  and invisible prims can be found. The official draws the smoke texture through its highlight
  program; this renderer reuses the selection shader with flat tints over static and flexible
  batches (GPU-skinned avatars are not replayed). Session-only like the official flag, with
  `/input action=highlightTransparent` (`enabled`) and `/status.renderer.highlightTransparent/
  transparentHighlightBatches`.
  **Show Light Radius for Selection** (official `RenderLightRadius`, persisted
  `WorldShowLightRadius`, World-tab **Light radius**) draws a translucent sphere of each selected
  prim's local light radius while the build manipulator is active, tinted by the light colour at
  alpha 0.5 with both faces (culling off), matching `LLViewerWindow::renderSelections`' light-radius
  block (`llviewerwindow.cpp:4418-4455`). The sphere mesh comes from the tested
  `WorldLightRadiusSphere` builder. Diagnostics: `/input action=lightRadius` (`enabled`),
  `/status.renderer.showLightRadius` and `lightRadiusSpheres`.
  **Show Reflection Probe Volumes** (official `RenderReflectionProbeVolumes`, session-only,
  World-tab **Probe volumes**) outlines every active reflection probe's oriented influence volume
  from `WorldMesh.ReflectionProbes` — yellow box, cyan sphere, magenta mirror — as depth-disabled
  camera-facing ribbons at each probe's position, axes and half extents. The official deferred debug
  pass tints the volumes screen-space; this renderer exposes the same volume/orientation directly.
  Diagnostics: `/input action=probeVolumes` (`enabled`), `/status.renderer.
  showReflectionProbeVolumes` and `reflectionProbeVolumeCount`.
  **Show Selection Outlines** (official `RenderHighlightSelections`, default on, session-only,
  World-tab **Sel. outlines**) hides the committed selection silhouettes, the hidden-selection pass
  and the rectangle-selection highlight. **Show Selection Beam** (official `ShowSelectionBeam`,
  default on, persisted `WorldShowSelectionBeam`, World-tab **Sel. beam**) hides the grab-beam
  particle trail. Diagnostics: `/input action=selectionOutlines` and `selectionBeam` (`enabled`),
  `/status.renderer.showSelectionOutlines` and `showSelectionBeam`.
  `/status.renderer`
  reports `selectedObjectId` (the focus), `selectedObjectIds` (every selected linkset root),
  `selectionRootCount`, `selectionContext`, `selectionGeometryIndices`,
  `selectionGeometryTriangles`/`selectionGeometryLineIndices` (the mixed triangle and bounds-box
  ranges) and `selectionClearReason`. The right-click menu is built by `WorldObjectContextMenu` from the
  object's flags and click action: Touch (with the picked face/ST/UV), Sit here for every non-attachment
  volume (the clicked surface offset is sent with AgentRequestSit, so prims without a sit target can
  seat you), Stand up when seated on the selection, Take / Take copy / Delete for objects the agent may
  take or delete (attachment linksets are excluded; Take stays visible but disabled without permission,
  while Take copy follows copy permission and Delete follows modify permission, matching menu_object.xml).
  With more than one selected root the single Take / Take copy entries are replaced by Take as combined
  item, Take copy as combined item, Take as separate items and Take copies as separate items
  (`Object.VisibleTakeMultiple`): combined sends all roots in one DeRezObject transaction (one coalesced
  inventory item), separate sends one transaction per root, and copy uses SAVE_INTO_AGENT_INVENTORY
  rather than TAKE_INTO_AGENT_INVENTORY. Delete and Return also act on the whole selection, and the
  Scripts bulk actions walk every selected root's scripted, modifiable parts. Edit opens the
  build-floater-style object editor for one root or a whole Shift selection. The Object tab shows the
  anchor's region-local position, roll/pitch/yaw degrees (the official getEulerAngles display,
  rounded to 0.05° and wrapped to 0-360) and size; with multiple roots the same move/rotation/size
  delta is applied to every selected root through one batched MultipleObjectUpdate. The tab also
  carries Locked (owner move/modify bits), Physical, Temporary, Phantom, Show in search, Click to
  (Touch/Sit/Buy/Pay/Open/Zoom/Ignore/None), Surface material and the primitive shape. Features edits
  point lights, flexible paths, and the full volume parameter block through ObjectShape: path cut and
  slice begin/end, hollow, hole shape, twist begin/end in degrees (±180 on linear paths, ±360 on
  circular ones), taper, top shear, scale (shown as top size for boxes/cylinders/prisms, dimple for
  spheres and hole size for torus/tube/ring), revolutions, skew and radius offset, with the official
  wire quanta conversions (cut/hollow 0.00002,
  scale/taper/shear/twist 0.01, revolutions 0.015, inverted end fields); sculpted prims stay
  read-only because the sculpt replaces the volume geometry; Texture loads one face and
  edits its texture UUID, RGBA, glow,
  fullbright, shiny, bump, mapping, offsets, scale and rotation; the **PBR** tab edits the selected
  face's glTF material override. It loads the face's base material asset and applies the simulator's
  streamed override delta with `PbrMaterialMerge`, shows base color, metallic/roughness, emissive,
  alpha mode/cutoff, double-sided and the four texture slots with Inherit/None/Texture state, and
  **Apply PBR** sends the `PbrMaterialOverrideCodec` document through `ModifyMaterialParams`;
  **Clear override** resets the face. Each texture row has a **Pick…** button that opens a compact
  inventory browser at the Textures system folder, and the Base material row can pick a material
  asset from the Materials folder; **Assign** applies it with `ApplyMaterialAssetsAsync` (which
  replaces the base material and clears the override). Faces without a base material are refused and the controls
  disable, matching `Object.EditGLTFMaterial`; texture transforms are preserved but not editable.
  Content opens the task-inventory
  window; General edits the name and description (ObjectProperties) and shows owner/creator/group.
  Link selected roots and Unlink use the library's linkset transactions. Field access follows the
  actual rights per field: move/rotate need the simulator's effective move flag (CanMove), size and
  every other property need modify, and every selected root must grant that right. A move-only
  object can still be moved and rotated (the library sends position/rotation without scale and gates
  on permMove), while a modify-only object can resize and edit properties but not move; Locked
  additionally requires self-ownership. Owner and creator UUIDs resolve to resident names and render
  as accent-coloured links; clicking opens the profile and right-clicking opens the standard resident
  menu (profile, IM, friend, teleport, report, block and copy actions). The Nearby Objects
  browser uses the same editor: its context menu starts with Edit… and double-clicking a row
  retargets the open editor instead of opening Properties. A nested Put on submenu
  for world roots
  the agent owns and is not sitting on — Wear, Add, Attach (grouped by body part like
  llvoavatarself.cpp's Object Attach menu) and Attach HUD (the eight screen points); every leaf sends
  ObjectAttach and Add sets ATTACHMENT_ADD, a nested Scripts submenu for scripted, modifiable world
  linksets (Reset Scripts / Set Scripts to Running / Set Scripts to Not Running, applied to every LSL
  item in the linkset with the first failure reported), Report Abuse… for world objects (object id
  target, "Object or parcel" category, object position), Build when the parcel allows the agent to
  build (the build tool's 13 volume shapes; the chosen shape rezzes at the clicked surface with
  BypassRaycast), Return… when the current parcel is
  agent-owned and the object belongs to someone else (DeRez return-to-owner, with confirmation),
  Mute object / Unmute object (label follows the object's mute-list state; `ObjectMuteType.Object`), Derender (client-side hide of the object and its observed
  linkset family; no simulator message; the prim also stops being pickable and stops contributing
  lights/particles; the set clears on region replacement and is reported as
  `renderer.derenderedObjectCount`), Pay for objects that take money, Buy… for for-sale objects, Open for objects whose click action is Open and whose tasks the agent may open, Properties, Profile
  for avatars, and Zoom In. When the region grants the pathfinding `RetrieveNavMeshSrc` capability
  the menu also offers **Show in Region Objects** (the pathfinding linksets list,
  `Pathfinding.Linksets.Select`; enabled for `LLSelectMgr::selectGetEditableLinksets` selections) and,
  when every selected object is a pathfinding character, **Show in characters**
  (`Pathfinding.Characters.Select`). Both open a read-only list fetched from
  RegionObjects/CharacterProperties that marks the selected row with `*`; the window's **Show
  beacons** checkbox draws the official debug beacon (blue for linksets, red for characters) at
  each matched row's region position. Linkset-use editing is still not implemented. An observed object also offers Show in Nearby Objects (opens the region
  object list filtered to the name), Show on Map (opens the world map at the object's region
  position) and Teleport to Object Location (a within-region teleport to 1.5 m from the object, so
  the avatar does not land inside it). A ground right-click resolves the agent's current parcel and offers About
  Land…, Buy This Land… (the for-sale price) and Buy Pass… (the pass price) when the parcel is not
  owned by the agent and has the matching flags, Build when the agent may build there, then Sit here
  and Zoom In. Buying confirms first
  (`BuyParcelAsync`/`BuyPassAsync` spend the account balance). Right-clicking a resident — or
  any object worn by one, which resolves to its avatar like `find_avatar_from_object` — opens the
  avatar menu: Profile, IM, Add Friend (disabled for existing friends), Zoom In, the render-mode group,
  Reset Skeleton / Reset Skeleton and Animations, Reload Avatar (disabled for self; drops the
  resident's baked and attachment textures so they re-download and rebuilds the body from the last
  appearance), Dump XML (writes the appearance genepool XML to the account logs directory),
  Block, and Report… (the abuse-report window). When the right-click ray crosses a live
  particle, the land/object/avatar menu also appends Block Particle Owner, which mutes the particle
  source's owner (LLMuteParticle; the same mute pipeline then hides their avatar and stops their
  particle sources). Right-clicking your own avatar opens the
  self variant (`menu_avatar_self.xml`): Sit/Stand, Fly/Land, Stop animations, Zoom, the render-mode
  group, the two skeleton resets and Dump XML; wardrobe actions stay in the inventory/outfit windows.
  Right-clicking one of your own worn attachments — including a HUD, which the screen-space HUD pick
  takes before the world pass so the visible HUD wins — opens the attachment-self variant
  (`menu_attachment_self.xml`) instead of the avatar pie: Touch item (the picked part and HUD
  face/ST/UV are sent, enabled by the touch handler), Detach item (`ObjectDetach` on the attachment
  root, item-backed), then Sit/Stand, Fly/Land, Stop animations, the two skeleton resets and Dump
  XML. The
  attachment linkset selection stops at the prim attached to the avatar rather than selecting the
  avatar. Other residents' attachments still resolve to their owner avatar menu. The context-menu
  event reports `isSelfAttachment` and `attachmentObjectId`; the attachment submenu's wardrobe,
  inventory, favorites and material-editor entries are not implemented yet.

  **Build move, rotate and stretch gizmos.** The World view's **View ▾ → Move/rotate gizmo**
  toggle — turned on by every object Edit — draws the official build manipulator on the prim
  selection. The same View panel groups Move/Rotate/Stretch mode, Snap to grid, Edit linked parts,
  Select face, the selection/highlight toggles, parcel overlays and the performance overlay, so the
  3D view only shows the five primary render dropdowns. **Move** shows X red, Y
  green and Z blue arrows sized to 50 screen pixels at the pivot (a single root's position or the
  selection-bounds centre), with a 10-pixel hotspot and a camera-facing drag plane, plus three
  two-colour plane handles offset 1.5 arrow lengths along each axis pair (YZ green/blue, XZ
  blue/red, XY red/green). Plane handles flip to the camera-facing quadrant, hide below a 0.25 dot
  product (edge-on), and use a 20-pixel hotspot; dragging one moves along its plane. **Rotate** (the
  mode box beside the toggle) shows three 100-pixel rings (8-pixel band) in the planes perpendicular
  to the build axes, hit-tested by projecting each 64-segment outline and measuring pixel distance
  to the nearest segment. **Stretch** draws the oriented selection box — the anchor root's
  rotation frame, unioning every selected prim's **composed world corners** (children are stored
  linkset-local, so they go through the parent chain before unioning), so rotated prims and linkset
  children get the official alignments instead of a world AABB or a misplaced local-space box.
  Family collection and parent lookups key local IDs by `(region handle, local id)`, and members
  whose parent chain has not streamed yet are skipped, so border regions that reuse local IDs or a
  partially loaded linkset cannot distort the box. The box carries 11-pixel corner handles and six
  axis-coloured face handles at the face centers. Dragging a
  corner scales all roots uniformly about the opposite corner (screen-line parameter 1 at the
  corner, larger past it), clamped to 0.01–64×; linkset children preview-scale their linkset-local
  positions and sizes too, matching the simulator's linked-set result. Dragging a face handle
  adjusts each family member's local scale axis nearest the face direction by the world-space drag
  distance and shifts it by half that delta, keeping each prim's opposite face fixed ("Stretch Both
  Sides" off; the child shift is converted into its parent's frame, matching
  `LLManipScale::stretchFace`). The delta is clamped against every member's local scale range. Both
  previews go through the render scene and commit roots through `SetTransformsAsync` under a modify
  gate; the library sends the linked-set flag, so the simulator applies the same transform to every
  child. All modes
  use the official two-pass depth draw (occluded parts faint, visible parts full) and highlight the
  hovered/active handle. Dragging previews the transform immediately; release commits a pure
  translation, a per-root position-orbit plus world-space rotation about the shared pivot, a uniform
  corner scale, or a one-axis face scale. Shift-dragging a **Move** axis (or plane) past the
  official 2 px slop first duplicates the selected roots at their pre-drag position with
  `selectCopies:false` and then moves the originals, leaving the copies behind — the
  `LLManipTranslate::handleHover` `MASK_COPY` path; only translate drags copy, and a rejected copy
  still lets the drag move the originals. **Snap** quantizes moves to 0.5 m, rotations to 5.625°
  detents (off: 1° rotation steps), corner-stretch diagonals to the 0.5 m build grid, and
  face-stretch sizes to the nearest 0.5 m. A rejected commit
  rolls the preview back and reports the library error. The top-centre readout shows the target
  X/Y/Z, the anchor's Euler rotation, the active axis or plane delta, the stretch factor and
  resulting size, or the face name, signed delta and resulting size. Handles render dimmed for
  immovable selections and do not capture the pointer. Diagnostics:
  `POST /input {"action":"manipulator","enabled":true|false,"mode":"move"|"rotate"|"stretch",
  "modeIndex":0|1|2,"snap":true|false,"forceDrag":true?}` toggles the tool (`forceDrag` is a
  test-only override that permits the drag capture while leaving the server permission gate
  intact), `/status.renderer.manipulator` reports enabled/visible/canMove/canModify/mode/snap,
  ShiftCopy/CopyRequested, hover and drag axes, planes, corners and faces, arrow/ring sizes, scale factor/diagonal and face
  delta, pivot, pivot screen point, delta/rotation degrees, readout, last commit error, projected axis
  endpoints, ring aim points, plane centers, corner screen points, and face screen points plus a
  one-metre outward aim point (which lies on the face drag plane, so injecting a pointer ray through
  it yields a deterministic 1 m delta). Vectors are serialized as arrays (System.Numerics vectors
  would otherwise appear as empty objects), alongside the candidate box's center, half extents,
  member count and farthest member — the last of these exposes a bogus local-ID family match or an
  unconverted child transform immediately. `/world?nearby=<n>` also reports each row's
  `displayPosition`, composing linkset children's parent chain so nearby sorting and distances use
  where a child actually renders rather than its linkset-local position. The `manipulator` event
  category records
  hover/start/commit/reject/cancel. UI Automation names: the View ▾ toggle ("World view options")
  and its panel, the Move axes, Manipulator mode and Manipulator snap controls inside it, and the
  "Move axes position" readout. Known
  limits: near-edge-on
  rotation rings can be hovered but may refuse a drag because the ray/plane intersection is unstable;
  decoded-mesh/planar-mapped prims can stay at their old pose until the simulator echo because the
  dynamic model-matrix preview excludes them. Region environment lighting comes from the EEP day cycle:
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
  diagnostics action still overrides it temporarily. Each region's `ExtEnvironment` document is tracked
  separately: the active region drives the sky while every child region's document is fetched through its
  own seed, and a crossing blends the presented sky/water/atmosphere to the destination region's own
  document over `TRANSITION_DEFAULT` (5 s), or 1 s during a teleport (`TRANSITION_FAST`;
  `llenvironment.cpp:812,1498-1520`), mixing numeric settings linearly and switching texture ids at the
  blender's 0.5 break point. The destination region's child document is retained through the promotion so
  the blend starts at the border instead of after a round trip, and the old sky stays on screen until the
  new document is available. The agent parcel's ExtEnvironment document is tracked as well and, when the
  server marks it as the parcel's own day cycle (a matching `parcel_id` with both the sky and water tracks),
  it overrides the region document exactly like `LLEnvironment`'s ENV_PARCEL-before-ENV_REGION selection;
  an inheriting response clears the parcel layer and the region sky returns, both blended. `/status.renderer`
  reports `environmentName`, `environmentRegionHandle`, `environmentTransition` (0..1 while blending),
  `environmentSource` (`experience`/`parcel`/`region`), `environmentParcelId` and
  `environmentExperienceId` and `environmentTrack`, `/environment` returns the region and current-parcel
  documents with the active source, `altitude` and the selected `track`, child and parcel results are
  recorded under the `neighbor` and `environment` event categories, and `RefreshRenderParcelEnvironment`
  re-requests on every parcel change or a not-ready failure. Day cycles with multiple sky tracks select
  by the agent's region-local altitude (`track_altitudes`, 1–4), walking down to the nearest populated
  track exactly as `LLEnvironment::calculateSkyTrackForAltitude` and the day-cycle track blender do, and
  the switch blends over `TRANSITION_ALTITUDE` (5 s) rather than snapping. Experience environment pushes (`PushExpEnvironment`) select ahead of both, following the
  viewer's ENV_PUSH order: a full push loads its settings asset through ViewerAsset and replaces the sky
  or water statically over the base, a partial push merges its override keys into every base frame so the
  base animation continues underneath, a day-cycle push replaces the whole document, and a clear removes
  only the pushing experience's layer. Blocking or forgetting the pushing experience
  (`ExperiencePermissionChangedEvent`, the viewer's `experience_permission` pump) also clears its layer,
  instantly for a block and over one second for a forget. The push's own `transition_time` drives the
  blend (clamped to 0–30 s). The `environmentPush` input action drives the same path without a script — `pushAction` is
  `clear`, `full` or `partial`, `settings` is LLSD notation (typed numbers, e.g.
  `{'sky':{'type':'sky','sun_rotation':[r0,r0,r0,r1]}}`), and `assetId` names the settings asset for a
  full push. Scene-version checks avoid unchanged
  snapshot copies, mesh upload packing runs on workers, and animated body skinning is bounded to one
  background batch instead of blocking camera input on the UI thread.
  The local avatar is dead-reckoned between simulator updates the way `LLViewerObject::interpolateLinearMotion`
  does: full and terse self updates now carry velocity, acceleration and time dilation, the position is
  integrated every rendered frame (phased out between 2 s and 3 s only while the circuit is silent, and
  clamped above the ground), and then eased with the viewer's 0.06 s drawable damping. The camera follows
  that presented position, and the self body and its attachments are moved on the GPU each frame by a
  rigid model transform, so they track the camera without re-skinning.
  Moving and spinning prims are dead-reckoned the same way: `ToRenderObject` now carries the terse
  update's `velocity`, `acceleration` and `angularVelocity` (SL axes), and the viewport calls
  `WorldScene.AdvanceMovingObjectMotion` every rendered frame after the camera advance. It ports
  `LLViewerObject::idleUpdate` → `applyAngularVelocity` + `interpolateLinearMotion`: roots only for
  linear motion (children store linkset-local positions and follow the parent transform), but
  angular velocity — a local rotation — is also applied to child prims and attachments, matching
  the official attachment early-out. Avatars and selected roots are skipped like
  `!isSelected()`; linear prediction is phased out between 2 s and 3 s without an update and stops
  after 3 s, while `llTargetOmega` angular velocity keeps spinning indefinitely, exactly like
  `applyAngularVelocity` running before the linear pass. The `1/45 s` physics-timestep correction
  applies to the acceleration term. The prediction mutates the
  scene object's presented transform but deliberately does **not** bump the scene revision (moving
  roots are already on the dynamic mesh, whose model transforms are resolved per draw); a separate
  motion revision is folded into the snapshot cache key so `/world` and selection rebuilds see live
  positions without forcing static rebuilds. Diagnostics: `/input action=objectMotion`
  (`id`, optional `vx/vy/vz`, `ax/ay/az`, `wx/wy/wz`; omitted groups keep) injects motion for offline
  tests, `/input action=objectState` (`id`) returns the live presented transform plus
  `motionAgeSeconds`/`sceneRevision`/`movingInterpolatedObjects`, and frameLoop exposes
  `movingInterpolatedObjects`.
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
  the 30 Hz avatar pose tick 6.1 MB/s of a 7.3 MB/s process total, with 0 hitches. `worldLodMs` reports the
  last sliced mesh-LOD + texture-demand scan CPU total, split into `worldMeshLodMs` and
  `worldTextureDemandMs`; one pass now resolves each object's world position once for both phases and
  skips empty texture slots before the drawn-radius lookup and caches each unchanged object's distinct
  texture-id list plus world position, versioned by `ObjectTransformVersion` (bumped for placement/linkage
  edits, removals, replacements/translations and moving-object motion, so parent-chain changes invalidate
  children). Live Ahern (~15.4k objects): 123 ms → 56–59 ms
  after the single-walk/empty-slot pass, then 12 ms total (`worldTextureDemandMs` 2 ms, `worldMeshLodMs`
  9 ms) with the per-object texture-list cache. Object updates are attributed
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
  `RenderVolumeLODFactor`) that changes prim tessellation without moving the draw distance. Preferences > World also
  offers "Use HDR tone mapping": the scene renders to an RGBA16F target, the world and sky write linear
  colour, and the post pass applies exposure plus ACES Hill (mix 0.7) before sRGB encoding, matching the
  official post pipeline; dynamic eye adaptation averages the centre of the scene and adapts a 1x1
  exposure map (≈0.34–2.97) with ~2 s smoothing, so dark scenes brighten instead of going black. It is
  off by default, and a GPU that cannot render to RGBA16F logs "Scene target format unsupported" and
  keeps the LDR target. The "Sharpening (HDR post)" choice adds contrast-adaptive sharpening after the
  tone map (Off by default; 0.4 is the official default), and the `cas` diagnostics action drives the
  same value live. The "Anti-aliasing" choice selects the official RenderFSAAType-style filter — None,
  FXAA (the historical default) or SMAA, the official three-pass morphological filter run after the
  tone map/CAS/sRGB encode with the embedded area and search lookup tables; a context that cannot
  compile SMAA keeps FXAA, and the `antiAliasing` diagnostics action drives the same setting live.
  The "Use depth of field" checkbox enables the official RenderDepthOfField chain (off by default):
  CoC from scene depth with the 50 mm/f9 lens model, a circular bokeh blur and a combine pass
  focused on the camera focus; the `dof` diagnostics action drives it live and can pin the focus.
  The "Use screen-space reflections" checkbox enables the official RenderScreenSpaceReflections march
  (off by default, as upstream): previous-frame colour + depth reprojected with the previous
  view-projection, mixed into the probe reflection before the mirror probe. It costs GPU time on glossy
  surfaces (fixture: +3–6 ms scene) and needs HDR tone mapping.
  Note for ANGLE/Intel D3D11: allocate the half-float texture
  with `GL_HALF_FLOAT` even when the data pointer is null, or the attachment is incomplete (0x8CD6);
  `glGenerateMipmap` on RGBA16F is also rejected (INVALID_OPERATION), which is why the adaptation uses
  one 8x8 average pass instead of a mip chain.
  `renderer.loadTimeline`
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
  Per-object caches store cell-ready fragments (packed vertices, face slots, raw indices, per-material index
  runs with bounds/centroid sums and precomputed material hashes); a cell rebuild concatenates fragments and
  merges their runs into batches instead of unpacking vertices and re-walking triangles. When a cell serial
  bumps but every fragment is reference-identical and texture alpha/camera inputs match, the previous assembled
  buffers and GPU cell are reused whole (`staticCellsContentReusedLastBuild`; skip reasons in
  `contentReuseNoPrevious`/`contentReuseAlphaMismatch`/`contentReuseCameraMismatch`/`contentReuseFragmentMismatch`).
  `WorldSceneSnapshot.TextureAlphaRevision` advances only when a texture appears, disappears or changes its
  alpha classification, so unrelated texture arrivals do not defeat reuse. `lastStaticObjectLoopMs`,
  `lastStaticBatchBuildMs` (with `lastStaticAssembleCopy/Material/Group/Sort/PickMs`), `lastStaticPackMs`,
  `objectsReusedLastBuild`/`objectsTessellatedLastBuild` and `staticCellsRebuiltLastBuild` attribute a static
  build. Live Ahern (3366–4000 objects in the spawn cell): an unchanged-content replay dropped from a
  1.2–1.9 s rebuild (object loop 590 ms, batching 646 ms, packing 440 ms) to 70–84 ms with 3.4 MB allocated,
  and a fragment reassembly to ~115 ms of assembly after precomputed material hashes cut material
  canonicalization ~5× per face.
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
  radial particle burst and a small screen-space HUD panel anchored in the top-left corner with a child
  prim (both using a HUD-only checker texture) plus red/green face-coloured indicator spheres without
  signing in; the panel is deliberately small so it does not hide the scene in captures and visual
  checks;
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
  `/batches` shows the worn batch carrying the avatar root's `ModelObjectId`. The crowd also gets synthetic
  name tags ("Fixture Guest N"), and the nearest row stands behind the wall prim at (132, 128, 23), so the
  tag pass and its official HUD depth test are checkable offline with `nameTagDepth` A/B captures. The
  fixture starts the animation timer without a login, so crowd avatars are posed and `/skeleton?id=`
  reports their joints; inject a `lookAt` row (or clear it) to exercise the head motion offline and read
  the resulting mTorso/mNeck/mHead rotations from `/skeleton`. The `avatarCloud` action forces a guest
  into (or out of) the loading-cloud state, so the puff, the hidden body/attachments and the "Loading"
  name-tag line are checkable offline.
  `LIBFOPSLOP_WORLD_FIXTURE_GRAB=1` (the launcher's `-Grab` switch) adds three prims between the spawn
  eye and the wall for offline grab-tool checks: green (local id 300, physical + CanMove) enters
  `GRAB_ACTIVE_CENTER` with the hidden/recentered cursor, orange (301, HandlesTouch only) the
  non-physical hand grab, and red (302, physical without CanMove) `GRAB_LOCKED` with the no-entry
  cursor and no `ObjectGrabUpdate`. `/input` responses report `grabCursorKind` and
  `dragCursorLocked`; pair a press at the prim's screen pixel with a real cursor move (or a physical
  mouse) to exercise the raw-delta path.
  `LIBFOPSLOP_WORLD_FIXTURE_ALPHA=N` (the launcher's `-Alpha N`) adds a stack of six interleaved red/green/
  blue glass panes at (128..129.5, 116, 24) with a glowing block behind them and soft-alpha and additive
  particle emitters between the panes (`cameraPose` eye 124,116.3,24.3 focus 131,116,24); N above 1 adds an
  N×N grid of pane stacks for `transparentOrder` draw-count A/Bs.
  `LIBFOPSLOP_WORLD_FIXTURE_MOVING=1` adds a transform-updated green prim for the per-object
  `uModel` path, and `LIBFOPSLOP_WORLD_FIXTURE_EDIT=1` retints a static prim every five seconds so
  stationary-camera rebuilds exercise the per-cell static geometry cache (see
  `renderer.meshBuilds.staticCellCacheHits/Misses/Cells` in `/status`). Child-prim updates resolve
  their linkset-local transform through the parent chain and invalidate only the cells holding the
  old and new world origin; a child that streams before its parent invalidates the linkset-local
  fallback cell, and the parent's later add/remove walks the descendant subtree so the resolved
  cells rebuild too. Only reparenting and bulk operations clear every cell.
  `renderer.scene.updates` reports `StaticCellEpochBumps`, `StaticCellUnresolvedChildMarks` and
  `StaticCellMarks`, which is the first place to look when the static-object build phase keeps
  growing in a crowded region.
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
