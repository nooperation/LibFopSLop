# Group, avatar-property and misc LLUDP message audit

Target: `LibFopSLop` against the official Second Life viewer checkout `D:\libs\viewer`, revision
`8d33f671515dbc14cc15b10038c5afe21be0a99d`. Date: 2026-11-28. This is a source-to-source parity
audit only; no library or test code was changed by this audit and no live traffic was generated.

Scope: the 22 messages named in the task, their template definitions
(`scripts/messages/message_template.msg`), the viewer's send constructions, registered handlers
and applied state/error branches, and the corresponding library codecs, session dispatch and
feature APIs. Rendering-, UI- and god/administrator-only effects are out of scope; they are still
recorded so the lack of implementation is not mistaken for a headless gap.

Method: a template or prehash name is not treated as evidence. Each verdict requires a viewer send
site or handler registration plus the state, validation or reply branch it applies, and a traced
library path. "Dead" viewer code is called out explicitly: a send construction with no in-tree
caller is not current behavior.

## Summary

| Verdict | Count |
|---|---:|
| Fully implemented | 7 |
| Deficient (`Missing`) | 15 |
| — of which out-of-scope or with no reachable viewer caller | 4 |
| — in-scope deficiencies | 11 |

Fully implemented: `AvatarPicksReply`, `AvatarNotesReply`, `AvatarInterestsReply`,
`AvatarNotesUpdate`, `AvatarInterestsUpdate`, `PickInfoRequest`, `AgentSetAppearance`.

| Message | Verdict | Scope note |
|---|---|---|
| CreateGroupRequest | Missing | in scope: no create-group API or encoder |
| CreateGroupReply | Missing | in scope: no handler or group-create readback |
| JoinGroupRequest | Missing | in scope: no join-group API or encoder |
| JoinGroupReply | Missing | in scope: no handler or join flow |
| EventGodDelete | Missing | legacy GodDelete branch is unreachable in this revision; out of scope |
| AvatarPicksReply | Fully implemented | viewer handler is log-only; picks use AgentProfile |
| AvatarNotesReply | Fully implemented | viewer handler is empty; notes use AgentProfile |
| AvatarInterestsReply | Fully implemented | viewer handler is empty; no interests feature remains |
| AvatarNotesUpdate | Fully implemented | unused UDP message; AgentProfile PUT is implemented |
| AvatarInterestsUpdate | Fully implemented | unused UDP message; no interests feature remains |
| PickInfoRequest | Fully implemented | not a template; GenericMessage `pickinforequest` is implemented |
| ForceObjectSelect | Missing | selection/highlight UI only; out of scope |
| AgentIsNowWearing | Missing | in scope but low impact: dummy compatibility send |
| RemoveNameValuePair | Missing | in scope but low impact: legacy local metadata |
| Error | Missing | in scope but low impact: diagnostic log only in the viewer |
| StateSave | Missing | god-only; out of scope |
| Undo | Missing | in scope: no object-undo send/API |
| Redo | Missing | in scope: no object-redo send/API |
| AgentQuitCopy | Missing | only sender is uncalled; no current viewer behavior |
| AgentSetAppearance | Fully implemented | unused UDP message; UpdateAvatarAppearance is implemented |
| AssetUploadRequest | Missing | in scope: legacy UDP upload still live for wearables/fallback |
| AssetUploadComplete | Missing | in scope: paired legacy completion handler absent |

## Biggest gaps

1. **The group create/join family has no library surface at all** (`CreateGroupRequest`,
   `CreateGroupReply`, `JoinGroupRequest`, `JoinGroupReply`). The viewer validates the group name,
   checks join capacity and fee affordability, sends both requests, and on each successful reply
   refreshes the agent's group data through `AgentDataUpdateRequest`. The library has no encoder,
   no message ids, no handler and no public create/join API. Its invitation-reply paths are not
   substitutes: the viewer answers an invitation with an IM or the Accept/DeclineGroupInvite
   capability, while the Join button uses `JoinGroupRequest`.
2. **Object undo/redo is absent** (`Undo`, `Redo`). The viewer batches selected object ids per
   region (up to 254 per packet), sends roots only unless `EditLinkedParts` is enabled (then
   children first), and addresses each object's region host. `ObjectController` has create/edit
   operations but no undo history or message construction.
