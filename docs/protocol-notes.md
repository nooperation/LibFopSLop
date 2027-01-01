# Protocol notes (condensed)

Protocol facts, official-viewer source pointers and live-grid findings for `LibFopSLop.Protocol` /
`LibFopSLop.Client`. Viewer paths are relative to the official checkout (`D:\libs\viewer`, revision
`8d33f67151`, read-only; `indra/` prefix often omitted). Test narratives and dated live-run logs were
dropped; the full original (with every verification record) is `docs/archive/protocol-notes.md`.
Coverage status per message/capability: `docs/udp-message-coverage.md` and `docs/coverage-todos.md`
(generated from `docs/coverage-deficiencies.json` by `tools/Generate-UdpMessageCoverage.ps1`).

General rules the library follows:

- An ACK, a successful send, HTTP acceptance, a timeout or one region is never proof a feature worked; writes
  are confirmed by readback or a peer-observed event. Live checks assert peer-observable outcomes.
- No redirects on grid HTTP; HTTPS only; bounded responses; strict LLSD (malformed scalars and duplicate keys
  rejected, DTDs refused, nesting limited). Private text (profiles, notes, IMs) is never logged.
- The library never stores credentials; hardware identity, updates and login continuations are not implemented.
- **Questions at login** (`lllogininstance.cpp:209-273,310-595`; wiki `User:Brad_Linden/Login_MFA`): reason
  `mfa_challenge`, `tos` or `critical` with a `message`. Send the same login again with `token` (the code without spaces),
  `agree_to_tos` or `read_critical`. `mfa_hash` comes back once the code was right, also with a `tos` refusal; sent with later
  logins it stands for the code for 30 days. Other refusals: `key` (name, password or code wrong), `presence` (still
  logged in). `LoginAnswers`; the refusal is the inner exception of `ConnectionException`. Tested offline only: no
  smoke account has multi-factor sign-in, and the grid had no new terms to agree to.

## Login, startup and readiness

| Milestone | Meaning and viewer evidence |
| --- | --- |
| `LoginAccepted` | Affirmative XML-RPC login with session, region, simulator and seed (`llviewernetwork.cpp` `MAIN_GRID_LOGIN_URI` = `https://login.agni.lindenlab.com/cgi-bin/login.cgi`; `lllogininstance.cpp` `constructAuthParams`/`construct_start_string`; `lllogin.cpp`). Legacy `$1$` MD5 verifier over HTTPS. |
| `SeedGranted` | Successful LLSD seed POST before UDP (`llstartup.cpp` `STATE_SEED_GRANTED_WAIT`; `llviewerregion.cpp` `setSeedCapability`, `requestBaseCapabilitiesCoro`). Asked for five times, then the session is signed out (`llstartup.cpp:328,1586-1614`); also when signing in is cancelled here. The library opens the circuit for that, because the simulator knows no other way. Live 2026-12-26: Ahern answered 404 to one account for 25 minutes and seven sign-ins, others were let in; after signing in at Dore and teleporting there, signing in at Ahern worked again. |
| `CircuitEstablished` | The simulator ACKed the `UseCircuitCode` sequence (`gGotUseCircuitCodeAck`), not a local send. |
| `RegionHandshakeReceived` / `...Acknowledged` | Valid handshake answered with a reliable reply (may precede the circuit ACK); the second means the reply was ACKed (`process_region_handshake`, `unpackRegionHandshake`). |
| `MovementRequested` / `MovementConfirmed` | Request queued after the circuit ACK; confirmed by `AgentMovementComplete` matching agent, session and region handle. |
| `RegionEntered` | Movement confirmed and handshake reply ACKed. Post-entry UDP is queued; no wait for self object update, appearance or the hover POST. |
| `PeerConfirmed` logout | A matching `LogoutReply` arrived (pending ACKs flushed first). The ACK of `LogoutRequest` alone does not count. |

- **Start locations:** `llslurl.cpp` percent-decodes only the region component once (no `+` form decoding)
  before building `uri:<region>&<x>&<y>&<z>`; decoded separators/control characters are rejected.
- **RegionHandshake (Low 148):** `RegionInfo.SimName` is the destination name; `RegionInfo` also carries estate
  owner, per-agent `IsEstateManager`, water height, billable factor, cache id; `RegionInfo3` CPU class/ratio,
  colo and product strings; `RegionInfo4` extended flags and the protocol bitmask (`SupportsServerBake` = bit 0).
  Trailing blocks may be absent. C# trap: `(ulong?)null & 1 != 0` is true; write
  `RegionProtocols is { } p && (p & 1) != 0`. Live mainland: colo `aws-us-west-2b`, product
  `Mainland / Full Region`, protocols 1, sim owner all zeros.
- **LLSD:** XML follows `llsdserialize_xml.cpp`; binary and notation codecs also exist (`LlsdBinary.cs`,
  `LlsdNotation.cs`).

## Capabilities and event queue

- **Seed:** POST the full base capability list (`buildCapabilityNames`, `AISAPI::getCapNames`) plus caller
  additions; keep every usable HTTPS grant by exact name, requested or not. Missing grants only fail when used.
  Generic requests stay under the granted endpoint.
- **EventQueueGet** (`lleventpoll.cpp` `eventPollCoro`): POST `ack` (undefined, then the previous `id`) and
  `done:false`; dispatch named `events`. One poll starts after `RegionEntered`; the cursor advances after
  session dispatch. Cursors may be integer, string or undefined; adjacent repeats are not redispatched;
  malformed entries are skipped and counted, malformed batches fail the poll. Long no-event timeouts repoll
  with the same cursor; failures retry 15 times with 1 + 3n s backoff; a 404 stops polling without killing UDP;
  main-region exhaustion forces the viewer's disconnect on the 16th consecutive failure.
- **EQ dispatch = UDP dispatch:** `lleventpoll.cpp:95-112` hands every event to `LLMessageSystem::dispatch`
  (`LLMessageHandlerBridge`, `/message/<name>`), so EQ-delivered template messages (ParcelProperties,
  ParcelObjectOwnersReply, LandStatReply, PlacesReply, TeleportFinish/Failed, CrossedRegion, EnableSimulator,
  CoarseLocationUpdate, inventory notifications, SimConsoleResponse, pathfinding updates) run the same handlers
  (`SimMessages.LlsdEvents`, `ClientSession.EventQueueAdapter`). Unhandled ones surface as `SimulatorEvent`
  when `ReceiveSimulatorEvents` is on.
- **Child regions:** the simulator repeats `EstablishAgentCommunication` (`agent-id`, `seed-capability`,
  `sim-ip-and-port`) until established. Match `sim-ip-and-port` to the open neighbour link, POST its seed, and
  run a per-neighbour EQ poll (it carries EstablishAgentCommunication, CrossedRegion, TeleportFinish,
  Enable/DisableSimulator and the shared adapters with the child handle). Without this the simulator never
  completes a border crossing.

## Names and profiles

- **Display names:** `GetDisplayNames` GET `ids=<uuid>`, read the matching `agents` row
  (`llavatarnamecache.cpp`, `llavatarname.cpp` incl. `display_name_next_update`). `SetDisplayName` POSTs
  `display_name: [old, new]`; completion is `SetDisplayNameReply` status 200 (observers get `DisplayNameUpdate`
  with a nested `agent`). Never retried. A reset to the username posts an empty new name
  (`llfloaterdisplayname.cpp` `onSave`). Live 2026-12-19: an account free to change reported
  `display_name_next_update` as the Unix epoch; after a confirmed change it read exactly 7 days later.
- **Resident search:** `AvatarPickerSearch` GET `<cap>/?page_size=100&names=<query>` with dots → spaces
  (`llfloateravatarpicker.cpp:548-573,747-784`); keep granted query parameters; 100 rows means more may exist.
  Legacy `AvatarPickerRequest` fallback not implemented.
- **AgentProfile** (`llavatarpropertiesprocessor.cpp:118-128,266-361`): GET `<cap>/<uuid>`, `result.id` must
  match; absent fields stay unknown except notes (absent = empty, as `:318` does). Writes are single-field PUTs
  (`llpanelavatar.cpp:125-170`): `sl_about_text`, `fl_about_text` (65,000 bytes), `notes` (about the viewed
  resident, 65,530 bytes), `allow_publish`, `hide_age` (only when the GET advertises it: `result.has("hide_age")`;
  the live grid currently does not), `sl_image_id`/`fl_image_id` (zero UUID clears). Each write is serialized,
  sent once and confirmed by readback; other fields are never replaced. Legacy profile UDP messages are dead in
  the current viewer (reply handlers only log; no senders).
