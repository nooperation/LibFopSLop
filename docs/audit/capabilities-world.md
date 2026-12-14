# World HTTP capability audit

Target: `LibFopSLop` against the official Second Life viewer checkout `D:\libs\viewer`, revision
`8d33f671515dbc14cc15b10038c5afe21be0a99d`. Date: 2026-11-28. This is a source-to-source parity
audit only; no library or test code was changed and no live requests were made.

Scope: the 26 seed-list capabilities named in the task, their viewer consumers (URL lookup, HTTP
method, request and response keys, retry/error branches, applied state) and the corresponding
library paths. Rendering- and UI-only effects are out of scope. The generic
`CapabilitiesClient.SendAsync` escape hatch is not treated as an implementation: it can issue an
arbitrary request, but it has no typed body, response parsing, validation, readback or state.

## Summary

| Verdict | Count |
|---|---:|
| Fully implemented | 2 |
| Deficient (`Missing`) | 24 |
| — of which recommended out-of-scope (unused, estate/god-only or rendering/UI-only) | 11 |
| — in-scope deficiencies | 13 |

Fully implemented: `LandResources`, `ResourceCostSelected`.

| Capability | Verdict | Scope note |
|---|---|---|
| EventQueueGet | Missing | in scope |
| SimulatorFeatures | Missing | in scope |
| ExtEnvironment | Missing | in scope |
| EnvironmentSettings | Missing | in scope (legacy fallback) |
| EstateAccess | Missing | estate-only, out of scope |
| ParcelPropertiesUpdate | Missing | in scope, fixture-blocked |
| RemoteParcelRequest | Missing | in scope |
| LandResources | Fully implemented | — |
| LSLSyntax | Missing | in scope |
| ScriptDefinitions | Missing | in scope |
| GetObjectCost | Missing | in scope |
| GetObjectPhysicsData | Missing | in scope |
| ResourceCostSelected | Fully implemented | — |
| ModifyMaterialParams | Fully implemented | editor UI still missing |
| ObjectMedia | Missing | in scope |
| ObjectMediaNavigate | Missing | in scope |
| ExperienceQuery | Missing | rendering-only consumer, out of scope |
| StartGroupProposal | Missing | unused in viewer, out of scope |
| GroupProposalBallot | Missing | unused in viewer, out of scope |
| MapLayer | Missing | unused in viewer, out of scope |
| MapLayerGod | Missing | unused in viewer, out of scope |
| RegionObjects | Missing | pathfinding UI, out of scope |
| RegionSchedule | Missing | estate-manager UI, out of scope |
| DispatchRegionInfo | Missing | estate-manager/god, out of scope |
| ModifyRegion | Missing | rendering-only, out of scope |
| EstateChangeInfo | Missing | estate-only, out of scope |

## Biggest gaps

1. **Thirteen names are seed-only with no typed implementation at all** (they appear only in
   `RegionCapabilities.cs`): `EstateAccess`, `EnvironmentSettings`, `ExperienceQuery`,
   `StartGroupProposal`, `GroupProposalBallot`, `MapLayer`, `MapLayerGod`,
   `ParcelPropertiesUpdate`, `RegionObjects`, `RegionSchedule`, `DispatchRegionInfo`,
   `ModifyRegion` and `EstateChangeInfo`. Eleven of these are recommended out-of-scope;
   `EnvironmentSettings` is a legacy fallback and `ParcelPropertiesUpdate` is fixture-blocked.
   Four names (`StartGroupProposal`, `GroupProposalBallot`, `MapLayer`, `MapLayerGod`) are not
   consumed by the current viewer at all.
2. **ExtEnvironment is read-only.** The viewer's environment update (PUT) and reset (DELETE) paths
   with `parcelid`/`trackno`, the write body and the `success`/`message` branches are absent, so a
   headless client cannot edit or reset region/parcel environments.
3. **EventQueueGet is single-region and has a different failure model.** The viewer runs an
   `LLEventPoll` per region, retries to 15 with 1+3n s backoff and force-disconnects only on a
   stalled main region; the library polls only the active region, stops after 3 failures (or
   immediately on 401/403/410), never sends `done=true`, and drops events without a `body`.