3. **The legacy UDP asset-upload pair is absent** (`AssetUploadRequest`, `AssetUploadComplete`).
   This is not merely an unexercised capability fallback: creating or copying a wearable calls
   `LLViewerWearable::saveNewAsset` → `LLViewerAssetStorage::storeAssetData` unconditionally, and
   the same path is the fallback for notecard/gesture/new-resource uploads when the relevant
   capability is missing. The library only implements
   `NewFileAgentInventory` for texture, sound and animation, and it has no Xfer-serving side for
   payloads too large for the first packet.
4. **`Error` is not surfaced.** The viewer registers a handler that logs the sender plus the
   Data block's `Code`, `Token`, `ID`, `System` and `Message`; the library has no message id,
   parser or diagnostic event, so simulator-side request errors disappear.
5. **`RemoveNameValuePair` has no target state.** The library has no name-value pair model, so the
   handler cannot remove legacy object metadata. The viewer's send side is commented out, so this
   is receive-only legacy behavior and low priority.
6. **`AgentIsNowWearing` is not sent.** The current viewer still sends the dummy four-row
   compatibility message during precache and after initial-outfit setup. Its own comment says the
   message is no longer needed and exists for release-viewer compatibility, so the impact is low.

Out of scope but recorded: `ForceObjectSelect` only deselects and highlights objects (rendering/UI);
`StateSave` is gated on `gAgent.isGodlike()`; `EventGodDelete` is a legacy GodDelete branch with
no reachable caller; `AgentQuitCopy`'s only sender, `LLWorld::disconnectRegions`, is never called
in this revision, so the current viewer sends nothing on logout.

## Detailed findings

### CreateGroupRequest — Missing

- Viewer send: `LLGroupMgr::sendCreateGroupRequest` (`llgroupmgr.cpp:1818-1843`) builds
  `AgentData(AgentID, SessionID)` and `GroupData(Name, Charter, ShowInList, InsigniaID,
  MembershipFee, OpenEnrollment, AllowPublish, MaturePublish)` and calls `sendReliableMessage`
  (`newMessage` at `:1828`; fields at `:1830-1841`). The template is Low 339, NotTrusted,
  Zerocoded (`message_template.msg:7542-7564`).
- Caller: `LLPanelGroupCreate::createGroup` (`llpanelgroupcreate.cpp:221-239`, invoked from
  `onBtnCreate` at `:191`). It trims the name, prevalidates ASCII without a leading space
  (`:84`), requires 4-35 bytes (`:195-205`), passes `ShowInList=true`, `AllowPublish=false`,
  the enrollment fee, the insignia asset id (or null), and the mature-content combo. The viewer
  displays `ViewerBenefits.CreateGroupCost` but leaves the charge to the server
  (`llpanelgroupcreate.cpp:111,153`).
- Library: no `CreateGroupRequest` id in `Packet.cs:3-259`, no encoder in
  `SimMessages.Groups.cs:11-163`, and no create API in `GroupsClient.cs:21-287`.
  `ViewerBenefits.CreateGroupCost` is parsed (`ViewerBenefits.cs:14,45`) but unused.
- Gap: send direction, field validation, insignia/fee semantics and the create workflow are all
  absent.

### CreateGroupReply — Missing

- Viewer handler: `LLGroupMgr::processCreateGroupReply` (`llgroupmgr.cpp:1490-1547`), registered
  as a threaded handler at `llstartup.cpp:3064`. It reads `ReplyData(GroupID, Success, Message)`
  (`:1496-1499`). On success it sends `AgentDataUpdateRequest`, clears the cached group, fakes a
  `GP_ALL_POWERS` entry until the agent-data update arrives (`:1513-1538`) and refreshes the create
  panel; on failure it shows the server `Message` (`:1541-1546`). The template is Low 340, Trusted,
  Unencoded (`message_template.msg:7566-7580`).
- Library: the id is absent from `Packet.cs:3-259` and the dispatch switch
  (`ClientSession.cs:549`) has no case; there is no group-create API to correlate a reply or
  surface its error.
- Gap: handler, success-side agent-data refresh, new-group readback and server-message error
  branch.

### JoinGroupRequest — Missing

