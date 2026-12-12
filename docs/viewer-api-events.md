# LibFopSLop.Client — Event and Interaction API Reference

This document is the complete public reference for the events a GUI consumes from `LibFopSLop.Client`, plus the interactive prompt/offer types and the exact calls that answer them. It was generated from the source at commit `4d55829` (working tree).

> Scope: all public types deriving from `ClientEvent` (248 concrete types plus the abstract base), plus the interaction payloads (`ScriptDialogRequest`, `ScriptPermissionRequest`, `ScriptPermissionAnswerOptions`, `MessageOffer`-style events) and the enums they expose.

---

## 1. Namespaces and event plumbing

| Types | Namespace / assembly |
|---|---|
| `ClientEvent`, every `*Event` record, `EventSubscription<T>`, `ScriptDialogRequest`, `ScriptPermissionRequest`, `ScriptPermissionAnswerOptions`, `SceneEntity`, `ResidentProfile`, `WorldObjectSnapshot`, `InventoryItem*`, `MoneyBalance`, `Buddy`, `ScriptPermissions`, and most payloads defined in the Client project | `LibFopSLop.Client` (assembly `LibFopSLop.Client`) |
| `InstantDialog`, `SimParcelProperties`, `SimParcelDwell`, `SimChat`, `CoarseLocations`, `SimEstateOwnerMessage`, `SimCollision`, `SimSoundTrigger`, `SimAttachedSound`, `SimAttachedSoundGainChange`, `SimPreloadSound`, `SimStats`, `SimWorldTime`, `SimRegionInfo`, `SimExtraParamType`, `ParcelInfo`, `SimPlaceRow`, `SimLandStatReport`, `GroupNoticeSummary`, `SimAvatarAttachment`, `SimSelfAppearance` | `LibFopSLop.Protocol.Wire` |
| `EnvironmentSettings`, `GridHttp.LegacyEnvironmentSettings`, `ObjectMedia`, `ObjectMediaEntry`, `OfflineMessage`, `TaskScriptUploadResult`, `AvatarDisplayName`, `AvatarDisplayNameUpdate`, `SimulatorFeatures`, `SimulatorQueueMessage`, `GridErrorCode`, `ObjectMediaNavigateOutcome` | `LibFopSLop.Protocol.Http` |
| `LlsdXml` and `LlsdXml.Value` | `LibFopSLop.Protocol` |
| `Vector3`, `Vector4`, `Quaternion`, `Vector2` | `System.Numerics` |
| `IPEndPoint` (`System.Net`), `SocketError` (`System.Net.Sockets`), `HttpRequestError` (`System.Net.Http`) | BCL |

All concrete event types are declared `public sealed record <Name>(<parameters>) : ClientEvent` unless noted. `SceneEntityChangedEvent` is the only abstract event base; `AvatarChangedEvent` and `WorldObjectChangedEvent` derive from it with identical parameters. Parameter names and types below are exact; `{ get; init; }` members are listed as **init** and expression-bodied public properties as **computed**.

### Consuming events

Two mechanisms exist on `SecondLifeClient`:

```csharp
// One shared, single-consumer stream. Buffer capacity 512; DropOldest when the consumer falls behind.
await foreach (ClientEvent evt in client.ReadEventsAsync(cancellationToken))
{
    switch (evt) { ... }
}

// Independent typed subscriptions (preferred for a GUI). Only future events are delivered.
using EventSubscription<NearbyChatEvent> chat = client.Subscribe<NearbyChatEvent>(capacity: 512);
await foreach (NearbyChatEvent evt in chat.ReadAllAsync(cancellationToken)) { ... }
```

`Subscribe<T>` delivers any event assignable to `T`. If a subscription consumer falls behind its bounded capacity, that subscription is completed with `InvalidOperationException("The event subscription fell behind…")`; events are not silently dropped for typed subscriptions (the shared `ReadEventsAsync` stream does drop oldest). Dispose subscriptions to unsubscribe.

Constructor flags that gate event families:

- `new SecondLifeClient(bool receiveNearbyChat = true)` — nearby chat events are suppressed when `false`.
- The 5-argument constructor `SecondLifeClient(bool receiveNearbyChat, bool enableDisplayNames, bool receiveSimulatorEvents = false, …)` — raw `SimulatorEvent` messages are published only when `receiveSimulatorEvents` is `true`.
- `AutoAcceptConferenceInvitations` (default `false`) — when `true`, the client accepts conference invitations itself and still raises `ConferenceInvitationEvent`.

Most events are read-only notifications. Events that are actually prompts requiring a GUI answer are marked **ACTION**; events that are only local confirmations of a call the GUI already made are marked **confirmation**.

---

## 2. Actionable interactions at a glance

