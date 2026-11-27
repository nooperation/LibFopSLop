# LibFopSLop

LibFopSLop is a headless Second Life client for text chat and avatar movement in the initial region. The existing `LibFopSLop.slnx` contains `Protocol` (LLUDP and HTTP), `Client` (headless session API), `Cli` (terminal UI and live smoke checks), `LiveTests` (minimal live experiment runner), and `Tests` (offline xUnit). All projects target `net11.0` using the installed .NET SDK 11.0.100. The libraries do not need the official viewer or its template at runtime.

See [LLUDP message coverage](docs/udp-message-coverage.md) for the complete official message-template inventory and current implementation status. The table can be regenerated from a configurable local viewer checkout with `tools/Generate-UdpMessageCoverage.ps1`.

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

`client.Chat.Mute(id)` and `Unmute(id)` locally filter resident/object text before event publication. Muting a resident suppresses nearby chat from their objects and owner-addressed object IMs; muting an object suppresses that object's nearby chat and object IMs. Direct text, conference/group text, and typing from muted senders are also filtered. Configure mutes before connecting when possible. These are client-local preferences, retained across that client's reconnects, not a grid mute-list update; they do not block UDP traffic or retroactively remove queued events. `new SecondLifeClient(receiveNearbyChat: false)` disables nearby-chat publication entirely.

`client.Inventory.CreateNotecardAsync(folderId, name, description, token)` creates a personal notecard with simulator callback and inventory readback. `SaveNotecardAsync(itemId, text, token)` uses the free update capability and confirms the stored asset ID; `GetNotecardAsync(itemId, token)` downloads through inventory authorization and decodes exact UTF-8 text. Only owned, copyable plain version-2 notecards are supported; saving additionally requires modify permission. Text is limited to 65,536 UTF-8 bytes. Embedded inventory and unassigned assets are rejected explicitly. `PersonalNotecardSavedEvent` reports confirmed asset metadata. After an ambiguous creation failure, inspect the destination before retrying.

`client.Inventory.OfferItemAsync(recipientId, itemId, token)` submits an owned, copyable, transferable base-item offer and returns its transaction ID; submission is not delivery confirmation. Subscribe to `InventoryOfferEvent` before exchanging items. A resident offer's `ItemId` identifies the recipient's already-delivered copy, not the sender's original. `RespondToOfferAsync(transactionId, destinationFolderId, token)` verifies/moves that owned copy into the chosen ordinary folder; passing null moves only that copy to Trash. `InventoryOfferHandledEvent` confirms the decision's actual parent readback. Resident decisions do not send legacy accept/decline IMs or prove that the sender observed a human choice. Object/group responses remain reliable submissions, not completed-delivery confirmations. Folder offers and no-copy transfers are not supported by these base-item workflows.

`client.Objects.TakeCopyAsync(objectId, destinationFolderId, token)` saves an owned copyable world root to ordinary personal inventory and retains the world object. It requires a new matching inventory notification, fresh owner/creator/name/type/parent readback, uniqueness against the folder baseline, and fresh world-state retention. `ObjectInventoryCopyCreatedEvent.TransactionId` is the local request ID; `TransactionMatched` reports whether the simulator echoed it, and `AssetId` remains null when unavailable. Neither ACK nor a successful `DeRezAck` completes creation. Avoid source edits and concurrent same-name/creator inventory creation; after an ambiguous failure, inspect the destination before retrying. Destructive take/return and attachment/task/god destinations are excluded.

`client.Objects.RezInventoryAsync(itemId, new InventoryObjectPlacement(position), token)` rezzes an owned copyable personal inventory object without consuming it. Position is a surface endpoint; `Raycast` requires `RayStart` and uses the viewer's extended ray. The API confirms a new selected world root near that ray, fresh owner/creator/name, any supplied source-item reference, and inventory-original retention before emitting `InventoryObjectRezzedEvent`. `InventoryReferenceMatched` distinguishes a real item-reference echo from an unavailable one. Coalesced bundles, links, no-copy items, Library/Trash/task/notecard sources are excluded. Do not concurrently rez from another client for the same account; after an unconfirmed operation, inspect the scene before retrying. The API preserves stored object transforms rather than applying primitive creation defaults.

