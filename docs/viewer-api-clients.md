# Viewer API Reference - LibFopSLop.Client

Exact public surface of the feature clients the Avalonia GUI calls. Signatures are copied from source. The `async` implementation modifier is omitted where present in source; return types are as declared. `Vector3`/`Quaternion` mean `System.Numerics.Vector3`/`System.Numerics.Quaternion`.

## Namespaces

| Alias used below | Actual namespace | Contains |
|---|---|---|
| `Client` (implicit) | `LibFopSLop.Client` | all `*Client` classes, client events, client enums/records |
| `Wire` | `LibFopSLop.Protocol.Wire` | `GroupProfile`, `GroupSettings`, `GroupMember` side types, `SimParcelProperties`, `SimRegionInfo`, `SimRegionHandshake`, `TouchSurfaceInfo`, sound records, `SimGroupRole`, etc. |
| `Http` | `LibFopSLop.Protocol.Http` | `AgentProfileDocument`, `ResidentSearchResult`, `AvatarDisplayName`, `OfflineMessage`, `PersistentChat*`, `ExperienceRow`, `EnvironmentSettings`, `ViewerBenefits`, `Marketplace*`, `ObjectMedia*`, `GridException`, capability response types |
| `Protocol` | `LibFopSLop.Protocol` | `LlsdXml.Value`, `GestureFile`, `MaterialAsset` |

Every method/property on a client calls `GetConnectedSession()` internally and throws `InvalidOperationException("This operation requires a connected session.")` when the client is not connected (or is disposing). `ObjectDisposedException` is thrown after `DisposeAsync`.

Error object: `LibFopSLop.Protocol.Http.GridException` with `GridErrorCode Code`, `int? HttpStatus`, `HttpRequestError? RequestError`, `string? ServerMessage`, `string? ServerLabel`. Feature-specific exceptions expose a `string Code`: `ObjectException` (also `Guid? ObjectId`, `string? Detail`), `GroupException`, `ParcelException`, `MoneyException`, `RegionException`, `AvatarPropertiesException`, `ScriptDialogException`, `ScriptPermissionException`, `AssetUploadException` (`Detail`), `ObjectMaterialException` (`Detail`), `MapException`, `ConnectionException` (`ConnectionStage Stage`, `string Code`), `RegionDiagnosticsException`, `MuteListException`, `AnimationException`, `ConferenceException` (`Detail`).

---

# 1. SecondLifeClient - connection and event plumbing

Source: `LibFopSLop.Client/SecondLifeClient.cs`

## Constructors

```csharp
public SecondLifeClient(bool receiveNearbyChat = true)
public SecondLifeClient(bool receiveNearbyChat, bool enableDisplayNames, bool receiveSimulatorEvents = false,
    IEnumerable<string>? additionalCapabilities = null, IAgentPreferencesStore? agentPreferencesStore = null)
```

- `enableDisplayNames` is required for `NamesClient.GetOwnAsync` / `SetOwnAsync`; those throw `InvalidOperationException("Display names are not enabled.")` otherwise.
- `receiveSimulatorEvents` enables raw simulator EventQueueGet delivery; `additionalCapabilities` requests extra capability names.

## Properties (all client facets)

```csharp
public AppearanceClient Appearance { get; }
public AnimationsClient Animations { get; }
public MapClient Map { get; }
public MoneyClient Money { get; }
public AvatarClient Avatar { get; }
public CapabilitiesClient Capabilities { get; }
public FeaturesClient Features { get; }
public ChatClient Chat { get; }
public FriendsClient Friends { get; }
public GestureClient Gestures { get; }
public GroupsClient Groups { get; }
public InventoryClient Inventory { get; }
public MovementClient Movement { get; }
public NamesClient Names { get; }
public ObjectsClient Objects { get; }
public ScriptsClient Scripts { get; }
public SoundClient Sounds { get; }
public ViewerEffectsClient Effects { get; }
public TeleportClient Teleport { get; }
public UploadsClient Uploads { get; }
public DiagnosticsClient Diagnostics { get; }
public ParcelClient Parcels { get; }
public EnvironmentClient Environment { get; }
public RegionsClient Regions { get; }
public CameraClient Camera { get; }
public AgentClient Agent { get; }
public DirectoryClient Directory { get; }
public CallingCardsClient CallingCards { get; }
public ExperiencesClient Experiences { get; }
public XferClient Xfers { get; }
public MarketplaceClient Marketplace { get; }

public bool AutoAcceptConferenceInvitations { get; set; }   // auto-accept text-conference invites from non-muted senders
public bool AutoFetchConferenceHistory { get; set; }       // auto-fetch conference history when a session starts
public int MaximumNeighborRegions { get; set; }            // neighbouring simulator circuits kept open (0-32; default 8)
```

`MaximumNeighborRegions` is applied when a session starts and can be changed live. Lowering the
limit closes the farthest circuits first; raising it reopens simulators that were announced while
the limit was lower. The viewer defaults its own setting to zero so neighbouring circuits are
opt-in.

The constructor's `receiveNearbyChat` (default true) controls whether nearby-chat events are delivered.

There is **no public `IsConnected`, `AgentId`, `AgentName`, `CurrentRegion`, or event-stream backlog property**. Track `ConnectionEvent` / `RegionEnteredEvent`, and read `Avatar.Id`, `Regions.Current`, `Avatar.Location`.

## Connection and events

| Signature | Purpose |
|---|---|
| `public Task ConnectAsync(string username, string password, string start = "last", CancellationToken cancellationToken = default)` | Password login; completes only after initial region entry. `start` is `last`, `home`, a region name, or `Region/X/Y[/Z]`. |
| `public Task ConnectAsync(string username, LoginCredential credential, string start = "last", CancellationToken cancellationToken = default)` | Login with precomputed `Http.LoginCredential` (`FromPassword`, `FromUtf8Password`, `FromDigest`, `ExportDigest`). |
| `public Task<LogoutOutcome> DisconnectAsync(CancellationToken cancellationToken = default)` | Initiates logout; cancellation stops waiting, not cleanup. |
| `public IAsyncEnumerable<ClientEvent> ReadEventsAsync(CancellationToken cancellationToken = default)` | Single-consumer legacy stream; oldest buffered events may be dropped. |
| `public EventSubscription<T> Subscribe<T>(int capacity = 512) where T : ClientEvent` | Independent typed subscription starting now; slow subscriber terminates with `InvalidOperationException`. Dispose the subscription. |
| `public ValueTask DisposeAsync()` | Logout, closes transports, completes event stream. |

`EventSubscription<T>` (`Client`, `EventSubscription.cs`): `IAsyncEnumerable<T> ReadAllAsync(CancellationToken cancellationToken = default)`, `void Dispose()`.

## Connection enums / events (`Client`)

```csharp
public enum ConnectionStage { Authenticating, LoginAccepted, SeedGranted, CircuitEstablished,
    RegionHandshakeReceived, RegionHandshakeAcknowledged, MovementRequested, MovementConfirmed,
    RegionEntered, Disconnecting, Closed }
public enum LogoutOutcome { NotConnected, PeerConfirmed, TimedOut, TransportClosed }
```

- `ConnectionEvent(ConnectionStage Stage)`
- `RegionEnteredEvent(string Name, ulong RegionHandle)` + `ulong Flags`, `bool ScriptExecutionDisabled`
- `ConnectionFailureEvent(ConnectionStage Stage, string Code)` + `int? HttpStatus`, `HttpRequestError? HttpRequestError`, `SocketError? SocketError`, `CircuitObservations? Circuit`
- `LogoutReplyReceivedEvent(Guid AgentId, Guid SessionId, bool CredentialsMatched, IReadOnlyList<Guid> ItemIds)`
- `LogoutEvent(LogoutOutcome Outcome)` + `CircuitObservations? Circuit`
- `SimulatorAlertEvent(string Message, bool Modal, bool AgentOnly, IReadOnlyList<SimulatorAlertInfo> Information)`
- `SimulatorKickEvent(string Reason)`
- `SimulatorErrorEvent(int Code, string Token, Guid Id, string System, string Message, byte[] Data)`
- `AssetUploadCompletedEvent(Guid AssetId, sbyte AssetType, bool Success)`
- `SimulatorEvent(SimulatorQueueMessage Message)`, `CapabilitiesGrantedEvent(IReadOnlyList<string> Names)`, `CapabilitiesRefreshedEvent(IReadOnlyList<string> Names)`, `CapabilityRefreshFailedEvent(string Code, int? HttpStatus = null)`, `EventQueueDiagnosticEvent(string Code, int? HttpStatus = null, HttpRequestError? RequestError = null, int? Count = null)`

`ConnectionFailureEvent`, `LogoutEvent`, `SimulatorAlertEvent`, `SimulatorKickEvent`, `SimulatorErrorEvent` are essential for login/logout UI.

---

# 2. ChatClient

Source: `LibFopSLop.Client/ChatClient.cs`

## Methods

| Signature | Purpose |
|---|---|
| `public Task<IReadOnlyList<OfflineMessage>> FetchOfflineMessagesAsync(CancellationToken cancellationToken = default)` | Reads pending offline messages through `ReadOfflineMsgs`; reading marks them delivered (call once). |
| `public Task<OfflineMessageRetrieval> RetrieveOfflineMessagesAsync(bool allowLegacyFallback = true, CancellationToken cancellationToken = default)` | Viewer-equivalent retrieval: capability when granted, else legacy UDP; first call per session does work. |
| `public Task RequestLegacyOfflineMessagesAsync(CancellationToken cancellationToken = default)` | Sends legacy `RetrieveInstantMessages`; messages arrive as events. |
| `public Task RequestOfflineMessagesAsync(CancellationToken cancellationToken = default)` | Legacy UDP offline-message request; results are events only, no end batch. |
| `public void Mute(Guid id)` | Local-only text suppression for a resident/object (not the grid mute list). |
| `public void Unmute(Guid id)` | Removes the local filter. |
| `public bool IsMuted(Guid id)` | Local filter test. |
| `public Task<ObjectMuteEntry> AddServerMuteAsync(Guid id, string name, ObjectMuteType type = ObjectMuteType.Agent, uint flags = 0, CancellationToken cancellationToken = default)` | Persists a grid mute; `ByName` allows empty id, other types require a non-empty id. |
| `public Task RemoveServerMuteFlagsAsync(ObjectMuteEntry entry, uint flags, CancellationToken cancellationToken = default)` | Partial unmute: grants back flags, removes entry when all channels allowed. |
| `public Task RemoveServerMuteAsync(Guid id, string name, CancellationToken cancellationToken = default)` | Removes a server mute applied by this client and stops local filtering. |
| `public Task RemoveServerMuteByNameAsync(string name, CancellationToken cancellationToken = default)` | Removes a legacy by-name mute using a null object id. |
| `public IReadOnlyList<ObjectMuteEntry> AppliedServerMutes { get; }` | Server mutes this client applied this session. |
| `public IReadOnlyList<ObjectMuteEntry> ServerMutes { get; }` | Last stored mute list downloaded from the simulator. |
| `public bool HasLoadedServerMuteList { get; }` | True once the startup mute request was answered. |
| `public Task RequestServerMuteListAsync(uint muteCrc = 0, CancellationToken cancellationToken = default)` | Requests the stored mute list; zero CRC forces the file. |
| `public Task RequestServerMuteListAsync(CancellationToken cancellationToken)` | Same using this account's cache CRC. |
| `public Task<IReadOnlyList<ObjectMuteEntry>> DownloadServerMutesAsync(string fileName, CancellationToken cancellationToken = default)` | Downloads and parses the mute-list file. |
| `public Task<IReadOnlyList<PersistentChatConversation>> GetPersistentConversationsAsync(CancellationToken cancellationToken = default)` | Lists persistent-chat conversations (direct, group, ad-hoc). |
| `public Task<PersistentChatPage> GetPersistentHistoryAsync(Guid residentId, string? beforeMessageId = null, CancellationToken cancellationToken = default)` | One page of service-side direct-message history, newest first; pass previous `NextCursor` to walk older. |
| `public Task SetTypingAsync(Guid recipient, bool typing, CancellationToken cancellationToken = default)` | Sends IM typing state to one resident. |
| `public Task SendDirectAsync(Guid recipient, string text, CancellationToken cancellationToken = default)` | Direct IM. |
| `public Task SendDirectAsync(Guid recipient, string text, bool offline, CancellationToken cancellationToken = default)` | Direct IM with viewer offline flag (stored by service when recipient offline). |
| `public Task SendNearbyAsync(string text, CancellationToken cancellationToken = default)` | Channel-0 nearby chat, `Normal`. |
| `public Task SendNearbyAsync(string text, NearbyChatKind kind, CancellationToken cancellationToken = default)` | Channel-0 nearby chat with kind (Normal/Whisper/Shout only). |
| `public Task SendNearbyAsync(string text, NearbyChatKind kind, int channel, CancellationToken cancellationToken = default)` | Channel-0 chat or negative-channel script-dialog style; only Normal/Whisper/Shout accepted. |
| `public Task SendTypingAsync(bool typing, CancellationToken cancellationToken = default)` | Nearby-chat typing indicator (CHAT_TYPE_START/STOP). |
| `public Task<Guid> StartConferenceAsync(IEnumerable<Guid> invitees, CancellationToken cancellationToken = default)` | Starts an ad-hoc text conference; returns simulator session id. |
| `public Task AcceptConferenceAsync(Guid conferenceId, CancellationToken cancellationToken = default)` | Accepts a text conference invitation. |
| `public Task DeclineConferenceAsync(Guid conferenceId, bool p2pVoice = false, CancellationToken cancellationToken = default)` | Declines a text or P2P voice invitation. |
| `public Task InviteToConferenceAsync(Guid conferenceId, IReadOnlyList<Guid> invitees, CancellationToken cancellationToken = default)` | Invites more residents. |
| `public Task MuteConferenceSpeakerAsync(Guid conferenceId, Guid speakerId, bool? muteText = null, bool? muteVoice = null, CancellationToken cancellationToken = default)` | Moderator mute for text/voice. |
| `public Task UpdateConferenceModerationAsync(Guid conferenceId, bool disallowVoice, CancellationToken cancellationToken = default)` | Session-wide moderated voice. |
| `public Task<Guid> StartP2PVoiceAsync(Guid otherParticipant, string voiceServerType = "webrtc", CancellationToken cancellationToken = default)` | Starts a P2P voice session, returns session id. |
| `public Task<Guid> LeaveConferenceAsync(Guid conferenceId, CancellationToken cancellationToken = default)` | Queues conference leave. |
| `public Task<IReadOnlyList<ConferenceHistoryEntry>> FetchConferenceHistoryAsync(Guid conferenceId, CancellationToken cancellationToken = default)` | Chat-server history for a session, oldest to newest. |
| `public Task SendConferenceMessageAsync(Guid conferenceId, string text, CancellationToken cancellationToken = default)` | Sends a conference chat message. |
| `public IReadOnlyList<ChatSessionParticipant> GetSessionParticipants(Guid sessionId)` | Current session participants (snapshot, kept current by events). |

No `ITyping` getter, no conversation objects, no nearby-chat history. Nearby chat and IMs are delivered as events (single consumer `ReadEventsAsync` or typed `Subscribe`).

## Chat event records (`Client`)

- `NearbyChatEvent(string SenderName, Guid SourceId, Guid OwnerId, ChatSource Source, NearbyChatKind Kind, ChatAudibility Audibility, string Text, Vector3 Position)`
- `NearbyChatTypingEvent(Guid SourceId, bool Typing)`
- `ChatDeliveryUnconfirmedEvent`, `ChatAcknowledgedEvent(int Count)`
- `InstantMessageReceivedEvent(Guid SenderId, string SenderName, string Text)` + `bool IsOffline`, `DateTimeOffset? SentAt`, `LlsdXml.Value? Metadata`, `string? NoticeId`, `LlsdXml.Value? NoticeData`
- `InstantMessageTypingEvent(Guid SenderId, string SenderName, bool IsTyping)`
- `ObjectInstantMessageEvent(Guid? ObjectId, Guid OwnerId, bool IsGroupOwned, string ObjectName, string Text, bool IsAlert)` + `string Slurl`, metadata/notice
- `DoNotDisturbMessageEvent(Guid SenderId, string SenderName, string Text)`
- `SystemInstantMessageEvent(Guid SenderId, string SenderName, string Text, InstantDialog Dialog, bool IsGodBroadcast)`
- `InstantMessageNoticeEvent(Guid SenderId, string SenderName, Guid TransactionId, InstantDialog Dialog, string Text, string Url)`
- `ConferenceInvitationEvent(Guid ConferenceId, Guid SenderId, string SenderName, string? InitialText)` + `bool IsOffline`, `DateTimeOffset? SentAt`, `string SessionName`
- `ConferenceMessageReceivedEvent(Guid ConferenceId, Guid SenderId, string SenderName, string Text)`
- `ConferenceHistoryReceivedEvent(Guid SessionId, IReadOnlyList<ConferenceHistoryEntry> Entries)`
- `ConferenceInvitationAcceptedEvent(Guid SessionId, LlsdXml.Value? Speakers)`
- `ChatSessionStartedEvent(Guid SessionId, LlsdXml.Value? Speakers, LlsdXml.Value? SessionInfo)`
- `ChatSessionUpdatedEvent(Guid SessionId, LlsdXml.Value Info)`, `ChatSessionForceClosedEvent(Guid SessionId, string Reason)`, `ChatSessionEventFailedEvent(Guid SessionId, string Event, string Error)`
- `ChatSessionParticipantsChangedEvent(Guid SessionId, IReadOnlyList<ChatSessionParticipant> Changes)`
- `MuteListEntryUpdatedEvent(ObjectMuteEntry Entry)`, `MuteListEntryRemovedEvent(Guid Id)`, `MuteListAutoRemovedEvent(Guid AgentId, string Reason)`, `MuteListDownloadedEvent(IReadOnlyList<ObjectMuteEntry> Entries)`, `MuteListCacheLoadedEvent(IReadOnlyList<ObjectMuteEntry> Entries)`, `MuteListCacheMissingEvent`, `MuteListUpdateAvailableEvent(Guid AgentId, string FileName)`, `MuteListCachePreferredEvent(Guid AgentId)`, `MuteListClearedEvent`
- `OfflineMessageReceivedEvent(OfflineMessage Message)`

## Chat data types

`public enum NearbyChatKind : byte { Whisper = 0, Normal = 1, Shout = 2, Debug = 6, Region = 7, Owner = 8, Direct = 9 }` (`Client`)
`public enum ChatSource : byte { System = 0, Agent = 1, Object = 2, Teleport = 3, Unknown = 4, Region = 5 }` (`Client`)
`public enum ChatAudibility : byte { NotAudible = 255, Barely = 0, Fully = 1 }` (`Client`)
`public enum ObjectMuteType { ByName = 0, Agent = 1, Object = 2, Group = 3, External = 4 }` (`Client`)
`public static class ObjectMuteFlags` (`Client`): `DontMuteTextChat = 0x1`, `DontMuteVoiceChat = 0x2`, `DontMuteParticles = 0x4`, `MuteObjectSounds = 0x8`, `All = 0xF`. A set bit means "do not mute that channel".
`public sealed record ObjectMuteEntry(Guid Id, string Name, ObjectMuteType Type, uint Flags)` (`Client`).

`ChatSessionParticipant(Guid AgentId, bool InSession, bool? IsModerator, bool? MutedText)`
`ConferenceHistoryEntry(Guid FromId, string From, string Text, int Time)`
`OfflineMessageRetrieval(string Method, IReadOnlyList<OfflineMessage> Messages, string? FallbackReason)`
`OfflineMessage` (`Http`): `(Guid FromAgentId, Guid ToAgentId, string FromAgentName, string Message, int Dialog, uint Timestamp, int Offline, bool FromGroup, Guid TransactionId, Guid AssetId, Guid RegionId, Vector3 Position, int ParentEstateId, int BinaryBucketLength)` + `ReadOnlyMemory<byte> BinaryBucket`, `LlsdXml.Value? Metadata`, `Guid SessionId`.
`PersistentChatConversation` (`Http`): `(string ConversationType, string ConversationId, Guid OtherParticipantId, string LastMessageId)`.
`PersistentChatPage` (`Http`): `(string ConversationId, int Limit, string BeforeMessageId, IReadOnlyList<PersistentChatMessage> Messages)` + `string? NextCursor`.
`PersistentChatMessage` (`Http`): `(string ConversationId, string MessageId, Guid FromId, string FromName, string Text, int Dialog, string CreatedAt)`.

`InstantDialog` (`Wire`) values used by IM UI: `Direct=0, MessageBox=1, GroupInvitation=3, InventoryOffered=4, InventoryAccepted=5, InventoryDeclined=6, GroupVote=7, TaskInventoryOffered=9, TaskInventoryAccepted=10, TaskInventoryDeclined=11, NewUserDefault=12, SessionInvite=13, SessionP2PInvite=14, GroupChatStart=15, SessionConferenceStart=16, SessionMessage=17, SessionLeave=18, ObjectMessage=19, DoNotDisturb=20, ConsoleAndChatHistory=21, TeleportOffer=22, TeleportAccepted=23, TeleportDeclined=24, GodlikeTeleportOffer=25, TeleportRequest=26, GotoUrl=28, ObjectAlert=31, GroupNotice=32, GroupNoticeInventoryAccepted=33, GroupNoticeInventoryDeclined=34, GroupInvitationAccept=35, GroupInvitationDecline=36, GroupNoticeRequested=37, FriendshipOffered=38, FriendshipAccepted=39, FriendshipDeclinedDeprecated=40, TypingStart=41, TypingStop=42`.

---

# 3. FriendsClient

Source: `LibFopSLop.Client/FriendsClient.cs`

| Signature | Purpose |
|---|---|
| `public IReadOnlyList<Guid> RecentPeople { get; }` | Residents this session accepted as friends (viewer recent-people list). |
| `public IReadOnlyList<Buddy> Buddies { get; }` | **Live snapshot** of the buddy roster with online flags and rights. |
| `public Guid TrackedFriend { get; }` | Resident currently tracked through `TrackAgent`, or empty. |
| `public Task OfferAsync(Guid recipient, string text, CancellationToken cancellationToken = default)` | Sends a friendship offer. |
| `public Task AcceptOfflineOfferAsync(Guid fromAgentId, string agentName, CancellationToken cancellationToken = default)` | Accepts an offline friendship offer via capability; `agentName` must be this resident's own full name. |
| `public Task DeclineOfflineOfferAsync(Guid fromAgentId, CancellationToken cancellationToken = default)` | Declines an offline offer via capability. |
| `public Task RespondToOfferAsync(Guid transactionId, bool accept, CancellationToken cancellationToken = default)` | Responds to an **online** friendship offer. |
| `public Task TrackAsync(Guid avatarId, CancellationToken cancellationToken = default)` | `FindAgent` + `TrackAgent` pair. |
| `public Task UntrackAsync(CancellationToken cancellationToken = default)` | Stops tracking. |
| `public Task GrantRightsAsync(Guid other, int rights, CancellationToken cancellationToken = default)` | Grants/clears friend rights mask: online 1, map location 2, modify objects 4. |
| `public Task TerminateAsync(Guid other, CancellationToken cancellationToken = default)` | Terminates friendship for both sides (destructive). |

`public sealed record Buddy(Guid AgentId, bool Online, uint RightsTo, uint RightsFrom)` (`Client`) - this is the "FriendInfo" type.

Events (`Client`): `FriendshipOfferEvent(Guid SenderId, string SenderName, Guid TransactionId, string Text)` + `ulong SourceRegionHandle`, `bool IsOffline`; `FriendshipAcceptedEvent`; `FriendshipDeclinedEvent`; `FriendshipTerminatedEvent(Guid OtherId)`; `FriendOnlineEvent(IReadOnlyList<Guid> AgentIds)`; `FriendOfflineEvent(IReadOnlyList<Guid> AgentIds)`; `FriendLocationEvent(Guid PreyId, double GlobalX, double GlobalY)`; `FriendTrackingEndedEvent(Guid AvatarId, bool Online)`; `FriendRightsChangedEvent(Guid AgentId, IReadOnlyList<(Guid RelatedId, uint Rights)> Rights)` + `bool ModifyObjectsGranted`, `bool ModifyObjectsRevoked`, `uint? PreviousRightsFrom`, `uint? NewRightsFrom`; `FriendCoarseLocationEvent(Guid PreyId, ulong RegionHandle, double GlobalX, double GlobalY, double GlobalZ)`.

---

# 4. GroupsClient

Source: `LibFopSLop.Client/GroupsClient.cs`

## Snapshots / properties

| Signature | Purpose |
|---|---|
| `public ActiveGroupEvent? ActiveGroup { get; }` | Active group, title, powers, name last applied from AgentDataUpdate; null when none. |
| `public IReadOnlyList<GroupMembershipEvent> Memberships { get; }` | **Live snapshot** of groups from AgentGroupDataUpdate; removed by AgentDropGroup. |
| `public int? CreateGroupCost { get; }` | Login benefit group-creation fee or null. |
| `public int? MembershipLimit { get; }` | Login benefit membership cap or null. |

## Profile, membership, settings

