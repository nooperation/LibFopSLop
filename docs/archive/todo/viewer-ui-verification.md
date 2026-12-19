# Viewer UI verification log (archived)

> Archived 2026-12-16 from `docs/viewer-todos.md`: completed GUI and live verification records.

## Audio: engine, trigger and attached sounds (official-source scan round 10, done 2026-12-18)

- [x] **AU1. In-world audio engine.** `LibFopSLop.Avalonia/Audio`:
  - `WorldAudioEngine` ranks sources by `gain / max(1, dist^2)`; UI sounds have forced priority 1. The top 30
    (`LL_MAX_AUDIO_CHANNELS`) are audible; the rest advance silently, so loops keep their phase.
  - Sounds use OpenAL's default inverse-distance-clamped model (reference 1), rolloff `AudioLevelRolloff` 1 or
    under-water 5, OpenAL 1.1 Doppler (`AudioLevelDoppler` 1), a constant-power stereo pan from the camera's at/up
    axes, and no spatialisation for stereo buffers.
  - Category gains: SFX/UI/ambient 0.5, master 1, each with a mute flag, plus `MuteWhenMinimized`.
  - `AudioMixer` mixes 44.1 kHz stereo float on the device thread: a fixed voice list, linear resampling for
    pitch, and a per-buffer gain ramp, so 10 Hz position updates do not click.
  - `AudioClip` stores 16-bit PCM decoded with NAudio.Vorbis on the thread pool. The LRU cache holds 64 MB;
    failed sounds are not retried for 60 s; one-shots still waiting after 10 s are dropped.
  - The device (`WaveOutEvent`, 100 ms) opens on the first sound; `LIBFOPSLOP_NO_AUDIO=1` keeps the engine
    silent. The engine updates from the 100 ms world tick (`MainViewModel.Audio.cs`) with the camera listener
    (`MediaSoundsEarLocation` 0, or 1 for the avatar).
  - Tests: `WorldAudioEngineTests` (6).
  - Mixer bug found live: NAudio passes the device `byte[]` reinterpreted as `float[]`, so `Array.Clear` cleared
    a quarter of each buffer and stale samples kept replaying (peak stuck at 0.094 with no voices). A span clear
    fixed it (peak 0 once the sound ends).
  - Not done here: muting during the teleport screen and the seat root's listener velocity (moved to AU8).
- [x] **AU2. Trigger sounds.** `SoundTriggeredEvent` plays at region handle + local position, with neighbour
  regions shifted like their prims. The library applies parcel hearing, mutes and maturity; the viewer adds
  `EnableGestureSounds` and `EnableCollisionSounds` (the 28 collision-matrix ids in `SoundIds`).
  - `SlSessionService` had never subscribed any sound event. Five more handled events were unsubscribed too:
    environment push, experience permission, outfit initialization, parcel collision (ban lines) and parcel
    overlay updates. All are subscribed now, and `EventSubscriptionCoverageTests` fails when a handled event
    type is not.
  - Live Ahern (`agent-temp/au1/live.ps1`, new `gui-peer-sound` and `audio` action): a diagnostics UI play opened
    the device, decoded the 99,726-byte typing sound and peaked at 0.098. The peer's three `UISndTyping` triggers
    arrived as sources 3.6 m away, each with a channel, and played.

- [x] **AU3. Attached and looping sounds.** `MainViewModel.AttachedSounds.cs` follows
  `LLViewerObject::setAttachedSound` (`llviewerobject.cpp:6592-6669`), driven by `AttachedSoundEvent` and by the sound
  block of object updates.
  - Repeated identical blocks and message echoes are skipped by comparing against the last applied state.
  - A null sound ends a loop; the stop flag stops a one-shot; a loop already playing the same id is left alone.
  - Without the queue flag the current sound restarts; with it the next sound is queued and switches when the
    current one ends or wraps.
  - Sync slaves wait, silent, until the global sync master (the highest-priority unmuted one) loops, then start
    at the master's offset (`llaudioengine.cpp:416-470`).
  - Gain changes and preloads are handled.
  - Each tick sets positions (attachments sound from the wearer, `LLAudioSourceVO::getPosGlobal`), the cutoff
    radius, and parcel hearing on the resolved position (except on the linkset the agent sits on; `updateMute`).
  - The library now has a non-allocating `Parcels.CanHearSound` (it used to clone the 4 KB overlay per call),
    and its own trigger check uses it.
  - An object that can't be placed stays silent instead of playing at the listener.
  - Tests: sync and queue in `WorldAudioEngineTests` (8 total).
  - Live Dore (`agent-temp/au1/attached.ps1`, `loops.ps1`): 7 looping emitters 17-31 m away are muted with
    reason "parcel". They sit in a sound-local parcel we can't enter (the simulator redirects to its landing
    point), which matches official `canHearSound`. With the diagnostics-only `ignoreParcel` all 8 sources took
    channels and the peak rose from 0.0048 to about 0.013; restoring the rule returned to 1 of 8 audible.

- [x] **AU4. Footsteps.** `MainViewModel.AvatarSounds.cs` ports `LLVOAvatar::updateFootstepSounds`
  (`llvoavatar.cpp:4402-4483`).
  - The pose worker checks each freshly posed avatar while walk, run or land is signalled. A foot (`mFootLeft`/
    `mFootRight`) whose height over `resolveHeightGlobal`'s ground (a 0.5 m segment either side; the land, or the
    simulator foot plane plus 0.05 m) drops to 0.05 m or less queues a step at that foot; the right foot wins a tie.
  - The UI thread plays queued steps (at most 64) as ambient one-shots at gain 0.1, after parcel hearing and the
    avatar's object-sound mute.
  - The step is always `sStepSoundOnLand`: official `resolveStepHeightGlobal` never sets its object out-parameter,
    so `mStepOnLand` stays true and the per-material table is dead code (`llworld.cpp:532-590`).
  - New: a `ResolveGround` overload for the segment length, `Chat.IsSoundMuted` in the library
    (`isMuted(id, flagObjectSounds)`), and `WorldTerrainCoordinates.TrySceneToRegion` for parcel checks on scene
    positions. Tests: `FootstepGroundUsesTheHalfMetreSegment` and `WorldTerrainCoordinatesTests`.
  - Live Ahern (`agent-temp/au1/steps.ps1`, held W): 3 steps in about 1.5 s of walking, peaks 0.0025-0.0031; none
    while standing.
- [x] **AU5. Typing sound.** Every AvatarAnimation update is checked before it is applied. An avatar whose
  signalled set gains `ANIM_AGENT_TYPE` plays `UISndTyping` at its rendered position (SFX, gain 1), after parcel
  hearing and mutes (`llvoavatar.cpp:6297-6318`).
  - Gap fixed on the way: the World tab chat bar never sent typing. It now follows `onChatBoxKeystroke`
    (`llfloaterimnearbychat.cpp:536-549`): text whose first non-blank character is '/' stops typing; there is a
    5 s timeout (`TYPING_TIMEOUT_SECS`); closing the bar stops typing; moving to another composer ends the
    previous indicator.
  - Avatars are not in the library's object table, so sound positions for avatars come from the render scene.
    Attachment sounds look up the wearer there too; before this they would have stayed silent.
  - Live Ahern: our own typing in the world bar played once (peak 0.025). A peer's `SendTypingAsync`
    (`gui-peer-sound`, now with two typing rounds) played twice (`typingSounds` 1→2, peak 0.064).
  - Still to observe live: an attachment's looping sound, since no worn emitter was found in Ahern or Dore.

- [x] **AU6. UI sounds.** `MainViewModel.UiSounds.cs` plays the `make_ui_sound` events this viewer has, as forced
  UI one-shots through the engine (`ui_audio_callback`, `llappviewer.cpp:497-504`).
  - Preload: the `init_audio` UI sound set (`llvieweraudio.cpp:360-398`) is preloaded once per session unless
    MuteAudio is set.
  - Sounds:
    - teleport out, on TeleportStart and on local teleports (`llagent.cpp:4084`, `llviewermessage.cpp:2661`);
    - balance moves of more than 50 from a known non-zero balance (`llstatusbar.cpp:414-419`);
    - health drops of more than 10, female or male by the avatar's sex (`:458-472`); `SimHealthEvent` is now
      subscribed;
    - modal simulator alerts (`lltoastalertpanel.cpp:406`);
    - new incoming direct or group conversations, with `PlaySoundNewConversation` (default on), not while Do Not
      Disturb is on (`llimview.cpp:3385-3392`);
    - starting a direct or group IM (`llavataractions.cpp:214`, `llgroupactions.cpp`);
    - the region restart warning, which now plays through the engine. The window's own download-and-play path
      was removed.
  - Not applicable: the snapshot sound (this viewer has no snapshot feature), the chat-mention and per-type IM
    sounds (their settings default off), and UISndBadKeystroke (upstream never passes `fail_sound`).
  - Gap fixed on the way: `LLAgent::canFly` (`llagent.cpp:865-882`). Starting to fly now needs a non-block-fly
    region and a parcel that allows flight, unless the agent or a group with GP_LAND_ALLOW_FLY owns it. Upstream
    refuses silently; the status line says why. Library: `Parcels.CanFly`.
  - Real bug the gate exposed: event-queue `ParcelFlags` (and every other LLSD U32) arrive as 4-byte big-endian
    binary, which `SimMessages.LlsdEvents.UInt` ignored, so every live parcel read flags 0 (no fly, never
    sound-local, no create, no scripts). Fixed, with test `ParcelPropertiesLlsdReadsBinaryU32Fields`; see
    protocol-notes, Parcels.
  - Live Ahern:
    - a peer IM opened a new conversation and played UISndNewIncomingIMSession;
    - a teleport to Dore played UISndTeleportOut;
    - `regionRestart` played UISndRestart (peak 0.31);
    - the welcome area now reads sound-local (matching its overlay), and Home flies.
  - Not observed live: the balance, health, alert and start-IM sounds.

