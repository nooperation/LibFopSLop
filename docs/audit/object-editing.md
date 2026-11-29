# Object editing and selection UDP parity audit

Viewer root: `D:\libs\viewer`, revision `8d33f671515dbc14cc15b10038c5afe21be0a99d` (read-only).
Library root: `C:\Users\Nop\source\repos\LibFopSLop`. Paths below are repo-relative; the per-message
notes in `docs/audit/object-editing.json` carry the implementable detail.

Scope: source-to-source trace of each LLUDP send construction or registered handler and the state the
library applies. Rendering and UI-only effects are excluded; protocol state, wire values, target
region/circuit, permission gates, readback and cleanup are included. No live run was performed.

## Result

Audited names: **28**. **FULL: 3. Deficient: 25.**

One of the three FULL names, `ObjectPayPrice`, is **not an LLUDP template message** in this viewer
revision: it is absent from `scripts/messages/message_template.msg` and from all viewer sources. It
exists only as the library's decoded `PayPriceReply` payload. Over the 27 names that are actual
template messages the result is **2 FULL (`PayPriceReply`, `ObjectProperties`) and 25 deficient**.

All 24 outbound messages in this set send through the active session circuit; none can address the
object's region host, which is the single largest cross-cutting gap. The three receive-only messages
(`PayPriceReply`, `ObjectProperties`, `ObjectPropertiesFamily`) are not affected by outbound routing.

## Matrix