- Viewer send: `LLGroupMgr::sendGroupMemberJoin` (`llgroupmgr.cpp:1922-1938`) sends
  `AgentData(AgentID, SessionID)` plus `GroupData(GroupID)` reliably/zerocoded (template Low 343,
  `message_template.msg:7626-7638`). The caller is `LLGroupActions::onJoinGroup`
  (`llgroupactions.cpp:306-318`), reached from `LLGroupActions::join` (`:265-291`), which checks
  `gAgent.canJoinGroups()` (membership limit) and `can_afford_transaction(fee)` before sending.
  The Join button is used from the group profile/inspect panel (`llpanelgroup.cpp:282`,
  `llinspectgroup.cpp:274`).
- Library: no `JoinGroupRequest` id or encoder (`Packet.cs:3-259`;
  `SimMessages.Groups.cs:11-163`; `GroupsClient.cs:21-287`). The library's invitation answers
  send `ImprovedInstantMessage` with `GroupInvitationAccept/Decline`
  (`ClientSession.Groups.cs:103-121`), corresponding to the viewer's online IM path
  (`llviewermessage.cpp:671-684`), and offline invitations use `AcceptGroupInvite`/
  `DeclineGroupInvite` (`ClientSession.MessageOffers.cs:192-204`, `GridHttp.GroupInvite.cs:10-30`),
  corresponding to the viewer's cap path. The library refuses paid invitation acceptance
  (`ClientSession.Groups.cs:111-114`), and neither path is the Join button path.
- Gap: send direction, group-capacity and fee prechecks, and the join action itself. The
  `GroupMembershipLimit` benefit is parsed (`ViewerBenefits.cs:15,46`) but unused.

### JoinGroupReply — Missing

- Viewer handler: `LLGroupMgr::processJoinGroupReply` (`llgroupmgr.cpp:1428-1456`), registered at
  `llstartup.cpp:3065`. It reads `GroupData(GroupID, Success)` (`:1432-1434`); success sends
  `AgentDataUpdateRequest`, clears the cached group and refreshes the group UI. There is no failure
  branch. Template Low 344, Trusted, Unencoded (`message_template.msg:7641-7654`).
- Library: id absent (`Packet.cs:3-259`), no dispatch case (`ClientSession.cs:549`), and no
  join flow to correlate.
- Gap: handler and success-side group-data refresh.

### EventGodDelete — Missing (out of scope: legacy GodDelete branch, no reachable caller)

- Viewer send only exists inside `LLPanelDirEvents::performQueryOrDelete(event_id)` when
  `event_id != 0` (`llpaneldirevents.cpp:115,185-203`). It builds `AgentData(AgentID, SessionID)`,
  `EventData(EventID)` and `QueryData(QueryID, QueryText, QueryFlags, QueryStart)`. The only
  in-tree caller is `performQuery()`, which passes 0 (`:112`); there is no delete control or other
  call site, so the branch is unreachable in this revision. Template Low 183, NotTrusted,
  Unencoded (`message_template.msg:4170-4190`).
- Library: no event-delete id, encoder or handler (`Packet.cs:3-259`;
  `ClientSession.cs:549`).
- No current headless behavior is lost. The legacy GodDelete workflow is out of scope.

### AvatarPicksReply — Fully implemented

- Viewer handler: `LLAvatarPropertiesProcessor::processAvatarPicksReply`
  (`llavatarpropertiesprocessor.cpp:485-495`), registered at `llstartup.cpp:3061`. It reads
  `AgentData(AgentID, TargetID)` and only emits a debug log; it does not read the `Data(PickID,
  PickName)` rows and does not notify observers. The picks header rows shown in the profile come
  from the AgentProfile capability (`llavatarpropertiesprocessor.cpp:121-132,365-370`;
  `llpanelprofilepicks.cpp:296-311`), not from this reply.
- Library: the AgentProfile GET parses the `picks` array (`GridHttp.AgentProfile.cs:36-103`,
  picks at `:70-82`) and exposes it through `AvatarClient.GetAgentProfileAsync`
  (`AvatarClient.cs:40`). The UDP id is not defined (`Packet.cs:3-259`) and the unknown packet is
  ignored by the dispatch switch (`ClientSession.cs:549`), which matches the viewer's
  log-only handler for headless behavior.