4. **PBR material editing UI is missing.** `ModifyMaterialParams` itself is implemented: the
   library sends `asset_id` and batched entries (255 per request), treats HTTP 200
   `{success:false}` as `ModifyMaterialParamsRejected`, and reads the override stream back. What
   remains is the editor surface (face PBR tab, typed override writer, base-material assignment and
   the official override sentinel/epsilon encoding). Live override broadcasts require a face that
   already has a render material asset; the earlier accepted-but-unobserved result was a missing
   base asset, not a transport bug.
5. **SimulatorFeatures is an incomplete, current-region-only document.** `LSLSyntaxId`,
   `LuaScriptsEnabled` and `AnimatedObjects.AnimatedObjectMaxTris` are not parsed, and only the
   active region has a feature document; the viewer requests and applies one per region.
6. **ObjectMedia/ObjectMediaNavigate target the active region** instead of the object's region, do
   not retry HTTP 503, do not bounce a face on permission-denied 8002/transport failure, and send
   `object_id` as an LLSD string where the viewer sends an LLSD UUID.
7. **LSL syntax metadata is fetched without the viewer's gating.** The viewer requires
   `llsd-lsl-syntax-version == 2`, prefers `ScriptDefinitions` when granted, fetches only when
   `SimulatorFeatures.LSLSyntaxId` changes, caches per syntax id and keeps the defaults on a
   malformed `files` map; the library does none of those.
8. **Object cost/physics error detail and failure state are lost.** The viewer logs
   `error.message`/`error.identifier` and marks each requested id as failed; the library throws a
   generic code and silently skips missing rows.
9. **RemoteParcelRequest is limited to the current region.** The viewer targets the selected/remote
   region's capability URL and sends a region handle derived from the target global position; the
   library always uses the active region's grants and login handle.
10. **ParcelPropertiesUpdate has no write API.** The viewer's parcel property body (including
    4-byte binary flag fields) and its auction reset/sell partial bodies are unrepresented; this
    needs an authorized editable-parcel fixture before it can be tested safely.

## Detailed findings

### EventQueueGet — Missing

- Only the active region is polled: the viewer creates one `LLEventPoll` for every region's
  EventQueueGet grant (`llviewerregion.cpp:3418-3423`) and dispatches that region's events; the
  library has a single region queue context (`ClientSession.Capabilities.cs:192-226`) and neighbour
  links carry UDP traffic only (`ClientSession.NeighborRegions.cs:71-86`).
- Retry/terminal policy diverges: the viewer retries non-404 failures up to 15 times with 1+3n s
  backoff and force-disconnects only for the main region after exhaustion
  (`lleventpoll.cpp:96-99,291-352`); the library gives up after 3 failures or on 401/403/410 and
  only emits a diagnostic (`ClientSession.Capabilities.cs:256-274,300-315`).
- The request always sends `done=false` (`GridHttp.Capabilities.cs:168`); the viewer sends its
  live `done` state on a graceful stop (`lleventpoll.cpp:206-207`).
- An event entry without a `body` key is counted malformed and dropped
  (`GridHttp.Capabilities.cs:180-190`); the viewer dispatches that message with an undefined body
  (`lleventpoll.cpp:380-451`).

### SimulatorFeatures — Missing

- Fields consumed by the viewer are absent from the typed record: `LSLSyntaxId`
  (`llsyntaxid.cpp:45,99-104`), `LuaScriptsEnabled` (`llpreviewscript.cpp:147-152`,
  `llviewermenu.cpp:8601-8610`, `llpanelcontents.cpp:151-158`, `llviewerinventory.cpp:1788-1800`)
  and `AnimatedObjects.AnimatedObjectMaxTris` (`llviewerobject.cpp:4140-4152`);
  `SimulatorFeatures.cs:4-22` exposes none of them.
