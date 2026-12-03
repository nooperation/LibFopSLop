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
   Objects, My profile, Preferences, Attachments, Mute list).
4. Centre conversation area: the selected conversation name on the chat list row, one large
   transcript, the find box when requested, the typing indicator, and the message box.
5. Right panel: a small local map (a visual companion with no summary text), the Nearby people
   filter, the people list, and the always-expanded movement controls.
6. Status bar: current status, unread summary, polite announcement, and urgent announcement.

The primary elements are deliberately large and central:

- The **transcript** fills the centre and is a single selectable text surface, so a drag or Ctrl+A
  selects across message boundaries.
- The **message box** sits below the transcript and is focused after sign-in.
- **Nearby people** is the primary content on the right. Each person is one row with a name and
  distance; there are no per-row Chat or Profile buttons. Right-click a person, or focus a row and
  press Shift+F10, for View profile, Send IM, Add friend, Teleport to, Offer teleport, Request
  teleport, Report abuse, Block, and Copy name/URL/mention URI. The filter shows a live match count
  and a Clear filter button while it is active. Movement controls stay expanded below the list.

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
| Shift+F10 | Open the focused transcript's, inventory item's, or nearby person's context menu. |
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

The local map at the top of the right panel fills the panel width with dots for you and the other
avatars. It has no expander, summary, or legend text; the nearby list carries the same information
accessibly. The local map uses the same dot labels as the world map, showing each nearby avatar's
name when it fits.

The world map window (Ctrl+M) adds a pannable, zoomable regional map, a search field, a region list,
and teleport coordinates. The region list is the complete accessible alternative: move through it
with the arrow keys and read the name, grid coordinates, maturity, and agent count for each region.
Selecting a region updates the teleport target. Double-clicking a point in the compact local map
teleports within the current region; clicks outside the region are refused. The mouse wheel zooms in
when scrolled up and out when scrolled down, matching the Windows convention. World-map dots use the
official viewer's colours: green for other residents, yellow for friends, and purple for you. The map
picture itself is not required to use any map action.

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
as raw masks. Creator and owner names are resolved and have an Open profile action, and Copy UUID
buttons appear beside every item and asset UUID, including the image, sound, and animation windows. Long
loads show an indeterminate progress bar in the notecard/script editor, item properties, sound,
gesture, animation, and texture windows; the texture viewer opens immediately and fills in when the
picture arrives.

The viewer keeps a per-account inventory cache for both My Inventory and the Library. After login it
compares every folder's version with the cached category version from `llinventorymodel` and fetches
only folders whose version changed, so later logins rebuild the full tree from cache. Cached item
metadata also resolves link targets, which is why Current Outfit and inventory links show real names
and types instead of `Item (unknown)`.

Account-specific files live under `LibFopSLop/viewer/<firstname.lastname>/`: inventory caches are in
`cache`, and chat logs are in `logs` unless the user chooses another folder. The settings file stays
at `LibFopSLop/viewer/settings.json`. Existing settings in the older `LibFopSLop/Viewer` folder are
read once for migration.

Double-clicking an item opens the window for its kind: the shared image viewer for textures, a
player with in-world and local preview for sounds, a gesture editor, play/stop for animations, the
map with a landmark marker for landmarks, and Properties for other items. A gesture sound step has
Preview sound and Stop preview buttons; the preview downloads the sound asset, using the ViewerAsset
capability or the public sound CDN, and plays it only on this computer. Nothing is triggered in world.
Library wearables can be worn, attached, or rezzed
through the same actions; the viewer copies them into My Inventory first and says so in the status
text.

The Current Outfit tab lists every worn item and its kind, with a small kind glyph before the name to
keep the list compact. Each row also says how the item is worn: the attachment point for an
attachment, the clothing layer for a wearable, or that a gesture is active. An attachment whose
point has not been reported says so instead of inventing one. Select a worn item to take it off,
replace it with an item selected in the Inventory tab, or deactivate a gesture. Saved-outfit folders
can be worn or added from the folder's context menu. Every wear, remove, replace, and attach
refreshes the outfit and the worn indicators.

## Nearby people and objects