`client.Objects.UpdateInventoryMetadataAsync(objectId, itemId, name: ..., description: ..., cancellationToken: token)` edits owned modifiable task contents in an owned modifiable object. Omitted fields remain unchanged; an empty description clears it. Names require printable ASCII without `|` or surrounding whitespace; descriptions permit printable ASCII and LF without `|`, up to 127 bytes. Unsupported viewer-sanitized text is rejected before submission. Fresh inventory must confirm both effective fields, permissions and available asset identity before `ObjectInventoryItemMetadataChangedEvent`; available running state must remain unchanged. The operation does not upload/replace assets, restart scripts, transfer items or change permissions. Avoid concurrent metadata/permission edits through another client. Hidden asset identity cannot prove content preservation by itself; use a source/content download or script-defined effect when needed.

`Objects.CopyInventoryItemAsync(objectId, itemId, destinationFolderId, token)` copies one owned copyable task item from an owned world root into ordinary personal inventory. It requires a new-item peer notification, matching fresh owner/creator/name/description/types/parent, available asset consistency and unchanged source contents/runtime before `ObjectInventoryItemCopiedEvent`. `AssetIdentityMatched` is false when identity is hidden, not an assumed match. This uses the viewer's `MoveTaskInventory` copy path; no-copy destructive moves, links, attachments/children and group/non-owned authority are excluded. Avoid simultaneous matching-item creation or source edits; after an ambiguous result, inspect the destination before retrying.

`Objects.InsertScriptAsync(objectId, personalItemId, running: false, cancellationToken: token)` copies an owned copyable modifiable personal LSL script into an owned modifiable world root. It preserves the personal original and submits the viewer's `RezScript` inventory-drop packet once. Completion requires a unique new task item, matching permissions/metadata, exact authorized task and retained-personal source bytes/asset IDs, a peer `ScriptRunningReply` matching the requested running state, and a retained world root. `ObjectScriptInsertionResult`/`ObjectScriptInsertedEvent` expose the actual task item, asset and runtime state. New task IDs/creation dates can differ; last-owner attribution may become the personal owner. Running defaults to false and is not compiler or execution proof. Use explicit script replies to confirm execution. This needs `RequestTaskInventory`, personal inventory access and `EventQueueGet`; no-copy moves, replacement of an existing item, templates, children/attachments and group/Library authority are excluded. Inspect contents before retrying ambiguous failures.

`Inventory.CreateScriptAsync(folderId, name, description, token)` creates a personal LSL script once, with the simulator's default source and full next-owner permissions. The API requires a correlated simulator callback and consistent owned copy/modify item metadata before returning or publishing `PersonalScriptCreatedEvent`. Subtype zero explicitly selects LSL rather than Lua; no world script is executed. Use `UploadScriptAsync` to replace its default source. Name/description limits match personal notecard creation. Inspect the destination before retrying ambiguous creation failures.

`Inventory.GetScriptSourceAsync(itemId, token)` reads owned copyable **and modifiable** personal LSL source through inventory authorization, including when metadata hides the asset UUID. `PersonalScriptSourceReadEvent` contains the actual transfer asset ID and exact strict UTF-8 source. Library, group-owned and permission-bypass reads are excluded. Source is bounded by the existing script-transfer limit; timeout/cancellation uses the existing transfer abort path. Do not log script content.

`Inventory.UploadScriptAsync(itemId, source, token)` updates an owned copyable modifiable personal LSL script using the free `UpdateScriptAgent` capability and Mono target. It preserves inventory metadata and confirms the actual stored source through an authorized transfer, not a cached asset UUID or HTTP acceptance. `PersonalScriptCompilationResult` and its typed event distinguish `Compiled`, `UploadedAssetId`, `StoredAssetId` and `SourceStored`. A compiler rejection can still store invalid source: inspect both booleans and retain your previous text when restoration is needed. The API never executes the personal script, retries an upload, accepts a fee or changes a task script. Source is strict Unicode without NUL, bounded to 1 MiB of UTF-8.

`DeleteTrashedItemAsync(itemId, token)` permanently deletes only that owned base item already in Trash and confirms its absence. It never purges all Trash. Prefer `TrashItemAsync` for reversible removal.