- **Profile image upload** (`llpanelprofile.cpp:105-262`): POST `{"profile-image-asset":"sl_image_id"|"fl_image_id"}`
  to `UploadAgentProfileImage`, POST the bytes to the one-time `uploader` URL as `application/jp2`, require
  `state == "complete"` and `new_asset`; up to three attempts with a fresh uploader and 1 s pause. Payload ≤ 1 MiB.
  Live: the uploader rejects some generic JP2 containers (`LLKDUMessageError::flush()`) and accepts raw
  codestreams — send codestreams (the viewer's own encoder output, ≤256×256). Confirm through AgentProfile
  readback. A redirected uploader reports `RedirectNotSupported` (the viewer would follow it).

## Avatar actions

- **Sit:** `AgentRequestSit` (High 6, reliable, zero-coded, 60 bytes: agent/session, target, pick offset) from
  `llviewermenu.cpp:4633-4648`. `AvatarSitResponse` (High 21, 66 bytes: object, AutoPilot, position, 3-float
  quaternion, camera offsets, ForceMouselook; `llviewermessage.cpp:4218-4261`). Already seated on the root →
  no approach even with AutoPilot. Approach case: walk to position + rotated offset (0.5 m stop), then reliable
  `AgentSit` (High 7) only after arriving. Completion needs approval and self-parenting. An approach sit (Sandbox
  Cordova cube, no sit target) walked and sat live 2026-12-19.
- **Autopilot cancel:** only movement takeovers stop it: `resetView` from moveAt/moveYaw
  (`llagentcamera.cpp:296-299`), the stop key (`llviewerinput.cpp:703`) and the tracker. State, draw-distance,
  away, editing and mouse-button updates keep going during an approach; cancelling on them never seated.
- **From one seat to another** the simulator answers with AutoPilot set and then moves the avatar itself, without `AgentSit` (live
  2026-12-25). `SitOnObjectAsync` waits 3 s for that; only then it stands up and asks again (fixture test).
- **Seated position:** a parented agent's ObjectUpdate position is the offset in the seat's frame. The agent's
  region position is seat world position + offset × seat rotation; nothing else updates it while seated.
- **Sit camera:** `CameraEyeOffset`/`CameraAtOffset` stay relative to the sat-on prim (`object + offset * rot`,
  `llagentcamera.cpp:1752-1759,1905-1916`) until standing. `ForceMouselook` enters mouselook on sitting; standing
  does not leave it (`llvoavatar.cpp:8135-8138,8271`). Prim sit target and camera offsets persist after the setting
  script ran (verified in a no-script parcel).
- **Sit offset** is `LLAgentCamera::calcFocusOffset` (`llagentcamera.cpp:412-579` via `llviewerwindow.cpp:6560`): a
  region-axis vector from the prim's position (click ray clipped into the box, biased toward the centre by distance),
  not rotated or scaled into the prim. Sending the hit in prim-local scaled space got "There is no suitable surface to
  sit on, try another spot." on a prim without a sit target; the official offset sat (Ahern ledge, live 2026-12-19).
- A neighbour (child) simulator refuses `AgentRequestSit`: alert "Try moving closer. Can't sit on object because it
  is not in the same region as you." Its `AvatarSitResponse` and alerts arrive on the neighbour circuit. After
  walking into that region the same request sits (Dore bench from Ahern, live).
- **AgentAnimation** (High 5, reliable): rows of UUID + StartAnim; the viewer adds one empty
  PhysicalAvatarEventList row (52-byte stop packet). **AvatarAnimation** (High 20) replaces the sender's full
  signaled map (UUID + signed sequence; source rows by index). Self requests complete on matching self state
  (20 s); per-avatar sequence ordering rejects stale snapshots. Built-in hello UUID: `llanimationstates.cpp:95`.
- **What an avatar does, from its signalled animations:** the simulator signals one built-in locomotion animation at a time
  (`llanimationstates.cpp:52-166`), also while others play. An animation this client starts is listed next to it with the
  avatar's own id as its source. `llSetAnimationOverride` puts the script's animation in place of the built-in one, with a
  null source, so the built-in id is not signalled at all; `AgentAnimation` with a null id clears those overrides until the
  script sets them again. A ground sit has no parent object, an object sit does. Observed 2026-12-24.
- **Script permissions:** `ScriptQuestion` (Low 188) → `ScriptAnswerYes` (Low 132) with the selected signed mask;
  denial = 0 (`llviewermessage.cpp:5611-5667,5740-5788`; bits in `llscriptruntimeperms.h:43-69`, TriggerAnimation
  = 16, DebitMoney = 2). Never auto-grant; experience-associated grants are refused (needs the experience
  permission workflow). Prompts: 64 pending, 2-minute expiry, local ids (the wire has no transaction id).
  The message has the owner only as a name, no id. In a busy sandbox a script's repeated request arrived 20 to 60 s
  apart whatever its timer (2026-12-26).
- **RevokePermissions** (Low 193, `llagent.cpp:3376-3399`): only TriggerAnimation (16) and OverrideAnimations
  (32768) are accepted; any other bit drops the request. Default mask 0x8010.
- **ScriptDialog** (Low 190; `llviewermessage.cpp:6488-6636`): object, owner labels, object name, message,
  signed channel, image, up to 12 buttons, optional OwnerData. Reply `ScriptDialogReply` (Low 191) with channel,
  button index and label; Ignore sends nothing. Text boxes are marked by the literal in `lllslconstants.h:213`;
  an empty submission sends a length-1 null string; input capped at 250 (`panel_notify_textbox.xml:64`).
  Identity is object/channel (no transaction id). Mute checks run before publishing.
- **Script controls:** `ScriptControlChange` rows (`TakeControls`, raw `Controls`, `PassToAgent`) are deltas
  with per-bit reference counts and no object/script id (`llagent.cpp:3814-3873`). `ForceScriptControlRelease`
  (Low 192) releases this avatar's controls from all scripts. LSL `llInstantMessage` sleeps 2 s — live checks
  must wait it out.
- **Same-region teleport:** `TeleportLocationRequest` (Low 63: handle, position, look (default (0,1,0))) →
  `TeleportLocal` (Low 64; flying flag `1 << 13`, `llteleportflags.h:44`) → reliable forced AgentUpdate.
  Simulators may send `TeleportStart` first: `TeleportLocal` must clear the remote-teleport movement gate or
  every later AgentUpdate is suppressed. `TeleportFailed` (Low 74, optional alert tail) rejects. No transaction
  id; 30 s deadline; ~2 m landing tolerance for ground adjustment.
- **IM dialogs:** full `EInstantMessage` set (`llinstantmessage.h`, 1..42). 13/16 = ad-hoc conference invite /
  creator start (not for known group sessions), 23 = lure accepted, 40 = friendship declined
  (`llimprocessing.cpp:66-114`; session classification `llimview.cpp:1478-1495`). No live trigger for 13/23/40.

## Objects and task inventory

- **Notecard in an object that was never saved** has a null asset id: show an empty page, request nothing (`llpreviewnotecard.cpp:260-269`).
- **Task script source:** requires copy + modify (`llpreviewscript.cpp:2339-2372`). Transport is LLUDP
  `TransferRequest` (Low 153, channel 2, source 3, 100-byte params: six UUIDs + S32 type, little-endian;
  `lltransfermanager.cpp:948-996`, `llassetstorage.cpp:839-930`, priority 101), not ViewerAsset. Replies:
  `TransferInfo` (Low 154; the returned asset id is authoritative, may differ from the request),
  `TransferPacket` (High 17; S32 packet/status), `TransferAbort` (Low 155). Complete only on contiguous bytes =
  declared size and status Done (1); -3 = permission denied. Payload ≤ 2,048 bytes/packet. Task requests go to
  the object's region circuit and send `InventoryItemDetails.OwnerId`.
- **Take copy:** `DeRezObject` (Low 291; destination 1 = acquire/copy, 4 = take, 5 = god copy, plus save/return/
  trash; `llselectmgr.h:68-79`; `llviewermenu.cpp:5050-5244`). `DeRezAck` (Low 292) is only sent for derezzes that
  create no viewer inventory (task saves); success or ACK never proves an item exists. Destination 0 without a folder is
  ignored without a word; 4 without one goes to Objects. The viewer names the folder (`ObjectProperties` FolderID, the one
  it was rezzed from) for 4 and Objects for 1. `UpdateCreateInventoryItem`
  is not correlated by transaction for normal take copy (live: the reply's transaction did not match), so
  confirm by a new matching item (owner/creator/name/type/parent) via AIS. Live: object asset UUIDs come back
  zero in both UDP and AIS; treat as unknown. `shadow_id` decodes by UUID-byte XOR (`llinventory.cpp:1038-1056`).
  A foreign ReturnToOwner gets an AlertMessage containing "permission", not a DeRezAck failure.
- **Task item metadata:** `UpdateTaskInventory` (Low 286, key 0, full inventory block incl. additive checksum;
  `llviewerobject.cpp:3733-3763`). Inventory text is sanitized by the viewer (`llinventory.cpp:178-185,522-535`:
  nonstandard ASCII and `|` replaced, names trimmed; LF kept), so reject noncanonical text instead of sending
  something whose readback can never match. `RequestTaskInventory` reports zero asset ids.
  Live (Sandbox Cordova, 2026-12-18), a task copy made by `UpdateTaskInventory` differs from its personal item:
  the simulator renames it "Name N" when the contents already hold that name ("Object 1" … "Object 5"), and the
  copy takes the container's group, not the item's: an item taken under the active group lands groupless in a
  groupless prim, and a groupless item lands with the group of a prim rezzed under the active group (2026-12-19).
  Match readbacks on the uniquified name and ignore the group.
- **Save back to object contents** (`save_object_back_to_contents`, `llviewermenu.cpp:5195-5218`;
  `enable_save_into_task_inventory`, `:8682-8695`): an object rezzed from a prim's contents carries that prim as
  ObjectProperties `FromTaskID`. `DeRezObject` destination 2 (`DRD_SAVE_INTO_TASK_INVENTORY`) with the prim as
  `DestinationID` writes the object back, and it stays in the world; there is no client-side permission gate.
  Live (Sandbox Cordova, 2026-12-19, `task-save-back`):
  - the contents serial went 1→3 and the item kept its id (`RequestTaskInventory` asset ids are zero, so watch the
    serial);
  - rezzing the item again gave the edited scale.
- **Rez from inventory:** `RezObject` (Low 293; `lltooldraganddrop.cpp:1842-2006`): empty task/target ids, ray end
  doubled when simulator raycasting is on, `RayEndIsIntersection=false`, permission slam fields forwarded. The
  inventory block carries no asset id; checksum per `llinventory.cpp:494-518`, `llpermissions.cpp:127-134`,
  `llsaleinfo.cpp:74-78`. Coalesced flag `0x200000` (`llinventorydefines.h:80-81`). Confirm by a new selected
  root with matching owner/creator/name near the ray.
- **Inventory offers:** give = `ImprovedInstantMessage` dialog 4, fresh transaction, 17-byte bucket (asset type
  + item id) (`llgiveinventory.cpp:375-408`). The backend has already copied a resident offer into the
  recipient's inventory before the IM arrives (`llviewermessage.cpp:1715-1719`); the incoming id is that copy.
  Resident accept/decline sends nothing: decline moves the copy to Trash (`LLDiscardAgentOffer`). For a folder the id
  names a folder, delivered with its contents. Object/group
  offers use the task-style accept/decline responses.
- **Folder offers:** same dialog with the folder name as text; the bucket is 17 bytes per entry, the folder first,
  then every descendant folder (all typed 8, the category asset type), then every giveable item by asset type
  (`commitGiveInventoryCategory`, `llgiveinventory.cpp:481-591`). At most 42 entries (`MAX_ITEMS`, line 54).
  Giveable (`LLGiveable`, 68-91; `itemTransferCommonlyAllowed`, `llinventoryfunctions.cpp:2827-2845`): transferable,
  and objects/clothing/body parts only when not worn; no-copy items are given after a confirmation.
- **No-copy gifts** use the same message; the region takes the item out of the giver's inventory and the viewer drops it at once
  (`llgiveinventory.cpp:356-359`). Live 2026-12-25: gone from the giver, delivered to the other account; a decline left it in the receiver's Trash.
- The profile (`AgentProfile` capability) also says "not online" of an online resident who is not a friend sharing it (live 2026-12-29);
  the official viewer shows the status of such friends only (llpanelprofile.cpp, `LLPanelProfileSecondLife::updateOnlineStatus`).
- `DirPeopleReply.Online` is false for people who are online, and `MapBlockReply.Agents` is 0 for full regions (both live 2026-12-25). Counts come
  from map items of type agent locations (`Extra` is the number at the place; the asker is left out, `llworldmapview.cpp:1136`).
- A directory reply has one row more than the page (100) when there are more (`llpaneldirbrowser.cpp:1130`); the next `QueryStart` is 100 further.
- `PickDelete` has no answer, and neither has `pickinforequest` for a pick that is gone, so only a timeout confirms it.
- The region sends no inventory notice for an item another resident gave. The receiver has to fetch it (`InventoryItemRefreshedEvent`).

## Map and money

- **Region search by the beginning of a name:** the same MapNameRequest answers with every region whose name begins so, in one or more MapBlockReply, and a row with access 255 at the end. The viewer sends the
  text in lower case, and with `#` behind it below three characters, which asks for that very name (llfloaterworldmap.cpp:1424). `MapClient.FindRegionsAsync`.
- **MapNameRequest** (Low 408: layer flag 2, estate 0, not godlike, name ≤ 254 UTF-8 bytes) →
  **MapBlockReply** (Low 409: grid X/Y, name, access, flags, water height, agents, map image). Handle = (grid ×
  256) per axis (`llregionhandle.h:34-39`). A same-name lowercase row at 0/0 with access 255 is the "null sim"
  end marker, not a region (`llworldmap.cpp:396-407`; `llfloaterworldmap.cpp:1708-1775`); a null-only reply means
  not found. Access 254 is a region that is down (`llcommon/indra_constants.h:165`, `llworldmap.h:118`).
- **MoneyBalanceRequest** (Low 313, null transaction) → **MoneyBalanceReply** (Low 314: success, balance, land
  credit/commitment, description; optional TransactionInfo with type, source/dest, flags, amount)
  (`llstatusbar.cpp:430-452`; `llviewermessage.cpp:4517-4688`). No request id, so freshness is by packet
  sequence after the send. Never log amounts.
  - The payment notification is built from TransactionInfo. Null source and destination mean a pure balance update
    (no notice). A source equal to self gives PaymentSent or PaymentFailure, and anything else gives PaymentReceived.
  - Gift (5001) with the description "Payment" means no reason was typed. A muted payer's reason is dropped
    (`llviewermessage.cpp:4581-4800`).

- A payment can be reported again after the next sign-in, with the balance unchanged. It is the same payment, not a new one with a fee.

## UDP, movement and chat

- **Socket buffers, ping and loss** (`llmessage/net.cpp:79-80,277-283`; `llcircuit.cpp:716-830,1040-1075,1370-1400`):
  the viewer sets SO_RCVBUF 800000 / SO_SNDBUF 200000. With the OS default receive buffer the region's login object
  burst overflowed it (live Ahern: 87 of 629 inbound packets lost, 0 after the change). Ping is the
  StartPingCheck→CompletePingCheck round trip (the in-transit time when longer), averaged with alpha 0.2 and capped
  at 2 s; a sequence gap marks ids potentially lost, late arrivals and RESENT packets clear or skip them, and ids
  still missing after min(5 s, averaged ping × 16) count as lost, checked when each ping is sent.
  `DiagnosticsClient.GetCircuitHealth()` publishes these at 4 Hz.
- **Packet layer** (`message.h`, `lltemplatemessagebuilder.cpp`, `lltemplatemessagereader.cpp`): sequence is
  big-endian; byte 5 is padding *after* the variable-length message id (high/medium/low prefixes; fixed ids use
  the low four-byte form). Template integers and length prefixes are little-endian; UUIDs use canonical bytes,
  not .NET's mixed-endian default.
- **Zerocoding** (`llzerocode.h` is authoritative over `message.h` comments): six-byte header untouched; `00 N` =
  N zero bytes, extended runs use a cumulative count; only use it when shorter. Strip the appended ACK tail
  (big-endian ids + trailing count) before expanding; `PacketAck` entries are little-endian with a leading count.
- **Reliability** (`llcircuit.cpp`): resend the same sequence with the resent flag; ACK reliable duplicates
  without redispatch; echo ping ids. Official `UseCircuitCode` at sign-in: 3 retries at 5 s (`settings.xml`). Bounded receive history, monotonic clock.
  This client differs on purpose for the startup messages (`UseCircuitCode`, `RegionHandshakeReply`, `CompleteAgentMovement`): 9 repeats at 2 s,
  and `UseCircuitCode` to a teleport destination until the 55 s limit, because there is no way back to the old region by then. Other traffic waits
  five times the averaged ping, at least 1 s, as `llcircuit.cpp:354-357`.
- **Web requests are repeated.** The official viewer repeats every request five times after 1, 2, 4, 5 and 5 s (or `Retry-After` below 30 s) for the statuses 499
  to 599 and broken connections (`httpcommon.cpp:232`, `_httppolicy.cpp:153`, defaults in `_httpinternal.h:130`); not the event queue (`lleventpoll.cpp:180`) nor
  the chat history service (`llchatservicehistory.cpp:965`). `WebRetryHandler` does the same for requests that only ask or set a value. On purpose it differs
  for requests that change something: those are repeated only when they never left, because a paid upload that is refused can still be charged.
- **Post-entry:** throttle, viewport size (virtual for headless), stationary AgentUpdate, DND animation stop,
  walk/run sync (`llviewerthrottle.cpp`, `llviewerwindow.cpp` `sendShapeToSim`, `llagent.cpp`). Hover height:
  POST LLSD real `hover_height` to `AgentPreferences` on every region start, clamped −3..3
  (`llvoavatarself.cpp:233-255,2818-2836`).
- **Self position:** identify the self local id by agent UUID in a full update, then take newer terse updates;
  parented transforms are not region-local. A terse update while seated is the new seat-relative position (a script moved
  its sitter). `AgentMovementComplete` anchors the camera until then.
- **Movement:** control bits in `indra_constants.h`; immediate send on input change plus a follow-up after
  release; 100 ms tick while held, ~1 Hz idle. Jump = `UP_POS | FAST_UP` for 200 ms (< 500 ms auto-fly
  threshold, `llviewerinput.cpp` `FLY_TIME`). Jump completion: stop the built-in animation at duration minus
  ease-out; pre-jump waits for release then pulses `FINISH_ANIM` (`llagent.cpp` `requestStopMotion`).
- **Typing:** CHAT_TYPE_START/STOP rows plus AgentUpdate state `AGENT_STATE_TYPING` (0x04); any other value leaves
  the grid unaware.
- **AgentUpdate State/Flags are bit sets:** State `AGENT_STATE_TYPING` 0x04 and `AGENT_STATE_EDITING` 0x10 (set while
  a selection is shown or the edit tool is active; `llagent.cpp:107-108,2228-2247`). Flags `AU_FLAGS_HIDETITLE` 0x01
  (RenderHideGroupTitle) and `AU_FLAGS_CLIENT_AUTOPILOT` 0x02 while a client autopilot steers
  (`llviewermessage.cpp:159-161,3270-3278`). Observed live (Ahern, 2026-12-19): with HIDETITLE set, a peer's copy of
  the avatar's `Title` name-value becomes empty on the next full update and returns when the flag clears.
- **Nearby chat:** `ChatFromViewer` (channel, type 1 normal, reliable). `ChatFromSimulator` carries sender name,
  signed audibility in an unsigned byte, and the speaker's region-local `Position` before the message. Incoming
  chat is buffered (32) until `RegionEntered`. Muting checks source and owner ids (`llviewermessage.cpp:2410-2419`);
  object IMs check the object id in the session field (`llimprocessing.cpp:454-458`). Live chat works; an old
  "unreliable" verdict was a harness bug (chat receipt disabled).
- SOCKS 5 (`llproxy.cpp:87-260`): authentication none or password, then UDP ASSOCIATE with address and port 0. The relay is the
  proxy's own address with the port of the answer; the address in the answer is ignored. Each datagram has a 10-byte header (0, 0,
  fragment 0, type 1, IPv4, port, network order) in both directions. The relay ends with the TCP connection.

## Object updates

- **ObjectUpdate** fields (template order): TextureEntry, TextureAnim, NameValue, Data, `Text` (Variable 1, NUL
  trimmed) + `TextColor` (fixed 4-byte `LLColor4U`, no length prefix), MediaURL, PSBlock, ExtraParams, attached
  sound (Sound, OwnerID, Gain, Flags, Radius), joint block. Full updates always carry current text (empty =
  cleared). NameValue pairs include `FirstName`/`LastName`/`Title` (group title).
- **Particles (`PSBlock`, Variable 2):** exactly 86 bytes = legacy 68-byte system + 18-byte particle block; larger =
  `S32 syssize`, system, `S32 partsize`, particle block (+ optional glow/blend bytes) (`llpartdata.cpp:371-397`).
  LLDataPacker fixed point (8.8 unsigned, 3.5 scale, signed 8.7 offsets), big-endian UUIDs, zero CRC rejected.
  Compressed updates carry the legacy block only with flag `0x8`; special code `0x400` marks an unrepresentable
  non-legacy source.
- **Generic data** (`Data`, the number of linked parts and tree species): every full and compressed update replaces it, and one without it clears it
  (`llviewerobject.cpp:1467-1500,1824-1843`). An object keeps a wrong part count after an unlink otherwise.
- **TextureAnim:** 16 bytes (mode, face (-1 all), size X/Y, start, length, rate; `lltextureanim.cpp`). Full
  updates replace (empty clears); compressed/terse preserve.
- **Compressed updates** (`llviewerobject.cpp:1723-1740`): hover text only when `FLAGS_TEXT` (0x4), NUL-terminated
  inside the blob (`lldatapacker.cpp:256-269`), then 4-byte colour; without the flag keep the previous text.
- **Terse updates** (`llviewerobject.cpp:1732-1770`): position, then U16-quantized velocity (±128), acceleration
  (±64), XYZW rotation (−1..1) and angular velocity (±64) via `U16_to_F32` (`llquantize.h:70-75`). Full and
  compressed updates carry no motion: keep the stored values. Grab-moved non-physical objects reach observers by
  full updates only. Avatar rows carry the agent's angular velocity too (`SceneEntity.AngularVelocity`); it is the
  yaw rate `LLFlyAdjustMotion` banks with (`LLVOAvatar::getCharacterAngularVelocity`, `llvoavatar.cpp:7207`).
- **Avatar foot plane:** avatar terse rows (after IsAvatar) and 76/140/48-byte full ObjectData lead with a
  16-byte CollisionPlane: normal xyz then distance w, region frame, plane `n . p = w`, all zero when there is no
  contact (`llviewerobject.cpp:1383-1391`, `1612-1620`, `1733-1735`; `LLVOAvatar::setFootPlane`). Decoded into
  `SceneEntity.FootPlane`; stand foot planting grounds against it (`llworld.cpp:568-584`). Live Ahern: flat
  paving gives (0, 0, 1, z), and an avatar on a planter rim reported a steep face (0.10, 0.96, 0.26).
- **Sequencing:** separate full/terse sequence tracking; kills tombstone local ids so stale updates cannot
  resurrect objects.

## Building and editing objects

- **ObjectAdd** (`lltoolplacer.cpp:232-422`; shape params via `llvolumemessage.cpp`): `FLAGS_CREATE_SELECTED`
  (`llviewerobjectlist.cpp:279-292`); no transaction id, so confirm a new selected root near the ray with creator =
  owner = agent via ObjectProperties. Use `BypassRaycast` only with a known surface point; otherwise give a real
  ray (`RayEndIsIntersection=false`). An airborne "surface" yields `FailedToPlaceObject`. Protected infohub parcels
  deny PF_ALLOW_CREATE_OBJECTS (creation times out).
- **Select/properties:** reliable select/deselect; `ObjectProperties` matched by UUID (masks, sale, inventory
  serial, names, texture ids; `llselectmgr.cpp:5982-5995`).
- **ObjectDelete:** owned roots only, `Force = false`; completion = later `KillObject`.
- **Alerts:** `AlertMessage`/`AgentAlertMessage` (`llviewermessage.cpp:5269-5314`) with structured info; an
  unrelated alert is not an operation reply. AlertInfo `ExtraParams` is `Variable 1` serialized LLSD read with
  `LLSDSerialize::deserialize` (`llsdserialize.cpp:276-400`): a binary/notation/XML header picks the parser, else
  a leading `<` means XML and anything else notation (`LlsdSerialized`, `SimulatorAlertInfo.Parameters`). Live regions
  send the header `<? LLSD/XML ?>`, which an XML reader refuses: cut it off first.
  A region closed to the resident's content preference answers a teleport with AlertInfo `RegionTPAccessBlocked` and only
  `_region_access` (13, 21, 42), without the region's name (live, London City 21; `llviewermessage.cpp:5018-5033`). The
  official code also handles `TeleportEntryAccessBlocked` (`:4952`). Entering on foot, buying and claiming land have
  `RegionEntryAccessBlocked`, `LandBuyAccessBlocked`, `LandClaimAccessBlocked` (`:4851-4935`). After `UpdateAgentInformation`
  the same teleport works at once.
  Region restart warnings are AlertInfo `RegionRestartMinutes` (`MINUTES`, `NAME`) or `RegionRestartSeconds`
  (`SECONDS`, `NAME`) (`llviewermessage.cpp:5160-5190`); a cancel is the plain system alert "/Region restart
  cancelled." (`:5366-5371`).
- **MultipleObjectUpdate** (`llselectmgr.h:59-64`, `.cpp:4704-4766`): flags position/rotation/scale/linked-set/
  uniform; data order position, quaternion XYZ, scale. Root edits use the linked-set flag. Edit-linked-parts sends
  each part's own local id with parent-relative values and no linked-set flag. Live: a combined position+rotation+
  scale+uniform packet ignored the rotation — send uniform position/scale and rotation separately
  (`llmanipscale.cpp:1148-1172`). Readback tolerances: 2 cm, 1 mm, quaternion |dot| ≥ 0.999999.
  Worn attachment roots (parented to the avatar) take the same root rows with the linked-set flag, but position
  and rotation are attachment-point-relative (`llmaniptranslate.cpp:695-720`); the viewer clamps the offset to
  `MAX_ATTACHMENT_DIST` 3.5 m (`llpanelobject.cpp:96`). Live (Ahern): an Avatar Center attachment with move but no
  modify rights accepted an offset (0, 0, 0.1177) and a −12° local Y rotation, and read both back.
  Sandbox Cordova: a worn cube took uniform corner scale and a non-uniform face scale with the matching
  attachment-relative position in the same root row.
  A rotation in the same row as a scale is ignored without an error (live, Sandbox Island): send it in a message of its own.
- **RequestMultipleObjects** (`llviewerregion.cpp:2937-2962`), cache-miss type 0 = full data.
- **ObjectMaterial** (`llviewerobject.cpp:5279-5292`): legacy physical material; base mask `0x0F`
  (`material_codes.h:42`), keep upper bits. Changing material resets custom density/friction/restitution/gravity
  to the material defaults (live: 1000/0.3/0.4/1 for metal).
- **ObjectFlagUpdate** (`llviewerobject.cpp:7246-7279`): local id + physics/temporary/phantom/obsolete
  CastsShadows (false), then ExtraPhysics rows: zero rows keeps advanced physics; one row = U8 shape + F32
  density/friction/restitution/gravity. UI ranges: density 1..22587, friction 0..255, restitution 0..1, gravity
  −1..28 (`llpanelvolume.cpp:912-943`). A root with shape `None` was rejected live (the viewer normalizes None to
  convex hull). Reads: `GetObjectPhysicsData` (`object_ids` array, keyed by UUID); EQ `ObjectPhysicsProperties`
  keyed by local id (signed LLSD for high U32 ids). Linked children report only the shape type, no density or friction (live).
- **ObjectSaleInfo** (Low 106, roots only: local id, type U8, price S32 clamped 0..S32_MAX;
  `llselectmgr.cpp:5084-5092,5657-5666`). The library rewrites Buy/Touch click actions across the linkset when the
  for-sale state flips (`llpanelpermissions.cpp`).
- **MoveTaskInventory** (Low 288, unencoded reliable; no transaction): task → personal copy
  (`llviewerobject.cpp:2953-2977`). The viewer deletes the task copy only without copy permission. Confirm by a new
  matching personal item.
- **Personal script reads** (`llpreviewscript.cpp:1924-1942`): copy + modify, `getInvItemAsset` with an empty object
  id; the transfer reply supplies the real asset id even when AIS hides it.
- **RezScript** (Low 304; `lltooldraganddrop.cpp:1788-1831`, `llviewerobject.cpp:2825-2867`): personal → task script
  with the personal item id, parent = object, active flag, empty transaction; checksum uses the authorized source
  asset id. Requires EQ (for `ScriptRunningReply`). Live: the server sets task LastOwner to the personal owner and a
  new CreationDate. Scripts without copy or modify go in too (live 2026-12-26): the object's contents then give a null asset
  id, source and run state cannot be read, and without copy the item leaves the inventory, with either message.
- **Notecard into task:** `UpdateTaskInventory` key 0 with the cloned item (creation date refreshed;
  `lltooldraganddrop.cpp:2009-2055`); task reads use asset type 7 via inventory authorization. Same LastOwner/date
  normalization live.
- **CreateInventoryItem** (Low 305; `llviewerinventory.cpp:1226-1242,1768-1846`): LSL = types 10/10 subtype 0 (Lua
  is subtype 1, excluded); callback id confirms. Default next-owner mask `PERM_ALL`. The simulator supplies the
  default source.
- **UpdateScriptAgent** (`llpreviewscript.cpp:2071-2090`; body `item_id` + `target` mono): two-step uploader. The
  asset is stored before compilation results (`llviewerassetupload.cpp:748-790`): a compile failure still stores
  the source (`Compiled=false`, `SourceStored=true`).
- **Grab:** `ObjectGrab` (Low 117: local id, grab offset, SurfaceInfo row) → `ObjectGrabUpdate` (Low 118: object UUID,
  initial offset, region grab position, elapsed ms) → `ObjectDeGrab` (Low 119) (`lltoolgrab.cpp:390-425,859-899,
  1170-1228`). Menu Touch sends grab + degrab with zero offset, **unreliable** (`sendMessage`), ObjectGrab
  zero-coded, DeGrab unencoded; unknown pick = face −1, UV/ST (−1,−1), zero vectors (`llviewerwindow.cpp:6416-6434`).
- **ObjectImage** (Low 96; `llviewerobject.cpp:5311-5328`): local id, media URL, packed TextureEntry. A Shift
  texture drop sets every face in one message (`dropTextureAllFaces`); live, all six cube faces read back. TE packing
  (`llprimitive.cpp:1049-1285`): per field a default value then 7-bit face-exception bitfields + zero terminator
  (last field unterminated). Order: UUID, colour (stored as 255 − value), scale S/T, offset S/T, rotation,
  bump/shiny/fullbright, media flags, glow, material UUID. Resend the observed media URL or it is cleared.
  The simulator stores any texture UUID it is given: local textures (`lllocalbitmaps.cpp:491-558`) put their
  client-only random id on faces with a normal TE update and swap it with another update when the file changes,
  so other viewers see a missing texture. Live Ahern: a random id and its replacement were both read back.
- **ObjectShape** (Low 98; `llviewerobject.cpp:5295-5308`): 23-byte volume block (`llvolumemessage.cpp:392-570`):
  path/profile curve, begin/end cut (end inverted: `(50000 − wire) × 0.01`), scale `(200 − wire) × 0.01`, shear,
  twist/twist-begin, radius offset, taper, revolutions `wire × 0.015 + 1`, skew, profile begin/end/hollow; 0.01
  quanta; signed twist/taper/skew. `constrainVolumeParams` may clamp. Full updates use template order (PathCurve
  then ProfileCurve); compressed volume data packs path params then profile params (`llvovolume.cpp:424,451`).
  Sculpt params type 0x30 (`llprimitive.h:105`).
- **ObjectClickAction** (Low 95; `llselectmgr.cpp:2968-2987`): local id + U8 action; Touch = None = 0
  (`indra_constants.h:369-379`). Buy is rejected unless for sale. Full updates read Material and ClickAction
  before Scale (`llviewerobject.cpp:1357-1359`); compressed: UUID, local id, PCode, State, CRC, Material,
  ClickAction (`llviewerobject.cpp:1719,1782-1795`) — State is not Material.
- **Link order** (measured with `llGetLinkKey`, live feature `link-order`): no message carries it. The prims of an object the simulator creates (rezzed, duplicated) have
  rising local ids in link order. Linking keeps the local ids, so they say nothing afterwards, and neither does the order of the updates. `ObjectLink` puts the new parts
  first, in the order of the message and each followed by its own parts, and the older parts after them. When the root is unlinked, the next part is the root and the
  others keep their order. `LinkOrder` remembers what this session links.
- **ObjectLink / ObjectDelink** (`llselectmgr.cpp:5185-5236`): reliable and **unencoded**; root first (repeated when
  split across packets). Confirm by parent ids in full updates. `ObjectDelink` separates only the parts it names: with the root alone, the others stay
  linked to each other, so a linkset is taken apart by naming all of them (`UnlinkLinksetAsync`; measured live with 6 and 24 parts).
- **ObjectPermissions** (`llselectmgr.cpp:4863-4887,5677-5689`): Override=false, rows of local id/Field/Set/Mask;
  Field is a bit selector 4/8/16 = group/everyone/next owner (`llpermissionsflags.h:76-81`). Next-owner edits need
  no modify permission; everyone-copy needs owner copy+transfer; next-owner copy and transfer cannot both be
  cleared (`llpanelpermissions.cpp:752-797`). Locking takes move and modify from the owner row (2), also with Override=false
  (`llpanelobject.cpp:1937-1947`); unlocking gives back what the base mask has. Any other owner or base row change is for gods.
- **Task inventory:** capability `RequestTaskInventory` `GET ?task_id=<uuid>` (optionally `inventory_serial`;
  `llviewerobject.cpp:3057-3171,3596-3638`) returns `contents`; optional `running`/`faulted`/`script.runtime`
  (`llviewerinventory.cpp:503-520`). Serial wraps at 16 bits.
- **New task script:** capability `CreateTaskInventoryItem` (LSL subtype 0, types 10, `enabled`, `vm=mono`;
  `llpanelcontents.cpp:289-369`); fallback reliable zero-coded `RezScript` with empty item/transaction ids
  (`llviewerobject.cpp:2824-2867`). Inventory checksum: `llinventory.cpp:494-518`, `llpermissions.cpp:127-135`,
  `lluuid.cpp:1089-1100` (little-endian words of canonical UUID bytes; excludes next-owner perms/name/desc).
- **Script state:** `GetScriptRunning` (Low 243, object/item only, no AgentData); the reply `ScriptRunningReply`
  arrives over the **event queue** (Running + optional Mono/Luau; `llpreviewscript.cpp:2743-2790`); the UDP reply
  is deprecated. `SetScriptRunning` (Low 245) / `ScriptReset` (Low 246) (`llpreviewscript.cpp:2504-2543`); reset has
  no reply.
- **UpdateScriptTask** (`llviewerassetupload.cpp:831-957`): LLSD metadata (task/item, running, target mono,
  experience) then raw source to the uploader. Compile errors may keep old bytecode running. Live:
  `RequestTaskInventory` keeps reporting the old asset id after a successful compile. Live 2026-12-19 (sandbox
  parcel with `PF_ALLOW_OTHER_SCRIPTS` clear): uploads compile, `SetScriptRunning` true reads back Running true and the
  `lsl2` target reads back Mono false, but the script never executes (no chat, no hover text). After a failed compile,
  `ScriptRunningReply` reported Running false.
- **Region flags:** RegionInfo4 U64 flags override legacy U32 (`llviewerregion.cpp:3045-3048`); skip-scripts = bit 13
  (`llregionflags.h:61`). Some sandboxes (Cordova, Goguen) compiled scripts that never visibly ran.
- **RemoveTaskInventory** (Low 287, reliable zero-coded; single local id + item UUID; `llviewerobject.cpp:3664-3682`).
  Needs a modifiable owned object, not item modify. Confirm by capability readback.

## Simulator features and capability expiry

- **SimulatorFeatures** (`llviewerregion.cpp:540-612,3746-3865`): fetched after the seed, up to 30 immediate retries
  on transport failure; a malformed 200 is not retried. Fields: `MeshUploadEnabled`, `BakesOnMeshEnabled`,
  `DynamicPathfindingEnabled`, `AvatarHoverHeightEnabled` (gates the hover POST), `GroupChatPostLinksEnabled`,
  `GameControlEnabled`, `RenderMaterialsCapability` (req/s, default 1), `MaxMaterialsPerTransaction` (50),
  `MaxTextureResolution` (1024), `PhysicsShapeTypes` (lowercase keys live; gates convex hull), `HostName`,
  `VoiceServerType`. Live mainland/sandbox: max texture 2048, materials 4/s, shapes `convex`/`none`/`prim`, voice
  `webrtc`, GLTF off, PBR terrain on.
- **Expired capabilities:** the viewer re-seeds only on a new seed (`setSeedCapability`, `llviewerregion.cpp:
  3371-3410`); features handle 404s locally. The library treats 404/410 as expiry: one serialized seed refresh,
  shared grant update, one retry, `CapabilitiesRefreshedEvent` / `CapabilityRefreshFailedEvent`. Not live-forceable.

## Groups

- **Template blocks:** `Single` (no count), `Variable` (one-byte row count), `Variable 1/2` fields (1/2-byte byte
  lengths). In `EjectGroupMemberRequest`/`GroupRoleChanges` the byte after Agent/Session/Group ids counts rows; the
  role-change operation is a separate little-endian U32 at the end of each row (codes in `roles_constants.h`).
- `llgroupmgr.cpp`: `InviteGroupRequest`, paged `GroupMemberData`, request-correlated role/title/role-member reads,
  properties, role/title/info writes, eject. Created roles come back with a **different id** than submitted — find
  the new row by refreshing the role list. Roster owner markers are advisory.
- **Invitations:** `IM_GROUP_INVITATION` with a 20-byte fee/role bucket; reply to the group UUID with the invitation
  transaction (`send_join_group_response`). Never accept a fee. `AgentDataUpdate` confirms `ActivateGroup`.
- **Group chat:** session id = group UUID; reliable dialog 15 opens it, then wait for the EQ start reply; text is
  dialog 17 (`llimview.cpp`).
- **Leave:** separate reply matched by agent + group. Membership removal arrives as EQ `AgentDropGroup`.
- **Ejection:** the ejected account gets no `AgentDropGroup`, only a direct IM "You have been ejected from '<group>' by <name>." (live,
  2026-12-24). Anyone can send that text, so the library drops the membership after `GroupMemberData` no longer lists the account.
  A former member gets no answer to `GroupTitlesRequest`.
- **Bans:** `GroupAPIv1` with `group_id` in the query (`getGroupBanRequestCoro`, `postGroupBanRequestCoro`). A POST is answered with
  201 and a body that is not LLSD. A ban does not eject: the viewer sends `EjectGroupMemberRequest` as well (`llpanelgrouproles.cpp`, `handleBanMember`).
- **Everyone role:** `GroupRoleDataReply` counts 0 members for it.
- **Notices:** send dialog 32 with `subject|message` and an empty bucket (text only). `GroupNoticesListRequest`
  pages have no total/final marker and may contain a null-id placeholder; a requested notice is dialog 37.
- **Received notices:**
  - Live UDP notices always carry the binary bucket header: has_inventory, asset_type, 16-byte group id, then a
    NUL-terminated item name. The IM session id is the attachment offer's transaction id, not the group.
  - Only offline capability rows use the aux form: `asset_id` is the group id and the bucket is the text
    `asset_type|wearable_type|item_name` (`llimprocessing.cpp:685-733`; `llviewermessage.cpp:2179-2195` passes no
    aux id). Reading the session id as the group broke every group lookup for live notices (fixed 2026-12-18).

- **Land of a group** is a PlacesQuery with the group id as query id and transaction (`llpanelgrouplandmoney.cpp:264,416-460`). The first row has no
  owner: it holds the land the members give and the land in use.
- GroupProfileReply counts roles without Everyone (`llgroupmgr.cpp:1127`). Its MemberTitle and member count can differ from the titles list
  and the roster; those two are right (`llgroupmgr.cpp:1082,2430`). A member can appear on two pages of the roster.

## Chat sessions and IM

- Whisper/say/shout = 0/1/2 on channel 0 (`llchat.h`). `ImprovedInstantMessage` packing: `llinstantmessage.cpp`
  `pack_instant_message_block`. Direct session id = XOR of the two avatar UUIDs (`computeSessionID`).
- **Conferences** (`llimview.cpp` `startConferenceCoro`, `chatterBoxInvitationCoro`): `ChatSessionRequest` start/
  accept POSTs; the start reply arrives separately on the EQ; HTTP 400 on start falls back to the deprecated IM
  conference start; accept 404 → session does not exist (`llimview.cpp:539-553`). Start sends `VoiceServerType`
  (default `webrtc`). EQ events: `ChatterBoxSessionStartReply` (`agent_info`, `session_info`),
  `ChatterBoxSessionEventReply` failures, `ChatterBoxSessionUpdate`, `ForceCloseChatterBoxSession`,
  `ChatterBoxSessionAgentListUpdates` (ENTER/LEAVE, `is_moderator`, `mutes.text`; queue rows until the start/accept
  reply seeds `agent_info`), `ChatterBoxInvitation` (immediate form uses `session_name`; the IM form carries offline
  flag, timestamp and a NUL-terminated session name in the bucket; suppressed under DND; not for group sessions).
  Only process events for known sessions. Moderation (`mute update`, `mute_info.text`, live in Bad Coders): 403 unless a
  moderator; everybody gets the new `mutes.text`, and the muted one's lines are dropped without an error. Voice-only invitations are not handled yet (`docs/voice-todo.md`).
- **Do Not Disturb** (`LLAgent::setDoNotDisturb`, `llagent.cpp:1623-1634`): the state on the wire is only the
  `ANIM_AGENT_DO_NOT_DISTURB` (`efcf670c-2d18-8128-973a-034ebc806b67`) AgentAnimation start/stop. The simulator echoes
  it into our own AvatarAnimation set (live, Dore), and other viewers derive the Busy tag line from it. The viewer
  sends the animation again after every AgentMovementComplete (`llviewermessage.cpp:3127-3136`). The rest is client-side:
  - an `IM_DO_NOT_DISTURB_AUTO_RESPONSE` (20) reply carrying the DoNotDisturbModeResponse text, once per direct IM
    session for online, non-system IMs (`llimprocessing.cpp:534-567`), and for every inventory offer (`:316-319`);
  - calling cards are declined automatically (`llviewermessage.cpp:2291-2296`);
  - every set clears the once-per-session marks (`llimview.cpp:4057-4071`).

## Inventory and appearance

- **Login options:** `inventory-root`, `inventory-skeleton`, `inventory-lib-root`, `inventory-skel-lib`
  (`lllogininstance.cpp`). Skeleton versions are metadata only. COF preferred type is 46 (`FT_CURRENT_OUTFIT`).
- **Names and descriptions are printable ASCII.** The grid drops other bytes without an error ("café" is kept as "caf"); the simulator puts `?` for each byte in the name of an object in the world (seen live,
  2026-12-26). The official viewer does not let them be typed (`validateASCIIPrintableNoPipe`, `llfolderview.cpp:224`, `llpanelpermissions.cpp:160`). `InventoryNames` turns accents, typographic quotes and
  dashes into plain characters and refuses the rest with a sentence; names nobody typed get a space instead (`Corrected`, `llinventory.cpp:363`).
- **Permission masks after a PATCH:** the grid keeps only the bits that can be set (`next_owner_mask` 7fff7fff came back as 00086000), so compare
  copy, modify, transfer and move only. New items carry 7fffffff.
- **AIS** (`llaisapi.cpp`): separate inventory/library grants; `category/<id>/children?depth=0`;
  `category/current/links` for the COF; responses hold `_embedded` categories/items/links maps (embedded link
  targets are not direct children). Read folder versions from AIS, never increment locally. Permission masks can be
  LLSD integers above `Int32.MaxValue` (decoded as `uint`). Partial `UpdateCategory`/`UpdateItem` PATCHes:
  `thumbnail: {asset_id}` (id as a string) or `thumbnail: undef` to clear (the grid refuses an empty map, live
  2026-12-18); `favorite: {toggled: true}` or `favorite: undef` (an empty map is refused too;
  `llfloaterchangeitemthumbnail.cpp:1078-1092`, `llinventoryfunctions.cpp:2506-2516`); the item route serves links too. `InventoryThumbnailUpload` binds the new
  asset to the uploaded item itself. Thumbnails are square, 64-256 px: files are stretched to
  `biasedDimToPowerOfTwo(longest side, 256)` (`llviewertexturelist.cpp:1493,1540-1546`), and existing textures over
  256 px are re-uploaded scaled (`llfloaterchangeitemthumbnail.cpp:720-777`). Reply deltas (`parseMeta`, `llaisapi.cpp:1115-1195`): `_categories_removed`, `_category_items_removed`,
  `_removed_items`, `_broken_links_removed`, `_created_items`, `_created_categories`, `_updated_category_versions`.
  Deleting an item for good also removes the links to it. A link to a notecard that was never saved (null asset) is refused with 400. Items without an
  asset id: every object and script, whatever the permissions.
- **Create folder:** `CreateInventory` with a transaction UUID and a `categories` array. Moves use UDP
  `MoveInventoryItem`/`MoveInventoryFolder`, not AIS patches. `PurgeDescendents` = DELETE
  `category/<trash>/children`. Library folder copy: method `COPY` to `LibraryAPIv3/category/<src>?tid=<uuid>`
  (`,depth=0` for one folder) with a `Destination` header (`llaisapi.cpp:255-299`, `llcorehttputil.cpp:1131-1143`).
- **CopyInventoryItem:** reliable with a callback id; the result arrives as EQ `BulkUpdateInventory` (LLSD
  `CallbackID` binary is network order) or UDP `UpdateCreateInventoryItem`.
- **Purge one trashed folder:** AIS `DELETE category/<id>` removes it with everything below
  (`AISAPI::RemoveCategory`, `llaisapi.cpp:182-215`; `remove_inventory_category`). Live 2026-12-18: the parent
  listing drops it and a later fetch of the id fails. A folder moved to Trash by UDP `MoveInventoryFolder` may need a
  short retry before AIS sees the new parent.
- **Protected folder types** (`llfoldertype.cpp:88-128`, first `FolderEntry` flag): every system type is protected.
  Only `FT_NONE` (-1), `FT_OUTFIT` (47) and the marketplace types (53-55) may be moved, deleted or dragged.
- **Delete** = move to Trash and restamp (`LLItemBridge::removeItem`). Removing an original never deletes its links
  automatically for every type.
- **Server-side appearance** (`llappearancemgr.cpp` `serverAppearanceUpdateCoro`): see own avatar, fetch COF, POST
  `cof_version` when region protocol bit 0 and the capability allow. On mismatch report it; do not adopt the
  server's `expected`. Handshake reply advertises `REGION_HANDSHAKE_SUPPORTS_SELF_APPEARANCE`.
- **AvatarAppearance** (Low 158): Sender(ID, IsTrial), TextureEntry (Variable 2), VisualParam rows (one byte each),
  AppearanceData (version U8, COF version S32, flags U32), AppearanceHover (vector), AttachmentBlock (ID, point).
  `processAvatarAppearance` (`llvoavatar.cpp:9910-9995`) drops version ≠ 1, ≤ 1 visual params, and (self) a COF
  version not strictly newer. Visual params are transmitted for groups 0 and 3 in ascending id order
  (`llvoavatar.cpp:9815-9857`; 253 rows live).
- **Outfit rules** (`llappearancemgr.cpp`): wearable types 0–3 body parts, 4–12 shirt/pants/shoes/socks/jacket/
  gloves/undershirt/underpants/skirt, 13 alpha, 14 tattoo, 15 physics, 16 universal (`llwearabletype.h:44-61`).
  Ordering descriptions `@<type × 100 + index>` (`:111,3637-3702`; invalid width/prefix sinks to the end);
  reorder only clothing, clamp index (`:4268-4305`). `MAX_CLOTHING_LAYERS = 60` (`llwearabledata.h:69`): the viewer
  truncates; the library throws instead (deliberate). COF slam: `PUT category/<id>/links?tid=` with link descriptors.
  Simulator messages `RezMultipleAttachmentsFromInv`, `DetachAttachmentIntoInv`, `ActivateGestures`,
  `DeactivateGestures` are separate from AIS. COF object links are worn attachments: rez them at login with point 0
  (`llappearancemgr.cpp:1569-1578`). A COF rewrite only rezzes objects that are not already attached and detaches
  objects whose links left (`LLAgentWearables::findAttachmentsAddRemoveInfo`, `llagentwearables.cpp:1299-1360`), so
  re-linking a worn object never re-rezzes it. The simulator does not link an object worn from inventory
  (`RezMultipleAttachmentsFromInv`) into the COF: the viewer adds the link once the attachment arrives
  (`llattachmentsmgr.cpp:231` linkRecentlyArrivedAttachments) and removes it on detach (`llappearancemgr.cpp:4502`
  unregisterAttachment). Live (Sandbox Island, 2026-12-23): no link appeared after the attach until the library made
  one. Without it the object is not worn at the next login and a COF edit cannot take it off. Live (Dore, 2026-12-19): removing 10 object links sent 10 `ObjectDetach`
  and the simulator killed every attachment; re-adding them one link at a time re-attached the 6 that were not worn and
  only re-linked the 4 that were.
- A `DetachAttachmentIntoInv` for an object that was asked for but has not arrived on the avatar is ignored by the region (live, 2026-12-25); the object arrives and stays.
  The library detaches it on arrival (`ClientSession.AttachmentsUnderWay.cs`).
- **Saved outfits and the base link:**
  - Save As (`makeNewOutfitLinks`) makes an `FT_OUTFIT` (47) folder under My Outfits (48), links the COF items
    into it and adds a COF folder link to it, the base outfit. Live (Dore, 2026-12-19): 17 COF items gave 17 saved
    links and COF went from 17 to 18 links.
  - Purging that folder leaves the COF folder link in place, broken: AIS does not remove links to a purged category.
    The viewer keeps it too, because `purgeBaseOutfitLink` only removes links whose category resolves to
    `FT_OUTFIT` (`llappearancemgr.cpp:2066-2083`). Relogin with the broken link wears the outfit normally.
  - The next Save As or Replace current outfit rewrites the folder link away.
  - "Take off folder items" (`takeOffOutfit`) removes only worn clothing, objects and gestures found in the folder
    tree; body parts stay. Live: the folder's one worn attachment detached (scene attachments 7 → 6, COF 17 → 16), and
    Add folder items re-attached it.
- **Worn attachment list:** the AvatarAppearance attachment rows (`SelfAppearance.Attachments`) can list fewer objects
  than are worn (3 rows against 16 attached prims live). The reliable list is the scene: objects parented to the agent's
  avatar local id with a non-zero attachment state, matched to items by their `AttachItemID` name-value.
- **Detach:** `ObjectDetach` with the attachment's local id when observed, else the inventory-id path. On detach,
  stop only animations attributed to the removed object/item/children.
- **Wearable composition:** `lltexlayer.cpp`, `lltexlayerparams.cpp`, `lltexglobalcolor.cpp`: layers in XML order;
  colour params interpolate the raw weight; global colours sum from transparent black; alpha masks against
  domain/weight; visibility masks multiply final alpha; `IMG_INVISIBLE` hides the set; skip `render_pass="bump"`.
  Alpha wearables use texture indices 21–25, tattoo 26–28, universal 33–39. `LLWearable::writeToAvatar`
  (`llwearable.cpp:725-747`) makes worn wearables authoritative for self parameters.
- **Avatar physics:** `llpolymesh.cpp:630-680` clones six morphs into `*_Driven`; `llphysicsmotion.cpp` drives params
  1200–1207, clamped to declared min/max.
- **Texture files by layers:** Second Life's JPEG 2000 files are ordered layer by layer (LRCP, 641 of 642 live files) in 1 to 8
  quality layers; the larger ones begin a new layer near 8, 32 and 128 KB. The appearance service honours `Range` for baked textures; skins have five components, the fifth is relief.
- **Bakes on Mesh:** `IMG_USE_BAKED_*` sentinels (`indra_constants.cpp:80-90`) resolve to the owner's bakes
  (`getBakedTextureForMagicId`); never download them.
- **Plain notecards:** create via `CreateInventoryItem` (subtype 0, `PERM_ALL = 0x7fffffff`; the AIS create branch is
  `USE_AIS_FOR_NC`, not production). Save via `UpdateNotecardAgentInventory` (`item_id`, two-step upload;
  `llpreviewnotecard.cpp:499-580`); legacy fallback `AssetUploadRequest` + `AssetUploadComplete`, item `hash_id` =
  upload transaction. Format (`llnotecard.cpp:232-274`): version 2, version-1 embedded-items section, exact UTF-8
  byte length, ≤ 65,536 bytes, no newline before the final brace. Saving must write embedded item blocks back.
  Download: inventory-authorized transfer, empty task id, asset type 7.
- **Embedded items in the text:** item n is the code point `0x100000 + n` (`FIRST_EMBEDDED_CHAR`/`LAST_EMBEDDED_CHAR`
  0x10FFFF, `lltexteditor.h:81-82`), n being the block's `ext char index` (`llnotecard.cpp:200-230`). A block may carry
  `shadow_id` (asset id XOR `MAGIC_ID` 3c115e51-…, `llinventory.cpp:759-764`; decoded) instead of `asset_id`; grid-stored
  notecards seen so far (including the 2019 "~Furry~ Sim Info" card) use plain `asset_id`. Saving keeps the stored
  item ids. Opening an item dispatches by asset type (`llviewertexteditor.cpp:1154-1192`): texture preview by asset id,
  sound played locally as UI then ConfirmItemCopy, landmark asset fetched by asset id (`gLandmarkList.getAsset`) for the
  place profile (copied first unless an owned landmark points there), calling card opens the profile in the
  description or the creator's, settings/notecard/script/clothing/object/bodypart/animation/gesture ask ConfirmItemCopy.

## Rendering facts recorded from protocol work

(Fuller renderer notes live in `docs/viewer.md` and `docs/parity-todo.md`.)

- Animation position keys replace the joint's rest position (`llkeyframemotion.cpp`). Blend weights:
  `cubic_step` ease in/out (`updateMotionsByType`); `blendJointStates` folds ≤ 6 states from highest priority,
  capping the weight sum at 1.
- Mesh skin (`LLMeshSkinInfo`): `alt_inverse_bind_matrix` encodes bind-pose joint translations; apply
  `pelvis_offset`; ≤ 110 joints, clamp joint indices (`llskinningutil.cpp`); normals use the inverse transpose. LOD
  fallback order `[[0,1,2,3],[1,0,2,3],[2,1,0,3],[3,2,1,0]]`.
- Attachment linksets: children do not inherit the root's scale; only rotation/translation compose. Only the root
  carries the attachment point.
- TE rotation packs `rot / 2π` into S16 with factor 0x8000 (`llprimitive.cpp`); texture matrix pivots on the centre
  (`LLVOVolume::animateTextures`).
- Prim faces (`LLVolumeFace::createSide/createCap`): `(BL,TR,TL)`/`(BL,BR,TR)` winding; slot order begin cap, sides,
  inner face, end cap, two cuts; cap UVs from profile points; cut UVs s = 0/1, v from path T.

## Region handoff and neighbours

- After a walking crossing the destination does not resend objects its child agent already received; the client
  must keep them (live Ahern/Dore 2026-12-19). The departing region, reopened as a child on a new circuit with the
  same circuit code, does not resend either (1 new row out of ~17,800). Keep the other in-range child circuits open
  across the promotion (`llworld.cpp:144-176`); a restarted circuit resends its whole region. The agent's own avatar entity arrives from the destination (new local
  id) about 140 ms before its worn attachments are moved there (`ObjectUpdate` for the same UUIDs with the new
  parent local id), and an attachment root can move before its child prims.