- No state, readback or error branch is missing.

### AvatarNotesReply — Fully implemented

- Viewer handler: `LLAvatarPropertiesProcessor::processAvatarNotesReply`
  (`llavatarpropertiesprocessor.cpp:480-484`), registered at `llstartup.cpp:3060`. The body is
  empty; the comment says it is deprecated because AgentProfile allows larger notes. Notes are read
  from the AgentProfile `notes` field (`llavatarpropertiesprocessor.cpp:318`).
- Library: `AgentProfileDocument.Notes` is parsed (`GridHttp.AgentProfile.cs:95`) and exposed by
  `AvatarClient.GetProfileAsync` (`AvatarClient.cs:45`); the UDP id is ignored. The template is
  Low 176, Trusted, Unencoded (`message_template.msg:4031-4043`).
- No behavior is missing; the receive handler is intentionally a no-op.

### AvatarInterestsReply — Fully implemented

- Viewer handler: `LLAvatarPropertiesProcessor::processAvatarInterestsReply`
  (`llavatarpropertiesprocessor.cpp:414-427`), registered at `llstartup.cpp:3058`. The entire body
  is an explanatory comment; it exists to suppress "no handler" warnings and stay compatible with
  old servers. The current profile UI has no interests panel: the English
  `floater_profile.xml` tabs are BIO, FEED, PICKS, CLASSIFIEDS, REAL LIFE and MY NOTES
  (`floater_profile.xml:39-83`), and no `LLPanelProfileInterests` class exists. Only stale
  localized XUI files mention `panel_profile_interests`.
- Library: no interests field or handler (`Packet.cs:3-259`; `ClientSession.cs:549`).
- Neither side applies behavior, so there is no headless state to match.

### AvatarNotesUpdate — Fully implemented (current path is the AgentProfile capability)

- Viewer: no send construction and no handler exist for this template (Low 177, NotTrusted,
  Unencoded, `message_template.msg:4048-4064`). Saving notes from the profile uses
  `saveAgentUserInfoCoro("notes", ...)` (`llpanelprofile.cpp:2313-2320`), which PUTs
  `{notes: text}` to `<AgentProfile>/<avatar-id>` (`llpanelavatar.cpp:127-172`;
  capability name at `llviewerregion.cpp:3250`). The viewer treats an HTTP success as success and
  does not read back the value.
- Library: `SetResidentNotesAsync` uses the same AgentProfile PUT with field `notes` and the avatar
  id as the resource (`ClientSession.ResidentProfileEdit.cs:61-63,104-112,120-140`), then confirms
  through a bounded readback (`:160-180`). The extra readback is stricter than the viewer's
  fire-and-forget PUT but does not remove any viewer behavior.
- The UDP message is obsolete and unused by the current caller; the replacement path is
  implemented.

### AvatarInterestsUpdate — Fully implemented (unused; no interests feature)

- Viewer: no send construction and no handler (Low 175, NotTrusted, Zerocoded,
  `message_template.msg:4008-4023`). The interests panel has been removed from the current profile
  UI, and no code writes interests.
- Library: no interests model or API either.
- There is no current viewer behavior to match, so no gap exists.

### PickInfoRequest — Fully implemented (the viewer does not use a UDP template for this)

- There is no `PickInfoRequest` template in this revision: `message_template.msg` contains only
  `PickInfoReply` (`:4195`) and `PickInfoUpdate` (`:4227`). The viewer's
  `LLAvatarPropertiesProcessor::sendPickInfoRequest` sends a GenericMessage method
  `pickinforequest` with parameters `[creator_id, pick_id]`
  (`llavatarpropertiesprocessor.cpp:671-677`). `send_generic_message` builds
  `AgentData(AgentID, SessionID, TransactionID=null)`, `MethodData(Method, Invoice)`, and one
  `ParamList(Parameter)` row per string (`llviewergenericmessage.cpp:43-72`); the template is Low
  261, NotTrusted, Zerocoded (`message_template.msg:5842-5857`).
