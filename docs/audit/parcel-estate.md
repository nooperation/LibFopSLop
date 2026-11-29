# Parcel, estate and god UDP parity audit

Viewer root: `D:\libs\viewer`, revision `8d33f671515dbc14cc15b10038c5afe21be0a99d` (read-only).
Library root: `C:\Users\Nop\source\repos\LibFopSLop`. Paths below are repo-relative; the per-message
notes in `docs/audit/parcel-estate.json` carry the implementable detail.

Scope: source-to-source trace of the LLUDP send construction or registered handler and the state it
applies. Rendering and UI-only effects are excluded; wire fields, optional blocks, request routing,
state readback, validation, permissions and target-region behavior are included. Template/prehash
declarations are not treated as evidence; every row cites the viewer send site or registered handler.

Summary: **32 messages audited, 0 FULL, 32 deficient.** Every message in this batch is absent from
`LibFopSLop.Protocol/Wire/Packet.cs` (no `MessageId`) and from the codec/session/feature code. The
library's parcel feature is read-only (`LibFopSLop.Client/ParcelClient.cs:11`), and it has no
estate/god message, god-level or moderation model; the only adjacent state is the read-only
handshake `IsEstateManager` flag (`LibFopSLop.Protocol/Wire/SimMessages.cs:8-25`). Messages that
require god or estate-manager authority are source-traced but were not exercised with unauthorized
action; their protocol absence is still recorded. Library-state note: the shared checkout was
changing during this audit (an inbound `KickUser` handler and a message-encoding table were added);
the absence scan and this report were rechecked against that tree. Inbound `KickUser` is a distinct
message from `GodKickUser`.

