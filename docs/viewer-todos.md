# FopSLop Viewer — open TODOs

Only open, blocked, or recurring work is listed here. Completed work is removed rather than kept as
history; use git history for the implementation record. Protocol and live-test coverage TODOs remain
in the generated `coverage-todos.md`.

## Current UI work

No open UI work items.

## Recently completed UI verification (2026-12-05)

- Crossing a region no longer blanks Nearby. The destination region's last child-snapshot
  residents remain as a fallback until its root circuit supplies full avatar updates, and stale
  regions are pruned on the radar tick instead of clearing the whole list. Walk to and Follow keep
  the last leg alive and allow a 15-second tracking gap during the interest-list handoff, so a
  border crossing no longer reports the target as lost. Known neighbour endpoints and names are
  cached and reused when entering a region; the region being left is cached from the old root
  circuit, so crossing into a new region reconnects the source region as a child neighbor.
  Returning to a previously visited region also reopens its child circuits even when the simulator
  does not repeat EnableSimulator. Restored links publish the normal announced/ready events, so
  the Nearby summary and regional row labels refresh. Teleport completion also ignores stale
  region-entry events from the region being left. The focused `-OnlyCrossRegionNearby` check
  walked to a resident across the border, reached them, found them plus local residents in Nearby,
  and verified the source region was reconnected and had visible residents
  (`GUI_CROSS_REGION_NEARBY_OK`, `GUI_CROSS_REGION_SOURCE_OK`,
  `GUI_CROSS_REGION_SOURCE_NEARBY_OK`). The live `cross-region-walk` probe asserts both the source
  region (after crossing) and the peer's region (after teleporting away and back) reconnect.
- Every theme now owns a complete viewer and chat palette. Preferences → **Chat colors** edits
  message text, timestamps, context labels, history text, sender colors for every chat kind,
  message backgrounds, and the interface/window/control colors for one theme at a time. Each row has
  a hex value, live swatch, and inline validation; Reset restores the selected theme. The **Custom**
  theme was added to the Appearance dropdown, and Custom/Light/Dark/High contrast palettes persist
  separately in settings. The transcript re-renders when the palette is applied, which fixes the
  dark-theme case where light-palette sender/body colors stayed on a dark background. Fluent button,
  input, list, menu, and tooltip brushes now follow the same palette; the Custom base control chrome
  is chosen from the window background's luminance. The focused `-OnlyThemeColors` check selected
  Custom, changed message text to #00FF00, saved, reopened, and verified both the persisted value and
  the editor's Custom selection.
- Incoming friendships, teleport offers, and teleport requests now share a three-way dialog with
  Accept, Decline, and Block. A teleport request offers the sender a lure back when accepted; Block
  declines first where a transaction exists and then server-mutes the resident. Outgoing friend,
  teleport-offer, and teleport-request actions prompt for an optional reason before sending. The
  focused `-OnlyRequestDialogs` check verified both an incoming teleport request and an incoming
  friendship offer show Block and Decline (`GUI_TELEPORT_REQUEST_DIALOG_OK`,
  `GUI_FRIEND_OFFER_DIALOG_OK`).
- Directory search people rows use profile pictures or initials and the standard resident context
  menu instead of per-row Instant message and Profile buttons. Other search categories keep their
  actions. The focused `-OnlyProfileLeave` check opens a person profile through that menu.
- The profile window was rebuilt: selectable name and read-only UUID box, red/green online state,
  action buttons for Find on map, Offer teleport, Add/Remove friend, Pay, Instant message, and Block,
  and a new About layout with labelled detail rows for member since, account, and partner in a
  **Profile details** panel beside the picture, then the About description and privacy panels. The
  Groups list moved back into its own second tab, followed by Picks, First Life, and Notes. Find on
  map works for yourself and friends who share their map location. Accepting a friendship offer
  refreshes an open Friends list. The full smoke verifies the tab order, profile details, UUID,
  Groups tab, and Find on map.
