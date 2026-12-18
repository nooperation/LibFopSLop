param(
    [Parameter(Mandatory = $false)]
    [string] $ViewerRoot = 'D:\libs\viewer',

    [Parameter(Mandatory = $false)]
    [string] $OutputPath = '',

    [Parameter(Mandatory = $false)]
    [string] $TodoPath = '',

    [Parameter(Mandatory = $false)]
    [string] $DeficiencyPath = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($OutputPath) -eq $true)
{
    $OutputPath = Join-Path $PSScriptRoot '..\docs\udp-message-coverage.md'
}

if ([string]::IsNullOrWhiteSpace($TodoPath) -eq $true)
{
    $TodoPath = Join-Path $PSScriptRoot '..\docs\coverage-todos.md'
}

if ([string]::IsNullOrWhiteSpace($DeficiencyPath) -eq $true)
{
    $DeficiencyPath = Join-Path $PSScriptRoot '..\docs\coverage-deficiencies.json'
}

$templatePath = Join-Path $ViewerRoot 'scripts\messages\message_template.msg'
$indraPath = Join-Path $ViewerRoot 'indra'

if ((Test-Path -LiteralPath $templatePath -PathType Leaf) -eq $false)
{
    throw "The viewer message template was not found at '$templatePath'."
}

if ((Test-Path -LiteralPath $indraPath -PathType Container) -eq $false)
{
    throw "The viewer source directory was not found at '$indraPath'."
}

$viewerRevision = 'not available'
if ((Test-Path -LiteralPath (Join-Path $ViewerRoot '.git')) -and (Get-Command git -ErrorAction SilentlyContinue))
{
    $viewerRevision = & git --no-pager -C $ViewerRoot rev-parse --short=10 HEAD
    if ($LASTEXITCODE -ne 0)
    {
        throw "Could not determine the viewer revision at '$ViewerRoot'."
    }
}

$implemented = @{
    'RequestTaskInventory' = 'Sends the legacy UDP task-inventory request (agent, session, local id) when the RequestTaskInventory capability is absent; ReplyTaskInventory then offers an xfer file that is downloaded and parsed through the legacy inv_object/inv_item stream.'
    'ReplyTaskInventory' = 'Reads the InventoryData task id, serial and filename; when RequestTaskInventory is granted it sets the expected serial and refetches the inventory over HTTP, otherwise it applies the viewer serial loop protection, downloads the legacy file by xfer and publishes ObjectInventoryChangedEvent.'
    'ParcelInfoRequest' = 'Sends the viewer parcel-info request (agent, session, parcel UUID) reliably and unencoded and resolves the matching ParcelInfoReply; LIVE-VERIFIED: the current parcel resolved by name, sim, areas and dwell.'
    'ParcelInfoReply' = 'Reads parcel id, owner, name, description, areas, flags, global position, sim name, snapshot, dwell, sale price and auction id into a typed record; LIVE-VERIFIED alongside the request.'
    'MuteListRequest' = 'Sends the viewer MuteListRequest (agent, session, saved CRC; zero forces the file) so the simulator answers MuteListUpdate or UseCachedMuteList; LIVE-VERIFIED: a zero-CRC request produced the stored mute file, which downloaded and parsed through Xfer.'
    'OfferCallingCard' = 'Sends the offer wire form and reads the relayed 64-byte offer (agent, session, destination, transaction id) into a typed event; LIVE-VERIFIED: the peer received the offer with the matching transaction id.'
    'AcceptCallingCard' = 'Sends the viewer accept body (transaction id plus a variable folder block) and the peer inventory receives the calling card; LIVE-VERIFIED: the card appeared in the recipient Friends folder.'
    'DeclineCallingCard' = 'Sends the viewer decline body (transaction id only); the viewer also answers DoNotDisturb automatically, which this API leaves to the caller.'
    'MoneyTransferRequest' = 'Sends the viewer give_money body (gift type 5001, pack_transaction_flags 0, AP_EMPTY aggregate permissions) and resolves the sender MoneyBalanceReply; LIVE-VERIFIED: a L\ gift moved the payer 156 -> 155 and the peer 0 -> 1.'
    'ObjectBuy' = 'Sends the viewer buy body (group/category ids plus local id, sale type and price per object) and returns the buyer MoneyBalanceReply, including explicit failure rows; LIVE-VERIFIED: a L\ sale moved ownership and funds, both bots confirmed by readback.'
    'RegionHandleRequest' = 'Sends the viewer landmark region-handle request (region UUID only) reliably and unencoded and resolves the matching RegionIDAndHandleReply with a 20 s deadline.'
    'RegionIDAndHandleReply' = 'Reads the region UUID and handle, resolves the pending request and publishes unsolicited replies; LIVE-VERIFIED: the current region UUID resolved to the exact handle we entered through.'
    'MapItemRequest' = 'Sends the viewer map layer request (flags, estate id, godlike, item type, region handle) reliably and resolves the matching MapItemReply by item type.'
    'MapItemReply' = 'Reads the agent/type plus variable X, Y, id, extra rows, resolves the pending layer and publishes unsolicited replies; LIVE-VERIFIED: agent locations returned rows inside the current region grid square.'
    'PacketAck' = 'Explicit and appended ACK handling, retry completion, and bounded ACK batching.'
    'StartPingCheck' = 'Responds with CompletePingCheck and sends idle probes.'
    'CompletePingCheck' = 'Correlates replies to idle probes.'
    'UseCircuitCode' = 'Opens the initial simulator circuit and waits for its ACK.'
    'RegionHandshakeReply' = 'Replies with the supported self-appearance and empty-cache flags.'
    'CompleteAgentMovement' = 'Requests initial region entry after circuit confirmation.'
    'AgentMovementComplete' = 'Validates the initial agent, session, and region before readiness.'
    'AgentIsNowWearing' = 'Sends the viewer compatibility shim with four fixed dummy wearable rows after region entry.'
    'Error' = 'Reads the generic Error AgentData/Data fields and publishes code, token, id, system, message and binary data.'
    'AvatarPickerRequest' = 'Sends the legacy picker query when the capability is absent and resolves the query id.'
    'AvatarPickerReply' = 'Reads AgentID/QueryID plus id/first/last rows and completes the matching legacy picker search.'
    'AssetUploadComplete' = 'Fully implemented. Reads UUID/Type/Success, completes the matching legacy upload by asset id and type, and publishes the legacy upload result.'
    'GrantUserRights' = 'Sends the viewer rights block for one related resident and applies the resulting ChangeUserRights push.'
    'AgentThrottle' = 'Sends the headless client throttle profile after entry.'
    'AgentHeightWidth' = 'Sends the world view size the viewer reports (height, then width) with the circuit code and a zero generation counter; replies nothing.'
    'AvatarPropertiesRequest' = 'Sends the legacy profile request (agent, session, avatar) reliably and unencoded, matching the reply by avatar id with a 20 s deadline.'
    'AvatarGroupsReply' = 'Reads the target avatar''s listed groups (powers, notices, title, id, name, insignia) plus the listed-in-profile flag, filters the agent and publishes a typed event; requested through AvatarPropertiesRequest.'
    'AvatarPropertiesReply' = 'Reads the legacy profile text (Variable 2 about text, first-life text, born-on, URL, charter-member index or text, flags), filters the agent and publishes unsolicited replies.'
    'DirPlacesQuery' = 'Sends the viewer place query with the category byte, the always-empty region name and QueryStart paging, then correlates the reply by query id.'
    'DirPlacesReply' = 'Reads the variable QueryData id, place rows and status rows, pairs each row with its status by index and matches the pending query.'
    'DirClassifiedQuery' = 'Sends the viewer classifieds query with the byte-packed PG/mature/adult flags, the category and QueryStart paging, then correlates the reply by query id.'
    'DirClassifiedReply' = 'Reads the variable classified rows (id, name, U8 flags, creation/expiration dates, listing price) plus the status rows, pairs them by index and matches the pending query.'
    'DirFindQuery' = 'Sends the viewer directory query (Zerocoded when it shortens the datagram, QueryStart paging, DFQ flag masks) and correlates the reply by query id with a 20 s timeout.'
    'DirPeopleReply' = 'Reads the agent and query id plus variable person rows (name parts, group, online, reputation), matching the pending query and ignoring other agents.'
    'DirGroupsReply' = 'Reads the agent and query id plus variable group rows (name, members, search order), matching the pending query.'
    'EstateCovenantRequest' = 'Sends the viewer covenant request (AgentData only) reliably and unencoded and resolves the next EstateCovenantReply with a 20 s deadline.'
    'EstateCovenantReply' = 'Reads the covenant id and timestamp, the estate name and the estate owner, publishes an immutable event and reports a null covenant id as an estate without a covenant asset.'
    'EconomyData' = 'Reads the seventeen published economy values, caches them on the session and publishes an immutable event; the simulator sends it unprompted.'
    'TelehubInfo' = 'Reads the telehub object, its fallback transform and the spawn points, caches the hub and publishes it; a null object id clears the cached hub without an event.'
    'FeatureDisabled' = 'Reads the error text, agent and transaction and publishes a typed event only for this agent.'
    'HealthMessage' = 'Reads the single F32 health percentage, caches it on the session and publishes SimHealthEvent; the simulator sends it on region entry.'
    'UUIDNameRequest' = 'Sends the variable UUIDNameBlock id list the viewer name cache batches, up to 64 ids per message and without an agent header.'
    'UUIDNameReply' = 'Reads the reply rows, applies the LLDefaultName normalization (empty last name becomes Resident) and fills the session name cache.'
    'UUIDGroupNameRequest' = 'Sends the same UUIDNameBlock list for group ids.'
    'UUIDGroupNameReply' = 'Reads the group name rows into the same cache and publishes them with the agent name events.'
    'MeanCollisionAlert' = 'Reads the variable collision rows (victim, perpetrator, time, magnitude, type) and publishes them as CollisionAlertEvent.'
    'LoadURL' = 'Reads the object name/id, owner, group flag, message and URL and publishes LoadUrlRequestedEvent; the client never fetches or opens the URL.'
    'InitiateDownload' = 'Reads the target agent and both file names, ignores messages for other agents and publishes FileDownloadRequestedEvent without writing any file.'
    'ImageNotInDatabase' = 'Reads the missing image id and publishes ImageNotFoundEvent.'
    'EventInfoRequest' = 'Sends the viewer event-panel request (agent, session, event id) and correlates the reply by event id with a 20 s deadline.'
    'EventInfoReply' = 'Reads the full event record (creator, name, category, String16 description, dates, duration, cover, amount, sim, global position, flags) for this agent and publishes EventInfoReceivedEvent.'
    'EventNotificationAddRequest' = 'Sends the viewer event-notifier add request; the simulator sends no reply.'
    'EventNotificationRemoveRequest' = 'Sends the viewer event-notifier remove request; the simulator sends no reply.'
    'ViewerFrozenMessage' = 'Reads the BOOL frozen state, caches it and publishes FrozenStateChangedEvent only when it changes.'
    'GameControlData' = 'Sends the viewer game-controller state (canonical axes/buttons, action mode, semantic axes/buttons) unreliably with a wrapping packet number, change-paced at 1/45 s with a 100 ms x4 resend backoff, only where the region advertises GameControlEnabled.'
    'ViewerEffect' = 'Parses inbound effect rows on agent and child circuits and sends point, spiral, beam, point-at, look-at and reset-skeleton rows.'
    'AgentPause' = 'Sends the viewer pause self-report with a shared increasing serial number to the active circuit and every open neighbour.'
    'AgentResume' = 'Sends the viewer resume self-report from the same counter; nothing replies, so only the return of object updates proves it.'
    'AgentFOV' = 'Sends the vertical field of view plus the circuit code and a zero generation counter, rejecting non-finite or out-of-range angles.'
    'VelocityInterpolateOn' = 'Sends the administrative velocity-interpolation toggle reliably and unencoded to the agent region host only, matching LLViewerControl and not broadcasting to neighbours. Offline-verified.'
    'VelocityInterpolateOff' = 'Sends the administrative velocity-interpolation clear reliably and unencoded to the agent region host only, matching LLViewerControl and not broadcasting to neighbours. Offline-verified.'
    'SetAlwaysRun' = 'Toggles simulator walk/run state.'
    'LogoutRequest' = 'Starts bounded orderly logout.'
    'LogoutReply' = 'Validates peer-confirmed logout and flushes ACKs.'
    'CopyInventoryItem' = 'Copies personal or Library items and correlates the callback.'
    'CreateInventoryItem' = 'Creates personal LSL scripts and plain notecards with correlated simulator callback and owned AIS readback.'
    'ScriptControlChange' = 'Publishes immutable raw script-control takeover/release deltas.'
    'ForceScriptControlRelease' = 'Requests ordinary personal release of all script-held controls; does not infer release from ACK.'
    'TeleportLandmarkRequest' = 'Sends the viewer landmark-teleport request (Zerocoded when it saves bytes) and shares the pending-teleport deadline, cancel and failure path.'
    'TeleportLureRequest' = 'Accepts a lure with the viewer body including the legacy TeleportFlags field; the simulator derives the real flags.'
    'TeleportProgress' = 'Reads the agent, flags and stage text and publishes an immutable progress event only for this agent.'
    'ScriptTeleportRequest' = 'Reads the object name, sim name, position, look at and optional Options flags and publishes a typed offer event; no teleport is implied.'
    'TeleportLocationRequest' = 'Requests a same-region teleport with own-agent local arrival confirmation.'
    'TeleportLocal' = 'Validates local arrival and updates position, heading and flight before a reliable camera update.'
    'TeleportFailed' = 'Rejects a pending same-region teleport on an own-agent failure reply.'
    'MoveInventoryItem' = 'Moves, trashes, and restores personal items with AIS readback.'
    'ObjectDetach' = 'Detaches a known local attachment object.'
    'ObjectDelete' = 'Deletes a freshly confirmed owned root with Force false; waits for simulator scene removal.'
    'ObjectName' = 'Changes an owned modifiable object name and verifies properties readback.'
    'ObjectDescription' = 'Changes an owned modifiable object description and verifies properties readback.'
    'ObjectSelect' = 'Sends batched ObjectSelect to each owning region at 254 objects per packet, retains the explicit multi-object selection, and resolves every selected object''s properties; LIVE-VERIFIED selecting two roots, reading both property sets and deselecting both.'
    'ObjectDeselect' = 'Sends batched ObjectDeselect to each owning region for explicit ids or the whole explicit selection and publishes selection changes; LIVE-VERIFIED alongside batched selection.'
    'ObjectProperties' = 'Reads all property fields, including permission/sale data, inventory serial, names, and binary texture UUIDs.'
    'RequestMultipleObjects' = 'Addresses each request to the object or cache-miss region, including neighbour circuits; ObjectUpdateCached probes keep per-object CRCs and send CacheMissType 1 for a stale row and 0 for a total miss, in bounded batches of 64; state reads wait for UUID-matched full/compressed rows. Offline-verified.'
    'ObjectUpdateCached' = 'Keeps each observed row CRC and probes cached rows like LLViewerRegion::probeCache: a CRC hit applies UpdateFlags with no request, a mismatch requests CacheMissType 1 and an unknown id type 0; pending requests stay deduped and cleared on resolved or killed rows. Offline-verified.'
    'ObjectMaterial' = 'Changes an owned modifiable root legacy physical material with full-state readback and preservation of opaque upper material-byte flags.'
    'ObjectClickAction' = 'Edits owned modifiable root click-action metadata with fresh local identity and matching world-state readback; Buy requires existing sale state. Does not execute the action.'
    'MoveTaskInventory' = 'Copies or moves task content: a copyable item must retain its task source, a non-copyable item must disappear from it, and any observed object with effective modify rights can be addressed. Requires new-item notification, destination AIS readback and source-outcome confirmation. Offline-verified for both outcomes.'
    'ObjectPermissions' = 'Changes supported group/everyone/next-owner bits on an owned root with Override false, rights/policy validation and exact affected-mask properties readback.'
    'ObjectGrab' = 'Starts a menu touch or grab-driven drag with a zero center offset and explicit unknown-pick surface fields; drag completion requires observed movement, not ACK.'
    'ObjectGrabUpdate' = 'Streams grab-driven drag updates with the full object UUID, zero initial offset, region grab position and elapsed milliseconds; requires observed root movement.'
    'ObjectDeGrab' = 'Ends a menu touch or releases a grab, queued even when the drag fails or times out; response must be observed separately.'
    'ObjectSaleInfo' = 'Sets owned modifiable root sale type/price with a fresh local identity and matching ObjectProperties readback; no purchases, listings or money transfers.'
    'ObjectImage' = 'Replaces one root face texture while preserving the other face legacy texture-entry fields and confirming both the submitted block and the properties face UUID; no asset uploads, tint/glow/material edits or child faces.'
    'AgentAlertMessage' = 'Publishes validated recipient-specific modal/text simulator alerts.'
    'AlertMessage' = 'Publishes text and structured notification fields with optional addressed-agent validation.'
    'ActivateGestures' = 'Queues activation for a gesture added to the current outfit.'
    'DeactivateGestures' = 'Queues deactivation for a gesture removed from the current outfit.'
    'DetachAttachmentIntoInv' = 'Falls back to inventory-item detach when no local object ID is known.'
    'AgentDataUpdateRequest' = 'Requests active-group data.'
    'ActivateGroup' = 'Selects the active group.'
    'GroupRoleDataRequest' = 'Requests group roles with request correlation.'
    'GroupRoleDataReply' = 'Reads paged role replies and completes at the reported total.'
    'GroupTitlesRequest' = 'Requests available group titles.'
    'GroupTitlesReply' = 'Reads request-correlated title replies.'
    'FindAgent' = 'Sends the viewer hunter/prey request and reads LocationBlock replies into FriendLocationEvent.'
    'TrackAgent' = 'Sends the prey id on TrackAsync and a null prey on UntrackAsync after the initial FindAgent request.'
    'CreateGroupRequest' = 'Validates the viewer 4-35 printable ASCII name and sends the full group profile; the grid fee applies and live tests never create a group.'
    'CreateGroupReply' = 'Reads the created group id, success and server message, completes the pending create and refreshes agent data on success.'
    'JoinGroupRequest' = 'Checks the login membership cap and optional enrollment fee against balance, then sends the group id; live tests never join a group.'
    'JoinGroupReply' = 'Correlates the group id and success, completes the pending join and refreshes agent data on success.'
    'GroupMembersRequest' = 'Requests the legacy roster with request correlation; used when the GroupMemberData capability is absent.'
    'GroupMembersReply' = 'Collects distinct member rows to the reported total and treats a zero count as a completed empty roster.'
    'LeaveGroupRequest' = 'Requests leaving a group.'
    'LeaveGroupReply' = 'Validates and reports the leave result.'
    'InviteGroupRequest' = 'Sends free group invitations with an optional role.'
    'GroupProfileRequest' = 'Requests the profile for an existing group.'
    'GroupProfileReply' = 'Reads settings, counts, powers, founder, and the owner role.'
    'GroupRoleMembersRequest' = 'Requests role-to-member assignments with a request ID.'
    'GroupRoleMembersReply' = 'Collects distinct assignments to the reported total.'
    'GroupRoleChanges' = 'Adds or removes one member in a specified role.'
    'GroupRoleUpdate' = 'Creates, edits, and deletes custom roles; creation returns the actual server role ID.'
    'GroupTitleUpdate' = 'Selects a title by role ID; read GroupTitlesReply to verify.'
    'EjectGroupMemberRequest' = 'Requests ejection of one other group member.'
    'EjectGroupMemberReply' = 'Matches the group and requesting agent and reports success or rejection.'
    'UpdateGroupInfo' = 'Queues group settings replacement; verified offline only.'
    'GroupNoticesListRequest' = 'Requests stored group notice history.'
    'GroupNoticesListReply' = 'Publishes typed pages; the protocol supplies no final-page marker.'
    'GroupNoticeRequest' = 'Requests an individual stored notice by UUID.'
    'GetScriptRunning' = 'Requests running/compiler state for an owned task script and waits for a matching EventQueueGet ScriptRunningReply; deprecated UDP reply is not implemented.'
    'SetScriptRunning' = 'Sets owned modifiable task-script running state and confirms a matching event-queue state readback; ACK alone is insufficient.'
    'ScriptReset' = 'Queues a reset request for an owned modifiable task script; no protocol reset-completion reply exists and execution must be observed separately.'
    'RemoveTaskInventory' = 'Removes one item from any observed object with effective personal or active-group modify rights, including linked children, and confirms absence through full RequestTaskInventory capability readback; no personal Trash mutation or ACK-only completion.'
    'AgentGroupDataUpdate' = 'Fully implemented. Applies the deprecated UDP membership rows (group, name, powers, contribution, list-in-profile) and refreshes active group data.'
    'AgentDropGroup' = 'Fully implemented. Removes the membership and refreshes agent group data after the deprecated UDP drop.'
}

