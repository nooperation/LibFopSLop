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
marketplace, land holdings and purchase, Region/Estate edits, pathfinding rebake (estate rights), voice and Admin.

All round-17 items (TO1, DD1, UI1, SN1, SB1, SO1, UP2, HU1, EN1, BL1) are done; see the archive.

Official-source scan round 19 (2026-12-19): the in-world right-click menus (`skins/default/xui/en/menu_object.xml`,
`menu_avatar_other.xml`, `menu_avatar_self.xml`, `menu_attachment_self.xml`, `menu_attachment_other.xml`,
`menu_land.xml`) compared with `WorldObjectContextMenu.Build`. Paths are under `D:\libs\viewer\indra\newview`. WM1-WM3
and WM5-WM6 are done (see the archive). Checked and **not** gaps: Touch/Sit/Stand/Pay/Buy/Take variants/Delete/Return/Report/
Block, Put on, pathfinding entries, Zoom, Reset Skeleton/Reload/Dump XML for residents, About Land/Buy Land/Buy Pass/
Build, Block Particle Owner. Left out on purpose: Call (voice) and Debug Textures (debug-only texture console).

- [ ] **WM4. Attachment-space editing.** `menu_attachment_self.xml` Edit item / Edit PBR material (`Object.Edit`,
  `Object.EditGLTFMaterial`) need the Edit window to accept worn attachments: positions and rotations are relative to
  the attachment point, not the region (a worn root's ObjectUpdate transform is joint-local). The current window
  is region-space only, so the entries are not offered.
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
- estate- and region-owner floaters (combat settings, restart schedule): smoke accounts own neither;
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
  - The user does not remember the object (2026-12-19). Keep this open; it needs a better way to reproduce, for
    example a sit-target test object rezzed in Sandbox Island with a script that sets `llSitTarget`.
  - Earlier next step: get the object the user used. The two other leads were fixed by US1 (2026-12-19, archive): a child
    simulator refuses the sit, so a neighbour-region sit now walks into that region first, and AvatarSitResponse and
    alerts arriving on neighbour circuits now reach the view model.
  - Reproduced the setup in Sandbox Island (2026-12-19) with `--feature gui-peer-sit-targets` (NopBot rezzes, holds 420 s,
    deletes; `gui-peer-sit-targets-cleanup` removes leftovers): seat A unrotated with `llSitTarget(<0,0,0.6>,
    ZERO_ROTATION)`, seat B turned 90 degrees with `<0.4,0,0.6>` and a 90-degree target, seat C a two-prim linkset with
    the target in the 45-degree child. badcoder sat on each through `sitOn` (the menu path). AvatarSitResponse gave
    (0,0,0.95), (0.4,0,0.95) and, for the child, the root with (0,1.5,0.95); the rendered root landed at the seat-rotated
    offset each time (B at y+0.4 facing 180 degrees, C over the child facing 45 degrees) and side captures show the
    avatar sitting on each top surface. The self avatar is placed from `CurrentLocation` (seat world transform times the
    seat-local offset, recomputed each read, so moving seats carry it) and `_selfSeatedRotation` (seat then local
    rotation, per frame). Not reproduced; kept open by the user's decision (2026-12-19). Next: the user's object, or
    a tilted seat (non-Z rotations) and a moving vehicle seat.

- [ ] **SP1. Spell check.** `llspellcheck.cpp` uses Hunspell with downloadable dictionaries. A port needs a
  Hunspell implementation and dictionary files. **Deferred by the user (2026-12-19): low priority; do not add
  third-party libraries for it.**

Crash reports and crossings (2026-12-22; CR1-CR4 are done, see the archive):

- [ ] **CR5: the other requests made while a region has no capabilities.** A crash report after a crossing still
      lists a few dozen handled exceptions per crossing: `RequestParcelAsync` ("No active region capabilities", and
      `ArgumentOutOfRangeException` for a position of 256.x or -0.x at the border, from
      `MainViewModel.RefreshParcelAsync`), `FetchNeighborEnvironmentAsync` -> `ResolveExternalEnvironmentAsync`, and
      `GetAvatarRenderInfoAsync` ("The region has no capability grants yet", from `RequestRenderInfoAsync`). They are
      caught and retried, so nothing is lost; each could wait for the capabilities as the material request now does
      (`ClientSession.WaitForRegionCapabilitiesAsync`) or skip the window (`DiagnosticsClient.GetSessionState().Ready`).
- [ ] **CR6: a cache miss costs an exception.** `AssetDiskCache.ReadAsync` opens the file and catches
      `FileNotFoundException`: about 2,000 first-chance exceptions in the first 100 s of a login, on pool threads.
      Unmeasured; a `File.Exists` test first, or answering a miss from the scanned index, would remove them (the
      index is not authoritative when two viewers share the cache folder). `WorldTextureAssetService`'s
      `CacheLaneMissException` (34 in the same report) is the same pattern.
- [ ] **CR7: look at the two crash notices.** The status-bar sentences after a survived fault and after a fatal
      one on the previous run are set (`MainViewModel.NoteCrashReport`) but were not seen on screen; sign-in
      replaces the second with "Signing in as...". A one-shot effect row (spiral, beam, reset skeleton) issued
      during a crossing still fails instead of being held.

- [ ] **UL1. Chat links: remaining gaps.** Links, trust and mentions are done on every text surface the viewer has
      (see `docs/viewer.md`, "Chat links"; history in `docs/archive/todo/viewer-ui-verification.md`). Still open:
      - `secondlife:///app/group/create` opens the groups list; the official viewer opens group creation
        (`LLGroupActions::createGroup`, llgroupactions.cpp:460-468). Needs a create-group panel
        (`GroupsClient.CreateAsync` exists); creating a group costs L$, so live checks need the user's go-ahead.
      - Icons (`LLUrlEntryIcon`, `<icon>` tags) only come from notification templates in trusted text; our toasts
        compose their own text without them, so none render yet.

- [ ] **PL1. Place windows can call a parcel "For sale" when it is not.** `RemotePlaceWindow` and `LandmarkPlaceWindow`
      go by `ParcelInfoReply.SalePrice > 0`, but the reply keeps an old price: Dore 128,128 says L$10,000 and its
      description "Not For Sale". The official place panel shows a sale only for a parcel it has full data for
      (`getDisplayInfo`, llpanelplaceprofile.cpp:543-546), so a remote parcel should show no sale line.

## Open verification

- [ ] Live-verify About Land Save changes on a smoke-account-owned parcel. The owned-places query
      returns one empty place row for these accounts, so the option controls are verified live but
      the end-to-end save is covered only by the existing ParcelPropertiesUpdate tests. Still blocked:
      Sandbox Island grants no parcel edit rights (user, 2026-12-19).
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

## Code review findings (2026-12-23)

Found by reading the code, without a build or a run; each was checked against the code around it and against
`docs/` (open, archived and deliberate-divergence entries). The ids are `RV` because `CR1`-`CR7` are the crash-report
items. Line numbers are as of the review and several of these files were being edited then, so the symbol names
are the stable reference. Ordered by severity. RV10 (a lowered work budget capacity did not hold while work was
queued) is fixed: `docs/archive/todo/renderer-todo.md`, fourteenth lite round. RV1 (parcel music opened any address on
the UI thread) is fixed: `docs/archive/todo/viewer-ui-verification.md`, link safety round.

- [ ] **RV2. Without a token the diagnostics server runs `/input` actions for any local web page.** [viewer]
  `DiagnosticsServer.RouteAsync` (`Services/DiagnosticsServer.cs:237`) calls `IsTokenAuthorized` only when
  `LIBFOPSLOP_DIAGNOSTICS_TOKEN` is set, and neither `ReadRequestAsync` nor `HandleInputAsync` looks at `Origin`,
  `Host` or `Content-Type`. No script in `tools/` sets the token, and the ports are fixed (18766, 18767, default
  46290). Failure: while a diagnostics-enabled viewer is signed in, a page open in a browser on the same computer
  sends `fetch('http://127.0.0.1:18767/input', {method: 'POST', mode: 'no-cors', body: '{"action":"sendChat",...}'})`.
  That is a simple request with no preflight, so the action runs: the avatar speaks, or a local image is uploaded
  through the thumbnail action's `file` argument. Browsers that ask before a page may reach loopback addresses
  reduce this; the others do not. Fix: refuse any request that carries an `Origin` header or whose `Host` is not a
  loopback name, before routing.
- [ ] **RV3. A failed UI picture or map tile download is kept as "no picture" for the session.** [viewer]
  `UiImageCache.RunFactoryAsync` (`Services/TextureImageService.cs:577-623`) removes an entry only when the factory
  throws; a null result is stored as a completed entry of zero bytes. Both factories turn every failure into null:
  `MapTileService.DownloadTileAsync` (`Services/MapTileService.cs:94-109`, 20 s timeout) and
  `TextureImageService.DownloadAsync` (`Services/TextureImageService.cs:337-367`, 45 s timeout). Failure: open the
  world map, a profile, a group insignia or an inventory thumbnail while the connection stalls, or during a teleport
  (the asset request waits for the new region's capabilities and the 45 s timeout ends it): that tile or picture is
  blank on every later request until the viewer restarts or the count limit (128 pictures, 512 tiles) pushes the
  entry out. The world material and animation services forget failures and ask again
  (`WorldMaterialAssetService.ForgetFailedAsync`, `WorldAnimationAssetService.GetAsync`). Fix: do not retain a
  null result (drop the entry, or keep it for a short retry delay only).
- [ ] **RV4. Chat history recall can show another conversation's log.** [viewer]
  `ChatLogService.ReadRecentHistory` (`Services/ChatLogService.cs:57-58`) takes the ordinal maximum of
  `EnumerateFiles(folder, "* - <title>.log")`. Files are named `yyyy-MM-dd - <title>.log`, so the pattern also
  matches every conversation whose title ends in ` - <title>`. Failure: with `2026-12-20 - Bob Resident.log` and
  `2026-12-20 - Fans - Bob Resident.log` (a group named "Fans - Bob Resident") in the folder, the conversation
  log's transcript for Bob shows the group's file, since "F" sorts above "B". Where `*` and `?` are legal in file
  names, `Sanitize` (`:117`) leaves them in the title and they act as wildcards as well. Fix: keep only the matches
  whose name is exactly a ten-character date, ` - `, the sanitized title and `.log`.
- [ ] **RV5. One unreadable value resets every preference, and the next save makes it permanent.** [viewer]
  `ViewerSettings.Load` (`Services/ViewerSettings.cs:621-641`) returns `new ViewerSettings()` on any
  `JsonException`, and `Save` (`:644-658`, about 70 call sites) then writes over the file. With
  `JsonStringEnumConverter` an enum name this build does not know is a `JsonException`. Failure: a settings file
  holding an enum member from another build, or a hand edit with a typo (the serializer options provide for
  hand-written files), starts the viewer on defaults with no notice; the first `Save()` replaces the user's key
  bindings, graphics presets, colours and chat-log folder, and no copy is kept. Fix: on a parse failure move the
  file aside (for example `settings.json.bad`) before anything can save, and say so.
- [ ] **RV6. An unusable asset cache folder fails every asset fetch instead of bypassing the cache.** [library]
  `AssetDiskCache.ReadAsync` (`LibFopSLop.Client/AssetDiskCache.cs:73-89`) awaits `ScanAsync` in a try/finally with
  no catch, and `Scan` (`:306-347`) calls `Directory.CreateDirectory` and lists the folder. `WriteAsync` wraps the
  same call in `catch ... when (IsStorageFailure(...))` (`:231-250`). Failure: the folder cannot be created or
  listed (the path is a file, the drive is gone, access is denied, or another process removes the folder during the
  listing): the `IOException` or `UnauthorizedAccessException` leaves `GetOrDownloadAsync` (`:38-60`) before
  `download` runs, so every texture, mesh, animation and notecard request fails for as long as the folder is
  unusable (each request repeats the scan). Fix: catch storage failures around the scan in `ReadAsync`, report them
  through `_report` and treat the read as a miss.
- [ ] **RV7. Temporary files of the decoded-texture cache are never removed or counted.** [viewer]
  `DecodedTextureDiskCache.WriteAsync` writes `<entry>.rgba.<guid>.tmp` (`Services/DecodedTextureDiskCache.cs:668`)
  and deletes it in a `finally`, which does not run when the process is killed or crashes during the write.
  `TrimIfDue` (`:846`) and `BuildIndex` (`:140`) list `*.rgba` only, so an orphan is neither deleted nor counted
  against `MaximumBytes`. Seen on the development computer at review time: 219 orphans, 383 MB, dated 2026-12-09
  to 2026-12-17, in `decoded-textures-v1`. `AssetDiskCache.Scan` already removes `*.tmp` files older than a day
  (`LibFopSLop.Client/AssetDiskCache.cs:327-342`); `MeshBlockDiskCache` (`Services/MeshBlockDiskCache.cs:220`) has
  the same gap. Fix: delete `*.tmp` files older than a day in the trim pass of both caches.
- [ ] **RV8. Two loads of one mesh asset overwrite each other's block cache entry.** [viewer]
  `WorldGeometryAssetService.LoadMeshRangeAsync` (`Services/WorldGeometryAssetService.cs:349-377`) reads the cached
  block set, adds the blocks it fetched and writes the whole set back without waiting (`_ = WriteMeshBlocksAsync`).
  Loads are keyed by asset and LOD, so two LODs of one asset run at once, and `MeshBlockDiskCache.WriteAsync` uses
  one temporary name per asset (`Services/MeshBlockDiskCache.cs:220-222`). Failure: LOD 2 and LOD 3 of an uncached
  mesh load together; each writes a set holding its own LOD only and the later `File.Move` wins, or one write fails
  on the shared `.tmp` and is only recorded, so the other LOD's block comes from the network again on the next
  visit. Separately, `ReadFile` reads names with `BinaryReader.ReadString` (`:127`), whose `FormatException` for a
  damaged length prefix is not in the catch at `:71`, and an entry that fails validation is never deleted. Fix:
  serialize writes per asset, merge with the entry on disk under that lock, use a unique temporary name, and treat
  any read failure as a miss that deletes the file.
- [ ] **RV9. An animation that cannot be fetched pushes good ones out of the animation cache.** [viewer]
  `WorldAnimationAssetService.GetAsync` (`Services/WorldAnimationAssetService.cs:62-121`) removes a failed entry
  from `_cache` (`:110`) but leaves its id in `_order`; the retry enqueues the id again (`:77`), and every enqueue
  past 256 dequeues the oldest id and removes whatever `_cache` holds for it (`:78-88`). Failure: an avatar plays an
  animation whose asset is gone, and each animation-state update asks for it again; once `_order` is full each
  retry evicts one good animation, which is downloaded and decoded again at its next request, and a stale duplicate
  id can evict the fresh entry of the same animation. Fix: take the id out of the order structure when the failed
  entry is removed (or evict by last use, as `WorldMaterialAssetService.TrimCompletedEntries` does) and give
  repeated failures a retry delay.
- [ ] **RV11. Conformance tests pass without running when their external files are missing.** [tests]
  `OpusVectorTests.TestVectorMatchesReference` and `PacketLossConcealmentAndFecStayInStep`
  (`LibFopSLop.Opus.Tests/OpusVectorTests.cs:33-36`, `:65-68`) and `EncoderTests.OfficialDecoderAgrees`
  (`LibFopSLop.Jpeg2000.Tests/EncoderTests.cs:121-124`) `return` when the vector folder or the reference
  `opj_decompress.exe` is absent. Failure: on a computer or checkout without those `D:\libs` paths, the 29 Opus
  cases and the encoder cross-check are reported as passed, so a decoder regression still gives a green
  `dotnet test`. Fix: report them as skipped, naming the missing path (xunit 2.9 has no `Assert.Skip`; a
  `FactAttribute`/`TheoryAttribute` subclass that sets `Skip` when the path is missing needs no new package).