- The mini map mouse wheel steps its detail zoom. The world map zooms three more steps beyond its
  most detailed tile level (2×, 4×, 8×); the focused `-OnlyMap` check reports
  `GUI_MAP_DETAIL_ZOOM_OK Zoom 1 of 8, detail 8×`.
- The Nearby mini map zooms from 1/8× through 8× (1/8×, 1/4×, 1/2×, 1×, 2×, 4×, 8×), keeping dots
  and labels legible while the tile background scales; when zoomed below 1× the anonymous estimate
  layer widens to a 5×5 region block. The full smoke checks the 1×/4×/1/8× status changes and the
  return to 1× (`GUI_LOCAL_MAP_ZOOM_OK`).
- Nearby people have **Walk to** and **Follow** menu actions backed by the library's
  `WalkToAsync`: best-effort straight walking with live turning and grid-global destination
  conversion across region borders. Both re-read the person's live position and keep walking while
  they move; Walk to stops within 1.5 m and announces arrival, while Follow stays active, idles when
  close, and resumes when they move away. Follow shows a **Following name** status with a **Stop**
  button in the bottom bar, visible only while following. The viewer stands a seated avatar, refuses
  while flying, cancels when no progress is made for three seconds, and stops either mode on manual
  movement, jump, flight, sit, or teleport. The live `walk-to` probe walked 4.8 m to its target; the
  focused `-OnlyWalkTo` check reported `GUI_WALK_TO_OK reached`, and the new `-OnlyFollow` check
  verified the marker, the Stop button, and cancellation by the Jump control
  (`GUI_FOLLOW_MARKER_OK`, `GUI_FOLLOW_STOP_OK`, `GUI_FOLLOW_MANUAL_STOP_OK`). The
  `cross-region-walk` probe confirms both ordinary held movement and Walk to cross the Ahern/Dore
  border; Walk to finished 0.98–1.41 m from the peer in three consecutive runs.
- Region presence announcements now seed silently after login or a region crossing. Initial residents
  extend a short quiet period, and only later arrivals/departures produce "Add player:" / "Remove
  player:" lines. The focused `-OnlyPresence` check still sees a genuine peer login/logout.
- Final 2026-12-05 verification: 157 viewer tests and 1,111 core tests passed; the full GUI smoke
  passed including `GUI_LOCAL_MAP_ZOOM_OK` (through 1/8×), `GUI_PROFILE_DETAILS_OK` (tab order,
  Groups tab, Find on map), `GUI_PROFILE_MAP_OK`, `GUI_MAP_DETAIL_ZOOM_OK`, and the Chat colors tab;
  `-OnlyWalkTo` reported `GUI_WALK_TO_OK reached`; `-OnlyFollow` passed all three follow checks;
  `-OnlyThemeColors` selected Custom, changed message text to #00FF00, and verified it persisted;
  `-OnlyCrossRegionNearby` walked across the border, preserved the peer in Nearby, and reconnected
  the source region with its residents visible;
  `-OnlyProfileLeave` passed through the new Groups tab; `-OnlyRequestDialogs` passed both incoming
  dialog checks; and `-OnlyPresence` passed. The live `cross-region-walk` probe passes normal
  movement and Walk to across Ahern→Dore and asserts the peer's region is reconnected after
  teleporting away and back; `neighbor-observation` still passes. The focused cross-region walk-to
  check is best-effort because the viewer does not pathfind, so terrain can block a rerun.

## Recently completed UI verification (2026-12-04)