| Message | Viewer path/symbol | Library path | Deficiencies or FULL |
|---|---|---|---|
| `ObjectLink` | Send `LLSelectMgr::sendLink` `indra/newview/llselectmgr.cpp:5185-5199` through `sendListToRegions :5826-5890`; prerequisites `linkObjects :729-777` (<=256 roots, modify, non-permanent, same owner, same region) | `LibFopSLop.Client/ObjectController.cs:260-307`; builder `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:88-105`; public gate `LibFopSLop.Client/ObjectsClient.cs:310-317` | Missing: active circuit instead of the roots' region host; no same-region or permanent-enforced check; 254-id cap with no 255/256 split; owner-only gate where the viewer checks effective `permModify()`. |
| `ObjectDelink` | Send `LLSelectMgr::sendDelink` `indra/newview/llselectmgr.cpp:5201-5237`; physics-shape fix `:5208-5225`; region batching `:5826-5890` | `LibFopSLop.Client/ObjectController.cs:266-307`; builder `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:88-105` | Missing: active circuit; no ObjectFlagUpdate NONE->CONVEX_HULL conversion; 254 cap; ownership gate the viewer does not apply to delink. |
| `ObjectDuplicate` | `LLSelectMgr::selectDuplicate` `indra/newview/llselectmgr.cpp:4511-4553`, `repeatDuplicate :4555-4613`; header `packDuplicateHeader :5534-5543`; rows `:4615-4620`; dispatch `:5826-5890` | `LibFopSLop.Client/ClientSession.ObjectDuplicate.cs:23-84`; builder `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:262-277` | Missing: `AgentData.GroupID` always empty instead of the active group; `DuplicateFlags` always CREATE_SELECTED instead of optional 0; one source root instead of every selected root; active circuit instead of per-region host. |
| `ObjectDuplicateOnRay` | `LLSelectMgr::selectDuplicateOnRay` `indra/newview/llselectmgr.cpp:4641-4676`, packer `:4679-4696`; caller `LLToolPlacer::addDuplicate` `indra/newview/lltoolplacer.cpp:470-487` | `LibFopSLop.Client/ClientSession.ObjectDuplicate.cs:29-60`; builder `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:279-302` | Missing: null RayTargetID rejected although the viewer sends it for a land hit; empty group header; fixed create-selected flag and one source root; active circuit. |
| `ObjectExtraParams` | `LLViewerObject::parameterChanged` `indra/newview/llviewerobject.cpp:6850-6899`; parameter ids `indra/llprimitive/llprimitive.h:103-111`; reflection probe `indra/newview/llvovolume.cpp:3450-3545`; extended mesh `:3836-3850` | `LibFopSLop.Client/ClientSession.ObjectExtraParams.cs:41-131`; builder `LibFopSLop.Protocol/Wire/SimExtraParams.cs:51-64`; types/decode `:5-15,126-185` | Missing: active circuit; linked child parts rejected; ExtendedMesh (0x70) and ReflectionProbe (0x90) cannot be set, cleared or retained. |
| `ObjectShape` | `LLViewerObject::sendShapeUpdate` `indra/newview/llviewerobject.cpp:5295-5308`; panel callers `indra/newview/llpanelvolume.cpp:905,1164,1173`; permission gate `:289` | `LibFopSLop.Client/ObjectController.cs:348-359`; builder `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:131-140` | Missing: active circuit; linked child parts rejected; owner-only gate where the viewer checks effective `permModify()`. |
| `ObjectImage` | `LLViewerObject::sendTEUpdate` `indra/newview/llviewerobject.cpp:5311-5337`; TE packing `indra/llprimitive/llprimitive.cpp:1202-1284`; face send `indra/newview/llpanelface.cpp:1043-1048`, gate `:1094-1096` | `LibFopSLop.Client/ObjectController.cs:605-670`; `LibFopSLop.Protocol/Wire/SimTextureEntry.cs:36-141`; builder `SimMessages.Objects.cs:384-394` | Missing: active circuit; linked child parts rejected; edit needs a full-update TE/media URL and fails after a compressed-only observation; owner-only gate. |
| `ObjectMaterial` | `LLViewerObject::sendMaterialUpdate` `indra/newview/llviewerobject.cpp:5279-5292`; selection setter `indra/newview/llselectmgr.cpp:2856-2875` | `LibFopSLop.Client/ObjectController.cs:425-439`; builder `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:195-198` | Missing: active circuit; linked child parts rejected; owner-only gate where the viewer checks effective `permModify()`. |
| `ObjectClickAction` | `LLSelectMgr::selectionSetClickAction` `indra/newview/llselectmgr.cpp:2968-2988`; dispatch `:5826-5890` | `LibFopSLop.Client/ObjectController.cs:441-451`; builder `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:200-203` | Missing: active circuit; viewer sends every selected node (children included) while the library rejects non-roots. |
| `ObjectPermissions` | `LLSelectMgr::selectionSetObjectPermissions` `indra/newview/llselectmgr.cpp:4863-4886`, rows `:5677-5687`; fields `indra/llinventory/llpermissionsflags.h:76-79`; god/lock paths `indra/newview/llviewermenu.cpp:4889-4916`, `indra/newview/llpanelobject.cpp:1936-1947` | `LibFopSLop.Client/ObjectController.cs:933-976`; builder `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:117-129`; public field gate `LibFopSLop.Client/ObjectsClient.cs:102-107,295-301` | Missing: active circuit; one root per message instead of the viewer's root batch; PERM_BASE (1) and PERM_OWNER (2) fields and `Override=true` are not expressible. |
| `ObjectSaleInfo` | `LLSelectMgr::selectionSetObjectSaleInfo` `indra/newview/llselectmgr.cpp:5084-5092`, rows `:5657-5664`; click-action follow-up `indra/newview/llpanelpermissions.cpp:1269-1297` | `LibFopSLop.Client/ObjectController.cs:454-479`; builder `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:373-382` | Missing: active circuit; one root per message; no ObjectClickAction follow-up when the sale state changes a default Buy/Touch action. |
| `ObjectOwner` | `LLSelectMgr::sendOwner` `indra/newview/llselectmgr.cpp:4773-4798`; god take `indra/newview/llviewermenu.cpp:4900-4906` | `LibFopSLop.Client/ObjectController.cs:481-506`; builder `LibFopSLop.Protocol/Wire/SimMessages.Ownership.cs:7-18` | Missing: active circuit; one root per message; `HeaderData.Override=true` is hard-coded false. |
| `ObjectGroup` | `LLSelectMgr::sendGroup` `indra/newview/llselectmgr.cpp:4804-4808`, header `:5524-5531` | `LibFopSLop.Client/ObjectController.cs:508-530`; builder `LibFopSLop.Protocol/Wire/SimMessages.Ownership.cs:20-28` | Missing: active circuit; one root per message. |
| `ObjectIncludeInSearch` | `LLSelectMgr::selectionSetIncludeInSearch` `indra/newview/llselectmgr.cpp:2922-2938`; flag send `LLViewerObject::setIncludeInSearch/setFlags` `indra/newview/llviewerobject.cpp:7184-7187,7276-7287`; template `scripts/messages/message_template.msg:9140` | `LibFopSLop.Client/ObjectController.cs:533-556`; builder `LibFopSLop.Protocol/Wire/SimMessages.Ownership.cs:31-39`; encoding `LibFopSLop.Client/ClientSession.Objects.cs:52-55` | Missing: active circuit; one root per message; Unencoded template is zero-coded; the viewer's extra ObjectFlagUpdate side effect is absent. |
| `ObjectFlagUpdate` | `LLViewerObject::updateFlags` `indra/newview/llviewerobject.cpp:7246-7274`; physics setters `indra/newview/llselectmgr.cpp:2757-2854`; child permission delegation `indra/newview/llviewerobject.cpp:7034-7054` | `LibFopSLop.Client/ObjectController.cs:746-791`; `LibFopSLop.Client/ClientSession.ObjectPhysics.cs:26-103`; builders `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:215-249` | Missing: active circuit; linked child parts rejected; owner-only gate where the viewer checks effective `permModify()`. |
| `MultipleObjectUpdate` | `LLSelectMgr::sendMultipleUpdate` `indra/newview/llselectmgr.cpp:4704-4761`, `sendSelectionMove :8839-8890`; flags `indra/newview/llselectmgr.h:59-64`; scale `indra/newview/llmanipscale.cpp:1148-1180`; dispatch `:5826-5890` | `LibFopSLop.Client/ObjectController.cs:181-258`; builder `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:341-371` | Missing: active circuit; one ObjectData row per send, so the viewer's up-to-254-object move/scale batch is not expressible. |
| `ObjectBuy` | `LLSelectMgr::sendBuy` `indra/newview/llselectmgr.cpp:4826-4848`, header `:5558-5566`; callers `indra/newview/llfloaterbuy.cpp:324`, `llfloaterbuycontents.cpp:289` | `LibFopSLop.Client/ClientSession.Money.cs:201-236`; builder `LibFopSLop.Protocol/Wire/SimMessages.ObjectBuy.cs:12-34` | Missing: active circuit; `AgentData.GroupID` always empty instead of the active group; one root per message. |
| `ObjectPayPrice` | None: no template, send or handler exists in the viewer revision | `LibFopSLop.Client/ClientSession.PayAndSpin.cs:7-9`; codec `LibFopSLop.Protocol/Wire/SimMessages.PayAndCamera.cs:15-49` | FULL as a non-wire DTO: this is the decoded `PayPriceReply` payload; assess through RequestPayPrice/PayPriceReply, not as a message. |
| `RequestPayPrice` | `LLFloaterPay::payViaObject` `indra/newview/llfloaterpay.cpp:381-388` | `LibFopSLop.Client/ClientSession.PayAndSpin.cs:20-49`; builder `LibFopSLop.Protocol/Wire/SimMessages.PayAndCamera.cs:7-13` | Missing: active circuit instead of the object's region host. |
| `PayPriceReply` | Handler `LLFloaterPay::processPayPriceReply` `indra/newview/llfloaterpay.cpp:225-354`, registration `:388`; special values `:242-265`, four-button cap `:267-269` | Dispatch `LibFopSLop.Client/ClientSession.cs:730-732`; `LibFopSLop.Client/ClientSession.PayAndSpin.cs:51-66`; codec `LibFopSLop.Protocol/Wire/SimMessages.PayAndCamera.cs:15-49` | FULL: ObjectID, DefaultPayPrice and all ButtonData rows are decoded and correlated; hide/default display and the four-button UI clamp are UI-only. |
| `ObjectSpinStart` | `LLToolGrabBase::startSpin` `indra/newview/lltoolgrab.cpp:333-354` | `LibFopSLop.Client/ClientSession.PayAndSpin.cs:69-76`; builder `LibFopSLop.Protocol/Wire/SimMessages.PayAndCamera.cs:51-54` | Missing: active circuit; root rotation baseline not captured and event reports identity; reliable send where the viewer sends unacknowledged. |
| `ObjectSpinUpdate` | `LLToolGrabBase::handleMouseMove` spin branch `indra/newview/lltoolgrab.cpp:562-590` | `LibFopSLop.Client/ClientSession.PayAndSpin.cs:82-89`; builder `LibFopSLop.Protocol/Wire/SimMessages.PayAndCamera.cs:61-67` | Missing: active circuit; no camera-relative delta composition onto a retained baseline; reliable send. |
| `ObjectSpinStop` | `LLToolGrabBase::stopSpin` `indra/newview/lltoolgrab.cpp:357-388` | `LibFopSLop.Client/ClientSession.PayAndSpin.cs:91-98`; builder `LibFopSLop.Protocol/Wire/SimMessages.PayAndCamera.cs:56-59` | Missing: active circuit; reliable send where the viewer sends unacknowledged. |
| `ObjectSelect` | `LLSelectMgr::selectObjectOnly` `indra/newview/llselectmgr.cpp:453-502`; family `sendSelect :5276-5290`, calls `:560-572,642-649` | `LibFopSLop.Client/ObjectController.cs:882-931` (send `:900`) | Missing: active circuit; one object instead of a family/rect batch; selection is not retained (always deselected after the property read). |
| `ObjectDeselect` | `LLSelectMgr::deselectObjectAndFamily` `indra/newview/llselectmgr.cpp:864-945`; `deselectAll :4898-4927` | `LibFopSLop.Client/ObjectController.cs:914-929` (send `:919`) | Missing: active circuit; one local id instead of all selected nodes; no persistent selection to deselect. |
| `ObjectProperties` | Handler registration `indra/newview/llstartup.cpp:3032`; `LLSelectMgr::processObjectProperties` `indra/newview/llselectmgr.cpp:5922-6131` | Dispatch `LibFopSLop.Client/ClientSession.cs:745-747`; `LibFopSLop.Client/ObjectController.cs:1264-1299`; parser `LibFopSLop.Protocol/Wire/SimMessages.Objects.cs:396-465` | FULL: every template field including masks, sale, aggregate permission bytes, category, inventory serial/ids, names and TextureID list is parsed, sequence-guarded and applied to observed state. |
| `ObjectPropertiesFamily` | Handler registration `indra/newview/llstartup.cpp:3033`; `LLSelectMgr::processObjectPropertiesFamily` `indra/newview/llselectmgr.cpp:6134-6220` (RequestFlags branches `:6170-6184`) | Dispatch `LibFopSLop.Client/ClientSession.cs:718-720`; `LibFopSLop.Client/ClientSession.PropertiesFamily.cs:8-10,53-74`; parser `LibFopSLop.Protocol/Wire/SimMessages.PropertiesFamily.cs:16-48` | Missing: RequestFlags is parsed but dropped from the public record/event, so the OBJECT_PAY_REQUEST owner-unmute and COMPLAINT_REPORT_REQUEST reporter branches cannot be observed or applied. |
| `RequestObjectPropertiesFamily` | `LLSelectMgr::requestObjectPropertiesFamily` `indra/newview/llselectmgr.cpp:5904-5918`; pay `indra/newview/llfloaterpay.cpp:575-584`; reporter `indra/newview/llfloaterreporter.cpp:351-357` | `LibFopSLop.Client/ClientSession.PropertiesFamily.cs:24-51`; builder `LibFopSLop.Protocol/Wire/SimMessages.PropertiesFamily.cs:7-14` | Missing: active circuit; RequestFlags is always 0, so OBJECT_PAY_REQUEST (0x04) and COMPLAINT_REPORT_REQUEST (0x02) replies cannot be requested. |

