# Parity audit ledger

Last updated: 2026-11-29.

Target: observable behavior equivalent to the official Second Life viewer for in-scope headless
features — wire format, request sequencing, state changes, events, errors and cleanup. Rendering,
visual playback and UI are not in scope, but protocol behavior that affects a headless client is.

Reference checkout: `D:\libs\viewer`, revision
`8d33f671515dbc14cc15b10038c5afe21be0a99d` (no local modifications on 2026-11-29). The checkout is
read-only and is not a build or runtime dependency.

Labels used below are deliberate and separate implementation status from evidence:

- `UNREVIEWED` — no completed source-to-library trace in this ledger.
- `SOURCE-TRACED` — viewer and library paths traced, but no deterministic or live proof yet.
- `PARTIAL` — some branches, fields, directions or side effects are missing.
- `OFFLINE-VERIFIED` — deterministic tests cover the stated behavior; no network was used.
- `LIVE-VERIFIED (scenario)` — a dated, bounded production-grid run observed the named scenario
  and its cleanup. One scenario does not verify every branch.
- `LIVE-HISTORICAL` — a previous session reported a live result that has not been rerun here. It
  is a lead, not current evidence.
- `LIVE-BLOCKED` — the viewer/library path is known but a safe or necessary live fixture is absent.
- `OUT OF SCOPE` — current viewer behavior is rendering/UI-only or otherwise outside this client.

An ACK, a successful send, a timeout or a single region is never treated as feature confirmation.
Historical live results in `README.md` and the protocol notes remain leads until rerun.

## Session baseline (2026-11-28)

- `dotnet build LibFopSLop.slnx`: succeeded (0 errors; existing nullable warnings in live checks).
- `dotnet test LibFopSLop.slnx`: 669 passed, 0 failed, 0 skipped after all code changes in this
  session.
- `--bots 2` live baseline: both accounts entered `Sandbox Island` (handle
  `1090715535008512`), both logouts were `PeerConfirmed`, result `Passed`.
- `--bots 2 --feature object-camera`: `Passed` after the camera fixture correction described
  below; object removal was confirmed by both bots and both logouts were peer-confirmed.
- `--bots 2 --feature objects`: `Passed`; the cube's creation, ownership, name and description
  were read back by both bots, removal was confirmed by both, and both logouts were
  peer-confirmed.
- `--bots 2 --feature teleport-remote`: failed as expected at `TeleportTimeout`. A diagnostic
  wait confirmed the self appearance (COF 27619, six attachments) and `AgentUpdate` keepalive
  before three destination attempts, all of which received only `TeleportStart`. The owner's
  logout returned `TimedOut` after the third stuck teleport; the observer was `PeerConfirmed`.
  This is an open cleanup/session-state issue, not a passing live result.
- Viewer checkout revision and clean status were verified as stated above.

## Coverage audit loop (started 2026-11-28)

`docs/udp-message-coverage.md` is now deficiency-only. Its notes are either exactly
`Fully implemented.` or a list of what is missing/blocked; `AUDIT PENDING` is explicitly not a
completeness claim. The reviewed notes live in `docs/coverage-deficiencies.json`, not in prose
descriptions of behavior that already exists. `docs/coverage-todos.md` is generated from the same
data and is the working queue for the implementation loop. Out-of-scope and confirmed
no-current-viewer-path messages stay visible in the matrix but are excluded from the queue.

The current audit covers the 309 viewer-evidenced messages and the 118 seed capabilities. A
message is marked `Fully implemented.` only after tracing the viewer send/handler and the
corresponding library codec/session/feature path. Deficiencies carry concrete viewer and library
file/line evidence. This is source-only audit work; no live grid run was made for this phase.

Known cross-cutting status after the first implementation pass:

- Zero-coding is now template-driven: `ReliableCircuit` reads a generated `MessageEncoding` table
  from the viewer template and ignores caller preferences. A unit test proves an Unencoded message
  cannot be forced to compress and a Zerocoded message compresses regardless of the caller flag.
- Neighbour circuits now forward object updates and script/IM traffic, and object-addressed
  pay-price, spin, script-running/reset, sit and object-buy messages route to the observed object's
  region. Remaining object-command paths (transform, permissions, task inventory, and similar)
  still use the active circuit and stay in the queue.
- Downloaded server mute entries now participate in the same chat/IM/script/LoadURL mute predicate
  as local mutes, and can be removed without having been added in this session. A persistent
  on-disk mute cache and the viewer's `UseCachedMuteList` reload remain missing.

## Ledger

