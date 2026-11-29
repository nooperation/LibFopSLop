# Object update, properties and attachment UDP parity audit

Viewer root: `D:\libs\viewer`, revision `8d33f671515dbc14cc15b10038c5afe21be0a99d` (read-only).
Library root: `C:\Users\Nop\source\repos\LibFopSLop`. Paths below are repo-relative; viewer paths
use the `indra/` prefix. The per-message notes in `docs/audit/object-updates.json` carry the
implementable detail.

Scope: source-to-source trace of the LLUDP send construction or registered handler and the state the
library applies for the 22 object-update, properties, selection, attachment and grab messages.
Rendering and UI-only effects are excluded; wire blocks, state application, events, permissions,
optional fields, region/circuit targeting, ordering, error handling and cleanup are included. The
library and its tests were not modified; no live run was performed.

Result: **22 messages audited, 2 FULL, 20 deficient.**

Five names also appear in the sibling `docs/audit/object-editing.json` chunk, with the same verdicts:
`ObjectSelect` and `ObjectDeselect` are deficient, `ObjectProperties` is FULL, and
`ObjectPropertiesFamily`/`RequestObjectPropertiesFamily` are deficient. The common cross-cutting
findings there (no per-object region routing, owner-only edit gate, one-shot selection) are repeated
here only where they apply to this message set.

Context: `RegionHandshakeReply` advertises an empty object cache (`LibFopSLop.Protocol/Wire/SimMessages.cs:66-72`),
so a live simulator has no reason to send `ObjectUpdateCached` or use the compressed-update cache
path; those rows are verified against the viewer source and the deterministic tests, not a live grid.

## Evidence