| Message | Dir | Viewer send/handler and applied behavior | Capability replacement | Library trace | Verdict |
|---|---|---|---|---|---|
| `ParcelAccessListRequest` | send | `LLViewerParcelMgr::sendParcelAccessListRequest indra/newview/llviewerparcelmgr.cpp:940-979` (clears requested local lists `:949-968`; sends Flags/LocalID to the selection region host `:971-979`; called on selection `:1878`) | None | Absent from `LibFopSLop.Protocol/Wire/Packet.cs:3-260`; no access-list state; read-only `LibFopSLop.Client/ParcelClient.cs:11`, `LibFopSLop.Protocol/Wire/SimMessages.Parcels.cs:34-54` | Missing: whole request, local clearing, flags and region target |
| `ParcelAccessListReply` | handler | Registration `indra/newview/llstartup.cpp:3054`; handler `indra/newview/llviewerparcelmgr.cpp:2083-2129` (LocalID guard `:2100-2104`; access/ban/experience unpack `:2110-2127`; `indra/llinventory/llparcel.cpp:662-705`) | None | Absent from `Packet.cs:3-260`; dispatch has only ParcelProperties/Dwell/ParcelInfo `LibFopSLop.Client/ClientSession.cs:700-701`; no entry lists | Missing: decode, LocalID guard, list readback and observability |
| `ParcelAccessListUpdate` | send | `indra/newview/llviewerparcelmgr.cpp:2153-2244` (Flags/LocalID/TransactionID/SequenceID/Sections `:2206-2214`; MTU batching `:2227-2244`; empty null List row `:2219-2223`); auction reset `indra/llfloaterauction.cpp:399-425` | None | Absent from `Packet.cs:3-260`; read-only parcel layer `ParcelClient.cs:11`; no access/ban/experience entry state | Missing: whole update, batching, transaction/sequence and selection-region host |
| `ParcelBuy` | send | Setup host/price/area `indra/newview/llviewerparcelmgr.cpp:1155-1204`; send `:1227-1258` (GroupID, IsGroupOwned, RemoveContribution, LocalID, Final=true; Price/Area; stored host) | None | Absent from `Packet.cs:3-260`; no buy state or API `ParcelClient.cs:11`, `SimMessages.Parcels.cs:8-25` | Missing: whole purchase, Final/remove-contribution branches and deferred host |
| `ParcelBuyPass` | send | `indra/newview/llviewerparcelmgr.cpp:2609-2624` (AgentData + ParcelData.LocalID to selection region) | None | Absent from `Packet.cs:3-260`; only read-only pass price/hours `SimMessages.Parcels.cs:9-10` | Missing: whole pass-purchase message and target host |
| `ParcelClaim` | send | Setup validates one-region claim and stores region-local bounds/host `indra/newview/llviewerparcelmgr.cpp:1155-1204`; send `:1231-1258` (West/South/East/North, Final) | None | Absent from `Packet.cs:3-260`; no claim operation or region-span check `ParcelClient.cs:11` | Missing: whole claim, same-region validation and target host |
| `ParcelDeedToGroup` | send | `indra/newview/llviewerparcelmgr.cpp:1268-1296` (null-group rejection `:1279-1283`; GroupID/LocalID; region host) | None | Absent from `Packet.cs:3-260`; group ownership is read-only `SimMessages.Parcels.cs:8-9` | Missing: whole deed, group validation and readback |
| `ParcelDivide` | send | `indra/newview/llviewerparcelmgr.cpp:2414-2465` (partial-selection check `:2414-2428`; bounds to region at selection center `:2442-2465`) | None | Absent from `Packet.cs:3-260`; no geometry/write state `ParcelClient.cs:11` | Missing: whole divide, selection-border validation and region-center target |
| `ParcelGodForceOwner` | send | `indra/newview/llviewerparcelmgr.cpp:1007-1070` (same-region check `:1027-1037`; owner/local-id/region-host payload `:1041-1045`; delayed callback sends OwnerID/LocalID) | None | Absent from `Packet.cs:3-260`; no god state or deferred host `ParcelClient.cs:11` | Missing: whole god write, same-region check, deferred target and permission |
| `ParcelGodMarkAsContent` | send | `indra/newview/llviewerparcelmgr.cpp:1075-1096` (ParcelData.LocalID to region from selection) | None | Absent from `Packet.cs:3-260`; no content-marking or god state | Missing: whole god write, region target and permission |
| `ParcelJoin` | send | `indra/newview/llviewerparcelmgr.cpp:2471-2528` (partial/multi-owner checks `:2471-2488`; bounds to region at selection center `:2505-2528`) | None | Absent from `Packet.cs:3-260`; no join state | Missing: whole join, multi-owner validation and region-center target |
| `ParcelMediaCommandMessage` | handler | Registered by `LLViewerParcelMedia` `indra/newview/llviewerparcelmedia.cpp:53`; handler `:320-388` reads CommandBlock(Flags,Command,Time) and applies STOP/PAUSE/PLAY/LOOP/UNLOAD/TIME to the agent parcel | None; `ParcelNavigateMedia` is a separate outbound navigation cap | Absent from `Packet.cs:3-260`; no handler `ClientSession.cs:700-701`; parcel record has only MediaUrl/MediaId `SimMessages.Parcels.cs:8-14` | Missing: decode/event and command state; playback itself is UI out of scope |
| `ParcelMediaUpdate` | handler | Registered at `indra/newview/llviewerparcelmedia.cpp:54`; handler `:390-440` reads MediaID/URL/AutoScale plus DataBlockExtended type/loop/width/height, updates the agent parcel and restarts media | None | Absent from `Packet.cs:3-260`; no handler; parcel record lacks MediaType/AutoScale/Loop/Width/Height `SimMessages.Parcels.cs:8-14` | Missing: decode/update event and media-state readback |
| `ParcelReclaim` | send | `indra/newview/llviewerparcelmgr.cpp:2578-2593` (requires another owner and agent owning the region `:2582-2586`; LocalID to selection region host `:2587-2593`) | None | Absent from `Packet.cs:3-260`; no reclaim or region-owner check `ParcelClient.cs:11` | Missing: whole reclaim, permission guard and target host |
| `ParcelRelease` | send | `indra/newview/llviewerparcelmgr.cpp:1099-1129` (LocalID to selection region; deselect after send `:1129`) | None | Absent from `Packet.cs:3-260`; no release or selection clearing `ParcelClient.cs:11` | Missing: whole release, post-send deselect and ownership readback |
| `ParcelReturnObjects` | send | Land shape `indra/newview/llfloaterland.cpp:1383-1422` (TaskIDs + OwnerIDs; permissions `:1333-1348`; callers `:1444-1518`); Top Objects `indra/newview/llfloatertopobjects.cpp:365-387` (LocalID=-1, RT_NONE, MTU batches); Script Limits `indra/newview/llfloaterscriptlimits.cpp:868-890` (RT_LIST) | None | Absent from `Packet.cs:3-260`; no return types, id lists, batching or land-power model `ParcelClient.cs:11` | Missing: whole message in all three shapes and moderation permissions |
| `ParcelSelectObjects` | send | `indra/newview/llfloaterland.cpp:173-213` (clears highlights; ParcelData.LocalID/ReturnType; ReturnIDs or null row); callers `:1545-1811` | None | Absent from `Packet.cs:3-260`; no ParcelSelectObjects-specific reply/selection state (generic object properties `ClientSession.cs:744-746`) | Missing: whole select request, ReturnIDs and highlight state |
| `ParcelSetOtherCleanTime` | send | `indra/newview/llfloaterland.cpp:1365-1380` (LocalID/OtherCleanTime; permission gating `:1333-1348`; caller `:1860`); auction 5-minute reset `indra/newview/llfloaterauction.cpp:379-387` | None | Absent from `Packet.cs:3-260`; only reads OtherCleanTime `SimMessages.Parcels.cs:9,106,142` | Missing: whole setter, region target and return-power branch |
| `ParcelPropertiesUpdate` | send | `indra/newview/llviewerparcelmgr.cpp:1350-1388` (region by parcel id; capability POST with binary-LLSD flags + packMessage `:1360-1372`; UDP fallback LocalID/Flags + packMessage `:1376-1388`); fields `indra/llinventory/llparcel.cpp:488-546`; binary encoding `indra/llcommon/llsdutil.cpp:51-59`; partial auction bodies `indra/llfloaterauction.cpp:302-373,481-505` | `ParcelPropertiesUpdate` preferred; UDP fallback | Capability name seed-only `LibFopSLop.Protocol/Http/RegionCapabilities.cs:40`; generic raw capability `CapabilitiesClient.cs:27-36`; read-only parcel record `SimMessages.Parcels.cs:8-25` | Missing: typed capability/UDP writer, partial bodies, encoding and fallback |
| `ModifyLand` | send | `indra/newview/lltoolbrush.cpp:173-190` (point) and `:311-346` (selection): AgentData, ModifyBlock(Action/BrushSize/Seconds/Height), ParcelData bounds/local-id, ModifyBlockExtended brush, unreliable per affected region; terraform checks `:366-385,673-697` | None; `ModifyRegion` is PBR terrain material, not this brush path | Absent from `Packet.cs:3-260`; no terrain action/bounds or fanout `ParcelClient.cs:11` | Missing: whole message, LocalID=-1/selected branch, permissions and unreliable fanout |
| `LandStatRequest` | send | `indra/newview/llfloatertopobjects.cpp:445-462` (ReportType/RequestFlags/Filter/ParcelLocalID=0; active region host) | None | Absent from `Packet.cs:3-260`; no request/reply or report rows | Missing: whole request and the LandStatReply readback (`llstartup.cpp:3128`, `llfloatertopobjects.cpp:121-235`) |
| `SimWideDeletes` | send | `indra/newview/llfloatergodtools.cpp:1359-1369` (TargetID/Flags; active region); confirmations/flags `:1080-1147` | None | Absent from `Packet.cs:3-260`; no god/moderation model | Missing: whole god delete and permission/readback |
| `UndoLand` | send | `indra/newview/lltoolbrush.cpp:642-652` (AgentData only; unreliable to each affected region) | None | Absent from `Packet.cs:3-260`; no affected-region/undo state | Missing: whole undo and per-region routing |
| `EstateOwnerMessage` | send+handler | Send `indra/newview/llfloaterregioninfo.cpp:855-885` plus methods `:1085-1448,2007-2169`; `indra/newview/llestateinfomodel.cpp:121-224`; `indra/newview/llfloatergodtools.cpp:888-899`; handler only while Region Info floater exists `llfloaterregioninfo.cpp:306-310,382-413` (invoice check `:403-407`; dispatch `:410`; model update `:3004-3029`) | `EstateChangeInfo` commit (UDP fallback) and `EstateAccess` read; estate writes remain UDP | Absent from `Packet.cs:3-260`; only EstateCovenantReply exists `SimMessages.EstateAndScripts.cs:15-34`, `ClientSession.EstateAndScripts.cs:22-53`, plus the read-only handshake `IsEstateManager` flag `SimMessages.cs:8-25`; estate caps seed-only `RegionCapabilities.cs:31-32` | Missing: envelope, dispatch, estate writes, capability paths and permission gate |
| `GodlikeMessage` | send | `indra/newview/llfloatergodtools.cpp:1276-1294`; `indra/newview/llselectmgr.cpp:2997-3021` (god/estate choice and root-object region fanout); `indra/newview/llfloatertelehub.cpp:193-221`; `indra/newview/llviewermenu.cpp:4934-4970` | None | Absent from `Packet.cs:3-260`; no method/fanout or god state; viewer registers no handler | Missing: whole god envelope, methods, root-object fanout and permission |
| `GodUpdateRegionInfo` | send | `indra/newview/llfloatergodtools.cpp:363-396` (godlike + matching current host `:370-376`; RegionInfo fields + RegionInfo2 flags; active region `:395`) | None | Absent from `Packet.cs:3-260`; no region write model or god state | Missing: whole god region update and host guard |
| `GrantGodlikePowers` | handler | Registration `indra/newview/llstartup.cpp:3075`; handler `indra/newview/llviewermenu.cpp:4515-4531` (agent/session validation; GrantData.GodLevel; set_god_level `:4463-4491`) | None | Absent from `Packet.cs:3-260`; inbound KickUser is handled separately `ClientSession.cs:756-762`; no god level | Missing: decode, validation, god-level state and side effects |
| `RequestGodlikePowers` | send | `indra/newview/llagent.cpp:4706-4732` (Godlike true/false, null Token; active region via `:1203-1215`) | None | Absent from `Packet.cs:3-260`; no enter/leave or grant correlation | Missing: whole request, token and active-region target |
| `GodKickUser` | send | `indra/newview/llavataractions.cpp:1366-1390` (default kick), `:1454-1491` (freeze/unfreeze); UserInfo + KickFlags/Reason; active region | None | Absent from `Packet.cs:3-260`; inbound KickUser is a separate message `ClientSession.cs:756-762`; no KickFlags or god state | Missing: whole god kick and moderation permission |
| `EjectUser` | send | Avatar actions `indra/newview/llavataractions.cpp:1414-1453` (flags 0/1; active region); menu `indra/newview/llviewermenu.cpp:3958-4006` (avatar region host; flags 0/1) | None | Absent from `Packet.cs:3-260`; no ban/eject state; UsesBanList is read-only `SimMessages.Parcels.cs:21` | Missing: whole eject, flag variants, avatar-region target and permission |
| `FreezeUser` | send | Avatar actions `indra/newview/llavataractions.cpp:1387-1411` (flag bit 0 = unfreeze; active region); menu `indra/newview/llviewermenu.cpp:3856-3882` (avatar region host) | None | Absent from `Packet.cs:3-260`; ViewerFrozenMessage is parsed separately `ClientSession.RegionExtras.cs:252-261` | Missing: whole freeze/unfreeze request and moderation permission |
| `Error` | send+handler | Registration `indra/llmessage/message.cpp:3199`; handler `:2688-2705` reads Code/Token/ID/System/Message and logs sender; generic builder `:2834-2882` (full Message packed; binary Data dropped if the template-flavor payload reaches Ethernet MTU) has no viewer call site | None | Absent from `Packet.cs:3-260`; inbound alerts/KickUser handled `ClientSession.cs:748-762`, `SimMessages.Alerts.cs:9-90`; no Error; unknown ids counted `ClientSession.cs:514-517` | Missing: whole decode/log event and sender association; builder not ported |