| Feature / scenario | Viewer revision + paths/symbols | Library/API status | Offline evidence | Current live evidence | Gap / blocker / next action |
|---|---|---|---|---|---|
| Login, seed grant, circuit ACK, handshake, movement readiness | `8d33f67151`; `llstartup.cpp` login/init and handshake registration; `llviewermessage.cpp` `process_region_handshake`; `send_complete_agent_movement` | Implemented in `ClientSession`; startup publishes `ConnectionStage` milestones and `RegionEnteredEvent` | `PublicApiGatesChatOnPeerConfirmationsAndMaintainsTheIdleCircuit`, `StartupCancellationIsolatesASeedCompletionFromTheNextConnection`; full suite green | `LIVE-VERIFIED (two-bot baseline)`: both bots reached `RegionEntered` in Sandbox Island | No gap found in this pass. UI/login continuations, MFA and non-password flows remain out of scope. |
| Reliable circuit: ACK, retransmit, ping/idle, duplicate handling | `8d33f67151`; `llmessage` reliable packet and ping paths; template ACK/ping bodies | `ReliableCircuit` (256-packet window, three retries, bounded ACK/output queues) | Session idle-ping/ACK tests plus circuit framing tests; full suite green | `LIVE-VERIFIED (indirect baseline)`: startup ACKs and pings kept both sessions alive through logout | No protocol divergence found. A production load/soak test is still absent. |
| Capability seed list, grants and 404/410 refresh | `8d33f67151`; `llviewerregion.cpp:3020-3369` capability names; `setSeedCapability`/`requestBaseCapabilitiesCoro` at `:3371-3408` | `RegionCapabilities.ViewerSeedNames`; refresh retries the seed once, coalesces concurrent failures, publishes refreshed/failed events | Seed-list diff (2026-11-28): all 116 viewer names are requested; the client adds `InventoryAPIv3` and `LibraryAPIv3`. `ExpiredCapabilityRefreshesTheSeedAndRetries`, `FailedSeedRefreshPublishesDiagnosticsAndPreservesTheError` | `LIVE-HISTORICAL`: prior session listed 112 granted names; not rerun this session | Base list is aligned. The generated coverage still tracks 52 out-of-scope/tracked names; do not infer support from a grant. |
| Region promotion: `CrossedRegion`/`TeleportFinish`, new seed, event queue and state reset | `8d33f67151`; `llviewermessage.cpp:3155-3210`, `:2807-2951`; `llviewerregion.cpp:3371-3408` clears caps/event poll | Fixed this session: promotion now clears the old grants/poll, starts a new seed request, ignores stale poll batches/failures and stale refresh results, resets circuit-scoped tracking (including avatar-animation/attachment packet-sequence tables, which restart with the new circuit) and self-appearance gates, and reports a failed promoted seed instead of logging out | `CrossedRegionPromotesToTheNewSimulator` now asserts a second seed request, a fresh `/poll`, and a lower-sequence `AvatarAnimation` after promotion; `TeleportStartIsReportedAndTeleportFinishPromotesTheRegion`; suite green | `LIVE-BLOCKED`: 2026-11-28 rerun confirmed the self appearance (COF 27619, six attachments) and kept sending `AgentUpdate`, but three destinations still received only `TeleportStart` (flags 16) and no handoff. Appearance/bake and `AgentUpdate` cadence are rejected as the prerequisite. The owner's logout timed out after the third stuck teleport; observer logout was peer-confirmed. | Investigate a client-hosted HTTP handoff endpoint or a grid-side failure; do not retry until the owner's session state is confirmed. Border crossing by walking is untested. |
| Event queue: poll, ACK, duplicate batch, terminal failure | `8d33f67151`; `LLEventPoll` consumers; event queue grants in `llviewerregion.cpp` | Implemented in `ClientSession.Capabilities.cs`; stale-region batches can no longer mark a new region ready or stop its queue | Display-name/queue tests and full suite; promotion test now observes a new poll | `LIVE-HISTORICAL`: prior feature runs used event-queue-backed workflows; baseline did not assert a batch | Add a baseline event-queue readiness assertion if future work depends on it. |
| Logout and teardown | `8d33f67151`; viewer logout request/reply path | `BeginLogout` waits for an own-agent `LogoutReply`; `DisconnectAsync` reports `PeerConfirmed`/`TimedOut`/`TransportClosed`; sessions close neighbours and capabilities | `MissingLogoutReplyTimesOutUnderSimulatedTime`; full suite green | `LIVE-VERIFIED (two-bot baseline and camera runs)`: every logout was `PeerConfirmed` | No gap found. An immediate process kill remains out of the client's control and is documented. |
| Owned object lifecycle: create, name/description, readback, removal | `8d33f67151`; `ObjectAdd`/`ObjectProperties`/`ObjectName`/`ObjectDescription`/`ObjectDelete` template and viewer object update handling | Implemented in `ObjectsClient`; ownership/creator and simulator readback gate every mutation | `ObjectLifecycleChecks` runs through the other object feature tests; full suite green | `LIVE-VERIFIED (2026-11-28)`: `--feature objects` passed with both-bot observation of creation and removal and peer-confirmed logouts | No gap in this scenario. Child/linkset, task-inventory and permissions variants have their own rows/checks. |
| Object updates and `ObjectUpdateCached` cache-miss requests | `8d33f67151`; `llviewerobjectlist.cpp:696 processCachedObjectUpdate`; `llstartup.cpp:2998` registration; template High 14 and `RequestMultipleObjects` | Implemented: unknown IDs are requested in 64-row batches; malformed/foreign rows ignored; pending IDs deduplicated and cleared by full/compressed/KillObject | `CachedObjectUpdatesRequestUnknownFullStateOnceAndTrackResolvedIds`, `CachedObjectUpdateRequestsAreBatchedAtTheWireLimit`, `MalformedCachedObjectUpdatesAreIgnored`, `CachedObjectUpdateReaderValidatesRegionCountAndLength` | `LIVE-BLOCKED (by design)`: `SimMessages.HandshakeReply` advertises an empty object cache (`0x06`), so a live simulator has no reason to send this packet | Do not advertise cache entries the client cannot serve. A populated-cache fixture would need real cache IDs and reconstitution; not planned. |
| Legacy (client-side) baking | `8d33f67151`; `llappearancemgr.cpp:3846-3874` requires `CentralBakeVersion != 0`; `llviewerregion.cpp:3097` takes it from `RegionProtocols & 1`; no newview legacy compositor (the appearance utility is for upload previews) | Server-side baking is implemented and gated on the handshake protocol bit; no legacy compositor is present | Appearance/outfit tests plus the full suite | `LIVE-HISTORICAL`: prior `self-appearance` run saw a server-baked document | `OUT OF SCOPE (rendering pipeline)`: the current viewer does not perform client-side legacy baking in `newview`; this is not a missing headless protocol path. |
| First-login avatar/outfit initialization | `8d33f67151`; `llstartup.cpp:2491-2515` loads `sInitialOutfit`/gender from the login response; `llappearancemgr.cpp:3468` copies library gestures on first login | Missing: the login parser does not read `initial-outfit`, and the client reports `CurrentOutfitEmpty` without editing a new account | Existing appearance tests do not cover a brand-new account | No live evidence; no new-account fixture is configured | `LIVE-BLOCKED`: needs a disposable brand-new account and an explicit decision/API for initial outfit and library gestures. Do not mutate a shared account to simulate this. |
| Cross-region teleport request and arrival | `8d33f67151`; `llagent.cpp` teleport request; `llviewermessage.cpp:2807-2951` finish path | Request, cancel, timeout and promotion are implemented; arrival requires `TeleportFinish` plus a new region entry | Offline request/body, cancel, failure and promotion tests | `LIVE-BLOCKED`: historical runs received one `TeleportStart` (flags `0x10`) and no `TeleportFinish`, `EnableSimulator` or `TeleportFailed`; not rerun this session | Trace the missing prerequisite (appearance/bake completion or `AgentUpdate` cadence are hypotheses only). Keep attempts bounded and one at a time. |
| Camera permission and script-driven camera | `8d33f67151`; `llscriptruntimeperms.h:42-63`; `llstartup.cpp:3027`; `llviewermessage.cpp:4277-4396`; `llfollowcamparams.h:32-57` | Implemented. Fixed: `CameraPropertyType` now exposes the viewer's `FOLLOWCAM_*` wire ids (Active 12, Distance 7, BehindnessAngle 8, Position 13-16, Focus 17-20), not the LSL `CAMERA_*` ids | `CameraFollowPropertiesAndConstraintAreTracked` now sends literal wire types 12/7 and asserts the constants; full suite green | `LIVE-VERIFIED (attached-object auto-grant, 2026-11-28)`: attaching the cube granted mask 3072 without a prompt; rows `{12:1, 7:3, 8:0}`; clear observed; attachment dropped; both bots confirmed removal and logout | No camera gap found. A world-root object can never receive `PERMISSION_CONTROL_CAMERA`; the earlier “no question” result was the fixture. Prompt-answer behavior remains offline-covered for grids that do send one. |
| Parcel property writes | `8d33f67151`; `llviewerparcelmgr.cpp:1349-1390` prefers `ParcelPropertiesUpdate`, UDP fallback | Not implemented; parcel reads and `ParcelInfoRequest` are implemented | Request/reply and dwell tests; no write tests | `LIVE-BLOCKED`: the sandbox account has no editable land and the read side is already unverified (`ParcelProperties` is UDPDeprecated) | Implement only with an authorized editable-parcel fixture and a readback path; otherwise keep out of scope rather than send unconfirmable writes. |
| Outfit edits with snapshot/restore | `8d33f67151`; `llappearancemgr.cpp` COF/AIS paths; viewer attachment/gesture side effects | `AppearanceClient` implements folder/item/link edits, ordering and save-as; state is read back | Outfit composition and editing tests; full suite | `LIVE-HISTORICAL`: prior inventory smoke baked the existing outfit; no reversible live outfit edit was run | `PARTIAL`: add a bounded live check that snapshots COF links, adds/removes one disposable link, restores the exact snapshot and verifies both bots; risky for the shared account, so design cleanup first. |
| Self appearance and COF bake | `8d33f67151`; `llappearancemgr.cpp:3846-3997`; `AvatarAppearance` template | Implemented server-bake flow; promotion now resets the version gate so a new region's document is accepted | Appearance tests; full suite | `LIVE-HISTORICAL`: prior `self-appearance` two-bot run reported documents and attachment points; not rerun this session | Rerun `--feature self-appearance` after any appearance change; the promotion reset is offline-verified only. |
| Previously live-reported feature families (inventory/assets, groups, chat/mutes, region diagnostics, motion, appearance) | `8d33f67151`; see `docs/udp-message-coverage.md` for per-message viewer evidence | See public README/API status; generated coverage is 484 template messages, 309 viewer-evidenced (123 implemented, 115 partial, 71 not implemented) and 118 capability names (22 implemented, 44 partial, 3 tracked, 49 out of scope) | 688-test suite; per-feature tests are named in the README | `LIVE-HISTORICAL` only in this session; the baseline and camera runs are the only production evidence rerun | Do not treat the README's historical live rows as current. Rerun the specific feature when its shared codec/session path changes. |

