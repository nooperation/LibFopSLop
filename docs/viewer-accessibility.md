# FopSLop Viewer accessibility guide

This guide is for screen-reader users, keyboard-only users, and anyone configuring FopSLop Viewer
for low-vision use. The viewer is built with Avalonia and exposes Windows UI Automation (UIA).

## Screen readers on Windows

FopSLop Viewer works with screen readers that consume UIA, including Narrator and NVDA. The live
regions used for announcements are polite and assertive UIA live regions. Start the screen reader
before or after launching the viewer; both orders work.

When you sign in, focus moves to the message box automatically. The status bar and toolbar are
ordinary text and are read with the screen reader's browse commands. Lists are focusable; use the
arrow keys to move through rows, and Page Up/Page Down to move by view. The transcript is one
focusable text surface rather than a list of rows; use the screen reader's text commands to read
it, or select text with the keyboard or mouse and copy it.

## The main window in reading order

1. Menu bar: File, View, Help.
2. Toolbar: status, avatar, region, position, balance, and window actions.
3. Left rail: the Chats list, then the People and world menu (Friends, Groups, World, Inventory, Map,
   Objects, My profile, Preferences, Mute list).
4. Centre conversation area: the selected conversation name on the chat list row, one large
   transcript, the find box when requested, the typing indicator, and the message box.
5. Right panel: the local map (a visual companion with a textual summary), Nearby people and its
   filter, the people list, and the always-expanded movement controls.
6. Status bar: current status, unread summary, polite announcement, and urgent announcement.

The primary elements are deliberately large and central:

- The **transcript** fills the centre and is a single selectable text surface, so a drag or Ctrl+A
  selects across message boundaries.
- The **message box** sits below the transcript and is focused after sign-in.
- **Nearby people** is always visible on the right. Each person has a name, distance, Chat, and
  Profile button. Movement controls stay expanded below the list.

## Keyboard shortcuts

| Key | Action |
| --- | --- |
| F1 | Open the keyboard shortcut list. |
| F8 | Focus the message box. |
| Ctrl+U | Select the next unread conversation. |
| Ctrl+D | Disconnect. |
| Ctrl+Shift+C | Copy the whole selected conversation. |
| Ctrl+, | Open Preferences. |
| Ctrl+I | Open the inventory browser. |
| Ctrl+M | Open the map. |
| Ctrl+Shift+P | Open your own profile editor. |
| Ctrl+F | Open the transcript find box. |
| Ctrl+Shift+F | Open directory search. |
| Enter | Send the message (when the composer or Send button is focused). |
| Escape | Close a dialog without the destructive action, or clear the transcript find field. |
| Tab / Shift+Tab | Move between controls. |
| Arrow keys | Move through lists; when the transcript is focused, move the text caret/selection. |
| Shift+F10 | Open the focused transcript's or inventory item's context menu. |
| Alt+letter | Open menu items by access key. |

## Announcements and self-voicing

Preferences → Accessibility controls what is announced:

- Nearby and group chat
- Instant messages
- System messages
- Notifications and offers
- Only announce when the viewer is not the active window
- Typing indicators
- Messages you send

Self-voicing is optional and Windows-only. It uses the installed SAPI voices and reads the same
announcement text as the live region. It supplements a screen reader; it does not narrate focus
changes or the rest of the interface. Choose a voice, rate (-10 to 10), and volume, then Save. The
Test announcement button uses the last saved settings.

The bottom-right status area shows the most recent polished announcement and the most recent urgent
announcement with ellipsis; the full text is still delivered to UIA. The most recent messages remain
available in the transcripts.

## Reading and sending chat

- The transcript is one focusable text surface. Tab to it, then use the screen reader's browse or
  text commands to read it. A mouse drag or Ctrl+A selects across multiple messages, and Ctrl+C
  copies the selection. Ctrl+Shift+C copies the whole conversation.
- Each line still names its speaker and message kind, and timestamps appear when enabled. Scripted
  objects are marked `(object)` so they cannot be mistaken for residents.