## Capability and lifecycle notes

- **`ParcelPropertiesUpdate` is the only parcel write with a capability path in this batch.** It is
  preferred when granted and falls back to UDP. The capability body is a partial LLSD map: `flags`
  and `parcel_flags` are 4-byte big-endian binary LLSD (`indra/llcommon/llsdutil.cpp:51-59`), and the
  auction floater posts partial reset/sell bodies (`indra/llfloaterauction.cpp:302-373,481-505`).
  The library requests the capability name but has no typed writer (`LibFopSLop.Protocol/Http/RegionCapabilities.cs:40`);
  its generic capability API sends raw bytes only (`LibFopSLop.Client/CapabilitiesClient.cs:27-36`).
- **`EstateOwnerMessage` is only partly superseded.** Estate-info commit prefers the
  `EstateChangeInfo` capability and falls back to the deprecated `estatechangeinfo` UDP method sent
  unreliably through `LLAgent::sendMessage` (`indra/newview/llestateinfomodel.cpp:58-66,121-224`,
  `indra/newview/llagent.cpp:1185-1195`); the `EstateAccess` capability is used to
  read estate access lists (`indra/newview/llfloaterregioninfo.cpp:4118-4185`). Estate writes such as
  `estateaccessdelta`, `setregioninfo`, `restart`, `terrain` and `kickestate` remain UDP
  (`indra/newview/llfloaterregioninfo.cpp:1227,1372,1437,2169,2274,4084-4107`).
