# FopSLop Viewer — profile, groups, picks, names, and map plan

Goal: a standard viewer profile experience for your own avatar and other residents, useful group
and pick lists instead of text dumps, configurable display names, and a direct local-map teleport.

## Work items

1. [x] **Display-name preference.** Persisted legacy, display-name-plus-username, and display-only
   modes; Preferences control; central formatter that falls back to legacy until lookup finishes.
2. [x] **Resolve and apply display names.** Friends, nearby avatars, group members, profile headers,
   chat senders (when the sender is in the local roster), direct-message titles, and the local self
   name update asynchronously and refresh when the preference changes.
3. [x] **Self-profile access.** Visible **My profile** toolbar button, **View → My profile** menu
   item, and Ctrl+Shift+P.
4. [x] **Standard profile editing.** About, First Life, Notes, privacy toggles, profile-picture and
   first-life-picture upload/remove. Uploads are resized, encoded as JPEG 2000, and confirmed by
   readback; raw JPEG 2000 codestreams are accepted without recompression, and JP2 containers are
   recompressed to the codestream form accepted by the uploader.
5. [x] **Interactive Groups tab.** Selectable group list plus detail pane with group picture, charter,
   member/role/balance summary, membership, enrollment, and actions: open group info, group chat,
   set active, join, leave, and refresh.
6. [x] **Interactive Picks tab.** Selectable pick list plus detail pane with snapshot, description,
   location, and Teleport. Self profiles also have New/Edit/Delete pick actions and a multiline pick
   editor.
7. [x] **Group window pictures.** Group insignia is shown in the group information window, which
   also exposes Join when enrollment permits.
8. [x] **Local-map double-click teleport.** Double-clicking the compact map teleports within the
   current region; clicks outside the region are rejected with a status message, and the gesture is
   documented in the map help text.
9. [x] **Verification.** Name-formatter and image-encoding unit tests (78 total), full build, live
   self-profile editing, profile-picture upload/remove, group pictures, group details/actions, pick
   create/delete/detail, display-name preference switching, local-map teleport, and group-window
   picture through UIA.

## Notes

- Second Life does not grant the ViewerAsset capability in every region. Texture downloads fall back
  to the public Second Life asset CDN by UUID, which restores profile pictures, group insignias, and
  pick snapshots on those regions.
- Display-name lookup is asynchronous. Rows show the legacy name immediately and switch to the
  chosen format when the name cache responds. Chat rows already in history keep the name they were
  rendered with; later sender events use the resolved format.
- Public directory results still show directory names until their profile is opened; the directory
  response does not carry display-name metadata.
