# FopSLop Viewer — open TODOs

Only open, blocked, or recurring work is listed here. Completed work moves to
`archive/todo/viewer-ui-verification.md`. Protocol and live-test coverage TODOs remain
in the generated `coverage-todos.md`.

## Current UI work

User reports (2026-12-19):

US1 (sit without a sit target), US2/US2b (crossing flash, kept neighbour circuits), US3 (terrain seams) and TR1 (no
terrain after returning to a region) are done; see the archive.

Official-source scan round 14 (2026-12-19): floaters registered in `llviewerfloaterreg.cpp` with no counterpart
here. Paths are under `D:\libs\viewer\indra\newview`. Land, estate and money floaters are left out on purpose
(never touched by checks); voice items need voice.

All round-14 items (EV2, EV3, GP1, DS1, OW1, RI1, BN1, WS1) are done; see the archive.

Official-source scan round 15 (2026-12-19): the official `Render*` settings that `newview/*.cpp` reads (133 of 249
never named here), the draw pools, VO types and HUD objects, compared by feature. Paths are under
`D:\libs\viewer\indra\newview`. Checked and **not** gaps, so do not re-scan them: hero probes/mirrors, SSR, PBR
terrain, occlusion culling, sky auto-adjust, the glow extract weights (`generateGlow` pins `GLOW_MIN_LUMINANCE` to
9999, so `lumWeights`/`warmth` never apply, `pipeline.cpp:7375-7385`), `sun_wash`/`shadow_noise` (declared, unread
in `class3/deferred/*LightF.glsl`), the sky density profiles (`rayleigh/mie/absorption_config` are only edited,
`llpaneleditsky.cpp:849-851`, never rendered), and fog ratio.

- [ ] **MP1. Media faces show their own texture, not the page.** Done 2026-12-19 without a browser: media clicks
  focus the face, a strip shows the URL with Open in browser/Copy, and the Object Edit window edits entries (see
  `docs/archive/todo/viewer-ui-verification.md`). Still open: rendering the page into the face texture
  (`LLViewerMediaImpl`, `LLVOVolume` media faces) and the in-world hover controls (`llpanelprimmediacontrols.cpp`).
  Both need an embedded browser engine; **waiting on the user's choice** (WebView2 is Microsoft-published but has no
  supported offscreen-to-texture path).

Official-source scan round 16 (2026-12-19): the 115 region capabilities in `buildCapabilityNames` (every name is
already requested here, so not a gap) and the 108 messages `register_viewer_callbacks` handles (`llstartup.cpp`),
each traced from our library event or request to a viewer consumer. Paths are under `D:\libs\viewer\indra\newview`.
Checked and **not** gaps: script dialogs/questions, LoadURL, script teleport requests, kick and alert messages,
SimStats, ObjectAnimation, EconomyData upload prices, the covenant, script control grabs (arrow keys route to the
script), group/profile/picks/classifieds replies (served by request methods, not events), and the god-mode,
reputation, land-directory and `LargeGenericMessage` handlers (no grid or UI use).

All round-16 items (FC1, SC1, SA1, LA1, PI1, PR1) are done; see the archive.

Official-source scan round 17 (2026-12-19): every non-debug item in `menu_viewer.xml` (Me, Avatar, Communicate, World,
Build, Help), checked by feature against our menus, panels and windows rather than by menu placement. Paths are under
`D:\libs\viewer\indra\newview`. Checked and **not** gaps: profile, inventory, places/teleport history, picks,
experiences, notifications, Away, preferences, outfits, hover height, appearance editing, sit/stand, fly, stop
animations, always run, gestures, reset skeleton, attachment scripts, conversations and log, friends, groups, nearby
people, block list, landmark, world map, mini-map, search, home, snapshot/360, place profile, About Land, region
details, beacons, property lines, auto-tune, environment presets, personal lighting, link/unlink, edit linked parts,
object take/buy/return/duplicate, script queues, pathfinding views, the selection render options, grid options,
default permissions, uploads of single files, report abuse and bumps. Left out on purpose: web links, Buy L$,
marketplace, land holdings and purchase, Region/Estate edits, pathfinding rebake (estate rights), voice and Admin.

