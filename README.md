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

Feature clients are stable properties on `SecondLifeClient`. Use `Chat` for nearby chat, direct IM and conferences; `Movement` for controls and locomotion modes; `Inventory` for personal and Library folders, items, and offers; and `Appearance` for wearing items and managing outfits. `Groups`, `Friends`, `Teleport`, `Names`, `Avatar`, and `Capabilities` cover their respective features. The old flat feature methods have been removed; for example, migrate `SendInstantMessageAsync` to `client.Chat.SendDirectAsync` and `FetchInventoryFolderAsync` to `client.Inventory.FetchFolderAsync`.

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

Internally, each connection has one actor responsible for circuit ordering and teardown. Movement, display names, and group administration have connection-scoped state owners; the public feature objects do not retain state from a disconnected session.

Only the official production grid and legacy Second Life agent/password credentials are supported. MFA, terms/critical-message confirmation, and login continuations that require a different endpoint or method are not implemented. A challenge is not a successful login. See [protocol notes](docs/protocol-notes.md) for the stage definitions and limitations.

### Avatar movement

- `/move 800 forward` walks forward for 800 ms. Combine inputs, e.g. `/move 500 forward turn-left`. Use `back`, `left` and `right` (strafe), `turn-left` and `turn-right`, `look-up` and `look-down`, or `up` and `down` (jump/crouch on land, ascend/descend in flight). `/movement` lists the controls.
- `/run on|off` toggles running; `/fly on|off` starts flight or lets the simulator land the avatar. `/stop` releases movement input, `/sit` sits on the ground, and `/stand` stands up.
- `/hold forward` holds forward input until another movement command replaces it or `/stop` clears it. `/jump` (or `client.Movement.JumpAsync()`) replaces held input with a short upward press, without changing flight mode.
- The library equivalents are on `client.Movement`: `SetInputAsync`, `PulseAsync`, `SetRunningAsync`, `SetFlyingAsync`, `StopAsync`, `SitOnGroundAsync`, and `StandAsync`. These calls apply local input; they do not guarantee that the simulator allowed it. `AvatarPositionEvent` reports region-local self positions supplied by the simulator, not predicted positions.
- The client initializes hover height to the official viewer's neutral default (`0`) when the region grants `AgentPreferences`. This does not change the official viewer's local settings. `AvatarHoverInitializationEvent` reports the HTTP outcome independently of region entry. The opt-in `--live-smoke-test --verify-avatar` check waits for hover acceptance and a self-avatar position before logging out; it does not send movement input.
- `--live-smoke-test --verify-movement` also takes a short forward step with the first smoke profile and waits for simulator-reported horizontal displacement. Use an unobstructed starting location; the check can leave the avatar at a different position.
- `--live-smoke-test --verify-jump` uses the first smoke profile and checks for the simulator's airborne and landing transitions plus a drop in avatar height after the jump. Use a clear starting location on solid ground.

Object seating, click-to-walk, pathfinding, region crossings, and teleport are not implemented. This client does not load inventory, bake outfits, or render the avatar.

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
```

No arguments defaults to one bot. The runner uses the first one or two profiles from the same private `%LOCALAPPDATA%\LibFopSLop\smoke-test.json` documented below. Two-bot mode requires distinct accounts and a configured location for both. Credentials are handled by a source-linked `LibFopSLop.Cli\SmokeCredentials.cs`, including the existing current-user DPAPI migration; neither library reads the file, and no credential handling is duplicated.

`RunExperimentAsync` in `LibFopSLop.LiveTests\Program.cs` is the temporary customization point. Both requested bots have completed circuit readiness before it is called. The committed baseline does nothing beyond connecting, observing sanitized connection milestones, and requiring peer-confirmed logout for every bot. It sends no chat, movement input, or membership/inventory edits; normal client startup still initializes the existing outfit and neutral hover preference as described above. Subscribe before connection in `RunAsync` if an experiment needs initial events.

The runner has a 65-second deadline per requested bot and handles Ctrl+C with bounded session logout. A failed startup or experiment still closes every client. Exit code `0` means the experiment and all peer-confirmed logouts succeeded; `1` means a runtime failure, cancellation, or unconfirmed logout; `2` means invalid arguments, profiles, or platform. Keep temporary experiment code and any sensitive output out of commits unless a permanent check is explicitly requested. Existing live-grid safety restrictions apply.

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
