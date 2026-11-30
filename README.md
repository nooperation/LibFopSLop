# LibFopSLop

LibFopSLop is a headless Second Life client for text chat and avatar movement in the initial region. The existing `LibFopSLop.slnx` contains `Protocol` (LLUDP and HTTP), `Client` (headless session API), `Cli` (terminal UI and live smoke checks), `LiveTests` (minimal live experiment runner), and `Tests` (offline xUnit). All projects target `net11.0` using the installed .NET SDK 11.0.100. The libraries do not need the official viewer or its template at runtime.

See [LLUDP message coverage](docs/udp-message-coverage.md) for the complete official message-template inventory and current implementation status. The table can be regenerated from a configurable local viewer checkout with `tools/Generate-UdpMessageCoverage.ps1`. See the [parity audit ledger](docs/parity-audit.md) for dated source/offline/live evidence and known blockers.

## Build and run

From the solution directory:

```powershell
dotnet build .\LibFopSLop.slnx
dotnet test .\LibFopSLop.slnx
dotnet run --project LibFopSLop.Cli
```

`dotnet test` runs the offline xUnit suite. It uses synthetic packets, fake HTTP and UDP transports, and simulated time for timeout tests. It does not read credentials, use the viewer checkout, or contact the live grid.

Enter a Second Life username (`Resident` is implied for a one-part name) and a password at the hidden prompt. Choose `last`, `home`, or a start location like `Region Name/128/128/25`. The region component also accepts percent-encoded names copied from the viewer, such as `Sandbox%20-%20Weapons%20testing%20%28no%20damag/233/188/21`; it is decoded once, and literal `+` characters remain unchanged. Once `RegionEntered` appears, ordinary lines are sent as nearby chat. Use `/quit` or Ctrl+C to log out. A `PeerConfirmed` outcome means a validated simulator reply was received; `TimedOut` means the socket closed locally without it.

The CLI collects interactive passwords in `SecureString`, hashes them before starting a session, and clears the temporary plaintext buffers. The session and HTTPS login request still need the legacy password-equivalent verifier; do not log it or the request body.

Closing a Windows console window (including Alt+F4 when the host sends a console close event) gives the CLI up to three seconds to attempt logout. SIGTERM also requests orderly shutdown on Unix. An immediate process kill, debugger stop, or power loss can bypass cleanup: the simulator may continue to show the avatar until it detects that the circuit is gone. Use `/quit` or Ctrl+C when you need to see the logout result.

## Headless API

Use `await using var client = new SecondLifeClient();`. Consume `ReadEventsAsync()` on one independent task, then call `ConnectAsync(username, password, start, token)`. `ConnectAsync` completes only after the initial simulator's circuit ACK, region handshake reply ACK, and a matching movement confirmation. Do not send before completion. `client.Chat.SendNearbyAsync(text, token)` queues channel-zero normal speech in the reliable local circuit. `ChatAcknowledgedEvent` reports a simulator ACK for one or more queued sends; it does **not** confirm that another viewer displayed them. A `ChatDeliveryUnconfirmedEvent` indicates local retries expired without an ACK.

Feature clients are stable properties on `SecondLifeClient`. Use `Chat` for nearby chat, direct IM and conferences; `Movement` for controls and locomotion modes; `Objects` for observed primitives, creation, properties, root editing, and owned-object removal; `Inventory` for personal and Library folders, items, and offers; and `Appearance` for wearing items and managing outfits. `Groups`, `Friends`, `Teleport`, `Names`, `Avatar`, and `Capabilities` cover their respective features. The old flat feature methods have been removed; for example, migrate `SendInstantMessageAsync` to `client.Chat.SendDirectAsync` and `FetchInventoryFolderAsync` to `client.Inventory.FetchFolderAsync`.

Use `Scripts` for explicit script consent. Subscribe to `ScriptPermissionRequestEvent` or inspect `Scripts.PendingPermissions`, then call `Scripts.AnswerPermissionsAsync(request.Id, selectedPermissions, token)`. Pass `ScriptPermissions.None` to deny. Nothing is granted automatically, including debit permission. Only supported requested bits can be granted; unknown/estate/land/experience permissions cannot be granted through this API. Experience-associated prompts can be denied but not accepted. Object and owner names are unverified display labels, not ownership evidence. Pending prompts expire after two minutes, replacements invalidate previous local IDs, and bounded-state exhaustion is reported. A returned task and `ReplyQueued` event mean only that a reliable answer was queued; require the script's runtime result to prove consent.

Script dialogs use `ScriptDialogRequestEvent` and `Scripts.PendingDialogs`. `ReplyDialogAsync` chooses the original button index and exact label; `SubmitTextAsync` answers text boxes with up to 250 UTF-8 bytes, including an empty answer; `DismissDialogAsync` ignores locally without sending chat. Invalid, oversized, wrong-kind, expired and replaced answers fail explicitly. Dialogs from locally muted objects/owners are filtered before publication. The same bounded monotonic prompt store handles dialog and permission lifetimes. Only script-observed chat proves delivery; queued replies do not. Neither dialog text nor image/link metadata is rendered or opened.

`Scripts.RequestPermissionRevocationAsync(objectId, permissions, token)` queues revocation of this avatar's permissions on that object's scripts. Only `TriggerAnimation` and `OverrideAnimations` are server-supported revocation bits; other/empty masks are rejected rather than sent and silently dropped. The default selects both bits. This does not stop already-running animations, stand the avatar or revoke other avatars' permissions. A `ScriptPermissionRevocationRequestedEvent` is only local submission; script state readback is required.

`Money.GetBalanceAsync(token)` requests a read-only own-agent balance reply. `Money.ObservedBalance` is null until a validated reply arrives, not an assumed zero; `MoneyBalanceUpdatedEvent` exposes immutable currency, land-credit and optional raw transaction metadata. Queries serialize, require a newer pure reply than the actor's pre-send snapshot, reject failure, and time out rather than accepting ACKs or cached balances. The viewer's null transaction ID is preserved, so this is not a uniquely correlated banking transaction or a transaction history. Financial descriptions and amounts are not printed by live checks.

```csharp
// Submit the full set of held controls whenever it changes.
await client.Movement.SetInputAsync(MovementControls.Forward, token);
await client.Movement.SetInputAsync(MovementControls.Forward | MovementControls.TurnLeft, token);
await client.Movement.SetInputAsync(MovementControls.Forward, token); // Turn released.
await client.Movement.SetInputAsync(MovementControls.None, token);    // Forward released.
```

No timer or periodic caller update is needed. Release input on focus loss as well as key-up. Cancellation does not undo already-applied input; call `SetInputAsync(None)` or `StopAsync()` to stop. `PulseAsync` is an optional short, self-releasing input for scripts and the text console, not the movement model for a viewer.

The event stream is single-consumer and drops the oldest buffered event under sustained backlog rather than slowing protocol traffic. The same client can start another connection after the old one finishes closing. `DisconnectAsync()` returns a `LogoutOutcome`; canceling its wait does not cancel the bounded logout attempt. Canceling startup initiates best-effort cleanup. Disposal also logs out if possible and ends the event stream.

### Observing changes

Use `Subscribe<T>()` for independent typed subscriptions. Subscribe before connecting to see initial avatar and object adds. Each subscription has its own bounded queue; a slow consumer gets an error rather than silently missing changes. Dispose subscriptions when finished. Events are not replayed, and subscriptions survive reconnects until disposed; discard old scene state on disconnect.

```csharp
using var names = client.Subscribe<DisplayNameUpdatedEvent>();
using var scene = client.Subscribe<SceneEntityChangedEvent>(); // Or AvatarChangedEvent / WorldObjectChangedEvent.
using var removals = client.Subscribe<InventoryItemRemovedEvent>();

await client.ConnectAsync(username, password, cancellationToken: token);
await Task.WhenAll(WatchNamesAsync(), WatchSceneAsync(), WatchInventoryAsync(), WatchRemovalsAsync());

async Task WatchNamesAsync()
{
    await foreach (var change in names.ReadAllAsync(token))
        Console.WriteLine($"{change.Update.Name.AgentId}: {change.Update.OldDisplayName} -> {change.Update.Name.DisplayName}");
}

async Task WatchSceneAsync()
{
    await foreach (var change in scene.ReadAllAsync(token))
        Console.WriteLine($"{change.GetType().Name} {change.Change}: {change.Entity.Id} at {change.Entity.Position}");
}

async Task WatchInventoryAsync()
{
    await foreach (var change in client.Inventory.WatchItemsAsync([sourceFolderId, destinationFolderId], cancellationToken: token))
        Console.WriteLine($"Inventory {change.Change}: {change.Item.Name} in {change.Item.ParentId}");
}

async Task WatchRemovalsAsync()
{
    await foreach (var change in removals.ReadAllAsync(token))
        Console.WriteLine($"Simulator removed inventory item {change.ItemId}");
}
```

- **Names:** observes broadcasts delivered to this session, even when changing the connected account's display name is disabled. It is not a grid-wide feed.
- **Avatars and rezzed objects:** `Added` means first observed in the current scene, not newly created. `Updated` means a subsequent full update. `Moved` means position or parent changed. `Removed` means the entity left the client's scene, which does not establish that it was destroyed. Positions are parent-relative on linked or seated entities; unparented positions are region-local. This is not a full scene or appearance decoder.
- **Personal inventory:** `WatchItemsAsync` polls direct items in the given folders. Existing items are emitted as `Added` on the first read. To detect a move, watch both folders; `LeftScope` alone does not prove deletion. The separate `InventoryItemRemovedEvent` reports explicit simulator removal notifications where delivered. Folder contents are not a transactional snapshot across multiple requests, and changes entirely between polls can be missed.

`client.Chat.DownloadServerMutesAsync(fileName)` uses the legacy xfer protocol: it sends one reliable `RequestXfer` with a random id, reassembles `SendXferPacket` rows (28-bit sequence plus the last-packet bit, declared size in packet 0), confirms each packet with `ConfirmXferPacket`, aborts with `AbortXfer(-1)` on cancellation or the 60 s deadline, and parses the server file as one `type uuid name|flags` line per entry. A `MuteListUpdate` from the simulator is downloaded automatically and published as `MuteListDownloadedEvent`; `client.Chat.ServerMutes` exposes the last fetched list, separate from `AppliedServerMutes`, which tracks this session's writes. A local filter still has to be applied with `Mute(id)`.

`client.Chat.Mute(id)` and `Unmute(id)` locally filter resident/object text before event publication. Muting a resident suppresses nearby chat from their objects and owner-addressed object IMs; muting an object suppresses that object's nearby chat and object IMs. Direct text, conference/group text, and typing from muted senders are also filtered. Configure mutes before connecting when possible. These are client-local preferences, retained across that client's reconnects, not a grid mute-list update; they do not block UDP traffic or retroactively remove queued events. `new SecondLifeClient(receiveNearbyChat: false)` disables nearby-chat publication entirely.

`client.Inventory.CreateNotecardAsync(folderId, name, description, token)` creates a personal notecard with simulator callback and inventory readback. `SaveNotecardAsync(itemId, text, token)` uses the free update capability and confirms the stored asset ID; `GetNotecardAsync(itemId, token)` downloads through inventory authorization and decodes exact UTF-8 text. Only owned, copyable plain version-2 notecards are supported; saving additionally requires modify permission. Text is limited to 65,536 UTF-8 bytes. Embedded inventory and unassigned assets are rejected explicitly. `PersonalNotecardSavedEvent` reports confirmed asset metadata. After an ambiguous creation failure, inspect the destination before retrying.

`client.Inventory.OfferItemAsync(recipientId, itemId, token)` submits an owned, copyable, transferable base-item offer and returns its transaction ID; submission is not delivery confirmation. Subscribe to `InventoryOfferEvent` before exchanging items. A resident offer's `ItemId` identifies the recipient's already-delivered copy, not the sender's original. `RespondToOfferAsync(transactionId, destinationFolderId, token)` verifies/moves that owned copy into the chosen ordinary folder; passing null moves only that copy to Trash. `InventoryOfferHandledEvent` confirms the decision's actual parent readback. Resident decisions do not send legacy accept/decline IMs or prove that the sender observed a human choice. Object/group responses remain reliable submissions, not completed-delivery confirmations. Folder offers and no-copy transfers are not supported by these base-item workflows.

`client.Objects.TakeCopyAsync(objectId, destinationFolderId, token)` saves an owned copyable world root to ordinary personal inventory and retains the world object. It requires a new matching inventory notification, fresh owner/creator/name/type/parent readback, uniqueness against the folder baseline, and fresh world-state retention. `ObjectInventoryCopyCreatedEvent.TransactionId` is the local request ID; `TransactionMatched` reports whether the simulator echoed it, and `AssetId` remains null when unavailable. Neither ACK nor a successful `DeRezAck` completes creation. Avoid source edits and concurrent same-name/creator inventory creation; after an ambiguous failure, inspect the destination before retrying. Destructive take/return and attachment/task/god destinations are excluded.

`client.Objects.RezInventoryAsync(itemId, new InventoryObjectPlacement(position), token)` rezzes an owned copyable personal inventory object without consuming it. Position is a surface endpoint; `Raycast` requires `RayStart` and uses the viewer's extended ray. The API confirms a new selected world root near that ray, fresh owner/creator/name, any supplied source-item reference, and inventory-original retention before emitting `InventoryObjectRezzedEvent`. `InventoryReferenceMatched` distinguishes a real item-reference echo from an unavailable one. Coalesced bundles, links, no-copy items, Library/Trash/task/notecard sources are excluded. Do not concurrently rez from another client for the same account; after an unconfirmed operation, inspect the scene before retrying. The API preserves stored object transforms rather than applying primitive creation defaults.

`client.Objects.UpdateInventoryMetadataAsync(objectId, itemId, name: ..., description: ..., cancellationToken: token)` edits owned modifiable task contents in an owned modifiable object. Omitted fields remain unchanged; an empty description clears it. Names require printable ASCII without `|` or surrounding whitespace; descriptions permit printable ASCII and LF without `|`, up to 127 bytes. Unsupported viewer-sanitized text is rejected before submission. Fresh inventory must confirm both effective fields, permissions and available asset identity before `ObjectInventoryItemMetadataChangedEvent`; available running state must remain unchanged. The operation does not upload/replace assets, restart scripts, transfer items or change permissions. Avoid concurrent metadata/permission edits through another client. Hidden asset identity cannot prove content preservation by itself; use a source/content download or script-defined effect when needed.

`Objects.CopyInventoryItemAsync(objectId, itemId, destinationFolderId, token)` copies one owned copyable task item from an owned world root into ordinary personal inventory. It requires a new-item peer notification, matching fresh owner/creator/name/description/types/parent, available asset consistency and unchanged source contents/runtime before `ObjectInventoryItemCopiedEvent`. `AssetIdentityMatched` is false when identity is hidden, not an assumed match. This uses the viewer's `MoveTaskInventory` copy path; no-copy destructive moves, links, attachments/children and group/non-owned authority are excluded. Avoid simultaneous matching-item creation or source edits; after an ambiguous result, inspect the destination before retrying.

`Objects.InsertScriptAsync(objectId, personalItemId, running: false, cancellationToken: token)` copies an owned copyable modifiable personal LSL script into an owned modifiable world root. It preserves the personal original and submits the viewer's `RezScript` inventory-drop packet once. Completion requires a unique new task item, matching permissions/metadata, exact authorized task and retained-personal source bytes/asset IDs, a peer `ScriptRunningReply` matching the requested running state, and a retained world root. `ObjectScriptInsertionResult`/`ObjectScriptInsertedEvent` expose the actual task item, asset and runtime state. New task IDs/creation dates can differ; last-owner attribution may become the personal owner. Running defaults to false and is not compiler or execution proof. Use explicit script replies to confirm execution. This needs `RequestTaskInventory`, personal inventory access and `EventQueueGet`; no-copy moves, replacement of an existing item, templates, children/attachments and group/Library authority are excluded. Inspect contents before retrying ambiguous failures.

`Objects.InsertNotecardAsync(objectId, personalItemId, token)` copies an owned copyable plain personal notecard into an owned modifiable world root using the viewer's reliable `UpdateTaskInventory` key-0 insertion, and preserves the personal original. Completion requires a unique new task item, matching copy metadata, exact authorized task and retained-personal asset bytes/asset IDs, and a retained world root before `ObjectNotecardInsertedEvent`. Copy permission is required on the source; modify is not. New task IDs/creation dates can differ and last-owner attribution may become the personal owner. `Objects.GetNotecardAsync(objectId, itemId, token)` downloads an owned copyable task notecard through task inventory authorization and decodes strict plain version-2 text without embedded inventory. Both need `RequestTaskInventory`; no-copy moves, embedded inventory, replacement of an existing task item, children/attachments and group/Library authority are excluded. Inspect contents before retrying ambiguous failures.

`Inventory.CreateScriptAsync(folderId, name, description, token)` creates a personal LSL script once, with the simulator's default source and full next-owner permissions. The API requires a correlated simulator callback and consistent owned copy/modify item metadata before returning or publishing `PersonalScriptCreatedEvent`. Subtype zero explicitly selects LSL rather than Lua; no world script is executed. Use `UploadScriptAsync` to replace its default source. Name/description limits match personal notecard creation. Inspect the destination before retrying ambiguous creation failures.

`Inventory.GetScriptSourceAsync(itemId, token)` reads owned copyable **and modifiable** personal LSL source through inventory authorization, including when metadata hides the asset UUID. `PersonalScriptSourceReadEvent` contains the actual transfer asset ID and exact strict UTF-8 source. Library, group-owned and permission-bypass reads are excluded. Source is bounded by the existing script-transfer limit; timeout/cancellation uses the existing transfer abort path. Do not log script content.

`Inventory.UploadScriptAsync(itemId, source, target, token)` updates an owned copyable modifiable personal LSL script through the free `UpdateScriptAgent` capability. The target defaults to `mono`; `lsl2`, `luau` and `lsl-luau` select the viewer's other editor targets. The call applies the uploader's compile answer exactly like the viewer save path: `PersonalScriptCompilationResult` reports `Compiled`, `UploadedAssetId` and the server error rows, but it does not fetch the source back. Read `GetScriptSourceAsync` when storage evidence is needed, and retain the previous text because a compiler rejection can still store invalid source. Stage-2 failures re-request a fresh uploader up to three rounds with a one-second pause; paid uploads and off-origin uploaders are refused. Source is strict Unicode without NUL, bounded to 1 MiB of UTF-8.