| Signature | Purpose |
|---|---|
| `public Task<GroupProfile> GetProfileAsync(Guid groupId, CancellationToken cancellationToken = default)` | Reads full group profile. |
| `public Task UpdateSettingsAsync(Guid groupId, GroupSettings settings, CancellationToken cancellationToken = default)` | Replaces group settings; read profile to verify. |
| `public Task RequestActiveAsync(CancellationToken cancellationToken = default)` | Requests AgentDataUpdate (active group). |
| `public Task ActivateAsync(Guid groupId, CancellationToken cancellationToken = default)` | Sets the active group. |
| `public Task LeaveAsync(Guid groupId, CancellationToken cancellationToken = default)` | Leaves a group (destructive). |
| `public Task<GroupCreationResult> CreateAsync(string name, string charter = "", bool showInList = true, Guid? insigniaId = null, int membershipFee = 0, bool openEnrollment = false, bool allowPublish = false, bool maturePublish = false, CancellationToken cancellationToken = default)` | Creates a group; **server charges its creation fee, no balance precheck**. |
| `public Task<GroupJoinResult> JoinAsync(Guid groupId, CancellationToken cancellationToken = default)` | Joins; no local fee/benefit precheck. |
| `public Task<GroupJoinResult> JoinAsync(Guid groupId, int membershipFee, CancellationToken cancellationToken = default)` | Joins with viewer prechecks against membership cap and last observed balance when the fee is known. |
| `public Task SetContributionAsync(Guid groupId, int contribution, CancellationToken cancellationToken = default)` | Sets this account's weekly land contribution. |
| `public Task SetAcceptNoticesAsync(Guid groupId, bool acceptNotices, bool listInProfile, CancellationToken cancellationToken = default)` | Notice subscription and profile listing. |
| `public Task InviteAsync(Guid groupId, Guid invitee, Guid roleId = default, CancellationToken cancellationToken = default)` | Invites a resident. |
| `public Task RespondToInvitationAsync(Guid pendingId, bool accept, CancellationToken cancellationToken = default)` | Responds to an online invitation using `GroupInvitationEvent.PendingId`. |
| `public Task RespondToOfflineInvitationAsync(Guid groupId, bool accept, CancellationToken cancellationToken = default)` | Responds to an offline invitation through capability. |
| `public Task SendNoticeAsync(Guid groupId, string subject, string text, CancellationToken cancellationToken = default)` | Sends a notice. |
| `public Task SendNoticeAsync(Guid groupId, string subject, string text, Guid attachmentItemId, CancellationToken cancellationToken = default)` | Sends a notice with an owned personal item attachment. |
| `public Task RequestNoticeHistoryAsync(Guid groupId, CancellationToken cancellationToken = default)` | Queues notice-history request; consume `GroupNoticePageEvent` (no final-page marker). |
| `public Task RequestNoticeAsync(Guid noticeId, CancellationToken cancellationToken = default)` | Requests one historical notice; consume `RequestedGroupNoticeEvent`. |
| `public Task StartChatAsync(Guid groupId, CancellationToken cancellationToken = default)` | Starts group chat session. |
| `public Guid? GetChatSessionId(Guid groupId)` | Session id for an open group chat, or `null` when no session is open. A group-chat session invitation uses the group id as its conference/session id. |
| `public Task SendChatAsync(Guid groupId, string text, CancellationToken cancellationToken = default)` | Sends to an open group chat; throws `GroupException("GroupChatNotOpen")` otherwise. |
| `public Task LeaveChatAsync(Guid groupId, CancellationToken cancellationToken = default)` | Sends a group-chat session leave and clears its local participant state. |

## Members, roles, bans, money

| Signature | Purpose |
|---|---|
| `public Task<IReadOnlyList<GroupMember>> GetMembersAsync(Guid groupId, CancellationToken cancellationToken = default)` | Reads member roster. |
| `public Task<IReadOnlyList<GroupMember>> GetMembersAsync(Guid groupId, string? sortColumn, bool sortDescending, CancellationToken cancellationToken = default)` | Roster sorted by `name`, `donated`, `online`, or `title`. |
| `public Task<IReadOnlyList<SimGroupMember>> GetMembersLegacyAsync(Guid groupId, CancellationToken cancellationToken = default)` | Legacy UDP roster with contribution/powers/online/title. |
| `public Task<IReadOnlyList<SimGroupRole>> GetRolesAsync(Guid groupId, CancellationToken cancellationToken = default)` | Reads roles. |
| `public Task<IReadOnlyList<SimGroupTitle>> GetTitlesAsync(Guid groupId, CancellationToken cancellationToken = default)` | Reads titles. |
| `public Task<IReadOnlyList<GroupRoleMember>> GetRoleMembersAsync(Guid groupId, CancellationToken cancellationToken = default)` | Reads role/member pairs. |
| `public Task SelectTitleAsync(Guid groupId, Guid roleId, CancellationToken cancellationToken = default)` | Queues title selection; read titles to verify. |
| `public Task SetRoleMembershipAsync(Guid groupId, Guid roleId, Guid agentId, bool add, CancellationToken cancellationToken = default)` | Queues role assignment/removal; verify by roster read. |
| `public Task EjectMemberAsync(Guid groupId, Guid agentId, CancellationToken cancellationToken = default)` | Waits for simulator eject result (destructive). |
| `public async Task<SimGroupRole> CreateRoleAsync(Guid groupId, string name, string description, string title, ulong powers, CancellationToken cancellationToken = default)` | Creates uniquely named role, returns server identity (retries/polls). |
| `public Task UpdateRoleAsync(Guid groupId, Guid roleId, string name, string description, string title, ulong powers, CancellationToken cancellationToken = default)` | Full role update (`DataAndPowers`). |
| `public Task UpdateRoleAsync(Guid groupId, Guid roleId, string name, string description, string title, ulong powers, GroupRoleUpdateKind kind, CancellationToken cancellationToken = default)` | Partial role update. |
| `public Task UpdateRolePowersAsync(Guid groupId, Guid roleId, ulong powers, CancellationToken cancellationToken = default)` | Changes only powers (Everyone role uses null id semantics). |
| `public Task DeleteRoleAsync(Guid groupId, Guid roleId, CancellationToken cancellationToken = default)` | Queues role deletion (destructive). |
| `public Task<IReadOnlyList<Guid>> GetBansAsync(Guid groupId, CancellationToken cancellationToken = default)` | Reads banned agent ids. |
| `public Task<IReadOnlyList<GroupBan>> GetBanListAsync(Guid groupId, CancellationToken cancellationToken = default)` | Reads bans with dates. |
| `public Task SetBanAsync(Guid groupId, Guid agentId, bool banned, CancellationToken cancellationToken = default)` | Adds/removes a ban. |
| `public Task<IReadOnlyList<GroupBan>> SetBanAndReadAsync(Guid groupId, Guid agentId, bool banned, bool refresh = false, CancellationToken cancellationToken = default)` | Ban change plus refreshed list. |
| `public Task<GroupAccountSummary> GetAccountSummaryAsync(Guid groupId, int intervalDays = 7, int currentInterval = 0, CancellationToken cancellationToken = default)` | Group money summary for interval 0/1/7/30. |
| `public Task<GroupAccountDetails> GetAccountDetailsAsync(Guid groupId, int intervalDays = 7, int currentInterval = 0, CancellationToken cancellationToken = default)` | Group money detail rows. |
| `public Task<GroupAccountTransactions> GetAccountTransactionsAsync(Guid groupId, int intervalDays = 7, int currentInterval = 0, CancellationToken cancellationToken = default)` | Group money transaction rows. |

Nested enum: `public enum GroupsClient.GroupRoleUpdateKind : byte { Data = 1, Powers = 2, DataAndPowers = 3 }`.

## Group data types

`GroupProfile` (`Wire`): `(Guid Id, string Name, Guid FounderId, Guid OwnerRoleId, GroupSettings Settings, string MemberTitle, ulong Powers, int MemberCount, int RoleCount, int Balance)`.
`GroupSettings` (`Wire`): `(string Charter, bool ShowInSearch, Guid InsigniaId, int EnrollmentFee, bool OpenEnrollment, bool AllowPublish, bool MaturePublish)`.
`GroupMember` (`Client`): `(Guid AgentId, bool IsOwner, string Title)` + `int Contribution`, `ulong Powers`, `string OnlineStatus`.
`SimGroupMember` (`Wire`): `(Guid AgentId, int Contribution, string OnlineStatus, ulong Powers, string Title, bool IsOwner)`.
`SimGroupRole` (`Wire`): `(Guid Id, string Name, string Title, string Description, ulong Powers, uint MemberCount)`.
`SimGroupTitle` (`Wire`): `(Guid RoleId, string Title, bool Selected)`.
`GroupRoleMember` (`Wire`, readonly record struct): `(Guid RoleId, Guid AgentId)`.
`GroupBan` (`Client`): `(Guid AgentId, DateTimeOffset? BanDate)`.
`GroupCreationResult` (`Client`): `(Guid GroupId, bool Success, string Message)`.
`GroupJoinResult` (`Client`): `(Guid GroupId, bool Success)`.
`GroupNoticeSummary` (`Wire`): `(Guid Id, DateTimeOffset SentAt, string SenderName, string Subject, bool HasAttachment, byte AssetType)`.
`ActiveGroupEvent` (`Client`): `(Guid GroupId)` + `string GroupTitle`, `ulong GroupPowers`, `string GroupName`.
`GroupMembershipEvent` (`Client`): `(Guid GroupId, string Name)` + `Guid InsigniaId`, `ulong GroupPowers`, `bool AcceptNotices`, `int Contribution`, `bool? ListInProfile`.
`GroupInvitationEvent` (`Client`): `(Guid GroupId, Guid InvitationId, Guid RoleId, string SenderName, string Text, int Fee)` + `Guid PendingId`, `bool IsOffline`.
`GroupNoticeEvent` (`Client`): `(Guid GroupId, string SenderName, string Subject, string Text, bool HasAttachment)` with init-only `AttachmentTransactionId`, `AttachmentAssetType`, and `AttachmentName` for a deferred attachment offer. Opening a notice does not publish a generic `InventoryOfferEvent`; call `RespondToOfferAsync(AttachmentTransactionId, folder, ct)` when the reader chooses Receive.
`GroupChatMessageEvent(Guid GroupId, Guid SenderId, string SenderName, string Text)`, `GroupNoticePageEvent(Guid GroupId, IReadOnlyList<GroupNoticeSummary> Notices)`, `RequestedGroupNoticeEvent(GroupNoticeEvent Notice)`, `GroupMembershipEndedEvent(Guid GroupId)`.

Group money events (`Client`): `GroupAccountSummaryReceivedEvent(GroupAccountSummary Summary)`, `GroupAccountDetailsReceivedEvent(GroupAccountDetails Details)`, `GroupAccountTransactionsReceivedEvent(GroupAccountTransactions Transactions)`.

`GroupAccountSummary` (`Client`): `(Guid GroupId, Guid RequestId, int IntervalDays, int CurrentInterval, string StartDate, int Balance, int TotalCredits, int TotalDebits, int ObjectTaxCurrent, int LightTaxCurrent, int LandTaxCurrent, int GroupTaxCurrent, int ParcelDirectoryFeeCurrent, int ObjectTaxEstimate, int LightTaxEstimate, int LandTaxEstimate, int GroupTaxEstimate, int ParcelDirectoryFeeEstimate, int NonExemptMembers, string LastTaxDate, string TaxDate)` + `Guid AgentId`.
`GroupAccountDetail(string Description, int Amount)`.
`GroupAccountDetails(Guid GroupId, Guid RequestId, int IntervalDays, int CurrentInterval, string StartDate, IReadOnlyList<GroupAccountDetail> Rows, int Total)`.
`GroupAccountTransaction(string Time, string User, int Type, string Item, int Amount)`.
`GroupAccountTransactions(Guid GroupId, Guid RequestId, int IntervalDays, int CurrentInterval, string StartDate, IReadOnlyList<GroupAccountTransaction> Rows)`.

---

# 5. AvatarClient - identity, profiles, picks and classifieds

Source: `LibFopSLop.Client/AvatarClient.cs`

## Identity and snapshot

| Signature | Purpose |
|---|---|
| `public const int MaximumProfileDescriptionBytes = 65000` | Profile text limit. |
| `public const int MaximumResidentNotesBytes = 65530` | Notes limit. |
| `public Guid Id { get; }` | **Self agent id.** |
| `public AvatarLocation? Location { get; }` | **Latest self region-local position**; null before the simulator sends it. |

`public sealed record AvatarLocation(ulong RegionHandle, Vector3 Position)` (`Client`) + `double GlobalX`, `double GlobalY`, `double GlobalZ`.

## Profiles

| Signature | Purpose |
|---|---|
| `public Task<AgentProfileDocument> GetAgentProfileAsync(Guid agentId, CancellationToken cancellationToken = default)` | Modern profile via `AgentProfile` capability. |
| `public Task<ResidentProfile> GetProfileAsync(Guid agentId, CancellationToken cancellationToken = default)` | Resident profile via capability. |
| `public Task<AccountUserInfo> GetUserInfoAsync(CancellationToken cancellationToken = default)` | Own directory settings (`UserInfo`). |
| `public Task<bool> SetDirectoryVisibilityAsync(string visibility, CancellationToken cancellationToken = default)` | Changes own directory visibility. |
| `public Task<LegacyAvatarProfile> GetLegacyProfileAsync(Guid agentId, CancellationToken cancellationToken = default)` | Legacy UDP profile panel fields. |
| `public Task<LegacyAvatarGroups> GetLegacyGroupsAsync(Guid agentId, CancellationToken cancellationToken = default)` | Groups another resident lists in profile. |
| `public Task<ResidentProfile> SetAboutAsync(string text, CancellationToken cancellationToken = default)` | Edits own Second Life description; confirms readback. |
| `public Task<ResidentProfile> SetFirstLifeAboutAsync(string text, CancellationToken cancellationToken = default)` | Edits own first-life description. |
| `public Task<ResidentProfile> SetNotesAsync(Guid agentId, string text, CancellationToken cancellationToken = default)` | Own private notes about a resident. |
| `public Task<ResidentProfile> SetHideAgeAsync(bool hideAge, CancellationToken cancellationToken = default)` | Toggles hide-age. |
| `public Task<ResidentProfile> SetAllowPublishAsync(bool allowPublish, CancellationToken cancellationToken = default)` | Toggles allow-publish. |
| `public Task<ResidentProfile> UploadProfileImageAsync(ReadOnlyMemory<byte> jpeg2000, ProfileImageKind kind = ProfileImageKind.SecondLife, CancellationToken cancellationToken = default)` | Uploads caller-encoded JPEG2000 profile image (billed/upload path; confirms readback). |
| `public Task<ResidentProfile> SetProfileImageAsync(Guid imageAssetId, ProfileImageKind kind = ProfileImageKind.SecondLife, CancellationToken cancellationToken = default)` | Assigns an existing image asset. |
| `public Task<ResidentProfile> RemoveProfileImageAsync(ProfileImageKind kind = ProfileImageKind.SecondLife, CancellationToken cancellationToken = default)` | Clears profile image. |

`public enum ProfileImageKind { SecondLife, FirstLife }` (`Client`).

## Picks and classifieds

| Signature | Purpose |
|---|---|
| `public Task<IReadOnlyList<AvatarClassifiedSummary>> GetClassifiedsAsync(Guid agentId, CancellationToken cancellationToken = default)` | Classified headers for an avatar. |
| `public Task<AvatarPick> GetPickAsync(Guid creatorId, Guid pickId, CancellationToken cancellationToken = default)` | Reads one pick. |
| `public Task<AvatarClassified> GetClassifiedAsync(Guid classifiedId, CancellationToken cancellationToken = default)` | Reads one classified. |
| `public Task<AvatarClassified> SaveClassifiedAsync(ClassifiedDraft draft, Guid? classifiedId = null, CancellationToken cancellationToken = default)` | Creates (null id) or edits a classified, confirms readback. |
| `public Task DeleteClassifiedAsync(Guid classifiedId, CancellationToken cancellationToken = default)` | Deletes a classified (destructive). |
| `public Task<ClassifiedStats> GetClassifiedStatsAsync(Guid classifiedId, CancellationToken cancellationToken = default)` | Six click counters. |
| `public Task TrackClassifiedClickAsync(string type, bool fromSearch, Guid classifiedId, Guid parcelId, (double X, double Y, double Z) destination, string regionName, CancellationToken cancellationToken = default)` | Reports a teleport/map/profile classified click. |
| `public Task<AvatarPick> SavePickAsync(AvatarPickDraft draft, Guid? pickId = null, CancellationToken cancellationToken = default)` | Creates (null id) or edits a pick, confirms readback. |
| `public Task DeletePickAsync(Guid pickId, CancellationToken cancellationToken = default)` | Deletes own pick (destructive). |

## Profile data types

`ResidentProfile` (`Client`): `(Guid AgentId)` + `Guid? ImageId`, `Guid? FirstLifeImageId`, `Guid? PartnerId`, `string? About`, `string? FirstLifeAbout`, `DateTimeOffset? MemberSince`, `bool? HideAge`, `bool? Online`, `bool? AllowPublish`, `bool? Identified`, `bool? Transacted`, `string? CustomerType`, `string Notes` (default empty), `int? CharterMember`, `string? Caption`, `IReadOnlyList<ResidentProfileGroup>? Groups`.
`ResidentProfileGroup(Guid Id, string Name, Guid? ImageId)`.
`AgentProfileDocument` (`Http`): `(Guid AgentId, Guid SlImageId, Guid FlImageId, Guid PartnerId, string SlAboutText, string FlAboutText, string MemberSince, bool? HideAge, string CustomerType, string Notes, bool Online, bool AllowPublish, bool Identified, bool Transacted, string CaptionText, bool HasCharterMember, IReadOnlyList<AgentProfileGroup> Groups, IReadOnlyList<AgentProfilePick> Picks)`.
`AgentProfileGroup(Guid GroupId, string Name, Guid InsigniaId)`, `AgentProfilePick(Guid PickId, string Name)` (`Http`).
`AccountUserInfo(bool ImViaEmail, string DirectoryVisibility, string Email)` (`Client`).
`LegacyAvatarProfile` (`Client`): `(Guid AvatarId, Guid ImageId, Guid FirstLifeImageId, Guid PartnerId, string AboutText, string FirstLifeAboutText, string BornOn, string ProfileUrl, byte CharterMemberIndex, string CharterMemberText, uint Flags)`.
`LegacyAvatarGroup(ulong GroupPowers, bool AcceptNotices, string GroupTitle, Guid GroupId, string GroupName, Guid GroupInsigniaId)`, `LegacyAvatarGroups(Guid AvatarId, IReadOnlyList<LegacyAvatarGroup> Groups, bool ListInProfile)`.
`AvatarClassifiedSummary(Guid ClassifiedId, string Name)`.
`AvatarClassified` (`Client`): `(Guid ClassifiedId, Guid CreatorId, uint CreationDate, uint ExpirationDate, uint Category, string Name, string Description, Guid ParcelId, uint ParentEstate, Guid SnapshotId, string SimName, double PositionX, double PositionY, double PositionZ, string ParcelName, byte Flags, int PriceForListing)` + `bool IsMature`, `bool IsAutoRenew`.
`AvatarPick` (`Client`): `(Guid PickId, Guid CreatorId, Guid ParcelId, string Name, string Description, Guid SnapshotId, string User, string OriginalName, string SimName, double PositionX, double PositionY, double PositionZ, int SortOrder, bool Enabled, bool TopPick)`.
`AvatarPickDraft(string Name, string Description, Guid SnapshotId, double PositionX, double PositionY, double PositionZ, bool Enabled = true, Guid ParcelId = default)`.
`ClassifiedDraft(uint Category, string Name, string Description, Guid ParcelId, Guid SnapshotId, double PositionX, double PositionY, double PositionZ, byte Flags, int PriceForListing)`.
`ClassifiedStats(int TeleportClicks, int MapClicks, int ProfileClicks, int SearchTeleportClicks, int SearchMapClicks, int SearchProfileClicks)` (`Http`).

Events: `ResidentProfileReceivedEvent(ResidentProfile Profile)`, `ResidentProfileUpdateUnconfirmedEvent(string Code)` + `GridErrorCode ErrorCode`, `LegacyAvatarProfileEvent(LegacyAvatarProfile Profile)`, `AvatarGroupsEvent(LegacyAvatarGroups Groups)`, `AvatarClassifiedsReceivedEvent`, `AvatarPickReceivedEvent`, `AvatarClassifiedReceivedEvent`, `HoverHeightUpdatedEvent(float HoverHeight)`.

---

# 6. NamesClient - names and display names

Source: `LibFopSLop.Client/NamesClient.cs`

| Signature | Purpose |
|---|---|
| `public Task<ResidentSearchResult> SearchAsync(string query, CancellationToken cancellationToken = default)` | `AvatarPickerSearch`, up to 100 matches. |
| `public Task<AvatarDisplayName> GetAsync(Guid agentId, CancellationToken cancellationToken = default)` | Reads one name through AvatarPickerSearch (works without display-name change support). |
| `public Task<IReadOnlyList<SimAvatarPickerName>> SearchLegacyAsync(string query, CancellationToken cancellationToken = default)` | Legacy AvatarPickerRequest fallback (`Wire.SimAvatarPickerName`). |
| `public Task<IReadOnlyList<AvatarDisplayName>> GetManyAsync(IReadOnlyList<Guid> agentIds, CancellationToken cancellationToken = default)` | Batched name read (4096-char URL batching). |
| `public async Task<CachedAgentName> ResolveAgentNameAsync(Guid agentId, CancellationToken cancellationToken = default)` | Legacy `UUIDNameRequest` name resolution, cached; cheap for known ids. |
| `public Task<IReadOnlyList<CachedAgentName>> ResolveAgentNamesAsync(IReadOnlyList<Guid> agentIds, CancellationToken cancellationToken = default)` | Batched legacy agent names. |
| `public async Task<CachedGroupName> ResolveGroupNameAsync(Guid groupId, CancellationToken cancellationToken = default)` | Legacy group name resolution. |
| `public Task<IReadOnlyList<CachedGroupName>> ResolveGroupNamesAsync(IReadOnlyList<Guid> groupIds, CancellationToken cancellationToken = default)` | Batched legacy group names. |
| `public CachedAgentName? FindCachedAgentName(Guid agentId)` | Cache lookup without a round trip. |
| `public CachedGroupName? FindCachedGroupName(Guid groupId)` | Cache lookup without a round trip. |
| `public Task<DisplayNameSessionInfo> GetOwnAsync(CancellationToken cancellationToken = default)` | Own current display name; **requires constructor `enableDisplayNames: true`**. |
| `public Task<DisplayNameChangeResult> SetOwnAsync(string newName, CancellationToken cancellationToken = default)` | One name change per circuit, 1-31 chars; **requires constructor `enableDisplayNames: true`**. |

`CachedAgentName(Guid AgentId, string FirstName, string LastName)` + `string FullName`; `CachedGroupName(Guid GroupId, string Name)`; `SimAvatarPickerName(Guid AgentId, string FirstName, string LastName)` (`Wire`).
`AvatarDisplayName` (`Http`): `(Guid AgentId, string Username, string DisplayName, DateTimeOffset? NextUpdate)`.
`ResidentSearchResult(IReadOnlyList<AvatarDisplayName> Matches)` (`Http`) + `bool MayHaveMore` (true when the returned matches reach the page size).
`DisplayNameSessionInfo(AvatarDisplayName Name, ulong RegionHandle, Vector3 Position, bool CanSet)`.
`DisplayNameChangeResult(DisplayNameChangeOutcome Outcome, int? Status = null, string? Reason = null)`; enum `DisplayNameChangeOutcome { Confirmed, AlreadyCurrent, Cooldown, EligibilityUnknown, NotAvailable, AlreadyAttempted, Rejected, Unconfirmed }`.
Events: `AgentNamesResolvedEvent(IReadOnlyList<CachedAgentName> Names)`, `GroupNamesResolvedEvent(IReadOnlyList<CachedGroupName> Names)`, `DisplayNameUpdatedEvent(AvatarDisplayNameUpdate Update)`, `DisplayNameRefreshedEvent(AvatarDisplayName Name)`, `DisplayNameDiagnosticEvent(string Code, int? HttpStatus = null)`.

---

# 7. InventoryClient

Source: `LibFopSLop.Client/InventoryClient.cs`, data types in `Inventory.cs`, `InventoryItemDetails.cs`, `InventoryObservation.cs`

## Read