- [x] **AU7. Wind noise.** `Audio/WindNoise.cs` ports `LLWindGen<F32>` (llaudio/llwindgen.h): white noise
  through the PKE pinking filter and a 50 Hz-bandwidth resonant low-pass, synthesized every second frame and
  interpolated, with 0.1% per-sample glides of gain, centre frequency and pan. The noise source is xorshift32
  `ll_frand` - 0.5.
  - The mixer adds it after the voices at the listener gain. A faded-out generator returns at once, so idle cost
    is zero.
  - `MainViewModel.Wind.cs` is `audio_update_wind` (`llvieweraudio.cpp:557-626`): (region wind at the agent ×
    AudioLevelWind − agent velocity) rotated into the agent frame. The max gain fades over 2 s toward master ×
    ambient while flying and to 0 otherwise.
  - Targets refresh every 0.1 s (`LL_WIND_UPDATE_INTERVAL`) through `LLAudioEngine_OpenAL::updateWind`'s axis swap
    and the `mapWindVecTo{Gain,Pitch,Pan}` mapping (`llaudioengine.cpp:811-872`): centre = 80 × pitch^(2.5 ×
    (gain + 1)).
  - The OpenAL backend ignores the underwater centre frequency (only FMOD's uses it), so this port does too.
  - Tests: `WindNoiseTests` (mapping, silence, glide/pan/bounds).
  - Live Ahern (`agent-temp/au1/wind.ps1`):
    - standing: gain 0;
    - Home: max gain 0.25 at 1 s and 0.5 at 3 s;
    - flying forward: gain 0.42 at 501 Hz, centred pan, peak 0.097;
    - landing: max gain 0.25 at 1 s and 0 at 4 s.
  - Test gotcha: the `key` action sends only key-down unless `down` is given, so a second Home needs an explicit
    key-up first.

- [x] **AU8. Sound preferences.**
  - Preferences has a new Sound tab (`panel_preferences_sound.xml`): master, buttons (UI), ambient, sound effects,
    streaming music and media levels, each with a mute; plus mute when minimized, gesture sounds, collision
    sounds, the new-conversation sound and hear-sounds-from (camera or avatar). Changes apply on Save.
  - The status bar has a master volume slider and Mute toggle, applied at once. The parcel music slider is now
    `AudioLevelMusic`.
  - Parcel music plays at mute × master × music (0 when music is muted), following `audio_update_volume`'s
    internet stream gain (`llvieweraudio.cpp:466-479`). The stream drops to 0 while the progress screen is up,
    standing in for the forced teleport fade.
  - Everything is muted while the world-settling cover (this viewer's teleport/login progress screen) is up
    (`setMuted(mute || progress_view_visible)`, :439-440).
  - While seated, the listener velocity is the seat root's (`get_listener_velocity`, :513-524).
  - `audio` diagnostics take `master`/`mute`/`music` (the status bar properties) and report `levels`.
  - Live Ahern (`agent-temp/au1/levels.ps1`):
    - during login settling: mixer master 0, music 0; settled: 1 and 0.3;
    - master 40 gives mixer 0.4; music 80 gives a stream gain of 0.32;
    - mute all makes mixer 0 and drops a diagnostics play (peak 0);
    - unmuting restores.
  - Media volume is stored but this viewer has no media audio yet.

## Replace links (official-source scan round 11, done 2026-12-18)

- [x] **LR1. Replace links.** Official `llfloaterlinkreplace.cpp:132-391` and `LinkReplaceBatchSize` 25 /
  `LinkReplaceBatchPauseTime` 1 s (`settings.xml`).
  - `Services/InventoryLinkReplacer.cs`:
    - Finds links to the source item in the inventory cache. `ScanAsync` first loads every login-skeleton folder
      whose cached copy is missing or stale, standing in for the official full inventory fetch.
    - For each link: creates the new link in the same folder, then removes the old one. Runs 25 links, then
      pauses 1 s.
    - Skips Current Outfit links (`processBatch`).
    - Inside My Outfits it fixes the new link's description as `linkCreatedCallback` does: same-type clothing
      keeps the old ordering description; body part, object and gesture links get an empty one.
    - `NeedsConfirmation` is ConfirmReplaceLink: body parts swapped for a different wearable type ask first.
  - Inventory context menu "Replace links…" opens `Views/LinkReplaceWindow`. It shows the source item and the
    link count, takes the replacement from "Use selected" (instead of drag-and-drop targets), and offers "Scan
    whole inventory" and progress. The inventory view model reloads the open folders afterwards.
  - Tests: `InventoryLinkReplacerTests` (4) cover the confirmation, the description rules and folder ancestry.
  - Diagnostics action `linkReplace` (`source`/`target`/`scan`, or `probe:true`).
  - Live Ahern: the probe built a temp folder with two notecards and links in two folders, replaced them and read
    both folders back from AIS. Result: 2 found, 2 replaced, 0 links left to the old item, 2 to the new one. Then
    it moved the folder to Trash.
    - 4.1 s for two links: the library's link create/remove verify each step with folder reads.
  - Divergences:
    - The official updates clothing ordering through `LLAppearanceMgr::updateClothingOrderingInfo` after the
      remove; ours copies the old description directly.
    - Folders created after login are not in the skeleton, so the scan and the outfit check miss them.

## Emoji picker (official-source scan round 11, done 2026-12-18)

- [x] **EP1. Emoji picker.** Official `llfloateremojipicker.cpp` and `llui/llemojidictionary.cpp`.
  - `Services/Assets/emoji.tsv` (38 KB, embedded) holds 1,403 emoji in 10 categories and 9 groups. It is generated
    by `agent-temp/ep1/gen.py` from the official `emoji_characters.xml`, `emoji_categories.xml` and
    `emoji_groups.xml`, with the same rules as the official loader:
    - single code points only (`loadIcon`), first category, "components" skipped;
    - unknown categories go to "others"; group category names are translated.
  - `Services/EmojiDictionary.cs`:
    - loads the file once, lazily;
    - exact port of `searchInShortCode`: the first letter is anchored on its first occurrence, and `-`/`_`/`+` are
      skipped in the shortcode;
    - lookups by shortcode and by code point.
  - `Services/EmojiUsageState.cs` ports `onEmojiUsed`/`loadState`/`saveState`: 20 recent and 20 frequent entries,
    in the official comma format, with counts rebased on load. It is stored per account in
    `emoji_floater_state.txt`.
  - `Views/EmojiPickerWindow`, opened from a 😊 button on the conversation composer and on the nearby-chat bar:
    - recently used row;
    - tabs: All (🔍), Frequently used (⏲) when there is history, then the groups, with categories in name order
      (the official `std::map`); tabs without matches are hidden;
    - shortcode search (':' + text, as `mFilterPattern`); Enter picks the first match;
    - hover preview with the shortcode; 🛑 when nothing matches;
    - a pick inserts at the caret (replacing a selection) and closes unless Shift is held (`onEmojiMouseUp`).
    - Rows are fixed 9-wide in a virtualized ListBox, so only visible rows are built.
  - Chat expansion (`EmojiShortcodes.Replace`) is now a single allocation-free pass when nothing expands:
    - `:name:` resolves through the small table, then the full dictionary;
    - emoticons match longest first.
    - This fixes `:p` firing inside `:penguin:`.
  - Tests: `EmojiDictionaryTests` (12 cases), and the existing `EmojiShortcodeTests` still pass.
  - Fixture (`emojiPicker` diagnostics, screen captures):
    - "penguin": 1 match, 2 tabs, inserted 🐧 into the nearby-chat composer with keepOpen;
    - "zzzq": 0 matches, 🛑;
    - "face": 95 matches, 4 tabs;
    - a second pick (Shift off) closed the picker and returned focus.
    - Opening takes about 250 ms the first time (dictionary load and glyph scan included).
  - Divergences:
    - The official ships its own emoji font; this viewer draws with the system font, so the picker hides emoji the
      platform colour font has no glyph for (1,291 of 1,403 show on Windows 10). Shortcodes still expand to them.
    - Each emoji is listed once, under its first matching shortcode (the official lists one cell per matching
      shortcode).
    - No inline `:sh…` autocomplete popup (`llpanelemojicomplete.cpp`): see EP2 in `docs/viewer-todos.md`.

## Bulk content permissions (official-source scan round 11, done 2026-12-18)

- [x] **BP1. Bulk permissions.** Official `llfloaterbulkpermission.cpp:103-425`, `floater_bulk_perms.xml`,
  `LLFloaterPerms::get*Perms` (`llfloaterperms.cpp:55-84`) and the BulkChange* defaults in `settings.xml`.
  - Library: `ObjectsClient.UpdateInventoryPermissionsAsync(objectId, assetTypes, nextOwner, everyone, group)`.
    - It reads the task inventory once and sends one `UpdateTaskInventory` per item that needs a change.
    - It applies the simulator's permission fixes (`ApplyInventoryPermissionFixes`), and settings items keep
      next-owner copy.
    - One readback loop confirms all items, instead of the single-item path's two reads per item.
    - Result: `ObjectInventoryPermissionResult(Matched, Sent, Confirmed, Unchanged, Skipped)`.
    - Test: `BulkTaskInventoryPermissionsSendOncePerItemAndConfirmWithOneReadback`.
  - Viewer:
    - `MainViewModel.ApplyBulkPermissionsAsync` walks every modifiable part of the selected linksets, one object at
      a time, as `doApply`/`nextObject` do.
    - The BulkChange* settings persist with the official defaults: all 11 types, next owner Transfer only.
    - "Permissions…" on the Object Edit window's Content tab opens `Views/BulkPermissionsWindow`, matching
      `LLPanelContents::onClickPermissions`. It has the 11 type checkboxes with All/Clear, group Share, everyone
      Copy, next owner Modify/Copy/Transfer, a progress list and OK/Apply/Cancel. Clearing Copy forces Transfer on
      and disables it (`onCommitCopy`, fair use).
  - Diagnostics:
    - `bulkPermissions` action (`object`, or `probe:true`).
    - `/objectinventory` now reports each item's masks.
  - Live Ahern, `bulkPermissions probe:true`: copied the Library "Firework Launcher" (its next owner may modify),
    wore it on HUD top-left, and created a notecard inside.
    - Restrict pass: 17 of 17 items across 8 parts sent and confirmed; the notecard's next-owner mask went
      581632 → 532480 (Move | Transfer).
    - Restore pass: 17 of 17 confirmed; mask back to 581632.
    - The probe then detached the object (worn part count back to 16) and trashed the copy.
  - Divergences:
    - Items the agent cannot change (not owned, group-owned or no modify) are skipped and counted, not sent. The
      official sends to every matching item and lets the simulator refuse.
    - Each object's result is confirmed by readback, where the official fires and forgets.

## Inventory multi-selection, first pass (IN2, done 2026-12-18)

- **Official.**
  - `LLFolderView` selects several rows with Ctrl/Shift, and actions act on `getSelectionList`.
  - The change-thumbnail floater takes an array key: up to 50 items, "multiple thumbnails" when they differ, one upload
    bound to the first and set on the rest (`llfloaterchangeitemthumbnail.cpp:162-214, 438-476, 1008-1040`).
- **Ours.**
  - The inventory TreeView runs in Multiple mode, bound to `InventoryViewModel.SelectedNodes`.
  - `SelectionTargets()` resolves to the whole set when the focused row belongs to it, otherwise to the focused row
    (`ResolveTargets`).
  - Favourites, Move to Trash (one confirmation for N items, then the touched folders reload) and Change thumbnail act
    on the set.
  - Right-click inside a set keeps the selection and shows a set menu with "N items selected" and those actions.
  - `ItemThumbnailViewModel` takes a target list. It shows "N items" with a five-name tooltip and the
    differing-thumbnails note. Copy is only offered when they share one thumbnail, and Remove when any has one.
  - Uploads bind the first target and PATCH the rest; texture, paste and remove PATCH all.
- **Live, Ahern** (three probe notecards, purged afterwards):
  - The set selection showed three highlighted rows (`agent-temp/dp1/in2-selection.png`).
  - Add to Favorites on the set: readback true on all three, with stars. Remove: all false.
  - One 128² PNG upload gave all three thumbnail df27dc3b….
- **Remaining:** see IN3 below. Diagnostics: `inventoryMulti`.

### IN3: wear, add, take off and clipboard on sets (done 2026-12-18)

- **Wear/Add** (`wear_multiple`) on a set:
  - Clothing and body parts go in one COF rewrite, via the new `AppearanceClient.AddItemsAsync`
    (`OutfitComposition.AddItems`). With replace, each added (type, layer) drops what is worn of that kind, every set
    member of that kind is kept, and body parts resolve last-wins.
  - Objects attach in turn, and only the first replaces when wearing. Gestures activate. Library rows keep their
    copy-then-wear path.
- **Take off** on a set: one COF rewrite (`AppearanceClient.RemoveItemsAsync` / `OutfitComposition.RemoveItems`) plus
  one detach message for the attachment objects. Body parts are excluded, matching `LLWearableBridge::canRemoveFromAvatar`
  (`llinventorybridge.cpp:7830`).
- **Copy/paste:** the inventory clipboard holds a list, and paste walks it in order. Paste-as-link needs every entry to
  be personal; the folder-into-itself check covers every entry.
- **Live, Ahern (badcoder):**
  - Two unworn clothing items: Add gave worn 17→19 with both present and "Added 2 items". Take off gave 19→17 with both
    gone.
  - Two probe notecards: copy gave "Inventory clipboard: 2 items". Paste made two copies. Originals and copies were
    purged (`purgeNamedProbes` found 2).
- **Remaining:** IN4 below.

### IN4: drag-and-drop, Cut, folder Trash and Purge (done 2026-12-18)

- **Drag.**
  - Left-press past a 4 px threshold starts `DragDrop.DoDragDropAsync` with an in-process format.
  - A plain press inside a multi-selection keeps the set for the drag; release without a drag narrows to the row
    (`LLFolderView::handleMouseUp`).
  - The drop target is the folder row, or the parent of an item row, highlighted with `ViewerSelectionBackground`.
- **Accept rule** (`InventoryViewModel.DropEffect`, a subset of `LLFolderBridge::dragItemIntoFolder`/`dragCategoryIntoFolder`):
  - Destinations: personal only, never the COF (46).
  - Library rows copy; personal rows move.
  - A folder never moves into itself or below itself. Root and protected folders never move.
  - Protected types follow `llfoldertype.cpp:88-128`: only -1, 47 and 53-55 are movable.
- **Moves:**
  - Items use verified `MoveItemAsync`; links use one batched MoveInventoryItem; folders use `MoveFolderAsync`.
  - The folder row is rebuilt under the destination (`MoveFolderNode`), because subfolders come from the skeleton and
    fetched children, not item reloads.
- **Cut** (`LLFolderView::cut`, Ctrl+X): paste becomes a move through the same accept rule and empties the clipboard.
- **Move to Trash** now takes unprotected folders (`changeCategoryParent` to Trash).
- **Purge** deletes rows already in Trash. Items use `DeleteTrashedItemAsync`. Folders use the new
  `InventoryClient.DeleteTrashedFolderAsync`: AIS `DELETE category/{id}` (`AISAPI::RemoveCategory`), after an
  ancestor-is-Trash check, with readback that the parent no longer lists the folder.
- **Stale-listing fix:** every mutating path now reloads with `ReloadFolderAsync`, which clears the node version so the
  version-keyed cache cannot serve the pre-change listing. Before this, moved probes still showed in Notecards.
- **Live, Ahern (badcoder):**
  - A real-mouse drag (SetCursorPos/mouse_event) of a two-probe selection onto a drop-probe folder: both parents read
    back as the folder, the folder held 2 items, and the Notecards row list no longer showed them
    (`agent-temp/in4/after-drag2.png`).
  - Cut + paste into the folder: both moved and the clipboard emptied.
  - Folder Move to Trash put its parent at Trash; Purge removed it (fetch then fails).
  - Leftovers of an interrupted run were cleaned by `purgeNamedProbes` (2 notecards, 1 folder).
- **Remaining:** IN5 (drops onto COF, out of the window, onto folder links).

## Thumbnail from a snapshot (TH1c, official-source scan round 12, done 2026-12-18)

- **Official.** `LLFloaterSimpleSnapshot` (`llfloatersimplesnapshot.cpp:276-456`) renders a 256 x 256 view
  (THUMBNAIL_SNAPSHOT_DIM_MAX) with `mKeepAspectRatio` false, colour only and no UI. It has New snapshot, Save and
  Cancel, and Save uploads through `createUploadFile(…, 256, 64)`.
- **Ours.**
  - "Snapshot…" in the change-thumbnail window opens `ThumbnailSnapshotWindow`. It captures through
    `WorldViewport.CaptureSnapshotAsync(256, 256)`, which uses SN1's offscreen frame with a square frustum, so nothing
    is distorted.
  - `ThumbnailImageEncoding.OpaqueTopDown` flips the bottom-up read-back and sets alpha opaque (three components).
    `ItemThumbnailViewModel.UploadSnapshotAsync` uploads it like a file.
  - A capture request made while one is rendering joins it. The diagnostics call had raced the window's on-open
    capture.
- **Live, Ahern.** `itemThumbnail` with `snapshot:true` on a probe notecard uploaded asset a2ba064c…, and the readback
  matched. A 256² `/snapshot` showed undistorted square framing. The probe was purged.
- **Split out:** applying one upload to several items needs inventory multi-selection (IN2).

## Notification well and payment notices (NH1, official-source scan round 12, done 2026-12-18)

- **Official.**
  - `LLFloaterNotificationsTabbed` (`llfloaternotificationstabbed.cpp:60-452`) has four lists in tab order: System,
    Transactions (PaymentReceived/PaymentSent/UploadPayment), Invitations (JoinGroup) and Group (GroupNotice).
  - Tab titles carry counts ("System ([COUNT])" …). Delete all and Collapse all act on the current tab.
  - Rows expand. Invitations have Join/Decline/Info; notices save their attachment once.
  - Payments come from `process_money_balance_reply_extended` (`llviewermessage.cpp:4659-4800`):
    - wording from `strings.xml` 3855-3875; reasons from `reason_from_transaction_type` (4581-4632);
    - "Payment" means no gift reason; a muted payer's reason is hidden;
    - gated by NotifyMoneySpend and NotifyMoneyReceived (both on).
- **Before this change.** Nothing kept notifications. Offers were modal, notices and invitations went to chat only,
  and payments had no notice at all.
- **Ours.**
  - `NotificationHistoryViewModel` (`MainViewModel.Notifications`, cleared at login) keeps lists newest first, capped
    at 200 each. It is fed by system IMs, simulator alerts (modal ones in the caution colour), group notices, group
    invitations and payments.
  - Payments use `NotifyPaymentAsync`: it waits for the party's name, posts the line to chat and the Transactions list,
    and announces it.
  - Answering an invitation anywhere removes its row, and a queued invitation dialog is skipped if it was answered in
    the well first.
  - Paid invitations offer Decline only, matching the existing dialog policy.
  - `NotificationsWindow` opens from View → Notifications (n), which shows the count.
  - Group notices fall back to the group-name cache when the roster has not listed the group yet.
- **Fixture.** Rows were injected for all four tabs; screenshots are `agent-temp/dp1/nh1-*.png`.
  - Titles read System (2) | Transactions (2) | Invitations (2) | Group (1).
  - Expand showed the full text and the actions; the paid invite had no Join.
  - Collapse all and Delete all touched only the current tab; per-row delete worked.
- **Live, Ahern.** The second smoke account's viewer received a real Bad Coders notice with an attachment from the
  first account (`--feature gui-group-notice-fixture`). It showed as Group (1) with its subject, body, sender and the
  Save attachment button.
  - The sender first read "BadCoder Resident, Group". The library took the live notice's session id (the attachment's
    transaction id) as the group id; that aux-id form exists only for offline capability rows.
  - `PublishGroupNotice` now takes the aux id from the offline row's `asset_id` and otherwise reads the bucket
    header. The UDP test was corrected and an offline aux-form row added.
  - Retest: "BadCoder Resident, Bad Coders". Rows also rename once an asynchronous group-name lookup returns.
- **Not live-verified:** payments (the money rules forbid L$ transfers); covered by `NotificationHistoryTests`.
- **Follow-up:** NH2. Diagnostics: `notifications`.

## Inventory settings and favourites (IS1, official-source scan round 12, done 2026-12-18)

- **Official.**
  - `LLFloaterInventorySettings`: InventoryFavoritesUseStar, InventoryFavoritesUseHollowStar and
    InventoryFavoritesColorText (all on), InventoryAddAttachmentBehavior 0.
  - Stars: `LLFolderViewItem::drawFavoriteIcon`, `llfolderviewitem.cpp:854-884`. Full star on favourites; hollow
    star on closed folders with a favourite below.
  - Colour: InventoryFavoriteColor (yellow), `llfolderviewitem.cpp:1122-1135`.
  - Propagation: `onIdleUpdateFavorites`, never the root, nothing in the Trash.
  - Menu: Add to / Remove from Favorites (`llinventorybridge.cpp:880-890`). `set_favorite` toggles a link's original.
  - The attachment double-click/Enter wear replaces when the setting is 1 (`llinventorybridge.cpp:7219`, `8377`).
- **Ours.**
  - Tree nodes carry the AIS favourite flag (`IsFavorite`, `HasFavorites`, `FavoriteMark`,
    `IsFavoriteHighlighted`). It is recomputed bottom-up when items load or folders attach, and changes propagate
    to the parent.
  - Rows show ★/☆ at the right and the name in `ViewerWarningForeground`.
  - Context-menu entries for items and folders; `InventoryViewModel.SetFavoriteAsync` updates every row with the
    target (pages not built yet included).
  - `InventorySettingsWindow` (Settings… on the inventory toolbar) applies changes as they are made.
  - `ToggleObjectWornAsync` passes `replace` from the attachment setting.
- **Library fix.** Clearing a favourite sent an empty map, which the grid refuses with an HTTP error. It now sends
  `undef`, like `favorite_send` (`llinventoryfunctions.cpp:2506-2516`), for items, links and folders.
- **Live Ahern** (throwaway notecard in Notecards, purged afterwards):
  - Add: readback true, ★ and highlighted; the Notecards folder `HasFavorites`, with ☆ once collapsed.
  - Star, colour and hollow-star toggles each removed their mark.
  - Remove (after the fix): readback false; the folder flag cleared.
  - Screenshots: `agent-temp/dp1/is1-*.png`.
- **Not live-verified:** the replace-on-wear setting (it would replace a worn attachment on the smoke account); it is
  the library's verified `AddItemAsync(replace)` path.
- **Follow-up:** IS2 (single-folder windows for the other three settings). Diagnostics: `inventoryFavorite`.

## Build grid options and snap guides (BG1, official-source scan round 12, done 2026-12-18)

- **Official.**
  - `LLFloaterBuildOptions` sets GridResolution 0.5, GridDrawSize 12, GridSubUnit off, GridOpacity 0.7.
  - The build floater's ruler-mode combo sets GridMode: world, local or reference.
  - Build > Options has Use Selection for Grid (Shift+G) and Grid Options (Ctrl+Shift+B).
  - Grid frames: `LLSelectMgr::getGrid`, `llselectmgr.cpp:1382-1484`.
  - Snapping: `LLManipTranslate::handleHover`, `llmaniptranslate.cpp:540-640`.
  - Guides: `renderSnapGuides` and `renderGrid`, `llmaniptranslate.cpp:1086-1630`; `renderGuidelines`,
    `llmanip.cpp:372-430`.
- **Ours.**
  - `World/WorldBuildGrid.cs`: frames (`WorldGridFrame`), subdivision level, axis/plane snap, ruler-offset axis
    choice, tick scale/format, ruler layout, planar spacing/fade.
  - `Controls/WorldViewport.BuildGrid.cs`: the grid properties, the frame (held fixed for a drag), and
    `UseSelectionForGrid`.
    - The move arrows and plane handles follow the grid rotation.
    - Arrow drags snap only once the cursor leaves the arrow past the ruler, landing the selection on the grid line
      nearest the cursor. Plane drags snap both in-plane grid coordinates.
    - Guides are appended to the manipulator's one triangle batch, as camera-facing 1 px quads over 2 px shadows:
      - the three grid-axis guidelines;
      - the two rulers with graded ticks, the snap line and arrow heads;
      - world "m" or local/reference "x" tick labels drawn through the name-tag text pass;
      - the help text for the first five drags;
      - the radius-faded planar grid.
  - `PublishManipulatorVertices` reuses the upload array (it was a per-build `ToArray`; sub-unit guides reach about
    6k vertices).
  - Grid settings are persisted, with the Grid Options window, the build panel's ruler-mode combo and Options button,
    and the World menu items/shortcuts. Stretch snaps use GridResolution instead of a fixed 0.5 m.
- **Divergences.**
  - The reference grid keeps the box it had when chosen; the official re-reads the objects' extents every frame.
  - The planar grid is drawn as lines rather than the grid texture's mip-faded cells.
  - GridCrossSections is not ported (its `highlightIntersection` body is `#if 0` upstream).
- **Fixture checks** (checker cube, forced drags; the offline commit fails and rolls back):
  - Free Y drag: ΔY 0.383. Moved onto the ruler: snap regime, ΔY 1.000 and pivot Y 127.000, labels 126/127/128 m.
  - XY plane drag: Δ(-0.5, 0.5) on the 0.5 m grid, about 5.9k vertices for the planar grid.
  - Local mode: frame = box centre, 36° rotation, 0.9 half extents; the drag moved 2.7 m (3 units) along local −Y,
    with "x" labels.
  - Use selection for grid captured the box. Sub-units: level 8, ΔY 0.75.
  - Screenshots: `agent-temp/dp1/bg-*.png`, `grid-options.png`.
- **Tests:** `WorldBuildGridTests` (official C `fmod` quirk kept: -0.3 plane-snaps to 0). Render regression passed.
  Diagnostics: `buildGrid`. Follow-up: BG2 (rotate/stretch guides, attachment/HUD frames).

## Rotate and stretch snap guides (BG2, official-source scan round 12, done 2026-12-18)

- **Official.**
  - Rotate: `LLManipRotate::dragConstrained` (`llmaniprotate.cpp:1368-1697`) and `renderSnapGuides` (782-1178).
    - The rings follow the grid rotation (`getConstraintAxis`).
    - Snapping applies only while the projected cursor is more than twice the ring radius from the centre.
    - In that regime the object axis nearest the press snaps to absolute 5.625° steps measured from the next world
      axis (grid-relative in reference and attachment mode). Inside the guide ring the free angle steps by 1°.
    - Guides: a guide circle at 2R, 64 ticks in five lengths, compass labels every 16th tick (East/North/West/South
      and Up/Down; Forward/Left/Right/Back for attachments), and the object axis with an arrow while snapping.
    - Help text sits 3R above the selection.
  - Stretch: `LLManipScale::updateSnapGuides` (1306-1545), `dragFace` (1053-1126), `dragCorner` (849-906),
    `renderSnapGuides` (1547-1866).
    - The guide offset is 5% of the view width at the dragged part.
    - Face drags have one regime: snapping once the cursor is more than the offset off the stretch line. The guide
      direction is the box axis facing up on screen, and the unit is the grid scale.
    - Corner drags pick the box face most turned toward the camera. Its two in-plane axes carry the guide rows; each
      row has its own regime and unit (the other axis' grid scale over the snap direction's lean).
    - Ticks run from the scale centre to the prim limit (`partToMaxScale`), with metre ("m") or box-multiple ("x")
      labels.
- **Ours.**
  - `World/WorldRotateSnap.cs`: snap axis, object axis, regime test, absolute snapped rotation, tick tiers and labels.
  - `World/WorldStretchSnap.cs`: face and corner guide directions, units, the `Complete` tail (plane normals, units
    over the snap lean, tick pixel spacing), part limits, face/corner snapping (C fmod semantics) and tick values.
  - `Controls/WorldViewport.StretchSnap.cs`: the guides are computed at the press; the face/corner snap regimes run
    in the drag update; the rows, ticks, labels, snap line with arrows and help text are drawn.
  - The rotate rings, ring hit test and drag basis use the grid frame (`ManipulatorRingBasisRender`).
  - Rotate guides are appended in `AppendRotateSnapGuides`, all in the existing manipulator batch (one draw).
  - The old always-on snapping (face size rounded to GridResolution, corner diagonal rounded,
    `WorldManipulatorMath.SnapScaleFactor`) is gone: like the official, a drag on the line is free.
  - The help text is counted for stretch drags too (`BeginSnapHelpText(stretch: true)`).
  - The `build-grid` diagnostics record carries `rotateSnapRegime`, `rotateDegrees`, `ringRadiusMeters`,
    `stretchSnapRegime`, `stretchSnappedMeters`, `stretchUnits` and `stretchOffsetMeters`.
- **Divergences.**
  - The stretch side lines and labels follow the current size; the official keeps the last snapped value
    (`mScaleSnappedValue`, which is in half-units, so it only lands on the size at the default 0.5 m grid).
  - Ticks per row are capped at `MaximumTicksPerSide` and labels at 48 per row. The official face guides are ten
    times the screen length and with sub-units can reach thousands of ticks.
  - Only the non-uniform stretch exists (no Stretch Both Sides), so the uniform halving is not modelled.
  - Attachment/HUD frames remain open as BG3. Edge-on rings were done as BG4 (below).
- **Fixture checks** (checker linkset, forced drags; the offline commit fails and rolls back):
  - Rotate, Z ring (looking east): inside 2R the angle is free (−111°). Outside it snaps (−78.75°, 163.125°), with
    labels East/North/West/South and about 3.5k guide vertices.
  - Rotate, X ring: 140.625° (25 steps), labels North/Up/South/Down plus both help lines. Edge-on Y ring: no guides
    and no snap, as expected.
  - Stretch, −Y face of the 3.375 m box: off the line it snapped to 4 m and 7.5 m (deltas 0.625 and 4.125); on the
    line it moved freely (−0.74). Units 0.5/0.5; labels 2/3/4/6/8/16 m thin with distance.
  - Stretch, corner 1 (7.724 m diagonal): units 1.144/0.651. Upper regime 9.155 m = 8 × 1.144 (factor 1.185); lower
    regime 5.208 m = 8 × 0.651; free near the corner.
  - Screenshots: `agent-temp/dp1/bg2-rotate-snap.png`, `bg2-rotate-help.png`, `bg2-stretch-face.png`,
    `bg2-stretch-corner.png`.
- **Tests:** `WorldRotateSnapTests` (10), `WorldStretchSnapTests` (17). Suites: 2129 viewer, 1290 protocol,
  1051 JPEG2000.

## Current Outfit drops (IN5, part, done 2026-12-18)

- **Official.**
  - Items dropped on the COF wear with replace: `LLFolderBridge::dropToOutfit` calls
    `wearItemOnAvatar(id, true, true)` (`llinventorybridge.cpp:5587-5610`). They are accepted when `can_move_to_outfit`
    allows them (`llinventoryfunctions.cpp:2273-2303`: a wearable, gesture, object or attachment, not a coalesced
    object, not already worn); see the gate at `llinventorybridge.cpp:5808-5812`.
  - Rows already in the COF cannot be dragged out of it (5772-5776).
  - Plain and outfit folders (not links) are added to the outfit: `wearInventoryCategory(cat, false, append)`
    (2826-2828, 3092-3100).
- **Ours.**
  - `InventoryViewModel.CurrentOutfitDropAccepted` holds these rules. `DropEffect` accepts COF drops as a copy-style
    drop (nothing moves), and `DropAsync` routes them to `DropIntoCurrentOutfitAsync`: items through
    `WearNodeAsync`/`WearTargetsAsync` with replace, folders through `ApplyFolderAsync(Add)`.
  - The diagnostics `inventoryMulti` action gains `dropInto` (a folder id or `cof`) on the selection set.
- **Dropped sub-item.** "Dropping onto a folder link moves into its target" is not official. `LLLinkFolderBridge` keeps
  the item bridge's `dragOrDrop` (returns false), and `LLFolderViewItem::handleDragAndDrop` passes the drop to the row's
  parent folder (`llfolderviewitem.cpp:825-830`). That is what `DropFolderFor` already does.
- **Live check** (Ahern): the unworn "New Physics" wearable (a type badcoder does not wear) was dropped on the COF.
  - The status read "Wearing New Physics", the COF went to 27699 (bake accepted, simulator confirmed) and the worn
    count to 18.
  - `takeOff` restored 17 worn (COF 27700).
- **Tests:** `DropsOnTheCurrentOutfitFolderWearWhatCanMoveToAnOutfit`.

## Inventory drags onto the world (IN5, done 2026-12-18)

- **Official.**
  - `LLToolDragAndDrop` dispatch table (`lltooldraganddrop.cpp:258-279`) by cargo type and target.
  - Target choice (828-877): a non-HUD attachment counts as its wearer; avatars are Self or Avatar; land.
  - Multi-row rule (881-912): the weakest acceptance decides; several rows need a multi acceptance.
  - Handlers:
    - `dad3dRezObjectOnLand` / `OnObject` (2393-2530): Ctrl puts the item in the contents.
    - `dad3dRezAttachmentFromInv` (2334-2390), `dad3dWearItem` (2789-2820): replace unless Ctrl.
    - `dad3dActivateGesture` (2822-2869), `dad3dWearCategory` (2871-2937): Shift adds.
    - `dad3dRezScript` (2532-2568): running unless Ctrl, into the root.
    - `dad3dApplyToObject` (2616-2751): Shift paints all faces; Ctrl puts the item in the contents.
    - `dad3dUpdateInventory` / `Category` (2940-3097), `dad3dGiveInventory*` (3120-3197).
    - `willObjectAcceptInventory` (2076-2160); `dropObject` (1846-1960).
- **Ours.**
  - `InventoryWorldDrop.Plan` ports the table and acceptance as pure rules (`InventoryWorldDrop.cs`).
  - `WorldViewport.InventoryDrop.cs` accepts the inventory window's drag. Drag-over picks are reused within
    3 px / 50 ms, and the drop picks again. Hits convert from render space to SL space.
  - `InventoryViewModel.ResolveWorldDropTarget` / `DropOnWorldAsync` perform the rows: rez with a camera-to-hit
    ray (land bypasses the raycast, objects target the hit prim), wear/attach/gesture/folder wear, give,
    contents/script insert, texture (one face or all) and material apply.
  - Library additions:
    - `Inventory.OfferFolderAsync`, the official category bucket.
    - `SetSurfaceTextureAsync(face -1)` sets all faces in one ObjectImage.
    - Task-copy readback accepts the simulator's renamed duplicate, "(No Description)" and a dropped group.
    - `ErrorText` shows an `ObjectException` detail; the mismatch detail lists the differing fields.
  - `RevealTargetAsync` reloads a stale folder (skipping the version-keyed cache) when a freshly taken item is
    missing.
  - Diagnostics: `worldDrop` and `objectLifecycle op:take`.
- **Not ported.**
  - No-copy texture/material/gift confirmations: those drops are refused, or use Ctrl for the contents.
  - The PBR-face override texture gate (2647-2675).
  - `WearFolderLimit`.
- **Live check** (Sandbox Cordova, real viewport picks at screen points; everything cleaned up afterwards).
  - Built a cube and took it into Objects (`take`).
  - Dropped it on land: rezzed at (129.04, 132.27, 26.05).
  - Dropped it on the cube's top face: rezzed exactly on top (z +0.5).
  - Ctrl-dropped it on the side: added to the contents ("Object 5"). This needed the readback fixes; before
    them, the simulator's renaming and group drop timed out or mismatched.
  - Texture drop on face 1 of the upper cube, and a Shift drop on all six faces of the lower one: readback shows
    the texture asset.
  - Dropped New Physics on self: worn (18), then taken off (17).
  - Over another avatar: plan-only Avatar/Give, not sent.
  - Captures are in `agent-temp/in5/`.
- **Tests:**
  - `InventoryWorldDropTests` (6).
  - `FolderOfferBucketsTheFolderSubfoldersAndGiveableItems` (2).
  - `TaskCopyNamesAllowTheSimulatorsUniqueNumberSuffix` / `TaskCopyDescriptionsTreatEmptyAsTheSimulatorDefault`.

## Appearance slider hints: skeleton, morph and texture params (AP1, done 2026-12-18)

- **Official.**
  - `LLScrollingPanelParam` (`llscrollingpanelparam.cpp`) shows two 128 px hints per slider: the avatar at the param's
    minimum and maximum weight. They are the less/more buttons: a click under 0.25 s steps a tenth of the range
    (`onHintMinMouseUp`, 275), and holding morphs half a weight unit per second toward that end (`onHintHeldDown`,
    235-271, `FULL_BLEND_TIME` 2 s). Physics wearables use the base panel without hints.
  - `LLVisualParamHint::preRender`/`render` (`lltoolmorph.cpp:166-320`) sets the weight on the wearable and the avatar,
    zeroes both blinks (183-184), updates composites and geometry (185-192), renders it with `generateImpostor` and
    restores the weight. The camera sits around the
    subpart's target joint (mHead fallback, `llpaneleditwearable.cpp:1267-1271`): target = joint + elevation; eye =
    joint + (distance·cos a, distance·sin a, elevation), both turned by the root rotation, Z up. The attributes come from
    avatar_lad (`llviewervisualparam.cpp:88-96`): distance defaults to 0.5, angle to 0, and 180 is added to the angle.
  - Every change re-requests every hint with staggered delay frames (`updatePanel`, 104-105).
- **Ours.**
  - The live avatar never changes. On the animation tick, the self avatar's branch takes one queued job
    (`WorldAppearanceHintQueue`). It builds a second skeleton pose from the tick's blended sample, with the param
    overridden before the driver pass, plus the body palette and the worn attachments' avatar-local transforms on that
    skeleton.
  - The renderer copies the live palette's roots into a second `SkinPaletteBinding`, writes the hint slots
    (`WorldSkinPaletteState.PresentVariant`) and draws the self overlay (system body, rigged mesh bodies, rigid
    attachments) into the impostor bake target. The camera is the official one, with the default 60° field of view.
  - Read-back goes through a pixel-pack buffer, mapped three frames later after a polled `glFenceSync`.
    - Measured live on ANGLE (Ahern, about 54 hints per run): a synchronous `glReadPixels` cost 3-13 ms. Mapping after one
      frame still blocked 2-19 ms 23 times, even though the fence had signalled. After two frames it blocked twice. After
      three frames it never blocked (slowest 0.21 ms).
    - Drawing a hint costs ~0.3 ms on the render thread.
    - The bake target holds linear colour, so the bytes get the sRGB transfer (a 256-entry table) before display.
  - The editor queues every hint of the open sections at once: 300 ms after the last change, and on the first pass
    not before 2 s after opening.
    - ANIM_AGENT_CUSTOMIZE turns the body to face the camera as it eases in. Live it had settled by ~1.5 s; an earlier
      pass rendered the body in profile.
    - One job is posed per tick, so throughput follows the 30 Hz tick. A newer change cancels the pass.
  - The 96 px buttons follow the official click and hold behaviour. A click clamps at the ends, where the official
    refuses a step that would reach them.
  - Every param of a non-physics wearable that moves joints (`AffectsSkeleton`), morphs the classic body
    (`AffectsMorph`) or is read by a layer set (`AffectsTextures`) has hints; a param may be several at once.
    - **Skeleton** hints show on mesh bodies too, through the palette alone.
    - **Morph** hints: the self body is rebuilt off-thread (`BuildDefault`, ~10 ms) with the override and the blinks
      open, at the live LOD. The renderer draws from a hint copy of the self overlay's vertex buffer
      (`glCopyBufferSubData`, once per overlay rebuild) with the morphed body's positions and normals written over the
      body range. The range is found by the avatar's vertex id and checked slot by slot against the morphed body, so
      parts hidden by Bakes-on-Mesh line up; a mismatch draws the live body instead. The live buffer is never touched.
    - **Texture** hints: `SecondLifeSelfWearableService.ComposeHint` recomposes only the regions the param reads, at
      256² at most, uncached (the live preview's compose cache keeps the edited state), with the param set on the
      edited wearable. The renderer uploads them into a small reused texture pool (`TexSubImage2D` when the size
      matches) and `BindTexture` binds them in place of the ids the avatar draws for those regions (local composite or
      server bake; Bakes-on-Mesh faces resolve to the same ids), for the hint draw only.
    - Costs on the render thread, live: skeleton ~0.3-0.55 ms, morph 1.3-1.75 ms (pack and upload of 5,285 body
      vertices), texture 0.4-1.1 ms (0.8-2.2 ms before the storage reuse). A Torso section (15 rows) filled in ~6 s,
      Makeup (19 rows) in ~7 s.
    - Morph and texture hints show nothing on a body that hides them, as in the official: a mesh body's alpha layers
      make the classic body invisible, and a skin texture (`head_bodypaint`, drawn after the makeup and skin-colour
      layers in avatar_lad) covers Pigment and makeup.
- **Divergences kept:** composites at 256² rather than full size; user palette slots store on right-click, where the
  official drags the swatch onto the palette.
- **Live checks** (Ahern, Release):
  - badcoder (mesh body): Height min/max shorter/taller, front-facing, the held attachment following the hand. Body and
    Head sections filled their 2 + 11 rows; a hint click stepped Height by a tenth and re-rendered.
  - badcoder with worn attachments hidden and the UV checker on (`avatarDebug hideWorn uvChecker`): Belly Size 0 / 0.5 /
    1 grew the classic belly; the morphed body swapped in on every morph hint (`hintMorphsApplied`, `hintBody` 5,285
    vertices, slots 8-11 and 20).
  - nopbot (classic body, textured skin): the eyebrow tattoo's green at 0 turned the eyebrows magenta, at 1 left them
    light (`hintJoint` mHead to frame them; the tattoo's own camera frames the torso). The texture overrides matched the
    head and body batches (`hintOverrideBatches`).
  - Captures: `agent-temp/ap1h/`. No edits were saved.
- **Tests:** `AppearanceHintTests` (skeleton and morph classification through drivers, camera defaults and offset, the
  queue's one-at-a-time order and abandonment, the palette variant, the body-range map past hidden parts and its
  refusal of a mismatched body, `ComposeHint` overriding only the edited wearable). `AppearanceEditorTests` (open-section
  geometry rows request both ends after settling, click and hold steps).

## Persistent notifications, offer toasts, chiclet and startup toast (NH2, done 2026-12-18)

- **Official.**
  - `LLPersistentNotificationStorage` (`llpersistentnotificationstorage.cpp:53-107` save, `109-175` load) rewrites
    `open_notifications_<grid>.xml` on every Persistent channel change. It keeps the newest unanswered
    `persist="true"` notifications, at most `MaxPersistentNotifications` (250, `settings.xml:5220-5230`), and
    restores them hidden at login.
    - Persistent kinds include GroupNotice, JoinGroup, the payments, SystemMessage, GodMessage and object returns.
      Those are the kinds the well lists.
    - Item, friendship and teleport offers are not persistent (`notifications.xml`). Only the do-not-disturb store
      keeps item offers (`llnotificationstorage.cpp:76-78`).
  - Offers are toasts. A toast closed or faded unanswered is stored in the well (`LLScreenChannel::storeToast`,
    `llscreenchannel.cpp:399`), and the tabbed well also listens to the Offer channel
    (`llfloaternotificationstabbed.cpp:232-239`). Answering removes the row.
  - `LLChannelManager::onLoginCompleted` (`llchannelmanager.cpp:100-155`) counts hidden toasts and unread IMs.
    If there are any, it shows "New notifications arrived while you were away." (`strings.xml:2309`) for
    `StartUpToastLifeTime` (5 s, `settings.xml:6024`). Clicking it opens the well (`onStartUpToastClick`, 100-104).
    It counts before the persistent rows load.
  - The toolbar's system well chiclet shows the waiting count.
- **Before this change.** Offers were modal dialogs: closing one declined it. The well was lost at logout. The count
  was only in the View menu.
- **Ours.**
  - `PendingOffer`: answered once, from wherever is used first.
    - It feeds a non-modal `OfferWindow` toast. A toast closed unanswered stores the offer in the System list with its
      Accept / Decline / Block buttons. Answering in either place closes the other.
    - Deleting an unanswered offer row declines it, because nothing else could answer it afterwards.
    - This covers friendship, inventory, calling card, conference, teleport offer and teleport request.
    - Group invitations also toast, but their row is the Invitations entry, so closing stores nothing new; Join or
      Decline there closes the toast.
    - Region alerts and web page requests stay modal.
  - `NotificationHistoryStore`: the four lists as JSON (`open_notifications.json` in the account folder), newest
    first, capped at 250, without offers.
    - Invitations keep their pending id and offline flag; notices keep their attachment transaction and whether the
      attachment was already saved.
    - Saves are coalesced (1 s timer, serialized on the UI thread, written on the thread pool through a temporary file).
    - The store is suspended before connecting, so another account's file never receives this login's rows. Restored
      rows go behind the rows that arrived during login.
  - Startup toast: 5 s after the restore, rows not restored plus unread conversations decide it. It is an overlay at
    the top right, announced, and a click opens the well.
  - Chiclet: an envelope button with the count in the toolbar. The toolbar's left group now wraps instead of running
    under the right-hand controls on narrow windows (the balance was already partly covered before).
- **Live checks** (Ahern, badcoder):
  - A real teleport request from the second account (`--feature gui-peer-teleport-request --target <self>`) opened a
    non-modal toast. A real click on its X stored it in System with Send teleport offer / Decline / Block. A real
    click on Decline removed it.
  - Sample offer: the toast closed unanswered and was stored; Block from the well was recorded once.
  - Injected system and notice rows were saved, and after a viewer restart were restored (2 rows, with the
    attachment button still offered).
  - A row injected during the next login showed the startup toast (`waiting` 1).
  - Captures: `agent-temp/nh2/`. The test rows were deleted afterwards and the file is empty.
- **Tests:** `NotificationHistoryTests`: offer storage, answer once, delete declines, the store round trip,
  damaged files, the cap and restore order.

## Single-folder inventory view and windows (IS2, done 2026-12-18)

- **Official.**
  - `LLInventorySingleFolderPanel` keeps a root plus back and forward stacks (`llinventorypanel.cpp:2692-2746`).
    `changeFolderRoot` pushes the old root on the back stack and leaves the forward stack alone. A stack is usable
    only when its top differs from the root.
  - `LLPanelMainInventory`:
    - `onViewModeClick` (`llpanelmaininventory.cpp:1671-1725`) roots the view at the one selected folder, or at the
      selected item's folder with the item kept selected.
    - Up changes the root to the parent, so Back returns (1727-1748).
    - `newFolderWindow` (499-545) focuses an inventory floater already in single-folder view on that folder,
      otherwise opens another instance.
    - Creating from the view's background menu targets the shown folder (`LLInventorySingleFolderPanel::doCreate`,
      `llinventorypanel.cpp:2815`).
  - Settings (`floater_inventory_settings.xml`, `settings.xml:16674`, `16696`):
    - `MultiModeDoubleClickFolder`: 0 expand/collapse, 1 new window, 2 switch view.
    - `SingleModeDoubleClickOpenWindow`: `LLFolderViewFolder::handleDoubleClick`, `llfolderviewitem.cpp:2387-2443`;
      `navigateToFolder`, `llinventorybridge.cpp:435-459`.
    - `FindOriginalOpenWindow`: `show_item_original`, `llinventoryfunctions.cpp:954-1013`. A new window opens on the
      original's folder, with the item selected. Otherwise the main window leaves single-folder view and selects the
      item in the tree. Switch view keeps the history (`setSFViewAndOpenFolder`, `llinventorypanel.cpp:2085-2101`).
- **Ours.**
  - `InventoryFolderNavigation`: the official history rules.
  - `InventoryFolderViewModel`: one view, whose rows are the shared tree node's `Children`. Loading, paging, filters,
    worn marks and favourites need no copy. Back and Forward skip folders that have gone; a tree rebuild rebinds the
    view by id.
  - `InventoryViewModel.SingleFolder.cs`:
    - The view-mode toggle, folder double-click routing per setting, `RequestFolderWindow`, and `FindRowAsync`
      (adds item pages until the row appears).
    - `ShowOriginalAsync`, used by Find original and by Current Outfit's show in inventory.
    - `SetSelection`, which orders writes around the hidden tree's two-way bindings. Writing `SelectedNode` makes the
      tree select only that row; clearing `SelectedNodes` nulls the tree's SelectedItem, which writes null back.
  - With nothing selected, the shown folder is the command target, so New folder/notecard/script create in it.
  - Views:
    - `InventoryFolderPanel`: a back/forward/up bar with the path, and a multi-select list. Backspace goes up,
      Alt+Left and Alt+Right go back and forward. Its menus are the main window's.
    - `InventoryFolderWindow`: a secondary window sharing the inventory model. It closes with the inventory window,
      and the shared selection follows the window last activated.
    - The tree's folder double-click is taken on the tunnel route when setting 1 or 2 replaces the expand toggle.
  - The three settings are added to Inventory settings, with the official labels.
  - Diagnostics: `inventoryFolderView`.
- **Live checks** (Ahern, badcoder):
  - Single-folder view on My Inventory: 78 rows.
  - Double-click Clothing, then Up, Back and Forward: each root and button state matched the official stacks.
  - Switch view (setting 2) on Objects kept the history (Back returned to My Inventory). It showed the first 200 of
    268 items.
  - Setting 1 on Clothing opened a window. "Opens a new window" in single-folder view opened a Notecards window; a
    second double-click focused it.
  - Find original on a Current Outfit link: by default the main window left single-folder view and selected the
    shoes. With the new-window choice, a window opened on Clothing › Zoe (Mesh) with the shoes selected.
  - Double-click inside a window navigated it.
  - A real right-click on a window row selected it and opened the full item menu.
  - Settings were restored to their defaults afterwards. Captures: `agent-temp/is2/`.
- **Not ported:** gallery and combination modes (IS3, done below).
- **Tests:** `InventoryFolderNavigationTests` (7).

## Inventory gallery and combination views (IS3, done 2026-12-18)

- **Official.**
  - `LLPanelMainInventory::setViewMode` (`llpanelmaininventory.cpp:2634-2700`) switches the single-folder view between
    list, gallery and combination, copying the back/forward history and the sort order across. The default is
    combination (`mViewMode(MODE_COMBINATION)`, line 142) and is not persisted. The menu items are "List view",
    "Gallery view" and "Combination view" (`menu_inventory_view_default.xml:60,74,88`).
  - Combination: the list filters `FILTER_EXCLUDE_THUMBNAILS` and the gallery below it `FILTER_ONLY_THUMBNAILS`
    (`llpanelmaininventory.cpp:307,315,2473,2477`). The filter applies to any object, folders included
    (`LLInventoryFilter::checkAgainstFilterThumbnails`, `llinventoryfilter.cpp:626-638`).
    `updateCombinationVisibility` (line 2509) hides an empty gallery.
  - Gallery tile: 130 x 149 with a 128 x 128 thumbnail (`panel_inventory_gallery_item.xml:10-23`), the type glyph
    as the default image.
  - Sort (`compareGalleryItem`, `llinventorygallery.cpp:405-438`; groups at `llinventorygallery.h:294-297`): system
    folders, Trash, other folders, items. Folders by name; items with a thumbnail before default images, then by
    date or name.
- **Ours.**
  - Tree nodes carry `ThumbnailId`/`HasThumbnail`. Folders get it from `InventoryFolder.ThumbnailId` at every creation
    site; items from `Item.ThumbnailId`.
  - The thumbnail editor raises `MainViewModel.InventoryThumbnailChanged` per target on success.
    `InventoryViewModel.ApplyThumbnail` updates every node of the object (links too) and the folder's loaded-item
    list, then raises `ThumbnailsChanged`, so a row moves between the combination panes at once.
  - `InventoryGalleryLayout.Split` divides the rows per mode and sorts the tiles (`CompareTiles`).
  - `InventoryFolderViewModel`: `ViewMode` (default combination, per view, so history carries across), `ListRows`,
    `GalleryTiles`, `ShowsList`/`ShowsGallery`/`ShowsBoth`. Re-splits are posted once per batch of row changes:
    `RebuildChildren` clears and re-adds one event per row, so per-event splits would be quadratic.
  - Virtualized gallery: `GalleryRows` cuts the visible tiles into rows of `GalleryColumns` (from the width, 142 px
    per tile) inside a `VirtualizingStackPanel`. Only the rows on screen own controls.
  - Lazy thumbnails: a realized row adds a screen reference to each of its tiles and a cleared row removes it. The
    panel remembers each container's row, because the container's DataContext can already be gone when it is cleared.
    The first reference loads the thumbnail through `Textures.GetTextureAsync(..., 128)` (once per id, failures not
    retried); the last one cancels the load and drops the bitmap. The UI texture cache makes scrolling back a hit.
  - Selection: the gallery keeps its own tile selection (click, Ctrl toggle, Shift range, arrows by tile and row,
    Home/End/PageUp/PageDown, Ctrl+A, Enter, Backspace, Alt+Left/Right). Selecting in one pane clears the other;
    the pane used last feeds `InventoryViewModel.SetSelection`. Right-click inside the selection keeps the set for
    the set menu.
  - Mode selector: a combo box at the right of the navigation bar.
- **Cost.** `uiSettleMs` (through layout and the next render) on badcoder's Objects folder (208 rows):
  - First attempt, a `WrapPanel` of tiles: 102 ms, 34 ms for Clothing (43). About 0.45 ms per tile, so a
    1000-item folder would stall the UI (and the world view) for about half a second. Rejected.
  - Virtualized rows: 9.2 ms for Objects; mode switches and filter changes 0.04-0.1 ms afterwards.
  - Tiles realized: 21 of 78 or 208 (three rows), unchanged across filter changes, scrolling and mode switches. Before
    the container-row fix, a filter clear left 36 tiles marked on screen.
- **Live checks** (Ahern, badcoder):
  - Combination on My Inventory: the thumbnail probe notecard as the only tile (thumbnail decoded), the other 77
    rows in the list.
  - Gallery: tiles in the official order. A tile below the fold decoded nothing until scrolled into view, then
    released its bitmap when scrolled away.
  - Real mouse and keys: a click selected a tile; Right moved it; Shift+Right and Shift+Down selected an 8-tile range
    across rows; the shared selection had 8 rows. A right-click inside it opened the "8 items selected" set menu.
  - Thumbnail removed with the editor (grid read-back null): the row moved to the list and the empty gallery hid.
    Restored with the same texture (read-back matched): the tile came back with its thumbnail.
  - Filter "pony": the gallery re-cut to 4 rows; clearing it restored 12.
  - Captures: `agent-temp/is3/`.
- **Divergences.**
  - Our items carry no creation date, so tiles always sort by name (the list's order); the official default sort is
    also by name.
  - The mode is a combo box in the navigation bar instead of the gear menu's three items.
  - The list and gallery share the height 2:3 with a splitter; the official layout stacks them in a layout stack.
- **Tests:** `InventoryGalleryLayoutTests` (6): the combination split (folders too), the official tile order, list
  mode, a thumbnail change moving a row, tile screen-reference counting with one load per id and cancellation, and
  no request without a thumbnail.

## Manipulator edits of HUD objects (BG5, done 2026-12-18)

- **Official.** A selection worn on a HUD point is `SELECT_TYPE_HUD` and is edited in the HUD camera.
  - HUD camera: `get_hud_matrices` (`llviewerdisplay.cpp:1398-1426`) is ortho(-aspect/2, aspect/2, -1/2, 1/2)
    scaled by `mHUDCurZoom`. The target zoom is clamped to [0.1, 1], and the current zoom follows it with a 0.03 s
    interpolant (`llviewerdisplay.cpp:1276-1279`; `llcriticaldamp.cpp:117-120`).
  - Zoom: the wheel with a HUD selection in build mode divides the target by 0.8^-clicks
    (`llagentcamera.cpp:2242-2246`, `960-965`). `resetAgentHUDZoom` returns it to 1 when the selection empties or
    stops being HUD (`llselectmgr.cpp:7526-7544`). While zoomed out, a white viewport outline is drawn
    (`llviewerdisplay.cpp:1712-1727`).
  - Sizes: arrow length = `mAxisArrowLength` / view height / zoom (`llmaniptranslate.cpp:1832-1836`), with the same
    rule for box handles (`llmanipscale.cpp:236-240`). Snap offset = 1.5 arrow lengths, guide size 1/zoom
    (`llmaniptranslate.cpp:1232-1236`).
  - Camera: the HUD camera looks along HUD +x (`llmaniprotate.cpp:800-803`, `llmaniptranslate.cpp:1157`, `1888`,
    `2160`). Mouse rays are orthographic (`llmanip.cpp:268-330`), and `getSubdivisionLevel` uses range 1/zoom
    (`llmanip.cpp:183-186`).
  - Pivot and grid: a HUD selection pivots on its bounding-box centre (`llmanip.cpp:356-369`). Its world grid is
    the HUD origin with GridResolution capped at 0.5 (`llselectmgr.cpp:1452-1453`, `1472-1474`).
  - Readouts: an attachment selection shows the root's own offset and rotation (`getPositionEdit` /
    `getRotationEdit`, `llmaniptranslate.cpp:1763-1778`, `llmaniprotate.cpp:352-360`).
  - Order: HUD silhouettes draw in the HUD pass (`llselectmgr.cpp:7316-7330`). Name tags draw after HUD
    attachments (`llviewerdisplay.cpp:1502`, then `1536`), so tags over HUDs match the official viewer.
- **Ours.**
  - `WorldViewport.HudManipulator.cs`: the manipulator keeps working in "render space", but for a HUD selection
    that is the HUD pass's own space (x right and y up in viewport heights, z toward the viewer).
    - `WorldHudLayout.ManipulatorFrame` gives each HUD root an attachment frame: its point anchor (spread by
      the aspect) plus a quarter turn about Z. The BG3 frame paths (box, preview, commit in attachment space)
      therefore need no HUD branch.
    - `ManipulatorViewProjection` picks the HUD orthographic projection at every entry point (hover, press,
      drag, stretch plane hits).
    - Helpers swap the eye (1/zoom in front of the pivot), the camera pose, screen sizes, the pixel/metre ratio
      and the snap offset.
    - Roots of the other select type are ignored.
  - Drawing:
    - The HUD gizmo draws in the HUD stage after `DrawHud`, without depth testing.
    - The zoom outline is appended to its vertices.
    - Edge-on rings (exact in the orthographic HUD camera) draw as camera-facing ribbons.
  - Silhouettes: HUD silhouettes come from the HUD mesh triangles of the selected family. An edge is drawn
    where it is open, or where front- and back-facing triangles meet (`WorldHudSilhouette`). They are cached by
    mesh, selection, zoom and height. The world silhouette skips HUD selections, which used to draw at the
    screen joint's posed position beside the avatar.
  - HUD zoom: `UpdateHudZoom` runs per frame. `TryZoomHud` comes before camera zoom in `HandleWheel`. The HUD
    pass projection, its culling, both HUD pickers and HUD hover text all scale with the zoom.
- **Bugs fixed on the way:**
  - The translate hit test used the world axes, not the grid axes the arrows are drawn on. Presses on the arrows
    of local, reference, attachment and HUD grids missed. `TryHitAxis` now takes the drawn axes.
  - HUD mesh rebuilds ignored position-only updates of worn prims: they advance only `ObjectTransformVersion`.
    Sliding scripted HUDs and the drag preview did not redraw. The HUD scan now watches that version; the HUD
    signature still skips rebuilds for unrelated motion. During a HUD drag the 4 Hz scan cap is lifted.
  - Readouts for worn selections now show the offset and rotation relative to the attachment point, and drag
    deltas along the grid axes (they were world values).
- **Fixture checks** (top-left checker HUD):
  - Pivot projected to (63, 63) DIPs, the panel centre. The depth arrow is a point; HUD +Y points left.
  - A 100-DIP Y drag previewed the panel 0.19 units right; the refused offline commit rolled it back.
  - Rotate: X ring circle with Y/Z line rings; a 90° X drag.
  - Stretch box with corner and face handles.
  - Two wheel notches: zoom 0.64, a 50-px arrow (0.1485 units), the outline drawn, camera distance unchanged.
    Deselecting reset the zoom to 1.
- **Live checks** (Sandbox Cordova, a cube attached to HUD Center through `objectLifecycle`):
  - A 100-DIP Y drag read back offset (0, -0.17585, 0), exactly -100/568.7.
  - A 90° depth-ring drag read back rotation (0.7071, 0, 0, 0.7071); the readout showed 90/0/0.
  - Zoom 0.8 moved the pivot to x 390 (310 + 0.8 × 100).
  - After a relogin, the cube came back with both edits and the yellow HUD silhouette.
  - Cleanup: dropped and deleted the cube (now in Trash); no owned objects left.
  - Captures: `agent-temp/bg5/`.
- **Not ported:** HUD stretch tick labels at 0.25 m (`llmanipscale.cpp:1743`), and the HUD-specific text scale
  for tick labels (`llmanip.cpp:505-524`).
- **Tests:** `WorldHudOverlayTests` (HUD frame placement for four points and aspects, axis mapping, silhouette)
  and `WorldManipulatorMathTests.AxisHotspotsFollowTheGridAxesTheArrowsAreDrawnOn`.

## Manipulator edits of worn attachments (BG3, done 2026-12-18)

- **Official.** Worn objects are edited in their attachment point's frame (the drawable xform's parent).
  - Move: `mSavedPositionLocal + relative_move * ~parentWorldRotation`, then `clampAttachmentPositions`
    (`llmaniptranslate.cpp:695-720`).
  - Rotate: `llmaniprotate.cpp:674-725`.
  - Scale: corner `llmanipscale.cpp:951-985`, face `1237-1253`.
  - Offsets are clamped to `MAX_ATTACHMENT_DIST` 3.5 m (`llpanelobject.cpp:96`,
    `LLViewerJointAttachment::clampObjectPosition`, `llviewerjointattachment.cpp:382-397`).
  - The world grid of an attachment selection is the attachment point's world position and rotation at
    GridResolution (`SELECT_TYPE_ATTACHMENT`, `llselectmgr.cpp:1462-1471`).
- **Ours.**
  - `WorldAttachmentTransforms.TryGetPointFrame`: the point frame is the root's posed transform with its own
    local transform removed. `ClampOffset` applies the 3.5 m limit.
  - The viewport freezes each worn root's frame in the preview baselines at the press, because the posed
    transform lags the preview by one animation tick.
  - Worn roots in a selection go through the framed path in move, rotate, corner and face previews.
    `TryResolveWorldPose`, the selection box, the pivots and the face/rotate anchor baselines (now world
    rotations) all stop at the attachment frame instead of the avatar root.
  - The four commit requests carry `AttachmentFrames`. `ObjectWorldPoseResolver` treats a framed root's parent
    pose as the frame. `ApplyMixedTransformTargetsAsync` sends framed worn roots as linked-set root rows, and
    refuses a worn root that has no frame.
  - Library: `SetTransformsAsync` accepts worn attachment roots (parented to an avatar) and validates their
    position as an attachment offset within 3.5 m. The public wrapper now only checks finiteness.
  - Grid: World/Reference mode without a reference uses the anchor's attachment point frame.
  - Diagnostics: the `build-grid` record adds `anchorAttachmentFrame` and `gridOrigin`, and "Move drag committed"
    carries `wornRoots`. The new `objectTransform` action sets a root's stored transform exactly, and
    `objectLifecycle` (attach/drop/delete) wears and cleans up sandbox test objects. Stretch commits now record
    "Stretch committed." instead of "Move committed.".
- **Fixture checks** (crowd avatar's worn box on point 5):
  - Frame (137.96, 124.25, 23.50); grid origin equal to it.
  - Pivot and box at frame + 0.9 m.
  - A Z drag of 0.82 m previewed the pivot to 25.22.
  - Move and rotate commits carried one frame (the fixture has no client, so they were refused and rolled back).
- **Live checks** (Ahern, badcoder's Avatar Center attachment, which has move but not modify rights):
  - Point frame at the avatar position with its heading.
  - A Z drag stored offset (0, 0, 0.1177).
  - A −12° edge-on Y-ring drag stored local rotation (0, −0.1045, 0, 0.9945); the offset was unchanged.
  - `objectTransform` restored (0, 0, 0) and identity, read back exactly.
  - Captures: `agent-temp/bg3/live-move-during.png`, `live-rotate-during.png`.
- **Live stretch checks** (Sandbox Cordova, after the user allowed sandbox rez tests): a rezzed 0.5 m cube worn on
  the Chest, then cleaned up with `objectLifecycle` drop and delete.
  - Corner 3: factor 1.196 stored scale 0.598 and offset (0.049, 0.049, −0.049); the opposite corner stayed fixed.
  - Face −X: +0.173 m on local X (scale 0.771), offset shifted half of that along local −X.
  - Capture: `agent-temp/bg3/sandbox-corner-during.png`.
  - Sandbox Island refused the teleport (RemoteTeleportFailed), and a login start with a space in the region
    name fell back to an infohub.
- **Not covered.** HUD objects moved to BG5.
- **Tests:**
  - `BatchTransformsEditWornAttachmentRootsInAttachmentSpace` (protocol).
  - `WorldAttachmentFrameTests` (point frame round trip, clamp).
  - A framed-resolver case in `ObjectWorldPoseResolverTests`.
  - Suites: protocol 1291, viewer 2137, JPEG2000 1051.

## Edge-on rotate ring drags (BG4, done 2026-12-18)

- **Official.** A ring is edge-on when |axis · centerToCam| < cos 80° (`mCamEdgeOn`, `llmaniprotate.cpp:1259-1264`).
  - The press lands on the camera-facing plane through the centre. It is kept along "up from axis"
    (centerToCam × axis) and pushed onto the guide sphere (`handleMouseDownOnPart`, 411-428).
  - Free drag: cursor travel along "up from axis" over the guide radius × −90° (1606-1626).
  - Snapping: two snap planes sit R/2 either side of the ring. The cursor snaps against the first plane it is
    outside and in front of (or inside / behind the far one). It is then projected onto the rotation plane, pushed
    back onto the guide sphere and snapped like the face-on case (1430-1588).
  - Every regime's free angle is truncated toward zero by RotationStep (`angle -= fmod(angle, step)`, 1690-1694).
  - Guides: two half circles (the camera-side halves, `gl_arc_2d` from the edge normal − π), back-side ticks dropped,
    ticks bent ±axis, and the object-axis arrow pointing ±axis (854-1149).
- **Ours.**
  - `WorldRotateSnap`: `EdgeOnPressVector`, `EdgeOnFreeAngle`, `TryEdgeOnSnapCursor`, `TruncateToStep`.
  - The viewport presses edge-on rings on the camera-facing plane and runs `UpdateEdgeOnRotation`.
  - `AppendRotateSnapGuides` draws one full ring or the two edge-on half rings.
  - The free face-on step now truncates like the official; it was rounding.
  - The `build-grid` record adds `rotateEdgeOn` and `rotateSnapPlane`.
- **Divergence.** The press uses the 80° edge-on test throughout. The official press uses 85°, so between 80° and
  85° its press is a normalized ring point while its drag is edge-on.
- **Fixture checks** (checker linkset, camera looking east, edge-on Y ring):
  - Free: cursor 20 px up gives 6°, 60 px gives 20°, back at the press gives 0°.
  - Left of the ring snaps against plane 1 (+Y): −22.5°, 28.125°, −45°. Right snaps against plane 2: −22.5°,
    22.5°, −56.25°.
  - Labels Up/West (front side only).
  - Screenshots: `agent-temp/dp1/bg4-edge-snap.png`, `bg4-edge-free.png`.
- **Tests:** four new `WorldRotateSnapTests` (press vector, quarter turn per guide radius, plane choice,
  truncation). Viewer suite 2134.

## Item thumbnail editor (TH1b, official-source scan round 12, done 2026-12-18)

- **Official.** `LLFloaterChangeItemThumbnail` (`llfloaterchangeitemthumbnail.cpp`):
  - upload a local image (`LLThumbnailImagePicker`), snapshot, use an inventory texture, copy/paste the id, remove;
  - a texture is used directly when square and 64-256 px, re-uploaded scaled when square and larger, refused
    otherwise;
  - pasted inventory textures need copy and transfer;
  - files go through `createUploadFile(..., 256, 64, force_square)`.
- **Ours.**
  - `ThumbnailImageEncoding`: classify, biased square side, Mitchell resample, lossless JPEG2000; RGB unless
    the image has alpha.
  - `ItemThumbnailViewModel` and `ItemThumbnailWindow`, opened from the inventory menu "Change thumbnail…" for
    personal items and folders.
  - `LocalImageDecoder.DecodeOriginal`; `TextureImageService.GetTextureBytesAsync` reuses the session download
    cache.
- **Library fix.** Clearing a thumbnail sent an empty map, which the grid refuses with an HTTP error. It now sends
  `undef`, as the viewer does.
- **Live Ahern** (throwaway notecard, purged afterwards):
  - a 300×200 PNG uploaded and read back as the thumbnail;
  - the 512² plywood texture was scaled and re-uploaded as a new 256² asset;
  - an existing 256² thumbnail asset was assigned directly; pasted ids were assigned; non-ids were refused;
  - Remove cleared it (read back none).
- **Not ported:** the snapshot button (`LLFloaterSimpleSnapshot`), and multi-item editing.
- Tests: `ThumbnailImageEncodingTests`; the metadata test now expects `undef`. Diagnostics: `itemThumbnail`.

## Default permissions (DP1, official-source scan round 12, done 2026-12-18)

- **Official.** `LLFloaterPermsDefault` / `LLFloaterPerms` (`llfloaterperms.cpp:55-79,117-206`;
  `floater_perms_default.xml`). Each of eight categories has next-owner copy/modify/transfer, share with group and
  allow anyone to copy:
  - next owner = PERM_MOVE plus the checked bits; group = copy+move+modify; everyone = copy;
  - the Settings row has no copy, group or everyone boxes (settings are always copyable);
  - Objects goes to AgentPreferences `default_object_perm_masks` once per session after capabilities arrive, and
    again after OK;
  - creation passes the category's next-owner mask, then `set_default_permissions` pushes group and everyone when
    they differ.
  - settings.xml defaults: only transfer for Objects, Uploads, Scripts and Wearables; copy+modify+transfer for
    Notecards and Gestures; modify+transfer for Settings and Materials. The settings file puts each key's
    `Persist` integer before its `Value`, which once made every default read as "on". Our wearable constant had
    been 0x8E000 because of that misreading; it is now the official 0x82000.
- **Ours.**
  - Library: `PermissionDefaults` (masks, `Official`, `ToUploadPermissions`).
  - Library: next-owner parameters on `CreateNotecardAsync`/`CreateScriptAsync`/`CreateGestureAsync`, upload
    permissions on texture/sound/animation uploads, and group/everyone masks on `UpdateItemPropertiesAsync`.
  - Viewer: World > "Set default permissions…" window; rows in `ViewerSettings.DefaultPermissions` (unset means
    official).
  - The view model sends the Objects row at connect and after OK. New Notecard/New Script, Create & wear and the
    upload window use their rows.
- **Live Ahern.**
  - Login sent Objects (0x82000/0/0).
  - With Notecards set to modify+transfer, share-with-group and anyone-copy, a probe notecard read back exactly
    next 0x86000, group 0x8C000, everyone 0x8000. It was then purged and the row reset.
  - Window screenshot: `agent-temp/dp1/window.png`.
- Tests: `PermissionDefaultsTests` (masks, official table, JSON round trip); the wearable create test now pins
  0x82000. Diagnostics: `defaultPermissions`.

## Gesture autocomplete (official-source scan round 12, done 2026-12-18)

- **Official.** `buildGestureAutocompleteRows` and `LLFloaterGestureAutocompletePicker`
  (`llfloaterimnearbychat.cpp:83-140,566-591`; `llfloatergestureautocompletepicker.cpp:89-160`). A nearby-chat
  line that starts with '/', has one more character and no space or tab lists the active gestures whose '/'
  trigger starts with it:
  - case-insensitive, unique by trigger, sorted, capped at 50 with a "Showing N of M" row;
  - Up/Down select, Tab fills in "trigger ", Enter fills it in and sends in the same keypress, Escape hides,
    Left/Right are swallowed;
  - setting `ChatAutocompleteGestures`, default on.
- **Ours.**
  - `GestureClient.BuildAutocompleteRows` in the library: pure, reuses the caller's list.
  - `GestureCompletionController` on the world chat bar, and on the composer while it targets nearby chat.
  - A Preferences > Chat checkbox.
- **Divergence kept:** the inline chat-type completion that follows when no gesture matches ("/s" becomes
  "/shout ") is not ported, because it would rewrite our own slash commands such as /sit and /search.
- **Live Ahern** (21 active gestures, 2 with '/' triggers):
  - "/" alone shows nothing; "/w" lists /wave; "/S" lists /surprise; "/wave hi" closes the list;
  - Tab filled in "/surprise ";
  - in the composer a real Enter filled in "/surprise ", the gesture's chat trigger fired, and its empty replace
    text sent nothing to chat;
  - screenshot `agent-temp/ap1/gesture-complete4.png`.
- Test: `GestureAutocompleteRowsFollowTheOfficialFilter`. Diagnostics: `gestureComplete`.

## Emoji autocomplete (official-source scan round 11, done 2026-12-18)

- [x] **EP2. Emoji autocomplete while typing.** Official `LLEmojiHelper` (`llemojihelper.cpp:58-151`),
  `LLPanelEmojiComplete`/`LLFloaterEmojiComplete` (`llpanelemojicomplete.cpp:181-560`,
  `floater_emoji_complete.xml`: vertical, max_visible 7), `LLEmojiDictionary::findByShortCode`
  (`llemojidictionary.cpp:191`) and `LLTextEditor::tryToShowEmojiHelper`/`handleEmojiCommit`
  (`lltexteditor.cpp:723,1282`).
  - `EmojiDictionary.IsCursorInEmojiCode` ports the caret check exactly: ':' plus at least two shortcode characters,
    or a code whose closing ':' was just typed. A digit before the ':' ("12:30") does not trigger.
  - `FindByShortCode` matches against each emoji's first shortcode and groups the results by match position, in
    dictionary order within a group. Both have tests.
  - `Views/EmojiCompletionController` attaches a popup above the conversation composer and the nearby chat bar.
    - A full ":code:" commits at once (`showHelper`).
    - Up/Left and Down/Right move the selection with wrap-around; Home/End/PageUp/PageDown jump; Enter or a click
      inserts; Escape hides; hovering selects; the wheel scrolls past 7 rows.
    - The highlighted emoji is kept while typing narrows the list (`setEmojiHint`).
    - Each row shows the matched part of the shortcode in bold, like the vertical panel.
    - The window's tunnel key handler gives the open list its keys before Enter sends.
    - The seven row controls are built once and refilled, so a keystroke costs one dictionary scan into a reused
      list.
  - Usage now follows `updateUsedEmojis` (`llfloaterimsessiontab.cpp:691`): every emoji in a sent nearby or IM
    message counts as recent/frequent, and picking from the picker no longer counts by itself.
  - Diagnostics: `emojiComplete` action and `emoji-complete` events.
  - Fixture:
    - World bar, "hello :fac": 39 matches. Down selects index 1; Up twice wraps to 38; Enter gives "hello 🌜" with
      the caret after it.
    - "at 12:30": no list. "x :thumbsup:": commits 👍 immediately.
    - Conversation composer, "yo :pengu": 1 match. "yo :sm": 19 matches, starting with :smiling_face_with_3_hearts:.
      Escape closes the list.
    - A capture shows the popup above the composer with the bold match.
  - Divergences:
    - The popup is anchored at the text box's left edge, not at the caret.
    - Emoji the system font cannot draw are left out, as in the EP1 picker.

## Local textures (official-source scan round 11, done 2026-12-18)

- [x] **LT1. Local textures.** Official `lllocalbitmaps.cpp`: `LLLocalBitmap::updateSelf` `:178` (3 s heartbeat,
  5 retries, new world id per change), `decodeBitmap` `:311` (biased power-of-two scale to 2048), `replaceIDs` `:393`
  with `updateUserPrims` `:491`, IMG_DEFAULT on removal `:124-131`, and `checkTextureDimensions` `:1091` (4 × 2048).
  - `Services/LocalImageDecoder`:
    - PNG/JPEG/BMP through Skia; TGA through a small reader (truecolor 24/32 or grey 8, raw or RLE, either row
      order); J2C/JP2 through the OpenJPEG port.
    - `BiasedDimToPowerOfTwo` is an exact port. Sources up to 8192 a side are accepted.
    - Grid fetches are always JPEG2000 codestreams, so any other bytes the texture decoders see are treated as a
      local image.
  - `Services/LocalTextureRegistry`:
    - tracking id, world id, file path, size, retries and broken state per file;
    - lock-free world-id lookups for the decode threads;
    - the heartbeat reads only file timestamps unless something changed;
    - a changed file gets a new world id and raises `WorldIdReplaced`.
  - Texture fetches: `WorldTextureAssetService.GetAsync` and the UI `TextureImageService` read a local id's file
    instead of the grid. Local decodes are never written to the decoded disk cache.
  - `MainViewModel.LocalTextures`:
    - runs the 3 s timer only while files are tracked;
    - on an id change or removal, finds owned modifiable prims whose raw TextureEntry contains the old id (byte
      search, no decode) and swaps it with one `ObjectsClient.ReplaceSurfaceTextureAsync` ObjectImage per object,
      confirmed by readback.
  - UI: the Object Edit Texture tab's "Local…" button opens `Views/LocalTexturesWindow` (Add… with multi-select,
    Remove, Use or double-click). The chosen id goes into the texture box for Apply.
  - Diagnostics: `localTexture` action (`add`, `remove`, `check`, `probe:true`).
  - Tests:
    - `LocalTextureTests` (13): power-of-two bias, PNG scaling, TGA order/RLE/repeat, heartbeat id change and
      broken file, retry exhaustion, rejected extension.
    - `ReplaceSurfaceTextureSwapsEveryMatchingFaceInOneObjectImage`.
  - Live Ahern, `localTexture probe:true` (World tab showing). The probe wore the Library "Firework Launcher" on
    HUD top-left and put a generated 256² PNG on face 0.
    - First id: GPU-resident at 256 × 256 (43,704 bytes, BC-compressed).
    - The probe then rewrote the file at 128²:
      - the heartbeat issued a new id;
      - the swap changed 1 object / 1 face with no failures;
      - simulator readback showed the new id;
      - the new id became resident at 128 × 128 (10,936 bytes).
    - Removing the file set the face to IMG_DEFAULT on readback.
    - Afterwards the object was detached and trashed (worn part count back to 16) and the file deleted.
    - With the 3D view hidden nothing uploads, so a first run without `selectWorld` showed only the decode.
  - Divergences:
    - Only diffuse faces are swapped; the other channels are LT2.
    - The probe and swap touch only owned modifiable prims. The official walks every face using the texture, and
      the simulator refuses the rest anyway.
    - A file change is validated by decoding it once in the registry, and the texture service decodes it again.
  - Also fixed a test race: `InventoryObjectRezRequiresNewOwnedWorldRootAndRetainedInventory("timeout")` advanced
    the manual clock before the 20 s creation wait was armed, and failed under parallel test load.

## Appearance editor (AP1 part, done 2026-12-18)

Official reference: `llpaneleditwearable.cpp`, `llagentwearables.cpp:310-430`, `llviewerwearable.cpp:396-559`,
`llwearable.cpp:96-143,750-778`.

- **Editor.** `AppearanceEditorWindow` + `AppearanceEditorViewModel`; "Shape…" and "Edit outfit parts…" on the self
  avatar menu (`menu_avatar_self.xml`). It lists the worn wearables, with the outfit read by `SecondLifeSelfWearableService`.
  Each type gets the official subpart sections (`SecondLifeWearableEditing.SectionsFor`, tab titles from
  `panel_edit_*.xml`, filtered by sex). Each section lists the tweakable params (group 0/2) of the type and edit group,
  in `edit_group_order` (`getSortedParams`). Sliders run 0-100 over the weight range with `label_min`/`label_max`.
  Clothing types add a Color section from their `colorpicker` params. Edits to several wearables can be pending at
  once. The name box renames on Save. Modify permission enables Save; copy permission enables Save As.
- **Preview.** `MainViewModel.Appearance` keeps the edits as overrides on the self avatar.
  `SecondLifeSelfWearableService.Recompose` reuses the last outfit's parsed wearables and decoded layer textures (no
  network). A morph or bone param only rebuilds geometry; a colour or alpha layer param recomposes the body textures on
  the thread pool (`SecondLifeWearableEditing.AffectsGeometry`/`AffectsTextures` follow drivers). Passes are
  coalesced: newer slider values only mark the next pass.
  - Live Ahern (Release, throttled laptop): a Height pass took compose 0.26 ms and apply 1.0 ms; skin Pigment took
    compose 160–240 ms on the pool and apply ~6 ms.
  - The self mesh body visibly shrank at Height −2 (`agent-temp/ap1/after.png`, `short.png`).
- **Save.** `SecondLifeWearable.Write` reproduces `LLWearable::exportStream`:
  - version 22, the permissions/sale blocks kept verbatim (defaults for a new wearable);
  - every param the type owns, in id order, with `terse_F32_to_string` weights and defaults for missing ones;
  - every local texture slot of the type, with the slot default (`UIImgDefault*UUID` / `IMG_DEFAULT_AVATAR`) where
    missing.

  The library pieces:
  - `InventoryClient.SaveWearableAsync` does the legacy asset upload, then an AIS PATCH with `hash_id` (plus `name`),
    then a readback;
  - `SaveWearableAsAsync` does the upload, then `CreateInventoryItem` (IT_WEARABLE, subtype = type) with the
    transaction id, and the editor wears the copy (`ReplaceItemAsync`);
  - `AppearanceClient.RefreshBakeAsync` rewrites the COF links unchanged to bump its version (the saveChanges re-link)
    and requests the bake. Closing the editor after a save calls it.
- **Bug found live:** legacy uploads hashed the asset id with the session id. The simulator uses the secure session
  (`makeAssetID(gAgent.getSecureSessionID())`), so `AssetUploadComplete` never matched and saves timed out
  (`LegacyAssetUploadTimeout`). `LoginData.SecureSession` now carries `secure_session_id`, kept across region
  promotion. This also fixes the legacy notecard, gesture, texture and snapshot fallbacks, which had only offline
  evidence before.
- **Live Ahern 2026-12-18 (badcoder):**
  - Saving the shape with Height 0.5 moved the item's asset 0700388c → 2063ee49 in ~4 s. The re-downloaded asset read
    0.5. Closing bumped the COF 27686 → 27687, `BakeAccepted` and then `SimulatorConfirmed`.
  - Saving Height −0.02 back gave asset 782c4be6 and COF 27688, again confirmed.
  - The skin (copy-only) offered only Save As. Closing without saving reverted the preview.
- Tests:
  - `SecondLifeWearableTests`: terse weights, the full write and round trip, clothing slot defaults, the type tables;
  - `AppearanceEditorTests`: sections, slider order and labels, sex filtering, colour section, the geometry/texture
    split, the dirty/revert/save flow, no-modify Save As;
  - protocol tests: legacy uploads hash the secure session, and login parses `secure_session_id`.
- Also fixed: the inventory "worn as" label named type 9 skirt and type 12 underskirt; they are gloves and skirt.
- **Follow-up the same day:**
  - **Per-region recompose.** A colour or alpha edit recomposes only the layer sets that read the param, directly,
    through a global colour or through a driven param (`SecondLifeWearableCompositor.RegionsAffectedBy`, cached per
    definition; `LLTexLayerSet::requestUpdate` invalidates per layer set too). The regions it does compose run in
    parallel. The apply step merges them into the avatar's current composite.
    - Live skin Pigment now recomposes 3 of 6 regions in 51–89 ms, against 160–240 ms before, with apply ~2 ms.
    - Hair and eyes kept their textures (`agent-temp/ap1/pigment-partial.png`).
  - **Fabric colour swatch.** The Color section shows a swatch plus a `#RRGGBB` box. It writes the three
    `teToColorParams` weights directly (`LLWearable::setClothesColor`, llwearable.cpp:713-723) as one edit and one
    preview pass. The swatch brush is recoloured in place.
  - **Female/Male choice** on a modifiable shape (`onCommitSexChange`, llpaneleditwearable.cpp:945-979). It sets param
    80 on the shape, rebuilds the sex-filtered sliders and previews geometry plus every region. The compositor takes
    the pending sex.
    - Live: the male preview took compose 63 ms and apply 4 ms (`male-preview.png`).
    - Closing without saving restored the female shape (`reverted.png`).
- **Texture pickers (same day).** A Textures section lists each slot's picker in panel order (`SecondLifeWearableEditing.TexturePickers`:
  WearableEntry texture lists plus PickerControlEntry labels, defaults and allow-none, llpaneleditwearable.cpp:230-246,
  354-387). Each row has:
  - a UUID box, Pick… (inventory texture picker), Local…, Default and None. IMG_DEFAULT and None store
    IMG_DEFAULT_AVATAR, as in `onTexturePickerCommit`;
  - on alpha slots, an Invisible checkbox (`onInvisibleAlphaCheck`). Checking it remembers the slot's texture;
    unchecking restores it, or UIImgDefaultAlphaUUID. Unchecking a slot that was not invisible does nothing.

  How the preview works:
  - A picked texture is fetched (prioritized) by `EnsureEditTexturesAsync` before the network-free `Recompose`.
  - Only the regions using the slot recompose (`RegionsAffectedBy` takes slots too).
  - A local file previews, and its id follows the file when it is saved again
    (`ReplaceTextureId`, `LLLocalBitmap::updateUserLayers`, lllocalbitmaps.cpp:596). This was the last part of LT2.
  - **Deliberate divergence:** Save and Save As stay disabled while a local id is pending. The official would store a
    client-only id that no one else can fetch.

  Live Ahern: a library plywood texture on skin Upper Body took fetch 24–221 ms, compose 27–44 ms and apply ~1 ms
  over 1 region. A local file (`after.png`) composed into the upper body, with Save As disabled. Checked from the new
  `dump` output (`agent-temp/ap1/dump2-*`).