$partial = @{
    'ParcelPropertiesUpdate' = 'Partial. Posts the viewer LLSD map when the capability is granted and falls back to the Low 198 UDP body, behind an owner/GP_LAND_OPTIONS/estate gate; the per-field About Land power matrix is not modeled.'
    'EstateOwnerMessage' = 'Partial. Sends the viewer method/invoice/ParamList command under the estate-manager/region-owner gate (null TransactionID, empty-list placeholder row) and publishes parsed inbound commands/replies from main and neighbour circuits; individual estate tools remain.'
    'AssetUploadRequest' = 'Fully implemented. Sends the legacy AssetBlock upload (transaction, type, flags, inline data) and serves over-MTU bytes to a simulator RequestXfer VFile; the fallback creates and reads back the inventory item when NewFileAgentInventory is absent.'
    'SetGroupContribution' = 'Sends the viewer own weekly contribution for one group; the simulator sends no reply, and the live check could not run because the Bad Coders group UUID is not discoverable to a late subscriber (no membership list is cached and the directory does not index it).'
    'SetGroupAcceptNotices' = 'Sends the viewer notice subscription and list-in-profile flags for one group; no reply is expected, so verification is the same offline-only status as the contribution setter.'
    'ChangeInventoryItemFlags' = 'Sends the viewer landmark-visited flag write (LLTracker::setLandmarkVisited sends it unconditionally) with item/flag rows; AIS stays authoritative, so readback is required.'
    'MoveInventoryFolder' = 'Sends the viewer folder move with the re-timestamp stamp (LLViewerInventoryCategory::updateParentOnServer sends it unconditionally, and folder-to-trash moves do too).'
    'SaveAssetIntoInventory' = 'Reads the agent, item and new asset id and publishes a typed event; the simulator sends it when an existing item gained a new asset. Offline-verified only.'
    'RemoveInventoryFolder' = 'Reads the agent plus variable folder ids and publishes a typed removal event; folders carry their contents, so no per-item event is fabricated.'
    'RemoveInventoryObjects' = 'Reads the agent with variable folder and item id blocks and publishes both lists as one immutable event.'
    'DerezContainer' = 'Reads the object id and the simulator delete flag and publishes a typed event; the viewer uses it to refresh received items.'
    'DirEventsReply' = 'Reads the agent and query id plus variable event rows (owner, name, event id, date text, unix time, flags) and pairs each row with its status by index; a live query was answered.'
    'MoneyBalanceRequest' = 'Read-only own-agent balance query using the viewer null transaction ID; serialized, actor-bound pre-send snapshot and newer pure reply required. No uniquely correlated transaction or transfers.'
    'MoneyBalanceReply' = 'Typed own-agent currency/land-credit updates and optional raw transaction metadata, with stale rejection and redacted diagnostics. No payment workflow, transaction history or purchase notifications.'
    'RevokePermissions' = 'Queues object-scoped revocation of the authenticated avatar animation/override grants only; rejects server-unsupported bits. Script mask readback proves revocation, not ACK. No combined region-wide stop/reset/stand workflow.'
    'ScriptDialog' = 'Typed explicit button/text-box prompts, optional owner metadata, local muting and bounded lifetime state. No rendering or external-content opening.'
    'ScriptDialogReply' = 'Reliable zero-code-eligible original button label/index or explicit UTF-8 text, including empty submission; local Ignore sends nothing. Script listen observation proves delivery.'
    'ScriptQuestion' = 'Typed explicit consent prompts with optional experience metadata, stale/replaced request protection and bounded lifetime state. No automatic grants or experience/estate/land workflows.'
    'ScriptAnswerYes' = 'Reliable unencoded explicit ordinary permission subset or zero denial; experience-associated grants rejected. Queueing/ACK is not script-confirmed consent.'
    'UserReport' = 'Legacy zero-coded abuse report in template field order, used when SendUserReport is not granted; the capability POST carries the same viewer report map. No live report is filed by the audit.'
    'ClassifiedInfoUpdate' = 'Creates or edits a classified in template field order and confirms it with ClassifiedInfoRequest. Creating one costs L$50 on the live grid.'
    'ClassifiedDelete' = 'Sends the classified id for deletion; the dataserver has no direct reply.'
    'RezObjectFromNotecard' = 'RezData permission slam plus NotecardData and the embedded InventoryData item id in template order; caller supplies the notecard item permissions.'
    'MapBlockRequest' = 'Requests world-map ranges with the layer flag and single-region existence checks with MAP_SIM_RETURN_NULL_SIMS in template field order; LIVE-VERIFIED in both modes.'
    'MapNameRequest' = 'Requests ordinary named-region metadata with layer 2, estate 0 and Godlike false; exact-name lookup with matched reply, no full prefix-search aggregation.'
    'MapBlockReply' = 'Reads typed immutable region rows, grid handles and raw metadata; handles named null terminators and exact-name confirmation. No map rendering/items or globally ordered cache.'
    'TransferRequest' = 'Requests owned script source or plain notecard bytes through inventory authorization on asset channel 2/source 3; no arbitrary file, estate or unowned transfers.'
    'TransferInfo' = 'Validates matching inventory-transfer context, resolved source asset and bounded size for the script-source and plain-notecard receivers.'
    'TransferPacket' = 'Reassembles bounded script-source and plain-notecard bytes with out-of-order/duplicate handling and requires exact size plus Done status; no general push/file transfer.'
    'TransferAbort' = 'Handles matching source abort and queues reliable receiver abort on failed/canceled script-source or notecard downloads.'
    'AgentRequestSit' = 'Requests a fresh observed root seat with explicit local offset; requires matching approval and self-parenting. Compound/moving seats and full navigation are absent.'
    'AvatarSitResponse' = 'Reads all typed sit/camera fields, handles already-seated AutoPilot replies, and confirms self-parenting. Headless camera directives are not applied.'
    'AgentSit' = 'Sends reliable unencoded sit confirmation only after observed approach arrival when not already seated; ordering is offline-verified, with no live approach claim.'
    'RezScript' = 'Creates LSL or Lua scripts with the active group, viewer subtype flags and the optional NewScriptInfo template block, or copies personal scripts; verifies task metadata/source/runtime and retained personal originals. Destructive no-copy drops are excluded.'
    'CloseCircuit' = 'The transport validates the empty control body; the session otherwise treats socket closure as local teardown.'
    'AgentUpdate' = 'Implements headless movement, camera vectors, control flags, and FINISH_ANIM, not every viewer control/state field.'
    'AgentAnimation' = 'Starts/stops one animation with self signaled-state confirmation; preserves jump and removed-attachment cleanup. No batch control, arbitrary duration handling, or override reset.'
    'ObjectAdd' = 'Creates cube/cylinder/sphere/torus volumes with explicit region routing, RayTargetID, surface-point or simulator-raycast placement, and confirms selected creation plus ownership; LIVE-VERIFIED with an explicit target that placed the new cube on the target''s top face and both bots read the same position. Prism/tube/ring/sculpt/mesh kinds are absent.'
    'DeRezObject' = 'Supports all viewer destinations, active-group AgentBlock, one shared transaction id, up to 250 roots per packet and 254 packet numbers, routes to the object region, and permits transferable copyable roots owned by another resident; the single-object take-copy helper remains one root per request.'
    'DeRezAck' = 'Matching transaction failures reject pending take-copy. Success is not inventory creation confirmation; actual new item and AIS readback are required.'
    'RezObject' = 'Rezzes owned copyable personal single-root inventory objects with explicit target-region routing, RayTargetID, viewer ray/metadata fields and original retention. Requires selected world-root/property readback; excludes no-copy, coalesced, Library/Trash/task/notecard sources and the viewer''s edit-mode RezSelected/RemoveItem variants.'
    'UpdateTaskInventory' = 'Edits task-item name/description or inserts a notecard, gesture, material or settings item into any object with effective modify rights, using item key 0 and preserved wire metadata; insertions require exact authorized task/personal bytes and retained origins. No whole-item permission/sale edits or arbitrary asset insertion.'
    'MultipleObjectUpdate' = 'Edits one root/child or batches up to 254 roots per region message with position/rotation/scale flags, linked-set and uniform-scale bits, per-root region routing and full-state confirmation; LIVE-VERIFIED moving two roots in one message with both bots reading the new positions. Single uniform scale plus rotation still uses the separate rotation packet.'
    'ObjectFlagUpdate' = 'Edits owned root behavior flags or ExtraPhysics shape/density/friction/restitution/gravity, preserving omitted state and confirming peer readback; child/attachment changes are excluded.'
    'ParcelPropertiesRequest' = 'Sends the selected-parcel form to any observed region circuit and the viewer hover form (-50000, SnapSelection false) to the active region; hover replies are published without replacing the agent parcel. Offline-verified only because the current grid no longer sends this reply over UDP.'
    'ParcelProperties' = 'Parses every ParcelData field (counts, auction/claim dates, AABB and bitmap, prim totals, media autoscale, buyer/snapshot ids, user location/look-at, age/access/environment blocks) with typed flag helpers; routes selected/hover/collision/agent sequence ids, drops NO_DATA and stale agent replies, and follows a selected reply with all access-list sections plus dwell. LIVE-BLOCKED: the template is UDPDeprecated and this grid never sent a reply.'
    'ParcelDwellRequest' = 'Requests the dwell counter for a parcel local id; offline-verified only because no live parcel path responded.'
    'ParcelPropertiesRequestByID' = 'Reads a parcel by local id with the selected sequence id, routed to the owning region; offline-verified.'
    'PlacesQuery' = 'Sends the viewer send_places_query shape (agent/session/query id, transaction id, query text, flags, category, sim name) to the active region and resolves the first reply by query id; LIVE-BLOCKED: this grid never answered the UDPDeprecated query.'
    'PlacesReply' = 'Reads AgentData agent/query ids, the transaction id and every owner/name/description/area/flags/global-position/sim/snapshot/dwell/price row, resolves the pending query and publishes every page event.'
    'LandStatRequest' = 'Sends the viewer LandStatRequest (AgentData plus ReportType, RequestFlags, Filter and ParcelLocalID 0) to the active region and resolves the next reply; LIVE-BLOCKED: this grid never answered the UDPDeprecated request.'
    'LandStatReply' = 'Reads RequestData ReportType/RequestFlags/TotalObjectCount and every ReportData task local/id, location, score, name and owner row into a typed report and event.'
    'ParcelAccessListRequest' = 'Requests one access, ban or experience section for a parcel local id, routed to the owning region.'
    'ParcelAccessListReply' = 'Reads the echoed section flag and typed rows, filters null ids, dedupes by id and completes the matching pending section.'
    'ParcelAccessListUpdate' = 'Replaces one access, ban or experience section with the viewer transaction/sections/sequence chunking, the land panel power and region-override gates, and the empty-list null placeholder row.'
    'ParcelReturnObjects' = 'Returns owner, group-set, other or owner-list objects with the viewer return-type flags, dummy TaskID row, owner-list or null OwnerID block and the GP_LAND_RETURN_* modifiability gates.'
    'ParcelSetOtherCleanTime' = 'Sets the parcel auto-return time with the Objects panel any-return-power gate and the viewer changed-value-only commit.'
    'ParcelRelease' = 'Releases the whole parcel to public with the Abandon Land GP_LAND_RELEASE gate and the viewer unencoded body.'
    'ParcelDeedToGroup' = 'Deeds the parcel to its own group with the PF_ALLOW_DEED_TO_GROUP and GP_LAND_DEED gate and the viewer unencoded body.'
    'ParcelDivide' = 'Subdivides a partial region rectangle with the GP_LAND_DIVIDE_JOIN/REGION_FLAGS_ALLOW_PARCEL_CHANGES or estate-manager gate and the viewer unencoded body.'
    'ParcelJoin' = 'Joins a multi-parcel selection larger than PARCEL_UNIT_AREA and with the viewer unencoded bounds body.'
    'ParcelSelectObjects' = 'Highlights parcel objects for the Objects panel filters and the sell-land RT_SELL branch under the matching land powers and estate/region gates; selection only.'
    'ParcelClaim' = 'Claims a public-land rectangle with the active group, IsGroupOwned, Final=true and one ParcelData row under the public/non-multiple and GP_LAND_DEED gates.'
    'ParcelBuy' = 'Buys a for-sale parcel with the viewer price/area, active group, remove-contribution and Final=true under the personal or group canAgentBuyParcel gate.'
    'ParcelBuyPass' = 'Buys a temporary parcel pass with the non-owned/PF_USE_PASS_LIST/not-collision-banned gate and the viewer unencoded LocalID body.'
    'ParcelReclaim' = 'Reclaims a non-public, not-self-owned parcel for the region owner with the viewer unencoded LocalID body.'
    'ModifyLand' = 'Sends the viewer ModifyLand action/brush/seconds/height with the deprecated brush index and extended size, behind the region block-terraform and parcel allow-terraform gates; unreliable.'
    'UndoLand' = 'Sends the viewer AgentData-only per-region terrain undo; unreliable and unencoded.'
    'EjectUser' = 'Ejects or ejects-and-bans an observed other avatar from the parcel under it after the viewer overlay/parcel ownership gate and sends the unencoded reliable body to the target region.'
    'FreezeUser' = 'Freezes or unfreezes an observed other avatar on the parcel under it after the viewer overlay/parcel ownership gate and sends the unencoded reliable body to the target region.'
    'ParcelObjectOwnersRequest' = 'Sends the parcel local id to the owning region.'
    'ParcelObjectOwnersReply' = 'Reads owner/group/count/online rows, filters null owner ids, completes the first page and publishes every page event.'
    'ParcelMediaUpdate' = 'Parses the URL/id/autoscale block and optional extended fields, compares against the agent parcel, applies changed fields and publishes the state; no media playback.'
    'ParcelOverlay' = 'Stores each validated 1 KiB chunk per region and exposes ownership, sound-local, west/south line flags, owned ratio and the viewer encroachment helpers for axis-aligned boxes. LIVE-VERIFIED: four chunks decoded on Sandbox Island, the avatar cell was Owned with sound-local set and ratio 1, and single-cell IsOwned/EncroachesOwned/EncroachesOnUnowned matched the raw overlay byte.'
    'ParcelMediaCommandMessage' = 'Reads flags, command and time and applies the viewer command semantics (STOP, PAUSE, PLAY/LOOP resume, UNLOAD and TIME seek) to a typed ParcelMediaPlaybackState, publishing the agent parcel id and playback updates. Offline-verified.'
    'ParcelDwellReply' = 'Reads the parcel id and dwell value and resolves the matching pending request; offline-verified only.'
    'UpdateMuteListEntry' = 'Adds one agent/object/group mute entry with typed name/type/flags and applies it to local chat filtering; the stored list itself is only loaded through the unsupported legacy xfer download.'
    'RemoveMuteListEntry' = 'Removes only mute entries this client added in the session, refusing unrelated ids; no server readback.'
    'MuteListUpdate' = 'Publishes the offered mute-list filename as an event; the file requires the legacy xfer download this client does not implement.'
    'UseCachedMuteList' = 'Publishes the simulator''s directive to keep using the cached mute list as a typed event.'
    'SimStats' = 'Reads region coordinates/flags, object capacity, up to 256 performance counters, process id and optional extended flags into a typed snapshot and event; read-only diagnostics with no rendering.'
    'RequestRegionInfo' = 'Sends the read-only region information request that any resident may use; one pending request at a time with a bounded timeout.'
    'RegionInfo' = 'Reads the core name/estate/flags/access/limits/sun fields and the optional product and extended-flag blocks, tolerating a truncated optional tail; no estate or god edits.'
    'SimulatorViewerTimeMessage' = 'Reads the world clock, day/year length, sun direction, phase and angular velocity into a typed event; no sky rendering.'
    'ObjectAnimation' = 'Reads the animated object id and its animation/sequence rows, replaces the per-object set, retains up to 1024 objects and publishes immutable events; observation only, with no control avatar, rendering or capability transport.'
    'SoundTrigger' = 'Sends the viewer sound trigger (sound id and gain) for a headless preview and reads positional sound triggers, attached sounds, gain changes and preload rows into immutable events, applying the viewer mute, maturity and parcel SoundLocal filters; no audio playback or attenuation.'
    'AttachedSound' = 'Reads the object-attached sound asset, owner, gain and flags and publishes an event; no looping playback or volume policy.'
    'AttachedSoundGainChange' = 'Reads the object id and new gain and publishes an event; no audio engine.'
    'PreloadSound' = 'Reads bounded sound/object/owner triples (maximum 64 rows) and publishes them as a preload event without preloading or caching assets.'
    'CoarseLocationUpdate' = 'Replaces the coarse map-avatar picture with one-metre X/Y and four-metre Z rows, keeps you/prey indices, rejects mismatched agent-ID counts and oversized bodies, and publishes typed events; no precise positions, rendering, or HTTP delivery node.'
    'RequestObjectPropertiesFamily' = 'Sends the request to the object region host, including neighbour circuits, with caller-selected RequestFlags (null, complaint report 0x02 or pay 0x04), and waits for the matching reply. Offline-verified.'
    'ObjectPropertiesFamily' = 'Reads the single owner/group/mask/sale/category/last-owner/name/description block, resolves only the matching pending object, publishes unsolicited replies as events, and ignores malformed or mismatched bodies.'
    'GenericMessage' = 'Sends the avatarclassifiedsrequest and pickinforequest generic methods with empty transaction/invoice ids and ordered string parameters; only these confirmed viewer methods are exposed, and incoming GenericMessage is not dispatched.'
    'AvatarClassifiedReply' = 'Reads the target avatar id and classified id/name rows, resolves only the matching pending classifieds request, publishes unsolicited replies as immutable events, and rejects truncated or trailing bodies.'
    'ClassifiedInfoRequest' = 'Requests one classified detail by id and correlates the reply by classified id.'
    'ClassifiedInfoReply' = 'Reads the full classified record including the String16 description, global position, parcel name, flags and listing price, resolving only the matching pending read.'
    'PickInfoReply' = 'Reads the pick block including the String16 description, creator, parcel, snapshot, global position, sort order and enabled flag, resolving the matching pending pickinforequest read or publishing an immutable event.'
    'PickInfoUpdate' = 'Creates or edits a pick from a validated draft with a fixed false TopPick, then confirms it by polling the pickinforequest readback until the dataserver-stored name appears.'
    'PickDelete' = 'Deletes one of the logged-in avatar''s picks and requires the follow-up pickinforequest readback to stop answering before reporting success.'
    'GroupAccountSummaryRequest' = 'Requests the group money summary with a fresh request id and the viewer''s interval days/current-interval pair; the reply must echo both.'
    'GroupAccountSummaryReply' = 'Reads the balance, credit/debit totals, per-source tax current and estimate rows, non-exempt member count and tax dates, matching only the pending request id.'
    'GroupAccountDetailsRequest' = 'Requests the group money detail rows for the viewer''s interval with a fresh request id.'
    'GroupAccountDetailsReply' = 'Reads the start date and Description/Amount rows, resolves the pending request, and publishes every later page carrying an open request id as a typed event so the caller sees multi-packet histories. Offline-verified.'
    'GroupAccountTransactionsRequest' = 'Requests the group money transaction rows for the viewer''s interval with a fresh request id.'
    'GroupAccountTransactionsReply' = 'Reads the start date and Time/User/Type/Item/Amount rows, resolves the pending request and accumulates every later page with an open request id into a cumulative typed event. Offline-verified.'
    'CrossedRegion' = 'Swaps the active transport and circuit for the announced destination, re-seeds capabilities from its seed URL, resets scene/object state and reruns the handshake/movement startup; verified offline with two fake simulators, not live.'
    'TeleportStart' = 'Publishes the simulator teleport flags as an immutable event while a remote teleport is pending.'
    'TeleportFinish' = 'Validates the agent id and promotes the destination simulator through the same region swap as CrossedRegion; the remote request, cancel and promotion are offline-verified, not live.'
    'TeleportCancel' = 'Sent when a pending cross-region teleport is cancelled or times out and publicly exposed for simulator-initiated TeleportStart flows; a late TeleportFinish still promotes the region. Offline-verified.'
    'RequestPayPrice' = 'Sends the ObjectData-only body reliably and unencoded exactly like LLFloaterPay and resolves the matching PayPriceReply without moving money.'
    'PayPriceReply' = 'Reads the object id, default pay price and Variable quick-pay button rows, resolving only the pending request and publishing unsolicited replies as typed events.'
    'ObjectSpinStart' = 'Sends the viewer spin-tool start body (agent, session, object) reliably and publishes a typed started event; the simulator applies the spin.'
    'ObjectSpinUpdate' = 'Sends one spin step with the composed rotation in the viewer three-float quaternion form; confirmation is left to the ordinary object updates.'
    'ObjectSpinStop' = 'Stops the spin tool for one object and publishes a typed stopped event.'
    'SetFollowCamProperties' = 'Reads the camera source object and its typed property rows (viewer FOLLOWCAM_* wire ids and floats; the simulator translates LSL CAMERA_* ids), tracks the latest row set per source and publishes an immutable event.'
    'ClearFollowCamProperties' = 'Reads the source object id, drops its tracked parameter rows and publishes a cleared event.'
    'CameraConstraint' = 'Reads the collision plane vector4 and publishes it as typed state and an event; no rendering or camera movement is implied.'
    'RequestXfer' = 'Requests one simulator file by name and cache path with a fresh random xfer id, temporary delete flag, null VFileID and VFileType -1, matching LLXfer_Mem::request; callers can pass any filename such as an offered mute list.'
    'SendXferPacket' = 'Reassembles a file from encoded packet numbers (28-bit sequence plus last-packet bit), reads the declared size from packet 0, confirms every accepted packet, re-confirms a resent previous packet, and rejects overflow or a size mismatch.'
    'ConfirmXferPacket' = 'Sent for each accepted data packet with the decoded packet number on the same circuit.'
    'AbortXfer' = 'Sent with result -1 when the caller cancels or the deadline expires before the file completes.'
    'EnableSimulator' = 'Opens a neighbour simulator circuit with the agent session circuit code, runs its RegionHandshake/RegionHandshakeReply and ping replies on a dedicated transport, and publishes immutable announced/ready/confirmed events; capabilities are seeded only when the region becomes active.'
    'DisableSimulator' = 'Closes every neighbour link and publishes a typed closed event; an empty body is required.'
    'ConfirmEnableSimulator' = 'Accepted only from a neighbour circuit and only for this agent and session, then published as a typed confirmation.'
    'Undo' = 'Sends AgentData(agent, session, active group) plus ObjectData UUIDs reliably and unencoded, grouped per object region and chunked at 254 rows; the default sends roots only and Edit Linked Parts sends children first. LIVE-VERIFIED: moving a bot-owned cube and sending Undo returned it to the exact original position, and the observer bot read the same position.'
    'Redo' = 'Sends Redo with the viewer region grouping, root-only default and children-first Edit Linked Parts ordering, reliably and unencoded. LIVE-VERIFIED: Redo restored the moved position on both bots after Undo.'
    'NameValuePair' = 'Reads TaskData.ID and each NVPair string, applies additions and replacements to the observed object name-value map, honours read-only pairs, and publishes the updated object snapshot; unknown objects are ignored. Offline-verified.'
    'RemoveNameValuePair' = 'Reads TaskData.ID and each NVPair string and removes the matching name from the observed object name-value map, publishing the updated snapshot; unknown objects are ignored. Offline-verified.'
    'GenericStreamingMessage' = 'Reads the u16 method and its Variable 2 payload, decodes the 0x4175 glTF material override notation (object local id, face list, per-face tex/bc/ec/mf/rf/am/ac/ds and up to four ti texture transforms) with a bounded LLSD notation parser capped at the viewer''s 45 faces, keeps the latest full override list per region and local id (faces absent from te reset and an empty te clears it), resolves the object id in the sending region including neighbour circuits, and publishes immutable merged-state events with a region-aware readback; unknown methods and malformed notation are ignored.'
    'ObjectAttach' = 'Attaches one owned world root to a validated attachment point with the add flag and packed rotation, confirming a non-zero parent; no HUD layout, rendering or body-part work.'
    'ObjectDrop' = 'Drops one attachment back to a world root and confirms the parent clears while ownership stays.'
    'ObjectOwner' = 'Claims, deeds or releases one owned root with the viewer''s self/null-owner header combinations and confirms owner/group through properties readback; group-power and land authority stay server-enforced and no override bit is set.'
    'ObjectGroup' = 'Associates or clears one owned root''s group with group readback; root-only and ownership-required.'
    'ObjectIncludeInSearch' = 'Toggles one owned root''s search flag and confirms FLAGS_INCLUDE_IN_SEARCH from full-update readback; root-only.'
    'ObjectDuplicate' = 'Duplicates one owned copyable root with the active group, region-local offset, selectable FLAGS_CREATE_SELECTED and per-region routing, then confirms a new owned root from observed additions; multi-root batches, attachments and god/estate modes are absent.'
    'ObjectDuplicateOnRay' = 'Duplicates one owned copyable root along the create tool ray with the active group, selectable flags, bypass/intersection/copy-centers/copy-rotates bits, an optional null target and per-region routing; server final placement is accepted rather than assumed. Multi-root batches remain absent.'
    'ObjectExtraParams' = 'Sets one light, flexible, sculpt or projector-light parameter on an owned modifiable root with sequential typed packing and full-update readback; clearing resends the last reported data with inUse false, and reflection-probe/render-material types are excluded.'
    'ObjectShape' = 'Edits an owned modifiable root full 23-byte viewer volume parameter block or converts between four presets with full-state confirmation; compressed-update sculpt/mesh merging is absent, and sculpt mapping travels through ObjectExtraParams.'
    'ObjectLink' = 'Links up to 254 owned modifiable roots with root-first framing and requested-part parent readback; larger batching is absent.'
    'ObjectDelink' = 'Extracts specified owned modifiable parts and confirms unparented state; unknown parents/attachments and advanced physics-shape normalization are excluded.'
    'ObjectUpdate' = 'Reads each ObjectData row through the viewer layout: full-precision 60/76/124/140-byte motion (position, velocity, acceleration, rotation vector, omega), State, complete name-value list, texture entry, text/color, media URL, shape and typed extra parameters. Offline-verified.'
    'ObjectUpdateCompressed' = 'Decodes packed volume parameters as the primitive shape, TextureEntry, typed extra parameters (cleared when absent), SpecialCode omega with acceleration reset, State and the complete name-value list, and admits avatars and other nonzero pcodes to the scene tracker. Offline-verified.'
    'ImprovedTerseObjectUpdate' = 'Reads the packed Data row (position, velocity, acceleration, rotation, omega), applies terse-versus-full ordering and ignores the template TextureEntry variable exactly as the viewer compressed terse handler does. Offline-verified.'
    'KillObject' = 'Retires tracked scene identities and attachments, publishes object removal, and completes pending owned-root removal waits.'
    'RemoveInventoryItem' = 'Publishes personal inventory removal notifications; not used to delete items.'
    'AvatarAnimation' = 'Drops rows whose sender is not the self agent or a scene-tracked avatar object, then publishes immutable self/peer signaled snapshots with per-avatar packet ordering, bounded tracking, and available sources; preserves self jump/attachment handling. No rendering. Offline-verified.'
    'UpdateCreateInventoryItem' = 'Reads the full legacy item payload, publishes the typed notification, and schedules the viewer AIS item refresh under the inventory lifecycle gate; the refreshed item is published as InventoryItemRefreshedEvent. Offline-verified against a mocked AIS item.'
    'BulkUpdateInventory' = 'Reads own-agent inventory creation/copy rows, transaction and optional asset identity for callbacks and owned-world take-copy; verifies actual inventory state. Not a full inventory sync engine.'
    'ChatFromViewer' = 'Sends channel-zero whisper, say, and shout only.'
    'ChatFromSimulator' = 'Publishes audible nearby chat; typing and not-audible traffic are filtered.'
    'RegionHandshake' = 'Reads the simulator name and fields required for startup and server-side appearance support.'
    'AvatarAppearance' = 'Reads the self appearance document: appearance and COF versions, flags, hover offset and attachment rows, exposing them through a typed event and reporting the COF version that confirms a bake; texture and visual-parameter state is not interpreted.'
    'KickUser' = 'Recognized for diagnostics but no typed reason/event is exposed.'
    'ImprovedInstantMessage' = 'Filters muted senders and groups across direct messages, notices, invitations and inventory offers, force-declines muted and DND task offers with InventoryDeclined/TaskInventoryDeclined, parses lure buckets (region handle, position, look-at, rating) against login access flags, auto-declines inaccessible lures with the maturity-exceeded direct IM plus TeleportDeclined, reports maturity increases, and packs group-notice attachments as the viewer LLSD item/owner bucket. Resident inventory decisions act on delivered copies, not legacy reply IMs. Offline-verified.'
    'StartLure' = 'Sends a single-target normal teleport lure; teleport acceptance and region handoff are not implemented.'
    'RetrieveInstantMessages' = 'Sends the legacy AgentData-only request for grids without the ReadOfflineMsgs capability; replies arrive as ordinary ImprovedInstantMessage events, while capability retrieval parses typed offline records.'
    'AcceptFriendship' = 'Responds to a pending online offer; no offline capability or friends-list readback.'
    'DeclineFriendship' = 'Responds to a pending online offer; no offline capability support.'
    'TerminateFriendship' = 'Sends the viewer body (AgentData ids plus ExBlock.OtherID) and publishes the peer-relayed termination; live two-bot run confirmed both directions.'
    'OnlineNotification' = 'Publishes the variable agent ids as typed presence; it does not keep a buddy roster.'
    'OfflineNotification' = 'Publishes the variable agent ids as typed presence; it does not keep a buddy roster.'
    'ChangeUserRights' = 'Reads AgentData.AgentID plus the variable Rights block and publishes the granted powers; it does not apply them to owned objects.'
    'AgentDataUpdate' = 'Reads only active-group confirmation.'
    'RezMultipleAttachmentsFromInv' = 'Queues current-outfit attachment rezzing without attachment-point selection or object confirmation.'
}