| Signature | Purpose |
|---|---|
| `public IAsyncEnumerable<InventoryItemChangedEvent> WatchItemsAsync(IEnumerable<Guid> folderIds, TimeSpan? interval = null, CancellationToken cancellationToken = default)` | Polls direct items in personal folders; first snapshot reports existing items as `Added`. Interval 1 s .. `uint.MaxValue-1` ms, default 10 s. |
| `public InventorySkeleton? GetSkeleton(InventorySource source = InventorySource.Personal)` | **Login folder metadata only**, not contents; null if the grid did not supply it. |
| `public Task<InventoryContents> FetchFolderAsync(Guid folderId, InventorySource source = InventorySource.Personal, CancellationToken cancellationToken = default)` | Fetches one folder. |
| `public Task<InventoryContents> FetchFolderAsync(Guid folderId, InventorySource source, int depth, CancellationToken cancellationToken = default)` | Fetches folder and up to `depth` child levels (capped at 50). |
| `public Task<InventoryContents> FetchSubsetAsync(Guid folderId, IReadOnlyList<Guid> children, InventorySource source = InventorySource.Personal, int depth = 0, CancellationToken cancellationToken = default)` | Fetches only named children via AIS. |
| `public Task<IReadOnlyList<InventoryItem>> FetchOrphansAsync(CancellationToken cancellationToken = default)` | Items the service reports as orphans. |
| `public Task<Guid> CopyLibraryFolderAsync(Guid sourceId, Guid destinationId, bool copySubfolders = true, CancellationToken cancellationToken = default)` | Library -> personal copy; returns new category id. |
| `public Task<InventoryContents> FetchLinksAsync(Guid folderId, InventorySource source = InventorySource.Personal, CancellationToken cancellationToken = default)` | Reads a folder's links only. |
| `public Task<InventoryItemDetails> FetchItemDetailsAsync(Guid itemId, InventorySource source = InventorySource.Personal, CancellationToken cancellationToken = default)` | Full item properties; grid may withhold fields. |
| `public Task<InventoryItem> FetchItemAsync(Guid itemId, CancellationToken cancellationToken = default)` | Reads one item's AIS metadata. |
| `public Task<byte[]> GetAssetAsync(Guid assetId, ViewerAssetType type, CancellationToken cancellationToken = default)` | Raw asset bytes via ViewerAsset capability; caller decodes. |
| `public Task<PersonalNotecard> GetNotecardAsync(Guid itemId, CancellationToken cancellationToken = default)` | Downloads a copyable owned v2 notecard (no embedded inventory). |
| `public async Task<(Guid AssetId, byte[] Asset)> GetGestureAssetAsync(Guid itemId, CancellationToken cancellationToken = default)` | Raw gesture asset bytes. |
| `public async Task<(Guid AssetId, GestureFile Gesture)> GetGestureAsync(Guid itemId, CancellationToken cancellationToken = default)` | Decoded owned personal gesture. |
| `public async Task<(InventoryItem Item, Guid AssetId, GestureFile Gesture)> GetGestureItemAsync(Guid itemId, CancellationToken cancellationToken = default)` | Decoded gesture plus its item metadata (name) in one download. |
| `public Task<PersonalSettings> GetSettingsAsync(Guid itemId, CancellationToken cancellationToken = default)` | Reads owned environment settings item. |
| `public async Task<(Guid AssetId, byte[] Asset)> GetSettingsAssetAsync(Guid itemId, CancellationToken cancellationToken = default)` | Raw settings asset bytes. |
| `public Task<PersonalMaterial> GetMaterialAsync(Guid itemId, CancellationToken cancellationToken = default)` | Reads owned material item. |
| `public async Task<(Guid AssetId, byte[] Asset)> GetMaterialAssetAsync(Guid itemId, CancellationToken cancellationToken = default)` | Raw material asset bytes. |
| `public Task<PersonalScriptSource> GetScriptSourceAsync(Guid itemId, CancellationToken cancellationToken = default)` | Reads owned personal LSL source. |

## Create / edit / move / copy

| Signature | Purpose |
|---|---|
| `public Task<InventoryFolder> CreateFolderAsync(Guid parentId, string name, CancellationToken cancellationToken = default)` | Creates an ordinary personal folder. |
| `public Task<InventoryFolder> RenameFolderAsync(Guid folderId, string name, CancellationToken cancellationToken = default)` | Renames ordinary folder; system/outfit folders protected. |
| `public Task MoveFolderAsync(Guid folderId, Guid parentId, bool stamp = true, CancellationToken cancellationToken = default)` | Reparents a folder (UDP; AIS remains authoritative). |
| `public Task<InventoryItem> CreateNotecardAsync(Guid folderId, string name, string description = "", CancellationToken cancellationToken = default)` | Creates a personal notecard. |
| `public Task<InventoryItem> CreateScriptAsync(Guid folderId, string name, string description = "", CancellationToken cancellationToken = default)` | Creates personal LSL item; does not execute. |
| `public Task<InventoryItem> CreateGestureAsync(Guid folderId, string name, string description = "", CancellationToken cancellationToken = default)` | Creates an empty personal gesture. |
| `public Task<InventoryItem> CreateSettingsAsync(Guid folderId, string name, string description = "", CancellationToken cancellationToken = default)` | Creates environment settings item (asset 56 / inv 25). |
| `public Task<InventoryItem> CreateMaterialAsync(Guid folderId, string name, string description = "", CancellationToken cancellationToken = default)` | Creates material item (asset 57 / inv 26). |
| `public Task<InventoryItem> CreateItemAsync(Guid folderId, string name, string description, byte assetType, byte inventoryType, Guid? transactionId = null, uint nextOwnerMask = 0x7FFFFFFF, byte inventorySubtype = 0, CancellationToken cancellationToken = default)` | Arbitrary asset/inventory type pair. |
| `public Task<Guid> SaveNotecardAsync(Guid itemId, string text, CancellationToken cancellationToken = default)` | Saves plain-text notecard. |
| `public Task<Guid> SaveGestureAsync(Guid itemId, GestureFile gesture, CancellationToken cancellationToken = default)` | Replaces gesture entries; confirms new asset id. |
| `public Task<Guid> SaveGestureAssetAsync(Guid itemId, byte[] asset, CancellationToken cancellationToken = default)` | Raw gesture asset upload. |
| `public Task<Guid> SaveSettingsAsync(Guid itemId, LlsdXml.Value settings, CancellationToken cancellationToken = default)` | Uploads settings map. |
| `public Task<Guid> SaveSettingsAssetAsync(Guid itemId, byte[] asset, CancellationToken cancellationToken = default)` | Raw settings asset upload. |
| `public Task<Guid> SaveMaterialAsync(Guid itemId, MaterialAsset material, CancellationToken cancellationToken = default)` | Uploads material asset. |
| `public Task<Guid> SaveMaterialAssetAsync(Guid itemId, byte[] asset, CancellationToken cancellationToken = default)` | Raw material asset upload. |
| `public Task<PersonalScriptCompilationResult> UploadScriptAsync(Guid itemId, string source, CancellationToken cancellationToken = default)` | Saves personal LSL source with target `"mono"`. |
| `public Task<PersonalScriptCompilationResult> UploadScriptAsync(Guid itemId, string source, string target, CancellationToken cancellationToken = default)` | Saves with compile target `lsl2`, `mono`, `luau`, or `lsl-luau`. |
| `public Task<InventoryItem> UpdateItemMetadataAsync(Guid itemId, string? name = null, string? description = null, CancellationToken cancellationToken = default)` | Renames/edits description; null leaves unchanged. |
| `public Task<InventoryObjectMetadata> UpdateObjectThumbnailAsync(Guid objectId, Guid? thumbnailAssetId, CancellationToken cancellationToken = default)` | Sets/clears item or link thumbnail. |
| `public Task<InventoryObjectMetadata> UpdateObjectFavoriteAsync(Guid objectId, bool favorite, CancellationToken cancellationToken = default)` | Toggles favorite. |
| `public Task<InventoryFolder> UpdateFolderThumbnailAsync(Guid folderId, Guid? thumbnailAssetId, CancellationToken cancellationToken = default)` | Sets/clears folder thumbnail. |
| `public Task<InventoryFolder> UpdateFolderFavoriteAsync(Guid folderId, bool favorite, CancellationToken cancellationToken = default)` | Toggles folder favorite. |
| `public Task<InventoryLink> CreateItemLinkAsync(Guid destinationFolderId, Guid targetItemId, CancellationToken cancellationToken = default)` | Creates an item link. The target must already have an asset id. |
| `public Task RemoveItemLinkAsync(Guid folderId, Guid linkId, CancellationToken cancellationToken = default)` | Removes an item link, never its target. |
| `public Task<InventoryLink> CreateFolderLinkAsync(Guid destinationFolderId, Guid targetFolderId, CancellationToken cancellationToken = default)` | Creates a folder link (`type` 25, `inv_type` 8, `linked_id` = folder). Both folders must be in ordinary personal inventory. |
| `public Task RemoveFolderLinkAsync(Guid folderId, Guid linkId, CancellationToken cancellationToken = default)` | Removes a folder link, never the linked folder, and verifies removal. |
| `public Task<InventoryItem> CopyItemAsync(Guid itemId, Guid destinationFolderId, InventorySource source = InventorySource.Personal, CancellationToken cancellationToken = default)` | Copies a base item. |
| `public Task<InventoryItem> CopyItemAsync(Guid itemId, Guid destinationFolderId, InventorySource source, string newName, CancellationToken cancellationToken = default)` | Copy with rename. |
| `public Task<InventoryItem> MoveItemAsync(Guid itemId, Guid destinationFolderId, CancellationToken cancellationToken = default)` | Moves and verifies parent (can restore from Trash). |
| `public Task MoveItemsAsync(IReadOnlyList<InventoryMovedItem> moves, bool stamp = false, CancellationToken cancellationToken = default)` | Batched move; emits `InventoryItemsMovedEvent`. |
| `public Task<InventoryItem> TrashItemAsync(Guid itemId, CancellationToken cancellationToken = default)` | Moves item to Trash. |
| `public Task DeleteTrashedItemAsync(Guid itemId, CancellationToken cancellationToken = default)` | **Permanently deletes** a base item already in Trash. |
| `public Task PurgeTrashAsync(CancellationToken cancellationToken = default)` | **Permanently deletes all personal Trash contents.** |
| `public Task ChangeItemFlagsAsync(Guid itemId, uint flags, CancellationToken cancellationToken = default)` | Sets item flags via UDP (AIS stays authoritative; verify by fetch). |
| `public Task CopyFromNotecardAsync(Guid notecardItemId, Guid embeddedItemId, Guid objectId = default, Guid destinationFolderId = default, int callbackId = 0, CancellationToken cancellationToken = default)` | Copies an embedded notecard item into inventory. |
| `public Task<Guid> UploadThumbnailAsync(Guid inventoryId, ReadOnlyMemory<byte> jpeg2000, Guid? taskId = null, bool isCategory = false, CancellationToken cancellationToken = default)` | Uploads JPEG2000 thumbnail, returns asset id. |
| `public Task<Guid> OfferItemAsync(Guid recipient, Guid itemId, CancellationToken cancellationToken = default)` | Offers a copyable/transferable item; returns transaction id. |
| `public Task RespondToOfferAsync(Guid transactionId, Guid? destinationFolderId, CancellationToken cancellationToken = default)` | Accepts (folder) or declines (null) a pending inventory offer. |

## Inventory data types

`InventoryContents` is the folder-contents type (the "InventoryFolderContents" shape): its `Folder` is the folder itself, `Folders`/`Items`/`Links` are its direct children.

`public enum InventorySource { Personal, Library }` (`Client`).
`public enum InventoryItemChange { Added, Moved, Updated, LeftScope }` (`Client`).
`InventorySkeleton(Guid RootId, IReadOnlyList<InventoryFolder> Folders)`.
`InventoryFolder(Guid Id, Guid ParentId, string Name, int PreferredType, int? Version, Guid? ThumbnailId = null, bool Favorite = false)`.
`TextureCommentParser.Parse(ReadOnlySpan<byte> texture)` reads the JPEG2000 COM marker used by the grid's texture uploader. The marker's `a=<uuid>&z=<yyyyMMddHHmmss>` comment yields `TextureComment(Guid UploaderId, DateTimeOffset? UploadedAt)`; it returns `null` when no uploader metadata is present.

`InventoryItem(Guid Id, Guid ParentId, string Name, string Description, int? AssetType, int? InventoryType, int? Flags, Guid? ThumbnailId = null, bool Favorite = false)`.
`InventoryLink(Guid Id, Guid ParentId, string Name, string Description, Guid TargetId, bool IsFolderLink, InventoryItem? Item, InventoryFolder? Folder)`.
`InventoryContents(InventoryFolder Folder, IReadOnlyList<InventoryFolder> Folders, IReadOnlyList<InventoryItem> Items, IReadOnlyList<InventoryLink> Links)`.
`InventoryObjectMetadata(Guid Id, Guid ParentId, bool IsLink, Guid? ThumbnailId, bool Favorite)`.
`InventoryItemDetails` (`Client`): `(InventoryItem Item, Guid? AssetId, Guid? CreatorId, Guid? OwnerId, Guid? LastOwnerId, Guid? GroupId, uint? BaseMask, uint? OwnerMask, uint? GroupMask, uint? EveryoneMask, uint? NextOwnerMask, bool? IsGroupOwned, string? SaleType, int? SalePrice, DateTimeOffset? CreatedAt, Guid? ThumbnailId, string? AssetTypeName, string? InventoryTypeName)`.
`InventoryMovedItem(Guid ItemId, Guid FolderId, string NewName)`.
`PersonalNotecard(Guid ItemId, Guid AssetId, string Text, int PacketCount)` + `IReadOnlyList<NotecardEmbeddedItem> Items`.
`PersonalScriptSource(Guid ItemId, Guid AssetId, string Source, int PacketCount)`.
`PersonalScriptCompilationResult(Guid ItemId, Guid UploadedAssetId, bool Compiled, IReadOnlyList<string> Errors)`.
`PersonalSettings(InventoryItem Item, Guid AssetId, string SettingsType, LlsdXml.Value Settings)`.
`PersonalMaterial(InventoryItem Item, Guid AssetId, MaterialAsset Material)`.

`PreferredType` values the viewer uses: `-1` ordinary, `46` Current Outfit, `47` Saved Outfit, `48` My Outfits; asset/inventory type numbers come from AIS reads (clothing 5, object 6, body part 13, notecard 7, script 10, gesture 20/21, settings 25/56, material 26/57).

Events: `InventoryItemChangedEvent(InventoryItemChange Change, InventoryItem Item, InventoryItem? Previous)`, `InventoryItemRemovedEvent(Guid ItemId)`, `InventoryItemsMovedEvent(IReadOnlyList<InventoryMovedItem> Moves)`, `InventoryItemRefreshedEvent(InventoryItemDetails Item)`, `InventoryFolderRefreshedEvent(InventoryContents Contents)`, `InventoryItemNotifiedEvent(Guid ItemId, Guid FolderId, Guid AssetId, uint Callback, Guid TransactionId, bool Bulk)`, `InventoryFolderNotifiedEvent(Guid FolderId, Guid ParentId, int PreferredType, string Name, Guid TransactionId, bool Bulk)`, `InventoryAssetSavedEvent(Guid ItemId, Guid NewAssetId)`, `InventoryFoldersRemovedEvent(IReadOnlyList<Guid> FolderIds)`, `InventoryObjectsRemovedEvent(IReadOnlyList<Guid> FolderIds, IReadOnlyList<Guid> ItemIds)`, `ContainerDerezedEvent(Guid ObjectId, bool Delete)`, `PersonalNotecardSavedEvent(Guid ItemId, Guid AssetId)`.

Inventory-offer events (`Client`): `InventoryOfferEvent(Guid SenderId, string SenderName, Guid TransactionId, InventoryOfferSource Source, int AssetType, Guid? ItemId, string Text)`, `InventoryOfferResponseEvent(Guid SenderId, Guid TransactionId, bool Accepted)`, `InventoryOfferHandledEvent(Guid TransactionId, Guid ItemId, bool Accepted, Guid ParentFolderId)`. `public enum InventoryOfferSource { Resident, Object, GroupNotice }`.

---

# 8. ObjectsClient - observed objects, build/edit, task inventory

Source: `LibFopSLop.Client/ObjectsClient.cs`, `ObjectInventory.cs`, `ObjectPhysics.cs`. `ObjectController` is `internal`; `ObjectsClient` is its only public facade.

## Snapshots and observation

| Signature | Purpose |
|---|---|
| `public IReadOnlyList<WorldObjectSnapshot> GetObserved()` | **Snapshot of all observed world objects** in all connected regions (avatars excluded). |
| `public ObjectMaterialOverrideEvent? GetMaterialOverride(Guid objectId)` | Cached glTF override for an observed object, null if cleared/unknown. |
| `public ObjectMaterialOverrideEvent? GetMaterialOverride(ulong regionHandle, uint localId)` | Cached override by region-local id. |
| `public IReadOnlyList<Guid> SelectedIds { get; }` | Explicit selection snapshot. |
| `public Task<WorldObjectSnapshot> GetStateAsync(Guid objectId, CancellationToken cancellationToken = default)` | Current observed state. |
| `public Task<ObjectProperties> GetPropertiesAsync(Guid objectId, CancellationToken cancellationToken = default)` | Full object properties. |
| `public Task<ObjectPropertiesFamily> GetPropertiesFamilyAsync(Guid objectId, CancellationToken cancellationToken = default)` | Hover/pay identity document. |
| `public Task<ObjectPropertiesFamily> GetPropertiesFamilyAsync(Guid objectId, uint requestFlags, CancellationToken cancellationToken = default)` | Family with viewer `RequestFlags` (`ObjectRequestFlags.Pay`, `.ComplaintReport`). |
| `public Task<ObjectInventorySnapshot> GetInventoryAsync(Guid objectId, CancellationToken cancellationToken = default)` | Task contents and script state (requires RequestTaskInventory rights). |

`WorldObjectSnapshot` (`Client`) - the "ObjectState"/"ObservedObject" type:
`(Guid Id, ulong RegionHandle, uint LocalId, uint ParentLocalId, Vector3? Position, Quaternion? Rotation, Vector3? Scale, ObjectFlags Flags, ObjectProperties? Properties)` plus init properties: `ObjectMaterial? Material`, `byte? MaterialFlags`, `string? Text`, `string? MediaUrl`, `Guid AttachedSoundId`, `Guid AttachedSoundOwnerId`, `float AttachedSoundGain`, `byte AttachedSoundFlags`, `float AttachedSoundRadius`, `byte? Pcode`, `ReadOnlyMemory<byte> GenericData`, `int? LinksetPrimCount`, `byte[]? TextColor`, `Vector3? Velocity`, `Vector3? Acceleration`, `Vector3? AngularVelocity`, `ObjectClickAction? ClickAction`, `PrimitiveKind? Kind`, `byte? AttachmentState`, `IReadOnlyDictionary<string,string>? NameValues`, `IReadOnlyCollection<string>? ReadOnlyNameValues`, `byte[]? TextureEntry`, `ObjectShapeParameters? Shape`, `SimExtraParams? ExtraParams`.
`Properties` may be null until a full update; `Position` is region-local for roots, parent-relative for children.

`ObjectProperties` (`Client`): `(Guid Id, Guid CreatorId, Guid OwnerId, Guid GroupId, ulong CreationDate, uint BaseMask, uint OwnerMask, uint GroupMask, uint EveryoneMask, uint NextOwnerMask, byte SaleType, int SalePrice, uint Category, short InventorySerial, Guid ItemId, Guid FolderId, Guid FromTaskId, Guid LastOwnerId, string Name, string Description, string TouchName, string SitName)` + `int OwnershipCost`, `byte AggregatePermissions`, `byte AggregateTexturePermissions`, `byte AggregateOwnerTexturePermissions`, `IReadOnlyList<Guid> TextureIds`.
`ObjectPropertiesFamily` (`Client`): `(Guid ObjectId, Guid OwnerId, Guid GroupId, uint BaseMask, uint OwnerMask, uint GroupMask, uint EveryoneMask, uint NextOwnerMask, int OwnershipCost, byte SaleType, int SalePrice, uint Category, Guid LastOwnerId, string Name, string Description)` + `uint RequestFlags`.
`ObjectPayPrice(Guid ObjectId, int DefaultPayPrice, IReadOnlyList<int> PayButtons)`.
`ObjectInventoryItem(InventoryItemDetails Details, bool? Running, bool? Faulted, string? Runtime)`; `ObjectInventorySnapshot(Guid ObjectId, short Serial, IReadOnlyList<ObjectInventoryItem> Items)`.

## Create, rez, delete, duplicate

| Signature | Purpose |
|---|---|
| `public Task<WorldObjectSnapshot> CreateAsync(ObjectCreation creation, CancellationToken cancellationToken = default)` | Creates a primitive and confirms selected owned state. |
| `public Task<WorldObjectSnapshot> RezInventoryAsync(Guid itemId, InventoryObjectPlacement placement, CancellationToken cancellationToken = default)` | Rezzes a personal single-root object; non-copyable/Trash items are removed from inventory. |
| `public Task<WorldObjectSnapshot> RezFromNotecardAsync(Guid notecardItemId, Guid objectId, Guid itemId, uint itemFlags, uint groupMask, uint everyoneMask, uint nextOwnerMask, InventoryObjectPlacement placement, CancellationToken cancellationToken = default)` | Rezzes an embedded notecard object. |
| `public Task<WorldObjectSnapshot> RezTaskInventoryAsync(Guid objectId, Guid itemId, InventoryObjectPlacement placement, CancellationToken cancellationToken = default)` | Rezzes a copyable/transferable task item, saving the copy back into the source object. |
| `public Task<WorldObjectSnapshot> DuplicateAsync(Guid objectId, Vector3 offset, CancellationToken cancellationToken = default)` | Duplicates one root by offset, selects copy. |
| `public Task<WorldObjectSnapshot> DuplicateAsync(Guid objectId, Vector3 offset, bool selectCopy, CancellationToken cancellationToken = default)` | Same with explicit copy selection. |
| `public Task<WorldObjectSnapshot> DuplicateOnRayAsync(Guid objectId, ObjectDuplicateRay ray, CancellationToken cancellationToken = default)` | Duplicates along create ray. |
| `public Task<WorldObjectSnapshot> DuplicateOnRayAsync(Guid objectId, ObjectDuplicateRay ray, bool selectCopy, CancellationToken cancellationToken = default)` | Same with explicit selection. |
| `public Task<IReadOnlyList<WorldObjectSnapshot>> DuplicateObjectsAsync(IReadOnlyList<Guid> objectIds, Vector3 offset, bool selectCopies = true, CancellationToken cancellationToken = default)` | Batched duplicate with offset (254 roots per packet). |
| `public Task<IReadOnlyList<WorldObjectSnapshot>> DuplicateObjectsOnRayAsync(IReadOnlyList<Guid> objectIds, ObjectDuplicateRay ray, bool selectCopies = true, CancellationToken cancellationToken = default)` | Batched ray duplicate. |
| `public Task<Guid> DeRezAsync(IReadOnlyList<Guid> objectIds, ObjectDeRezDestination destination, Guid destinationId = default, CancellationToken cancellationToken = default)` | **Destructive (delete/take/return) batched de-rez**; returns transaction id. |
| `public Task DeleteAsync(Guid objectId, CancellationToken cancellationToken = default)` | **Destructive**; waits for scene removal. |
| `public Task DeleteAsync(Guid objectId, bool force, CancellationToken cancellationToken = default)` | Delete with force flag. |
| `public Task UndoAsync(IReadOnlyList<Guid> objectIds, bool editLinkedParts = false, CancellationToken cancellationToken = default)` | Undo per region. |
| `public Task RedoAsync(IReadOnlyList<Guid> objectIds, bool editLinkedParts = false, CancellationToken cancellationToken = default)` | Redo per region. |
| `public Task<ObjectLinksetSnapshot> LinkAsync(Guid rootId, IReadOnlyList<Guid> childRootIds, CancellationToken cancellationToken = default)` | Links 2-256 roots. |
| `public Task<IReadOnlyList<WorldObjectSnapshot>> UnlinkAsync(IReadOnlyList<Guid> objectIds, CancellationToken cancellationToken = default)` | Unlinks 1-256 parts. |
| `public Task<InventoryItem> TakeCopyAsync(Guid objectId, Guid destinationFolderId, CancellationToken cancellationToken = default)` | Copies an owned object into inventory while retaining the world object. |

## Transform, selection, drag, touch

| Signature | Purpose |
|---|---|
| `public Task<WorldObjectSnapshot> SetTransformAsync(Guid objectId, ObjectTransform transform, CancellationToken cancellationToken = default)` | Root position/rotation/scale edit, confirms state. |
| `public Task<IReadOnlyList<WorldObjectSnapshot>> SetTransformsAsync(IReadOnlyList<ObjectBatchTransform> transforms, CancellationToken cancellationToken = default)` | Batched root transforms (254/region). |
| `public Task<WorldObjectSnapshot> SetPartTransformAsync(Guid objectId, ObjectPartTransform transform, CancellationToken cancellationToken = default)` | Linked child transform relative to root. |
| `public Task<WorldObjectSnapshot> DragAsync(Guid objectId, Vector3 destination, CancellationToken cancellationToken = default)` | Grab/drag/release and requires observed movement. |
| `public Task<WorldObjectSnapshot> DragAsync(Guid objectId, Vector3 destination, TouchSurfaceInfo surface, CancellationToken cancellationToken = default)` | Drag with caller pick. |
| `public Task<IReadOnlyList<ObjectProperties>> SelectAsync(IReadOnlyList<Guid> objectIds, CancellationToken cancellationToken = default)` | Sends ObjectSelect, returns properties; selection persists. |
| `public Task DeselectAsync(IReadOnlyList<Guid>? objectIds = null, CancellationToken cancellationToken = default)` | Deselects ids or the whole selection. |
| `public Task RequestTouchAsync(Guid objectId, CancellationToken cancellationToken = default)` | Menu touch pair without a surface pick. |
| `public Task RequestTouchAsync(Guid objectId, TouchSurfaceInfo surface, CancellationToken cancellationToken = default)` | Touch with caller-computed face/UV/ST. |

## Appearance, texture, media, physics, extras

