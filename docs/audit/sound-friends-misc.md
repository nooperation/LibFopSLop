# Sound, friendship, animation and camera UDP parity audit

Viewer root: `D:\libs\viewer`, revision `8d33f671515dbc14cc15b10038c5afe21be0a99d` (read-only).
Library root: `C:\Users\Nop\source\repos\LibFopSLop`. Paths below are repo-relative; the per-message
notes in `docs/audit/sound-friends-misc.json` carry the implementable detail.

Scope: source-to-source trace of each LLUDP send construction or registered handler and the state the
library applies. Rendering, audio playback and camera-motion results are excluded; protocol state,
events, field mapping, validation, target region/circuit and cleanup are included. No live run was
performed.

## Result

Audited names: **22**. **FULL: 5. Deficient: 17.**

Two of the five FULL names have no in-scope library obligation. `TeleportRequest` has no viewer
send construction or handler at this revision (only the template and an unrelated IM notification
name collision); `ViewerEffect` drives rendering HUD effects only. They are FULL by parity or by the
stated rendering exclusion, not because the library implements the message. The other three FULL
names are receive-only audio/animation messages whose decoded events and retained state match the
viewer; only audio playback or control-avatar rendering is omitted.

| Message | Viewer path/symbol | Library path | Deficiencies or FULL |
|---|---|---|---|
| `SoundTrigger` | Send `send_sound_trigger` `indra/newview/llviewermessage.cpp:555-577` (callers `llgesturemgr.cpp:1052`, `llinventorybridge.cpp:6384,8245`, `llpreviewsound.cpp:86`, `llviewerwindow.cpp:5252`); handler registration `indra/newview/llstartup.cpp:2397`, `process_sound_trigger llviewermessage.cpp:3759-3829` (region handle used at `:3779-3787`) | Codec `LibFopSLop.Protocol/Wire/SimMessages.Sounds.cs:17-35`; event `LibFopSLop.Client/ClientSession.Sounds.cs:17-23`; dispatch `ClientSession.cs:712-713`; neighbour filter `ClientSession.cs:323-325`, `NeighborRegionLink.cs:118-150` | Missing: no send direction (viewer callers are UI/audio only); triggers delivered on a child region circuit are dropped although the message carries its own region handle. |
| `AttachedSound` | Registration `indra/newview/llstartup.cpp:2399`; handler `indra/newview/llviewermessage.cpp:3871-3905`; apply/postpone `:3495-3509,3890-3904` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Sounds.cs:37-53`; event `LibFopSLop.Client/ClientSession.Sounds.cs:24-25` | FULL: object, owner, sound, gain and flags are decoded and surfaced; looping playback and the unknown-object audio queue are audio-only and out of scope. |
| `AttachedSoundGainChange` | Registration `indra/newview/llstartup.cpp:2400`; handler `indra/newview/llviewermessage.cpp:3907-3924` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Sounds.cs:55-66`; event `LibFopSLop.Client/ClientSession.Sounds.cs:27-28` | FULL: object id and absolute gain are decoded and surfaced; applying the gain to an audio source is out of scope. |
| `PreloadSound` | Registration `indra/newview/llstartup.cpp:2398`; handler `indra/newview/llviewermessage.cpp:3831-3869` (fields read by name at `:3843-3845`) | Codec `LibFopSLop.Protocol/Wire/SimMessages.Sounds.cs:68-97` (positional mapping `:77-88`); event `LibFopSLop.Client/ClientSession.Sounds.cs:30-31`; fixture `LibFopSLop.Tests/SessionTests.Sounds.cs:52,122-131` | Missing: the reader maps the template's ObjectID, OwnerID, SoundID order onto SoundId, ObjectId, OwnerId, so every published triple is mislabelled; the fixture uses the same wrong order. |
| `ObjectAnimation` | Registration `indra/newview/llstartup.cpp:3023`; handler `indra/newview/llviewermessage.cpp:4113-4176` (whole-set map store at `:4124-4135`) | Codec `LibFopSLop.Protocol/Wire/SimMessages.ObjectAnimation.cs:8-37`; state/event `LibFopSLop.Client/ClientSession.ObjectAnimation.cs:33-54` | FULL: the per-object animation/sequence set is replaced and read back exactly like `LLObjectSignaledAnimationMap`; control-avatar rendering is out of scope. |
| `OnlineNotification` | Registration `indra/newview/llcallingcard.cpp:594-595`; handler `LLAvatarTracker::processNotify` `indra/newview/llcallingcard.cpp:700-748` (known-buddy update `:721-725`, unknown-id queue `:726-732`) | Codec `LibFopSLop.Protocol/Wire/SimMessages.Friendship.cs:15-42`; event `LibFopSLop.Client/ClientSession.MessageOffers.cs:211-223` | Missing: event only; no buddy roster, online flag or unknown-id queue is retained. |
| `OfflineNotification` | Registration `indra/newview/llcallingcard.cpp:596-597`; shared handler `:639-643,700-748` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Friendship.cs:15-42`; event `LibFopSLop.Client/ClientSession.MessageOffers.cs:211-223` | Missing: event only; no buddy roster or offline state is retained. |
| `TerminateFriendship` | Send `LLAvatarTracker::terminateBuddy` `indra/newview/llcallingcard.cpp:307-326` (known-buddy gate `:312-314`); handler `:807-821` (roster removal `:813-819`) | Writer `LibFopSLop.Protocol/Wire/SimMessages.Friendship.cs:6-12`; reader `:45-62`; send/event `LibFopSLop.Client/ClientSession.MessageOffers.cs:183-189,224-230` | Missing: no local buddy removal on receive, and the send has no known-buddy guard or local roster update. |
| `ChangeUserRights` | Registration `indra/newview/llcallingcard.cpp:601`; handler `LLAvatarTracker::processChange` `indra/newview/llcallingcard.cpp:645-692` (rights applied `:655-686`) | Codec `LibFopSLop.Protocol/Wire/SimMessages.Friendship.cs:65-100`; event `LibFopSLop.Client/ClientSession.MessageOffers.cs:232-239` | Missing: rights are never applied to a buddy/relationship model or exposed as current granted powers; only the raw event is published. |
| `RetrieveInstantMessages` | Send `LLIMProcessing::requestOfflineMessagesLegacy` `indra/newview/llimprocessing.cpp:1720-1730`; capability/legacy chooser and fallback `:1540-1567,1585-1590` | Writer `LibFopSLop.Protocol/Wire/SimMessages.OfflineMessages.cs:5-8`; Objects path `LibFopSLop.Client/ClientSession.OfflineMessages.cs:26-30`; group path `ClientSession.Conversations.cs:45-49`; zero-code policy `ClientSession.Objects.cs:50-55` | Missing: `RequestLegacyOfflineMessagesAsync` sends the Unencoded template through the zero-coded object path; the other path is correct. No capability-aware one-shot chooser or automatic legacy fallback. |
| `StartLure` | Send `send_lures` `indra/newview/llviewermessage.cpp:6249-6291` (SLURL prefix `:6251-6254`, multiple TargetData rows `:6264-6288`); 250-target limit `:6294-6306` | Writer `LibFopSLop.Protocol/Wire/SimMessages.Instant.cs:191-200`; send `LibFopSLop.Client/ClientSession.Conversations.cs:28-32`; API `LibFopSLop.Client/TeleportClient.cs:23-27` | Missing: one target per message instead of the viewer's multi-target batch, and the current-location SLURL is not appended to the text. |
| `TeleportLandmarkRequest` | Send `LLAgent::doTeleportViaLandmark` `indra/newview/llagent.cpp:4350-4381`; home alias `indra/newview/llagent.h:721`, `llagent.cpp:4340-4347`; local-region decision `:4359-4367`; TeleportLocal completion `indra/newview/llviewermessage.cpp:6112-6177` | Writer `LibFopSLop.Protocol/Wire/SimMessages.TeleportExtras.cs:16-22`; send/wait `LibFopSLop.Client/ClientSession.RemoteTeleport.cs:62-68,93-137`; local observer `ClientSession.LocalTeleport.cs:105-131` | Missing: null LandmarkID (teleport home) is rejected; a same-region result arrives as TeleportLocal but never completes this request; no teleportCore stand-up or remote-start pending guard. |
| `TeleportLureRequest` | Send `LLAgent::doTeleportViaLure` `indra/newview/llagent.cpp:4390-4422`; flag selection `:4395-4404`, constants `indra/llmessage/llteleportflags.h:33,39,42`; preconditions `indra/newview/llagent.cpp:4021-4034`, `llviewermessage.cpp:2657-2666` | Writer `LibFopSLop.Protocol/Wire/SimMessages.TeleportExtras.cs:24-32`; send/wait `LibFopSLop.Client/ClientSession.RemoteTeleport.cs:71-80,93-137`; API `LibFopSLop.Client/TeleportClient.cs:47-51` | Missing: default/caller flags do not reproduce VIA_LURE or the godlike pair; no teleportCore stand-up or remote-start pending guard; TeleportLocal does not complete the request. |
| `TeleportRequest` | None: template only (`scripts/messages/message_template.msg:1309-1321`). The `TeleportRequest` strings at `indra/newview/llviewermessage.cpp:6403` and `indra/newview/llimprocessing.cpp:1322-1323` are IM notification functors, not this LLUDP message | No MessageId or codec; the viewer's exact-destination path uses `TeleportLocationRequest = 0xFFFF003F` (`LibFopSLop.Protocol/Wire/Packet.cs:239`; `indra/newview/llagent.cpp:4317-4335`) | FULL: no viewer LLUDP send or handler exists to mirror. |
| `GenericStreamingMessage` | Registration `indra/newview/llstartup.cpp:3130`; handler `indra/newview/llviewergenericmessage.cpp:97-111`; apply `LLGLTFMaterialList::applyOverrideMessage` `indra/newview/llgltfmateriallist.cpp:168-250` (sender region `:176-186`, cache/clear `:196-246`); override fields `indra/llprimitive/llgltfmaterial.cpp:775-875`; viewer send disabled `indra/llmessage/llgenericstreamingmessage.cpp:33-51` | Codec `LibFopSLop.Protocol/Wire/SimMessages.GenericStreaming.cs:11-36`; observe/parse `LibFopSLop.Client/ClientSession.ObjectMaterials.cs:82-96,111-142`; dispatch `ClientSession.cs:727-728` | Missing: no override state/cache or omitted-face clearing, am/ac/ds/ti fields are discarded, and child-region messages are dropped or labelled with the active region handle. |
| `NameValuePair` | Registration `indra/newview/llstartup.cpp:3020`; handler `indra/newview/llviewermessage.cpp:4402-4426`; object state `LLViewerObject::addNVPair` `indra/newview/llviewerobject.cpp:4425-4451` | No MessageId, reader or dispatch case (`LibFopSLop.Client/ClientSession.cs:545-790`); no object name-value state | Missing: the entire message and its script-visible object state are absent (the paired RemoveNameValuePair path is absent too). |
| `ViewerEffect` | Registration `indra/newview/llstartup.cpp:3074`; send `LLHUDManager::sendEffects` `indra/newview/llhudmanager.cpp:74-103`; handler `LLHUDManager::processViewerEffect` `indra/newview/llhudmanager.cpp:149-209` | No MessageId, codec or handler | FULL (out of scope): every effect type drives rendering HUD visuals; no in-scope event, state or protocol behavior remains to mirror. |
| `AgentAnimation` | Send `LLAgent::sendAnimationRequests` `indra/newview/llagent.cpp:3296-3328` (multi-row), `sendAnimationRequest` `:3330-3352`, `sendAnimationStateReset` `:3354-3375` (null AnimID) | Builder `LibFopSLop.Protocol/Wire/SimMessages.Avatar.cs:27-45`; API `LibFopSLop.Client/AnimationsClient.cs:50-64`; send `LibFopSLop.Client/ClientSession.AnimationControl.cs:14-62` | Missing: no multi-animation batch and no null-AnimID reset or stop-all path. |
| `AvatarAnimation` | Registration `indra/newview/llstartup.cpp:3022`; handler `indra/newview/llviewermessage.cpp:4001-4110` (unknown-avatar guard `:4011-4022`, self stand-up `:4049-4052`, per-avatar map `:4029-4103`); flying guard `indra/newview/llagent.cpp:896-904` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Animation.cs:12-93`; observer `LibFopSLop.Client/ClientSession.Animations.cs:13-53`; jump phase `ClientSession.MovementController.Jump.cs:31-66`; self-only readback `ClientSession.AnimationControl.cs:9-12` | Missing: unknown senders are accepted, a self stand-up does not clear flying, and no peer animation state is retained for readback. |
| `SetFollowCamProperties` | Registration `indra/newview/llstartup.cpp:3027`; handler `indra/newview/llviewermessage.cpp:4277-4397`; merge setters `indra/newview/llfollowcam.cpp:690-824`; active stack `:826-849` | Codec `LibFopSLop.Protocol/Wire/SimMessages.PayAndCamera.cs:77-107`; observe `LibFopSLop.Client/CameraClient.cs:78-87`; region clear `ClientSession.RegionPromotion.cs:143` | Missing: whole-set replacement instead of per-attribute merge, no active-source stack, no vector assembly from X/Y/Z rows, and region promotion clears sources the viewer keeps. |
| `ClearFollowCamProperties` | Registration `indra/newview/llstartup.cpp:3028`; handler `indra/newview/llviewermessage.cpp:4264-4275`; removal/stack `indra/newview/llfollowcam.cpp:836-857` | Codec `LibFopSLop.Protocol/Wire/SimMessages.PayAndCamera.cs:109-119`; observe `LibFopSLop.Client/CameraClient.cs:88-95` | Missing: the source is dropped from the row map but not from an active stack, and no cleared-camera state/notification is exposed. |
| `CameraConstraint` | Registration `indra/newview/llstartup.cpp:3025`; handler `indra/newview/llviewermessage.cpp:4197-4203`; state `indra/newview/llagentcamera.h:149`; sole clear `indra/newview/llagentcamera.cpp:224` | Codec `LibFopSLop.Protocol/Wire/SimMessages.PayAndCamera.cs:121-136`; observe `LibFopSLop.Client/CameraClient.cs:97-105`; promotion reset `ClientSession.RegionPromotion.cs:144` | Missing: the stored plane is cleared on region promotion, while the viewer keeps the previous plane until another CameraConstraint. |