`DeleteTrashedItemAsync(itemId, token)` permanently deletes only that owned base item already in Trash and confirms its absence. It never purges all Trash. Prefer `TrashItemAsync` for reversible removal.

`ScriptControlsChangedEvent` exposes immutable simulator takeover/release rows with raw control masks and pass-to-agent flags. These are unattributed deltas, not a full-state snapshot. `client.Scripts.RequestControlReleaseAsync(token)` sends the ordinary viewer Release Keys request for this avatar's controls from all scripts; submission or ACK does not establish release. Observe the peer's release event. This does not automatically grant permission or change caller-held movement input.

`client.Movement.TeleportWithinRegionAsync(position, lookAt, token)` teleports within the current 256-meter region and returns the simulator's actual arrival, direction, location ID and raw flags. Stand first. It clears held input, blocks new movement while pending, and requires an own-agent `TeleportLocal`, not an ACK; rejection/30-second timeout fail explicitly. Arrival updates camera position, heading and flight mode and publishes `LocalTeleportCompletedEvent`. The server may adjust the landing position. Cross-region, landmark/home and lure teleports are not included, and cancellation cannot undo a request already sent.

Internally, each connection has one actor responsible for circuit ordering and teardown. Movement, objects, display names, and group administration have connection-scoped state owners; scene and pending workflow state are discarded on disconnect.

Only the official production grid and legacy Second Life agent/password credentials are supported. MFA, terms/critical-message confirmation, and login continuations that require a different endpoint or method are not implemented. A challenge is not a successful login. See [protocol notes](docs/protocol-notes.md) for the stage definitions and limitations.

### Owned objects

`client.Objects.GetObserved()` returns a connection-scoped snapshot of observed volumes. `ObjectChangedEvent` supplies immutable identity, parent, transform, update flags, legacy material and material flags, click action, primitive shape, extra parameters, hover `Text` and `TextColor`, linear `Velocity`/`Acceleration` and `AngularVelocity`, and any fetched properties; use an independent subscription rather than deriving reliable object state from the lossy legacy event stream. Hover text always accompanies a full update, so the field clears when `llSetText` is cleared, while compressed updates only carry it when the update flags include the text bit. Motion comes from terse updates and persists across full updates, as in the viewer. Live: `--feature object-hover-text` rezzes an object, uploads a script that calls `llSetText("LibFopSLop …", <1.0, 0.5, 0.0>, 1.0)`, and requires the observer's `ObjectUpdate` to deliver that text with the `FF 80 00 00` colour bytes; `--feature object-drag` promotes the test cube to physics, lifts it, and requires the observer's streamed terse velocity and acceleration to be non-zero.

`CreateAsync(new ObjectCreation(position) { ... }, token)` creates a cube, cylinder, sphere, or torus. `SurfacePoint` placement requires a known surface intersection; do not pass an arbitrary airborne point as a land hit. For simulator raycasting, set `Placement = ObjectPlacement.Raycast`, `RayStart`, and use `Position` as the ray end. The result contains the actual simulator position, not an invented terrain height. Creation is serialized and completes only after observing a new selected object near the requested ray and confirming its creator and owner through `ObjectProperties`.

`GetPropertiesAsync(id)` reads owner/creator/group IDs, permissions, sale information, inventory serial, names, and texture IDs from simulator selection replies. `SetNameAsync` and `SetDescriptionAsync` require ownership and modify permission, and wait for matching readback. `DeleteAsync` requires ownership and a root object, always sends `Force = false`, and waits for simulator scene removal. It does not purge personal inventory. Ordinary disappearance is not proof of destruction. Timeouts and cancellation never mean the workflow succeeded; an already-sent mutation can have an unknown outcome.

`GetInventoryAsync(id)` fetches an owned object's current contents through `RequestTaskInventory`. It returns a wrapping 16-bit inventory serial, available item details/permissions, and nullable script running, faulted, and runtime fields. Missing script state is unknown, not stopped. Each call fetches a complete snapshot without conditional-cache serials; ownership is refreshed first, but modify permission is not required for this read. Grids without the capability report a missing grant; the legacy UDP/file-transfer path is not implemented.

`RemoveInventoryItemAsync(id, itemId)` permanently removes one existing item from an owned modifiable object's contents. It sends once with a fresh simulator-local object ID and returns only after a full contents read no longer contains that UUID. `ObjectInventoryItemRemovedEvent` reports confirmed removal independently. This does not copy the item out or move it to personal Trash; save anything needed before removal. Other contents are not targeted, and ACKs alone do not complete the operation.

`CreateScriptAsync(id, name, description, enabled: false)` creates a default LSL script in a freshly confirmed owned, modifiable object. It prefers `CreateTaskInventoryItem`, otherwise uses the viewer's `RezScript` fallback. Creation is serialized with other object mutations and completes only after a unique new owned item appears in task inventory. It does not retry ambiguous creation failures. New scripts are disabled by default; `CreateScriptAsync(..., ScriptLanguage.Lua)` selects the Lua subtype and `luau` VM on the capability path, and the legacy `RezScript` fallback carries the subtype and optional `NewScriptInfo` template id. `GetScriptStateAsync(id, itemId)` separately requests running/compiler state and waits for a matching event-queue reply. `ObjectScriptStateEvent` is independently subscribable; missing compiler flags remain unknown.