| Signature | Purpose |
|---|---|
| `public Task<WorldObjectSnapshot> SetPrimitiveKindAsync(Guid objectId, PrimitiveKind kind, CancellationToken cancellationToken = default)` | Changes base shape preset. |
| `public Task<WorldObjectSnapshot> SetMaterialAsync(Guid objectId, ObjectMaterial material, CancellationToken cancellationToken = default)` | Sets legacy material. |
| `public Task<ObjectSurface> SetSurfaceTextureAsync(Guid objectId, int face, Guid textureId, CancellationToken cancellationToken = default)` | Sets one face texture preserving other TE fields. |
| `public Task<ObjectSurfaceFace> GetSurfaceFaceAsync(Guid objectId, int face, CancellationToken cancellationToken = default)` | Reads one face's full TE. |
| `public Task<ObjectSurfaceFace> SetSurfaceFaceAsync(Guid objectId, int face, ObjectSurfaceFace value, CancellationToken cancellationToken = default)` | Replaces all TE fields on a face. |
| `public Task<WorldObjectSnapshot> SetShapeParametersAsync(Guid objectId, ObjectShapeParameters shape, CancellationToken cancellationToken = default)` | Edits packed volume parameters. |
| `public Task SetMaterialOverrideAsync(Guid objectId, int face, string gltfJson, CancellationToken cancellationToken = default)` | Sets one face PBR override JSON. |
| `public Task ClearMaterialOverrideAsync(Guid objectId, int face, CancellationToken cancellationToken = default)` | Clears one face PBR override. |
| `public Task SetMaterialOverridesAsync(IReadOnlyList<ObjectMaterialFaceUpdate> updates, CancellationToken cancellationToken = default)` | Up to 255 face override updates. |
| `public Task ApplyMaterialAssetAsync(Guid objectId, int face, Guid assetId, string? gltfJson = null, CancellationToken cancellationToken = default)` | Applies stored material asset to a face. |
| `public Task ApplyMaterialAssetsAsync(IReadOnlyList<ObjectMaterialAssetUpdate> updates, CancellationToken cancellationToken = default)` | Batched material assets. |
| `public Task<ObjectMedia> GetMediaAsync(Guid objectId, CancellationToken cancellationToken = default)` | Reads all face media settings. |
| `public Task<ObjectMedia> SetMediaAsync(Guid objectId, IReadOnlyList<ObjectMediaEntry> faces, CancellationToken cancellationToken = default)` | Replaces all face media settings and confirms. |
| `public Task<ObjectMediaNavigateResult> NavigateMediaAsync(Guid objectId, int face, string url, CancellationToken cancellationToken = default)` | Navigates one media face. |
| `public Task<WorldObjectSnapshot> SetLightAsync(Guid objectId, ObjectLight light, CancellationToken cancellationToken = default)` | Enables/edits light. |
| `public Task<WorldObjectSnapshot> ClearLightAsync(Guid objectId, CancellationToken cancellationToken = default)` | Turns light off. |
| `public Task<WorldObjectSnapshot> SetFlexibleAsync(Guid objectId, ObjectFlexible flexible, CancellationToken cancellationToken = default)` | Enables flexible path. |
| `public Task<WorldObjectSnapshot> ClearFlexibleAsync(Guid objectId, CancellationToken cancellationToken = default)` | Disables flexible path. |
| `public Task<WorldObjectSnapshot> SetSculptAsync(Guid objectId, ObjectSculpt sculpt, CancellationToken cancellationToken = default)` | Sets sculpt map/type. |
| `public Task<WorldObjectSnapshot> ClearSculptAsync(Guid objectId, CancellationToken cancellationToken = default)` | Removes sculpt. |
| `public Task<WorldObjectSnapshot> SetLightImageAsync(Guid objectId, ObjectLightImage lightImage, CancellationToken cancellationToken = default)` | Sets projector light image. |
| `public Task<WorldObjectSnapshot> ClearLightImageAsync(Guid objectId, CancellationToken cancellationToken = default)` | Removes projector image. |
| `public Task<WorldObjectSnapshot> SetExtendedMeshAsync(Guid objectId, ObjectExtendedMesh extendedMesh, CancellationToken cancellationToken = default)` | Sets ExtendedMesh flag. |
| `public Task<WorldObjectSnapshot> ClearExtendedMeshAsync(Guid objectId, CancellationToken cancellationToken = default)` | Clears ExtendedMesh. |
| `public Task<WorldObjectSnapshot> SetReflectionProbeAsync(Guid objectId, ObjectReflectionProbe probe, CancellationToken cancellationToken = default)` | Sets reflection probe. |
| `public Task<WorldObjectSnapshot> ClearReflectionProbeAsync(Guid objectId, CancellationToken cancellationToken = default)` | Clears reflection probe. |
| `public Task<WorldObjectSnapshot> SetBehaviorAsync(Guid objectId, ObjectBehavior behavior, CancellationToken cancellationToken = default)` | Sets physics/temporary/phantom flags. |
| `public Task<WorldObjectSnapshot> SetIncludeInSearchAsync(Guid objectId, bool includeInSearch, CancellationToken cancellationToken = default)` | Toggles search inclusion. |
| `public Task<IReadOnlyList<WorldObjectSnapshot>> SetIncludeInSearchAsync(IReadOnlyList<Guid> objectIds, bool includeInSearch, CancellationToken cancellationToken = default)` | Batched search inclusion. |

## Permissions, ownership, sale, group

| Signature | Purpose |
|---|---|
| `public Task<ObjectProperties> SetPermissionsAsync(Guid objectId, ObjectPermissionChange change, CancellationToken cancellationToken = default)` | Sets one permission field. |
| `public Task<IReadOnlyList<ObjectProperties>> SetPermissionsAsync(IReadOnlyList<Guid> objectIds, ObjectPermissionChange change, CancellationToken cancellationToken = default)` | Batched permission change. |
| `public Task<ObjectProperties> SetOwnerAsync(Guid objectId, Guid ownerId, Guid groupId, CancellationToken cancellationToken = default, bool bypassPermissions = false)` | Claim/deed/release ownership. **Ownership-changing.** |
| `public Task<IReadOnlyList<ObjectProperties>> SetOwnersAsync(IReadOnlyList<Guid> objectIds, Guid ownerId, Guid groupId, CancellationToken cancellationToken = default, bool bypassPermissions = false)` | Batched ownership change. |
| `public Task<ObjectProperties> ClaimAsync(Guid objectId, Guid? groupId = null, CancellationToken cancellationToken = default)` | Claims object for self. |
| `public Task<ObjectProperties> DelegateToGroupAsync(Guid objectId, Guid groupId, CancellationToken cancellationToken = default)` | Deeds object to group. |
| `public Task<ObjectProperties> ReleaseOwnershipAsync(Guid objectId, CancellationToken cancellationToken = default)` | Releases ownership (destructive; requires estate/god normally). |
| `public Task<ObjectProperties> SetGroupAsync(Guid objectId, Guid groupId, CancellationToken cancellationToken = default)` | Sets/clears object group. |
| `public Task<IReadOnlyList<ObjectProperties>> SetGroupsAsync(IReadOnlyList<Guid> objectIds, Guid groupId, CancellationToken cancellationToken = default)` | Batched group association. |
| `public Task<ObjectProperties> SetSaleInfoAsync(Guid objectId, ObjectSale sale, CancellationToken cancellationToken = default)` | Sets for-sale state. |
| `public Task<IReadOnlyList<ObjectProperties>> SetSaleInfosAsync(IReadOnlyList<Guid> objectIds, ObjectSale sale, CancellationToken cancellationToken = default)` | Batched sale state. |
| `public async Task<MoneyBalance> BuyAsync(Guid objectId, ObjectSaleType? saleType = null, int? salePrice = null, Guid categoryId = default, bool wearNewClothing = false, CancellationToken cancellationToken = default)` | **Spends L$**; re-read properties for ownership completion. |
| `public Task<ObjectPayPrice> GetPayPriceAsync(Guid objectId, CancellationToken cancellationToken = default)` | Reads pay price and quick-pay buttons; no money moves. |
| `public void RequestWearNewClothingOnNextInventoryUpdate()` | Arms contents-buy wear-new-clothing behavior. |

## Click action, name, description

| Signature | Purpose |
|---|---|
| `public Task<WorldObjectSnapshot> SetClickActionAsync(Guid objectId, ObjectClickAction action, CancellationToken cancellationToken = default)` | Sets the click action for one object. |
| `public Task<IReadOnlyList<WorldObjectSnapshot>> SetLinksetClickActionAsync(Guid objectId, ObjectClickAction action, CancellationToken cancellationToken = default)` | Sets the same click action on every prim of the linkset. |
| `public Task<IReadOnlyList<WorldObjectSnapshot>> SetClickActionsAsync(IReadOnlyList<Guid> objectIds, ObjectClickAction action, CancellationToken cancellationToken = default)` | Sets click action on several nodes, including linked children. |
| `public Task<ObjectProperties> SetNameAsync(Guid objectId, string name, CancellationToken cancellationToken = default)` | Renames an owned object (max 63 UTF-8 bytes). |
| `public Task<ObjectProperties> SetDescriptionAsync(Guid objectId, string description, CancellationToken cancellationToken = default)` | Sets the object description (max 127 UTF-8 bytes). |

## Attachments

| Signature | Purpose |
|---|---|
| `public Task<WorldObjectSnapshot> AttachAsync(Guid objectId, AttachmentPoint point, Quaternion? rotation = null, bool addToExisting = true, CancellationToken cancellationToken = default)` | Attaches a world root. |
| `public Task<IReadOnlyList<WorldObjectSnapshot>> AttachAsync(IReadOnlyList<Guid> objectIds, AttachmentPoint point, bool addToExisting = true, CancellationToken cancellationToken = default)` | Batched attach. |
| `public Task<WorldObjectSnapshot> DropAttachmentAsync(Guid objectId, CancellationToken cancellationToken = default)` | Drops an attachment into the world. |
| `public Task<bool> DropAttachmentsAsync(IReadOnlyList<Guid> objectIds, CancellationToken cancellationToken = default)` | Batched drop. |
| `public Task DetachAttachmentAsync(Guid objectId, CancellationToken cancellationToken = default)` | Detaches back to inventory (new item not identified by a reply). |
| `public Task DetachAttachmentsAsync(IReadOnlyList<Guid> objectIds, CancellationToken cancellationToken = default)` | Batched detach. |

`AttachmentPoint` (`Client`, byte values): 0 default; body 1-30; HUD 31-38; 39 neck; 40 avatar center;
41 `LeftHandRing1`; 42 `RightHandRing1`; 43 `TailBase`; 44 `TailTip`; 45 `LeftWing`; 46 `RightWing`;
47 `FaceJaw`; 48 `FaceLeftEar`; 49 `FaceRightEar`; 50 `FaceLeftEye`; 51 `FaceRightEye`; 52 `Tongue`;
53 `Groin`; 54 `LeftHindFoot`; 55 `RightHindFoot`. `AttachmentStateCodec.Decode` swaps the
ObjectUpdate state nibbles into this numbering.

## Spin, scripts, task inventory, costs, physics

| Signature | Purpose |
|---|---|
| `public Task StartSpinAsync(Guid objectId, CancellationToken cancellationToken = default)` | Starts viewer spin tool. |
| `public Task<Quaternion> SpinByAsync(Guid objectId, float yawRadians, float pitchRadians, Vector3 pitchAxis, CancellationToken cancellationToken = default)` | Applies one spin delta, returns sent rotation. |
| `public Task SpinToAsync(Guid objectId, Quaternion rotation, CancellationToken cancellationToken = default)` | Sets absolute spin rotation. |
| `public Task StopSpinAsync(Guid objectId, CancellationToken cancellationToken = default)` | Stops spin. |
| `public Task<ObjectScriptInsertionResult> InsertScriptAsync(Guid objectId, Guid inventoryItemId, bool running = false, CancellationToken cancellationToken = default)` | Copies personal LSL into an object. |
| `public Task<ObjectInventoryItem> CreateScriptAsync(Guid objectId, string name, string description = "", bool enabled = false, CancellationToken cancellationToken = default)` | Creates default LSL script item. |
| `public Task<ObjectInventoryItem> CreateScriptAsync(Guid objectId, string name, string description, bool enabled, ScriptLanguage language, Guid? templateItemId = null, CancellationToken cancellationToken = default)` | Creates LSL/Lua script item with optional template. |
| `public Task<ObjectScriptSource> GetScriptSourceAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)` | Downloads task script source. |
| `public Task<ObjectScriptState> GetScriptStateAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)` | Reads script running/runtime state. |
| `public Task<ObjectScriptState> SetScriptRunningAsync(Guid objectId, Guid itemId, bool running, CancellationToken cancellationToken = default)` | Starts/stops a script. |
| `public Task RequestScriptResetAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)` | Queues script reset (completion not execution proof). |
| `public Task<ObjectScriptCompilationResult> UploadScriptAsync(Guid objectId, Guid itemId, string source, bool running = false, CancellationToken cancellationToken = default)` | Saves source and requests compilation. |
| `public Task<ObjectScriptCompilationResult> UploadScriptAsync(Guid objectId, Guid itemId, string source, bool running, string target, Guid experience, CancellationToken cancellationToken = default)` | Saves with compile target and associated experience. |
| `public Task<Guid?> GetScriptExperienceAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)` | Reads a script's associated experience, null when none. |
| `public Task<IReadOnlyDictionary<Guid, LegacyMaterial>> GetAllLegacyMaterialsAsync(CancellationToken cancellationToken = default)` | Reads region's legacy bluff materials. |
| `public Task<IReadOnlyDictionary<Guid, LegacyMaterial>> GetLegacyMaterialsAsync(IReadOnlyList<Guid> materialIds, CancellationToken cancellationToken = default)` | Reads selected legacy materials. |
| `public Task SetLegacyFaceMaterialsAsync(IReadOnlyList<LegacyFaceMaterialUpdate> updates, CancellationToken cancellationToken = default)` | Sets/clears legacy materials on faces (null clears). |
| `public Task<ObjectInventoryItem> CreateGestureAsync(Guid objectId, string name, string description = "", CancellationToken cancellationToken = default)` | Creates task gesture item. |
| `public Task<ObjectInventoryItem> CreateNotecardAsync(Guid objectId, string name, string description = "", CancellationToken cancellationToken = default)` | Creates task notecard. |
| `public Task<ObjectInventoryItem> CreateMaterialAsync(Guid objectId, string name, string description = "", CancellationToken cancellationToken = default)` | Creates task material item. |
| `public Task<ObjectInventoryItem> CreateSettingsAsync(Guid objectId, string name, string description = "", CancellationToken cancellationToken = default)` | Creates task settings item. |
| `public Task<ObjectInventoryItem> InsertGestureAsync(Guid objectId, Guid inventoryItemId, CancellationToken cancellationToken = default)` | Copies personal gesture into task inventory. |
| `public Task<ObjectInventoryItem> InsertMaterialAsync(Guid objectId, Guid inventoryItemId, CancellationToken cancellationToken = default)` | Copies personal material. |
| `public Task<ObjectInventoryItem> InsertSettingsAsync(Guid objectId, Guid inventoryItemId, CancellationToken cancellationToken = default)` | Copies personal settings. |
| `public Task<ObjectInventoryItem> InsertNotecardAsync(Guid objectId, Guid inventoryItemId, CancellationToken cancellationToken = default)` | Copies personal plain notecard. |
| `public Task<ObjectInventoryItem> InsertInventoryItemAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)` | Generic personal -> task insert. |
| `public Task<Guid> SaveGestureAsync(Guid objectId, Guid itemId, GestureFile gesture, CancellationToken cancellationToken = default)` | Saves task gesture, returns new asset id. |
| `public Task<Guid> SaveMaterialAsync(Guid objectId, Guid itemId, MaterialAsset material, CancellationToken cancellationToken = default)` | Saves task material. |
| `public Task<Guid> SaveSettingsAsync(Guid objectId, Guid itemId, LlsdXml.Value settings, CancellationToken cancellationToken = default)` | Saves task settings. |
| `public Task<ObjectNotecard> SaveNotecardAsync(Guid objectId, Guid itemId, string text, CancellationToken cancellationToken = default)` | Replaces task notecard text. |
| `public Task<ObjectGestureAsset> GetGestureAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)` | Reads task gesture. |
| `public Task<ObjectMaterialAsset> GetMaterialAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)` | Reads task material. |
| `public Task<ObjectSettingsAsset> GetSettingsAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)` | Reads task settings. |
| `public Task<ObjectNotecard> GetNotecardAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)` | Reads task notecard. |
| `public Task<InventoryItem> CopyInventoryItemAsync(Guid objectId, Guid itemId, Guid destinationFolderId, CancellationToken cancellationToken = default)` | Copies task item to personal inventory. |
| `public Task<InventoryItem> MoveInventoryItemAsync(Guid objectId, Guid itemId, Guid destinationFolderId, CancellationToken cancellationToken = default)` | Moves task item to personal inventory (non-copyable removed). |
| `public Task<ObjectInventoryItem> UpdateInventoryMetadataAsync(Guid objectId, Guid itemId, string? name = null, string? description = null, CancellationToken cancellationToken = default)` | Renames/edits task item. |
| `public Task<ObjectInventoryItem> UpdateInventoryItemAsync(Guid objectId, Guid itemId, ObjectInventoryItemEdit edit, CancellationToken cancellationToken = default)` | Edits task item masks/flags/sale. |
| `public Task<ObjectInventorySnapshot> RemoveInventoryItemAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)` | **Permanently removes** a task item; not moved to Trash. |
| `public Task<IReadOnlyList<ServerObjectCost>> GetServerCostsAsync(IReadOnlyList<Guid> objectIds, CancellationToken cancellationToken = default)` | Server resource/physics weights. |
| `public Task<IReadOnlyList<ObjectCostFetch>> GetServerCostResultsAsync(IReadOnlyList<Guid> objectIds, CancellationToken cancellationToken = default)` | Per-object cost outcomes incl. errors. |
| `public Task<SelectionCost> GetSelectionCostAsync(IReadOnlyList<Guid> objectIds, bool roots = true, CancellationToken cancellationToken = default)` | Selected-roots/prims totals. |
| `public Task<ObjectPhysicsSnapshot> GetPhysicsAsync(Guid objectId, CancellationToken cancellationToken = default)` | Reads physics parameters. |
| `public Task<IReadOnlyList<ObjectPhysicsFetch>> GetPhysicsResultsAsync(IReadOnlyList<Guid> objectIds, CancellationToken cancellationToken = default)` | Batched physics outcomes. |
| `public Task<ObjectPhysicsSnapshot> SetPhysicsAsync(Guid objectId, ObjectPhysicsChange change, CancellationToken cancellationToken = default)` | Edits physics parameters/flags. |
| `public Task SetInterestListModeAsync(InterestListMode mode, CancellationToken cancellationToken = default)` | Default vs Full360 streaming. |
| `public Task ResetInterestListAsync(CancellationToken cancellationToken = default)` | Resets full-region interest. |

## Objects enums and helper records (`Client` unless noted)

```csharp
public enum PrimitiveKind { Cube, Cylinder, Sphere, Torus, Prism, Pyramid, Tetrahedron, CylinderHemi,
    Cone, ConeHemi, SphereHemi, Tube, Ring }
public enum ObjectMaterial : byte { Stone, Metal, Glass, Wood, Flesh, Plastic, Rubber, Light }
public enum ObjectPlacement { SurfacePoint, Raycast }
[Flags] public enum ObjectFlags : uint { None=0, Physics=1, CreateSelected=1<<1, CanModify=1<<2,
    CanCopy=1<<3, HasOwner=1<<4, OwnedByYou=1<<5, Scripted=1<<6, HandlesTouch=1<<7, CanMove=1<<8,
    TakesMoney=1<<9, Phantom=1<<10, InventoryEmpty=1<<11, AffectsNavigation=1<<12, Character=1<<13,
    VolumeDetect=1<<14, IncludeInSearch=1<<15, AllowInventoryDrop=1<<16, CanTransfer=1<<17,
    GroupOwned=1<<18, OwnerModify=1u<<28, Temporary=1u<<29 }
public enum ObjectClickAction : byte { Touch=0, Sit=1, Buy=2, Pay=3, Open=4, Play=5,
    OpenMedia=6, Zoom=7, Disabled=8, Ignore=9 }
public enum ObjectSaleType : byte { NotForSale=0, Original=1, Copy=2, Contents=3 }
public enum ObjectDeRezDestination : byte { SaveIntoAgentInventory=0, AcquireToAgentInventory=1,
    SaveIntoTaskInventory=2, Attachment=3, TakeIntoAgentInventory=4, ForceToGodInventory=5, Trash=6,
    AttachmentToInventory=7, AttachmentExists=8, ReturnToOwner=9, ReturnToLastOwner=10 }
public enum ScriptLanguage : byte { Lsl = 0, Lua = 1 }
public enum InterestListMode { Default, Full360 }
public enum SceneChange { Added, Moved, Updated, Removed }
[Flags] public enum ObjectPermissionBits : uint { None=0, Transfer=1u<<13, Modify=1u<<14, Copy=1u<<15, Move=1u<<19 }
public enum ObjectPermissionField : byte { Base=1, Owner=2, Group=4, Everyone=8, NextOwner=16 }
public enum ObjectPhysicsShapeType : byte { Primitive=0, None=1, ConvexHull=2 }
```

`ObjectCreation(Vector3 Position)` + `PrimitiveKind Kind = Cube`, `Vector3 Scale = (0.5f)`, `Quaternion? Rotation`, `ObjectMaterial Material = Wood`, `Guid GroupId`, `ObjectPlacement Placement = SurfacePoint`, `Vector3? RayStart`, `ulong RegionHandle`, `Guid RayTargetId`.
`InventoryObjectPlacement(Vector3 Position)` + `Guid GroupId`, `ObjectPlacement Placement = SurfacePoint`, `Vector3? RayStart`, `ulong RegionHandle`, `Guid RayTargetId`, `bool SelectOnRez`.
`ObjectTransform(Vector3? Position = null, Quaternion? Rotation = null, Vector3? Scale = null)` + `bool ApplyToLinkedSet = true`, `bool UniformScale`; `ObjectPartTransform` same positional + `UniformScale`; `ObjectBatchTransform(Guid ObjectId, ObjectTransform Transform)`.
`ObjectPermissionChange(ObjectPermissionField Field, ObjectPermissionBits Mask, bool Enabled)` + `bool Override`.
`ObjectSale(ObjectSaleType Type, int Price)`.
`ObjectBehavior(bool? Physics = null, bool? Temporary = null, bool? Phantom = null)`.
`ObjectShapeParameters` (init properties): `PathCurve=0x10`, `ProfileCurve=1`, `PathBegin`, `PathEnd`, `PathScaleX=100`, `PathScaleY=100`, `PathShearX`, `PathShearY`, `PathTwist`, `PathTwistBegin`, `PathRadiusOffset`, `PathTaperX`, `PathTaperY`, `PathRevolutions`, `PathSkew`, `ProfileBegin`, `ProfileEnd`, `ProfileHollow` (wire quanta).
`ObjectLinksetSnapshot(WorldObjectSnapshot Root, IReadOnlyList<WorldObjectSnapshot> RequestedParts)`.
`ObjectSurface(Guid ObjectId, int Face, Guid TextureId, int FaceCount)`.
`ObjectSurfaceFace(Guid TextureId, byte Red, byte Green, byte Blue, byte Alpha, float ScaleS, float ScaleT, short OffsetS, short OffsetT, short Rotation, byte BumpShinyFullbright, byte MediaFlags, byte Glow, Guid MaterialId)` + `Bumpmap`, `Fullbright`, `Shiny`, `Media`, `TexGen`.
`ObjectDuplicateRay(Vector3 RayStart, Vector3 RayEnd)`.
`ObjectLight(byte Red, byte Green, byte Blue, byte Alpha, float Radius, float Cutoff, float Falloff)`.
`ObjectFlexible(float Tension, float AirFriction, float Gravity, float WindSensitivity, Vector3 UserForce, int SimulateLod = 0)`.
`ObjectSculpt(Guid TextureId, byte SculptType)`.
`ObjectLightImage(Guid TextureId, Vector3 Direction)`.
`ObjectExtendedMesh(bool AnimatedMeshEnabled)`.
`ObjectReflectionProbe(float Ambiance, float ClipDistance, bool BoxVolume = false, bool Dynamic = false, bool Mirror = false)`.
`ObjectScriptState(Guid ObjectId, Guid ItemId, bool Running, bool? Mono, bool? Luau, bool? LuauLanguage)`.
`ObjectScriptSource(Guid ObjectId, Guid ItemId, Guid AssetId, string Source, int PacketCount)`.
`ObjectScriptCompilationResult(Guid ObjectId, Guid ItemId, Guid AssetId, bool Compiled, IReadOnlyList<string> Errors, ObjectScriptState? State)`.
`ObjectScriptInsertionResult(Guid ObjectId, Guid SourceItemId, ObjectInventoryItem Item, Guid AssetId, ObjectScriptState State)`.
`ObjectNotecard(Guid ObjectId, Guid ItemId, Guid AssetId, string Text, int PacketCount)`.
`ObjectGestureAsset(Guid ObjectId, Guid ItemId, Guid AssetId, GestureFile Gesture)`.
`ObjectMaterialAsset(Guid ObjectId, Guid ItemId, Guid AssetId, MaterialAsset Material)`.
`ObjectSettingsAsset(Guid ObjectId, Guid ItemId, Guid AssetId, string SettingsType, LlsdXml.Value Settings)`.
`ObjectInventoryItemEdit` (init): `string? Name`, `string? Description`, `uint? GroupMask`, `uint? EveryoneMask`, `uint? NextOwnerMask`, `uint? Flags`, `ObjectSaleType? SaleType`, `int? SalePrice`.
`ObjectMaterialOverrideEvent(ulong RegionHandle, uint LocalId, Guid? ObjectId, IReadOnlyList<ObjectMaterialFaceOverride> Faces)`; `ObjectMaterialFaceOverride(int Face, IReadOnlyList<Guid> Textures, IReadOnlyList<double> BaseColor, IReadOnlyList<double> EmissiveColor, double? MetallicFactor, double? RoughnessFactor)` + `int? AlphaMode`, `double? AlphaCutoff`, `bool? DoubleSided`, `IReadOnlyList<ObjectTextureTransformOverride> TextureTransforms`.
`ObjectMaterialFaceUpdate(Guid ObjectId, int Face, string GltfJson)`, `ObjectMaterialAssetUpdate(Guid ObjectId, int Face, Guid AssetId, string? GltfJson = null)`.
`ObjectMedia` (`Http`): `(Guid ObjectId, int Version, IReadOnlyList<ObjectMediaEntry> Faces)`; `ObjectMediaEntry` (`Http`, init): `AltImageEnable`, `Controls`, `CurrentUrl`, `HomeUrl`, `AutoLoop`, `AutoPlay`, `AutoScale`, `AutoZoom`, `FirstClickInteract`, `WidthPixels`, `HeightPixels`, `WhitelistEnable`, `IReadOnlyList<string> Whitelist`, `PermsInteract`, `PermsControl`. `ObjectMediaNavigateResult(ObjectMediaNavigateOutcome Outcome, int? ErrorCode, string? ErrorMessage)`; enum `ObjectMediaNavigateOutcome { Accepted, Bounced, Rejected }`.
`ObjectPhysicsSnapshot(Guid ObjectId, ObjectPhysicsShapeType ShapeType, float? Density, float? Friction, float? Restitution, float? GravityMultiplier)`, `ObjectPhysicsChange(ObjectPhysicsShapeType? ShapeType = null, float? Density = null, float? Friction = null, float? Restitution = null, float? GravityMultiplier = null)`.
`ServerObjectCost(Guid ObjectId, float ResourceCost, float LinkedSetResourceCost, float PhysicsCost, float LinkedSetPhysicsCost)`, `ObjectCostFetch(Guid ObjectId, ServerObjectCost? Cost, string? ErrorIdentifier, string? ErrorMessage)` + `Succeeded`, `SelectionCost(float Physics, float Streaming, float Simulation)`, `ObjectPhysicsData(byte ShapeType, float? Density, float? Friction, float? Restitution, float? GravityMultiplier)` (`Http`), `ObjectPhysicsFetch(Guid ObjectId, ObjectPhysicsData? Data, string? ErrorIdentifier, string? ErrorMessage)` + `Succeeded`.
`LegacyMaterial(Guid NormalMap, float NormalOffsetX, float NormalOffsetY, float NormalRepeatX, float NormalRepeatY, float NormalRotation, Guid SpecularMap, float SpecularOffsetX, float SpecularOffsetY, float SpecularRepeatX, float SpecularRepeatY, float SpecularRotation, byte SpecularRed, byte SpecularGreen, byte SpecularBlue, byte SpecularAlpha, int SpecularExponent, int EnvironmentIntensity, int DiffuseAlphaMode, int AlphaMaskCutoff)` + static `Default`.
`LegacyFaceMaterialUpdate(uint LocalId, int Face, LegacyMaterial? Material)`.
`TouchSurfaceInfo` (`Wire`, readonly record struct): `(Vector3 UvCoord, Vector3 StCoord, int FaceIndex, Vector3 Position, Vector3 Normal, Vector3 Binormal)` + static `Unknown`.
`public static class ObjectRequestFlags` (`Client`): `ComplaintReport = 0x1 << 1`, `Pay = 0x1 << 2`.