## Coverage inventory notes

- `docs/udp-message-coverage.md` is generated from the viewer template and the reviewed status maps.
  It is a source inventory, not a runtime capture; a template entry or prehash name alone is not
  proof that the viewer uses the message.
- The generator snapshot on 2026-11-28 reports 484 template messages: 309 with viewer evidence
  (123 implemented, 115 partial, 71 not implemented), 27 deprecated/UDP-blacklisted, 126 with no
  confirmed viewer LLUDP path, and 22 legacy/unused out-of-scope. Capability names: 118 seed
  names, 22 implemented, 44 partial, 3 tracked, 49 out of scope.
- A grant, an ACK or a successful send is not feature proof. The live checks that mutate state
  must show a correlated reply, peer observation or authoritative readback and must report
  cleanup separately.

## Next highest-value actions

1. Resolve the cross-region teleport precondition or prove it is simulator-side; appearance/bake
   and `AgentUpdate` cadence have been rejected. Check the owner account's session state before
   any retry, because the 2026-11-28 run ended with an unconfirmed logout. The promotion path is
   otherwise ready for a live arrival test; do not widen teleport retries blindly.
2. Add a reversible COF outfit edit/restore live check with a pre-state snapshot and bounded
   cleanup on every exit path.
3. Review the remaining partial LLUDP handlers in the generated matrix for branches that affect a
   headless client, starting with available-domain paths that have no live scenario.