`ScriptControlsChangedEvent` exposes immutable simulator takeover/release rows with raw control masks and pass-to-agent flags. These are unattributed deltas, not a full-state snapshot. `client.Scripts.RequestControlReleaseAsync(token)` sends the ordinary viewer Release Keys request for this avatar's controls from all scripts; submission or ACK does not establish release. Observe the peer's release event. This does not automatically grant permission or change caller-held movement input.

`client.Movement.TeleportWithinRegionAsync(position, lookAt, token)` teleports within the current 256-meter region and returns the simulator's actual arrival, direction, location ID and raw flags. Stand first. It clears held input, blocks new movement while pending, and requires an own-agent `TeleportLocal`, not an ACK; rejection/30-second timeout fail explicitly. Arrival updates camera position, heading and flight mode and publishes `LocalTeleportCompletedEvent`. The server may adjust the landing position. Cross-region, landmark/home and lure teleports are not included, and cancellation cannot undo a request already sent.

Internally, each connection has one actor responsible for circuit ordering and teardown. Movement, objects, display names, and group administration have connection-scoped state owners; scene and pending workflow state are discarded on disconnect.

Only the official production grid and legacy Second Life agent/password credentials are supported. MFA, terms/critical-message confirmation, and login continuations that require a different endpoint or method are not implemented. A challenge is not a successful login. See [protocol notes](docs/protocol-notes.md) for the stage definitions and limitations.

### Owned objects

`client.Objects.GetObserved()` returns a connection-scoped snapshot of observed volumes. `ObjectChangedEvent` supplies immutable identity, parent, transform, update flags, and any fetched properties; use an independent subscription rather than deriving reliable object state from the lossy legacy event stream.

`CreateAsync(new ObjectCreation(position) { ... }, token)` creates a cube, cylinder, sphere, or torus. `SurfacePoint` placement requires a known surface intersection; do not pass an arbitrary airborne point as a land hit. For simulator raycasting, set `Placement = ObjectPlacement.Raycast`, `RayStart`, and use `Position` as the ray end. The result contains the actual simulator position, not an invented terrain height. Creation is serialized and completes only after observing a new selected object near the requested ray and confirming its creator and owner through `ObjectProperties`.

`GetPropertiesAsync(id)` reads owner/creator/group IDs, permissions, sale information, inventory serial, names, and texture IDs from simulator selection replies. `SetNameAsync` and `SetDescriptionAsync` require ownership and modify permission, and wait for matching readback. `DeleteAsync` requires ownership and a root object, always sends `Force = false`, and waits for simulator scene removal. It does not purge personal inventory. Ordinary disappearance is not proof of destruction. Timeouts and cancellation never mean the workflow succeeded; an already-sent mutation can have an unknown outcome.

`GetInventoryAsync(id)` fetches an owned object's current contents through `RequestTaskInventory`. It returns a wrapping 16-bit inventory serial, available item details/permissions, and nullable script running, faulted, and runtime fields. Missing script state is unknown, not stopped. Each call fetches a complete snapshot without conditional-cache serials; ownership is refreshed first, but modify permission is not required for this read. Grids without the capability report a missing grant; the legacy UDP/file-transfer path is not implemented.

`RemoveInventoryItemAsync(id, itemId)` permanently removes one existing item from an owned modifiable object's contents. It sends once with a fresh simulator-local object ID and returns only after a full contents read no longer contains that UUID. `ObjectInventoryItemRemovedEvent` reports confirmed removal independently. This does not copy the item out or move it to personal Trash; save anything needed before removal. Other contents are not targeted, and ACKs alone do not complete the operation.

`CreateScriptAsync(id, name, description, enabled: false)` creates a default LSL script in a freshly confirmed owned, modifiable object. It prefers `CreateTaskInventoryItem`, otherwise uses the viewer's `RezScript` fallback. Creation is serialized with other object mutations and completes only after a unique new owned item appears in task inventory. It does not retry ambiguous creation failures. New scripts are disabled by default; the legacy path uses the simulator's default LSL VM rather than promising a compiler choice. `GetScriptStateAsync(id, itemId)` separately requests running/compiler state and waits for a matching event-queue reply. `ObjectScriptStateEvent` is independently subscribable; missing compiler flags remain unknown.