| Event | What it means | Respond with |
|---|---|---|
| `ScriptDialogRequestEvent` | Script dialog box requires a button or text answer. | `client.Scripts.ReplyDialogAsync(requestId, buttonIndex, ct)`; text box: `client.Scripts.SubmitTextAsync(requestId, text, ct)`; ignore: `client.Scripts.DismissDialogAsync(requestId, ct)`; mute: `client.Scripts.MuteDialogAsync(requestId, ct)`. Use `ScriptDialogRequest.Id` as `requestId`. |
| `ScriptPermissionRequestEvent` | Object script requests permissions (`debit money`, `take controls`, …). | `client.Scripts.AnswerPermissionsAsync(requestId, grantedPermissions, ct)` or `AnswerPermissionsAsync(requestId, grantedPermissions, new ScriptPermissionAnswerOptions(muteObject, blockExperience), ct)`. Use `ScriptPermissionRequest.Id`. Deny with `ScriptPermissions.None`. Mute prompt source: `client.Scripts.MuteRequestAsync(requestId, ct)`. |
| `FriendshipOfferEvent` | Another resident offers friendship. | `client.Friends.RespondToOfferAsync(e.TransactionId, accept, ct)`. This handles both online and offline offers. If answering from persisted state (no pending offer), use `AcceptOfflineOfferAsync(e.SenderId, ownFullName, ct)` / `DeclineOfflineOfferAsync(e.SenderId, ct)` for offline offers. |
| `InventoryOfferEvent` | A resident or object sends an inventory offer. | `client.Inventory.RespondToOfferAsync(e.TransactionId, destinationFolderId, ct)`; pass a non-null ordinary personal folder id to accept, `null` to decline. For resident offers the item is already delivered (`ItemId`); acceptance moves it to the folder, decline trashes that copy. Group notice attachments are deferred and are not published as generic offers; use the transaction on `GroupNoticeEvent`. |
| `GroupInvitationEvent` | Group invitation (online or from offline storage). | `client.Groups.RespondToInvitationAsync(e.PendingId, accept, ct)` (works for both when `PendingId` is set). The dedicated offline call is `RespondToOfflineInvitationAsync(e.GroupId, accept, ct)`. Paid invitations (`Fee > 0`) cannot be accepted. |
| `TeleportMessageEvent` with `Kind == TeleportMessageKind.Offer` | Teleport lure. | Accept: `client.Teleport.ToLureAsync(e.TransactionId, ct)` (or `ToGodlikeLureAsync(e.TransactionId, ct)` when `e.Godlike`); decline: `client.Teleport.DeclineOfferAsync(e.TransactionId, ct)`. `Kind == Request` is a teleport request, not a lure; respond with `client.Teleport.OfferAsync(e.SenderId, text, ct)` if desired. |
| `ConferenceInvitationEvent` | Text conference invitation. | `client.Chat.AcceptConferenceAsync(e.ConferenceId, ct)` / `client.Chat.DeclineConferenceAsync(e.ConferenceId, ct)`. |
| `CallingCardOfferedEvent` | Resident offers a calling card. | Accept: `client.CallingCards.AcceptAsync(e.TransactionId, ct)` (resolves the calling-card folder) or `AcceptAsync(e.TransactionId, folderId, e.SourceRegionHandle, ct)`; decline: `DeclineAsync(e.TransactionId, e.SourceRegionHandle, ct)`. |
| `ObjectPayPriceEvent` | Object asks for payment at a pay button. | `client.Money.PayObjectAsync(e.Price.ObjectId, amount, description, ct)`. |
| `LoadUrlRequestedEvent` | Object/owner asks the viewer to open a URL. | No library call; the GUI decides whether to open `Url` (mute checks are the caller's). |
| `FileDownloadRequestedEvent` | Simulator asks the viewer to download a file. | No library call; the GUI handles `SimFilename` / `ViewerFilename`. |
| `ScriptTeleportRequestedEvent` | Script offers a map destination. | No accept call exists; the GUI may call `client.Teleport.ToRegionAsync(...)` if it chooses to follow. |

**Not prompts despite the name:** `ObjectTouchRequestedEvent`, `ObjectDeRezRequestedEvent`, `ObjectHistoryRequestedEvent`, `ScriptControlReleaseRequestedEvent`, `ScriptPermissionRevocationRequestedEvent`, `RequestedGroupNoticeEvent`, `InventoryOfferResponseEvent`, `InventoryOfferHandledEvent`, and `FriendshipAcceptedEvent` / `FriendshipDeclinedEvent` are confirmations, remote replies, or informational pushes. See their entries.

Interaction payload shapes:

```csharp
public sealed record ScriptDialogRequest(
    Guid Id, Guid ObjectId,
    string OwnerFirstName, string OwnerLastName,
    string ObjectName, string Message,
    int Channel, Guid ImageId,
    IReadOnlyList<string> Buttons,
    IReadOnlyList<Guid> OwnerIds,
    DateTimeOffset ExpiresAt)
{
    public ulong SenderRegionHandle { get; init; }
    public bool IsTextBox { get; }   // Buttons contains the text-box marker; use SubmitTextAsync
}

public sealed record ScriptPermissionRequest(
    Guid Id, Guid ObjectId, Guid ItemId,
    string ObjectName, string OwnerName,
    ScriptPermissions Requested,
    Guid ExperienceId,
    DateTimeOffset ExpiresAt)
{
    public ulong SenderRegionHandle { get; init; }
}

public sealed record ScriptPermissionAnswerOptions(bool MuteObject = false, bool BlockExperience = false);
```

Dialogs persist for 2 minutes, up to 64 pending, with 4096 source keys tracked. Dialogs from the same object/channel **stack** rather than replace each other; permission prompts for the same object/item **supersede** the older prompt. Replies only confirm the reliable send was queued — not that the script observed them. Muted objects/owners are filtered before the event is raised. Use `client.Scripts.PendingDialogs` / `client.Scripts.PendingPermissions` to resynchronize a GUI after subscribing.

---

## 3. Connection, capabilities and session lifecycle

- **`ClientEvent`** — abstract base record of every event; match on derived types (or subscribe to a specific type with `SecondLifeClient.Subscribe<T>`). It has no payload of its own.
- **`ConnectionEvent(ConnectionStage Stage)`** — raised for every connection-stage transition (`Authenticating`, `LoginAccepted`, `SeedGranted`, `CircuitEstablished`, `RegionHandshakeReceived`, `RegionHandshakeAcknowledged`, `MovementRequested`, `MovementConfirmed`, `RegionEntered`, `Disconnecting`, `Closed`). Progress indicator.
- **`ConnectionFailureEvent(ConnectionStage Stage, string Code)`** — terminal failure at `Stage`; `Code` is the machine-readable reason. **init** `int? HttpStatus`, `HttpRequestError? HttpRequestError`, `SocketError? SocketError`, `CircuitObservations? Circuit`.
- **`RegionEnteredEvent(string Name, ulong RegionHandle)`** — raised after the simulator confirms initial region entry and again on each region entry. **init** `ulong Flags` (region flags); **computed** `bool ScriptExecutionDisabled` (bit 13, `SkipScripts`).
- **`LogoutReplyReceivedEvent(Guid AgentId, Guid SessionId, bool CredentialsMatched, IReadOnlyList<Guid> ItemIds)`** — the simulator's `LogoutReply`; `CredentialsMatched` is false when the reply named another agent/session.
- **`LogoutEvent(LogoutOutcome Outcome)`** — session finished, with `NotConnected`, `PeerConfirmed`, `TimedOut`, or `TransportClosed`. **init** `CircuitObservations? Circuit`.
- **`CapabilitiesGrantedEvent(IReadOnlyList<string> Names)`** — initial capability seed was granted; names are capability keys.
- **`CapabilitiesRefreshedEvent(IReadOnlyList<string> Names)`** — a capability refresh returned a new grant set.
- **`CapabilityRefreshFailedEvent(string Code, int? HttpStatus = null)`** — capability refresh failed.
- **`EventQueueDiagnosticEvent(string Code, int? HttpStatus = null, HttpRequestError? RequestError = null, int? Count = null)`** — EventQueueGet transport/decoding diagnostics.
- **`SimulatorEvent(SimulatorQueueMessage Message)`** — raw EventQueueGet message (`Message.Name`, `Message.Body` LLSD). Only published when the client is constructed with `receiveSimulatorEvents: true`.
- **`SimulatorKickEvent(string Reason)`** — simulator sent `KickUser`; the session begins an orderly logout.
- **`SimulatorErrorEvent(int Code, string Token, Guid Id, string System, string Message, byte[] Data)`** — generic simulator `Error` packet; log/display, no reply expected.
- **`SimulatorFeaturesReceivedEvent(SimulatorFeatures Features)`** — the region's `SimulatorFeatures` capability was parsed (mesh/PBR/Lua/voice flags, limits).
- **`SimulatorFeaturesUnavailableEvent(string Code)`** — `SimulatorFeatures` was not granted or the request failed.
- **`DefaultObjectPermissionsUpdatedEvent(ObjectPermissionBits Group, ObjectPermissionBits Everyone, ObjectPermissionBits NextOwner)`** — accepted default object-permission masks from `AgentPreferences`.
- **`AgentStateChangedEvent(bool CanModifyNavmesh)`** — `AgentState` capability answer or `AgentStateUpdate` event reports whether this agent may rebake the navmesh.
- **`HomeLocationUpdatedEvent(HomeLocationState Home)`** — `SetHome` reply was accepted and echoed a position (`Home.RegionHandle`, `Home.Position`).

`CircuitObservations` payload (used by failure/logout events): constructor `(long DatagramsReceived, bool CircuitAcknowledged, bool HandshakeReceived, bool HandshakeAcknowledged, bool MovementRequestAcknowledged, bool MovementConfirmed, long InvalidHandshakes, long InvalidMovementReplies, long MismatchedMovementReplies, long InvalidLogoutReplies)` with **init** `long MalformedDatagrams`, `DuplicateDatagrams`, `ExplicitAckDatagrams`, `PingDatagrams`, `AlertDatagrams`, `OtherDatagrams`.

---

## 4. Nearby chat

Nearby chat is suppressed entirely when the client is constructed with `receiveNearbyChat: false`. Muted sources are filtered before events are published; a muted agent whose legacy last name is "Linden" still speaks. Only chat with `ChatAudibility.Fully` is published — the library drops barely-audible and inaudible chat, so `Audibility` is `Fully` on every delivered event.

- **`NearbyChatEvent(string SenderName, Guid SourceId, Guid OwnerId, ChatSource Source, NearbyChatKind Kind, ChatAudibility Audibility, string Text, Vector3 Position)`** — one nearby-chat utterance. `SourceId` is the speaking agent or object id; `OwnerId` is the object owner (or same as source for agents); `Position` is the region-local position in metres. `Kind` carries whisper/normal/shout/debug/region/owner/direct.
- **`NearbyChatTypingEvent(Guid SourceId, bool Typing)`** — simulator typing indicator (`CHAT_TYPE_START`/`STOP`), not an utterance.
- **`ChatDeliveryUnconfirmedEvent`** — a reliable chat send exhausted its retries (timeout) without a simulator acknowledgement.
- **`ChatAcknowledgedEvent(int Count)`** — the simulator acknowledged `Count` pending UDP chat sends. This is transport acknowledgement, not proof other viewers displayed the chat.

---

## 5. Instant messages, conferences, group chat, notices and offline messages

- **`InstantMessageReceivedEvent(Guid SenderId, string SenderName, string Text)`** — a direct IM from a resident. **init** `bool IsOffline`, `DateTimeOffset? SentAt`, `LlsdXml.Value? Metadata`, `string? NoticeId`, `LlsdXml.Value? NoticeData`. Reply with `client.Chat.SendDirectAsync(SenderId, text, ct)`.
- **`InstantMessageTypingEvent(Guid SenderId, string SenderName, bool IsTyping)`** — the resident started/stopped typing in a direct IM session.
- **`ObjectInstantMessageEvent(Guid? ObjectId, Guid OwnerId, bool IsGroupOwned, string ObjectName, string Text, bool IsAlert)`** — IM sent by an object; `IsAlert` is true for object alerts. **init** `string Slurl`, `LlsdXml.Value? Metadata`, `string? NoticeId`, `LlsdXml.Value? NoticeData`.
- **`DoNotDisturbMessageEvent(Guid SenderId, string SenderName, string Text)`** — a `DoNotDisturb` auto-reply IM, meaning the other party is in Do Not Disturb. Informational.
- **`SystemInstantMessageEvent(Guid SenderId, string SenderName, string Text, InstantDialog Dialog, bool IsGodBroadcast)`** — a system notice (empty sender) or god broadcast (empty recipient); `Dialog` identifies the notice form.
- **`InstantMessageNoticeEvent(Guid SenderId, string SenderName, Guid TransactionId, InstantDialog Dialog, string Text, string Url)`** — `MessageBox`, `ConsoleAndChatHistory`, and `GotoUrl` dialogs; `Url` is set for `GotoUrl` only.
- **`ConferenceInvitationEvent(Guid ConferenceId, Guid SenderId, string SenderName, string? InitialText)`** — **ACTION** text-conference invitation. **init** `bool IsOffline`, `DateTimeOffset? SentAt`, `string SessionName`. Accept/decline with `Chat.AcceptConferenceAsync`/`DeclineConferenceAsync`.
- **`ConferenceMessageReceivedEvent(Guid ConferenceId, Guid SenderId, string SenderName, string Text)`** — conference chat message. Reply with `client.Chat.SendConferenceMessageAsync(ConferenceId, text, ct)`.
- **`ConferenceInvitationAcceptedEvent(Guid SessionId, LlsdXml.Value? Speakers)`** — accept-invitation reply; `Speakers` is the session's speaker state.
- **`ConferenceHistoryReceivedEvent(Guid SessionId, IReadOnlyList<ConferenceHistoryEntry> Entries)`** — chat-server history fetched for a session (automatic after start when `AutoFetchConferenceHistory` is true).
- **`ChatSessionStartedEvent(Guid SessionId, LlsdXml.Value? Speakers, LlsdXml.Value? SessionInfo)`** — successful `ChatterBoxSessionStartReply` for a group/conference session; `Speakers` is the agent-info map, `SessionInfo` the session-info map.
- **`ChatSessionEventFailedEvent(Guid SessionId, string Event, string Error)`** — failed chat-session event reply.
- **`ChatSessionUpdatedEvent(Guid SessionId, LlsdXml.Value Info)`** — `ChatterBoxSessionUpdate` info map (session/voice state).
- **`ChatSessionForceClosedEvent(Guid SessionId, string Reason)`** — `ForceCloseChatterBoxSession` for a session this client joined or was invited to.
- **`ChatSessionParticipantsChangedEvent(Guid SessionId, IReadOnlyList<ChatSessionParticipant> Changes)`** — rows changed by one `ChatterBoxSessionAgentListUpdates`, after applying them (`AgentId`, `InSession`, `IsModerator?`, `MutedText?`). Also use `client.Chat.GetSessionParticipants(sessionId)`.
- **`RequiredVoiceVersionEvent(string VoiceServerType, int MajorVersion)`** — EventQueueGet `RequiredVoiceVersion`: the voice server type (defaults to `"webrtc"` when absent/empty) and the minimum voice-server major version the region requires (`llvoiceclient.cpp:964-1010`). Informational: this client has no voice transport, so the event lets a consumer detect regions that require a newer voice client.
- **`GroupChatMessageEvent(Guid GroupId, Guid SenderId, string SenderName, string Text)`** — message in a group chat session. Start with `client.Groups.StartChatAsync(groupId, ct)`, then send with `SendChatAsync(groupId, text, ct)`. A group-chat session invitation arrives as `ConferenceInvitationEvent` with `ConferenceId` equal to the group id; `Groups.GetChatSessionId(groupId)` confirms the open session. Session history is fetched into `ConferenceHistoryReceivedEvent` when `AutoFetchConferenceHistory` is enabled.
- **`GroupNoticeEvent(Guid GroupId, string SenderName, string Subject, string Text, bool HasAttachment)`** — group notice delivered as an IM. An attached item is kept as a deferred offer on the event (`AttachmentTransactionId`, `AttachmentAssetType`, `AttachmentName`); it is not published as a generic `InventoryOfferEvent` until the reader explicitly decides to receive it. Call `client.Inventory.RespondToOfferAsync(notice.AttachmentTransactionId, folder, ct)` after that decision.
- **`GroupNoticePageEvent(Guid GroupId, IReadOnlyList<GroupNoticeSummary> Notices)`** — a `GroupNoticesListReply` page.
- **`RequestedGroupNoticeEvent(GroupNoticeEvent Notice)`** — a group notice answering another resident's `GroupNoticeRequested` IM. Informational.
- **`OfflineMessageReceivedEvent(OfflineMessage Message)`** — each message fetched through the `ReadOfflineMsgs` capability. The same message is also fed through the normal IM pipeline, so offer/invitation/IM events may additionally fire. Legacy retrieval instead produces normal `InstantMessageReceivedEvent`-style events.

---

## 6. Friends and calling cards

- **`FriendshipOfferEvent(Guid SenderId, string SenderName, Guid TransactionId, string Text)`** — **ACTION** incoming friendship offer. **init** `ulong SourceRegionHandle`, `bool IsOffline`. Respond with `client.Friends.RespondToOfferAsync(TransactionId, accept, ct)`.
- **`FriendshipAcceptedEvent(Guid SenderId, string SenderName)`** — the peer accepted an offer this client sent.
- **`FriendshipDeclinedEvent(Guid SenderId, string SenderName)`** — the peer declined this client's offer through the deprecated IM dialog.
- **`FriendOnlineEvent(IReadOnlyList<Guid> AgentIds)`** — buddy presence batch from `OnlineNotification`.
- **`FriendOfflineEvent(IReadOnlyList<Guid> AgentIds)`** — buddy presence batch from `OfflineNotification`.
- **`FriendLocationEvent(Guid PreyId, double GlobalX, double GlobalY)`** — estimated grid-global position of the currently tracked friend from a `FindAgent` reply.
- **`FriendTrackingEndedEvent(Guid AvatarId, bool Online)`** — tracking stopped because the tracked friend's presence changed.
- **`FriendshipTerminatedEvent(Guid OtherId)`** — `TerminateFriendship`, received from either side; the relationship ended for both.
- **`FriendRightsChangedEvent(Guid AgentId, IReadOnlyList<(Guid RelatedId, uint Rights)> Rights)`** — `ChangeUserRights` update. **init** `bool ModifyObjectsGranted`, `bool ModifyObjectsRevoked`, `uint? PreviousRightsFrom`, `uint? NewRightsFrom`.
- **`FriendCoarseLocationEvent(Guid PreyId, ulong RegionHandle, double GlobalX, double GlobalY, double GlobalZ)`** — coarse grid-global position for the tracked friend from a `CoarseLocationUpdate` prey row.
- **`CallingCardOfferedEvent(Guid SourceId, Guid TransactionId)`** — **ACTION** resident offered a calling card. **init** `ulong SourceRegionHandle`, `string SourceName`. Respond with `CallingCards.AcceptAsync` / `DeclineAsync`; offers without a resolvable source name are dropped before the event.
- **`CallingCardResponseEvent(Guid TransactionId, bool Accepted)`** — the other resident accepted or declined a calling card this client sent.

Friend roster snapshot: `client.Friends.Buddies` (`Buddy(Guid AgentId, bool Online, uint RightsTo, uint RightsFrom)`), `RecentPeople`, `TrackedFriend`; tracking via `TrackAsync`/`UntrackAsync`, rights via `GrantRightsAsync(other, rights)`, termination via `TerminateAsync`.

---

## 7. Groups

- **`GroupInvitationEvent(Guid GroupId, Guid InvitationId, Guid RoleId, string SenderName, string Text, int Fee)`** — **ACTION** group invitation. **init** `Guid PendingId` (pass to `RespondToInvitationAsync`; equals `InvitationId` online and `GroupId` for offline invites), `bool IsOffline`.
- **`GroupMembershipEvent(Guid GroupId, string Name)`** — the agent joined or is confirmed in a group. **init** `Guid InsigniaId`, `ulong GroupPowers`, `bool AcceptNotices`, `int Contribution`, `bool? ListInProfile`.
- **`GroupMembershipEndedEvent(Guid GroupId)`** — the agent left or was removed from a group.
- **`ActiveGroupEvent(Guid GroupId)`** — the agent's active group changed. **init** `string GroupTitle`, `ulong GroupPowers`, `string GroupName`.
- **`GroupAccountSummaryReceivedEvent(GroupAccountSummary Summary)`** — group account summary reply.
- **`GroupAccountDetailsReceivedEvent(GroupAccountDetails Details)`** — group account details page.
- **`GroupAccountTransactionsReceivedEvent(GroupAccountTransactions Transactions)`** — group account transactions page.

Other group operations are request/response tasks on `GroupsClient` (no dedicated event): `StartChatAsync`, `SendChatAsync`, `SendNoticeAsync`, `InviteAsync`, `GetMembersAsync`, `RespondToInvitationAsync`, `RespondToOfflineInvitationAsync`.

---

## 8. Inventory (personal inventory and offers)

- **`InventoryOfferEvent(Guid SenderId, string SenderName, Guid TransactionId, InventoryOfferSource Source, int AssetType, Guid? ItemId, string Text)`** — **ACTION** inventory offer. `Source` is `Resident` or `Object` for automatic offers. Group notice attachments use the deferred fields on `GroupNoticeEvent` instead, so opening a notice never accepts or opens an offer by itself. For `Resident`, `ItemId` is the already-delivered copy; for object offers it is null and the item is delivered only after acceptance.
- **`InventoryOfferResponseEvent(Guid SenderId, Guid TransactionId, bool Accepted)`** — the recipient of an offer this client sent accepted or declined it.
- **`InventoryOfferHandledEvent(Guid TransactionId, Guid ItemId, bool Accepted, Guid ParentFolderId)`** — confirmation that a resident offer was handled locally (delivered copy moved to `ParentFolderId`, or trashed on decline). It is not a sender acknowledgement.
- **`InventoryAssetSavedEvent(Guid ItemId, Guid NewAssetId)`** — the simulator stored a new asset id for an existing item.
- **`InventoryFoldersRemovedEvent(IReadOnlyList<Guid> FolderIds)`** — folders were removed server-side (contents included).
- **`InventoryObjectsRemovedEvent(IReadOnlyList<Guid> FolderIds, IReadOnlyList<Guid> ItemIds)`** — dataserver removed items and/or folders.
- **`ContainerDerezedEvent(Guid ObjectId, bool Delete)`** — an object whose contents were taken into inventory reports it; `Delete` mirrors the simulator flag. Refresh the received-items folder.
- **`InventoryItemNotifiedEvent(Guid ItemId, Guid FolderId, Guid AssetId, uint Callback, Guid TransactionId, bool Bulk)`** — dataserver item notification over legacy UDP (`UpdateCreateInventoryItem`) or in bulk (`BulkUpdateInventory`). **init** `bool SimApproved = true`, `Guid CreatorId`, `Guid OwnerId`, `Guid GroupId`, `uint BaseMask`, `uint OwnerMask`, `uint GroupMask`, `uint EveryoneMask`, `uint NextOwnerMask`, `bool GroupOwned`, `int AssetType`, `int InventoryType`, `uint Flags`, `int SaleType`, `int SalePrice`, `string Name`, `string Description`, `DateTimeOffset? CreationDate`, `uint Checksum`.
- **`InventoryFolderNotifiedEvent(Guid FolderId, Guid ParentId, int PreferredType, string Name, Guid TransactionId, bool Bulk)`** — one folder row carried by `BulkUpdateInventory`.
- **`InventoryItemsMovedEvent(IReadOnlyList<InventoryMovedItem> Moves)`** — dataserver pushed item moves/renames (`ItemId`, `FolderId`, `NewName`).
- **`InventoryItemRefreshedEvent(InventoryItemDetails Item)`** — the viewer-equivalent AIS item fetch completed after a legacy notification (carries fields the legacy template omits).
- **`InventoryFolderRefreshedEvent(InventoryContents Contents)`** — forced non-recursive AIS folder fetch completed (`Folder`, `Folders`, `Items`, `Links`).
- **`InventoryAisDeltaEvent(InventoryAisDelta Delta)`** — every non-GET InventoryAPIv3/LibraryAPIv3 reply carrying AIS delta keys (`RemovedIds`, `CreatedItemIds`, `CreatedCategoryIds`, `UpdatedCategoryVersions`).
- **`InventoryItemChangedEvent(InventoryItemChange Change, InventoryItem Item, InventoryItem? Previous)`** — the observed inventory cache changed (`Added`, `Moved`, `Updated`, `LeftScope`).
- **`InventoryItemRemovedEvent(Guid ItemId)`** — an item left the observed inventory scope (AIS/cache or `RemoveInventoryItem` event).
- **`PersonalNotecardSavedEvent(Guid ItemId, Guid AssetId)`** — personal notecard save completed.
- **`PersonalScriptCreatedEvent(InventoryItem Item)`** — a personal script item was created.

---

## 9. Appearance, outfit, animation, movement and seating

- **`SelfAppearanceReceivedEvent(SelfAppearance Appearance)`** — accepted **self** `AvatarAppearance`: `AppearanceVersion`, `CofVersion`, `Flags`, `HoverHeight?`, `Attachments` (`AvatarAttachment(Guid ObjectId, byte AttachmentPoint)`). `ObjectId` is the attachment object UUID; correlate it with the object's `AttachItemID` name-value for the inventory item. `ItemId` is a historical alias.
- **`AvatarAppearanceReceivedEvent(Guid AvatarId, SimSelfAppearance Appearance)`** — a **non-self** avatar's appearance (texture list, visual params, hover height, attachments). Uses the protocol-level `SimSelfAppearance`, not `SelfAppearance`.
- **`WearNewClothingArrivedEvent(IReadOnlyList<Guid> ItemIds)`** — wearable rows arrived while the caller requested the viewer's wear-new-clothing behavior.
- **`OutfitInitializationEvent(OutfitInitializationStage Stage, int? CofVersion = null, GridErrorCode? ErrorCode = null, string? Message = null)`** — progress/failure of the self-outfit initialization and bake sequence.
- **`HoverHeightUpdatedEvent(float HoverHeight)`** — the agent's hover height was updated.
- **`AvatarAnimationStateEvent(AvatarAnimationState State)`** — observed animation state for an avatar (`AvatarId`, `PacketSequence`, list of `AvatarAnimationSignal(Guid Id, int Sequence, Guid? SourceObjectId)`), for self or other avatars.
- **`AvatarAnimationTrackingLimitEvent(int Capacity)`** — the number of avatars whose animation state can be tracked (`Capacity`, 4096) was reached; signals for new avatars are ignored. Raised once per session.
- **`AnimationUpdateUnconfirmedEvent(Guid AnimationId, bool Playing, string Code)`** — a local play/stop animation request failed or was canceled.
- **`AvatarPositionEvent(ulong RegionHandle, Vector3 Position)`** — the simulator's latest unparented self-avatar position, region-local metres.
- **`AvatarHoverInitializationEvent(bool Applied, string? FailureCode = null)`** — outcome of the optional simulator hover-height initialization.
- **`AvatarJumpPhaseEvent(AvatarJumpPhase Phase)`** — change in the simulator-signaled built-in jump animation phase (`Inactive`, `Preparing`, `Airborne`, `Landing`), not local physics.
- **`AvatarSitResponseEvent(Guid ObjectId, bool AutoPilot, Vector3 Position, Quaternion Rotation, Vector3 CameraEye, Vector3 CameraAt, bool ForceMouselook)`** — simulator `SitResponse` to this client's sit request; includes the camera placement parameters.
- **`AvatarSeatedEvent(Guid ObjectId, SceneEntity Avatar)`** — this avatar is seated on `ObjectId`; `Avatar` is the tracked scene row.
- **`AvatarSitApproachReachedEvent(Guid ObjectId, Vector3 Target)`** — movement approach reached the seat and `AgentSit` is about to be sent.
- **`AvatarSeatingUnconfirmedEvent(Guid ObjectId, string Code)`** — a sit request failed or was canceled.

---

## 10. Scene, objects, media, sound and camera

Scene tracking is a client-side mirror of `ObjectUpdate`/`ImprovedTerseObjectUpdate`/`KillObject`, capped at 32768 entities.

- **`SceneEntityChangedEvent(SceneChange Change, SceneEntity Entity, SceneEntity? Previous)`** — abstract base; never raised directly. `SceneChange` is `Added`, `Moved`, `Updated`, or `Removed`.
- **`AvatarChangedEvent(SceneChange Change, SceneEntity Entity, SceneEntity? Previous)`** — the same change for a tracked avatar entity.
- **`WorldObjectChangedEvent(SceneChange Change, SceneEntity Entity, SceneEntity? Previous)`** — the same change for a non-avatar object.
- **`SceneTrackingLimitEvent(ulong RegionHandle, int Capacity)`** — the tracker hit `Capacity` (32768) entities; new entities until space frees are ignored. Raised once per region until reset.
- **`SceneClearedEvent(ulong RegionHandle)`** — every tracked entity was dropped because the agent changed region; rebuild the scene view.
- **`ObjectSelectionChangedEvent(IReadOnlyList<Guid> SelectedIds)`** — the explicit local multi-object selection changed (through `ObjectsClient` selection calls), matching the viewer selection set.
- **`InventoryObjectRezzedEvent(Guid ItemId, Guid ObjectId, bool InventoryReferenceMatched)`** — an inventory item was rezzed; **init** `bool RemovedFromInventory` (non-copyable or Trash source removed).
- **`ObjectDuplicatedEvent(Guid SourceId, WorldObjectSnapshot Copy)`** — one object duplication produced `Copy`.
- **`ObjectsDuplicatedEvent(IReadOnlyList<Guid> SourceIds, IReadOnlyList<WorldObjectSnapshot> Copies)`** — batched duplication returned every copy.
- **`ObjectChangedEvent(SceneChange Change, WorldObjectSnapshot Object)`** — the object controller added or updated its stored snapshot for an object (including name-value changes, single-face `ObjectImage` texture merges and standalone `ObjectExtraParams` parameter changes) and publishes the new snapshot.
- **`ObjectSaleUpdatedEvent(Guid ObjectId, ObjectSale Sale)`** — an object's sale type/price changed (`ObjectSale(ObjectSaleType Type, int Price)`).
- **`ObjectHistoryRequestedEvent(bool Redo, IReadOnlyList<Guid> ObjectIds)`** — undo/redo requests were queued for every object region. Confirmation, not a prompt.
- **`ObjectDeRezRequestedEvent(Guid TransactionId, ObjectDeRezDestination Destination, IReadOnlyList<Guid> ObjectIds)`** — `DeRezObject` packets were queued. Confirmation; `Destination` is `SaveIntoAgentInventory`, `AcquireToAgentInventory`, `SaveIntoTaskInventory`, `Attachment`, `TakeIntoAgentInventory`, `ForceToGodInventory`, `Trash`, `AttachmentToInventory`, `AttachmentExists`, `ReturnToOwner`, or `ReturnToLastOwner`.
- **`ObjectOperationUnconfirmedEvent(string Operation, Guid? ObjectId, string Code)`** — an object operation failed or was canceled; `Operation` names the operation (for example `"Touch"`).
- **`ObjectDraggedEvent(Guid ObjectId, Vector3 RequestedDestination, WorldObjectSnapshot Result)`** — a drag request was applied and the resulting snapshot is supplied.
- **`ObjectExtraParamsUpdatedEvent(Guid ObjectId, SimExtraParamType Type, WorldObjectSnapshot Result)`** — an extra-parameter update completed (`Flexible`, `Light`, `Sculpt`, `LightImage`, `ExtendedMesh`, `ReflectionProbe`).
- **`ObjectMaterialOverrideEvent(ulong RegionHandle, uint LocalId, Guid? ObjectId, IReadOnlyList<ObjectMaterialFaceOverride> Faces)`** — PBR material override faces changed.
- **`ObjectSurfaceFaceUpdatedEvent(Guid ObjectId, int Face, ObjectSurfaceFace FaceState)`** — one face's texture/color/bump state changed.
- **`ObjectSurfaceUpdatedEvent(ObjectSurface Surface)`** — an object surface update (`ObjectId`, `Face`, `TextureId`, `FaceCount`).
- **`ObjectPhysicsPropertiesChangedEvent(ObjectPhysicsSnapshot Physics)`** — physics properties were read or changed (`ObjectId`, `ShapeType`, `Density?`, `Friction?`, `Restitution?`, `GravityMultiplier?`).
- **`ObjectPropertiesFamilyReceivedEvent(ObjectPropertiesFamily Family)`** — `ObjectPropertiesFamily` reply used for hover/pay identity (owner, group, masks, sale data, name/description).
- **`ObjectAnimationSignaledEvent(ObjectAnimationState State)`** — an object's animated-mesh animation state (`ObjectId`, dictionary of animation id → sequence).
- **`ObjectTouchRequestedEvent(Guid ObjectId)`** — **confirmation**: this client's grab+degrab touch was queued. It is not an incoming touch prompt.
- **`ObjectMediaUpdatedEvent(ObjectMedia Media)`** — the object-media capability reply was applied (`ObjectId`, `Version`, `Faces`).
- **`ObjectMediaNavigatedEvent(Guid ObjectId, int Face, string Url)`** — a script navigated a media face.
- **`ObjectMediaNavigateFailedEvent(Guid ObjectId, int Face, string Url, ObjectMediaNavigateOutcome Outcome, int? ErrorCode, string? ErrorMessage)`** — navigate denied (`Bounced`/`Rejected`) or transport failure; the viewer bounces the face for `Bounced`.
- **`CameraFollowPropertiesEvent(Guid SourceId, IReadOnlyList<CameraProperty> Properties)`** — a script set follow-camera properties (`CameraProperty(int Type, float Value)`).
- **`CameraFollowClearedEvent(Guid SourceId)`** — a script cleared its follow camera.
- **`CameraFollowActiveEvent(Guid? SourceId)`** — the active follow-camera source changed; null means no scripted camera remains.
- **`CameraConstraintEvent(Vector4 Plane)`** — simulator camera collision plane (xyz normal, w distance).
- **`SoundTriggeredEvent(SimSoundTrigger Sound)`** — a triggered sound (`SoundId`, `OwnerId`, `ObjectId`, `ParentId`, `RegionHandle`, `Position`, `Gain`).
- **`AttachedSoundEvent(SimAttachedSound Sound)`** — an object's attached looped sound started/changed (`SoundId`, `ObjectId`, `OwnerId`, `Gain`, `Flags`).
- **`AttachedSoundGainChangedEvent(SimAttachedSoundGainChange Change)`** — gain change for an attached sound (`ObjectId`, `Gain`).
- **`SoundPreloadRequestedEvent(IReadOnlyList<SimPreloadSound> Sounds)`** — preload these sounds (`SoundId`, `ObjectId`, `OwnerId`).

---

## 11. Object (task) inventory, notecards and copy transactions

- **`ObjectInventoryChangedEvent(Guid ObjectId, ObjectInventorySnapshot Inventory, string Reason)`** — a task inventory was re-read (simulator `ReplyTaskInventory` while the capability is granted). `Inventory` has `ObjectId`, `Serial`, `Items`.
- **`ObjectInventoryReadEvent(Guid ObjectId, short Serial, bool Conditional, bool NotModified)`** — one `RequestTaskInventory` read result; `NotModified` means the conditional read got HTTP 304.
- **`ObjectInventoryItemInsertedEvent(Guid ObjectId, Guid SourceItemId, ObjectInventoryItem Item)`** — an item was inserted into task inventory and read back.
- **`ObjectInventoryItemMetadataChangedEvent(Guid ObjectId, Guid ItemId, short InventorySerial, InventoryItem Previous, InventoryItem Item)`** — task item metadata changed.
- **`ObjectInventoryItemRemovedEvent(Guid ObjectId, Guid ItemId, short InventorySerial)`** — task item removed.
- **`ObjectInventoryItemCopiedEvent(Guid ObjectId, Guid SourceItemId, InventoryItem Item, Guid? AssetId, bool AssetIdentityMatched)`** — task item copied out; **init** `bool Moved` (non-copyable source removed from task inventory).
- **`ObjectNotecardReadEvent(ObjectNotecard Notecard)`** — task notecard read (`ObjectId`, `ItemId`, `AssetId`, `Text`, `PacketCount`, `Items`).
- **`ObjectNotecardInsertedEvent(Guid ObjectId, Guid SourceItemId, ObjectInventoryItem Item, Guid AssetId)`** — notecard inserted into task inventory.
- **`ObjectInventoryCopyCreatedEvent(Guid ObjectId, Guid TransactionId, Guid ItemId, Guid FolderId, Guid? AssetId, bool TransactionMatched = false)`** — copy-to-inventory succeeded; `TransactionId` is the local request id, `TransactionMatched` whether the simulator echoed it, `AssetId` null when unavailable.
- **`ObjectInventoryCopyReplyObservedEvent(bool Decoded, bool TransactionMatched, int ItemCount, int FolderMatches = 0, int ZeroCallbacks = 0)`** — diagnostics for the copy reply.
- **`ObjectInventoryCopyReadbackObservedEvent(int CandidateCount, int MatchingCount, bool ObservedItemMatched)`** — diagnostics for the post-copy readback.
- **`ObjectInventoryCopyItemObservedEvent(bool OwnerMatched, bool CreatorMatched, bool ParentMatched, bool NameMatched, bool TypeMatched, bool AssetAssigned, bool WireAssetAssigned = false, bool AssetFieldPresent = false, bool ShadowFieldPresent = false)`** — per-item match diagnostics for a copy.

---

## 12. Scripts, dialogs, permissions and script content

- **`ScriptDialogRequestEvent(ScriptDialogRequest Request)`** — **ACTION** script dialog prompt. See the interaction payload and response table above. Request id is `Request.Id`; button labels are `Request.Buttons`; `Request.IsTextBox` selects `SubmitTextAsync`.
- **`ScriptDialogRequestClosedEvent(Guid RequestId, string Code)`** — a pending dialog left the pending set. `Code` is one of `ReplyQueued`, `Dismissed`, `Muted`, `Expired`, `SessionClosed`. The GUI should remove the prompt for `RequestId`.
- **`ScriptDialogDiagnosticEvent(string Code)`** — dialog pipeline diagnostics such as `MalformedScriptDialog`, `ScriptDialogPendingLimit`, `ScriptDialogTrackingLimit`.
- **`ScriptPermissionRequestEvent(ScriptPermissionRequest Request)`** — **ACTION** script permission prompt. `Request.Requested` is the subset the viewer recognizes; asked permissions outside `ScriptsClient.SupportedPermissions` are not offered. Respond with `AnswerPermissionsAsync`.
- **`ScriptPermissionRequestClosedEvent(Guid RequestId, string Code)`** — pending permission prompt closed (`ReplyQueued`, `Muted`, `Expired`, `Superseded`, `SessionClosed`).
- **`ScriptPermissionDiagnosticEvent(string Code)`** — permission pipeline diagnostics (`MalformedScriptPermissionRequest`, `ScriptPermissionThrottled`, pending/tracking limit codes). The viewer throttle is five prompts per owner in ten seconds.
- **`ScriptPermissionRevocationRequestedEvent(Guid ObjectId, ScriptPermissions Permissions)`** — **confirmation**: this client's revocation request was queued; not an incoming prompt.
- **`ScriptControlsChangedEvent(uint PacketSequence, IReadOnlyList<ScriptControlChange> Changes)`** — simulator control deltas (`TakeControls`, `Controls` bitmask, `PassToAgent`). Not a full authoritative control snapshot.
- **`ScriptControlReleaseRequestedEvent`** — **confirmation**: this client's force-release request was queued.
- **`ObjectScriptResetRequestedEvent(Guid ObjectId, Guid ItemId)`** — a script reset request was queued for a task script.
- **`ObjectScriptSourceEvent(ObjectScriptSource Script)`** — task script source read (`ObjectId`, `ItemId`, `AssetId`, `Source`, `PacketCount`).
- **`ObjectScriptStateEvent(ObjectScriptState State)`** — task script running state (`ObjectId`, `ItemId`, `Running`, `Mono?`, `Luau?`, `LuauLanguage?`).
- **`ObjectScriptCompilationEvent(ObjectScriptCompilationResult Result)`** — task script upload compile result (`ObjectId`, `ItemId`, `AssetId`, `Compiled`, `Errors`, `State?`).
- **`ObjectScriptUploadResponseEvent(Guid ObjectId, Guid ItemId, TaskScriptUploadResult Response)`** — task script upload response (`AssetId`, `Compiled`, `Errors`).
- **`ObjectScriptInsertedEvent(ObjectScriptInsertionResult Result)`** — script inserted into task inventory and confirmed (`ObjectId`, `SourceItemId`, `Item`, `AssetId`, `State`).
- **`PersonalScriptSourceReadEvent(PersonalScriptSource Script)`** — personal script source read (`ItemId`, `AssetId`, `Source`, `PacketCount`).
- **`PersonalScriptCompilationEvent(PersonalScriptCompilationResult Result)`** — personal script upload compile result (`ItemId`, `UploadedAssetId`, `Compiled`, `Errors`).

Response methods:

```csharp
Task ReplyDialogAsync(Guid requestId, int buttonIndex, CancellationToken ct = default);
Task SubmitTextAsync(Guid requestId, string text, CancellationToken ct = default); // ≤250 UTF-8 bytes
Task DismissDialogAsync(Guid requestId, CancellationToken ct = default);
Task MuteDialogAsync(Guid requestId, CancellationToken ct = default);
Task AnswerPermissionsAsync(Guid requestId, ScriptPermissions permissions, CancellationToken ct = default);
Task AnswerPermissionsAsync(Guid requestId, ScriptPermissions permissions, ScriptPermissionAnswerOptions options, CancellationToken ct = default);
Task MuteRequestAsync(Guid requestId, CancellationToken ct = default);
Task RequestPermissionRevocationAsync(Guid objectId, ScriptPermissions permissions = TriggerAnimation | OverrideAnimations, CancellationToken ct = default);
Task RequestRegionPermissionRevocationAsync(ScriptPermissions permissions = TriggerAnimation | OverrideAnimations, CancellationToken ct = default);
```

`ScriptPermissionAnswerOptions(MuteObject, BlockExperience)` applies the viewer's follow-ups after the answer is queued: an object mute on the prompt's object and/or the experience preference `"Block"`. Revocation supports only `TriggerAnimation` and `OverrideAnimations`.

---

## 13. Teleports, lures, offers and region transitions

- **`TeleportMessageEvent(Guid SenderId, string SenderName, Guid TransactionId, TeleportMessageKind Kind, string Text)`** — teleport-related IM; `Kind` is `Offer`, `Request`, `Declined`, or `Accepted`. **ACTION** for `Offer` (accept/decline as in the table). **init** `ulong RegionHandle` (destination global handle, zero for requests without region data), `Vector3? RegionPosition`, `Vector3? LookAt`, `byte? RegionAccess` (42 adult, 21 mature, 13 PG, 0 unspecified), `bool RequiresMaturityIncrease`, `bool Godlike` (godlike lure, which the client auto-accepts when `RequiresMaturityIncrease` is false). Accept with `Teleport.ToLureAsync(TransactionId, ct)`; a request can be answered with `Teleport.OfferAsync(SenderId, text, ct)`.
- **`TeleportLureBlockedEvent(Guid SenderId, string SenderName, Guid TransactionId, ulong RegionHandle, byte RegionAccess)`** — a lure was auto-declined because this resident's access cannot enter the destination region. Informational.
- **`TeleportProgressEvent(uint Flags, string Message)`** — one teleport-stage message from the simulator, keyed to this agent.
- **`RemoteTeleportStartedEvent(uint TeleportFlags)`** — simulator sent `TeleportStart`; a teleport is beginning.
- **`RemoteTeleportAcceptedEvent(ulong DestinationHandle, Vector3 Position)`** — a cross-region teleport request was accepted and is in progress.
- **`RemoteTeleportCancelledEvent(ulong DestinationHandle, string Code)`** — the teleport was cancelled; `Code` identifies the reason.
- **`LocalTeleportCompletedEvent(LocalTeleportResult Teleport)`** — local teleport completed (`RegionHandle`, `Position`, `LookAt`, `LocationId`, `Flags`, `PacketSequence`).
- **`LocalTeleportUnconfirmedEvent(string Code)`** — local teleport request was not confirmed.
- **`RegionTransitionStartedEvent(string Kind, ulong RegionHandle, IPEndPoint Simulator, Vector3 Position, Vector3 LookAt)`** — a `CrossedRegion` or `TeleportFinish` destination is replacing the active region. `Kind` names the trigger.
- **`RegionTransitionFailedEvent(string Kind, string Code)`** — the region transition failed.
- **`ScriptTeleportRequestedEvent(string ObjectName, string SimName, Vector3 Position, Vector3 LookAt, uint Flags)`** — a script offered a destination through `llMapDestination`/`llTeleportAgent`. No accept call; decide whether to follow with `Teleport.ToRegionAsync`.
- **`NeighborRegionAnnouncedEvent(ulong RegionHandle, IPEndPoint Simulator)`** — a neighbouring simulator was announced by `EnableSimulator`; its circuit is opening.
- **`NeighborRegionReadyEvent(ulong RegionHandle, string RegionName, ulong RegionFlags)`** — the neighbour completed its handshake and can carry the agent on a border crossing.
- **`NeighborRegionConfirmedEvent(ulong RegionHandle)`** — the neighbour circuit is confirmed.
- **`NeighborRegionClosedEvent(ulong RegionHandle, string Code)`** — the neighbour circuit closed.

Teleport/lure calls:

```csharp
Task<RegionEnteredEvent> ToLureAsync(Guid lureId, CancellationToken ct = default);          // ViaLure
Task<RegionEnteredEvent> ToGodlikeLureAsync(Guid lureId, CancellationToken ct = default);  // ViaGodlikeLure | DisableCancel
Task<RegionEnteredEvent> ToLureAsync(Guid lureId, uint teleportFlags, CancellationToken ct = default);
Task DeclineOfferAsync(Guid transactionId, CancellationToken ct = default);
Task<RegionEnteredEvent> ToRegionAsync(ulong regionHandle, Vector3 position, Vector3 lookAt, CancellationToken ct = default);
Task<RegionEnteredEvent> ToLandmarkAsync(Guid landmarkId, CancellationToken ct = default); // empty id = teleport home
Task CancelAsync(CancellationToken ct = default);
Task OfferAsync(Guid resident, string text, CancellationToken ct = default);
Task OfferAsync(IReadOnlyList<Guid> residents, string text, bool appendSlurl = true, CancellationToken ct = default);
Task RequestFromAsync(Guid resident, string text, CancellationToken ct = default);
```

---

## 14. Parcels, regions, environment and estates

### Parcels

- **`ParcelPropertiesReceivedEvent(SimParcelProperties Parcel)`** — a parcel-properties reply (agent's parcel or a hovered/selection query). `SimParcelProperties` carries request result, local id, owner/group, area, `ParcelFlags`, prices, media fields, prim counts, landing type, limits and status.
- **`ParcelDwellReceivedEvent(SimParcelDwell Dwell)`** — parcel dwell reply (`LocalId`, `ParcelId`, `Dwell`).
- **`ParcelInfoReceivedEvent(ParcelInfo Parcel)`** — parcel info reply (`ParcelId`, `OwnerId`, `Name`, `Description`, areas, flags, global position, sim name, snapshot, dwell, sale/auction).
- **`ParcelAccessListReceivedEvent(int ParcelLocalId, uint Flags, IReadOnlyList<ParcelAccessEntry> Entries)`** — accepted access-list reply; `Flags` is the section (`ParcelAccessListKind`); entries are `(Guid Id, int Time, uint Flags)`.
- **`ParcelOverlayUpdatedEvent(ulong RegionHandle, int SequenceId, byte[] Data)`** — one accepted 1 KiB parcel-overlay chunk.
- **`ParcelHoveredEvent(SimParcelProperties Parcel)`** — hovered-parcel reply (`HOVERED_PARCEL_SEQ_ID`); does not replace the agent's parcel.
- **`ParcelCollisionReceivedEvent(SimParcelProperties Parcel)`** — collision parcel reply (e.g. -20000 not in group, -30000 banned, -40000 not on list).
- **`PlacesReplyReceivedEvent(Guid QueryId, Guid TransactionId, IReadOnlyList<SimPlaceRow> Rows)`** — every accepted `PlacesReply`, including late pages.
- **`LandStatReportReceivedEvent(SimLandStatReport Report)`** — accepted `LandStatReply` (top scripts or top colliders).
- **`ParcelMediaUpdatedEvent(int LocalId, ParcelMediaState Media, bool Changed)`** — `ParcelMediaUpdate`; `Changed` is false when every field already matched the agent parcel.
- **`ParcelMediaCommandEvent(uint Flags, uint Command, float Time, int LocalId)`** — `ParcelMediaCommandMessage` with the viewer's raw command bits and agent parcel id.
- **`ParcelMediaPlaybackUpdatedEvent(ParcelMediaPlaybackState State)`** — a media command changed the tracked playback state (`Mode`, `Url`, `LocalId`, `Position`, `Loop`).
- **`ParcelObjectOwnersReceivedEvent(int ParcelLocalId, IReadOnlyList<ParcelObjectOwner> Owners)`** — one `ParcelObjectOwnersReply` page (`OwnerId`, `IsGroupOwned`, `Count`, `Online`).

### Regions and diagnostics

- **`RegionHandleReplyEvent(Guid RegionId, ulong RegionHandle)`** — a region-handle reply that no pending request claimed.
- **`RegionEconomyEvent(RegionEconomy Economy)`** — the region's published economy/upload prices.
- **`RegionTelehubEvent(RegionTelehub Telehub)`** — the region announced a telehub; a region without one reports a null object id.
- **`RegionInfoReceivedEvent(SimRegionInfo Info)`** — `RegionInfo` reply (sim name, estate/region flags, access, limits, sun, chat ranges, combat settings).
- **`SimStatsReceivedEvent(SimStats Stats)`** — simulator statistics block.
- **`WorldTimeReceivedEvent(SimWorldTime Time)`** — simulator world time/sun state.
- **`CoarseLocationsUpdatedEvent(CoarseLocations Locations)`** — coarse avatar-location update (you/prey indices, avatar rows, region handle, computed prey global position).
- **`NavMeshStatusChangedEvent(NavMeshStatus Status)`** — navmesh build status read or pushed (`RegionId`, `Version`, `Status` = `Complete`, `Pending`, `Building`, `Repending`).
- **`SimHealthEvent(float Health)`** — simulator reported the agent's health percentage.
- **`CollisionAlertEvent(IReadOnlyList<SimCollision> Collisions)`** — the agent was bumped; each `SimCollision` has `Victim`, `Perpetrator`, `Time`, `Magnitude`, `CollisionType`.
- **`FrozenStateChangedEvent(bool Frozen)`** — the simulator froze/unfroze the agent.
- **`FeatureDisabledEvent(string ErrorMessage, Guid AgentId, Guid TransactionId)`** — a feature the simulator refused, with error text and transaction.
- **`DirectoryQueryStatusEvent(DirectoryQueryKind Kind, Guid QueryId, IReadOnlyList<uint> Statuses)`** — reply status blocks for a directory query, including zero-row banned-word answers. `Kind` is `People`, `Groups`, `Events`, `Places`, `Classifieds`.

### Estates

- **`EstateOwnerMessageReceivedEvent(SimEstateOwnerMessage Message, ulong RegionHandle)`** — every parsed `EstateOwnerMessage` command or reply on the main or a neighbour circuit (raw method/invoice/parameters).
- **`EstateCovenantEvent(EstateCovenant Covenant)`** — the region reported its estate covenant (`CovenantId`, `CovenantTimestamp`, `EstateName`, `EstateOwnerId`, `HasCovenant`).
- **`EstateCovenantTextEvent(Guid CovenantId, string Text)`** — covenant notecard text after automatic transfer/decode.
- **`EstateCovenantTextFailedEvent(Guid CovenantId, string Code)`** — automatic covenant transfer/decode failed; text is not cached.
- **`EstateInfoReceivedEvent(EstateInfo Info)`** — an `estateupdateinfo` reply parsed into an estate record (name, owner, estate id/flags, sun hour, covenant, abuse email).
- **`SimConsoleResponseEvent(string Body)`** — EventQueueGet `SimConsoleResponse` console reply body.

### Environment

- **`EnvironmentSettingsReceivedEvent(EnvironmentSettings Settings)`** — the region/parcel environment settings capability reply (LLSD-derived sky/water/day cycle, tracks, flags).
- **`LegacyEnvironmentReceivedEvent(GridHttp.LegacyEnvironmentSettings Settings)`** — legacy environment settings were received and matched the current region.
- **`LegacyEnvironmentFallbackEvent(string Code)`** — the legacy environment path produced no usable settings; keep the default day.
- **`EnvironmentPushReceivedEvent(Guid ExperienceId, string ObjectName, string ParcelName, IReadOnlyList<string> Parameters)`** — an experience or script pushed an environment change; notation payload kept unparsed in `Parameters`.

### Map and directory

- **`MapItemsEvent(uint ItemType, IReadOnlyList<MapItem> Items)`** — simulator answered a map-item request (`MapItem(uint X, uint Y, Guid Id, int Extra, int Extra2, string Name)`).
- **`MapRegionsEvent(Guid AgentId, uint Flags, IReadOnlyList<MapRegion> Regions)`** — map-region layer result (`MapRegion(ushort X, ushort Y, string Name, byte Access, uint Flags, byte WaterHeight, byte Agents, Guid ImageId)` plus `RegionHandle`/`Exists`).
- **`MapRegionLookupUnconfirmedEvent(string Name, string Code)`** — a named region lookup was not confirmed.

---

## 15. Money, object pay and spin

- **`MoneyBalanceUpdatedEvent(MoneyBalance Balance)`** — a `MoneyBalanceReply` for this agent; includes success, amount, land credit/committed, description and optional transaction (`Type`, source/destination ids and group flags, amount, item description).
- **`MoneyBalanceQueryUnconfirmedEvent(string Code)`** — a balance query was not confirmed.
- **`ObjectPayPriceEvent(ObjectPayPrice Price)`** — an object reported its pay price and buttons (`ObjectId`, `DefaultPayPrice`, `PayButtons`). **ACTION**: pay with `client.Money.PayObjectAsync(Price.ObjectId, amount, description, ct)`.
- **`ObjectSpinStartedEvent(Guid ObjectId, Quaternion Rotation)`** — an object spin started (pay-to-spin).
- **`ObjectSpinStoppedEvent(Guid ObjectId)`** — an object spin stopped.

Money calls: `GetBalanceAsync`, `GiveAsync(resident, amount, description)`, `GiveToGroupAsync(group, amount, description)`, `PayObjectAsync(objectId, amount, description)`, `PayUploadChargeAsync(amount)`.

---

## 16. Uploads, transfers and assets

- **`AssetUploadCompletedEvent(Guid AssetId, sbyte AssetType, bool Success)`** — legacy `AssetUploadComplete` result for a UUID/TransactionID upload.
- **`AssetUploadUnconfirmedEvent(string Code)`** — a capability upload was not confirmed; **init** `AssetUploadKind Kind`.
- **`XferProgressEvent(ulong XferId, string FileName, long ReceivedBytes)`** — progress for an incoming file transfer.
- **`XferServedEvent(ulong XferId, string FileName, int BytesSent)`** — an outgoing served file finished; every packet was confirmed.
- **`FileDownloadRequestedEvent(string SimFilename, string ViewerFilename)`** — the simulator asked this agent to download a file (`InitiateDownload`); no file is written by the library.
- **`ImageNotFoundEvent(Guid ImageId)`** — the asset service reports the image is missing (`ImageNotInDatabase`).

Upload calls return `UploadedAsset(Guid ItemId, Guid AssetId, AssetUploadKind Kind, int UploadPrice, InventoryItemDetails Item)` or throw `AssetUploadException`; `UploadsClient.UploadTextureAsync`, `UploadSoundAsync`, `UploadAnimationAsync`, `UploadSnapshotAsync`, `UploadAsync(AssetUploadRequest)`, `SendPostcardAsync`.

---

## 17. Profiles, names and display names

- **`ResidentProfileReceivedEvent(ResidentProfile Profile)`** — a modern profile capability/LLSD fetch completed. `ResidentProfile` has `AgentId` plus **init** `ImageId?`, `FirstLifeImageId?`, `PartnerId?`, `About?`, `FirstLifeAbout?`, `MemberSince?`, `HideAge?`, `Online?`, `AllowPublish?`, `Identified?`, `Transacted?`, `CustomerType?`, `Notes`, `CharterMember?`, `Caption?`, `Groups?` (`ResidentProfileGroup(Guid Id, string Name, Guid? ImageId)`).
- **`ResidentProfileUpdateUnconfirmedEvent(string Code)`** — a profile field update failed; **init** `ResidentProfileField Field`, `Guid AgentId`.
- **`LegacyAvatarProfileEvent(LegacyAvatarProfile Profile)`** — `AvatarPropertiesReply` (UDP legacy profile: images, partner, about/first-life text, born-on, profile URL, charter member, flags).
- **`AvatarGroupsEvent(LegacyAvatarGroups Groups)`** — `AvatarGroupsReply` (avatar id, group rows with powers/title/insignia, `ListInProfile`).
- **`AvatarPickReceivedEvent(AvatarPick Pick)`** — one avatar pick reply.
- **`AvatarClassifiedReceivedEvent(AvatarClassified Classified)`** — one avatar classified reply.
- **`AvatarClassifiedsReceivedEvent(Guid TargetId, IReadOnlyList<AvatarClassifiedSummary> Classifieds)`** — classified summary list (`ClassifiedId`, `Name`).
- **`DisplayNameUpdatedEvent(AvatarDisplayNameUpdate Update)`** — a display-name change was observed (`OldDisplayName`, `Name`).
- **`DisplayNameRefreshedEvent(AvatarDisplayName Name)`** — a 409 `SetDisplayName` conflict triggered the name-cache refresh; the refreshed name is supplied.
- **`DisplayNameDiagnosticEvent(string Code, int? HttpStatus = null)`** — display-name service diagnostic.
- **`AgentNamesResolvedEvent(IReadOnlyList<CachedAgentName> Names)`** — one `UUIDNameReply` resolved agent names (`AgentId`, `FirstName`, `LastName`, `FullName`).
- **`GroupNamesResolvedEvent(IReadOnlyList<CachedGroupName> Names)`** — one `UUIDGroupNameReply` resolved group names.

---

## 18. Notifications, alerts, UI requests, mutes and other events

- **`SimulatorAlertEvent(string Message, bool Modal, bool AgentOnly, IReadOnlyList<SimulatorAlertInfo> Information)`** — simulator alert; `Modal` asks for a modal dialog, `AgentOnly` limits it to this agent, `Information` rows are `(Name, ExtraParameters)`.
- **`LoadUrlRequestedEvent(string ObjectName, Guid ObjectId, Guid OwnerId, bool OwnerIsGroup, string Message, string Url)`** — an object/owner asks the viewer to open a URL (`LoadURL`). The library never opens, fetches or validates it; caller performs mute checks.
- **`UrlFloaterRequestedEvent(string Floater, string Url, LlsdXml.Value? Parameters, Guid Invoice)`** — `URLFloater` generic dispatch; open the named floater with the URL.
- **`ClassifiedClickThroughEvent(Guid ClassifiedId, int TeleportClicks, int MapClicks, int ProfileClicks)`** — `classifiedclickthrough` generic dispatch.
- **`ExperienceLogReceivedEvent(Guid PublicId, LlsdXml.Value Entry, string ObjectName, string ParcelName, IReadOnlyList<string> Parameters)`** — `ExperienceEvent` generic dispatch with the LLSD entry and appended object/parcel names.
- **`EventInfoReceivedEvent(DirectoryEventInfo Info)`** — every `EventInfoReply`, including replies nobody awaits (`EventId`, `Creator`, `Name`, `Category`, `Description`, `Date`, `DateUtc`, `Duration`, `Cover`, `Amount`, `SimName`, global position, `EventFlags`).
- **`MuteListEntryUpdatedEvent(ObjectMuteEntry Entry)`** — a mute was added/updated (`Id`, `Name`, `ObjectMuteType Type`, `Flags`).
- **`MuteListAutoRemovedEvent(Guid AgentId, string Reason)`** — the viewer auto-removed a mute because this agent was IM'd, paid, or given an item.
- **`MuteListEntryRemovedEvent(Guid Id)`** — a mute was removed.
- **`MuteListUpdateAvailableEvent(Guid AgentId, string FileName)`** — the simulator offered a mute-list file; the client downloads/parses it automatically.
- **`MuteListCachePreferredEvent(Guid AgentId)`** — the simulator told the viewer to keep using its cached mute list.
- **`MuteListDownloadedEvent(IReadOnlyList<ObjectMuteEntry> Entries)`** — the stored mute list was downloaded and parsed.
- **`MuteListCacheLoadedEvent(IReadOnlyList<ObjectMuteEntry> Entries)`** — `UseCachedMuteList` restored entries from the per-account cache.
- **`MuteListCacheMissingEvent`** — `UseCachedMuteList` arrived but no usable per-account cache exists.
- **`MuteListClearedEvent`** — the server's mute list is empty (`emptymutelist`).

---

## 19. Enums

All enums below are `public`. Members are exact and ordered as declared. Underlying type is `int` unless shown.

### `ConnectionStage` — `LibFopSLop.Client`
`Authenticating`, `LoginAccepted`, `SeedGranted`, `CircuitEstablished`, `RegionHandshakeReceived`, `RegionHandshakeAcknowledged`, `MovementRequested`, `MovementConfirmed`, `RegionEntered`, `Disconnecting`, `Closed`.

### `LogoutOutcome` — `LibFopSLop.Client`
`NotConnected`, `PeerConfirmed`, `TimedOut`, `TransportClosed`.

### `ChatSource : byte` — `LibFopSLop.Client`
`System = 0`, `Agent = 1`, `Object = 2`, `Teleport = 3`, `Unknown = 4`, `Region = 5`.

### `NearbyChatKind : byte` — `LibFopSLop.Client`
`Whisper = 0`, `Normal = 1`, `Shout = 2`, `Debug = 6`, `Region = 7`, `Owner = 8`, `Direct = 9`.

### `ChatAudibility : byte` — `LibFopSLop.Client`
`NotAudible = 255`, `Barely = 0`, `Fully = 1`. (Events are published only for `Fully`.)

### `SceneChange` — `LibFopSLop.Client`
`Added`, `Moved`, `Updated`, `Removed`.

### `InventoryOfferSource` — `LibFopSLop.Client`
`Resident`, `Object`, `GroupNotice`.

### `TeleportMessageKind` — `LibFopSLop.Client`
`Offer`, `Request`, `Declined`, `Accepted`.

### `OutfitInitializationStage` — `LibFopSLop.Client`
`Unavailable`, `AvatarNotObserved`, `CurrentOutfitFetchFailed`, `CurrentOutfitEmpty`, `BakeFailed`, `BakeRejected`, `VersionMismatch`, `BakeAccepted`, `AlreadyCurrent`, `SimulatorConfirmed`, `SimulatorConfirmationTimedOut`.

### `InventoryItemChange` — `LibFopSLop.Client`
`Added`, `Moved`, `Updated`, `LeftScope`.

### `DirectoryQueryKind` — `LibFopSLop.Client`
`People`, `Groups`, `Events`, `Places`, `Classifieds`.

### `AvatarJumpPhase` — `LibFopSLop.Client`
`Inactive`, `Preparing`, `Airborne`, `Landing`.

### `AssetUploadKind` — `LibFopSLop.Client`
`Texture`, `Sound`, `Animation`, `Snapshot`.

### `ResidentProfileField` — `LibFopSLop.Client`
`SecondLifeDescription`, `FirstLifeDescription`, `Notes`, `HideAge`, `AllowPublish`, `SecondLifeImage`, `FirstLifeImage`.

### `ObjectPermissionBits [Flags] : uint` — `LibFopSLop.Client`
`None = 0`, `Transfer = 1u << 13`, `Modify = 1u << 14`, `Copy = 1u << 15`, `Move = 1u << 19`.

### `ObjectDeRezDestination : byte` — `LibFopSLop.Client`
`SaveIntoAgentInventory = 0`, `AcquireToAgentInventory = 1`, `SaveIntoTaskInventory = 2`, `Attachment = 3`, `TakeIntoAgentInventory = 4`, `ForceToGodInventory = 5`, `Trash = 6`, `AttachmentToInventory = 7`, `AttachmentExists = 8`, `ReturnToOwner = 9`, `ReturnToLastOwner = 10`.

### `ScriptPermissions [Flags] : uint` — `LibFopSLop.Client`
`None = 0`, `DebitMoney = 1 << 1`, `TakeControls = 1 << 2`, `RemapControls = 1 << 3`, `TriggerAnimation = 1 << 4`, `Attach = 1 << 5`, `ReleaseOwnership = 1 << 6`, `ChangeLinks = 1 << 7`, `AddRemoveJoints = 1 << 8`, `ChangePermissions = 1 << 9`, `TrackCamera = 1 << 10`, `ControlCamera = 1 << 11`, `Teleport = 1 << 12`, `OverrideAnimations = 1 << 15`, `ForceSit = 1 << 17`, `UseGameControls = 1 << 20`.

`ScriptsClient.SupportedPermissions` is the OR of all listed permission bits.

### `AttachmentPoint : byte` — `LibFopSLop.Client`
`Default = 0`, `Chest = 1`, `Skull = 2`, `LeftShoulder = 3`, `RightShoulder = 4`, `LeftHand = 5`, `RightHand = 6`, `LeftFoot = 7`, `RightFoot = 8`, `Spine = 9`, `Pelvis = 10`, `Mouth = 11`, `Chin = 12`, `LeftEar = 13`, `RightEar = 14`, `LeftEyeball = 15`, `RightEyeball = 16`, `Nose = 17`, `RightUpperArm = 18`, `RightForearm = 19`, `LeftUpperArm = 20`, `LeftForearm = 21`, `RightHip = 22`, `RightUpperLeg = 23`, `RightLowerLeg = 24`, `LeftHip = 25`, `LeftUpperLeg = 26`, `LeftLowerLeg = 27`, `Stomach = 28`, `LeftPec = 29`, `RightPec = 30`, `HudCenter2 = 31`, `HudTopRight = 32`, `HudTop = 33`, `HudTopLeft = 34`, `HudCenter = 35`, `HudBottomLeft = 36`, `HudBottom = 37`, `HudBottomRight = 38`, `Neck = 39`, `AvatarCenter = 40`, `LeftHandRing1 = 41`, `RightHandRing1 = 42`, `TailBase = 43`, `TailTip = 44`, `LeftWing = 45`, `RightWing = 46`, `FaceJaw = 47`, `FaceLeftEar = 48`, `FaceRightEar = 49`, `FaceLeftEye = 50`, `FaceRightEye = 51`, `Tongue = 52`, `Groin = 53`, `LeftHindFoot = 54`, `RightHindFoot = 55`.

### `ObjectMuteType` — `LibFopSLop.Client`
`ByName = 0`, `Agent = 1`, `Object = 2`, `Group = 3`, `External = 4`.

### `NavMeshBuildStatus` — `LibFopSLop.Client`
`Complete`, `Pending`, `Building`, `Repending`.

### `ObjectMediaNavigateOutcome` — `LibFopSLop.Protocol.Http`
`Accepted`, `Bounced` (region denied with error 8002 or transport failed; viewer bounces the face), `Rejected` (other application error; logged only).

### `GridErrorCode` — `LibFopSLop.Protocol.Http`
`InvalidCredentials`, `InvalidStart`, `TransportFailure`, `HttpFailure`, `RedirectNotSupported`, `LoginRejected`, `MfaRequired`, `TermsRequired`, `CriticalMessageRequired`, `UpdateRequired`, `LoginContinuationNotSupported`, `LoginFault`, `InvalidLoginResponse`, `InvalidSeedEndpoint`, `InvalidSeedResponse`, `SeedRejected`, `SeedResponseNotLlsd`, `SeedResponseNotMap`, `SeedResponseInvalidKey`, `SeedResponseMissingValue`, `SeedResponseUnexpectedValue`, `InvalidCapabilityResponse`, `CapabilityNotGranted`, `InvalidUploadEndpoint`, `UploadChargeNotAllowed`, `ResidentSearchRejected`, `ObjectPhysicsRequestRejected`, `ObjectCostRequestRejected`, `ObjectMediaRejected`.

### `ParcelAccessListKind [Flags] : uint` — `LibFopSLop.Client`
`Access = 1 << 0`, `Ban = 1 << 1`, `AllowExperience = 1 << 3`, `BlockExperience = 1 << 4`.

### `ParcelMediaPlaybackMode` — `LibFopSLop.Client`
`Stopped`, `Paused`, `Playing`.

### `SimExtraParamType : ushort` — `LibFopSLop.Protocol.Wire`
`Flexible = 0x10`, `Light = 0x20`, `Sculpt = 0x30`, `LightImage = 0x40`, `ExtendedMesh = 0x70`, `ReflectionProbe = 0x90`.

### `InstantDialog : byte` — `LibFopSLop.Protocol.Wire`
`Direct = 0`, `MessageBox = 1`, `GroupInvitation = 3`, `InventoryOffered = 4`, `InventoryAccepted = 5`, `InventoryDeclined = 6`, `GroupVote = 7`, `GroupMessageDeprecated = 8`, `TaskInventoryOffered = 9`, `TaskInventoryAccepted = 10`, `TaskInventoryDeclined = 11`, `NewUserDefault = 12`, `SessionInvite = 13`, `SessionP2PInvite = 14`, `GroupChatStart = 15`, `SessionConferenceStart = 16`, `SessionMessage = 17`, `SessionLeave = 18`, `ObjectMessage = 19`, `DoNotDisturb = 20`, `ConsoleAndChatHistory = 21`, `TeleportOffer = 22`, `TeleportAccepted = 23`, `TeleportDeclined = 24`, `GodlikeTeleportOffer = 25`, `TeleportRequest = 26`, `GroupElectionDeprecated = 27`, `GotoUrl = 28`, `ObjectAlert = 31`, `GroupNotice = 32`, `GroupNoticeInventoryAccepted = 33`, `GroupNoticeInventoryDeclined = 34`, `GroupNoticeRequested = 37`, `GroupInvitationAccept = 35`, `GroupInvitationDecline = 36`, `FriendshipOffered = 38`, `FriendshipAccepted = 39`, `FriendshipDeclinedDeprecated = 40`, `TypingStart = 41`, `TypingStop = 42`.

### `ObjectFlags [Flags] : uint` — `LibFopSLop.Client` (used by `WorldObjectSnapshot`)
`None = 0`, `Physics = 1`, `CreateSelected = 1 << 1`, `CanModify = 1 << 2`, `CanCopy = 1 << 3`, `HasOwner = 1 << 4`, `OwnedByYou = 1 << 5`, `Scripted = 1 << 6`, `HandlesTouch = 1 << 7`, `CanMove = 1 << 8`, `TakesMoney = 1 << 9`, `Phantom = 1 << 10`, `InventoryEmpty = 1 << 11`, `AffectsNavigation = 1 << 12`, `Character = 1 << 13`, `VolumeDetect = 1 << 14`, `IncludeInSearch = 1 << 15`, `AllowInventoryDrop = 1 << 16`, `CanTransfer = 1 << 17`, `GroupOwned = 1 << 18`, `OwnerModify = 1u << 28`, `Temporary = 1u << 29`.

### `ObjectSaleType : byte` — `LibFopSLop.Client`
`NotForSale = 0`, `Original = 1`, `Copy = 2`, `Contents = 3`.

### `ObjectClickAction : byte` — `LibFopSLop.Client`
`Touch = 0`, `Sit = 1`, `Buy = 2`, `Pay = 3`, `Open = 4`, `Play = 5`, `OpenMedia = 6`, `Zoom = 7`, `Disabled = 8`, `Ignore = 9`.

### `PrimitiveKind` — `LibFopSLop.Client`
`Cube`, `Cylinder`, `Sphere`, `Torus`, `Prism`, `Pyramid`, `Tetrahedron`, `CylinderHemi`, `Cone`, `ConeHemi`, `SphereHemi`, `Tube`, `Ring`.

### `ObjectMaterial : byte` — `LibFopSLop.Client`
`Stone`, `Metal`, `Glass`, `Wood`, `Flesh`, `Plastic`, `Rubber`, `Light`.

---

## 20. Selected payload types

These are the values nested inside events. Fields listed are exact public constructor parameters; `init` members are noted.

### Scene and objects

```csharp
// LibFopSLop.Client
public sealed record SceneEntity(Guid Id, ulong RegionHandle, uint LocalId, uint ParentLocalId, Vector3? Position)
{
    public IReadOnlyDictionary<string, string>? NameValues { get; init; }
    public IReadOnlyCollection<string>? ReadOnlyNameValues { get; init; }
}
// Position is region-local for unparented entities, parent-relative otherwise, null when not decoded.

public sealed record WorldObjectSnapshot(
    Guid Id, ulong RegionHandle, uint LocalId, uint ParentLocalId, Vector3? Position,
    Quaternion? Rotation, Vector3? Scale, ObjectFlags Flags, ObjectProperties? Properties)
{
    public ObjectMaterial? Material { get; init; }
    public byte? MaterialFlags { get; init; }
    public string? Text { get; init; }                 // llSetText hover text
    public string? MediaUrl { get; init; }
    public Guid AttachedSoundId { get; init; }
    public Guid AttachedSoundOwnerId { get; init; }
    public float AttachedSoundGain { get; init; }
    public byte AttachedSoundFlags { get; init; }
    public float AttachedSoundRadius { get; init; }
    public byte? Pcode { get; init; }
    public ReadOnlyMemory<byte> GenericData { get; init; }
    public int? LinksetPrimCount { get; init; }
    public byte[]? TextColor { get; init; }
    public Vector3? Velocity { get; init; }
    public Vector3? Acceleration { get; init; }
    public Vector3? AngularVelocity { get; init; }
    public ObjectClickAction? ClickAction { get; init; }
    public PrimitiveKind? Kind { get; init; }
    public byte? AttachmentState { get; init; }
    public IReadOnlyDictionary<string, string>? NameValues { get; init; }
    public IReadOnlyCollection<string>? ReadOnlyNameValues { get; init; }
    public byte[]? TextureEntry { get; init; }
    public ObjectShapeParameters? Shape { get; init; }
    public SimExtraParams? ExtraParams { get; init; }
}

public sealed record ObjectSale(ObjectSaleType Type, int Price);
public sealed record ObjectSurface(Guid ObjectId, int Face, Guid TextureId, int FaceCount);
public sealed record ObjectSurfaceFace(
    Guid TextureId, byte Red, byte Green, byte Blue, byte Alpha,
    float ScaleS, float ScaleT, short OffsetS, short OffsetT, short Rotation,
    byte BumpShinyFullbright, byte MediaFlags, byte Glow, Guid MaterialId)
{
    public byte Bumpmap { get; }  public bool Fullbright { get; }  public byte Shiny { get; }
    public bool Media { get; }    public byte TexGen { get; }
}
public sealed record ObjectPhysicsSnapshot(Guid ObjectId, ObjectPhysicsShapeType ShapeType,
    float? Density, float? Friction, float? Restitution, float? GravityMultiplier);
public sealed record ObjectPropertiesFamily(
    Guid ObjectId, Guid OwnerId, Guid GroupId,
    uint BaseMask, uint OwnerMask, uint GroupMask, uint EveryoneMask, uint NextOwnerMask,
    int OwnershipCost, byte SaleType, int SalePrice, uint Category,
    Guid LastOwnerId, string Name, string Description)
{
    public uint RequestFlags { get; init; }
}
public sealed record ObjectAnimationState(Guid ObjectId, IReadOnlyDictionary<Guid, int> Animations);
public sealed record CameraProperty(int Type, float Value);
public sealed record ObjectMaterialFaceOverride(int Face, IReadOnlyList<Guid> Textures,
    IReadOnlyList<double> BaseColor, IReadOnlyList<double> EmissiveColor,
    double? MetallicFactor, double? RoughnessFactor)
{
    public int? AlphaMode { get; init; }
    public double? AlphaCutoff { get; init; }
    public bool? DoubleSided { get; init; }
    public IReadOnlyList<ObjectTextureTransformOverride> TextureTransforms { get; init; }
        = Array.Empty<ObjectTextureTransformOverride>();
}
public sealed record ObjectTextureTransformOverride(IReadOnlyList<double> Offset,
    IReadOnlyList<double> Scale, double? Rotation);
```

`ObjectPhysicsShapeType : byte`: `Primitive = 0`, `None = 1`, `ConvexHull = 2`.

### Appearance and animation

```csharp
// LibFopSLop.Client
public sealed record AvatarAttachment(Guid ObjectId, byte AttachmentPoint)
{
    // Historical alias; the appearance id is the attachment object, not an inventory item.
    public Guid ItemId => ObjectId;
}
public sealed record SelfAppearance(int AppearanceVersion, int CofVersion, uint Flags,
    Vector3? HoverHeight, IReadOnlyList<AvatarAttachment> Attachments);
public sealed record AvatarAnimationSignal(Guid Id, int Sequence, Guid? SourceObjectId);
public sealed record AvatarAnimationState(Guid AvatarId, uint PacketSequence,
    IReadOnlyList<AvatarAnimationSignal> Animations);

// LibFopSLop.Protocol.Wire
public readonly record struct SimSelfAppearance(int AppearanceVersion, int CofVersion, uint Flags,
    Vector3? HoverHeight, IReadOnlyList<SimAvatarAttachment> Attachments);
```

### Chat, friends and groups

```csharp
// LibFopSLop.Client
public sealed record ConferenceHistoryEntry(Guid FromId, string From, string Text, int Time);
public sealed record ChatSessionParticipant(Guid AgentId, bool InSession, bool? IsModerator, bool? MutedText);
public sealed record Buddy(Guid AgentId, bool Online, uint RightsTo, uint RightsFrom);
public sealed record GroupAccountSummary(Guid GroupId, Guid RequestId, int IntervalDays, int CurrentInterval,
    string StartDate, int Balance, int TotalCredits, int TotalDebits, int ObjectTaxCurrent, int LightTaxCurrent,
    int LandTaxCurrent, int GroupTaxCurrent, int ParcelDirectoryFeeCurrent, int ObjectTaxEstimate,
    int LightTaxEstimate, int LandTaxEstimate, int GroupTaxEstimate, int ParcelDirectoryFeeEstimate,
    int NonExemptMembers, string LastTaxDate, string TaxDate) { public Guid AgentId { get; init; } }
public sealed record GroupAccountDetails(Guid GroupId, Guid RequestId, int IntervalDays, int CurrentInterval,
    string StartDate, IReadOnlyList<GroupAccountDetail> Rows, int Total) { public Guid AgentId { get; init; } }
public sealed record GroupAccountTransactions(Guid GroupId, Guid RequestId, int IntervalDays, int CurrentInterval,
    string StartDate, IReadOnlyList<GroupAccountTransaction> Rows) { public Guid AgentId { get; init; } }

// LibFopSLop.Protocol.Wire
public sealed record GroupNoticeSummary(Guid Id, DateTimeOffset SentAt, string SenderName,
    string Subject, bool HasAttachment, byte AssetType);
```

### Inventory

```csharp
// LibFopSLop.Client
public sealed record InventoryItem(Guid Id, Guid ParentId, string Name, string Description,
    int? AssetType, int? InventoryType, int? Flags, Guid? ThumbnailId = null, bool Favorite = false);
public sealed record InventoryFolder(Guid Id, Guid ParentId, string Name, int PreferredType,
    int? Version, Guid? ThumbnailId = null, bool Favorite = false);
public sealed record InventoryContents(InventoryFolder Folder, IReadOnlyList<InventoryFolder> Folders,
    IReadOnlyList<InventoryItem> Items, IReadOnlyList<InventoryLink> Links);
public sealed record InventoryItemDetails(
    InventoryItem Item, Guid? AssetId, Guid? CreatorId, Guid? OwnerId, Guid? LastOwnerId, Guid? GroupId,
    uint? BaseMask, uint? OwnerMask, uint? GroupMask, uint? EveryoneMask, uint? NextOwnerMask,
    bool? IsGroupOwned, string? SaleType, int? SalePrice, DateTimeOffset? CreatedAt, Guid? ThumbnailId,
    string? AssetTypeName, string? InventoryTypeName);
public sealed record InventoryMovedItem(Guid ItemId, Guid FolderId, string NewName);
public sealed record InventoryAisDelta(IReadOnlyList<Guid> RemovedIds, IReadOnlyList<Guid> CreatedItemIds,
    IReadOnlyList<Guid> CreatedCategoryIds, IReadOnlyDictionary<Guid, int> UpdatedCategoryVersions)
{ public bool IsEmpty { get; } }
public sealed record ObjectInventoryItem(InventoryItemDetails Details, bool? Running, bool? Faulted, string? Runtime);
public sealed record ObjectInventorySnapshot(Guid ObjectId, short Serial, IReadOnlyList<ObjectInventoryItem> Items);
public sealed record ObjectNotecard(Guid ObjectId, Guid ItemId, Guid AssetId, string Text, int PacketCount)
{ public IReadOnlyList<NotecardEmbeddedItem> Items { get; init; } }
public sealed record ObjectScriptSource(Guid ObjectId, Guid ItemId, Guid AssetId, string Source, int PacketCount);
public sealed record ObjectScriptState(Guid ObjectId, Guid ItemId, bool Running, bool? Mono, bool? Luau, bool? LuauLanguage);
public sealed record ObjectScriptCompilationResult(Guid ObjectId, Guid ItemId, Guid AssetId, bool Compiled,
    IReadOnlyList<string> Errors, ObjectScriptState? State);
public sealed record ObjectScriptInsertionResult(Guid ObjectId, Guid SourceItemId, ObjectInventoryItem Item,
    Guid AssetId, ObjectScriptState State);
public sealed record PersonalScriptSource(Guid ItemId, Guid AssetId, string Source, int PacketCount);
public sealed record PersonalScriptCompilationResult(Guid ItemId, Guid UploadedAssetId, bool Compiled,
    IReadOnlyList<string> Errors);

// LibFopSLop.Protocol.Http
public sealed record TaskScriptUploadResult(Guid AssetId, bool Compiled, IReadOnlyList<string> Errors);
```

### Money, uploads, profiles and regions

```csharp
// LibFopSLop.Client
public sealed record MoneyTransaction(int Type, Guid SourceId, bool SourceIsGroup, Guid DestinationId,
    bool DestinationIsGroup, int Amount, string ItemDescription);
public sealed record MoneyBalance(Guid AgentId, uint PacketSequence, Guid TransactionId, bool Success,
    int Amount, int LandCredit, int LandCommitted, string Description, MoneyTransaction? Transaction);
public sealed record AssetUploadRequest(AssetUploadKind Kind, ReadOnlyMemory<byte> Data)
{
    public Guid? FolderId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public AssetUploadPermissions Permissions { get; init; } = AssetUploadPermissions.Default;
    public int? ExpectedUploadCost { get; init; }
}
public sealed record AssetUploadPermissions(int EveryoneMask, int GroupMask, int NextOwnerMask)
{ public static AssetUploadPermissions Default { get; } } // (0, 0, 0x00082000)
public sealed record UploadedAsset(Guid ItemId, Guid AssetId, AssetUploadKind Kind, int UploadPrice,
    InventoryItemDetails Item);
public sealed record ResidentProfileGroup(Guid Id, string Name, Guid? ImageId);
public sealed record ResidentProfile(Guid AgentId)
{
    public Guid? ImageId { get; init; }
    public Guid? FirstLifeImageId { get; init; }
    public Guid? PartnerId { get; init; }
    public string? About { get; init; }
    public string? FirstLifeAbout { get; init; }
    public DateTimeOffset? MemberSince { get; init; }
    public bool? HideAge { get; init; }
    public bool? Online { get; init; }
    public bool? AllowPublish { get; init; }
    public bool? Identified { get; init; }
    public bool? Transacted { get; init; }
    public string? CustomerType { get; init; }
    public string Notes { get; init; } = string.Empty;
    public int? CharterMember { get; init; }
    public string? Caption { get; init; }
    public IReadOnlyList<ResidentProfileGroup>? Groups { get; init; }
}
public sealed record LegacyAvatarProfile(Guid AvatarId, Guid ImageId, Guid FirstLifeImageId, Guid PartnerId,
    string AboutText, string FirstLifeAboutText, string BornOn, string ProfileUrl,
    byte CharterMemberIndex, string CharterMemberText, uint Flags);
public sealed record LegacyAvatarGroup(ulong GroupPowers, bool AcceptNotices, string GroupTitle,
    Guid GroupId, string GroupName, Guid GroupInsigniaId);
public sealed record LegacyAvatarGroups(Guid AvatarId, IReadOnlyList<LegacyAvatarGroup> Groups, bool ListInProfile);
public sealed record AvatarClassifiedSummary(Guid ClassifiedId, string Name);
public sealed record AvatarPick(Guid PickId, Guid CreatorId, Guid ParcelId, string Name, string Description,
    Guid SnapshotId, string User, string OriginalName, string SimName,
    double PositionX, double PositionY, double PositionZ, int SortOrder, bool Enabled, bool TopPick);
public sealed record AvatarClassified(Guid ClassifiedId, Guid CreatorId, uint CreationDate, uint ExpirationDate,
    uint Category, string Name, string Description, Guid ParcelId, uint ParentEstate, Guid SnapshotId,
    string SimName, double PositionX, double PositionY, double PositionZ, string ParcelName, byte Flags,
    int PriceForListing);
public sealed record CachedAgentName(Guid AgentId, string FirstName, string LastName) { public string FullName { get; } }
public sealed record CachedGroupName(Guid GroupId, string Name);
public sealed record EstateCovenant(Guid CovenantId, uint CovenantTimestamp, string EstateName, Guid EstateOwnerId)
{ public bool HasCovenant { get; } }
public sealed record EstateInfo(string Name, Guid OwnerId, uint EstateId, uint Flags, float SunHour,
    uint ParentEstateId, Guid CovenantId, long CovenantTimestamp, bool SendToAgentOnly, string AbuseEmail);
public sealed record RegionEconomy(int ObjectCapacity, int ObjectCount, int PriceUpload, int PriceGroupCreate,
    int TeleportMinPrice, float TeleportPriceExponent, float EnergyEfficiency, int PriceRentLight,
    float PriceObjectRent, float PriceObjectScaleFactor, int PriceParcelRent, int PriceParcelClaim,
    float PriceParcelClaimFactor, int PriceObjectClaim, int PricePublicObjectDecay, int PricePublicObjectDelete,
    int PriceEnergyUnit);
public sealed record RegionTelehub(Guid ObjectId, string Name, Vector3 Position, Quaternion Rotation,
    IReadOnlyList<Vector3> SpawnPoints);
public sealed record NavMeshStatus(Guid RegionId, uint Version, NavMeshBuildStatus Status);
public sealed record HomeLocationState(ulong RegionHandle, Vector3 Position);
public sealed record MapItem(uint X, uint Y, Guid Id, int Extra, int Extra2, string Name);
public sealed record MapRegion(ushort X, ushort Y, string Name, byte Access, uint Flags, byte WaterHeight,
    byte Agents, Guid ImageId) { public ulong RegionHandle { get; } public bool Exists { get; } }
public sealed record ObjectMuteEntry(Guid Id, string Name, ObjectMuteType Type, uint Flags);
public sealed record SimulatorAlertInfo(string Name, string ExtraParameters);

// LibFopSLop.Protocol.Wire
public sealed record SimParcelDwell(int LocalId, Guid ParcelId, float Dwell);
public sealed record SimPlaceRow(Guid OwnerId, string Name, string Description, int ActualArea, int BillableArea,
    byte Flags, float GlobalX, float GlobalY, float GlobalZ, string SimName, Guid SnapshotId, float Dwell,
    int Price);
public sealed record ParcelInfo(Guid ParcelId, Guid OwnerId, string Name, string Description, int ActualArea,
    int BillableArea, byte Flags, Vector3 GlobalPosition, string SimName, Guid SnapshotId, float Dwell,
    int SalePrice, int AuctionId);
public sealed record ParcelAccessEntry(Guid Id, int Time, uint Flags);
public sealed record ParcelObjectOwner(Guid OwnerId, bool IsGroupOwned, int Count, bool Online);
public sealed record ParcelMediaState(string Url, Guid MediaId, byte AutoScale, string MediaType,
    string Description, int Width, int Height, byte Loop);
public sealed record ParcelMediaPlaybackState(ParcelMediaPlaybackMode Mode, string Url, int LocalId,
    float Position, byte Loop);
public sealed record SimCollision(Guid Victim, Guid Perpetrator, uint Time, float Magnitude, byte CollisionType);
public sealed record CoarseLocations(int YouIndex, int PreyIndex, IReadOnlyList<CoarseAvatarLocation> Avatars)
{
    public CoarseAvatarLocation? Prey { get; init; }
    public ulong RegionHandle { get; init; }
    public (double X, double Y, double Z)? PreyGlobalPosition { get; }
    public bool IsEmpty { get; }
}
public sealed record SimStats(uint RegionX, uint RegionY, uint RegionFlags, uint ObjectCapacity,
    IReadOnlyDictionary<uint, float> Stats, int? Pid, ulong? RegionFlagsExtended);
public sealed record SimWorldTime(ulong UsecSinceStart, uint SecPerDay, uint SecPerYear, Vector3 SunDirection,
    float SunPhase, Vector3 SunAngularVelocity);
public sealed record SimEstateOwnerMessage(Guid AgentId, Guid SessionId, Guid TransactionId, string Method,
    Guid Invoice, IReadOnlyList<string> Parameters);

// LibFopSLop.Protocol.Http
public sealed record OfflineMessage(Guid FromAgentId, Guid ToAgentId, string FromAgentName, string Message,
    int Dialog, uint Timestamp, int Offline, bool FromGroup, Guid TransactionId, Guid AssetId, Guid RegionId,
    Vector3 Position, int ParentEstateId, int BinaryBucketLength)
{
    public ReadOnlyMemory<byte> BinaryBucket { get; init; }
    public LlsdXml.Value? Metadata { get; init; }
    public Guid SessionId { get; init; }
}
public sealed record AvatarDisplayName(Guid AgentId, string Username, string DisplayName,
    DateTimeOffset? NextUpdate);
public sealed record AvatarDisplayNameUpdate(string OldDisplayName, AvatarDisplayName Name);
public sealed record SimulatorQueueMessage(string Name, LlsdXml.Value Body);
public sealed record ObjectMedia(Guid ObjectId, int Version, IReadOnlyList<ObjectMediaEntry> Faces);
```

### Large parcel and environment payloads

```csharp
// LibFopSLop.Protocol.Wire
public sealed record SimParcelProperties(
    int RequestResult, int SequenceId, int LocalId, Guid OwnerId, bool IsGroupOwned, Guid GroupId,
    int Area, uint ParcelFlags, int SalePrice, string Name, string Description, string MusicUrl,
    string MediaUrl, Guid MediaId, int PassPrice, float PassHours, byte Category, int ClaimPrice,
    int RentPrice, int OtherCleanTime, int MaxPrims, int TotalPrims, int OwnerPrims, int GroupPrims,
    int OtherPrims, float PrimBonus, byte LandingType, bool RegionPushOverride, bool DenyAnonymous,
    bool DenyIdentified, bool DenyTransacted, bool AllowAccessOverride, byte Status)
{
    public string MediaType { get; init; } = string.Empty;
    public string MediaDescription { get; init; } = string.Empty;
    public byte MediaAutoScale { get; init; }
    public int MediaWidth { get; init; }
    public int MediaHeight { get; init; }
    public byte MediaLoop { get; init; }
    public string? MediaCurrentUrl { get; init; }
    public bool? MediaAllowNavigate { get; init; }
    public bool? MediaPreventCameraZoom { get; init; }
    public float? MediaUrlTimeout { get; init; }
    public bool? SeeAvs { get; init; }
    public bool? AllowAnyAvSounds { get; init; }
    public bool? AllowGroupAvSounds { get; init; }
    public bool HasNewParcelLimitData { get; init; }
    public bool SnapSelection { get; init; }
    public int SelfCount { get; init; }
    public int OtherCount { get; init; }
    public int PublicCount { get; init; }
    public uint AuctionId { get; init; }
    public int ClaimDate { get; init; }
    public Vector3 AabbMin { get; init; }
    public Vector3 AabbMax { get; init; }
    public byte[] Bitmap { get; init; } = [];
    public int SimWideMaxPrims { get; init; }
    public int SimWideTotalPrims { get; init; }
    public int SelectedPrims { get; init; }
    public Guid AuthBuyerId { get; init; }
    public Guid SnapshotId { get; init; }
    public Vector3 UserLocation { get; init; }
    public Vector3 UserLookAt { get; init; }
    public bool RegionDenyAgeUnverified { get; init; }
    public int ParcelEnvironmentVersion { get; init; }
    public bool RegionAllowEnvironmentOverride { get; init; }
    // Computed from ParcelFlags: AllowsFly, AllowsOtherScripts, AllowsGroupScripts, AllowsCreateObjects,
    // AllowsGroupObjects, AllowsVoiceChat, RestrictsPushObject, SoundLocal, UsesAccessList, UsesBanList,
    // UsesPassList, ForSale, AllowsTerraform, AllowsDeedToGroup; ContainsPosition(Vector3).
}

// LibFopSLop.Protocol.Http
public sealed record EnvironmentSettings
{
    public string? Name { get; init; }
    public Guid? AssetId { get; init; }
    public int EnvironmentVersion { get; init; }
    public bool IsDefault { get; init; }
    public Guid? RegionId { get; init; }
    public int? ParcelId { get; init; }
    public double DayLength { get; init; }
    public double DayOffset { get; init; }
    public Guid? DayAssetId { get; init; }
    public string? DayName { get; init; }
    public int DayHash { get; init; }
    public IReadOnlyList<string> DayNames { get; init; } = Array.Empty<string>();
    public int Flags { get; init; }
    public IReadOnlyList<double> TrackAltitudes { get; init; } = Array.Empty<double>();
    public IReadOnlyList<EnvironmentTrack> Tracks { get; init; } = Array.Empty<EnvironmentTrack>();
    public int FrameCount { get; init; }
}
```

---

## 21. GUI-relevant caveats

1. **Nearby chat loses data before the event.** Only `ChatAudibility.Fully` utterances are published; `Barely`/`NotAudible` rows are dropped. Muted agents/objects are filtered (except legacy Linden names). The event has no chat channel and no session/IM id.
2. **Typed subscriptions fail loudly on lag.** Use `Subscribe<T>` for GUI event feeds; `ReadEventsAsync` drops oldest when its 512-entry buffer overflows.
3. **Dialog/permission prompts are transient and filtered.** They expire after 2 minutes, cap at 64 pending, and are not raised for muted objects/owners. Dialogs from the same object/channel stack; permission prompts supersede the older prompt for the same object/item. Resync with `Scripts.PendingDialogs`/`PendingPermissions`. Closed events are the only reliable signal to remove a prompt.
4. **Offer events can be missed if nobody subscribed.** They are not replayed; pending offers are internal (`RespondToOfferAsync` requires the offer to still be pending for online friendship/inventory). Persisted offline offers can be answered through the offline-specific APIs.
5. **Several `*RequestedEvent` names are not prompts.** `ObjectTouchRequestedEvent`, `ObjectDeRezRequestedEvent`, `ObjectHistoryRequestedEvent`, `ScriptControlReleaseRequestedEvent`, and `ScriptPermissionRevocationRequestedEvent` confirm requests this client just made.
6. **`SimulatorEvent` is opt-in.** Construct with `receiveSimulatorEvents: true` to receive raw EventQueue messages; otherwise only typed events are raised.
7. **Names are not joined for you.** `AvatarChangedEvent` carries `SceneEntity.NameValues` (FirstName/LastName for avatars when the simulator supplies them); `AgentNamesResolvedEvent` resolves ids explicitly. Nearby chat and IMs carry sender names; group chats carry `SenderName`.
8. **Appearance uses two different payload types.** Self appearance is `SelfAppearance`; other avatars use `LibFopSLop.Protocol.Wire.SimSelfAppearance`. Do not assume they are interchangeable.
9. **Inventory offers differ by source.** Resident offers deliver the item before the event (`ItemId` set) and acceptance moves it; object/group-notice offers require acceptance before delivery and respond with legacy IM dialogs.
10. **Group invitation acceptance of paid invitations is unsupported**, and an offline invitation must be answered with its `PendingId`/`GroupId` exactly as the event supplies.
11. **`DirectoryEvent`** (`Guid OwnerId, string Name, uint EventId, string Date, uint UnixTime, uint EventFlags, uint Status`) is a directory result row, **not** a `ClientEvent`; it is returned by directory query APIs.
12. **P2P voice invitations are not surfaced.** `ChatClient.StartP2PVoiceAsync` can start a p2p voice session and `InstantDialog.SessionP2PInvite = 14` exists on the wire, but the incoming-IM pipeline does not handle that dialog, so no typed event is raised for an incoming p2p voice invitation. Text-conference invitations (`SessionInvite`/`SessionConferenceStart`) are surfaced as `ConferenceInvitationEvent`.
