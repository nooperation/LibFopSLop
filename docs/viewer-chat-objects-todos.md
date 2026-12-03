# FopSLop Viewer — chat, objects, and interaction UX plan

Goal: make chat read like real conversation, make every sender identity actionable and
non-spoofable, give objects a usable browser instead of a raw nearby dump, move controls where they
belong, and make inventory/profile images work like the mainstream viewers.

## Work items

1. [x] **Natural transcript rows.** Every message now names its actual speaker, including your own
   messages; there is no "You:" substitution. Whisper, shout, group, conference, IM, notice, and
   error verbs stay explicit. Message text uses a selectable text block, so a transcript can be
   copied with the mouse in addition to the whole-transcript shortcut.
2. [x] **Clickable sender identity.** A sender name is a keyboard-focusable button that opens the
   resident's profile. Scripted-object rows show the object name plus an `(object)` marker and open
   the owner's profile, so an object cannot look like a resident. Unnamed objects are labelled
   "Unnamed object" rather than being presented as a system notice.
3. [x] **Sender context menu.** Right-clicking or pressing Shift+F10 on a sender offers View profile,
   Send IM, Add friend, Teleport to, Offer teleport, Request teleport, Report abuse, Block, Copy
   name, Copy URL (`secondlife:///app/agent/<id>/about`), and Copy mention URI
   (`secondlife:///app/agent/<id>/mention`). Object rows target the owner and label the actions
   accordingly. Report abuse opens a dedicated category/summary/details window. Block uses the
   server mute list after confirmation.
4. [x] **Conference identity.** Conference tabs use the invitation's session name, or fall back to
   "Conference with <initiator>". The title is also shown as a context prefix on each conference
   line, so a tab is never just "Conference" with no source.
5. [x] **Transcript find on demand.** The find field is hidden until the Find button, Ctrl+F, or the
   View menu opens it. Escape clears the filter, hides the field, and returns focus to the composer.
   Directory search moved to Ctrl+Shift+F.
6. [x] **World-map double-click.** The world map accepts a double-click on a point, selects that
   destination, and starts the teleport, matching the local map.
7. [x] **Movement in the right panel.** Movement controls moved out of the World tab and into a
   collapsed Movement section where the nearby-objects dump used to be, leaving the nearby-people
   list visible. A Browse nearby objects button lives in the same section.
8. [x] **Objects browser.** A dedicated, virtualized window reads the full simulator object snapshot.
   It filters by distance, name/description, clickable, scripted, sittable, worn by another resident,
   and worn by you. Rows show distance, position, owner, interaction tags, and only the actions that
   apply (Details, owner profile, Touch, Sit, Take when owned, Pay when take-money). Owner names are
   resolved and display-name formatted in the background. The main nearby list now keeps only the
   nearest 300 objects within 128 m, so regions with thousands of prims stay responsive.
9. [x] **Inventory interaction.** The inventory action side panel is gone. The tree has one search
   box, a type filter, and a toolbar row with Expand loaded / Collapse all. Right-click context
   menus choose only applicable actions for the row, including Open, Wear/Add, Wear & replace,
   Attach, Rez, Rename, Move, Copy, Offer, Trash, outfit actions, and Properties. Properties opens a
   dedicated read-only window. Empty folders are hidden while a text or type filter is active;
   load-more rows are hidden while filtering.
10. [x] **Image viewer.** Profile, First Life, pick, and group pictures are buttons. A click opens a
    large uniform-aspect viewer with dimensions, asset UUID, identity context, and an honest note
    when the service does not report an uploader or date. A View profile button is offered when the
    picture belongs to a known resident; group pictures do not invent an uploader.
11. [x] **Verification.** Unit tests cover natural names, direct/group/conference labels, object
    notices and alerts, object-name anti-spoofing, and owner targeting. The full solution builds.
    `tools/gui-live-smoke.ps1` now also verifies the objects browser, clickable sender profiles,
    sender context-menu mention URIs, mouse text selection in the transcript, and on-demand
    transcript find, alongside the earlier login, inventory, profile, map, preferences, outbound
    chat, copy-transcript, nearby-chat, and IM checks. Image viewing was exercised live on an
    uploaded profile picture and a live group insignia, including dimensions and the profile button;
    the uploaded test picture was removed afterwards.

## Live verification notes

- `GUI_LOGIN_OK`, `GUI_INVENTORY_OK`, `GUI_OBJECTS_OK`, `GUI_PROFILE_OK`, `GUI_MAP_OK`,
  `GUI_PREFERENCES_OK`, `GUI_OUTBOUND_CHAT_OK`, `GUI_COPY_TRANSCRIPT_OK`,
  `GUI_TEXT_SELECTION_OK`, `GUI_FIND_OK`, `GUI_NEARBY_CHAT_OK`, `GUI_IM_OK`,
  `GUI_SENDER_PROFILE_OK`, `GUI_SENDER_MENU_OK`, and `GUI_LIVE_SMOKE_PASSED` all passed.
- The sender menu was opened with Shift+F10 and Copy mention URI was confirmed against the clipboard.
  Report abuse was opened and cancelled without filing a report. No live report was submitted and no
  resident was blocked.
- The world-map double-click path is implemented through the same tested map-selection and teleport
  commands as the local map; the smoke test deliberately does not teleport the account around the
  grid. Conference naming is covered by unit tests and the invitation title path rather than a live
  conference because the smoke accounts have no conference peer.