## Target circuits, reliability and UI registration

- Every implemented outbound message in this set is addressed to the agent's current simulator in the
  viewer, via `LLAgent::sendReliableMessage` (`indra/newview/llagent.cpp:1203-1216`) or
  `sendMessage` for SoundTrigger (`indra/newview/llviewermessage.cpp:578`). The library uses the
  active session circuit for all of them (`QueueGroupPacketAsync` in `ClientSession.Groups.cs:268-305`,
  `QueueObjectPacketAsync`/`HandleObjectCommand` in `ClientSession.Objects.cs:13-30,50-55`,
  `SendRawAsync` in `ClientSession.RemoteTeleport.cs:170-179`), so no send-target divergence was
  found in this set.
- Reliability and encoding: SoundTrigger is sent unreliably; StartLure, RetrieveInstantMessages,
  TerminateFriendship, TeleportLandmarkRequest, TeleportLureRequest and AgentAnimation are reliable.
  The templates are Unencoded except TeleportLandmarkRequest (Zerocoded). The implemented library
  sends match those modes except the `Objects.SendAsync` path for RetrieveInstantMessages, which can
  zero-code the Unencoded template.
- Every receive handler in this set is a startup registration (`indra/newview/llstartup.cpp` or
  `LLAvatarTracker::registerCallbacks` in `indra/newview/llcallingcard.cpp:591-602`); none is
  registered only inside a UI floater. The library's active-circuit dispatch matches the viewer for
  the current region; the two material receive-routing gaps are SoundTrigger's child-region triggers
  and GenericStreamingMessage's sender-region mapping.