- **Compositor morph-mask fix (found by the texture pickers).** `BuildAlphaMask` started additive masks at 1, so an
  additive alpha param never restricted its layer. When every skip_if_zero param was at weight 0, it returned "no
  mask", so the layer covered the whole region. The official clears the mask to 0 unless the first param multiplies,
  and adds each rendered param (`LLTexLayer::renderMorphMasks`, lltexlayer.cpp:1317-1350;
  `LLTexLayerParamAlpha::getSkip`, lltexlayerparams.cpp:234-259).
  - The visible symptom: the skin's "Nail Polish" layer (param 710 at 0) flooded the whole upper body with the polish
    pink, burying body paint and tattoos.
  - Live, the upper body went from a flat 255,187,200 to skin tone with its detail layers.
  - Test: `SkinBodyPaintTexturePaintsTheUpperBody`.
- **Create & wear, Take Off (same day).**
  - "New [type] / Create & wear" builds `SecondLifeWearable.CreateNew` (`createNewWearable`, llwearablelist.cpp:254-284):
    the "New …" name, defaults for every param and slot, and permissions created and owned by the agent with masks
    PERM_ALL / PERM_ALL / 0 / 0 / MOVE|TRANSFER.
  - `InventoryClient.CreateWearableAsync` does the legacy upload, then `CreateInventoryItem` in the Body Parts or
    Clothing system folder (inv type 18, subtype = type, next-owner mask 0x8E000 =
    `getNextOwnerPerms("Wearables")` defaults), then a readback.
  - The viewer wears the new item (body parts replace, clothing adds; `wear_and_edit_cb`) and selects it.
  - Take Off removes a clothing item's outfit link. Body parts can only be replaced.
  - Live Ahern: a New Tattoo was created and worn in 5 s (COF 27689, BakeAccepted). Its 659-byte asset read back with
    12 params. Take Off gave COF 27690, and the test item was then purged.
  - Tests: protocol `WearableSaveStoresALegacyBodyPartAssetAndPatchesTheItemHash`,
    `WearableSaveRefusesANoModifyItemBeforeUploading`,
    `CreateWearableUploadsThenCreatesAWearableItemWithTheDefaultNextOwnerMask` (these are also the first protocol tests
    for the earlier wearable save); viewer `NewWearablesWriteDefaultsAndOwnerPermissions`,
    `CreateWearsAndSelectsTheNewWearable`.