4. Decide and document the first-login stance (explicit unsupported vs. implemented initial-outfit
   workflow) before touching a real new account.
5. Rerun the historical live features that share changed foundations (appearance after promotion,
   any inventory/object workflow after packet-tracking resets) before relying on their old results.

## 2026-11-29 batch

Offline suite: 817/818 passed on the first run and 818/818 on the rerun; two selection/linking tests
failed once under parallel load and passed in isolation and on rerun (real-time Watchdog contention,
not asserted behavior). Coverage regenerated at `8d33f67151`: 50 message and 39 capability TODOs
(down from 62/42). `git diff --check` reported no whitespace errors.

| Feature / scenario | Viewer revision + paths/symbols | Library/API status | Offline evidence | Current live evidence | Gap / blocker / next action |
|---|---|---|---|---|---|
| ViewerAsset type table and URL shape | `8d33f67151`; `llassettype.cpp:74-100`; `llviewerassetstorage.cpp:669-674`; `llmeshrepository.cpp:1443`; `lltexturefetch.cpp:1284-1290` | All lookup names and `<cap>/?<type>_id=` | `ViewerAssetTests` | `LIVE-BLOCKED`: the grid does not grant ViewerAsset (`ViewerAssetNotGranted`) | Region-change fallback remains; do not advertise a grant |
| GetObjectCost / GetObjectPhysicsData per-id failures and batching | `8d33f67151`; `llviewerobjectlist.cpp:1096-1139,1222-1276` | Per-id results, error identifier/message, 256-id physics batches | `ObjectMetricsTests` | `LIVE-VERIFIED (2026-11-29)`: `--feature object-metrics` passed | None found in this scenario |
| ObjectMedia / Navigate wire and retry | `8d33f67151`; `llmediadataclient.cpp:83-84,872-879,1030-1121` | LLSD UUID, 503 retry, bounce outcomes, active-region guard | `SessionTests.ObjectMedia` | `LIVE-VERIFIED (2026-11-29)`: `--feature object-media` passed; navigate Accepted; media restored | Neighbour caps still unavailable |
| RequestTaskInventory conditional/304/stale/unsolicited | `8d33f67151`; `llviewerobject.cpp:3135-3182,3363-3389` | Conditional serial, 304 cache, desync refetch, ReplyTaskInventory handler | `SessionTests.ObjectInventory` (13 tests) | `LIVE-VERIFIED (2026-11-29)`: `--feature object-inventory` reported `ConditionalReadNotModified` | None in the active region |
| EventQueueGet retry and bodyless events | `8d33f67151`; `lleventpoll.cpp:76-78,277-352,380-451` | 15-attempt 1+3n retry, 404 stop, undefined-body dispatch | `SessionTests.Events`, `SessionTests.DisplayNames` | `LIVE-HISTORICAL` (baseline uses the queue) | Per-region polling still blocked on neighbour caps; no forced disconnect on exhaustion |
| ObjectAdd create-tool volume kinds | `8d33f67151`; `lltoolplacer.cpp:250-400`; `llvolume.h:75-80,633-636` | 13 kind presets, HandleFromGlobal helper | `SessionTests.ObjectShapes` (24 cases) | `LIVE-VERIFIED (2026-11-29)`: all nine new kinds created, read by both bots, removed | Sculpted prims use SetSculpt; meshes are rezzed objects, not ObjectAdd kinds |
| ObjectGrab linked child | `8d33f67151`; `lltoolgrab.cpp:216-269,380-423` | Child local id, root-frame offset, root-centered cursor, composed confirmation | `DragCanGrabALinkedChildWithTheRootRelativeOffset` | `LIVE-VERIFIED (2026-11-29)`: linked child drag confirmed by both bots; one earlier run hit the known physics terse-motion flake | None |
| ObjectDetach attachment-only and batch | `8d33f67151`; `llselectmgr.cpp:5150-5153`; `llagentwearables.cpp:1414-1432` | Attachment/root validation, one packed message per region | `SessionTests.Attachments` | `LIVE-HISTORICAL` (attach/drop feature); detach cleanup used by other checks | Detach itself has no dedicated live check |
| RezObject RemoveItem/FromTaskID/RezSelected | `8d33f67151`; `lltooldraganddrop.cpp:1870-1990` | Derived RemoveItem, task source, optional RezSelected | `SessionTests.InventoryObjectRez` (12 cases) | `LIVE-VERIFIED (2026-11-29)`: `--feature object-rez-inventory` passed with RezSelected=false | Task-inventory source is offline-only |
| Batched ObjectGroup/Owner/Permissions/Sale/Click/Search | `8d33f67151`; `llselectmgr.cpp` SEND_ONLY_ROOTS/SEND_INDIVIDUALS; `llpanelpermissions.cpp:1269-1297` | One message per region, god Base/Owner Override, sale click follow-up | `ObjectBatchPackingTests`, `BatchedIncludeInSearch...`, sale tests | `LIVE-VERIFIED (2026-11-29)`: two-root sale, click and search confirmed by both bots, restored, second object removed | Owner/group batches are offline-only (no safe live owner change) |
| ObjectExtraParams ExtendedMesh/ReflectionProbe | `8d33f67151`; `llprimitive.h:103-112,183-221,351-371`; `llprimitive.cpp:1837-1859,2273-2285` | 4-byte flags and 9-byte probe payloads set/clear/read | No dedicated unit test yet | `LIVE-VERIFIED (2026-11-29)`: both parameters set, read by both bots, cleared and restored | Add deterministic codec coverage |
| ObjectDelink physics pre-step | `8d33f67151`; `llselectmgr.cpp:5208-5225` | Capability-driven NONE→CONVEX_HULL ObjectFlagUpdate | `DelinkConvertsNonePhysicsShapeToConvexHullBeforeUnlinking` | `LIVE-VERIFIED (2026-11-29)`: linked child None read back as ConvexHull after unlink | None |
| AgentRequestSit non-root seat | `8d33f67151`; `llviewermessage.cpp:4218-4257`; `lltoolgrab` N/A | World transform composition through the linkset; approval accepts the part or its root; approach treats arrival as success | `SessionTests.Seating` (25 seat tests) | `LIVE-VERIFIED (2026-11-29)`: `--feature object-seating` sat on a linked child, both bots observed the parent, stood up, and the child was removed | Moving/compound seats are not separately exercised |
| GetScriptRunning local validation and cache | `8d33f67151`; `llpreviewscript.cpp:2329-2372` | Cached task inventory avoids a second capability read; copy+modify gate | `SessionTests.ObjectScriptState` | `LIVE-VERIFIED (2026-11-29)`: `--feature object-scripts` passed | None |
| MuteListRequest/Update/UseCachedMuteList cache | `8d33f67151`; `llstartup.cpp:1982`; `llmutelist.cpp:277-282,832-950,1067-1075` | Per-account cache file, CRC, startup request, cache restore, one region-change retry | `SessionTests.MuteList` (18 tests) | `LIVE-VERIFIED (2026-11-29)`: startup list loaded with 5 entries; mute-list feature passed | Region-change retry is offline-only |
| EstateCovenantReply automatic transfer | `8d33f67151`; `llviewermessage.cpp:6869-6882` | Auto-download, cache by covenant id, text/failed events | `EstateCovenantReplyStartsAndCachesTheAutomaticTransfer` | `LIVE-VERIFIED (2026-11-29)`: automatic 4588-character document received; explicit read cached | None |
| ChatSessionRequest verbs | `8d33f67151`; `llimview.cpp:430-700`; `llfloaterimsession.cpp:1220-1234`; `llspeakers.cpp:810-947,3213-3245` | alt_params, invite, mute/session update, history, declines, accept reply, 400 legacy fallback | `ChatSessionRequestVerbsCarryTheViewerBodiesAndFallBackOnBadRequest`, `SessionTests.Conversations` | `LIVE-VERIFIED (start/invite)` + `LIVE-BLOCKED (join/message/history)`: deterministic session reuse suppresses the invitation; history 403 without membership | Needs a fresh account pair or a cleared server-side ad-hoc session |