## Object events (`Client`)

- `ObjectChangedEvent(SceneChange Change, WorldObjectSnapshot Object)` - object add/move/update/remove (objects only).
- `InventoryObjectRezzedEvent(Guid ItemId, Guid ObjectId, bool InventoryReferenceMatched)` + `bool RemovedFromInventory`.
- `ObjectDeRezRequestedEvent(Guid TransactionId, ObjectDeRezDestination Destination, IReadOnlyList<Guid> ObjectIds)`.
- `ObjectOperationUnconfirmedEvent(string Operation, Guid? ObjectId, string Code)`.
- `ObjectDraggedEvent(Guid ObjectId, Vector3 RequestedDestination, WorldObjectSnapshot Result)`.
- `ObjectSurfaceUpdatedEvent(ObjectSurface Surface)`, `ObjectSurfaceFaceUpdatedEvent(Guid ObjectId, int Face, ObjectSurfaceFace FaceState)`.
- `ObjectSaleUpdatedEvent(Guid ObjectId, ObjectSale Sale)`.
- `ObjectSelectionChangedEvent(IReadOnlyList<Guid> SelectedIds)`, `ObjectHistoryRequestedEvent(bool Redo, IReadOnlyList<Guid> ObjectIds)`.
- `ObjectInventoryChangedEvent(Guid ObjectId, ObjectInventorySnapshot Inventory, string Reason)`, `ObjectInventoryReadEvent(Guid ObjectId, short Serial, bool Conditional, bool NotModified)`.
- `ObjectInventoryItemInsertedEvent`, `ObjectInventoryItemRemovedEvent`, `ObjectInventoryItemCopiedEvent`, `ObjectInventoryItemMetadataChangedEvent`.
- `ObjectScriptStateEvent`, `ObjectScriptSourceEvent`, `ObjectScriptCompilationEvent`, `ObjectScriptInsertedEvent`, `ObjectScriptResetRequestedEvent`.
- `ObjectNotecardReadEvent`, `ObjectNotecardInsertedEvent`.
- `ObjectMaterialOverrideEvent`, `ObjectMediaUpdatedEvent`, `ObjectMediaNavigatedEvent`, `ObjectMediaNavigateFailedEvent`.
- `ObjectPhysicsPropertiesChangedEvent(ObjectPhysicsSnapshot Physics)`, `ObjectExtraParamsUpdatedEvent(Guid ObjectId, SimExtraParamType Type, WorldObjectSnapshot Result)`.
- `ObjectPayPriceEvent(ObjectPayPrice Price)`, `ObjectSpinStartedEvent(Guid ObjectId, Quaternion Rotation)`, `ObjectSpinStoppedEvent(Guid ObjectId)`.
- `ObjectPropertiesFamilyReceivedEvent(ObjectPropertiesFamily Family)`, `ObjectTouchRequestedEvent(Guid ObjectId)`.

---

# 9. AppearanceClient - self appearance and outfits

Source: `LibFopSLop.Client/AppearanceClient.cs`, `AppearanceEvents.cs`, `OutfitComposition.cs`

| Signature | Purpose |
|---|---|
| `public SelfAppearance? Self { get; }` | **Latest accepted self appearance snapshot**; null until received, updated by server. |
| `public Task<InventoryContents> FetchCurrentOutfitAsync(CancellationToken cancellationToken = default)` | Reads Current Outfit Folder contents (no cached snapshot). |
| `public Task<AttachmentResourcesResult> GetAttachmentResourcesAsync(CancellationToken cancellationToken = default)` | Per-attachment script memory/URL usage. |
| `public Task<(InventoryItem Item, OutfitChangeResult Outfit)> WearLibraryItemAsync(Guid itemId, Guid destinationFolderId, CancellationToken cancellationToken = default)` | Copies a Library wearable and adds it to the outfit. |
| `public Task<OutfitChangeResult> ApplyFolderAsync(Guid folderId, OutfitFolderMode mode, CancellationToken cancellationToken = default)` | Applies an outfit folder (`Add` or `Replace`); queues sim changes and requests bake. |
| `public Task AttachItemAsync(Guid itemId, AttachmentPoint point, bool add = true, CancellationToken cancellationToken = default)` | Attaches an inventory object; completion only means packet queued. |
| `public Task<OutfitChangeResult> AddItemAsync(Guid itemId, bool replace = false, CancellationToken cancellationToken = default)` | Adds personal item to COF; `replace` replaces same clothing layers. |
| `public Task<OutfitChangeResult> RemoveItemAsync(Guid linkId, CancellationToken cancellationToken = default)` | Removes a COF link, not its target. |
| `public Task<OutfitChangeResult> ReplaceItemAsync(Guid linkId, Guid itemId, CancellationToken cancellationToken = default)` | Replaces a COF link target. |
| `public Task<OutfitChangeResult> MoveClothingLayerAsync(Guid linkId, int index, CancellationToken cancellationToken = default)` | Reorders a clothing layer (0-based within wearable type). |
| `public Task<OutfitChangeResult> SetGestureActiveAsync(Guid itemId, bool active, CancellationToken cancellationToken = default)` | Toggles gesture in outfit and queues sim activation. |
| `public IReadOnlyList<LoginGesture> GetLoginActiveGestures()` | Gestures active at login (item/asset ids). |
| `public Task<SavedOutfitResult> SaveCurrentOutfitAsync(CancellationToken cancellationToken = default)` | Saves current outfit to its existing base. |
| `public Task<SavedOutfitResult> SaveCurrentOutfitAsAsync(string name, CancellationToken cancellationToken = default)` | Creates a saved outfit in My Outfits. |

`AttachmentPoint` (`Client`, byte enum): `Default=0, Chest=1, Skull=2, LeftShoulder=3, RightShoulder=4, LeftHand=5, RightHand=6, LeftFoot=7, RightFoot=8, Spine=9, Pelvis=10, Mouth=11, Chin=12, LeftEar=13, RightEar=14, LeftEyeball=15, RightEyeball=16, Nose=17, RightUpperArm=18, RightForearm=19, LeftUpperArm=20, LeftForearm=21, RightHip=22, RightUpperLeg=23, RightLowerLeg=24, LeftHip=25, LeftUpperLeg=26, LeftLowerLeg=27, Stomach=28, LeftPec=29, RightPec=30, HudCenter2=31, HudTopRight=32, HudTop=33, HudTopLeft=34, HudCenter=35, HudBottomLeft=36, HudBottom=37, HudBottomRight=38, Neck=39, AvatarCenter=40`.

`public enum OutfitFolderMode { Replace, Add }` (`Client`).
`SelfAppearance(int AppearanceVersion, int CofVersion, uint Flags, Vector3? HoverHeight, IReadOnlyList<AvatarAttachment> Attachments)`; `AvatarAttachment(Guid ObjectId, byte AttachmentPoint)`. `ObjectId` is the attachment object's UUID; use the object's `AttachItemID` name-value to find the inventory item. The historical `ItemId` property is an alias.
`OutfitChangeResult(InventoryContents CurrentOutfit, bool LinksChanged, OutfitInitializationStage? BakeStage, int SimulatorRequestsQueued = 0)`.
`SavedOutfitResult(InventoryContents SavedOutfit, OutfitChangeResult CurrentOutfit)`.
`LoginGesture(Guid ItemId, Guid AssetId)` (`Http`).
`AttachmentResourcesResult(IReadOnlyList<AttachmentResourceEntry> Attachments, AttachmentResourceSummary? Summary)`; `AttachmentResourceEntry(string Location, IReadOnlyList<AttachmentResourceObject> Objects)`; `AttachmentResourceObject(Guid Id, string Name, long MemoryBytes, int UrlCount)`; `AttachmentResourceSummary(long? MemoryUsedBytes, long? MemoryAvailableBytes, int? UrlsUsed, int? UrlsAvailable)`.
`public enum OutfitInitializationStage { Unavailable, AvatarNotObserved, CurrentOutfitFetchFailed, CurrentOutfitEmpty, BakeFailed, BakeRejected, VersionMismatch, BakeAccepted, AlreadyCurrent, SimulatorConfirmed, SimulatorConfirmationTimedOut }`.

Events: `SelfAppearanceReceivedEvent(SelfAppearance Appearance)`, `OutfitInitializationEvent(OutfitInitializationStage Stage, int? CofVersion = null, GridErrorCode? ErrorCode = null, string? Message = null)`, `AvatarAppearanceReceivedEvent(Guid AvatarId, SimSelfAppearance Appearance)`, `WearNewClothingArrivedEvent(IReadOnlyList<Guid> ItemIds)`.

---

# 10. MovementClient

Source: `LibFopSLop.Client/MovementClient.cs`

| Signature | Purpose |
|---|---|
| `public Task<LocalTeleportResult> TeleportWithinRegionAsync(Vector3 position, Vector3? lookAt = null, CancellationToken cancellationToken = default)` | Local teleport inside the 256 m region; requires `TeleportLocal`; clears held input (stand first). |
| `public Task SetInputAsync(MovementControls controls, CancellationToken cancellationToken = default)` | Replaces held controls until next input/stop/sit/stand/disconnect; `None` releases. |
| `public Task WalkToAsync(Vector3 globalPosition, CancellationToken cancellationToken = default)` | **Best-effort direct walk** toward a grid-global point; turns each tick, crosses region borders, completes within 1.5 m horizontally. No pathfinding around obstacles; cancellation stops the approach. |
| `public Task PulseAsync(MovementControls controls, TimeSpan duration, CancellationToken cancellationToken = default)` | Holds input for 100 ms .. 5 s. |
| `public Task JumpAsync(CancellationToken cancellationToken = default)` | 200 ms `Up` pulse. |
| `public Task StopAsync(CancellationToken cancellationToken = default)` | Clears input and sends stop. |
| `public Task SetRunningAsync(bool running, CancellationToken cancellationToken = default)` | Run toggle. |
| `public Task SetFlyingAsync(bool flying, CancellationToken cancellationToken = default)` | Fly toggle. |
| `public Task SitOnGroundAsync(CancellationToken cancellationToken = default)` | Sit on ground. |
| `public Task StandAsync(CancellationToken cancellationToken = default)` | Stand. |
| `public Task<SceneEntity> SitOnAsync(Guid objectId, CancellationToken cancellationToken = default)` | Sit on observed root at zero offset. |
| `public async Task<SceneEntity> SitOnAsync(Guid objectId, Vector3 offset, CancellationToken cancellationToken = default)` | Requests seat, approaches if needed, confirms avatar parenting. |
| `public Task SetThrottleAsync(IReadOnlyList<float> ratesKbps, CancellationToken cancellationToken = default)` | AgentThrottle with fixed channel order (Resend, Land, Wind, Cloud, Task, Texture, Asset). |
| `public Task SetAgentStateAsync(byte state, byte flags = 0, CancellationToken cancellationToken = default)` | Sets the AgentUpdate State byte (LLAgent render state: 0x04 `AGENT_STATE_TYPING`, 0x10 `AGENT_STATE_EDITING`) and Flags (1 hide title, 2 autopilot), then sends an update. Mouselook is a ControlFlags bit (`0x00040000`), not a state value. |
| `public Task SetLookAsync(float yawRadians, float pitchRadians, CancellationToken cancellationToken = default)` | Sets the body yaw and look pitch (mouselook; pitch clamps to ±89°) and sends one AgentUpdate; in mouselook the HeadRotation field carries the camera basis (`LLAgent::getHeadRotation`) instead of the body yaw. |
| `public Task YawAsync(float deltaYawRadians, CancellationToken cancellationToken = default)` | Turns the body by a yaw delta, keeping pitch, and sends one AgentUpdate (LLAgent::yaw). No-op while a script holds either yaw control (bits 8/9); camera steering uses it. |
| `public float DrawDistance { get; }` | AgentUpdate.Far (interest-list radius). |
| `public Task SetDrawDistanceAsync(float meters, CancellationToken cancellationToken = default)` | Changes draw distance and sends update. |

`MovementControls` (`Client`, `[Flags]` uint): `None=0, Forward=1<<0, Backward=1<<1, StrafeLeft=1<<2, StrafeRight=1<<3, Up=1<<4, Down=1<<5, LookUp=1<<6, LookDown=1<<7, TurnLeft=1<<8, TurnRight=1<<9, NudgeForward=1<<19, NudgeBackward=1<<20, NudgeLeft=1<<21, NudgeRight=1<<22`.
`LocalTeleportResult(ulong RegionHandle, Vector3 Position, Vector3 LookAt, uint LocationId, uint Flags, uint PacketSequence)`.
`SceneEntity(Guid Id, ulong RegionHandle, uint LocalId, uint ParentLocalId, Vector3? Position)` + `IReadOnlyDictionary<string,string>? NameValues`, `IReadOnlyCollection<string>? ReadOnlyNameValues`.
Events: `AvatarPositionEvent(ulong RegionHandle, Vector3 Position)` - self position updates; `LocalTeleportCompletedEvent(LocalTeleportResult Teleport)`, `LocalTeleportUnconfirmedEvent(string Code)`, `AvatarSeatedEvent(Guid ObjectId, SceneEntity Avatar)`, `AvatarSitResponseEvent(Guid ObjectId, bool AutoPilot, Vector3 Position, Quaternion Rotation, Vector3 CameraEye, Vector3 CameraAt, bool ForceMouselook)`, `AvatarSitApproachReachedEvent(Guid ObjectId, Vector3 Target)`, `AvatarSeatingUnconfirmedEvent(Guid ObjectId, string Code)`, `AvatarJumpPhaseEvent(AvatarJumpPhase Phase)` (enum `Inactive, Preparing, Airborne, Landing`), `AvatarHoverInitializationEvent(bool Applied, string? FailureCode = null)`.

---

# 11. TeleportClient

Source: `LibFopSLop.Client/TeleportClient.cs`

| Signature | Purpose |
|---|---|
| `public Task CancelAsync(CancellationToken cancellationToken = default)` | Cancels an in-progress teleport. |
| `public Task RequestFromAsync(Guid resident, string text, CancellationToken cancellationToken = default)` | Sends a teleport request IM to a resident. |
| `public Task OfferAsync(Guid resident, string text, CancellationToken cancellationToken = default)` | Offers a teleport to current location (appends CRLF + SLURL). |
| `public Task OfferAsync(IReadOnlyList<Guid> residents, string text, bool appendSlurl = true, CancellationToken cancellationToken = default)` | Batched StartLure to 1-250 residents. |
| `public Task<RegionEnteredEvent> ToRegionAsync(ulong regionHandle, Vector3 position, Vector3 lookAt, CancellationToken cancellationToken = default)` | Teleports to a region handle/position; cancellation sends TeleportCancel and fails. |
| `public Task<RegionEnteredEvent> ToLandmarkAsync(Guid landmarkId, CancellationToken cancellationToken = default)` | Teleports by landmark; empty id is teleport-home. |
| `public Task<RegionEnteredEvent> ToLureAsync(Guid lureId, CancellationToken cancellationToken = default)` | **Accepts a normal teleport offer/lure** (`TeleportFlags.ViaLure`). |
| `public Task<RegionEnteredEvent> ToGodlikeLureAsync(Guid lureId, CancellationToken cancellationToken = default)` | Accepts a godlike lure. |
| `public Task<RegionEnteredEvent> ToLureAsync(Guid lureId, uint teleportFlags, CancellationToken cancellationToken = default)` | Accepts a lure with caller flags. |
| `public Task DeclineOfferAsync(Guid transactionId, CancellationToken cancellationToken = default)` | Declines an observed teleport offer. |

`public static class TeleportFlags` (`Client`): `ViaLure = 0x4`, `ViaGodlikeLure = 0x100`, `DisableCancel = 0x800`.
Offer events: `TeleportMessageEvent(Guid SenderId, string SenderName, Guid TransactionId, TeleportMessageKind Kind, string Text)` + `ulong RegionHandle`, `Vector3? RegionPosition`, `Vector3? LookAt`, `byte? RegionAccess`, `bool RequiresMaturityIncrease`, `bool Godlike`; enum `TeleportMessageKind { Offer, Request, Declined, Accepted }`; `TeleportLureBlockedEvent(Guid SenderId, string SenderName, Guid TransactionId, ulong RegionHandle, byte RegionAccess)`; `TeleportProgressEvent(uint Flags, string Message)`; `ScriptTeleportRequestedEvent(string ObjectName, string SimName, Vector3 Position, Vector3 LookAt, uint Flags)`; `RemoteTeleportAcceptedEvent(ulong DestinationHandle, Vector3 Position)`, `RemoteTeleportCancelledEvent(ulong DestinationHandle, string Code)`, `RemoteTeleportStartedEvent(uint TeleportFlags)`, `RegionTransitionStartedEvent`, `RegionTransitionFailedEvent`.

Accepting a lure: on `TeleportMessageEvent` with `Kind == Offer`, call `ToLureAsync(TransactionId)`; there is no `AcceptOfferAsync` name.

---

# 12. ParcelClient (`client.Parcels`)

Source: `LibFopSLop.Client/ParcelClient.cs`

## Snapshots

| Signature | Purpose |
|---|---|
| `public SimParcelProperties? Current { get; }` | **Agent parcel snapshot**; null until a reply arrives; hovered/selected/collision replies do not replace it. |
| `public SimParcelProperties? Selected { get; }` | Latest selected-parcel reply, possibly from a neighbour region. |
| `public bool IsEstateManager { get; }` | True when the current region handshake marks this agent as an estate manager or sim owner. |
| `public ParcelOverlaySnapshot? CurrentOverlay { get; }` | Decoded 64x64 overlay for the current region, null before first chunk. |
| `public ParcelOverlaySnapshot? GetOverlay(ulong regionHandle)` | Decoded overlay for a region handle. |
| `public ParcelMediaPlaybackState? MediaPlayback { get; }` | Media playback state after last command, null before one. |

## Queries

