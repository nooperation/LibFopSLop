# LibFopSLop Viewer — implementation checklist

Goal: a modern, fully keyboard-operable, screen-reader-first Second Life text client built with
Avalonia on top of LibFopSLop.Client. No LibreMetaverse/OpenMetaverse; all grid communication goes
through LibFopSLop, which may be extended when the GUI needs something it does not expose.

The primary layout is chat in the centre with a large composer, and nearby people permanently on the
right. Friends, groups, world information, and inventory are secondary left-hand panels; inventory,
map, search, uploads, mutes, profiles, and groups open in their own accessible windows.

## Work items

1. [x] **Project and foundations.** Avalonia app project, MVVM primitives, settings storage,
   credential protection, theme and font scaling, high-contrast mode, single-instance UI thread
   event dispatch.
2. [x] **Accessibility infrastructure.** Live-region announcer (UI Automation), optional Windows
   self-voicing speech, accessible names/help text conventions, keyboard shortcut registry,
   accessible focus handling. Verified with the Windows UI Automation control view.
3. [x] **Login and session lifecycle.** Login form, remembered account and DPAPI password,
   staged progress, clear errors, disconnect/logout, reconnect, self identity, region and position.
4. [x] **Main window shell.** Menu, toolbar, status bar, chat-centred layout with a permanent nearby
   people panel on the right, secondary left panels, splitters, shortcut help, about, preferences.
5. [x] **Conversations.** Nearby, direct IM, group, and conference tabs; unread badges; timestamps;
   typing indicators; transcript find and copy; auto-scroll; close and switch conversations.
6. [x] **Chat commands.** /say /shout /whisper /im /reply /tp /home /sit /stand /fly /run /jump
   /pay /profile /addfriend /friends /groups /search /pos /region /who /balance /clear /next
   /close /help, with accessible error feedback.
7. [x] **Friends.** Presence roster, IM, profiles, tracking, friendship offers, termination, rights
   editor, add friend by name search.
8. [x] **Groups.** Roster, activate/leave, group chat, information, members, notices with full text,
   notice sending, invitations, paid-invitation warning.
9. [x] **Profiles.** About, first life, groups, picks, private notes, online state, own-profile
   editing, display-name resolution.
10. [x] **Inventory.** Folder tree from the login skeleton plus fetched children, item filter,
    details, notecard/script read/write, create, rename, trash, purge, wear/add, attach, rez, move,
    copy, and offer to a resident.
11. [x] **Nearby radar.** Permanent nearby people panel with distance, chat, and profile; objects in
    a collapsible section with details, sit, touch, take, and pay; text filter.
12. [x] **Movement and teleport.** Step/turn/jump/run/fly, sit/stand, local teleport, region/SLURL
    teleport, home, teleport offers/lures, script teleport requests.
13. [x] **World information.** Region, parcel, position, SL time, sim diagnostics, economy, and
    script-control status.
14. [x] **Money.** Balance, pay resident or object with confirmation, upload cost confirmation.
15. [x] **Script dialogs and permissions.** Text dialogs, explicit per-permission consent, mute and
    ignore, control grabs, simulator alerts, freeze, URL requests.
16. [x] **Offers and invitations.** Friendship, teleport, group, conference, calling card, inventory.
17. [x] **Map and search.** Region map with lookup and teleport; directory search for people,
    groups, places, events, and classifieds with actions.
18. [x] **Uploads.** Texture, sound, animation, and snapshot upload with format guidance, cost
    confirmation, and result announcement.
19. [x] **Preferences and extras.** Appearance, font scale, high contrast, announcements,
    self-voicing, timestamps, chat logs, typing indicators; mute-list management.
20. [x] **Verification and documentation.** Warning-free build, 33 unit tests, UIA inspection, live
    grid smoke test covering login, inventory, preferences, outgoing/incoming nearby chat, incoming
    IM, and transcript copy; viewer README and accessibility guide.

## Deliberate non-goals

- 3D rendering, image/asset decoding, voice, and media playback.
- MFA and terms acceptance flows.
- Full group role/land administration.
- Converting images or capturing snapshots for upload.
- Replaying chat history that the grid does not provide.