- Click a sender name, or use the transcript context menu (Shift+F10), to open that resident's
  profile or reach View profile, Send IM, Add friend, Teleport to, Offer teleport, Request teleport,
  Report abuse, Block, and Copy name/URL/mention URI. The context menu also has a **People in this
  chat** submenu listing every interactive sender.
- Find is hidden until you press Ctrl+F or the toolbar Find button. The find field filters the
  visible messages; Escape clears it and returns focus to the composer.
- The message box is labelled with its destination, for example "Message to nearby chat" or
  "Message to nopbot Resident". Press Enter or activate Send.
- Slash commands are text commands. Type `/help` for the list, or see the README.
- A new IM does not steal focus. Its chat row includes the unread count, and Ctrl+U jumps to the next
  unread conversation.

## Local map and world map

The local map at the top of the right panel is a small picture of the current region with dots for
you and the other avatars. Its accessible name, the nearby list, and the local-map summary below it
carry the same information as text. The compact map labels only the "You" dot so names do not pile
up; every other person is still listed below with a name, distance, Chat, and Profile button.

The world map window (Ctrl+M) adds a pannable, zoomable regional map, a search field, a region list,
and teleport coordinates. The region list is the complete accessible alternative: move through it
with the arrow keys and read the name, grid coordinates, maturity, and agent count for each region.
Selecting a region updates the teleport target. Double-clicking a point in the compact local map
teleports within the current region; clicks outside the region are refused. The map picture itself
is not required to use any map action.

## Profiles, groups, and picks

Open your own profile from **My profile** in the toolbar, **View → My profile**, or Ctrl+Shift+P.
The profile window has About, First Life, Groups, Picks, and Notes tabs. On your own profile the
About and First Life descriptions are editable; the picture buttons open a file picker and upload a
resized JPEG 2000 image. Privacy checkboxes control hiding your age and allowing search results.
Private notes are editable only by you.

The Groups tab is a selectable list with a detail pane rather than a text dump. Selecting a group
loads its picture, statistics, membership, enrollment, and charter, with actions for group info,
chat, active group, join, leave, and refresh. The Picks tab works the same way: select a pick to load
its snapshot, description, location, and Teleport action; on your own profile you can create, edit,
and delete picks.

Profile and group pictures are images with accessible names. Group lists, pick lists, and their
actions are ordinary focusable list rows and buttons, so they work with the keyboard and a screen
reader. Picture loading failures leave the textual profile available.

## Display names

Preferences → Appearance → **Resident names** chooses legacy names, display names with the legacy
username in parentheses, or display names only. Display-name lookup is asynchronous: the viewer
shows the legacy name immediately and switches when the name cache responds. The preference applies
to friends, nearby people, group members, chat senders that are already in the roster, profile
headers, direct-message titles, and your own name.

## Inventory and Current Outfit

The inventory browser (Ctrl+I) is one tree containing both folders and items, like the official
viewer. Folders load their items when expanded; folders with more than 200 rows add a "Load more
items" row. Each row's accessible name includes its kind, whether it is worn, and any permission
restriction such as `(No Copy)`, `(No Transfer)`, or `(No Modify)`. The filter field searches the
folders and items that have already loaded; expand a folder to load more. The context menu includes
**Copy UUID**, **Copy asset UUID**, and a library item's **Copy to My Inventory** action. Item
properties open an editable form with name, description, IDs, sale information, and permission
checkboxes for you and the next owner; unsupported permission edits are reported rather than shown
as raw masks.

Double-clicking an item opens the window for its kind: the shared image viewer for textures, a
player with in-world and local preview for sounds, a gesture editor, play/stop for animations, the
map with a landmark marker for landmarks, and Properties for other items. Library wearables can be
worn, attached, or rezzed through the same actions; the viewer copies them into My Inventory first
and says so in the status text.