# Deficiency-only notes. Values are either exactly 'Fully implemented.' or a list of what is
# missing/blocked, rendered with <br> so the table cell shows a list. Add an entry only after
# tracing the viewer path and the corresponding library path; unlisted reviewed messages show
# AUDIT PENDING and become TODOs. The JSON file is the merge target for the per-message audit.
#
# Each JSON entry is either a plain note string (legacy form) or an object:
#   { Status: Full|Partial|NotImplemented|OutOfScopeGod|OutOfScope|Dead, Note, LiveTest, LiveFeature, LiveNote }
# Status overrides the code-presence status from the maps above; LiveTest records whether a live check proves the behavior.
$deficiencyNotes = @{}
$capabilityDeficiencyNotes = @{}
$eventQueueNotes = @{}
$statusOverrides = @{}
$capabilityStatusOverrides = @{}
$eventQueueStatusOverrides = @{}
$liveTests = @{}
$capabilityLiveTests = @{}
$eventQueueLiveTests = @{}
$liveBaseline = @{}
$liveBaselineDate = ''
$crossCutting = @()

function Import-AuditMap($source, $notes, $statuses, $live)
{
    if ($null -eq $source)
    {
        return
    }

    foreach ($property in $source.PSObject.Properties)
    {
        if ($property.Value -is [string])
        {
            $notes[$property.Name] = $property.Value
            continue
        }

        $notes[$property.Name] = [string] $property.Value.Note
        if ([string]::IsNullOrWhiteSpace([string] $property.Value.Status) -eq $false)
        {
            $statuses[$property.Name] = [string] $property.Value.Status
        }

        if ([string]::IsNullOrWhiteSpace([string] $property.Value.LiveTest) -eq $false)
        {
            $live[$property.Name] = [pscustomobject] @{
                Status = [string] $property.Value.LiveTest
                Feature = [string] $property.Value.LiveFeature
                Note = [string] $property.Value.LiveNote
            }
        }
    }
}