`UploadScriptAsync(id, itemId, source, running: false)` saves UTF-8 LSL source and requests Mono compilation through the two-stage `UpdateScriptTask` capability. It accepts at most 1 MiB, requires fresh object/item ownership and modify rights, rejects paid uploads and off-authority uploader endpoints, and never retries ambiguous uploads. Compiler rejection returns explicit errors and the actual current script state; old bytecode can remain running. Successful compilation uses the upload's new asset UUID and matching running/Mono state, not a potentially stale task-inventory asset reference. Subscribe independently to `ObjectScriptCompilationEvent` or `ObjectScriptUploadResponseEvent`. Compilation and a running flag alone do not prove execution.

`GetScriptSourceAsync(id, itemId)` downloads an owned script's source through its simulator-authorized inventory identity, not a raw asset URL. It requires a freshly confirmed owned modifiable object and an owned copy/modify LSL-text item, and serializes with object mutations. The returned `ObjectScriptSource` includes exact UTF-8 text, the resolved asset UUID and received packet count; `ObjectScriptSourceEvent` is independently subscribable. The receiver requires transfer metadata, complete ordered bytes matching the declared size, and the final Done status. It handles duplicates and out-of-order packets, limits source to 1 MiB, packet payloads to 2,048 bytes, delayed packets to 100 and total packets to 2,048, and attempts a reliable abort on timeout/cancellation. Source and credentials are never included in default diagnostic strings. No disk/cache access, personal-inventory reads, or arbitrary asset downloads are added.

`SetScriptRunningAsync(id, itemId, running)` changes an owned modifiable script's enabled state and waits for matching simulator state readback. `RequestScriptResetAsync(id, itemId)` queues the viewer-backed reset request; its return and `ObjectScriptResetRequestedEvent` do **not** confirm reset or execution because the protocol has no reset-completion reply. Observe a script-defined effect separately. These operations share the object mutation serialization. `RegionEnteredEvent.Flags` preserves handshake flags, and `ScriptExecutionDisabled` reports the region-level skip-scripts flag; a clear flag does not establish parcel permission or actual execution.

`RequestTouchAsync(id)` queues the viewer's menu touch-start/touch-end pair for a currently observed object; ownership is not required to interact. It obtains a fresh local ID, uses zero drag offset and explicit unknown surface-pick fields, and queues both packets in one actor turn so cancellation cannot split the local pair. As in the viewer menu path, these packets are unreliable; local queueing and `ObjectTouchRequestedEvent` are not delivery or workflow confirmation. Observe an object-specific response. Surface picks, dragging and held grabs are not implemented.

`client.Movement.SitOnAsync(objectId, token)` requests an observed object seat with zero local pick offset; an overload accepts an explicit offset. It requires both a matching simulator approval and self-avatar parenting to the fresh object local ID. It preserves already-completed server seating even when the reply's AutoPilot flag is set. If approach is still needed, a bounded, straight-line walking controller waits for an observed position within 0.5 meters before sending AgentSit; manual input interrupts that controller without being overwritten by cleanup. This is not obstacle navigation, terrain clamping, flight approach, or moving/compound-linkset seat support. Timeout/cancellation leaves an unconfirmed outcome, not proof that the avatar stayed standing.

`GetStateAsync(id)` requests fresh full simulator state for an observed object. `SetTransformAsync(id, new ObjectTransform(Position: position, Rotation: rotation, Scale: scale))` edits a freshly confirmed owned, modifiable root and waits for matching full-state readback. Supply only the fields being changed. Positions are region-local, scales are meters, and rotations are normalized quaternions. `ApplyToLinkedSet` defaults to true; `UniformScale` requires a scale. Uniform scaling plus rotation uses two viewer-compatible packets rather than bundling an ignored rotation; this is not atomic. Confirmation covers the root's requested fields, not every child in a linkset. Custom shape parameters, surfaces, and child-part editing remain unimplemented.

`SetMaterialAsync(id, material)` changes the primitive's legacy physical material, not its textures or PBR materials. It preserves opaque upper material-byte flags; `WorldObjectSnapshot.Material` exposes the base material separately from `MaterialFlags`. The simulator can reset custom physics values when the base material changes; apply `SetPhysicsAsync` afterward when those values must be restored. `SetBehaviorAsync(id, new ObjectBehavior(Phantom: true))` changes any supplied physics, temporary-on-rez, or phantom flag, preserving unspecified values from a fresh simulator snapshot. Both require a modifiable owned root and matching readback. Temporary-on-rez objects can expire automatically; physics can move objects under simulator control. Behavior-only changes do not submit advanced physics parameters.

