# Parcels, regions, map and simulator-status UDP parity audit

Viewer root: `D:\libs\viewer`, revision `8d33f671515dbc14cc15b10038c5afe21be0a99d` (read-only).
Library root: `C:\Users\Nop\source\repos\LibFopSLop`. Paths below are repo-relative; the per-message
notes in `docs/audit/parcels-regions.json` carry the implementable detail.

Scope: source-to-source trace of the LLUDP send construction or registered handler and the state it
applies. Rendering and UI-only effects are excluded; wire fields, optional blocks, request routing,
state readback, filtering, follow-up requests and error paths are included. Template/prehash
declarations are not treated as evidence; every row cites the viewer send site or registered handler.

Summary: **33 messages audited, 13 FULL, 20 deficient.**

| Message | Viewer path/symbol | Library path | Deficiencies or FULL |
|---|---|---|---|
| `ParcelInfoRequest` | Send `LLRemoteParcelInfoProcessor::sendParcelInfoRequest indra/newview/llremoteparcelrequest.cpp:161-181` (0.5 s dedupe `:163-170`, observers by ParcelID `:108-139`); callers e.g. `llfloaterscriptlimits.cpp:343`, `llfloaterworldmap.cpp:343` | Codec `LibFopSLop.Protocol/Wire/SimMessages.ParcelInfo.cs:20-25`; API `LibFopSLop.Client/ParcelClient.cs:175-211`; generic zero-code send `LibFopSLop.Client/ClientSession.Objects.cs:52-55` | Missing: Unencoded template sent through the zero-code path; repeat requests are not coalesced and concurrent callers fail. |
| `ParcelInfoReply` | Registration `indra/newview/llstartup.cpp:3114`; handler `indra/newview/llremoteparcelrequest.cpp:85-159` (pending removal by ParcelID `:108-112`, observers keyed by ParcelID `:119-139`) | Dispatch `LibFopSLop.Client/ClientSession.cs:700-702`; parser `LibFopSLop.Protocol/Wire/SimMessages.ParcelInfo.cs:27-74`; completion `LibFopSLop.Client/ParcelClient.cs:228-234` | Missing: reply is not correlated to the requested ParcelID. |
| `ParcelPropertiesRequest` | Send selected rectangle `indra/newview/llviewerparcelmgr.cpp:549-561`; hover rectangle `:1487-1500`; sequence ids `indra/llinventory/llparcel.h:91-95` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Parcels.cs:34-46`; API `LibFopSLop.Client/ParcelClient.cs:95-131` | Missing: active-circuit-only destination; no hover variant; by-id variant separate. |
| `ParcelProperties` | Registration `indra/newview/llstartup.cpp:3053`; handler `indra/newview/llviewerparcelmgr.cpp:1545-2127` (NO_DATA `:1595-1603`, routing `:1605-1639`, fields `:1641-1690`, extra fields in `LLParcel::unpackMessage indra/llinventory/llparcel.cpp:549-633`, access-list/dwell follow-ups `:1872-1885`); template UDPDeprecated `scripts/messages/message_template.msg:4501` | Dispatch `LibFopSLop.Client/ClientSession.cs:700-702`; parser `LibFopSLop.Protocol/Wire/SimMessages.Parcels.cs:74-146`; state `LibFopSLop.Client/ParcelClient.cs:212-245` | Missing: RequestResult ignored, no sequence routing, many viewer-read fields dropped, no access-list/dwell follow-ups. |
| `ParcelPropertiesRequestByID` | Send `LLViewerParcelMgr::selectCollisionParcel indra/newview/llviewerparcelmgr.cpp:455-471` (reachable from `indra/newview/lltoolpie.cpp:248`) | Absent from `LibFopSLop.Protocol/Wire/Packet.cs` and `LibFopSLop.Protocol/Wire/SimMessages.Parcels.cs` | Missing: whole message. |
| `ParcelDwellRequest` | Send `indra/newview/llviewerparcelmgr.cpp:983-1004`; auto-send after selected properties `:1881-1885` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Parcels.cs:48-55`; API `LibFopSLop.Client/ParcelClient.cs:133-168` | Missing: active-circuit-only destination; Unencoded sent through the zero-code path. |
| `ParcelDwellReply` | Registration `indra/newview/llstartup.cpp:3055`; handler `indra/newview/llviewerparcelmgr.cpp:2131-2150` (LocalID guard `:2145-2149`) | Parser `LibFopSLop.Protocol/Wire/SimMessages.Parcels.cs:57-72`; completion `LibFopSLop.Client/ParcelClient.cs:236-241` | Missing: no LocalID correlation. |
| `ParcelOverlay` | Registration `indra/newview/llstartup.cpp:3052`; handler `indra/newview/llviewerparcelmgr.cpp:1508-1542` (size check `:1519-1526`, uncompress `:1540`); uncompress `indra/newview/llviewerparceloverlay.cpp:435-446`; ownership queries `indra/newview/llviewerregion.cpp:2217-2236,3699-3703` | Absent from `LibFopSLop.Protocol/Wire/Packet.cs`; no overlay state | Missing: whole handler and per-region overlay/ownership state. |
| `ParcelObjectOwnersRequest` | Send `indra/newview/llfloaterland.cpp:1562-1591` | Absent from `LibFopSLop.Protocol/Wire/Packet.cs` | Missing: whole message. |
| `ParcelObjectOwnersReply` | Registration `indra/newview/llstartup.cpp:3125`; handler `indra/newview/llfloaterland.cpp:1594-1686`; template UDPDeprecated `scripts/messages/message_template.msg:1201` | Absent from `LibFopSLop.Protocol/Wire/Packet.cs` | Missing: whole handler. |
| `EstateCovenantRequest` | Send `indra/newview/llfloaterbuyland.cpp:559-567`; `indra/newview/llfloaterland.cpp:3072-3083` | Codec `LibFopSLop.Protocol/Wire/SimMessages.EstateAndScripts.cs:16-19`; API `LibFopSLop.Client/ClientSession.EstateAndScripts.cs:22-43` | FULL. |
| `EstateCovenantReply` | Registration `indra/newview/llstartup.cpp:3118`; handler `indra/newview/llviewermessage.cpp:6815-6903` (covenant asset transfer `:6869-6882`; `indra/llmessage/llassetstorage.cpp:695-793`; `indra/llmessage/lltransfermanager.cpp:972-999`) | Parser `LibFopSLop.Protocol/Wire/SimMessages.EstateAndScripts.cs:21-36`; dispatch `LibFopSLop.Client/ClientSession.EstateAndScripts.cs:45-54`; only inventory-source TransferRequest encoder `LibFopSLop.Protocol/Wire/SimMessages.Transfers.cs:24-51` | Missing: the ET_Covenant asset transfer that fetches the covenant text. |
| `EstateOwnerMessage` | Sends `indra/newview/llfloaterregioninfo.cpp:855-886` plus methods at `:1085,1112,1152,1227,1300,1372,1400,1419,1437,2007-2026,2130-2169,2274,2415,2616,3211`; `indra/newview/llregioninfomodel.cpp:212-227`; `indra/newview/llestateinfomodel.cpp:189-216`; `indra/newview/llfloatergodtools.cpp:879-899`; reply handler `llfloaterregioninfo.cpp:306-308,382-411` | Absent from `LibFopSLop.Protocol/Wire/Packet.cs` | Missing: whole message and reply dispatch. |
| `GodlikeMessage` | Sends `indra/newview/llselectmgr.cpp:2997-3020`; `indra/newview/llviewermenu.cpp:4949-4970`; `indra/newview/llfloatergodtools.cpp:1276-1296`; `indra/newview/llfloatertelehub.cpp:164-222` | Absent from `LibFopSLop.Protocol/Wire/Packet.cs` | Missing: whole message (also the only TelehubInfo trigger). |
| `MapNameRequest` | Send `LLWorldMapMessage::sendNamedRegionRequest indra/newview/llworldmapmessage.cpp:75-91`; reply via `processMapBlockReply :155-247` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Map.cs:17-28`; API `LibFopSLop.Client/ClientSession.Map.cs:9-70`; zero-code exclusion `LibFopSLop.Client/ClientSession.Objects.cs:52-53` | FULL. |
| `MapBlockRequest` | Send `indra/newview/llworldmapmessage.cpp:108-152`; callers `indra/newview/llworldmap.cpp:681`, `llfloaterworldmap.cpp:842`, `lllandmarkactions.cpp:364,387`, `llpanelteleporthistory.cpp:574` | Absent from `LibFopSLop.Protocol/Wire/Packet.cs`; only MapNameRequest at `LibFopSLop.Protocol/Wire/SimMessages.Map.cs:17-28` | Missing: whole message. |
| `MapBlockReply` | Registration `indra/newview/llstartup.cpp:3108`; handler `indra/newview/llworldmapmessage.cpp:155-247` | Parser `LibFopSLop.Protocol/Wire/SimMessages.Map.cs:30-64`; dispatch `LibFopSLop.Client/ClientSession.Map.cs:72-81`; consumer `ClientSession.Map.cs:9-70` | FULL. |
| `MapItemRequest` | Send `indra/newview/llworldmapmessage.cpp:55-73` (Flags `:64`) | Codec `LibFopSLop.Protocol/Wire/SimMessages.Map.cs:69-80`; API `LibFopSLop.Client/ClientSession.RegionExtras.cs:107-139` | Missing: AgentData.Flags is 0 instead of LAYER_FLAG=2. |
| `MapItemReply` | Registration `indra/newview/llstartup.cpp:3109`; handler `indra/newview/llworldmapmessage.cpp:250-274` | Parser `LibFopSLop.Protocol/Wire/SimMessages.Map.cs:82-124`; dispatch `LibFopSLop.Client/ClientSession.RegionExtras.cs:157-170` | FULL. |
| `RegionHandleRequest` | Send/cache/coalesce `LLLandmark::requestRegionHandle indra/llinventory/lllandmark.cpp:214-262,246-252`; null short-circuit `:220-229` | Codec `LibFopSLop.Protocol/Wire/SimMessages.RegionExtras.cs:123-128`; API `LibFopSLop.Client/ClientSession.RegionExtras.cs:71-100` | Missing: no cache or coalescing; null region id rejected. |
| `RegionIDAndHandleReply` | Registration `indra/llinventory/lllandmark.cpp:210`; handler `:280-306` (ten-minute cache `:284-290`, callback fan-out `:294-305`) | Parser `LibFopSLop.Protocol/Wire/SimMessages.RegionExtras.cs:130-143`; dispatch `LibFopSLop.Client/ClientSession.RegionExtras.cs:144-155` | FULL. |
| `RequestRegionInfo` | Send `LLFloaterRegionInfo::requestRegionInfo indra/newview/llfloaterregioninfo.cpp:358-379`; `LLFloaterGodTools::sendRegionInfoRequest llfloatergodtools.cpp:347-360` | Codec `LibFopSLop.Protocol/Wire/SimMessages.RegionDiagnostics.cs:62-65`; API `LibFopSLop.Client/DiagnosticsClient.cs:65-99` | Missing: Unencoded sent through the zero-code path. |
| `RegionInfo` | Registration `indra/newview/llstartup.cpp:3003`; dispatch `LLViewerRegion::processRegionInfo indra/newview/llviewerregion.cpp:1067-1075`; applied state `LLFloaterGodTools::processRegionInfo llfloatergodtools.cpp:207-344`; `LLRegionInfoModel::update llregioninfomodel.cpp:138-206` | Parser `LibFopSLop.Protocol/Wire/SimMessages.RegionDiagnostics.cs:67-154`; dispatch `LibFopSLop.Client/DiagnosticsClient.cs:101-112` | Missing: applied region state (flags, access, water height, billable factor, name). |
| `RegionInfo5` | Optional variable block of RegionInfo `scripts/messages/message_template.msg:3030-3041`; read `indra/newview/llfloatergodtools.cpp:251-272`, `llfloaterregioninfo.cpp:487-508`, `llregioninfomodel.cpp:176-192` | Parser `LibFopSLop.Protocol/Wire/SimMessages.RegionDiagnostics.cs:156-185`; fields `SimRegionInfo :17-24` | FULL (block, not a standalone message; all seven fields parsed). |
| `SimStats` | Registration `indra/newview/llstartup.cpp:3000`; handler `indra/newview/llviewermessage.cpp:3940-3996` (applied state `:3969-3996`) | Parser `LibFopSLop.Protocol/Wire/SimMessages.RegionDiagnostics.cs:273-306`; dispatch `LibFopSLop.Client/DiagnosticsClient.cs:113-116` | Missing: applied region flags, max tasks and no-fly behavior. |
| `SimulatorViewerTimeMessage` | Registration `indra/newview/llstartup.cpp:3007`; handler `indra/newview/llviewermessage.cpp:3728-3756` (world clock `LLWorld::setSpaceTimeUSec llworld.cpp:1060-1065`; sun fields ignored) | Parser `LibFopSLop.Protocol/Wire/SimMessages.RegionDiagnostics.cs:308-325`; dispatch `LibFopSLop.Client/DiagnosticsClient.cs:117-120` | FULL: all fields parsed and retained. |
| `EconomyData` | Registration `indra/newview/llstartup.cpp:3002`; handler `indra/newview/llviewermessage.cpp:5512-5515` (logs only, applies nothing) | Parser `LibFopSLop.Protocol/Wire/SimMessages.RegionExtras.cs:38-69`; dispatch `LibFopSLop.Client/ClientSession.RegionExtras.cs:172-180` | FULL. |
| `TelehubInfo` | Registration only while the telehub floater is open `indra/newview/llfloatertelehub.cpp:56-89`; handler `:225-278`; request is a GodlikeMessage `:164-167` | Parser `LibFopSLop.Protocol/Wire/SimMessages.RegionExtras.cs:71-102`; dispatch `LibFopSLop.Client/ClientSession.RegionExtras.cs:181-194` | FULL for the handler; the request path is missing under GodlikeMessage. |
| `CoarseLocationUpdate` | Registration `indra/newview/llstartup.cpp:3037`; UDP handler `LLWorld::processCoarseUpdate indra/newview/llworld.cpp:845-852` to `LLViewerRegion::updateCoarseLocations llviewerregion.cpp:2330-2397`; HTTP node `llviewerregion.cpp:2239-2326` | Parser `LibFopSLop.Protocol/Wire/SimMessages.CoarseLocation.cs:11-66`; state `LibFopSLop.Client/ClientSession.CoarseLocation.cs:14-23` | Missing: legacy no-AgentData form rejected; tracked-target position dropped. |
| `FeatureDisabled` | Registration `indra/newview/llstartup.cpp:3133`; handler `process_feature_disabled_message indra/newview/llviewermessage.cpp:6992-7006` | Parser `LibFopSLop.Protocol/Wire/SimMessages.RegionExtras.cs:104-118`; dispatch `LibFopSLop.Client/ClientSession.RegionExtras.cs:195-202` | FULL. |
| `HealthMessage` | Registration `indra/newview/llstartup.cpp:3001`; handler `process_health_message indra/newview/llviewermessage.cpp:3927-3938` (status-bar consumer) | Parser `LibFopSLop.Protocol/Wire/SimMessages.SimStatus.cs:15-26`; dispatch `LibFopSLop.Client/ClientSession.RegionExtras.cs:231-240` | FULL. |
| `ViewerFrozenMessage` | Registration `indra/newview/llstartup.cpp:3018`; handler `process_frozen_message indra/newview/llviewermessage.cpp:5493-5509` (both branches empty) | Parser `LibFopSLop.Protocol/Wire/SimMessages.SimStatus.cs:66-77`; dispatch `LibFopSLop.Client/ClientSession.RegionExtras.cs:252-261` | FULL. |
| `MeanCollisionAlert` | Registration `indra/newview/llstartup.cpp:3017`; handler `process_mean_collision_alert_message indra/newview/llviewermessage.cpp:5434-5491` | Parser `LibFopSLop.Protocol/Wire/SimMessages.SimStatus.cs:32-63`; dispatch `LibFopSLop.Client/ClientSession.RegionExtras.cs:242-250` | FULL: the viewer's deduplicated bump list is UI-only. |

## Lifecycle and capability notes

- `ParcelProperties` and `ParcelObjectOwnersReply` are `UDPDeprecated` in
  `scripts/messages/message_template.msg:4501,1201`. The viewer still registers their handlers
  (`indra/newview/llstartup.cpp:3053,3125`) and still sends `ParcelPropertiesRequest`, so both remain
  current behavior; no EventQueueGet or capability replacement exists in this revision.
- `ParcelInfoRequest`/`ParcelInfoReply` are the current parcel-metadata path. The viewer resolves a
  parcel id from a position through the `RemoteParcelRequest` capability
  (`indra/newview/llremoteparcelrequest.cpp:183-245`); the library implements that capability
  (`LibFopSLop.Protocol/Http/GridHttp.RegionReads.cs:18-46`,
  `LibFopSLop.Client/ClientSession.RegionReads.cs:10-18`), so the capability side is not a gap.
- `CoarseLocationUpdate` also has an HTTP message node `/message/CoarseLocationUpdate`
  (`indra/newview/llviewerregion.cpp:2239-2326`) in addition to the UDP handler; the library only
  parses the UDP datagram.
- `RegionInfo5` and `CombatSettings` are variable blocks inside `RegionInfo`, not standalone messages.
- All other audited messages in this batch are `NotDeprecated` in the template.

## Biggest gaps

1. **Whole message families missing:** `EstateOwnerMessage` and `GodlikeMessage` (all estate/god
   writes, plus the only request for `TelehubInfo`), `ParcelOverlay`,
   `ParcelObjectOwnersRequest`/`ParcelObjectOwnersReply`, `MapBlockRequest`, and
   `ParcelPropertiesRequestByID` have no message id, codec or workflow in the library.
2. **The old parcel-properties path is conflated:** `ParcelProperties` ignores `RequestResult` and
   sequence routing, overwrites one `CurrentParcel` for selected/hover/collision/agent replies, drops
   many viewer-read fields (selection counts, auction/claim data, AABB, sim-wide prims, environment
   block) and does not trigger the viewer's access-list/dwell follow-ups.
3. **Applied region state is missing:** `RegionInfo` and `SimStats` are parsed and surfaced but the
   viewer's `setRegionFlags`/`setSimAccess`/`setWaterHeight`/`setBillableFactor`/`setMaxTasks` and
   no-fly transition are never applied, so `CurrentRegion` keeps stale handshake values.
4. **Reply correlation and sequencing:** `ParcelInfoReply` and `ParcelDwellReply` are not matched to
   the replied parcel/local id, and `RegionHandleRequest` has no ten-minute cache, no null-region
   short circuit and rejects concurrent waiters instead of coalescing them.
5. **Wire-format mismatches:** the three Unencoded request templates
   (`ParcelInfoRequest`, `ParcelDwellRequest`, `RequestRegionInfo`) are routed through the generic
   zero-code send path, and `MapItemRequest` sends `AgentData.Flags = 0` instead of `LAYER_FLAG = 2`.
6. **Missing covenant data:** `EstateCovenantReply` stops at the metadata fields and never performs
   the viewer's ET_Covenant asset transfer, so the covenant notecard text cannot be read.
7. **Coarse locations:** the legacy AgentData-less form is rejected and the tracked-target position is
   discarded.