if ((Test-Path -LiteralPath $DeficiencyPath -PathType Leaf) -eq $true)
{
    $deficiencyData = Get-Content -LiteralPath $DeficiencyPath -Raw -Encoding UTF8 | ConvertFrom-Json
    Import-AuditMap $deficiencyData.Messages $deficiencyNotes $statusOverrides $liveTests
    if ($deficiencyData.PSObject.Properties.Name -contains 'Capabilities')
    {
        Import-AuditMap $deficiencyData.Capabilities $capabilityDeficiencyNotes $capabilityStatusOverrides $capabilityLiveTests
    }

    if ($deficiencyData.PSObject.Properties.Name -contains 'EventQueue')
    {
        Import-AuditMap $deficiencyData.EventQueue $eventQueueNotes $eventQueueStatusOverrides $eventQueueLiveTests
    }

    if ($deficiencyData.PSObject.Properties.Name -contains 'CrossCutting')
    {
        $crossCutting = @($deficiencyData.CrossCutting)
    }

    if ($deficiencyData.PSObject.Properties.Name -contains 'LiveBaseline')
    {
        $liveBaselineDate = [string] $deficiencyData.LiveBaseline.Date
        foreach ($property in $deficiencyData.LiveBaseline.Features.PSObject.Properties)
        {
            $liveBaseline[$property.Name] = $property.Value
        }
    }
}