- **Customize camera (same day).**
  - Opening the editor stands a seated avatar up and starts `ANIM_AGENT_CUSTOMIZE` ("turn_180"), so the avatar faces
    the camera (`changeCameraToCustomizeAvatar`, llagentcamera.cpp:2512-2580).
  - Showing a wearable frames its first subpart. Expanding a section frames that subpart (`changeCamera`,
    llpaneleditwearable.cpp:1289-1349), using the `SubpartEntry` joint, target offset and camera offset table
    (:262-306) as `LLMorphView::updateCamera` does (llmorphview.cpp:128-153). Both offsets are turned by the root
    rotation; the camera glides over the zoom transition. Physics never moves the camera (`getDisableCameraSwitch`).
  - Closing stops ANIM_AGENT_CUSTOMIZE, starts `ANIM_AGENT_CUSTOMIZE_DONE` (llagent.cpp:2378-2383) and resets the
    camera to follow.
  - Live Ahern: the body, nose and legs framings were captured with the avatar turned to face the camera. The eye and
    pelvis horizontal distance was 2.55 m, matching the (-2.5, 0.5) offset. Closing returned the follow camera with no
    animation request failures.
  - While customizing, focused zoom is clamped to `APPEARANCE_MIN_ZOOM` 0.39 to `APPEARANCE_MAX_ZOOM` 8 m
    (llagentcamera.cpp:94-95, 999, 1061-1063). The clamp clears when the editor closes.
  - Tests: `CustomizeCameraFramesTheFirstSubpartAndFollowsExpandedSections`,
    `CustomizeZoomStaysWithinTheAppearanceRange`.