`Objects.GetPhysicsAsync(id, token)` reads an observed object's physics shape and nullable density, friction, restitution and gravity multiplier through `GetObjectPhysicsData`. `SetPhysicsAsync(id, new ObjectPhysicsChange(Friction: 0.65f), token)` edits a modifiable owned world root, preserving omitted physics values and current physics/temporary/phantom flags. Missing required values fail rather than becoming defaults. Root shape `None` is rejected; `Primitive` and `ConvexHull` are supported. Density uses the unchanged viewer field without unit conversion. Confirmation requires capability readback and fresh preserved flags, not an ACK. `ObjectPhysicsPropertiesChangedEvent` publishes immutable capability and resolvable current-region event-queue observations. Avoid concurrent edits through another client; cancellation cannot undo an already-submitted change.

`Objects.SetClickActionAsync(id, ObjectClickAction.Sit, token)` configures an owned modifiable root's default click-action metadata and requires matching fresh world-state readback. `WorldObjectSnapshot.ClickAction` exposes full/compressed observations, including unknown raw enum values; the setter accepts only defined actions. `Buy` requires an existing nonzero sale type and does not put the object up for sale. `Pay` does not establish that a script handles payments. Setting metadata never executes a click, buys/pays, seats an avatar, or opens media. Child and attachment edits remain excluded.

`SetPrimitiveKindAsync(id, kind)` converts a modifiable owned root between the four supported cube/cylinder/sphere/torus presets and verifies the complete quantized shape. `WorldObjectSnapshot.Kind` is non-null only for an exact supported preset without sculpt/mesh parameters. Custom, sculpted, and mesh shapes are rejected rather than overwritten. Rotation is not implicitly changed by a preset conversion.

`LinkAsync(rootId, childRootIds)` links owned modifiable roots, placing the requested root first on the wire and confirming the requested parts' parent IDs. `UnlinkAsync(objectIds)` extracts the specified owned modifiable parts and confirms that each becomes unparented. Each call accepts at most 254 distinct IDs in the current simulator. Results cover requested parts, not an enumeration of every existing descendant. Unknown parents and attachment extraction are rejected; advanced physics-shape normalization and larger batched selections are not implemented.

`SetPermissionsAsync(id, new ObjectPermissionChange(ObjectPermissionField.NextOwner, ObjectPermissionBits.Copy, false))` changes supported group, everyone, or next-owner permission bits on an owned root and verifies the entire affected mask. It does not expose base/owner-mask overrides or administrative powers. Ownership is required, but modify permission is not required merely to limit next-owner rights. Grants cannot exceed owner rights; everyone-copy requires owner copy/transfer, and next-owner permissions cannot disable both copy and transfer.

`SimulatorAlertEvent` exposes simulator notification text and structured parameters without assigning an unrelated alert to a particular outstanding operation. The live runner reports only known notification identifiers or sanitized categories, never arbitrary parameters.

### Avatar movement

`client.Animations.StartAsync(assetId)` and `StopAsync(assetId)` set one animation's server-signaled state. They return the latest known snapshot without sending if it already matches; otherwise they send once and require a matching self-avatar snapshot within 20 seconds. `SetPlayingAsync` exposes the same idempotent operation. `GetObserved()` returns the latest self snapshot, or null before any update. Independent `Subscribe<AvatarAnimationStateEvent>()` subscriptions receive complete snapshots for self and peers, including animation sequence numbers and available source identities. Packet ordering is tracked per avatar with a 4,096-avatar session bound; `AvatarAnimationTrackingLimitEvent` explicitly reports loss of new peer tracking while reserving self tracking. These APIs do not load assets, render motion, automatically finish arbitrary non-looping animations, or reset animation overrides.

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

### Simulator capabilities