$auditStatusNames = @{
    'Full' = 'Implemented'
    'Partial' = 'Partial'
    'NotImplemented' = 'Not implemented'
    'OutOfScopeGod' = 'Out of scope'
    'OutOfScope' = 'Out of scope'
    'Dead' = 'Out of scope'
}

function Test-FullyImplemented([string] $note)
{
    # The canonical phrase is exact; appended evidence after it is allowed so the table keeps
    # the verified details while the row still counts as implemented.
    return $note.StartsWith('Fully implemented.', [System.StringComparison]::Ordinal)
}

function Resolve-AuditStatus([string] $auditStatus, [string] $note, [string] $fallback)
{
    if ([string]::IsNullOrWhiteSpace($auditStatus) -eq $true)
    {
        return $fallback
    }

    if ($auditStatusNames.ContainsKey($auditStatus) -eq $false)
    {
        throw "Unknown audit status '$auditStatus'."
    }

    $resolved = $auditStatusNames[$auditStatus]
    if ($resolved -eq 'Implemented' -and (Test-FullyImplemented $note) -eq $false)
    {
        return 'Partial'
    }

    return $resolved
}

$missingNotes = @{
    'ScriptRunningReply' = 'Deprecated UDP form not handled; typed running/compiler state replies are handled through EventQueueGet.'
    'AgentGroupDataUpdate' = 'Deprecated UDP form not handled; membership updates are handled through EventQueueGet.'
    'AgentDropGroup' = 'Deprecated UDP form not handled; membership removal is handled through EventQueueGet.'
    'GameControlInput' = 'The viewer sends GameControlData; mentions of GameControlInput in viewer UI comments are not packet sends.'
    'ObjectCategory' = 'No confirmed viewer path: LLSelectMgr::selectionSetObjectCategory has no caller in the current viewer, and a live probe left the category unchanged. ObjectProperties.Category stays read-only.'
    'SendPostcard' = 'The viewer uses the SendPostcard HTTP capability, not this LLUDP message.'
}

$messagePattern = '^\s{4}(?<Name>[A-Za-z][A-Za-z0-9_]*)\s+(?<Frequency>Fixed|High|Medium|Low)\s+(?<Number>[^\s]+)\s+(?<Trust>Trusted|NotTrusted)\s+(?<Encoding>Zerocoded|Unencoded)(?:\s+(?<Lifecycle>UDPBlackListed|UDPDeprecated|Deprecated))?\s*$'
$messages = foreach ($line in [System.IO.File]::ReadLines($templatePath))
{
    $match = [regex]::Match($line, $messagePattern)
    if ($match.Success -eq $false)
    {
        continue
    }

    [pscustomobject] @{
        Name = $match.Groups['Name'].Value
        Frequency = $match.Groups['Frequency'].Value
        Number = $match.Groups['Number'].Value
        Lifecycle = $match.Groups['Lifecycle'].Value
    }
}

if ($messages.Count -eq 0)
{
    throw "No messages were parsed from '$templatePath'."
}

$knownNames = [System.Collections.Generic.HashSet[string]]::new([string[]] $messages.Name, [System.StringComparer]::Ordinal)
$reviewedNames = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
foreach ($name in @($implemented.Keys) + @($partial.Keys))
{
    if ($knownNames.Contains($name) -eq $false)
    {
        throw "The status map contains '$name', which is not in the viewer message template."
    }

    if ($reviewedNames.Add($name) -eq $false)
    {
        throw "The status map contains duplicate coverage for '$name'."
    }
}

$packetPath = Join-Path $PSScriptRoot '..\LibFopSLop.Protocol\Wire\Packet.cs'
$packetSource = [System.IO.File]::ReadAllText($packetPath)
$enumMatch = [regex]::Match($packetSource, 'public\s+enum\s+MessageId\s*:\s*uint\s*\{(?<Body>.*?)\}', [System.Text.RegularExpressions.RegexOptions]::Singleline)
if ($enumMatch.Success -eq $false)
{
    throw "The MessageId enum could not be read from '$packetPath'."
}

$enumNames = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
foreach ($match in [regex]::Matches($enumMatch.Groups['Body'].Value, '(?m)^\s*(?<Name>[A-Za-z][A-Za-z0-9_]*)\s*='))
{
    [void] $enumNames.Add($match.Groups['Name'].Value)
}

# The enum coverage check runs after $legacyOutOfScope and $sharedOnly are declared below, so those
# deliberately-excluded messages also count as reviewed.

$viewerSends = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
$viewerReceives = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
$viewerHttp = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
$commentOrLiteral = [regex] '//[^\r\n]*|/\*[\s\S]*?\*/|"(?:\\[\s\S]|[^"\\])*"|''(?:\\[\s\S]|[^''\\\r\n])*'''
$messageArgument = '(?:_PREHASH_(?<Name>[A-Za-z][A-Za-z0-9_]*)|"(?<Name>[A-Za-z][A-Za-z0-9_]*)")'
$sendCall = [regex] ('\b(?:newMessage(?:Fast)?\s*\(\s*(?:[\w.>\-]+\s*\?\s*)?|sendListToRegions\s*\(\s*(?:\w+\s*,\s*)?)' + $messageArgument + '(?:\s*:\s*' + $messageArgument + ')?\s*[,)]')
$receiveCall = [regex] ('\bsetHandlerFunc(?:Thrd)?(?:Fast)?(?:\s*\(\s*|\s*,\s*_1\s*,\s*)' + $messageArgument + '\s*,\s*&?(?<Handler>[\w:]+)\b')
$httpRegistration = [regex] '"/message/(?<Name>[A-Za-z][A-Za-z0-9_]*)"\s*\)'
$sourceExtensions = [System.Collections.Generic.HashSet[string]]::new([string[]] @('.c', '.cc', '.cpp', '.cxx', '.h', '.hpp', '.inl'), [System.StringComparer]::OrdinalIgnoreCase)
foreach ($file in [System.IO.Directory]::EnumerateFiles($indraPath, '*', [System.IO.SearchOption]::AllDirectories))
{
    if ($sourceExtensions.Contains([System.IO.Path]::GetExtension($file)) -eq $false -or $file -match '[\\/](tests?|test_apps|integration_tests|llgtest)[\\/]')
    {
        continue
    }

    if ([System.IO.Path]::GetFileNameWithoutExtension($file) -eq 'message_prehash')
    {
        continue
    }

    $text = $commentOrLiteral.Replace([System.IO.File]::ReadAllText($file), {
        param($token)
        if ($token.Value.StartsWith('/')) { return ' ' }
        return $token.Value
    })
    foreach ($match in $sendCall.Matches($text))
    {
        foreach ($name in $match.Groups['Name'].Captures)
        {
            [void] $viewerSends.Add($name.Value)
        }
    }

    foreach ($match in $receiveCall.Matches($text))
    {
        if ($match.Groups['Handler'].Value -notin @('NULL', 'nullptr', 'null_message_callback'))
        {
            [void] $viewerReceives.Add($match.Groups['Name'].Value)
        }
    }

    if ($file -match '[\\/]newview[\\/]')
    {
        foreach ($match in $httpRegistration.Matches($text))
        {
            [void] $viewerHttp.Add($match.Groups['Name'].Value)
        }
    }
}

# Indirect sends traced through LLCacheName::Impl::sendRequest and LLSelectMgr::sendGodlikeRequest.
foreach ($name in @('UUIDNameRequest', 'UUIDGroupNameRequest', 'GodlikeMessage', 'EstateOwnerMessage'))
{
    [void] $viewerSends.Add($name)
}

# Messages deliberately out of scope: legacy transport replaced by capabilities on current official Second Life servers,
# or viewer paths that no longer exist. Nothing here is implemented and nothing here is a fallback this client needs.
$legacyOutOfScope = @{
    'RequestTaskInventory' = 'Legacy task-inventory request; current viewers use the RequestTaskInventory capability and log "Using old task inventory path!" only when it is missing.'
    'FetchInventory' = 'Legacy UDP inventory fetch; replaced by the AIS FetchInventoryDescendents2 capabilities.'
    'FetchInventoryReply' = 'Legacy UDP inventory reply; replaced by AIS replies.'
    'FetchInventoryDescendents' = 'Legacy UDP folder fetch; replaced by the AIS FetchInventoryDescendents2 capability.'
    'InventoryDescendents' = 'Legacy UDP folder reply; replaced by AIS replies.'
    'UpdateInventoryItem' = 'Legacy UDP item edit; replaced by the AIS inventory-service capabilities.'
    'UpdateInventoryFolder' = 'Legacy UDP folder edit; replaced by the AIS inventory-service capabilities.'
    'CreateInventoryFolder' = 'Legacy UDP folder creation; replaced by the AIS CreateInventoryFolder capability.'
    'PurgeInventoryDescendents' = 'Legacy UDP purge; replaced by the AIS inventory-service capabilities.'
    'LinkInventoryItem' = 'No viewer caller in the current checkout; links are created through the AIS capability.'
    'RequestInventoryAsset' = 'No viewer caller in the current checkout; assets are fetched over HTTP.'
    'InventoryAssetResponse' = 'No viewer caller in the current checkout; assets are fetched over HTTP.'
    'TransferInventory' = 'No viewer caller in the current checkout; inventory offers use improved instant messages.'
    'TransferInventoryAck' = 'No viewer caller in the current checkout; inventory offers use improved instant messages.'
    'BuyObjectInventory' = 'No viewer caller in the current checkout.'
    'DirLandQuery' = 'Legacy land-for-sale query; the reply is UDPDeprecated, and a live mainland query was never answered.'
    'DirLandReply' = 'UDPDeprecated in the template and never observed live, so the land directory stays out of scope.'
    'TeleportRequest' = 'No viewer send path in the current checkout; the client uses TeleportLocationRequest.'
    'UserInfoRequest' = 'The viewer marks its own senders deprecated (llagent.cpp comments the pair as removable once the UserInfo capability propagates), so the capability path is authoritative and the UDP form stays out of scope.'
    'UserInfoReply' = 'Deprecated with the rest of the UDP UserInfo pair; the capability carries the answer.'
    'UpdateUserInfo' = 'Deprecated UDP directory-visibility edit; the capability path handles it.'
    'AgentQuitCopy' = 'No viewer caller in the current checkout; LLWorld::disconnectRegions, the only sender, is unreachable. Neighbour links close without this legacy quit message.'
    'EventGodDelete' = 'No viewer caller passes a non-zero event id and no handler is registered; the legacy god delete branch is unreachable.'
    'ForceObjectSelect' = 'Selection/highlight UI only: the viewer highlights the named family without selecting it, so there is no headless state to expose.'
    'StateSave' = 'God-only region state save from the god tools; there is no headless god workflow and no observable state for this client.'
    'ObjectCategory' = 'LLSelectMgr::selectionSetObjectCategory has no caller in the current viewer and a live probe left the category unchanged; ObjectProperties.Category stays read-only.'
    'LayerData' = 'Terrain layer pixels for the viewer renderer; there is no headless action or state to expose.'
}

