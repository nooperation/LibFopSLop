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
    'AgentPause' = 'Sends the viewer pause self-report with a shared increasing serial number to the active circuit and every open neighbour.'
    'AgentResume' = 'Sends the viewer resume self-report from the same counter; nothing replies, so only the return of object updates proves it.'
    'AgentFOV' = 'Sends the vertical field of view plus the circuit code and a zero generation counter, rejecting non-finite or out-of-range angles.'
    'VelocityInterpolateOn' = 'Sends the administrative velocity-interpolation toggle to every connected simulator.'
    'VelocityInterpolateOff' = 'Sends the administrative velocity-interpolation clear to every connected simulator.'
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
    'ObjectSelect' = 'Selects an observed local object for UUID-correlated property reads.'
    'ObjectDeselect' = 'Releases selection after properties retrieval or bounded failure cleanup.'
    'ObjectProperties' = 'Reads all property fields, including permission/sale data, inventory serial, names, and binary texture UUIDs.'
    'RequestMultipleObjects' = 'Requests full state for observed cache-miss local IDs (type zero), in bounded batches of 64 rows, from ObjectUpdateCached; waits for UUID-matched full/compressed state and dedupes pending rows.'
    'ObjectUpdateCached' = 'Reads the cached local-ID/UUID/CRC rows and requests the full update for IDs with no known object, deduping pending requests and dropping entries on resolved, killed, or malformed rows; the client advertises an empty cache so a live simulator has no reason to send these.'
    'ObjectMaterial' = 'Changes an owned modifiable root legacy physical material with full-state readback and preservation of opaque upper material-byte flags.'
    'ObjectClickAction' = 'Edits owned modifiable root click-action metadata with fresh local identity and matching world-state readback; Buy requires existing sale state. Does not execute the action.'
    'MoveTaskInventory' = 'Copies one owned copyable task item into ordinary personal inventory, requiring new-item notification/readback and unchanged source. No-copy moves, non-owned items and attachment/child sources are excluded.'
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
    'RemoveTaskInventory' = 'Removes one item from an owned modifiable object and confirms absence through full RequestTaskInventory capability readback; no personal Trash mutation or ACK-only completion.'
}

