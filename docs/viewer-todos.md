# FopSLop Viewer — open TODOs

Only open, blocked, or recurring work is listed here. Completed work moves to
`archive/todo/viewer-ui-verification.md`. Protocol and live-test coverage TODOs remain
in the generated `coverage-todos.md`.

## Current UI work

QL1-QL331 (features other viewers have) are done, see the archive.

Accessibility and ease of use of all windows (user request 2026-12-31), from a check of all 143 window files and pictures at 100 % and 200 %:

AX1 to AX11 are done, see the archive. Not tried: a real screen reader, and high contrast turned on in Windows itself.

- [ ] **LO1. Objects on land, with rights.** Setting the return time, Show, Return and the owner list in About Land are coded and unit tested, but no test
  account has land. To check on land of the user: the outline after Show, one Return, a changed return time, an owner list of more than one page.

- [ ] **XP2. Experience of a script, with an experience.** Choosing one in the script editor and keeping it over a save are coded; no test account
  contributes to an experience. To check with one that does: the list, a save with the experience, reading it back, a save that takes it away.

- [ ] **MU2. Mesh upload, the paid step.** Everything up to the price works (MU1, archive). The upload itself has only
  run against the test grid: both smoke accounts lack the right (`MeshUploadFlag` `invalid`; payment information and
  the IP tutorial on the website). Needs an account with the right and the user's go-ahead for the fee.

- [ ] **CA1. Placing a classified ad: the grid stores nothing.** Tried twice live with the user's leave (2026-12-26, badcoder, L$50 of
  L$67, General, no renewal, no picture; Dore and Ahern). Both times no answer, no alert, no charge, and no ad in the list 10 minutes
  after the second try. The fields are those of `LLPanelProfileClassified::sendUpdate` (`llpanelprofileclassifieds.cpp:1303-1339`) and
  `sendClassifiedInfoUpdate` (`llavatarpropertiesprocessor.cpp:641-669`). The cause is not known. Next: the same ad from the official
  viewer with the same account (tells account from message), then compare. Ask the user before any further paid try. Editing, deleting
  and the clicks of an own ad are unproven until one exists.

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
  **Deferred by the user (2026-12-19): low priority, and no embedded browser for now (browser exploit surface).**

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
marketplace, land holdings and purchase, Region/Estate edits, voice and Admin.

All round-17 items (TO1, DD1, UI1, SN1, SB1, SO1, UP2, HU1, EN1, BL1) are done; see the archive.

Official-source scan round 19 (2026-12-19): the in-world right-click menus (`skins/default/xui/en/menu_object.xml`,
`menu_avatar_other.xml`, `menu_avatar_self.xml`, `menu_attachment_self.xml`, `menu_attachment_other.xml`,
`menu_land.xml`) compared with `WorldObjectContextMenu.Build`. Paths are under `D:\libs\viewer\indra\newview`. WM1-WM3
and WM5-WM6 are done (see the archive). Checked and **not** gaps: Touch/Sit/Stand/Pay/Buy/Take variants/Delete/Return/Report/
Block, Put on, pathfinding entries, Zoom, Reset Skeleton/Reload/Dump XML for residents, About Land/Buy Land/Buy Pass/
Build, Block Particle Owner. Left out on purpose: Call (voice) and Debug Textures (debug-only texture console).

- [ ] **WM7. Land menu Edit Terrain.** `menu_land.xml:59` opens the land tool (`LLToolBrushLand`). `ModifyLand` exists
  (`ParcelClient.ModifyLandAsync`) but there is no brush tool or terraform UI. Live verification needs terraform
  rights, which the smoke accounts do not have in Ahern, Dore or Sandbox Island.

Official-source scan round 18 (2026-12-19): the inventory context menu (`skins/default/xui/en/menu_inventory.xml`,
126 items) and the bridge actions behind it (`llinventorybridge.cpp`, `llinventoryfunctions.cpp`,
`llviewerinventory.cpp`), compared with `InventoryWindow.BuildInventoryMenu`/`BuildMultipleSelectionMenu`. Paths are
under `D:\libs\viewer\indra\newview`. Checked and **not** gaps: open/properties/rename/cut/copy/paste/paste as
link/replace links/delete/purge, find original, copy UUID/asset UUID, wear/add/take off/detach, attach to, thumbnails,
favourites, Empty Trash, apply environment locally, show on map/teleport, Share (our Offer…), single-folder windows,
and the object-contents Task items. Left out on purpose: marketplace items, Apply To Parcel (land), Delete System
Folder (debug), and Restore to Last Position (commented out upstream, `llinventorybridge.cpp:7421`; `RezRestoreToWorld`
is deprecated).

Official-source scan round 7 (2026-12-18): chat transcripts. CL1 (including the on-by-default change) is done; see
the archive.

Official-source scan round 13 (2026-12-18, started; floaters compared by feature, not by window name). Official paths
are under `D:\libs\viewer\indra\newview`. Not yet reviewed in depth: the Statistics floater, the camera and move
control floaters, group invite (`InviteToGroupAsync` exists), Window size, the debug settings editor and read-only
Region/Estate info.

