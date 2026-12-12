using System.Collections.ObjectModel;
using System.Numerics;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private readonly DispatcherTimer _radarTimer;
        private readonly DispatcherTimer _groupRosterSyncTimer = new() { Interval = TimeSpan.FromSeconds(10) };
        private readonly Dictionary<Guid, FriendViewModel> _friendMap = [];
        private readonly Dictionary<Guid, GroupViewModel> _groupMap = [];
        private readonly Dictionary<Guid, RadarAvatarViewModel> _avatarMap = [];
        // The avatar's Title name-value pair (active group title), shown above the name like the
        // official name tag. Updated from scene avatar updates, which carry FirstName/LastName/Title.
        private readonly Dictionary<Guid, string> _avatarTitles = [];
        private readonly Dictionary<Guid, SceneEntity> _avatarPositions = [];
        private IReadOnlyDictionary<string, string>? _selfNameValues;
        private readonly Dictionary<Guid, RadarObjectViewModel> _objectMap = [];
        private DateTimeOffset _lastRadarNameResolution = DateTimeOffset.MinValue;
        private bool _avatarPresenceInitialized;
        private bool _presenceSeeding;
        private DateTimeOffset _presenceSeedingDeadline;
        private Guid _activeGroupId = Guid.Empty;
        private RadarObjectViewModel? _selectedRadarObject;
        private bool _rosterLoaded;
        private bool _groupRosterSynced;
        private string _nearbyFilter = string.Empty;
        private WorldAvatarNameTagDirectory _nameTagDirectory = WorldAvatarNameTagDirectory.Empty;
        private DateTimeOffset _lastNameTagDisplayNameFetch = DateTimeOffset.MinValue;

        private void InitializeGroupRosterSync()
        {
            _groupRosterSyncTimer.Tick += (_, _) =>
            {
                _groupRosterSyncTimer.Stop();
                _groupRosterSynced = true;
            };
        }

        private void BeginGroupRosterSync()
        {
            _groupRosterSynced = false;
            _groupRosterSyncTimer.Stop();
            _groupRosterSyncTimer.Start();
        }

        private void ExtendGroupRosterSyncQuietPeriod()
        {
            _groupRosterSyncTimer.Stop();
            _groupRosterSyncTimer.Start();
        }

        private void EndGroupRosterSync()
        {
            _groupRosterSyncTimer.Stop();
            _groupRosterSynced = false;
        }

        public ObservableCollection<FriendViewModel> Friends { get; } = [];
        public ObservableCollection<GroupViewModel> Groups { get; } = [];
        public ObservableCollection<RadarAvatarViewModel> NearbyAvatars { get; } = [];
        public ObservableCollection<RadarObjectViewModel> NearbyObjects { get; } = [];
        public ObservableCollection<RadarAvatarViewModel> FilteredNearbyAvatars { get; } = [];
        public ObservableCollection<RadarObjectViewModel> FilteredNearbyObjects { get; } = [];

        public string NearbyFilter
        {
            get => _nearbyFilter;
            set
            {
                if (SetProperty(ref _nearbyFilter, value))
                {
                    OnPropertyChanged(nameof(HasNearbyFilter));
                    OnPropertyChanged(nameof(NearbyFilterStatus));
                    RebuildNearbyFilteredCollections();
                }
            }
        }

        public bool HasNearbyFilter => string.IsNullOrWhiteSpace(NearbyFilter) == false;

        /// <summary>
        /// Id-to-name snapshot the 3D viewport queries for floating name tags. It is swapped only
        /// when a resident's resolved tag text changes, so the viewport keeps its cached textures.
        /// </summary>
        public WorldAvatarNameTagDirectory NameTagDirectory => _nameTagDirectory;

        /// <summary>
        /// Name-value pairs tracked for an avatar (FirstName/LastName/Title from the simulator plus script
        /// pairs), or null when the avatar has not delivered any. Diagnostics and the name tag read this.
        /// </summary>
        public IReadOnlyDictionary<string, string>? GetAvatarNameValues(Guid avatarId)
        {
            if (avatarId == _selfId)
            {
                return _selfNameValues;
            }

            return _avatarPositions.TryGetValue(avatarId, out var entity) ? entity.NameValues : null;
        }

        private void RefreshNameTagDirectory()
        {
            var entries = new List<WorldAvatarNameTagEntry>(_avatarMap.Count);
            foreach (var avatar in _avatarMap.Values)
            {
                // LLVOAvatar::idleUpdateNameTagText derives the status line from the signaled
                // ANIM_AGENT_AWAY / ANIM_AGENT_DO_NOT_DISTURB animations, not from a message flag.
                var signals = _avatarAnimationSignals.GetValueOrDefault(avatar.AgentId);
                var away = signals is not null && signals.Any(signal => signal.Id == AnimationsClient.AwayAnimationId);
                var busy = signals is not null && signals.Any(signal => signal.Id == AnimationsClient.DoNotDisturbAnimationId);
                entries.Add(new WorldAvatarNameTagEntry(
                    avatar.AgentId,
                    avatar.RawDisplayName,
                    avatar.Username,
                    avatar.LegacyName,
                    away,
                    busy,
                    _avatarTitles.GetValueOrDefault(avatar.AgentId)));
            }

            var next = WorldAvatarNameTagDirectory.Create(_nameTagDirectory, entries);
            if (ReferenceEquals(next, _nameTagDirectory))
            {
                return;
            }

            _nameTagDirectory = next;
            OnPropertyChanged(nameof(NameTagDirectory));
        }

        /// <summary>
        /// Asks the display-name service for residents whose tags are still showing the legacy name.
        /// Throttled so a busy region cannot flood the capability; failures leave the legacy line.
        /// </summary>
        private void RequestNameTagDisplayNames(SecondLifeClient client)
        {
            var now = DateTimeOffset.UtcNow;
            if (now - _lastNameTagDisplayNameFetch < TimeSpan.FromSeconds(10))
            {
                return;
            }

            var missing = _avatarMap.Values
                .Where(avatar => string.IsNullOrWhiteSpace(avatar.RawDisplayName) || avatar.RawDisplayName == "??")
                .Select(avatar => avatar.AgentId)
                .Take(100)
                .ToArray();
            if (missing.Length == 0)
            {
                return;
            }

            _lastNameTagDisplayNameFetch = now;
            _ = FetchDisplayNamesAsync(client, missing, _sessionLifetime.Token);
        }

        /// <summary>A short, plain-language description of the active Nearby filter.</summary>
        public string NearbyFilterStatus
        {
            get
            {
                if (HasNearbyFilter == false)
                {
                    return string.Empty;
                }

                var matched = FilteredNearbyAvatars.Count;
                var total = NearbyAvatars.Count;
                return $"Filter on: showing {matched} of {total} nearby {(total == 1 ? "person" : "people")}.";
            }
        }

        public RelayCommand ClearNearbyFilterCommand { get; private set; } = null!;

        /// <summary>The object selected in the Nearby tab; its details are shown in the Object details pane.</summary>
        public RadarObjectViewModel? SelectedRadarObject
        {
            get => _selectedRadarObject;
            private set
            {
                if (SetProperty(ref _selectedRadarObject, value))
                {
                    OnPropertyChanged(nameof(HasSelectedRadarObject));
                }
            }
        }

        public bool HasSelectedRadarObject => SelectedRadarObject is not null;

        public string FriendsSummary
        {
            get
            {
                var online = Friends.Count(friend => friend.Online);
                return Friends.Count == 0 ? "No friends loaded." : $"{online} online of {Friends.Count} friends.";
            }
        }

        public bool IsNoActiveGroup => _activeGroupId == Guid.Empty;

        public bool HasGroups => Groups.Count > 0;

        public string GroupsSummary
        {
            get
            {
                if (Groups.Count == 0)
                {
                    return "No groups loaded.";
                }

                var active = Groups.FirstOrDefault(group => group.IsActive);
                return IsNoActiveGroup || active is null
                    ? $"{Groups.Count} group memberships. No active group."
                    : $"{Groups.Count} group memberships. Active group: {active.Name}.";
            }
        }

        public Func<string, string, Task<bool>>? ConfirmAsync { get; set; }

        public event EventHandler<ProfileRequest>? ResidentProfileRequested;
        public event EventHandler<ObjectPropertiesRequest>? ObjectPropertiesRequested;
        public event EventHandler<GroupRequest>? GroupInfoRequested;
        public event EventHandler<GroupRequest>? GroupNoticesRequested;
        public event EventHandler<PayRequest>? PayRequested;
        public event EventHandler<GroupNoticesPayload>? GroupNoticesUpdated;
        public event EventHandler<GroupNoticeEvent>? GroupNoticeDetailReceived;

        public sealed record ProfileRequest(Guid AgentId, string Name);
        public sealed record ObjectPropertiesRequest(Guid ObjectId, string Name);
        public sealed record GroupRequest(Guid GroupId, string Name);
        public sealed record PayRequest(Guid TargetId, string TargetName, bool IsObject, int SuggestedAmount = 0);
        public sealed record GroupNoticesPayload(Guid GroupId, string GroupName, IReadOnlyList<GroupNoticeSummary> Notices);

        private async Task InitializeRosterAsync(SecondLifeClient client, CancellationToken token)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                await RefreshFriendsAsync(client, timeout.Token).ConfigureAwait(true);
                await RefreshGroupsAsync(client, timeout.Token).ConfigureAwait(true);
                _rosterLoaded = true;
                RefreshRadar();
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !token.IsCancellationRequested)
            {
                StatusDetail = $"Some people or group data could not be loaded: {ErrorText.Describe(exception)}";
            }
        }

        private async Task RefreshFriendsAsync(SecondLifeClient client, CancellationToken token)
        {
            IReadOnlyList<Buddy> buddies;
            try
            {
                buddies = client.Friends.Buddies;
            }
            catch (InvalidOperationException)
            {
                return;
            }

            var seen = new HashSet<Guid>();
            var unresolved = new List<Guid>();
            var friendsChanged = false;
            foreach (var buddy in buddies)
            {
                seen.Add(buddy.AgentId);
                if (!_friendMap.TryGetValue(buddy.AgentId, out var friend))
                {
                    var cached = client.Names.FindCachedAgentName(buddy.AgentId)?.FullName;
                    if (string.IsNullOrWhiteSpace(cached))
                    {
                        unresolved.Add(buddy.AgentId);
                    }

                    friend = new FriendViewModel(
                        this,
                        buddy.AgentId,
                        cached ?? "Resolving name…",
                        buddy.Online,
                        buddy.RightsTo,
                        buddy.RightsFrom);
                    _friendMap.Add(buddy.AgentId, friend);
                    Friends.Add(friend);
                    friendsChanged = true;
                }
                else
                {
                    friend.UpdatePresence(buddy.Online);
                    friend.UpdateRights(buddy.RightsTo, buddy.RightsFrom);
                }
            }

            foreach (var stale in _friendMap.Keys.Where(id => !seen.Contains(id)).ToArray())
            {
                var friend = _friendMap[stale];
                _friendMap.Remove(stale);
                Friends.Remove(friend);
                friendsChanged = true;
            }

            if (friendsChanged)
            {
                // RenderAvatarComplexityMode's friend exemption depends on this list.
                InvalidateJellyScan();
            }

            SortFriends();
            NotifyRosterSummaries();
            if (unresolved.Count > 0)
            {
                await ResolveFriendNamesAsync(client, unresolved, token).ConfigureAwait(true);
            }
        }

        private async Task ResolveFriendNamesAsync(SecondLifeClient client, IReadOnlyList<Guid> ids, CancellationToken token)
        {
            try
            {
                var names = await client.Names.ResolveAgentNamesAsync(ids, token).ConfigureAwait(true);
                foreach (var name in names)
                {
                    if (_friendMap.TryGetValue(name.AgentId, out var friend))
                    {
                        friend.UpdateName(name.FullName);
                    }
                }

                await FetchDisplayNamesAsync(client, ids, token).ConfigureAwait(true);
                SortFriends();

                SortFriends();
            }
            catch (Exception)
            {
            }
        }

        private void SortFriends()
        {
            var ordered = Friends
                .OrderByDescending(friend => friend.Online)
                .ThenBy(friend => friend.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            for (var index = 0; index < ordered.Length; index++)
            {
                var current = Friends.IndexOf(ordered[index]);
                if (current != index)
                {
                    Friends.Move(current, index);
                }
            }
        }

        private async Task RefreshGroupsAsync(SecondLifeClient client, CancellationToken token)
        {
            IReadOnlyList<GroupMembershipEvent> memberships;
            try
            {
                memberships = client.Groups.Memberships;
            }
            catch (InvalidOperationException)
            {
                return;
            }

            var active = client.Groups.ActiveGroup?.GroupId ?? _activeGroupId;
            var seen = new HashSet<Guid>();
            foreach (var membership in memberships)
            {
                seen.Add(membership.GroupId);
                if (!_groupMap.TryGetValue(membership.GroupId, out var group))
                {
                    group = new GroupViewModel(
                        this,
                        membership.GroupId,
                        membership.Name,
                        membership.GroupPowers,
                        membership.Contribution,
                        membership.AcceptNotices,
                        membership.GroupId == active,
                        membership.InsigniaId);
                    _groupMap.Add(membership.GroupId, group);
                    Groups.Add(group);
                }
                else
                {
                    group.UpdateMembership(
                        membership.Name,
                        membership.GroupPowers,
                        membership.Contribution,
                        membership.AcceptNotices,
                        membership.InsigniaId);
                    group.IsActive = membership.GroupId == active;
                }
            }

            foreach (var stale in _groupMap.Keys.Where(id => !seen.Contains(id)).ToArray())
            {
                var group = _groupMap[stale];
                _groupMap.Remove(stale);
                Groups.Remove(group);
            }

            SortGroups();
            NotifyRosterSummaries();
            _ = client.Groups.RequestActiveAsync(token);
        }

        private void SortGroups()
        {
            var ordered = Groups
                .OrderByDescending(group => group.IsActive)
                .ThenBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            for (var index = 0; index < ordered.Length; index++)
            {
                var current = Groups.IndexOf(ordered[index]);
                if (current != index)
                {
                    Groups.Move(current, index);
                }
            }
        }

        /// <summary>Refreshes the Nearby radar from the observed scene snapshot. Called every two seconds.</summary>
        private void RefreshRadar()
        {
            if (State != SessionState.Connected || _session.Client is not { } client)
            {
                return;
            }

            try
            {
                ExpirePresenceSeeding();
                var self = client.Avatar.Location;
                var observed = client.Objects.GetObserved();
                var currentRegion = client.Regions.Current?.Handle ?? self?.RegionHandle ?? 0;
                var neighborRegions = client.Regions.Neighbors.ToHashSet();
                var seenAvatars = new HashSet<Guid>();
                var seenObjects = new HashSet<Guid>();
                if (currentRegion != 0)
                {
                    // Child-region coarse rows become the current region's fallback after a crossing.
                    // Keep the destination snapshot briefly so the targeted resident stays visible
                    // and trackable until the root circuit sends full avatar updates.
                    var now = DateTimeOffset.UtcNow;
                    foreach (var handle in _coarseRegions.Keys.ToArray())
                    {
                        var isCurrent = handle == currentRegion;
                        var isNeighbor = neighborRegions.Contains(handle);
                        var staleCurrent = isCurrent
                            && _coarseRegionUpdatedAt.TryGetValue(handle, out var updatedAt)
                            && now - updatedAt > TimeSpan.FromSeconds(30);
                        if ((isCurrent == false && isNeighbor == false) || staleCurrent)
                        {
                            _coarseRegions.Remove(handle);
                            _coarseRegionUpdatedAt.Remove(handle);
                        }
                    }

                    // A region change does not blank the radar; entries from regions that are no longer
                    // current or connected are dropped on this tick, after the new region has had a
                    // chance to publish its own avatar updates.
                    foreach (var staleId in _avatarPositions
                        .Where(pair => pair.Value.RegionHandle != currentRegion
                            && neighborRegions.Contains(pair.Value.RegionHandle) == false)
                        .Select(pair => pair.Key)
                        .ToArray())
                    {
                        _avatarPositions.Remove(staleId);
                        if (_avatarMap.Remove(staleId, out var staleAvatar) == true)
                        {
                            NearbyAvatars.Remove(staleAvatar);
                            FilteredNearbyAvatars.Remove(staleAvatar);
                        }
                    }
                }

                foreach (var entity in _avatarPositions.Values)
                {
                    if (currentRegion != 0
                        && entity.RegionHandle != currentRegion
                        && neighborRegions.Contains(entity.RegionHandle) == false)
                    {
                        continue;
                    }

                    seenAvatars.Add(entity.Id);
                    var name = client.Names.FindCachedAgentName(entity.Id)?.FullName ?? string.Empty;
                    var distance = RegionDistance.Between(self, entity.RegionHandle, entity.Position);
                    var positionText = FormatPosition(entity.Position);
                    var regionName = RegionNameForHandle(entity.RegionHandle, currentRegion);
                    if (_avatarMap.TryGetValue(entity.Id, out var avatar))
                    {
                        avatar.Update(name, positionText, distance, _friendMap.ContainsKey(entity.Id), entity.Position, entity.RegionHandle, regionName);
                    }
                    else
                    {
                        avatar = new RadarAvatarViewModel(this, entity.Id, name);
                        avatar.Update(name, positionText, distance, _friendMap.ContainsKey(entity.Id), entity.Position, entity.RegionHandle, regionName);
                        _avatarMap.Add(entity.Id, avatar);
                        NearbyAvatars.Add(avatar);
                    }

                    UpdateDirectConversationTitle(entity.Id, avatar, name);
                }

                // Neighbour simulators report their residents through CoarseLocationUpdate on the
                // child circuit. Use those live, named rows when no full avatar update is available;
                // the snapshot for a region that just became current remains the fallback until the
                // root circuit replaces it with full updates.
                foreach (var pair in _coarseRegions)
                {
                    if (pair.Key != currentRegion && neighborRegions.Contains(pair.Key) == false)
                    {
                        continue;
                    }

                    foreach (var (agentId, coarse) in pair.Value)
                    {
                        if (agentId == _selfId || _avatarPositions.ContainsKey(agentId) == true)
                        {
                            continue;
                        }

                        seenAvatars.Add(agentId);
                        var coarsePosition = new Vector3(coarse.X, coarse.Y, coarse.Z * 4f);
                        var name = client.Names.FindCachedAgentName(agentId)?.FullName ?? string.Empty;
                        var distance = RegionDistance.Between(self, pair.Key, coarsePosition);
                        var positionText = FormatPosition(coarsePosition);
                        var regionName = RegionNameForHandle(pair.Key, currentRegion);
                        if (_avatarMap.TryGetValue(agentId, out var avatar))
                        {
                            avatar.Update(name, positionText, distance, _friendMap.ContainsKey(agentId), coarsePosition, pair.Key, regionName);
                        }
                        else
                        {
                            avatar = new RadarAvatarViewModel(this, agentId, name);
                            avatar.Update(name, positionText, distance, _friendMap.ContainsKey(agentId), coarsePosition, pair.Key, regionName);
                            _avatarMap.Add(agentId, avatar);
                            NearbyAvatars.Add(avatar);
                        }

                        UpdateDirectConversationTitle(agentId, avatar, name);
                    }
                }

                // The main list keeps only the nearest objects so a region with thousands of prims
                // cannot flood the UI. The dedicated objects browser reads the full snapshot.
                var objectCandidates = new List<(WorldObjectSnapshot Entity, double Distance)>();
                foreach (var entity in observed)
                {
                    if (currentRegion != 0 && entity.RegionHandle != currentRegion)
                    {
                        continue;
                    }

                    if (entity.Pcode == 47 || entity.Pcode is 95 or 111 or 255)
                    {
                        continue;
                    }

                    var candidateDistance = DistanceBetween(self, entity.Position);
                    if (candidateDistance is > 128)
                    {
                        continue;
                    }

                    objectCandidates.Add((entity, candidateDistance ?? double.MaxValue));
                }

                foreach (var (entity, _) in objectCandidates
                    .OrderBy(candidate => candidate.Distance)
                    .Take(300))
                {
                    seenObjects.Add(entity.Id);
                    var objectName = entity.Properties?.Name ?? entity.Text ?? string.Empty;
                    var description = entity.Properties?.Description ?? string.Empty;
                    var objectDistance = DistanceBetween(self, entity.Position);
                    var objectPosition = FormatPosition(entity.Position);
                    if (_objectMap.TryGetValue(entity.Id, out var radarObject))
                    {
                        radarObject.Update(objectName, description, objectPosition, objectDistance, string.Empty);
                    }
                    else
                    {
                        radarObject = new RadarObjectViewModel(this, entity.Id, entity.LocalId, objectName, description);
                        radarObject.Update(objectName, description, objectPosition, objectDistance, string.Empty);
                        _objectMap.Add(entity.Id, radarObject);
                        NearbyObjects.Add(radarObject);
                    }

                    var isGroupOwned = entity.Flags.HasFlag(ObjectFlags.GroupOwned);
                    var ownerId = isGroupOwned ? Guid.Empty : entity.Properties?.OwnerId ?? Guid.Empty;
                    var isWorn = entity.AttachmentState is > 0;
                    var isWornByMe = isWorn && ownerId != Guid.Empty && ownerId == _selfId;
                    var isClickable = entity.Flags.HasFlag(ObjectFlags.HandlesTouch)
                        || entity.ClickAction is ObjectClickAction.Touch or ObjectClickAction.Sit
                            or ObjectClickAction.Buy or ObjectClickAction.Pay or ObjectClickAction.Open
                            or ObjectClickAction.Play or ObjectClickAction.OpenMedia or ObjectClickAction.Zoom;
                    var isSittable = entity.ClickAction == ObjectClickAction.Sit
                        || !string.IsNullOrWhiteSpace(entity.Properties?.SitName);
                    radarObject.UpdateMetadata(
                        ownerId,
                        radarObject.OwnerName,
                        isGroupOwned,
                        entity.Flags.HasFlag(ObjectFlags.Scripted),
                        isClickable,
                        isSittable,
                        isWornByMe,
                        isWorn && !isWornByMe,
                        entity.Flags.HasFlag(ObjectFlags.OwnedByYou),
                        entity.Flags.HasFlag(ObjectFlags.TakesMoney));
                }

                RemoveStale(NearbyAvatars, _avatarMap, seenAvatars);
                RemoveStale(NearbyObjects, _objectMap, seenObjects);
                SortNearbyAvatars();
                RebuildNearbyFilteredCollections();
                UpdateMapProjection();
                NotifyRosterSummaries();
                ResolveRadarNames(client);
                RefreshNameTagDirectory();
                RequestNameTagDisplayNames(client);
                ExpireTyping();
                _avatarPresenceInitialized = true;
            }
            catch (InvalidOperationException)
            {
            }
            catch (Exception exception)
            {
                StatusDetail = $"Nearby list update failed: {ErrorText.Describe(exception)}";
            }
        }

        private void UpdateDirectConversationTitle(Guid agentId, RadarAvatarViewModel avatar, string legacyName)
        {
            var conversation = Conversations.FirstOrDefault(candidate =>
                candidate.Kind == ConversationKind.Direct && candidate.TargetId == agentId);
            if (conversation is null
                || (conversation.Title != "Unknown resident" && conversation.Title != "Resolving name…"))
            {
                return;
            }

            var resolved = avatar.FormattedName;
            if (string.IsNullOrWhiteSpace(resolved) || resolved == "Resolving name…")
            {
                resolved = legacyName;
            }

            if (string.IsNullOrWhiteSpace(resolved) == false)
            {
                conversation.Title = resolved;
            }
        }

        /// <summary>
        /// Maps an attachment root's parent local id back to the avatar that wears it. Avatars are
        /// tracked separately from ordinary objects, and the self avatar is not in the radar map.
        /// </summary>
        internal bool TryResolveAvatarLocalId(
            ulong regionHandle,
            uint localId,
            out Guid agentId,
            out string name)
        {
            agentId = Guid.Empty;
            name = string.Empty;
            if (localId == 0)
            {
                return false;
            }

            foreach (var pair in _avatarPositions)
            {
                var entity = pair.Value;
                if (entity.LocalId != localId
                    || (regionHandle != 0 && entity.RegionHandle != regionHandle))
                {
                    continue;
                }

                agentId = pair.Key;
                name = Client?.Names.FindCachedAgentName(agentId)?.FullName ?? string.Empty;
                return true;
            }

            return false;
        }

        internal bool TryGetAvatarPosition(Guid agentId, out Vector3 position)
        {
            if (_avatarPositions.TryGetValue(agentId, out var entity) && entity.Position is { } found)
            {
                position = found;
                return true;
            }

            position = default;
            return false;
        }

        private void HandleAvatarChanged(AvatarChangedEvent changed)
        {
            if (changed.Entity.Id == _selfId)
            {
                if (changed.Change == SceneChange.Removed)
                {
                    _avatarAppearanceMaterials.Remove(changed.Entity.Id);
                    _avatarAppearanceProportions.Remove(changed.Entity.Id);
                    _selfNameValues = null;
                    ForgetAvatarAnimationState(changed.Entity.Id);
                    RenderScene.Remove(changed.Entity.Id);
                    return;
                }

                if (changed.Entity.NameValues is { } selfNameValues)
                {
                    _selfNameValues = selfNameValues;
                }

                UpsertRenderAvatar(changed.Entity, isSelf: true);
                return;
            }

            if (changed.Change == SceneChange.Removed)
            {
                _avatarAppearanceMaterials.Remove(changed.Entity.Id);
                _avatarAppearanceProportions.Remove(changed.Entity.Id);
                _avatarTitles.Remove(changed.Entity.Id);
                ForgetAvatarAnimationState(changed.Entity.Id);
                var wasTracked = _avatarPositions.Remove(changed.Entity.Id);
                RenderScene.Remove(changed.Entity.Id);
                if (_avatarMap.Remove(changed.Entity.Id, out var removed))
                {
                    NearbyAvatars.Remove(removed);
                    FilteredNearbyAvatars.Remove(removed);
                    NotifyRosterSummaries();
                }

                RefreshNameTagDirectory();

                if (wasTracked
                    && _presenceSeeding == false
                    && _avatarPresenceInitialized == true
                    && _settings.AnnounceRegionPresence == true)
                {
                    _ = AnnouncePresenceAsync(changed.Entity.Id, entering: false);
                }

                return;
            }

            if (TryUpdateAvatarTitle(changed.Entity) == true)
            {
                RefreshNameTagDirectory();
            }

            if (changed.Entity.Position is not null)
            {
                var entity = changed.Entity;
                if (entity.ParentLocalId != 0)
                {
                    var transform = _session.Client is { } client
                        ? ScenePositionResolver.ResolveSeatedAvatarTransform(entity, client.Objects.GetObserved())
                        : null;
                    if (transform is { } seatedTransform)
                    {
                        entity = entity with
                        {
                            Position = seatedTransform.Position,
                            Rotation = seatedTransform.Rotation,
                        };
                    }
                    else if (_avatarPositions.TryGetValue(entity.Id, out var previous)
                        && previous.Position is { } previousPosition)
                    {
                        // Keep the last standing position when the seat cannot be resolved.
                        entity = entity with { Position = previousPosition };
                    }
                }

                if (entity.ParentLocalId != 0)
                {
                    SetAvatarLocomotion(entity.Id, AvatarLocomotion.Idle, 0);
                }
                else if (entity.Position is { } locomotionPosition)
                {
                    TrackAvatarLocomotion(entity.Id, locomotionPosition);
                }

                var isNew = _avatarPositions.ContainsKey(entity.Id) == false;
                _avatarPositions[entity.Id] = entity;
                UpsertRenderAvatar(entity, isSelf: false);
                if (isNew && _presenceSeeding == true)
                {
                    // Keep the quiet period open while the region's initial avatars are still arriving.
                    ExtendPresenceSeeding();
                }
                else if (isNew && _avatarPresenceInitialized == true && _settings.AnnounceRegionPresence == true)
                {
                    _ = AnnouncePresenceAsync(changed.Entity.Id, entering: true);
                }
            }
        }

        /// <summary>
        /// Updates the cached Title name-value pair from an avatar update. Returns true when the
        /// name-tag directory must rebuild (the title appeared, changed or was cleared).
        /// </summary>
        private bool TryUpdateAvatarTitle(SceneEntity entity)
        {
            if (entity.NameValues is null)
            {
                return false;
            }

            var title = entity.NameValues.TryGetValue("Title", out var value) ? value?.Trim() ?? string.Empty : string.Empty;
            var hadTitle = _avatarTitles.TryGetValue(entity.Id, out var previous);
            if (title.Length == 0)
            {
                if (hadTitle == false)
                {
                    return false;
                }

                _avatarTitles.Remove(entity.Id);
                return true;
            }

            if (hadTitle == true && string.Equals(previous, title, StringComparison.Ordinal) == true)
            {
                return false;
            }

            _avatarTitles[entity.Id] = title;
            return true;
        }

        /// <summary>
        /// Silences enter/leave announcements until the region's initial avatar list has settled.
        /// Region entry and crossings replay every nearby avatar, which must not look like an entrance.
        /// </summary>
        private void BeginPresenceSeeding()
        {
            _presenceSeeding = true;
            _avatarPresenceInitialized = false;
            _presenceSeedingDeadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(4);
        }

        private void ExpirePresenceSeeding()
        {
            if (_presenceSeeding == true && DateTimeOffset.UtcNow >= _presenceSeedingDeadline)
            {
                _presenceSeeding = false;
                _avatarPresenceInitialized = true;
            }
        }

        private void ExtendPresenceSeeding()
        {
            if (_presenceSeeding == true)
            {
                _presenceSeedingDeadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(3);
            }
        }

        private async Task AnnouncePresenceAsync(Guid agentId, bool entering)
        {
            if (_settings.AnnounceRegionPresence == false || _session.Client is not { } client)
            {
                return;
            }

            var name = client.Names.FindCachedAgentName(agentId)?.FullName;
            if (string.IsNullOrWhiteSpace(name))
            {
                try
                {
                    var resolved = await ResolveResidentNamesAsync([agentId], _sessionLifetime.Token).ConfigureAwait(true);
                    name = resolved.GetValueOrDefault(agentId);
                }
                catch (Exception)
                {
                    // The presence line still identifies the resident by UUID when names fail.
                }
            }

            if (_settings.AnnounceRegionPresence == false)
            {
                return;
            }

            name = DisplayNameFor(agentId, string.IsNullOrWhiteSpace(name) ? "Resident" : name);
            var action = entering == true ? "Add player" : "Remove player";
            var message = AddMessageTo(
                _nearbyConversation,
                name,
                agentId,
                entering == true ? "entered the region." : "left the region.",
                ChatMessageKind.Presence,
                markUnread: false,
                isOwn: false,
                contextName: action);
            if (_settings.AnnounceOnlyWhenUnfocused == false || IsWindowActive == false)
            {
                Announcer.Announce(message.AccessibleText, AnnouncementPriority.Polite);
            }
        }

        private static void RemoveStale<T>(
            ObservableCollection<T> collection,
            Dictionary<Guid, T> map,
            HashSet<Guid> seen)
            where T : class
        {
            var staleKeys = map.Where(pair => !seen.Contains(pair.Key)).Select(pair => pair.Key).ToArray();
            foreach (var key in staleKeys)
            {
                if (map.Remove(key, out var item))
                {
                    collection.Remove(item);
                }
            }
        }

        private void SortNearbyAvatars()
        {
            var ordered = NearbyAvatars
                .OrderBy(avatar => avatar.Distance ?? double.MaxValue)
                .ThenBy(avatar => avatar.FormattedName, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            for (var index = 0; index < ordered.Length; index++)
            {
                var current = NearbyAvatars.IndexOf(ordered[index]);
                if (current != index)
                {
                    NearbyAvatars.Move(current, index);
                }
            }
        }

        private void RebuildNearbyFilteredCollections()
        {
            var filter = NearbyFilter.Trim();
            var avatars = NearbyAvatars
                .Where(avatar => filter.Length == 0
                    || avatar.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                    || avatar.DisplayName.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
                .ToArray();
            var objects = NearbyObjects
                .Where(radarObject => filter.Length == 0
                    || radarObject.DisplayName.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                    || radarObject.Description.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
                .ToArray();
            SyncCollection(FilteredNearbyAvatars, avatars);
            SyncCollection(FilteredNearbyObjects, objects);
            OnPropertyChanged(nameof(NearbyFilterStatus));
        }

        /// <summary>
        /// Applies a desired list without clearing the collection, so a screen-reader user's current
        /// Nearby selection is not destroyed by the two-second radar refresh.
        /// </summary>
        private static void SyncCollection<T>(ObservableCollection<T> target, IReadOnlyList<T> desired)
            where T : class
        {
            var desiredSet = new HashSet<T>(desired);
            for (var index = target.Count - 1; index >= 0; index--)
            {
                if (!desiredSet.Contains(target[index]))
                {
                    target.RemoveAt(index);
                }
            }

            for (var index = 0; index < desired.Count; index++)
            {
                var item = desired[index];
                var existing = target.IndexOf(item);
                if (existing < 0)
                {
                    target.Insert(Math.Min(index, target.Count), item);
                }
                else if (existing != index)
                {
                    target.Move(existing, index);
                }
            }

            while (target.Count > desired.Count)
            {
                target.RemoveAt(target.Count - 1);
            }
        }

        private void ResolveRadarNames(SecondLifeClient client)
        {
            var now = DateTimeOffset.UtcNow;
            if (now - _lastRadarNameResolution < TimeSpan.FromSeconds(5))
            {
                return;
            }

            var unknown = NearbyAvatars
                .Where(avatar => avatar.DisplayName == "Resolving name…")
                .Select(avatar => avatar.AgentId)
                .Take(100)
                .ToArray();
            if (unknown.Length == 0)
            {
                return;
            }

            _lastRadarNameResolution = now;
            _ = ResolveRadarNamesAsync(client, unknown);
        }

        private async Task ResolveRadarNamesAsync(SecondLifeClient client, IReadOnlyList<Guid> ids)
        {
            try
            {
                var names = await client.Names.ResolveAgentNamesAsync(ids, _sessionLifetime.Token).ConfigureAwait(true);
                foreach (var name in names)
                {
                    if (_avatarMap.TryGetValue(name.AgentId, out var avatar))
                    {
                        avatar.Update(name.FullName, avatar.PositionText, avatar.Distance, _friendMap.ContainsKey(name.AgentId), avatar.Position);
                    }
                }

                await FetchDisplayNamesAsync(client, ids, _sessionLifetime.Token).ConfigureAwait(true);
            }
            catch (Exception)
            {
            }
        }

        private static double? DistanceBetween(AvatarLocation? self, Vector3? position)
        {
            if (self is null || position is null)
            {
                return null;
            }

            return Vector3.Distance(self.Position, position.Value);
        }

        private static string FormatPosition(Vector3? position)
        {
            return position is { } value
                ? FormattableString.Invariant($"{value.X:0}, {value.Y:0}, {value.Z:0}")
                : string.Empty;
        }

        private void NotifyRosterSummaries()
        {
            OnPropertyChanged(nameof(FriendsSummary));
            OnPropertyChanged(nameof(GroupsSummary));
            OnPropertyChanged(nameof(HasGroups));
            OnPropertyChanged(nameof(IsNoActiveGroup));
        }

        private void ResetRoster()
        {
            ClearNeighborRegionTracking();
            _friendMap.Clear();
            _groupMap.Clear();
            _avatarMap.Clear();
            _avatarPositions.Clear();
            _objectMap.Clear();
            Friends.Clear();
            Groups.Clear();
            NearbyAvatars.Clear();
            NearbyObjects.Clear();
            FilteredNearbyAvatars.Clear();
            FilteredNearbyObjects.Clear();
            SelectedRadarObject = null;
            _activeGroupId = Guid.Empty;
            _rosterLoaded = false;
            _lastRadarNameResolution = DateTimeOffset.MinValue;
            _lastNameTagDisplayNameFetch = DateTimeOffset.MinValue;
            if (_nameTagDirectory.Count > 0)
            {
                _nameTagDirectory = WorldAvatarNameTagDirectory.Empty;
                OnPropertyChanged(nameof(NameTagDirectory));
            }
            _presenceSeeding = false;
            _avatarPresenceInitialized = false;
            ClearMapProjection();
            NotifyRosterSummaries();
        }

        public void OpenDirectMessage(Guid agentId, string name)
        {
            if (!IsConnected || agentId == Guid.Empty)
            {
                return;
            }

            var conversation = GetOrCreateDirectConversation(agentId, name, select: true);
            FocusComposerRequested?.Invoke(this, EventArgs.Empty);
            Announcer.Announce($"Instant messages with {conversation.Title}.", AnnouncementPriority.Polite);
        }

        /// <summary>Grants the mask immediately from the inline friend-rights checkboxes.</summary>
        public async Task<bool> GrantFriendRightsAsync(FriendViewModel friend, uint mask)
        {
            var client = _session.Client;
            if (client is null || IsConnected == false)
            {
                return false;
            }

            try
            {
                await client.Friends.GrantRightsAsync(friend.AgentId, (int)mask, _sessionLifetime.Token).ConfigureAwait(true);
                Announcer.Announce($"Rights for {friend.Name} updated.", AnnouncementPriority.Polite);
                return true;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Announcer.Announce(
                    $"Rights for {friend.Name} could not be updated: {ErrorText.Describe(exception)}",
                    AnnouncementPriority.Assertive);
                return false;
            }
        }

        private int _friendImagesLoading;

        /// <summary>Loads friend profile pictures for the People window without blocking the roster.</summary>
        public async Task LoadFriendImagesAsync(CancellationToken token = default)
        {
            var client = _session.Client;
            if (client is null || Interlocked.Exchange(ref _friendImagesLoading, 1) != 0)
            {
                return;
            }

            try
            {
                using var gate = new SemaphoreSlim(3);
                var friends = Friends.ToArray();
                await Task.WhenAll(friends.Select(async friend =>
                {
                    await gate.WaitAsync(token).ConfigureAwait(true);
                    try
                    {
                        await friend.EnsureAvatarImageAsync(client, token).ConfigureAwait(true);
                    }
                    finally
                    {
                        gate.Release();
                    }
                })).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                Interlocked.Exchange(ref _friendImagesLoading, 0);
            }
        }

        public void RequestResidentProfile(Guid agentId, string name)
        {
            if (IsConnected && agentId != Guid.Empty)
            {
                ResidentProfileRequested?.Invoke(this, new ProfileRequest(agentId, name));
            }
        }

        public void RequestGroupInfo(Guid groupId, string name)
        {
            if (IsConnected && groupId != Guid.Empty)
            {
                GroupInfoRequested?.Invoke(this, new GroupRequest(groupId, name));
            }
        }

        public void RequestGroupNotices(Guid groupId, string name)
        {
            if (!IsConnected || groupId == Guid.Empty)
            {
                return;
            }

            GroupNoticesRequested?.Invoke(this, new GroupRequest(groupId, name));
            var client = _session.Client;
            if (client is not null)
            {
                _ = RequestNoticesAsync(client, groupId, name);
            }
        }

        private async Task RequestNoticesAsync(SecondLifeClient client, Guid groupId, string groupName)
        {
            try
            {
                await client.Groups.RequestNoticeHistoryAsync(groupId, _sessionLifetime.Token).ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                AddSystemMessage($"Could not request notices for {groupName}: {ErrorText.Describe(exception)}", ChatMessageKind.Error);
            }
        }

        public void RequestPayAsync(Guid targetId, string targetName, bool isObject = false)
        {
            if (IsConnected && targetId != Guid.Empty)
            {
                PayRequested?.Invoke(this, new PayRequest(targetId, targetName, isObject));
            }
        }

        /// <summary>Live for-sale state read from the object properties; null when unreadable.</summary>
        public readonly record struct ObjectSaleInfo(ObjectSaleType SaleType, int SalePrice, string Name);

        /// <summary>A buy confirmation was requested for a for-sale object (the viewer's Buy dialog).</summary>
        public sealed record BuyRequest(Guid ObjectId, string ObjectName);

        public event EventHandler<BuyRequest>? BuyRequested;

        /// <summary>Requests the buy confirmation flow for an object's sale entry.</summary>
        public void RequestBuyAsync(Guid objectId, string objectName)
        {
            if (IsConnected && objectId != Guid.Empty)
            {
                BuyRequested?.Invoke(this, new BuyRequest(objectId, objectName));
            }
        }

        /// <summary>An object-contents window was requested for an openable object (the Open click action).</summary>
        public sealed record ObjectContentsRequest(Guid ObjectId, string ObjectName);

        public event EventHandler<ObjectContentsRequest>? ObjectContentsRequested;

        /// <summary>
        /// The Open click action (final_click_action): the official consumes the click and opens the
        /// object-contents floater only when <c>LLViewerObject::allowOpen</c> passes (the object holds
        /// inventory and the agent owns or may modify it, lltoolpie.cpp:345-356). The gate is
        /// re-checked here against the observed root because the rendered flags can be one update
        /// stale.
        /// </summary>
        public void RequestOpenObjectContents(Guid objectId, string objectName)
        {
            if (objectId == Guid.Empty)
            {
                return;
            }

            var canOpen = CanOpenObject(objectId);
            DiagnosticsHub.Record("pointer", "Open click action.", new { objectId, objectName, canOpen });
            if (canOpen == false)
            {
                AddSystemMessage($"{objectName} has no contents you can open.", ChatMessageKind.System);
                return;
            }

            ObjectContentsRequested?.Invoke(this, new ObjectContentsRequest(objectId, objectName));
        }

        /// <summary>
        /// allowOpen for one object: observed root flags when the simulator data is available (a
        /// connected session), else the rendered object's flags (offline fixture). Only the linkset
        /// root decides, matching LLViewerObject::allowOpen's isRootEdit walk.
        /// </summary>
        public bool CanOpenObject(Guid objectId)
        {
            if (objectId == Guid.Empty)
            {
                return false;
            }

            var client = _session.Client;
            if (client is not null)
            {
                var observed = client.Objects.GetObserved();
                var entity = observed.FirstOrDefault(candidate => candidate.Id == objectId);
                if (entity is not null)
                {
                    return WorldObjectOpenRules.CanOpen(ResolveObservedRoot(entity, observed).Flags);
                }
            }

            if (RenderScene.TryGetObject(objectId, out var sceneObject) && sceneObject is not null)
            {
                var root = sceneObject;
                for (var depth = 0; depth < 64 && root.ParentLocalId != 0; depth++)
                {
                    if (RenderScene.TryGetObjectByLocalId(root.ParentLocalId, out var parent) == false
                        || parent is null)
                    {
                        break;
                    }

                    root = parent;
                }

                return WorldObjectOpenRules.CanOpen(root.Flags);
            }

            return false;
        }

        /// <summary>Reads the object's live sale type and price for the buy confirmation.</summary>
        public async Task<ObjectSaleInfo?> GetObjectSaleInfoAsync(Guid objectId)
        {
            var client = _session.Client;
            if (client is null)
            {
                return null;
            }

            try
            {
                var properties = await client.Objects.GetPropertiesAsync(objectId, _sessionLifetime.Token).ConfigureAwait(true);
                var saleType = Enum.IsDefined(typeof(ObjectSaleType), properties.SaleType)
                    ? (ObjectSaleType)properties.SaleType
                    : ObjectSaleType.NotForSale;
                return new ObjectSaleInfo(saleType, properties.SalePrice, properties.Name);
            }
            catch (Exception exception)
            {
                ReportError(exception);
                return null;
            }
        }

        /// <summary>
        /// Buys an object for sale with the viewer's ObjectBuy flow and reports the balance carried by the
        /// MoneyBalanceReply. A null sale type/price asks the object's live properties (ObjectsClient.BuyAsync).
        /// </summary>
        public async Task BuyObjectAsync(Guid objectId, string objectName, ObjectSaleType saleType, int salePrice)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var reply = await client.Objects.BuyAsync(
                    objectId,
                    saleType == ObjectSaleType.NotForSale ? null : saleType,
                    salePrice > 0 ? salePrice : null,
                    cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                var balance = $" Balance: L${reply.Amount:N0}.";
                AddSystemMessage($"Bought {objectName}.{balance}", ChatMessageKind.Notice);
                Announcer.Announce($"Bought {objectName}.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task OfferTeleportToAsync(Guid agentId, string name, string? reason = null)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var text = string.IsNullOrWhiteSpace(reason) ? "Would you like to teleport to me?" : reason.Trim();
                await client.Teleport.OfferAsync(agentId, text, _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Teleport offer sent to {name}.", ChatMessageKind.Notice);
                Announcer.Announce($"Teleport offer sent to {name}.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>True when the resident is on the viewer's friends list.</summary>
        public bool IsFriend(Guid agentId)
        {
            return _friendMap.ContainsKey(agentId);
        }

        /// <summary>True when the friend's rights include sharing their map location with this account.</summary>
        public bool FriendSharesMap(Guid agentId)
        {
            return _friendMap.TryGetValue(agentId, out var friend) && (friend.RightsFrom & 2) != 0;
        }

        /// <summary>Centres the map on the resident when they are visible on the map; otherwise explains why not.</summary>
        public async Task FindResidentOnMapAsync(Guid agentId, string name)
        {
            if (IsConnected == false || _session.Client is not { } client)
            {
                return;
            }

            if (agentId == _selfId)
            {
                var region = client.Regions.Current;
                var location = client.Avatar.Location;
                if (region is null || location is null)
                {
                    Announcer.Announce("Your map position is not available yet.", AnnouncementPriority.Polite);
                    return;
                }

                var (gridX, gridY) = RegionDistance.GridFromHandle(region.Handle);
                RequestMapFocus(new LandmarkTarget(
                    "You",
                    region.Name,
                    region.Handle,
                    gridX,
                    gridY,
                    location.Position.X,
                    location.Position.Y,
                    location.Position.Z)
                {
                    MarkerLabel = "Resident: You",
                    IsFriend = true,
                });
                return;
            }

            if (_friendMap.TryGetValue(agentId, out var friend) == false
                || (friend.RightsFrom & 2) == 0)
            {
                Announcer.Announce(
                    $"{name} does not share their map location with you.",
                    AnnouncementPriority.Polite);
                return;
            }

            if (friend.GlobalLocation is null)
            {
                try
                {
                    await client.Friends.TrackAsync(agentId, _sessionLifetime.Token).ConfigureAwait(true);
                    var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(6);
                    while (friend.GlobalLocation is null && DateTimeOffset.UtcNow < deadline)
                    {
                        await Task.Delay(200, _sessionLifetime.Token).ConfigureAwait(true);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    ReportError(exception);
                    return;
                }
            }

            if (friend.GlobalLocation is not { } global)
            {
                Announcer.Announce($"{name}'s map location is not available right now.", AnnouncementPriority.Polite);
                return;
            }

            var friendGridX = (int)Math.Floor(global.X / 256.0);
            var friendGridY = (int)Math.Floor(global.Y / 256.0);
            var localX = (float)(global.X - friendGridX * 256.0);
            var localY = (float)(global.Y - friendGridY * 256.0);
            var handle = RegionsClient.HandleFromGlobal(friendGridX * 256.0, friendGridY * 256.0);
            RequestMapFocus(new LandmarkTarget(
                name,
                $"Region {friendGridX}, {friendGridY}",
                handle,
                friendGridX,
                friendGridY,
                localX,
                localY,
                0)
            {
                MarkerLabel = $"Resident: {name}",
                IsFriend = true,
            });
        }

        public async Task RemoveFriendAsync(Guid agentId, string name, bool confirm = true)
        {
            if (_friendMap.TryGetValue(agentId, out var friend))
            {
                await TerminateFriendshipAsync(friend, confirm).ConfigureAwait(true);
            }
        }

        public async Task TrackFriendAsync(FriendViewModel friend)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Friends.TrackAsync(friend.AgentId, _sessionLifetime.Token).ConfigureAwait(true);
                friend.UpdateLocation("Tracking…", tracked: true);
                AddSystemMessage($"Tracking {friend.Name}.", ChatMessageKind.System);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task TerminateFriendshipAsync(FriendViewModel friend, bool confirm = true)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            if (confirm)
            {
                if (ConfirmAsync is null)
                {
                    return;
                }

                var confirmed = await ConfirmAsync(
                    $"Remove {friend.Name}?",
                    $"This ends the friendship for both of you. {friend.Name} will be removed from your friends list.").ConfigureAwait(true);
                if (!confirmed)
                {
                    return;
                }
            }

            try
            {
                await client.Friends.TerminateAsync(friend.AgentId, _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Friendship with {friend.Name} ended.", ChatMessageKind.Notice);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public Task OpenGroupChatAsync(GroupViewModel group)
        {
            return OpenGroupChatByIdAsync(group.GroupId, group.Name);
        }

        public async Task OpenGroupChatByIdAsync(Guid groupId, string groupName)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            var conversation = GetOrCreateGroupConversation(groupId, select: true, groupName: groupName);
            FocusComposerRequested?.Invoke(this, EventArgs.Empty);
            Announcer.Announce($"Group chat for {conversation.Title}.", AnnouncementPriority.Polite);
            try
            {
                await client.Groups.StartChatAsync(groupId, _sessionLifetime.Token).ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                AddSystemMessage($"Could not start group chat for {groupName}: {ErrorText.Describe(exception)}", ChatMessageKind.Error);
            }
        }

        public Task ActivateGroupAsync(GroupViewModel group)
        {
            return ActivateGroupByIdAsync(group.GroupId, group.Name);
        }

        public bool CanEjectGroupChatParticipant(Guid groupId, Guid agentId)
        {
            return agentId != _selfId
                && ((_groupMap.GetValueOrDefault(groupId)?.Powers ?? 0) & GroupPowerCatalog.MemberEject) != 0;
        }

        public bool CanBanGroupChatParticipant(Guid groupId, Guid agentId)
        {
            return agentId != _selfId
                && ((_groupMap.GetValueOrDefault(groupId)?.Powers ?? 0) & GroupPowerCatalog.GroupBanAccess) != 0;
        }

        public async Task EjectGroupChatParticipantAsync(Guid groupId, Guid agentId, string name)
        {
            var client = _session.Client;
            if (client is null || ConfirmAsync is null)
            {
                return;
            }

            var groupName = _groupMap.GetValueOrDefault(groupId)?.Name ?? "the group";
            var confirmed = await ConfirmAsync(
                "Eject group member?",
                $"Remove {name} from {groupName}?").ConfigureAwait(true);
            if (confirmed == false)
            {
                return;
            }

            try
            {
                await client.Groups.EjectMemberAsync(groupId, agentId, _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Ejected {name} from {groupName}.", ChatMessageKind.Notice);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task BanGroupChatParticipantAsync(Guid groupId, Guid agentId, string name)
        {
            var client = _session.Client;
            if (client is null || ConfirmAsync is null)
            {
                return;
            }

            var groupName = _groupMap.GetValueOrDefault(groupId)?.Name ?? "the group";
            var confirmed = await ConfirmAsync(
                "Ban group member?",
                $"Ban {name} from {groupName}?").ConfigureAwait(true);
            if (confirmed == false)
            {
                return;
            }

            try
            {
                await client.Groups.SetBanAsync(groupId, agentId, true, _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Banned {name} from {groupName}.", ChatMessageKind.Notice);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>Clears the active group by activating the null group id, the viewer's None entry.</summary>
        public async Task ClearActiveGroupAsync()
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Groups.ActivateAsync(Guid.Empty, _sessionLifetime.Token).ConfigureAwait(true);
                SetActiveGroup(Guid.Empty);
                AddSystemMessage("No active group.", ChatMessageKind.Notice);
                Announcer.Announce("The active group is now None.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task ActivateGroupByIdAsync(Guid groupId, string groupName)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Groups.ActivateAsync(groupId, _sessionLifetime.Token).ConfigureAwait(true);
                SetActiveGroup(groupId);
                AddSystemMessage($"{groupName} is now your active group.", ChatMessageKind.Notice);
                Announcer.Announce($"{groupName} is now your active group.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public Task LeaveGroupAsync(GroupViewModel group)
        {
            return LeaveGroupByIdAsync(group.GroupId, group.Name);
        }

        public async Task LeaveGroupByIdAsync(Guid groupId, string groupName)
        {
            var client = _session.Client;
            if (client is null || ConfirmAsync is null)
            {
                return;
            }

            var confirmed = await ConfirmAsync(
                $"Leave {groupName}?",
                "You will stop receiving this group's chat and notices. You can rejoin later if the group allows it.").ConfigureAwait(true);
            if (!confirmed)
            {
                return;
            }

            try
            {
                await client.Groups.LeaveAsync(groupId, _sessionLifetime.Token).ConfigureAwait(true);
                if (_groupMap.Remove(groupId, out var group))
                {
                    Groups.Remove(group);
                }

                AddSystemMessage($"You left {groupName}.", ChatMessageKind.Notice);
                NotifyRosterSummaries();
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public Task TouchObjectAsync(RadarObjectViewModel radarObject)
        {
            return TouchObjectAsync(radarObject.ObjectId, radarObject.DisplayName);
        }

        public async Task TouchObjectAsync(Guid objectId, string displayName, bool announce = true)
        {
            await TouchObjectAsync(objectId, displayName, surface: null, announce).ConfigureAwait(true);
        }

        /// <summary>
        /// Touches with the caller's pick surface (face and llDetectedTouch* coordinates). The viewport supplies
        /// the HUD pick; menu commands leave it null and send the viewer's uninitialized pick.
        /// </summary>
        public async Task TouchObjectAsync(Guid objectId, string displayName, TouchSurfaceInfo? surface, bool announce = true)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                var touch = surface is { } picked
                    ? client.Objects.RequestTouchAsync(objectId, picked, _sessionLifetime.Token)
                    : client.Objects.RequestTouchAsync(objectId, _sessionLifetime.Token);
                await touch.ConfigureAwait(true);
                DiagnosticsHub.Record("touch", "Touch request sent.", new
                {
                    objectId,
                    announce,
                    face = surface?.FaceIndex,
                });
                if (announce == true)
                {
                    // Viewport HUD clicks stay silent; menu/keyboard touches confirm in the transcript.
                    AddSystemMessage($"Touched {displayName}.", ChatMessageKind.System);
                }
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("touch", "Touch request failed.", new
                {
                    objectId,
                    type = exception.GetType().Name,
                    message = exception.Message,
                });
                ReportError(exception);
            }
        }

        public Task SitOnObjectAsync(RadarObjectViewModel radarObject)
        {
            return SitOnObjectAsync(radarObject.ObjectId, radarObject.DisplayName);
        }

        public async Task SitOnObjectAsync(Guid objectId, string displayName)
        {
            StopResidentPursuitForManualMovement();
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Movement.SitOnAsync(objectId, _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Requested to sit on {displayName}.", ChatMessageKind.System);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public Task TakeObjectAsync(RadarObjectViewModel radarObject)
        {
            return TakeObjectAsync(radarObject.ObjectId, radarObject.DisplayName);
        }

        public async Task TakeObjectAsync(Guid objectId, string displayName)
        {
            var client = _session.Client;
            if (client is null || ConfirmAsync is null)
            {
                return;
            }

            var confirmed = await ConfirmAsync(
                $"Take {displayName}?",
                "Taking transfers the object to your inventory if you have permission. This can remove it from the region.").ConfigureAwait(true);
            if (!confirmed)
            {
                return;
            }

            try
            {
                await client.Objects.DeRezAsync(
                    [objectId],
                    ObjectDeRezDestination.TakeIntoAgentInventory,
                    cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Requested to take {displayName}. Check your inventory.", ChatMessageKind.System);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task TakeObjectCopyAsync(Guid objectId, string displayName)
        {
            var client = _session.Client;
            if (client is null || ConfirmAsync is null)
            {
                return;
            }

            var confirmed = await ConfirmAsync(
                $"Take a copy of {displayName}?",
                "Taking a copy saves the object to your inventory without removing it from the region, if you have permission.").ConfigureAwait(true);
            if (!confirmed)
            {
                return;
            }

            try
            {
                await client.Objects.DeRezAsync(
                    [objectId],
                    ObjectDeRezDestination.SaveIntoAgentInventory,
                    cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Requested a copy of {displayName}. Check your inventory.", ChatMessageKind.System);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task DeleteObjectAsync(Guid objectId, string displayName)
        {
            var client = _session.Client;
            if (client is null || ConfirmAsync is null)
            {
                return;
            }

            var confirmed = await ConfirmAsync(
                $"Delete {displayName}?",
                "Deleting moves the object to your Trash if you have permission. This can remove it from the region.").ConfigureAwait(true);
            if (!confirmed)
            {
                return;
            }

            try
            {
                await client.Objects.DeRezAsync(
                    [objectId],
                    ObjectDeRezDestination.Trash,
                    cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Requested to delete {displayName}.", ChatMessageKind.System);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public void RequestObjectProperties(Guid objectId, string name)
        {
            if (objectId == Guid.Empty)
            {
                return;
            }

            ObjectPropertiesRequested?.Invoke(this, new ObjectPropertiesRequest(objectId, name));
        }

        /// <summary>The radar name for an object, used by the viewport context menu and object windows.</summary>
        public string ResolveObjectDisplayName(Guid objectId)
        {
            return _objectMap.TryGetValue(objectId, out var radarObject)
                && string.IsNullOrWhiteSpace(radarObject.Name) == false
                ? radarObject.Name
                : string.Empty;
        }

        /// <summary>
        /// Click-action data for the world context menu: the object's touch flag and click action, whether it
        /// can be sat on, and whether the agent is currently seated on this object or one of its prims.
        /// </summary>
        public ObjectInteractionState ResolveObjectInteraction(Guid objectId)
        {
            var client = _session.Client;
            if (client is null || objectId == Guid.Empty)
            {
                return default;
            }

            var observed = client.Objects.GetObserved();
            var entity = observed.FirstOrDefault(candidate => candidate.Id == objectId);
            if (entity is null)
            {
                return default;
            }

            var sittable = entity.ClickAction == ObjectClickAction.Sit
                || string.IsNullOrWhiteSpace(entity.Properties?.SitName) == false;
            var saleType = entity.Properties is { } properties
                && Enum.IsDefined(typeof(ObjectSaleType), properties.SaleType)
                ? (ObjectSaleType)properties.SaleType
                : ObjectSaleType.NotForSale;
            // LLSelectMgr's take/delete predicates: taking needs transfer plus modify/ownership
            // (enable_take), deleting needs modify/ownership and a non-permanent, non-character root.
            var canModify = entity.Flags.HasFlag(ObjectFlags.CanModify) || entity.Flags.HasFlag(ObjectFlags.OwnedByYou);
            var canTake = canModify && entity.Flags.HasFlag(ObjectFlags.CanTransfer);
            var canDelete = canModify && entity.Flags.HasFlag(ObjectFlags.Character) == false;
            return new ObjectInteractionState(
                entity.Flags.HasFlag(ObjectFlags.HandlesTouch),
                entity.ClickAction,
                sittable,
                IsSeatedOnObservedObject(entity, observed),
                saleType,
                entity.Properties?.SalePrice ?? 0,
                WorldObjectOpenRules.CanOpen(ResolveObservedRoot(entity, observed).Flags),
                canTake,
                canDelete);
        }

        /// <summary>The linkset root of an observed part; allowOpen and the root's click action read it.</summary>
        private static WorldObjectSnapshot ResolveObservedRoot(
            WorldObjectSnapshot entity,
            IReadOnlyList<WorldObjectSnapshot> observed)
        {
            if (entity.ParentLocalId == 0)
            {
                return entity;
            }

            var byLocalId = new Dictionary<(ulong Region, uint LocalId), WorldObjectSnapshot>();
            foreach (var candidate in observed)
            {
                if (candidate.LocalId != 0)
                {
                    byLocalId[(candidate.RegionHandle, candidate.LocalId)] = candidate;
                }
            }

            var root = entity;
            var current = entity;
            for (var depth = 0; depth < 64 && current.ParentLocalId != 0; depth++)
            {
                if (byLocalId.TryGetValue((current.RegionHandle, current.ParentLocalId), out var parent) == false)
                {
                    break;
                }

                root = parent;
                current = parent;
            }

            return root;
        }

        /// <summary>
        /// True when the agent's avatar is parented to the seat or one of its linkset ancestors. The viewer's
        /// ObjectGrab/sit response parents the avatar to the picked prim, so compare the observed parent local id.
        /// </summary>
        private bool IsSeatedOnObservedObject(WorldObjectSnapshot seat, IReadOnlyList<WorldObjectSnapshot> observed)
        {
            var self = observed.FirstOrDefault(candidate => candidate.Id == _selfId);
            if (self is null || self.ParentLocalId == 0)
            {
                return false;
            }

            var byLocalId = new Dictionary<(ulong Region, uint LocalId), WorldObjectSnapshot>();
            foreach (var worldObject in observed)
            {
                if (worldObject.LocalId != 0)
                {
                    byLocalId[(worldObject.RegionHandle, worldObject.LocalId)] = worldObject;
                }
            }

            var current = seat;
            for (var depth = 0; depth < 64; depth++)
            {
                if (self.ParentLocalId == current.LocalId)
                {
                    return true;
                }

                if (current.ParentLocalId == 0
                    || byLocalId.TryGetValue((current.RegionHandle, current.ParentLocalId), out var parent) == false)
                {
                    return false;
                }

                current = parent;
            }

            return false;
        }

        private void SetActiveGroup(Guid groupId)
        {
            _activeGroupId = groupId;
            foreach (var group in Groups)
            {
                group.IsActive = group.GroupId == groupId;
            }

            SortGroups();
            OnPropertyChanged(nameof(IsNoActiveGroup));
            OnPropertyChanged(nameof(HasGroups));
            NotifyRosterSummaries();
        }

        private void HandleGroupMembership(GroupMembershipEvent membership)
        {
            if (!_groupMap.TryGetValue(membership.GroupId, out var group))
            {
                group = new GroupViewModel(
                    this,
                    membership.GroupId,
                    membership.Name,
                    membership.GroupPowers,
                    membership.Contribution,
                    membership.AcceptNotices,
                    membership.GroupId == _activeGroupId,
                    membership.InsigniaId);
                _groupMap.Add(membership.GroupId, group);
                Groups.Add(group);
                SortGroups();
                if (_groupRosterSynced == true)
                {
                    AddSystemMessage($"Joined group {membership.Name}.", ChatMessageKind.Notice);
                    Announcer.Announce($"You joined the group {membership.Name}.", AnnouncementPriority.Polite);
                }
                else
                {
                    ExtendGroupRosterSyncQuietPeriod();
                }
            }
            else
            {
                group.UpdateMembership(
                    membership.Name,
                    membership.GroupPowers,
                    membership.Contribution,
                    membership.AcceptNotices,
                    membership.InsigniaId);
                if (_groupRosterSynced == false)
                {
                    ExtendGroupRosterSyncQuietPeriod();
                }
            }

            NotifyRosterSummaries();
        }

        private void HandleGroupMembershipEnded(GroupMembershipEndedEvent ended)
        {
            if (_groupMap.Remove(ended.GroupId, out var group))
            {
                Groups.Remove(group);
                if (_groupRosterSynced == true)
                {
                    AddSystemMessage($"Left group {group.Name}.", ChatMessageKind.Notice);
                }
                else
                {
                    ExtendGroupRosterSyncQuietPeriod();
                }

                NotifyRosterSummaries();
            }
        }

        private void HandleActiveGroup(ActiveGroupEvent active)
        {
            // The login reply and RequestActive race at startup; keep the selection state without
            // adding a duplicate "Active group is now" transcript line every time the viewer signs in.
            SetActiveGroup(active.GroupId);
        }

        private void HandleGroupNotice(GroupNoticeEvent notice)
        {
            var groupName = _groupMap.TryGetValue(notice.GroupId, out var group) ? group.Name : "Group";
            var summary = notice.HasAttachment ? $"{notice.Subject} (with attachment)" : notice.Subject;
            AddSystemMessage($"Group notice from {groupName}, {notice.SenderName}: {summary}", ChatMessageKind.Notice);
            if (_settings.AnnounceNotifications == true)
            {
                Announcer.Announce($"Group notice from {groupName}: {notice.Subject}. {notice.Text}", AnnouncementPriority.Polite);
            }
        }

        private void HandleGroupNoticePage(GroupNoticePageEvent page)
        {
            var groupName = _groupMap.TryGetValue(page.GroupId, out var group) ? group.Name : "Group";
            GroupNoticesUpdated?.Invoke(this, new GroupNoticesPayload(page.GroupId, groupName, page.Notices));
        }

        private void HandleGroupInvitation(GroupInvitationEvent invitation)
        {
            var fee = invitation.Fee > 0 ? $" Joining costs L${invitation.Fee}." : string.Empty;
            var text = $"{invitation.SenderName} invited you to join a group. {invitation.Text}{fee}";
            AddSystemMessage(text, ChatMessageKind.Notice);
            Announcer.Announce(text, AnnouncementPriority.Polite);
            GroupInvitationReceived?.Invoke(this, invitation);
        }

        private void HandleFriendshipOffer(FriendshipOfferEvent offer)
        {
            TrackFriendshipOffer(offer);
            var text = $"{offer.SenderName} wants to be your friend: {offer.Text}";
            AddSystemMessage(text, ChatMessageKind.Notice);
            Announcer.Announce($"{offer.SenderName} sent a friendship offer.", AnnouncementPriority.Polite);
            FriendshipOfferReceived?.Invoke(this, offer);
        }

        private void HandleFriendshipAccepted(FriendshipAcceptedEvent accepted)
        {
            AddSystemMessage($"{accepted.SenderName} accepted your friendship offer.", ChatMessageKind.Notice);
            Announcer.Announce($"{accepted.SenderName} accepted your friendship offer.", AnnouncementPriority.Polite);
            if (_session.Client is { } client)
            {
                _ = RefreshFriendsAsync(client, _sessionLifetime.Token);
            }
        }

        private void HandleFriendshipTerminated(FriendshipTerminatedEvent ended)
        {
            if (_friendMap.Remove(ended.OtherId, out var friend))
            {
                Friends.Remove(friend);
                AddSystemMessage($"{friend.Name} ended your friendship.", ChatMessageKind.Notice);
                Announcer.Announce($"{friend.Name} ended your friendship.", AnnouncementPriority.Polite);
                NotifyRosterSummaries();
            }
        }

        private void HandleFriendPresence(IReadOnlyList<Guid> agentIds, bool online)
        {
            var changed = new List<string>();
            foreach (var id in agentIds)
            {
                if (_friendMap.TryGetValue(id, out var friend))
                {
                    if (friend.Online != online)
                    {
                        friend.UpdatePresence(online);
                        changed.Add(friend.Name);
                    }
                }
            }

            if (changed.Count > 0)
            {
                SortFriends();
                NotifyRosterSummaries();
            }

            if (!_rosterLoaded && _session.Client is { } client)
            {
                _ = RefreshFriendsAsync(client, _sessionLifetime.Token);
            }
        }

        private void HandleFriendRights(FriendRightsChangedEvent rights)
        {
            // The rights push is authoritative only as a whole roster snapshot; re-read the buddy list.
            if (_session.Client is { } client)
            {
                _ = RefreshFriendsAsync(client, _sessionLifetime.Token);
            }
        }

        private void HandleFriendLocation(FriendLocationEvent location)
        {
            if (_friendMap.TryGetValue(location.PreyId, out var friend))
            {
                friend.UpdateLocation($"Approximate location {location.GlobalX:0}, {location.GlobalY:0}", tracked: true, location.GlobalX, location.GlobalY);
            }
        }

        private void HandleFriendCoarseLocation(FriendCoarseLocationEvent location)
        {
            if (_friendMap.TryGetValue(location.PreyId, out var friend))
            {
                friend.UpdateLocation($"Near {location.GlobalX:0}, {location.GlobalY:0}", tracked: true, location.GlobalX, location.GlobalY);
            }
        }

        private void HandleCallingCardOffer(CallingCardOfferedEvent offer)
        {
            AddSystemMessage("A resident offered you a calling card.", ChatMessageKind.Notice);
            Announcer.Announce("A resident offered you a calling card.", AnnouncementPriority.Polite);
            CallingCardOfferReceived?.Invoke(this, offer);
        }

        private void HandleInventoryOffer(InventoryOfferEvent offer)
        {
            TrackInventoryOffer(offer);
            var text = $"{offer.SenderName} offered you an inventory item: {offer.Text}";
            AddSystemMessage(text, ChatMessageKind.Notice);
            Announcer.Announce(text, AnnouncementPriority.Polite);
            InventoryOfferReceived?.Invoke(this, offer);
        }

        private void HandleInventoryOfferResponse(InventoryOfferResponseEvent response)
        {
            var name = _friendMap.TryGetValue(response.SenderId, out var friend) ? friend.Name : "The resident";
            AddSystemMessage(
                response.Accepted ? $"{name} accepted your inventory offer." : $"{name} declined your inventory offer.",
                ChatMessageKind.Notice);
        }

        private void HandleResolvedAgentNames(AgentNamesResolvedEvent names)
        {
            foreach (var name in names.Names)
            {
                if (_friendMap.TryGetValue(name.AgentId, out var friend))
                {
                    friend.UpdateName(name.FullName);
                }

                if (_avatarMap.TryGetValue(name.AgentId, out var avatar))
                {
                    avatar.Update(name.FullName, avatar.PositionText, avatar.Distance, _friendMap.ContainsKey(name.AgentId));
                }
            }

            SortFriends();
        }

        private void HandleResolvedGroupNames(GroupNamesResolvedEvent names)
        {
            foreach (var name in names.Names)
            {
                if (_groupMap.TryGetValue(name.GroupId, out var group))
                {
                    group.UpdateMembership(name.Name, group.Powers, group.Contribution, group.AcceptNotices);
                }

                foreach (var conversation in Conversations.Where(candidate =>
                    candidate.Kind == ConversationKind.Group && candidate.TargetId == name.GroupId))
                {
                    if (conversation.Title == "Group")
                    {
                        conversation.Title = name.Name;
                    }
                }
            }
        }

        private void HandleDisplayNameUpdated(DisplayNameUpdatedEvent update)
        {
            ApplyDisplayName(update.Update.Name);
        }

        private void HandleDisplayNameRefreshed(DisplayNameRefreshedEvent refreshed)
        {
            ApplyDisplayName(refreshed.Name);
        }

        private void ApplyDisplayName(AvatarDisplayName name)
        {
            if (_friendMap.TryGetValue(name.AgentId, out var friend))
            {
                friend.UpdateDisplayName(name.Username, name.DisplayName);
                SortFriends();
            }

            if (_avatarMap.TryGetValue(name.AgentId, out var avatar))
            {
                avatar.UpdateDisplayName(name.Username, name.DisplayName);
                RefreshNameTagDirectory();
            }

            if (name.AgentId == _selfId && !string.IsNullOrWhiteSpace(name.DisplayName))
            {
                _selfDisplayName = name.DisplayName;
                if (string.IsNullOrWhiteSpace(name.Username) == false)
                {
                    SelfUsername = name.Username;
                    var legacy = ViewerNameFormatter.LegacyFromUsername(name.Username);
                    if (legacy.Length > 0)
                    {
                        _selfLegacyName = legacy;
                    }
                }

                UpdateSelfName();
            }
        }

        private async Task FetchDisplayNamesAsync(SecondLifeClient client, IReadOnlyList<Guid> ids, CancellationToken token)
        {
            try
            {
                var names = await client.Names.GetManyAsync(ids, token).ConfigureAwait(true);
                foreach (var name in names)
                {
                    ApplyDisplayName(name);
                }
            }
            catch (Exception) when (token.IsCancellationRequested == false)
            {
                // Legacy names remain visible when the display-name service is unavailable.
            }
        }
    }

    /// <summary>Context-menu metadata for one observed object.</summary>
    public readonly record struct ObjectInteractionState(
        bool HandlesTouch,
        ObjectClickAction? ClickAction,
        bool IsSittable,
        bool IsSeatedOnSelection,
        ObjectSaleType SaleType = ObjectSaleType.NotForSale,
        int SalePrice = 0,
        bool CanOpen = false,
        bool CanTake = false,
        bool CanDelete = false);
}