| Signature | Purpose |
|---|---|
| `public Task<IReadOnlyList<SimPlaceRow>> QueryPlacesAsync(Guid queryId, Guid transactionId, string queryText, uint queryFlags, sbyte category, string simName, CancellationToken cancellationToken = default)` | Legacy PlacesQuery; first reply resolves, all replies also publish `PlacesReplyReceivedEvent`. |
| `public Task<IReadOnlyList<SimPlaceRow>> QueryOwnedPlacesAsync(CancellationToken cancellationToken = default)` | Viewer's startup owned-land query. |
| `public Task<SimLandStatReport> GetLandStatsAsync(uint reportType, uint requestFlags, string filter, CancellationToken cancellationToken = default)` | Top scripts/colliders report (`LandStatFlags`). |
| `public Task<ParcelInfo> RequestParcelInfoAsync(Guid parcelId, CancellationToken cancellationToken = default)` | Reads modern parcel info by parcel UUID. |
| `public Task<SimParcelProperties> GetParcelAtAsync(Vector3 regionLocalPosition, CancellationToken cancellationToken = default)` | Parcel containing a region-local point (active region). |
| `public Task<SimParcelProperties> GetParcelAtAsync(Vector3 regionLocalPosition, ulong regionHandle, CancellationToken cancellationToken = default)` | Parcel at a point from an explicit region circuit. |
| `public Task GetHoveredParcelAsync(Vector3 regionLocalPosition, CancellationToken cancellationToken = default)` | Hover request; reply is `ParcelHoveredEvent` only. |
| `public Task<Guid> GetParcelIdAsync(Vector3 regionLocalPosition, CancellationToken cancellationToken = default)` | Resolves parcel id via RemoteParcelRequest. |
| `public Task<SimParcelProperties> GetParcelByIdAsync(int parcelLocalId, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Reads parcel by local id. |
| `public Task<SimParcelDwell> GetDwellAsync(int parcelLocalId, CancellationToken cancellationToken = default)` | Dwell counter. |
| `public Task<SimParcelDwell> GetDwellAsync(int parcelLocalId, ulong regionHandle, CancellationToken cancellationToken = default)` | Dwell from an explicit region. |
| `public Task<IReadOnlyList<ParcelAccessEntry>> GetAccessListAsync(int parcelLocalId, ParcelAccessListKind kind, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Reads one access/ban/experience section. |
| `public Task<IReadOnlyList<ParcelObjectOwner>> GetObjectOwnersAsync(int parcelLocalId, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Object owner rows (first page completes). |
| `public Task<LandResourceDocuments> GetLandResourcesAsync(Guid parcelId, CancellationToken cancellationToken = default)` | LandResources script summary/details URLs. |
| `public Task<LlsdXml.Value> GetDocumentAsync(Uri endpoint, CancellationToken cancellationToken = default)` | Fetches an absolute HTTPS capability-returned document. |
| `public Task<EstateCovenant> GetCovenantAsync(CancellationToken cancellationToken = default)` | Estate covenant identity. |
| `public Task<string?> GetCovenantTextAsync(CancellationToken cancellationToken = default)` | Downloads/decodes covenant notecard text. |

## Mutations / moderation

| Signature | Purpose |
|---|---|
| `public Task FreezeAvatarAsync(Guid avatarId, bool unfreeze = false, CancellationToken cancellationToken = default)` | Freezes/unfreezes an observed avatar; requires parcel control. |
| `public Task EjectAvatarAsync(Guid avatarId, bool ban = false, CancellationToken cancellationToken = default)` | Ejects (optionally bans) an avatar. |
| `public Task UpdateAccessListAsync(int parcelLocalId, ParcelAccessListKind kind, IReadOnlyList<ParcelAccessEntry> entries, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Replaces one access section (destructive). |
| `public Task ReturnObjectsAsync(int parcelLocalId, ParcelReturnType type, IReadOnlyList<Guid>? ownerIds = null, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | **Returns parcel objects** (destructive). |
| `public Task SelectObjectsAsync(int parcelLocalId, ParcelReturnType type, IReadOnlyList<Guid>? ownerIds = null, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Highlights objects; no state change. |
| `public Task SetOtherCleanTimeAsync(int parcelLocalId, int otherCleanTime, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Sets auto-return time. |
| `public Task ReleaseParcelAsync(int parcelLocalId, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | **Abandons parcel to public land**. |
| `public Task DeedParcelToGroupAsync(int parcelLocalId, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | **Deeds parcel to its group**. |
| `public Task DivideParcelAsync(float west, float south, float east, float north, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Subdivides a parcel. |
| `public Task JoinParcelsAsync(float west, float south, float east, float north, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Joins parcels (area must exceed 16 m2). |
| `public Task ClaimParcelAsync(float west, float south, float east, float north, bool forGroup = false, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | **Claims public land; simulator charges claim price**. |
| `public Task BuyParcelAsync(int parcelLocalId, bool forGroup = false, bool removeContribution = false, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | **Buys a parcel; spends L$**. |
| `public Task BuyPassAsync(int parcelLocalId, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | **Buys a temporary pass; spends L$**. |
| `public Task ReclaimParcelAsync(int parcelLocalId, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Reclaims to region owner. |
| `public Task ModifyLandAsync(ParcelTerrainAction action, float brushSize, float seconds, float height, float west, float south, float east, float north, int parcelLocalId = -1, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | **Terrain edit** (destructive). |
| `public Task UndoLandAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Undoes last terrain edit. |
| `public Task UpdateParcelPropertiesAsync(SimParcelProperties parcel, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Writes parcel settings (name, media, flags, etc.). |

## Parcel types

`SimParcelProperties` (`Wire`): positional `(int RequestResult, int SequenceId, int LocalId, Guid OwnerId, bool IsGroupOwned, Guid GroupId, int Area, uint ParcelFlags, int SalePrice, string Name, string Description, string MusicUrl, string MediaUrl, Guid MediaId, int PassPrice, float PassHours, byte Category, int ClaimPrice, int RentPrice, int OtherCleanTime, int MaxPrims, int TotalPrims, int OwnerPrims, int GroupPrims, int OtherPrims, float PrimBonus, byte LandingType, bool RegionPushOverride, bool DenyAnonymous, bool DenyIdentified, bool DenyTransacted, bool AllowAccessOverride, byte Status)` plus helper properties `AllowsFly`, `AllowsOtherScripts`, `AllowsGroupScripts`, `AllowsCreateObjects`, `AllowsGroupObjects`, `AllowsVoiceChat`, `RestrictsPushObject`, `SoundLocal`, `ContainsPosition(Vector3)`, `UsesAccessList`, `UsesBanList`, `UsesPassList`, `ForSale`, `AllowsTerraform`, `AllowsDeedToGroup`; init properties `MediaType`, `MediaDescription`, `MediaAutoScale`, `MediaWidth`, `MediaHeight`, `MediaLoop`, `MediaCurrentUrl`, `MediaAllowNavigate`, `MediaPreventCameraZoom`, `MediaUrlTimeout`, `SeeAvs`, `AllowAnyAvSounds`, `AllowGroupAvSounds`, `HasNewParcelLimitData`, `SnapSelection`, `SelfCount`, `OtherCount`, `PublicCount`, `uint AuctionId`, `ClaimDate`, `Vector3 AabbMin`, `AabbMax`, `byte[] Bitmap`, `SimWideMaxPrims`, `SimWideTotalPrims`, `SelectedPrims`, `AuthBuyerId`, `SnapshotId`, `UserLocation`, `UserLookAt`, `RegionDenyAgeUnverified`, `ParcelEnvironmentVersion`, `RegionAllowEnvironmentOverride`.
`ParcelInfo` (`Wire`): `(Guid ParcelId, Guid OwnerId, string Name, string Description, int ActualArea, int BillableArea, byte Flags, Vector3 GlobalPosition, string SimName, Guid SnapshotId, float Dwell, int SalePrice, int AuctionId)`.
`SimParcelDwell(int LocalId, Guid ParcelId, float Dwell)` (`Wire`).
`SimPlaceRow` (`Wire`): `(Guid OwnerId, string Name, string Description, int ActualArea, int BillableArea, byte Flags, float GlobalX, float GlobalY, float GlobalZ, string SimName, Guid SnapshotId, float Dwell, int Price)`.
`ParcelAccessEntry(Guid Id, int Time, uint Flags)`.
`ParcelObjectOwner(Guid OwnerId, bool IsGroupOwned, int Count, bool Online)`.
`ParcelMediaState(string Url, Guid MediaId, byte AutoScale, string MediaType, string Description, int Width, int Height, byte Loop)`.
`ParcelMediaPlaybackState(ParcelMediaPlaybackMode Mode, string Url, int LocalId, float Position, byte Loop)`; enum `ParcelMediaPlaybackMode { Stopped, Paused, Playing }`.
`ParcelOverlaySnapshot` (`Client`, class): `ulong RegionHandle`, `int ChunksReceived`, `bool IsComplete`, `byte FlagsAt(Vector3)`, `ParcelOwnershipCell OwnershipAt(Vector3)`, `bool IsOwnedSelf(Vector3)`, `bool IsOwnedGroup(Vector3)`, `bool IsOwnedOther(Vector3)`, `bool IsOwned(Vector3)`, `bool IsSoundLocal(Vector3)`, `float OwnedRatio`, `bool EncroachesOwned(IReadOnlyList<(Vector3 Min, Vector3 Max)> boxes)`, `bool EncroachesOnUnowned(...)`, `bool EncroachesOnNearbyParcel(...)`.
`SimLandStatReport(uint ReportType, uint RequestFlags, uint TotalObjectCount, IReadOnlyList<SimLandStatEntry> Rows)`; `SimLandStatEntry(uint TaskLocalId, Guid TaskId, float LocationX, float LocationY, float LocationZ, float Score, string TaskName, string OwnerName)` + init props `uint? MostRecentTimeStamp`, `float? MonoScore`, `int? PublicUrls`, `string? ParcelName`, `float? ScriptSize`.
`public static class LandStatFlags`: `ReportTopScripts=0`, `ReportTopColliders=1`, `ByParcel=1<<0`, `ByOwner=1<<1`, `ByObject=1<<2`, `ByParcelName=1<<3`.
`LandResourceDocuments` (`Http`): `(string ParcelId, Uri? Summary, Uri? Details)`. `GridHttp.ObjectMedia*`, `ObjectMediaEntry`, and `ObjectMediaNavigateResult` are `Http`.
`public enum ParcelAccessListKind : uint` `[Flags]` `{ Access=1<<0, Ban=1<<1, AllowExperience=1<<3, BlockExperience=1<<4 }`.
`public enum ParcelReturnType : uint { Owner=1u<<1, Group=1u<<2, Other=1u<<3, List=1u<<4, Sell=1u<<5 }`.
`public enum ParcelTerrainAction : byte { Level=0, Raise=1, Lower=2, Smooth=3, Noise=4, Revert=5 }`.
`public enum ParcelOwnershipCell : byte { Available=0, Owned=1, Group=2, Self=3, ForSale=4, Auction=5 }`.
`EstateCovenant(Guid CovenantId, uint CovenantTimestamp, string EstateName, Guid EstateOwnerId)` + `bool HasCovenant`.

Parcel events: `ParcelPropertiesReceivedEvent(SimParcelProperties Parcel)`, `ParcelDwellReceivedEvent(SimParcelDwell Dwell)`, `ParcelInfoReceivedEvent(ParcelInfo Parcel)`, `ParcelHoveredEvent(SimParcelProperties Parcel)`, `ParcelCollisionReceivedEvent(SimParcelProperties Parcel)`, `ParcelAccessListReceivedEvent(int ParcelLocalId, uint Flags, IReadOnlyList<ParcelAccessEntry> Entries)`, `ParcelOverlayUpdatedEvent(ulong RegionHandle, int SequenceId, byte[] Data)`, `ParcelMediaUpdatedEvent(int LocalId, ParcelMediaState Media, bool Changed)`, `ParcelMediaCommandEvent(uint Flags, uint Command, float Time, int LocalId)`, `ParcelMediaPlaybackUpdatedEvent(ParcelMediaPlaybackState State)`, `ParcelObjectOwnersReceivedEvent(int ParcelLocalId, IReadOnlyList<ParcelObjectOwner> Owners)`, `PlacesReplyReceivedEvent(Guid QueryId, Guid TransactionId, IReadOnlyList<SimPlaceRow> Rows)`, `LandStatReportReceivedEvent(SimLandStatReport Report)`, `EstateCovenantEvent(EstateCovenant Covenant)`, `EstateCovenantTextEvent(Guid CovenantId, string Text)`, `EstateCovenantTextFailedEvent(Guid CovenantId, string Code)`.

---

# 13. RegionsClient

Source: `LibFopSLop.Client/RegionsClient.cs`, `ClientSession.EstateTools.cs`, `ClientSession.RegionExtras.cs`

## Snapshots

| Signature | Purpose |
|---|---|
| `public static ulong HandleFromGlobal(double globalX, double globalY)` | Computes region handle from grid-global X/Y. |
| `public CurrentRegion? Current { get; }` | **Current region snapshot**; null before region entry. |
| `public IReadOnlyList<ulong> Neighbors { get; }` | Announced neighbour region handles. |
| `public SimRegionHandshake? Handshake { get; }` | Region handshake (sim owner, estate-manager flag, water, product strings, protocol bits). |
| `public RegionEconomy? Economy { get; }` | Last published economy/upload prices. |
| `public RegionTelehub? Telehub { get; }` | Region telehub or null. |
| `public EstateInfo? EstateInfo { get; }` | Last "estateupdateinfo" record. |
| `public float? Health { get; }` | Last HealthMessage percentage. |
| `public bool IsFrozen { get; }` | Simulator frozen state. |

`CurrentRegion` (`Client`): `(ulong Handle, string Name, ulong Flags)` + `Guid RegionId`, `uint ObjectCapacity`, `byte SimAccess`, `float WaterHeight`, `float BillableFactor`. Region access (`SimAccess`) and lure `RegionAccess` use the viewer values 13 = PG, 21 = Mature, 42 = Adult, 0 = unspecified.
`SimRegionHandshake` (`Wire`): `(uint RegionFlags, byte SimAccess, string SimName, Guid SimOwner, bool IsEstateManager, float WaterHeight, float BillableFactor, Guid CacheId)` + `Guid RegionId`, `int? CpuClassId`, `int? CpuRatio`, `string? ColoName`, `string? ProductSku`, `string? ProductName`, `ulong? RegionFlagsExtended`, `ulong? RegionProtocols`, `bool SupportsServerBake`.
`RegionEconomy(int ObjectCapacity, int ObjectCount, int PriceUpload, int PriceGroupCreate, int TeleportMinPrice, float TeleportPriceExponent, float EnergyEfficiency, int PriceRentLight, float PriceObjectRent, float PriceObjectScaleFactor, int PriceParcelRent, int PriceParcelClaim, float PriceParcelClaimFactor, int PriceObjectClaim, int PricePublicObjectDecay, int PricePublicObjectDelete, int PriceEnergyUnit)`.
`RegionTelehub(Guid ObjectId, string Name, Vector3 Position, Quaternion Rotation, IReadOnlyList<Vector3> SpawnPoints)`.
`EstateInfo(string Name, Guid OwnerId, uint EstateId, uint Flags, float SunHour, uint ParentEstateId, Guid CovenantId, long CovenantTimestamp, bool SendToAgentOnly, string AbuseEmail)`.
`EstateBannedAgent(Guid Id, string LastLoginDate, string BanDate, Guid BanningId)`.
`EstateAccessLists(IReadOnlyList<Guid> AllowedAgents, IReadOnlyList<EstateBannedAgent> BannedAgents, IReadOnlyList<Guid> AllowedGroups, IReadOnlyList<Guid> Managers)`.
`RegionRestartSchedule(bool Daily, string Days, int TimeSecondsAfterMidnight)`.
`RegionInfoUpdate(bool BlockTerraform, bool BlockFly, bool AllowDamage, bool AllowLandResale, float AgentLimit, float ObjectBonus, int SimAccess, bool RestrictPushObject, bool AllowParcelChanges)` + `bool BlockFlyOver`, `bool BlockParcelSearch`.
`SimConsoleResult(bool Asynchronous, string? Text)`.
Enums: `EstateAccessChange` `[Flags]` `{ None=0, ApplyToAllEstates=1, ApplyToManagedEstates=2, AllowedAgentAdd=4, AllowedAgentRemove=8, AllowedGroupAdd=16, AllowedGroupRemove=32, BannedAgentAdd=64, BannedAgentRemove=128, ManagerAdd=256, ManagerRemove=512, NoReply=1024 }`; `EstateExperienceChange` `{ None=0, ApplyToAllEstates=1, ApplyToManagedEstates=2, TrustedAdd=4, TrustedRemove=8, AllowedAdd=16, AllowedRemove=32, BlockedAdd=64, BlockedRemove=128, NoReply=1024 }`; `EstateObjectReturnFlags` `{ None=0, OthersLandOnly=1, AlwaysReturnObjects=2, ScriptedOnly=4 }`.

## Region handle and estate methods

| Signature | Purpose |
|---|---|
| `public Task<ulong> GetHandleAsync(Guid regionId, CancellationToken cancellationToken = default)` | Resolves region UUID to handle via landmark path (cached/shared). |
| `public Task SendEstateCommandAsync(string method, Guid invoice, IReadOnlyList<string>? parameters = null, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Raw EstateOwnerMessage command; replies are `EstateOwnerMessageReceivedEvent`. |
| `public Task<RegionTelehub?> RequestTelehubInfoAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Reads telehub. |
| `public Task ConnectTelehubAsync(int? objectLocalId = null, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Connects telehub at selected object. |
| `public Task DisconnectTelehubAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Removes telehub. |
| `public Task AddTelehubSpawnPointAsync(int? objectLocalId = null, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Adds spawn point. |
| `public Task RemoveTelehubSpawnPointAsync(int spawnPointIndex, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Removes indexed spawn point. |
| `public Task<byte[]> DownloadRawTerrainAsync(string viewerFilename, CancellationToken cancellationToken = default)` | Downloads region RAW terrain bytes (requires estate rights). |
| `public Task UploadRawTerrainAsync(string fileName, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)` | Uploads RAW terrain (destructive; estate rights). |
| `public Task<EstateInfo> RequestEstateInfoAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Reads estate record. |
| `public Task SetEstateInfoAsync(string name, uint flags, float sunHour, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Writes estate name/flags/sun. |
| `public Task SetRegionInfoAsync(RegionInfoUpdate update, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Writes region General-tab settings. |
| `public Task SetRegionDebugAsync(bool disableScripts, bool disableCollisions, bool disablePhysics, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Writes debug toggles. |
| `public Task RestartRegionAsync(int delaySeconds, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | **Restarts region**; -1 cancels. |
| `public Task KickFromEstateAsync(Guid agentId, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Kicks agent from estate. |
| `public Task TeleportHomeUserAsync(Guid agentId, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Teleports one user home. |
| `public Task TeleportHomeAllUsersAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Teleports all users home. |
| `public Task SendSimulatorMessageAsync(string text, string? senderName = null, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Simulator-wide message. |
| `public Task SendEstateMessageAsync(string text, string? senderName = null, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Estate IM. |
| `public Task SetEstateAccessAsync(EstateAccessChange change, Guid targetId, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Estate access/ban/manager delta. |
| `public Task<EstateAccessLists> GetEstateAccessAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Reads estate access lists. |
| `public Task<RegionRestartSchedule?> GetRegionRestartScheduleAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Reads restart schedule. |
| `public Task SetRegionRestartScheduleAsync(RegionRestartSchedule schedule, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Writes restart schedule. |
| `public Task<SimConsoleResult> RunConsoleCommandAsync(string command, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Runs debug-console command (reply also `SimConsoleResponseEvent`). |
| `public Task SetEstateExperienceAsync(EstateExperienceChange change, Guid experienceId, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Estate experience delta. |
| `public Task SetEstateCovenantAsync(Guid covenantId, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Sets covenant asset. |
| `public Task ReturnEstateObjectsAsync(EstateObjectReturnFlags flags, Guid ownerId, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Returns an owner's objects across the estate (destructive). |
| `public Task RequestTopCollidersAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Requests top-colliders report. |
| `public Task RequestTopScriptsAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Requests top-scripts report. |
| `public Task BakeTerrainAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Bakes terrain heights. |
| `public Task SendTerrainTextureDetailAsync(IReadOnlyList<(int Index, Guid AssetId)> textures, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Sends terrain texture detail rows. |
| `public Task SendTerrainTextureHeightsAsync(IReadOnlyList<(int Corner, float Start, float Range)> heights, ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Sends terrain height rows. |
| `public Task CommitTerrainTexturesAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)` | Commits terrain texture changes. |

Region events (`Client`): `RegionInfoReceivedEvent(SimRegionInfo Info)`, `SimStatsReceivedEvent(SimStats Stats)`, `WorldTimeReceivedEvent(SimWorldTime Time)`, `RegionEconomyEvent(RegionEconomy Economy)`, `RegionTelehubEvent(RegionTelehub Telehub)`, `RegionHandleReplyEvent(Guid RegionId, ulong RegionHandle)`, `EstateInfoReceivedEvent(EstateInfo Info)`, `EstateOwnerMessageReceivedEvent(SimEstateOwnerMessage Message, ulong RegionHandle)`, `SimHealthEvent(float Health)`, `CollisionAlertEvent(IReadOnlyList<SimCollision> Collisions)`, `FrozenStateChangedEvent(bool Frozen)`, `SimConsoleResponseEvent(string Body)`, `NeighborRegionAnnouncedEvent(ulong RegionHandle, IPEndPoint Simulator)`, `NeighborRegionReadyEvent(ulong RegionHandle, string RegionName, ulong RegionFlags)`, `NeighborRegionConfirmedEvent(ulong RegionHandle)`, `NeighborRegionClosedEvent(ulong RegionHandle, string Code)`, `FeatureDisabledEvent(string ErrorMessage, Guid AgentId, Guid TransactionId)`.

---

# 14. MoneyClient

Source: `LibFopSLop.Client/MoneyClient.cs`

| Signature | Purpose |
|---|---|
| `public MoneyBalance? ObservedBalance { get; }` | **Latest own balance snapshot**, null until seen. |
| `public Task<MoneyBalance> GetBalanceAsync(CancellationToken cancellationToken = default)` | Requests a pure balance update (no spend). |
| `public Task<MoneyBalance> GiveAsync(Guid resident, int amount, string description = "", CancellationToken cancellationToken = default)` | **Spends L$** by gifting a resident; returns sender balance reply. |
| `public Task<MoneyBalance> GiveToGroupAsync(Guid group, int amount, string description = "", CancellationToken cancellationToken = default)` | **Spends L$** gifting a group. |
| `public Task<MoneyBalance> PayObjectAsync(Guid objectId, int amount, string description = "", CancellationToken cancellationToken = default)` | **Spends L$** paying an object. |
| `public Task<MoneyBalance> PayUploadChargeAsync(int amount, CancellationToken cancellationToken = default)` | **Spends L$** for an upload charge. |

`MoneyBalance` (`Client`): `(Guid AgentId, uint PacketSequence, Guid TransactionId, bool Success, int Amount, int LandCredit, int LandCommitted, string Description, MoneyTransaction? Transaction)`.
`MoneyTransaction(int Type, Guid SourceId, bool SourceIsGroup, Guid DestinationId, bool DestinationIsGroup, int Amount, string ItemDescription)`.
Events: `MoneyBalanceUpdatedEvent(MoneyBalance Balance)`, `MoneyBalanceQueryUnconfirmedEvent(string Code)`.

---

# 15. DiagnosticsClient

Source: `LibFopSLop.Client/DiagnosticsClient.cs`

| Signature | Purpose |
|---|---|
| `public Task<IReadOnlyList<AbuseCategory>> GetAbuseCategoriesAsync(string? language = null, CancellationToken cancellationToken = default)` | Abuse-report categories. |
| `public Task<IReadOnlyList<CapabilityProductInfo>> GetProductInfoAsync(CancellationToken cancellationToken = default)` | Product/land SKU descriptions. |
| `public Task<ServerReleaseNotes> GetServerReleaseNotesAsync(CancellationToken cancellationToken = default)` | Simulator release-notes page body. |
| `public Task<SimRegionInfo> GetRegionInfoAsync(CancellationToken cancellationToken = default)` | Read-only region/estate document. |
| `public SimStats? LastSimStats { get; }` | Latest simulator performance snapshot. |
| `public SimWorldTime? WorldTime { get; }` | Latest world clock and sun direction. |

`AbuseCategory(string Category, string Description)`, `CapabilityProductInfo(string Sku, string Name, string Description)`, `ServerReleaseNotes(int Status, string Body)` + `Uri? Location`.
`SimRegionInfo` (`Wire`): `(string SimName, uint EstateId, uint ParentEstateId, uint RegionFlags, byte SimAccess, byte MaxAgents, float BillableFactor, float ObjectBonusFactor, float WaterHeight, float TerrainRaiseLimit, float TerrainLowerLimit, int PricePerMetre, int RedirectGridX, int RedirectGridY, bool UseEstateSun, float SunHour)` + `ProductSku`, `ProductName`, `MaxAgents32`, `HardMaxAgents`, `HardMaxObjects`, `RegionFlagsExtended`, chat ranges/offsets/flags, combat settings.
`SimStats` (`Wire`): `(uint RegionX, uint RegionY, uint RegionFlags, uint ObjectCapacity, IReadOnlyDictionary<uint,float> Stats, int? Pid, ulong? RegionFlagsExtended)`.
`SimWorldTime` (`Wire`): `(ulong UsecSinceStart, uint SecPerDay, uint SecPerYear, Vector3 SunDirection, float SunPhase, Vector3 SunAngularVelocity)`.

---

# 16. MapClient

Source: `LibFopSLop.Client/MapClient.cs`

| Signature | Purpose |
|---|---|
| `public Task<IReadOnlyList<MapItem>> GetItemsAsync(ulong regionHandle, uint itemType, CancellationToken cancellationToken = default)` | Requests one map layer (`MapItemType`); handle matters only for agent locations. |
| `public Task<IReadOnlyList<MapRegion>> GetRegionsAsync(ushort minX, ushort minY, ushort maxX, ushort maxY, CancellationToken cancellationToken = default)` | Loads a world-map rectangle in region units. |
| `public Task<MapRegion?> GetRegionByHandleAsync(ulong regionHandle, CancellationToken cancellationToken = default)` | Null-sim existence check; null for no region/empty reply. |
| `public CoarseLocations CoarseLocations { get; }` | **Coarse avatar map snapshot**; excludes self and tracked target; empty before first update. |
| `public Task<MapRegion> GetRegionAsync(string name, CancellationToken cancellationToken = default)` | Resolves a region name through map requests. |

`MapRegion(ushort X, ushort Y, string Name, byte Access, uint Flags, byte WaterHeight, byte Agents, Guid ImageId)` + `ulong RegionHandle`, `bool Exists`.
`MapItem(uint X, uint Y, Guid Id, int Extra, int Extra2, string Name)`.
`CoarseLocations(int YouIndex, int PreyIndex, IReadOnlyList<CoarseAvatarLocation> Avatars)` + `CoarseAvatarLocation? Prey`, `ulong RegionHandle`, `(double X,double Y,double Z)? PreyGlobalPosition`, `bool IsEmpty`; `CoarseAvatarLocation(Guid AgentId, int X, int Y, int Z)`.
`public static class MapItemType`: `Telehub=0x01`, `PgEvent=0x02`, `MatureEvent=0x03`, `AgentLocations=0x06`, `LandForSale=0x07`, `Classified=0x08`, `AdultEvent=0x09`, `LandForSaleAdult=0x0A`.
Events: `MapItemsEvent(uint ItemType, IReadOnlyList<MapItem> Items)`, `MapRegionsEvent(Guid AgentId, uint Flags, IReadOnlyList<MapRegion> Regions)`, `MapRegionLookupUnconfirmedEvent(string Name, string Code)`, `CoarseLocationsUpdatedEvent(CoarseLocations Locations)`.

---

# 17. DirectoryClient

Source: `LibFopSLop.Client/DirectoryClient.cs`

| Signature | Purpose |
|---|---|
| `public async Task<IReadOnlyList<DirectoryPerson>> FindPeopleAsync(string query, int start = 0, bool onlineOnly = false, CancellationToken cancellationToken = default)` | Legacy resident search. |
| `public Task<IReadOnlyList<DirectoryEvent>> FindEventsAsync(string query, int start = 0, CancellationToken cancellationToken = default)` | Events with date/include-PG defaults. |
| `public async Task<IReadOnlyList<DirectoryEvent>> FindEventsAsync(string query, uint flags, int start = 0, CancellationToken cancellationToken = default)` | Events with caller flags. |
| `public Task<IReadOnlyList<DirectoryGroup>> FindGroupsAsync(string query, int start = 0, CancellationToken cancellationToken = default)` | Legacy group search. |
| `public Task<DirectoryEventInfo> GetEventInfoAsync(uint eventId, CancellationToken cancellationToken = default)` | Reads one event record. |
| `public Task SetEventNotificationAsync(uint eventId, bool add, CancellationToken cancellationToken = default)` | Adds/removes event notification (no reply). |
| `public Task<IReadOnlyList<DirectoryClassified>> FindClassifiedsAsync(string query, int start = 0, uint category = 0, bool includeMature = false, bool includeAdult = false, CancellationToken cancellationToken = default)` | Classifieds search; category 0 = any. |
| `public Task<IReadOnlyList<DirectoryPlace>> FindPlacesAsync(string query, int start = 0, sbyte category = -1, CancellationToken cancellationToken = default)` | Places search, dwell sort. |
| `public async Task<IReadOnlyList<DirectoryPlace>> FindPlacesAsync(string query, uint flags, int start = 0, sbyte category = -1, CancellationToken cancellationToken = default)` | Places with caller flags. |

Additional overload (the `|` characters are literal):

`public Task<IReadOnlyList<DirectoryEvent>> FindEventsAsync(string query, string date, uint category, uint flags = DirFindFlags.DateEvents | DirFindFlags.IncludePg, int start = 0, CancellationToken cancellationToken = default)` - "date|category|text" event query (`"u"` = current date).

`DirectoryPerson(Guid AgentId, string FirstName, string LastName, string Group, bool Online, int Reputation)` + `string DisplayName`.
`DirectoryGroup(Guid GroupId, string Name, int Members, float SearchOrder)`.
`DirectoryEvent(Guid OwnerId, string Name, uint EventId, string Date, uint UnixTime, uint EventFlags, uint Status)`.
`DirectoryClassified(Guid ClassifiedId, string Name, byte ClassifiedFlags, DateTimeOffset CreationDate, DateTimeOffset ExpirationDate, int PriceForListing, uint Status)` + `IsMature`, `IsAutoRenew`.
`DirectoryPlace(Guid ParcelId, string Name, bool ForSale, bool Auction, float Dwell, uint Status)`.
`DirectoryEventInfo` (`Client`): `(uint EventId, string Creator, string Name, string Category, string Description, string Date, uint DateUtc, uint Duration, uint Cover, uint Amount, string SimName, double GlobalX, double GlobalY, double GlobalZ, uint EventFlags)`.
`public enum DirectoryQueryKind { People, Groups, Events, Places, Classifieds }`.
Events: `DirectoryQueryStatusEvent(DirectoryQueryKind Kind, Guid QueryId, IReadOnlyList<uint> Statuses)` - statuses include banned-word/empty-result codes; `EventInfoReceivedEvent(DirectoryEventInfo Info)`.
`public static class DirFindFlags`: `People=1<<0, Online=1<<1, Events=1<<3, Groups=1<<4, DateEvents=1<<5, AgentOwned=1<<6, ForSale=1<<7, GroupOwned=1<<8, DwellSort=1<<10, PicturesOnly=1<<12, SortAscending=1<<15, NameSort=1<<19, LimitByPrice=1<<20, LimitByArea=1<<21, FilterMature=1<<22, IncludePg=1<<24, IncludeMature=1<<25, IncludeAdult=1<<26, IncludeNewViewer=IncludePg|IncludeMature|IncludeAdult` (`Wire`).
`public static class ClassifiedFlags`: `None=1, Mature=2, QueryIncludePg=4, QueryIncludeMature=8, UpdateTime=16, AutoRenew=32, QueryIncludeAdult=64, QueryIncludeNewViewer=QueryIncludePg|QueryIncludeMature|QueryIncludeAdult`, `byte PackQuery(bool includePg, bool includeMature, bool includeAdult, bool autoRenew)` (`Wire`).

---

# 18. UploadsClient

Source: `LibFopSLop.Client/UploadsClient.cs`

| Signature | Purpose |
|---|---|
| `public ViewerBenefits? Benefits { get; }` | Login account benefits (upload prices, limits). |
| `public Task<MeshUploadPermission> GetMeshUploadPermissionAsync(CancellationToken cancellationToken = default)` | Region mesh-upload permission. |
| `public Task<UploadedAsset> UploadTextureAsync(ReadOnlyMemory<byte> jpeg2000, string name, string description = "", Guid? folderId = null, CancellationToken cancellationToken = default)` | **Billed** texture upload; confirms item readback. |
| `public Task<UploadedAsset> UploadSoundAsync(ReadOnlyMemory<byte> sound, string name, string description = "", Guid? folderId = null, CancellationToken cancellationToken = default)` | **Billed** sound upload. |
| `public Task<UploadedAsset> UploadAnimationAsync(ReadOnlyMemory<byte> animation, string name, string description = "", Guid? folderId = null, CancellationToken cancellationToken = default)` | **Billed** animation upload. |
| `public Task<UploadedAsset> UploadSnapshotAsync(ReadOnlyMemory<byte> jpeg2000, string? name = null, string? description = null, Guid? folderId = null, CancellationToken cancellationToken = default)` | **Billed** snapshot upload with full-permission mask. |
| `public Task<UploadedAsset> UploadAsync(AssetUploadRequest request, CancellationToken cancellationToken = default)` | Generic upload with explicit permissions and expected cost; balance checked first. |
| `public Task<bool> SendPostcardAsync(string toEmail, string fromName, string subject, string message, ReadOnlyMemory<byte> jpegBytes, double globalX, double globalY, double globalZ, CancellationToken cancellationToken = default)` | Sends a postcard through SendPostcard; false on missing capability/upload failure. |

`ViewerBenefits` (`Http`, init): `int? TextureUploadCost`, `SoundUploadCost`, `AnimationUploadCost`, `IReadOnlyList<int> LargeTextureUploadCosts`, `AttachmentLimit`, `GroupMembershipLimit`, `PicksLimit`, `AnimatedObjectLimit`, `CreateGroupCost`.
`UploadedAsset(Guid ItemId, Guid AssetId, AssetUploadKind Kind, int UploadPrice, InventoryItemDetails Item)`.
`AssetUploadKind { Texture, Sound, Animation, Snapshot }`.
`AssetUploadRequest(AssetUploadKind Kind, ReadOnlyMemory<byte> Data)` + `Guid? FolderId`, `string Name`, `string Description`, `AssetUploadPermissions Permissions` (default move+transfer), `int? ExpectedUploadCost`.
`AssetUploadPermissions(int EveryoneMask, int GroupMask, int NextOwnerMask)` + static `Default = (0,0,0x00082000)`.
`MeshUploadPermission(bool Allowed, string Status, LlsdXml.Map Document)` (`Http`).
Events: `AssetUploadUnconfirmedEvent(string Code)` + `AssetUploadKind Kind`, `AssetUploadCompletedEvent(Guid AssetId, sbyte AssetType, bool Success)`.

---

# 19. ScriptsClient

Source: `LibFopSLop.Client/ScriptsClient.cs`, `ScriptDialogs.cs`

## Snapshots and syntax

| Signature | Purpose |
|---|---|
| `public const ScriptPermissions SupportedPermissions` | Ordinary permissions this client may grant. |
| `public IReadOnlyList<ScriptPermissionRequest> PendingPermissions { get; }` | **Snapshot** of pending permission prompts. |
| `public IReadOnlyList<ScriptDialogRequest> PendingDialogs { get; }` | **Snapshot** of pending script dialogs. |
| `public bool AnyControlGrabbed { get; }` | Any script holds/passes controls. |
| `public bool IsControlGrabbed(int controlIndex)` | One control index 0-31. |
| `public Task<IReadOnlyDictionary<string, byte[]>> GetDefinitionsAsync(CancellationToken cancellationToken = default)` | ScriptDefinitions documents. |
| `public Task<ScriptKeywordFiles?> GetKeywordsAsync(CancellationToken cancellationToken = default)` | Region keyword files (`ScriptKeywordFiles`), null when no syntax id. |
| `public Task<LslSyntaxDocument> GetLslSyntaxAsync(CancellationToken cancellationToken = default)` | Legacy LSLSyntax document. `LslSyntaxDocument` is `Http`. |
| `public Task RequestControlReleaseAsync(CancellationToken cancellationToken = default)` | Requests release of all script-held controls (not confirmation). |

## Dialogs and permissions

| Signature | Purpose |
|---|---|
| `public Task ReplyDialogAsync(Guid requestId, int buttonIndex, CancellationToken cancellationToken = default)` | Answers a script dialog with button index 0-11. |
| `public Task SubmitTextAsync(Guid requestId, string text, CancellationToken cancellationToken = default)` | Text-box answer, up to 250 UTF-8 bytes. |
| `public Task MuteDialogAsync(Guid requestId, CancellationToken cancellationToken = default)` | Mutes the dialog's object; sends no reply. |
| `public Task DismissDialogAsync(Guid requestId, CancellationToken cancellationToken = default)` | Locally dismisses without replying. |
| `public Task MuteRequestAsync(Guid requestId, CancellationToken cancellationToken = default)` | Mutes the question's object and drops queued questions. |
| `public Task AnswerPermissionsAsync(Guid requestId, ScriptPermissions permissions, CancellationToken cancellationToken = default)` | Grants subset or `None`. **Can grant DebitMoney etc.** |
| `public async Task AnswerPermissionsAsync(Guid requestId, ScriptPermissions permissions, ScriptPermissionAnswerOptions options, CancellationToken cancellationToken = default)` | Answer plus optional mute/block-experience follow-ups. |

Revocation methods (the `|` characters are literal):

```csharp
public Task RequestPermissionRevocationAsync(Guid objectId, ScriptPermissions permissions = ScriptPermissions.TriggerAnimation | ScriptPermissions.OverrideAnimations, CancellationToken cancellationToken = default)
public Task RequestRegionPermissionRevocationAsync(ScriptPermissions permissions = ScriptPermissions.TriggerAnimation | ScriptPermissions.OverrideAnimations, CancellationToken cancellationToken = default)
```

`ScriptPermissions` (`Client`, `[Flags]` uint): `None=0, DebitMoney=1<<1, TakeControls=1<<2, RemapControls=1<<3, TriggerAnimation=1<<4, Attach=1<<5, ReleaseOwnership=1<<6, ChangeLinks=1<<7, AddRemoveJoints=1<<8, ChangePermissions=1<<9, TrackCamera=1<<10, ControlCamera=1<<11, Teleport=1<<12, OverrideAnimations=1<<15, ForceSit=1<<17, UseGameControls=1<<20`.
`ScriptPermissionRequest(Guid Id, Guid ObjectId, Guid ItemId, string ObjectName, string OwnerName, ScriptPermissions Requested, Guid ExperienceId, DateTimeOffset ExpiresAt)` + `ulong SenderRegionHandle`.
`ScriptPermissionAnswerOptions(bool MuteObject = false, bool BlockExperience = false)`.
`ScriptDialogRequest(Guid Id, Guid ObjectId, string OwnerFirstName, string OwnerLastName, string ObjectName, string Message, int Channel, Guid ImageId, IReadOnlyList<string> Buttons, IReadOnlyList<Guid> OwnerIds, DateTimeOffset ExpiresAt)` + `ulong SenderRegionHandle`, `bool IsTextBox`. `Buttons` contains `SimMessages.ScriptTextBoxMarker` for text dialogs.
`ScriptControlChange(bool TakeControls, uint Controls, bool PassToAgent)`.
`ScriptKeywordFiles(Guid SyntaxId, IReadOnlyDictionary<string, byte[]> Files, bool UsesDefinitionsCapability)`.
`LslSyntaxDocument(int Version, LlsdXml.Map Document)` (`Http`).
Events: `ScriptDialogRequestEvent(ScriptDialogRequest Request)`, `ScriptDialogRequestClosedEvent(Guid RequestId, string Code)`, `ScriptDialogDiagnosticEvent(string Code)`, `ScriptPermissionRequestEvent(ScriptPermissionRequest Request)`, `ScriptPermissionRequestClosedEvent(Guid RequestId, string Code)`, `ScriptPermissionDiagnosticEvent(string Code)`, `ScriptPermissionRevocationRequestedEvent(Guid ObjectId, ScriptPermissions Permissions)`, `ScriptControlsChangedEvent(uint PacketSequence, IReadOnlyList<ScriptControlChange> Changes)`, `ScriptControlReleaseRequestedEvent`.

---

# 20. AgentClient

Source: `LibFopSLop.Client/AgentClient.cs`

| Signature | Purpose |
|---|---|
| `public Task PauseAsync(CancellationToken token)` | Tells simulators the client loop is blocked; pair with `ResumeAsync`. **No default token.** |
| `public Task ResumeAsync(CancellationToken token)` | Clears pause. **No default token.** |
| `public Task ReportAbuseAsync(AbuseReport report, CancellationToken cancellationToken = default)` | Files an abuse report (UDP or capability). |
| `public Task ReportAbuseAsync(AbuseReport report, ReadOnlyMemory<byte> screenshotJpeg2000, CancellationToken cancellationToken = default)` | Report with caller-encoded JPEG2000 screenshot; requires capability. |
| `public float? FieldOfView { get; }` | Last reported vertical FOV radians. |
| `public IReadOnlyList<LoginEventCategory> EventCategories { get; }` | Login event category table. |
| `public IReadOnlyList<LoginEventNotification> EventNotifications { get; }` | Login event notification rows. |
| `public IReadOnlyList<uint> EventNotificationIds { get; }` | Subscribed event ids. |
| `public IReadOnlyList<LoginClassifiedCategory> ClassifiedCategories { get; }` | Login classified category table. |
| `public Task SetFieldOfViewAsync(float verticalRadians, CancellationToken token)` | Reports FOV, clamped 0.1-3.1; **no default token**. |
| `public Task SetViewportSizeAsync(int height, int width, CancellationToken token)` | Reports world view size; **no default token**. |
| `public Task SetDefaultObjectPermissionsAsync(ObjectPermissionBits group, ObjectPermissionBits everyone, ObjectPermissionBits nextOwner, CancellationToken cancellationToken = default)` | Posts default object permission masks. |
| `public float HoverHeight { get; }` | Last posted hover offset. |
| `public Task SetHoverHeightAsync(float height, CancellationToken cancellationToken = default)` | Posts avatar hover offset. |
| `public HomeLocationState? HomeLocation { get; }` | Last accepted home position. |
| `public Task<bool> SetHomeLocationAsync(Vector3 position, Vector3 lookAt, CancellationToken cancellationToken = default)` | Sets home through HomeLocation capability. |
| `public Task SetLanguageAsync(string language, bool languageIsPublic = false, CancellationToken cancellationToken = default)` | Writes account language. |
| `public Task<MaturityPreference> SetMaturityPreferenceAsync(MaturityPreference preference, CancellationToken cancellationToken = default)` | Writes max maturity; returns server echo. |
| `public Task SetVelocityInterpolationAsync(bool enabled, CancellationToken token)` | Toggles velocity interpolation; **no default token**. |
| `public bool IsDoNotDisturb { get; }` | DND busy state. |
| `public Task SetDoNotDisturbAsync(bool enabled, string? response = null, CancellationToken cancellationToken = default)` | DND on/off with optional auto-response. |

`HomeLocationState(ulong RegionHandle, Vector3 Position)`.
`public enum MaturityPreference { Pg, Mature, Adult }` (`Http`).
`AbuseReport` (`Wire`): `(AbuseReportType ReportType, byte Category, Vector3 Position, Guid ScreenshotId, Guid ObjectId, Guid AbuserId, string Summary, string Details, string VersionString)` + `byte CheckFlags`, `string AbuseRegionName`, `Guid AbuseRegionId`; `enum AbuseReportType : byte { Bug = 1, Complaint = 2 }`.
`LoginEventCategory(int CategoryId, string Name)`, `LoginEventNotification(uint EventId, string EventName, string EventDate, uint EventDateUt), LoginClassifiedCategory(int CategoryId, string Name)` (`Http`).
Events: `HomeLocationUpdatedEvent(HomeLocationState Home)`, `DefaultObjectPermissionsUpdatedEvent(ObjectPermissionBits Group, ObjectPermissionBits Everyone, ObjectPermissionBits NextOwner)`, `HoverHeightUpdatedEvent(float HoverHeight)`, `AgentStateChangedEvent(bool CanModifyNavmesh)`, `SimulatorAlertEvent`, `SimulatorKickEvent`, `SimulatorErrorEvent`.

---

# 21. CallingCardsClient

Source: `LibFopSLop.Client/CallingCardsClient.cs`

| Signature | Purpose |
|---|---|
| `public Task<Guid> OfferAsync(Guid resident, Guid? transactionId = null, CancellationToken cancellationToken = default)` | Offers a calling card; returns transaction id. |
| `public Task AcceptAsync(Guid transactionId, CancellationToken cancellationToken = default)` | Accepts into the resolved calling-card folder (type 2). |
| `public Task AcceptAsync(Guid transactionId, Guid folderId, CancellationToken cancellationToken = default)` | Accepts into a given folder. |
| `public Task AcceptAsync(Guid transactionId, Guid folderId, ulong regionHandle, CancellationToken cancellationToken = default)` | Accepts, answering a specific region circuit. |
| `public Task DeclineAsync(Guid transactionId, CancellationToken cancellationToken = default)` | Declines. |
| `public Task DeclineAsync(Guid transactionId, ulong regionHandle, CancellationToken cancellationToken = default)` | Declines on a specific circuit. |

Events: `CallingCardOfferedEvent(Guid SourceId, Guid TransactionId)` + `ulong SourceRegionHandle`, `string SourceName`; `CallingCardResponseEvent(Guid TransactionId, bool Accepted)`.

---

# 22. EnvironmentClient

Source: `LibFopSLop.Client/EnvironmentClient.cs`

| Signature | Purpose |
|---|---|
| `public Task<EnvironmentSettings> GetRegionAsync(CancellationToken cancellationToken = default)` | Reads region environment. |
| `public Task<EnvironmentSettings> GetParcelAsync(int parcelId, CancellationToken cancellationToken = default)` | Reads parcel environment (may inherit region). |
| `public Task<LegacyEnvironmentSettings?> GetLegacyAsync(CancellationToken cancellationToken = default)` | Legacy fallback; null means viewer default day (see `LegacyEnvironmentFallbackEvent`). |
| `public Task<EnvironmentUpdateResult> UpdateRegionAsync(EnvironmentUpdate update, int? trackNo = null, CancellationToken cancellationToken = default)` | **Changes shared region environment** (estate rights). |
| `public Task<EnvironmentUpdateResult> UpdateParcelAsync(int parcelId, EnvironmentUpdate update, int? trackNo = null, CancellationToken cancellationToken = default)` | **Changes shared parcel environment**. |
| `public Task<EnvironmentUpdateResult> ResetRegionAsync(int? trackNo = null, CancellationToken cancellationToken = default)` | Resets region environment. |
| `public Task<EnvironmentUpdateResult> ResetParcelAsync(int parcelId, int? trackNo = null, CancellationToken cancellationToken = default)` | Resets parcel environment. |

`EnvironmentSettings` (`Http`, init): `string? Name`, `Guid? AssetId`, `int EnvironmentVersion`, `bool IsDefault`, `Guid? RegionId`, `int? ParcelId`, `double DayLength`, `double DayOffset`, `Guid? DayAssetId`, `string? DayName`, `int DayHash`, `IReadOnlyList<string> DayNames`, `int Flags`, `IReadOnlyList<double> TrackAltitudes`, `IReadOnlyList<EnvironmentTrack> Tracks`, `int FrameCount`.
`EnvironmentTrack(IReadOnlyList<EnvironmentKeyframe> Keyframes)`; `EnvironmentKeyframe(double Position, string KeyName, string Type, Guid? AssetId)`.
`EnvironmentUpdateResult(bool Success, string? Message, EnvironmentSettings? Settings)`.
`EnvironmentUpdate`, `LegacyEnvironmentSettings`, `EnvironmentWriteResult` are `Http.GridHttp` types.
Events: `EnvironmentSettingsReceivedEvent(EnvironmentSettings Settings)`, `EnvironmentUpdateResult` returned directly, `LegacyEnvironmentReceivedEvent(LegacyEnvironmentSettings Settings)`, `LegacyEnvironmentFallbackEvent(string Code)`, `EnvironmentPushReceivedEvent(Guid ExperienceId, string ObjectName, string ParcelName, IReadOnlyList<string> Parameters)`.

---

# 23. ExperiencesClient

Source: `LibFopSLop.Client/ExperiencesClient.cs`

| Signature | Purpose |
|---|---|
| `public Task<LlsdXml.Map> UpdateAsync(Guid experienceId, IReadOnlyDictionary<string, LlsdXml.Value> fields, CancellationToken cancellationToken = default)` | Saves an edited experience profile. |
| `public Task<ExperienceRow?> GetAsync(Guid experienceId, CancellationToken cancellationToken = default)` | Reads one experience. |
| `public Task<IReadOnlyList<ExperienceRow>> GetManyAsync(IReadOnlyList<Guid> experienceIds, CancellationToken cancellationToken = default)` | Up to 81 experiences per request. |
| `public Task<GridHttp.ExperienceIdLists> GetAllowedAsync(CancellationToken cancellationToken = default)` | Allowed/blocked/owned experience lists. |
| `public Task<IReadOnlyList<Guid>> GetAgentAsync(CancellationToken cancellationToken = default)` | Experiences owned/contributed to. |
| `public Task<IReadOnlyList<Guid>> GetAdminAsync(CancellationToken cancellationToken = default)` | Experiences administered. |
| `public Task<IReadOnlyList<Guid>> GetCreatorAsync(CancellationToken cancellationToken = default)` | Experiences contributed to. |
| `public Task<GridHttp.RegionExperienceSettings> GetRegionExperiencesAsync(CancellationToken cancellationToken = default)` | Estate experience lists for current region. |
| `public Task<GridHttp.RegionExperienceSettings> UpdateRegionExperiencesAsync(IReadOnlyList<Guid> allowed, IReadOnlyList<Guid> blocked, IReadOnlyList<Guid> trusted, CancellationToken cancellationToken = default)` | **Writes shared estate experience config**. |
| `public Task<IReadOnlyList<Guid>> GetGroupAsync(Guid groupId, CancellationToken cancellationToken = default)` | Experiences owned by a group. |
| `public Task<bool> IsContributorAsync(Guid experienceId, CancellationToken cancellationToken = default)` | Contributor test. |
| `public Task<string?> GetPreferenceAsync(Guid experienceId, CancellationToken cancellationToken = default)` | Own preference. |
| `public Task<string> SetPreferenceAsync(Guid experienceId, string permission, CancellationToken cancellationToken = default)` | Writes "Allow"/"Block". |
| `public Task<string> ForgetPreferenceAsync(Guid experienceId, CancellationToken cancellationToken = default)` | Restores default preference. |
| `public Task<GridHttp.AgentExperienceAcquireResult> AcquireAsync(CancellationToken cancellationToken = default)` | **Acquires (creates) an experience; service may charge**. |
| `public Task<bool> IsAdminAsync(Guid experienceId, CancellationToken cancellationToken = default)` | Admin test. |
| `public Task<IReadOnlyList<ExperienceRow>> SearchAsync(string query, int page = 0, CancellationToken cancellationToken = default)` | Name search. |

`ExperienceRow` (`Http`): `(Guid PublicId, string Name, string Description, bool? Mature, LlsdXml.Map Fields)`.
`GridHttp.ExperienceIdLists(IReadOnlyList<Guid> Experiences, IReadOnlyList<Guid> Blocked, IReadOnlyList<Guid> Owned)`.
`GridHttp.RegionExperienceSettings(IReadOnlyList<Guid> Allowed, IReadOnlyList<Guid> Blocked, IReadOnlyList<Guid> Trusted, Guid? Default, LlsdXml.Map Fields)`.
`GridHttp.AgentExperienceAcquireResult(IReadOnlyList<Guid> Experiences, bool CanPurchase)`.

---

# 24. CapabilitiesClient

Source: `LibFopSLop.Client/CapabilitiesClient.cs`

| Signature | Purpose |
|---|---|
| `public IReadOnlyList<string> GetGranted()` | Names of usable capability grants (URLs not exposed). |
| `public Task<CapabilityResponse> SendAsync(string name, HttpMethod method, CancellationToken cancellationToken = default, ReadOnlyMemory<byte>? body = null, string? contentType = null, string? resource = null)` | Direct request to a granted capability; `EventQueueGet`/`SetDisplayName` are reserved and rejected. |

`CapabilityResponse` (`Http`): `int Status`, `string? MediaType`, `ReadOnlyMemory<byte> Body`, `Uri? Location`, `LlsdXml.Value ReadLlsdXml()`, `string ReadText()`.

---

# 25. MarketplaceClient

Source: `LibFopSLop.Client/MarketplaceClient.cs`

| Signature | Purpose |
|---|---|
| `public Task<MarketplaceMerchantStatus> GetMerchantStatusAsync(CancellationToken cancellationToken = default)` | `GET /merchant` status. |
| `public Task<IReadOnlyList<MarketplaceListing>> GetListingsAsync(CancellationToken cancellationToken = default)` | `GET /listings`; rows without folder id omitted. |
| `public Task<IReadOnlyList<MarketplaceListing>> GetListingAsync(int listingId, CancellationToken cancellationToken = default)` | `GET /listing/{id}`. |
| `public Task<IReadOnlyList<MarketplaceListing>> CreateListingAsync(string name, Guid listingFolderId, Guid versionFolderId, int countOnHand, CancellationToken cancellationToken = default)` | `POST /listings`. |
| `public Task<IReadOnlyList<MarketplaceListing>> UpdateListingAsync(int listingId, Guid listingFolderId, Guid versionFolderId, bool isListed, int countOnHand, CancellationToken cancellationToken = default)` | `PUT /listing/{id}`. |
| `public Task<IReadOnlyList<MarketplaceListing>> AssociateInventoryAsync(int listingId, Guid listingFolderId, Guid versionFolderId, CancellationToken cancellationToken = default)` | `PUT /associate_inventory/{id}`. |
| `public Task<IReadOnlyList<MarketplaceListing>> DeleteListingAsync(int listingId, CancellationToken cancellationToken = default)` | `DELETE /listing/{id}`; lists deleted rows. |

`MarketplaceMerchantStatus(MarketplaceMerchantState State, int? HttpStatus = null, string? ErrorCode = null, string? ErrorDescription = null)`; `enum MarketplaceMerchantState { Merchant, NotMerchant, NotMigratedMerchant, ConnectionFailure }`.
`MarketplaceListing(int Id, bool IsListed, string EditUrl, Guid ListingFolderId, Guid? VersionFolderId, int CountOnHand)`.
All in `Http`.

---

# 26. SoundClient

Source: `LibFopSLop.Client/ClientSession.Sounds.cs` (class `SoundClient`)

| Signature | Purpose |
|---|---|
| `public Task TriggerAsync(Guid soundId, float gain = 1f, CancellationToken cancellationToken = default)` | Plays a sound at the avatar via SoundTrigger; **audible to nearby residents**. |

Events: `SoundTriggeredEvent(SimSoundTrigger Sound)`, `AttachedSoundEvent(SimAttachedSound Sound)`, `AttachedSoundGainChangedEvent(SimAttachedSoundGainChange Change)`, `SoundPreloadRequestedEvent(IReadOnlyList<SimPreloadSound> Sounds)`.
`SimSoundTrigger(Guid SoundId, Guid OwnerId, Guid ObjectId, Guid ParentId, ulong RegionHandle, Vector3 Position, float Gain)`.
`SimAttachedSound(Guid SoundId, Guid ObjectId, Guid OwnerId, float Gain, byte Flags)`.
`SimAttachedSoundGainChange(Guid ObjectId, float Gain)`.
`SimPreloadSound(Guid SoundId, Guid ObjectId, Guid OwnerId)`.
All records in `Wire`. No audio decoding/playback is provided.

---

# 27. XferClient

Source: `LibFopSLop.Client/XferClient.cs`

| Signature | Purpose |
|---|---|
| `public Task<byte[]> DownloadFileAsync(string fileName, XferPath path = XferPath.Cache, CancellationToken cancellationToken = default)` | Legacy xfer download of a simulator-side file; `None` follows an InitiateDownload. |
| `public Task ServeFileAsync(string fileName, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)` | Registers in-memory content for a simulator RequestXfer; completes on last packet/abort/cancel. |

`public enum XferPath : byte { None = 0, UserSettings = 1, AppSettings = 2, PerSlAccount = 3, Cache = 4, PerSlAccountCache = 5, UserData = 6, AppData = 7, PerSlAccountData = 8 }` (`Client`).
Events: `XferProgressEvent(ulong XferId, string FileName, long ReceivedBytes)`, `XferServedEvent(ulong XferId, string FileName, int BytesSent)`.

---

# 28. Other clients exposed on SecondLifeClient

These were not in the primary request but are reachable and may be needed by the GUI.

## AnimationsClient (`AnimationsClient.cs`)

| Signature | Purpose |
|---|---|
| `public AvatarAnimationState? GetObserved()` | Latest self animation state. |
| `public AvatarAnimationState? GetObserved(Guid avatarId)` | Latest state for one avatar. |
| `public IReadOnlyList<AvatarAnimationState> GetObservedStates()` | **Snapshot of all avatars with signaled animation state** (up to 4096). |
| `public ObjectAnimationState? GetObjectState(Guid objectId)` | Latest object animation state. |
| `public IReadOnlyList<ObjectAnimationState> GetObjectStates()` | All animated object states (up to 1024). |
| `public Task<AvatarAnimationState> StartAsync(Guid animationId, CancellationToken cancellationToken = default)` | Starts own animation, waits for signal. |
| `public Task<AvatarAnimationState> StopAsync(Guid animationId, CancellationToken cancellationToken = default)` | Stops own animation. |
| `public Task<AvatarAnimationState> SetPlayingAsync(Guid animationId, bool playing, CancellationToken cancellationToken = default)` | Sets signaled state; no local rendering. |
| `public Task StopAllAsync(bool revokePermissions = true, CancellationToken cancellationToken = default)` | Stops all signaled animations except ground-sit/DND; optional revoke. |

`AvatarAnimationState(Guid AvatarId, uint PacketSequence, IReadOnlyList<AvatarAnimationSignal> Animations)`; `AvatarAnimationSignal(Guid Id, int Sequence, Guid? SourceObjectId)`; `ObjectAnimationState(Guid ObjectId, IReadOnlyDictionary<Guid,int> Animations)`.
Events: `AvatarAnimationStateEvent`, `AvatarAnimationTrackingLimitEvent(int Capacity)`, `AnimationUpdateUnconfirmedEvent(Guid AnimationId, bool Playing, string Code)`, `ObjectAnimationSignaledEvent(ObjectAnimationState State)`.

## CameraClient (`CameraClient.cs`)

| Signature | Purpose |
|---|---|
| `public IReadOnlyList<(Guid SourceId, IReadOnlyList<CameraProperty> Properties)> FollowedObjects { get; }` | Merged script follow-camera parameters per source. |
| `public Guid? ActiveSource { get; }` | Top active follow-camera source. |
| `public Vector4? ConstraintPlane { get; }` | Latest camera collision plane. |

`CameraProperty(int Type, float Value)`; `CameraPropertyType` constants (Pitch=0 .. FocusLocked=22).
Events: `CameraFollowPropertiesEvent`, `CameraFollowClearedEvent(Guid SourceId)`, `CameraFollowActiveEvent(Guid? SourceId)`, `CameraConstraintEvent(Vector4 Plane)`.

## FeaturesClient (`FeaturesClient.cs`)

| Signature | Purpose |
|---|---|
| `public SimulatorFeatures? Current { get; }` | Latest parsed region features. |
| `public Task<SimulatorFeatures> GetAsync(CancellationToken cancellationToken = default)` | Waits for the region feature document. |
| `public Task<SimulatorFeatures> RefreshAsync(CancellationToken cancellationToken = default)` | Refetches features. |
| `public Task<IReadOnlyList<PathfindingCharacter>> GetPathfindingCharactersAsync(CancellationToken cancellationToken = default)` | Pathfinding characters. |
| `public bool? CanModifyNavmesh { get; }` | Navmesh edit permission. |
| `public Task<IReadOnlyList<PathfindingLinkset>> GetPathfindingLinksetsAsync(CancellationToken cancellationToken = default)` | Region objects with pathfinding fields. |
| `public Task SetPathfindingLinksetsAsync(IReadOnlyList<PathfindingLinksetUpdate> updates, CancellationToken cancellationToken = default)` | Writes linkset use/walkability. |
| `public Task<PathfindingTerrainLinkset> GetPathfindingTerrainLinksetAsync(CancellationToken cancellationToken = default)` | Terrain linkset settings. |
| `public Task SetPathfindingTerrainLinksetAsync(int? walkabilityA = null, int? walkabilityB = null, int? walkabilityC = null, int? walkabilityD = null, CancellationToken cancellationToken = default)` | Writes terrain walkability. |
| `public NavMeshStatus? CurrentNavMeshStatus { get; }` | Latest navmesh status. |
| `public Task<NavMeshStatus> GetNavMeshStatusAsync(CancellationToken cancellationToken = default)` | Reads navmesh status. |
| `public Task<bool> RebakeNavMeshAsync(CancellationToken cancellationToken = default)` | Requests navmesh rebuild. |
| `public Task<bool> GetAgentStateAsync(CancellationToken cancellationToken = default)` | Reads `can_modify_navmesh`. |

`SimulatorFeatures`, `PathfindingCharacter`, `PathfindingLinkset`, `PathfindingLinksetUpdate`, `PathfindingTerrainLinkset`, and `NavMeshStatus` are `Http`; the event records are `Client`.

Events: `SimulatorFeaturesReceivedEvent(SimulatorFeatures Features)`, `SimulatorFeaturesUnavailableEvent(string Code)`, `NavMeshStatusChangedEvent(NavMeshStatus Status)`, `AgentStateChangedEvent(bool CanModifyNavmesh)`. `SimulatorFeaturesUnavailableEvent` and `AgentStateChangedEvent` are `Client`.

---

# 29. Convenience snapshot summary

| GUI need | API | Snapshot or events? |
|---|---|---|
| Self agent id | `client.Avatar.Id` (Guid) | Snapshot; throws when not connected. |
| Self position | `client.Avatar.Location` (`AvatarLocation?`, region-local + handle + GlobalX/Y/Z) | Snapshot; updates via `AvatarPositionEvent`. |
| Self region | `client.Regions.Current` (`CurrentRegion?` with `Handle`, `Name`, `RegionId`, `SimAccess`) | Snapshot; region changes via `RegionEnteredEvent`. |
| Self name | `client.Names.ResolveAgentNameAsync(client.Avatar.Id)` (`CachedAgentName.FullName`), `client.Names.GetAsync(id)` (`AvatarDisplayName`), `client.Names.GetOwnAsync()` (requires display names enabled) | On-demand; no cached property. |
| Self active group | `client.Groups.ActiveGroup` | Snapshot; updated by `ActiveGroupEvent`. |
| Current outfit | `client.Appearance.FetchCurrentOutfitAsync()` returns `InventoryContents` | On-demand; no cached COF. `client.Appearance.Self` is the latest self-appearance snapshot (attachments, COF version). |
| Current parcel | `client.Parcels.Current` (`SimParcelProperties?`), `Selected`, `CurrentOverlay`, `MediaPlayback` | Snapshots; updates via `ParcelPropertiesReceivedEvent`, `ParcelMediaUpdatedEvent` etc. |
| Friends list | `client.Friends.Buddies` (`IReadOnlyList<Buddy>`) | Snapshot property; roster lives in session and updates from presence/rights pushes (`FriendOnlineEvent`, `FriendOfflineEvent`, `FriendRightsChangedEvent`). `RecentPeople` and `TrackedFriend` also snapshots. |
| Groups list | `client.Groups.Memberships` (`IReadOnlyList<GroupMembershipEvent>`) | Snapshot property; updated by `AgentGroupDataUpdate` / `AgentDropGroup`. `ActiveGroup` snapshot. |
| Inventory skeleton/root | `client.Inventory.GetSkeleton()` (`InventorySkeleton?` with `RootId`, `Folders`) | Login snapshot only; contents must be fetched or watched. `FetchFolderAsync`, `WatchItemsAsync`. |
| Observed objects | `client.Objects.GetObserved()` (`IReadOnlyList<WorldObjectSnapshot>`) | **Snapshot**; changes via `ObjectChangedEvent`; `ObjectChangedEvent` and `WorldObjectChangedEvent` exclude avatars. |
| Observed avatars | No snapshot API. `client.Subscribe<AvatarChangedEvent>()` (`SceneEntity` position/region/local/parent + name-values), `client.Subscribe<SceneClearedEvent>()`, `client.Subscribe<SceneTrackingLimitEvent>()`; `client.Animations.GetObservedStates()` (animation states only, no name/position); `client.Map.CoarseLocations` (coarse positions, excludes self and tracked target) | **Events + coarse/limited snapshots only.** |
| Near people names | `client.Names.ResolveAgentNameAsync(id)` / `ResolveAgentNamesAsync(ids)`; display names via `GetManyAsync` / `GetAsync` | On-demand. |
| Self appearance | `client.Appearance.Self` (`SelfAppearance?`: AppearanceVersion, CofVersion, Flags, HoverHeight, Attachments) | Snapshot, updated by `SelfAppearanceReceivedEvent`. |
| Attachment script resources | `client.Appearance.GetAttachmentResourcesAsync()` | On-demand. |
| Current balance | `client.Money.ObservedBalance` (`MoneyBalance?`) | Snapshot; updates via `MoneyBalanceUpdatedEvent`. |
| Pending script dialogs/permissions | `client.Scripts.PendingDialogs`, `client.Scripts.PendingPermissions` | **Snapshots**. |
| Current region info | `client.Diagnostics.LastSimStats`, `client.Diagnostics.WorldTime`; `client.Regions.Handshake`, `Economy`, `Telehub`, `EstateInfo`, `Health`, `IsFrozen` | Snapshots (null until arrival). |
| Login benefits | `client.Uploads.Benefits` | Snapshot. |
| Event stream | `client.ReadEventsAsync()` or `client.Subscribe<T>()` | Events only, no backlog. |

---

# 30. Cancellation-token notes

- Almost every asynchronous method ends with `CancellationToken cancellationToken = default`.
- These **require a token argument** (no default): `AgentClient.PauseAsync(CancellationToken token)`, `AgentClient.ResumeAsync(CancellationToken token)`, `AgentClient.SetFieldOfViewAsync(float, CancellationToken token)`, `AgentClient.SetViewportSizeAsync(int, int, CancellationToken token)`, `AgentClient.SetVelocityInterpolationAsync(bool, CancellationToken token)`, and the overload `ChatClient.RequestServerMuteListAsync(CancellationToken cancellationToken)`.
- `MovementClient.TeleportWithinRegionAsync` and `TeleportClient.ToRegionAsync` / `ToLandmarkAsync` / `ToLureAsync`: cancellation aborts the teleport (may send `TeleportCancel`).
- `InventoryClient.WatchItemsAsync` and `SecondLifeClient.ReadEventsAsync` take a token that terminates the stream.
- Methods with no token at all: `ObjectsClient.GetObserved()`, `ObjectsClient.GetMaterialOverride(...)`, `ObjectsClient.SelectedIds`; `AvatarClient.Id` / `Location`; `GroupsClient.ActiveGroup` / `Memberships` / `CreateGroupCost` / `MembershipLimit`; `FriendsClient` snapshot properties; `MoneyClient.ObservedBalance`; `ChatClient.Mute` / `Unmute` / `IsMuted` / `AppliedServerMutes` / `ServerMutes` / `HasLoadedServerMuteList`; `NamesClient.FindCached*`; `ScriptsClient.Pending*`; `SoundClient` only `TriggerAsync` (has token).
- Internal operations also link the per-region connection token; a region change can cancel in-flight calls.

# 31. Monetary or destructive side effects

**Spends L$ / billed:** `MoneyClient.GiveAsync`, `GiveToGroupAsync`, `PayObjectAsync`, `PayUploadChargeAsync`; `UploadsClient.UploadTextureAsync`, `UploadSoundAsync`, `UploadAnimationAsync`, `UploadSnapshotAsync`, `UploadAsync` (expected cost checked); `ObjectsClient.BuyAsync`; `ParcelClient.BuyParcelAsync`, `BuyPassAsync`, `ClaimParcelAsync` (claim price); `GroupsClient.CreateAsync` (group creation fee), `JoinAsync(groupId, membershipFee)` when a fee is known; `ExperiencesClient.AcquireAsync` (may charge); `Profile`/`Thumbnail` uploads via `AvatarClient.UploadProfileImageAsync` and `InventoryClient.UploadThumbnailAsync`.

**Destructive / irreversible:** `InventoryClient.DeleteTrashedItemAsync`, `PurgeTrashAsync`; `GroupsClient.DeleteRoleAsync`, `EjectMemberAsync`, `LeaveAsync`, `SetBanAsync`, `UpdateSettingsAsync`; `AvatarClient.DeletePickAsync`, `DeleteClassifiedAsync`; `ObjectsClient.DeRezAsync`, `DeleteAsync`, `ReleaseOwnershipAsync`, `DelegateToGroupAsync`, `SetOwnerAsync`/`SetOwnersAsync`, `RemoveInventoryItemAsync`, `DetachAttachmentAsync`; `ParcelClient.ReleaseParcelAsync`, `DeedParcelToGroupAsync`, `DivideParcelAsync`, `JoinParcelsAsync`, `ModifyLandAsync`, `ReturnObjectsAsync`, `UpdateAccessListAsync`, `UpdateParcelPropertiesAsync`; `RegionsClient.RestartRegionAsync`, `KickFromEstateAsync`, `TeleportHomeUserAsync`, `TeleportHomeAllUsersAsync`, `ReturnEstateObjectsAsync`, `UploadRawTerrainAsync`, `SetRegionInfoAsync`, `SetEstateInfoAsync`, `SetEstateAccessAsync`; `EnvironmentClient.UpdateRegionAsync` / `UpdateParcelAsync` / `Reset*` (shared state); `ExperiencesClient.UpdateRegionExperiencesAsync` (shared estate config), `UpdateAsync`; `MarketplaceClient.CreateListingAsync` / `UpdateListingAsync` / `AssociateInventoryAsync` / `DeleteListingAsync`; `ChatClient.SendNearbyAsync`, `SendDirectAsync`, `SendConferenceMessageAsync`, `GroupsClient.SendChatAsync`, `SendNoticeAsync`, `TeleportClient.OfferAsync`, `SoundClient.TriggerAsync` (audible), `ViewerEffectsClient.SendPointAsync` / `SendBeamAsync` (visible to nearby residents), `GestureClient.PlayAsync` (plays animations, sounds and nearby chat), `ScriptsClient.AnswerPermissionsAsync` (can grant DebitMoney/Attach/Teleport), `AgentClient.ReportAbuseAsync`.

# 32. Gaps that limit a GUI

1. **No observed-avatar snapshot or avatar lookup.** `Objects.GetObserved()` excludes avatars; there is no public `GetAvatars()`/`TryGetAvatar`. Only `AvatarChangedEvent` / `WorldObjectChangedEvent` streams, `Animations.GetObservedStates()` (animation ids only), and `Map.CoarseLocations` (coarse positions, excludes self/tracked target). A GUI must maintain its own avatar table from events.
2. **No nearby-chat or IM history/backlog.** Chat and IM are event-only (`ReadEventsAsync` is single consumer and drops oldest; typed `Subscribe` starts at subscribe time). Persistent chat history exists only for service-side direct conversations (`GetPersistentConversationsAsync` / `GetPersistentHistoryAsync`, newest first); group-chat and conference session history is fetched with `FetchConferenceHistoryAsync` (oldest to newest, auto-fetched when `AutoFetchConferenceHistory` is true). There is no local chat log.
3. **No public connection state/identity object.** `SecondLifeClient` has no `IsConnected`, `AgentId`, `AgentName`, `Session`, or `CurrentRegion` property. Use `Avatar.Id`, `Regions.Current`, and `ConnectionEvent`/`RegionEnteredEvent`; all client calls throw when not connected.
4. **Teleport offers have no `AcceptOfferAsync`.** Accept a `TeleportMessageEvent` offer by calling `Teleport.ToLureAsync(TransactionId)` (or `ToGodlikeLureAsync`); decline with `DeclineOfferAsync`. There is no API that accepts a teleport *request* from another resident other than offering back.
5. **No MFA / terms acceptance.** Login returns `GridErrorCode.MfaRequired` or `TermsRequired`; the client cannot satisfy them.
6. **No asset encoding/decoding/rendering.** Uploads require caller-encoded JPEG2000/Ogg/etc.; asset reads are raw bytes (`Inventory.GetAssetAsync`, `Xfers.DownloadFileAsync`). No texture decoding, image display, mesh loading, sound playback, or note-card rich rendering.
7. **No full inventory tree in one call and no inventory search.** `GetSkeleton()` is login folder metadata only; use `FetchFolderAsync` with depth (max 50) or recursive calls. `WatchItemsAsync` observes direct items in supplied personal folders only (not folders, not Library; first snapshot reports existing items as Added).
8. **No group directory listing beyond membership.** `Groups.Memberships` is the joined-group snapshot; discovery uses `Directory.FindGroupsAsync`. There is no "groups I can join" API.
9. **No renderer pick.** Touch/drag face information must be supplied by the GUI (`TouchSurfaceInfo`); without it the viewer's uninitialized pick is sent.
10. **No other-avatar appearance fetch.** `Appearance.Self` and `AvatarAppearanceReceivedEvent` only; there is no request/response API for another avatar's attachments or appearance.
11. **No built-in retry for ambiguous operations.** Many mutating calls warn the caller to inspect state before retrying (inventory create/copy/move, rez, attachments, AIS writes). There is no idempotency key.
12. **No client-side local mute by name.** `Chat.Mute(Guid)` filters locally by id; by-name muting requires `AddServerMuteAsync(..., ObjectMuteType.ByName)` and a server round trip.
13. **Display names are gated at construction.** `Names.GetOwnAsync` / `SetOwnAsync` throw unless `SecondLifeClient` was created with `enableDisplayNames: true`; there is no runtime switch.
14. **No offline/local persistence.** Inventory, friends, groups, and mute caches are session-scoped; no database, offline mode, or conversation persistence. The mute-list file cache is the only disk state.
15. **No session-level region/position convenience.** `Avatar.Location` can be null before the first update; `Parcels.Current` can be null before the first parcel reply; `Regions.Current` is null before region entry.

# 33. GestureClient (`client.Gestures`)

Source: `LibFopSLop.Client/GestureClient.cs`

The viewer's gesture input and playback, a port of `LLGestureMgr`: the active set is the login gesture
list plus Current Outfit Folder gesture links, each asset parsed with `Protocol.GestureCodec`.

| Signature | Purpose |
|---|---|
| `public IReadOnlyList<ActiveGesture> Active { get; }` | Loaded active set; `IsLoaded`/`IsLoading` report refresh state. |
| `public Task<int> RefreshActiveAsync(CancellationToken cancellationToken = default)` | Reloads the active set; a failing item is reported as `GestureLoadFailedEvent` and skipped. |
| `public Task EnsureLoadedAsync(CancellationToken cancellationToken = default)` | Loads once and caches. |
| `public GestureTriggerMatch MatchTrigger(string text)` | `LLGestureMgr::triggerAndReviseString`: the first space-delimited token matching an active trigger is replaced by that gesture's replace text (or dropped when empty); ties choose randomly. Returns the revised line and the chosen gesture; the caller starts it. |
| `public static GestureTriggerMatch MatchTrigger(IReadOnlyList<ActiveGesture> active, string text)` | Pure overload for tests/agents without a session. |
| `public ActiveGesture? MatchKey(byte key, uint mask)` | `LLGestureMgr::triggerGesture`: exact stored key/mask match, excluding gestures waiting for that key's release. |
| `public static ActiveGesture? MatchKey(IReadOnlyList<ActiveGesture> active, byte key, uint mask, Func<ActiveGesture, bool>? isWaitingForKeyRelease = null)` | Pure overload. |
| `public void NotifyKeyReleased(byte key, uint mask)` | `triggerGestureRelease`: unblocks `WAIT_FLAG_KEY_RELEASE` playbacks. |
| `public Task PlayAsync(ActiveGesture gesture, bool fromKeyPress = false, CancellationToken cancellationToken = default)` | Runs the steps: animation start/stop (AgentAnimation, no echo wait), one-shot sounds (SoundTrigger), nearby chat, and waits (time, key release, all animations; 30 s/600 s caps). Completion means all steps ran, not that the simulator confirmed each one. |
| `public bool IsPlaying(Guid itemId)` | True while a playback of that item is running. |

Records/events: `ActiveGesture(ItemId, AssetId, Name, Trigger, ReplaceText, Key, Mask, Steps)`,
`GestureTriggerMatch(Found, Text, Gesture)`, `GestureStartedEvent`, `GestureFinishedEvent`,
`GestureLoadFailedEvent`. `Key` is the official KEY code stored in the asset: ASCII for letters/digits,
0xA1–0xAC for F1–F12, and `GestureClient.NoKey` (0xFF, `KEY_NONE`) for no key; `Mask` is Ctrl 1 /
Alt 2 / Shift 4.

The GUI wires `MatchTrigger` into outgoing nearby chat (before chat-command parsing, as
`llfloaterimnearbychat.cpp:694-712` does), `MatchKey` into the World tab's key handling, and the numpad
divide `start_gesture` key into the composer.

# 34. ViewerEffectsClient (`client.Effects`)

Source: `LibFopSLop.Client/ClientSession.ViewerEffects.cs` (class `ViewerEffectsClient`)

The viewer's HUD effect stream (`ViewerEffect`, Medium 17): the server broadcasts effects it receives from
one viewer to the other agents nearby. Rows carry the LLHUDObject type ordinal (BEAM 7, POINT 9, SPHERE 11,
SPIRAL 12, EDIT 13, LOOKAT 14, POINTAT 15, BLOB 18, RESET_SKELETON 19), a duration and RGBA colour, and a
type-specific binary block. The spiral family's block is the official 56-byte source UUID / target UUID /
global position layout (`llhudeffecttrail.cpp`). POINTAT uses a 57-byte block (source avatar UUID, target
object UUID, object-local offset as three doubles, point-at type), packed and parsed by
`SimMessages.PointAtEffectData` / `SimMessages.TryReadPointAtEffectData`. Effects arrive on both the agent
and child-agent circuits; `ViewerEffectReceivedEvent` reports the raw row plus the region handle and the
position converted to that region's local metres.

| Signature | Purpose |
|---|---|
| `public Task SendPointAsync(Vector3 globalPosition, float duration = 0.5f, Vector4? color = null, CancellationToken cancellationToken = default)` | Sends `LL_HUD_EFFECT_POINT`: the teleport-in/out spiral the official viewer creates at the agent's position on login and around `TeleportFinish` (`LL_HUD_DUR_SHORT` is 1 s). The position is Second Life global metres, not region-local. |
| `public Task SendBeamAsync(Guid sourceId, Guid targetId, float duration = 1f, Vector4? color = null, CancellationToken cancellationToken = default)` | Sends `LL_HUD_EFFECT_BEAM` from one object to another, the stream used when inventory is given or a texture is applied. The receiver resolves both UUIDs against its scene, so objects that are not streamed there drop the trail. |
| `public Task PointAtAsync(Guid targetObjectId, Vector3 localOffset, ViewerEffectPointAtTarget target = ViewerEffectPointAtTarget.Select, CancellationToken cancellationToken = default)` | Sends `LL_HUD_EFFECT_POINTAT` for a selected (`Select`) or dragged (`Grab`) object; `localOffset` is object-local. Uses one stable effect id for the session and the official 4 Hz / 5 cm position throttle, so repeated calls are cheap. |
| `public Task ClearPointAtAsync(CancellationToken cancellationToken = default)` | Sends the official POINTAT clear row with the same effect id: type NONE, null target, zero position and zero duration. Idempotent. `PointAtEffectId` exposes the stable id. |
| `public Task SendResetSkeletonAsync(Guid targetObjectId, bool resetAnimations, CancellationToken cancellationToken = default)` | Sends `LL_HUD_EFFECT_RESET_SKELETON` (type 19), the avatar menu's Reset Skeleton / Reset Skeleton and Animations row. The 17-byte TypeData carries the target avatar and the reset-animations flag; receivers reset the target skeleton, and with the flag the owner's animations stop. |

Events: `ViewerEffectReceivedEvent(SimViewerEffect Effect, ulong RegionHandle, Vector3 RegionPosition)`.
`SimViewerEffect` exposes `EffectId`, `AgentId`, `Type`, `Duration`, `Color`, `SourceId`, `TargetId`,
`GlobalX/Y/Z`, `HasGlobalPosition` and the raw `TypeData`; `IsSpiralFamily` is true for 7/9/11/12/13.
Unrelated types are delivered as rows but have no parsed geometry.

The GUI stores spiral-family rows in `MainViewModel.ViewerEffects` and renders their particle trails. A
remote teleport automatically emits the departure POINT spiral through the origin simulator at
TeleportStart, the TeleportEnd POINT spiral through the destination simulator once the new region's
`AgentMovementComplete` supplies the arrival position, and a login spiral on the first region ready of a
session (all cyan 0/1/1, 0.5 s); the `viewer-effects` live feature exercises both directions between two
colocated bots. Selecting or grabbing an object broadcasts the POINTAT hint through
`WorldViewport.PointAtChanged` (gated by `WorldSelectionHints`); incoming POINTAT rows pose the source
avatar's left arm with the LLEditingMotion two-bone IK port, and `/animations` reports each avatar's
`pointAt` state (`solved` or a failure status). The avatar context menu's Reset Skeleton actions call
`SendResetSkeletonAsync` for self and reset a remote avatar locally, mirroring
`LLAvatarResetSkeleton`/`LLHUDEffectResetSkeleton`.