Official-source scan round 12 (2026-12-18): official floaters whose library support exists but which the viewer
does not expose, plus build-grid parity. Gesture autocomplete, default permissions (DP1), the item thumbnail
editor (TH1b), build grid snapping (BG1), inventory favourites/settings (IS1), the notification well (NH1) and the
inventory gallery and combination views (IS3) from the same scan are done (archive "Gesture autocomplete", "Default
permissions", "Item thumbnail editor", "Build grid", "Inventory settings", "Inventory gallery"). Skipped on purpose:
- changing estate and region settings (combat settings, restart schedule): smoke accounts own neither. The combat
  settings are shown in Region details since round 101;
- web-only floaters (grid status, destinations, marketplace);
- Toybox: our toolbar layout is our own.

- [ ] **SM1. Shared media on prim faces.** The library reads, writes and navigates ObjectMedia
  (`ClientSession.ObjectMedia.cs`). The viewer neither renders media on faces nor offers `LLFloaterMediaSettings`
  (home URL, auto-play, auto-scale, controls, whitelist and permissions). The settings window and a "media here"
  face indicator can be built now. Rendering web pages into a face texture needs an embeddable browser engine:
  **deferred by the user (2026-12-19), low priority, no browser for now.**

Official-source scan round 11 (2026-12-18): official floaters and tools with no counterpart here. Rendering
items from the same scan (PF1, SN1, AL1, NT1) are in `parity-todo.md`.

- [ ] **JS4. Gamepad: remaining LLGameControl pieces.** **Very low priority: do not work on it unless the user asks
  (2026-12-19).** JS1/JS2 ported the avatar, captive, mouselook, cursor and
  flycam modes; GameControlData for scripts and the Game control preferences page are done (archive). Still missing:
  - Toggle speak (needs voice; the action is bound and decoded, nothing consumes it);
  - non-XInput pads (SDL in the official), and with them the panel's device list, per-device channel remapping,
    `auto_calibrate` and the live axis/button state readouts (`llpanelpreferencegamecontrol.cpp:785-830`).
  Live check of the simulated clicks still pending: they need the viewer in the foreground with nobody using the
  desktop.

- [ ] **JS3. 3D mice.** **Very low priority: do not work on it unless the user asks (2026-12-19).** The official `LLViewerJoystick` now accepts only 3Dconnexion devices (`acceptInitializedDevice`,
  `llviewerjoystick.cpp:618-638`) through DirectInput/ndof, for avatar, build and flycam movement. Needs a
  DirectInput (COM) or raw HID reader; low priority.

- [ ] **SP1. Spell check.** `llspellcheck.cpp` uses Hunspell with downloadable dictionaries. A port needs a
  Hunspell implementation and dictionary files. **Deferred by the user (2026-12-19): low priority; do not add
  third-party libraries for it.**

- [ ] **UL1. Chat links: remaining gaps.** Links, trust and mentions are done on every text surface the viewer has
      (see `docs/viewer.md`, "Chat links"; history in `docs/archive/todo/viewer-ui-verification.md`). Still open:
      - Icons (`LLUrlEntryIcon`, `<icon>` tags) only come from notification templates in trusted text; our toasts
        compose their own text without them, so none render yet.

## Open verification

- [ ] Live-verify About Land Save changes on a smoke-account-owned parcel. The owned-places query
      returns one empty place row for these accounts, so the option controls are verified live but
      the end-to-end save is covered only by the existing ParcelPropertiesUpdate tests. Still blocked:
      Sandbox Island grants no parcel edit rights (user, 2026-12-19).
- [ ] Re-check the reported DarkWood land-for-sale listing and Lusk general event when the grid
      returns them. On 2026-12-04 the live `map-layers` probe returned 16 land-for-sale rows and 8
      general events, with zero rows inside DarkWood (grid 996,1003) or Lusk (998,1002). The viewer
      is showing every row the map service provides; the missing rows are absent upstream.

- [ ] **AI3. Texture ids in the environment editors.** The sky and water panels (`EnvironmentFieldSet`, also the personal lighting window) still print every
      texture id. Treat them like `AssetIdField`; the default sun, moon, cloud, halo, rainbow, bloom and water pictures (`llsettingssky.cpp:42-44,145-147`,
      `llsettingswater.cpp:66-67`, `indra_constants.cpp:73`) belong to everybody and stay shown.
- [ ] **IW6. A page question once came while a text was begun.** One of 14 tries (2027-01-01, `Interruption.UntilFreeAsync`); the other 13 waited as they
      should, and what differed is not known. If it happens again, record the active window and the focused control in `IsBusy`.
- [ ] **AN7. Announcements with a real screen reader.** Only the events for Windows were checked; whether NVDA or Narrator says all of them, and in a good
      order, needs a person with one.

## Known capability gaps

- Group abilities are defined per role, not per member. The selected member's Allowed abilities
  panel therefore shows the union granted by their assigned roles as read-only checkboxes; toggling
  a role checkbox changes the abilities. The group protocol has no per-member ability override.
- The group Land & L$ section cannot enumerate every group-owned parcel across the grid with the
  services LibFopSLop exposes. It shows the group account and the group parcel in the current
  region.
- Parcel music playback uses Media Foundation on Windows. Streams in formats Media Foundation does
  not support report a playback error; no audio is sent into the region.

## Recurring release checks

Last run of the live features: 2026-12-26, 82 of them, all passed in the end (archive `viewer-todo.md`). Not run then:
`group-chat` (writes to a group with other people), everything that pays, and the GUI checks (`gui-live-smoke.ps1` takes over
mouse and keyboard).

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