## 2026-11-29 second audit batch

Viewer checkout `8d33f671515dbc14cc15b10038c5afe21be0a99d`, clean (no local modifications). Offline suite:
849/849 passed. Coverage regenerated: 44 message and 19 capability TODOs.

| Feature / scenario | Viewer revision + paths/symbols | Library/API status | Offline evidence | Current live evidence | Gap / blocker / next action |
|---|---|---|---|---|---|
| ScriptDefinitions gating/cache/XML entries | `8d33f67151`; `llsyntaxid.cpp:99-180,257-345` | LSLSyntaxId gate, definitions preference, per-id cache/in-flight dedupe, XML/string files, missing `files` = no update | `ScriptKeywords*` (3), `LlsdBinaryTests` (2) | `LIVE-VERIFIED (2026-11-29)`: `--feature region-reads` resolved syntax id `af29bb2b-...` with 8 definitions files | None found |
| GroupExperiences / RegionExperiences / preference reply | `8d33f67151`; `llexperiencecache.cpp:678-848`; `llfloaterregioninfo.cpp:3121-3143` | Group GET, estate document GET/POST, PUT/DELETE reply applied | `ExperienceListsAndPreferencesTests` | `LIVE-VERIFIED (2026-11-29)`: region allowed=1, group answered, preference `Allow`/`Forget` matched GET | Estate POST not live-tested (shared configuration, no authorization) |
| AgentExperiences acquire | `8d33f67151`; `llfloaterexperiences.cpp:241-386` | Empty POST, owned ids, `purchase` flag | `ExperienceListsAndPreferencesTests` | `LIVE-BLOCKED`: may charge for a new experience; not invoked | Needs explicit authorization for a charge |
| UpdateScriptAgent/UpdateScriptTask targets, experience, retry, result semantics | `8d33f67151`; `llviewerassetupload.cpp:838-847,896-947`; `llpreviewscript.cpp:1978-2013,2600-2700` | Target/experience bodies, 3-round stage-2 retry, tolerant compile reply, no readback wait | `ScriptUploadTests` (12), `SessionTests.ObjectScriptUpload`, `SessionTests.PersonalScriptUpload` | `LIVE-VERIFIED (2026-11-29)`: object compile failure/success/running/execution by second bot; personal compile, rejection and restore | None found |
| Task special save routing/limit/no readback | `8d33f67151`; `llsettingsvo.cpp:271-292`; `llpreviewgesture.cpp:1065-1080` | Task settings post to UpdateSettingsAgentInventory; 1000-byte gesture limit; no task re-read | `TaskSpecialAssetUploadTests`, `GestureCodecTests` | `LIVE-BLOCKED (transport)`: two task-special-save runs failed at login HTTP 500 before the feature | Retry when login service recovers; writes are harmless to own test object |
| DisplayName 409 refresh and language | `8d33f67151`; `llviewerdisplayname.cpp:110-157` | 409 re-request, `reason` exposure, configurable Accept-Language | `SessionTests.DisplayNames` (8) | Not live-tested: a name change is a durable account mutation | Needs explicit authorization for a live name change |
| Persistent chat strict validation | `8d33f67151`; `llchatservicehistorycore.cpp:1139-1270` | Full row/page validation and cursor echo | `PersistentChatTests` (13) | `LIVE-VERIFIED (history)` + `LIVE-BLOCKED (list)`: grid list has a self-participant row the viewer rejects; history page contained the sent message | List blocker is server data violating the viewer invariant |
| UpdateAvatarAppearance suppression/retry/error | `8d33f67151`; `llappearancemgr.cpp:3899-4014` | Version/in-flight suppression, textures request, 2^n-1 retries, empty COF, error text | `InventoryBakeRequiresAcceptanceAndMatchingSelfAppearance` | `LIVE-VERIFIED (2026-11-29)`: `--feature self-appearance` passed with both agents' appearance | Retry path not exercised live (no stale version observed) |
| ExtEnvironment writes/parse/legacy fallback | `8d33f67151`; `llenvironment.cpp:2025-2270`; `llwlhandlers.cpp:75-145` | PUT/DELETE parcel/track, success/message/settings, new parsed fields, legacy GET + region check | `SessionTests.Environment` (11) | `LIVE-HISTORICAL` (read); writes not live-tested | Writes change shared region/parcel state and need estate authorization |
| AIS depth/subset/links | `8d33f67151`; `llaisapi.cpp:58,447-498,601-677,716-779` | Depth capped at 50, named-child subset, folder links, tolerant empty maps | `InventoryFetchesUseViewerDepthSubsetAndLinkQueries` | `LIVE-VERIFIED (2026-11-29)`: depth 1 (1613 items), 2-child subset, links route | `/orphans`, 410/403 recovery and 180 s pool timeout remain |
| Task item creation rejection detail | `8d33f67151`; `llviewerobject.cpp:2928-2950`; `llpanelcontents.cpp:345-352` | Server `message` exposed as `ObjectException.Detail` | `SessionTests.ObjectInventory` creation case | `LIVE-HISTORICAL` (creation success paths) | Rejection path needs a server-side denial fixture |
| NewFileAgentInventory balance refresh | `8d33f67151`; `llviewerassetupload.cpp:958-966` | Paid upload queues MoneyBalanceRequest; masks visible via AIS readback | `SessionTests.MaterialUploads`/asset upload tests | `LIVE-HISTORICAL` (texture/sound upload) | Mesh/GLTF, snapshot kind and legacy UDP fallback remain |