## Largest gaps, in order

1. **Friendship/buddy state is absent.** OnlineNotification, OfflineNotification, TerminateFriendship
   and ChangeUserRights are reduced to events. There is no roster, online flag, pending-id queue,
   granted-rights state or local removal (`LibFopSLop.Client/ClientSession.MessageOffers.cs:183-239`),
   while the viewer applies all of them to `LLAvatarTracker` (`indra/newview/llcallingcard.cpp:307-326,639-748,807-820`).
2. **Remote teleport requests do not implement the viewer's full flow.** A null landmark is rejected
   instead of teleporting home, a same-region TeleportLocal never completes the landmark or lure
   request, TeleportLureRequest flags do not match (0 instead of 0x4, no godlike pair), and the
   teleportCore stand-up / already-teleporting guard is missing
   (`LibFopSLop.Client/ClientSession.RemoteTeleport.cs:62-137,200-223`).
3. **Generic streaming override state is not modelled.** The library has no per-object/region
   override cache, cannot report omitted-face clears, discards the am/ac/ds/ti override fields and
   drops child-region messages (`LibFopSLop.Client/ClientSession.ObjectMaterials.cs:82-142`;
   `indra/newview/llgltfmateriallist.cpp:168-250`; `indra/llprimitive/llgltfmaterial.cpp:775-875`).
