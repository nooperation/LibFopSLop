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
2. Toolbar: avatar, a clickable region and position button that opens About Land, a clickable L$
   balance that refreshes from the grid, parcel music Play/Stop and volume controls, and window
   actions. Connection status and the Disconnect button are not shown here; File → Disconnect
   (Ctrl+D) still signs out.
3. Left rail: the Chats list, then the People and world menu (Friends, Groups, Inventory, Map,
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
| Page Up / Page Down | Hold to move up or down: jump, crouch, swim vertically, or climb/descend while flying. Ignored while a text field has focus. |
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
- Sender labels are colour-coded by source: residents, scripted objects, viewer/library system
  text, Lindens, and Second Life server messages. Object message bodies also use the object colour;
  other message bodies keep the normal text colour. The line text still states the kind, so colour
  is supplementary rather than required.
- Direct conversations load the newest persisted history page (at most 100 rows) before live
  messages, oldest first. Group-chat invitations open the group's conversation directly when group
  chat is enabled; the invitation's first line and the last 100 session-history rows are shown.
  Ad-hoc conferences keep their invitation dialog and also place the opening line in the
  conference transcript. History rows are rendered muted, and their accessible text starts with
  "Historic message".
- A **Show chat participants** toggle appears in the header bar for group and conference
  conversations. It opens a list of the current session participants, marking moderators and
  text-muted participants. Right-click a participant, or press Shift+F10, for the standard resident
  context menu; group chats add Eject/Ban actions when your group powers allow them. Group chats
  also show a **Group info** button in the header. The Chats list shows the group insignia or the
  direct-message resident's profile picture in its row when available, with a coloured initial
  fallback.
- An optional Preferences setting announces residents entering and leaving the current region. The
  nearby transcript shows "Add player: Name entered the region." or "Remove player: Name left the
  region."; the name is a profile link. Signing in and crossing into a region replay the region's
  current residents; those initial rows are collected silently, and announcements begin only after
  the list has settled, so entering a region no longer reports everyone as newly arrived.
- Click a sender name, or use the transcript context menu (Shift+F10), to open that resident's
  profile or reach View profile, Send IM, Add friend, Teleport to, Offer teleport, Request teleport,
  Report abuse, Block, and Copy name/URL/mention URI. The context menu also has a **People in this
  chat** submenu listing every interactive sender. For an unnamed object, the `(object)` marker is
  part of the clickable sender target and opens the owner's profile.
- Find is hidden until you press Ctrl+F or the toolbar Find button. The find field filters the
  visible messages; Escape clears it and returns focus to the composer.
- The message box is labelled with its destination, for example "Message to nearby chat" or
  "Message to nopbot Resident". Press Enter or activate Send.
- Slash commands are text commands. Type `/help` for the list, or see the README.
- A new IM does not steal focus. Its chat row includes the unread count, and Ctrl+U jumps to the next
  unread conversation.
- Right-click a conversation row, or focus it and press Shift+F10, to **Leave group chat**,
  **Leave conference**, or **Close chat**. Leaving sends the matching session leave and removes the
  tab; Nearby chat has no close action.

## Local map and world map

The local map at the top of the right panel fills the panel width with dots for you and the other
avatars. Drag it to pan around the nearby area; a **Center** button returns it to your avatar and
resumes following you. It has no expander, summary, or legend text; the nearby list carries the same
information accessibly. The local map uses the same dot labels as the world map, showing each nearby
avatar's name when it fits.

The world map window (Ctrl+M) adds a pannable, zoomable regional map, a search field, a region list,
layer filters, and teleport coordinates. Opening the window puts keyboard focus in the region-name
box, so typing can start immediately. Type a region name and press Enter, or activate **Find**,
to centre the map on that region. Maximizing the window enlarges the drawable map surface;
the fixed-height map area is gone. The former **Map details** expander is removed; a compact status
line shows the current load state, and its accessible help text carries the loaded-region, label,
dot, viewport, and marker counts for screen-reader users. The region list is the complete accessible
alternative: move through it with the arrow keys and read the name, grid coordinates, maturity, and
agent count for each region. It lists exactly the regions intersecting the current viewport.
Region names and resident dots are shown only at zoom level 3 or closer; farther out, only your own,
friends', and landmark markers remain, and the status help text explains the limit. The **Layers**
row toggles infohub, land-for-sale, estimated-resident, and general/moderate/adult event icons; the
icons use distinct shapes and glyphs. **Estimated residents** controls the anonymous green estimate
dots for regions that are not connected. Connected regions never use the estimate layer; they show
live named residents from the simulator circuits instead. Land-for-sale listings also shade an area
matching the listing's square metres.
The telehub layer is split into infohubs (Extra2 nonzero) and old telehubs, and the four Ahern
welcome-area infohubs are shown when the live layer omits them. Those four markers sit at the
shared Ahern/Morris/Dore/Bonifacio corner rather than at region centres: Ahern's at its south-west
corner, Morris's at its north-west corner, Dore's at its south-east corner, and Bonifacio's at its
north-east corner. A layer that fails or times out is retried separately, so one slow layer does not
hide the others for ten minutes. A single click on
the map places a red target circle and fills the destination X/Y fields; double-click also
teleports. Region metadata is reused for ten minutes and resident dots for sixty seconds, so
panning and zooming keep known labels and dots while only missing regions refresh. Selecting a
region updates the teleport target. Double-clicking a point in the compact local map teleports
within the current region; clicks outside the region are refused. The mouse wheel zooms in when
scrolled up and out when scrolled down, matching the Windows convention. World-map dots use the
official viewer's colours: green for other residents, yellow for friends, and purple for you. At far
zoom levels a single load is capped to the central 1,024 regions, and anonymous green dots are
requested in batches of 64 for the nearest 256 visible regions only at zoom 3 or closer; the status
text says when a cap is active. The anonymous estimate dots cover regions this account is not
connected to; the current region and every connected neighbouring region are excluded so their
live named dots are never doubled by estimates. The Nearby mini map shares the world-map layer
settings and markers, shows the current region name, and merges anonymous estimate dots for the
surrounding 3×3 regions with the named nearby avatars from every connected region. When the mini
map is zoomed out below 1×, the estimate request widens to the surrounding 5×5 regions so the
larger visible area is not mostly empty. Panning the local map fetches the population around the
new centre, so remote-region estimate dots are available as you inspect another area; the named
nearby rows remain the accessible source for the avatars around you. The compact mini map has
**Zoom nearby map in** and **Zoom nearby map out** buttons with 1/8×, 1/4×, 1/2×, 1×, 2×, 4×, and
8× levels, plus a **Center local map on me** button. The mouse wheel over the local map also steps
those levels. Zoom only scales the drawing over the native map tile so nearby people separate or a
wider area is visible; the zoom level is also included in the Center button's help text and
announced when it changes. The world map's Zoom in button continues past its most detailed tile
level into the same 2×, 4×, and 8× detail magnification, and its Zoom text announces the active
detail level. The map picture itself is not required to
use any map action.

Preferences → World → **Nearby regions to connect** chooses how many neighbouring simulators keep
circuits open, from none through eight. The default is none. Connected regions appear in Nearby and
on both maps with live named dots, and their residents are included in the distance sort. The
setting applies live; lowering it closes the farthest circuits first, and raising it reopens
simulators that were already announced.

## Profiles, groups, and picks

Open your own profile from **My profile** in the toolbar, **View → My profile**, or Ctrl+Shift+P.
The profile window has About, Groups, Picks, First Life, and Notes tabs in that order. The name is
selectable text, the resident UUID is a read-only selectable box, and the online state appears at
the top right in green or red. The About tab keeps the picture on the left; beside it, a **Profile
details** panel lists **Member since** (the date plus a plain-language age and total days),
**Account** (the profile service's customer type), and **Partner** (a link with the standard
resident context menu) as labelled rows, followed by a separate **About** description panel and,
on your own profile, a privacy panel. The Groups list and detail pane have their own second tab.
On your own profile the About and First Life descriptions are editable; the picture buttons open a
file picker and upload a resized JPEG 2000 image. Privacy checkboxes control hiding your age and
allowing search results. Private notes are editable only by you.

The profile action row offers **Find on map**, **Offer teleport**, **Add friend** or **Remove
friend**, **Pay**, **Instant message**, and **Block** for other residents. Find on map is available
for yourself and for friends who share their map location with you; it opens the world map on their
last reported position. Add friend and Offer teleport ask for an optional message before sending.
The Groups section is a selectable list with a detail pane rather than a text dump. Selecting a
group loads its picture, statistics, membership, enrollment, and charter, with actions for group
info, chat, active group, join, leave, and refresh. The Picks tab works the same way: select a pick
to load its snapshot, description, location, and Teleport action; on your own profile you can
create, edit, and delete picks.

Directory search people rows show the resident's profile picture or coloured initial. They have no
dedicated Instant message or Profile buttons: select a row and use the standard resident context
menu (right-click, or Shift+F10) for profile, messaging, teleport, friend, pay, block, and copy
actions. Other search categories keep their action buttons.

Profile and group pictures are images with accessible names. Group lists, pick lists, and their
actions are ordinary focusable list rows and buttons, so they work with the keyboard and a screen
reader. Picture loading failures leave the textual profile available.

## Groups and group information

People and world → Groups shows one row per group with its picture, or its initial when no picture
is available. The active group has an **Active** badge, and a top **None** entry clears the active
group; None is itself marked Active when no group is selected. Double-click a group, or use its
context menu, to open **Group Info**. There are no per-row buttons. Right-click a group, or focus it
and press Shift+F10, for **Activate**, **View Info**, **Copy SLurl**, **Chat**, **Voice call**, and
**Leave**. Copy SLurl puts a `secondlife:///app/group/…/about` URI on the clipboard. Voice calls are
listed for parity with the official client but this viewer has no voice engine yet; choosing it
announces that limitation and leaves group chat available.

People and world → Friends shows one row per friend with a profile picture or initial, the friend's
name and online state, and three inline checkboxes: **Online**, **Map**, and **Modify**. Toggling a
checkbox grants or removes that right immediately; a failed update restores the previous state. Each
row's accessible name and each checkbox's accessible name identify the friend and the right. There
are no per-row Chat or Profile buttons: right-click a friend, or focus a row and press Shift+F10,
for View profile, Send IM, Offer teleport, Pay, Track on map, Copy name/UUID, and Remove friend.
Offer teleport asks for an optional message first. Accepting a friendship offer refreshes the roster
immediately, so an already-open Friends list gains the new resident without reopening the window.
The separate Rights window and the former World tab are gone.

Group Info opens in a taller window with five sections in a higher-contrast card layout and an
accent underline on the selected tab. The bottom action bar (Group chat, Make active group, Join
group, Leave group, and Close) appears only on **General**; the other tabs keep the status, progress,
and error line. **General** loads the group picture, owner, founder, selectable description text,
membership, enrollment, your role title, and your own settings for notices, profile visibility, and
weekly contribution. My group settings is a compact bordered section rather than an expander. The
owner name and the **Founded by** name are inline profile links, not buttons. Membership text never
shows raw power numbers.
Members begin loading automatically. **Members & Roles** shows every member in one condensed,
full-width, three-column table with a **Name**, **Title**, and **Last login / status** heading and
the same columns on every row. Each heading is a button that sorts the table by that column; the
current column shows an up or down arrow, and its accessible help text names the direction. The
table has no page limit and adds a name/title/status filter, Invite member…, Eject, Ban, Export
members…, Reload roster, and Reload roles actions when your powers allow them. Member status and
date text wraps instead of sitting under the scrollbar. Selecting a member fills two side-by-side
panels: **Assigned roles (N)** checkboxes assign or remove that member's roles immediately, and
**Allowed abilities (N)** lists the same roles' abilities as checked, read-only, human-readable
names. Everyone and owner roles are fixed. Abilities come from roles rather than per-member
overrides, so change the role checkboxes to adjust them. Invite accepts a resident name or UUID.
Eject and Ban ask for confirmation. Export writes the loaded member list to CSV. Right-click a
member, or press Shift+F10, for the resident menu: View profile, Send IM, Add friend, Offer
teleport, Pay, group moderation, and Copy name/UUID. **Notices** loads the history automatically
when the tab opens, loads a selected notice's full text, and sends new notices after confirmation. A
notice attachment never opens or accepts itself: Show attachment reveals the item name and type, and
Receive attachment opens the normal inventory offer for an explicit accept or decline. **Land & L$**
loads the group account summary (balance, credits, debits, taxes, fees, non-exempt members, and tax
dates) and shows any parcel in the current region owned by the group. **Experiences** loads the
group's experiences and shows the selected experience's profile.

## About Land

The region and position area in the toolbar is a button. Activating it opens About Land for the
parcel under your avatar. The window has General, Covenant, Objects, Options, Media, Sound, Access,
Experiences, and Environment tabs. General shows the parcel description and details, with the owner
as an inline blue profile link rather than a button or "Owned by" boilerplate. Covenant shows the
estate name and full covenant text. Objects lists the parcel's object owners and counts.
**Options** exposes the official administration set: edit terrain, fly, build and object entry for
everyone or group, run scripts for everyone or group, safe/no-damage, no pushing, show in search,
moderate content, cross-parcel avatar visibility, snapshot UUID, landing-point set/clear/teleport
with its coordinates, and teleport routing. **Media** edits the type, home page, description,
replacement texture UUID, auto-scale, size, and loop setting. **Sound** edits the music URL,
parcel-local gesture and object sounds, avatar-sound audiences, voice enablement and locality, and
MOAP restriction; playback stays in the main toolbar. Access lists allowed and banned residents and
the parcel's access restrictions. Experiences lists the parcel's allowed and blocked experiences and
shows the selected experience's profile. Environment shows the parcel's day cycle, day length,
offset, and track count. The main toolbar's Play, Stop, and volume controls are disabled when the
parcel has no music stream.

Parcel-edit controls are disabled and Save changes is unavailable unless you own the parcel, are an
estate manager or sim owner, or your group membership grants the matching parcel ability (name,
landing point, media, terrain, or options). A warning above the tabs explains the read-only state,
so a screen reader does not present an editable control the simulator would reject.

The L$ balance in the toolbar is a button. Activating it asks the grid for the current balance and
announces the result.

## Disconnecting

File → Disconnect (Ctrl+D) signs out normally and returns to the sign-in form. If the region closes
the connection unexpectedly, a **You have been disconnected** window shows the reason and offers
**Keep chat open** or **Sign in again**. Keeping the chat leaves the transcript and conversation list
readable, with a disconnected banner and a Sign in again button; sending and in-world actions remain
unavailable until you reconnect. Closing the notice also keeps the chat open.

## Display names

Preferences → Appearance → **Resident names** chooses legacy names, display names with the legacy
username in parentheses, or display names only. Display-name lookup is asynchronous: the viewer
shows the legacy name immediately and switches when the name cache responds. The preference applies
to friends, nearby people, group members, chat senders that are already in the roster, profile
headers, direct-message titles, and your own name.

## Inventory and Current Outfit

The inventory browser (Ctrl+I) is one tree containing both folders and items, like the official
viewer. At the root, system folders are listed first in alphabetical order, followed by all other
root folders in alphabetical order. Folder rows report the number of subfolders and the total
number of items in the folder and all loaded descendants, so the My Inventory and Library roots
show real totals. Folders load their items when expanded; folders with more than 200 rows add a
"Load more items" row. Each row's accessible name includes its kind, whether it is worn, and any
permission restriction such as `(No Copy)`, `(No Transfer)`, or `(No Modify)`. The filter field searches the
folders and items that have already loaded; expand a folder to load more. System folders carry
distinct glyphs and colours for their type (Objects, Clothing, Body Parts, Animations, Gestures,
Notecards, Scripts, Sounds, Textures, Landmarks, Calling Cards, Favorites, Current Outfit, My
Outfits, Settings, Materials, and Trash); ordinary folders keep the plain folder glyph. The item
context menu has **Wear**, **Add**, and for objects **Attach To** and **Attach To HUD** submenus
that list every body or HUD point with its number and any item already attached there, plus **Attach
to point…** for the searchable chooser. The folder menu can **Wear outfit** or **Add outfit** and
has the same copy/paste actions as items. **Copy** puts an item or folder on the viewer's internal
inventory clipboard; **Paste** creates a full copy (folders recurse, Library folders use the
Library copy) and **Paste as link** creates an item or folder link in the selected folder. Link rows
show a **Link** badge and a "Link to …" kind, **Find original** selects and expands the base item or
folder and clears an active link-only filter first, and **Find all links** switches the tree to a
link-only filter with a Clear link filter action. The context menu also includes **Copy UUID**, **Copy asset UUID**, and a library item's
**Copy to My Inventory** action. Item
properties open an editable form with name, description, IDs, sale information, and permission
checkboxes for you and the next owner; unsupported permission edits are reported rather than shown
as raw masks. Creator and owner names are resolved and have an Open profile action, and Copy UUID
buttons appear beside every item and asset UUID, including the image, sound, and animation windows. Long
loads show an indeterminate progress bar in the notecard/script editor, item properties, sound,
gesture, animation, and texture windows; the texture viewer opens immediately and fills in when the
picture arrives. Newly created folders, notecards, and scripts are inserted into the tree and their
folder counts immediately, without waiting for a folder reload.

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
map with a landmark marker for landmarks, and Properties for other items. Objects and object links
in My Inventory are the exception: double-clicking a worn object takes it off, and double-clicking
an unworn object wears it. Library objects and non-object items keep the open behaviour. A gesture
sound step has Preview sound and Stop preview buttons; the preview downloads the sound asset, using
the ViewerAsset capability or the public sound CDN, and plays it only on this computer. Nothing is
triggered in world.
Library wearables can be worn, attached, or rezzed
through the same actions; the viewer copies them into My Inventory first and says so in the status
text.

The Current Outfit tab lists every worn item and its kind, with a small kind glyph before the name to
keep the list compact. Each row also says how the item is worn: the attachment point for an
attachment, the clothing layer for a wearable, or that a gesture is active. Attachments parented to
your avatar in the observed scene are included even when AvatarAppearance or the Current Outfit
folder omits them; the viewer correlates each attachment object's parent and AttachItemID, which is
why the Senra fox tail now appears at Tail Tip (44). An attachment whose point has not been reported
says so instead of inventing one. A name filter and a type dropdown
(attachments, clothing, body parts, gestures, or other) narrow the worn list without affecting the
outfit itself; the filter status reports how many of the worn items are showing. Select a worn item
to take it off, replace it with an item selected in the Inventory tab, or deactivate a gesture.
Right-click a worn row, or press Shift+F10, for Take off, Replace with selected inventory item,
Deactivate gesture when applicable, and Find in inventory. The attachment chooser and the Attach To
menus number every point, including Bento points such as Tail Tip (44) and Tongue (52), and label
points that already hold an item.
Saved-outfit folders can be worn or added from the folder's context menu. Every wear, remove,
replace, and attach refreshes the outfit and the worn indicators.

## Nearby people and objects

The right panel lists people observed in the current region and in connected neighbouring regions,
nearest first, with grid-global distance in metres across region borders. Neighbouring rows come
from the child simulator's live coarse location rows, so their positions are whole-metre X/Y and
four-metre Z estimates; names resolve through the normal name and display-name path. Neighbouring
rows append the region name to the distance line and to their accessible name. A status line says
how many nearby regions are connected and names them. Each row's circular avatar shows the resident's
profile picture when one is available and falls back to the coloured initial. Seated residents use
their seat object's world position instead of the parent-relative 0,0 position, so their row and map
dot stay at the seat. The filter shows a live "showing X of Y" status and a Clear filter button while
it is active. Rows have no Chat or Profile
buttons; right-click a row, or focus it and press Shift+F10, for the same resident actions as the
chat transcript:

- Walk to, Follow, View profile, Send IM, Add friend, Teleport to, Offer teleport, and Request
  teleport.
- Report abuse, Block, and Copy name, URL, or mention URI.

**Walk to** is best-effort: the viewer turns and walks in a straight line toward the person's
current position and does not navigate around walls, water, or other geometry. It keeps reading the
target's live position, so moving targets are tracked until you are within 1.5 m; it then stops and
announces that you reached them. **Follow** uses the same tracking but keeps running after you catch
up, resuming when the person moves away again. While following, a **Following name** status with a
**Stop** button appears in the bottom bar and is announced; it is hidden while no follow is active.
Both modes stand you first if you are seated and refuse while flying. If the avatar stops advancing
for a few seconds they cancel and announce that the path is blocked. Starting another walk or
follow, using any movement control, jumping, flying, sitting, or teleporting cancels the active
pursuit. Follow also stops with a "lost track" message when the person leaves the tracked nearby
regions.

The movement pad below the nearby list is intentionally compact: a small persistent movement
status line, then one two-row arrow/turn pad with hold-to-move Up and Down in its right column, then
a single row with Jump, Fly, Run, and a combined Sit/Stand button. Fly and Run are toggles; the
combined button changes label and accessible name with seated state. The status line reports walking,
following, arrival, and blocked paths, and is also announced as an event. While flying, forward and
backward use level flight axes; use Up/Down for altitude.

Nearby objects open in a dedicated **Nearby objects** window (View → Nearby objects). It lists one
compact row per root object with its name, distance, owner link, and a Touch button when touchable.
Filters cover name, distance, owner, clickable, scripted, and sittable. Owner names and object names
come from ObjectPropertiesFamily, requested in small background batches so a busy region remains
usable. Right-click a row, or press Shift+F10, for Properties, Touch, Sit, Take, Pay, the owner
profile, and Copy object/owner UUID. Double-click a row to open its properties. The main nearby panel
keeps only the nearest objects so busy regions stay responsive.

The in-world **Object properties** window is shared by the objects and attachments browsers. It shows
the object name and description, object and local IDs, owner and creator links, group, region,
position, click action, touch and sit text, sale, creation time, and attachment point. Object flags
and the you/everyone/next-owner permission masks use the same checkbox presentation as inventory
item properties instead of a plain text sentence. It provides the applicable Touch, Sit, Take, and
Pay actions plus Copy object, owner, and attachment item UUID actions.

The **Attachments** window (View → Attachments, or the Attachments shortcut under People and world)
lists what nearby avatars are wearing. It resolves each
attachment root through its parent avatar, so it shows your own attachments and other residents'
attachments even when full object updates leave the owner field empty. Each row names the attachment,
its clickable wearer name, the decoded attachment point, and distance. It filters by just you, just
others, a specific avatar, distance, or name. Right-click a row, or press Shift+F10, for Properties,
Touch, Sit, Take, Pay, the wearer profile, and Copy attachment/object/wearer UUID; double-click opens
the shared object properties window. The objects browser no longer duplicates these worn-by filters.

## Dialogs and consent

- Script text dialogs use the official viewer's script-dialog surface: an azure panel with near-black
  text, the owner and object name on the first line, wide reply buttons in a wrapping row, and small
  Block and Ignore buttons at the bottom right. A text-answer request adds the white answer box and a
  Submit button; the script's text is drawn directly on the panel rather than inside an extra frame.
  The message remains a read-only, selectable text surface and has an accessible name and help text.
- Script permission dialogs list each requested permission as a checkbox with its own help text.
  Nothing is granted by default. Choosing "Allow checked permissions" grants only the checked
  permissions. Closing the dialog or choosing Deny sends a denial. Mute stops further prompts.
- Script dialogs, offers, and teleport requests have explicit buttons; closing an offer counts as
  declining. Incoming friendship offers and both teleport offers and teleport requests also offer
  **Block** alongside Accept and Decline. Blocking a friendship offer declines it first; blocking a
  teleport offer declines the lure first. Accepting a teleport request sends the requester a teleport
  offer back. Offer and notification details are selectable text, not a read-only text box that
  looks editable. Destructive confirmations focus No by default.
- Simulator alerts are shown as a modal message with a single OK action.

## Low vision

Preferences → Appearance offers:

- Follow the system theme, light, dark, high contrast, or the editable **Custom** theme.
- Text size from 100% to 200%.
- Transcript timestamps, 24-hour clock, and seconds.
- Automatic scrolling of transcripts.

Preferences → **Chat colors** edits the colors for one theme at a time. Every theme owns a complete
palette: message text, timestamp, context label, history text, sender colors for nearby, whisper,
shout, instant message, group, conference, system, server, notice, presence, error, scripted object,
and Linden chat, plus your-message, system-message, and error-message backgrounds. An **Interface
colors** section edits window, panel, card, text, accent, control, menu, selection, and status
colors. Each color row has a selectable hex value (#RRGGBB or #AARRGGBB), a live swatch, and a
description; invalid values are reported inline and block Save until corrected. **Reset to defaults**
restores the selected theme. The transcript re-renders immediately when the theme is applied, so
switching from a light to a dark palette cannot leave old dark sender colors on a dark background.
The Custom theme chooses light or dark Fluent control chrome from its window background, and the
palette also supplies the button, text box, combo box, list, menu, and tooltip colors.

High contrast uses black surfaces, white text, and stronger borders while keeping the Fluent control
chrome in its dark variant. The high-contrast window class is applied to windows opened after
startup as well as the main window. Screen readers are unaffected by the visual theme.

## Known accessibility limitations

- Group voice calls are listed in the group menu for parity with the official client, but this
  viewer has no voice engine; the action announces that group chat remains available.
- The group Land & L$ section shows the group account and only the group parcel in the region you
  are currently standing in. The grid service used here does not expose a complete cross-region
  parcel list.
- The world map reloads labels, resident dots, and layer icons for the visible viewport, but an
  individual anonymous dot, drawn region name, infohub, land sale, or event icon has no UIA child.
  The layer checkboxes, the marker counts in the status line's help text, the nearby list, and the
  Regions in view list remain the accessible alternatives for people and places. At extremely far
  zoom levels the map caps a single load to the central 1,024 regions and requests dots only for the
  nearest 256 of them; region names and resident dots are hidden beyond zoom level 3. Its help text
  says so.
  Zoom in for the complete visible area.
- Password fields are ordinary UIA edit controls; some screen readers may echo typed characters.
  Type carefully if this matters to you.
- Profile pictures, group insignias, and pick snapshots are decoded and displayed; the image
  elements have accessible names such as "Profile picture of", "Group picture of", and "Pick picture
  of". Object images and media textures are not displayed; sound previews and animation playback
  have their own windows, and landmarks open on the map.
- Enlarged picture windows read uploader metadata embedded in the JPEG2000 comment and show
  "Uploaded by <name> on <date>". The uploader name is a blue profile link with the standard resident
  context menu; the raw asset UUID line is not shown.
- Both maps omit anonymous map-service estimate dots for the current region and every connected
  neighbouring region. Their live named resident dots remain; estimate dots for disconnected
  regions remain and can be hidden with the world map's **Estimated residents** toggle. The mini
  map always shows live named dots for connected regions when they are in its viewport.
  Script dialogs no longer push a red assertive announcement into the status bar, but still appear
  in Nearby chat and as their dialog window.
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

The current release adds UIA checks for the redesigned top toolbar: the region/position button opens
About Land with its nine tabs, the balance is a button that refreshes, and parcel music controls are
present. The movement panel no longer duplicates the Objects and Attachments shortcuts and now
exposes hold-down Up and Down controls beside the planar pad. The full smoke dragged the local
nearby map and confirmed its centre changed, then used the Center control to restore the avatar
centre. The Current Outfit tab exposes the name filter and outfit type
dropdown, and the full smoke typed and cleared a filter value. In earlier runs it found the attached
“Senra Jamie - anthro - fox - tail - red” even though the Current Outfit folder had no link for it,
with the resolved attachment point shown as “attached to spine”. The scripted tail is not attached
on every login now, so the smoke treats that specific row as optional and the live `outfit-links`
probe verifies the attachment-object/AttachItemID correlation. Group Info exposes the founder
link next to the owner link. The world
map now fills a maximized window: the focused `-OnlyMap` check read the drawable surface size from
the compact status line's accessible help text, matched 2 labels to the 2 visible regions at zoom 1
and 110 labels to 110 regions at zoom 3, then reached zoom 8 of 8. At full zoom-out the help text
reported the central 1,024-region load cap, region names and resident dots were hidden, and 4
fallback infohub, 16 land-for-sale, and 8 event icons were shown; hiding infohubs and general events
through their checkboxes changed the counts, and a single map click updated the destination fields
under the red target circle. No map refresh error appeared. The Map details expander is gone.
Group Info's card layout was exercised
through its five tabs; the description is exposed as selectable text, My group settings is a
compact bordered section, members load automatically, and the owner and Founded by names are
inline profile links. Members & Roles showed all 4 members in a condensed list, 9 assigned-role
checkboxes for the selected member, human-readable allowed-ability checkboxes, and
invite/export/reload actions; Group moderation opened the Ban and Eject confirmations and left the
remove action untaken. People and world's friend row exposed three inline rights checkboxes;
toggling one changed its state immediately and a second toggle restored it, and the standard
friend context menu opened with View profile. A live group notice loaded automatically when the
Notices tab opened. Selecting the notice did not open an inventory offer; Show attachment revealed
it, and Receive attachment opened the normal offer, which was accepted. The offer details and the
script dialog text were selectable text rather than read-only text boxes. About Land loaded a live
parcel with 181 characters of description, a 4,588-character covenant, a blue inline owner link,
editable media and sound fields, the full options matrix, landing-point controls, both access
lists, the experience list, and environment settings. The in-world object properties window showed
its flags and permission masks as checkbox grids consistent with inventory item properties.

The live `inventory-links` feature saved a notecard asset, created an item link and a folder link
through AIS, verified both in the destination folder, removed them, and moved the probe folders to
Trash. The live `inventory-attach` feature attached an object at Tail Tip (44) and confirmed the
same attachment state on the owner and the observing account before detaching it. The full smoke's
Library checks now use the Wear and Attach to point… menu wording. The live `active-group` probe
activated a joined group, verified the readback, activated the null group id, verified that the
active group became None, and restored the previous group.

The full GUI smoke passed on 2026-12-04 with the redesigned inventory menus, shared map overlays,
Group Info filter and None entry, permission-gated About Land, and the compact map status line. The
scripted fox tail was not attached on that login, so the tail-row check reports skipped; the live
`outfit-links` probe independently verifies the attachment correlation.

A real scripted object in Sandbox Island sent both a dialog and a text-box request to the running
viewer; the azure panels, black text, wide reply buttons, white answer box, Submit/Ignore layout, and
both reply paths were exercised through UIA. The live `script-dialogs` and `script-permissions`
features also passed their protocol checks. The inventory creation check created a folder, notecard,
and script through the real buttons and prompts: the root moved from 37 folders / 209 items to
38 / 211, the new folder reported its two items, and both editors opened. A profile pick created
through the UI came back with an empty `simName`; the viewer resolved its region through the parcel
and enabled Teleport. Group Info Leave was disabled for a group found through directory search that
the account had not joined. Group Info loaded its members, roles, account summary, and experiences
through the real tabs and buttons. Library Body Parts and Objects were expanded in the inventory
tree; Wear, Attach to point…, and Rez in world all completed from the real context menus. The Library
copy path exposed a missing creator on copied items; rez now falls back to the owner when the
service omits the creator, and the created-object verification skips only that absent field. A
personal landmark was selected through the inventory tree and teleported through the inventory
context menu; the viewer completed the cross-region transition and reported arrival. The same menu
was used with a stale Derpyland Square landmark whose region no longer exists. The grid rejected the
teleport with `no_host`, and instead of showing that code the viewer announced that it could not
find the destination region and that the landmark may no longer exist.

The unexpected-disconnect window was exercised through a debug-only test hook: the notice appeared,
Keep chat open preserved the transcript and reconnect bar, and Sign in again returned to the
sign-in form. A resident profile opened through directory search selected a group the account had
not joined; the profile Leave button was disabled. An oversized 1024×768 PNG was uploaded through
the real file picker. The uploader requires power-of-two dimensions, so images are now scaled to a
256 px maximum and padded to a square power-of-two canvas; the upload completed and the picture was
removed afterwards. Group moderation confirmation dialogs for ban and eject were exercised through
the real buttons after confirming that the selected member exposed changeable role checkboxes. At
Palazzo Park, the parcel music stream started from the toolbar, the volume slider moved, and Stop
reported that playback stopped.