- Library: `SimMessages.GenericMessage` writes the same layout, including the empty transaction id
  and invoice (`SimMessages.AvatarProperties.cs:5-31`). `SendPickInfoRequestAsync` sends it with
  creator then pick id and waits 20 s for `PickInfoReply`
  (`ClientSession.AvatarProperties.cs:142-155,185-196,218-236`). The reply parser reads all published fields
  (`SimMessages.AvatarProperties.cs:108-138`). The deterministic test asserts the method and both
  parameters (`SessionTests.AvatarProperties.cs:75-100`).
- Full parity for the viewer's actual request path.

### ForceObjectSelect — Missing (out of scope: selection/highlight UI)

- Viewer handler: `LLSelectMgr::processForceObjectSelect` (`llselectmgr.cpp:6230-6261`),
  registered at `llstartup.cpp:3034`. It reads `Header(ResetList)`, deselects all when set, reads
  `Data(LocalID)` rows, resolves each local id with the sender endpoint, and calls
  `highlightObjectAndFamily`; the comment explicitly says it does not select. Template Low 205,
  Trusted, Unencoded (`message_template.msg:4730-4742`).
- Library: no handler, no message id and no selection/highlight model (`Packet.cs:3-259`;
  `ClientSession.cs:549`; `ObjectsClient.cs`/`ObjectController.cs` track object state for
  editing, not selection).
- The effect is rendering/UI-only, so this is out of scope for a headless client.

### AgentIsNowWearing — Missing (low impact)

- Viewer send: `LLAgentWearables::sendDummyAgentWearablesUpdate`
  (`llagentwearables.cpp:826-865`) sends `AgentData(AgentID, SessionID)` plus four dummy
  `WearableData` rows for wearable types 1-4 with fixed item UUIDs through
  `sendReliableMessage`. It is called for non-first-login precache (`llstartup.cpp:2506`) and after
  initial-outfit selection (`llstartup.cpp:3271`). Template Low 383, NotTrusted, Zerocoded
  (`message_template.msg:8404-8416`).
- Library: no id or sender (`Packet.cs:3-259`; `ClientSession.cs:549`). Appearance is driven
  through the Current Outfit folder and `UpdateAvatarAppearance` instead
  (`ClientSession.Outfit.cs:16-21,89-101`).
- The viewer's own comment says the message is no longer needed and is retained only for release
  viewers, so absence is a compatibility-only gap. No reply or readback is involved.

### RemoveNameValuePair — Missing (low impact: legacy local metadata)

- Viewer handler: `process_remove_name_value` (`llviewermessage.cpp:4428-4458`), registered at
  `llstartup.cpp:3021`. It reads `TaskData(ID)`, then each `NameValueData(NVPair)` string, finds
  the object and calls `LLViewerObject::removeNVPair` (`llviewerobject.cpp:4454-4483`).
  Template Low 330, Trusted, Unencoded (`message_template.msg:7282-7292`). The viewer's send side
  in `LLViewerObject::removeNVPair` is commented out (`llviewerobject.cpp:4461-4472`), so this is a
  receive-only legacy path.
- Library: no name-value pair model, id or handler (`Packet.cs:3-259`;
  `ClientSession.cs:549`). Object names and descriptions are read through ObjectProperties and
  inventory APIs instead.
- Missing handler and metadata state, but no current headless consumer was identified; low
  priority.

### Error — Missing (low impact: diagnostics)

- Viewer handler: `LLMessageSystem::processError` (`message.cpp:2688-2706`), registered at
  `message.cpp:3199`. It reads the Data block's `Code`, `Token`, `ID`, `System` and `Message`
  fields and logs the sender plus those fields; the template's binary `Data` blob is not read, and
  no state changes. Template Low 423, NotTrusted, Zerocoded
  (`message_template.msg:9121-9136`). The viewer's `sendError` builder
  (`message.cpp:2834-2885`) has no in-tree LLUDP caller.
- Library: no Error id (`0xFFFF01A7`), parser or diagnostic event (`Packet.cs:3-259`). Unknown
  incoming ids are only counted as other datagrams (`ClientSession.cs:514-517`), and its message
  helpers cover AlertMessage, AgentAlertMessage and KickUser, not Error
  (`SimMessages.Alerts.cs:9,27`).
- A headless client loses simulator-side request-error diagnostics.

### StateSave — Missing (out of scope: god-only)