- **Collapsed-tail compose cache (same day).**
  - Every compositing step is a per-pixel affine map of (rgb, alpha): an "over" blend is S·a + x·(1−a), a
    replace is S + 0·x, alpha masks and fills scale or set alpha. A chain of such maps is one map: an offset and
    a factor per pixel.
  - `SecondLifeComposeCache` (per editing session, per region) works as follows:
    - It compares each op's exact inputs (resolved colour, effective alpha weights, texture references) with
      the last compose.
    - The changed range bounds the edit. It keeps the pixels from below that range, and collapses the ops above
      it into the map (4 values + 2 factors per pixel).
    - The next step of the same slider copies the snapshot, renders only the edited layers and applies the map
      in one pass.
    - The visibility/alpha pass is the last op, so an alpha-texture edit re-renders only that pass.
  - Region alpha masks now come from `ArrayPool`, not one LOH array per layer per compose. The float-to-byte
    conversion is vectorised: 0.82 against 4.96 ms per 512² region, bit-identical.
  - Offline (512², 10-step averages): Pigment over 3 regions 29.6 → 12.1 ms, Lipstick 18.8 → 5.6 ms.
  - Live Ahern skin Pigment drag:
    - the first full compose was 43 ms and the seeding step 37 ms;
    - later steps took 9–16 ms (cache hits 18, seeds 3), against 51–89 ms before this change;
    - one 107 ms step was a GC or thread-pool outlier.
  - Test: `CachedComposeMatchesTheFullComposeAcrossEditsAndReusesTheCollapsedTail` (±1 byte, reassociated float
    products).
