# LibFopSLop

LibFopSLop is a headless Second Life client library for .NET. It speaks the simulator's UDP protocol and the grid's HTTP services directly, so an application can log in, enter a region, observe the scene, move an avatar, chat, manage inventory and objects, and use grid capabilities without running the official viewer or a renderer.

The library targets `net11.0` and is split into two projects:

- **LibFopSLop.Protocol** - LLUDP messages, LLSD, login, capabilities, HTTP services, and file transfer.
- **LibFopSLop.Client** - the session model and the feature clients described in this document.

The library itself does not render, decode assets for display, or handle voice. A companion desktop
3D viewer, **FopSLop Viewer**, lives in `LibFopSLop.Avalonia` and `LibFopSLop.Viewer`; see
[docs/viewer.md](docs/viewer.md). Agent and developer documentation lives in `docs/`, starting at
[docs/agent-source-map.md](docs/agent-source-map.md).

## Attribution

LibFopSLop is based on the official Second Life Viewer source code
(<https://github.com/secondlife/viewer>, Copyright (C) 2010 Linden Research, Inc., LGPL-2.1).
See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for the full attribution, license terms and
trademark notice.

## Requirements

- The .NET 11 SDK or runtime.
- A Second Life account.
- Network access to the login endpoint, the capability seed, and the region simulators.

## Referencing the library

Add a project reference to `LibFopSLop.Client`; it brings `LibFopSLop.Protocol` with it:

```xml
<ItemGroup>
  <ProjectReference Include="..\LibFopSLop.Client\LibFopSLop.Client.csproj" />
</ItemGroup>
```

## Quick start

```csharp
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

var password = Environment.GetEnvironmentVariable("SL_PASSWORD")
    ?? throw new InvalidOperationException("Set SL_PASSWORD.");
using var lifetime = new CancellationTokenSource();
var token = lifetime.Token;

await using var client = new SecondLifeClient(receiveNearbyChat: true, enableDisplayNames: true);
await client.ConnectAsync("First Last", LoginCredential.FromPassword(password), "last", token);

Console.WriteLine($"Entered {client.Regions.Current?.Name}.");
await client.Chat.SendNearbyAsync("Hello from a headless client.", token);

var outcome = await client.DisconnectAsync(token);
Console.WriteLine($"Logout: {outcome}");
```

`ConnectAsync` completes only after the simulator confirms region entry, including the circuit handshake and an initial movement confirmation. Do not send feature requests before it returns.

The `start` argument accepts `"last"`, `"home"`, or a location such as `"Sandbox Island/128/128/25"` (the Z coordinate is optional). A one-part username implies `Resident` as the last name, and percent-encoded region names are accepted.

## Connections and credentials

There are two `ConnectAsync` overloads:

```csharp
Task ConnectAsync(string username, string password, string start = "last", CancellationToken cancellationToken = default);
Task ConnectAsync(string username, LoginCredential credential, string start = "last", CancellationToken cancellationToken = default);
```

The first hashes the password into the legacy login digest. The second lets you reuse a credential:

```csharp
var credential = LoginCredential.FromPassword(password);
await client.ConnectAsync("First Last", credential, "home", token);
```

`LoginCredential` also offers `FromUtf8Password`, `FromDigest`, and `ExportDigest`. The digest is password-equivalent; treat it as a secret and do not log it.

A `SecondLifeClient` handles one session at a time. After a session has closed, the same client can connect again. Connecting while a session is active or still closing throws `InvalidOperationException`.

### Client options

The full constructor is:

```csharp
new SecondLifeClient(
    bool receiveNearbyChat,
    bool enableDisplayNames,
    bool receiveSimulatorEvents = false,
    IEnumerable<string>? additionalCapabilities = null,
    IAgentPreferencesStore? agentPreferencesStore = null,
    AssetCacheOptions? assetCacheOptions = null);
```

`new SecondLifeClient()` enables nearby chat and leaves display names and simulator event-queue messages off. `additionalCapabilities` adds names to the capability seed request. `agentPreferencesStore` persists the hover offset and default object permission masks per account; without a store, those values remain in memory for the session.

### Logging out

`DisconnectAsync` starts an orderly logout and returns a `LogoutOutcome`:

- `PeerConfirmed` - the simulator confirmed the logout.
- `TimedOut` - the bounded wait expired before confirmation.
- `TransportClosed` - the connection closed without confirmation.
- `NotConnected` - there was no active session.

Cancelling the token stops waiting for the outcome, not the bounded cleanup. Disposing the client with `await using` also requests a disconnect and waits for the session to finish. A process kill can leave the avatar visible in the region until the simulator notices the circuit is gone.

### Failures

Login and HTTP problems surface as `GridException`, which exposes `Code`, `HttpStatus`, and `RequestError`. Typical codes include `InvalidCredentials`, `LoginRejected`, `MfaRequired`, `TermsRequired`, `InvalidStart`, `TransportFailure`, and `CapabilityNotGranted`.

Simulator startup problems surface as `ConnectionException`, with the failing `Stage` and a short `Code`. A caller cancellation, or a timeout you created with a linked token, surfaces as `OperationCanceledException`.

```csharp
try
{
    await client.ConnectAsync("First Last", credential, "last", token);
}
catch (GridException error)
{
    Console.WriteLine($"Login failed: {error.Code}");
}
catch (ConnectionException error)
{
    Console.WriteLine($"Connection failed at {error.Stage}: {error.Code}");
}
```

## Events

Events are observations, not commands. They are not replayed, so start consuming before `ConnectAsync` if you need the initial region and scene.

### The all-events stream

`ReadEventsAsync()` is a single-consumer stream of every event:

```csharp
using var lifetime = new CancellationTokenSource();
var token = lifetime.Token;
await using var client = new SecondLifeClient();

var pump = Task.Run(async () =>
{
    try
    {
        await foreach (var evt in client.ReadEventsAsync(token))
        {
            switch (evt)
            {
                case RegionEnteredEvent entered:
                    Console.WriteLine($"Entered {entered.Name}.");
                    break;
                case NearbyChatEvent chat:
                    Console.WriteLine($"[{chat.SenderName}] {chat.Text}");
                    break;
                case InstantMessageReceivedEvent im:
                    Console.WriteLine($"[IM {im.SenderName}] {im.Text}");
                    break;
            }
        }
    }
    catch (OperationCanceledException) when (token.IsCancellationRequested)
    {
    }
});

try
{
    await client.ConnectAsync("First Last", LoginCredential.FromPassword(password), "last", token);
    await Task.Delay(TimeSpan.FromMinutes(1), token);
    await client.DisconnectAsync(CancellationToken.None);
}
finally
{
    lifetime.Cancel();
    await pump;
}
```

The stream has a bounded buffer (512 events). If its consumer falls behind, the oldest buffered events are dropped. Consume it promptly or use typed subscriptions instead.

### Typed subscriptions

`Subscribe<T>()` creates an independent subscription for events assignable to `T`. Create it before connecting to observe initial state:

```csharp
await using var client = new SecondLifeClient();
using var chat = client.Subscribe<NearbyChatEvent>();
using var scene = client.Subscribe<WorldObjectChangedEvent>();

await client.ConnectAsync("First Last", LoginCredential.FromPassword(password), "last", token);

await foreach (var message in chat.ReadAllAsync(token))
{
    Console.WriteLine($"[{message.SenderName}] {message.Text}");
}
```

Each subscription has its own bounded queue (512 entries by default) and a single reader. If a subscription falls behind, it ends with an `InvalidOperationException` rather than silently losing events; subscribe again and rebuild any derived state. Dispose the subscription to stop receiving events. Subscribe only to what you consume.

`ConnectionEvent` reports connection stages, `ConnectionFailureEvent` reports startup failures, and `LogoutEvent` carries the final `LogoutOutcome`.

Some simulator commands are fire-and-forget. When a reply never arrives, the client may publish an "unconfirmed" event (for example `ChatDeliveryUnconfirmedEvent`, `MoneyBalanceQueryUnconfirmedEvent`, `LocalTeleportUnconfirmedEvent`, or `AssetUploadUnconfirmedEvent`) instead of throwing. A `ChatAcknowledgedEvent` means the simulator acknowledged a UDP send; it does not prove another viewer displayed the message.

## Feature clients

Feature clients are stable properties on `SecondLifeClient`. They operate on the active session and throw `InvalidOperationException` when there is none.

| Client | What it covers |
| --- | --- |
| `Chat` | Nearby chat and chat kinds, direct IMs, conferences, typing indicators, offline messages, persistent chat, mute lists. |
| `Groups` | Group profiles, roles and powers, membership, invitations, notices, group chat, bans, contributions, account summaries. |
| `Friends` | Friendship offers, rights, online status, location tracking, termination. |
| `CallingCards` | Offer, accept, and decline calling cards. |
| `Names` | Display names, legacy names, cached and resolved names, resident and group search. |
| `Avatar` | Avatar profiles, legacy profiles, picks, classifieds, profile images, notes, directory visibility. |
| `Movement` | Movement controls, jump/run/fly/sit/stand, local teleport, draw distance, throttles. |
| `Teleport` | Teleports by region handle, landmark, lure, or offer. |
| `Agent` | Hover height, field of view, viewport, home location, do-not-disturb, maturity, default permissions, abuse reports. |
| `Animations` | Own and observed animation state, play/stop. |
| `Camera` | Observed camera follow state and constraints. |
| `Objects` | Observed scene, object creation, transforms, surfaces and materials, links, permissions, task inventory, take/copy/rez/derez. |
| `Inventory` | Login skeleton, AIS folder and item reads, folders, notecards, scripts, copy/move/trash, metadata, thumbnails, favorites, item watching. |
| `Appearance` | Current outfit, add/wear/replace/remove, attachments, clothing layers, gestures, saved outfits. |
| `Scripts` | Script dialogs, permission requests, control grabs, LSL syntax and keyword data. |
| `Sounds` | Trigger sound assets and receive sound events. |
| `Uploads` | Texture, sound, animation, and snapshot uploads. |
| `Xfers` | Legacy file transfer download and serving. |
| `Parcels` | Parcel lookup by position or ID, selected parcel, dwell, access lists, land stats, object owners, media, parcel edits and land operations. |
| `Regions` | Current region, neighbors, region handles, estate tools, telehubs, terrain, restart schedules. |
| `Environment` | EEP region and parcel environment settings, with legacy fallback. |
| `Diagnostics` | Sim stats, region info, world time, abuse categories, product info, release notes. |
| `Map` | Map regions and items, coarse locations. |
| `Money` | Balance, direct payments, object payments, upload charges. |
| `Marketplace` | Direct Delivery merchant status and listing management. |
| `Experiences` | Experience lookup, preferences, contributors and administrators, region experiences. |
| `Directory` | People, places, groups, events, and classifieds search. |
| `Features` | Simulator features and pathfinding/navmesh data. |
| `Rlv` | RestrainedLove (RLV): commands from owned objects, restrictions, queries, force commands, and refusal of restricted actions in the other clients. Off until `Rlv.Enabled` is set; see `docs/rlv.md`. |
| `Capabilities` | Inspect granted capability names and send custom capability requests. |

## Chat and conversations

```csharp
using var nearby = client.Subscribe<NearbyChatEvent>();
using var direct = client.Subscribe<InstantMessageReceivedEvent>();
using var groupChat = client.Subscribe<GroupChatMessageEvent>();

await client.Chat.SendNearbyAsync("Hello, region.", token);
await client.Chat.SendNearbyAsync("This is a whisper.", NearbyChatKind.Whisper, token);
await client.Chat.SendDirectAsync(agentId, "Hello in private.", token);

var conferenceId = await client.Chat.StartConferenceAsync(new[] { agentId, otherAgentId }, token);
await client.Chat.SendConferenceMessageAsync(conferenceId, "Hello, everyone.", token);

await client.Groups.StartChatAsync(groupId, token);
await client.Groups.SendChatAsync(groupId, "Hello, group.", token);
```

When this client receives a conference invitation, `ConferenceInvitationEvent` carries the conference ID; accept it with `Chat.AcceptConferenceAsync`, or configure the client to accept automatically. `ChatSessionStartedEvent` reports a session that has started successfully. `Chat` also exposes mute-list management, persistent-chat history, and offline-message retrieval.

## Movement and local teleport

```csharp
await client.Movement.SetInputAsync(MovementControls.Forward | MovementControls.TurnLeft, token);
await Task.Delay(TimeSpan.FromSeconds(1), token);
await client.Movement.StopAsync(token);

await client.Movement.SetRunningAsync(true, token);
await client.Movement.SetFlyingAsync(true, token);
await client.Movement.JumpAsync(token);

var local = await client.Movement.TeleportWithinRegionAsync(new Vector3(128, 128, 25), cancellationToken: token);
```

`SetInputAsync` sets the complete movement state, not a one-shot command. Send `MovementControls.None` or call `StopAsync` when you are done; a cancelled call does not stop the avatar by itself. `Movement` also provides `SetDrawDistanceAsync`, `SetThrottleAsync`, sit/stand helpers, and flight state.

A local teleport keeps the avatar in the current region. Use `Teleport` for cross-region movement.

## Teleporting between regions

```csharp
var handle = RegionsClient.HandleFromGlobal(globalX, globalY);
var entered = await client.Teleport.ToRegionAsync(handle, new Vector3(128, 128, 25), Vector3.UnitX, token);
Console.WriteLine($"Arrived in {entered.Name}.");
```

`RegionsClient.HandleFromGlobal` converts grid-wide coordinates to a region handle. `Teleport` also handles landmarks, lures, offers, and lured requests. Teleports can fail or be cancelled because of region access rules, maturity settings, bans, or simulator timeouts.

## Inventory

```csharp
var skeleton = client.Inventory.GetSkeleton()
    ?? throw new InvalidOperationException("The inventory skeleton is unavailable.");
var contents = await client.Inventory.FetchFolderAsync(skeleton.RootId, cancellationToken: token);

foreach (var folder in contents.Folders)
{
    Console.WriteLine($"Folder: {folder.Name}");
}

foreach (var item in contents.Items)
{
    Console.WriteLine($"Item: {item.Name} (asset type {item.AssetType})");
}

foreach (var link in contents.Links)
{
    Console.WriteLine($"Link: {link.Name} -> {link.TargetId}");
}

var folder = await client.Inventory.CreateFolderAsync(skeleton.RootId, "Bots", token);
var notecard = await client.Inventory.CreateNotecardAsync(folder.Id, "Readme", cancellationToken: token);
await client.Inventory.SaveNotecardAsync(notecard.Id, "Hello from LibFopSLop.", token);

await client.Inventory.MoveItemAsync(itemId, folder.Id, token);
await client.Inventory.CopyItemAsync(itemId, folder.Id, cancellationToken: token);
await client.Inventory.TrashItemAsync(itemId, token);
```

`FetchFolderAsync` reads one folder at a time. The `depth` overload fetches several levels in one request, and `FetchSubsetAsync` reads selected children. `WatchItemsAsync` polls a set of folders and yields `InventoryItemChangedEvent` values.

Library inventory uses the same calls with `InventorySource.Library`:

```csharp
var library = client.Inventory.GetSkeleton(InventorySource.Library);
if (library is not null)
{
    var libraryRoot = await client.Inventory.FetchFolderAsync(library.RootId, InventorySource.Library, cancellationToken: token);
}
```

The client uses AIS v3 where the grid grants it and falls back to the legacy inventory endpoints when necessary.

`client.Inventory.GetTextureAsync(assetId, token)` reads raw texture bytes by asset UUID through the
ViewerAsset capability. Some Second Life regions do not grant ViewerAsset; in that case the method
falls back to the public Second Life asset CDN by UUID. The bytes remain an undecoded JPEG 2000
texture; decoding and display belong to the application.

`client.Inventory.GetSoundAsync(assetId, token)` follows the same pattern for sound assets: ViewerAsset
first, then the public sound CDN. This makes a gesture's shared sound asset previewable even when the
asset is not in the agent's inventory and the region does not grant ViewerAsset.

### Persistent asset cache

Asset downloads use a shared disk cache by default, including the desktop frontend. On Windows it lives in `%LOCALAPPDATA%\LibFopSLop\assets\v1`. The default budget is 2 GiB; the oldest entries not used lately are evicted as new assets arrive. The cache stores original compressed bytes, not decoded images, and covers UUID-based ViewerAsset reads (textures, meshes, GLTF, materials, animations, sounds and other asset types), texture/sound/animation CDN fallbacks, and server-baked avatar textures. Owned-inventory fallback downloads also populate it. Inventory listings, capability responses, map tiles and other mutable URL-based resources are not cached here.

```csharp
await using var client = new SecondLifeClient(
    receiveNearbyChat: true,
    enableDisplayNames: true,
    assetCacheOptions: new AssetCacheOptions
    {
        MaximumBytes = 4L * 1024 * 1024 * 1024,
    });

await client.ClearAssetCacheAsync(token);
```

Set `DirectoryPath` to relocate the cache, or `Enabled = false` to disable it. `client.AssetCache` reports the effective configuration. Entries are keyed by asset type and UUID and appended to a few large files (`PackStore`) with a checksum that every read verifies. Empty or failed downloads are never cached; downloads larger than `MaximumAssetBytes` (64 MiB by default) bypass storage. A corrupt entry is removed and fetched again. Disk failures publish `AssetCacheDiagnosticEvent` and leave network downloads available. Clearing removes disk entries only; in-flight downloads can repopulate them and the frontend's decoded in-memory caches remain intact. Cached content is local plaintext asset data shared by accounts using the same directory; no credentials or capability URLs are stored.

## Objects

```csharp
var cube = await client.Objects.CreateAsync(
    new ObjectCreation(new Vector3(128, 128, 25))
    {
        Scale = new Vector3(1, 1, 1),
    },
    token);

var state = await client.Objects.GetStateAsync(cube.Id, token);
await client.Objects.SetSurfaceTextureAsync(cube.Id, 0, textureId, token);

var copy = await client.Objects.TakeCopyAsync(cube.Id, skeleton.RootId, token);
await client.Objects.DeRezAsync(new[] { cube.Id }, ObjectDeRezDestination.Trash, cancellationToken: token);
```

`GetObserved()` returns the current snapshot of the scene, and `WorldObjectChangedEvent` reports changes. `ObjectCreation` controls the shape, placement, rotation, material, group, and raycast options of a new primitive.

Objects also support links and unlinks, permissions and ownership, sale settings, shape and physics parameters, materials, task inventory, notecard and script editing, drag, duplicate, and take/rez. `ObjectDeRezDestination.Trash` discards the object; use `SaveIntoAgentInventory` when you need a copy back. Taking, moving, and deleting objects are subject to the permission and ownership rules the simulator enforces.

## Appearance and outfits

```csharp
var outfit = await client.Appearance.FetchCurrentOutfitAsync(token);
await client.Appearance.AddItemAsync(itemId, cancellationToken: token);
await client.Appearance.RemoveItemAsync(linkId, token);
await client.Appearance.AttachItemAsync(attachmentItemId, AttachmentPoint.Chest, cancellationToken: token);

var saved = await client.Appearance.SaveCurrentOutfitAsync(token);
```

The current outfit is a folder of links. Adding an item creates a link; removing or replacing uses that link ID. `OutfitChangeResult` reports the resulting contents, whether links changed, and any bake stage that is still progressing. `Appearance` also manages clothing layers, gesture activation, saved outfits, and outfit folders.

## Groups, friends, and profiles

```csharp
var group = await client.Groups.GetProfileAsync(groupId, token);
await client.Groups.JoinAsync(groupId, token);
await client.Groups.SendNoticeAsync(groupId, "Subject", "Notice text", token);

await client.Friends.OfferAsync(agentId, "Would you like to be friends?", token);
await client.Friends.TrackAsync(agentId, token);

var profile = await client.Avatar.GetProfileAsync(agentId, token);
await client.Avatar.SetAboutAsync("I am a headless client.", token);
```

Joining a group with a membership fee spends L$. Group membership changes, bans, ejections, and role edits affect other residents and should be used with the appropriate permissions. `Friends` covers offers, rights, presence events, and tracking; `Names` resolves display and legacy names; `Directory` searches people, places, groups, events, and classifieds.

## Parcels and regions

```csharp
var parcel = await client.Parcels.GetParcelAtAsync(new Vector3(128, 128, 25), token);
var dwell = await client.Parcels.GetDwellAsync(parcel.LocalId, token);
Console.WriteLine($"{parcel.Name}: {parcel.Area} m^2, dwell {dwell.Dwell}.");

var region = client.Regions.Current;
foreach (var neighbor in client.Regions.Neighbors)
{
    Console.WriteLine($"Neighbor handle: {neighbor}");
}
```

`Parcels.Current` and `Parcels.Selected` hold observed parcel state. The client can request parcel properties, access lists, dwell, land stats, object owners, media state, and the overlay. Parcel edits, land operations, terrain changes, estate commands, and object returns require ownership or estate permissions and alter shared state.

`Regions` exposes the active region, neighbors, handles, telehubs, restart schedules, and estate tools.

## Uploads

```csharp
var uploaded = await client.Uploads.UploadTextureAsync(jpeg2000Bytes, "Generated texture", cancellationToken: token);
Console.WriteLine($"Uploaded item {uploaded.ItemId}; charged L${uploaded.UploadPrice}.");
```

`Uploads` accepts JPEG2000 for textures and snapshots and the simulator's expected formats for sounds and animations. An upload can cost L$; the returned `UploadedAsset` reports the inventory item, asset ID, kind, and price. Rejections throw `AssetUploadException` with `Code` and optional `Detail`.

## Marketplace

```csharp
using LibFopSLop.Protocol.Http;

var status = await client.Marketplace.GetMerchantStatusAsync(token);
if (status.State == MarketplaceMerchantState.Merchant)
{
    var listings = await client.Marketplace.GetListingsAsync(token);
}
```

`Marketplace` uses the Direct Delivery listing API. It can read, create, update, associate inventory with, and delete listings. Listing changes are visible on the live marketplace; test with an appropriate merchant account.

## Capabilities and lower-level HTTP

`Capabilities.GetGranted()` lists the usable capability names for the current region without exposing their URLs:

```csharp
foreach (var name in client.Capabilities.GetGranted())
{
    Console.WriteLine(name);
}
```

`Capabilities.SendAsync(name, method, token, body, contentType, resource)` sends a request to any granted capability except `EventQueueGet` and `SetDisplayName`, which the session manages. The returned `CapabilityResponse` exposes `Status`, `MediaType`, the raw `Body`, `ReadLlsdXml()`, and `ReadText()`.

Most applications should use the feature clients. This escape hatch is useful for grid services that do not yet have a typed wrapper.

## Money and sounds

```csharp
var balance = await client.Money.GetBalanceAsync(token);
Console.WriteLine($"Balance: L${balance.Amount}.");
```

`Money.GiveAsync` and `Money.PayObjectAsync` spend L$ and cannot be undone. The balance reply is also published as `MoneyBalanceUpdatedEvent`.

```csharp
await client.Sounds.TriggerAsync(soundId, gain: 0.5f, cancellationToken: token);
```

`Sounds` reports triggered, attached, preloaded, and gain-changed sound events. Triggering a sound can be heard by nearby residents.

## Other feature clients

- `Environment` reads and updates EEP region and parcel settings and falls back to legacy environment data.
- `Diagnostics` retrieves sim stats, region info, world time, abuse categories, product info, and server release notes.
- `Map` queries map regions, map items, and coarse avatar locations.
- `Directory` searches people, places, groups, events, and classifieds.
- `Experiences` reads experience metadata and region experiences and manages agent preferences.
- `Features` exposes simulator features and pathfinding/navmesh queries.
- `Scripts` handles script dialogs and permission prompts that the viewer normally displays.
- `Xfers` downloads legacy file-transfer assets and can serve files to the simulator.
- `CallingCards` offers, accepts, and declines calling cards.
- `Camera` and `Animations` expose observed camera and animation state.
- `Agent` manages hover height, field of view, viewport, home location, do-not-disturb, maturity, default permissions, and abuse reports.

## Errors, timeouts, and cancellation

Every network-facing call accepts a `CancellationToken`. Use a linked token when you need a timeout:

```csharp
using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
timeout.CancelAfter(TimeSpan.FromSeconds(30));
await client.Inventory.FetchFolderAsync(skeleton.RootId, cancellationToken: timeout.Token);
```

The library distinguishes failure domains with different exception types:

- `GridException` - login and grid HTTP failures, with a `GridErrorCode`.
- `ConnectionException` - simulator startup failures, with `Stage` and `Code`.
- `AssetUploadException` - upload rejection, with `Code` and `Detail`.
- Feature exceptions such as `ParcelException`, `MoneyException`, `ObjectException`, `GroupException`, `ConferenceException`, `LocalTeleportException`, `AvatarSeatingException`, `ScriptPermissionException`, `MapException`, `RegionDiagnosticsException`, and `AnimationException`.

Calls made without an active session throw `InvalidOperationException`. Some long-running simulator commands do not have a definitive reply and report an "unconfirmed" event instead of failing.

## Scope and safety

LibFopSLop is not a complete viewer. It does not render, decode assets for display, handle voice, or reproduce every viewer-side behavior. It does implement the session, protocol, and feature operations needed by headless clients and automation.

This is a real Second Life client: chat and instant messages reach other residents, group and friendship changes are visible to others, and money, uploads, marketplace listings, parcel edits, land operations, estate commands, and object deletion can spend L$ or permanently alter shared state. Use a test account and a region where you have permission. Do not use the library to harass residents, evade moderation, or automate actions that violate the grid's terms of service.