- `EnableSimulator` (Low 151: handle, network-order IP and port) / `DisableSimulator`; `ConfirmEnableSimulator`
  (Medium 8) echo. One circuit code covers every simulator. Use one unconnected UDP socket and demultiplex by
  source; decode unknown-source datagrams for Enable/Crossed/TeleportStart/Finish/Failed
  (`llworld.cpp:1116-1146`).
- `CrossedRegion` (`llviewermessage.cpp:3155-3210`) and `TeleportFinish` (`:2807-2900`) carry endpoint, handle and
  seed → `send_complete_agent_movement`; `setSeedCapability` (`llviewerregion.cpp:3371-3408`) drops the old poll and
  capabilities of the region being entered only when its seed changed; a repeated seed keeps them.
- The region being left stays an `LLViewerRegion` (child) when it is adjacent, so its poll keeps running
  (`llworld.cpp:144-176`, `lleventpoll.cpp:200-207`). The simulator sends no new `EstablishAgentCommunication` for
  it and revokes its root seed (POST → 404), but its `EventQueueGet` URL keeps serving the child. Keep the old
  grants and last ack, and poll it from the reopened neighbour link; that first child request ACKs the transition
  batch. **Never send `done: true`** (the viewer never does, its loop ends first, `lleventpoll.cpp:200-207`): the
  simulator ends the agent's queue for good, and an agent back within minutes gets a new queue that delivers nothing:
  no `ParcelProperties`, neighbours, `TeleportFinish` (every later teleport hangs).
  Live for adjacent (Ahern → Dore → Ahern) and far regions (Sandbox Island → Dore → Sandbox Island, fixed 2026-12-24).
  A far region being abandoned gets one last ordinary poll (`done: false`) with the ACK, dropped after 2 s; without
  any ACK the simulator redelivers the transition batch later (phantom second crossing). A region entered again on the same queue URL resumes from the child poll's ack.
  `ClientSession.RegionPromotion.cs`, `RememberNeighborSeeds`; live checks `parcel-after-teleport`, `parcel-after-far-teleport`.