All round-17 items (TO1, DD1, UI1, SN1, SB1, SO1, UP2, HU1, EN1, BL1) are done; see the archive.

Official-source scan round 18 (2026-12-19): the inventory context menu (`skins/default/xui/en/menu_inventory.xml`,
126 items) and the bridge actions behind it (`llinventorybridge.cpp`, `llinventoryfunctions.cpp`,
`llviewerinventory.cpp`), compared with `InventoryWindow.BuildInventoryMenu`/`BuildMultipleSelectionMenu`. Paths are
under `D:\libs\viewer\indra\newview`. Checked and **not** gaps: open/properties/rename/cut/copy/paste/paste as
link/replace links/delete/purge, find original, copy UUID/asset UUID, wear/add/take off/detach, attach to, thumbnails,
favourites, Empty Trash, apply environment locally, show on map/teleport, Share (our Offer…), single-folder windows,
and the object-contents Task items. Left out on purpose: marketplace items, Apply To Parcel (land), Delete System
Folder (debug), and Restore to Last Position (commented out upstream, `llinventorybridge.cpp:7421`; `RezRestoreToWorld`
is deprecated).

- [ ] **IV4. Per-type item actions: live checks left.** The code is in (see the archive entry). These are not yet
  observed live:
  - Sound Play: the test account has no sounds;
  - Gesture Play, including the activate-first path;
  - Wearable Edit;
  - Attachment Touch/Edit on a touch-handling, modifiable attachment (the worn ones are no-modify and have no touch
    handler, so both entries are correctly disabled);
  - Play Inworld;
  - Save selected as;
  - Open in new window / Show in Main Panel.
- [ ] **IV5. Calling cards.**
  - A calling card offers Send Instant Message, Offer Teleport, Request Teleport and Start Conference Chat
    (`LLCallingCardBridge`, `llinventorybridge.cpp:6638-6680`).
  - The Calling Cards folder and multi-selections offer Start Conference Chat with everyone in it
    (`Inventory.BeginIMSession`, `LLInventoryPanel::beginIMSession`, `llinventorypanel.cpp:1753`).
  - Today calling cards only open properties.

Official-source scan round 7 (2026-12-18): chat transcripts. Official paths are under
`D:\libs\viewer\indra\newview`.

- [ ] **CL1. Transcripts are off by default and never shown again.** Official per-account defaults keep a
  conversation log and transcripts (`KeepConversationLogTranscripts` 2, `LogNearbyChat` 1) and show recent history
  when nearby chat or an IM session opens (`LogShowHistory` 1; `llfloaterimnearbychat.cpp:206-212,280-290`,
  `llfloaterimsession.cpp:918,1126`). The loader reads only the last 20 KiB of the file (`LOG_RECALL_SIZE`,
  `lllogchat.cpp:59,497-530`) and shows it greyed above the new session. Ours: direct IMs already prepend the
  server's persistent history and group/conference sessions the server's session history (`LoadDirectHistoryAsync`,
  `HandleChatHistory`). Done 2026-12-18: with logging on, login prepends the last 20 KiB of the newest nearby log
  as greyed history rows (`ChatLogService.ReadRecentHistory` on the thread pool, `ChatMessage.CreateLogged`,
  `chat-history` events; `ChatLogWriterTests` cover the newest-file pick, the 20 KiB cut and CRLF lines). Not
  live-checked, because that needs logging switched on in the user's settings. **Open: the default.** `LogChat`
  is still off; ask the user before turning logging on by default, since it writes chat to disk.

Official-source scan round 13 (2026-12-18, started; floaters compared by feature, not by window name). Official paths
are under `D:\libs\viewer\indra\newview`. Not yet reviewed in depth: the Statistics floater, the camera and move
control floaters, group invite (`InviteToGroupAsync` exists), Window size, the debug settings editor and read-only
Region/Estate info.