## Systemic findings

1. **Outbound routing is active-region only (24/24 sends).** Every viewer send in this set is
   addressed to the target object's `getRegion()->getHost()` or grouped per region by
   `LLSelectMgr::sendListToRegions` (`indra/newview/llselectmgr.cpp:5826-5890`). The library's
   object-command path and `SendRawAsync` path both use the single session circuit
   (`LibFopSLop.Client/ClientSession.Objects.cs:50-60`; `LibFopSLop.Client/ClientSession.cs:310-314`).
   `WorldObjectSnapshot.RegionHandle` is recorded but never used for routing, and the neighbour
   links are not used for object commands, so objects in any other region cannot be edited.

2. **Owner-only editing gate vs effective modify permission.** `EnsureOwnedAsync` requires
   `OwnerId == own agent` and the owner-mask modify bit
   (`LibFopSLop.Client/ObjectController.cs:1076-1089`). The viewer gates shape, texture, material,
   click behavior, physics/flag and link edits on the effective `permModify()` flag, which is set for
   group-owned and granted-modify objects and delegates from a child to its root
   (`indra/newview/llviewerobject.cpp:7034-7054`; e.g. `llselectmgr.cpp:2862-2871`,
   `llpanelvolume.cpp:289`, `llpanelface.cpp:1094-1096`). Group-owned or gifted-modify objects are
   therefore not editable by the library.

