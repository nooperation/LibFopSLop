# Inventory and money LLUDP parity audit

Viewer root: `D:\libs\viewer`, revision `8d33f671515dbc14cc15b10038c5afe21be0a99d` (read-only).
Library root: `C:\Users\Nop\source\repos\LibFopSLop`. All paths below are repo-relative; viewer paths
are relative to the viewer root. This is a source-to-source audit only. No library or test code was
modified and no live session was used.

Scope: the 21 requested LLUDP template messages. For each message the table and detailed sections
trace the viewer's actual send construction or registered handler and the code that applies the
result, then the library's codec, session dispatch and workflow. Template names, prehash constants
and seed lists are not treated as evidence. Rendering- and UI-only effects are excluded; protocol
state, events, validation, sequencing, readback, failure and cleanup are included.

## Summary

| Verdict | Count |
|---|---:|
| Fully implemented | 6 |
| Deficient (`Missing`) | 15 |
| Total messages | 21 |

Fully implemented: `SaveAssetIntoInventory`, `RemoveInventoryFolder`, `RemoveInventoryObjects`,
`DerezContainer`, `RemoveInventoryItem`, `DeRezAck`.

By family:

| Family | Full | Missing |
|---|---:|---:|
| Money and purchases (`MoneyBalanceRequest`, `MoneyBalanceReply`, `MoneyTransferRequest`, `ObjectBuy`) | 0 | 4 |
| Personal inventory receive (`SaveAssetIntoInventory`, `RemoveInventoryFolder`, `RemoveInventoryObjects`, `DerezContainer`, `RemoveInventoryItem`) | 5 | 0 |
| Personal inventory writes (`UpdateCreateInventoryItem`, `BulkUpdateInventory`, `CopyInventoryItem`, `MoveInventoryItem`, `CreateInventoryItem`) | 0 | 5 |
| Task and object inventory (`MoveTaskInventory`, `RemoveTaskInventory`, `DeRezObject`, `DeRezAck`, `RezObject`, `RezScript`, `UpdateTaskInventory`) | 1 | 6 |

## Biggest gaps

1. **`DeRezObject` is take-copy only.** The library sends one object with `Destination = 1`
   (`DRD_ACQUIRE_TO_AGENT_INVENTORY`); the viewer also deletes to Trash, takes, saves into task
   inventory, returns to owner and force-takes, batches up to 250 roots per packet across 254
   packets, and permits a transferable/copyable object the agent does not own.
2. **`RezObject` cannot represent several normal viewer rez paths.** `RemoveItem` is always false,
   `FromTaskID` is always null, `RayTargetID` is always null, and `RezSelected` is always true.
   Rezzing a no-copy or Trash item, rezzing from object contents, and rezzing onto an object are all
   absent.
3. **Task-inventory mutation is metadata-only and personal-owner-only.** `UpdateTaskInventory`
   changes name/description but never permissions, flags or sale info; `RezScript` hardcodes a null
   active group and LSL subtype and has no `NewScriptInfo` template; group-owned modifiable objects
   are rejected across all task-inventory operations.
4. **`BulkUpdateInventory` loses folder and full-item state.** The UDP parser skips `FolderData`
   entirely and reduces item rows to IDs; the event-queue form is ignored unless a library copy is
   pending and never publishes item notifications; the viewer's wear-on-arrival purchase follow-up
   has no equivalent.
5. **Money workflows are narrower than the viewer's.** The public API can send only a resident gift
   (`TRANS_GIFT`): group payees, object pay (`TRANS_PAY_OBJECT`) and upload charges
   (`TRANS_UPLOAD_CHARGE`) are absent, there is no affordability check and failed gifts end as a
   timeout. The login-time balance request is missing and duplicate transaction replies are not
   suppressed.
6. **`ObjectBuy` lacks the viewer's fields and checks.** The library sends a null GroupID, defaults
   CategoryID to null instead of resolving `FT_OBJECT`/`FT_ROOT_INVENTORY`, and performs none of
   the single-root, sale-info, owner, transfer or affordability validation the viewer performs
   before sending.
7. **`MoveInventoryItem` has no receive path.** Server-pushed moves and renames are ignored. The
   send path also cannot rename and never batches rows, unlike the viewer's Trash and Lost-and-Found
   paths.
8. **`CreateInventoryItem` is hardcoded.** TransactionID, NextOwnerMask and the subtype
   (WearableType) are fixed; Lua script subtype selection and caller-supplied permissions are not
   possible, and only five asset/inventory type pairs are reachable.
9. **`MoveTaskInventory` cannot move a non-copyable item.** The viewer moves such an item and then
   removes the source task entry; the library rejects it and requires the source to remain. It also
   requires an owned world root, while the viewer sender accepts any object local id.
10. **`RemoveTaskInventory` rejects group-owned modifiable objects**, although the viewer's remove
    path only requires `object->permModify()`.

## Per-message evidence