- [ ] **SE1. Script editor parity, remaining.** The error list, line/column readout, Search / Replace, Go to line,
  file load/save, menus and Ctrl+S/Ctrl+F are done (archive "Script editor core"). Still missing from
  `LLScriptEdCore` (`llpreviewscript.cpp`):
  - insert function and keyword help from the region's syntax (`onBtnInsertFunction` 1132, `updateDynamicHelp` 814,
    `processKeywords` 580); our library already reads ScriptDefinitions/LSLSyntax (`ScriptsClient.cs:70`);
  - syntax highlighting, which needs a text control with coloured runs: Avalonia's TextBox has none. Either write
    one or use a third-party editor package (**ask the user before adding a package**).

Official-source scan round 12 (2026-12-18): official floaters whose library support exists but which the viewer
does not expose, plus build-grid parity. Gesture autocomplete, default permissions (DP1), the item thumbnail
editor (TH1b), build grid snapping (BG1), inventory favourites/settings (IS1), the notification well (NH1) and the
inventory gallery and combination views (IS3) from the same scan are done (archive "Gesture autocomplete", "Default
permissions", "Item thumbnail editor", "Build grid", "Inventory settings", "Inventory gallery"). Skipped on purpose:
- estate- and region-owner floaters (combat settings, restart schedule): smoke accounts own neither;
- web-only floaters (grid status, destinations, marketplace);
- Toybox: our toolbar layout is our own.

- [ ] **DN1. Change display name.** `LLFloaterDisplayName` (`llfloaterdisplayname.cpp`): the new name typed twice,
  the "change again after" date from `LLAvatarName::mNextUpdate`, and a reset-to-username button. Our library
  already has `SetDisplayNameAsync` (`ClientSession.DisplayNames.cs:36`) with the SetDisplayName capability and the
  event-queue reply. Only the window is missing. The grid allows one change a week, so a live check changes a
  smoke account's name for 7 days: ask the user before running it.
- [ ] **SM1. Shared media on prim faces.** The library reads, writes and navigates ObjectMedia
  (`ClientSession.ObjectMedia.cs`). The viewer neither renders media on faces nor offers `LLFloaterMediaSettings`
  (home URL, auto-play, auto-scale, controls, whitelist and permissions). The settings window and a "media here"
  face indicator can be built now. Rendering web pages into a face texture needs an embeddable browser engine:
  WebView2 is Microsoft-published, but it has no supported off-screen texture path on every target, so ask the
  user before choosing one.

Official-source scan round 11 (2026-12-18): official floaters and tools with no counterpart here. Rendering
items from the same scan (PF1, SN1, AL1, NT1) are in `parity-todo.md`.

- [ ] **JS4. Gamepad: remaining LLGameControl pieces.** JS1/JS2 ported the avatar, captive, mouselook, cursor and
  flycam modes; GameControlData for scripts and the Game control preferences page are done (archive). Still missing:
  - Toggle speak (needs voice; the action is bound and decoded, nothing consumes it);
  - non-XInput pads (SDL in the official), and with them the panel's device list, per-device channel remapping,
    `auto_calibrate` and the live axis/button state readouts (`llpanelpreferencegamecontrol.cpp:785-830`).
  Live check of the simulated clicks still pending: they need the viewer in the foreground with nobody using the
  desktop.

- [ ] **JS3. 3D mice.** The official `LLViewerJoystick` now accepts only 3Dconnexion devices (`acceptInitializedDevice`,
  `llviewerjoystick.cpp:618-638`) through DirectInput/ndof, for avatar, build and flycam movement. Needs a
  DirectInput (COM) or raw HID reader; low priority.

- [ ] **ST1. Investigate: sitting through the right-click menu misplaces the avatar on objects with a sit target.**
  Reported by the user 2026-12-18. The official placement comes from AvatarSitResponse
  (`process_avatar_sit_response`, `llviewermessage.cpp:4218`): the sit position and rotation relative to the seat.
  The simulator then sends the avatar's ObjectUpdate with ParentID set to the seat and a seat-local position. Our
  library raises `AvatarSitResponseEvent` (`ClientSession.Seating.cs`). Check:
  - that the rendered avatar uses the parent-relative position and rotation, including the seat's rotation and
    linkset-child seats (the root versus the child prim);
  - that the official sit-target offset applies to the pelvis, not the feet: the avatar's height and hover
    adjustments (`LLVOAvatar::getVisualParamWeight`, `mPelvisToFoot`, `LLVOAvatar::sitOnObject`);
  - that the sit animation override is not lost.
  Reproduce on a known sit-target object in Ahern; compare against the official viewer or a peer's view.
  Findings 2026-12-18:
  - The sit flow matches `process_avatar_sit_response` and `near_sit_object`. Autopilot to seat position plus
    rotated sit position, then AgentSit only when the approach ends within 0.5 m (`llagent.cpp:1824`). A blocked
    approach fails in both viewers.
  - The seated root is the rigid parent chain times the seat-local pose, as `LLVOAvatar::sitOnObject` slaves mRoot.
    Pelvis fixup applies only to unseated roots.
  - One divergence fixed: seated hover is now added in the avatar's frame, not world Z (`llvoavatar.cpp:4893-4899`).
  - New diagnostics:
    - `sitOn` reports the seat-local pose, parent, parent world position and rendered root, plus the last
      AvatarSitResponse (the `seating` event);
    - `walkTo`;
    - `/objects` filters `click=Sit` and `near=x,y,z,r` (region-local, so neighbours' objects match too) and
      reports `regionHandle`.
  - Not reproduced: Ahern has no observed Sit-click objects, and sit targets are invisible to the viewer. The test
    stools turned out to be in the southern neighbour, where the sit failed with RegionUnavailable.
  - Next step: get the object the user used. The two other leads were fixed by US1 (2026-12-19, archive): a child
    simulator refuses the sit, so a neighbour-region sit now walks into that region first, and AvatarSitResponse and
    alerts arriving on neighbour circuits now reach the view model.

- [ ] **SP1. Spell check.** `llspellcheck.cpp` uses Hunspell with downloadable dictionaries. A port needs a
  Hunspell implementation (a NuGet package such as a managed Hunspell port) and dictionary files. **Ask the user
  before adding either.**

## Open verification

- [ ] Live-check script debug routing (SD1-SD3, archived 2026-12-18) on real DEBUG_CHANNEL chat: run
  `gui-debug-chat-fixture` on build-enabled land, then log the viewer in as the second account (message dropped)
  and as the owner (Script Debug tab, icon). Blocked: Ahern and Dore are protected land.

- [ ] Verify the exact reported notecard "~Furry~ Sim Info Feb 2019"
      (`3c75a4d6-bdf1-265b-fa88-7b35812f3c75`) once its asset or an account that owns it is accessible.
      The `notecard-recovery` live probe was added and currently reports
      `ReportedNotecardUnavailable` (the grid returns an unsuccessful HTTP status for the item id from
      the smoke account). The tolerant decoder and a session-level recovery test are in place.
- [ ] Live-verify About Land Save changes on a smoke-account-owned parcel. The owned-places query
      returns one empty place row for these accounts, so the option controls are verified live but
      the end-to-end save is covered only by the existing ParcelPropertiesUpdate tests.
- [ ] Re-check the reported DarkWood land-for-sale listing and Lusk general event when the grid
      returns them. On 2026-12-04 the live `map-layers` probe returned 16 land-for-sale rows and 8
      general events, with zero rows inside DarkWood (grid 996,1003) or Lusk (998,1002). The viewer
      is showing every row the map service provides; the missing rows are absent upstream.

## Known capability gaps

- Group abilities are defined per role, not per member. The selected member's Allowed abilities
  panel therefore shows the union granted by their assigned roles as read-only checkboxes; toggling
  a role checkbox changes the abilities. The group protocol has no per-member ability override.
- Group voice calls are not implemented; the Groups menu lists Voice call for parity and announces
  that group chat remains available.
- The group Land & L$ section cannot enumerate every group-owned parcel across the grid with the
  services LibFopSLop exposes. It shows the group account and the group parcel in the current
  region.
- Parcel music playback uses Media Foundation on Windows. Streams in formats Media Foundation does
  not support report a playback error; no audio is sent into the region.

## Recurring release checks

- [ ] Spot-check dark and high-contrast themes with a screen reader on each release.
- [ ] Run the live `script-dialogs` and `script-permissions` features on each release. They create
      and clean up real scripted objects in Sandbox Island and passed on 2026-12-03. The GUI
      script-dialog and text-box checks also passed against a real fixture on 2026-12-03.
- [ ] Run the focused `-OnlyStaleLandmark` GUI check on each release. It selected the Derpyland
      Square landmark whose region no longer exists, received the grid's `no_host` failure, and
      announced that the destination may be unavailable or may no longer exist on 2026-12-03.
- [ ] Run the live `map-layers` feature on each release. On 2026-12-04 it returned 34 telehubs,
      16 land-for-sale rows, 8 general events, and 7 moderate events, with no rows inside the
      DarkWood or Lusk region bounds; the adult land and adult event layer requests timed out. The
      viewer keeps those filters available and shows adult icons when the grid answers.
- [ ] Run the live `group-chat` feature and the focused `-OnlyGroupChat` GUI check on each release.
      On 2026-12-04 the invitation used the group id as its session id, the 6 returned history rows
      contained the new message, 3 participants were reported, the GUI opened the Bad Coders
      header with the invitation's first line and the participant list, and Leave group chat closed
      the tab.
- [ ] Run the live `flight-movement` feature on each release. On 2026-12-04 it teleported to Ahern,
      flew upward, and measured nonzero forward and backward movement with level flight axes.
- [ ] Run the full GUI smoke on each release. On 2026-12-04 it verified the fox tail in Current
      Outfit at Tail Tip, the compact movement pad, nearby profile pictures, transcript history,
      sender menu, group member sorting, mini-map remote-dot fetching for a panned centre, map
      layers, inventory, groups, About Land, and the inventory cache.
- [ ] Run the focused `-OnlyPresence` check on each release. On 2026-12-04 it enabled the region
      presence option, verified the "Add player:" and "Remove player:" transcript lines from a peer
      login and logout, and restored the original setting.
- [ ] Run the focused `-OnlyPictureInfo` check on each release. On 2026-12-04 it opened the
      account's own profile picture, verified the uploader line and profile link, and confirmed the
      asset UUID text was gone.
- [ ] Run the live `outfit-links` and `inventory-attach` features on each release. On 2026-12-03
      the Current Outfit folder had 27 links and the simulator reported 4-5 self attachments with
      none of their object ids in the folder; correlating AttachItemID resolved the attached
      “Senra Jamie - anthro - fox - tail - red” item. On 2026-12-04 `inventory-attach` attached a
      test object at Tail Tip (44) and verified the state on both bots before detaching it.
- [ ] Run the live `inventory-links` feature on each release. It saves a notecard asset, creates an
      item link and a folder link through AIS, verifies both in the destination folder, removes
      them, and moves the probe folders to Trash.
- [ ] Run the live `active-group` feature on each release. It activates a joined group, verifies
      the readback, activates the null group id, verifies that the active group is now None, and
      restores the previous active group.
- [ ] Run the focused `-OnlyMap`, `-OnlyGroupInfo`, `-OnlyGroupModeration`, `-OnlyGroupNotice`,
      `-OnlyScriptDialog`, and `-OnlyAboutLand` GUI checks on each release. On 2026-12-04 the map
      filled a maximized window, matched labels to 110 visible regions at zoom 3, reached zoom 8
      with the 1,024-region load cap, hidden region names/resident dots, 4 fallback infohub, 16
      land-for-sale, and 8 event markers, working layer filters, and a red click target; pressing
      Enter in the region search centred grid 997,1002 and showed the four infohubs around the
      shared corner; Group Info showed all members, role/ability checkboxes, and a founder profile
      link; notices auto-loaded and did not open an offer until Receive attachment was chosen;
      script and offer text was selectable rather than editable; About Land exposed the owner link,
      permission-gated media/sound/options sections, and all nine tabs.