- The client requests the official viewer's full base seed list. Pass `additionalCapabilities` to the `SecondLifeClient` constructor to request newer or custom names. After connecting, `client.Capabilities.GetGranted()` lists what the region actually granted as usable HTTPS endpoints, including unsolicited grants. `SeedGranted` means the seed exchange succeeded, not that every requested name was granted.
- `client.Capabilities.SendAsync(name, method, ...)` uses the grant without exposing its URL. It accepts optional request bytes, media type, and a child resource or query. The bounded response can be read as bytes or decoded with `ReadLlsdXml()`; HTTP failures and missing grants produce a `GridException`. The session manages `EventQueueGet` and `SetDisplayName` itself.
- The session runs one event queue after initial region entry even when display names are disabled. Set `receiveSimulatorEvents: true` on the constructor overload to receive generic `SimulatorEvent` entries, including messages with no built-in handler. Without that option, unhandled events are acknowledged and ignored. Treat raw event bodies as sensitive. Watch `EventQueueDiagnosticEvent` for readiness or failure; a failed event queue does not shut down UDP chat.

The framework covers the initial region only. Negotiating a capability does not implement its feature: teleport, voice, and region crossings do not have built-in handlers yet.

### Inventory and current outfit

`client.Inventory.GetSkeleton()` returns the personal root ID and folder metadata from login, not cached item contents. `client.Inventory.FetchFolderAsync(folderId)` fetches one level of versioned contents on demand. Select `InventorySource.Library` for the separate read-only library. `client.Appearance.FetchCurrentOutfitAsync()` uses the special Current Outfit Folder (COF) endpoint and returns its links and any embedded targets separately. A link's ID identifies the link, not the item or folder it points to.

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

This is not full viewer inventory parity: asset upload/editing, object contents, transfers, and editing permission, sale, or thumbnail fields are not implemented. Re-fetch from the grid before retrying a timed-out copy or move; the original operation may have succeeded.

On login, the client waits for its own avatar object, fetches the existing COF, and requests server-side baking for the actual fetched version when the region supports it. `OutfitInitializationEvent` reports `BakeAccepted` separately from `SimulatorConfirmed`, which requires a self-appearance packet with the matching version. Chat and movement do not wait for this. An empty outfit is not modified or baked; initializing a brand-new account and legacy baking are not supported.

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

The matching headless APIs are on `client.Appearance`. Folder edits follow physical subfolders, not folder links, and are bounded. `/outfit` distinguishes the link ID on the left from the target item ID on the right. Re-fetch after editing; the AIS links replacement can change link IDs.

An edit checks that the COF has not changed before writing, replaces links via AISv3, and reads back the new version and contents. This is not an atomic compare-and-swap against another viewer. The simulator commands for attachments and gestures and the appearance bake are separate steps. **Queued** does not mean an object is attached or a gesture is active; bake acceptance is not simulator appearance confirmation. The client does not implement gesture playback or choosing attachment points. After a write error or cancellation, fetch the COF or saved folder before retrying: the grid may have applied part or all of the write. Save As can leave a new folder behind if a later step fails.

### Text messaging

- `client.Chat.SendNearbyAsync(text, kind, token)` supports `NearbyChatKind.Normal` (say), `Whisper`, and `Shout` on channel zero. Omitting the kind still sends say.
- `client.Chat.SendDirectAsync(agentId, text, token)` addresses an avatar by UUID. Look for `InstantMessageReceivedEvent` in the client event stream. `client.Avatar.Id` returns the connected account's UUID.
- `client.Chat.StartConferenceAsync(inviteeIds, token)` returns the confirmed conference UUID. The creator can send with `client.Chat.SendConferenceMessageAsync`. The invitee handles `ConferenceInvitationEvent`, calls `client.Chat.AcceptConferenceAsync`, and can then send too. The invitation can contain the first message; subsequent messages arrive as `ConferenceMessageReceivedEvent`.

To verify all three nearby modes, direct IMs, and an ad-hoc text conference using the same two smoke profiles, place the accounts within whisper distance and run:

```powershell
dotnet run --project LibFopSLop.Cli -- --live-smoke-test --verify-messaging
```