- **Texture picker swatches (same day).**
  - Each picker row shows a 48 px swatch of its texture, like the official texture picker control.
  - Grid textures decode at 64 px through the shared UI texture cache, which discards JPEG2000 levels. Local
    textures decode from their file.
  - A later pick on the row wins over a slower earlier load.
  - Live Ahern: the skin, hair, eyes and alpha rows all showed swatches (64×64; IMG_INVISIBLE is 32×32).
  - Diagnostics: `textures[].thumbnail`.
- **Colour picker (same day).** A `LLFloaterColorPicker` port opens from a colour section's "Pick…":
  - A 256² hue/saturation image at luminance 0.5 (`createUI`), built once and shared. A luminance strip with a
    marker: a three-stop gradient is exact, because `hslToRgb` is linear in L on each half.
  - RGB 0-255, HSL 0-360/0-100/0-100 and hex fields, plus original and current swatches.
  - The 16×4 palette: ColorPaletteEntry01-32 from colors.xml, and 32 user slots persisted as
    `ColorPaletteCustom`.
  - "Apply now" (`ApplyColorImmediately`, default on). OK keeps the colour; Cancel or close restores the
    original if anything was applied.
  - Conversions follow `hslToRgb` (llfloatercolorpicker.cpp:300-337) and `LLColor3::calcHSL` (v3color.cpp:111-158).
    A grey keeps the last hue so the cross doesn't jump.
  - Live Ahern on a throwaway New Tattoo:
    - hex #3366CC previewed on the wearable at once, and Cancel restored #FFFFFF;
    - with Apply now off, palette green did not preview until OK set #00FF00;
    - a screen capture confirmed the layout;
    - the tattoo was then taken off and purged.
  - Tests: `ColorPickerViewModelTests` (conversions both ways, fields/hex/palette/apply-now, user-slot storage).
  - Diagnostics: `pickColor`, `pickerHex`, `pickerHsl`, `pickerPalette`, `pickerApplyNow`, `pickerOk`,
    `pickerCancel`, and the `colorPicker` state.
- **Pipette (same day).**
  - `WorldViewport.ArmPipette` is the transient `LLToolPipette`. The next left click, real or injected, picks a
    prim face and does nothing else. Avatars and misses report no hit (`pickCallback`, lltoolpipette.cpp:106-122).
  - The colour picker's Pipette toggle takes the face's TE colour. The texture rows' "From world" takes the
    face's texture.
  - The picker is now non-modal so world clicks reach the viewport. It cancels if the editor's selected
    wearable changes or the editor closes.
  - Live Ahern, on a throwaway tattoo:
    - picker set to #112233, then a pipette click on a cube's face 0 (TE colour FFFFFF, texture aecfa583)
      turned it #FFFFFF;
    - the slot-28 "From world" took aecfa583, with its swatch;
    - neither click selected the object.
  - Test: `PipetteArmsOnceAndAPickedFaceColourBecomesCurrent`.
  - "Copy as..." (`onCopyColor`, llfloatercolorpicker.cpp:1179-1247) copies LSL, HEX, RGB, HSL or CMYK strings to
    the clipboard. Test: `CopyFormatsFollowTheOfficialStrings` (the official comment's 71% example is really
    72% under its own `calcHSL`).
  - Diagnostics: `pickerPipette`, `texturePipette`, `pipetteArmed`, and "Pipette pick." events.
- **Test flake fixed:** the swatch built a `SolidColorBrush` in the view model. Creating an AvaloniaObject bound
  `Dispatcher.UIThread` to the test thread, and the parallel `WorldViewportSelectionTests` then failed their UI-thread
  check. The view now owns the brush and binds the `Color` struct.

## Game control preferences (JS4 part, done 2026-12-18)

- Bindings: `GamepadBindings` (`Services/GamepadBindings.cs`) ports LLGameControl's mapping model:
  - per-mode defaults from `buildDefaultModeMappings` (`llgamecontrol.cpp:713-869`), with Captive kept apart from Avatar;
  - `applyAxisMappings`/`applyButtonMappings` (`:2122-2181`): `AXIS_TRIGGERS` binds the left trigger to the negative
    half and the right trigger to the positive half; the last binding wins;
  - the cursor-over-flycam merge (`rebuildActionLookup` `:2202-2240`): flycam's mappings with only cursor's mouse
    actions on top;
  - Device Options per canonical axis (`AxisOptions::computeModifiedValue` `:1013-1021`): invert, then the dead zone
    (default 2048).
  Settings compile once into flat per-mode arrays, and the 60 Hz poll indexes them. A reference compare on
  `ViewerSettings.GameControl` triggers the recompile, so a normal poll costs one pointer check.
- Translator: `GamepadTranslator` follows `computeAgentActions` (`:2251-2516`) and `getFlycamInputs` (`:2953-3050`) over
  the table:
  - every avatar, mouse, cursor, zoom, scroll and flycam action, plus the level and edge rules;
  - a disabled mode produces nothing (`willControlAvatar`/`willControlFlycam`);
  - Zoom scales the field of view at `FOV_ZOOM_RATE` 1.2 per second; Scroll is 8 wheel clicks per second at full
    deflection (`llagent.cpp:5340-5361`);
  - ESC runs `resetToAvatarMode`.
  `GameControlStateBuilder` builds the semantic state from the same table. Each pressed button reports its action's
  default slot, and the keyboard presses whichever button its action is bound to.
- Deliberate divergence: upstream "Cursor up" carries +1 in `mouseCursorButtonBridge`, which LLAgent subtracts in
  screen space, so the pointer moves down. We follow the labels instead.
- Speed factor: the Slow..Fast slider (0.5-2):
  - scales avatar turn, and mouselook turn and look (`llagent.cpp:5310-5322`);
  - scales flycam translation, yaw, pitch and roll (`LLFlycam::setSpeedFactor`, `llflycam.cpp:54-87`);
  - the library's `SetTurnRates` now accepts 0-2.
- Allow Roll (`isFlycamRollDisallowed`, `llpanelpreferencegamecontrol.cpp:1144-1148`):
  - off by default, which drops every roll action from the flycam table;
  - when on, roll runs at 0.9 rad/s times the speed factor as the view roll;
  - Unroll levels it over 1 s with smoothstep and blocks flycam input meanwhile (`llagentcamera.cpp:3270-3300`).
- Preferences > Game control:
  - send to scripts, Allow flycam roll;
  - mode picker, per-mode enable and speed;
  - axis rows with input and Invert, button rows; picking an input frees it from other rows;
  - Restore mode defaults;
  - per-axis dead zone and invert, Restore device defaults.
  Seated keeps the avatar movement defaults that its selector does not list.
- Diagnostics:
  - `gameControlBindings` (`settings`, `reset`, `save`);
  - `preferences` (`tab`, `mode`, `save`, `close`);
  - the `gamepad` event carries `bindings`, `zoom` and `scroll`;
  - the status camera carries `rollDegrees`, `unrolling`, `flycamSpeedFactor`, `flycamAllowRoll`.
- Live (Ahern, Release):
  - defaults compiled identically;
  - Jump rebound to North gave `Up`, and South went silent;
  - avatar speed 2 with `rx` 0.4 gave turn rate 0.8;
  - flycam speed 2 with Roll CW held 1 s gave 104 degrees (expected 103);
  - a 0.5 s dolly covered 10 m;
  - Unroll passed 55 degrees at the midpoint and ended at 0;
  - the Game control page captured with the flycam rows.
  Tests: 8 new in `GamepadTranslatorTests`, plus `FlycamSpeedFactorRollAndUnrollFollowLLFlycam`.
- Gotcha: the gamepad poll acts only with the World tab selected. Run `selectWorld` on a fresh live viewer before
  injecting.
- Follow-up (same day): the flycam-only options and the data output.
  - `flycam_crosshair` (default off): a centred "+" overlay while flying (`llviewerwindow.cpp:2974-2983`).
  - `flycam_hide_cursor` (default on, `llgamecontrol.cpp:3937-3944`). Deliberate divergence: this flycam steers with
    the pointer, so the official reveal-on-move with its 5 s / 1 s re-hide (`llagentcamera.cpp:3049-3140`) becomes
    hidden while flying, or always visible when off.
  - The Home key now runs `flycam_unroll` (`key_bindings.xml:253`), gated on Allow Roll.
  - "Data sent to scripts" (the official `data_output` tab, `llpanelpreferencegamecontrol.cpp:1730-1890`): canonical
    axes and buttons, then the mode's semantic axes (`semanticAxisName`) and button slots (named by their
    default-bound action, `semanticButtonName`) of the last GameControlData sent. Rows rebuild only on a mode change;
    values refresh at 4 Hz while the section is open and on screen.
  - Live (Ahern):
    - `/ui` showed the crosshair visible and centred in flycam, and hidden after leaving;
    - with `lx` 0.5, stick up 0.8 and South held, the rows read AXIS_LEFTX 16384, AXIS_LEFTY -26214,
      BUTTON_SOUTH 1, AXIS_STRAFE -16384, AXIS_ADVANCE 26214, AXIS_RISE 32767 and Jump 1;
    - the status line read "region accepts game control; sending".
  - Tests: `DataOutputListsCanonicalThenSemanticRowsOfTheSentState`,
    `FlycamCrosshairAndHideCursorRoundTripWithOfficialDefaults`. The `preferences` action gained `dataOutput:true`.

## Camera fixes and neighbour avatars (CM1-CM5, AV1, done 2026-12-18)

User-reported items, live verified in Ahern on the Release build.

- **CM1. Mouselook pitch.** `LookMouselook` now subtracts the screen delta (mouse down looks down), like the
  official mouselook with `InvertMouse` off. Third-person orbit and flycam keep the inversion the user asked for
  earlier. New `mouselookLook` diagnostics action (`deltaX`/`deltaY`, +y down) runs the real path. Live: +60 px gave
  0 to -8.6 degrees, and -120 px gave -8.6 to +8.6 degrees.
- **CM2. First-person eye height.** The eye is the posed `mEyeLeft` joint above the presented root (`mHeadOffset`,
  `llvoavatar.cpp:5100-5119`, added in `llagentcamera.cpp:1862-1898`). It is read from the published skin-frame
  pose, smoothed at 20 Hz, and falls back to the default skeleton's 0.7 m. It replaced a head-attachment
  measurement and a 1.65 m default. Live: the eye sits 0.71 m above the root.
- **CM3. Third-person default angle.** `CameraOffsetRearView` is measured from `mThirdPersonHeadOffset` (0, 0, 1),
  and the focus offset from the root (`llagentcamera.cpp:149, 1854, 1994`). Leaving that out put the eye 0.25 m
  below the focus, looking up. The preset elevation went from -3.6 to +10.6 degrees. Live: eye +1.75 m, focus
  +1.0 m, looking down.
  - Camera tests that assumed a level view were updated: roll, flycam yaw by heading, and boom distance.
- **CM4. Wheel on a focus point.** The Shift/Ctrl wheel offset tweaks apply only while following the avatar
  (`llagentcamera.cpp:2184`). On a clicked focus the wheel zooms toward that point. Live: eye-to-focus went
  2.96 to 2.49 (+1) to 3.52 m (-2), with the focus kept.
- **CM5. Focus glide.** `WorldCamera` ports `startCameraAnimation`/`updateCamera` (`llagentcamera.cpp:2622-2629,
  1415-1452`): eye and focus lerp from the on-screen pose to the new target over ZoomTime 0.4 s with `llsmoothstep`.
  - It runs on `FocusAt`, `FrameAt`, a return to the avatar and `ResetView`.
  - It is skipped in flycam and mouselook, and cancelled by teleport-size jumps.
  - `IsTransitioning` is in the `/status` camera block.
  - Live: the focus moved 7.28 → 8.10 → 10.23 → 11.20 → 11.28 m over about 0.45 s with the eye fixed; reset
    glides back the same way.
- **AV1. Neighbour-region avatars missing after a crossing.** `WorldScene.TranslateAll` re-bases the scene by
  256 m, but the remote root presenter (`WorldSelfAvatarMotion`) re-based only on a new update timestamp. Avatars
  that were resting kept their old-frame roots, so their bodies and tags drew a region away.
  - The presenter now also re-bases when the sample's base position changes. The over-10 m rule then snaps it.
  - Live: 13 of 14 roots were stale after a crossing before the fix, and 0 across three crossings after it.
  - Test: `Resting_remote_root_follows_a_region_crossing_shift_without_a_new_update`.
- **Name tag anchor (found while checking CM3).** Avatars without a measured rigid head attachment, including
  self (never in the remote palette), used a fixed 1.95 m above the root, about a metre over the head. Tags now
  anchor at the published `mHead` joint plus `NAMETAG_VERT_OFFSET_WEIGHT` 0.17 × body height
  (`llvoavatar.cpp:206, 3965-3981`; body height from `computeBodySize` `:5173-5180`). The self tag also uses the
  presented self root.