4. **PreloadSound field mapping is wrong.** The reader assigns the template's ObjectID, OwnerID,
   SoundID to SoundId, ObjectId, OwnerId (`LibFopSLop.Protocol/Wire/SimMessages.Sounds.cs:68-97`);
   the test fixture encodes the same wrong order, so this has not been detected.
5. **The follow-camera state model is incomplete.** Whole-set replacement loses partial updates,
   there is no active-source stack, vector rows are not assembled, and all sources are cleared on
   region promotion (`LibFopSLop.Client/CameraClient.cs:78-95`;
   `indra/newview/llviewermessage.cpp:4277-4397`; `indra/newview/llfollowcam.cpp:690-849`).
   ClearFollowCamProperties consequently cannot pop the stack or signal that the active camera cleared.
6. **Animation control/state is incomplete.** AgentAnimation cannot send a multi-row batch or a
   null-AnimID override reset; AvatarAnimation accepts unknown senders, does not clear flying on the
   self stand-up signal and keeps no peer animation state
   (`LibFopSLop.Client/ClientSession.Animations.cs:13-53`; `AnimationsClient.cs:50-64`;
   `indra/newview/llviewermessage.cpp:4001-4110`).
7. **StartLure is single-target only and omits the SLURL.** The viewer sends one message with all
   targets and appends the current-location SLURL (`indra/newview/llviewermessage.cpp:6249-6291`);
   the library accepts one target and sends the caller text verbatim
   (`LibFopSLop.Protocol/Wire/SimMessages.Instant.cs:191-200`; `LibFopSLop.Client/TeleportClient.cs:23-27`).