- Multiple nearby simulators can stay connected. Preferences → World → **Nearby regions to connect**
  offers none through eight circuits; the default is none, and the setting applies live. Lowering
  the limit closes the farthest circuits first and raising it reopens simulators already announced.
  Connected regions contribute live avatars to Nearby, which sorts everyone by grid-global distance
  and appends the region name to neighbour rows and their accessible names. Neighbour residents
  come from the child circuits' `CoarseLocationUpdate` rows, which carry their agent ids and live
  positions; names resolve through the normal name/display-name path. The mini map and world map
  place named neighbour dots at their own region offsets. Both maps suppress anonymous estimate
  dots for every connected region, and the world map has an **Estimated residents** layer toggle
  for the remaining regions. Opening the world map focuses the region-name field, and the automatic
  "Active group is now" transcript line is gone. The focused `-OnlyMap` check verifies search focus
  and the estimate-layer toggle; the focused `-OnlyNeighbors` check enables eight circuits, watches
  a peer enter the neighbouring Sandbox Island Extension, and finds its nearby row through the
  connected region. The live `neighbor-observation` probe verifies the coarse row carries the peer's
  agent id.
- The inventory item menu now exposes Wear, Add, Attach To, and Attach To HUD. Body and HUD
  point submenus list the viewer's point number and the item already attached there; the attach
  chooser was rebuilt as a searchable body/HUD list with occupied-point names and the Bento points
  (Tail Tip 44 and Tongue 52 are included). Current Outfit has its own right-click menu for take
  off, replace, gesture deactivation, and Find in inventory. The live `inventory-attach` check
  attached an object at Tail Tip (44) and verified the state on the owner and peer.
- Inventory supports an internal copy/paste clipboard. An item or folder can be pasted as a full
  copy (personal folders are copied recursively; Library folders use the Library API) or as an
  item/folder link. Link rows carry a Link badge and "Link to …" kind text, links can find their
  original with the tree expanded and paged to the target, and originals can apply a link-only
  inventory filter with a Clear link filter action. The live `inventory-links` probe created and
  removed both an item link and a folder link through AIS.
- System folders use distinct glyphs and colours (Animations, Body Parts, Calling Cards, Clothing,
  Current Outfit, Favorites, Gestures, Landmarks, My Outfits, Notecards, Objects, Scripts, Settings,
  Sounds, Textures, Trash, and Materials); ordinary folders keep the plain folder icon. The Trash
  check now uses the AIS trash folder type 14.
- Right-side row tags reserve space for the scrollbar in Inventory, Current Outfit, Group members,
  Nearby objects, and the friend rights columns. Group member rows wrap their status/date text so
  it is no longer cut off.
- The world map's Map details expander is gone. A compact status line carries the detailed counts
  in its accessible help text. Map layer requests are retried per layer after a partial failure,
  which restores land-for-sale and event markers that previously stayed missing for ten minutes.
  Land-for-sale listings shade an area matching the listing's square metres, and the four Ahern
  welcome-area infohubs are shown when the telehub layer omits them. The Nearby mini map shares
  the world map's layer settings and markers, shows the current region label, and adds anonymous
  resident dots for the region.
- About Land disables parcel-edit inputs unless you own the parcel, are an estate manager, or have
  the matching group power for that section. A warning explains the read-only state.
- Group Info is taller; Members & Roles has a member name/title/status filter, Assigned roles and
  Allowed abilities show counts in their headings, the bottom action bar appears only on the
  General tab, and the Groups list marks the active group with a badge and has a top None entry
  that clears it. Double-clicking a group in People and world opens Group Info. The live
  `active-group` probe activated a group, cleared it to None, and restored the previous group.
- Members & Roles is now a uniform three-column table: name, title, and last login/status. The
  same columns and widths are used by the heading row and every member row.
- The four Ahern/Morris/Dore/Bonifacio welcome-area infohubs sit at the shared region corner
  instead of the region centres: Ahern's icon is at its south-west corner, Morris's at its
  north-west corner, Dore's at its south-east corner, and Bonifacio's at its north-east corner.
  Centred rows reported by the telehub layer are dropped near those spots. `-OnlyMap` searches for
  Ahern (grid 997,1002) and captures the four icons around the corner. The Nearby mini map now
  fetches anonymous resident dots for the surrounding 3×3 regions and merges them with the named
  nearby avatars, so remote-region population appears as the map is panned.