# Capability names from the viewer seed list that have no code. Every name must appear here or in the source scan.
$capabilityClassified = @{
    'AgentState' = @{ Status = 'Out of scope'; Note = 'Server-side pathfinding agent state used by the pathfinding tools.' }
    'AttachmentResources' = @{ Status = 'Out of scope'; Note = 'Rendering resource hints for attachments.' }
    'AvatarRenderInfo' = @{ Status = 'Out of scope'; Note = 'Rendering appearance data.' }
    'CharacterProperties' = @{ Status = 'Out of scope'; Note = 'Avatar shape parameter dump/upload used by the appearance editor.' }
    'CopyInventoryFromNotecard' = @{ Status = 'Tracked'; Note = 'Copies an item embedded inside a notecard; needs an embedded-inventory notecard this client cannot create or parse yet.' }
    'CreateInventoryCategory' = @{ Status = 'Out of scope'; Note = 'AIS v1 folder creation; the client uses InventoryAPIv3.' }
    'DirectDelivery' = @{ Status = 'Out of scope'; Note = 'Marketplace delivery.' }
    'DispatchRegionInfo' = @{ Status = 'Out of scope'; Note = 'Region combat/dispatch settings for estate owners.' }
    'EstateAccess' = @{ Status = 'Out of scope'; Note = 'Estate access lists for estate owners.' }
    'ExperienceQuery' = @{ Status = 'Out of scope'; Note = 'Experience query used by the environment editor path, not by the read-only experience API.' }
    'FetchInventory2' = @{ Status = 'Out of scope'; Note = 'AIS v1 item fetch; the client uses InventoryAPIv3.' }
    'FetchInventoryDescendents2' = @{ Status = 'Out of scope'; Note = 'AIS v1 folder fetch; the client uses InventoryAPIv3.' }
    'FetchLib2' = @{ Status = 'Out of scope'; Note = 'AIS v1 library fetch; the client uses LibraryAPIv3.' }
    'FetchLibDescendents2' = @{ Status = 'Out of scope'; Note = 'AIS v1 library folder fetch; the client uses LibraryAPIv3.' }
    'GetMetadata' = @{ Status = 'Out of scope'; Note = 'Experience association lookup used by the script editor; this client has no experiences editor.' }
    'IsExperienceContributor' = @{ Status = 'Out of scope'; Note = 'Granted but never consumed by the viewer beyond seed registration (llviewerregion.cpp:3294); there is no viewer behavior to match.' }
    'GroupProposalBallot' = @{ Status = 'Out of scope'; Note = 'Legacy group voting; the viewer requests it but no current caller uses the ballot path.' }
    'IncrementCOFVersion' = @{ Status = 'Out of scope'; Note = 'Granted but never called; COF versions move through AIS writes here.' }
    'InterestList' = @{ Status = 'Out of scope'; Note = '360-capture object streaming, not object updates.' }
    'InventoryThumbnailUpload' = @{ Status = 'Out of scope'; Note = 'Snapshot thumbnail upload; this client has no snapshot path.' }
    'MapLayer' = @{ Status = 'Out of scope'; Note = 'Granted but never called by the viewer.' }
    'MapLayerGod' = @{ Status = 'Out of scope'; Note = 'God-only map layer tooling.' }
    'ModifyRegion' = @{ Status = 'Out of scope'; Note = 'God/estate region editing.' }
    'NavMeshGenerationStatus' = @{ Status = 'Out of scope'; Note = 'Pathfinding navmesh tooling.' }
    'ObjectNavMeshProperties' = @{ Status = 'Out of scope'; Note = 'Pathfinding navmesh tooling.' }
    'ParcelPropertiesUpdate' = @{ Status = 'Implemented'; Note = 'Posts the viewer LLSD parcel update map; detailed evidence in coverage-deficiencies.json.' }
    'ParcelVoiceInfoRequest' = @{ Status = 'Out of scope'; Note = 'Voice channel information; the client has no voice stack.' }
    'ProvisionVoiceAccountRequest' = @{ Status = 'Out of scope'; Note = 'Voice account provisioning.' }
    'RegionObjects' = @{ Status = 'Out of scope'; Note = 'Debug object enumeration for rendering capture.' }
    'RegionSchedule' = @{ Status = 'Out of scope'; Note = 'God/estate region scheduling.' }
    'RenderMaterials' = @{ Status = 'Out of scope'; Note = 'Material rendering limits for the draw pipeline.' }
    'RequestTextureDownload' = @{ Status = 'Out of scope'; Note = 'Texture fetch for rendering.' }
    'RetrieveNavMeshSrc' = @{ Status = 'Out of scope'; Note = 'Pathfinding navmesh data.' }
    'SearchStatRequest' = @{ Status = 'Out of scope'; Note = 'Classified-ad analytics.' }
    'SearchStatTracking' = @{ Status = 'Out of scope'; Note = 'Classified-ad click analytics.' }
    'SendPostcard' = @{ Status = 'Out of scope'; Note = 'Sends email; a smoke run must not trigger it.' }
    'SendUserReport' = @{ Status = 'Out of scope'; Note = 'Files an abuse report; not appropriate for automated runs.' }
    'SendUserReportWithScreenshot' = @{ Status = 'Out of scope'; Note = 'Files an abuse report with an image.' }
    'SimConsoleAsync' = @{ Status = 'Out of scope'; Note = 'Region console for estate/god operators.' }
    'SpatialVoiceModerationRequest' = @{ Status = 'Out of scope'; Note = 'Voice moderation.' }
    'StartGroupProposal' = @{ Status = 'Out of scope'; Note = 'Legacy group voting; no current caller.' }
    'TerrainNavMeshProperties' = @{ Status = 'Out of scope'; Note = 'Pathfinding navmesh tooling.' }
    'TextureStats' = @{ Status = 'Out of scope'; Note = 'Rendering analytics upload.' }
    'UntrustedSimulatorMessage' = @{ Status = 'Out of scope'; Note = 'Proxy for unsigned simulator messages; no headless equivalent.' }
    'UpdateExperience' = @{ Status = 'Out of scope'; Note = 'Experience authoring; read-only experience APIs are implemented.' }
    'UploadBakedTexture' = @{ Status = 'Out of scope'; Note = 'Granted but never read or posted by current viewer code; server-side baking uses UpdateAvatarAppearance.' }
    'UpdateSettingsTaskInventory' = @{ Status = 'Out of scope'; Note = 'Never used as an upload endpoint by the viewer; task settings post task_id to UpdateSettingsAgentInventory (llsettingsvo.cpp:271-292).' }
    'ViewerBenefits' = @{ Status = 'Out of scope'; Note = 'Granted but never fetched; upload prices come from the login benefits.' }
    'ViewerMetrics' = @{ Status = 'Out of scope'; Note = 'Viewer telemetry.' }
    'ViewerStats' = @{ Status = 'Out of scope'; Note = 'Viewer telemetry.' }
    'VoiceSignalingRequest' = @{ Status = 'Out of scope'; Note = 'WebRTC signaling; the client has no voice stack.' }
    'EstateChangeInfo' = @{ Status = 'Out of scope'; Note = 'God/estate region change history.' }
    'ObjectAnimation' = @{ Status = 'Out of scope'; Note = 'Simulator object animation channel; the client tracks avatar animation only.' }
    'ViewerStartAuction' = @{ Status = 'Out of scope'; Note = 'Legacy auction start; the viewer requests it but no current caller uses it.' }
}

$sharedOnly = @{
    'AddCircuitCode' = 'Shared circuit registration; the template identifies the sender and recipient as servers.'
    'CreateTrustedCircuit' = 'Shared transport trust handshake requires a server shared secret.'
    'DenyTrustedCircuit' = 'Shared transport trust handshake requires a server shared secret.'
    'RequestTrustedCircuit' = 'Shared transport helper with no viewer call to establish bidirectional trust found.'
}

$classifiedNames = [System.Collections.Generic.HashSet[string]]::new([string[]] $reviewedNames, [System.StringComparer]::Ordinal)
foreach ($name in @($legacyOutOfScope.Keys) + @($sharedOnly.Keys))
{
    [void] $classifiedNames.Add($name)
}

foreach ($name in $enumNames)
{
    if ($classifiedNames.Contains($name) -eq $false)
    {
        throw "MessageId '$name' does not have a reviewed Implemented, Partial, legacy-out-of-scope or shared status."
    }
}

# Implemented/Partial names must map to a real MessageId; legacy entries may name template-only messages.
foreach ($name in $reviewedNames)
{
    if ($enumNames.Contains($name) -eq $false)
    {
        throw "The reviewed status for '$name' has no matching MessageId enum member."
    }
}

function Get-WireId
{
    param(
        [Parameter(Mandatory = $true)]
        [string] $Frequency,

        [Parameter(Mandatory = $true)]
        [string] $Number
    )

    $value = if ($Number.StartsWith('0x', [System.StringComparison]::OrdinalIgnoreCase))
    {
        [Convert]::ToUInt32($Number.Substring(2), 16)
    }
    else
    {
        [Convert]::ToUInt32($Number, 10)
    }

    switch ($Frequency)
    {
        'Fixed' { return ('0x{0:X8}' -f $value) }
        'High' { return ('0x{0:X2}' -f $value) }
        'Medium' { return ('0xFF{0:X2}' -f $value) }
        'Low' { return ('0xFFFF{0:X4}' -f $value) }
        default { throw "Unknown message frequency '$Frequency'." }
    }
}

$rows = foreach ($message in $messages)
{
    $status = 'Not implemented'
    $notes = ''
    if ($implemented.ContainsKey($message.Name) -eq $true)
    {
        $status = 'Implemented'
        $notes = $implemented[$message.Name]
    }
    elseif ($partial.ContainsKey($message.Name) -eq $true)
    {
        $status = 'Partial'
        $notes = $partial[$message.Name]
    }
    elseif ($missingNotes.ContainsKey($message.Name) -eq $true)
    {
        $notes = $missingNotes[$message.Name]
    }

    $evidence = @()
    if ($viewerSends.Contains($message.Name)) { $evidence += 'Send' }
    if ($viewerReceives.Contains($message.Name)) { $evidence += 'Handler' }
    if ($viewerHttp.Contains($message.Name)) { $evidence += 'HTTP handler' }
    $section = 'Viewer'
    if ($legacyOutOfScope.ContainsKey($message.Name) -eq $true)
    {
        $section = 'OutOfScope'
        $notes = $legacyOutOfScope[$message.Name]
    }
    elseif ($message.Lifecycle)
    {
        $section = 'Deprecated'
    }
    elseif ($sharedOnly.ContainsKey($message.Name) -or ($viewerSends.Contains($message.Name) -eq $false -and $viewerReceives.Contains($message.Name) -eq $false))
    {
        $section = 'Unverified'
        if ($sharedOnly.ContainsKey($message.Name))
        {
            $evidence = @('Shared transport only')
            $notes = $sharedOnly[$message.Name]
        }
    }

    $audited = $false
    if ($section -ne 'OutOfScope' -and $statusOverrides.ContainsKey($message.Name))
    {
        $audited = $true
        $notes = $deficiencyNotes[$message.Name]
        $status = Resolve-AuditStatus $statusOverrides[$message.Name] $notes $status
    }
    elseif ($section -ne 'Viewer' -and $section -ne 'OutOfScope' -and $deficiencyNotes.ContainsKey($message.Name))
    {
        $audited = $true
        $notes = $deficiencyNotes[$message.Name]
        if (Test-FullyImplemented $notes) { $status = 'Implemented' }
        elseif ($notes.StartsWith('Out of scope', [System.StringComparison]::OrdinalIgnoreCase)) { $status = 'Out of scope' }
        elseif ($status -eq 'Implemented') { $status = 'Partial' }
    }

    if ($audited)
    {
    }
    elseif ($section -eq 'Viewer')
    {
        if ($status -eq 'Implemented' -or $status -eq 'Partial')
        {
            if ($deficiencyNotes.ContainsKey($message.Name))
            {
                $notes = $deficiencyNotes[$message.Name]
                if (Test-FullyImplemented $notes)
                {
                    $status = 'Implemented'
                }
                elseif ($status -eq 'Implemented')
                {
                    $status = 'Partial'
                }
            }
            else
            {
                $notes = 'AUDIT PENDING: viewer/library parity not yet re-examined.'
            }
        }
        elseif ($status -eq 'Not implemented')
        {
            if ($deficiencyNotes.ContainsKey($message.Name))
            {
                $notes = $deficiencyNotes[$message.Name]
                if (Test-FullyImplemented $notes)
                {
                    $status = 'Implemented'
                }
            }
            elseif ([string]::IsNullOrWhiteSpace($notes))
            {
                $notes = 'NOT IMPLEMENTED: no message-specific library behavior; audit the viewer path and add the missing workflow.'
            }
        }
    }
    elseif ($section -eq 'Deprecated' -and [string]::IsNullOrWhiteSpace($notes))
    {
        $notes = 'No LLUDP requirement: the template deprecates or UDP-blacklists this message and the audit found no EventQueueGet delivery the headless client needs.'
    }
    elseif ($section -eq 'Unverified' -and [string]::IsNullOrWhiteSpace($notes))
    {
        $notes = 'No current viewer LLUDP path found by the 2026-11-28 source scan; no headless action.'
    }

    if ($evidence.Count -eq 0)
    {
        $evidence = @('None found')
    }

    $actionable = $true
    if ($status -eq 'Out of scope')
    {
        $actionable = $false
    }
    elseif ($audited)
    {
        $actionable = (Test-FullyImplemented $notes) -eq $false
    }
    elseif ($section -eq 'OutOfScope' -or $section -eq 'Deprecated')
    {
        $actionable = $false
    }
    elseif ($section -eq 'Unverified')
    {
        $actionable = $false
    }
    elseif (Test-FullyImplemented $notes)
    {
        $actionable = $false
    }
    elseif ($notes.StartsWith('Out of scope', [System.StringComparison]::OrdinalIgnoreCase))
    {
        $actionable = $false
    }

    $live = $null
    if ($liveTests.ContainsKey($message.Name)) { $live = $liveTests[$message.Name] }
    if ($audited -eq $false -and $section -ne 'Viewer' -and $status -eq 'Not implemented')
    {
        $status = 'Out of scope'
    }

    [pscustomobject] @{
        Name = $message.Name
        Frequency = $message.Frequency
        WireId = Get-WireId -Frequency $message.Frequency -Number $message.Number
        Lifecycle = $message.Lifecycle
        Evidence = $evidence -join ', '
        Section = $section
        Status = $status
        Notes = $notes
        Actionable = $actionable
        Live = $live
    }
}

$viewerRows = @($rows | Where-Object Section -eq 'Viewer')
$deprecatedRows = @($rows | Where-Object Section -eq 'Deprecated')
$unverifiedRows = @($rows | Where-Object Section -eq 'Unverified')
$outOfScopeRows = @($rows | Where-Object Section -eq 'OutOfScope')
$implementedCount = @($viewerRows | Where-Object Status -eq 'Implemented').Count
$partialCount = @($viewerRows | Where-Object Status -eq 'Partial').Count
$missingCount = @($viewerRows | Where-Object Status -eq 'Not implemented').Count
$viewerOutOfScopeCount = @($viewerRows | Where-Object Status -eq 'Out of scope').Count
$icons = @{
    'Implemented' = [string][char]0x2705
    'Partial' = [char]::ConvertFromUtf32(0x1F7E1)
    'Not implemented' = [string][char]0x274C
    'Tracked' = [char]::ConvertFromUtf32(0x1F7E1)
    'Out of scope' = [string][char]0x274C
}

$capabilitySourceRoots = @(
    (Join-Path $PSScriptRoot '..\LibFopSLop.Client'),
    (Join-Path $PSScriptRoot '..\LibFopSLop.Protocol')
)
$capabilityDeclarations = Join-Path $PSScriptRoot '..\LibFopSLop.Protocol\Http\RegionCapabilities.cs'
if ((Test-Path -LiteralPath $capabilityDeclarations -PathType Leaf) -eq $false)
{
    throw "The capability seed list was not found at '$capabilityDeclarations'."
}

$capabilityNames = [regex]::Matches([System.IO.File]::ReadAllText([System.IO.Path]::GetFullPath($capabilityDeclarations)), '"([A-Za-z0-9]+)"') |
    ForEach-Object { $_.Groups[1].Value } |
    Sort-Object -Unique