- **The estate reply handler is conditional:** it is installed only when the Region Info floater is
  constructed, and the reply must match the pending invoice (`indra/newview/llfloaterregioninfo.cpp:306-310,382-413`).
- **No capability replaces** the access-list messages, buy/claim/deed/divide/join/release/reclaim,
  media messages, `ModifyLand`/`UndoLand`, `LandStatRequest`, `SimWideDeletes`,
  `GodlikeMessage`, `GodUpdateRegionInfo`, `GodKickUser`, `EjectUser`, `FreezeUser` or `Error`.
  `ParcelNavigateMedia` is a separate outbound navigation POST, not a replacement for
  `ParcelMediaCommandMessage`/`ParcelMediaUpdate` (`indra/newview/llviewerparcelmedia.cpp:451-475`);
  `ModifyRegion` is PBR terrain material, not the classic `ModifyLand` brush path
  (`indra/newview/llpbrterrainfeatures.cpp:36-80`).
- **Encoding:** `UndoLand`, `SimWideDeletes`, `GodKickUser`, `EjectUser`, `FreezeUser`,
  `ParcelBuyPass`, `ParcelDeedToGroup`, `ParcelReclaim`, `ParcelJoin`, `ParcelDivide`,
  `ParcelRelease`, `ParcelGodMarkAsContent`, `RequestGodlikePowers`, `GrantGodlikePowers`,
  `ParcelMediaCommandMessage`, `ParcelMediaUpdate` and `LandStatRequest` are Unencoded in the
  template and must not be routed through the zero-code path
  (`scripts/messages/message_template.msg:1545,2706,3830,3855,3873,4746,4762,4777,4819,4840,4860,5142,5765,5783,9044,9057,9077`).
  `ParcelAccessListReply`, `GrantGodlikePowers`, `ParcelMediaCommandMessage` and
  `ParcelMediaUpdate` are Trusted (`scripts/messages/message_template.msg:4935,5783,9044,9057`).