3. **Child-part editing is mostly blocked.** The viewer can texture, shape, material, click-action,
   extra-parameter and physics/flag-edit a linked child selected with Edit Linked Parts, sending that
   part's local id. The library rejects `ParentLocalId != 0` for ObjectImage, ObjectShape,
   ObjectMaterial, ObjectClickAction, ObjectExtraParams and ObjectFlagUpdate (and its public API has
   tests asserting those rejections). Only transforms support child parts.

4. **Missing wire values and branches.** Duplicate and duplicate-on-ray always send an empty group
   id, always set CREATE_SELECTED and always send one source root; ObjectBuy always sends an empty
   group id; ObjectPermissions cannot send PERM_BASE/PERM_OWNER or `Override=true`;
   ObjectOwner cannot send `Override=true`; RequestObjectPropertiesFamily always sends RequestFlags 0
   and ObjectPropertiesFamily does not expose them; ObjectExtraParams cannot encode ExtendedMesh or
   ReflectionProbe.

5. **Selection is a one-shot read helper, not a model.** `GetPropertiesAsync` sends ObjectSelect for
   one local id and always sends ObjectDeselect in `finally`
   (`LibFopSLop.Client/ObjectController.cs:882-931`). The viewer keeps a multi-object selection alive
   and uses it as the subscription for later ObjectProperties pushes, so the library cannot hold a
   selection, batch it, or receive simulator-driven property updates.