- **A simulator the agent teleported out of keeps it as a child for about 50 s** (50.4 s measured), then sends
  `DisableSimulator` to the old circuit, if that still answers. If the handshake reply of that visit offered an object
  cache (flags 5), an agent back before the goodbye gets avatars and attachments but no `ObjectUpdateCached` or update
  for any other object, in the region and in its neighbours: nothing it answers to the second handshake (flags 5, 6 or
  7) and no `CloseCircuit` from its side changes that. The viewer never notices, because it keeps the old region with
  circuit and objects until `process_disable_simulator` (`llworld.cpp:1206-1216`). `ClientSession.DepartedRegions.cs`
  does the same out of sight: old circuits stay open (limit 100 s), changes are collected, and a return puts the
  objects and neighbour links back. Live: 13,499 objects of Ahern and three neighbours, back on arrival. Events:
  `DepartedRegionClosedEvent`; live checks `parcel-after-far-teleport`, `neighbours-after-far-teleport`.
- The same holds for a neighbour's circuit that the client closes and opens again (phone, text only and back): while the simulator
  counts the agent as present it acknowledges `UseCircuitCode` on the new circuit but repeats neither `RegionHandshake` nor, once
  it was offered the object cache, the objects (Ahern/Dore, 2026-12-30: 2 to 230 of 2,700-6,000 rows after 25 s; the same for an
  agent that teleports there). `RequestMultipleObjects` is answered, at about 100 objects a second and region.
  `ClientSession.ForgottenObjects.cs` keeps the handshake and the local ids of what the limit closed, and 4 s after the region
  answers takes the handshake for repeated and asks for the ids it was not told of. Live check `neighbours-reopened`.
- A teleport the simulator refuses while another is under way, or announces and never finishes, must not leave the
  session believing it is moving: the gate clears on refusal, on the caller's cancel and after 45 s
  (`ClientSession.RemoteTeleport.cs`, `ExpireAnnouncedTeleport`).
- **A region just left still announces its neighbours, the agent's own region included.** `LLWorld::addRegion` returns
  the region it has (`llworld.cpp:152-158`). A child circuit opened to it takes over the datagrams of the agent's
  circuit (one socket, routed by sender), which then starves: no pings answered, later teleports ignored,
  `HeartbeatTimeout` after 100 s. `OpenNeighborAsync` ignores the agent's own region.
- **A refused send** (no route while Wi-Fi is down) is a lost packet, not the end (`send_packet`, `llmessage/net.cpp:336`); reliable packets
  are repeated as usual. The simulator kept an agent it had not heard for 80 s (Dore, 2026-12-26); `CircuitHealth.Silence` tells how long.
- **After `TeleportCancel`** the simulator still sends the `TeleportStart`/`TeleportProgress` it had under way, then
  `TeleportFailed`. `TeleportProgress` messages are names (`sending_dest`, `resolving`, `sending_landmark`; texts in
  `teleport_strings.xml`); flags seen: 16 location, 8 landmark, `1 << 17` within the region.
- **A full region** refuses with an alert; `notifications.xml` has `FullRegionTryAgain`, `FullRegionCantEnter` and
  `NoEnterRegionMaybeFull`. Which one the grid sends today has not been seen (`RemoteTeleportException.IsRegionFull`).
- **A region just entered can grant too few capabilities.** The first seed answer after a handover from a neighbour can
  lack `InventoryAPIv3`, `LibraryAPIv3`, `InventoryThumbnailUpload` and `GroupAPIv1` (live, Dore → Ahern, 110 of 114;
  complete 1.3 s later). The viewer posts a repeated seed a second time and keeps the larger set
  (`llviewerregion.cpp:3371-3391,405-535`). `CompleteCapabilitiesAsync` asks again after 1, 2, 4… s (six times), only
  for services this grid granted before, and then runs the outfit check. Without it inventory edits failed for the
  whole stay.
- Promotion resets circuit-scoped state: packet sequence tracking (including per-avatar animation sequences), ping
  ids, scene/objects, script prompts, self-appearance gate.
- Keep announced endpoints per region; reopen adjacent ones on entry even without a repeated `EnableSimulator`; the
  region left becomes a child neighbour.
- Child circuits send `CoarseLocationUpdate` (whole-metre X/Y, Z in 4 m units) but no avatar ObjectUpdates for
  neighbour residents. AgentUpdate stays root-region only.
- `TeleportLocationRequest` and `TeleportCancel` are **unencoded**. Teleport rate limit ≈ 6/minute
  (wiki "Limits"). Cross-region walking and teleports (Ahern ↔ Dore) work live; early remote-teleport stalls were
  from missing child-region seeding.
- Debug: `LIBFOPSLOP_TRACE_PACKETS=1` prints received message ids to stderr.

### Region crossing: what waits for the new region

Between the handoff message and the destination's `AgentMovementComplete` the session is not ready
(`ClientSession._ready` false, `DiagnosticsClient.GetSessionState().Ready`), and the destination has no
capabilities until its seed answers and the circuit is ready. Three things used to break in that window; the
viewer has none of these gaps because its work is queued against the region object.

- **ViewerEffect look-at and point-at.** `LLHUDManager::sendEffects` sends an effect that needs sending to whichever
  region the agent has, with no readiness test. Here a row issued in the window is held (newest per effect, same
  effect id) and sent on region entry (`ViewerEffectsClient.SendHeldRows`, called from the session loop when the
  session becomes ready). `TryLookAt`, `ClearLookAtAsync`, `PointAtAsync` and `ClearPointAtAsync` no longer throw for
  the session's state: a viewer calls them every frame, and the synchronous "Sending a viewer effect requires a
  ready session" escaped the frame callback. One-shot rows (spiral, beam, reset skeleton) still fail in the window.
- **The destination's seed request is retried.** `requestBaseCapabilitiesCoro` asks again after every failure up to
  `MAX_CAP_REQUEST_ATTEMPTS` 30 (`llviewerregion.cpp:99,297-371`). One attempt left a region without capabilities
  for good after a transient failure: no event queue, so no `EnableSimulator` and no neighbour links, no way to
  cross back, and every capability call failing. Live (Ahern → Dore 2026-12-22) the request ended with "the
  response ended prematurely" and the avatar stood at Dore x=257 with 0 neighbour links.
  `ClientSession.DiscoverPromotedCapabilitiesAsync`: 30 attempts, pause 0.5 s doubling to 8 s, each failure a
  `CapabilityRefreshFailedEvent`, `RegionTransitionFailedEvent` only when the last one fails, abandoned when the
  agent moves on to another region.
- **RenderMaterials belongs to the object's region.** A region knows only the materials of its own objects (`mGetQueue` is keyed by
  region, `llmaterialmgr.cpp:608-690`) and leaves unknown ids out of its answer; in Ahern the agent's region did not know 569 of 588.
  A PUT names the face's object by local id, which in another region is another object. The region takes about 4 requests a second
  (`RenderMaterialsCapability`; 503 beyond that), so ask for everything once (GET) and for the rest in groups of
  `MaxMaterialsPerTransaction` (50): `GetAllLegacyMaterialsForRegionAsync`, `GetLegacyMaterialsForRegionAsync`.
- **RenderMaterials requests wait for capabilities.** `LLMaterialMgr::processGetQueue` skips a region until
  `capabilitiesReceived` (`llmaterialmgr.cpp:631`). `GetLegacyMaterialsAsync` threw "No active region capabilities"
  instead; the new simulator sends objects in the window, so about 300 material requests per crossing failed and the
  viewer remembered each material as absent for the session (no normal/specular map, no alpha mode). It now waits
  (as ViewerAsset downloads do, `WaitForRegionCapabilitiesAsync`, 5 min), and the viewer forgets a failed request
  after 10 s (`WorldMaterialAssetService`).
- Still thrown and caught in the window, a few dozen per crossing: parcel requests (`RequestParcelAsync`, also
  with a position just outside the region at the border), neighbour environment and avatar render info.

## Scene observation and caching

- **Avatars are not among the observed objects.** `Objects.GetObserved`/`FindObserved` never return one, the own neither, so a test for
  pcode 47 there is always false. Use `client.Avatar.GetObserved`, `FindObserved`, `FindSeat` (the root of what they sit on) and
  `FindLocation`; inside the library `ClientSession.FindAvatar`, `FindAvatarByLocalId`, `GetAvatarPosition`.

- Full updates carry identity; terse updates use local ids (ignore unknown ids and older sequences). `KillObject`
  removes local ids from the scene; it does not prove permanent deletion.
- **KillObject at sign-in** also names objects the session does not know yet: ~520 cached ones in Ahern, which the same
  simulator then names in `ObjectUpdateCached`. A kill of an unknown object must leave its cache row alone
  (llviewermessage.cpp:3682 skips it before `killCacheEntry`); a kill of a live root takes its children's rows too
  (llviewerregion.cpp:1155). Worn objects are hardly ever offered from the cache (8 of 11,150).
- **ObjectUpdateCached** (High 14: region handle, time dilation, rows of ID/CRC/UpdateFlags) → on a cache miss send
  reliable `RequestMultipleObjects` (Low 264, cache-miss type + local id) (`processCachedObjectUpdate`). With
  rows stored for the region's CacheID the handshake reply offers the cache (flags 5, otherwise 6) and rows with a
  matching CRC are restored from `ObjectDiskCache`. Batches of 255 ids.
- **Own animations that do not loop** stay signalled to everyone until the viewer sends a stop for them; the region does not end them
  (`LLAgent::requestStopMotion`, `llagent.cpp:2675`), whoever started them. The time is duration minus ease-out from the asset's header
  (`llmotioncontroller.cpp:961-979`); face expressions have no asset and take 1.4 s (`llemote.h:38-40`). `ClientSession.AnimationEnds.cs` sends one
  stop for each start and publishes `OwnAnimationEndedEvent`; the jump code ends its own. The built-in `dance1` does not loop either.
- **InterestList** capability: `POST {"mode":"default"|"360"}` and `DELETE` to reset; it changes capture mode, it does
  not stream objects. The mode belongs to one region's capability. Mode `360` brought no further objects in Ahern or London City.
- **Names of many objects:** `ObjectSelect` followed by `ObjectDeselect` answers with `ObjectProperties` for each (name, owner, creator, price).
  Blocks of up to 254 ids per region work: 5,038 objects in London City took about 50 s in blocks of 250. Not for objects that are already
  selected, nor physical ones the user may move, because selecting stops them.
- **UploadBakedTexture** is in the seed list (`llviewerregion.cpp:3352-3362`) but no current viewer code calls it;
  baking is server-side via the COF version exchange. Not implemented on purpose.

## Attach, drop and detach

- `ObjectAttach` (Low 112: point in AgentData OR'ed with `ATTACHMENT_ADD` 0x80 unless replacing; rows of root local id
  + packed quaternion), `ObjectDetach` (Low 113), `ObjectDrop` (Low 114) (`llselectmgr.cpp:5108-5182`). Points from
  `avatar_lad.xml`: Chest 1 … Right Pec 30, HUD 31–38, Neck 39, Avatar Center 40. Detach has no reply naming the new
  inventory item.

## Offline messages

- `ReadOfflineMsgs` capability only when the region also grants `AcceptFriendship` and `AcceptGroupInvite`; otherwise
  legacy `RetrieveInstantMessages` (Low 255) (`llimprocessing.cpp:1540-1710`). Body: an array whose first element is
  the message array, or a map with `messages`; fields `from_agent_id`, `to_agent_id`, `from_agent_name`, `message`,
  `dialog`, `timestamp`, `offline`, `from_group` (int or "Y"/"N"), `transaction-id`, `asset_id`, `region_id`,
  `position` or `local_x/y/z`, `parent_estate_id`, `binary_bucket`, `metadata`. Never auto-accept friendships/offers.
- Live rows (2026-12-24): `from_group` is false for **every** kind, also notices and invitations. `asset_id` holds the group of a notice or an
  invitation (`llimprocessing.cpp:870`), the object of an object's message, and the offer id where the transaction id is empty (`:943`). Invitations and
  friendship offers have an empty transaction id; both are answered by capability with the group or the sender (`llviewermessage.cpp:208-307,584-670`).
- The rows can arrive before the viewer has finished signing in.

## Parcels

Write paths are offline-tested only: the smoke accounts own no parcel and must not touch shared land, L$ or estate
settings.

- **Reads:** `ParcelPropertiesRequest` (Medium 11) with sequence `SELECTED_PARCEL_SEQ_ID` −10000 (`llparcel.h:91`),
  by-id request for collisions, `HOVERED_PARCEL_SEQ_ID` −50000 (`llviewerparcelmgr.cpp:470-566,1489-1510`).
  `ParcelProperties` (High 23) is `UDPDeprecated`: live it arrives over the **event queue**. Collision sequence −30000
  marks banned; −20000/−40000 clear it. Absent `RegionAllowAccessBlock`/`ParcelEnvironmentBlock` default overrides to
  true (`:1585-1586`). Dwell request/reply Low 218/219.
- **EQ U32 fields are binary:** `LLSDMessageReader::getU32` reads every U32 as 4-byte big-endian binary
  (`ll_U32_from_sd`, `llsdmessagereader.cpp:169`, `llsdutil.cpp:62-72`); U64 likewise (8 bytes). Live
  `ParcelProperties.ParcelFlags` arrives this way (Ahern welcome area: allow-fly and sound-local set); reading only
  integers made every parcel's flags 0. `TeleportFinish.TeleportFlags`/`LocationID` and `AuctionID` share the
  decoder. Fixed 2026-12-18 in `SimMessages.LlsdEvents.UInt`.
- **Powers** (`roles_constants.h`): GP_LAND_ADMIN (freeze/eject), GP_LAND_MANAGE_BANNED, GP_LAND_MANAGE_ALLOWED,
  GP_LAND_MANAGE_PASSES, GP_LAND_OPTIONS, GP_LAND_RETURN_GROUP_OWNED/_GROUP_SET/_NON_GROUP, GP_LAND_RELEASE,
  GP_LAND_DEED, GP_LAND_DIVIDE_JOIN, GP_LAND_SET_SALE_INFO, GP_LAND_CHANGE_IDENTITY, GP_LAND_CHANGE_MEDIA,
  GP_LAND_SET_LANDING_POINT, GP_LAND_FIND_PLACES, GP_LAND_ALLOW_EDIT_LAND. `isParcelModifiableByAgent`
  (`llviewerparcelmgr.cpp:2670-2689`) rejects an agent-owned parcel whose status is not OS_LEASED.