The right panel lists people currently observed in the region, sorted by the order the scene
reported them, with distance in metres. The filter shows a live "showing X of Y" status and a Clear
filter button while it is active. Rows have no Chat or Profile buttons; right-click a row, or focus
it and press Shift+F10, for the same resident actions as the chat transcript:

- View profile, Send IM, Add friend, Teleport to, Offer teleport, and Request teleport.
- Report abuse, Block, and Copy name, URL, or mention URI.

Nearby objects open in a dedicated **Nearby objects** window (View → Nearby objects). It lists one
compact row per root object with its name, distance, owner link, and a Touch button when touchable.
Filters cover name, distance, owner, clickable, scripted, and sittable. Owner names and object names
come from ObjectPropertiesFamily, requested in small background batches so a busy region remains
usable. Right-click a row, or press Shift+F10, for Properties, Touch, Sit, Take, Pay, the owner
profile, and Copy object/owner UUID. Double-click a row to open its properties. The main nearby panel
keeps only the nearest objects so busy regions stay responsive.

The in-world **Object properties** window is shared by the objects and attachments browsers. It shows
the object name and description, object and local IDs, owner and creator links, group, region,
position, flags, click action, touch and sit text, sale, creation time, permissions, and attachment
point. It provides the applicable Touch, Sit, Take, and Pay actions plus Copy object, owner, and
attachment item UUID actions.

The **Attachments** window (View → Attachments, the Attachments shortcut under People and world, or
the Attachments button under movement) lists what nearby avatars are wearing. It resolves each
attachment root through its parent avatar, so it shows your own attachments and other residents'
attachments even when full object updates leave the owner field empty. Each row names the attachment,
its clickable wearer name, the decoded attachment point, and distance. It filters by just you, just
others, a specific avatar, distance, or name. Right-click a row, or press Shift+F10, for Properties,
Touch, Sit, Take, Pay, the wearer profile, and Copy attachment/object/wearer UUID; double-click opens
the shared object properties window. The objects browser no longer duplicates these worn-by filters.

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
  nearby list, and coordinate fields, but the map picture itself has no per-dot UIA children.
- Typing indicators are announced only when the corresponding preference is enabled.
- Group membership rows that arrive during the initial login sync update the Groups list without
  producing "You are now a member…" transcript notices or announcements. Genuine joins and leaves
  later in the session are still announced.
- When a region does not grant ViewerAsset, pictures and gesture sound previews are fetched from the
  public Second Life asset CDN by UUID. A texture that is deleted or inaccessible remains a textual
  "no picture" state.
- Directory search results show the directory's name until a profile is opened; display-name
  metadata is not part of the directory response.
- The viewer cannot narrate another application or the desktop; use one screen reader for the whole
  system.
- If the grid requires multi-factor authentication or new terms, sign-in stops with an explanation
  and the official viewer or website must be used first.

## Verification

The accessibility tree was inspected with Windows UI Automation. The live smoke test
(`tools/gui-live-smoke.ps1`) drives the real window through UIA and verifies the login form, connected
main window, movement pad, nearby list with its context menu and clearable filter, People and world
window, Attachments left-rail shortcut, inventory tree with permission tags and Copy UUID, item
properties with creator/owner profile actions, nearby objects with the owner filter and shared object
properties window, attachment rows for self and peers with the shared attachment-properties menu,
self profile, world map zoom and resident dot colours, preferences,
outgoing and incoming nearby chat, incoming IM, cross-message selection, transcript find and copy,
the chat-wide sender menu, and the login-time inventory cache on the live grid. Live checks also
exercised wearing a clothing item, taking it off, replacing a worn hairbase with another inventory
item, loading the next inventory page, and reading the Current Outfit list through UIA. The Current
Outfit rows resolved attachment, layer, and gesture details with no `Item (unknown)` entries. The
login cache check also confirmed personal and Library folder maps under the account directory, and a
live gesture check downloaded a shared sound asset through the public sound CDN. A repeat login
reported 704 cached folders checked with zero contents fetched, and clicking Preview sound on the
BadCoder "Beep" gesture ended with "Local sound preview finished."