`UploadScriptAsync(id, itemId, source, running: false, target, experience)` saves UTF-8 LSL source through the two-stage `UpdateScriptTask` capability. The target defaults to `mono` (`lsl2`, `luau` and `lsl-luau` are the viewer's other editor targets), and the optional experience id is sent with the task body. The result mirrors the viewer: it carries the uploader's compile answer only, with `State` null; call `GetScriptStateAsync` when running/runtime state must be observed. A missing `compiled` flag is a compile failure, not a malformed reply. Stage-2 failures re-request a fresh uploader up to three rounds with a one-second pause; paid uploads and off-origin uploaders are refused. Subscribe independently to `ObjectScriptCompilationEvent` or `ObjectScriptUploadResponseEvent`. Compilation and a running flag alone do not prove execution.

`GetScriptSourceAsync(id, itemId)` downloads an owned script's source through its simulator-authorized inventory identity, not a raw asset URL. It requires a freshly confirmed owned modifiable object and an owned copy/modify LSL-text item, and serializes with object mutations. The returned `ObjectScriptSource` includes exact UTF-8 text, the resolved asset UUID and received packet count; `ObjectScriptSourceEvent` is independently subscribable. The receiver requires transfer metadata, complete ordered bytes matching the declared size, and the final Done status. It handles duplicates and out-of-order packets, limits source to 1 MiB, packet payloads to 2,048 bytes, delayed packets to 100 and total packets to 2,048, and attempts a reliable abort on timeout/cancellation. Source and credentials are never included in default diagnostic strings. No disk/cache access, personal-inventory reads, or arbitrary asset downloads are added.

`SetScriptRunningAsync(id, itemId, running)` changes an owned modifiable script's enabled state and waits for matching simulator state readback. `RequestScriptResetAsync(id, itemId)` queues the viewer-backed reset request; its return and `ObjectScriptResetRequestedEvent` do **not** confirm reset or execution because the protocol has no reset-completion reply. Observe a script-defined effect separately. These operations share the object mutation serialization. `RegionEnteredEvent.Flags` preserves handshake flags, and `ScriptExecutionDisabled` reports the region-level skip-scripts flag; a clear flag does not establish parcel permission or actual execution.

`RequestTouchAsync(id)` queues the viewer's menu touch-start/touch-end pair for a currently observed object; ownership is not required to interact. It obtains a fresh local ID, uses zero drag offset and explicit unknown surface-pick fields, and queues both packets in one actor turn so cancellation cannot split the local pair. As in the viewer menu path, these packets are unreliable; local queueing and `ObjectTouchRequestedEvent` are not delivery or workflow confirmation. Observe an object-specific response. Surface picks, dragging and held grabs are not implemented.

`client.Movement.SitOnAsync(objectId, token)` requests an observed object seat with zero local pick offset; an overload accepts an explicit offset. It requires both a matching simulator approval and self-avatar parenting to the fresh object local ID. It preserves already-completed server seating even when the reply's AutoPilot flag is set. If approach is still needed, a bounded, straight-line walking controller waits for an observed position within 0.5 meters before sending AgentSit; manual input interrupts that controller without being overwritten by cleanup. This is not obstacle navigation, terrain clamping, flight approach, or moving/compound-linkset seat support. Timeout/cancellation leaves an unconfirmed outcome, not proof that the avatar stayed standing.

`GetStateAsync(id)` requests fresh full simulator state for an observed object. `SetTransformAsync(id, new ObjectTransform(Position: position, Rotation: rotation, Scale: scale))` edits a freshly confirmed owned, modifiable root and waits for matching full-state readback. Supply only the fields being changed. Positions are region-local, scales are meters, and rotations are normalized quaternions. `ApplyToLinkedSet` defaults to true; `UniformScale` requires a scale. Uniform scaling plus rotation uses two viewer-compatible packets rather than bundling an ignored rotation; this is not atomic. Confirmation covers the root's requested fields, not every child in a linkset. Custom shape parameters and surfaces remain unimplemented.

`SetPartTransformAsync(id, new ObjectPartTransform(Position: offset))` edits one linked child part using the viewer's "Edit linked parts" framing: the root's ownership and modify permission are checked, only the child's local ID is sent, and the linked-set flag is omitted. Completion requires fresh readback of the same parent plus the requested parent-relative fields. Positions are parent-relative offsets, so negative components are valid; uniform scale uses the same separate-rotation rule as roots. Roots use `SetTransformAsync`; attachments and unobserved parents are rejected.

`SetMaterialAsync(id, material)` changes the primitive's legacy physical material, not its textures or PBR materials. It preserves opaque upper material-byte flags; `WorldObjectSnapshot.Material` exposes the base material separately from `MaterialFlags`. The simulator can reset custom physics values when the base material changes; apply `SetPhysicsAsync` afterward when those values must be restored. `SetBehaviorAsync(id, new ObjectBehavior(Phantom: true))` changes any supplied physics, temporary-on-rez, or phantom flag, preserving unspecified values from a fresh simulator snapshot. Both require a modifiable owned root and matching readback. Temporary-on-rez objects can expire automatically; physics can move objects under simulator control. Behavior-only changes do not submit advanced physics parameters.

`Objects.GetPhysicsAsync(id, token)` reads an observed object's physics shape and nullable density, friction, restitution and gravity multiplier through `GetObjectPhysicsData`. `SetPhysicsAsync(id, new ObjectPhysicsChange(Friction: 0.65f), token)` edits a modifiable owned world root, preserving omitted physics values and current physics/temporary/phantom flags. Missing required values fail rather than becoming defaults. Root shape `None` is rejected; `Primitive` and `ConvexHull` are supported. Density uses the unchanged viewer field without unit conversion. Confirmation requires capability readback and fresh preserved flags, not an ACK. `ObjectPhysicsPropertiesChangedEvent` publishes immutable capability and resolvable current-region event-queue observations. Avoid concurrent edits through another client; cancellation cannot undo an already-submitted change.

`Objects.SetClickActionAsync(id, ObjectClickAction.Sit, token)` configures an owned modifiable root's default click-action metadata and requires matching fresh world-state readback. `WorldObjectSnapshot.ClickAction` exposes full/compressed observations, including unknown raw enum values; the setter accepts only defined actions. `Buy` requires an existing nonzero sale type and does not put the object up for sale. `Pay` does not establish that a script handles payments. Setting metadata never executes a click, buys/pays, seats an avatar, or opens media. Child and attachment edits remain excluded.

`Objects.SetSaleInfoAsync(id, new ObjectSale(ObjectSaleType.Copy, 25), token)` sets an owned modifiable root's for-sale type and non-negative price and requires matching `ObjectProperties` readback before `ObjectSaleUpdatedEvent`. The viewer sends roots only, so children are rejected. `NotForSale` transmits the supplied price unchanged; a newly created object may already report a nonzero price with no sale. This does not create a marketplace listing, list the object in search, validate money, or perform a purchase; a `Buy` click action still requires an existing nonzero sale type.

`Objects.DragAsync(id, destination, token)` performs a grab-driven move of an owned modifiable root: it sends the viewer's `ObjectGrab`, `ObjectGrabUpdate` and `ObjectDeGrab` sequence with a zero center offset and requires an observed position within 25 cm of the destination before `ObjectDraggedEvent`. The grab is released even when the updates or readback fail. Children, attachments, non-owned or non-modifiable objects and out-of-region targets are rejected. Physics, collision, settling, land-impact and region-boundary constraints are not modeled, so the simulator may clamp or refuse the requested position; a completed move cannot be undone by cancellation.

`Objects.SetSurfaceTextureAsync(id, face, textureId, token)` replaces one face texture on an owned modifiable root. It decodes the full-update legacy texture-entry block, changes only that face's UUID, re-encodes every face's color/scale/offset/rotation/bump/media/glow/material values unchanged, resends the object's observed media URL, and submits the viewer's reliable `ObjectImage` block. Confirmation requires a fresh full update whose decoded faces match the submitted block, plus a matching `ObjectProperties` face UUID, before `ObjectSurfaceUpdatedEvent`. Children/attachments, missing or malformed texture-entry data, out-of-range faces and empty UUIDs are rejected. This does not upload image assets, apply inventory no-copy rules, edit tint/scale/offset/glow/materials, or render.

`Objects.SetShapeParametersAsync(id, new ObjectShapeParameters { ProfileHollow = 2500, PathTwist = 30 }, token)` edits an owned modifiable root's packed viewer volume parameters. `ObjectShapeParameters` exposes all 18 wire quanta exactly as the viewer packs them (profile/path cuts, scale, shear, twist/taper, revolutions and skew); `WorldObjectSnapshot.Shape` exposes the same values from full updates, while compressed updates keep the last full shape. Completion requires matching full-state readback. `ObjectExtraParams` workflows (sculpt/mesh, light, flexi, particles) and child parts remain unimplemented; the simulator may constrain invalid combinations, which surfaces as an unconfirmed readback rather than silent normalization.

`SetPrimitiveKindAsync(id, kind)` converts a modifiable owned root between the four supported cube/cylinder/sphere/torus presets and verifies the complete quantized shape. `WorldObjectSnapshot.Kind` is non-null only for an exact supported preset without sculpt/mesh parameters. Custom, sculpted, and mesh shapes are rejected rather than overwritten. Rotation is not implicitly changed by a preset conversion.

`LinkAsync(rootId, childRootIds)` links owned modifiable roots, placing the requested root first on the wire and confirming the requested parts' parent IDs. `UnlinkAsync(objectIds)` extracts the specified owned modifiable parts and confirms that each becomes unparented. Each call accepts at most 254 distinct IDs in the current simulator. Results cover requested parts, not an enumeration of every existing descendant. Unknown parents and attachment extraction are rejected; advanced physics-shape normalization and larger batched selections are not implemented.

`SetPermissionsAsync(id, new ObjectPermissionChange(ObjectPermissionField.NextOwner, ObjectPermissionBits.Copy, false))` changes supported group, everyone, or next-owner permission bits on an owned root and verifies the entire affected mask. It does not expose base/owner-mask overrides or administrative powers. Ownership is required, but modify permission is not required merely to limit next-owner rights. Grants cannot exceed owner rights; everyone-copy requires owner copy/transfer, and next-owner permissions cannot disable both copy and transfer.

`SimulatorAlertEvent` exposes simulator notification text and structured parameters without assigning an unrelated alert to a particular outstanding operation. The live runner reports only known notification identifiers or sanitized categories, never arbitrary parameters.

### Avatar movement

`client.Animations.StartAsync(assetId)` and `StopAsync(assetId)` set one animation's server-signaled state. They return the latest known snapshot without sending if it already matches; otherwise they send once and require a matching self-avatar snapshot within 20 seconds. `SetPlayingAsync` exposes the same idempotent operation. `GetObserved()` returns the latest self snapshot, or null before any update. Independent `Subscribe<AvatarAnimationStateEvent>()` subscriptions receive complete snapshots for self and peers, including animation sequence numbers and available source identities. Every update is applied in arrival order (the viewer has no packet-sequence filter), with a 4,096-avatar session bound; `AvatarAnimationTrackingLimitEvent` explicitly reports loss of new peer tracking while reserving self tracking. These APIs do not load assets, render motion, automatically finish arbitrary non-looping animations, or reset animation overrides.

- `/move 800 forward` walks forward for 800 ms. Combine inputs, e.g. `/move 500 forward turn-left`. Use `back`, `left` and `right` (strafe), `turn-left` and `turn-right`, `look-up` and `look-down`, or `up` and `down` (jump/crouch on land, ascend/descend in flight). `/movement` lists the controls.
- `/run on|off` toggles running; `/fly on|off` starts flight or lets the simulator land the avatar. `/stop` releases movement input, `/sit` sits on the ground, and `/stand` stands up.
- `/hold forward` holds forward input until another movement command replaces it or `/stop` clears it. `/jump` (or `client.Movement.JumpAsync()`) replaces held input with a short upward press, without changing flight mode.
- The library equivalents are on `client.Movement`: `SetInputAsync`, `PulseAsync`, `SetRunningAsync`, `SetFlyingAsync`, `StopAsync`, `SitOnGroundAsync`, and `StandAsync`. These calls apply local input; they do not guarantee that the simulator allowed it. `AvatarPositionEvent` reports region-local self positions supplied by the simulator, not predicted positions.
- The client initializes hover height to the official viewer's neutral default (`0`) when the region grants `AgentPreferences`. This does not change the official viewer's local settings. `AvatarHoverInitializationEvent` reports the HTTP outcome independently of region entry. The opt-in `--live-smoke-test --verify-avatar` check waits for hover acceptance and a self-avatar position before logging out; it does not send movement input.
- `--live-smoke-test --verify-movement` also takes a short forward step with the first smoke profile and waits for simulator-reported horizontal displacement. Use an unobstructed starting location; the check can leave the avatar at a different position.
- `--live-smoke-test --verify-jump` uses the first smoke profile and checks for the simulator's airborne and landing transitions plus a drop in avatar height after the jump. Use a clear starting location on solid ground.

Object seating, click-to-walk, pathfinding, region crossings, and teleport are not implemented. This client does not load inventory, bake outfits, or render the avatar.

### Resident names

`client.Map.GetRegionAsync(name)` resolves one plain-text region name through ordinary, non-godlike map requests. It requires a matching own-agent, layer-2 reply and case-insensitive exact name within 20 seconds, and returns grid coordinates, derived region handle, raw access/flags, water height, agent-count byte and map image UUID. `MapRegionsEvent` exposes immutable reply pages independently. A valid region row takes precedence over the named access-255 search terminator; repeated rows for the same handle use the last metadata, while distinct existing handles remain an explicit ambiguity. An explicit named null-only reply reports nonexistence; unmatched/missing replies are unconfirmed rather than silently returning null. No prefix-search aggregation, tile download, map-item search, teleport, or parcel/region management is added.

`client.Names.SearchAsync(query)` searches account and display names through `AvatarPickerSearch`, returning up to 100 immutable matches. `MayHaveMore` means the page limit was reached, not that every matching resident was retrieved. Queries are trimmed, dots become spaces as in the viewer picker, and Unicode is UTF-8 escaped without form-style plus decoding. Queries are bounded to 255 UTF-8 bytes and reject controls or invalid Unicode. Missing grants, service rejection, malformed rows and duplicate identities are explicit errors; there is no legacy UDP search fallback or pagination.

`client.Names.GetAsync(agentId)` reads one resident's account/display name through `GetDisplayNames`. Neither read requires opting into display-name changes or waiting for a display-name event. They use the current region's grants and cancellation scope, with no grid-wide live feed implied.

`client.Avatar.GetProfileAsync(agentId)` reads the requested resident's `AgentProfile`, including available descriptions, image IDs, account flags, membership date, and published groups. Missing/withheld public fields remain nullable; missing presence is not offline. `Notes` are the authenticated client's private notes about that resident; the viewer's omitted-notes convention means empty text. Treat profile results and `ResidentProfileReceivedEvent` as potentially private and do not log their contents.

`client.Avatar.SetAboutAsync(text)` changes only the logged-in avatar's Second Life description. It sends one partial-field PUT and waits for exact profile readback, serialized with other description writes. Text must be valid LLSD XML and at most 65,000 UTF-8 bytes; empty text clears the description. Unspecified profile fields are never replaced. There is no server version/CAS guard, so another client's concurrent edit can still race with this write. A timeout or cancellation after sending has an unknown outcome, exposed through `ResidentProfileUpdateUnconfirmedEvent`.

`client.Avatar.SetFirstLifeAboutAsync(text)` provides the same validated, readback-confirmed workflow for the logged-in avatar's first-life description. Both APIs share serialization and text validation; unconfirmed events identify which description was being edited.

`client.Avatar.SetNotesAsync(agentId, text)` changes only this authenticated account's private notes about the specified resident. It does not edit that resident's public profile or their notes. The bound is 65,530 UTF-8 bytes; empty text clears the notes, including the server's sparse empty-notes reply. Like description writes, it sends once and confirms readback; unconfirmed events identify the field and target UUID without containing the private text.

`client.Avatar.SetAllowPublishAsync(value)` changes the logged-in avatar's profile publication flag; `SetHideAgeAsync(value)` changes its supported age-visibility flag. Both require a known setting in fresh owner-profile readback, send only that Boolean field, and confirm the result. Missing support is an explicit `ResidentProfileSettingUnavailable` error, not a false default or an attempted write. Publication readback does not prove search-index propagation.

Profile pictures use the `UploadAgentProfileImage` capability: `client.Avatar.UploadProfileImageAsync(jpeg2000)` posts the caller-encoded bytes, follows the one-time `uploader` URL the capability returns, and confirms the resulting `new_asset` through `AgentProfile` readback. The bytes must be JPEG2000 — a raw codestream is what the live grid accepted; a JP2 container was rejected by its decoder. The viewer caps the upload at 256×256 after encoding, so pass an image prepared that way; the client does not encode or resize. Prefer the raw codestream in the `application/jp2` body, retry the two-stage exchange at most three times (each attempt uses a fresh uploader URL), and never treat a 2xx upload alone as completion. `SetProfileImageAsync(assetId)` assigns an existing image asset, and `RemoveProfileImageAsync()` clears `sl_image_id`; both confirm through readback, and `ProfileImageKind.FirstLife` uses `fl_image_id` instead. A failed upload reports `ProfileImageUploadException` with the uploader's own `Detail` text and publishes `ResidentProfileUpdateUnconfirmedEvent`. The viewer's separate Snapshots/feed web-profile S3 flow is excluded because it disables TLS peer verification, and there is no active legacy `AvatarPropertiesUpdate` path.

Profile picks and classifieds use the legacy `GenericMessage` request path the viewer still sends from `LLAvatarPropertiesProcessor`. `client.Avatar.GetClassifiedsAsync(agentId)` sends `avatarclassifiedsrequest` and returns the classified id/name headers from `AvatarClassifiedReply`; `GetClassifiedAsync(classifiedId)` reads one record through `ClassifiedInfoRequest`. `GetPickAsync(creatorId, pickId)` sends `pickinforequest` with both UUIDs and reads `PickInfoReply`, which is the only confirmed viewer path for pick content — the viewer registers `AvatarPicksReply` but only logs it, and no current viewer code sends `avatarpicksrequest`, so no pick-list request is exposed. `SavePickAsync(draft, pickId)` creates a pick when `pickId` is null and edits it otherwise, then confirms it by polling the `pickinforequest` readback until the stored name appears; `DeletePickAsync(pickId)` requires that readback to stop answering. `AvatarClient.Location` exposes the last observed region-local position with global coordinate helpers so a pick can be placed without logging coordinates. Live evidence: pick creation, peer read, edit and deletion all succeeded in the sandbox region; classified list reads succeeded but both smoke accounts have no classifieds, so `ClassifiedInfoReply` and classified writes remain offline-only, and classified creation/deletion (which costs L$ per listing) is not exposed.

### Group money accounting

`client.Groups.GetAccountSummaryAsync(groupId, intervalDays, currentInterval)`, `GetAccountDetailsAsync(...)` and `GetAccountTransactionsAsync(...)` use the legacy group accounting messages the current viewer still sends from `LLPanelGroupLandMoney`. Each request carries a fresh request id plus the viewer's interval pair � 0, 1, 7 or 30 days and 0 (this period) or 1 (previous). The reply must echo both values or the read fails with `GroupAccountIntervalMismatch`; the client matches only its pending request id and publishes unsolicited replies as `GroupAccountSummaryReceivedEvent`, `GroupAccountDetailsReceivedEvent` and `GroupAccountTransactionsReceivedEvent`. These messages are still live in viewer source, unlike `GroupMembersRequest`/`GroupMembersReply`, which the viewer replaced with the `GroupMemberData` capability. Reading requires the account's group powers; a member without them simply gets no reply and the read times out.
### Smoke simulator configuration

`smoke-test.json` may also carry a `simulators` array. Each entry is `location` (the same URL-encoded `Region/x/y/z` form the login start uses), `scriptsEnabled`, `buildEnabled`, `lowPopulation`, and `neighbors` (decoded region names; north/east/south/west or north/northeast/east/southeast/south/southwest/west/northwest when eight are listed). The parser is tolerant: a missing or malformed `simulators` array simply yields no simulator entries, and credentials are unaffected. Only the live-test executable reads the file.
### Neighbour regions and multi-simulator support

The client now keeps neighbour simulator circuits. On `EnableSimulator` it opens a second transport to the announced sim IP/port, sends `UseCircuitCode` with the agent's existing circuit code, answers `RegionHandshake` with `RegionHandshakeReply`, answers `StartPingCheck`, and publishes `NeighborRegionAnnouncedEvent`, `NeighborRegionReadyEvent` and (from that circuit) `NeighborRegionConfirmedEvent`; `DisableSimulator` closes every neighbour with `NeighborRegionClosedEvent`. `client.Regions.Neighbors` lists the announced handles. Neighbour circuits answer only circuit-level traffic � capabilities are not seeded for them, so no feature client can target a neighbour yet. Region changes now promote: `CrossedRegion` and `TeleportFinish` swap the active transport and circuit for the announced destination, close the old capability scope and event queue, request the new region's seed capability, reset the scene/object/avatar and circuit-scoped tracking state, and rerun the handshake, movement and capability startup. The promoted seed is independent of the circuit handshake; a failed seed reports `RegionTransitionFailedEvent` instead of logging out. `client.Teleport.ToRegionAsync(regionHandle, position, lookAt)` sends the viewer's `TeleportLocationRequest`, waits for the handoff, sends `TeleportCancel` on caller cancellation or a 45 s deadline, and refuses the seventh request inside a minute (`TeleportRateLimited`, the grid documents about six teleports per minute), and fails instead of returning without an arrival. `RemoteTeleportStartedEvent`, `RemoteTeleportAcceptedEvent`, `RemoteTeleportCancelledEvent`, `RegionTransitionStartedEvent`, `RegionTransitionFailedEvent` and `SceneClearedEvent` report the flow. All of this is verified offline with two fake simulators; no live cross-region teleport or border crossing has been run yet, and the old region's circuit is closed rather than kept as a neighbour.
### PBR material overrides

`client.Objects.SetMaterialOverrideAsync(objectId, face, gltfJson)` and `ClearMaterialOverrideAsync(objectId, face)` post the viewer's `ModifyMaterialParams` array form � one entry with `object_id`, `side` and `gltf_json` (an empty string clears, matching `LLGLTFMaterialList::flushUpdatesOnce`) � and treat the region's `{success, message}` reply as the acceptance signal; `success: false` raises `ModifyMaterialParamsRejected`. The override stream itself is `GenericStreamingMessage` (High 31): method `0x4175` carries an LLSD notation payload with `id` (object local id), `te` (faces) and `od` (per-face overrides using `tex`, `bc`, `ec`, `mf` and `rf`). The client parses that notation with a bounded reader, resolves the local id to an observed object UUID, and publishes `ObjectMaterialOverrideEvent` with typed per-face values. Texture IDs are reported as references; nothing is fetched, uploaded, rendered or cached. The live grid accepted an override on a prim without a material asset but did not broadcast the override stream to either smoke client, so the observation path is offline-verified only.
### Inventory notifications

The viewer still registers the legacy UDP inventory notifications even though AIS owns inventory, so the client mirrors them:

- `InventoryAssetSavedEvent(itemId, newAssetId)` from `SaveAssetIntoInventory`.
- `InventoryItemNotifiedEvent(itemId, folderId, assetId, callback, transactionId, bulk)` from `UpdateCreateInventoryItem`/`BulkUpdateInventory`, the message the viewer uses to add and highlight newly created items.
- `InventoryFoldersRemovedEvent(folderIds)` from `RemoveInventoryFolder` (a folder carries its contents, so no per-item events are invented).
- `InventoryObjectsRemovedEvent(folderIds, itemIds)` from `RemoveInventoryObjects`.
- `ContainerDerezedEvent(objectId, delete)` from `DerezContainer`, the message the viewer uses to refresh received items.
- All are filtered by agent id where the message carries one.
- Sends: `client.Inventory.ChangeItemFlagsAsync(itemId, flags)` (`ChangeInventoryItemFlags`, sent unconditionally by `LLTracker::setLandmarkVisited`) and `client.Inventory.MoveFolderAsync(folderId, parentId, stamp)` (`MoveInventoryFolder`, sent unconditionally by `LLViewerInventoryCategory::updateParentOnServer` and by folder-to-trash moves). These are current viewer behaviour, not fallbacks; AIS stays authoritative, so confirm both by readback.
- **Live-verified:** `--feature inventory-notecards` now asserts the UDP notification. Both smoke bots received `UpdateCreateInventoryItem` matched by the created notecard id (`"code":"UpdateCreateInventoryItem"`), so this notification path is confirmed alive on the grid; the other notifications remain offline-only because our mutations go through AIS.
- Task-inventory listing already follows the viewer's preferred path: the `RequestTaskInventory` capability (`client.Objects.GetInventoryAsync`). The viewer only falls back to UDP `RequestTaskInventory`/`ReplyTaskInventory` plus an xfer of a legacy text stream when that capability is missing, which this grid does not exercise.
### Capability coverage extras

- `client.Diagnostics.GetAbuseCategoriesAsync(language)` reads the `AbuseCategories` capability (root map with a `categories` array of `category`/`description_localized` rows).
- `client.Diagnostics.GetProductInfoAsync()` reads the `ProductInfoRequest` capability (array of `sku`/`name`/`description`).
- `client.Diagnostics.GetServerReleaseNotesAsync()` returns `ServerReleaseNotes(status, body)`; the viewer requests this capability without following redirects, so a **3xx** answer is the expected result and carries no body.
- `client.Avatar.GetUserInfoAsync()` / `SetDirectoryVisibilityAsync(value)` use the `UserInfo` capability. The GET returns `directory_visibility`, `im_via_email` and `email`; the POST must send **`dir_visibility`** (the key the viewer uses), which the live grid enforces by rejecting any other key with "Invalid visibility setting".
- `--feature capability-audit` lists the 112 granted capability names (never the URLs); `--feature capability-extras` exercises the four above. Live: 14 abuse categories, 26 product skus, release notes 301, and a UserInfo write answered `success:1`, with both logouts peer-confirmed.
### Group membership settings

- `client.Groups.SetContributionAsync(groupId, amount)` sends the viewer's own weekly contribution (`SetGroupContribution`, `llagent.cpp:3225`); `client.Groups.SetAcceptNoticesAsync(groupId, acceptNotices, listInProfile)` sends the notice subscription plus list-in-profile flag (`SetGroupAcceptNotices`, `llagent.cpp:3249`).
- The simulator sends no reply for either message, exactly as the viewer expects, so the calls are intent only. Offline tests cover both bodies; a live attempt on the Bad Coders group could not run because its UUID is not discoverable to a session that subscribes after login (no membership list is cached and the legacy directory does not index the group), so the setters remain offline-verified.
### Calling cards

- `client.CallingCards.OfferAsync(resident)` sends the offer wire form and returns the transaction id; `CallingCardOfferedEvent(sourceId, transactionId)` reports an offer that arrives for this avatar.
- `client.CallingCards.AcceptAsync(transactionId, folderId)` sends the viewer's accept body (transaction id plus the calling-card folder, `LLFolderType::FT_CALLINGCARD` = 2); the accepted card then arrives as an ordinary inventory item. `DeclineAsync(transactionId)` sends the decline body.
- Caveat recorded from source: the current viewer only *handles* `OfferCallingCard` (`llviewermessage.cpp:2254-2270`); the send side has no viewer caller in this checkout, so it exists to exercise and test the receive path rather than to mirror a viewer button.
- Live: `--feature calling-card` **passed**. The offer reached the second bot with the matching transaction id, the accepted card appeared in its `Friends` folder (`BadCoder Resident`, creator = offerer, owner = recipient), only that card was removed afterwards, and both logouts were peer-confirmed.
### Money between residents and buying objects

- `client.Money.GiveAsync(resident, amount, description)` sends the viewer's `give_money` body (`MoneyTransferRequest`, gift type 5001, `pack_transaction_flags(false, false)` = 0, both aggregate permissions `AP_EMPTY`) and returns the sender's `MoneyBalanceReply`. A refused transfer returns the reply with `Success == false` and the simulator's description rather than a timeout.
- `client.Objects.BuyAsync(objectId, saleType, salePrice)` sends `ObjectBuy` with the group/category ids the viewer packs and one local-id/sale-type/price row. Ownership must still be re-read (`GetPropertiesAsync`) because the balance reply alone is not proof; the live check does exactly that.
- Live: `--feature money-gift` **passed** (payer 156 → 155, peer 0 → 1, transaction id recorded) and `--feature object-buy` **passed**: the owner listed a cube for L$1, the buyer paid, both bots confirmed the new owner by properties readback, balance rows showed `type 5000` for the sale and `type 5001` for the funding gift, the buyer removed the object and both logouts were peer-confirmed.
### Region handles and map layers

- `client.Regions.GetHandleAsync(regionId)` sends `RegionHandleRequest` (the viewer landmark path, `LLLandmark::requestRegionHandle`) and resolves `RegionIDAndHandleReply` into the region handle; `RegionHandleReplyEvent` reports unsolicited replies. `Regions.Current.RegionId` now exposes the simulator's own UUID from the handshake.
- `client.Map.GetItemsAsync(regionHandle, itemType)` sends `MapItemRequest` for the viewer's map layers (`MapItemType.Telehub`, `PgEvent`, `MatureEvent`, `AgentLocations`, `LandForSale`, `Classified`, `AdultEvent`, `LandForSaleAdult`) and resolves `MapItemReply` by item type into `MapItem` rows; `MapItemsEvent` reports unsolicited layers. The region handle only matters for agent locations.
- Live: `--feature region-extras` reports `RegionHandleConfirmed` (the region UUID `e476d1ce-498c-0d5e-90fe-4f087022edf0` resolved to the exact handle `1090715535008512` we entered through) and `MapAgentLocationsConfirmed` (5 agent rows inside this region's grid square); both logouts were peer-confirmed.
### Estate covenant

- `client.Parcels.GetCovenantAsync()` sends the viewer's `EstateCovenantRequest` and reads `EstateCovenantReply`: covenant asset id and timestamp, estate name and estate owner. `EstateCovenant.HasCovenant` is false when the estate has no covenant asset (the reply still arrives with a null id). `EstateCovenantEvent` reports unsolicited replies.
- Live: the `--feature region-extras` run reports `EstateCovenantReceived` for Sandbox Island — covenant `6d82fa52-…`, estate name `mainland`, owner all-zero (Linden mainland estate) — with both logouts peer-confirmed.
- Script running state stays on the event-queue path (`client.Objects.GetStateAsync`/`SetScriptRunningAsync`); the deprecated UDP `ScriptRunningReply` is intentionally not correlated, which the coverage matrix records.
### Legacy directory search

- `client.Directory.FindPeopleAsync(query, start, onlineOnly)` and `FindGroupsAsync(query, start)` send the viewer's `DirFindQuery` (Zerocoded when compression helps, `QueryStart` for paging, the `DirFindFlags` masks the viewer uses) and correlate `DirPeopleReply`/`DirGroupsReply` by query id. `DirectoryPerson` exposes `DisplayName`; group rows carry member count and search order.
- `client.Directory.FindPlacesAsync(query, start, category)` sends `DirPlacesQuery` (category byte, the always-empty region name the viewer sends, `QueryStart` paging, dwell sort) and pairs the variable `DirPlacesReply` rows with their status rows by index. `DirectoryPlace` carries parcel id, name, for-sale/auction flags, dwell and status.
- `client.Directory.FindEventsAsync(query, start)` sends `DirFindQuery` with the event flag and reads `DirEventsReply`: owner, name, event id, date text, unix time, flags and the paired status. The viewer prefixes its text with a category id and a pipe, so pass that form through when mirroring the legacy floater.
- `client.Directory.FindClassifiedsAsync(query, start, category, includeMature, includeAdult)` sends `DirClassifiedQuery` with the viewer's byte-packed PG/mature/adult flags and reads `DirClassifiedReply`: id, name, U8 classified flags (`IsMature`, `IsAutoRenew`), creation/expiration times, listing price and the paired status. A mature-only query sets the mature bit, matching `pack_classified_flags_request`. Use `client.Avatar.GetClassifiedAsync(id)` for the full detail of a row.
- A missing reply is reported as `ObjectException("DirectoryQueryTimeout")` after 20 seconds, which is deliberately distinct from an empty result list.
- Live: `--feature directory-search` **passed** for people, groups and places. Searching the observer's own username returned exactly that resident (`LegacyDirectoryFoundObserver`), `FindGroupsAsync("Bad Coders")` returned 20 rows and `FindPlacesAsync("Sandbox")` returned 21 places (first: `UniHispanaCrea Community Gateway`) while `FindEventsAsync("0|music")` was answered with 1 status-only row (`LegacyDirectoryEventsAnswered`); both logouts were peer-confirmed. The legacy datasource is therefore still answering on this grid, unlike `ParcelProperties`.
### Event records

- `client.Directory.GetEventInfoAsync(eventId)` sends `EventInfoRequest` (agent, session, event id) — the message the viewer's event panel and event notifier use — and reads `EventInfoReply` into `DirectoryEventInfo`: creator, name, category, description, date text, unix time, duration, cover, amount, sim name, global position and flags. A missing reply raises `RegionException("EventInfoTimeout")` after 20 seconds, and `EventInfoReceivedEvent` publishes replies nobody waited for.
- `client.Directory.SetEventNotificationAsync(eventId, add)` sends `EventNotificationAddRequest`/`EventNotificationRemoveRequest`; the simulator sends no reply, so completion only means the request was handed to the circuit.
- Live: `--feature event-info` **passed** but the events directory returned only a status row with event id 0 (`EventSearchReturnedNoIds`), so no real event id exists to inspect and the request path stays offline-tested only.

### Simulator notices

- `LoadUrlRequestedEvent` reports `LoadURL`: the object name and id, owner id and group flag, message and URL. The client never fetches, validates or opens the URL, and leaves the viewer's mute check to the caller.
- `FileDownloadRequestedEvent` reports `InitiateDownload` for this agent only; **no file is written**. `ImageNotFoundEvent` reports `ImageNotInDatabase`, which tells a caller that an asset id no longer exists.
- `SimulatorAlertEvent` covers `AlertMessage`/`AgentAlertMessage` (modal flag, agent-only flag, localized text and detail rows) and is published only for messages addressed to this agent.
- Live: `--feature sim-notices` **passed** with no notices in a 10 s window (`SimNoticeNotObserved`) — these are event-driven, so a quiet sandbox run is the expected result.

### World (task) gesture, material and settings assets

- `client.Objects.InsertGestureAsync(objectId, personalItemId)`, `InsertMaterialAsync` and `InsertSettingsAsync` copy an owned copyable personal item into an owned modifiable world root as a new task item, exactly like the viewer's drag-into-contents path; the original stays in personal inventory and the copied asset is byte-compared through authorized transfers.
- `client.Objects.SaveGestureAsync(objectId, itemId, gesture)`, `SaveMaterialAsync`, `SaveSettingsAsync` then upload through `UpdateGestureTaskInventory`/`UpdateMaterialTaskInventory`/`UpdateSettingsTaskInventory` and confirm the new task asset id from a fresh task-inventory read. `GetGestureAsync`/`GetMaterialAsync`/`GetSettingsAsync` read the task assets back through authorized transfers.
- `client.Objects.CreateGestureAsync`/`CreateMaterialAsync`/`CreateSettingsAsync` create task items directly through the generic `CreateTaskInventoryItem` capability the viewer uses for its script and notecard buttons; the sandbox region does not grant that capability, so the copy path above is what the live check exercises.
- A task copy needs a complete personal item: save an asset into a new personal gesture or material before inserting it.
- Live: `--feature task-special-save` **passed**, creating a world object, inserting a personal gesture, material and settings item, saving a generated asset of each type into the world item, reading each back with the expected asset id and content, then deleting the object and trashing the personal items.

### Environment settings

- `client.Inventory.CreateSettingsAsync(folderId, name, description)`, `SaveSettingsAsync(itemId, settings)`, `SaveSettingsAssetAsync(itemId, bytes)`, `GetSettingsAsync(itemId)` and `GetSettingsAssetAsync(itemId)` follow the viewer's environment editor: create a settings item (asset type 56, inventory type 25), read the default sky/water asset the simulator assigns, then upload a replacement through `UpdateSettingsAgentInventory`. The upload is free and never retried after an ambiguous failure.
- Settings assets are **LLSD notation** (`<? llsd/notation ?>` plus `{'key':value}` text), not XML or binary; `SettingsCodec` encodes and validates them and `SettingsCodec.ReadType` returns `sky`, `water` or `daycycle`. `SettingsCodec.WithString` returns a copy with one value replaced. `LlsdNotation` now reads and writes the viewer's notation form (single-quoted strings, `i`/`r` prefixes, bare `u<uuid>`).
- Live: `--feature settings-save` **passed**: the default sky asset (1726 bytes) parsed, a renamed copy uploaded and read back, the original bytes restored byte-identically, and the item trashed.

### Materials

- `client.Inventory.CreateMaterialAsync(folderId, name, description)`, `SaveMaterialAsync(itemId, material)`, `SaveMaterialAssetAsync(itemId, bytes)`, `GetMaterialAsync(itemId)` and `GetMaterialAssetAsync(itemId)` follow the viewer's material editor: create an empty material item (asset type 57, inventory type 26), upload the asset through `UpdateMaterialAgentInventory`, and confirm the new asset id by reading the item back. The upload is free and never retried after an ambiguous failure.
- `MaterialCodec` encodes the viewer's binary LLSD wrapper (`version` "1.0"/"1.1", `type` "GLTF 2.0", `data` = the tinygltf scene JSON) and `MaterialAsset` carries it. `MaterialCodec.BuildStandardMaterialJson` builds a solid-colour standard material. The grid rejects default-valued glTF members with `Internal error from verifier.`, so emit only non-default values the way tinygltf does (no `doubleSided: false`, no `generator`). Assets download through the authorized transfer, not `ViewerAsset`, because the sandbox region does not grant that capability.
- Live: `--feature material-save` **passed**: the item was created with types 57/26, the material uploaded and read back with version `1.1`, glTF `2.0` and byte-identical re-upload, and the item was trashed. `--feature material-inspect` lists existing material items in the account.

### Legacy name cache

- `client.Names.ResolveAgentNameAsync(id)`, `ResolveAgentNamesAsync(ids)`, `ResolveGroupNameAsync(id)` and `ResolveGroupNamesAsync(ids)` use the viewer's UDP name cache (`UUIDNameRequest`/`UUIDGroupNameRequest`), not the `GetDisplayNames` capability. Replies are cached per session (`FindCachedAgentName`/`FindCachedGroupName`) and batched 64 ids per message, which is the viewer's own block limit. An empty last name is normalized to `Resident` exactly like `LLCacheName`, so a legacy single-name account resolves as `name Resident`.
- A missing reply raises `RegionException("NameResolutionTimeout")` after 20 seconds. `AgentNamesResolvedEvent` and `GroupNamesResolvedEvent` publish every reply batch.
- Live: `--feature name-cache` **passed**: the observer resolved to `nopbot Resident` and three sampled directory group ids resolved to the same names the group search returned (`NameCacheMatchedDirectory`).

### Simulator alerts and status

- `HealthMessage` is read into `client.Regions.Health` (the simulator sends it on region entry) and published as `SimHealthEvent`. `ViewerFrozenMessage` sets `client.Regions.IsFrozen` and publishes `FrozenStateChangedEvent` only when the state changes. `MeanCollisionAlert` publishes `CollisionAlertEvent` with the victim, perpetrator, time, magnitude and type of each bump.
- Live: `--feature sim-alerts` observed `HealthMessage` value 100 on region entry (`HealthObservedAtLogin`); no collision or freeze arrived, which needs physical contact or an estate action.

### Legacy avatar profile

- `client.Avatar.GetLegacyProfileAsync(agentId)` sends the viewer's `AvatarPropertiesRequest` and reads `AvatarPropertiesReply`: profile image, first-life image, partner, about text (the reply's Variable 2 field), first-life text, born-on string, profile URL, charter-member index or text, and flags. The modern AgentProfile capability remains the richer source; this is the legacy panel the viewer requests over UDP.
- `LegacyAvatarProfileEvent` reports replies that nobody asked for. `AvatarInterestsReply` is sent alongside the request but the viewer registers no handler for it, so it is ignored here too. `AvatarNotesUpdate`/`AvatarInterestsUpdate` have no viewer send path and stay unimplemented.
- `client.Avatar.GetLegacyGroupsAsync(agentId)` reuses `AvatarPropertiesRequest` and reads `AvatarGroupsReply`, which the simulator sends alongside the legacy profile: group powers, accept-notices, group title, id, name, insignia and the listed-in-profile flag. `AvatarGroupsEvent` reports unsolicited replies.
- Live: `--feature avatar-legacy-profile` passed. The owner bot received the observer's legacy profile over UDP (born-on `6/16/2025`, flags 17, no about text, no image, no partner) **and** `AvatarGroupsReply` with 1 listed group; both logouts were peer-confirmed.
### Region economy, telehub and disabled features

- `client.Regions.Economy` holds the last `EconomyData` the simulator published (upload price, group creation price, teleport minimum, object capacity and the rest); `RegionEconomyEvent` reports each update. The simulator sends this unprompted, so there is no request API and a region that never sends it leaves the value null.
- `client.Regions.Telehub` holds the `TelehubInfo` hub object, its fallback position/rotation and the spawn points; `RegionTelehubEvent` reports it. A null hub object id clears the cached value without publishing an event.
- `FeatureDisabledEvent(errorMessage, agentId, transactionId)` reports a feature the simulator refused, filtered to this agent.
- Live: `--feature region-extras` logged both bots into Sandbox Island and observed **no** `EconomyData` or `TelehubInfo` within 20 seconds; that sandbox has no telehub and did not volunteer economy data, so the live result is `EconomyDataNotOffered` with peer-confirmed logouts. Parsing and events are covered offline.
### Batched object edits, selection and covenant text

- `client.Objects.SetTransformsAsync` sends one `MultipleObjectUpdate` per region with up to 254 roots, linked-set and uniform-scale bits, then confirms every object's full state. `SelectAsync`/`DeselectAsync` keep an explicit multi-object selection, resolve each selected object's properties, batch by region and do not deselect an explicitly selected object after a property read. `DuplicateObjectsAsync`/`DuplicateObjectsOnRayAsync` pack every source root per region and wait for each new owned copy.
- `client.Objects.SpinByAsync` composes the viewer spin-tool deltas (yaw around global up, pitch around the supplied camera-left axis) onto the rotation captured by `StartSpinAsync`; it returns the absolute rotation sent. Object edit gates now use the simulator's effective `FLAGS_OBJECT_MODIFY`/`FLAGS_OBJECT_MOVE` (including group-owned objects and linked children), matching `permModify`/`permMove`; object-selected/name/description/shape/material/image edits target any observed node's region.
- `client.Objects.MoveInventoryItemAsync` sends the viewer's `MoveTaskInventory` for non-copyable task items (the source must disappear) as well as copyable ones (the source is retained), and now accepts linked children and active-group modify rights. `CreateScriptAsync` accepts `ScriptLanguage.Lua`, an active group and the legacy `NewScriptInfo` template id, and `CreateNotecardAsync` creates a task notecard through `CreateTaskInventoryItem`.
- `ScriptsClient.AnswerPermissionsAsync(..., ScriptPermissionAnswerOptions)` applies the viewer's `MuteObject`/`BlockExperience` follow-ups after the reply; the UDP `GenericMessage` dispatcher now handles `emptymutelist` by clearing server-backed mutes and publishing `MuteListClearedEvent`.
- `client.Parcels.GetCovenantTextAsync` downloads the estate covenant through the viewer's estate transfer source (channel 2, source type 4, `ET_Covenant`) and decodes the Linden-text notecard.
- `client.Parcels.QueryPlacesAsync`/`QueryOwnedPlacesAsync` and `GetLandStatsAsync` implement `PlacesQuery`/`PlacesReply` and `LandStatRequest`/`LandStatReply` with offline codec/event coverage. Live probes show this grid never answers either UDPDeprecated query, so they remain grid-blocked rather than code-blocked.
- Live: `--feature object-create-ray` **passed**: a create ray constrained to a target cube landed the new cube exactly on the target's top face (`26.546692` over `26.046692`), both bots read the same position, two roots were batch-moved to the requested X positions, the multi-selection returned both property sets and deselected cleanly, a 90° spin produced `spinRotationDot = 1`, and both logouts were peer-confirmed.
- Live: `--feature object-duplicate` **passed**: two sources were duplicated in one batch; the peer read the copies at `<174.75, 154, 26.54>` and `<176.75, 154, 26.54>`, and both logouts were peer-confirmed.
- Live: `--feature object-linking` **passed**, including a child-only material change confirmed by both bots while the root material stayed unchanged; cleanup and logouts were confirmed.
- Live: `--feature region-extras` reports `EstateCovenantTextReceived` with 4588 decoded covenant characters for Sandbox Island, alongside the prior region-handle, map-location and overlay checks; both logouts were peer-confirmed.
- Live: `--feature parcel-read` **passed** after the EventQueueGet LLSD adapter: both bots confirmed the parcel rules and dwell (`ParcelRulesAndDwellConfirmedByBothBots`) and the PlacesReply row. `--feature land-query` still reports `LandStatRequestNotAnswered:LandStatTimeout` for both report types on the sandbox while PlacesReply arrives; LandStatReply is now decoded when delivered, but no reply was observed, likely because the account lacks region/parcel rights.
- Live: `--feature offline-messages` now selects the viewer path and reports `retrievalMethod: "Capability"` with no fallback, then still exercises the legacy request; both logouts were peer-confirmed. `ReadOfflineMsgs` now preserves `binary_bucket` bytes, `metadata`, the `IM_FROM_TASK` asset-id session fallback and empty body/map handling.

### Teleport variants and progress

- `client.Teleport.ToLandmarkAsync(landmarkId)` sends the viewer's `TeleportLandmarkRequest` (Zerocoded when compression saves bytes) and shares the same pending-teleport deadline, cancel and `TeleportFailed` handling as `ToRegionAsync`. The destination handle is unknown until `TeleportFinish`, so `RemoteTeleportAcceptedEvent` reports handle 0.
- `client.Teleport.ToLureAsync(lureId, teleportFlags)` accepts a lure. `TeleportFlags` is the template's legacy field; the viewer documents it as simulator-derived and sends 0 for ordinary agents.
- `TeleportProgressEvent(flags, message)` reports each teleport stage from the simulator (`TeleportProgress`), filtered to this agent. `ScriptTeleportRequestedEvent(objectName, simName, position, lookAt, flags)` reports `llMapDestination`/`llTeleportAgent` offers; the viewer only opens its map with a beacon, so no teleport happens unless you call one.
- Live: `--feature teleport-remote` **passed** on 2026-11-29 after `TeleportFinish` was routed from EventQueueGet: the bot arrived at Sandbox Island Extension and returned to Sandbox Island, with both logouts peer-confirmed.
### Agent self-reports

- `client.Agent.PauseAsync`/`ResumeAsync` tell every connected simulator that the client's loop is blocked or running again, using the viewer's shared increasing serial number. A simulator ignores non-increasing values, so do not call resume without a preceding pause. Nothing replies; the only observable effect is that region updates stop and then resume.
- `client.Agent.SetFieldOfViewAsync(radians)` sends the viewer's `AgentFOV` (circuit code plus a zero generation counter) and rejects non-finite or out-of-range angles. `SetViewportSizeAsync(height, width)` sends `AgentHeightWidth` in the viewer's height-then-width order. Both are self-reports with no reply, so no readback exists.
- `client.Agent.SetVelocityInterpolationAsync(bool)` sends `VelocityInterpolateOn`/`Off`. The template marks them `NotTrusted` and administrative, so a grid may ignore them; treat the call as intent only.
- Pause, resume and both interpolation toggles go to the active circuit and to every open neighbour circuit, matching the viewer, which loops over its region list.
### Pay price, spin and script-driven camera

- `client.Objects.GetPayPriceAsync(objectId)` sends the viewer's `RequestPayPrice` and reads `PayPriceReply`: the default price and the quick-pay button values. No money moves; `ObjectPayPriceEvent` also reports unsolicited replies.
- `client.Objects.StartSpinAsync/SpinToAsync/StopSpinAsync` use the viewer spin-tool messages. `SpinToAsync` sends the composed rotation in the three-float form; the simulator applies it and broadcasts the rotation through ordinary object updates, so read `GetStateAsync`/`ObjectChangedEvent` rather than assuming the send landed.
- `client.Camera` tracks script-driven camera state: `CameraFollowPropertiesEvent` carries the simulator's `SetFollowCamProperties` rows using the viewer's `FOLLOWCAM_*` wire ids (`CameraPropertyType`; the simulator translates the LSL `CAMERA_*` ids before sending, and positions/offsets use consecutive ids). `CameraFollowClearedEvent` reports `llClearCameraParams`, and `CameraConstraintEvent`/`Camera.ConstraintPlane` expose the simulator's collision plane. Rendering is out of scope, so the client records state and never moves a camera.
- Live: `--feature object-pay-price` passed on the grid (default pay price -2 with quick-pay buttons 1/5/10/20 read identically by both bots). `--feature object-camera` **passed** on 2026-11-28 in Sandbox Island: `PERMISSION_CONTROL_CAMERA` is auto-granted (mask 3072) only while the avatar wears the object or sits on it, so the check attaches its cube, observes rows Type 12 `Active`=1, Type 7 `Distance`=3 and Type 8 `BehindnessAngle`=0, sees the script clear the parameters after two seconds, drops the attachment, and has both bots confirm object removal and peer-confirmed logout. A world-root object can never receive this permission; the earlier “no ScriptQuestion” result was a fixture prerequisite, not a missing grant. If a grid does send a prompt, `AnswerPermissionsAsync` still grants the requested `ControlCamera`/`TrackCamera` subset.
### Object media (MoAP)

`client.Objects.GetMediaAsync(objectId)` reads every face's media settings from the `ObjectMedia` capability: a POST of `{verb: "GET", object_id}` whose reply carries `object_media_version` and one `object_media_data` entry per face. Faces with no media come back as LLSD `undefined`, which the client reports as a default `ObjectMediaEntry` rather than an error. `SetMediaAsync(objectId, faces)` posts the whole array as `{verb: "UPDATE", ...}` once and then confirms the stored values by a fresh read � `home_url`, `auto_play`, `auto_loop`, `whitelist_enable` and the whitelist must match or the call fails with `ObjectMediaReadbackMismatch`. `NavigateMediaAsync(objectId, face, url)` uses the `ObjectMediaNavigate` capability with `object_id`, `current_url` and `texture_index`; a successful post means the region accepted the request, and the resulting URL change is broadcast to viewers, so treat it as a request rather than a confirmed page load. Errors in the capability's `error` map and non-2xx statuses become `ObjectMediaException`, and URLs are limited to absolute `http`/`https` values. Textures are not fetched and no page is rendered.
### Environment (EEP sky and water)

`client.Environment.GetRegionAsync(token)` reads the region's extended environment document from the `ExtEnvironment` capability; `GetParcelAsync(parcelId)` adds the viewer's `?parcelid=` query and rejects negative ids locally. The parsed `EnvironmentSettings` carries the document name and asset id, `env_version`, `is_default` (defaulting true), `region_id`/`parcel_id`, day length and offset (or -1 when a day cycle omits them), `day_hash`, `day_names`, `flags`, `track_altitudes`, and the day-cycle tracks with their keyframes. Track 0 is water and track 1 is sky, matching `LLSettingsDay`; each keyframe is resolved through the `frames` map to its `sky`/`water` type and optional asset id. A legacy region document can omit `region_id` and report `parcel_id` -1, so neither is treated as an identity guarantee.

`UpdateRegionAsync`/`UpdateParcelAsync` and `ResetRegionAsync`/`ResetParcelAsync` send the viewer's ExtEnvironment PUT and DELETE requests, including track addressing with `?trackno=`. These write shared environment state and require estate-manager or godlike rights; the returned `EnvironmentUpdateResult` reports `success` and the server message, and a successful answer carrying settings is parsed and published. They are offline-verified only because no safe shared-region fixture exists. When `ExtEnvironment` is absent, `GetLegacyAsync` reads the legacy `EnvironmentSettings` document, checks its `regionID` against the current region, and returns the raw water/sky/day-cycle entries or null with a `LegacyEnvironmentFallbackEvent` reason. `EnvironmentSettingsReceivedEvent` is published for reads and unsolicited pushes as well, and `EnvironmentPushReceivedEvent` reports the `PushExpEnvironment` generic message an experience or script sends, keeping the notation payload unparsed. The client does not render sky/water or convert legacy Windlight entries into EEP settings.
### Simulator capabilities

- The client requests the official viewer's full base seed list. Pass `additionalCapabilities` to the `SecondLifeClient` constructor to request newer or custom names. After connecting, `client.Capabilities.GetGranted()` lists what the region actually granted as usable HTTPS endpoints, including unsolicited grants. `SeedGranted` means the seed exchange succeeded, not that every requested name was granted.
- `client.Capabilities.SendAsync(name, method, ...)` uses the grant without exposing its URL. It accepts optional request bytes, media type, and a child resource or query. The bounded response can be read as bytes or decoded with `ReadLlsdXml()`; HTTP failures and missing grants produce a `GridException`. The session manages `EventQueueGet` and `SetDisplayName` itself.
- The session runs one event queue after initial region entry even when display names are disabled. Set `receiveSimulatorEvents: true` on the constructor overload to receive generic `SimulatorEvent` entries, including messages with no built-in handler. Without that option, unhandled events are acknowledged and ignored. Treat raw event bodies as sensitive. Watch `EventQueueDiagnosticEvent` for readiness or failure; a failed event queue does not shut down UDP chat.
- `client.Features.GetAsync()` waits for the typed `SimulatorFeatures` document fetched from the seed capability; `Current` exposes the parsed value after arrival. It includes mesh upload, bakes-on-mesh, dynamic pathfinding, avatar hover height, group-chat links, game control, PBR terrain/GLTF flags, max texture resolution, material throttle/limit, physics shape types, host and voice server type. Missing fields use the viewer defaults; `SimulatorFeaturesReceivedEvent`/`SimulatorFeaturesUnavailableEvent` report the outcome and `RefreshAsync()` refetches. Hover-height initialization and convex-hull physics edits consult the document when present; an unavailable document leaves support unknown rather than assumed.
- A capability request that returns 404 or 410 is treated as an expired grant: the session re-reads the login seed once, updates every holder of the grant set, retries the request, and publishes `CapabilitiesRefreshedEvent` (or `CapabilityRefreshFailedEvent` when the seed itself fails). Concurrent failures coalesce into one refresh. Re-seeding is not retried in a loop, does not restart the event queue, and cannot add a capability the region never granted.
- `ObjectUpdateCached` rows are handled by requesting the full update for local IDs the client has not observed, in batches of 64 rows, without resending a pending ID; a resolved full/compressed update or a `KillObject` clears the pending entry, and malformed packets are ignored. The client advertises an empty object cache, so a live region is not expected to send this packet; the behavior is covered by offline tests only. The `InterestList` capability is the viewer's 360-capture mode, not object streaming, and is not implemented.

The framework covers the initial region only. Negotiating a capability does not implement its feature: teleport, voice, and region crossings do not have built-in handlers yet.

Inventory reads and writes use the viewer's current `InventoryAPIv3`/`LibraryAPIv3` endpoints. The older AIS v1 names (`CreateInventoryCategory`, `FetchInventory2`, `FetchInventoryDescendents2`, `FetchLib2`, `FetchLibDescendents2`) are only fallbacks in the viewer and are deliberately not implemented; neither are the analytics endpoints (`ViewerMetrics`, `ViewerStats`, `TextureStats`, `SearchStatRequest`, `SearchStatTracking`), the never-called `MapLayer` grant, the experience-only `GetMetadata` lookup, or the rendering-only grants. See [protocol notes](docs/protocol-notes.md#remaining-capability-classifications) for the evidence behind each.

### Inventory and current outfit

`client.Inventory.GetAssetAsync(assetId, ViewerAssetType, token)` downloads raw asset bytes through the viewer's `ViewerAsset` capability, which takes the same `<type>_id=<uuid>` query the viewer builds and returns the bytes unchanged. It is a viewer-faithful path that the current grid does not grant, so live asset reads keep using the authorized UDP transfer. See the protocol notes for the live finding.

`client.Inventory.GetSkeleton()` returns the personal root ID and folder metadata from login, not cached item contents. `client.Inventory.FetchFolderAsync(folderId)` fetches one level of versioned contents on demand; the overload with `depth` follows the viewer's recursive request and caps at 50 levels. `FetchSubsetAsync(folderId, ids)` fetches only named children, and `FetchLinksAsync(folderId)` reads a folder's links without its ordinary children. Select `InventorySource.Library` for the separate read-only library. `client.Appearance.FetchCurrentOutfitAsync()` uses the special Current Outfit Folder (COF) endpoint and returns its links and any embedded targets separately. A link's ID identifies the link, not the item or folder it points to.

Personal inventory supports ordinary folder creation/rename, item details, copy, name/description edits, item links, moves, Trash, and permanent Trash purge. Library items can be inspected, copied, or copied and worn using the new personal item ID. Reads and supported writes use AISv3; copy and move use the viewer's simulator messages with AIS readback. Optional item details are shown only when the grid provides them.

| Console command | Behavior |
| --- | --- |
| `/inventory details <item-id>` or `/library details <item-id>` | Show available item metadata, including owner, permissions, sale data, and asset identifiers. |
| `/inventory copy <item-id> <folder-id>` or `/library copy <item-id> <personal-folder-id>` | Copy a base item; return the new item ID. |
| `/inventory edit-name <item-id> <name>` or `/inventory edit-description <item-id> [description]` | Update a personal item's name or description. Omit the description to clear it. |
| `/inventory add-link <item-id> <folder-id>` or `/inventory delete-link <link-id> <folder-id>` | Create or remove an ordinary item link. Removing a link never deletes its target. |
| `/inventory move <item-id> <folder-id>` or `/inventory restore <item-id> <folder-id>` | Move a personal item, including out of Trash. |
| `/inventory delete <item-id>` or `/inventory trash <item-id>` | Move the item to Trash without explicitly removing its links. Remove worn items from the outfit first. |
| `/inventory purge-trash` | Permanently empty the entire personal Trash after explicit confirmation. |
| `/library wear <item-id> <personal-folder-id>` | Copy the Library item, then add the personal copy to the outfit. A failed wear can leave the copy behind. |

This is not full viewer inventory parity: object contents, transfers, and editing permission, sale, or thumbnail fields are not implemented. Re-fetch from the grid before retrying a timed-out copy or move; the original operation may have succeeded.

`client.Objects.GetPropertiesFamilyAsync(objectId)` sends the viewer's hover/pay request (`RequestObjectPropertiesFamily` with null request flags) and returns the matching identity document: owner, group, five permission masks, ownership cost, sale type/price, category, last owner, name and description. It is a single-object read, so it never exposes task inventory or texture lists, and the reply must match the requested object UUID. Only one request per object may be in flight; a hover-driven caller should reuse the last answer instead of polling. The client does not implement `RequestPayPrice` or the buy confirmation flow.
#### Object ownership, groups and search

`client.Objects.ClaimAsync(objectId)` sends the viewer's claim header (owner is you, optional group), `DelegateToGroupAsync(objectId, groupId)` and `ReleaseOwnershipAsync()` send the null-owner headers the permissions panel uses for deeding to a group and releasing ownership, and `SetOwnerAsync(ownerId, groupId)` exposes the raw combination. Deeding needs object-deed power in that group and appropriate land authority; the client still requires that you own the root and confirms the resulting owner/group through properties readback instead of trusting the request. `SetGroupAsync(objectId, groupId)` associates or clears the object's group, and `SetIncludeInSearchAsync(objectId, include)` toggles the `FLAGS_INCLUDE_IN_SEARCH` object flag and confirms it from a full update. All of these are root-only and reject requests for children before sending.

`ObjectCategory` is **not** implemented: the current viewer defines `LLSelectMgr::selectionSetObjectCategory` but no UI or other code calls it, so there is no sender to mirror, and a live attempt to set a category was ignored by the simulator (readback never changed). Property `Category` is still exposed from simulator readback.
#### Duplication

`client.Objects.DuplicateAsync(objectId, offset)` sends the viewer's `ObjectDuplicate` for an owned copyable root and returns the new owned root that the simulator announces. `DuplicateOnRayAsync` sends `ObjectDuplicateOnRay` with the create tool's ray start/end, bypass, intersection, copy-centers and copy-rotates flags plus an optional target object. The new copy arrives through a normal object update because the client sets `FLAGS_CREATE_SELECTED`, so the call filters added roots (skipping the source and children), confirms the copy's ownership with simulator properties, and times out instead of guessing when nothing arrives. The server decides final placement, so a raycast copy can land somewhere other than the ray end. Only roots of yours that you can copy are accepted; attachments, god/estate copies, and multi-root selection batches are excluded, and callers must delete the copy themselves.
#### Extra parameters

`client.Objects.SetSculptAsync`, `SetLightAsync`, `SetFlexibleAsync` and `SetLightImageAsync` send the viewer's `ObjectExtraParams` message for one parameter at a time on an owned modifiable root, then confirm the packed values through full-update readback. `ClearLightAsync` and `ClearFlexibleAsync` resend the parameter the simulator last reported with `inUse` false, because the protocol has no empty form. `WorldObjectSnapshot.ExtraParams` exposes the light, flexible, sculpt and projector parameters a full update marked in use; a parameter missing from that update is not in use.

Values follow the viewer's own limits: light radius 0-20, falloff 0-2, cutoff 0-180 degrees, and channels 0-255 with intensity in alpha; flexible tension, drag and wind 0-10 with gravity -10 to +10, all stored as tenths, plus a 0-3 simulate-LOD bit pair; sculpt type 1-6 combined with the invert (64) and mirror (128) flags; the projector texture must not be null. Out-of-range values are rejected before any packet is sent, and flexible readback is compared with a tolerance because the wire quantises to tenths. Extra-parameter edits are root-only in this client, and compressed updates do not carry typed parameters forward.

| Console command | Behavior |
| --- | --- |
| (library API) | `SetLightAsync`, `ClearLightAsync`, `SetFlexibleAsync`, `ClearFlexibleAsync`, `SetSculptAsync`, `SetLightImageAsync`, and `objects -> shape` for the packed volume parameters. |
### Asset uploads

`client.Uploads` posts caller-encoded asset bytes through the viewer's `NewFileAgentInventory` capability. `UploadTextureAsync` takes JPEG2000 bytes, `UploadSoundAsync` takes an Ogg Vorbis sound file, and `UploadAnimationAsync` takes the viewer's animation asset format; `UploadAsync` accepts an `AssetUploadRequest` with explicit permissions, a destination folder, or an expected cost. Each call sends the LLSD metadata request, reads the one-time `uploader` URL from the reply, posts the bytes to it as `application/octet-stream`, requires `state == "complete"` with `new_asset` and `new_inventory_item`, and then confirms the created item through AIS readback of its parent folder, name, description, and asset ID. A rejected upload re-requests a fresh uploader up to three attempts; the `upload_price` the grid reports is returned in the result.

Fees come from the login reply's `account_level_benefits` (`client.Uploads.Benefits`), which is how the viewer obtains them; the `ViewerBenefits` capability is only requested in the seed list and is not fetched for pricing. `expected_upload_cost` uses the texture, sound, or animation price, and textures above 1024×1024 use the lowest published large-texture price read from the encoded image's own dimensions. When the price is above zero the client reads the balance first and refuses the upload with `InsufficientFunds` instead of letting the grid decline it. Pass `ExpectedUploadCost` to override the computed value, including `0` on grids that omit benefits. Uploads are never retried automatically after a rejection; a refused or timed-out attempt can leave an unknown outcome and should be checked in the destination folder.

The client does not encode or resize assets: supply JPEG2000 texture bytes (a raw codestream worked on the live grid) and already-converted sound or animation files, and size them yourself. GLTF/mesh, snapshot/feed uploads, material uploads, and script uploads use different paths and are not part of this API.

A paid texture upload is live-confirmed: `--bots 2 --feature asset-upload` in the live project uploads one 10 L$ texture, checks the balance moved by exactly the reported `upload_price`, verifies the created item, and removes it. Sound uploads use the same flow and are live-confirmed too, but the grid validates the audio bytes: point `LIBFOPSLOP_SOUND_FIXTURE` at a real Ogg Vorbis file and run `--feature asset-upload-sound` (one 10 L$ sound per run, no binary fixture is committed). Each run costs the grid fee, so run them sparingly.

On login, the client waits for its own avatar object, fetches the existing COF, and requests server-side baking for the actual fetched version when the region supports it. `OutfitInitializationEvent` reports `BakeAccepted` separately from `SimulatorConfirmed`, which requires a self-appearance packet with the matching version. Chat and movement do not wait for this. An empty outfit is not modified or baked; initializing a brand-new account and legacy baking are not supported. `client.Appearance.Self` exposes the last accepted self `AvatarAppearance` document — appearance version, COF version, flags, hover offset and the simulator's attachment list — and `SelfAppearanceReceivedEvent` publishes each accepted one. Messages with an unsupported appearance version, a single visual parameter, or a non-newer COF version are dropped, as the viewer does. Live: `--bots 2 --feature self-appearance` reports each bot's own document and its attachment points.

The console supports `/inventory [folder-id]`, `/library [folder-id]`, and `/outfit`. For a live check using the first Windows smoke profile:

```powershell
dotnet run --project LibFopSLop.Cli -- --live-smoke-test --verify-inventory
```

The smoke reads the personal skeleton and root and the public Library's Objects folder. It bakes the existing outfit without editing it and requires simulator confirmation of both appearance and logout. It does not verify visual pose.

The separate inventory-management smoke uses the first Windows profile and requires `badcoder`. **It permanently purges all of badcoder's Trash, including pre-existing contents.** It exercises copies of the Library torch and leaves an empty scratch folder for inspection.

```powershell
dotnet run --project LibFopSLop.Cli -- --live-smoke-test --verify-inventory-management
```

#### Editing outfits

| Console command | Behavior |
| --- | --- |
| `/outfit replace-folder <folder-id>` | Wear the contents of a personal folder. Keep existing required body parts when the source does not supply replacements. |
| `/outfit add-folder <folder-id>` | Add contents while preserving existing body parts and the base outfit. |
| `/outfit add-item <item-id>` / `/outfit remove-item <link-id>` | Add a target item or remove a specific COF link. |
| `/outfit replace-item <link-id> <item-id>` | Swap a linked item for a compatible item. |
| `/outfit move-layer <link-id> <index>` | Move clothing within its wearable type, with index `0` innermost. |
| `/outfit activate-gesture <item-id>` / `/outfit deactivate-gesture <item-id>` | Change the gesture's COF membership and queue the corresponding simulator request when the membership changes. |
| `/outfit save` / `/outfit save-as <name>` | Update the base outfit, or create a new linked outfit in My Outfits and make it the base. |

The matching headless APIs are on `client.Appearance`. Folder edits follow physical subfolders, not folder links, and are bounded. `/outfit` distinguishes the link ID on the left from the target item ID on the right. Re-fetch after editing; the AIS links replacement can change link IDs. Clothing order is persisted the way the viewer does it: each clothing link's description becomes `@<layer*100 + index>` (layer order starts at the body), and `MoveClothingLayerAsync` clamps an index past the end of the stack to the last slot and leaves a one-item stack unchanged, matching `LLAppearanceMgr::reorderWearable`. Unlike the viewer, which silently drops links beyond its 60-clothing-layer ceiling, a composition that would exceed that ceiling is rejected so no partial outfit is written.

An edit checks that the COF has not changed before writing, replaces links via AISv3, and reads back the new version and contents. This is not an atomic compare-and-swap against another viewer. The simulator commands for attachments and gestures and the appearance bake are separate steps. **Queued** does not mean an object is attached or a gesture is active; bake acceptance is not simulator appearance confirmation. The client does not implement gesture playback or choosing attachment points. After a write error or cancellation, fetch the COF or saved folder before retrying: the grid may have applied part or all of the write. Save As can leave a new folder behind if a later step fails.

### Text messaging

- `client.Chat.SendNearbyAsync(text, kind, token)` supports `NearbyChatKind.Normal` (say), `Whisper`, and `Shout` on channel zero. Omitting the kind still sends say.
- Incoming chat carries the speaker's region-local `Position` (`NearbyChatEvent.Position`), read from `ChatFromSimulator`. The live checks place two bots 2 m apart, so whisper range and the reported position can be asserted directly.
- Live: `--feature nearby-chat` **passed** — the owner's shout arrived as `Shout` with a position within centimetres of the sender, and the observer's reply reached the owner. `--feature mute-chat` **passed** — a muted peer's shout was not delivered, and the same peer's shout arrived after unmuting. Nearby chat is disabled by default in the live harness (`receiveNearbyChat`); it is enabled for `baseline`, `nearby-chat`, `mute-chat` and `mute-list`, which is why earlier runs reported chat as unreliable.
- `client.Chat.SendDirectAsync(agentId, text, token)` addresses an avatar by UUID. Look for `InstantMessageReceivedEvent` in the client event stream. `client.Avatar.Id` returns the connected account's UUID.
- `InstantDialog` mirrors the viewer's full `EInstantMessage` set (`llinstantmessage.h`), so legacy session invitations (`SessionInvite` 13 / `SessionConferenceStart` 16) now surface as `ConferenceInvitationEvent` when the session id is not a group chat, `TeleportAccepted` (23) publishes `TeleportMessageEvent` with `TeleportMessageKind.Accepted` and clears the pending offer, and `FriendshipDeclinedDeprecated` (40) clears a pending friendship offer and publishes `FriendshipDeclinedEvent`.
- `client.Chat.StartConferenceAsync(inviteeIds, token)` returns the confirmed conference UUID. The creator can send with `client.Chat.SendConferenceMessageAsync`. The invitee handles `ConferenceInvitationEvent`, calls `client.Chat.AcceptConferenceAsync`, and can then send too. The invitation can contain the first message; subsequent messages arrive as `ConferenceMessageReceivedEvent`.

To verify all three nearby modes, direct IMs, and an ad-hoc text conference using the same two smoke profiles, place the accounts within whisper distance and run:

```powershell
dotnet run --project LibFopSLop.Cli -- --live-smoke-test --verify-messaging
```

The check matches unique text at the recipient, exercises typing and teleport offers/requests without moving either avatar, and requires both logouts to be peer-confirmed. With `badcoder` as the primary profile and `nopbot` as the peer, it also copies the Library torch, offers the disposable copy, verifies recipient ownership via inventory readback, and moves only the two smoke items to Trash. It does not purge Trash, change friendships, or retrieve the offline inbox. See [protocol notes](docs/protocol-notes.md#resident-im-dialog-coverage) for per-workflow limits.

### Parcels, uploads and script metadata

`client.Parcels.GetParcelIdAsync(position, token)` resolves the parcel you stand on through `RemoteParcelRequest`, `RequestParcelInfoAsync(parcelId, token)` reads its details through the current `ParcelInfoRequest`/`ParcelInfoReply` pair (name, owner, areas, flags, global position, sim, dwell, sale price, auction), `GetLandResourcesAsync(parcelId, token)` returns the script-resource summary/details URLs, and `GetDocumentAsync(url, token)` fetches one of those absolute HTTPS documents. `client.Uploads.GetMeshUploadPermissionAsync(token)` reads the mesh upload permission flag, and `client.Scripts.GetDefinitionsAsync(token)`/`GetLslSyntaxAsync(token)` read the script-metadata documents.

`client.Parcels.FreezeAvatarAsync(avatarId, unfreeze, token)` and `EjectAvatarAsync(avatarId, ban, token)` mirror the viewer's avatar Freeze/Eject menu actions. The target must be an observed other avatar; control comes from the target region's overlay self-cell or from the parcel under it being agent-owned or granting `GP_LAND_ADMIN` through its group, and eject-and-ban additionally needs `GP_LAND_MANAGE_BANNED`. A refusal throws `ParcelException("ParcelPermissionRequired")` before anything is sent, and the unencoded reliable `FreezeUser`/`EjectUser` is routed to the target's region circuit. These paths are offline-verified; they are not live-tested because neither smoke account owns a parcel, and using them on a shared parcel without that fixture is not allowed.

`client.Chat.RequestServerMuteListAsync(crc, token)` asks the simulator for the stored mute list (a zero CRC forces the file); the resulting `MuteListUpdateAvailableEvent` feeds `DownloadServerMutesAsync`.

`client.Objects.SaveNotecardAsync(objectId, itemId, text, token)` replaces an owned task notecard's text through `UpdateNotecardTaskInventory` and confirms the new asset id by reading the task inventory again. `client.Inventory.CreateGestureAsync`/`SaveGestureAsync`/`GetGestureAsync`/`SaveGestureAssetAsync` follow the viewer's gesture workflow: create the item first with asset type 21 and inventory type 20, then save the asset into that item through `UpdateGestureAgentInventory`. The asset is the newline-separated `LLMultiGesture` text form (version, key, mask, trigger, replace text, step count, then animation/sound/chat/wait steps). The uploader refuses items the agent may not modify and any other inventory type, so always save into an item this API created. Activating a gesture loads its asset and deactivates any active gesture sharing its trigger text or key/mask, mirroring the viewer's `deactivateSimilarGestures`. Creating, saving, reading back, same-trigger deactivation and trashing a gesture are live-confirmed.

Uploads take the bytes the viewer would post, not the source files: images are converted to JPEG2000, sounds to Ogg Vorbis (WAV PCM 16-bit 44.1 kHz is the viewer's input), animations to the viewer animation asset, and mesh/material sources are `.dae`/`.gltf`/`.glb` converted by the viewer. `client.Agent.SetLanguageAsync`, `SetMaturityPreferenceAsync` and `SetHomeLocationAsync` write the account language, maximum maturity and home location; maturity returns the server's echoed value and home returns the server's success flag. The sandbox region currently answers `success:"false"` for home placement.

Paid uploads are never retried after the uploader request: the grid can charge the fee even when the upload fails, so `UploadsClient` retries only free uploads.

`client.Experiences.SearchAsync(query, page, token)` and `GetAsync(id, token)` read the grid's experiences (`FindExperienceByName` and `GetExperienceInfo`). `GetAllowedAsync`, `GetAgentAsync`, `GetAdminAsync`, `GetCreatorAsync` and `GetGroupAsync(groupId)` read experience id lists. `GetRegionExperiencesAsync` reads the estate document's `allowed`, `blocked`, `trusted` and `default` entries, and `UpdateRegionExperiencesAsync` writes the viewer's `{allowed, blocked, trusted}` POST; the latter changes shared estate configuration and needs estate-manager rights. `GetPreferenceAsync`/`SetPreferenceAsync`/`ForgetPreferenceAsync` read and change one resident's preference; the write methods apply the reply's allowed/blocked lists and return `Allow`, `Block` or `Forget`. `AcquireAsync` posts the viewer's empty AgentExperiences request, which may charge for a new experience and is therefore not live-tested. Rows keep the full LLSD document; experience authoring and admin writes are out of scope. Deleting a preference removes the id from the allowed list even for a grid default, so the live check round-trips a searched experience instead.

To verify these reads and writes without changing anything else:

```powershell
dotnet run --project LibFopSLop.LiveTests -- --bots 2 --feature region-reads
dotnet run --project LibFopSLop.LiveTests -- --bots 2 --feature task-notecard-save
dotnet run --project LibFopSLop.LiveTests -- --bots 2 --feature agent-settings
dotnet run --project LibFopSLop.LiveTests -- --bots 2 --feature experiences
```

### Friends and presence

`client.Friends.OfferAsync(agentId, text, token)` sends the viewer's online friendship offer. The recipient sees `FriendshipOfferEvent` and answers with `RespondToOfferAsync(transactionId, accept, token)`; the offerer gets `FriendshipAcceptedEvent`, or `FriendshipDeclinedEvent` when the peer declines through the deprecated IM dialog the viewer still reads (dialog 40), which also clears the pending offer. On acceptance the grid pushes presence notifications, published as `FriendOnlineEvent` and `FriendOfflineEvent` with immutable agent-id lists. `client.Friends.TerminateAsync(agentId, token)` ends the friendship for both sides and the peer receives `FriendshipTerminatedEvent`; `FriendRightsChangedEvent` reports buddy powers granted through `ChangeUserRights`. The client does not cache a buddy roster or apply rights to owned objects, and no `FormFriendship` handling is claimed.

To verify the whole chain with the two smoke profiles:

```powershell
dotnet run --project LibFopSLop.LiveTests -- --bots 2 --feature friendship
```

It offers, accepts, waits for the presence push, then terminates, leaving the pair unfriended. No offline friendship retrieval or capability-based friendship calls are sent.

`client.Avatar.GetAgentProfileAsync(agentId, token)` reads the modern resident profile through the `AgentProfile` capability (images, partner, about texts, member-since, customer type, notes, flags, groups and picks). The older UDP `GetProfileAsync` remains for the legacy reply path the viewer still uses for legacy callers. The capability does not report presence for non-friends.

`client.Friends.AcceptOfflineOfferAsync(fromAgentId, ownName, token)` and `DeclineOfflineOfferAsync(fromAgentId, token)` answer an offer that arrived offline through the friendship capabilities; the name passed is your own resident name, which the viewer sends as `agent_name`. Online offers keep using the UDP message: the live grid rejects the capability form for an online offer with `success:false`. Offline offers arrive through `Chat.FetchOfflineMessagesAsync` with a null transaction id, so they are matched by sender and answered through the capability.

```powershell
dotnet run --project LibFopSLop.LiveTests -- --bots 2 --feature offline-friendship-live
```

The check logs the peer out, offers while it is offline, reconnects it, accepts through the capability, waits for presence, and terminates the friendship again.

### Group invitations

`client.Groups.InviteAsync` and `RespondToInvitationAsync` handle online invitations through the group IM flow. `RespondToOfflineInvitationAsync(groupId, accept, token)` answers an invitation that arrived offline through the `AcceptGroupInvite`/`DeclineGroupInvite` capabilities; the service rejects the call with `success:false` when no invitation is pending.

### Persistent chat history

`client.Chat.GetPersistentConversationsAsync(token)` lists the chat service's conversations for the account (direct, group and ad-hoc) with the other participant and last message id for direct rows. `client.Chat.GetPersistentHistoryAsync(residentId, beforeMessageId, token)` reads direct-message history newest first; pass the previous page's `NextCursor` as `beforeMessageId` to page backwards. Conversation ids are the viewer's deterministic `agent_resident` pair in lowercase order, and pages are the viewer's fixed 100 rows.

```powershell
dotnet run --project LibFopSLop.LiveTests -- --bots 2 --feature persistent-chat
```

The check sends one direct IM, waits for the conversation to appear in the list, and requires the exact text in the history page. The client does not build the viewer's local CSV archive or backfill from it.

### Server object weights

`client.Objects.GetServerCostsAsync(objectIds, token)` reads the server's `GetObjectCost` answer (`resource_cost`, `linked_set_resource_cost`, `physics_cost`, `linked_set_physics_cost`), and `GetSelectionCostAsync(objectIds, roots, token)` reads `ResourceCostSelected` totals (`physics`, `streaming`, `simulation`) for a whole linkset (`roots: true`) or individual prims. `client.Objects.GetPhysicsAsync` already reads the same-shaped `GetObjectPhysicsData` document. These are read-only cloud queries; nothing in the client recomputes viewer-side cost estimates.

```powershell
dotnet run --project LibFopSLop.LiveTests -- --bots 2 --feature object-metrics
```

The check creates its own cube, reads all three answers, and removes the cube.

### Groups

On `client.Groups`, `InviteAsync` invites an avatar into a group, optionally into a specified role. Handle `GroupInvitationEvent` and call `RespondToInvitationAsync` to accept a free invitation or decline. A queued response is not proof of membership; look for `GroupMembershipEvent` or read the roster. `LeaveAsync` waits for a matching successful server reply. Open a group conversation with `StartChatAsync`, then use `SendChatAsync` and read `GroupChatMessageEvent`.

The client supports roster, role and title reads, active-group selection, and ban-list reads and updates (`GetBansAsync` and `SetBanAsync`). `SendNoticeAsync` sends text notices; `GroupNoticeEvent` reports incoming notices. Posting attachments, paid or offline invitations, and ownership changes are not supported. See the protocol notes for incoming attachment response support and verification limits.

The headless group administration API also reads group profiles and role assignments, creates/edits/deletes custom roles, assigns or removes members from roles, selects a group title, and ejects individual members. Role creation returns the server-assigned ID. Role edits, settings changes (`UpdateSettingsAsync`), and title selection queue packets; read the corresponding state back before treating a change as applied. `RequestNoticeHistoryAsync` streams `GroupNoticePageEvent` pages without a final-page marker; `RequestNoticeAsync` requests a stored notice and reports it separately as `RequestedGroupNoticeEvent`.

`--live-smoke-test --verify-group-administration` is pinned to Bad Coders, `badcoder` and `nopbot`. It reads an existing notice, creates and removes a temporary zero-power role, tests assignment and title selection on `nopbot`, then ejects and reinvites only `nopbot`. It restores the recorded roles, title and active group where applicable. It does not post notices, edit group settings, ban anyone, or disband the group. Run only when the accounts are not otherwise logged in.

This is not full viewer parity: direct enrollment, per-membership notice/profile preferences, group accounting, notice attachments, and legacy proposals/voting are still unimplemented. Group creation, disbanding, land contribution, and Live Help are outside this scope.

The explicit `--live-smoke-test --verify-groups` mode is pinned to the `badcoder` and `nopbot` smoke profiles and the Bad Coders group. In addition to checking group chat and roster/roles/titles, it **posts one real group notice**. It has only `nopbot` leave, verifies a temporary ban and its removal, declines an invitation, and accepts a fresh invitation to restore membership. A failed run may require checking `nopbot`'s membership or active group before retrying. The smoke never has `badcoder` leave or attempts to disband the group.

## Where to step through login

- `GridHttp.LoginAsync` sends the login request; `GridLoginXml` owns the XML-RPC request and response.
- `GridHttp.DiscoverCapabilitiesAsync` negotiates the seed grants; `GridHttp.Capabilities.cs` handles named requests and event queue exchanges. `LlsdXml` handles LLSD values and XML serialization for all of them.
- `ClientSession` owns startup, UDP, and logout. To see which step completed or failed without attaching a debugger, run the smoke command with `--diagnostic-json`.

## Live experiment boilerplate (Windows)

`LibFopSLop.LiveTests` is a small console project for temporary live-grid experiments. It is built with the solution but is not an xUnit project and is never run by `dotnet test`. Run it explicitly:

```powershell
dotnet run --project .\LibFopSLop.LiveTests -- --bots 1
dotnet run --project .\LibFopSLop.LiveTests -- --bots 2
dotnet run --project .\LibFopSLop.LiveTests -- --feature objects
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-editing
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-linking
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-inventory
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-scripts
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-script-upload
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-script-source
dotnet run --project .\LibFopSLop.LiveTests -- --feature script-permissions
dotnet run --project .\LibFopSLop.LiveTests -- --feature script-dialogs
dotnet run --project .\LibFopSLop.LiveTests -- --feature script-permission-revoke
dotnet run --project .\LibFopSLop.LiveTests -- --feature money-balance
dotnet run --project .\LibFopSLop.LiveTests -- --feature inventory-notecards
dotnet run --project .\LibFopSLop.LiveTests -- --feature inventory-offers
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-take-copy
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-rez-inventory
dotnet run --project .\LibFopSLop.LiveTests -- --feature inventory-attach
dotnet run --project .\LibFopSLop.LiveTests -- --feature task-inventory-insert
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-inventory-metadata
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-sale-info
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-drag
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-surface
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-shape-parameters
dotnet run --project .\LibFopSLop.LiveTests -- --feature simulator-features
dotnet run --project .\LibFopSLop.LiveTests -- --feature profile-image
dotnet run --project .\LibFopSLop.LiveTests -- --feature profile-picks-classifieds
dotnet run --project .\LibFopSLop.LiveTests -- --feature teleport-remote
dotnet run --project .\LibFopSLop.LiveTests -- --feature pbr-material
dotnet run --project .\LibFopSLop.LiveTests -- --feature calling-card
dotnet run --project .\LibFopSLop.LiveTests -- --feature money-gift
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-buy
dotnet run --project .\LibFopSLop.LiveTests -- --feature directory-search
dotnet run --project .\LibFopSLop.LiveTests -- --feature avatar-legacy-profile
dotnet run --project .\LibFopSLop.LiveTests -- --feature region-extras
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-pay-price
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-camera
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-media
dotnet run --project .\LibFopSLop.LiveTests -- --feature group-account
dotnet run --project .\LibFopSLop.LiveTests -- --feature environment-eep
dotnet run --project .\LibFopSLop.LiveTests -- --feature coarse-location
dotnet run --project .\LibFopSLop.LiveTests -- --feature sound-observation
dotnet run --project .\LibFopSLop.LiveTests -- --feature region-diagnostics
dotnet run --project .\LibFopSLop.LiveTests -- --feature mute-list
dotnet run --project .\LibFopSLop.LiveTests -- --feature parcel-read
dotnet run --project .\LibFopSLop.LiveTests -- --feature offline-messages
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-attach-drop
dotnet run --project .\LibFopSLop.LiveTests -- --feature asset-upload
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-extra-params
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-duplicate
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-ownership
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-properties-family
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-physics
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-click-action
dotnet run --project .\LibFopSLop.LiveTests -- --feature task-inventory-copy
dotnet run --project .\LibFopSLop.LiveTests -- --feature personal-script-upload
dotnet run --project .\LibFopSLop.LiveTests -- --feature inventory-scripts
dotnet run --project .\LibFopSLop.LiveTests -- --feature personal-task-script
dotnet run --project .\LibFopSLop.LiveTests -- --feature personal-task-notecard
dotnet run --project .\LibFopSLop.LiveTests -- --feature script-controls
dotnet run --project .\LibFopSLop.LiveTests -- --feature teleport-local
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-script-control
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-inventory-removal
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-touch
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-seating
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-seat-approach
dotnet run --project .\LibFopSLop.LiveTests -- --feature animations
dotnet run --project .\LibFopSLop.LiveTests -- --feature map-region
dotnet run --project .\LibFopSLop.LiveTests -- --feature resident-search
dotnet run --project .\LibFopSLop.LiveTests -- --feature resident-profile
dotnet run --project .\LibFopSLop.LiveTests -- --feature resident-profile-edit
dotnet run --project .\LibFopSLop.LiveTests -- --feature resident-firstlife-edit
dotnet run --project .\LibFopSLop.LiveTests -- --feature resident-notes
dotnet run --project .\LibFopSLop.LiveTests -- --feature resident-search-visibility
dotnet run --project .\LibFopSLop.LiveTests -- --feature resident-hide-age
```

No arguments defaults to one bot. The runner uses the first one or two profiles from the same private `%LOCALAPPDATA%\LibFopSLop\smoke-test.json` documented below. Two-bot mode requires distinct accounts and a configured location for both. Credentials are handled by a source-linked `LibFopSLop.Cli\SmokeCredentials.cs`, including the existing current-user DPAPI migration; neither library reads the file, and no credential handling is duplicated.

`RunExperimentAsync` in `LibFopSLop.LiveTests\Program.cs` is the temporary customization point. Both requested bots have completed circuit readiness before it is called. The committed baseline does nothing beyond connecting, observing sanitized connection milestones, and requiring peer-confirmed logout for every bot. It sends no chat, movement input, or membership/inventory edits; normal client startup still initializes the existing outfit and neutral hover preference as described above. Subscribe before connection in `RunAsync` if an experiment needs initial events.

Retained checks are grouped under `LibFopSLop.LiveTests\Features`. `--feature objects` uses both accounts at the first profile's configured start without modifying the configuration. It creates one small cube near the first avatar using a simulator raycast, verifies creator/owner from both clients, checks name and description readback from both, deletes the exact created root, and requires both clients to observe removal. Failed experiments attempt bounded, ownership-verified cleanup of their newly selected creation candidates. It does not alter unrelated objects or inventory, transfer money, or require land-management powers. Nearby chat is disabled for this check; append `--mute UUID` to suppress a disruptive resident's object IMs or other text locally without hardcoding accounts in the repository.

`--feature object-editing` uses the same lifecycle and cleanup, checking position, rotation, and scale individually through fresh simulator state from both bots, then restoring the original transform with a combined uniform-scale/rotation request. It also changes/restores the legacy material, converts through cylinder/sphere/torus and back to the original preset, changes/restores phantom, and toggles/restores the copy bit for next-owner, group, and everyone masks before deletion. It does not enable physics or temporary-on-rez live. Transform mismatches print only requested/observed object transforms, never login traffic or private configuration.

`--feature object-linking` creates a second primitive, verifies its ownership, links the pair, moves the root and checks the child's resulting world position from both clients, then edits the linked child's parent-relative position and scale and confirms the readback from both clients before extracting the child. It removes both test objects with both clients observing removal. Append `--location "REGION/X/Y/Z"` to use another public sandbox without changing saved settings, or `--start-profile second` to use the second saved start for both bots. Put these options before a trailing `--mute UUID`. The default start remains unchanged.

`--feature object-inventory` runs the owned-object lifecycle and confirms the new primitive's empty contents through the modern task-inventory capability before both bots observe its deletion.

`--feature object-scripts` creates a uniquely named disabled default script, confirms its new owned inventory item, then obtains a matching simulator running-state reply. In Sandbox Cordova the script was stopped and Mono; task-inventory runtime fields were absent. Deleting the newly created object also removes its test script, with both bots confirming object removal. This verifies creation and stopped state, not uploaded source or execution.

`--feature object-script-upload` checks an intentional compiler rejection, then uploads valid LSL and requires both a script-written description and a nonce IM observed by the second bot. `--feature object-script-control` additionally verifies stopped/started state, installs a fresh description marker, requests reset, and requires a newly derived marker and IM that cannot come from the initial compilation. Both passed in the configured Weapons sandbox, with both-bot object removal and peer-confirmed logouts. These checks are free and delete only their new test object. Earlier Cordova/Goguen checks compiled successfully but did not observe execution; their clear region skip-scripts flags do not explain parcel-level policy.

`--feature object-script-source` creates a disabled script in its new cube, uploads a nonce-bearing source larger than one transfer packet, downloads it through task-inventory authorization, and requires exact source and uploaded asset-UUID readback. It reports the received packet count, never source text. The check is free, deletes only its newly created root/script with both bots observing removal, and requires both peer-confirmed logouts.

`--feature script-permissions` installs a new script that requests only animation permission from the second bot. It explicitly denies, resets the script, then explicitly grants, requiring nonce-matched `run_time_permissions` and `llGetPermissions` readback for both outcomes and `llGetPermissionsKey` matching the second bot on grant. It passed in the Weapons sandbox with both-bot root/script removal and peer-confirmed logouts. The check is free, plays no animation, requests no debit permission, and does not touch existing scripts or grant experience consent.

`--feature script-dialogs` installs one new script with a private-channel listener restricted to the second bot. The second bot chooses a button, submits Unicode text, then submits an empty text-box answer. Each phase requires the owner's nonce IM to contain exact base64 text and the second bot's sender UUID. All phases passed in the Weapons sandbox with both-bot root/script removal and peer-confirmed logouts. The check is free and never renders or opens script-provided content.

`--feature script-permission-revoke` first verifies explicit denial/grant, then has the second bot revoke its animation permission on the new test object. A script timer must observe its real permission mask change from 16 to zero and report a fresh nonce result to the owner. It passed in the Weapons sandbox with both-bot removal and both peer-confirmed logouts. No animation is played, no unrelated object is targeted, and no money is spent.

`--feature money-balance` requests each bot's balance and requires a successful own-agent pure reply plus matching API state. Both passed in the Weapons sandbox with peer-confirmed logouts. This check makes no transfers/uploads or world mutations and does not print balances, account IDs or financial descriptions.

`--feature inventory-notecards` creates one nonce-named personal notecard per bot, saves and downloads exact Unicode text, edits the existing asset and verifies it again, then trashes and permanently deletes only that new item. Both bots passed in the Weapons sandbox with independent content/asset readback, cleanup absence checks, and peer-confirmed logouts. Saving an existing assigned asset validates its plain format first; embedded inventory is not silently discarded. No paid upload occurred, and source text is not printed. Personal inventory is private to each bot, so this checks each account independently rather than claiming cross-avatar observation.

`--feature inventory-offers` gives the second bot two copies of one newly created plain notecard. The recipient confirms distinct delivered item IDs and exact Unicode content before explicitly retaining one copy and declining the other to Trash. Parent readback and typed decision events must agree, and the sender's original content/asset must remain unchanged. It passed in the Weapons sandbox with scoped deletion of only the new original/two copies and both peer-confirmed logouts. No paid upload occurred, and private content is not printed. A sender acknowledgement is not used as proof of the recipient's decision.

`--feature object-take-copy` saves its newly created nonce-named cube into the first bot's Objects folder. Fresh inventory metadata and a typed creation event must confirm the new item, and the second bot must still observe the same world root and ownership. It passed in the Weapons sandbox with removal of only the new inventory copy/world cube and both peer-confirmed logouts. The simulator did not echo the request transaction and returned zero object asset UUIDs in both LLUDP and AIS; these are reported honestly, not mistaken for failed creation. No paid upload, re-rez, serialized-geometry download, or task-content preservation claim is involved. Content-free reply/readback diagnostics remain available for future debugging.

`--feature object-rez-inventory` additionally saves a distinctly scaled glass cube, rezzes the resulting inventory item nearby, and requires the second bot's fresh root properties, primitive kind, scale and material to match. The inventory item and original cube must remain. This passed in the Weapons sandbox, including a matching source-item reference, scoped removal of the rezzed root/inventory copy/original cube, and both peer-confirmed logouts. It spends no upload fee. Embedded contents, linksets, custom shapes and scripted execution after re-rez are not covered by this check.

`--feature inventory-attach` saves a new copy of the disposable cube, attaches it from inventory at the Chest through RezMultipleAttachmentsFromInv, and requires both bots to observe the new object parented to the owner's avatar while the inventory item remains. It then detaches and requires the attachment to disappear, leaving the copy to the normal scoped inventory cleanup. This passed in `Sandbox Island` with both peer logouts. It spends no money and changes only the bot's own appearance and the new test copy.

`--feature task-inventory-insert` saves a copy of the disposable cube, inserts that personal object into the object's own contents through UpdateTaskInventory, reads back the new task item (the simulator assigns a new UUID) with matching name/types/owner, removes it, and confirms absence. The normal copy cleanup then trashes the personal item. This passed in `Sandbox Island` with both peer logouts and spends no money.

`--feature object-inventory-metadata` compiles a free disposable script, renames it, then updates its description including LF. Typed metadata events and fresh task inventory must match. The second bot touches before and after each edit; exact script replies must retain the same incrementing counter and report the new script name. It then sets group/everyone/next-owner masks and Copy/7 sale info on the script, confirms the simulator's normalized readback (nonzero next-owner gains Move), restores the originals, and still observes execution. Source downloads before/after must match the same asset UUID and exact source, and the script must remain running in Mono. This passed in the Weapons sandbox with both bots confirming test-root/script removal and peer-confirmed logouts. Task inventory concealed the script asset UUID, so the live check uses the actual asset-transfer reply rather than mistaking zero metadata for asset replacement.

`--feature object-sale-info` sets a disposable cube to Copy/10, Original/25 and NotForSale/0. Each change must match the typed event plus owner and second-bot `ObjectProperties` readback, including the exact price; the baseline is printed because a new object can carry a nonzero price while not for sale. No purchase, listing or money transfer is involved, and the root is removed with both peer logouts. This passed in `Sandbox Island`.

`--feature object-drag` moves a disposable cube 0.5 m diagonally with the viewer grab-update sequence. The owner's confirmed snapshot and typed event must match the requested destination, and the second bot must observe the same position before the root is removed. This passed in `Sandbox Island` (start and result printed as coordinates); physics, collision and settling are not claimed.

`--feature object-surface` replaces face textures on a disposable cube: face 0 with the viewer default image UUID and face 1 with the transparent UUID. Each edit must match the typed event plus owner and second-bot `ObjectProperties` face lists, the first edit must survive the second, every other face must be unchanged, and the root is then removed. This passed in `Sandbox Island` with both peer logouts. No image upload, tint/glow/material edit or rendering is involved.

`--feature object-shape-parameters` hollows and twists a disposable cube using the packed volume parameters, requires owner and second-bot full-state readback of the same values, restores the original shape, and removes the root. This passed in `Sandbox Island` with both peer logouts. Sculpt/mesh, `ObjectExtraParams` and child parts are not covered.

`--feature simulator-features` fetches and parses the region `SimulatorFeatures` document on both bots and requires identical mesh/BoM/hover/physics-shape results. It printed the live values (mesh upload, BoM, dynamic pathfinding, hover height, group-chat links, game control, PBR terrain, GLTF, texture resolution, material rate/limit, physics shape types, voice server type) and passed in `Sandbox Island` with both peer logouts. No rendering or UI setting changes are applied.

`--feature object-attach-drop` attaches the disposable cube to the Chest point, requires both bots to observe a non-zero parent, drops it again, and requires both to see it become a world root with ownership intact before the root is removed. This passed in `Sandbox Island` with both peer logouts. Detaching into inventory is offline-verified only, because the new inventory item is not identified by any reply.

`--feature offline-messages` fetches the pending offline messages for both accounts through the capability, validates every record's sender, recipient and text, and sends the legacy request on both clients. This passed in `Sandbox Island`: the second account had five pending messages that parsed and matched its own id, while the first had none.

`--feature parcel-read` passes on 2026-11-29: the parcel reply is UDPDeprecated and arrives over EventQueueGet, which the EQ adapter now dispatches into the same parser. Both bots confirmed the parcel rules and dwell, and the PlacesReply arrived. The request body, reply parser, dwell messages and concurrency rejection remain offline-covered as well; LandStatRequest was still unanswered on the sandbox.

`--feature mute-list` mutes the second account by UUID from the first, requires the local filter set to contain it, then removes it and requires the set to be empty. This passed in `Sandbox Island` with both peer logouts. `--feature mute-chat` verifies the chat effect with both bots 2 m apart: a muted peer's shout is **not** delivered, and the same peer's shout arrives after unmuting, which replaces the earlier assumption that nearby-chat delivery was unreliable (the harness had chat disabled). Server-side mute loading still needs the xfer download, which `RequestServerMuteListAsync` plus `DownloadServerMutesAsync` now cover.

`--feature region-diagnostics` requests region information from both bots (requiring the same simulator name and estate), then waits up to 30 seconds for a periodic stats snapshot and a world-time message with non-zero day length. This passed in `Sandbox Island` (estate 1, product SKU 023, max agents 44, object capacity 22500, 35 counters) with both peer logouts. The region also sends the optional `RegionInfo5` chat ranges (whisper 10, normal 20, shout 100, flags 0) and the `CombatSettings` block (flags 5, regeneration 0.1667), both of which `client.Diagnostics.GetRegionInfoAsync` now exposes; each trailing block is probed on a copy so a region without them still parses. `client.Regions.Handshake` exposes the entry `RegionHandshake` snapshot: live it reported colo `aws-us-west-2b`, product `Mainland / Full Region`, sim access 13, `IsEstateManager` false, `RegionProtocols` 1 and `SupportsServerBake` true, with an all-zero sim owner because mainland regions have none.

`--feature sound-observation` compiles a `touch_start` script that calls `llPlaySound` and `llTriggerSound` with the viewer's built-in UI click asset (`4c8c3c77-de8d-bde2-b9b8-32635e0fd4a6`), touches the cube from the second bot, and requires **both** clients to observe the AttachedSound and the SoundTrigger for that exact asset. The check mirrors `canHearSound` over the live agent parcel bitmap and region overlay and fails if a trigger is published when that data says it should be silenced. In `Sandbox Island` the target cell reports `PARCEL_SOUND_LOCAL` but the source is inside the agent parcel, so the observed trigger confirms the in-parcel override; the silent branch needs a SoundLocal parcel with source and listener in different parcels. This is a free check: no asset is uploaded and no L$ is spent. Audio rendering and volume policy are not involved.

`--feature coarse-location` waits up to 45 seconds for the second bot to receive a coarse map update that lists the first bot, requires a non-negative "you" index, checks that the reported steps stay in range, and prints the observed counts. This passed in `Sandbox Island` with both peer logouts. It covers the simulator timer path only; the viewer-side `/message/CoarseLocationUpdate` HTTP node is not something a client hosts.

`--feature smoke-simulators` prints the parsed simulator profiles (location, scriptsEnabled, buildEnabled, lowPopulation and neighbour count) so the configuration can be checked without touching credentials.

`--feature teleport-remote` uses the region the bot actually entered as the origin (not necessarily the first configured entry), then tries each other configured simulator as a destination: it looks the destination up through `MapNameRequest`, teleports with `Teleport.ToRegionAsync`, requires the arrival region name and handle to match, then teleports back to the origin. After `TeleportFinish` was routed from EventQueueGet, the 2026-11-29 run arrived at `Sandbox Island Extension` and returned to `Sandbox Island` with both logouts peer-confirmed. The promotion path no longer conflates its handshake deadline with the session-wide 55 s startup timeout, and the old transport's receive loop ending during promotion is ignored. `EnableSimulator` is also dispatched from EQ and opens the neighbour UDP circuit; `EstablishAgentCommunication` is a viewer-HTTP message a headless client does not host, so per-region capabilities remain unreachable.
`--feature pbr-material` creates a disposable owned root and posts a glTF override for face 0 through `ModifyMaterialParams`, expecting either bot to receive the `GenericStreamingMessage` override. On the live grid the capability reported success but no override stream reached either bot, so the check reports `OverrideAcceptedWithoutBroadcast` and passes with that recorded limit instead of claiming readback. No material asset was uploaded or assigned.
`--feature object-media` creates the usual disposable owned root, reads its six media faces (all undefined, version 0), sets face 0 to `https://secondlife.com/` with auto-play and a whitelist, requires the readback to match, navigates that face, restores the original faces and requires the restore to match, then removes the root. This passed in `Sandbox Island` with both peer logouts. The grid left `object_media_version` at 0 across the update, so the check compares face fields rather than the version number. Parcel media and the viewer's media filters, plug-in rendering and `MediaParcelUpdate` observation are not implemented.
`--feature group-account` finds the designated Bad Coders group from the login event queue's `AgentGroupDataUpdate` membership rows (the public profile does not publish it), then reads the group money summary, details and transactions for the 7-day current interval from the owner account. This passed in `Sandbox Island` with both peer logouts: balance 0, no credits/debits, four non-exempt members, summary start date 2026-11-20 with tax dates 2026-11-27, and empty detail and transaction lists. The grid reported the details and transactions start date one day later than the summary's, so the check compares start dates for presence rather than equality. No group state was changed; the second account's accounting rights were not probed.
`--feature environment-eep` reads the region environment from both bots through `ExtEnvironment` and requires matching parsed summaries, a positive day length, at least one populated track and ordered keyframes inside a single day. This passed in `Sandbox Island` with both peer logouts: the grid returned the legacy `Region (legacy)` document with `env_version` 1, a 14400 s day starting at offset 57600, altitudes 1000/2000/3000, one water frame and eight sky frames at eighth-day intervals. The region document carries no `region_id` and a `parcel_id` of -1, so the per-parcel read is skipped instead of inventing an id; parcel-specific environments, applied environment writes and `PushExpEnvironment` delivery have no live evidence. `--feature region-reads` additionally live-verified ScriptDefinitions keyword resolution, AIS depth-1 children, the children subset and the folder links route.
`--feature profile-picks-classifieds` reads both bots' classified lists through `avatarclassifiedsrequest`, then creates a nonce-named pick at the actor's observed global position, requires the `pickinforequest` readback to report the exact name/creator/parcel/enabled state, has the second bot read the same pick, edits the name and rechecks the readback, and finally deletes the pick and requires the readback to time out. This passed in `Sandbox Island` with both peer logouts. The grid normalises `\r\n` to `\n` in the stored description and leaves `SimName` empty on fresh picks, so those fields are compared after normalisation. Both smoke accounts currently have zero classifieds, so only the list request and the empty reply are live-confirmed; `ClassifiedInfoReply` is covered offline and classified creation/deletion is not exposed because listings cost L$.
`--feature profile-image` uploads a locally generated 32×32 JPEG2000 codestream through `UploadAgentProfileImage`, requires the returned asset to appear in the actor's `AgentProfile` readback and in the second bot's read of the same profile, then restores the original selection (clearing it when the account had no image) and rechecks both bots. It passed in `Sandbox Island` with both peer logouts; the live uploader rejected a JP2 container with `LLKDUMessageError::flush()` and accepted the raw codestream. The uploaded asset itself remains on the account because the client has no asset-deletion path.

`--feature object-properties-family` requests the hover/pay identity for the disposable cube from both bots and requires the owner, group, masks, sale data, category and name to match the full `ObjectProperties` readback. This passed in `Sandbox Island` with both peer logouts. Pay-price and buy flows are not implemented.

`--feature object-ownership` toggles the disposable cube's search-inclusion flag on and off, requiring the owner readback and the second bot's full-update readback to match each time, then restores the original flag. This passed in `Sandbox Island` with both peer logouts. Owner deeding and group association are offline-verified only: deeding needs group object-deed power and land authority, and the client does not track an active group.

`--feature object-duplicate` duplicates the disposable cube with a 0.75 m by 0.5 m offset, requires the returned copy to be a new owned root, requires the second bot to observe it near the requested position, rechecks the original, then deletes the copy and confirms it is gone before removing the root and logging out. This passed in `Sandbox Island`. Ray duplication is offline-verified only.

`--feature object-extra-params` creates a disposable cube, sets a light (radius 6, tinted colour) and flexible-path parameters (tension 2, drag 1.5, gravity 0.4, wind 1), and requires the owner readback plus the second bot's readback to match. It then clears the light while keeping flexible in use, restores the original absence of both parameters, rechecks the observer, and removes the root. This passed in `Sandbox Island` with both peer logouts. Sculpt and projector-light packets are covered offline but not live-verified.

`--feature asset-upload` reads the login benefits (live: texture/sound/animation upload costs of 10 L$, large texture 50 L$, attachment limit 38), then uploads one small generated JPEG2000 texture into the account's texture folder. It requires the AIS readback name, description, asset ID and numeric type, requires the balance to drop by the reported `upload_price` (live: 10), requires the requested move/transfer next-owner mask with no everyone or group permissions, then trashes and purges the item and confirms it is gone before both peer-confirmed logouts. Passed in `Sandbox Island` three times. When the region does not grant `NewFileAgentInventory`, `UploadsClient` falls back to the legacy `AssetUploadRequest`/VFile path and creates the item after `AssetUploadComplete`; that branch is offline-verified because Second Life grants the capability. Each run costs the grid's texture upload fee, so run it sparingly; sound and animation uploads are not live-verified.

`--feature object-physics` edits a disposable static cube's friction, density, restitution, gravity multiplier and convex-hull shape individually. The second bot confirms each capability snapshot, typed publication and unchanged physics/temporary/phantom flags. It changes/restores the legacy material, observes the simulator's physics-value reset, then explicitly restores all original physics settings before both bots confirm removal and peer logouts. This passed in the Weapons sandbox. An earlier root `None` attempt was rejected by the simulator and cleaned up; the API now rejects that request before submission. Dynamic collision/mass/motion, child and mesh physics are not live-verified.

`--feature object-click-action` configures Sit, Open, Disabled and Ignore on a disposable cube, then restores the original Touch action. The second bot confirms each fresh action and unchanged geometry/material; both confirm removal and peer logouts. This passed in the Weapons sandbox. It does not execute those actions or test purchasing, payment, media or child edits.

`--feature task-inventory-copy` compiles a free counter script, copies it to the first bot's Scripts folder and verifies the copied source's exact bytes and actual transfer asset ID. The second bot touches before/after; exact replies must increment from 1 to 2 without resetting the retained running Mono script. Both copies' source assets must remain identical. Only newly created test personal items are removed, then both bots confirm world-root removal and peer logouts. This passed in the Weapons sandbox. Personal and task metadata concealed script UUIDs, so content verification uses authorized transfers rather than treating zero as a failed copy.

`--feature personal-script-upload` uses that disposable personal copy, uploads valid source and confirms compilation/exact stored bytes, submits invalid source and verifies the compiler failure plus actual stored state, then restores valid source. The live server stored the invalid source despite rejecting compilation. An additional observer touch must advance the original task script's counter to 3 without changing its source. Personal/world test items are removed and both logouts confirmed. This passed in the Weapons sandbox with only free uploads; it does not test personal-script execution or paid asset creation.

`--feature inventory-scripts` independently creates a new personal script for each bot, verifies its creation event and authorized default-source download, compiles replacement source using the free capability, and confirms exact source/asset plus unchanged item metadata/full next-owner permissions. Only the created personal scripts are trashed/deleted and folder absence is checked. Both peer logouts succeeded in the Weapons sandbox. The shared notecard creation/save/edit/download live mode was rerun successfully after creation-code reuse. No script execution, paid upload or arbitrary inventory deletion is tested.

`--feature personal-task-script` creates one disposable personal counter script and compiles it once using the free capability. It verifies stopped insertion and task-only removal, then running insertion of the retained same personal source. The observer's touches must produce exact counter replies 1/2 across a stop/restart, demonstrating real execution and preserved state. Both task insertions require typed events, actual source equality and unchanged personal inventory. The live server assigns new task creation/last-owner metadata; permission/name/type/source preservation remains required. All created task/personal items and the world root are removed and both logouts peer-confirmed. This passed in the Weapons sandbox; no paid uploads, no-copy transfers, templates or other users' inventory were used.

`--feature personal-task-notecard` creates one nonce-named plain personal notecard, saves exact Unicode text, and inserts it into a disposable owned root. It requires the typed insertion event, exact task asset/bytes readback through task inventory authorization, and an unchanged personal original. A disposable LSL script created in the same root then reads the notecard's known lines on the observer's touch and reports them by owner IM, proving the copied bytes are usable task content. Only the created script/notecard and the world root are removed, with absence checks and both peer logouts. This passed in the Weapons sandbox with no paid upload; the peer assigned a fresh task creation date and personal-owner last-owner attribution, matching the client's documented copy normalization.

`--feature object-inventory-removal` creates two disabled scripts in its new cube, removes only one, confirms exact absence and preservation of the other, then verifies the retained script is still stopped. It passed in the configured Weapons sandbox, with both-bot root removal and peer-confirmed logouts. It does not remove existing personal inventory or unrelated object contents.

`--feature object-touch` installs a small script in its new owned cube, then has the second bot request a touch. It requires two script IMs identifying that second avatar through `llDetectedKey(0)`, one for touch-start and one for touch-end. The owner received both in the Weapons sandbox; both bots observed root deletion and confirmed logout. The check never touches unrelated objects.

`--feature object-seating` installs a seat target on a new owned cube and requires sitter parenting, the first bot's independent observation, and a script IM identifying the sitter. It then requires both bots to observe standing before removing the cube. `object-seat-approach` independently tests an unscripted owned cube moved farther away and reports whether a local approach occurred. Both passed with peer-confirmed cleanup/logouts. The live server seated directly in both cases despite the AutoPilot flag; local walking/AgentSit ordering is verified offline, not claimed live.

`--feature animations` starts the free built-in hello animation on the first bot and requires both self and peer signaled-state observation. Independent bounded cleanup stops it and requires absence from both avatars' observations. It passed in the Weapons sandbox with both logouts peer-confirmed. It skips an already-active hello rather than stopping a pre-existing animation, uploads no assets, spends nothing, and does not claim rendered playback.

`--feature map-region` independently resolves the current region from both bots and requires each returned name/handle to match the simulator handshake. It passed for Sandbox - Weapons testing (no damag with both peer-confirmed logouts. It is read-only, spends nothing, and retains public map-row diagnostics for ambiguity failures without logging account/session data.

`--feature resident-search` performs read-only name searches for each configured peer and then independent UUID lookups. Both directions must resolve the connected peer's avatar ID, and both logouts must be peer-confirmed. It never prints the configured usernames or changes account names.

`--feature resident-profile` reads both peer profiles and validates identity without printing profile fields. `--feature resident-profile-edit` temporarily changes the first account's description, confirms it from the second account, and restores the original with peer readback before logout. Restoration has an independent bounded cleanup window; unexpected concurrent text is not overwritten. These checks passed with two peer-confirmed logouts and no money spent.

`--feature resident-firstlife-edit` independently performs the same reversible check on the first-life description. Its live run also confirmed the change and original restoration from the second account, with both logouts peer-confirmed.

`--feature resident-notes` temporarily writes private notes about the second account, confirms the first account's readback, checks that the peer's own notes and public descriptions are unchanged, and restores the original private notes. Notes cannot be confirmed by the peer because they belong to the writer. The retained check passed with restoration readback and both peer-confirmed logouts; it prints no notes or profile text.

`--feature resident-search-visibility` reversibly toggles the publication flag, requiring peer observation of the changed and restored values. Its live run passed with both logouts peer-confirmed; search-index behavior was not tested. The separate `resident-hide-age` check found no advertised age-visibility field and stopped before any mutation, so that setting remains offline-tested only on the current live server.

The runner has a 65-second deadline per requested bot, plus 120 seconds for a retained feature check, and handles Ctrl+C with bounded session logout. Object cleanup has a separate bounded deadline. A failed startup or experiment still closes every client. Exit code `0` means the experiment and all peer-confirmed logouts succeeded; `1` means a runtime failure, cancellation, or unconfirmed logout; `2` means invalid arguments, profiles, or platform. Keep temporary experiment code and any sensitive output out of commits unless a permanent check is explicitly requested. Existing live-grid safety restrictions apply.

Both baseline bot modes passed on the live grid on November 26, 2026, with region entry and peer-confirmed logout for every requested bot. The first-profile encoded sandbox start also passed the exact-name verification below.

## Opt-in live smoke test (Windows)

Create `%LOCALAPPDATA%\LibFopSLop\smoke-test.json` yourself, outside the repository. For example, open the file in an editor using PowerShell:

```powershell
$folder = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'LibFopSLop'
New-Item -ItemType Directory -Force -Path $folder | Out-Null
notepad (Join-Path $folder 'smoke-test.json')
```

Save this shape with your own values; do not put the values on the command line or in source control:

```json
{
  "clients": [
    {
      "username": "USERNAME",
      "password": "PASSWORD"
    }
  ]
}
```

The Windows CLI automatically replaces each nonempty `password` in `clients` with a `protectedPassword` value before logging in. It hashes the password for Second Life's legacy login protocol and protects that password-equivalent digest with Windows DPAPI for the **current Windows user**. To migrate the file without contacting Second Life, run:

```powershell
dotnet run --project LibFopSLop.Cli -- --live-smoke-test --protect-credentials
```

Keep the file private. A saved protected value normally cannot be used from another Windows account or machine; to reset it, remove `protectedPassword` and enter a fresh `password` field. Do not keep both fields in the same profile. Close the file in your editor before migration and don't save an old plaintext copy over the updated file. Replacing the file does not erase copies already in backups, editor history, or filesystem snapshots. If migration cannot replace the file, the CLI reports `SmokeCredentialRewriteFailed` and does not log in.

Run manually, never from CI:

```powershell
dotnet run --project LibFopSLop.Cli -- --live-smoke-test
```

For automation or troubleshooting, add `--diagnostic-json` after `--live-smoke-test`:

```powershell
dotnet run --project LibFopSLop.Cli -- --live-smoke-test --diagnostic-json
```

This writes one JSON object per stage, failure, or logout outcome. It includes elapsed time, safe HTTP/socket error classifications, and aggregate circuit observations when available. It excludes credentials, server-provided text, URLs, session identifiers, chat, and packet contents. The process exit code still determines whether the smoke test passed.

To check the first smoke profile's configured location against the actual simulator name, run:

```powershell
dotnet run --project LibFopSLop.Cli -- --live-smoke-test --verify-start-region "Sandbox - Weapons testing (no damag"
```

This opt-in mode additionally prints the simulator-reported region name. It requires an exact, case-sensitive name match from `RegionEnteredEvent` after circuit readiness and a peer-confirmed logout. It sends no chat or movement input and does not use the second profile. A successful login alone is insufficient because the grid can place an avatar in a fallback region. Library callers can subscribe to `RegionEnteredEvent` before connecting to receive the name from `RegionHandshake` and the region handle validated by `AgentMovementComplete`.

This mode uses the official login URI with no endpoint override or HTTP proxy, reports sanitized milestones, and returns nonzero on a failed required stage or unconfirmed logout. It sends no chat and does not verify chat. The session has a startup deadline of 55 seconds and a bounded six-second logout attempt, including best-effort cleanup on failure.

## Opt-in two-account nearby chat check

For the chat check, use two different accounts and configure nearby start positions in the same region. The chat check uses the first two entries in `clients` and requires `location` on both. A plain `--live-smoke-test` uses only the first entry, defaults its location to `last` when omitted, and sends no chat. Replace old top-level credential fields with the `clients` array; numbered fields are no longer supported.

```json
{
  "clients": [
    {
      "username": "FIRST_USERNAME",
      "password": "FIRST_PASSWORD",
      "location": "REGION/128/128/25"
    },
    {
      "username": "SECOND_USERNAME",
      "password": "SECOND_PASSWORD",
      "location": "REGION/128/128/25"
    }
  ]
}
```

```powershell
dotnet run --project LibFopSLop.Cli -- --live-smoke-test --verify-chat
```

This submode sends one unique nearby message per account after both enter their initial regions. It succeeds only if each opposite client receives the matching normal agent chat from the expected sender within eight seconds and both logouts are peer-confirmed. The JSON identifies accounts only as `client: 1` or `client: 2`; on chat records, this is the **sending** client. `RecipientReceived` is the delivery check. `SimulatorAcknowledged` is only a transport observation. If an ACK is followed by `RecipientTimedOut`, first confirm both avatars actually landed within normal chat range in the same region. Avoid immediate retries if either logout was unconfirmed.

## Opt-in display-name check

Use the same two smoke profiles: the first observes, and the second must be `nopbot`. The read-only check verifies both event queues, the accounts' initial positions, and the grid's reported eligibility without sending a change:

```powershell
dotnet run --project LibFopSLop.Cli -- --live-smoke-test --check-display-name
```

The following command attempts the actual change to `Beep Boop`. It sends at most one change request, and passes only if the setter receives a successful `SetDisplayNameReply`, the first client receives the matching `DisplayNameUpdate`, and both logouts are confirmed. If the change is unconfirmed or the observer times out, check the current name before considering another attempt. A missing reply does not establish that the name stayed unchanged.

```powershell
dotnet run --project LibFopSLop.Cli -- --live-smoke-test --verify-display-name "Beep Boop"
```

For library callers, opt in with `new SecondLifeClient(receiveNearbyChat: true, enableDisplayNames: true)`. `client.Names.GetOwnAsync()` waits for a valid event-queue batch and fetches the current account name. `client.Names.SetOwnAsync()` fetches the old name and checks cooldown before posting. Consume `DisplayNameUpdatedEvent` on the existing event stream. Cancellation cannot undo a request already sent.

## Manual chat check

1. Run `dotnet run --project LibFopSLop.Cli -- --chat-status` and wait for `RegionEntered`. Use a second account/viewer (or ask another person nearby), not the same account.
2. Send a nearby message from the second viewer and verify the CLI shows its sender and text. Reply from the CLI and confirm that the other viewer displays it. `--chat-status` also prints when the simulator has acknowledged the send; if an ACK appears but the second viewer sees nothing, check that both avatars are within normal chat range in the same region.
3. Leave the CLI idle for a few minutes, repeat both directions, then use `/quit`. Expect `Logout: PeerConfirmed`.

The single-account smoke and the two-account nearby chat check have both passed on the live grid. The chat check observed delivery in both directions and peer-confirmed logout for both accounts. A prior attempt stalled after the movement request was acknowledged, so startup is not proven consistent. Neither check covers multi-minute idle stability or display in the official viewer. If startup stalls, collect the sanitized failure and logout records; do not share credentials, capability URLs, raw login traffic, or packet dumps.
