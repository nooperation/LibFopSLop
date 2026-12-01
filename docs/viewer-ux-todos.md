# FopSLop Viewer — visual, map, image, and inventory UX plan

Goal: make the viewer pleasant for fully sighted users without weakening its screen-reader-first
design, and make the inventory match what Second Life residents expect.

## Work items

1. [x] **Visual foundation.** Larger always-visible scrollbars, accent colour system, coloured
   transcript rows, avatar initials, card/spacing polish, brand strip, dark-theme surfaces, and
   high-contrast overrides.
2. [x] **Texture image service.** Fetch texture assets through the ViewerAsset capability, decode
   JPEG2000 with CoreJ2K, cache Avalonia bitmaps, and handle failures without breaking a profile.
3. [x] **Profile images.** Show Second Life and First Life profile pictures with accessible labels
   and graceful "no picture" states.
4. [x] **Map tile service.** Fetch `map.secondlife.com` tiles for zoom levels 1–8, align region
   coordinates to tile boundaries, cache images, and expose pure math for tests.
5. [x] **Interactive map control.** Pannable, zoomable tile map with region names, self and nearby
   avatar dots, colour legend, keyboard-accessible pan/zoom, and an accessible text summary.
6. [x] **Local map on the main window.** Compact live map in the nearby panel showing where you and
   the other avatars in the simulator are, plus a textual equivalent. The compact map labels only
   "You"; full names live in the nearby list and summary.
7. [x] **Graphical map window.** Tile map with search, current-region inclusion, teleport,
   click-to-target, zoom/pan controls, and a region list as the accessible alternative.
8. [x] **Inventory tree.** One SL-style tree containing folders and items, lazy loading, worn
   indicators, type glyphs/colors, and 200-row paging for folders with many items.
9. [x] **Current outfit.** A worn-items tab with take-off, replace-with-selected, attach, gesture
   activate/deactivate, saved-outfit wear/add, and automatic refresh after every change.
10. [x] **Inventory usability.** Item/folder actions, rename, delete, move/copy/offer, folder and
    notecard/script creation, filtering of loaded items, Enter/double-click activation, and
    large-inventory safeguards.
11. [x] **Accessibility and visual audit.** UIA names for tree, chat, roster, outfit, map-region and
    inventory rows; live-region status text; text alternatives for maps and pictures; focus and
    scrollbar checks in the light theme. Dark/high-contrast surfaces are styled but should still be
    spot-checked with a screen reader on each release.
12. [x] **Verification.** Paging and map-math unit tests (69 total), full solution build, live GUI
    checks of login, inventory tree/paging, wear/take-off, replace, current outfit, map window,
    local map, and chat; `tools/gui-live-smoke.ps1` now checks the inventory tree and map window.

## Login-noise follow-up

- [x] Group membership events that arrive during the initial login sync populate the Groups list but
  no longer emit "You are now a member…" transcript notices or announcements. A ten-second quiet
  period distinguishes bulk login sync from a real join/leave during the session.
- [x] The restored main-window size is clamped to the current screen working area and centred, so a
  previously maximized 2560-wide window cannot start with the nearby column off-screen.

## Completed polish

- [x] Map-dot names avoid collisions by trying right, left, above, and below placement; a name is
  omitted only when every candidate overlaps, and the nearby list still names every avatar.
- [x] Compact left-panel tabs fit Friends, Groups, World, and Inventory on one row.
- [x] High-contrast mode now follows windows opened after startup. A class handler applies the
  `high-contrast` window class to every new window; main, inventory, and map were checked visually
  in dark and high-contrast themes.

## Remaining polish

- [ ] **Blocked:** profile-picture verification with a resident who actually has a Second Life and
  First Life picture. The smoke accounts have none, and sampled public profiles (Strawberry Singh,
  Strawberry Linden, Grumpity Linden, Whirly Fizzle, and nearby residents) also reported no image
  IDs. The texture decode path is covered by `TextureImageTests` (synthetic JPEG2000 → PNG), and
  the profile image binding is implemented; a resident known to have a picture is needed for the
  final visual check.
- [ ] Individual screen-reader pass through script permission, offer, and payment dialogs in
  high-contrast mode. The global window class handler now applies the high-contrast class to these
  windows as they open.