| Message | Viewer path and symbol | Library path | Verdict and deficiency summary |
|---|---|---|---|
| `MoneyBalanceRequest` | `indra/newview/llstatusbar.cpp:430-452 LLStatusBar::sendMoneyBalanceRequest`; startup call `indra/newview/llstartup.cpp:1986` | `LibFopSLop.Protocol/Wire/SimMessages.Money.cs:29-35 RequestMoneyBalance`; `LibFopSLop.Client/ClientSession.Money.cs:15-98 GetMoneyBalanceAsync/HandleMoneyBalanceQuery` | Missing: no login-time request; no doubled retry/timeout budget. |
| `MoneyBalanceReply` | Registration `indra/newview/llstartup.cpp:3036`; handler `indra/newview/llviewermessage.cpp:4517-4570 process_money_balance_reply`; extended block `:4659-4700` | Dispatch `LibFopSLop.Client/ClientSession.cs:632`; `LibFopSLop.Client/ClientSession.Money.cs:100-134 ObserveMoneyBalance`; codec `LibFopSLop.Protocol/Wire/SimMessages.Money.cs:37-74` | Missing: no duplicate TransactionID suppression. |
| `MoneyTransferRequest` | `indra/newview/llviewermessage.cpp:376-412 give_money`; object/group pay `indra/newview/llfloaterpay.cpp:570-572,596`; upload charge `indra/newview/llviewermenufile.cpp:1337-1352` | Codec `LibFopSLop.Protocol/Wire/SimMessages.MoneyTransfer.cs:12-34`; `LibFopSLop.Client/ClientSession.Money.cs:141-196 GiveMoneyAsync/PumpGiftReplyAsync` | Missing: only resident gift; no group/object/upload transaction types; no affordability check; failed gifts become timeouts. |
| `ObjectBuy` | `indra/newview/llselectmgr.cpp:4826-4850 LLSelectMgr::sendBuy/packBuyObjectIDs`, `:5558-5566 packAgentGroupAndCatID`; checks `indra/newview/llviewermenu.cpp:4152-4206,5742-5758`; category `indra/newview/llfloaterbuy.cpp:315-324`, `indra/newview/llfloaterbuycontents.cpp:265-289` | Codec `LibFopSLop.Protocol/Wire/SimMessages.ObjectBuy.cs:12-34`; `LibFopSLop.Client/ClientSession.Money.cs:201-254 BuyObjectAsync/PumpPurchaseReplyAsync`; public API `LibFopSLop.Client/ObjectsClient.cs:519-540` | Missing: null GroupID and default-null CategoryID; no eligibility/owner/transfer/affordability checks. |
| `SaveAssetIntoInventory` | Registration `indra/newview/llinventorymodel.cpp:4136-4138`; handler/apply `:4342-4378 processSaveAssetIntoInventory` (ignores NewAssetID, marks item changed if found) | Codec `LibFopSLop.Protocol/Wire/SimMessages.InventoryNotifications.cs:32-46`; dispatch `LibFopSLop.Client/ClientSession.cs:759-761`; `LibFopSLop.Client/ClientSession.InventoryNotifications.cs:42-48`; event `:7` | Fully implemented. |
| `RemoveInventoryFolder` | Registration `indra/newview/llinventorymodel.cpp:4130-4132`; handler `:4305-4320`; apply `:4280-4302 removeInventoryFolder` | Codec `LibFopSLop.Protocol/Wire/SimMessages.InventoryNotifications.cs:61-92`; dispatch `LibFopSLop.Client/ClientSession.cs:759-761`; `LibFopSLop.Client/ClientSession.InventoryNotifications.cs:49-56`; event `:10` | Fully implemented. |
| `RemoveInventoryObjects` | Registration `indra/newview/llinventorymodel.cpp:4133-4135`; handler `:4323-4339`; applies folder then item removal | Codec `LibFopSLop.Protocol/Wire/SimMessages.InventoryNotifications.cs:94-141`; dispatch `LibFopSLop.Client/ClientSession.cs:759-761`; `LibFopSLop.Client/ClientSession.InventoryNotifications.cs:57-64`; event `:13` | Fully implemented. |
| `DerezContainer` | Registration `indra/newview/llstartup.cpp:3039`; handler `indra/newview/llviewermessage.cpp:5889-5892 process_derez_container` (deprecated no-op) | Codec `LibFopSLop.Protocol/Wire/SimMessages.InventoryNotifications.cs:48-59`; dispatch `LibFopSLop.Client/ClientSession.cs:759-761`; `LibFopSLop.Client/ClientSession.InventoryNotifications.cs:65-71`; event `:19` | Fully implemented. |
| `RemoveInventoryItem` | Registration `indra/newview/llinventorymodel.cpp:4127-4129`; handler `:4264-4277`; apply `:4233-4262 removeInventoryItem` | `LibFopSLop.Client/InventoryObservation.cs:93-110 PublishInventoryRemovals`; dispatch `LibFopSLop.Client/ClientSession.cs:762-764`; event `LibFopSLop.Client/InventoryObservation.cs:10` | Fully implemented. |
| `UpdateCreateInventoryItem` | Registration `indra/newview/llinventorymodel.cpp:4124-4126`; handler `:4147-4167`; apply `:4169-4228 messageUpdateCore` | Parser `LibFopSLop.Protocol/Wire/SimMessages.Inventory.cs:30-109,111-133`; dispatch `LibFopSLop.Client/ClientSession.cs:765-767`; `LibFopSLop.Client/ClientSession.InventoryLifecycle.cs:99-119`; event `LibFopSLop.Client/ClientSession.InventoryNotifications.cs:25-36` | Missing: drops SimApproved=false rows; full item payload not surfaced/applied; no AIS refresh. |
| `BulkUpdateInventory` | Registration `indra/newview/llinventorymodel.cpp:4139-4141`; handler/apply `:4382-4569`; generic dispatcher `:117-160`, registration `:3779` | Parser `LibFopSLop.Protocol/Wire/SimMessages.Inventory.cs:30-109,111-133`; dispatch `LibFopSLop.Client/ClientSession.cs:765-767`; `LibFopSLop.Client/ClientSession.InventoryLifecycle.cs:99-119,121-154` | Missing: FolderData skipped; item payload lost; event-queue form gated on pending copies and not published; no wear-on-arrival. |
| `CopyInventoryItem` | `indra/newview/llviewerinventory.cpp:1297-1319 copy_inventory_item` (NewName at `:1315`) | Codec `LibFopSLop.Protocol/Wire/SimMessages.Inventory.cs:5-16`; `LibFopSLop.Client/ClientSession.InventoryLifecycle.cs:35-82`; reply parser `:35-109` | Missing: NewName cannot be supplied. |
| `MoveInventoryItem` | Sends `indra/newview/llviewerinventory.cpp:566-579 updateParentOnServer`, `:1431-1450 move_inventory_item`, Trash batch `indra/newview/llinventorybridge.cpp:554-570`, Lost-and-Found batch `indra/newview/llinventorymodel.cpp:3507-3526`; handler/apply `:4142,4572-4625` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Inventory.cs:18-28`; `LibFopSLop.Client/ClientSession.InventoryLifecycle.cs:164-200`; dispatch list `LibFopSLop.Client/ClientSession.cs:759-770` has no case | Missing: no inbound handler; no batching or rename on send. |
| `CreateInventoryItem` | `indra/newview/llviewerinventory.cpp:1146-1242 create_inventory_item`; callers `:1251-1266` (calling card), `:1270-1281` (wearable), `indra/newview/lllandmarkactions.cpp:323-330`; Lua subtype `indra/newview/llviewerinventory.cpp:1789-1800` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Inventory.cs:135-152`; `LibFopSLop.Client/ClientSession.PersonalInventoryCreation.cs:23-87`; public creators `LibFopSLop.Client/InventoryClient.cs:89-102,132-137,162-166,203-207` | Missing: hardcoded TransactionID/NextOwnerMask/subtype; only five type pairs; no localized-name mapping. |
| `MoveTaskInventory` | `indra/newview/llviewerobject.cpp:2953-2977 LLViewerObject::moveInventory`; callers `indra/newview/llinventorybridge.cpp:5516`, `indra/newview/llpreview.cpp:412`, `indra/newview/llmaterialeditor.cpp:1976` | Codec `LibFopSLop.Protocol/Wire/SimMessages.ObjectInventoryCopy.cs:5-13`; `LibFopSLop.Client/ClientSession.TaskInventoryCopy.cs:15-152` | Missing: no move-and-remove for non-copyable items; owned-world-root restriction. |
| `RemoveTaskInventory` | `indra/newview/llviewerobject.cpp:3664-3683 LLViewerObject::removeInventory`; UI checks `indra/newview/llpanelobjectinventory.cpp:338-340,382-390` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Scripts.cs:7-14`; `LibFopSLop.Client/ClientSession.ObjectInventoryRemoval.cs:9-46` | Missing: group-owned modifiable objects rejected. |
| `DeRezObject` | Destinations `indra/newview/llselectmgr.h:68-82`; send builders `indra/newview/llviewermenu.cpp:4984-5085,5094-5185`, `:5209-5212`, `:5238-5253`, `:5522-5540`; delete path `indra/newview/llselectmgr.cpp:5569-5585` | Codec `LibFopSLop.Protocol/Wire/SimMessages.ObjectInventoryCopy.cs:15-30`; `LibFopSLop.Client/ClientSession.ObjectInventoryCopy.cs:18-142` | Missing: take-copy destination only; one object per request; ownership required; null GroupID. |
| `DeRezAck` | Registration `indra/newview/llstartup.cpp:3042`; handler `indra/newview/llviewermessage.cpp:531-534 process_derez_ack` (busy count only) | Codec `LibFopSLop.Protocol/Wire/SimMessages.ObjectInventoryCopy.cs:33-38`; dispatch `LibFopSLop.Client/ClientSession.cs:768-770`; `LibFopSLop.Client/ClientSession.ObjectInventoryCopy.cs:157-165` | Fully implemented. |
| `RezObject` | `indra/newview/lltooldraganddrop.cpp:1846-1953 LLToolDragAndDrop::dropObject` (RemoveItem `:1874-1878,1950`; FromTaskID `:1902,1943`; RayTargetID `:1880-1893,1947`) | Codec `LibFopSLop.Protocol/Wire/SimMessages.InventoryRez.cs:32-54`; `LibFopSLop.Client/ClientSession.InventoryObjectRez.cs:12-52`; `LibFopSLop.Client/ObjectController.cs:80-88` | Missing: false RemoveItem; null FromTaskID; null RayTargetID; always RezSelected. |
| `RezScript` | `indra/newview/llviewerobject.cpp:2825-2868 LLViewerObject::saveScript`; fallback callers `indra/newview/llpanelcontents.cpp:354-366`, `indra/newview/llscripteditorws.cpp:2091-2102` | Codec `LibFopSLop.Protocol/Wire/SimMessages.Scripts.cs:44-73`; `LibFopSLop.Client/ClientSession.ObjectInventory.cs:26-120`; `LibFopSLop.Client/ClientSession.PersonalTaskScriptInsertion.cs:16-109` | Missing: null GroupID; no NewScriptInfo template; LSL subtype only; group-owned objects rejected. |
| `UpdateTaskInventory` | `indra/newview/llviewerobject.cpp:3733-3764 LLViewerObject::updateInventory`; callers `indra/newview/llfloaterbulkpermission.cpp:356-361`, `indra/newview/lltooldraganddrop.cpp:1019-1050,2055` | Codec `LibFopSLop.Protocol/Wire/SimMessages.InventoryRez.cs:56-66`; `LibFopSLop.Client/ClientSession.ObjectInventoryMetadata.cs:14-72`; insertions `LibFopSLop.Client/ClientSession.ObjectNotecards.cs:128`, `LibFopSLop.Client/ClientSession.ObjectSpecialAssets.cs:161` | Missing: only name/description mutable; group-owned objects rejected; no arbitrary asset insertion. |

## Detailed findings

### MoneyBalanceRequest — Missing

- Viewer: `LLStatusBar::sendMoneyBalanceRequest` sends AgentData AgentID/SessionID and
  `MoneyData.TransactionID = null` on the region host (`indra/newview/llstatusbar.cpp:430-452`). It
  is called during startup to seed the initial balance (`indra/newview/llstartup.cpp:1986`) and uses
  double the default reliable retry budget with a ping-based timeout (`llstatusbar.cpp:450-452`).
- Library: `SimMessages.RequestMoneyBalance` writes the same AgentData plus a null transaction id
  (`LibFopSLop.Protocol/Wire/SimMessages.Money.cs:29-35`); `HandleMoneyBalanceQuery` sends it only
  after an explicit `GetBalanceAsync` call (`LibFopSLop.Client/ClientSession.Money.cs:79-97`).
- Missing: there is no login/region-entry request, so `MoneyClient.ObservedBalance` remains null
  until the caller asks; and the request uses the generic three-retry, one-second policy
  (`LibFopSLop.Protocol/Udp/ReliableCircuit.cs:27-29`), not the viewer's doubled startup budget.

### MoneyBalanceReply — Missing

- Viewer: `process_money_balance_reply` reads TransactionID, MoneyBalance, SquareMetersCredit,
  SquareMetersCommitted and Description, applies all three balance values and only then handles the
  optional `TransactionInfo` block (`indra/newview/llviewermessage.cpp:4517-4570,4659-4700`). A
  30-entry recent-transaction deque suppresses duplicate notifications for the same transaction id
  (`:4547-4564`).
- Library: `TryReadMoneyBalance` accepts the extended block optionally and rejects trailing bytes
  (`LibFopSLop.Protocol/Wire/SimMessages.Money.cs:37-74`); `ObserveMoneyBalance` filters by agent and
  monotonic packet sequence and publishes every newer reply as `MoneyBalanceUpdatedEvent`
  (`LibFopSLop.Client/ClientSession.Money.cs:100-134`).
- Missing: transaction-id deduplication. Replayed transaction rows produce duplicate events.

### MoneyTransferRequest — Missing

- Viewer: `give_money` validates amount/region/target and affordability, packs source, destination,
  group flag, amount, AP_EMPTY aggregate permissions, transaction type and description, and sends
  reliably (`indra/newview/llviewermessage.cpp:376-412`). The same message is used for group payees
  (`llfloaterpay.cpp:596`), object pay with `TRANS_PAY_OBJECT` (`llfloaterpay.cpp:570-572`) and paid
  uploads with a null destination and `TRANS_UPLOAD_CHARGE` (`llviewermenufile.cpp:1337-1352`).
- Library: `SimMessages.MoneyTransferRequest` can encode any flags/transaction type
  (`LibFopSLop.Protocol/Wire/SimMessages.MoneyTransfer.cs:12-34`), but the public
  `GiveMoneyAsync` hardcodes flags 0, a resident destination and `TRANS_GIFT` 5001
  (`LibFopSLop.Client/ClientSession.Money.cs:141-155`). `PumpGiftReplyAsync` matches only a
  successful type-5001 row with the same amount (`:180-195`).
- Missing: group-bit transfers, object pay, upload charges, a local affordability check, and
  handling of a failed transfer reply (the viewer renders `PaymentFailure` from `TransactionSuccess`
  at `llviewermessage.cpp:4746-4747,4772`; the library ignores `Success == false` and times out at
  `ClientSession.Money.cs:162-165`).

### ObjectBuy — Missing

- Viewer: `LLSelectMgr::sendBuy` packs AgentID, SessionID, the active group id
  (`gAgent.getGroupID()`), CategoryID and one ObjectData row per root object
  (`indra/newview/llselectmgr.cpp:4826-4850,5558-5566`). Before sending, the UI requires exactly
  one root, valid sale info, one owner, transfer permission and a price not above the balance
  (`indra/newview/llviewermenu.cpp:4152-4206,5742-5758`). CategoryID is `FT_OBJECT` for an object
  sale and `FT_ROOT_INVENTORY` for a contents sale (`indra/newview/llfloaterbuy.cpp:315-324`,
  `indra/newview/llfloaterbuycontents.cpp:265-289`).
- Library: the codec supports a GroupID and multiple ObjectData rows
  (`LibFopSLop.Protocol/Wire/SimMessages.ObjectBuy.cs:12-34`), but `BuyObjectAsync` sends exactly
  one item and `Guid.Empty` for GroupID (`LibFopSLop.Client/ClientSession.Money.cs:201-213`).
  `ObjectsClient.BuyAsync` defaults CategoryID to `Guid.Empty` and only checks nonzero object id and
  nonnegative price (`LibFopSLop.Client/ObjectsClient.cs:519-540`).
- Missing: active group, default category resolution, single-root/for-sale/owner/transfer checks,
  the affordable-price check, and any correlation of the returned `TRANS_OBJECT_SALE` reply to the
  requested object or amount (`ClientSession.Money.cs:238-250`).

### SaveAssetIntoInventory — Fully implemented

- Viewer: registration `indra/newview/llinventorymodel.cpp:4136-4138`; `processSaveAssetIntoInventory`
  checks AgentID, reads ItemID and, if the item exists, accounts the change and notifies inventory
  observers; the template's NewAssetID is explicitly ignored (`:4342-4378`). Busy-count handling is
  UI-only.
- Library: `TryReadSaveAssetIntoInventory` parses AgentID, ItemID and NewAssetID and requires an
  exact body (`LibFopSLop.Protocol/Wire/SimMessages.InventoryNotifications.cs:32-46`); dispatch
  checks readiness (`LibFopSLop.Client/ClientSession.cs:759-761`); the handler checks the agent and
  publishes `InventoryAssetSavedEvent(ItemId, NewAssetId)` (`ClientSession.InventoryNotifications.cs:42-48,7`).
- No viewer-observable behavior is missing. The library additionally surfaces NewAssetID, which the
  current viewer ignores.

### RemoveInventoryFolder — Fully implemented

- Viewer: registration `indra/newview/llinventorymodel.cpp:4130-4132`; handler `:4305-4320` checks
  AgentID and `removeInventoryFolder` deletes every known folder id and notifies (`:4280-4302`).
- Library: parser reads AgentID, ignores SessionID, and returns the complete FolderData list
  (`LibFopSLop.Protocol/Wire/SimMessages.InventoryNotifications.cs:61-92`); the handler checks the
  agent and publishes `InventoryFoldersRemovedEvent` with every folder id
  (`LibFopSLop.Client/ClientSession.InventoryNotifications.cs:49-56,10`).
- No fields or removal targets are lost; the library is event-based rather than keeping a local
  `LLInventoryModel`.

### RemoveInventoryObjects — Fully implemented

- Viewer: registration `indra/newview/llinventorymodel.cpp:4133-4135`; handler `:4323-4339` applies
  `removeInventoryFolder` and then `removeInventoryItem` and notifies.
- Library: parser reads AgentID and both variable blocks, returning the complete folder and item id
  lists (`LibFopSLop.Protocol/Wire/SimMessages.InventoryNotifications.cs:94-141`); the handler
  publishes `InventoryObjectsRemovedEvent(FolderIds, ItemIds)`
  (`LibFopSLop.Client/ClientSession.InventoryNotifications.cs:57-64,13`).
- Both block lists and the agent filter are covered.

### DerezContainer — Fully implemented

- Viewer: registration `indra/newview/llstartup.cpp:3039`; `process_derez_container` is a deprecated
  no-op that only logs (`indra/newview/llviewermessage.cpp:5889-5892`). The current viewer applies
  no state from this message.
- Library: `TryReadDerezContainer` parses ObjectID and Delete and requires the exact body
  (`LibFopSLop.Protocol/Wire/SimMessages.InventoryNotifications.cs:48-59`); the handler publishes
  `ContainerDerezedEvent(ObjectId, Delete)`
  (`LibFopSLop.Client/ClientSession.InventoryNotifications.cs:65-71,19`).
- The viewer has no observable effect to reproduce; the library decodes more than the current
  viewer consumes.

### RemoveInventoryItem — Fully implemented

- Viewer: registration `indra/newview/llinventorymodel.cpp:4127-4129`; handler `:4264-4277` checks
  AgentID and `removeInventoryItem` deletes every known ItemID and notifies (`:4233-4262`).
- Library: `PublishInventoryRemovals` validates the exact 33-byte header plus one 16-byte GUID per
  block, checks agent and session, skips null ids and publishes `InventoryItemRemovedEvent` for
  every remaining item (`LibFopSLop.Client/InventoryObservation.cs:93-110`); dispatch at
  `LibFopSLop.Client/ClientSession.cs:762-764`.
- Every row the viewer can delete is surfaced as an event.

### UpdateCreateInventoryItem — Missing

- Viewer: registration `indra/newview/llinventorymodel.cpp:4124-4126`;
  `processUpdateCreateInventoryItem` calls `messageUpdateCore`, which checks AgentID, unpacks every
  InventoryData row into a full `LLViewerInventoryItem` (name, description, permissions, sale info,
  flags, CRC), updates the model and notifies observers; then it fires the callback and schedules an
  AIS item fetch (`:4147-4167,4169-4228`). SimApproved and TransactionID are not consulted.
- Library: `TryReadInventoryCopyReplies` reads AgentID, requires the non-bulk approved byte to be
  1, then TransactionID, then rows, but returns only callback/item/folder/asset
  (`LibFopSLop.Protocol/Wire/SimMessages.Inventory.cs:30-109,111-133`). The dispatcher publishes
  `InventoryItemNotifiedEvent` and completes copy callbacks
  (`LibFopSLop.Client/ClientSession.InventoryLifecycle.cs:99-119`;
  `ClientSession.InventoryNotifications.cs:25-36`).
- Missing: rows with SimApproved false are dropped although the viewer applies them; the item
  payload is discarded rather than surfaced or applied; and no full-item AIS refresh follows the
  summary event.

### BulkUpdateInventory — Missing

- Viewer: registration `indra/newview/llinventorymodel.cpp:4139-4141`; the UDP handler unpacks every
  FolderData row and calls `updateCategory` plus `scheduleFolderFetch`, unpacks every ItemData row
  into the full item, updates the model and schedules an item fetch, notifies observers, then matches
  the transaction id for wear-on-arrival (`:4382-4569`). The generic event-queue dispatcher applies
  the same document unconditionally (`:117-160,3779`).
- Library: the shared parser skips FolderData (`LibFopSLop.Protocol/Wire/SimMessages.Inventory.cs:53-69`)
  and discards the item fields (`:70-101,111-133`); the UDP path publishes only
  callback/item/folder/asset (`LibFopSLop.Client/ClientSession.InventoryLifecycle.cs:99-119`). The
  event-queue path returns when no library copy is pending and, when it runs, only completes
  callbacks and object-copy observations (`:121-154`).
- Missing: folder state, full item state, unconditional event-queue handling and item notifications,
  and the wear-on-arrival follow-up for purchase transaction ids
  (`indra/newview/llinventorymodel.cpp:4548-4561`).

### CopyInventoryItem — Missing

- Viewer: `copy_inventory_item` sends AgentData and one InventoryData row with CallbackID,
  OldAgentID, OldItemID, NewFolderID and the caller's NewName (`indra/newview/llviewerinventory.cpp:1297-1319`).
- Library: `SimMessages.CopyInventoryItem` writes the same fields with an empty NewName
  (`LibFopSLop.Protocol/Wire/SimMessages.Inventory.cs:5-16`);
  `CopyInventoryItemAsync` supplies a callback and destination, waits for the
  UpdateCreateInventoryItem/BulkUpdateInventory reply and reads the new parent back through AIS
  (`LibFopSLop.Client/ClientSession.InventoryLifecycle.cs:35-82,99-119`).
- Missing: rename-on-copy. The viewer's callers can change the copied item's name; the library can
  only keep the source name.

### MoveInventoryItem — Missing

- Viewer send: `updateParentOnServer` sends one row with the stamp flag and a null NewName
  (`indra/newview/llviewerinventory.cpp:566-579`); `move_inventory_item` accepts a NewName
  (`:1431-1450`); the Trash path batches rows (`indra/newview/llinventorybridge.cpp:554-570`) and
  the lost-and-found recovery batches them too (`indra/newview/llinventorymodel.cpp:3507-3526`).
- Viewer receive: registration `indra/newview/llinventorymodel.cpp:4142`; `processMoveInventoryItem`
  checks AgentID and applies each row's FolderID and optional NewName to the item model
  (`:4572-4625`).
- Library: the codec only builds one row and always an empty NewName
  (`LibFopSLop.Protocol/Wire/SimMessages.Inventory.cs:18-28`); `MoveInventoryItemAsync` sends one
  item and reads the parent back through AIS
  (`LibFopSLop.Client/ClientSession.InventoryLifecycle.cs:164-200`); there is no dispatch case for
  this message (`LibFopSLop.Client/ClientSession.cs:759-770`).
- Missing: server-pushed moves/renames, batch sends and rename-on-move.

### CreateInventoryItem — Missing

- Viewer: `create_inventory_item` resolves a canonical name, then sends CallbackID, FolderID, the
  caller's TransactionID, NextOwnerMask, Type, InvType, WearableType/subtype, Name and Description
  (`indra/newview/llviewerinventory.cpp:1146-1242`). Callers create calling cards (`:1251-1266`),
  wearables (`:1270-1281`), landmarks (`indra/newview/lllandmarkactions.cpp:323-330`), scripts
  (including an `SST_LUA` subtype when the region advertises Lua scripts) and the other item types
  (`llviewerinventory.cpp:1789-1800`).
- Library: `SimMessages.CreateInventoryItem` hardcodes a null transaction, `0x7FFFFFFF`
  next-owner mask and subtype 0 (`LibFopSLop.Protocol/Wire/SimMessages.Inventory.cs:135-152`).
  `CreatePersonalInventoryItemAsync` validates the folder, sends, waits for its callback and reads
  back the item and type-specific asset (`LibFopSLop.Client/ClientSession.PersonalInventoryCreation.cs:23-87`).
- Missing: caller-supplied TransactionID/NextOwnerMask/subtype (including Lua script subtype),
  localized-name canonicalization, and all item types outside notecard, script, gesture, settings
  and material (`LibFopSLop.Client/InventoryClient.cs:89-102,132-137,162-166,203-207`).

### MoveTaskInventory — Missing

- Viewer: `LLViewerObject::moveInventory` sends AgentData with the destination FolderID and one
  InventoryData row with LocalID/ItemID to the object's region; after sending, if the task item is
  not copyable it deletes the source task entry and advances the expected serial
  (`indra/newview/llviewerobject.cpp:2953-2977`).
- Library: `CopyTaskInventoryItem` encodes the same fields
  (`LibFopSLop.Protocol/Wire/SimMessages.ObjectInventoryCopy.cs:5-13`); `CopyObjectInventoryItemAsync`
  requires an owned, copyable, non-link source and an owned world root, sends, waits for the
  BulkUpdateInventory reply and verifies that the source remains unchanged
  (`LibFopSLop.Client/ClientSession.TaskInventoryCopy.cs:15-152`).
- Missing: no-copy move-and-remove (`TaskInventoryCopy.cs:29-33,107-112`) and operation on
  child/attachment objects (`:38-42`); the viewer sender has no root or copy requirement
  (`llviewerobject.cpp:2953-2966`).

### RemoveTaskInventory — Missing

- Viewer: `LLViewerObject::removeInventory` sends AgentData and one InventoryData row, then deletes
  the item locally and advances the expected serial (`indra/newview/llviewerobject.cpp:3664-3683`).
  The UI permits removal when `object->permModify()` is true, which includes group-granted modify
  (`indra/newview/llpanelobjectinventory.cpp:338-340,382-390`; `llviewerobject.cpp:7034-7054`).
- Library: `SimMessages.RemoveTaskInventory` matches the wire fields
  (`LibFopSLop.Protocol/Wire/SimMessages.Scripts.cs:7-14`); `RemoveObjectInventoryItemAsync`
  requires personal ownership plus the owner modify bit, then sends and polls the task inventory
  until the item disappears (`LibFopSLop.Client/ClientSession.ObjectInventoryRemoval.cs:9-46`).
- Missing: group-owned modifiable objects, because `EnsureOwnedAsync` requires
  `properties.OwnerId == login().Agent` (`LibFopSLop.Client/ObjectController.cs:1076-1086`).

### DeRezObject — Missing

- Viewer: the destination enum covers save-to-agent-inventory, acquire-to-agent-inventory,
  save-to-task-inventory, attachment, take, force-god, Trash, attachment-to-inventory, return to
  owner and return to last owner (`indra/newview/llselectmgr.h:68-82`). Senders include the delete
  path (`indra/newview/llselectmgr.cpp:5569-5585`), the multi-packet take/derez path
  (`indra/newview/llviewermenu.cpp:5094-5185`), save-to-contents (`:5209-5212`), take copy
  (`:5238-5253`), take (`:5522-5540`) and return (`:6404`). Packet count is derived from the root
  list, up to 250 roots per packet and 254 packets (`:5121-5165`).
- Library: `TakeObjectCopy` hardcodes Destination 1 (`ACQUIRE_TO_AGENT_INVENTORY`), a fresh
  transaction id, PacketCount 1, PacketNumber 0 and one ObjectData row
  (`LibFopSLop.Protocol/Wire/SimMessages.ObjectInventoryCopy.cs:15-30`); the only caller is
  `TakeObjectCopyCoreAsync`, which requires an owned copyable world root in the active region
  (`LibFopSLop.Client/ClientSession.ObjectInventoryCopy.cs:18-47`).
- Missing: every other destination, multi-object/multi-packet batching, the active group id
  (`Guid.Empty` at `ClientSession.ObjectInventoryCopy.cs:46` versus `llviewermenu.cpp:5152`), and
  take-copy of a transferable/copyable object the agent does not own
  (`llviewermenu.cpp:5061-5068` versus the ownership check at
  `ClientSession.ObjectInventoryCopy.cs:27-34`).

### DeRezAck — Fully implemented

- Viewer: registration `indra/newview/llstartup.cpp:3042`; `process_derez_ack` ignores
  TransactionID/Success and only decrements the busy counter (`indra/newview/llviewermessage.cpp:531-534`).
- Library: `TryReadObjectDerezAck` parses TransactionID and Success and requires the exact body
  (`LibFopSLop.Protocol/Wire/SimMessages.ObjectInventoryCopy.cs:33-38`); `ObserveObjectDerezAck`
  fails the matching pending object-inventory copy when Success is false, otherwise leaves the
  inventory readback to complete the operation
  (`LibFopSLop.Client/ClientSession.ObjectInventoryCopy.cs:157-165`).
- The viewer has no headless success state to reproduce; the library's failure correlation is a
  superset.

### RezObject — Missing

- Viewer: `LLToolDragAndDrop::dropObject` sends AgentData with the active group id, RezData with
  FromTaskID, BypassRaycast, RayStart/RayEnd, RayTargetID, RayEndIsIntersection, RezSelected,
  RemoveItem and the permission slam, then the full InventoryData row
  (`indra/newview/lltooldraganddrop.cpp:1846-1953`). RemoveItem is forced true for non-copyable
  items (`:1874-1878`), FromTaskID is the source task id (`:1902,1943`), RayTargetID is set when
  dropping on an object (`:1880-1893,1947`), RezSelected follows edit mode (`:1905,1949`) and the
  original is deleted locally on remove (`:1990-1995`).
- Library: `RezInventoryObject` writes a caller-supplied group, then hardcodes a null FromTaskID,
  null RayTargetID, false RayEndIsIntersection, true RezSelected and false RemoveItem, followed by
  the permission slam and full item (`LibFopSLop.Protocol/Wire/SimMessages.InventoryRez.cs:32-54`).
  `RezInventoryObjectCoreAsync` accepts only an owned, copyable, non-group-owned personal item with
  asset/inventory type 6 and verifies the created object and original retention
  (`LibFopSLop.Client/ClientSession.InventoryObjectRez.cs:12-52`).
- Missing: no-copy/Trash rez with RemoveItem, task-inventory rez via FromTaskID, on-object rez via
  RayTargetID, and the viewer's edit-mode-dependent RezSelected.

### RezScript — Missing

- Viewer: `LLViewerObject::saveScript` sends AgentData AgentID/SessionID/**active GroupID**,
  UpdateBlock ObjectLocalID/Enabled, the full InventoryBlock from `LLViewerInventoryItem::packMessage`
  and, for an asset-less new script with a template id, a NewScriptInfo TemplateID block
  (`indra/newview/llviewerobject.cpp:2825-2868`). Fallback callers are
  `indra/newview/llpanelcontents.cpp:354-366` and `indra/newview/llscripteditorws.cpp:2091-2102`
  and carry the requested subtype in the item's flags.
- Library: `SimMessages.RezScript` writes a null active group, the local id, enabled flag, full
  inventory item and a zero NewScriptInfo block count
  (`LibFopSLop.Protocol/Wire/SimMessages.Scripts.cs:44-73`). `CreateObjectScriptCoreAsync` uses the
  `CreateTaskInventoryItem` capability when granted, otherwise this fallback
  (`LibFopSLop.Client/ClientSession.ObjectInventory.cs:26-120`); personal script insertion uses the
  same builder (`ClientSession.PersonalTaskScriptInsertion.cs:16-109`).
- Missing: active-group GroupID, NewScriptInfo/TemplateID, new-script subtype selection (including
  Lua), and operation on group-owned modifiable objects (the viewer send path has no personal-owner check at
  `indra/newview/llviewerobject.cpp:2825-2868`; the library requires it at
  `LibFopSLop.Client/ClientSession.ObjectInventory.cs:28`,
  `LibFopSLop.Client/ObjectController.cs:1076-1086`).

### UpdateTaskInventory — Missing

- Viewer: `LLViewerObject::updateInventory` sends UpdateData LocalID/Key and the full item built
  from the edited `LLViewerInventoryItem`, so name, description, permissions, flags, sale info, CRC
  and transaction id all travel (`indra/newview/llviewerobject.cpp:3733-3764`). Callers include the
  bulk permission dialog (`indra/newview/llfloaterbulkpermission.cpp:356-361`) and drag-and-drop of
  accepted inventory items (`indra/newview/lltooldraganddrop.cpp:1019-1050,2055`).
- Library: `SimMessages.UpdateTaskInventory` hardcodes Key 0 and writes a full item
  (`LibFopSLop.Protocol/Wire/SimMessages.InventoryRez.cs:56-66`). The metadata workflow rebuilds the
  item from unchanged AIS fields and replaces only Name/Description, then verifies preservation
  (`LibFopSLop.Client/ClientSession.ObjectInventoryMetadata.cs:14-72`). Notecard insertion
  (`ClientSession.ObjectNotecards.cs:128`) and gesture/material/settings insertion
  (`ClientSession.ObjectSpecialAssets.cs:161`) use the same builder.
- Missing: permission, flag and sale-info updates (the permission-dialog path); group-owned
  modifiable objects (`ObjectInventoryMetadata.cs:16`, `ObjectController.cs:1076-1086`); and
  arbitrary asset-type insertion, since only notecard, gesture, material and settings have an
  insertion workflow.

## Notes

- All viewer paths are relative to `D:\libs\viewer`; all library paths are relative to
  `C:\Users\Nop\source\repos\LibFopSLop`. This audit was source-only; no live grid behavior or
  packet capture was used.
- Template definitions and prehash constants were used only to check field order. Every verdict is
  based on a viewer send construction or registered handler and its consumer.
- For receive-only inventory notifications the library is event-based rather than an
  `LLInventoryModel` clone. `Fully implemented` means every message field and every id the viewer
  would act on is surfaced as an event with the viewer's agent check and ordering; it does not mean
  the library keeps a local inventory cache.
- `DerezContainer` and `DeRezAck` are marked full on the same principle: the current viewer's
  handlers are a deprecated no-op and a UI busy-count decrement, and the library decodes the
  messages and uses failure/state where headless work needs it.
