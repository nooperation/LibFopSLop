# Parity audit ledger

Last updated: 2026-11-28.

Target: observable behavior equivalent to the official Second Life viewer for in-scope headless
features — wire format, request sequencing, state changes, events, errors and cleanup. Rendering,
visual playback and UI are not in scope, but protocol behavior that affects a headless client is.

Reference checkout: `D:\libs\viewer`, revision
`8d33f671515dbc14cc15b10038c5afe21be0a99d` (no local modifications on 2026-11-28). The checkout is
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