| Message | Viewer path/symbol | Library path | Deficiencies or FULL |
|---|---|---|---|
| `ObjectUpdate` | Registration `indra/newview/llstartup.cpp:2996`; handler `indra/newview/llviewermessage.cpp:3578-3598 process_object_update`; apply `indra/newview/llviewerobjectlist.cpp:394-687 processObjectUpdate`, `indra/newview/llviewerobject.cpp:1201-1467 processUpdateMessage` (motion `:1397-1421`, State `:1452`, NameValue `:1459-1466`), `indra/newview/llvovolume.cpp:337-445` | Codec `LibFopSLop.Protocol/Wire/SimMessages.AttachmentObjects.cs:38-123,404-458`; dispatch `LibFopSLop.Client/ClientSession.cs:599-604`; apply `LibFopSLop.Client/ObjectController.cs:1165-1237`, `LibFopSLop.Client/SceneEvents.cs:38-49`, `LibFopSLop.Client/ClientSession.Avatar.cs:16-41` | Missing: velocity/acceleration/angular velocity in the full-precision ObjectData are dropped and the prior terse values are kept; State and all NameValue pairs except AttachItemID are discarded; only the login region handle is accepted and neighbour packets are not observed; region promotion leaves the per-local-ID sequence/texture tables populated, so new-region updates for reused IDs can be rejected. |
| `ObjectUpdateCompressed` | Registration `indra/newview/llstartup.cpp:2997`; handler `indra/newview/llviewermessage.cpp:3600-3620 process_compressed_object_update`; apply `indra/newview/llviewerobjectlist.cpp:689-694`, `indra/newview/llviewerobject.cpp:1706-1960` (TE/volume `:1786-1960`), `indra/newview/llvovolume.cpp:446-534` | Codec `LibFopSLop.Protocol/Wire/SimMessages.AttachmentObjects.cs:125-183,269-350`; dispatch `LibFopSLop.Client/ClientSession.cs:610-614`; apply `LibFopSLop.Client/ObjectController.cs:1169-1237` | Missing: the embedded TextureEntry is not decoded, so face edits need a later full update; ExtraParams are skipped and the prior set is kept; Omega and the viewer's acceleration reset are not applied; the packed volume shape is decoded but not stored; rows with PCode other than 9 (including avatars) are dropped; compressed State/NameValue are reduced; only the login region handle is accepted. |
| `ImprovedTerseObjectUpdate` | Registration `indra/newview/llstartup.cpp:2999`; handler `indra/newview/llviewermessage.cpp:3640-3658 process_terse_object_update_improved`; apply `indra/newview/llviewerobjectlist.cpp:689-694`, `indra/newview/llviewerobject.cpp:1706-1766`, `indra/newview/llvovolume.cpp:535-555` | Codec `LibFopSLop.Protocol/Wire/SimMessages.AttachmentObjects.cs:195-250`; dispatch `LibFopSLop.Client/ClientSession.cs:605-609`; apply `LibFopSLop.Client/ObjectController.cs:1238-1263`, `LibFopSLop.Client/SceneEvents.cs:52-63` | Missing: the TextureEntry block is read and discarded, so terse texture/media changes never reach the stored entry; region promotion leaves stale local-ID/sequence tables, so a new-circuit terse row can be rejected or index a removed object and throw; only the login region handle is accepted. |
| `KillObject` | Registration `indra/newview/llstartup.cpp:3006`; handler `indra/newview/llviewermessage.cpp:3660-3726 process_kill_object` (own avatar `:3692-3696`, cache `:3713-3716`, selection `:3721`); apply `indra/newview/llviewerobjectlist.cpp:1333-1358 killObject` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:467-487`; dispatch `LibFopSLop.Client/ClientSession.cs:618-622`; apply `LibFopSLop.Client/ObjectController.cs:1320-1332,1381-1414`, `LibFopSLop.Client/SceneEvents.cs:65-68,131-163`, `LibFopSLop.Client/ClientSession.AttachmentAnimations.cs:113-129` | Missing: the self-avatar row is removable although the viewer refuses to kill its own avatar; neighbour-circuit kills are not observed; a kill is ignored unless its packet sequence is newer than the last full/terse update, so a retransmitted KillObject can be dropped. |
| `ObjectUpdateCached` | Registration `indra/newview/llstartup.cpp:2998`; handler `indra/newview/llviewermessage.cpp:3622-3637 process_cached_object_update`; apply `indra/newview/llviewerobjectlist.cpp:696-741`, cache probe `indra/newview/llviewerregion.cpp:2864-2976` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:317-339`; dispatch `LibFopSLop.Client/ClientSession.cs:615-617`; apply `LibFopSLop.Client/ObjectController.cs:1300-1319,1336-1353` | Missing: CRC and UpdateFlags are discarded and only unknown IDs are requested, so a stale known object is never refreshed; promotion keeps `_localIds`/`_cachedRequests` and treats reused IDs as known; only the login region handle is accepted. |
| `RequestMultipleObjects` | `LLViewerObject::requestObjectUpdate indra/newview/llviewerobject.cpp:8010-8026`; cache misses `indra/newview/llviewerregion.cpp:2928-2976 requestCacheMisses` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:251-260,303-315`; apply `LibFopSLop.Client/ObjectController.cs:149-179,1336-1353` | Missing: the viewer addresses the object's or missed region's host, the library always uses the active circuit; the viewer can send a CRC-miss type 1, the library can only send type 0 because it keeps no CRC. The type-0 body, 64-row batching and reliable send match (the viewer batches up to 255, both wire-valid). |
| `ObjectProperties` | Registration `indra/newview/llstartup.cpp:3032`; handler `indra/newview/llselectmgr.cpp:5922-6131 processObjectProperties`; requested by `ObjectSelect` `:493-502` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:396-465`; dispatch `LibFopSLop.Client/ClientSession.cs:745-747`; apply `LibFopSLop.Client/ObjectController.cs:1264-1299,882-931` | FULL: every template field (masks, sale, aggregate permissions, category, inventory serial/ids, names, TextureID list) is parsed, sequence-guarded and applied to observed state; `GetPropertiesAsync` selects first. The viewer applies only to selected nodes, which the library's observed-object match is a superset of. |
| `ObjectPropertiesFamily` | Registration `indra/newview/llstartup.cpp:3033`; handler `indra/newview/llselectmgr.cpp:6134-6226 processObjectPropertiesFamily` (flags `:6169-6184`) | Codec `LibFopSLop.Protocol/Wire/SimMessages.PropertiesFamily.cs:16-48`; dispatch `LibFopSLop.Client/ClientSession.cs:718-720`; apply `LibFopSLop.Client/ClientSession.PropertiesFamily.cs:8-10,53-74` | Missing: RequestFlags is parsed but dropped from the public record/event, so the pay-request owner-unmute and complaint-report branches cannot be observed or applied. |
| `RequestObjectPropertiesFamily` | `LLSelectMgr::requestObjectPropertiesFamily indra/newview/llselectmgr.cpp:5904-5918`; pay `indra/newview/llfloaterpay.cpp:575-584`; reporter `indra/newview/llfloaterreporter.cpp:351-357` | Codec `LibFopSLop.Protocol/Wire/SimMessages.PropertiesFamily.cs:7-14`; apply `LibFopSLop.Client/ClientSession.PropertiesFamily.cs:24-51` | Missing: active circuit instead of the object's region host; RequestFlags is always 0, so OBJECT_PAY_REQUEST/COMPLAINT_REPORT_REQUEST replies cannot be requested. |
| `ObjectSelect` | `LLSelectMgr::selectObjectOnly indra/newview/llselectmgr.cpp:453-516` (send `:495-502`); family `sendSelect :5276-5290` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:88-105`; apply `LibFopSLop.Client/ObjectController.cs:882-931` (send `:900`) | Missing: active circuit; one object per one-shot property read instead of a family/rectangular batch; selection is not retained, always deselected after the property read. |
| `ObjectDeselect` | `LLSelectMgr::deselectObjectAndFamily indra/newview/llselectmgr.cpp:864-945`; `deselectAll :4898-4927` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:88-105`; apply `LibFopSLop.Client/ObjectController.cs:914-929` (send `:919`) | Missing: active circuit; one local id in property-read cleanup instead of batched selected nodes; no persistent selection to deselect. |
| `ObjectAdd` | `LLToolPlacer::addObject indra/newview/lltoolplacer.cpp:159-422` (region `:126-130`, flags `:240-249`, ray target `:410-419`, send `:422`) | Codec `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:62-86`; apply `LibFopSLop.Client/ObjectController.cs:61-78,90-147`; position gate `LibFopSLop.Client/ObjectsClient.cs:1027-1034` | Missing: creation is confined to the current region and active circuit, while the viewer creates in the region containing the ray surface; RayTargetID is always null and the SurfacePoint path always bypasses the simulator raycast, so a create ray cannot be constrained to a chosen target object. |
| `ObjectDelete` | `indra/newview/llviewermessage.cpp:5990-6004` (post-take delete, agent region); `LLSelectMgr::selectForceDelete indra/newview/llselectmgr.cpp:4303-4312`, header `:5547-5557` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:88-105`; apply `LibFopSLop.Client/ObjectController.cs:1037-1074` | Missing: Force is hard-coded false, so the viewer's force-delete path cannot be expressed; the Force=false framing matches the post-take delete, while the ordinary user delete is the separate DeRezObject path audited in `inventory-money.json`. |
| `ObjectName` | `LLSelectMgr::selectionSetObjectName indra/newview/llselectmgr.cpp:5021-5040`; packer `:5623-5633`; region dispatch `:5826-5890` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:107-115`; apply `LibFopSLop.Client/ObjectController.cs:989-1008`; public gate `LibFopSLop.Client/ObjectsClient.cs:1006-1011` | Missing: active circuit instead of the object's region host; the viewer never packs an empty name while the library sends one; the owner-mask modify gate is narrower than the viewer's effective `permModify()` gate, so group-owned/granted-modify objects cannot be renamed. |
| `ObjectDescription` | `LLSelectMgr::selectionSetObjectDescription indra/newview/llselectmgr.cpp:5046-5068`; packer `:5635-5648`; region dispatch `:5826-5890` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:107-115`; apply `LibFopSLop.Client/ObjectController.cs:989-1008` | Missing: active circuit instead of the object's region host; the owner-mask modify gate is narrower than the viewer's effective `permModify()` gate. Empty descriptions are sent by both. |
| `ObjectAttach` | `LLSelectMgr::sendAttach indra/newview/llselectmgr.cpp:5098-5146`; header packer `:5489-5500`; row packer `:5594-5599`; region dispatch `:5826-5890` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Attachments.cs:7-16`; apply `LibFopSLop.Client/ClientSession.Attachments.cs:55-88` | Missing: active circuit instead of the object's region host; AttachmentPoint 0 (default location) cannot be requested, while the viewer sends 0 with ATTACHMENT_ADD when the target point is unknown. |
| `ObjectDrop` | `LLSelectMgr::sendDropAttachment indra/newview/llselectmgr.cpp:5165-5179`; region dispatch `:5826-5890` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Attachments.cs:18-25`; apply `LibFopSLop.Client/ClientSession.Attachments.cs:90-101` | Missing: active circuit instead of the attachment's region host; the Unencoded template is zero-coded by the object-command path; the viewer only sends from an attachment/HUD selection, while the library sends for any observed object. |
| `ObjectDetach` | `LLSelectMgr::sendDetach indra/newview/llselectmgr.cpp:5148-5162`; `LLAgentWearables::userRemoveMultipleAttachments indra/newview/llagentwearables.cpp:1406-1433` | Codec `LibFopSLop.Protocol/Wire/SimMessages.AttachmentObjects.cs:29-36`; apply `LibFopSLop.Client/ClientSession.Attachments.cs:103-114`, outfit path `LibFopSLop.Client/ClientSession.OutfitRuntime.cs:94-100` | Missing: active circuit instead of the attachment's region host; the API detach path zero-codes the Unencoded template (the outfit path is correct); the viewer detaches an attachment/HUD selection and can batch ids with attachment-manager bookkeeping, while the API sends one id for any observed object and does no local bookkeeping. |
| `DetachAttachmentIntoInv` | `LLVOAvatarSelf::detachAttachmentIntoInventory indra/newview/llvoavatarself.cpp:1302-1332` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Outfit.cs:27-34`; apply `LibFopSLop.Client/ClientSession.OutfitRuntime.cs:22-31,99-101` | FULL: the viewer's `gAgent.getRegionHost()` target is the active circuit, the body is ObjectData Single AgentID+ItemID, reliable and Unencoded, and the library's outfit path sends exactly that; the following outfit fetch reconciles the current-outfit and attachment state. |
| `ObjectGrab` | `send_ObjectGrab_message indra/newview/lltoolgrab.cpp:1170-1197`; menu touch `indra/newview/llviewermenu.cpp:3001-3012` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Touch.cs:9-17,40-52`; apply `LibFopSLop.Client/ClientSession.ObjectTouch.cs:15-19`, `LibFopSLop.Client/ObjectController.cs:575` | Missing: active circuit instead of the object's region host; the interactive drag sends grab/grab-update/degrab reliably while the viewer uses unreliable `sendMessage`, and only the menu-touch pair matches; `DragAsync` applies an owner+modify gate instead of the viewer's `permMove()` gate, so group-owned/granted-move objects cannot be dragged. |
| `ObjectGrabUpdate` | `indra/newview/lltoolgrab.cpp:700-714,872-895` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Touch.cs:28-38`; apply `LibFopSLop.Client/ObjectController.cs:583-585` | Missing: active circuit instead of the object's region host; the only library path sends the update reliably, while the viewer uses unreliable `sendMessage`. The body (full UUID, offsets, time, one SurfaceInfo row) matches. |
| `ObjectDeGrab` | `send_ObjectDeGrab_message indra/newview/lltoolgrab.cpp:1207-1229`; menu touch `indra/newview/llviewermenu.cpp:3001-3012` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Touch.cs:19-26,40-52`; apply `LibFopSLop.Client/ClientSession.ObjectTouch.cs:18`, `LibFopSLop.Client/ObjectController.cs:728-744` | Missing: active circuit instead of the object's region host; the drag cleanup sends degrab reliably while the viewer uses unreliable `sendMessage`, and only the menu-touch pair matches. |

## Biggest gaps

1. **Region scope is active-region only in both directions.** Inbound
   `ObjectUpdate`/`ObjectUpdateCompressed`/`ImprovedTerseObjectUpdate`/`ObjectUpdateCached`/
   `KillObject` require the login region handle and neighbour-circuit packets are not observed, so
   objects in adjacent regions never enter the scene. Every outbound object message in this set
   (`RequestMultipleObjects`, `ObjectSelect`/`ObjectDeselect`, `ObjectAdd`,
   `ObjectName`/`ObjectDescription`, `ObjectAttach`/`ObjectDrop`/`ObjectDetach`,
   `RequestObjectPropertiesFamily`, `ObjectGrab`/`ObjectGrabUpdate`/`ObjectDeGrab`) is sent on the
   active circuit; the viewer addresses the owning region (`object->getRegion()->getHost()`, the
   region containing the create ray, or the region that missed the cache entry) or groups messages
   per region in `LLSelectMgr::sendListToRegions` (`indra/newview/llselectmgr.cpp:5826-5890`).
   `ObjectDelete` is the exception: its Force=false post-take path uses the agent's region, which
   the active circuit reproduces; its Force=true path is listed in item 7.
2. **Compressed and terse state is incomplete.** Compressed TextureEntry is never decoded and
   compressed ExtraParams, Omega, acceleration and the packed volume shape are not applied; terse
   TextureEntry is discarded. A compressed-only or terse-updated object can therefore expose stale
   texture, extra-parameter and motion state.
3. **Full `ObjectUpdate` motion and auxiliary fields are dropped.** Velocity, acceleration and
   angular velocity are overwritten by the viewer from the ObjectData blob but preserved (or null)
   in the library; State/attachment point and non-AttachItemID NameValue pairs are discarded.
4. **Region promotion does not clear `ObjectController`'s per-local-ID tables.** `_localIds`,
   `_sequences`, `_terseSequences`, `_propertySequences`, `_cachedRequests`, `_textureEntries` and
   `_mediaUrls` survive `Reset`, while the new circuit restarts LLUDP sequences; updates for reused
   IDs are rejected, cached misses are suppressed, and a stale terse mapping can throw
   `KeyNotFoundException`.
5. **`ObjectUpdateCached` uses only the ID.** CRC and UpdateFlags are discarded, so the viewer's
   cache-hit/CRC-miss/flag-update behavior and type-1 `RequestMultipleObjects` refresh path are
   absent.
6. **Properties-family request flags are not representable.** Both the request (always 0) and the
   reply (flags dropped, no owner unmute) lack the viewer's pay and complaint-report branches.
7. **Wire and permission details.** `ObjectDrop` and the API `ObjectDetach` path zero-code Unencoded
   templates; `ObjectDelete` cannot send Force=true; `ObjectAttach` cannot send the default point 0;
   name/description and drag edits require personal ownership instead of the viewer's effective
   `permModify()`/`permMove()` permissions; empty names are sent.
8. **`KillObject` diverges on the self avatar, neighbour regions and retransmission ordering.**

## Notes on FULL verdicts

- `ObjectProperties` is the one message in this set whose reply is fully parsed and applied: every
  template field, including the binary TextureID list, is read, sequence-guarded per object and
  stored in `ObjectProperties` and `ObjectChangedEvent`. The viewer applies the reply only to a
  selected node; the library applies it to any observed object (a superset) and obtains it with the
  same `ObjectSelect` trigger.
- `DetachAttachmentIntoInv` is agent-scoped, not object-region-scoped: the viewer sends it to
  `gAgent.getRegionHost()`, which is the active circuit. The library's outfit path uses the same
  reliable, Unencoded ObjectData block with AgentID+ItemID and reconciles the resulting outfit by
  re-fetching it; the viewer's selection/COF bookkeeping is UI and outfit-management state outside
  this message's wire behavior.
- The menu-touch `ObjectGrab`/`ObjectDeGrab` pair matches the viewer's menu-touch framing exactly
  (unreliable, zero grab offset, unknown-pick SurfaceInfo defaults). Those two messages are still
  listed as deficient because the interactive drag path in the same public API sends them reliably
  and targets the active circuit; `ObjectGrabUpdate` only exists on that drag path.