- Inventory root folders are sorted as two alphabetical groups: system folders first, then every
  other root folder. Double-clicking an object or object link in My Inventory toggles its worn
  state: a worn object is taken off, an unworn object is added. Library objects, folders, and
  other item kinds keep their existing double-click behaviour.
- A group-chat invitation is recognised in the conference-invitation stream and opens that
  group's conversation automatically instead of showing a conference dialog. The invitation's
  first line appears in the group transcript, the last 100 session-history entries load behind it,
  and the participant toggle lists the current session roster. Ad-hoc conferences still show the
  invitation dialog and now also show the initial line in the conference transcript. Persisted
  direct-IM history is read oldest-first so it appears before live messages.
- Group and conference chats now have a header bar above the transcript with the session name, a
  Participants toggle, and a Group info button for group chats. Participant rows expose the standard
  resident context menu and add Eject from group / Ban from group actions when the account has those
  powers; clicking a participant no longer opens a profile. The Chats list shows a group insignia or
  resident profile picture in its row when available, with a coloured initial fallback.
- Members & Roles now shows only the selected member's name above the role panels, without title
  or last-login detail.
- The Chats list has a context menu: **Leave group chat** sends a group-chat session leave and
  closes the tab, **Leave conference** leaves the conference and closes it, and **Close chat**
  closes a direct-message tab. Nearby chat has no close menu. The focused `-OnlyGroupChat` check
  invoked Leave group chat and verified the conversation disappeared.
- Pressing Enter in the world map's region-name field now starts Find. The focused `-OnlyMap`
  check uses Enter to find Ahern (grid 997,1002) and shows the four infohubs around the corner.
- Forward and backward movement while flying now use level flight axes instead of the last look
  pitch, which could make AT_POS/AT_NEG move mostly vertically. The live `flight-movement` probe
  at Ahern flies forward and backward and reports nonzero distances.
- Seated avatars are projected from their seat object's world transform (including nested linkset
  parents) instead of using the parent-relative 0,0 position, so the nearby list and map keep them
  at their actual location.
- Image preview windows read the uploader and upload time embedded in the JPEG2000 COM marker and
  show "Uploaded by <name> on <date>". The uploader name is a blue profile link with the standard
  resident context menu. The raw asset UUID line and "Profile picture of …" description are gone.
  The parser is `TextureCommentParser` in the client library, and the focused `-OnlyPictureInfo`
  check verified a real profile picture's uploader and date.
- The current region's anonymous map-service dots are omitted from the Nearby mini map; named
  nearby residents and anonymous dots in other regions remain. Script dialogs no longer place a
  persistent red assertive announcement in the status bar.
- The Current Outfit correlation now includes attachments that are parented to the avatar in the
  observed scene even when AvatarAppearance omits them. The Senra fox tail reports object state
  0xC2 (Tail Tip, 44) and was previously missing because it was absent from the appearance list;
  the full smoke now reports `GUI_OUTFIT_ATTACHMENT_OK … attached to Tail Tip`.
- Find original clears an active Find all links filter before revealing the base item, so the
  original is no longer hidden by the link-only filter. Group member columns are clickable
  sortable headers (name, title, last login/status) with ascending/descending arrows and
  accessible sort help.
- The nearby mini map fetches anonymous resident dots around its current panned centre instead of
  only the avatar's region, so panning to a remote area shows that area's population.
- Chat history loaded from persisted or session history is rendered muted and its accessible text
  starts with "Historic message". Object message bodies use the object colour, and an object's
  `(object)` marker is part of the clickable sender target, so an unnamed object still opens its
  owner's profile. A new Preferences option announces residents entering
  and leaving the region with an "Add player:" / "Remove player:" line whose name opens the
  profile; the focused `-OnlyPresence` check enabled it, saw both lines from a peer login/logout,
  and restored the setting.