- **Freeze/Eject** (Low 167/168, unencoded; Data(target, flags 0/1)) to the target's region
  (`llviewermenu.cpp:3889-4109`).
- **ParcelAccessListUpdate** (Low 217, zero-coded; `llviewerparcelmgr.cpp:2153-2246`): one transaction per call,
  sequence from 1, `Sections = ceil(n/48)`, ≤ 48 rows per packet; an empty list sends one null row with Sections 0.
  Access/ban lists ≤ 300 and exclude the owner; experience lists ≤ 24. Access edits also need the region access
  override.
- **ParcelReturnObjects** (Low 199; dummy null TaskID row; owner list or null placeholder), **ParcelSelectObjects**
  (Low 202), **ParcelSetOtherCleanTime** (Low 200; only when changed) (`llfloaterland.cpp:173-214,1365-1421`).
- **ParcelRelease** (Low 212), **ParcelDeedToGroup** (Low 207; needs PF_ALLOW_DEED_TO_GROUP + GP_LAND_DEED),
  **ParcelDivide/Join** (Low 211/210; rectangle; Join needs > 16 m² and a multiple selection; Divide on mainland needs
  REGION_FLAGS_ALLOW_PARCEL_CHANGES 1<<26), **ParcelClaim/Buy** (Low 209/213; Final=true; group buy needs
  GP_LAND_DEED), **ParcelBuyPass** (Low 206), **ParcelReclaim** (Low 208; region owner only).
- **ModifyLand** (Low 124, zero-coded, **unreliable**; action, deprecated brush index, seconds, height; ParcelData
  LocalID −1 for point/partial; extended block with exact brush size) and **UndoLand** (Low 77) (`lltoolbrush.cpp:
  114-694`).
- **ParcelPropertiesUpdate:** capability POST when granted (`flags` = 1, `parcel_flags` as 4-byte big-endian binary,
  fields per `LLParcel::packMessage(LLSD)`, `llparcel.cpp:510-546`), else Low 198. Each changed field group needs its
  panel power (identity, options, media, landing, find places, sale info, access).

- **ParcelSelectObjects** is answered with **ForceObjectSelect** (Low 205: ResetList, then local ids of the sending region); the viewer outlines those
  objects without selecting them (`llselectmgr.cpp:6230-6264`). Not seen live, it needs return rights.
- `OtherCleanTime` is in minutes, 0 for never (`llfloaterland.cpp:1850-1861`); live 180 on a sandbox that "cleans every 3 hours".
- ParcelObjectOwnersReply has zero rows for somebody without return rights. Later pages carry no parcel and add to the first.

## Estate

- **EstateOwnerMessage** (Low 260, zero-coded; AgentData with null transaction, MethodData(method, invoice), one
  ParamList row per string, one empty row for none; `llfloaterregioninfo.cpp:382-416,855-886`). Replies matched by
  invoice. `getinfo` → `estateupdateinfo` (name, owner, estate id, flags, sun hour, parent, covenant id/timestamp,
  send-to-agent-only, abuse e-mail). Capabilities preferred when granted: `EstateChangeInfo`, `DispatchRegionInfo`
  (incl. block_fly_over, block_parcel_search), `EstateAccess`, `RegionSchedule`, `SimConsoleAsync`. Needs estate
  manager or region owner; untestable with the smoke accounts.
- **ParcelInfoRequest/Reply** (unencoded reliable; `llremoteparcelrequest.cpp:85-181`): parcel id, owner, name, desc,
  actual/billable area, flags, global position, sim, snapshot, dwell, sale price, auction. Get the parcel id from
  `RemoteParcelRequest` when only a position is known. Works live.

## Mute list and xfer

- **Xfer** (`llxfer_mem.cpp:161-172`, `llxfer.cpp:206-262`, `llxfermanager.cpp:526-620`): `RequestXfer` with ID (first
  8 bytes of a fresh UUID), filename, ELLPath, delete flag, big packets, null VFileID, VFileType −1. Packet 0 starts
  with the S32 size; the last packet has bit 0x80000000; confirm each 28-bit packet number; out-of-order packets are
  declined, a resent previous packet re-confirmed; cancel = `AbortXfer(-1)`.
- **Mute list:** `MuteListRequest` with the CRC of the cached file (`llmutelist.cpp:837-880`); `MuteListUpdate` names
  a file to fetch by xfer, `UseCachedMuteList` means the cache is current (zero CRC forces the file). File lines:
  `type uuid name|flags` (`:676-724`). Writes: `UpdateMuteListEntry` / `RemoveMuteListEntry` (`:474-530`). Types
  BY_NAME, AGENT, OBJECT, GROUP, EXTERNAL; flag bits are inverted (set = do *not* mute that channel)
  (`llmutelist.h:40-64`). `MuteName` is sent with `addString` (`llmutelist.cpp:480`, `:585`), so the Variable 1 field
  counts and carries the NUL. The simulator drops the field's last byte. A bare name is stored one character short
  (live: "LibFopSLop BN1 probe" came back from the server file as "LibFopSLop BN1 prob").
- **Questions before the list (live, 2026-12-30):** a worn object's `ScriptDialog` arrives right after the region handshake, a
  second or more before the answer to `MuteListRequest`. The official viewer asks `isMuted` at once
  (`llviewermessage.cpp:6559`), so a blocked attachment's dialog shows at every sign-in. Deliberate divergence:
  `ClientSession.HoldsQuestion` keeps `ScriptDialog` and `ScriptQuestion` until the list is known (file, cache or empty), 10 s at
  most and 32 questions, then runs them through the usual checks (`SessionServices.HoldQuestionsUntilMutesAreKnown`, on for the
  real client). The cache is read before the list counts as known, so nothing sees it "known" and empty. Held questions are
  let go before any later one is taken: the prompt stores drop a lower packet sequence for the same object as a repeat. A
  request that could not be sent ends the hold too (no answer and no 30 s fallback would follow); that path has no test.
- `LLMuteList::add(mute, flags)` takes the channels *to mute*: it keeps an existing entry's bits and clears those, and
  flags 0 mutes everything (`llmutelist.cpp:394-421`). Voice mute is `add(agent, flagVoiceChat)`, stored as `0xD`
  (`llavataractions.cpp:1188-1211`). `isMuted(id, flag)` is false only when that bit is set, so `isMuted(id)` (flags 0)
  is true for any entry: a voice-only mute also hides the avatar (`isInMuteList`, `llvoavatar.cpp:4113-4130`).
- Automatic unmute (`llmutelist.cpp:596-646`): an instant message to, a payment to or an inventory offer to a muted
  resident removes the entry (`llfloaterpay.cpp:575-599`, `llgiveinventory.cpp:423,585`). Paying an object unmutes its
  owner, found with `RequestObjectPropertiesFamily` and the Pay flag (`llselectmgr.cpp:6183`).
- A worn object gets a new id at every sign-in (seen live 2026-12-29), so an OBJECT entry for it blocks nothing the next time.
  LibFopSLop adds a BY_NAME entry when the dialog or permission question of a worn object is muted and checks both by object name as well.
- By-name (legacy) mutes are type 0 with a null id; the cache/server line is `0 <null> Name|` with no flags field.
  Upstream refuses an empty name, a duplicate name (`MuteByNameFailed`, "You already have blocked this name.") and
  any add once the list holds `MuteListLimit` (1000) entries (`llmutelist.cpp:340-397`).

## Region diagnostics

- `RequestRegionInfo` (Low 141, AgentData only; anyone may ask) → `RegionInfo` (Low 142): core fields, then optional
  `RegionInfo2` (product), `RegionInfo3` (extended flags), `RegionInfo5` (chat ranges: whisper 10, say 20, shout
  100 live) and `CombatSettings` (`llfloatercombatsettings.cpp`; live on mainland: flags 5, on death 0, throttle and limit 0,
  regeneration 0.17) — probe each trailing block; the chat block is not last, and an empty one is a zero count. `SimStats` (Low 140;
  `process_sim_stats`, `llviewermessage.cpp:3940-3995`) and `SimulatorViewerTimeMessage` (Low 150: clock, sun).
- The simulator version is `AgentMovementComplete` `SimData.ChannelVersion` (Variable 2 at body offset 68, after
  AgentData and Data). The official viewer keeps it as `gLastVersionChannel` (`llviewermessage.cpp:2993`) and shows it
  as Region details > Version, e.g. "Second Life RC Ferrari 2026-11-24.45447161591" (Ahern, live).
  `RegionsClient.ChannelVersion` exposes it.
- The handshake's eight terrain ids are TerrainBase0-3, then TerrainDetail0-3. Region details and the renderer use
  the detail ids. The eight heights are four corner starts, then four ranges (corner 0 SW, 1 NW, 2 SE, 3 NE).
- A null `EstateCovenantReply` estate owner means mainland. With no covenant, the text is `RegionNoCovenant`, or
  `RegionNoCovenantOtherOwner` when an owner is set (`llviewermessage.cpp:6886-6894`).

## Object messages (more)

- **ObjectAnimation** (High 30): sender + rows of animation UUID/sequence; replaces the object's set
  (`llviewermessage.cpp:4113-4165`). Applies to animesh control avatars.
- **Sounds** (`message_template.msg:7368-7416`; `llviewermessage.cpp:3759-3860`): `SoundTrigger` (High 29: region
  handle, position, gain), `AttachedSound` (Medium 13; null sound stops), `AttachedSoundGainChange` (Medium 14, no
  mute check), `PreloadSound` (Medium 15, rows of sound/object/owner). Postpone an AttachedSound for an unknown object
  (15 s). Trigger audibility = `canHearSound` (`llviewerparcelmgr.cpp:800-868`): inside the agent's parcel → heard;
  otherwise PF_SOUND_LOCAL (bit 15) or overlay PARCEL_SOUND_LOCAL (0x20) silences; out-of-grid cells count as
  sound-local. UI click asset `4c8c3c77-de8d-bde2-b9b8-32635e0fd4a6` is a free test sound.
  A `SoundTrigger` sent by an avatar reached nobody on a parcel that allows avatar sounds to its group only (Sandbox Island); in Ahern it does. Typing sounds come from the animation and are heard.
- **CoarseLocationUpdate** (Medium 6, also over EQ `/message/CoarseLocationUpdate`): rows of X/Y/Z bytes (Z × 4 m),
  `Index` with signed You/Prey (−1 absent), optional AgentData UUIDs. Replace the whole list each time. Global
  position = handle origin (metres) + row offsets.
- **ObjectPropertiesFamily** (request Medium 5 / reply Medium 10, two-byte ids `0xFF05`/`0xFF0A` — the low-frequency
  form is silently ignored by the simulator; `llselectmgr.cpp:5904-5920`): RequestFlags 0 + object UUID; reply is a
  single block (no count).
- **ObjectOwner** (Low 100: HeaderData override, owner, group), **ObjectGroup** (Low 101), **ObjectIncludeInSearch**
  (Low 424) (`llselectmgr.cpp:2922-2935,4773-4810`; `llpanelpermissions.cpp:1042-1355`). Claim: owner = self, group =
  active group; release: null/null; deed: null owner + group (needs GP_OBJECT_DEED).
  A group-owned object is reported with a **null owner** and its group (`LLPermissions::fixOwnership`, `llpermissions.cpp:190`), never with the
  group as owner. Deeding clears the group share.
  Search flag is `FLAGS_INCLUDE_IN_SEARCH` bit 15 in update flags. `ObjectCategory` has no current viewer caller and
  a live probe changed nothing — not sent.
- **ObjectDuplicate** / **ObjectDuplicateOnRay** (`llselectmgr.cpp:4511-4690`, `lltoolplacer.cpp:470-495`): group,
  offset, `FLAGS_CREATE_SELECTED` (1<<1); ray variant adds start/end, bypass, end-is-intersection, copy centers/
  rotates, target id. Needs copy permission; not attachments. The ray ends at the clicked point on the ground (bypass) and behind the
  surface of an object. "Rotates" gives the copy the rotation of the target object, whichever face the ray hits.
- **ObjectExtraParams** (`llviewerobject.cpp:6851-6891`): local id, type, in-use, U32 size, `Variable 1` data. Sizes
  (`llprimitive.cpp:1688-2190`): light 16 (Color4U + radius/cutoff/falloff), flexible 16 (four quantized bytes +
  force vector; tension/drag/gravity/wind as tenths with LOD bits in the top bits), sculpt 17 (UUID + type; types 1–6,
  flags invert 64/mirror 128), projector 28 (UUID + vector). In full updates each entry has a four-byte length
  (`lldatapacker.cpp:292-330`); an absent parameter = not in use. Render material ids use a separate path.

## Uploads

- **Material items**: textures are uploaded first, then `CreateInventoryItem` (type 57, inventory type 26), then `UpdateMaterialAgentInventory`, which is free. The
  asset is a glTF document with the texture ids as image `uri`s. Only overrides carry `extras` and values nudged off their defaults (`EncodeAsset` has neither);
  the grid accepts both.
- **Animations** are `asset_type` `animatn` and `inventory_type` `animation` (llassettype.cpp:90, llinventorytype.cpp:84). Any other name is answered with
  `Invalid asset type`. A refusal at stage 1 has no `uploader` but `message`, or `error.message` with `state` `error`.
- **`.bvh` to `.anim`** (llbvhloader.cpp): the viewer converts, the grid only knows `.anim`. Frame 0 is the reference pose and is not played, the last frame only
  ends the one before; the root must be the pelvis; its position is relative to frame 0 and in inches; at most 60 s. Keys on a straight line are left out.
- **Pelvis positions** in an animation are relative to standing: the pelvis rests at 0, not at the 1.067 m of `avatar_skeleton.xml` (`llavatarappearance.cpp:878`). That number is only the default that
  a mesh's joint position is compared with (`:641`, `lljoint.cpp:395`).
- **NewFileAgentInventory** (`llviewerassetupload.cpp:146-1010`): stage 1 POST `folder_id`, `asset_type`,
  `inventory_type`, `name`, `description`, masks, `expected_upload_cost`; defaults strip non-printable bytes (only
  0x20–0x7F survive, `-fsigned-char`) and use `(No Name)`/`(No Description)`. Stage 2 posts the encoded file to the
  one-time `uploader`; require `state == "complete"`, `new_asset`, `new_inventory_item`, `upload_price`. Up to three
  attempts with a fresh uploader. Snapshots: texture/snapshot, folder type 15, `PERM_ALL`. Default creation perms
  `PERM_MOVE | PERM_TRANSFER` (0x82000). AIS replies may omit textual type names.
- **Fees:** login `account_level_benefits` (`llagentbenefits.cpp`): texture/sound/animation 10 L$, large texture
  (> 1024×1024) 50 L$, attachment limit 38. Compute from the J2K SIZ dimensions; refuse when the balance is short.
  Paid uploads run only on request.
- **Mesh models** (`llmeshrepository.cpp` `wholeModelToLLSD`/`packModelIntance`, `llmodel.cpp` `writeModel`): the same
  capability with `asset_type` mesh, `inventory_type` object and `asset_resources` (`mesh_list`, `instance_list`,
  `texture_list`, `metric`). Stage 1 is a free quote and sends texture sizes (`texture_info`) with empty texture
  bytes; the answer has `upload_price` and `data` (weights, price breakdown). Stage 2 posts only the resources, with
  the textures, to `uploader`, and charges. Code: `ClientSession.ModelUploads.cs`, `Models/MeshAssetWriter.cs`.
  The upload is sent once: after a lost answer nobody knows whether it was charged.
- **Mesh asset**: LLSD header with `high_lod`/`medium_lod`/`low_lod`/`lowest_lod`, `physics_convex`, `physics_mesh`
  offsets, then zlib blocks; positions, UVs and hull points are 16 bit within a stated domain. The simulator unpacks
  it for the quote, so a quote checks the writer. Live: the base hull counts for the physics weight even when a
  better shape is given; 128 points weigh 7.84 for two prims, 32 points 1.60, which is why hulls stop at 32.