8. **RetrieveInstantMessages has an encoding bug and no chooser.** One public API zero-codes this
   Unencoded template; the viewer also gates the legacy request on missing capabilities, sends it
   once and falls back after a capability failure (`LibFopSLop.Client/ClientSession.Objects.cs:50-55`;
   `indra/newview/llimprocessing.cpp:1540-1567,1720-1730`).
9. **NameValuePair is entirely missing**, so script-visible object name-value pairs are never parsed,
   applied or readable (`indra/newview/llviewermessage.cpp:4402-4426`;
   `LibFopSLop.Client/ClientSession.cs:545-790` has no case).
10. **Lower-impact directions/state:** SoundTrigger has no send path and drops child-region triggers
    (`ClientSession.cs:712-713,323-325`), and CameraConstraint is erased on region promotion unlike
    the viewer (`ClientSession.RegionPromotion.cs:144`; `indra/newview/llagentcamera.cpp:224`).

## Scope decisions and residual risks

- `TeleportRequest` is template-only at this revision. The Low 62 message has no `newMessage` call
  and no handler registration; the `TeleportRequest` identifiers found in the viewer are an IM
  notification functor and its registration. The library has no `0xFFFF003E` MessageId and correctly
  uses `TeleportLocationRequest` for exact destinations, so there is no parity action.
- `ViewerEffect` is a rendering/HUD effect stream. Its send path packs look-at, point-at, beam,
  sphere, spiral, blob, voice-visualizer and reset-skeleton effect data, and its handler creates or
  updates `LLHUDEffect` objects. No protocol state or event is consumed by a headless session, so
  the absence of a library path is not counted as a deficiency.
- `SoundTrigger` send: the viewer's send construction is used only by gestures, inventory sound
  preview and snapshot sound. It is flagged as a low-priority missing direction; the receive event
  itself matches the viewer's decode.
- Audio playback/postponement and control-avatar rendering are intentionally omitted. The
  AttachedSound/AttachedSoundGainChange events and the ObjectAnimation per-object state are otherwise
  field- and value-compatible.
- `AvatarAnimation` drops a message when its datagram sequence is not newer for that avatar
  (`LibFopSLop.Client/ClientSession.Animations.cs:19-22`), while the viewer applies every message in
  arrival order. Reliable ordered delivery normally makes this equivalent; it is not counted as a
  separate deficiency.
- Resource bounds are deliberate and not counted as parity defects: 1024 animated objects / 128 rows,
  4096 animation avatars and 64 preload rows. The only observed message-shape consequence is that an
  ObjectAnimation with more than 128 rows is rejected even though the template permits up to 255.