- Viewer send: `LLPanelRegionTools::onSaveState` (`llfloatergodtools.cpp:545-557`) is gated on
  `gAgent.isGodlike()` and sends `AgentData(AgentID, SessionID)` plus `DataBlock(Filename=null)`.
  It is reachable from the god-tools button (`:442`) and the admin menu
  (`llviewermenu.cpp:2921-2929,10397`). Template Low 127, NotTrusted, Unencoded
  (`message_template.msg:2681-2692`).
- Library: no id or sender (`Packet.cs:3-259`; `ClientSession.cs:549`).
- Administrator-only effect; out of scope.

### Undo — Missing

- Viewer send: `LLSelectMgr::undo` (`llselectmgr.cpp:7723-7728`) calls `sendListToRegions("Undo",
  packAgentAndSessionAndGroupID, packObjectID, ...)`. The body is `AgentData(AgentID, SessionID,
  GroupID)` plus variable `ObjectData(ObjectID)` rows (template Low 75, NotTrusted, Unencoded,
  `message_template.msg:1514-1528`). `sendListToRegions` (`:5692-5886`) groups objects by region,
  batches up to `MAX_OBJECTS_PER_PACKET` = 254 (`:109`), and sends to each object's region host.
  `undo()` sends roots only unless `EditLinkedParts` is set, in which case it uses
  `SEND_CHILDREN_FIRST`. The menu handler is `LLEditUndo` (`llviewermenu.cpp:6509-6518`,
  registered at `:9993`).
- Library: `ObjectController` exposes create/edit operations but no undo API, history or message
  encoder (`ObjectController.cs:61-1037`; `Packet.cs:3-259`). A port must send this message
  Unencoded; the object-command path zero-codes messages outside its blocklist
  (`ClientSession.Objects.cs:52-59`).
- Gap: send direction, per-region batching, root/child selection rule and undo availability.

### Redo — Missing

- Viewer send: `LLSelectMgr::redo` (`llselectmgr.cpp:7741-7746`) is symmetric with Undo, including
  the same `sendListToRegions` batching and `EditLinkedParts` root/child rule
  (`:5692-5886,109`). Template Low 76, NotTrusted, Unencoded (`message_template.msg:1530-1544`).
  Menu handler `LLEditRedo` (`llviewermenu.cpp:6530-6539`, registered at `:9994`).
- Library: no redo API, history or encoder (`ObjectController.cs:61-1037`;
  `Packet.cs:3-259`); the Unencoded requirement is the same as Undo
  (`ClientSession.Objects.cs:52-59`).
- Gap: send direction and the same batching/selection semantics.

### AgentQuitCopy — Missing (no current viewer caller)

- Viewer send construction: `LLWorld::disconnectRegions` (`llworld.cpp:1092-1118`) iterates all
  regions except the main one and sends `AgentData(AgentID, SessionID)` plus
  `FuseBlock(ViewerCircuitCode)` with `sendMessage` (unreliable). Template Low 85, NotTrusted,
  Unencoded (`message_template.msg:1751-1763`). Despite the construction, `disconnectRegions` has
  no in-tree caller: a repository-wide search finds only its declaration and definition
  (`llworld.h:77`, `llworld.cpp:1092`).
- Library: it has no id or sender; closing a neighbour link disposes the transport and publishes
  `NeighborRegionClosedEvent` (`ClientSession.NeighborRegions.cs:129-146`;
  `NeighborRegionLink.cs:239-265`).
- Because the current viewer sends nothing on this path, there is no live parity gap. The message
  is legacy/out of scope; a future viewer caller would require adding the notification.

### AgentSetAppearance — Fully implemented (current path is UpdateAvatarAppearance)

- Viewer: no send construction and no handler for this template (Low 84, NotTrusted, Zerocoded,
  `message_template.msg:1680-1699`). The current viewer requests a server-side bake through the
  `UpdateAvatarAppearance` capability when the region supports central baking
  (`llviewerregion.cpp:3347`; `llappearancemgr.cpp:3846-3885`), posting `{cof_version}` and
  handling `success`/`expected` retries.
- Library: `InitializeOutfit` gates on `_supportsServerBake` and the `UpdateAvatarAppearance`
  grant (`ClientSession.Outfit.cs:16-21`), POSTs `{cof_version}` (`:89-101`) and consumes the
  resulting `AvatarAppearance` (`SimMessages.Appearance.cs:15-75`;
  `ClientSession.Outfit.cs:103-118`).