- Only the active region's document is fetched (`ClientSession.Capabilities.cs:25,59-105,208-209`);
  the viewer requests and stores features per region (`llviewerregion.cpp:3428-3431,2402-2425`) and
  object/script consumers read the object's region features (`llpreviewscript.cpp:140-150`).
- Retry behavior differs: the viewer makes up to 30 attempts on any HTTP failure
  (`llviewerregion.cpp:99,539-612`); the library makes 3 attempts and backs off only for
  transport/408/5xx (`ClientSession.Capabilities.cs:74-104`).

### ExtEnvironment — Missing

- Read-only: the library implements GET with optional `?parcelid=` only
  (`GridHttp.Capabilities.cs:134-163`, `ClientSession.Environment.cs:24-61`); the viewer also PUTs
  `environment.day_length`, `day_offset`, `track_altitudes`, `day_cycle`, `day_asset`, `day_name`
  and `flags` with `parcelid`/`trackno` (`llenvironment.cpp:2025-2135`) and DELETEs by
  `parcelid`/`trackno` (`llenvironment.cpp:2141-2210`), checking `success`/`message`
  (`llenvironment.cpp:2109-2120,2182-2205`).
- Parsed state is incomplete: `day_hash` and `day_names` are not read and `is_default` defaults
  false instead of the viewer's true (`EnvironmentSettings.cs:10-25,32-58`;
  `llenvironment.cpp:2230-2270`).
- Day length/offset defaults differ when `day_cycle` is absent or incomplete: the viewer uses -1 or
  the current region values (`llenvironment.cpp:2244-2256`); the library uses 0
  (`EnvironmentSettings.cs:49-50`).

### EnvironmentSettings — Missing

- No request or parse path exists; the name appears only in the seed list
  (`RegionCapabilities.cs:31`). The viewer's legacy branch GETs the cap, reads the `content` array,
  rejects a stale `content[0].regionID`, extracts legacy settings and falls back to the default day
  when the cap is missing or HTTP fails (`llwlhandlers.cpp:75-145`), invoked from
  `llenvironment.cpp:1871-1889` only when ExtEnvironment is absent.
- Only the raw `Capabilities.SendAsync` escape hatch can issue the request; there is no typed
  response, region-identity check or fallback state.

### EstateAccess — Missing (recommend out-of-scope)

- Not implemented; seed-only at `RegionCapabilities.cs:31`. The only viewer consumer is estate
  access management, which GETs the cap and parses `AllowedAgents`/`BannedAgents` rows with `id`,
  `last_login_date`, `ban_date` and `banning_id` (`llfloaterregioninfo.cpp:4116-4200`).
- Estate-owner/manager-only UI; recommend out-of-scope.

### ParcelPropertiesUpdate — Missing

- No parcel write API exists; `ParcelClient` is read-only (`ParcelClient.cs:12-83,95-211`) and the
  name is seed-only (`RegionCapabilities.cs:40`). The viewer POSTs `flags` plus the
  `LLParcel::packMessage(LLSD&)` fields (`llviewerparcelmgr.cpp:1349-1395`; `llparcel.cpp:510-546`)
  and partial bodies for auction reset/sell (`llfloaterauction.cpp:303-373,481-505`).
- `flags` and `parcel_flags` are 4-byte binary LLSD (`llsdutil.cpp:51-59`), not integers, so a
  typed port must match that encoding.
- Requires parcel-modify rights; fixture-blocked until an authorized editable-parcel test with
  server readback exists.

### RemoteParcelRequest — Missing

- Only current-region lookups are possible: `GetParcelIdAsync` always uses the active region's
  grants, `_regionId` and the login region handle (`ClientSession.RegionReads.cs:10-17`), while the
  viewer posts to the target/selection region's cap URL with the target `region_id` and a
  `region_handle` derived from the target global position (`llremoteparcelrequest.cpp:199-243`;
  callers `llfloaterworldmap.cpp:727`, `llpanellandmarks.cpp:1114`, `llpanelplaceinfo.cpp:156`,
  `llfloaterscriptlimits.cpp:702`).