The Current Outfit tab lists every worn item and its kind, with a small kind glyph before the name to
keep the list compact. Select a worn item to take it off, replace it with an item selected in the
Inventory tab, or deactivate a gesture. Saved-outfit folders can be worn or added from the folder's
context menu. Every wear, remove, replace, and attach refreshes the outfit and the worn indicators.

## Nearby people and objects

The right panel lists people currently observed in the region, sorted by the order the scene
reported them, with distance in metres. Filter by name or ignore the filter. Each row has:

- **Chat** to open or select a direct conversation.
- **Profile** to open the resident profile window with About, First Life, Groups, Picks, and Notes.

Nearby objects open in a dedicated **Nearby objects** window (View → Nearby objects) with distance,
name, owner, and interaction filters. Use Details to write object information to the transcript and
select it for the World panel, or use the applicable Touch, Sit, Take, and Pay actions. The main
nearby panel keeps only the nearest objects so busy regions stay responsive.

The **Attachments** window (View → Attachments, or the Attachments button under movement) lists what
nearby avatars are wearing. It filters by just you, just others, a specific avatar from a dropdown of
avatars with attachment information, distance, or name, and each row has a Profile button. The
objects browser no longer duplicates these worn-by filters.

## Dialogs and consent

- Script permission dialogs list each requested permission as a checkbox with its own help text.
  Nothing is granted by default. Choosing "Allow checked permissions" grants only the checked
  permissions. Closing the dialog or choosing Deny sends a denial. Mute stops further prompts.
- Script dialogs, offers, and teleport requests have explicit buttons; closing an offer counts as
  declining. Destructive confirmations focus No by default.
- Simulator alerts are shown as a modal message with a single OK action.

## Low vision

Preferences → Appearance offers:

- Follow the system theme, light, dark, or high contrast.
- Text size from 100% to 200%.
- Transcript timestamps, 24-hour clock, and seconds.
- Automatic scrolling of transcripts.

High contrast uses black surfaces, white text, and stronger borders while keeping the Fluent control
chrome in its dark variant. The high-contrast window class is applied to windows opened after
startup as well as the main window. Screen readers are unaffected by the visual theme.

## Known accessibility limitations

- Password fields are ordinary UIA edit controls; some screen readers may echo typed characters.
  Type carefully if this matters to you.
- Profile pictures, group insignias, and pick snapshots are decoded and displayed; the image
  elements have accessible names such as "Profile picture of", "Group picture of", and "Pick picture
  of". Object images and media textures are not displayed; sound previews and animation playback
  have their own windows, and landmarks open on the map.
- The graphical maps are visual companions. Every map action is available from the region list,
  nearby list, summaries, and coordinate fields, but the map picture itself has no per-dot UIA
  children.
- Typing indicators are announced only when the corresponding preference is enabled.
- Group membership rows that arrive during the initial login sync update the Groups list without
  producing "You are now a member…" transcript notices or announcements. Genuine joins and leaves
  later in the session are still announced.
- When a region does not grant ViewerAsset, pictures are fetched from the public Second Life asset
  CDN by UUID. A texture that is deleted or inaccessible remains a textual "no picture" state.
- Directory search results show the directory's name until a profile is opened; display-name
  metadata is not part of the directory response.
- The viewer cannot narrate another application or the desktop; use one screen reader for the whole
  system.
- If the grid requires multi-factor authentication or new terms, sign-in stops with an explanation
  and the official viewer or website must be used first.

## Verification

The accessibility tree was inspected with Windows UI Automation. The live smoke test
(`tools/gui-live-smoke.ps1`) drives the real window through UIA and verifies the login form, connected
main window, movement pad, People and world window, inventory tree with permission tags and Copy
UUID, item properties, nearby objects, attachments, self profile, world map, preferences, outgoing
and incoming nearby chat, incoming IM, cross-message selection, transcript find and copy, and the
chat-wide sender menu on the live grid. Live checks also exercised wearing a clothing item, taking it
off, replacing a worn hairbase with another inventory item, loading the next inventory page, and
reading the Current Outfit list through UIA.
