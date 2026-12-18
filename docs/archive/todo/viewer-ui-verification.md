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