- **AV2. Seated neighbours at the region origin.** A seated avatar whose seat had not streamed in (common in a
  neighbour's child-agent stream) had its seat-relative position used as a region position, which drew it near
  (-256, -256, 0). Such avatars are now parked and hidden, like `LLViewerObjectList::orphanize` hides orphans until
  the parent arrives (`llviewerobjectlist.cpp:1954-1980`; the official parent-request loop is commented out).
  - The animation pump places parked avatars once `ScenePositionResolver` can resolve the seat. It costs nothing
    while none are parked.
  - The old fallback to the last standing position is gone.
  - `/avatars` `totals.pendingSeats` shows the parked count.
  - Live at the Ahern corner: the two avatars seen at (-256, -256) earlier now sit at (-2.5, -10.3) and
    (-9.8, -4.3). There were 0 at the origin and 0 parked, before and after crossing into the SW neighbour.
- **JS4 part: flycam Orbit.** Holding the right shoulder in flycam (`llgamecontrol.cpp:841`) fixes a focal point:
  the view-centre pick (the flycam's forward ray), or 20 m ahead when nothing is hit within 512 m
  (`llagentcamera.cpp:3309-3352`).
  - While orbit is held, Truck adds into yaw and Dolly becomes a radial rate (both negated, `:3354-3367`). The eye
    is re-derived from the rotated forward axis at the scaled radius, and Boom drags the focal point
    (`llflycam.cpp:100-123, 241-273`).
  - The pick runs only on the press edge.
  - Flycam shoulders no longer act as mouse buttons, since the official flycam binds none.
  - `/status` camera shows `flycamOrbitFocus`.
  - Live through the gamepad injection: the pivot was 48.81 m ahead. One second of Truck swept the eye 50 m with the
    radius held and the focus fixed, and release cleared it.
  - Tests: `FlycamOrbitSweepsAroundAFixedFocalPointLikeLLFlycam`, `FlycamRightShoulderHoldsOrbitAndShouldersDoNotClick`.
- Gotcha: `tools/start-live-viewer.ps1` launches the **Release** build. Rebuild with `-c Release` before live checks;
  `dotnet test` only rebuilds Debug.

## GameControlData for scripts (JS4 part, done 2026-12-18)

- The deprecated `GameControlInput` (High 32, `message_template.msg:9267`) was replaced by **GameControlData**
  (High 33, NotTrusted, Zerocoded, `:9302-9534`), sent by `sendGameControlData` (`llappviewer.cpp:1369-1426`)
  only while the region advertises `GameControlEnabled` (`:5446-5453`).
- Library: `SimMessages.GameControlData` packs AgentData(agent, session, Packet, ActionMode) plus the Axes, Buttons,
  ModeAxes and ModeButtons blocks. Trailing zero axes are trimmed and zero masks are omitted. `GameControlScheduler`
  (`ClientSession.GameControl.cs`) ports the official send schedule (`llgamecontrol.cpp:550-600, 3561-3568, 4060-4081`):
  - a change pulls the deadline to now plus one simulator frame, never later than a pending deadline;
  - resends wait 100 ms, then four times longer each time;
  - the packet number wraps at 255;
  - the send floor follows SimStats LL_SIM_STAT_FPS, clamped to 1-45 Hz (`llviewermessage.cpp:3954-3958`);
  - the `SendEnabled` preference corresponds to GameControlToServer.
  The session tick sends the resends. The public API is `client.GameControl.Submit`/`SendEnabled`/`Snapshot`.
- Viewer: `GameControlStateBuilder` ports `computeSemanticState` (`:2683-2951`) with the default mappings
  (`:713-869`):
  - canonical axes are the dead-zoned pad plus the held keys at half (walk) or full (run) deflection
    (`setExternalInput` `:3054-3104`);
  - the keyboard presses the buttons bound to Jump, Crouch and the D-pad moves;
  - semantic slots are per mode: avatar/mouselook/captive, cursor (pointer motion and position, real mouse
    buttons), and flycam;
  - the mode follows `LLAgent::updateGameControlMode` (cursor, flycam, mouselook, sitting, avatar).
  State is submitted on every gamepad poll, keyboard edge and hold release.
- Diagnostics: the `gameControl` action (read-only snapshot; `send:true|false`), which the `gamepad` event also carries.
- Verification:
  - Tests: GameControlDataDropsTrailingZeroAxesAndEmptyButtonBlocks,
    GameControlScheduleSendsChangesAtOnceAndBacksOffResends, GameControlSendFloorTracksTheSimulatorFrameRate,
    GameControlDataIsSentOnlyWhereTheRegionEnablesIt, and three builder tests in GamepadTranslatorTests.
  - Live in Ahern, which advertises GameControlEnabled:
    - idle sends at 0, 0.1, 0.4, 1.6 and 6.4 s, then 25.6 s and 102.4 s;
    - an injected stick gave canonical [16384,0,-13107,...], buttons 2056, mode axes [-16384,32767,13107,0,0] and
      mode buttons 2048;
    - left trigger 0.6 plus East gave canonical 19660, rise -32767 and mode button 2;
    - with `send:false` nothing went out.
  - Not checked: a script's `game_control` event, because Ahern/Dore cannot rez scripted objects.
- Coverage: GameControlData is now Implemented (live test Missing). ViewerEffect, which was unclassified and broke
  the generator, is now Implemented and Verified (`viewer-effects`).

## Sculpted building-block type (BT1, done 2026-12-18)

- [x] **BT1. Object tab: Sculpted building-block type.** Official `LLPanelObject` (`llpanelobject.cpp:1246-1257` base
  type commit, `:1316-1319,1543-1557` MI_SCULPT volume, `:1760-1801` `sendSculpt`, `:1103-1136` mesh gating).
  - Library: `ObjectsClient.MakeSculptedAsync` sends the sculpt volume (`SculptBaseShape`: circle/circle, PathScaleY
    150) and then the sculpt entry, by default `DefaultSculptTexture` with sphere stitching.
    `SetPrimitiveKindAsync` on a sculpted prim clears the entry first and then sends the preset volume as full shape
    parameters. Custom non-preset volumes are still refused, so they are not wiped.
  - Object Edit:
    - the Object tab's Shape list has Sculpted, and a sculpted prim shows it;
    - a Features-tab Sculpt panel (visible on sculpts) has texture UUID + Pick… + Local…, stitching (Sphere, Torus,
      Plane, Cylinder; None shows as Plane), Mirror, Inside out and Apply sculpt;
    - mesh locks the base type, map, stitching and Mirror; only Inside out stays editable.
  - Tests: `SculptedPrimitiveKindChangeClearsTheSculptThenSendsThePresetVolume` (ExtraParams clear before the
    cylinder ObjectShape). The custom-shape refusal test kept its custom case.
  - Live: the new feature `object-sculpt-base` passed. Both bots read back the default sculpt and the 150 path scale;
    stitching 3 with mirror and invert (type 195) read back; Cube cleared the entry, confirmed by the observer.
  - LT2b part: a local sculpt id builds from its file (`WorldGeometryAssetService` local branch; `DecodeSculptMap`
    decodes non-JPEG2000 bytes with `LocalImageDecoder`, bottom-up like grid maps). Test:
    `LocalSculptMapsDecodeBottomUpLikeGridMaps`.
  - LT2b, local sculpt reload: on a local file change, `ReloadLocalTextureIds` drops the retired ids from the
    geometry cache (`WorldGeometryAssetService.Forget`) and rebuilds every scene object built from them
    (`WorldScene.CollectObjectsWithGeometry`, then `LoadRenderGeometryAsync`). That is a full walk only on the rare
    file-change event; `ApplyGeometry` swaps the map in place. Test: `CollectObjectsWithGeometryFindsOnlyTheNamedAssets`.
    New diagnostics action `sculpt` (make, texture/type, kind; records sculpt readback and built map size). Live
    sculpt reload was not run: Dore refused the rez, and the build-enabled smoke location (Sandbox Island) is
    outside the Ahern/Dore rule pending the user's answer.
  - The last LT2 piece, local textures on wearable layers, waits on an appearance editor (AP1).

## Local textures on every channel (LT2, done 2026-12-18)

- [x] **LT2. Local textures on the remaining channels.** Official `replaceIDs` (`lllocalbitmaps.cpp:393-440`) swaps
  the id on diffuse, normal and specular faces, light textures and GLTF materials. Apart from the diffuse
  `sendTEUpdate`, those are render-state changes (`setTENormalMap`, `setTESpecularMap`, `updateGLTFMaterials`).
  - `LocalTextureRegistry` keeps a changed file's earlier world ids mapped to the unit (`RetiredIds`), so every id
    the file ever had resolves to the current file. After removal, all of them are reported by `IsRemoved`.
  - On each change or removal, `MainViewModel.ReloadLocalTextureIds` drops the unit's ids from the scene
    (`WorldScene.ForgetTexture`) and the fetch cache (`WorldTextureAssetService.Forget`). The missing-texture sweep
    then reloads whatever still names them, on any face, owner or channel (diffuse, legacy normal/specular, PBR maps,
    light projectors). There is no object scan and no per-frame cost; the owned-prim ObjectImage swap from LT1 still
    runs.
  - IMG_DEFAULT (`d2114404…`) is a viewer-made image that is not on the asset service. The texture service now
    returns the official solid 0x7f grey (`llviewertexture.cpp:384-410`), keyed by the requested id, for it and for
    every id of a removed unit. It used to 404 and leave the face untextured.
  - Live check (`/texture` pixel readback):
    - `id1`: red 64² before the edit;
    - the same `id1` after the file was edited: blue 32²;
    - after removal: grey 127, 8²;
    - IMG_DEFAULT: grey 127.
  - Tests: `LocalTextureTests` cover retired-id resolution and removed-id reporting.
  - The Object Edit PBR tab has a Local… button on each texture slot (base colour, normal, metallic-roughness,
    emissive), like the official texture picker's local tab.
    UI Automation in a live Edit window found all four buttons, enabled.
  - No official refusal of local ids when saving materials was found; only the environment editor blocks them
    (`WLLocalTexture*` notifications).
  - Sculpt maps and wearable rebakes moved to LT2b.

## Own-avatar collision sounds (user report, done 2026-12-18)

- [x] **CS1. Are collision sounds played when our own avatar hits objects or terrain?** Yes.
  - The simulator sends them as SoundTrigger with owner = object = the agent. The library applies the official
    `process_sound_trigger` filters (`ClientSession.Sounds.cs`): parcel local audio, owner/object/parent mutes,
    maturity. The view model adds the gesture and EnableCollisionSounds gates.
  - Live Ahern (Welcome Area, sound-local parcel containing the agent):
    - six collision triggers: `dce5fdd4…` and `be582e5d…`, gain 0.8-2.7;
    - four at login, dropped while the settling cover muted the engine (the official mutes while the progress view
      shows, `llvieweraudio.cpp:439-440`);
    - two from walking into a wall, played (engine `triggered` 2).
  - Added a `sound-trigger` diagnostics event for collision sounds and the agent's own triggers, with
    played/dropped reason (`gesture-sounds-off`, `collision-sounds-off`, `no-scene-position`,
    `engine-muted-or-full`).
  - If collisions still sound missing, check the first seconds after login or teleport (muted by design) and the
    Sound effects level.

## Gamepad modes and analog rates (official-source scan round 11, done 2026-12-18)

- [x] **JS2. Gamepad: analog turn/look rates and the remaining modes.** Official `LLAgent::applyExternalActions`
  (`llagent.cpp:5075-5370`), `updateGameControlMode` (`:5032`), `LLAgentCamera::updateFlycam` (`:3233`),
  `LLFlycam` (`llflycam.cpp`), and the default mappings (`llgamecontrol.cpp:713-869`).
  - Library: `MovementClient.SetTurnRates(yaw, pitch)` scales held TurnLeft/Right and LookUp/Down as a fraction of
    YAW_RATE/PITCH_RATE 90 degrees/s (`llagent.cpp:2053-2062`), in both the tick and `PredictHeading`. Test
    `AnalogTurnRateScalesTheHeldYaw`.
  - Translator: the raw 2048 dead zone (`computeModifiedValue`); per-mode bindings.
    - Avatar/captive as JS1, with Select toggling cursor mode.
    - Mouselook adds the shoulders as left/right mouse buttons.
    - Cursor: the left stick moves the pointer.
    - Flycam: truck/dolly/pan inverted, tilt, boom on the triggers, South zoom out, North zoom in.
    - Mode order: cursor, flycam, mouselook, avatar.
  - Turn/look speed follows the stick deflection (moveYaw(|amplitude|), speed factor 1.0). A held key wins with the
    full rate.
  - Flycam (`WorldCamera.ApplyFlycamInput(input, WorldFlycamAxes, dt)`):
    - analog channels add to the held keys and are clamped to [-1, 1];
    - per-channel 10 m/s with no normalization (diagonals are faster, as upstream);
    - yaw 0.9 and pitch 0.75 rad/s scaled by view / 60 degrees;
    - zoom over (175-5) degrees per 5 s;
    - frame time capped at 0.2 s (`MAX_DELTA_TIME`).
    These apply to the keyboard flycam too. The old test integrated 1 s in one step and now uses 0.2 s frames.
  - Cursor mode moves the real pointer at 1200 px/s (DIP-scaled), clamped to the window. Simulated clicks are real
    `mouse_event` input at the cursor. Presses need the viewer in the foreground; releases always go out.
  - Tests: `GamepadTranslatorTests` (8), `FlycamAnalogChannelsAddToKeysAndFollowLLFlycam`.
  - Live Ahern (injected):
    - flycam half dolly: 5.0 m in 1 s;
    - boom: 5.2 m in 0.5 s;
    - zoom: 60 to 42.4 degrees in 0.5 s (official 17 degrees);
    - pan: 37 degrees in 1 s at 42.4 degrees FOV (expected 36.4);
    - tilt: 15.2 degrees in 0.5 s (expected 15.2);
    - cursor mode: pointer +168 px in 0.3 s at half deflection, avatar not moving.
    The simulated right click was suppressed because the window had lost focus. That is the safety gate; the live
    click check is open in JS4.
  - Divergences:
    - Entering cursor mode exits mouselook, because our mouselook recentres the cursor.
    - The fixture cannot test it (the gamepad needs a connected session).

## Gamepad avatar control (official-source scan round 11, done 2026-12-18)

- [x] **JS1. Gamepad movement.** The todo pointed at `llviewerjoystick.cpp`. The current official viewer routes generic
  gamepads through `LLGameControl` (SDL3, `llgamecontrol.cpp`); `LLViewerJoystick` is now 3Dconnexion-only (see JS3).
  Ported the avatar mode over XInput, a Windows system DLL with no package.
  - `Services/GamepadInput.cs`:
    - `XInputGamepad` reads connected slots and probes empty ones at most every 2 s. It converts to SDL's canonical
      layout: +Y down, triggers 0-32767.
    - `GamepadTranslator` uses the default avatar mappings (`buildDefaultModeMappings`, `:713`):
      - left X strafe and left Y advance (inverted), right X turn (inverted), right Y look, triggers fly up/down;
      - 1/8 deflection threshold (`AXIS_THRESHOLD`);
      - South jump, East crouch, D-pad movement;
      - West toggle sit, Start toggle mouselook, right stick toggle flycam, each on the press edge;
      - analog running engages above 90 % and releases below 70 %.
  - `MainWindow.Gamepad.cs`:
    - polls at 60 Hz while a controller is connected and every 500 ms otherwise;
    - gamepad controls merge with the keyboard holds without releasing keys;
    - held Jump takes off after 0.5 s (AutomaticFly);
    - running follows the hysteresis only while a ground-movement control is held, so the run state is kept after
      release, as in the official;
    - active only with window focus, on the World tab.
  - Diagnostics: `gamepad` action injects samples through the same path.
  - Tests: `GamepadTranslatorTests` (5).
  - Live Ahern (injected; no physical controller here):
    - stick 0.6: Forward held, about 9 m walked in 4 s, not running;
    - full stick: running engaged;
    - held South: automatic fly after 0.5 s;
    - Start: mouselook on/off; right stick: flycam on/off.
    - Note: the 3 s full-stick run crossed into the neighbour Bonifacio. Nothing was touched there and the avatar
      was teleported straight back. Keep injected runs short.
  - Divergences:
    - XInput instead of SDL: no Home button and no non-XInput pads.
    - Turn/look use the keyboard rate rather than the analog amplitude.
    - Flycam, mouselook clicks, cursor mode and `GameControlInput` are JS2.

## Auto-replace (official-source scan round 9, done 2026-12-18)

- [x] **AR1. Auto-replace.** `LLAutoReplace::autoreplaceCallback` (`llautoreplace.cpp:35-91`) after a typed character
  (`LLTextEditor::addChar`, `lltexteditor.cpp:1246`): when the character before the caret is a space that follows a
  word (letters, digits, '_'), the word is looked up case-sensitively in the lists in priority order, first list wins
  (`replaceWord`, :679). Off by default (`AutoReplace` setting). Defaults are the official `autoreplace.xml`
  (Abbreviations 28, Spelling Corrections 4128) as an embedded resource, loaded lazily on first use; user lists save as
  the same LLSD array in `autoreplace.xml` beside the viewer settings. `AutoReplaceSettings` (`AutoReplaceTests`, 5),
  a bubble `TextInput` handler on the chat composer (nearby chat and IMs) and the world chat bar, Preferences > Chat
  "Auto-replace while typing" with a Lists... button, and `AutoReplaceWindow` (lists with import/export/new/delete/
  up/down and rename, keywords, keyword/replacement editor; edits a copy, Save/Cancel as the official floater).
  Fixture (`agent-temp/ar1/fixture.ps1`, `worldbar.ps1`, new `typeText` action): off "ok brb " unchanged; on "ok brb
  then" -> "ok be right back then" (caret 21); "BRB recieve " -> "BRB receive " (case-sensitive, spelling list);
  a saved custom list ranks first ("zq " -> "zebra quartet "); world chat bar "hi btw " -> "hi by the way ".

## Lag meter (official-source scan round 9, done 2026-12-18)

- [x] **LG1. Lag meter.** `LLFloaterLagMeter::determineClient/Network/Server` (`llfloaterlagmeter.cpp:150-300`)
  with the `floater_lagmeter.xml` thresholds (client 10/15 fps, loss 10/5 %, ping 600/300 ms, simulator 20/30 fps)
  and messages. Library: ping round trip and inbound loss accounting (`ReliableCircuit`, `CircuitLossTracker`,
  `DiagnosticsClient.GetCircuitHealth`, 4 Hz snapshot; `CircuitLossTrackerTests`). Viewer: `LagMeter.Evaluate`
  (`LagMeterTests`), the window (View panel "Lag meter", 1 s refresh only while open, text set only on change), the
  client frame time from the viewport's last 60 intervals, the latest SimStats for the server row. Deliberate
  divergence: the official parses `server_single_process_max_time_ms` (20) as seconds (`:93`), so its per-process
  server causes never fire; ours uses 20 ms. Live Ahern (`agent-temp/standik/lagmeter.ps1`): all three rows Normal,
  ping 104 ms (averaged 141-181 ms), frame 17-21 ms. The first run reported 12-14 % loss (87 of 629 packets), all in
  the login burst: our sockets used the OS default buffers instead of the official SO_RCVBUF 800000/SO_SNDBUF 200000
  (`net.cpp:79-80`); with those set the same run lost 0. Two library robustness fixes came out of this round: a
  `TimeSpan.MinValue` sentinel overflowed in the session tick and hung the connect, and any handler exception in
  the session loop now fails the session ("SessionFault") instead of leaving connect callers waiting.

## Personal lighting (official-source scan round 9, done 2026-12-18)

- [x] **PL1. Personal lighting.** `LLFloaterEnvironmentAdjust` (`llfloaterenvironmentadjust.cpp`) clones the sky
  showing now into ENV_LOCAL (`captureCurrentEnvironment`, `:214-246`), which outranks experience, parcel and region
  environments and persists until Reset (`clearEnvironment(ENV_LOCAL)`); its controls write the sky setters with
  the floater scales (ambient/sun ×3, blue horizon/density ×2, glow `((2 - size) * 20, 0, focus * -5)`, sun/moon
  rotation from azimuth/elevation, `:258-470`; `LLVirtualTrackball::getAzimuthAndElevation`,
  `llvirtualtrackball.cpp:352-385`). Ours: `WorldPersonalSky` captures the blended LLSD sky frame for the current day
  position and altitude track (reals/arrays lerp, `*_rotation` slerp, legacy_haze recursion) and implements the
  floater fields (`Fields`, `Get`, `Set`, writing legacy values into `legacy_haze`); `MainViewModel.PersonalLighting`
  layers it first in `ApplyEnvironmentSelection` (source `personal`), cleared at session end. Renderer cost: an
  edit replaces only the sky document and re-resolves the lighting sample (no transition, texture queue or geometry
  work); reflection probes are marked stale once, 250 ms after the last edit, not per tick. Window: View panel
  "Personal lighting", one slider per control (colour swatches as R/G/B sliders, trackballs as azimuth/elevation;
  cloud map and water normal pickers not offered), Reset (no confirmation prompt, unlike the official
  `PersonalSettingsConfirmReset`). Water stays live from the region rather than frozen. Tests:
  `WorldPersonalSkyTests`. Live Ahern (`agent-temp/pl1/live.ps1`): capture left the sun unchanged
  (-0.34,0,-0.94), edits to elevation 6/azimuth 250 and a warm sun gave sun direction (-0.34,0.93,0.10) and sunlight
  (3.0,1.2,0.45) with a visibly warm low-sun scene; reset returned source `region`. A 60-edit drag cost 0.19-0.38 ms
  per edit on the UI thread; render time during the drag 7.68 ms avg vs 7.73 idle, 9.06 ms avg for the second after
  (the single probe recapture). The fixture has no environment document, so capture is unavailable there.

## Avatar display exceptions (official-source scan round 9, done 2026-12-18)

- [x] **AV1. Avatar render exceptions list.** `LLFloaterAvatarRenderSettings::updateList`
  (`llfloateravatarrendersettings.cpp:126-246`) lists every resident in `LLRenderMuteList` with "Never"/"Always"
  (`floater_avatar_render_settings.xml`), right-click "Always full detail", "Never full detail", "Remove from
  exceptions" (`menu_avatar_rendering_settings.xml`) and "Add someone..." through the avatar picker. Ours:
  `AvatarRenderSettingsWindow` (People and world, "Display exceptions") over the persisted
  `ViewerSettings.WorldAvatarRenderModes`, names through the resident name cache, the same right-click actions via
  `SetAvatarRenderMode` (so jelly/complexity state updates as from the avatar menu) and an Add someone search
  (AvatarPickerSearch, "Display Name (username)" rows) with Always/Never buttons. The list rebuilds only when the
  override map changes. Live Ahern (`agent-temp/standik/renderex.ps1`): search "nopbot" found the resident, set
  Never → row "Never", Always → "Always", default → removed and the settings file back to empty.

## Script info (official-source scan round 9, done 2026-12-18)

- [x] **SL1. Script info.** `LLFloaterScriptLimits` (`llfloaterscriptlimits.cpp:159-640`) resolves the parcel id,
  POSTs LandResources, then GETs the ScriptResourceSummary and ScriptResourceDetails documents in parallel; the
  summary finds the memory/urls rows by type (`setRegionSummary`, `:573-640`) and formats
  `ScriptLimitsMemoryUsed`/`...Simple` and `ScriptLimitsURLsUsed`; details list per parcel objects with size (kb),
  URLs, name, owner (`owner_name` or the avatar/group name cache), parcel and `<x, y, z>` location
  (`setRegionDetails`, `:396-570`); Highlight tracks the location (`showBeacon`, `:791-812`). Attachment scripts
  moved to `LLFloaterMyScripts` (`llfloatermyscripts.cpp:70-260`), whose location keys go through
  `LLTrans::getString`. Ours: library `ParcelClient.GetLandScriptResourcesAsync` returns typed totals and rows
  (`ClientSession.LandScriptResources.cs`, `LandScriptResourcesTests`); `ScriptInfoWindow` has Parcel and My avatar
  tabs, loads only on open or Refresh List (Refresh disabled while in flight), Highlight drops a labelled debug
  beacon; `AttachmentLocationNames` carries the official ATTACH_* strings. Object Return is not offered (it mutates
  land). Live Ahern (`agent-temp/standik/scriptinfo.ps1`): parcel "Memory used: 4736 kb", "URLs used: 0 out of
  22500; 22500 available", no details document for a parcel we do not own (the window shows the official
  "You do not have permission to examine this parcel"); My avatar listed 4 scripted attachments with 448 kb,
  "0 out of 38" URLs and official location names (Right Hand, HUD Center 2, HUD Bottom Right).

## Bumps, pushes and hits (official-source scan round 9, done 2026-12-18)

- [x] **BU1. Bumps, pushes and hits.** `LLFloaterBump` (`llfloaterbump.cpp:99-170`) lists `gMeanCollisionList`:
  `process_mean_collision_alert_message` (`llviewermessage.cpp:5434-5490`) updates the time/magnitude of an
  existing perpetrator+type row in place and pushes new pairs to the front; the list keeps 20
  (`mean_name_callback`, `:5414`); rows without a resolved name are skipped (`LLFloaterBump::add`); text comes from
  `floater_bumps.xml` ("[TIME]  [NAME] bumped you", pushed you with a script, hit you with an object / scripted
  object / physical object) with an SLT `hour:min:second` timestamp; "None detected" when empty. Ours:
  `CollisionHistory` (same merge, cap and strings, Pacific-time stamp), `MainViewModel.Bumps.cs` (names through the
  resident name cache, cleared at session end), `BumpsWindow` (opens without focus, rebuilds at most once a second
  only on revision change, resident menu on right-click, profile on double-click) and a "Bumps" button in People and
  world. Tests: `CollisionHistoryTests`. Live Ahern (`agent-temp/standik/bump2.ps1`): injected bump 4, bump 7, push
  and an unknown-id physical hit gave three rows, newest first, the repeat bump merged to magnitude 7, the known
  resident named ("Elyxar (elyxar) bumped you"), the unknown id held back. A peer bot running through the viewer
  avatar five times (`gui-peer-bump`, `agent-temp/standik/bump.ps1`) first showed nothing, because
  `SlSessionService` never subscribed `CollisionAlertEvent` (fixed in round 10). With the subscription the same
  run gives real "Collision alert" rows (type 1, bump) from the simulator (`agent-temp/au1/live.ps1`).

## Hover height (official-source scan round 9, done 2026-12-18)

- [x] **HH1. Hover height.** `LLFloaterHoverHeight` (`llfloaterhoverheight.cpp:42-125`) is a slider over
  `MIN_HOVER_Z`..`MAX_HOVER_Z` (-3..3 m, `llvoavatar.cpp:128-129`) that previews the offset on the local avatar while
  dragging and saves `AvatarHoverOffsetZ` (sent through AgentPreferences) on release; it is disabled unless the
  region's simulator features allow hover height. Ours: a "Hover height" slider in the View panel
  (`MainViewModel.HoverHeight.cs`) previews through the existing self hover path and sends once, 400 ms after the
  last change (no per-tick sends while dragging); `CanEditHoverHeight` follows `AvatarHoverHeightEnabled` from the
  world timer (one dictionary read, raised only on change); server hover updates move the slider. Live Ahern
  (`agent-temp/standik/hover.ps1`, `hover2.ps1`): two slider changes (0.5, 0.8) produced one send (0.8), the self
  avatar's rendered hover went 0 → 0.8, and resetting to 0 sent 0. Peer propagation of the same AgentPreferences
  call was verified in the AgentPreferences round.

## Create landmark here (official-source scan round 9, done 2026-12-18)

- [x] **LM1. Create landmark here.** `LLLandmarkActions::createLandmarkHere` (`lllandmarkactions.cpp:305-341`)
  creates an `AT_LANDMARK`/`IT_LANDMARK` item with a full next-owner mask in the Landmarks folder, named with
  `LOCATION_FORMAT_LANDMARK` and described with `LOCATION_FORMAT_FULL` (`llagentui.cpp:78-188`: position rounded to
  whole metres, then to 2 m above 1.5 m/s and 4 m above 6 m/s; " - General/Moderate/Adult" from the region
  access). Ours: "Landmark here" in People and world (`MainViewModel.Landmarks.cs`, `CreateItemAsync`); the
  `landmark` diagnostics action creates one or teleports with an item (the request carries the landmark's asset id,
  as `LLAgent::teleportViaLandmark` does). Divergence: the official floater creates the item on open and then
  offers name/description/folder editing; ours creates it directly and it is edited from inventory. Tests:
  `LandmarkLocationTests` (3). Live (`agent-temp/standik/landmark.ps1`): in Ahern it created "Ahern Welcome Area -
  Protected Land" / "Ahern Welcome Area - Protected Land, Ahern (8, 10, 41) - General" in the Landmarks folder; from
  Dore the landmark teleport (asset f38c3fe2…) landed back on that parcel and the history row was added; the test
  item was purged afterwards.

## Teleport history (official-source scan round 8, done 2026-12-18)

- [x] **TH1. Teleport history.** `LLTeleportHistoryStorage` (`llteleporthistorystorage.cpp`) keeps one row per
  arrival (title, global position, date) in `teleport_history.txt` per account (one LLSD notation map per line),
  replaces an existing row with the same title within 5 m (`compareByTitleAndGlobalPos`, `:114-138`, keeping the
  old position so repeated history teleports do not climb), keeps rows sorted by date, and the Places panel lists
  them with teleport, show-on-map and copy-SLurl actions (`llpanelteleporthistory.cpp`). Ours:
  `TeleportHistoryStore` (same file name and line format, 5 m same-title dedupe, date order, atomic `.tmp` save on a
  chained background task) and `MainViewModel.TeleportHistory.cs`: an arrival starts on login, teleport or local
  teleport, captures the position on the first world tick in that region, and commits with the title
  "Parcel, Region" once a parcel for that region arrives (15 s cap, then "Region"). `TeleportHistoryWindow`
  (People and world → "Teleport history") filters rows and offers Teleport (region handle + local position),
  Show on map, Copy SLurl, Remove and Clear (confirmed). Tests: `TeleportHistoryStoreTests` (4). Not implemented:
  the in-session back/forward list (`llteleporthistory.cpp:79-213`).
- Fixed on the way: the nearby-chat history (CL1), conversation log (CL2) and teleport history loads ran before
  `PathAccountName` was set, so they read and wrote the `Viewer\unknown` folder; they now load after the account
  name is configured.
- Fixed on the way (library): after Ahern → Dore → Ahern the viewer's current parcel stayed on Dore's for over a
  minute. The promotion sent `done: true` to the departing region's event queue and dropped its grants; the return
  then got a queue that never delivered `ParcelProperties`. The client now keeps adjacent departing regions'
  grants and ack and polls them from the reopened neighbour link, sending the terminating ack only for
  non-adjacent regions (`protocol-notes.md`, region handoff). The agent parcel refresh also retries 3 s after a
  failure and records "Agent parcel refresh failed." diagnostics.
- Live: library check `parcel-after-teleport` reads the right parcel 5 s after each of Ahern → Dore → Ahern
  (failed with a timeout before); `cross-region-walk` still passes (border crossing, return teleport, walk-to
  crossing into a kept queue, no phantom crossing). Viewer (`agent-temp/standik/tpparcel.ps1`): `/parcel` shows
  "Ahern Welcome Area - Protected Land" 5 s after returning (stale for 60 s before). `tphistory.ps1`: rows
  "Ahern Welcome Area - Protected Land, Ahern" (login and history teleport) and "Protected Land, Dore", written
  to `badcoder.resident\teleport_history.txt` in the official format; after relog the matching arrival moved the
  existing row to the top instead of duplicating it.

## Object details (official-source scan round 8, done 2026-12-18)

- [x] **IN1. Inspect objects.** `LLFloaterInspect` (`llfloaterinspect.cpp:193-311`), opened by the properties
  panel's Details button (`llsidepaneltaskinfo.cpp` `onDetailsButtonClicked`; the pie "Inspect" opens the
  properties panel itself), lists every selected prim with name, owner, creator and creation date
  (`mCreationDate` microseconds since 1970), with owner/creator profile buttons. Ours: "Object details…" right
  after "Properties…" in the object menu opens `ObjectInspectWindow` for the selected roots; the view model expands
  each root to its linkset prims (seated avatars excluded) from the observed scene, reads properties with one
  batched `SelectAsync` (254 per packet) and deselects whatever was not already selected, then resolves owner and
  creator names in one call. One window, retargeted on reuse; no polling. Divergence: prims whose properties did
  not arrive show "(properties unavailable)" instead of being skipped until a later refresh. Tests in
  `WorldObjectContextMenuTests` (menu entry, date formatting). Live Ahern (`agent-temp/standik/inspect.ps1`, action
  `objectInspect`): two roots expanded to three prims ("Ceiling light", its child "Object", "Light bulb, WA
  Pavilion") with Governor Linden as owner, Ryan/Brian Linden as creators and 2006 creation dates.

## Camera view presets (official-source scan round 8, done 2026-12-18)

- [x] **CP1. Camera view presets.** The official camera floater loads `app_settings/camera/{Rear,Front,Side}.xml`:
  `CameraOffsetRearView` (-3,0,0.75) / (2.2,0,0) / (-1,0.7,0.5) and `FocusOffsetRearView` (1,0,1) / (0,0,0) /
  (1.5,0.7,1) in the agent frame (`llfloatercamerapresets.cpp`, `llfloatercamera.cpp`). Ours hard-coded the rear
  view. `WorldCameraPresets` pre-splits each preset into focus offset, unit horizontal direction, elevation and
  length (no extra per-frame trigonometry; Rear's direction is exactly (-1,0), so its pose is unchanged and
  `WorldCameraPresetTests` checks it against the old formula). Orbit, pitch and zoom act relative to the preset;
  switching resets them like the official preset switch. "Camera view" sits at the top of the World View panel,
  persisted as `CameraPreset`; diagnostics action `cameraPreset`. Live Ahern (`agent-temp/standik/preset.ps1`):
  Front showed the avatar's face, Side looked over the left shoulder, Rear restored the default.

## Region restart countdown (official-source scan round 8, done 2026-12-18)

- [x] **RR1. Region restart countdown.** Restart warnings are AlertInfo `RegionRestartMinutes`/`RegionRestartSeconds`
  with `NAME` and `MINUTES`/`SECONDS` in ExtraParams (`llviewermessage.cpp:5160-5190`). The library read
  ExtraParams as text only; it now decodes the serialized LLSD map in any encoding (`LlsdSerialized`, the
  `LLSDSerialize::deserialize` header/first-byte rules) into `SimulatorAlertInfo.Parameters`. The viewer
  (`MainViewModel.RegionRestart.cs`, `RegionRestartWindow`) posts the official notification text, opens one orange
  "Region restarting" window without taking focus (so the world keeps rendering) that counts down from a deadline,
  re-arms on a newer warning, shakes the camera with the official 0.025 s left/up/right/down pan steps decaying
  over 1.8 s (`WorldCameraShake`, applied at pose capture so the stored camera never drifts), plays UISndRestart
  (`b92a0f64-...`, downloaded once per session), and closes on a region change or on "/Region restart
  cancelled." (`llfloaterregionrestarting.cpp`). Tests `SimulatorAlertTests` (XML, notation, binary, malformed)
  and `RegionRestartTests`. Live Ahern via the `regionRestart` action (`agent-temp/standik/restart.ps1`): window
  opened with the main window still active, sound played (13,367 bytes), shake ran, countdown 125 → 121, cancel
  closed the window. A real simulator restart warning was not observed (needs estate rights).

## Conversation log (official-source scan round 7, done 2026-12-18)

- [x] **CL2. Conversation log.** `LLConversationLog` (`llconversationlog.cpp`) keeps one row per IM, group and
  conference session (name, type, last time, offline-unread) per account. Now `Services/ConversationLog.cs`:
  official `conversation.log` line format beside the transcripts (`[time] type 0 offline name| participant session
  history|`, names URI-escaped except ad-hoc, `saveToFile`/`loadFromFile` at `llconversationlog.cpp:559-690`), P2P
  session id = agent XOR resident (`LLIMMgr::computeSessionID`), non-direct rows older than 30 days purged on load
  (CHUI-325), rows created/advanced on every IM/group/conference line (`logConversation`). Writes are debounced
  (5 s) and done off the UI thread, plus a save on exit. The "Conversation log" window (People and world) lists
  rows newest first with a name filter, Open conversation, View transcript (tail of the newest transcript),
  Profile/Group, Remove and Clear (confirmation); it rebuilds at most once a second and only when the log revision
  moved. It follows our `LogChat` preference (off by default, see CL1; the official `KeepConversationLogTranscripts`
  defaults to 2). Not done: the offline-unread flag (our IM path does not mark offline delivery) and reopening an
  ended ad-hoc conference. Tests `ConversationLogTests`. Live Ahern (`agent-temp/standik/convlog.ps1`,
  `convlog-reload.ps1`): the peer's IM created the row "nopbot Resident" (Direct, session = XOR id) and
  `conversation.log` held the official line; a fresh session with logging on reloaded it. Diagnostics action
  `conversationLog`.

## Script debug output (official-source scan round 7, done 2026-12-18)

- **SD1. Other people's script errors no longer show in nearby chat.** Chat type 6 (`NearbyChatKind.Debug`) is
  dropped unless `ShowScriptErrors` (new setting, default on) is on and the agent owns the source, as
  `LLFloaterIMNearbyChatHandler::processChat` does (`newview/llfloaterimnearbychathandler.cpp:586-599`).
- **SD2. Own script errors go to the Script Debug window** (`ScriptDebugWindow`, View > Script debug) while the new
  `ScriptErrorsInWindow` setting (official `ShowScriptErrorsLocation` 1, the default) is on; off keeps them in
  nearby chat. "All" plus one entry per object labelled `name(x, y, z)`; "All" holds only the message text, as
  `LLFloaterScriptDebugOutput::addLine` appends it (`llfloaterscriptdebug.cpp:128-215`); 500 lines kept per entry.
  A new error opens the window without taking focus. Both settings are under Preferences > Chat.
- **SD3. Script error icon.** The official `script_error.j2c` (embedded, decoded with the in-tree JPEG 2000
  decoder) floats over the source object, or over the agent's avatar for a HUD attachment
  (`llviewerobject.cpp:6299-6312`). `WorldScriptErrorIcon` ports `LLHUDIcon::render` (`llhudicon.cpp:44-170`):
  1.2 × half the object's extent along the true camera up axis, pulled 1.1 drawable radii toward the camera,
  0.03 × window height, 0.4 s bounce, 15-30 m distance fade, 15 s life with a 1 s fade, restarted by a new error;
  an expired icon is recreated with a fresh bounce. It is one more quad in the name-tag/hover-text pass (no extra
  pass or program); a left click on it opens that object's tab (`lltoolpie.cpp:418-422`).
  Verified on the fixture with the new `debugChat` action: a non-owner message was dropped (`script-debug` event
  `not-owner`, no tab); two owner messages made "All" and an object tab with 2 lines each and drew the icon
  (16 DIP at the official anchor, screenshot); clicking its rectangle selected the object's tab; after the life
  nothing was drawn. `ScriptDebugTests` cover decoding, bounce, fades, anchor, camera up and the log. Live
  DEBUG_CHANNEL chat is still unverified (open item in `docs/viewer-todos.md`).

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