$partial = @{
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
    'MapNameRequest' = 'Requests ordinary named-region metadata with layer 2, estate 0 and Godlike false; exact-name lookup with matched reply, no full prefix-search aggregation.'
    'MapBlockReply' = 'Reads typed immutable region rows, grid handles and raw metadata; handles named null terminators and exact-name confirmation. No map rendering/items or globally ordered cache.'
    'TransferRequest' = 'Requests owned script source or plain notecard bytes through inventory authorization on asset channel 2/source 3; no arbitrary file, estate or unowned transfers.'
    'TransferInfo' = 'Validates matching inventory-transfer context, resolved source asset and bounded size for the script-source and plain-notecard receivers.'
    'TransferPacket' = 'Reassembles bounded script-source and plain-notecard bytes with out-of-order/duplicate handling and requires exact size plus Done status; no general push/file transfer.'
    'TransferAbort' = 'Handles matching source abort and queues reliable receiver abort on failed/canceled script-source or notecard downloads.'
    'AgentRequestSit' = 'Requests a fresh observed root seat with explicit local offset; requires matching approval and self-parenting. Compound/moving seats and full navigation are absent.'
    'AvatarSitResponse' = 'Reads all typed sit/camera fields, handles already-seated AutoPilot replies, and confirms self-parenting. Headless camera directives are not applied.'
    'AgentSit' = 'Sends reliable unencoded sit confirmation only after observed approach arrival when not already seated; ordering is offline-verified, with no live approach claim.'
    'RezScript' = 'Creates default LSL scripts or copies owned copyable modifiable personal scripts into owned world roots; verifies task metadata/source/runtime and retained personal originals. Templates and destructive no-copy drops are excluded.'
    'CloseCircuit' = 'The transport validates the empty control body; the session otherwise treats socket closure as local teardown.'
    'AgentUpdate' = 'Implements headless movement, camera vectors, control flags, and FINISH_ANIM, not every viewer control/state field.'
    'AgentAnimation' = 'Starts/stops one animation with self signaled-state confirmation; preserves jump and removed-attachment cleanup. No batch control, arbitrary duration handling, or override reset.'
    'ObjectAdd' = 'Creates cube/cylinder/sphere/torus volumes with surface-point or simulator-raycast placement and confirms selected creation plus ownership; advanced primitive/mesh shapes are absent.'
    'DeRezObject' = 'Owned copyable world-root take-copy to ordinary personal inventory only. Requires a new matching item and world retention; no destructive take, return, task save, attachment, or god destinations.'
    'DeRezAck' = 'Matching transaction failures reject pending take-copy. Success is not inventory creation confirmation; actual new item and AIS readback are required.'
    'RezObject' = 'Rezzes owned copyable personal single-root inventory objects with viewer ray/metadata fields and original retention. Requires selected world-root/property readback; excludes no-copy, coalesced, Library/Trash/task/notecard sources.'
    'UpdateTaskInventory' = 'Edits owned modifiable task-item name/description or inserts an owned copyable plain personal notecard into an owned modifiable world root using item key 0 and preserved wire metadata; insertions require exact authorized task/personal bytes and retained origins. No asset-key updates, group authority or permission edits.'
    'MultipleObjectUpdate' = 'Edits owned modifiable root position/rotation/scale or one linked child part with parent-relative values, full-state confirmation, and uniform scale using a separate rotation packet; children omit the linked-set flag. Child shape/surface workflows are absent.'
    'ObjectFlagUpdate' = 'Edits owned root behavior flags or ExtraPhysics shape/density/friction/restitution/gravity, preserving omitted state and confirming peer readback; child/attachment changes are excluded.'
    'ParcelPropertiesRequest' = 'Requests the parcel covering a region-local rectangle with the selected sequence id; one pending request at a time and offline-verified only because the current grid no longer sends the reply over UDP.'
    'ParcelProperties' = 'Parses name/owner/group/area/flags/prims/sale/media/access fields and typed flag helpers, matching only the selected sequence id; the template marks it UDPDeprecated and no live reply was observed, so the event-queue replacement is not implemented.'
    'ParcelDwellRequest' = 'Requests the dwell counter for a parcel local id; offline-verified only because no live parcel path responded.'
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
    'SoundTrigger' = 'Reads the positional sound asset, owner/object/parent ids, region handle, region-local position and gain and publishes an immutable event; no audio playback, attenuation or mute policy.'
    'AttachedSound' = 'Reads the object-attached sound asset, owner, gain and flags and publishes an event; no looping playback or volume policy.'
    'AttachedSoundGainChange' = 'Reads the object id and new gain and publishes an event; no audio engine.'
    'PreloadSound' = 'Reads bounded sound/object/owner triples (maximum 64 rows) and publishes them as a preload event without preloading or caching assets.'
    'CoarseLocationUpdate' = 'Replaces the coarse map-avatar picture with one-metre X/Y and four-metre Z rows, keeps you/prey indices, rejects mismatched agent-ID counts and oversized bodies, and publishes typed events; no precise positions, rendering, or HTTP delivery node.'
    'RequestObjectPropertiesFamily' = 'Requests one object''s hover/pay identity with null request flags using the medium-frequency id and waits for the matching reply; no pay-price or buy flow.'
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
    'GroupAccountDetailsReply' = 'Reads the start date and Description/Amount rows, resolves only the pending request, and publishes unsolicited replies as typed events.'
    'GroupAccountTransactionsRequest' = 'Requests the group money transaction rows for the viewer''s interval with a fresh request id.'
    'GroupAccountTransactionsReply' = 'Reads the start date and Time/User/Type/Item/Amount rows, resolves only the pending request, and publishes unsolicited replies as typed events.'
    'CrossedRegion' = 'Swaps the active transport and circuit for the announced destination, re-seeds capabilities from its seed URL, resets scene/object state and reruns the handshake/movement startup; verified offline with two fake simulators, not live.'
    'TeleportStart' = 'Publishes the simulator teleport flags as an immutable event while a remote teleport is pending.'
    'TeleportFinish' = 'Validates the agent id and promotes the destination simulator through the same region swap as CrossedRegion; the remote request, cancel and promotion are offline-verified, not live.'
    'TeleportCancel' = 'Sent when a pending cross-region teleport is cancelled or times out; a closed circuit leaves the outcome unknown.'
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
    'GenericStreamingMessage' = 'Reads the u16 method and its Variable 2 payload, decodes the 0x4175 glTF material override notation (object local id, face list, per-face tex/bc/ec/mf/rf) with a bounded LLSD notation parser, resolves the object id from observed scene state, and publishes immutable per-face events; unknown methods and malformed notation are ignored.'
    'ObjectAttach' = 'Attaches one owned world root to a validated attachment point with the add flag and packed rotation, confirming a non-zero parent; no HUD layout, rendering or body-part work.'
    'ObjectDrop' = 'Drops one attachment back to a world root and confirms the parent clears while ownership stays.'
    'ObjectOwner' = 'Claims, deeds or releases one owned root with the viewer''s self/null-owner header combinations and confirms owner/group through properties readback; group-power and land authority stay server-enforced and no override bit is set.'
    'ObjectGroup' = 'Associates or clears one owned root''s group with group readback; root-only and ownership-required.'
    'ObjectIncludeInSearch' = 'Toggles one owned root''s search flag and confirms FLAGS_INCLUDE_IN_SEARCH from full-update readback; root-only.'
    'ObjectDuplicate' = 'Duplicates one owned copyable root with a region-local offset and FLAGS_CREATE_SELECTED, then confirms a new owned root from observed additions; multi-root batches, attachments and god/estate modes are absent.'
    'ObjectDuplicateOnRay' = 'Duplicates one owned copyable root along the create tool ray with bypass/intersection/copy-centers/copy-rotates flags and an optional target object; server final placement is accepted rather than assumed.'
    'ObjectExtraParams' = 'Sets one light, flexible, sculpt or projector-light parameter on an owned modifiable root with sequential typed packing and full-update readback; clearing resends the last reported data with inUse false, and reflection-probe/render-material types are excluded.'
    'ObjectShape' = 'Edits an owned modifiable root full 23-byte viewer volume parameter block or converts between four presets with full-state confirmation; compressed-update sculpt/mesh merging is absent, and sculpt mapping travels through ObjectExtraParams.'
    'ObjectLink' = 'Links up to 254 owned modifiable roots with root-first framing and requested-part parent readback; larger batching is absent.'
    'ObjectDelink' = 'Extracts specified owned modifiable parts and confirms unparented state; unknown parents/attachments and advanced physics-shape normalization are excluded.'
    'ObjectUpdate' = 'Reads avatar/volume identity, parent, position, scale/rotation/flags/material, full packed volume parameters, supported primitive presets, attachments, legacy texture-entry/media bytes, hover text and colour, and light/flexible/sculpt/projector extra parameters for root edits; compressed shape merging is absent.'
    'ObjectUpdateCompressed' = 'Reads volume identity, parent, position, scale/rotation/flags/material, packed primitive presets, attachments, and hover text with its colour when the text flag is set, keeping the previous text otherwise; compressed texture entries are not retained for surface edits.'
    'ImprovedTerseObjectUpdate' = 'Reads position deltas for known avatars/volumes, packed velocity, acceleration, XYZW volume rotation and angular velocity; merges full metadata without rolling back newer terse transforms and keeps the last motion across full updates.'
    'KillObject' = 'Retires tracked scene identities and attachments, publishes object removal, and completes pending owned-root removal waits.'
    'RemoveInventoryItem' = 'Publishes personal inventory removal notifications; not used to delete items.'
    'AvatarAnimation' = 'Publishes immutable self/peer signaled snapshots with per-avatar packet ordering, bounded tracking, and available sources; preserves self jump/attachment handling. No rendering.'
    'UpdateCreateInventoryItem' = 'Reads own-agent creation/copy rows, transaction and optional asset identity for personal item callbacks, owned-world take-copy and task-item copies; verifies inventory state. Not a full inventory sync engine.'
    'BulkUpdateInventory' = 'Reads own-agent inventory creation/copy rows, transaction and optional asset identity for callbacks and owned-world take-copy; verifies actual inventory state. Not a full inventory sync engine.'
    'ChatFromViewer' = 'Sends channel-zero whisper, say, and shout only.'
    'ChatFromSimulator' = 'Publishes audible nearby chat; typing and not-audible traffic are filtered.'
    'RegionHandshake' = 'Reads the simulator name and fields required for startup and server-side appearance support.'
    'AvatarAppearance' = 'Reads the self appearance document: appearance and COF versions, flags, hover offset and attachment rows, exposing them through a typed event and reporting the COF version that confirms a bake; texture and visual-parameter state is not interpreted.'
    'KickUser' = 'Recognized for diagnostics but no typed reason/event is exposed.'
    'ImprovedInstantMessage' = 'Direct IM and typing, conference and group text, group invites and notices, inventory and online friendship offers, object and DND events, and teleport request, offer, and decline. Resident inventory decisions act on delivered copies, not legacy reply IMs. See protocol notes for limits and live evidence.'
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
$deficiencyNotes = @{}
$capabilityDeficiencyNotes = @{}
if ((Test-Path -LiteralPath $DeficiencyPath -PathType Leaf) -eq $true)
{
    $deficiencyData = Get-Content -LiteralPath $DeficiencyPath -Raw | ConvertFrom-Json
    if ($null -ne $deficiencyData.Messages)
    {
        foreach ($property in $deficiencyData.Messages.PSObject.Properties)
        {
            $deficiencyNotes[$property.Name] = [string] $property.Value
        }
    }

    if ($null -ne $deficiencyData.Capabilities)
    {
        foreach ($property in $deficiencyData.Capabilities.PSObject.Properties)
        {
            $capabilityDeficiencyNotes[$property.Name] = [string] $property.Value
        }
    }
}

$missingNotes = @{
    'ScriptRunningReply' = 'Deprecated UDP form not handled; typed running/compiler state replies are handled through EventQueueGet.'
    'AgentGroupDataUpdate' = 'Deprecated UDP form not handled; membership updates are handled through EventQueueGet.'
    'AgentDropGroup' = 'Deprecated UDP form not handled; membership removal is handled through EventQueueGet.'
    'GroupMembersRequest' = 'Roster reads use the GroupMemberData capability instead of the legacy UDP request.'
    'GroupMembersReply' = 'Roster reads use the GroupMemberData capability instead of the legacy UDP reply.'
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

foreach ($name in $enumNames)
{
    if ($reviewedNames.Contains($name) -eq $false)
    {
        throw "MessageId '$name' does not have a reviewed Implemented or Partial status."
    }
}

foreach ($name in $reviewedNames)
{
    if ($enumNames.Contains($name) -eq $false)
    {
        throw "The reviewed status for '$name' has no matching MessageId enum member."
    }
}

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
    'ReplyTaskInventory' = 'Legacy reply plus xfer of an inv_item text stream; superseded by the RequestTaskInventory capability, which the viewer refetches over HTTP even when the UDP reply arrives.'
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
    'EnvironmentSettings' = @{ Status = 'Partial'; Note = 'Legacy environment fallback; detailed deficiency in coverage-deficiencies.json.' }
    'EstateAccess' = @{ Status = 'Out of scope'; Note = 'Estate access lists for estate owners.' }
    'ExperienceQuery' = @{ Status = 'Out of scope'; Note = 'Experience query used by the environment editor path, not by the read-only experience API.' }
    'FetchInventory2' = @{ Status = 'Out of scope'; Note = 'AIS v1 item fetch; the client uses InventoryAPIv3.' }
    'FetchInventoryDescendents2' = @{ Status = 'Out of scope'; Note = 'AIS v1 folder fetch; the client uses InventoryAPIv3.' }
    'FetchLib2' = @{ Status = 'Out of scope'; Note = 'AIS v1 library fetch; the client uses LibraryAPIv3.' }
    'FetchLibDescendents2' = @{ Status = 'Out of scope'; Note = 'AIS v1 library folder fetch; the client uses LibraryAPIv3.' }
    'GetMetadata' = @{ Status = 'Out of scope'; Note = 'Experience association lookup used by the script editor; this client has no experiences editor.' }
    'GroupExperiences' = @{ Status = 'Tracked'; Note = 'Needs a group id; the named test group UUID is not discoverable to these accounts.' }
    'GroupProposalBallot' = @{ Status = 'Out of scope'; Note = 'Legacy group voting; the viewer requests it but no current caller uses the ballot path.' }
    'IncrementCOFVersion' = @{ Status = 'Out of scope'; Note = 'Granted but never called; COF versions move through AIS writes here.' }
    'InterestList' = @{ Status = 'Out of scope'; Note = '360-capture object streaming, not object updates.' }
    'InventoryThumbnailUpload' = @{ Status = 'Out of scope'; Note = 'Snapshot thumbnail upload; this client has no snapshot path.' }
    'MapLayer' = @{ Status = 'Out of scope'; Note = 'Granted but never called by the viewer.' }
    'MapLayerGod' = @{ Status = 'Out of scope'; Note = 'God-only map layer tooling.' }
    'ModifyRegion' = @{ Status = 'Out of scope'; Note = 'God/estate region editing.' }
    'NavMeshGenerationStatus' = @{ Status = 'Out of scope'; Note = 'Pathfinding navmesh tooling.' }
    'ObjectNavMeshProperties' = @{ Status = 'Out of scope'; Note = 'Pathfinding navmesh tooling.' }
    'ParcelPropertiesUpdate' = @{ Status = 'Partial'; Note = 'Parcel edits; detailed deficiency in coverage-deficiencies.json.' }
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
    'ViewerBenefits' = @{ Status = 'Out of scope'; Note = 'Granted but never fetched; upload prices come from the login benefits.' }
    'ViewerMetrics' = @{ Status = 'Out of scope'; Note = 'Viewer telemetry.' }
    'ViewerStats' = @{ Status = 'Out of scope'; Note = 'Viewer telemetry.' }
    'VoiceSignalingRequest' = @{ Status = 'Out of scope'; Note = 'WebRTC signaling; the client has no voice stack.' }
    'EstateChangeInfo' = @{ Status = 'Out of scope'; Note = 'God/estate region change history.' }
    'ObjectAnimation' = @{ Status = 'Out of scope'; Note = 'Simulator object animation channel; the client tracks avatar animation only.' }
    'UploadBakedTexture' = @{ Status = 'Tracked'; Note = 'Server-side bake upload; this client requests baking and waits for the simulator appearance confirmation instead of uploading textures.' }
    'ViewerStartAuction' = @{ Status = 'Out of scope'; Note = 'Legacy auction start; the viewer requests it but no current caller uses it.' }
}

$sharedOnly = @{
    'AddCircuitCode' = 'Shared circuit registration; the template identifies the sender and recipient as servers.'
    'CreateTrustedCircuit' = 'Shared transport trust handshake requires a server shared secret.'
    'DenyTrustedCircuit' = 'Shared transport trust handshake requires a server shared secret.'
    'RequestTrustedCircuit' = 'Shared transport helper with no viewer call to establish bidirectional trust found.'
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

    if ($section -eq 'Viewer')
    {
        if ($status -eq 'Implemented' -or $status -eq 'Partial')
        {
            if ($deficiencyNotes.ContainsKey($message.Name))
            {
                $notes = $deficiencyNotes[$message.Name]
                if ($notes -eq 'Fully implemented.')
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
        elseif ($status -eq 'Not implemented' -and [string]::IsNullOrWhiteSpace($notes))
        {
            $notes = 'NOT IMPLEMENTED: no message-specific library behavior; audit the viewer path and add the missing workflow.'
        }
    }
    elseif ($section -eq 'Deprecated' -and [string]::IsNullOrWhiteSpace($notes))
    {
        $notes = 'No current LLUDP requirement: the template deprecates or UDP-blacklists this message.'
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
    if ($section -eq 'OutOfScope' -or $section -eq 'Deprecated')
    {
        $actionable = $false
    }
    elseif ($section -eq 'Unverified')
    {
        $actionable = $false
    }
    elseif ($notes -eq 'Fully implemented.')
    {
        $actionable = $false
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
    }
}

$viewerRows = @($rows | Where-Object Section -eq 'Viewer')
$deprecatedRows = @($rows | Where-Object Section -eq 'Deprecated')
$unverifiedRows = @($rows | Where-Object Section -eq 'Unverified')
$outOfScopeRows = @($rows | Where-Object Section -eq 'OutOfScope')
$implementedCount = @($viewerRows | Where-Object Status -eq 'Implemented').Count
$partialCount = @($viewerRows | Where-Object Status -eq 'Partial').Count
$missingCount = @($viewerRows | Where-Object Status -eq 'Not implemented').Count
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
    # An explicit classification wins over a mere name reference in code: seed-list-only,
    # estate/god-only and rendering-only capabilities must not appear implemented.
    if ($capabilityClassified.ContainsKey($name))
    {
        $note = $capabilityClassified[$name].Note
        if ($capabilityDeficiencyNotes.ContainsKey($name))
        {
            $note = $capabilityDeficiencyNotes[$name]
        }

        [pscustomobject] @{ Name = $name; Status = $capabilityClassified[$name].Status; Note = $note }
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
            if ($note -ne 'Fully implemented.')
            {
                $capabilityStatus = 'Partial'
            }
        }

        [pscustomobject] @{ Name = $name; Status = $capabilityStatus; Note = $note }
        continue
    }

    throw "Capability '$name' has no code and no classification entry."
}
$capabilityImplementedCount = @($capabilityRows | Where-Object Status -eq 'Implemented').Count
$capabilityPartialCount = @($capabilityRows | Where-Object Status -eq 'Partial').Count
$capabilityOutOfScopeCount = @($capabilityRows | Where-Object Status -eq 'Out of scope').Count
$capabilityTrackedCount = @($capabilityRows | Where-Object Status -eq 'Tracked').Count
$capabilityIcons = @{
    'Implemented' = $icons['Implemented']
    'Partial' = $icons['Partial']
    'Tracked' = $icons['Tracked']
    'Out of scope' = $icons['Out of scope']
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
[void] $builder.AppendLine('- **Zero-coding is template-driven:** `ReliableCircuit` compresses only messages in `MessageEncoding`, generated from the viewer template `Zerocoded` column; caller preferences cannot force compression of an Unencoded message.')
[void] $builder.AppendLine('- HTTP login, capabilities, AISv3, and event-queue messages are not LLUDP template packets and are tracked in `protocol-notes.md`, not this table.')
[void] $builder.AppendLine('- Rendering-only viewer behavior is intentionally outside the headless client''s scope. Appearance and object packets are marked only for the non-rendering state that LibFopSLop consumes.')
[void] $builder.AppendLine()
[void] $builder.AppendLine('## Snapshot')
[void] $builder.AppendLine()
[void] $builder.AppendLine(('- Viewer checkout revision: `{0}`' -f $viewerRevision))
[void] $builder.AppendLine("- Template messages: **$($rows.Count)**")
[void] $builder.AppendLine("- [Viewer coverage](#viewer-coverage-matrix): **$($viewerRows.Count)** ($implementedCount implemented, $partialCount partial, $missingCount not implemented)")
[void] $builder.AppendLine("- [Deprecated or UDP-blacklisted](#deprecated-or-udp-blacklisted-coverage-matrix): **$($deprecatedRows.Count)**")
[void] $builder.AppendLine("- [No confirmed viewer LLUDP path](#no-confirmed-viewer-lludp-path-coverage-matrix): **$($unverifiedRows.Count)**")
[void] $builder.AppendLine("- [Legacy or unused, out of scope](#legacy-or-unused-out-of-scope-matrix): **$($outOfScopeRows.Count)**")
[void] $builder.AppendLine("- [Capability coverage](#capability-coverage-matrix): **$($capabilityRows.Count)** seed names ($capabilityImplementedCount implemented, $capabilityPartialCount partial, $capabilityTrackedCount tracked, $capabilityOutOfScopeCount out of scope)")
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
        [void] $builder.AppendLine('| Message | Frequency | Wire ID | Lifecycle | Viewer evidence | Status | Notes |')
        [void] $builder.AppendLine('|---|---|---|---|---|---|---|')
    }
    else
    {
        [void] $builder.AppendLine('| Message | Frequency | Wire ID | Viewer evidence | Status | Notes |')
        [void] $builder.AppendLine('|---|---|---|---|---|---|')
    }

    foreach ($row in $sectionRows)
    {
        $lifecycle = if ($showLifecycle) { " $($row.Lifecycle) |" } else { '' }
        $status = "$($icons[$row.Status]) $($row.Status)"
        [void] $builder.AppendLine("| ``$($row.Name)`` | $($row.Frequency) | ``$($row.WireId)`` |$lifecycle $($row.Evidence) | $status | $($row.Notes) |")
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
[void] $builder.AppendLine('| Capability | Status | Notes |')
[void] $builder.AppendLine('|---|---|---|')
foreach ($row in ($capabilityRows | Sort-Object Status, Name))
{
    $status = "$($capabilityIcons[$row.Status]) $($row.Status)"
    [void] $builder.AppendLine("| ``$($row.Name)`` | $status | $($row.Note) |")
}

[void] $builder.AppendLine()

$outputDirectory = [System.IO.Path]::GetDirectoryName([System.IO.Path]::GetFullPath($OutputPath))
[System.IO.Directory]::CreateDirectory($outputDirectory) | Out-Null
[System.IO.File]::WriteAllText([System.IO.Path]::GetFullPath($OutputPath), $builder.ToString().TrimEnd() + [Environment]::NewLine, [System.Text.UTF8Encoding]::new($false))

$todoRows = @($rows | Where-Object { $_.Actionable -eq $true -and $_.Notes -ne 'Fully implemented.' } |
    Sort-Object Section, Name)
$todoCapabilities = @($capabilityRows | Where-Object { $_.Status -ne 'Out of scope' -and $_.Note -ne 'Fully implemented.' } |
    Sort-Object Status, Name)
$todoBuilder = [System.Text.StringBuilder]::new()
[void] $todoBuilder.AppendLine('# Coverage TODOs')
[void] $todoBuilder.AppendLine()
[void] $todoBuilder.AppendLine("Generated from ``docs/udp-message-coverage.md`` at viewer revision ``$viewerRevision``. A checked item means the note in the coverage matrix is ``Fully implemented.``; out-of-scope entries are excluded. Every unchecked item is a verified deficiency or an audit-pending item.")
[void] $todoBuilder.AppendLine()
[void] $todoBuilder.AppendLine("- Message TODOs: **$($todoRows.Count)**")
[void] $todoBuilder.AppendLine("- Capability TODOs: **$($todoCapabilities.Count)**")
[void] $todoBuilder.AppendLine("- Blocked/out-of-scope messages excluded: **$(@($rows | Where-Object Actionable -eq $false).Count)**")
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
[void] $todoBuilder.AppendLine('## Cross-cutting')
[void] $todoBuilder.AppendLine()
[void] $todoBuilder.AppendLine('- [ ] Add target-region addressing for observed child/neighbour objects; many viewer sends use the object region host while the library uses the active circuit.')
[void] $todoBuilder.AppendLine('- [ ] Apply downloaded server mute entries to the local chat/IM/object filters and support removing server-loaded entries, matching LLMuteList behavior.')

$todoDirectory = [System.IO.Path]::GetDirectoryName([System.IO.Path]::GetFullPath($TodoPath))
[System.IO.Directory]::CreateDirectory($todoDirectory) | Out-Null
[System.IO.File]::WriteAllText([System.IO.Path]::GetFullPath($TodoPath), $todoBuilder.ToString().TrimEnd() + [Environment]::NewLine, [System.Text.UTF8Encoding]::new($false))

Write-Output "Wrote $($rows.Count) messages to '$([System.IO.Path]::GetFullPath($OutputPath))'."
Write-Output "Wrote $($todoRows.Count) message and $($todoCapabilities.Count) capability TODOs to '$([System.IO.Path]::GetFullPath($TodoPath))'."