- Nearby people use profile pictures in their circular avatars when available and fall back to the
  initial colour. The movement controls are now a compact two-row pad with forward/back, strafe,
  turn, and hold Up/Down; Jump, Fly, Run, and a combined Sit/Stand control share one row, and the
  status/help text is gone. Fly and Run are toggles.
- Chat sender labels are colour-coded by source: residents, scripted objects, viewer/library
  system text, Lindens, and Second Life server messages. Message bodies keep the normal text
  colour, and the line text still names the message kind so the colour is supplementary.
- The full GUI smoke passed on 2026-12-04 after the automation was changed to set the composer
  text through its ValuePattern and to focus the transcript before the keyboard menu check. The
  focused `-OnlyGroupChat` check opened the Bad Coders header from a session invitation, showed the
  invitation line and participants list, and listed 3 participants. The live `group-chat` probe
  returned 6 history rows containing its new message and reported 3 participants. The smoke avatar's
  fox tail now resolves as `GUI_OUTFIT_ATTACHMENT_OK … attached to Tail Tip`; the compact movement
  pad, nearby profile pictures, transcript history, and sender menu checks also passed. All other
  inventory, map, group, About Land, chat, and cache checks passed.

## Recently completed UI verification (2026-12-03)

- World-map region loads are capped at the central 1,024 visible regions, anonymous-dot requests
  are limited to the nearest 256 regions in batches of 64 with a short inter-request pause, and map
  block requests are spaced. `-OnlyMap` reached zoom 8 of 8 without a refresh error and reported
  the cap and dot limit.
- Notification and script-dialog details use selectable text instead of read-only text boxes.
  `-OnlyScriptDialog` and `-OnlyGroupNotice` verified both surfaces through UIA.
- The visible Copy transcript toolbar button and menu item are gone; Ctrl+Shift+C still copies the
  whole conversation and the full GUI smoke verifies the shortcut.
- The main transcript uses single line spacing instead of blank lines between messages.
- Group Info → Members & Roles loads every member with condensed rows, offers invite/eject/ban/CSV
  export, and fills side-by-side Assigned roles and Allowed abilities panels from the selected
  member. Raw power numbers are gone from both Members & Roles and General. `-OnlyGroupInfo` and
  `-OnlyGroupModeration` passed with 4 members and 9 role checkboxes.
- The World tab and left-rail World button are removed from People and world.
- People and world uses the card layout, friend profile icons, three inline friend-rights
  checkboxes that update immediately, and a right-click friend menu. The full GUI smoke verified
  the layout, row menu, absence of the World tab, and that toggling a right changed its state
  immediately and a second toggle restored it. Stale roster snapshots are ignored while a local
  rights change settles.
- Current Outfit has a name filter and an outfit type filter (attachments, clothing, body parts,
  gestures, other). The full GUI smoke opens the tab and exercises both controls.
- Current Outfit also includes self attachments that are present in AvatarAppearance but missing
  from the Current Outfit folder links, by correlating each attachment object with its observed
  AttachItemID. Those inventory items are marked worn in the tree. The live smoke verifies the
  attached “Senra Jamie - anthro - fox - tail - red” appears in Current Outfit with its attachment
  point. Detach-only entries take off through ObjectDetach.
- The world map hides region names and resident dots beyond zoom level 3, draws a red target
  circle on a single click, and loads infohub, land-for-sale, general/moderate/adult event icons
  with layer checkboxes. The map details expander was later replaced by a compact status line whose
  accessible help text carries the detailed counts. `-OnlyMap` verified the marker counts, layer
  filters, target click, and zoom-8 detail limiting.
- Group Info's Founded by name is an inline profile link alongside the owner link.
- The local nearby map can be dragged to pan and has a Center button that resumes following your
  avatar. The full GUI smoke dragged the map, verified the centre moved, and used Center to
  restore it.
- The movement pad has hold-down Up and Down controls for flying, swimming, jumping, and crouching;
  Page Up and Page Down hold the same controls when focus is not in a text field. The full GUI smoke
  checks both new controls.

## Open verification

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