6. **Encoding/reliability mismatches.** ObjectIncludeInSearch is an Unencoded template
   (`scripts/messages/message_template.msg:9140`) but is not in the object-command zero-code
   blocklist, so it is compressed (`LibFopSLop.Client/ClientSession.Objects.cs:52-55`). The three
   spin messages are sent by the viewer with `sendMessage` after `newMessageFast`, which leaves
   `mSendReliable = false` (`indra/llmessage/message.cpp:4149-4182`; `indra/newview/lltoolgrab.cpp:353,379,589`),
   while the library sends every object command reliable and ACK-tracked
   (`LibFopSLop.Client/ClientSession.Objects.cs:12-14,55`).

7. **Missing protocol side sends.** The viewer converts physics shape NONE to CONVEX_HULL with
   ObjectFlagUpdate during delink (`indra/newview/llselectmgr.cpp:5208-5225`); toggling
   include-in-search also emits ObjectFlagUpdate through `setFlags`
   (`indra/newview/llviewerobject.cpp:7184-7187,7276-7287`); and changing sale state can emit
   ObjectClickAction (`indra/newview/llpanelpermissions.cpp:1269-1297`). None of these companion
   sends exists in the library.

## Largest gaps, in order

1. No per-object region routing for any of the 24 outbound messages.
2. No child-part editing for shape, texture, material, click action, extra parameters or flags.
3. Owner-only permission gate blocks group-owned/granted-modify edits the viewer allows.
4. Missing duplicate group/flags/null-ray-target values and multi-root batching.
5. No persistent or multi-object selection model; ObjectSelect/ObjectDeselect are one-shot.
6. Missing ObjectPermissions PERM_BASE/PERM_OWNER/Override and ObjectOwner Override branches.
7. Missing extra-parameter types ExtendedMesh and ReflectionProbe.
8. RequestFlags are not exposed or settable for the properties-family pair.
9. Spin baseline/composition is absent and spin reliability differs from the viewer.
10. IncludeInSearch zero-codes an Unencoded template and skips the companion ObjectFlagUpdate.

## Correction to the requested list

`ObjectPayPrice` is not a template message at this viewer revision. It was audited as the library's
decoded `PayPriceReply` DTO; the actual pay-price wire behavior is covered by RequestPayPrice (send)
and PayPriceReply (handler). There is no separate direction or field set to implement for the name.