- **Rigged meshes**: a `skin` block (first in the file) with `joint_names`, `inverse_bind_matrix`, `bind_shape_matrix` (undoes
  the unit cube) and, with joint positions, `alt_inverse_bind_matrix` (translation = the joint seen from its parent in the
  avatar's skeleton), `pelvis_offset`, `lock_scale_if_joint_position`; every level's face carries `Weights`: joint byte and
  16-bit share, up to four, ended by 0xFF when fewer (`llmodel.cpp:1030-1086`, `:1721-1788`). Matrices are for row vectors
  and avatar space (x ahead, y left, z up, metres). `ModelRig` turns file skeletons into that:
  - The avatar's bones are untwisted at rest, so a joint's inverse bind is the inverse of its place, times what the file's
    rest pose does to the bound shape (`llgltfloader.cpp:1676`). Collision volumes keep their own turn and size.
  - A COLLADA file in metres, z up, with untwisted bones is made for Second Life; its matrices are taken as they are
    (`lldaeloader.cpp:1247`), so a deliberate pose in them survives. The official loader takes twisted ones as they are too.
  - Differences from the official viewer: the side the model looks to is found from left and right joints, all four ways, in
    both formats (official: a shoulder test for one case of glTF, `llgltfloader.cpp:1747`); weights of unknown bones go to
    the nearest known bone above instead of being dropped (glTF) or stopping the skin (COLLADA).
- **MeshUploadFlag** answers `mesh_upload_status`; an empty status or `valid` allows uploads
  (`llfloatermodelpreview.cpp:2061`). `invalid` still gets quotes. Both smoke accounts are `invalid` (2026-12-24).
- **Formats:** callers supply JPEG2000, Ogg Vorbis and viewer animation bytes.
- **Sounds:** the official viewer makes them from `.wav` files of 8 or 16 bits, 1 or 2 channels, 44.1 kHz, at most 30 s
  (`check_for_invalid_wav_formats`, `llaudio/llvorbisencode.cpp:37`), always mono, libvorbis quality 0.05 (`:169`). `VorbisEncoder`
  does the same from the Vorbis I specification: blocks of 256 and 2048, floor 1, residue 1, codebooks made for each sound. The
  region's uploader took its output, and another account played it (2026-12-24).

## PBR material overrides

- **Write:** `ModifyMaterialParams` capability, LLSD **array** of `{object_id, side (≥ −1), gltf_json | asset_id}`;
  empty `gltf_json` clears; `{success:false}` = rejected (`llgltfmateriallist.cpp` `modifyMaterialCoro`). Only faces
  that already have a render material take overrides.
- **Observe:** `GenericStreamingMessage` method `0x4175` (`llviewergenericmessage.cpp:94-112`), data = LLSD notation
  (Variable 2 including the terminating NUL); `te`/`od` per face; omitted faces lose overrides. Field names `tex`,
  `bc`, `ec`, `mf`, `rf` (`llgltfmaterial.cpp:775-830`). Alpha mode enum OPAQUE 0, **BLEND 1, MASK 2**
  (`llgltfmaterial.h:82-87`) — different from `WorldAlphaMode`.
- The region writes booleans of this notation as `1`/`0` (live: `'ds':0`). The official reader takes `1 0 t f T F true false TRUE FALSE`, sized strings
  `s(4)"abcd"`, `l"uri"` and `\xHH` escapes as well (`llsdserialize.cpp:640,711-764`). One unread value loses the whole message, that is, every
  override of the object.
- `id` in the message is the local id as a signed number: ids above 2^31 are negative (`llgltfmateriallist.cpp:153`).
- Live (2026-12-25, own box in Sandbox Island): assign, blank, remove, colour, metallic, roughness, alpha mode and cutoff, emissive, double-sided and clear
  were all sent back by the region.

## Legacy avatar properties

- `AvatarPropertiesRequest` is still served live (`llavatarpropertiesprocessor.cpp:120-162`): reply about text is
  Variable 2, then FL text, BornOn, ProfileURL, CharterMember (single byte index or string), Flags. The same request
  triggers `AvatarGroupsReply` (powers, accept notices, title, id, name, insignia + listed-in-profile flag): the UDP
  source of another resident's group list.

## Inventory notifications

- `InventoryClient.GetSkeleton` is a live list (`LiveInventoryFolders`), as LLInventoryModel's category map is: it starts as the login skeleton and follows folder
  reads, AIS deltas (`_updated_category_versions`, removals), `BulkUpdateInventory`, removal notices, thumbnail uploads and this client's own moves. An item notice
  gives no folder version, so the version becomes null (unknown) until the folder is read again. `InventoryFolderListChangedEvent` fires once per change
  until the list is read again. A read that still names the old parent within 10 s of a move is taken for an earlier answer.
- An `InventoryThumbnailUpload` for a category is followed by no folder notice; take the picture from the reply.
- Saved outfits (type 47) can be renamed like ordinary folders (`FT_OUTFIT` is not protected, llfoldertype.cpp:111).

- Still registered (`llinventorymodel.cpp:4112-4141`): `UpdateCreateInventoryItem`, `RemoveInventoryItem`,
  `RemoveInventoryFolder`, `RemoveInventoryObjects`, `SaveAssetIntoInventory`, `BulkUpdateInventory`,
  `MoveInventoryItem`; `process_derez_container` (`llstartup.cpp:3039`). Current senders without capability checks:
  `ChangeInventoryItemFlags` when a tracked landmark is first visited (`lltracker.cpp:814-840`) and
  `MoveInventoryFolder` (`llviewerinventory.cpp:645-660`).
- Task inventory: the viewer uses the `RequestTaskInventory` capability and ignores the UDP `ReplyTaskInventory` body
  when the capability exists (`llviewerobject.cpp:3059-3090,3358`); the legacy xfer stream path is not implemented.
  Live: `UpdateCreateInventoryItem` still arrives for UDP-era creates; AIS edits produce no UDP notification.

## Capability reads (assorted)

- **AvatarRenderInfo** (`llavatarrenderinfoaccountant.cpp:77-316`): GET answers `agents` {uuid-string: {`weight`}}
  (complexity other viewers reported) plus `reportinglimit` (viewers reporting on *you*, including yourself) and
  `overlimit` (how many of them render you over their limit); the notifier subtracts self from `reportinglimit` only
  when it exceeds `overlimit` (`llavatarrendernotifier.cpp:173`). POST sends `agents` {uuid: {`weight` S32, `tooComplex`
  bool}} for mostly rezzed avatars of that region only; failures come back as an `error` {`identifier`, `message`} map.
  Every region is queried with its own grants (GET 15 s, POST 60 s + 2 s per avatar). Live: one POST marking a peer
  too complex shows up in the peer's own GET (1/1) within about 2 s, and the reporter's next GET returns the posted
  weight.
- **AbuseCategories** (`?lc=`; `categories` with `category`, `description_localized`), **ProductInfoRequest** (array
  of `sku`/`name`/`description`), **ServerReleaseNotes** (do not follow the redirect; read `Location`; live 301),
  **UserInfo** (POST `dir_visibility` — not `directory_visibility`; check `success`) (`llfloaterreporter.cpp:215-260`,
  `llproductinforequest.cpp`, `llfloaterabout.cpp`, `llagent.cpp:4750-4830`). The grid grants 112 capabilities.
- **Persistent chat** (`llchatservicehistory*.cpp`): `PersistentChatConversationsRequest` GET (rows
  `conversation_type`/`conversation_id`/`other_participant_id`/`last_msg_id`); `PersistentChatHistoryRequest` POST
  `{conversation_id, limit: 100, before_msg_id}`; direct id = both lowercase account ids sorted and joined with `_`;
  pages must echo the id; message ids are descending UUIDv1, so they also tell the time. A page with fewer than 100 rows is the last. The list also has system
  messages (null participant) and, live, a row with the account itself; the library leaves both out. Live: 1,328 messages in 14 pages back to 2026-11-25.
- **`ChangeUserRights` to the friend leaves out the online bit**: a grant of 3 (online and map) arrived as 2, the online right taken away as 0 (live,
  2026-12-31); whether a friend is seen online comes by `OnlineNotification`/`OfflineNotification`. The official viewer stores the value as it
  comes (`llcallingcard.cpp:685`).
- **A friend's right to edit objects** (`ChangeUserRights`; `llcallingcard.cpp:664-686`, `llselectmgr.cpp` processObjectProperties): object flags do not change by themselves; `RequestMultipleObjects`
  brings them. Live: asked at once the simulator still answers with the old flags, asked 2 s later with the new ones, for granting and for taking back.
- **ViewerAsset** (`llviewerassetstorage.cpp:439-674`): `<cap>/?<type>_id=<uuid>` with names `texture`, `sound`,
  `callcard`, `landmark`, `script`, `clothing`, `object`, `notecard`, `bodypart`, `animatn`, `gesture`, `settings`,
  `material`; waits up to 5 min for region capabilities. Live: the grid no longer grants ViewerAsset in some
  contexts; UDP transfers and the texture fetch path cover downloads.
- **AgentProfile** (see Names and profiles): the grid omits `notes`, `caption`, `hide_age` for other residents;
  `online` is not reported for non-friends.
- **Offline friendship** (`llviewermessage.cpp:208-307`): only for offers that arrived offline (they carry a null
  transaction id): `POST <AcceptFriendship>?from=<uuid>&agent_name="<own name>"` (empty body, `{success}`); decline
  `DELETE <DeclineFriendship>?from=<uuid>`. Online offers use UDP `AcceptFriendship`/`DeclineFriendship`.
- **Object weights** (`llviewerobjectlist.cpp:1019-1271`, `llaccountingcostmanager.cpp:48-160`): `GetObjectCost` and
  `GetObjectPhysicsData` take `{object_ids: [...]}`; `ResourceCostSelected` takes `selected_roots` or
  `selected_prims` → `selected.physics/streaming/simulation`. **Ids must be LLSD `<uuid>`**: `<string>` ids return
  HTTP 200 with all zeros.
- **RemoteParcelRequest** (`{location, region_id, region_handle}`; handle as 8-byte big-endian LLSD binary) →
  `parcel_id`. Remote regions resolve (Dore → Ahern, Morris); an Adult region (access 42, e.g. Furry) answers
  HTTP 404 to the smoke account, with or without `region_id` (live 2026-12-19; most likely its maturity access). **LandResources** (`{parcel_id}`) → `ScriptResourceSummary`/`ScriptResourceDetails` URLs.
  **MeshUploadFlag** (empty or `valid` status = allowed). **LSLSyntax** (`llsd-lsl-syntax-version` 2).
  **ScriptDefinitions** returns gzip'd **binary** LLSD (`<?llsd/binary?>` header).
- **Notecard in task:** `UpdateNotecardTaskInventory` `{task_id, item_id}`; legacy: `AssetUploadRequest` +
  `UpdateTaskInventory` with the upload transaction in the item row.
- **Agent settings:** `UpdateAgentLanguage` `{language, language_is_public}`; `UpdateAgentInformation`
  `{access_prefs: {max: "PG"|"M"|"A"}}` (echo is the result). `llGetAgentLanguage` returns the language, or nothing when it is not public; `HomeLocation` `{HomeLocation: {LocationId: 1,
  LocationPos, LocationLookAt}}` with string `success` (sandboxes refuse).
- **Paid uploads are never retried**: a rejected paid upload can still charge the fee.
- **Experiences** (`llexperiencecache.cpp`, `llfloaterexperiences.cpp`): `FindExperienceByName?page=&page_size=&query=`,
  `GetExperienceInfo/id/?page_size=&public_id=`, `GetExperiences`, `AgentExperiences`, `GetAdminExperiences`,
  `GetCreatorExperiences`, `RegionExperiences`, `ExperiencePreferences` (GET/PUT/DELETE; answers with allowed/
  blocked lists, not per-id objects; DELETE removes even grid-default allows — don't forget defaults),
  `IsExperienceAdmin?experience_id=`.
- **Offline group invites:** `AcceptGroupInvite`/`DeclineGroupInvite` `{group}` → `{success}` only for invitations
  that arrived offline (`llviewermessage.cpp:584-670`).
- **Group invitations with a fee** are accepted like free ones; the answer carries no sum. The official viewer asks once more first
  (`JoinGroupCanAfford`, `llviewermessage.cpp:631-646`). Here the caller passes the fee that was agreed to. Not tried live.

## Capability classifications (beyond the above)

- **AIS v1 fallbacks** (`FetchInventory2`, `FetchInventoryDescendents2`, `FetchLib2`, `FetchLibDescendents2`,
  `CreateInventoryCategory`): used only without `InventoryAPIv3`/`LibraryAPIv3`. Bodies: items
  `{agent_id, items:[{owner_id, item_id}]}`; folders `{folders:[{folder_id, owner_id, sort_order (7 & 1),
  fetch_folders, fetch_items}]}` → flat `categories`/`items` + `version`/`descendents` (no depth); library uses the
  login `inventory-lib-owner`; create `{folder_id, parent_id, type, name}`. Reject 200-with-`error` and `bad_folders`.
  A folder with links also returns the links' targets, each with its own `parent_id`
  (`llinventorymodelbackgroundfetch.cpp:2002-2010`).
- **GetMetadata:** `{object-id, item-id, fields:["experience"]}` → `{experience}` or absent (`<undef/>` = none). The official editor sends the
  experience with every script upload (`llpreviewscript.cpp:2684-2700`), so an upload without it should take it away; not observed, no test account has one.
- **CopyInventoryFromNotecard:** `notecard-id`, `object-id`, `item-id`, `folder-id`, `callback-id`
  (`llviewerinventory.cpp:1716-1765`).
- **Never called by the viewer:** `MapLayer`, `IncrementCOFVersion`, `ViewerBenefits`, `StartGroupProposal`,
  `GroupProposalBallot`, `UploadBakedTexture`.
- **Not sent (telemetry):** `ViewerMetrics`, `ViewerStats`, `TextureStats`, `SearchStatRequest`, `SearchStatTracking`.
- **Implemented elsewhere:** `AttachmentResources`, `RenderMaterials` (legacy normal/specular), pathfinding
  (`RegionObjects` GET / `ObjectNavMeshProperties` PUT, terrain linkset, `NavMeshGenerationStatus` +
  `NavMeshStatusUpdate`, `AgentState`, `CharacterProperties`), `SendUserReport[WithScreenshot]` (never file a report
  from a smoke run), `SendPostcard` (manual check only), `DirectDelivery` (marketplace), `InventoryThumbnailUpload`.
- A concave linkset (`can_be_volume` false) cannot be an exclusion or material volume: the use is left out of the
  `ObjectNavMeshProperties` PUT (`llpathfindinglinkset.cpp`, `encodeAlteredFields`).
- **Out of scope:** god tools (`ModifyRegion`, `MapLayerGod`), `SpatialVoiceModerationRequest`, `RetrieveNavMeshSrc`,
  experience authoring. Voice signaling has its own topic below; open voice work is in `docs/voice-todo.md`.

## WebRTC voice

- **Provision** (`llvoicewebrtc.cpp:3017-3110` spatial, `3820-3890` ad-hoc): POST `ProvisionVoiceAccountRequest`
  `{jsep:{type:"offer", sdp}, channel_type:"local", parcel_local_id?, voice_server_type:"webrtc"}`; group/P2P use
  `channel_type:"multiagent"` plus `channel` and `credentials` from the chat session. Reply `{jsep:{type:"answer",
  sdp}, viewer_session}`; 409 = channel full, 401 = channel locked. Logout break: same cap `{logout:true,
  viewer_session, voice_server_type}` (`:2944-2985`).
- **Trickle** (`:2716-2790`): POST `VoiceSignalingRequest` `{candidates:[{sdpMid, sdpMLineIndex, candidate}]}` or
  `{candidate:{completed:true}}`, plus `viewer_session` and `voice_server_type`; a failed post restarts the session.
- **Offer munging** (`llwebrtc.cpp:2044-2068`): Opus rtpmap forced to `opus/48000/2` with fmtp
  `minptime=10;useinbandfec=1;stereo=1;sprop-stereo=1;maxplaybackrate=48000;sprop-maxplaybackrate=48000;
  sprop-maxcapturerate=48000`. STUN servers `stun{1..3}.agni.secondlife.io:3478` (`llvoicewebrtc.cpp:3115-3133`).
- **Observed answer** (Dore, 2026-12-20, `voice-provision` live check): a Janus gateway (`a=msid:janus janus0`,
  `cname:janus`); session-level `a=ice-lite`, so the client is the controlling ICE agent and the only one sending
  checks; `a=setup:active` on both sections, so **the server is the DTLS client and we are the DTLS server**; one
  UDP host candidate (public IP, port ~10000-13000) plus TCP active/passive candidates and `a=end-of-candidates`
  already in the answer; Opus payload 111 with `stereo=1; sprop-stereo=1; useinbandfec=1`; one server audio SSRC;
  data channel `sctp-port:5000`, no `max-message-size` (default 65536). Signaling completed and break both return 200.
- **Data channel "SLData"** (`llvoicewebrtc.cpp:1318-1355`, `3420-3660`): the server initiates SCTP (INIT right
  after DTLS); the viewer opens an ordered channel labelled `SLData`. We send `{"j":{"p":true}}` (join, primary
  region) and position `{"sp":{x,y,z},"sh":{x,y,z,w},"lp":…,"lh":…}` in global centimetres / quaternion x100 (head =
  avatar + 1 m). The server sends maps keyed by agent id: `V` version (self only, after join), `j` join (`p` primary),
  `l` leave, `p` power (level x128), `v` speaking, `m` moderator mute. We may send `m` (mute map) and `ug` (gain map,
  volume x200, 100 = the official default 0.5). Observed version `1.3.2-e060ca3`.
- **Muting a speaker** (live, Dore 2026-12-21): after `{"m":{id:true}}` the server stops forwarding that speaker,
  so our RTP drops to zero while only they talk (308 -> 0 packets per 7 s); `false` restores it. It still sends their
  `v`/`p` updates. The official sends the map on join for mute-list entries without the voice bit
  (`llvoicewebrtc.cpp:3480`) and on every list change (`onChangeDetailed`, `:2022-2029`).
- **Media:** the server mixes spatial audio and sends one Opus stream (one SSRC) to each listener; Opus silence/DTX
  frames from a speaker produce no RTP and no power updates.
- **Estate voice across regions** (`llvoicewebrtc.cpp:801-829`, `2408-2465`, `3259-3274`, `3776-3796`): the estate
  session holds one connection per region: the agent's plus every neighbour holding a point 100 m away in the eight
  compass directions, provisioned through that region's own capabilities (no `parcel_local_id`) and only when its
  SimulatorFeatures `VoiceServerType` is `webrtc`. Only the agent's region joins with `p:true` and carries the
  microphone; the others join with `{"j":{}}` and stay muted so peers do not hear us twice. A crossing re-sends the
  join on both connections instead of reconnecting. Mute/gain/position data goes to every connection; a joiner's
  mute/gain reply goes back on the connection that reported it; a leave only removes a participant whose primary
  server sent it. A parcel channel is a separate single-connection session. Live (Dore 2026-12-21): at Dore x=250
  the Ahern connection (east, 255232/256512) comes up and gets data-channel traffic but no RTP while the only
  speaker (NopBot, Dore) is carried on the Dore connection; it closes back at x=128 and reopens at x=250. Ahern's
  parcels disallow voice. Miramare (254720/256512, west of Dore) allows estate voice: three walks across the
  Dore/Miramare border each flipped both connections' join without a reconnect. The server mixes a speaker only into
  the connections joined with `p:true` on the speaker's own region: NopBot talking in Dore reached the viewer in
  Miramare on its non-primary Dore connection (598 of 600 packets), while a peer holding only a Dore connection heard
  nothing from the viewer talking in Miramare; hearing across a border needs the listener's neighbour connection.
  Right after a crossing the region just left is briefly not yet a known neighbour (its child seed is re-established),
  so an immediate wanted-set check would close and re-provision it; the official viewer keeps it in LLWorld.
- **Calls (group, ad-hoc, p2p)** (`llimview.cpp:94-101`, `479-510`, `825-842`, `3091-3240`, `4441-4458`;
  `llvoicechannel.cpp:615-680`; `llvoicewebrtc.cpp:1580-1592`, `3801-3860`): WebRTC p2p calls ride the multiagent
  mechanism. The caller posts ChatSessionRequest `{method:"start p2p voice", session-id: agent XOR other,
  params: other, alt_params:{voice_server_type:"webrtc"}}`, then `{method:"call", session-id,
  alt_params:{preferred_voice_server_type}}`, which returns `voice_credentials {channel_uri, channel_credentials,
  voice_server_type}` (403 = voice not allowed). The channel is provisioned as `channel_type:"multiagent"` with
  `channel` and `credentials` and joined with `p:true`. Only one voice session runs at a time, so spatial voice is left
  during a call. The callee gets a ChatterBoxInvitation whose body has `voice {channel_uri, channel_credentials,
  invitation_type, voice_server_type}` beside `session_id` (a string), `from_id`, `from_name`, `session_name`;
  `invitation_type` 2 = p2p, 0 = group. A p2p callee joins with the invitation's channel and posts nothing; a group
  callee posts "accept invitation" first. Decline: "decline p2p voice" / "decline invitation"; the caller only sees a
  ChatterBoxSessionAgentListUpdates and keeps ringing until it hangs up. A p2p call from a voice-muted resident is
  declined unseen (`llimview.cpp:3705-3713`). Groups: "call" on the group chat session id; members get the
  invitation with the channel. Live (Dore 2026-12-21, badcoder/NopBot): both p2p directions connect within ~1 s of
  answering with tones heard both ways (330/660 Hz); a hang-up ends the other side's p2p call (`PeerLeft`); a Bad
  Coders group call carried 550 Hz to NopBot and stays up after the last other member leaves.
- **Renegotiation:** there is no ICE restart. libwebrtc reports kDisconnected after a few seconds without consent
  replies and the official waits 10 s more, or kFailed at once, then provisions the connection again
  (`llwebrtc.cpp:1925-1945`, `llvoicewebrtc.cpp:2859-2866`). Parcel channels come only from provisioning with
  `parcel_local_id`; WebRTC voice never uses `ParcelVoiceInfoRequest`. The logout break goes to each connection's
  own region (both return 200 live).
- **Mixed stream timing** (live `voice-listen`, Dore 2026-12-20): CELT-only fullband 20 ms stereo (TOC `0xFC`, ~240
  bytes), RTP timestamp step 960 per packet. The mixer ticks every 20 ms. A tick with no speaker frame sends nothing
  but still consumes a sequence number, so listeners see seq +2 with timestamp +1920: indistinguishable from loss,
  so it is concealed. A speaker paced at ~31 ms (`Task.Delay(20)` on Windows) caused 190 such gaps in 300 frames;
  paced from a stopwatch, 297 of 300 arrived back to back.
- **Accepted uplink** (live, Dore 2026-12-20): the server mixes mono 48 kHz Opus from our encoder whatever the mode;
  a stream that switches from hybrid FB (TOC `0x78`) to CELT FB (`0xF8`) mid-talk is forwarded as the usual
  `0xFC` stereo mix with the pitch intact. RTP timestamps step by 960 per 20 ms packet, marker on the first.
- **RTCP** (live, Dore 2026-12-20): the server sends SRTCP about once a second to each participant (SR for its mixed
  stream, RR for ours once we send audio). Its RR on our stream echoes our SR's LSR with DLSR, so the round trip can
  be measured (83 ms from this connection); the cumulative loss counts real losses only. It accepts our compound
  SR/RR + SDES CNAME; RTCP from us is optional (it kept streaming before V4b).
- **Participant timing** (live, Dore): a new joiner's `j` reaches existing members about 1 s after its data channel
  opens. `v` speaking flips about 0.3-0.6 s after the first audio; the server's VAD splits a steady 6 s noise burst
  into roughly two 3 s speaking spans. `l` arrives about 2.8 s after the leaver's logout break. Our own `V` comes
  back right after our join.

## Gestures, settings and material assets

- **Gestures of the login reply** are named by the item or by a link to it in Current Outfit; follow the link (`llgesturemgr.cpp:255`).
- **Gesture chat** goes through the same channel prefix as typed lines: `/5 open` is sent as `open` on channel 5, `//open` on the last
  channel named (`sendChatFromViewer`, `stripChannelNumber`, `llfloaterimnearbychat.cpp:908`). Sent as it stands, people nearby read it.
- **Gesture end:** a gesture whose steps are over still plays until its animations end (`mWaitingAtEnd`, `llgesturemgr.cpp`).
- **Gesture save:** create the item first (asset type 21, **inventory type 20** — sending 21 for both is rejected),
  then POST `{item_id}` (+ `task_id` in-world) to `UpdateGestureAgentInventory` and upload the bytes
  (`llpreviewgesture.cpp:1092-1137`, `llviewerassetupload.cpp:720-951`). Needs both gesture capabilities, else the
  legacy `AssetUploadRequest` + `hash_id`/`UpdateTaskInventory` path. Re-send `ActivateGestures` if active. Format
  (`llmultigesture.cpp:110-212`): newline-separated `version 2`, key, mask, trigger, replace text, step count, steps
  (0 animation, 1 sound, 2 chat, 3 wait), trailing NUL.
- **Uploader headers** (`llcorehttputil.cpp` `checkDefaultHeaders`): `Accept`/`Content-Type: application/llsd+xml` and
  `X-SecondLife-UDP-Listen-Port` on every capability request.
- **Task assets:** only scripts/notecards are created in-task by capability; other types are copied in
  (`UpdateTaskInventory`) then saved via `Update{Gesture,Material,Settings}TaskInventory` `{task_id, item_id}`.
  Sandbox Cordova grants `CreateTaskInventoryItem` (live 2026-12-19).
- **`CreateTaskInventoryItem` reply:** `{success, item_id}` with a null `item_id`. The official reads only
  `result["success"].asBoolean()` and re-requests the inventory (`llviewerobject.cpp:2928-2944`). The simulator
  makes the name unique in the task by appending ` N` ("New Script 1") and stores an empty description, so a
  readback must not match the requested name exactly. Task inventory listings hide script asset ids (null), but
  the simulator transfer still serves the source.
- **Settings** (`llsettingsvo.cpp:186-260`): types 56/25; asset is LLSD **notation** (`<? llsd/notation ?>` header,
  single-quoted strings, `u<uuid>`, trailing NULs); `type` = `sky`/`water`/`daycycle`. Needs both settings
  capabilities; clear transfer bits for `FLAG_NOTRANS`; names corrected per `correctInventoryName` (non-ASCII and `|` →
  space, trim, 63 bytes). The grid issues a new asset id for every upload. Creating the item sends the
  LLSettingsType (0 sky, 1 water, 2 day cycle) as `CreateInventoryItem` `InventoryBlock.WearableType`
  (`create_inventory_settings`, `llviewerinventory.cpp:1283-1294`); the grid echoes it as the item flags' low byte
  (live: a water created with subtype 1 came back with flags 1, where omitting it made every new item a sky).
- **Material** (`llmaterialeditor.cpp:1356-1726`): types 57/26; binary LLSD `{version: "1.1", type: "GLTF 2.0", data:
  <json>}`. The verifier rejects JSON that spells out default values ("Internal error from verifier."): emit only
  non-defaults like tinygltf (`tiny_gltf.h:7606-7680`), no `generator`. Needs both material capabilities; no legacy
  fallback.

## Small UDP features

- **Look-at attention** (`LL_HUD_EFFECT_LOOKAT`, `llhudeffectlookat.cpp`): one effect id per agent. Priorities: Idle 1,
  FreeLook 2, AutoListen/Respond 3, Hover 4, Select/Focus 6, Mouselook 7, Conversation 0 (`:112-135`). A lower priority
  is refused while a higher one is live, and every accepted call pushes the kill time to now + the type's timeout
  (Idle 3 s, FreeLook 2 s, Hover 1 s, AutoListen/Respond 4 s, the rest never). Once that passes, the sender clears to
  NONE and sends the row (`update`, `:585-598`); only then can a lower type take over. Self targets: Idle sends the
  agent id with an offset in the avatar's root frame (2 m ahead, or the velocity above 2 m/s); Mouselook and
  FreeLook send the agent id with an absolute world axis, which receivers add to the head
  (`llagentcamera.cpp:1169-1230`, `llhudeffectlookat.cpp:651-655`). Object targets are pulled to a point at most 2 m
  from the head and sent without an object (`LimitLookAtTarget`, `:428-450`). Peer-observed 2026-12-19 (Idle row
  (2,0,0) for 3 s, NONE after a Hover timeout).
- **Group membership settings:** `SetGroupContribution` (S32), `SetGroupAcceptNotices` (+ `NewData.ListInProfile`);
  unencoded, no reply (`llagent.cpp:3215-3260`).
- **Items of several objects** (flag 0x200000): `RezObject` is the same as for one. The region puts the middle of the group at
  the aimed point, keeps arrangement and rotations, and never says how many there are; the roots arrive within a second.
  Aimed at a point in the air without a surface it refuses with the alert "Can't rez object: failed to calculate rez position."
- **Lost items:** AIS `GET /orphans` lists items in no folder; their `parent_id` is the null id. A worn object whose folder
  was purged seems to end so. The viewer moves them to Lost And Found with `MoveInventoryItem` (`llaisapi.cpp:1710-1726`).
- **Own attachments:** the agent's `AvatarAppearance` lists attachments without HUDs; the objects parented to the agent have all.
- **Calling cards:** `OfferCallingCard` relays as 64 bytes (AgentData + destination/transaction);
  `AcceptCallingCard` (transaction + calling-card folder, FT 2) / `DeclineCallingCard`
  (`llviewermessage.cpp:2222-2260`). No viewer code sends offers.
  A calling card names its resident by the item's creator (`LLCallingCardBridge`, `llinventorybridge.cpp:6638-6680`).
  An accepted offer's card has the offerer as creator. Cards the viewer made itself (the Calling Cards Friends/All
  folders, `create_inventory_callingcard`, `llviewerinventory.cpp:1245-1262`) have the agent as creator and the
  resident only in the description, so their IM/teleport/conference entries stay greyed out in the official viewer too
  (live, 2026-12-19).
- **Money:** `MoneyTransferRequest` (source, dest, flags, amount, two `AP_EMPTY` bytes, type, description;
  `TRANS_GIFT` 5001, `TRANS_OBJECT_SALE` 5000; `llviewermessage.cpp:376-405`); `ObjectBuy` (group, category, rows of
  local id/sale type/price; `llselectmgr.cpp:5773-5790`). The result is a `MoneyBalanceReply` with that type; a
  refusal is `Success=false` with text. Bought objects carry next-owner perms (may be no-modify). A sale for L$0 is answered
  too. A price that is no longer the object's gets no reply, only the alert "Sale of (name) cancelled.  Price does not match
  expected." (live, 2026-12-31).
- **RegionHandleRequest → RegionIDAndHandleReply** (`lllandmark.cpp:210-300`). The grid still gave the handle of a region that
  is gone; the map block at that handle then came back empty. **MapItemRequest** (flags, estate,
  godlike, item type, handle; `llworldmapmessage.cpp:55-72`); layers (`indra_constants.h:168-177`): telehub 1, PG event
  2, mature event 3, agent locations 6, land for sale 7, classified 8, adult event 9, adult land 10. Only agent
  locations use the handle; the requester is excluded from its own layer.
- **EstateCovenantRequest/Reply** (Low 203/204): covenant id, timestamp, estate name, owner; null id = no covenant.
- **Legacy directory** (`DirFindQuery` Low 31, zero-coded; same query id for paging): `DFQ_PEOPLE` 0x1, `DFQ_ONLINE`
  0x2, `DFQ_GROUPS` 0x10, `DFQ_NAME_SORT` 0x80000, `DFQ_INC_NEW_VIEWER` 0x7000000 (`llqueryflags.h`). `DirPlacesQuery`
  sends an **empty** SimName (one zero byte); replies pair `QueryReplies` with `StatusData` rows by index. Events use
  `DirFindQuery` with `date|category|text` (`llpaneldirevents.cpp:158-176`; date `u` = now and later, or days from today;
  category 0 = all; empty text lists everything). A bare word or `category|text` finds nothing (live 2026-12-24). The rating
  bits decide what comes back; the reply's flags hold the rating (1 Moderate, 2 Adult, `lleventflags.h`). `DirLandReply` is UDP-deprecated and unanswered. `DirClassifiedQuery` flags
  (`llclassifiedflags.cpp:39-48`): PG 0x04, mature 0x08, adult 0x40 (+0x02 when PG-only).
- **EventInfoRequest/Reply** (`lleventnotifier.cpp:193-287`; description String16, 24-byte global position);
  `EventNotificationAdd/RemoveRequest` have no reply; both show in `event_notifications` at the next sign-in (live). The
  creator in EventInfoReply is an agent id.
- **Simulator notices:** `LoadURL` (object name/id, owner, owner-is-group, message, URL; mute-checked by the viewer),
  `InitiateDownload` (agent filter; raw terrain: estate `terrain download filename`, then `RequestXfer` with
  `LL_PATH_NONE`; `llfloaterregioninfo.cpp:2115-2127`), `ImageNotInDatabase`.
- **Legacy names:** `UUIDNameRequest`/`UUIDGroupNameRequest` batch ids until the packet is full
  (`llcachename.cpp:872-1245`); an empty last name means split the first name at `" Resident"`.
- **Alerts:** `HealthMessage` (F32; sent on region entry), `MeanCollisionAlert` (victim, perpetrator, time, magnitude,
  type), `ViewerFrozenMessage` (BOOL) (`llviewermessage.cpp:3927-3937,5434-5510`).

## Teleport variants, agent self-reports, camera and media

- **History:** remote teleports once stalled after a single `TeleportStart` with no handoff; the cause was missing
  child-region seeding (`EstablishAgentCommunication`), now fixed. Landmark, lure, cancel and failure paths are live
  verified (see memory notes).
- **TeleportLandmarkRequest** (Low 65, zero-coded; `llagent.cpp:4358-4380`), **TeleportLureRequest** (Low 71,
  unencoded; legacy TeleportFlags now derived server-side). `TeleportProgress` requires a matching agent while
  teleporting. `ScriptTeleportRequest` only opens the map with a beacon — never teleports. `TeleportRequest` (Low 62)
  has no viewer sender.
- Zero-coding is applied only when it shortens the datagram.
- **Agent self-reports** (all Low, unencoded, no reply): `AgentPause`/`AgentResume` (78/79; shared global U32 serial,
  sent to every region; `llworld.cpp:1249-1292`), `AgentFOV` (82; circuit code, GenCounter 0, vertical radians),
  `AgentHeightWidth` (83; height before width; sent again in every region, `llviewermessage.cpp:3034`). Scripts read both with
  `llGetCameraFOV` and `llGetCameraAspect`; `VelocityInterpolateOn/Off` (125/126; admin-only, may be dropped).
- **Telehub/economy:** `EconomyData` and `FeatureDisabled` are unsolicited. `TelehubInfo` is solicited by estate
  `telehub` / `info ui` (`llfloatertelehub.cpp`, `sendGodlikeRequest`); body: object id/name, position, full
  four-float quaternion, spawn points (hub-local, rotated by the hub). A null object id = no telehub.
- **RequestPayPrice** (Low 161) → `PayPriceReply` (Low 162: default price, button rows; −2 = default/hidden)
  (`llfloaterpay.cpp:384-392`). **ObjectSpinStart/Update/Stop** (`lltoolgrab.cpp:330-600`).
- **Follow camera:** `SetFollowCamProperties` rows use `EFollowCamAttributes` (`llfollowcamparams.h:32-57`: ACTIVE 12,
  DISTANCE 7, BEHINDNESS_ANGLE 8, POSITION 13–16, FOCUS 17–20) — not LSL `CAMERA_*` ids.
  `ClearFollowCamProperties`, `CameraConstraint` (plane vector4). `PERMISSION_CONTROL_CAMERA` is only granted to
  attached or sat-on objects (auto-granted, mask 3072); a world-root object never gets a prompt. Each message
  rebuilds the position, focus and focus-offset vectors from the components it carries; missing ones are 0
  (`llviewermessage.cpp:4282-4389`). Live, `llSetCameraParams` sent every row each call. `llClearCameraParams` sends
  `ClearFollowCamProperties`, and the manager falls back to the next source on its stack, such as a second worn
  object's parameters. A source can vanish without that message (a vehicle deleted or returned): the viewer drops it
  itself, 3 s later (`llviewerobject.cpp:522-525`, `llagentcamera.cpp:1345-1362`; here `CameraClient.ReleaseSource`).
- **Where test scripts run:** new scripts, worn ones included, do not start on parcels that clear
  PF_ALLOW_OTHER_SCRIPTS: Ahern Welcome Area and Sandbox Cordova (live 2026-12-19; a worn cube's script stayed
  silent after a save, a reset and a re-wear from inventory). Scripts that took controls before arriving keep
  running. Dore 128,128 allows other scripts, so a worn test object's script runs there after a reset.
- **Object media** (`llmediadataclient.cpp`): `ObjectMedia` GET `{verb:"GET", object_id}`; UPDATE
  `{verb:"UPDATE", object_id, object_media_data:[full face array]}`; `ObjectMediaNavigate`
  `{object_id, current_url, texture_index}`. Replies must echo `object_id` (LLSD uuid live); unset faces are
  `<undef/>` in both directions: UPDATE sends one element per TE and leaves faces without media undefined
  (`LLVOVolume::getMediaDataLLSD`, `llvovolume.cpp:126-144`), so writing a default map would give that face media.
  `object_media_version` (and the object's MediaURL) is `x-mv:NNNNNNNNNN/<agent uuid>`, parsed by
  `getVersionFromMediaVersionString` (`lltextureentry.cpp:760-774`), or an empty string; live, each UPDATE bumped it
  by one (1 → 2 → 3). Errors come as `error.code/message` in a 200. Entry keys per `llmediaentry.cpp:35-48`;
  defaults `llmediaentry.cpp:80-98` (STANDARD controls, nothing automatic, perms 7); limits `llmediaentry.h:176-188`.

## Group accounting and dead group messages

- `GroupAccountSummaryRequest`/`DetailsRequest`/`TransactionsRequest` with a request id, `IntervalDays`,
  `CurrentInterval`; replies must echo the interval (`llpanelgrouplandmoney.cpp:1041-1360`). Details/transactions
  start one day after the summary on the live grid.
- Dead: `GroupMembersRequest/Reply`, `GroupDataUpdate`, `GroupNoticeAdd`, `InviteGroupResponse`, proposal and vote
  messages. `AgentGroupDataUpdate`/`AgentDropGroup` arrive only via the EQ; `GroupPowers` there is LLSD binary.

## Environment (EEP)

- `ExtEnvironment` GET (optionally `?parcelid=`) (`llenvironment.cpp:1979-2023`); keys `environment`, `day_asset`,
  `day_cycle`, `day_hash`, `day_length`, `day_name`, `day_names`, `day_offset`, `env_version`, `is_default`,
  `parcel_id`, `region_id`, `track_altitudes`, `flags`. Day cycle (`llsettingsdaycycle.cpp:146-197,822-831`): `tracks`
  is an array of arrays of `{key_keyframe, key_name}` resolved through the `frames` map; track 0 = water, 1 = sky.
- `PushExpEnvironment` generic message: first param LLSD notation, then object/parcel names; experience id in the
  invoice.
- Live legacy region: day length 14400, offset 57600, altitudes 1000/2000/3000, five tracks.

## Picks and classifieds

- `GenericMessage` (Low 261, reliable; empty transaction and invoice): `avatarclassifiedsrequest` (avatar id),
  `avatartexturesrequest`, `pickinforequest` (creator id **then** pick id) (`llavatarpropertiesprocessor.cpp:187-195,
  671-678`). `PickInfoReply`: description is Variable 2, position is a 24-byte `LLVector3d`. `AvatarPicksReply` only
  logs in the viewer and nothing sends `avatarpicksrequest`.
- `PickInfoUpdate` (pick, creator, TopPick false, id of the parcel at the pick's position or null, name, desc, snapshot, position, SortOrder 0,
  Enabled); `PickDelete` (pick id). The dataserver writes asynchronously: poll until the new name appears. Grid
  normalizes `\r\n` → `\n`; `SimName` may come back empty.
- Positions of picks and classifieds are metres of the whole grid, in both directions (`PosGlobal`).
- `ClassifiedInfoUpdate`: category ids start at 1; flags as `pack_classified_flags_request(renew, false, mature, false)`, so 0x08 for
  Moderate and 0x20 for renewal (`llpanelprofileclassifieds.cpp:1303-1354`). In replies either 0x02 or 0x08 means Moderate.
  `ExpirationDate` is 0 in `ClassifiedInfoReply` and in the search rows (live, 2026-12-24).
- `ClassifiedInfoRequest` for an ad that is not stored got no reply at all (live, 2026-12-26), so the read after a save asks every 4 s for up to 30 s.

## IM dialog coverage

| Workflow | Notes |
| --- | --- |
| Direct IM 0, typing 41/42 | `LLIMModel::sendMessage`, `sendTypingState`; typing uses the direct session id. |
| Group/conference 3, 15, 17, 18, 32, 35–37 | Conference start/accept is LLSD; text and leave use IM. |
| Inventory offers 4–6, 9–11, 33/34 | `commitGiveInventoryItem`; `LLOfferInfo::sendReceiveResponse` (task/group offers). |
| Object messages 19/31, DND 20 | Dialog 19 may carry a task id; never send automatic DND replies. |
| Teleport 22/24/26 | Request via IM; `StartLure` makes the server send the offer. |
| Friendship 38/39 | Online offers answered with `AcceptFriendship`/`DeclineFriendship` packets (calling-card folder). |
| Stored messages | `RetrieveInstantMessages`; no end-of-batch marker. |

Viewer-admin, godlike, obsolete and internal dialogs are not resident actions.

## RestrainedLove (RLV)

Not an official-viewer feature; the full guide is `docs/rlv.md`. Wire-level facts:

- Commands arrive as `ChatFromSimulator` with chat type 8 (owner say) and source type object, text starting
  with `@`; several commands are separated by `,`. Only objects owned by the agent can owner-say to it.
- Replies are `ChatFromViewer` on the positive channel the script named (`ScriptDialogReply` for a negative
  one), sent as a shout (type 2, 100 m) as RLV viewers send them, so a script further than 20 m away hears
  them; redirected chat is shouted too. The simulator delivers an empty reply to the script's `listen` (live,
  Sandbox Island).
- `@tpto` carries global coordinates in its three-part form; `@getsitid` answers the null UUID when standing.
- Automatic replies for a hidden IM or a refused teleport offer go out as `ImprovedInstantMessage` with the
  do-not-disturb auto-response dialog (`ClientSession.SendAutoResponseAsync`), which the receiving viewer shows
  without replying (peer-observed live). A refused offer is also answered with `TeleportDeclined`, as the
  official decline button sends it; a peer client did not receive that dialog live (Sandbox Island), so the
  automatic reply is what tells the sender.
- A first IM from a scripted agent arrives with a second IM under the same sender: the grid's disclosure
  notice ("You are chatting with a bot ..."), marked by `metadata.notice.id` (`NoticeId`). It is not a message
  from the sender and must not be auto-answered.

## Script editor server

The viewer's local JSON-RPC 2.0 web socket for the VS Code extension `lindenlab.sl-vscode-plugin` (its `Message_Interfaces.md` describes every message). Sources: `newview/llscripteditorws.cpp`,
`newview/llpublishedobjectmgr.cpp`, `llcorehttp/lljsonrpcws.cpp`, `llcorehttp/llwebsocketmgr.cpp`.

- Default port 9020 (`ExternalWebsocketSyncPort`). Any request with an `Origin` header gets 403 (`acceptOrigin`, `llwebsocketmgr.h:257`). Batches are refused.
- The viewer asks first: `session.handshake` with `challenge`, the path of a file that only the user can read. The answer carries the file's content in `challenge_response`; then `session.ok`. A wrong answer, or none
  in 30 s, gives `session.disconnect` (reason 0 normal, 1 editor closed, 2 protocol error, 3 timeout, 4 internal) and close code 1000. Server request ids are `rpc_<n>` from 1000.
- Error codes besides the JSON-RPC ones: -32002 unauthorized, -32003 forbidden, -32004 rate limited (`lljsonrpcws.h:124-142`).
- A script's id is the MD5 hex of `<object id>_<item id>` (null object id for the inventory; `:349`). The extension finds the file `sl_script_NAME_<id>.lsl|.luau` in the `temp_dir` that `script.list` gives.
- VS Code is started with `vscode://lindenlab.sl-vscode-plugin/connect?port=&object=<root>&script=<item id, or the script's id without an object>` (`:361`).
- `object.content.save` with `vm: "luau"` on an LSL script means the target `lsl-luau`. Diagnostics count from 1; LSL's own `(line, column)` counts from 0, Luau's `name:line:` from 1.
- Run-time errors arrive as several debug-channel lines: `<object> [script:<name>] Script run-time error`, then the message (`Math Error`); the official viewer collects them for one second. Seen live, 2026-12-26.
- The region's `ScriptDefinitions` files are passed on as they are (`language.syntax.cache`): `builtins.txt`, `lsl_definitions.yaml`, `lsl_keywords.xml`, `lua_keywords.xml`, `secondlife.d.luau`,
  `secondlife.docs.json`, `secondlife_newsolver.d.luau`, `secondlife_selene.yml`, `slua_definitions.yaml`.

## Debugging live failures

- Smoke `--diagnostic-json` emits `kind`, `code`, `stage`, `elapsedMs`, plus HTTP status or socket error category.
  `httpStatus: null` means none was captured; `ResponseEnded` with a status means headers arrived but the body did not.
- Login XML-RPC uses boolean fields from `lllogininstance.cpp`/`llsd.cpp`, the content type from
  `llxmlrpctransaction.cpp` and its XML declaration.
- **Change of address in the middle of a session** (measured by going on from another UDP port, Sandbox Island, 2026-12-27): the region
  answers nothing at all until the circuit is announced again with `UseCircuitCode`. Then it acknowledges and answers pings, and map items,
  but the avatar stays with the old address: no `SimStats`, positions, parcel or object messages, also not after `CompleteAgentMovement`, nor
  after 2.5 minutes of waiting. So the session cannot be moved; a new sign-in works at the first try (4 to 5 s). Announcing a healthy circuit
  again changes nothing. `ClientSession.AddressChange.cs` uses this as the test (`NetworkAddressChanged`).
- **Two networks at once** (a phone that comes back to its Wi-Fi while mobile data lingers; Android emulator in Dore, 2026-12-29): the
  region is still heard, at the old address, but hears nothing from the new one, and drops the agent after 100 s. Traffic alone does not
  prove a circuit: pings unanswered for 12 s at another local address end the session (`NetworkAddressChanged`). Once the agent is dropped,
  the region is silent, does not answer `UseCircuitCode`, and the seed capability gives 404; that is asked for after 10 s of silence and ends
  the session with `AgentForgottenByRegion` instead of the 100 s timeout.
- `seconds_since_epoch` of the login reply is the grid's clock (`llstartup.cpp:4021-4036`, `gUTCOffset`); `AgentClient.ClockOffset`, and `TrueTime` goes by it.
- An attempt that is cut off after the login was accepted leaves the avatar waiting in the region: seen once, the next sign-in there got no
  `AgentMovementComplete` for 51 s (`MovementConfirmationTimeout`), and the one after that, 16 s later, got in at once.
- Outgoing ports a firewall must let through (support article "Using Second Life with a firewall", 2026-12): TCP 53, 80, 443, 12043, 12046,
  21002; UDP 53, 3478, 3479, 5060, 5062, 12000-29999.
- `RegionEnteredEvent` is sent a moment before `Connected` completes, so its reader may run first: what it asks of the session goes through
  `GetStartedSession`, not `GetConnectedSession`.
- If entry fails, locate the last milestone: at `LoginAccepted` check the seed POST status/shape; at `SeedGranted`
  check `UseCircuitCode` transmission/ACK; after `CircuitEstablished` see which of handshake received/acknowledged/
  movement confirmed is missing. Collect counts and outcomes only — never identifiers, URLs or raw traffic. For chat,
  separate missing inbound chat, outbound ACK expiry, and ACK-without-display.

## Later parity corrections (these override anything above)

- **ViewerAsset** names include `mesh`, `gltf`, `glbin`, `lsltext`, `lslbyte`, `txtr_tga`, `snd_wav`, `img_tga`,
  `jpeg` (`llassettype.cpp:74-100`).
- **GetObjectCost/PhysicsData:** per-id `error.identifier`/`error.message`; ids missing from the answer fail; physics
  batches of 256. The viewer reads every cost field with `asReal()` (`llviewerobjectlist.cpp:1128-1131`). Live Ahern
  answers include rows that are not plain reals; a strict reader rejected whole 16-id batches as invalid, so missing
  or non-numeric fields read as 0.
- **ObjectMedia:** 503 → four attempts at 5 s; error 8002 and other failures = bounce; refuse objects in another region.
- **RequestTaskInventory:** send `inventory_serial` when cached; 304 = unchanged; refetch after 5 s when behind the
  expected serial; an unsolicited `ReplyTaskInventory` triggers a refetch. Legacy UDP (Low 289) when the capability is
  missing: `ReplyTaskInventory` is a Single block (TaskID, S16 serial, Variable 1 filename); same-serial 5 s and
  out-of-date 1 s resends; xfer the file from the object's region; parse the `inv_object`/`inv_item` stream
  (`llinventory.cpp:224-945`; legacy `creator_mask`/`perm_mask`, `shadow_id` XOR).
- **EventQueueGet:** an event without `body` is dispatched with an undefined body. LLSD dispatch decodes template
  block/field names incl. binary U64/IPADDR, UUIDs, vector arrays (`llsdmessagereader.cpp:43-110`). EQ `GroupPowers`
  is eight big-endian bytes (`llsdutil.cpp:93-109`).
- **ObjectAdd:** all create-tool kinds (prism, pyramid, tetrahedron, hemi cylinder/cone/sphere, cone, tube, ring);
  cut quanta 0.00002 with end = `50000 − cut`; S cut = profile cut, T = path cut; prism = square profile, top scale 0,
  shear −0.5 (`lltoolplacer.cpp:250-400`, `llvolume.h`).
- **Grab a child:** offset = root-to-part vector in the root frame; cursor from the root centre
  (`lltoolgrab.cpp:216-423`).
- **ObjectDetach** only roots (children resolve to root), batched per region.
- **RezObject:** non-copyable and Trash sources set `RemoveItem`; `RezSelected` mirrors edit mode; task sources use
  `FromTaskID` with copy/transfer gating.
- **Batched edits** (SEND_ONLY_ROOTS/SEND_INDIVIDUALS): ObjectGroup/Owner/Permissions/SaleInfo/ClickAction/
  IncludeInSearch pack every root per region; click action fans out across the linkset; a sale change switches
  Buy/Touch for every selected prim (`llpanelpermissions.cpp:1269-1297`).
- **ExtraParams:** ExtendedMesh (flags, 4 bytes), ReflectionProbe (ambiance, clip distance, flags; 9 bytes). Clearing
  sculpt/light-image sends the observed data with `ParamInUse=false`; a sculpt change also resends ObjectShape.
- **Sculpted base type** (`llpanelobject.cpp:1246-1257,1316-1319,1543-1557`; `llprimitive.cpp:121,2090-2095`):
  ObjectShape with circle profile (0), circle path (0x20), every other field reset and path scale (1, 0.5)
  (wire PathScaleY 150). The sculpt entry starts as `be293869-d0d9-0a69-5989-ad27f1946fd4` with sphere stitching (1).
  Choosing any other base type drops the entry (`ParamInUse=false`) before the preset volume. Peer-confirmed live
  (`object-sculpt-base`).
- **Delink pre-step** (`llselectmgr.cpp:5208-5225`): parts with physics shape None are converted to convex hull before
  `ObjectDelink`. Physics capability answers without Density leave material fields unknown.
- **Sit on a child:** SitObject may be the part or root; compose transforms through ancestors.
- **Mute list cache:** `<agent id>.cached_mute`; CRC over those bytes (missing = 0); request at startup, retry once
  after a region change; write back in `type uuid name|flags`. By-name mutes use a null id; new entries start with all
  flags allowed then clear the requested bits; removing flags resends the entry until all restored, then
  `RemoveMuteListEntry`. Outgoing direct IMs auto-unmute the recipient (`llimview.cpp:2090-2107`).
- **GetScriptRunning:** use cached task inventory; requires copy + modify on the item.
- **Covenant text:** a covenant id starts the estate notecard transfer automatically (`llviewermessage.cpp:6869-6882`).
- **ChatSessionRequest verbs** (`llimview.cpp:430-700`, `llspeakers.cpp`): start conference / start p2p voice carry
  `alt_params.voice_server_type`; invite, mute update, session update, fetch history, both decline verbs; a 400 on
  start conference falls back to `IM_SESSION_CONFERENCE_START` with the invitee bucket. A fixed account pair's ad-hoc
  session id is deterministic and may already exist server-side.
- **Script definitions:** gated on `SimulatorFeatures.LSLSyntaxId`; prefer `ScriptDefinitions` over `LSLSyntax`; cache
  by syntax id; a missing `files` map = no update.
- **Experiences:** `GroupExperiences` = `<cap>?<group id>`; `RegionExperiences` document has `allowed`, `blocked`,
  `trusted`, `default`; AgentExperiences acquire may charge. `IsExperienceContributor` has no consumer.
- **Script uploads:** targets `lsl2`, `mono`, `luau`, `lsl-luau`; task body carries the experience; stage 2 retries up
  to three rounds; missing `compiled` = failure; no source/running readback wait. Task preflight uses effective
  permissions (group-owned items with GP_OBJECT_MANIPULATE, everyone-modify objects).
- **Free upload failures:** expose the server body's `message`/`label` even on non-2xx.
- **Gesture** serialized size limit 1000 bytes. Settings inside an object post `task_id`/`item_id` to
  `UpdateSettingsTaskInventory`. The official `llsettingsvo.cpp:262-292` uses the agent capability, but nothing calls it; the grid answers that with 500
  and `NotFound` for the item in the resident's inventory (2026-12-26).
- **Display names:** `SetDisplayNameReply` 409 → re-request the name; unresolved `bad_ids` fall back to
  `UUIDNameRequest` (`llavatarnamecache.cpp:250-301`).
- **Name lifetimes:** the grid gives display names 2 minutes (`Cache-Control`, 2026-12-24). `NamesClient` leaves out
  ids without an answer after 20 s and fails only when none was answered (offline test; what the grid does with unknown ids was not tried).
- **Persistent chat validation** is strict (row counts, types, canonical ids, v1 time tokens, echoes); the live grid's
  list contains a self-participant row, for which the official viewer rejects the whole list. The library skips the row.
- **UpdateAvatarAppearance** (`llappearancemgr.cpp:3899-4014`): skip when the COF version was already received or a
  request is in flight; a stale-version reply forces `avatartexturesrequest` and retries with the server's expected
  version up to five times at 2^n − 1 s.
- **ExtEnvironment writes:** PUT/DELETE with parcel and track addressing; `is_default` defaults true; missing day
  length/offset = −1; legacy `EnvironmentSettings` fallback with a region identity check.
- **AIS:** depth capped at 50; `?depth=N&children=` subset fetch; folder links via `category/{id}/links`. A depth
  fetch nests each category's descendants in that category's own `_embedded` map, level by level, not flat at
  the top (`llaisapi.cpp:1481` `AISUpdate::parseCategory` recurses; live 2026-12-23: `#RLV?depth=50` returned 0
  top-level items while a folder two levels down held one). `InventoryAis.ReadContents` walks every level.
- **Paid upload** queues a `MoneyBalanceRequest` afterwards.
- **Region promotion:** the 55 s startup deadline applies only before the first region; promotions have their own.
- **Object update ordering:** full/compressed updates and kills apply in arrival order; sequence filtering only for
  unreliable terse transforms. Cache-miss request batches are **255** ids (`llviewerregion.cpp:2926-2976`).
- **MoneyBalanceReply** is applied from any region; the request uses six attempts (`llstatusbar.cpp:450-452`).
- **Chat animations:** nearby chat sends AgentAnimation talk/whisper/shout before `ChatFromViewer`; typing start/stop
  sends the typing animation (`llfloaterimnearbychat.cpp:813-832`).
- **Calling cards:** inbound `AcceptCallingCard`/`DeclineCallingCard` are acknowledgements to the offerer; offers from
  unknown avatars are dropped.
- **FindAgent** tracking refresh every 29.7 s (`llcallingcard.cpp:79,873-878`).
- **IM MetaData** block is binary LLSD (`notice.id`/`notice.data`); task bucket slurl stops at the first NUL;
  `IM_GODLIKE_LURE_USER` applies maturity rules and force-accepts with `VIA_GODLIKE_LURE|DISABLE_CANCEL`; direct IMs to
  offline buddies use `IM_OFFLINE`.
- **Offline messages** are requested once per session after capabilities and the mute load (30 s cache fallback).
- **Group role members:** null pairs are skipped but counted; complete by received block count; everyone gets the
  Everyone (null) role.
- **Group transactions** have no terminator: complete after a 500 ms quiet window.
- **ObjectUpdate:** every PCode creates a scene row; attached sound block stored; generic `Data` first byte = linkset
  prim count (non-tree/non-avatar); hover-text alpha is stored as 255 − a; compressed updates replace the sound only
  with flag 0x10.
- **Dialogs** from the same object/channel stack; `ScriptTeleportRequest` empty Options keeps show/focus map defaults.
- **Sounds** from a region above the agent's maturity are dropped; `PreloadSound` ignores unknown/muted objects.
- **UserReport** (Low 133: Summary, Details, VersionString); `SendUserReport` capability preferred.
- **Classifieds:** `ClassifiedInfoUpdate` (readback via `ClassifiedInfoRequest`), `ClassifiedDelete`,
  `SearchStatRequest`/`SearchStatTracking`, `UpdateExperience`.
- **TE face edits** resend the whole TE with the existing media URL.
- **AgentPreferences:** saved default permission masks posted once per session (`LLFloaterPermsDefault` `mCapSent`);
  default masks include Move.
- **Marketplace** (`llmarketplacefunctions.cpp:770-1285`): `DirectDelivery` base; GET `/merchant` (LLSD accept, follows
  ≤ 3 redirects; 200/404/503 = merchant/not/not migrated); JSON `/listings`, `/listing/{id}`,
  `/associate_inventory/{id}` with `{"listing":{...}}`; an empty PUT reply → wait 5 s and refetch.
- **RezMultipleAttachmentsFromInv:** point | 0x80 to add, bare to replace; links resolve to base items; ≤ 5 attachments
  per request, four-row packets repeating `TotalObjects` (`llattachmentsmgr.cpp:143-235`).
- **AvatarAppearance:** tolerate a missing AppearanceData block and version 0; drop null attachment ids; publish peer
  appearances from neighbour circuits too.
- **Serving xfers:** 1000-byte chunks (7680 with big packets), little-endian size at the start of packet 0, EOF bit,
  one unconfirmed packet at a time, resend after 3 s, `LL_ERR_TCP_TIMEOUT` after > 10 retries; raw terrain upload via
  estate `terrain upload filename` (`llxfer.cpp:186-359`, `llxfermanager.cpp`).
- **UpdateTaskInventory masks** are normalized by the simulator (`LLPermissions::fix`/`fixFairUse`): everyone loses
  Modify; a nonzero next-owner mask gains Move.
- **Legacy asset upload:** asset id = MD5(transaction UUID bytes + **secure** session UUID bytes, the login's
  `secure_session_id`; hashing the plain session id makes `AssetUploadComplete` never match, verified live
  2026-12-18); `AssetUploadRequest` (Low 333) inlines data when `size + 100 < 1200`, otherwise serves it by xfer on
  request; `AssetUploadComplete` (UUID, S8 type, success) (`llviewerassetstorage.cpp:141-257`). A ~1.3 KB wearable
  (xfer path) completes in ~4 s on Ahern.
- **Wearable save:** the asset text is `LLWearable::exportStream` (version 22, permissions and sale_info blocks, `type`,
  every param of the type in id order with `terse_F32_to_string` weights, every local texture slot of the type). Store
  it with the legacy upload (body part 13, clothing 5), then AIS PATCH the item with `hash_id` = transaction id (and
  `name`). Save As creates the item with `CreateInventoryItem` (inv type 18, subtype = wearable type) from the
  transaction id. The bake service only rebuilds for a new COF version: the viewer re-links the item, and rewriting the
  COF links unchanged also bumps the version before `UpdateAvatarAppearance` (`llpaneleditwearable.cpp:1087-1144`,
  `llagentwearables.cpp:310-430,877-892`). A new wearable (`createWearable`, llagentwearables.cpp:1573-1621) is the same
  upload plus `CreateInventoryItem` in the type's system folder (Body Parts 13 / Clothing 5) with next-owner mask
  `getNextOwnerPerms("Wearables")`, by default MOVE|COPY|MODIFY|TRANSFER = 0x8E000; verified live 2026-12-18.
- **Wear on arrival** (buy contents): the first `BulkUpdateInventory` after arming records its transaction id; InvType
  18 rows in it are worn (replace). InvType is at byte 156 in both message forms.
- **Task insertion** of any item type: the simulator assigns a new task item UUID; accept copy normalization.
- **Gesture activation** deactivates active gestures sharing a non-empty trigger or the same key (≠ 0xFF) + mask.
- **GameControlData (High 33, Zerocoded, unreliable)** replaces the deprecated GameControlInput (High 32). Its body is AgentData(agent, session, Packet U8 wrapping, ActionMode U8: 0 avatar, 1 mouselook, 2 flycam, 3 captive, 4 cursor), then Axes (S16, up to 6 canonical), Buttons (U32), ModeAxes (S16: 5 avatar/mouselook/captive, 6 cursor, 7 flycam) and ModeButtons (U32). The server zeroes anything not packed, so trailing zeros and zero masks are omitted. The viewer sends only where SimulatorFeatures `GameControlEnabled` is true (Ahern advertises it, 2026-12-18). Resends wait 100 ms, then four times longer each time; changes go out after at most one simulator frame, capped at 45 Hz (`message_template.msg:9302-9534`, `llappviewer.cpp:1369-1426,5446-5453`, `llgamecontrol.cpp:550-600,4060-4081`).

## Terrain and volume decoding (renderer)

- **LayerData** (`patch_code.cpp:231-405`, `llbitpack.h:141-183`): header quant_wbits 8, dc_offset 32, range 16, patch
  id 10 bits. `bitUnpack` fills output bytes low byte first: the 10-bit id is `low8 | (high2 << 8)`, and coefficient
  magnitudes with `wbits = (quant_wbits & 0xf) + 2 > 8` are `low8 | next << 8` — not a contiguous big-endian run.
- **IDCT** (`patch_idct.cpp`): column pass unscaled; the line pass applies `2/patchSize` once.
- **Neighbour terrain:** child circuits stream LayerData too; offset patches by `(source − current) / patchSize` using
  handle metres (X high, Y low 32 bits).
- **Returning to a region:** the simulator does not resend land LayerData to an agent that comes back (Cordova to Dore
  to Cordova, 2026-12-19: only wind/cloud layers arrived). The official viewer keeps the departed region's surface
  until `DisableSimulator` (`llworld.cpp:1206-1216`) and reuses it (`:150-176`), so the client must cache patches per
  region. Destination land can also stream before region entry completes.
- **Terrain textures:** `TerrainDetail0..3` from the handshake; texture scale `1/RenderTerrainScale` (12 m); layer
  blend `(height + twiddle − start) × 4 / range` with noise frequencies 0.0452/m and 0.2032/m, amplitudes 6.5/2.25
  doubled (`llvlcomposition.cpp:494-555`).
- **Flexible path** curve 0x80 is an open line until simulated (`llvolume.cpp:1979-1986`).
- **Profiles** (`llvolume.cpp:460-985`): small n-gons scaled (square √2/2, triangle 0.5), square starts at −135°,
  triangle at 0°; half-circle from π to 2π radius 0.5. Flat-profile texture repeats ×4 (square) and ×3 (triangle).
- **Sculpts** (`llvolume.cpp:3170-3322,6972-7130`): RGB → [−0.5, 0.5]; invert 0x40, mirror 0x80; topology 1–4 =
  sphere/torus/plane/cylinder.
- **Mesh assets:** LOD blocks by header offset (`Position`, `Normal`, `TexCoord0`, `TriangleList`), deprecated
  `<? LLSD/Binary ?>` header accepted; mirror reflects X and normals, invert flips normals, each reverses winding.
  Skin: zlib LLSD `joint_names`, `inverse_bind_matrix` (16 row-major floats), optional `bind_shape_matrix`; `Weights`
  = (joint byte, LE u16) pairs, ≤ 4, 0xFF terminator, clamp 0.001–0.999 and normalize; unknown joints → `mPelvis`
  (`llmodel.cpp:1562-1695`, `llskinningutil.cpp:134-292`).