- The viewer suppresses duplicate parcel requests within 0.5 s
  (`llremoteparcelrequest.cpp:169-176`); the library has no dedup or in-flight tracking.

### LandResources — Fully implemented

The request (`POST` with `parcel_id`), the `ScriptResourceSummary`/`ScriptResourceDetails` response
keys and the follow-up absolute-document GET are present (`GridHttp.RegionReads.cs:61-93`,
`ClientSession.RegionReads.cs:21-38`, consumed from `llfloaterscriptlimits.cpp:159-219`). The
library intentionally accepts only absolute HTTPS document URLs (`GridHttp.RegionReads.cs:163-171`,
tested in `RegionReadsTests.cs:44-79`); the viewer would attempt any URL the capability returned.
That hardening is not a protocol deficiency for production HTTPS regions. The summary/details
document schemas are returned raw rather than typed; the viewer parses them only for UI text.

### LSLSyntax — Missing

- The viewer rejects documents whose `llsd-lsl-syntax-version` is not exactly 2
  (`llsyntaxid.cpp:52,459-480`); the library only requires an integer version and accepts any value
  (`GridHttp.RegionReads.cs:109-123`).
- Fetch gating and caching are not modeled: the viewer fetches only when
  `SimulatorFeatures.LSLSyntaxId` changes and caches definitions per syntax id
  (`llsyntaxid.cpp:90-135,150-180`); `SimulatorFeatures` has no LSLSyntaxId
  (`SimulatorFeatures.cs:4-22`) and `GetLslSyntaxAsync` fetches unconditionally
  (`ClientSession.RegionReads.cs:60-67`).
- In-flight de-duplication per syntax id is absent (`llsyntaxid.cpp:190-196`).

### ScriptDefinitions — Missing

- Capability preference and fetch gating are not modeled: the viewer uses ScriptDefinitions only
  when granted and when `SimulatorFeatures.LSLSyntaxId` is present/changed, otherwise it uses
  LSLSyntax (`llsyntaxid.cpp:99-116,150-180`); the library exposes independent unconditional calls
  (`ScriptsClient.cs:67-76`) and does not parse LSLSyntaxId (`SimulatorFeatures.cs:4-22`).
- A response without a `files` map is treated as malformed and abortive
  (`GridHttp.RegionReads.cs:142-148`); the viewer warns, keeps the current/default definitions and
  still publishes the syntax change (`llsyntaxid.cpp:331-345`).
- Non-binary file values are rejected (`GridHttp.RegionReads.cs:150-159`); the viewer accepts
  binary or XML/string payloads and serializes each accordingly
  (`llsyntaxid.cpp:293-326,380-407`).
- No per-syntax-id cache or in-flight de-duplication (`llsyntaxid.cpp:265-273`).

### GetObjectCost — Missing

- The application error branch drops the error body: the viewer logs
  `error.message`/`error.identifier` and reports every requested id as failed
  (`llviewerobjectlist.cpp:1096-1108`); the library throws a generic
  `ObjectCostRequestRejected` without reading the map (`GridHttp.ObjectMetrics.cs:33-36`).
- A requested id missing from the answer is silently skipped (`GridHttp.ObjectMetrics.cs:41-44`);
  the viewer calls `onObjectCostFetchFailure` for that id (`llviewerobjectlist.cpp:1133-1139`).

### GetObjectPhysicsData — Missing

- One object per request: the viewer batches up to `MAX_CONCURRENT_PHYSICS_REQUESTS` (256) ids
  (`llviewerobjectlist.cpp:91,1179-1210`); `GetObjectPhysicsAsync` posts a one-element array
  (`GridHttp.ObjectPhysics.cs:9-26`, `ClientSession.ObjectPhysics.cs:9-24`).
- The application error branch drops `error.message`/`error.identifier` and reports every id
  failed (`llviewerobjectlist.cpp:1222-1234`); the library throws a generic
  `ObjectPhysicsRequestRejected` (`GridHttp.ObjectPhysics.cs:21-24`).