$capabilitySource = (Get-ChildItem -Path $capabilitySourceRoots -Recurse -File |
    Where-Object { $_.Extension -eq '.cs' -and $_.Name -ne 'RegionCapabilities.cs' } |
    ForEach-Object { [System.IO.File]::ReadAllText($_.FullName) }) -join "`n"
$capabilityRows = foreach ($name in $capabilityNames)
{
    $capabilityLive = $null
    if ($capabilityLiveTests.ContainsKey($name)) { $capabilityLive = $capabilityLiveTests[$name] }

    # An audited status wins over everything else: the per-capability audit traced the viewer and library paths.
    if ($capabilityStatusOverrides.ContainsKey($name))
    {
        $note = $capabilityDeficiencyNotes[$name]
        $fallback = if ($capabilityClassified.ContainsKey($name)) { $capabilityClassified[$name].Status } else { 'Implemented' }
        $resolved = Resolve-AuditStatus $capabilityStatusOverrides[$name] $note $fallback
        if ($resolved -eq 'Not implemented' -and $capabilityClassified.ContainsKey($name) -eq $false -and $capabilitySource.Contains('"' + $name + '"'))
        {
            $resolved = 'Partial'
        }

        [pscustomobject] @{ Name = $name; Status = $resolved; Note = $note; Live = $capabilityLive }
        continue
    }

    # An explicit classification wins over a mere name reference in code: seed-list-only,
    # estate/god-only and rendering-only capabilities must not appear implemented.
    if ($capabilityClassified.ContainsKey($name))
    {
        $note = $capabilityClassified[$name].Note
        if ($capabilityDeficiencyNotes.ContainsKey($name))
        {
            $note = $capabilityDeficiencyNotes[$name]
        }

        [pscustomobject] @{ Name = $name; Status = $capabilityClassified[$name].Status; Note = $note; Live = $capabilityLive }
        continue
    }

    $implementedCapability = $capabilitySource.Contains('"' + $name + '"')
    if ($implementedCapability)
    {
        $note = 'AUDIT PENDING: capability use not yet re-examined against the viewer.'
        $capabilityStatus = 'Implemented'
        if ($capabilityDeficiencyNotes.ContainsKey($name))
        {
            $note = $capabilityDeficiencyNotes[$name]
            if ((Test-FullyImplemented $note) -eq $false)
            {
                $capabilityStatus = 'Partial'
            }
        }

        [pscustomobject] @{ Name = $name; Status = $capabilityStatus; Note = $note; Live = $capabilityLive }
        continue
    }

    throw "Capability '$name' has no code and no classification entry."
}
$capabilityImplementedCount = @($capabilityRows | Where-Object Status -eq 'Implemented').Count
$capabilityPartialCount = @($capabilityRows | Where-Object Status -eq 'Partial').Count
$capabilityMissingCount = @($capabilityRows | Where-Object Status -eq 'Not implemented').Count
$capabilityOutOfScopeCount = @($capabilityRows | Where-Object Status -eq 'Out of scope').Count
$capabilityTrackedCount = @($capabilityRows | Where-Object Status -eq 'Tracked').Count
$capabilityIcons = @{
    'Implemented' = $icons['Implemented']
    'Partial' = $icons['Partial']
    'Not implemented' = $icons['Not implemented']
    'Tracked' = $icons['Tracked']
    'Out of scope' = $icons['Out of scope']
}

$templateNames = [System.Collections.Generic.HashSet[string]]::new([string[]] @($messages | ForEach-Object Name))
$eventQueueNames = [System.Collections.Generic.SortedSet[string]]::new()
foreach ($name in $viewerHttp) { if ($templateNames.Contains($name) -eq $false) { [void] $eventQueueNames.Add($name) } }
foreach ($name in $eventQueueNotes.Keys) { [void] $eventQueueNames.Add($name) }
$eventQueueRows = foreach ($name in $eventQueueNames)
{
    $note = 'AUDIT PENDING: EventQueueGet event not yet re-examined against the viewer.'
    $eqStatus = 'Not implemented'
    if ($eventQueueNotes.ContainsKey($name))
    {
        $note = $eventQueueNotes[$name]
        $eqStatus = Resolve-AuditStatus $eventQueueStatusOverrides[$name] $note $(if (Test-FullyImplemented $note) { 'Implemented' } else { 'Partial' })
    }

    $eqLive = $null
    if ($eventQueueLiveTests.ContainsKey($name)) { $eqLive = $eventQueueLiveTests[$name] }
    $evidence = if ($viewerHttp.Contains($name)) { 'HTTP handler' } else { 'Audit' }
    [pscustomobject] @{ Name = $name; Status = $eqStatus; Note = $note; Live = $eqLive; Evidence = $evidence }
}
$eventQueueRows = @($eventQueueRows)

$liveIcons = @{
    'Verified' = [string][char]0x2705
    'Weak' = [char]::ConvertFromUtf32(0x1F7E1)
    'Missing' = [string][char]0x274C
    'Manual' = [char]::ConvertFromUtf32(0x1F4E7)
    'Blocked' = [char]::ConvertFromUtf32(0x1F512)
    'NotApplicable' = '-'
}

function Format-Live($live)
{
    if ($null -eq $live)
    {
        return 'Unassessed'
    }

    if ($live.Status -eq 'NotApplicable')
    {
        return 'n/a'
    }

    $text = "$($liveIcons[$live.Status]) $($live.Status)"
    if ([string]::IsNullOrWhiteSpace($live.Feature) -eq $false)
    {
        $features = ($live.Feature -split '[,; ]+' | Where-Object { $_ } | ForEach-Object {
            $feature = $_
            $baseline = ''
            if ($liveBaseline.ContainsKey($feature)) { $baseline = " ($($liveBaseline[$feature].Result))" }
            "``$feature``$baseline"
        }) -join ', '
        $text += " $features"
    }

    return $text
}
$builder = [System.Text.StringBuilder]::new()
[void] $builder.AppendLine('# LLUDP message coverage')
[void] $builder.AppendLine()
[void] $builder.AppendLine('This file tracks LibFopSLop against the official viewer''s `scripts/messages/message_template.msg`. It is generated by `tools/Generate-UdpMessageCoverage.ps1`; edit the reviewed status maps in that script, not the table by hand.')
[void] $builder.AppendLine()
[void] $builder.AppendLine('## Scope and interpretation')
[void] $builder.AppendLine()
[void] $builder.AppendLine('- Each template message appears in exactly one matrix. Explicit template deprecation or UDP blacklisting takes precedence over viewer evidence.')
[void] $builder.AppendLine('- **Viewer evidence** comes from production send construction or real handler registrations, including literal names and traced wrappers. The scan ignores comments, test directories, prehash declarations, and no-op registrations. HTTP registrations are listed separately from LLUDP evidence.')
[void] $builder.AppendLine('- This is a source inventory, not a runtime capture. Send and handler sites can be conditional, and the scan does not resolve all dynamic dispatch or build flags. No confirmed viewer path is not proof that no client or server ever uses the message.')
[void] $builder.AppendLine("- $($icons['Implemented']) **Implemented**: message-specific behavior exists for the supported headless feature. $($icons['Partial']) **Partial**: selected fields, directions, dialogs, or side effects. $($icons['Not implemented']) **Not implemented**: no message-specific behavior.")
[void] $builder.AppendLine('- **Notes are deficiency-only.** `Fully implemented.` means the viewer path and the corresponding library path were traced and no missing behavior is known. Any other note lists what is missing, blocked, or not yet audited; `AUDIT PENDING` is not a completeness claim.')
[void] $builder.AppendLine('- **Transport matters.** A handler that only consumes the LLUDP packet form of a message the server delivers over `EventQueueGet` never fires on the live grid; such rows are Partial or Not implemented even if the packet codec is correct. God-only features (god level > 0) are Out of scope; estate-manager, parcel-owner, L$ and e-mail features are in scope but may be Blocked or Manual for live testing.')
[void] $builder.AppendLine("- **Live test** column: $($liveIcons['Verified']) Verified = a live feature asserts a server-observable result; $($liveIcons['Weak']) Weak = exercised but only send/ack or partial assertions; $($liveIcons['Missing']) Missing = no live check; $($liveIcons['Manual']) Manual = needs a human to confirm (for example e-mail delivery); $($liveIcons['Blocked']) Blocked = needs a fixture the test accounts lack; n/a = out of scope or dead. The feature name is followed by its result in the latest live baseline.")
[void] $builder.AppendLine('- **Zero-coding is template-driven:** `ReliableCircuit` compresses only messages in `MessageEncoding`, generated from the viewer template `Zerocoded` column; caller preferences cannot force compression of an Unencoded message.')
[void] $builder.AppendLine('- HTTP login and AISv3 traffic are tracked in `protocol-notes.md`. Seed capabilities and EventQueueGet-only events have their own matrices below.')
[void] $builder.AppendLine('- Rendering-only viewer behavior is intentionally outside the headless client''s scope. Appearance and object packets are marked only for the non-rendering state that LibFopSLop consumes.')
[void] $builder.AppendLine()
[void] $builder.AppendLine('## Snapshot')
[void] $builder.AppendLine()
[void] $builder.AppendLine(('- Viewer checkout revision: `{0}`' -f $viewerRevision))
[void] $builder.AppendLine("- Template messages: **$($rows.Count)**")
[void] $builder.AppendLine("- [Viewer coverage](#viewer-coverage-matrix): **$($viewerRows.Count)** ($implementedCount implemented, $partialCount partial, $missingCount not implemented, $viewerOutOfScopeCount out of scope)")
[void] $builder.AppendLine("- [Deprecated or UDP-blacklisted](#deprecated-or-udp-blacklisted-coverage-matrix): **$($deprecatedRows.Count)**")
[void] $builder.AppendLine("- [No confirmed viewer LLUDP path](#no-confirmed-viewer-lludp-path-coverage-matrix): **$($unverifiedRows.Count)**")
[void] $builder.AppendLine("- [Legacy or unused, out of scope](#legacy-or-unused-out-of-scope-matrix): **$($outOfScopeRows.Count)**")
[void] $builder.AppendLine("- [Capability coverage](#capability-coverage-matrix): **$($capabilityRows.Count)** seed names ($capabilityImplementedCount implemented, $capabilityPartialCount partial, $capabilityMissingCount not implemented, $capabilityTrackedCount tracked, $capabilityOutOfScopeCount out of scope)")
[void] $builder.AppendLine("- [EventQueueGet events](#eventqueueget-event-matrix): **$($eventQueueRows.Count)** ($(@($eventQueueRows | Where-Object Status -eq 'Implemented').Count) implemented, $(@($eventQueueRows | Where-Object Status -eq 'Partial').Count) partial, $(@($eventQueueRows | Where-Object Status -eq 'Not implemented').Count) not implemented, $(@($eventQueueRows | Where-Object Status -eq 'Out of scope').Count) out of scope)")
$allLive = @($rows | ForEach-Object Live) + @($capabilityRows | ForEach-Object Live) + @($eventQueueRows | ForEach-Object Live) | Where-Object { $null -ne $_ }
$liveSummary = ('Verified', 'Weak', 'Missing', 'Manual', 'Blocked') | ForEach-Object { $state = $_; "$(@($allLive | Where-Object Status -eq $state).Count) $($state.ToLowerInvariant())" }
[void] $builder.AppendLine("- Live-test assessment (all matrices): $($liveSummary -join ', ')")
if ($liveBaseline.Count -gt 0)
{
    $baselinePassed = @($liveBaseline.Values | Where-Object Result -eq 'Passed').Count
    [void] $builder.AppendLine("- [Live feature baseline](#live-feature-baseline) ($liveBaselineDate): **$baselinePassed / $($liveBaseline.Count)** features passed")
}
[void] $builder.AppendLine()
[void] $builder.AppendLine('## Regeneration')
[void] $builder.AppendLine()
[void] $builder.AppendLine('The viewer checkout is documentation input only and is not required by the build or runtime:')
[void] $builder.AppendLine()
[void] $builder.AppendLine('```powershell')
[void] $builder.AppendLine('powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\Generate-UdpMessageCoverage.ps1 -ViewerRoot D:\libs\viewer')
[void] $builder.AppendLine('```')
[void] $builder.AppendLine()
[void] $builder.AppendLine('The generator verifies that every `MessageId` enum member has an explicit Implemented or Partial review entry, and that every capability name in the seed list is either referenced by code or classified here. Newly implemented packet or capability behavior therefore requires updating the status maps before regeneration succeeds.')
[void] $builder.AppendLine()
function Add-CoverageMatrix($title, $description, $sectionRows, [switch] $showLifecycle)
{
    [void] $builder.AppendLine("## $title")
    [void] $builder.AppendLine()
    [void] $builder.AppendLine($description)
    [void] $builder.AppendLine()
    if ($showLifecycle)
    {
        [void] $builder.AppendLine('| Message | Frequency | Wire ID | Lifecycle | Viewer evidence | Status | Live test | Notes |')
        [void] $builder.AppendLine('|---|---|---|---|---|---|---|---|')
    }
    else
    {
        [void] $builder.AppendLine('| Message | Frequency | Wire ID | Viewer evidence | Status | Live test | Notes |')
        [void] $builder.AppendLine('|---|---|---|---|---|---|---|')
    }

    foreach ($row in $sectionRows)
    {
        $lifecycle = if ($showLifecycle) { " $($row.Lifecycle) |" } else { '' }
        $status = "$($icons[$row.Status]) $($row.Status)"
        $liveText = if ($null -eq $row.Live -and $row.Status -eq 'Out of scope') { 'n/a' } else { Format-Live $row.Live }
        [void] $builder.AppendLine("| ``$($row.Name)`` | $($row.Frequency) | ``$($row.WireId)`` |$lifecycle $($row.Evidence) | $status | $liveText | $($row.Notes) |")
    }

    [void] $builder.AppendLine()
}