- The legacy appearance upload is obsolete and unused; the replacement path is implemented.

### AssetUploadRequest — Missing (legacy UDP path still live for wearables/fallback)

- Viewer send: `LLViewerAssetStorage::storeAssetData(const LLTransactionID&, ...)`
  (`llviewerassetstorage.cpp:141-257`) builds `AssetBlock(TransactionID, Type, Tempfile,
  StoreLocal, AssetData)` and sends it reliably to the upstream host (`:228-235`). Assets smaller
  than the MTU are inlined; larger assets send zero inline bytes, and the viewer serves the cached
  asset when the simulator requests it by UUID/type (`llxfermanager.cpp:351,750-804`). Template
  Low 333, NotTrusted, Unencoded
  (`message_template.msg:7447-7456`).
- This is not only a capability fallback. Creating or copying a wearable calls
  `LLViewerWearable::saveNewAsset` (`llviewerwearable.cpp:510-555`) through
  `LLWearableList::createCopy/createNewWearable` (`llwearablelist.cpp:235-283`), and the legacy
  path is used unconditionally there. It is also the fallback when `NewFileAgentInventory` is
  absent for new resources (`llviewermenufile.cpp:1440-1497`), or when
  `UpdateNotecardAgentInventory` (`llpreviewnotecard.cpp:520-580`) or
  `UpdateGestureAgentInventory` (`llpreviewgesture.cpp:1101-1160`) is absent for notecard/gesture
  saves.
- Library: `UploadsClient` implements only the `NewFileAgentInventory` capability for texture,
  sound and animation (`ClientSession.AssetUploads.cs:7-12,50,91-180`). There is no
  `AssetUploadRequest` id or encoder (`Packet.cs:3-259`) and no Xfer-serving path for large
  payloads (`ClientSession.Xfers.cs:37-100,157-167` requests and receives only).
- Gap: the legacy upload direction, inline/Xfer split, completion correlation for wearable-asset
  creation and cap-less grids.

### AssetUploadComplete — Missing (paired with the legacy upload path)

- Viewer handler: the asset-storage constructor registers `processUploadComplete`
  (`llassetstorage.cpp:353`). The handler runs on the UDP thread, reads
  `AssetBlock(UUID, Type, Success)` and dispatches upload callbacks on the main queue
  (`:1018-1052`). Template Low 334, NotTrusted, Unencoded
  (`message_template.msg:7459-7466`). The viewer's send construction in
  `LLAssetStorage::uploadCompleteCallback` (`:987-1016`) has no in-tree caller.
- Library: only the capability upload flow exists (`ClientSession.AssetUploads.cs:91-180`); there
  is no id, parser or completion callback (`Packet.cs:3-259`).
- Gap: paired with `AssetUploadRequest`; without the legacy upload sender the completion handler
  has nothing to correlate, but implementing the legacy path requires both.

## Notes and corrections

- `PickInfoRequest` is not an LLUDP template in this revision. The viewer's request is the
  GenericMessage method `pickinforequest`; the library implements that path and its reply.
- `AgentQuitCopy` is not sent by the current viewer despite the send construction in
  `LLWorld::disconnectRegions`; the function is uncalled. Earlier coverage wording that described
  a viewer quit broadcast on logout does not match this revision.
- `AssetUploadRequest` is not only an unexercised fallback. The unconditional wearable
  save/copy path still uses it, so the library cannot create or copy wearable assets through the
  current viewer mechanics.
- `AvatarPicksReply`, `AvatarNotesReply` and `AvatarInterestsReply` are registered stubs: the
  picks handler logs ids only, and the notes/interests handlers are empty. Their former state is
  covered by the AgentProfile capability (picks, notes) or no longer exists (interests).
- `AvatarNotesUpdate`, `AvatarInterestsUpdate` and `AgentSetAppearance` are unused UDP messages in
  the current viewer; the implemented replacement paths are the AgentProfile PUT and the
  UpdateAvatarAppearance capability.
- All library paths are relative to `C:\Users\Nop\source\repos\LibFopSLop`; all viewer paths are
  relative to `D:\libs\viewer`.
- No library or test files were modified for this audit.