- The viewer only reads density/friction/restitution/gravity when `Density` is present and defaults
  missing values to 0 (`llviewerobjectlist.cpp:1250-1263`); the library returns nullable fields per
  key and rejects non-finite values (`GridHttp.ObjectPhysics.cs:28-55`). The stricter validation is
  not a missing field, but it changes the readback shape.

### ResourceCostSelected — Fully implemented

The request key (`selected_roots` or `selected_prims`), the object-id array and the `selected`
response keys `physics`, `streaming` and `simulation` match the viewer
(`GridHttp.ObjectMetrics.cs:57-79`, `ClientSession.ObjectMetrics.cs:18-25`,
`llaccountingcostmanager.cpp:55-160`, `llfloaterobjectweights.cpp:447-455`). The viewer's
`httpResults["success"]` check is the adapter's transport status, which the library enforces by
throwing on non-2xx.

### ModifyMaterialParams — Fully implemented (editor UI missing)

- `asset_id` application is supported (`ClientSession.ObjectMaterials.cs:88-120`) and validated
  like `llgltfmateriallist.cpp:112-118`.
- HTTP 200 `{success:false, message}` raises `ModifyMaterialParamsRejected`
  (`ClientSession.ObjectMaterials.cs:140-184`), matching `llgltfmateriallist.cpp:738-748`.
- Batched updates chunk at the viewer's 255-entry limit (`ClientSession.ObjectMaterials.cs:47-85`).
- Remaining: the face editor/typed override writer and base-material assignment. Overrides are only
  broadcast for faces with an existing render material asset; our accepted-but-unobserved live test
  lacked one.

### ObjectMedia — Missing

- Uses the active region only (`ClientSession.ObjectMedia.cs:21-30`); the viewer resolves
  ObjectMedia from the object's own region (`llmediadataclient.cpp:501-505`,
  `llvovolume.cpp:193-194`).
- No 503 retry: the viewer retries up to 4 attempts at 5 s intervals
  (`llmediadataclient.cpp:83-84,620-645`); the library fails immediately
  (`GridHttp.ObjectMedia.cs:75-108`).
- `object_id` is serialized as an LLSD string (`GridHttp.ObjectMedia.cs:53,65`); the viewer sends
  an LLSD UUID (`llmediadataclient.cpp:872-879,898-914`).

### ObjectMediaNavigate — Missing

- Uses the active region only (`ClientSession.ObjectMedia.cs:93-109`); the viewer resolves
  ObjectMediaNavigate from the object's region (`llmediadataclient.cpp:501-505`,
  `llvovolume.cpp:193-194`).
- No 503 retry and no failure bounce: the viewer retries 503 up to 4 times and bounces the face on
  any other transport failure (`llmediadataclient.cpp:83-84,620-645,1100-1121`); the library throws
  without applying the bounce (`ClientSession.ObjectMedia.cs:103-120`).
- Permission-denied error code 8002 is not distinguished (`llmediadataclient.h:392`,
  `llmediadataclient.cpp:1064-1093`); the library collapses every error map into
  `ObjectMediaNavigateRejected` (`GridHttp.ObjectMedia.cs:101-105`).
- `object_id` is an LLSD string rather than UUID (`GridHttp.ObjectMedia.cs:51-56`; viewer
  `llmediadataclient.cpp:1049-1055`).

### ExperienceQuery — Missing (recommend out-of-scope)

- Not implemented; seed-only at `RegionCapabilities.cs:36`. The viewer GETs
  `?parcelid=<id>&experiences=<uuid,...>` and reads the `experiences` UUID-to-boolean map, clearing
  injected environment settings for false entries (`llenvironment.cpp:3375-3437`).
- The only consumer is environment injection (rendering state); recommend out-of-scope. Raw
  `Capabilities.SendAsync` could issue the request but there is no parsing.

### StartGroupProposal — Missing (unused; out-of-scope)

The name is only appended to the seed request (`llviewerregion.cpp:3341`;
`RegionCapabilities.cs:44`) and also names a UDP LLSD template (`message.xml:590`); there is no
capability URL lookup or HTTP consumer in `indra/newview`. Recommend out-of-scope.