Add-CoverageMatrix 'Viewer coverage matrix' 'The viewer has a send or receive path in source. This includes rendering and other features outside the headless backlog.' $viewerRows
Add-CoverageMatrix 'Deprecated or UDP-blacklisted coverage matrix' 'The template flags these messages even if a viewer handler still exists, for example when a message can arrive over HTTP.' $deprecatedRows -ShowLifecycle
Add-CoverageMatrix 'Legacy or unused, out of scope matrix' 'Deliberately out of scope: legacy UDP transport that current official Second Life servers replace with capabilities, or viewer paths that no longer exist. This client targets current official servers only and implements no fallbacks for these messages.' $outOfScopeRows
Add-CoverageMatrix 'No confirmed viewer LLUDP path coverage matrix' 'No viewer LLUDP send or handler was confirmed. These entries can include server traffic, test messages, and unused or legacy definitions.' $unverifiedRows
[void] $builder.AppendLine('## Capability coverage matrix')
[void] $builder.AppendLine()
$capabilityIntro = 'HTTP capabilities from the viewer seed list (`LibFopSLop.Protocol\Http\RegionCapabilities.cs`). ' +
    $icons['Implemented'] + ' **Implemented** has an audited `Fully implemented.` note; ' +
    $icons['Partial'] + ' **Partial** has a verified deficiency; ' +
    $icons['Tracked'] + ' **Tracked** needs a workflow the client cannot reach yet, and ' +
    $icons['Out of scope'] + ' **Out of scope** is deliberately unimplemented; all carry the reason from `protocol-notes.md`. Notes are deficiency-only: `AUDIT PENDING` is not a completeness claim.'
[void] $builder.AppendLine($capabilityIntro)
[void] $builder.AppendLine()
[void] $builder.AppendLine('| Capability | Status | Live test | Notes |')
[void] $builder.AppendLine('|---|---|---|---|')
foreach ($row in ($capabilityRows | Sort-Object Status, Name))
{
    $status = "$($capabilityIcons[$row.Status]) $($row.Status)"
    $liveText = if ($null -eq $row.Live -and $row.Status -eq 'Out of scope') { 'n/a' } else { Format-Live $row.Live }
    [void] $builder.AppendLine("| ``$($row.Name)`` | $status | $liveText | $($row.Note) |")
}

[void] $builder.AppendLine()
[void] $builder.AppendLine('## EventQueueGet event matrix')
[void] $builder.AppendLine()
[void] $builder.AppendLine('Events delivered over the `EventQueueGet` capability: the viewer''s `"/message/<Name>"` LLHTTPRegistration nodes that have no template entry, plus the EventQueue form of template messages whose EQ handling differs from the packet path (those rows track only the EQ adapter; the packet row above tracks the message logic). The viewer runs the same template handler for both transports (`indra/newview/lleventpoll.cpp` -> `LLMessageSystem::dispatch` -> `LLMessageHandlerBridge`), so a template message the server sends only over EQ is effectively unimplemented until `DispatchEventBatch` routes it.')
[void] $builder.AppendLine()
[void] $builder.AppendLine('| Event | Viewer evidence | Status | Live test | Notes |')
[void] $builder.AppendLine('|---|---|---|---|---|')
foreach ($row in $eventQueueRows)
{
    $status = "$($capabilityIcons[$row.Status]) $($row.Status)"
    [void] $builder.AppendLine("| ``$($row.Name)`` | $($row.Evidence) | $status | $(Format-Live $row.Live) | $($row.Note) |")
}

[void] $builder.AppendLine()
if ($liveBaseline.Count -gt 0)
{
    [void] $builder.AppendLine('## Live feature baseline')
    [void] $builder.AppendLine()
    [void] $builder.AppendLine("Result of running every registered ``LibFopSLop.LiveTests`` feature with ``--bots 2`` on $liveBaselineDate (``money-gift`` and ``object-buy`` skipped because they spend L$). ``Passed`` means the feature's own assertions passed; see the Live test columns for whether those assertions actually prove server-side behavior.")
    [void] $builder.AppendLine()
    [void] $builder.AppendLine('| Feature | Result | Failure codes | Seconds |')
    [void] $builder.AppendLine('|---|---|---|---|')
    foreach ($feature in ($liveBaseline.Keys | Sort-Object))
    {
        $entry = $liveBaseline[$feature]
        [void] $builder.AppendLine("| ``$feature`` | $($entry.Result) | $($entry.Failures) | $($entry.Seconds) |")
    }

    [void] $builder.AppendLine()
}

$outputDirectory = [System.IO.Path]::GetDirectoryName([System.IO.Path]::GetFullPath($OutputPath))
[System.IO.Directory]::CreateDirectory($outputDirectory) | Out-Null
[System.IO.File]::WriteAllText([System.IO.Path]::GetFullPath($OutputPath), $builder.ToString().TrimEnd() + [Environment]::NewLine, [System.Text.UTF8Encoding]::new($false))

$todoRows = @($rows | Where-Object { $_.Actionable -eq $true -and (Test-FullyImplemented $_.Notes) -eq $false } |
    Sort-Object Section, Name)
$todoCapabilities = @($capabilityRows | Where-Object { $_.Status -ne 'Out of scope' -and (Test-FullyImplemented $_.Note) -eq $false } |
    Sort-Object Status, Name)
$todoEvents = @($eventQueueRows | Where-Object { $_.Status -ne 'Out of scope' -and (Test-FullyImplemented $_.Note) -eq $false })
$liveTodo = @(
    foreach ($row in $rows) { if ($null -ne $row.Live -and $row.Status -ne 'Out of scope' -and $row.Live.Status -in 'Weak', 'Missing', 'Manual', 'Blocked') { [pscustomobject] @{ Kind = 'Message'; Name = $row.Name; Live = $row.Live } } }
    foreach ($row in $capabilityRows) { if ($null -ne $row.Live -and $row.Status -ne 'Out of scope' -and $row.Live.Status -in 'Weak', 'Missing', 'Manual', 'Blocked') { [pscustomobject] @{ Kind = 'Capability'; Name = $row.Name; Live = $row.Live } } }
    foreach ($row in $eventQueueRows) { if ($null -ne $row.Live -and $row.Status -ne 'Out of scope' -and $row.Live.Status -in 'Weak', 'Missing', 'Manual', 'Blocked') { [pscustomobject] @{ Kind = 'EventQueue'; Name = $row.Name; Live = $row.Live } } }
)
$todoBuilder = [System.Text.StringBuilder]::new()
[void] $todoBuilder.AppendLine('# Coverage TODOs')
[void] $todoBuilder.AppendLine()
[void] $todoBuilder.AppendLine("Generated by ``tools/Generate-UdpMessageCoverage.ps1`` from ``docs/coverage-deficiencies.json`` at viewer revision ``$viewerRevision``; do not edit by hand. Every unchecked item is a deficiency verified against the viewer source, or an audit-pending item. ``Fully implemented.`` and out-of-scope (god-only, rendering-only, dead) entries are excluded. Work the Cross-cutting section first: several message rows depend on it.")
[void] $todoBuilder.AppendLine()
[void] $todoBuilder.AppendLine("- Cross-cutting TODOs: **$(@($crossCutting).Count)**")
[void] $todoBuilder.AppendLine("- Message TODOs: **$($todoRows.Count)**")
[void] $todoBuilder.AppendLine("- Capability TODOs: **$($todoCapabilities.Count)**")
[void] $todoBuilder.AppendLine("- EventQueueGet event TODOs: **$($todoEvents.Count)**")
[void] $todoBuilder.AppendLine("- Live-test TODOs: **$($liveTodo.Count)** ($(@($liveTodo | Where-Object { $_.Live.Status -eq 'Missing' }).Count) missing, $(@($liveTodo | Where-Object { $_.Live.Status -eq 'Weak' }).Count) weak, $(@($liveTodo | Where-Object { $_.Live.Status -eq 'Manual' }).Count) manual, $(@($liveTodo | Where-Object { $_.Live.Status -eq 'Blocked' }).Count) blocked)")
[void] $todoBuilder.AppendLine("- Non-actionable messages excluded: **$(@($rows | Where-Object Actionable -eq $false).Count)**")
[void] $todoBuilder.AppendLine()
[void] $todoBuilder.AppendLine('## Cross-cutting')
[void] $todoBuilder.AppendLine()
foreach ($item in $crossCutting)
{
    [void] $todoBuilder.AppendLine("- [ ] $item")
}

[void] $todoBuilder.AppendLine('- [x] Object-addressed messages now use the owning object region host, including neighbour circuits, for reads, edits, selection, drag, task-inventory and deletion; scene observation keys local ids, update/terse sequences, cached misses and scene-tracker entities/kills by (region, local id) so equal ids in two regions stay distinct (offline-verified). Object creation ray/region selection remains tracked under ObjectAdd.')
[void] $todoBuilder.AppendLine('- [x] Downloaded server mutes now filter chat, IM, notices, invitations, offers and lures with the viewer text-chat flag semantics and legacy by-name matching; server-loaded and legacy entries can be removed (offline-verified).')
[void] $todoBuilder.AppendLine('- [x] Neighbour regions seed capabilities, poll an event queue from EstablishAgentCommunication, dispatch every child queue batch through the shared handlers, and route object-region capabilities (ObjectMedia/ObjectMediaNavigate, UpdateScriptTask, CreateTaskInventoryItem) through the owning child seed with refresh on expiry; ScriptRunningReply from a child queue reaches the script-state observer. Live Ahern to Dore crossings complete (offline: NeighbourEventQueueDispatchesParcelPropertiesWithTheNeighbourHandle, NeighbourEventQueueDispatchesScriptRunningReplies, ObjectMediaForANeighbourObjectUsesTheNeighbourCapabilityGrants).')
[void] $todoBuilder.AppendLine('- [x] EventQueueGet dispatch: every in-scope EQ LLSD adapter feeds the shared handlers, child-region queues dispatch through the same adapters with the child region handle, object-scoped replies reach their observers, and paged ParcelObjectOwnersReply rows are surfaced page-by-page with the first page completing the request, matching the viewer handlers that append across replies (offline: EventQueueInventoryNotificationsReachTheSameHandlers, EventQueueRequiredVoiceVersionPublishesTheServerRequirement, NeighbourEventQueueDispatchesParcelPropertiesWithTheNeighbourHandle, NeighbourEventQueueDispatchesScriptRunningReplies).')
[void] $todoBuilder.AppendLine()
[void] $todoBuilder.AppendLine('## Messages')
[void] $todoBuilder.AppendLine()
foreach ($row in $todoRows)
{
    $note = $row.Notes.Replace('<br>', '; ')
    [void] $todoBuilder.AppendLine("- [ ] ``$($row.Name)`` ($($row.Section), $($row.Status), ``$($row.WireId)``) - $note")
}

[void] $todoBuilder.AppendLine()
[void] $todoBuilder.AppendLine('## Capabilities')
[void] $todoBuilder.AppendLine()
foreach ($row in $todoCapabilities)
{
    $note = $row.Note.Replace('<br>', '; ')
    [void] $todoBuilder.AppendLine("- [ ] ``$($row.Name)`` ($($row.Status)) - $note")
}

[void] $todoBuilder.AppendLine()
[void] $todoBuilder.AppendLine('## EventQueueGet events')
[void] $todoBuilder.AppendLine()
foreach ($row in $todoEvents)
{
    $note = $row.Note.Replace('<br>', '; ')
    [void] $todoBuilder.AppendLine("- [ ] ``$($row.Name)`` ($($row.Status)) - $note")
}

[void] $todoBuilder.AppendLine()
[void] $todoBuilder.AppendLine('## Live tests')
[void] $todoBuilder.AppendLine()
[void] $todoBuilder.AppendLine('Each live check must assert a server-observable outcome (peer bot observes it, readback through another request, or reply content), not just a send or an ACK. Register new checks as `--feature <name>` in `LibFopSLop.LiveTests\Program.cs`. `Manual` items need the user to confirm the result out of band before the row can be marked verified; `Blocked` items need the named fixture first.')
foreach ($state in 'Missing', 'Weak', 'Manual', 'Blocked')
{
    $items = @($liveTodo | Where-Object { $_.Live.Status -eq $state } | Sort-Object Kind, Name)
    if ($items.Count -eq 0) { continue }
    [void] $todoBuilder.AppendLine()
    [void] $todoBuilder.AppendLine("### $state")
    [void] $todoBuilder.AppendLine()
    foreach ($item in $items)
    {
        $feature = if ([string]::IsNullOrWhiteSpace($item.Live.Feature)) { '' } else { " [``$($item.Live.Feature)``]" }
        [void] $todoBuilder.AppendLine("- [ ] ``$($item.Name)`` ($($item.Kind))$feature - $($item.Live.Note)")
    }
}

$todoDirectory = [System.IO.Path]::GetDirectoryName([System.IO.Path]::GetFullPath($TodoPath))
[System.IO.Directory]::CreateDirectory($todoDirectory) | Out-Null
[System.IO.File]::WriteAllText([System.IO.Path]::GetFullPath($TodoPath), $todoBuilder.ToString().TrimEnd() + [Environment]::NewLine, [System.Text.UTF8Encoding]::new($false))

Write-Output "Wrote $($rows.Count) messages to '$([System.IO.Path]::GetFullPath($OutputPath))'."
Write-Output "Wrote $($todoRows.Count) message and $($todoCapabilities.Count) capability TODOs to '$([System.IO.Path]::GetFullPath($TodoPath))'."