- **God/estate actions are source-traced only.** No unauthorized god or estate action was attempted.
  `ParcelGodForceOwner`, `ParcelGodMarkAsContent`, `SimWideDeletes`, `GodlikeMessage`,
  `GodUpdateRegionInfo`, `RequestGodlikePowers` and `GodKickUser` require authorized god
  authority; `ParcelReclaim` requires region ownership and `EstateOwnerMessage` requires estate
  manager/god authority. Their protocol absence is still a source-parity gap.

## Biggest gaps

1. **The parcel write/management family is entirely missing.** Buy, buy-pass, claim, deed, divide,
   join, release, reclaim, god force-owner, god mark-as-content, access-list update, properties
   update, return objects, select objects, clean-time, `ModifyLand` and `UndoLand` have no message
   id, codec or API. The library parcel layer is read-only (`LibFopSLop.Client/ParcelClient.cs:11`).
2. **Access-list state and semantics are absent.** There is no request/reply/update path, no
   access/ban/allowed-experience/blocked-experience entries, no LocalID guard, no
   transaction/sequence/Sections/MTU batching and no optimistic local clearing.
3. **The estate/god envelope and moderation family is absent.** `EstateOwnerMessage`,
   `GodlikeMessage`, `GodUpdateRegionInfo`, `GrantGodlikePowers`, `RequestGodlikePowers`,
   `SimWideDeletes`, `GodKickUser`, `EjectUser` and `FreezeUser` have no codec, handler, god-level
   state or permission model; only the read-only handshake `IsEstateManager` flag exists
   (`LibFopSLop.Protocol/Wire/SimMessages.cs:8-25`). The `EstateChangeInfo`/`EstateAccess`
   capability names are requested but unused.
4. **Target-region routing is missing throughout.** The viewer addresses the selection region,
   parcel region, captured buy/force-owner host, avatar region, active region, or every affected
   terrain region; the library has only active-circuit parcel reads and no region-scoped write
   routing.
5. **Reply correlation and readback are missing.** `ParcelAccessListReply` has no decoder or
   LocalID guard, `LandStatReply` has no parser/report rows, the estate method dispatcher has no
   invoice validation, and `Error` has no code/token/system/message event.
6. **Parcel media and error paths are unhandled.** `ParcelMediaCommandMessage` and
   `ParcelMediaUpdate` are dropped, and the parcel record omits media type/auto-scale/loop/dimensions;
   `Error` is only counted as an unknown datagram.