### GroupProposalBallot — Missing (unused; out-of-scope)

Seed-only (`llviewerregion.cpp:3302`; `RegionCapabilities.cs:37`) and a UDP LLSD template
(`message.xml:606`); no capability URL lookup or HTTP consumer. Recommend out-of-scope.

### MapLayer — Missing (unused; out-of-scope)

Seed-only (`llviewerregion.cpp:3306`; `RegionCapabilities.cs:38`); no capability URL lookup or HTTP
consumer. Map-layer reads use the separate UDP MapItemRequest path
(`ClientSession.RegionExtras.cs:103-139`). Recommend out-of-scope.

### MapLayerGod — Missing (unused; out-of-scope)

Seed-only (`llviewerregion.cpp:3307`; `RegionCapabilities.cs:38`); no capability URL lookup or HTTP
consumer. Recommend out-of-scope.

### RegionObjects — Missing (recommend out-of-scope)

- Not implemented; seed-only at `RegionCapabilities.cs:41`. The viewer GETs the object linkset
  list through RegionObjects and parses it into `LLPathfindingLinksetList`
  (`llpathfindingmanager.cpp:62,236-291,596-620`); edits are sent through the separate
  ObjectNavMeshProperties capability (`llpathfindingmanager.cpp:299-330`).
- The consumer is the pathfinding linkset view (UI/visualization); recommend out-of-scope. Raw
  `Capabilities.SendAsync` only otherwise.

### RegionSchedule — Missing (recommend out-of-scope)

- Not implemented; seed-only at `RegionCapabilities.cs:41`. The viewer GETs the schedule and parses
  `restart.type`, `restart.days` and `restart.time`
  (`llfloaterregionrestartschedule.cpp:264-355`), then POSTs `restart` to save
  (`llfloaterregionrestartschedule.cpp:109-193,373-397`).
- Estate-manager/region-owner UI; recommend out-of-scope.

### DispatchRegionInfo — Missing (recommend out-of-scope)

- Not implemented; seed-only at `RegionCapabilities.cs:31`. The viewer POSTs region flags
  (`block_terraform`, `block_fly`, `block_fly_over`, `allow_land_resell`, `agent_limit`,
  `prim_bonus`, `sim_access`, `restrict_pushobject`, `allow_parcel_changes`,
  `block_parcel_search`) from `llfloaterregioninfo.cpp:1167-1206` and combat fields
  (`allow_damage`, `combat_flags`, `combat_on_death`, `combat_dps_throttle`, `combat_hps_rate`,
  `combat_invuln_time`, `combat_damage_limit`) from `llfloatercombatsettings.cpp:158-180`.
- Estate-manager/god region settings; recommend out-of-scope.

### ModifyRegion — Missing (recommend out-of-scope)

- Not implemented; seed-only at `RegionCapabilities.cs:38`. The viewer GETs
  `{success,message,overrides[]}` and POSTs `{overrides[]}` for PBR terrain materials
  (`llpbrterrainfeatures.cpp:46-197`), triggered on region handshake
  (`llviewerregion.cpp:3172-3185`).
- The result only drives PBR terrain rendering; recommend out-of-scope.

### EstateChangeInfo — Missing (recommend out-of-scope)

- Not implemented; seed-only at `RegionCapabilities.cs:31`. The viewer POSTs `estate_name`,
  `sun_hour`, the estate flags and `invoice`, and checks only the HTTP status
  (`llestateinfomodel.cpp:120-165`).
- Estate-owner-only UI; recommend out-of-scope.

## Notes

- All library paths are relative to `C:\Users\Nop\source\repos\LibFopSLop`; all viewer paths are
  relative to `D:\libs\viewer`.
- A capability grant, an HTTP 200 or a raw `Capabilities.SendAsync` call is not treated as an
  implementation. Only typed request construction, response parsing and the viewer-relevant
  branches count.
- No test changes were made for this audit. Existing deterministic tests cover the request/response
  shapes that are implemented; they do not cover the gaps listed above.
