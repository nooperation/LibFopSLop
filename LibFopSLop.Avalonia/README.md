# FopSLop Viewer

FopSLop Viewer is a modern Second Life text client built with Avalonia and LibFopSLop. It is
designed for keyboard-only use and for people who use a screen reader. It does not render the 3D
world; profile pictures and Second Life map tiles are shown as images, while the rest of the grid's
conversations and actions are presented as text.

The main window puts the two things that matter most in the centre of the experience:

- The **conversation area** is the centre column: a transcript, a find field, and a large message
  box with an always-visible Send button.
- **Nearby people** are a permanent right-hand panel with names, distances, chat and profile
  actions, and a filter. A live local map above the list shows you and nearby avatars, and Nearby
  objects sit in a collapsed section at the bottom of that panel.
- Friends, groups, world information, and the inventory entry point are secondary panels on the
  left. Inventory, map, directory search, uploads, and the mute list open in their own windows.

## Features

- Sign in with account name, password, and any start location (`last`, `home`, or
  `Region/X/Y/Z`); optional remembered account and password encrypted with Windows DPAPI.
- Nearby chat, whispers, shouts, direct instant messages, group chat, conferences, unread
  conversation counts, typing indicators, timestamps, transcript find, and transcript copy.
- Friends roster with presence, IM, profiles, tracking, rights editing, friendship offers, and
  friend removal.
- Groups with activation, chat, information, members, notices, notice sending, invitations, and
  leaving.
- Resident profiles with profile and first-life pictures decoded from SL textures, about text, first
  life, groups, picks, private notes, and a standard editor for your own profile. **My profile** is
  in the toolbar, the View menu, and Ctrl+Shift+P.
- Profile Groups and Picks tabs with selectable lists and detail panes: group pictures, charters,
  membership, join/leave/chat/active actions, and pick snapshots, descriptions, locations, and
  teleport. You can create, edit, and delete picks on your own profile.
- Configurable resident names: legacy names, display names with the legacy username, or display
  names only. Display-name lookups resolve in the background without hiding the legacy fallback.
- Profile pictures and first-life pictures can be uploaded from local images; the viewer resizes and
  encodes them as JPEG 2000. Raw JPEG 2000 codestreams are accepted without recompression; JP2
  containers are recompressed to the codestream form the uploader accepts.
- Inventory browser with one Second Life style tree containing folders and items, lazy folder
  loading, 200-row paging, worn badges, type colours, loaded-item filtering, notecards and scripts
  read/write, new folders and items, rename, trash, empty trash, wear/add, wear/replace, attach,
  rez, move, copy, and inventory offers.
- Current Outfit tab with take-off, replace-with-selected, gesture activate/deactivate, saved-outfit
  wear/add, and automatic refresh after every outfit change.
- Pannable and zoomable world map using the Second Life map tile service, with region labels,
  current-region inclusion, avatar dots, search, click-to-target, and teleport. Double-click the
  compact local map to teleport within the current region.
- Nearby radar for people and objects, with profiles, IM, touch, sit, take, pay, and object details.
- Movement (step, turn, jump, fly, run, sit, stand), local teleport, region/SLURL teleport, home,
  teleport offers and lures, and script teleport requests.
- Region, parcel, position, SL time, sim statistics, economy, and script-control status.
- Money balance, payments to residents or objects with confirmation, uploads with cost
  confirmation, map, directory search, and the server mute list.
- Script dialogs, per-permission script consent, simulator alerts, URL requests, and unsolicited
  offers each have an accessible window with explicit accept, decline, mute, or ignore actions.

## Accessibility

FopSLop Viewer treats UI Automation as a first-class output, not an afterthought.

- Every input, button, list, tab, and dialog action has an automation name and help text.
- New chat, instant messages, notifications, and system messages are written to UIA live regions
  (polite and assertive) and can also be self-voiced on Windows.
- Announcement categories, the "only when inactive" option, typing announcements, and self-voicing
  voice/rate/volume are configurable in Preferences.
- Transcripts are ordinary focusable lists. Use the arrow keys to read messages, and
  **Ctrl+Shift+C** to copy the whole transcript.
- **F8** focuses the message box, **F1** opens the shortcut list, and **Ctrl+U** selects the next
  unread conversation.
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

Settings are stored in `%LOCALAPPDATA%\LibFopSLop\Viewer\settings.json`. Remembered passwords are
protected with DPAPI for the current Windows user. Optional chat logs are written under
`%LOCALAPPDATA%\LibFopSLop\Viewer\logs` unless another folder is chosen.

## Live test harness

`tools/gui-live-smoke.ps1` reads the same DPAPI-protected smoke accounts as the library live tests
(`%LOCALAPPDATA%\LibFopSLop\smoke-test.json`), launches the Debug viewer with a developer-only
digest auto-login hook, and drives the real UI through Windows UI Automation. It verifies:

1. Real grid login and the connected main window (including the region summary).
2. Inventory tree with accessible folder names, the self-profile editor, the world map window, and
   Preferences.
3. Outgoing nearby chat typed through the real composer, received by the second account.
4. Copy transcript.
5. Incoming nearby chat and a direct IM from the second account, including the unread IM tab.

```powershell
./tools/gui-live-smoke.ps1
```

It prints status lines and saves screenshots to `%TEMP%\fopslop-live-*.png`. Credentials and the
digest are never printed. The Debug-only auto-login hook is compiled out of Release builds; it is
driven by `LIBFOPSLOP_VIEWER_TEST_USER`, `LIBFOPSLOP_VIEWER_TEST_DIGEST`, and
`LIBFOPSLOP_VIEWER_TEST_START`, which the script sets only on the child process.

If the incoming-checks fail, make sure the first account has not muted the second account: open
**View → Mute list** in the viewer and unmute it. Server mutes suppress both nearby chat and IMs by
design.

## Deliberate limits

- No 3D rendering, voice, or media playback. Profile pictures, group insignias, pick snapshots, and
  map tiles are decoded and shown; object images, animations, and sounds are not. Objects are
  described as text and IDs. Some regions do not grant ViewerAsset, so textures fall back to the
  public Second Life asset CDN by UUID.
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