The check matches unique text at the recipient, exercises typing and teleport offers/requests without moving either avatar, and requires both logouts to be peer-confirmed. With `badcoder` as the primary profile and `nopbot` as the peer, it also copies the Library torch, offers the disposable copy, verifies recipient ownership via inventory readback, and moves only the two smoke items to Trash. It does not purge Trash, change friendships, or retrieve the offline inbox. See [protocol notes](docs/protocol-notes.md#resident-im-dialog-coverage) for per-workflow limits.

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
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-inventory-metadata
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-physics
dotnet run --project .\LibFopSLop.LiveTests -- --feature object-click-action
dotnet run --project .\LibFopSLop.LiveTests -- --feature task-inventory-copy
dotnet run --project .\LibFopSLop.LiveTests -- --feature personal-script-upload
dotnet run --project .\LibFopSLop.LiveTests -- --feature inventory-scripts
dotnet run --project .\LibFopSLop.LiveTests -- --feature personal-task-script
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

`--feature object-linking` creates a second primitive, verifies its ownership, links the pair, moves the root and checks the child's resulting world position from both clients, extracts the child, and removes both test objects with both clients observing removal. Append `--location "REGION/X/Y/Z"` to use another public sandbox without changing saved settings, or `--start-profile second` to use the second saved start for both bots. Put these options before a trailing `--mute UUID`. The default start remains unchanged.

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

`--feature object-inventory-metadata` compiles a free disposable script, renames it, then updates its description including LF. Typed metadata events and fresh task inventory must match. The second bot touches before and after each edit; exact script replies must retain the same incrementing counter and report the new script name. Source downloads before/after must match the same asset UUID and exact source, and the script must remain running in Mono. This passed in the Weapons sandbox with both bots confirming test-root/script removal and peer-confirmed logouts. Task inventory concealed the script asset UUID, so the live check uses the actual asset-transfer reply rather than mistaking zero metadata for asset replacement.

`--feature object-physics` edits a disposable static cube's friction, density, restitution, gravity multiplier and convex-hull shape individually. The second bot confirms each capability snapshot, typed publication and unchanged physics/temporary/phantom flags. It changes/restores the legacy material, observes the simulator's physics-value reset, then explicitly restores all original physics settings before both bots confirm removal and peer logouts. This passed in the Weapons sandbox. An earlier root `None` attempt was rejected by the simulator and cleaned up; the API now rejects that request before submission. Dynamic collision/mass/motion, child and mesh physics are not live-verified.

`--feature object-click-action` configures Sit, Open, Disabled and Ignore on a disposable cube, then restores the original Touch action. The second bot confirms each fresh action and unchanged geometry/material; both confirm removal and peer logouts. This passed in the Weapons sandbox. It does not execute those actions or test purchasing, payment, media or child edits.

`--feature task-inventory-copy` compiles a free counter script, copies it to the first bot's Scripts folder and verifies the copied source's exact bytes and actual transfer asset ID. The second bot touches before/after; exact replies must increment from 1 to 2 without resetting the retained running Mono script. Both copies' source assets must remain identical. Only newly created test personal items are removed, then both bots confirm world-root removal and peer logouts. This passed in the Weapons sandbox. Personal and task metadata concealed script UUIDs, so content verification uses authorized transfers rather than treating zero as a failed copy.

`--feature personal-script-upload` uses that disposable personal copy, uploads valid source and confirms compilation/exact stored bytes, submits invalid source and verifies the compiler failure plus actual stored state, then restores valid source. The live server stored the invalid source despite rejecting compilation. An additional observer touch must advance the original task script's counter to 3 without changing its source. Personal/world test items are removed and both logouts confirmed. This passed in the Weapons sandbox with only free uploads; it does not test personal-script execution or paid asset creation.

`--feature inventory-scripts` independently creates a new personal script for each bot, verifies its creation event and authorized default-source download, compiles replacement source using the free capability, and confirms exact source/asset plus unchanged item metadata/full next-owner permissions. Only the created personal scripts are trashed/deleted and folder absence is checked. Both peer logouts succeeded in the Weapons sandbox. The shared notecard creation/save/edit/download live mode was rerun successfully after creation-code reuse. No script execution, paid upload or arbitrary inventory deletion is tested.

`--feature personal-task-script` creates one disposable personal counter script and compiles it once using the free capability. It verifies stopped insertion and task-only removal, then running insertion of the retained same personal source. The observer's touches must produce exact counter replies 1/2 across a stop/restart, demonstrating real execution and preserved state. Both task insertions require typed events, actual source equality and unchanged personal inventory. The live server assigns new task creation/last-owner metadata; permission/name/type/source preservation remains required. All created task/personal items and the world root are removed and both logouts peer-confirmed. This passed in the Weapons sandbox; no paid uploads, no-copy transfers, templates or other users' inventory were used.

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