## 2026-11-29 EventQueue and update-order batch

Viewer revision `8d33f671515dbc14cc15b10038c5afe21be0a99d`, clean. Offline suite: 853/853 passed.
Regenerated coverage: 37 cross-cutting, 116 message, 50 capability and 16 EventQueueGet TODOs.

| Feature / scenario | Viewer revision + paths/symbols | Library/API status | Offline evidence | Current live evidence | Gap / blocker / next action |
|---|---|---|---|---|---|
| EQ ParcelProperties dispatch | `8d33f67151`; `lleventpoll.cpp:95-112`; `llsdmessagereader.cpp:43-110`; `llparcel.cpp:545-630` | LLSD block reader; shared ObserveParcelPropertiesLlsd | `LlsdEventAdapterTests`, `SessionTests.EventQueueAdapter` | `LIVE-VERIFIED (2026-11-29)`: `--feature parcel-read` ParcelRulesAndDwellConfirmedByBothBots | SeeAVs/media widths/media-link fields not stored |
| EQ TeleportFinish/CrossedRegion/EnableSimulator | `8d33f67151`; `message_template.msg:1415,3420,3458`; `llworld.cpp:1135-1198` | LLSD adapters drive promotion/neighbour circuit; promotion deadline separated from startup | `LlsdEventAdapterTests` | `LIVE-VERIFIED (2026-11-29)`: `--feature teleport-remote` arrived at Sandbox Island Extension and returned; peer-confirmed logouts | EstablishAgentCommunication is viewer-HTTP-only, so neighbour caps still blocked |
| EQ TeleportFailed / PlacesReply / CoarseLocationUpdate | `8d33f67151`; `llviewermessage.cpp:6025-6110`; `message_template.msg:602,3212` | LLSD adapters; PlacesReply live | `LlsdEventAdapterTests` | `LIVE-VERIFIED (Places in parcel-read/land-query)`; TeleportFailed untested live | Add a bounded invalid-destination live case |
| EQ GroupPowers binary decode | `8d33f67151`; `llsdutil.cpp:93-109`; `llagent.cpp` AgentGroupDataUpdate | Big-endian U64 scalar | `AgentGroupDataUpdateSurfacesMembershipDetails` | `LIVE-VERIFIED (2026-11-29)`: `group-account` reported groupPowers 0xFFFFFFFFFFFFFFFF | None |
| Update/kill ordering and cache batch | `8d33f67151`; `llviewerobjectlist.cpp:394-700`; `llviewermessage.cpp:3660-3717`; `llviewerregion.cpp:2926-2976` | Full/kill arrival order; terse-only sequence filter; 255-id cache batch; child-to-root undo mapping | `CachedObjectUpdates*`, `SessionTests.ObjectHistory`, full-suite regression pass | `LIVE-HISTORICAL` (object features) | Snapshot text/media staleness remains |
| Money balance across regions | `8d33f67151`; `llviewermessage.cpp:4517-4545` | Circuit-generation duplicate filter; balance retained | Full suite | `LIVE-HISTORICAL` (money-balance) | None |
| Chat animations | `8d33f67151`; `llfloaterimnearbychat.cpp:813-832`; `llagent.cpp:2167-2206` | Talk/whisper/shout/typing AgentAnimation before chat | Full suite | `LIVE-VERIFIED (2026-11-29)`: `--feature nearby-chat` observed ShoutAnimationObserved | Negative-channel ScriptDialogReply routing remains |
| Mute side effects | `8d33f67151`; `llimview.cpp:2090-2107`; `llviewermessage.cpp:3790-3851` | IM auto-remove + RemoveMuteListEntry/cache; sound mute filtering | Full suite | `LIVE-VERIFIED (2026-11-29)`: mute-chat reported `ImAutoRemovedMute` while muted chat was suppressed and unmuted chat delivered | Friendship/calling-card auto-decline, LoadURL name mutes, add guards remain |
| Calling-card acknowledgement | `8d33f67151`; `llviewermessage.cpp:2304-2317`; `llstartup.cpp:3122-3123` | Inbound Accept/Decline publish `CallingCardResponseEvent` | `CallingCardOfferIsPublishedAndAnsweredWithTheViewerBodies` | `LIVE-VERIFIED (2026-11-29)`: `--feature calling-card` observed `AcceptResponseObserved`; card inserted and cleaned up | Decline receipt offline-only; receiver-side DND/mute offer filtering remains |
| Friend tracking refresh | `8d33f67151`; `llcallingcard.cpp:79,873-878` | FindAgent re-sent every 29.7 s while tracked | Full suite | `LIVE-HISTORICAL` (friendship) | Live timing not asserted |
| GroupPowers binary + chat animations | `8d33f67151`; `llsdutil.cpp:93-109`; `llfloaterimnearbychat.cpp:813-832` | Binary U64 decode; talk/whisper/shout/typing AgentAnimation | `SessionTests.Groups`, full suite | `LIVE-VERIFIED (2026-11-29)`: group-account `groupPowers=0xFFFFFFFFFFFFFFFF`; nearby-chat `ShoutAnimationObserved` | Negative-channel ScriptDialogReply routing remains |
