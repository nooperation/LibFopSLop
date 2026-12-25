using LibFopSLop.Avalonia.Audio;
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
        // Seated avatars whose seat has not streamed in yet, keyed by avatar id (guarded by _avatarStateLock). Like
        // LLViewerObjectList::orphanize (llviewerobjectlist.cpp:1954-1980) they stay invisible until the parent arrives;
        // the animation pump places them once the seat resolves (FollowSeatedAvatarsCore).
        private readonly Dictionary<Guid, SceneEntity> _avatarPendingSeats = [];

        /// <summary>Diagnostics: seated avatars hidden until their seat streams in.</summary>
        internal int PendingSeatedAvatarCount
        {
            get
            {
                lock (_avatarStateLock)
                {
                    return _avatarPendingSeats.Count;
                }
            }
        }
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
        // The offline fixture has no roster; the synthetic crowd gets tag names so the tag pass is
        // renderable (and its depth test inspectable) without a login.
        private WorldAvatarNameTagDirectory? _fixtureNameTagDirectory;
        private DateTimeOffset _lastNameTagDisplayNameFetch = DateTimeOffset.MinValue;
        // Raw tag inputs behind the published directory, keyed by avatar; a coalesced flush compares
        // against these so unchanged residents cost no allocation. Guarded by _avatarStateLock.
        private Dictionary<Guid, WorldAvatarNameTagEntry> _nameTagEntries = [];
        private Dictionary<Guid, WorldAvatarNameTagEntry> _nameTagEntriesScratch = [];
        private readonly HashSet<Guid> _nameTagDirtyAvatars = [];
        private bool _nameTagDirectoryAllDirty;
        private bool _nameTagDirectoryFlushPosted;
        private bool _nameTagEntriesStale;
        // Radar tick scratch: the nearest objects (bounded selection instead of a full sort) and the
        // direct conversations keyed by resident, rebuilt once per tick instead of scanned per avatar.
        private const int RadarObjectLimit = 300;
        private readonly NearestSelector<(WorldObjectSnapshot Entity, double? Distance)> _radarObjectSelector = new(RadarObjectLimit);
        private readonly List<(WorldObjectSnapshot Entity, double? Distance)> _radarNearestObjects = new(RadarObjectLimit);
        private readonly Dictionary<Guid, ConversationViewModel> _radarDirectConversations = [];
        private readonly HashSet<ulong> _radarNeighborRegions = [];
        private readonly HashSet<Guid> _radarSeenAvatars = [];
        private readonly HashSet<Guid> _radarSeenObjects = [];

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
        public RosterFilter<FriendViewModel> FriendFilter { get; }
        public RosterFilter<GroupViewModel> GroupFilter { get; }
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

        public IReadOnlyList<string> NearbySortNames { get; } = ["Nearest", "Name", "Newest", "Last spoke", "Account age"];

        /// <summary>menu_people_nearby_view.xml: the order of Nearby people.</summary>
        public int NearbySort
        {
            get => _settings.NearbySort;
            set
            {
                if (value is < 0 or > SortByAccountAge || value == _settings.NearbySort)
                {
                    return;
                }

                _settings.NearbySort = value;
                _settings.Save();
                OnPropertyChanged(nameof(NearbySort));
                SortNearbyAvatars();
                RebuildNearbyFilteredCollections();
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

        /// <summary>
        /// Marks every resident's name tag for re-evaluation. The work is coalesced: a burst of
        /// events (animation states, cloud changes, the radar tick) produces one rebuild on the
        /// next dispatcher pass, and the published directory is still an immutable snapshot that is
        /// swapped only when a tag's text changed.
        /// </summary>
        private void RefreshNameTagDirectory()
        {
            lock (_avatarStateLock)
            {
                _nameTagDirectoryAllDirty = true;
                ScheduleNameTagDirectoryFlush();
            }
        }

        /// <summary>
        /// Marks one resident's name tag (or the self tag) for re-evaluation; only that entry is
        /// recomputed when the coalesced flush runs, and the directory is rebuilt only when it changed.
        /// </summary>
        private void RefreshNameTagDirectory(Guid avatarId)
        {
            lock (_avatarStateLock)
            {
                if (avatarId == Guid.Empty)
                {
                    return;
                }

                _nameTagDirtyAvatars.Add(avatarId);
                ScheduleNameTagDirectoryFlush();
            }
        }

        private void ScheduleNameTagDirectoryFlush()
        {
            if (_nameTagDirectoryFlushPosted == true)
            {
                return;
            }

            _nameTagDirectoryFlushPosted = true;
            Dispatcher.UIThread.Post(FlushNameTagDirectory);
        }

        private void FlushNameTagDirectory()
        {
            if (TryEnterAvatarState() == false)
            {
                DeferAvatarState(_flushNameTagDirectoryLocked ??= FlushNameTagDirectoryLocked);
                return;
            }

            try
            {
                FlushNameTagDirectoryLocked();
            }
            finally
            {
                ExitAvatarState();
            }
        }

        private Action? _flushNameTagDirectoryLocked;

        private void FlushNameTagDirectoryLocked()
        {
            _nameTagDirectoryFlushPosted = false;
            RefreshNameTagDirectoryCore();
        }

        private void RefreshNameTagDirectoryCore()
        {
            if (_fixtureNameTagDirectory is not null)
            {
                _nameTagDirectoryAllDirty = false;
                _nameTagDirtyAvatars.Clear();
                // The published snapshot no longer reflects the roster entry cache.
                _nameTagEntriesStale = true;
                // The fixture crowd has no roster; rebuild its synthetic tags so diagnostics
                // overrides (the loading cloud) reach the tag's status line.
                var clouded = _avatarCloudOverrides
                    .Where(pair => pair.Value == true)
                    .Select(pair => pair.Key)
                    .ToHashSet();
                _nameTagDirectory = WorldSceneFixture.CreateCrowdNameTagDirectory(clouded);
                OnPropertyChanged(nameof(NameTagDirectory));
                return;
            }

            var changed = _nameTagEntriesStale;
            _nameTagEntriesStale = false;
            if (_nameTagDirectoryAllDirty == true)
            {
                // Rebuild every entry into the scratch table and swap it in only when it differs, so
                // an unchanged roster does not allocate a new directory.
                var next = _nameTagEntriesScratch;
                next.Clear();
                foreach (var avatar in _avatarMap.Values)
                {
                    next[avatar.AgentId] = BuildRosterNameTagEntry(avatar);
                }

                if (TryBuildSelfNameTagEntry(out var selfEntry) == true)
                {
                    next[_selfId] = selfEntry;
                }

                if (changed == true || SameNameTagEntries(_nameTagEntries, next) == false)
                {
                    _nameTagEntriesScratch = _nameTagEntries;
                    _nameTagEntries = next;
                    changed = true;
                }

                _nameTagEntriesScratch.Clear();
            }
            else
            {
                foreach (var avatarId in _nameTagDirtyAvatars)
                {
                    if (TryBuildNameTagEntry(avatarId, out var entry) == true)
                    {
                        if (_nameTagEntries.TryGetValue(avatarId, out var previous) == false || previous != entry)
                        {
                            _nameTagEntries[avatarId] = entry;
                            changed = true;
                        }
                    }
                    else if (_nameTagEntries.Remove(avatarId) == true)
                    {
                        changed = true;
                    }
                }
            }

            _nameTagDirectoryAllDirty = false;
            _nameTagDirtyAvatars.Clear();
            if (changed == false)
            {
                return;
            }

            var directory = WorldAvatarNameTagDirectory.Create(_nameTagDirectory, _nameTagEntries.Values);
            if (ReferenceEquals(directory, _nameTagDirectory))
            {
                return;
            }

            _nameTagDirectory = directory;
            OnPropertyChanged(nameof(NameTagDirectory));
        }

        private bool TryBuildNameTagEntry(Guid avatarId, out WorldAvatarNameTagEntry entry)
        {
            // Same precedence as the full rebuild: the self entry wins over a roster row.
            if (avatarId == _selfId && TryBuildSelfNameTagEntry(out entry) == true)
            {
                return true;
            }

            if (_avatarMap.TryGetValue(avatarId, out var avatar) == true)
            {
                entry = BuildRosterNameTagEntry(avatar);
                return true;
            }

            entry = default;
            return false;
        }

        private WorldAvatarNameTagEntry BuildRosterNameTagEntry(RadarAvatarViewModel avatar)
        {
            // LLVOAvatar::idleUpdateNameTagText derives the status line from the signaled
            // ANIM_AGENT_AWAY / ANIM_AGENT_DO_NOT_DISTURB animations, not from a message flag.
            var away = false;
            var busy = false;
            if (_avatarAnimationSignals.TryGetValue(avatar.AgentId, out var signals) == true && signals is not null)
            {
                for (var index = 0; index < signals.Count; index++)
                {
                    var id = signals[index].Id;
                    if (id == AnimationsClient.AwayAnimationId)
                    {
                        away = true;
                    }
                    else if (id == AnimationsClient.DoNotDisturbAnimationId)
                    {
                        busy = true;
                    }
                }
            }

            if (RlvHidesName(avatar.AgentId))
            {
                // The stand-in alone: a group title can tell who somebody is (LLVOAvatar::idleUpdateNameTagText)
                var standIn = RlvNameFor(avatar.AgentId, avatar.Name);
                return new WorldAvatarNameTagEntry(
                    avatar.AgentId, standIn, string.Empty, standIn, away, busy, null, IsAvatarAppearanceClouded(avatar.AgentId), null);
            }

            return new WorldAvatarNameTagEntry(
                avatar.AgentId,
                avatar.RawDisplayName,
                avatar.Username,
                avatar.LegacyName,
                away,
                busy,
                _settings.NameTagTitles == 2 ? _avatarTitles.GetValueOrDefault(avatar.AgentId) : null,
                IsAvatarAppearanceClouded(avatar.AgentId),
                LabelFor(avatar.AgentId),
                ShowUsername: _settings.NameTagUsernames,
                IsFriend: _settings.NameTagFriends && IsFriend(avatar.AgentId),
                Rgb: ColorFor(avatar.AgentId),
                Typing: IsTypingNearby(avatar.AgentId));
        }

        /// <summary>
        /// The self avatar is not in the roster map, but the official viewer shows your own name
        /// tag in third person (RenderNameShowSelf + AvatarNameTagMode) and hides it in first
        /// person. FirstName/LastName/Title arrive in the self avatar's full ObjectUpdate.
        /// </summary>
        private bool TryBuildSelfNameTagEntry(out WorldAvatarNameTagEntry entry)
        {
            if (_settings.NameTagSelf && _selfNameValues is { } selfValues
                && selfValues.TryGetValue("FirstName", out var selfFirst)
                && selfValues.TryGetValue("LastName", out var selfLast))
            {
                var selfLegacyName = (selfFirst + " " + selfLast).Trim();
                if (selfLegacyName.Length > 0)
                {
                    entry = new WorldAvatarNameTagEntry(
                        _selfId,
                        DisplayName: null,
                        Username: null,
                        LegacyName: selfLegacyName,
                        Away: IsAway,
                        Busy: IsDoNotDisturb,
                        Title: _settings.NameTagTitles != 0 && selfValues.TryGetValue("Title", out var selfTitle) ? selfTitle : null);
                    return true;
                }
            }

            entry = default;
            return false;
        }

        private static bool SameNameTagEntries(
            Dictionary<Guid, WorldAvatarNameTagEntry> left,
            Dictionary<Guid, WorldAvatarNameTagEntry> right)
        {
            if (left.Count != right.Count)
            {
                return false;
            }

            foreach (var pair in left)
            {
                if (right.TryGetValue(pair.Key, out var other) == false || pair.Value != other)
                {
                    return false;
                }
            }

            return true;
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
        /// <summary>The status line under the nearby filter shows while a filter or <c>@shownearby</c> holds.</summary>
        public bool NearbyStatusVisible => HasNearbyFilter || RlvHidesNearby;

        public string NearbyFilterStatus
        {
            get
            {
                if (RlvHidesNearby)
                {
                    return "Unable to see the presence of nearby avatars due to RLV restrictions.";
                }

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

        private string GroupCount => IsConnected && Client?.Groups.MembershipLimit is { } limit ? $"{Groups.Count} of {limit}" : $"{Groups.Count}";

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
                    ? $"{GroupCount} group memberships. No active group."
                    : $"{GroupCount} group memberships. Active group: {active.Name}.";
            }
        }

        public Func<string, string, Task<bool>>? ConfirmAsync { get; set; }

        public event EventHandler<ProfileRequest>? ResidentProfileRequested;
        public event EventHandler<ObjectPropertiesRequest>? ObjectPropertiesRequested;
        /// <summary>Raised for the context menu's Edit action; the shell owns the editor window.</summary>
        public event EventHandler<ObjectEditRequest>? ObjectEditRequested;
        public event EventHandler<GroupRequest>? GroupInfoRequested;
        public event EventHandler<GroupRequest>? GroupNoticesRequested;
        public event EventHandler<PayRequest>? PayRequested;
        public event EventHandler<GroupNoticesPayload>? GroupNoticesUpdated;
        public event EventHandler<GroupNoticeEvent>? GroupNoticeDetailReceived;

        public sealed record ProfileRequest(Guid AgentId, string Name);
        public sealed record ObjectPropertiesRequest(Guid ObjectId, string Name);
        /// <summary>
        /// Opens the scoped transform editor. <paramref name="RootIds"/> carries the whole Shift
        /// selection so one field change can be applied to every selected root; the object id stays
        /// first as the anchor whose values the fields show.
        /// </summary>
        public sealed record ObjectEditRequest(Guid ObjectId, string Name, IReadOnlyList<Guid>? RootIds = null)
        {
            public IReadOnlyList<Guid> EffectiveRootIds => RootIds is { Count: > 0 } ? RootIds : [ObjectId];
        }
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
                    // Known ones as well: their display names have to be asked for
                    unresolved.Add(buddy.AgentId);
                    friend = new FriendViewModel(
                        this,
                        buddy.AgentId,
                        cached ?? "Resolving name…",
                        buddy.Online,
                        buddy.RightsTo,
                        buddy.RightsFrom);
                    if (client.Names.FindLastDisplayName(buddy.AgentId) is { } last)
                    {
                        friend.UpdateDisplayName(last.Username, last.DisplayName);
                    }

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
                RefreshNameTagDirectory();
                HandleFriendsForShownPeople();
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
            // Beside the other names, which can take 20 s when one of them gets no answer
            var displayNames = FetchDisplayNamesAsync(client, ids, token);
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

                await displayNames.ConfigureAwait(true);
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
            RosterOrdering.ApplyOrder(Friends, ordered);
            FriendFilter.Refresh();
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
            RosterOrdering.ApplyOrder(Groups, ordered);
            GroupFilter.Refresh();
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
                var neighborRegions = _radarNeighborRegions;
                neighborRegions.Clear();
                foreach (var neighbor in client.Regions.Neighbors)
                {
                    neighborRegions.Add(neighbor);
                }

                var seenAvatars = _radarSeenAvatars;
                var seenObjects = _radarSeenObjects;
                seenAvatars.Clear();
                seenObjects.Clear();
                IndexDirectConversations();
                if (currentRegion != 0)
                {
                    foreach (var handle in _coarseRegions.Keys.ToArray())
                    {
                        if (handle != currentRegion && neighborRegions.Contains(handle) == false)
                        {
                            _coarseRegions.Remove(handle);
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

                // Coarse positions stand in for everyone without a full avatar update: residents of
                // neighbouring regions, and those of this region beyond the draw distance.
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

                UpdateArrivalAlerts(currentRegion);
                NoteVisitors(currentRegion);
                UpdateAccountAges(currentRegion);

                // The main list keeps only the nearest objects so a region with thousands of prims
                // cannot flood the UI. The dedicated objects browser reads the full snapshot.
                // A bounded max-heap keeps the nearest 300 in observation order for ties, which is
                // exactly the stable OrderBy(distance).Take(300) without sorting every candidate.
                var selector = _radarObjectSelector;
                var nearestObjects = _radarNearestObjects;
                selector.Clear();
                nearestObjects.Clear();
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

                    selector.Offer((entity, candidateDistance), candidateDistance ?? double.MaxValue);
                }

                selector.DrainAscending(nearestObjects);
                foreach (var (entity, objectDistance) in nearestObjects)
                {
                    seenObjects.Add(entity.Id);
                    var objectName = entity.Properties?.Name ?? entity.Text ?? string.Empty;
                    var description = entity.Properties?.Description ?? string.Empty;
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

                // The scratch rows hold snapshots and conversations; release them until the next tick.
                nearestObjects.Clear();
                _radarDirectConversations.Clear();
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

        /// <summary>
        /// Indexes the first direct conversation per resident once per radar tick, so the per-avatar
        /// title fix-up is a lookup instead of a scan of every conversation.
        /// </summary>
        private void IndexDirectConversations()
        {
            _radarDirectConversations.Clear();
            foreach (var conversation in Conversations)
            {
                if (conversation.Kind == ConversationKind.Direct)
                {
                    _radarDirectConversations.TryAdd(conversation.TargetId, conversation);
                }
            }
        }

        private void UpdateDirectConversationTitle(Guid agentId, RadarAvatarViewModel avatar, string legacyName)
        {
            if (_radarDirectConversations.TryGetValue(agentId, out var conversation) == false
                || conversation is null
                || (conversation.Title != "Unknown resident" && conversation.Title != "Resolving name…"))
            {
                return;
            }

            var resolved = NameWithoutLabel(agentId, avatar.FormattedName);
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
                    lock (_avatarStateLock)
                    {
                        _avatarAppearanceMaterials.Remove(changed.Entity.Id);
                        _avatarAppearanceProportions.Remove(changed.Entity.Id);
                    }
                    _selfNameValues = null;
                    _selfSceneEntity = null;
                    ForgetAvatarAnimationState(changed.Entity.Id);
                    RenderScene.Remove(changed.Entity.Id);
                    RefreshNameTagDirectory(changed.Entity.Id);
                    return;
                }

                if (changed.Entity.NameValues is { } selfNameValues)
                {
                    _selfNameValues = selfNameValues;
                    // The third-person self name tag reads these values (RenderNameShowSelf).
                    RefreshNameTagDirectory(changed.Entity.Id);
                }

                // The library's object table skips avatars; the camera reads the self seat from here.
                _selfSceneEntity = changed.Entity;
                TrackSeat(changed.Entity);
                UpsertRenderAvatar(changed.Entity, isSelf: true);
                return;
            }

            if (changed.Change == SceneChange.Removed)
            {
                lock (_avatarStateLock)
                {
                    _avatarAppearanceMaterials.Remove(changed.Entity.Id);
                    _avatarAppearanceProportions.Remove(changed.Entity.Id);
                }
                lock (_avatarStateLock)
                {
                    _avatarTitles.Remove(changed.Entity.Id);
                }
                ForgetAvatarAnimationState(changed.Entity.Id);
                lock (_avatarStateLock)
                {
                    _avatarPendingSeats.Remove(changed.Entity.Id);
                }

                var wasTracked = _avatarPositions.Remove(changed.Entity.Id);
                RenderScene.Remove(changed.Entity.Id);
                if (_avatarMap.Remove(changed.Entity.Id, out var removed))
                {
                    NearbyAvatars.Remove(removed);
                    FilteredNearbyAvatars.Remove(removed);
                    NotifyRosterSummaries();
                }

                RefreshNameTagDirectory(changed.Entity.Id);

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
                RefreshNameTagDirectory(changed.Entity.Id);
            }

            if (changed.Entity.Position is not null)
            {
                var entity = changed.Entity;
                if (entity.ParentLocalId != 0)
                {
                    var transform = _session.Client is { } client
                        ? ScenePositionResolver.ResolveSeatedAvatarTransform(
                            entity,
                            localId => client.Objects.TryGetObservedByLocalId(entity.RegionHandle, localId, out var seat) ? seat : null)
                        : null;
                    if (transform is { } seatedTransform)
                    {
                        entity = entity with
                        {
                            Position = seatedTransform.Position,
                            Rotation = seatedTransform.Rotation,
                        };
                    }
                    else
                    {
                        // The seat has not arrived (common for a neighbour region's child-agent stream). The position
                        // is seat-relative, so using it as a region position drew the avatar at the region origin
                        // (AV2). Hide it like an official orphan and let the animation pump place it when the seat
                        // streams in.
                        lock (_avatarStateLock)
                        {
                            _avatarPendingSeats[entity.Id] = entity;
                        }

                        RenderScene.Remove(entity.Id);
                        return;
                    }
                }

                lock (_avatarStateLock)
                {
                    _avatarPendingSeats.Remove(entity.Id);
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

            lock (_avatarStateLock)
            {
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
            IOrderedEnumerable<RadarAvatarViewModel> sorted = _settings.NearbySort switch
            {
                1 => NearbyAvatars.OrderBy(avatar => avatar.FormattedName, StringComparer.CurrentCultureIgnoreCase),
                2 => NearbyAvatars.OrderByDescending(static avatar => avatar.FirstSeen),
                SortByAccountAge => NearbyAvatars.OrderByDescending(avatar => _accountDates.GetValueOrDefault(avatar.AgentId) ?? DateOnly.MinValue),
                3 => NearbyAvatars.OrderByDescending(avatar => _recentPeople.When(avatar.AgentId) ?? DateTimeOffset.MinValue),
                _ => NearbyAvatars.OrderBy(avatar => avatar.Distance ?? double.MaxValue),
            };
            var ordered = sorted
                .ThenBy(avatar => avatar.Distance ?? double.MaxValue)
                .ThenBy(avatar => avatar.FormattedName, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            RosterOrdering.ApplyOrder(NearbyAvatars, ordered);
        }

        private void RebuildNearbyFilteredCollections()
        {
            var filter = NearbyFilter.Trim();
            var avatars = RlvHidesNearby
                ? []
                : NearbyAvatars
                    .Where(avatar => filter.Length == 0
                        || (RlvHidesName(avatar.AgentId) == false && avatar.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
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
            OnPropertyChanged(nameof(NearbyStatusVisible));
            if (_rlv is { Enabled: true })
            {
                // The hover-text name and location filter holds a snapshot of who is nearby and where
                RefreshRlvHoverTextFilter();
            }
        }

        /// <summary>
        /// Applies a desired list without clearing the collection, so a screen-reader user's current
        /// Nearby selection is not destroyed by the two-second radar refresh.
        /// </summary>
        private static void SyncCollection<T>(ObservableCollection<T> target, IReadOnlyList<T> desired)
            where T : class
        {
            RosterOrdering.Sync(target, desired);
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
            _chatLinkNames.Clear();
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
            ResetAutoAnswers();
            ResetHeldMessages();
            ResetAccountAges();
            ForgetSeat();
            _arrivals.Reset();
            _floods.Reset();
            _lastRadarNameResolution = DateTimeOffset.MinValue;
            _lastNameTagDisplayNameFetch = DateTimeOffset.MinValue;
            lock (_avatarStateLock)
            {
                _nameTagEntries.Clear();
                _nameTagDirtyAvatars.Clear();
                _nameTagDirectoryAllDirty = false;
                _nameTagEntriesStale = false;
            }

            _radarDirectConversations.Clear();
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

        /// <param name="agentId">The resident.</param>
        /// <param name="name">The title of a new conversation.</param>
        /// <param name="isKnown">The user picked the resident by name (friends, groups, search), so nothing is given away.</param>
        public void OpenDirectMessage(Guid agentId, string name, bool isKnown = false)
        {
            if (!IsConnected || agentId == Guid.Empty || (isKnown == false && RlvPermitsIdentifying(agentId) == false))
            {
                return;
            }

            // RLV @startim/@startimto: a new conversation is refused, an open one can still be shown
            // (RlvActions::canStartIM, checked by LLAvatarActions::startIM and the profile, list and picker buttons).
            if (RlvPermitsStartingConversation(agentId, HasDirectConversation(agentId)) == false)
            {
                return;
            }

            var conversation = GetOrCreateDirectConversation(agentId, name, select: true);
            // LLAvatarActions::startIM.
            PlayUiSoundEvent(SoundIds.UiStartIm, "startIm");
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
            RequestResidentProfile(agentId, name, isKnown: false);
        }

        /// <param name="agentId">The resident.</param>
        /// <param name="name">The name to show until the profile arrives.</param>
        /// <param name="isKnown">The user picked the resident by name (friends, groups, search), so nothing is given away.</param>
        public void RequestResidentProfile(Guid agentId, string name, bool isKnown)
        {
            if (IsConnected && agentId != Guid.Empty && (isKnown || RlvPermitsIdentifying(agentId)))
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
            // RLV: paying an object is @buy (canPayObject), paying a resident @pay (canPayAvatar)
            if (IsConnected && targetId != Guid.Empty
                && RlvPermits(isObject ? RlvViewerFeature.BuyObject : RlvViewerFeature.PayResident))
            {
                PayRequested?.Invoke(this, new PayRequest(targetId, isObject ? targetName : RlvContactName(targetId, targetName), isObject));
            }
        }

        /// <summary>Live for-sale state read from the object properties; null when unreadable.</summary>
        public readonly record struct ObjectSaleInfo(ObjectSaleType SaleType, int SalePrice, string Name, uint NextOwnerMask);

        /// <summary>A buy confirmation was requested for a for-sale object (the viewer's Buy dialog).</summary>
        public sealed record BuyRequest(Guid ObjectId, string ObjectName);

        public event EventHandler<BuyRequest>? BuyRequested;

        /// <summary>Requests the buy confirmation flow for an object's sale entry.</summary>
        public void RequestBuyAsync(Guid objectId, string objectName)
        {
            if (IsConnected && objectId != Guid.Empty && RlvPermits(RlvViewerFeature.BuyObject))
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
                return new ObjectSaleInfo(saleType, properties.SalePrice, properties.Name, properties.NextOwnerMask);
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
                name = RlvContactName(agentId, name);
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

        /// <summary>Offers a teleport to several residents in one request, as the official multi-selection menu does.</summary>
        public async Task OfferTeleportToAsync(IReadOnlyList<Guid> agentIds, string reason)
        {
            if (_session.Client is not { } client || agentIds.Count == 0)
            {
                return;
            }

            try
            {
                var text = string.IsNullOrWhiteSpace(reason) ? "Would you like to teleport to me?" : reason.Trim();
                await client.Teleport.OfferAsync(agentIds, text, cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Teleport offer sent to {agentIds.Count} people.", ChatMessageKind.Notice);
                Announcer.Announce($"Teleport offer sent to {agentIds.Count} people.", AnnouncementPriority.Polite);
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

        /// <summary>LLAvatarTracker::isBuddyOnline: a friend whose online status is known to be on.</summary>
        public bool IsFriendOnline(Guid agentId)
        {
            return _friendMap.TryGetValue(agentId, out var friend) && friend.Online;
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
                AvatarId = agentId,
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
            // LLGroupActions::startIM.
            PlayUiSoundEvent(SoundIds.UiStartIm, "startGroupIm");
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

        /// <summary>Bans, and removes a member from the group: a ban alone only keeps people from joining (llpanelgrouproles.cpp, handleBanMember).</summary>
        internal async Task BanFromGroupAsync(SecondLifeClient client, Guid groupId, Guid agentId, bool isMember)
        {
            await client.Groups.SetBanAsync(groupId, agentId, true, _sessionLifetime.Token).ConfigureAwait(true);
            DiagnosticsHub.Record("group", "Banned.", new { group = groupId, agentId, isMember });
            if (isMember)
            {
                await client.Groups.EjectMemberAsync(groupId, agentId, _sessionLifetime.Token).ConfigureAwait(true);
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
                await BanFromGroupAsync(client, groupId, agentId, isMember: true).ConfigureAwait(true);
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
                RememberTouch(objectId, surface);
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

        /// <summary>
        /// menu_attachment_self.xml "Detach item": ObjectDetach for the worn linkset root
        /// (Attachment.Detach / LLSelectMgr::sendDetach). The object id is the attachment root.
        /// </summary>
        public async Task DetachAttachmentAsync(Guid objectId, string displayName)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Objects
                    .DetachAttachmentsAsync([objectId], _sessionLifetime.Token)
                    .ConfigureAwait(true);
                DiagnosticsHub.Record("attachment", "Attachment detach requested.", new { objectId });
                AddSystemMessage($"Detached {displayName}.", ChatMessageKind.System);
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("attachment", "Attachment detach failed.", new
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

        /// <summary>Diagnostics: the last AvatarSitResponse (seat, sit position/rotation in the seat frame, autopilot).</summary>
        public object? LastSitResponse { get; private set; }

        public async Task SitOnObjectAsync(Guid objectId, string displayName)
        {
            await SitOnObjectAsync(objectId, displayName, Vector3.Zero).ConfigureAwait(true);
        }

        /// <summary>
        /// Requests a seat on an object with the clicked surface offset (LLViewerObject::sitOnObject /
        /// handle_object_sit sends pick.mObjectOffset). The offset is in the clicked prim's local frame;
        /// a prim without a sit target can then still place the avatar near the clicked point.
        /// </summary>
        public async Task SitOnObjectAsync(Guid objectId, string displayName, Vector3 offset)
        {
            StopResidentPursuitForManualMovement();
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                // SitOnAsync returns once the simulator has parented the avatar to the seat.
                await client.Movement.SitOnAsync(objectId, offset, _sessionLifetime.Token).ConfigureAwait(true);
                IsSeated = true;
                RememberSeat(objectId, displayName);
                AddSystemMessage($"Requested to sit on {(string.IsNullOrWhiteSpace(displayName) ? "the object" : displayName)}.", ChatMessageKind.System);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>
        /// The AgentRequestSit offset for a click: LLAgentCamera::calcFocusOffset, a region-axis vector from the prim's
        /// position (<see cref="WorldFocusOffset"/>). Without a camera it falls back to hit minus prim position. Returns
        /// zero when the scene no longer holds the object.
        /// </summary>
        public Vector3 ResolveObjectSitOffset(Guid objectId, Vector3 regionPosition, Vector3? cameraPosition = null, Vector3? cameraAt = null)
        {
            if (objectId == Guid.Empty)
            {
                return Vector3.Zero;
            }

            var snapshot = RenderScene.Capture();
            var target = snapshot.Objects.FirstOrDefault(candidate => candidate.Id == objectId);
            if (target is null)
            {
                return Vector3.Zero;
            }

            var objectsByLocalId = WorldSnapshotIndex.ObjectsByLocalId(snapshot);
            var transform = SecondLifeCoordinates.ResolveObjectTransform(target, objectsByLocalId);
            if (Matrix4x4.Decompose(transform, out var scale, out var rotation, out var position) == false)
            {
                return regionPosition - transform.Translation;
            }

            return cameraPosition is { } camera && cameraAt is { } at
                ? WorldFocusOffset.Calculate(position, rotation, scale, camera, at, regionPosition)
                : regionPosition - position;
        }

        /// <summary>
        /// Return-to-owner for someone else's object (LLObjectReturn / DeRez DRD_RETURN_TO_OWNER).
        /// The confirmation keeps a destructive parcel action explicit; the simulator enforces rights.
        /// </summary>
        public async Task ReturnObjectAsync(Guid objectId, string displayName)
        {
            displayName = NameOrThis(displayName);
            var client = _session.Client;
            if (client is null || ConfirmAsync is null)
            {
                return;
            }

            var confirmed = await ConfirmAsync(
                $"Return {displayName}?",
                "Returning sends the object back to its owner if you have parcel return rights.").ConfigureAwait(true);
            if (!confirmed)
            {
                return;
            }

            try
            {
                EmitDeRezEffects([objectId], ObjectDeRezDestination.ReturnToOwner);
                await client.Objects.DeRezAsync(
                    [objectId],
                    ObjectDeRezDestination.ReturnToOwner,
                    cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Requested return of {displayName}.", ChatMessageKind.System);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>
        /// Attaches an owned world root to the agent (menu_object.xml "Put on"; ObjectAttach).
        /// <paramref name="addToExisting"/> maps to the ATTACHMENT_ADD flag, so Add keeps what is
        /// already at the point while Wear replaces it (LLSelectMgr::sendAttach).
        /// </summary>
        public async Task AttachObjectAsync(Guid objectId, AttachmentPoint point, bool addToExisting)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Objects.AttachAsync(
                    objectId,
                    point,
                    rotation: null,
                    addToExisting: addToExisting,
                    cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage(
                    point == AttachmentPoint.Default
                        ? (addToExisting ? "Added attachment." : "Wearing object.")
                        : $"Attached object to {point}.",
                    ChatMessageKind.System);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>
        /// menu_land.xml/menu_object.xml Build: rezzes one volume shape at the clicked surface. The
        /// point comes from the right-click pick; SurfacePoint sets ObjectAdd's BypassRaycast, which
        /// is what the official create tool does for a land hit (lltoolplacer.cpp:98-148). The
        /// simulator still enforces parcel build rights.
        /// </summary>
        public async Task<WorldObjectSnapshot?> CreatePrimitiveAsync(Vector3? surfacePoint, PrimitiveKind kind)
        {
            var client = _session.Client;
            if (client is null)
            {
                return null;
            }

            if (surfacePoint is not { } surface)
            {
                AddSystemMessage("Click a surface to build on.", ChatMessageKind.System);
                return null;
            }

            // VEFFECT AddObject (lltoolplacer.cpp:431-436): a 1 s beam from us to the placement point as ObjectAdd goes out.
            BroadcastSpiralEffect(SimMessages.ViewerEffectBeam, _selfId, Guid.Empty, surface, 1f, "add-object");
            try
            {
                var created = await client.Objects.CreateAsync(
                    new ObjectCreation(surface)
                    {
                        Kind = kind,
                        Placement = ObjectPlacement.SurfacePoint,
                        Scale = _settings.NewObjects.Size,
                        Material = _settings.NewObjects.Material,
                    },
                    _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Created {kind}.", ChatMessageKind.System);
                await FinishNewObjectAsync(client, created.Id).ConfigureAwait(true);
                return created;
            }
            catch (Exception exception)
            {
                ReportError(exception);
                return null;
            }
        }

        /// <summary>The parts of <see cref="NewObjectDefaults"/> that ObjectAdd cannot carry: the texture and the flags.</summary>
        private async Task FinishNewObjectAsync(SecondLifeClient client, Guid objectId)
        {
            var defaults = _settings.NewObjects;
            var token = _sessionLifetime.Token;
            try
            {
                if (defaults.IsBlank)
                {
                    var faces = await client.Objects.GetSurfaceFacesAsync(objectId, token).ConfigureAwait(true);
                    var blank = faces.Select(static face => face with { TextureId = LibFopSLop.Client.Blueprints.BlueprintsClient.BlankTexture }).ToArray();
                    await client.Objects.SetSurfaceFacesAsync(objectId, blank, token).ConfigureAwait(true);
                }

                // Last: a physical object may roll away, and a temporary one has its time running
                if (defaults.Behavior is { } behavior)
                {
                    await client.Objects.SetBehaviorAsync(objectId, behavior, token).ConfigureAwait(true);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                AddSystemMessage($"The object is there, but not all of the values for new objects could be set: {ErrorText.Describe(exception)}", ChatMessageKind.Error);
            }
        }

        /// <summary>
        /// Tools > Scripts (menu_viewer.xml Tools.SelectedScriptAction): applies one script action to
        /// every modifiable script in the clicked linkset. The official queue first requires each
        /// selected object to be scripted and modifiable (QueueObjects, llviewermenu.cpp:8070-8106),
        /// then reads its task inventory and sends ScriptReset/SetScriptRunning per script item.
        /// </summary>
        public Task<ObjectScriptActionOutcome> ApplyObjectScriptActionAsync(
            Guid objectId,
            string displayName,
            ObjectScriptAction action)
        {
            return ApplyObjectScriptActionAsync([objectId], displayName, action);
        }

        /// <summary>Raised when a script queue starts; the window shows its progress (SQ1, LLFloaterScriptQueue).</summary>
        public event EventHandler<ScriptQueueViewModel>? ScriptQueueStarted;

        /// <summary>The last script queue run (diagnostics).</summary>
        public ScriptQueueViewModel? LastScriptQueue { get; private set; }

        /// <summary>The agent region allows Lua scripts (SimulatorFeatures LuaScriptsEnabled, is_lua_scripts_enabled).</summary>
        public bool LuaScriptsEnabled
        {
            get
            {
                try
                {
                    var client = _session.Client;
                    return client?.Avatar.Location?.RegionHandle is { } handle
                        && client.Regions.GetSimulatorFeatures(handle)?.LuaScriptsEnabled == true;
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// Applies one Tools > Scripts bulk action to every selected linkset. The official queue walks
        /// the whole object selection (llviewermenu.cpp QueueObjects), so a multi-object selection
        /// reaches every scripted, modifiable part across all selected roots. Each run opens the queue
        /// floater's progress log (LLFloaterScriptQueue::start, llcompilequeue.cpp:216-226) and processes
        /// parts and scripts one at a time, as objectScriptProcessingQueueCoro does.
        /// </summary>
        public async Task<ObjectScriptActionOutcome> ApplyObjectScriptActionAsync(
            IReadOnlyList<Guid> objectIds,
            string displayName,
            ObjectScriptAction action)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectScriptActionOutcome(0, 0, 0, 0);
            }

            try
            {
                var observed = client.Objects.GetObserved();
                var parts = new List<(Guid Id, string Name)>();
                var seen = new HashSet<Guid>();
                foreach (var objectId in objectIds.Where(id => id != Guid.Empty).Distinct())
                {
                    var entity = observed.FirstOrDefault(candidate => candidate.Id == objectId);
                    if (entity is null)
                    {
                        continue;
                    }

                    var root = ResolveObservedRoot(entity, observed);
                    foreach (var part in ResolveObservedLinkset(entity, observed))
                    {
                        if (part.Flags.HasFlag(ObjectFlags.Scripted) && IsModifiable(part, root) && seen.Add(part.Id))
                        {
                            // Parts the radar has not named fall back to the clicked name, then the default prim name.
                            var partName = ResolveObjectDisplayName(part.Id);
                            parts.Add((part.Id, partName.Length > 0 ? partName : string.IsNullOrWhiteSpace(displayName) ? "Object" : displayName));
                        }
                    }
                }

                if (parts.Count == 0)
                {
                    AddSystemMessage($"No editable scripts on {displayName}.", ChatMessageKind.System);
                    return new ObjectScriptActionOutcome(0, 0, 0, 0);
                }

                var (title, start) = action switch
                {
                    ObjectScriptAction.Reset => ("Reset Progress", "reset"),
                    ObjectScriptAction.Start => ("Set Running Progress", "set running"),
                    ObjectScriptAction.Stop => ("Set Not Running Progress", "set not running"),
                    ObjectScriptAction.Delete => ("Delete Progress", "delete"),
                    _ => ("Recompilation Progress", "recompile"),
                };
                var queue = new ScriptQueueViewModel(title);
                LastScriptQueue = queue;
                ScriptQueueStarted?.Invoke(this, queue);
                queue.Add($"Starting {start} of {parts.Count} items.");
                var token = _sessionLifetime.Token;
                IReadOnlyCollection<Guid>? contributorExperiences = null;
                if (IsCompileAction(action))
                {
                    // startQueue: a script bound to an experience recompiles only for its contributors (GetCreatorExperiences).
                    try
                    {
                        contributorExperiences = (await client.Experiences.GetCreatorAsync(token).ConfigureAwait(true)).ToHashSet();
                    }
                    catch (Exception error) when (error is HttpRequestException or InvalidOperationException or FormatException)
                    {
                        contributorExperiences = [];
                    }
                }

                var scripts = 0;
                var applied = 0;
                Exception? firstError = null;
                foreach (var (partId, partName) in parts)
                {
                    queue.Add($"Loading inventory for: {partName}");
                    var result = await ApplyScriptActionToPartAsync(client, partId, action, queue, contributorExperiences, token).ConfigureAwait(true);
                    scripts += result.Scripts;
                    applied += result.Applied;
                    firstError ??= result.Error;
                }

                queue.Finish();
                var failed = scripts - applied;
                var outcome = new ObjectScriptActionOutcome(parts.Count, scripts, applied, failed, firstError?.Message);
                DiagnosticsHub.Record("script-queue", "Script queue finished.", new { action = action.ToString(), parts = parts.Count, scripts, applied, failed, messages = queue.Messages.ToArray() });
                if (applied == 0)
                {
                    AddSystemMessage(
                        firstError is null
                            ? $"No editable scripts on {displayName}."
                            : $"Could not apply script action: {firstError.Message}",
                        ChatMessageKind.System);
                    return outcome;
                }

                var verb = action switch
                {
                    ObjectScriptAction.Reset => "Reset",
                    ObjectScriptAction.Start => "Set running",
                    ObjectScriptAction.Stop => "Set not running",
                    ObjectScriptAction.Delete => "Deleted",
                    _ => "Recompiled",
                };
                var failure = failed > 0 ? $" ({failed} skipped or failed)" : string.Empty;
                AddSystemMessage(
                    $"{verb} {applied} script(s) on {displayName}{failure}.",
                    ChatMessageKind.System);
                return outcome;
            }
            catch (Exception exception)
            {
                ReportError(exception);
                return new ObjectScriptActionOutcome(0, 0, 0, 0);
            }
        }

        internal static bool IsCompileAction(ObjectScriptAction action) =>
            action is ObjectScriptAction.CompileMono or ObjectScriptAction.CompileLsl or ObjectScriptAction.CompileLslLuau or ObjectScriptAction.CompileLua;

        /// <summary>The compile_target the menu passes for each Recompile entry (LLToolsSelectedScriptAction, llviewermenu.cpp:8142-8176).</summary>
        internal static string CompileTarget(ObjectScriptAction action) => action switch
        {
            ObjectScriptAction.CompileMono => "mono",
            ObjectScriptAction.CompileLslLuau => "lsl-luau",
            ObjectScriptAction.CompileLua => "luau",
            _ => "lsl2",
        };

        private async Task<(int Scripts, int Applied, Exception? Error)> ApplyScriptActionToPartAsync(
            SecondLifeClient client,
            Guid objectId,
            ObjectScriptAction action,
            ScriptQueueViewModel queue,
            IReadOnlyCollection<Guid>? contributorExperiences,
            CancellationToken token)
        {
            try
            {
                var inventory = await client.Objects.GetInventoryAsync(objectId, token).ConfigureAwait(true);
                // Asset type 10 is LSL source and 11 LSL bytecode (llcommon/llassettype.h);
                // newer Lua scripts use the same source item with a compiler target.
                var scripts = inventory.Items
                    .Where(item => item.Details.Item.AssetType is 10 or 11)
                    .DistinctBy(item => item.Details.Item.Id)
                    .ToList();
                var applied = 0;
                Exception? firstError = null;
                foreach (var script in scripts)
                {
                    var itemId = script.Details.Item.Id;
                    var name = script.Details.Item.Name;
                    try
                    {
                        switch (action)
                        {
                            case ObjectScriptAction.Reset:
                                queue.Add("Resetting: " + name);
                                await client.Objects.RequestScriptResetAsync(objectId, itemId, token).ConfigureAwait(true);
                                break;
                            case ObjectScriptAction.Start:
                                queue.Add("Running: " + name);
                                await client.Objects.SetScriptRunningAsync(objectId, itemId, true, token).ConfigureAwait(true);
                                break;
                            case ObjectScriptAction.Stop:
                                queue.Add("Not running: " + name);
                                await client.Objects.SetScriptRunningAsync(objectId, itemId, false, token).ConfigureAwait(true);
                                break;
                            case ObjectScriptAction.Delete:
                                queue.Add("Deleting: " + name);
                                await client.Objects.RemoveInventoryItemAsync(objectId, itemId, token).ConfigureAwait(true);
                                break;
                            default:
                                if (await RecompileScriptAsync(client, objectId, script, action, queue, contributorExperiences, token).ConfigureAwait(true) == false)
                                {
                                    continue;
                                }

                                break;
                        }

                        applied++;
                    }
                    catch (Exception exception) when (token.IsCancellationRequested == false)
                    {
                        // The simulator enforces the same item-permission gate; one unwritable
                        // script must not stop the queue for the rest of the linkset.
                        queue.Add($"{name}: {exception.Message}");
                        firstError ??= exception;
                    }
                }

                return (scripts.Count, applied, firstError);
            }
            catch (Exception exception) when (token.IsCancellationRequested == false)
            {
                queue.Add("Timeout: " + ResolveObjectDisplayName(objectId));
                return (0, 0, exception);
            }
        }

        /// <summary>
        /// LLFloaterCompileQueue::processScript (llcompilequeue.cpp:345-552): skip scripts the agent cannot modify and
        /// copy, scripts bound to an experience the agent does not contribute to, and sources of the other language;
        /// fetch the source, upload it with the chosen target and the script's experience (running), report the result.
        /// </summary>
        private async Task<bool> RecompileScriptAsync(
            SecondLifeClient client,
            Guid objectId,
            ObjectInventoryItem script,
            ObjectScriptAction action,
            ScriptQueueViewModel queue,
            IReadOnlyCollection<Guid>? contributorExperiences,
            CancellationToken token)
        {
            var details = script.Details;
            var name = details.Item.Name;
            var target = CompileTarget(action);
            if (action == ObjectScriptAction.CompileLua)
            {
                // "auto-luau" style: a Lua source recompiles as luau, an LSL source as lsl-luau.
                target = IsLuaSource(details) ? "luau" : "lsl-luau";
            }

            if (CanModifyAndCopy(details) == false)
            {
                queue.Add($"Skipping: {name}(Permissions)");
                return false;
            }

            var experience = await client.Objects.GetScriptExperienceAsync(objectId, details.Item.Id, token).ConfigureAwait(true) ?? Guid.Empty;
            if (experience != Guid.Empty && contributorExperiences?.Contains(experience) != true)
            {
                var experienceName = _experienceRows.TryGetValue(experience, out var row) ? row.Name : experience.ToString("D");
                queue.Add($"Skipping script {name} with Experience {experienceName}.");
                return false;
            }

            if (IsLuaSource(details) != (target == "luau"))
            {
                queue.Add($"Skipping script \"{name}\" (cannot recompile to {target})");
                return false;
            }

            var source = await client.Objects.GetScriptSourceAsync(objectId, details.Item.Id, token).ConfigureAwait(true);
            var text = source.Source;
            PreparedScript? prepared = null;
            if (target != "luau" && Scripting.ScriptSourceEnvelope.Unwrap(text) is (var written, true))
            {
                // A preprocessed script takes the files it includes as they are now
                prepared = await PrepareScriptAsync(written, name, target == "mono", token).ConfigureAwait(true);
                if (prepared.Result is { HasErrors: true } failed)
                {
                    // The script in the object goes on as it is
                    queue.Add($"Preprocessing of \"{name}\" failed:");
                    foreach (var message in failed.Messages.Where(static message => message.IsError))
                    {
                        queue.Add($"({message.Line}, {message.Column}) : {message.Text}");
                    }

                    return false;
                }

                text = prepared.Upload;
            }

            var result = await client.Objects.UploadScriptAsync(objectId, details.Item.Id, text, true, target, experience, token).ConfigureAwait(true);
            if (result.Compiled)
            {
                queue.Add($"Compilation of \"{name}\" succeeded");
                return true;
            }

            queue.Add($"Compilation of \"{name}\" failed:");
            foreach (var line in result.Errors)
            {
                queue.Add((prepared?.ToErrorRow(line).Text ?? line).Replace("\n", string.Empty, StringComparison.Ordinal));
            }

            return false;
        }

        /// <summary>
        /// LLObjectSelection::getSelectedLinksetCost (llselectmgr.cpp:8069-8096) truncated to an integer: the summed
        /// GetObjectCost linkset resource cost of the selected world roots (attachments have no land impact). Null when
        /// the session is gone.
        /// </summary>
        public async Task<int?> GetSelectionLandImpactAsync(IReadOnlyList<Guid> rootIds)
        {
            if (_session.Client is not { } client)
            {
                return null;
            }

            var observed = client.Objects.GetObserved().ToDictionary(snapshot => snapshot.Id);
            var roots = rootIds.Where(id => observed.TryGetValue(id, out var root) && root.ParentLocalId == 0).Distinct().ToList();
            var total = 0f;
            for (var start = 0; start < roots.Count; start += 16)
            {
                var chunk = roots.GetRange(start, Math.Min(16, roots.Count - start));
                foreach (var cost in await client.Objects.GetServerCostsAsync(chunk).ConfigureAwait(true))
                {
                    if (chunk.Contains(cost.ObjectId))
                    {
                        total += cost.LinkedSetResourceCost;
                    }
                }
            }

            return (int)total;
        }

        /// <summary>The script subtype is the low byte of the item flags; SST_LUA is 1 (llinventorytype.h:155-160).</summary>
        internal static bool IsLuaSource(InventoryItemDetails details) => ((details.Item.Flags ?? 0) & 0xFF) == 1;

        /// <summary>allowModifyBy and allowCopyBy for the agent: owner bits when the agent owns it, else group, else everyone.</summary>
        private bool CanModifyAndCopy(InventoryItemDetails details)
        {
            const uint modify = 0x4000;
            const uint copy = 0x8000;
            var mask = details.OwnerId == _selfId
                ? details.OwnerMask
                : details.IsGroupOwned == true || (details.GroupId is { } group && group != Guid.Empty && Groups.Any(member => member.GroupId == group))
                    ? details.GroupMask
                    : details.EveryoneMask;
            return mask is { } bits && (bits & (modify | copy)) == (modify | copy);
        }

        /// <summary>Mutes one object by UUID (Object Mute, llviewermenu.cpp:3743+).</summary>
        public async Task MuteObjectAsync(Guid objectId, string displayName)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Chat.AddServerMuteAsync(
                    objectId,
                    displayName,
                    ObjectMuteType.Object,
                    0,
                    _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Muted {displayName}.", ChatMessageKind.System);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>Removes an object mute (Object Unmute, menu_object.xml).</summary>
        public async Task UnmuteObjectAsync(Guid objectId, string displayName)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                await client.Chat.RemoveServerMuteAsync(objectId, displayName, _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Unmuted {displayName}.", ChatMessageKind.System);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>True when the object is observed and has a known position for navigation.</summary>
        public bool CanNavigateToObject(Guid objectId)
        {
            return objectId != Guid.Empty
                && _session.Client is { } client
                && client.Objects.TryGetObservedById(objectId, out var candidate)
                && candidate.Position is not null;
        }

        /// <summary>Opens the world map focused on an observed object's region position.</summary>
        public void FocusObjectOnMap(Guid objectId, string name)
        {
            var client = _session.Client;
            var region = client?.Regions.Current;
            var entity = client?.Objects.FindObserved(objectId);
            if (client is null || region is null || entity?.Position is not { } position)
            {
                Announcer.Announce($"{name} is not on the map.", AnnouncementPriority.Polite);
                return;
            }

            var (gridX, gridY) = RegionDistance.GridFromHandle(region.Handle);
            RequestMapFocus(new LandmarkTarget(
                name,
                region.Name,
                region.Handle,
                gridX,
                gridY,
                position.X,
                position.Y,
                position.Z)
            {
                MarkerLabel = $"Object: {name}",
            });
        }

        /// <summary>
        /// Teleports within the current region to a point 1.5 m from the object toward the agent, so
        /// the avatar does not land inside the prim (the alternate-viewer object teleport).
        /// </summary>
        public async Task TeleportToObjectAsync(Guid objectId, string name)
        {
            var client = _session.Client;
            var entity = client?.Objects.FindObserved(objectId);
            if (client is null || entity?.Position is not { } position)
            {
                Announcer.Announce($"{name} is not available to teleport to.", AnnouncementPriority.Polite);
                return;
            }

            var self = client.Avatar.Location?.Position ?? position;
            var away = self - position;
            away.Z = 0;
            if (away.LengthSquared() < 0.0001f)
            {
                away = Vector3.UnitX;
            }
            else
            {
                away = Vector3.Normalize(away);
            }

            await TeleportToWorldPointAsync(position + away * 1.5f).ConfigureAwait(true);
        }

        public Task TakeObjectAsync(RadarObjectViewModel radarObject)
        {
            return TakeObjectAsync(radarObject.ObjectId, radarObject.DisplayName);
        }

        public async Task TakeObjectAsync(Guid objectId, string displayName)
        {
            displayName = NameOrThis(displayName);
            var client = _session.Client;
            if (client is null || ConfirmAsync is null)
            {
                return;
            }

            var confirmed = await ConfirmAsync(
                $"Take {displayName}?",
                ObjectRemovalWarning.Above(
                    ObjectRemovalWarning.ForTaking(RootFlagsOf(client, [objectId])),
                    "Taking transfers the object to your inventory if you have permission. This can remove it from the region.")).ConfigureAwait(true);
            if (!confirmed)
            {
                return;
            }

            try
            {
                EmitDeRezEffects([objectId], ObjectDeRezDestination.TakeIntoAgentInventory);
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
            displayName = NameOrThis(displayName);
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
                EmitDeRezEffects([objectId], ObjectDeRezDestination.SaveIntoAgentInventory);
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

        /// <summary>
        /// ObjectProperties FromTaskID: the prim whose contents this object was rezzed from, or empty. The root's
        /// properties carry it (LLSelectNode::mFromTaskID).
        /// </summary>
        public Guid ResolveFromTaskId(Guid rootId)
        {
            return _session.Client?.Objects.TryGetObservedById(rootId, out var snapshot) == true
                ? snapshot.Properties?.FromTaskId ?? Guid.Empty
                : Guid.Empty;
        }

        /// <summary>
        /// Build > Object > Save Back to Object Contents (save_object_back_to_contents, llviewermenu.cpp:5195-5218):
        /// DeRezObject DRD_SAVE_INTO_TASK_INVENTORY with the source prim as destination; the simulator replaces the
        /// contents item and keeps the rezzed object. No confirmation, as in the official viewer.
        /// </summary>
        public async Task SaveObjectBackToContentsAsync(Guid rootId, string displayName)
        {
            var client = _session.Client;
            var sourceTaskId = ResolveFromTaskId(rootId);
            if (client is null || sourceTaskId == Guid.Empty)
            {
                return;
            }

            try
            {
                var transaction = await client.Objects.DeRezAsync(
                    [rootId],
                    ObjectDeRezDestination.SaveIntoTaskInventory,
                    sourceTaskId,
                    _sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("save-back-to-contents", "Save back to object contents requested.", new { rootId, sourceTaskId, transaction });
                AddSystemMessage($"Saving {displayName} back into the contents of the object it came from.", ChatMessageKind.System);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>An object's name only arrives with its properties, so a question may come before it.</summary>
        private static string NameOrThis(string name) => string.IsNullOrWhiteSpace(name) ? "this object" : name;

        /// <summary>A linked part has the rights of its root.</summary>
        private ObjectFlags?[] RootFlagsOf(SecondLifeClient client, IReadOnlyCollection<Guid> objectIds)
        {
            return [.. objectIds.Select(id => client.Objects.FindObserved(id) is { } found ? (RootOf(client, found) ?? found).Flags : (ObjectFlags?)null)];
        }

        public async Task DeleteObjectAsync(Guid objectId, string displayName)
        {
            displayName = NameOrThis(displayName);
            var client = _session.Client;
            if (client is null || ConfirmAsync is null)
            {
                return;
            }

            var confirmed = await ConfirmAsync(
                $"Delete {displayName}?",
                ObjectRemovalWarning.Above(
                    ObjectRemovalWarning.ForDeleting(RootFlagsOf(client, [objectId])),
                    "Deleting moves the object to your Trash if you have permission. This can remove it from the region.")).ConfigureAwait(true);
            if (!confirmed)
            {
                return;
            }

            try
            {
                EmitDeRezEffects([objectId], ObjectDeRezDestination.Trash);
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

        /// <summary>
        /// Takes or copies a multi-object selection. Combined sends every selected root in one
        /// DeRezObject transaction (a single coalesced inventory item); separate sends one transaction
        /// per root, matching derez_objects_separate (llviewermenu.cpp:5220-5236). Take uses
        /// TAKE_INTO_AGENT_INVENTORY and copy uses SAVE_INTO_AGENT_INVENTORY like handle_take and
        /// handle_take_copy.
        /// </summary>
        public async Task TakeObjectsAsync(IReadOnlyList<Guid> objectIds, bool copy, bool separate)
        {
            var client = _session.Client;
            if (client is null || ConfirmAsync is null)
            {
                return;
            }

            var ids = objectIds.Where(id => id != Guid.Empty).Distinct().ToArray();
            if (ids.Length == 0)
            {
                return;
            }

            var count = ids.Length;
            var title = copy
                ? (separate ? $"Take copies of {count} objects?" : $"Take a copy of {count} objects?")
                : $"Take {count} objects?";
            var message = copy
                ? (separate
                    ? "Each object is saved separately to your inventory if you have permission. This does not remove them from the region."
                    : "The objects are saved to your inventory as one item if you have permission. This does not remove them from the region.")
                : (separate
                    ? "Every object is transferred to your inventory as its own item if you have permission. This can remove them from the region."
                    : "The objects are transferred to your inventory as one combined item if you have permission. This can remove them from the region.");
            if (copy == false)
            {
                message = ObjectRemovalWarning.Above(ObjectRemovalWarning.ForTaking(RootFlagsOf(client, ids)), message);
            }

            var confirmed = await ConfirmAsync(title, message).ConfigureAwait(true);
            if (!confirmed)
            {
                return;
            }

            var destination = copy
                ? ObjectDeRezDestination.SaveIntoAgentInventory
                : ObjectDeRezDestination.TakeIntoAgentInventory;
            try
            {
                if (separate == true)
                {
                    var applied = 0;
                    Exception? firstError = null;
                    foreach (var id in ids)
                    {
                        try
                        {
                            EmitDeRezEffects([id], destination);
                            await client.Objects.DeRezAsync(
                                [id],
                                destination,
                                cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                            applied++;
                        }
                        catch (Exception exception)
                        {
                            firstError ??= exception;
                        }
                    }

                    if (applied > 0)
                    {
                        AddSystemMessage(
                            copy
                                ? $"Requested copies of {applied} of {count} objects separately. Check your inventory."
                                : $"Requested to take {applied} of {count} objects separately. Check your inventory.",
                            ChatMessageKind.System);
                    }

                    if (firstError is not null)
                    {
                        ReportError(firstError);
                    }
                }
                else
                {
                    EmitDeRezEffects(ids, destination);
                    await client.Objects.DeRezAsync(
                        ids,
                        destination,
                        cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                    AddSystemMessage(
                        copy
                            ? $"Requested a copy of {count} objects as one item. Check your inventory."
                            : $"Requested to take {count} objects as one item. Check your inventory.",
                        ChatMessageKind.System);
                }
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>Deletes every selected root to Trash in one DeRezObject transaction.</summary>
        public async Task DeleteObjectsAsync(IReadOnlyList<Guid> objectIds)
        {
            var client = _session.Client;
            if (client is null || ConfirmAsync is null)
            {
                return;
            }

            var ids = objectIds.Where(id => id != Guid.Empty).Distinct().ToArray();
            if (ids.Length == 0)
            {
                return;
            }

            var confirmed = await ConfirmAsync(
                $"Delete {ids.Length} objects?",
                ObjectRemovalWarning.Above(
                    ObjectRemovalWarning.ForDeleting(RootFlagsOf(client, ids)),
                    "Deleting moves the objects to your Trash if you have permission. This can remove them from the region.")).ConfigureAwait(true);
            if (!confirmed)
            {
                return;
            }

            try
            {
                EmitDeRezEffects(ids, ObjectDeRezDestination.Trash);
                await client.Objects.DeRezAsync(
                    ids,
                    ObjectDeRezDestination.Trash,
                    cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Requested to delete {ids.Length} objects.", ChatMessageKind.System);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>Returns every selected root to its owner in one DeRezObject transaction.</summary>
        public async Task ReturnObjectsAsync(IReadOnlyList<Guid> objectIds)
        {
            var client = _session.Client;
            if (client is null || ConfirmAsync is null)
            {
                return;
            }

            var ids = objectIds.Where(id => id != Guid.Empty).Distinct().ToArray();
            if (ids.Length == 0)
            {
                return;
            }

            var confirmed = await ConfirmAsync(
                $"Return {ids.Length} objects?",
                "Returning sends the objects back to their owners if you have parcel return rights.").ConfigureAwait(true);
            if (!confirmed)
            {
                return;
            }

            try
            {
                EmitDeRezEffects(ids, ObjectDeRezDestination.ReturnToOwner);
                await client.Objects.DeRezAsync(
                    ids,
                    ObjectDeRezDestination.ReturnToOwner,
                    cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                AddSystemMessage($"Requested return of {ids.Length} objects.", ChatMessageKind.System);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>
        /// Applies the Edit window's absolute root transform (MultipleObjectUpdate). The library gates
        /// on effective modify rights, including group-owned objects edited under the active group.
        /// </summary>
        public async Task<ObjectTransformOutcome> ApplyObjectTransformAsync(
            Guid objectId,
            Vector3 position,
            Quaternion rotation,
            Vector3 scale,
            bool move = true,
            bool resize = true)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectTransformOutcome(false, null, "Not connected.");
            }

            if (move == false && resize == false)
            {
                return new ObjectTransformOutcome(false, null, "You cannot move or resize this object.");
            }

            try
            {
                // Only send the components the caller may change: move/rotate need move rights,
                // size needs modify rights, and the library keeps the same per-field gate.
                var observed = client.Objects.FindObserved(objectId);
                WorldObjectSnapshot snapshot;
                if (observed is { ParentLocalId: not 0 } worn && IsWornRoot(worn))
                {
                    // A worn root: its parent is the avatar, and the position is an attachment-point offset.
                    var worldTransform = new ObjectTransform(
                        move ? position : null,
                        move ? rotation : null,
                        resize ? scale : null);
                    var confirmed = await client.Objects.SetTransformsAsync(
                        [new ObjectBatchTransform(objectId, worldTransform)],
                        _sessionLifetime.Token).ConfigureAwait(true);
                    snapshot = confirmed[0];
                }
                else if (observed is { ParentLocalId: not 0 })
                {
                    // The editor's fields are the stored transform: parent-relative for a linked
                    // part, which is exactly what SetPartTransformAsync sends.
                    snapshot = await client.Objects.SetPartTransformAsync(
                        objectId,
                        new ObjectPartTransform(
                            move ? position : null,
                            move ? rotation : null,
                            resize ? scale : null),
                        _sessionLifetime.Token).ConfigureAwait(true);
                }
                else
                {
                    var transform = new ObjectTransform(
                        move ? position : null,
                        move ? rotation : null,
                        resize ? scale : null);
                    snapshot = await client.Objects.SetTransformAsync(
                        objectId,
                        transform,
                        _sessionLifetime.Token).ConfigureAwait(true);
                }

                DiagnosticsHub.Record("object-transform", "Object transform applied.", new
                {
                    objectId,
                    move,
                    resize,
                    part = observed is { ParentLocalId: not 0 },
                    position = new[] { position.X, position.Y, position.Z },
                    rotation = new[] { rotation.X, rotation.Y, rotation.Z, rotation.W },
                    scale = new[] { scale.X, scale.Y, scale.Z },
                    success = true,
                });
                if (resize && observed?.Scale is { } before)
                {
                    FitTextures([new Resized(objectId, before, scale)]);
                }

                return new ObjectTransformOutcome(true, snapshot);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("object-transform", "Object transform rejected.", new
                {
                    objectId,
                    move,
                    resize,
                    error = exception.Message,
                    success = false,
                });
                return new ObjectTransformOutcome(false, null, exception.Message);
            }
        }

        /// <summary>
        /// Applies one Edit-window field change to every selected root. The anchor's displayed values
        /// define the delta (move by the same offset, rotate by the same world-space delta, scale by
        /// the same per-axis factor); the batch is sent as one MultipleObjectUpdate per region and
        /// every root is confirmed from its ObjectUpdate.
        /// </summary>
        public async Task<ObjectTransformBatchOutcome> ApplyObjectGroupTransformAsync(
            Guid anchorId,
            IReadOnlyList<Guid> rootIds,
            Vector3 position,
            Quaternion rotation,
            Vector3 scale,
            bool move = true,
            bool resize = true)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectTransformBatchOutcome(false, null, "Not connected.");
            }

            if (move == false && resize == false)
            {
                return new ObjectTransformBatchOutcome(false, null, "You cannot move or resize the selection.");
            }

            var ids = rootIds
                .Where(id => id != Guid.Empty)
                .Distinct()
                .OrderBy(id => id == anchorId ? 0 : 1)
                .ToArray();
            if (ids.Length == 0)
            {
                ids = [anchorId];
            }

            try
            {
                var observedList = client.Objects.GetObserved();
                var observed = observedList.ToDictionary(snapshot => snapshot.Id);
                var resolver = new ObjectWorldPoseResolver(observedList);
                if (observed.TryGetValue(anchorId, out var anchor) == false
                    || anchor.Position is not { } anchorPosition
                    || anchor.Rotation is not { } anchorRotation
                    || anchor.Scale is not { } anchorScale)
                {
                    return new ObjectTransformBatchOutcome(
                        false,
                        null,
                        "The anchor object is no longer observed in this region.");
                }

                // The editor shows each object's stored transform: region-space for a root and
                // parent-relative for a linked part. The group delta is computed in world space, so
                // convert the anchor and the entered target first.
                var anchorWorldPosition = anchorPosition;
                var anchorWorldRotation = anchorRotation;
                var enteredWorldPosition = position;
                var enteredWorldRotation = rotation;
                if (anchor.ParentLocalId != 0)
                {
                    if (resolver.TryGetWorldPose(anchorId, out anchorWorldPosition, out anchorWorldRotation) == false
                        || resolver.TryToWorld(anchorId, position, rotation, out enteredWorldPosition, out enteredWorldRotation) == false)
                    {
                        return new ObjectTransformBatchOutcome(
                            false,
                            null,
                            $"The parent of selected part {anchorId:D} is not observed in this region.");
                    }
                }

                if (ObjectGroupTransform.TryCreateDelta(
                        anchorWorldPosition,
                        anchorWorldRotation,
                        anchorScale,
                        enteredWorldPosition,
                        enteredWorldRotation,
                        scale,
                        out var delta,
                        out var error) == false)
                {
                    return new ObjectTransformBatchOutcome(false, null, error);
                }

                var rootTransforms = new List<ObjectBatchTransform>(ids.Length);
                var partTargets = new List<PartTransformTarget>(ids.Length);
                foreach (var id in ids)
                {
                    if (observed.TryGetValue(id, out var snapshot) == false
                        || snapshot.Position is not { } storedPosition
                        || snapshot.Rotation is not { } storedRotation
                        || snapshot.Scale is not { } storedScale)
                    {
                        return new ObjectTransformBatchOutcome(
                            false,
                            null,
                            $"Selected object {id:D} is no longer observed in this region.");
                    }

                    var worldPosition = storedPosition;
                    var worldRotation = storedRotation;
                    if (snapshot.ParentLocalId != 0
                        && resolver.TryGetWorldPose(id, out worldPosition, out worldRotation) == false)
                    {
                        return new ObjectTransformBatchOutcome(
                            false,
                            null,
                            $"The parent of selected part {id:D} is not observed in this region.");
                    }

                    if (ObjectGroupTransform.TryApply(
                            worldPosition,
                            worldRotation,
                            storedScale,
                            delta,
                            out var targetPosition,
                            out var targetRotation,
                            out var targetScale,
                            out error) == false)
                    {
                        return new ObjectTransformBatchOutcome(
                            false,
                            null,
                            $"{ResolveObjectDisplayName(id)}: {error}");
                    }

                    if (snapshot.ParentLocalId == 0)
                    {
                        rootTransforms.Add(new ObjectBatchTransform(
                            id,
                            new ObjectTransform(
                                move ? targetPosition : null,
                                move ? targetRotation : null,
                                resize ? targetScale : null)));
                    }
                    else
                    {
                        partTargets.Add(new PartTransformTarget(
                            id,
                            WorldPosition: move ? targetPosition : null,
                            WorldRotation: move ? targetRotation : null,
                            Scale: resize ? targetScale : null));
                    }
                }

                var confirmed = await ApplyMixedTransformTargetsAsync(
                    resolver,
                    rootTransforms,
                    partTargets,
                    _sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("object-transform", "Group object transform applied.", new
                {
                    anchorId,
                    roots = ids,
                    parts = partTargets.Select(part => part.Id).ToArray(),
                    move,
                    resize,
                    position = new[] { position.X, position.Y, position.Z },
                    rotation = new[] { rotation.X, rotation.Y, rotation.Z, rotation.W },
                    scale = new[] { scale.X, scale.Y, scale.Z },
                    success = true,
                });
                FitTextures(ResizedBy(rootTransforms, partTargets, observed));
                return new ObjectTransformBatchOutcome(true, confirmed);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("object-transform", "Group object transform rejected.", new
                {
                    anchorId,
                    roots = ids,
                    error = exception.Message,
                    success = false,
                });
                return new ObjectTransformBatchOutcome(false, null, exception.Message);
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

        /// <summary>
        /// Filters a selection down to objects a transform can address. Avatars are included in
        /// the viewport's selection so they move with the build tools, but they are not prim roots and
        /// have no multiple-object transform. Child parts are excluded unless
        /// <paramref name="includeParts"/> is set (Edit Linked Parts), in which case they go through
        /// SetPartTransformAsync.
        /// </summary>
        public IReadOnlyList<Guid> ResolveTransformRootIds(IEnumerable<Guid> objectIds, bool includeParts = false)
        {
            var client = _session.Client;
            if (client is null)
            {
                return [];
            }

            return objectIds
                .Where(id => id != Guid.Empty)
                .Distinct()
                .Where(id => client.Objects.TryGetObservedById(id, out var snapshot)
                    && snapshot.Pcode != 47
                    && (includeParts || snapshot.ParentLocalId == 0))
                .ToArray();
        }

        /// <summary>True for the root prim of a worn object: its parent is an avatar, not a prim.</summary>
        public bool IsWornRoot(WorldObjectSnapshot snapshot)
        {
            if (snapshot.ParentLocalId == 0 || _session.Client is not { } client)
            {
                return false;
            }

            var parent = client.Objects.GetObserved().FirstOrDefault(
                candidate => candidate.LocalId == snapshot.ParentLocalId && candidate.RegionHandle == snapshot.RegionHandle);
            // The own avatar can be missing from the observed set just after a region change.
            return parent is null ? snapshot.AttachmentItemId != Guid.Empty : parent.Pcode == 47;
        }

        /// <summary>Opens the scoped object transform editor for one linkset root or a root selection.</summary>
        public void RequestObjectEdit(Guid objectId, string name, IReadOnlyList<Guid>? rootIds = null)
        {
            if (objectId == Guid.Empty)
            {
                return;
            }

            var normalized = rootIds is { Count: > 0 }
                ? rootIds
                    .Where(id => id != Guid.Empty)
                    .Distinct()
                    .OrderBy(id => id == objectId ? 0 : 1)
                    .ToArray()
                : [objectId];
            ObjectEditRequested?.Invoke(this, new ObjectEditRequest(objectId, name, normalized));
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
            var root = ResolveObservedRoot(entity, observed);
            // Tools.EnableTakeCopy requires copy permission on every selected root and rejects
            // attachments (llviewermenu.cpp enable_object_take_copy).
            var canCopy = entity.Flags.HasFlag(ObjectFlags.CanCopy) || root.Flags.HasFlag(ObjectFlags.CanCopy);
            // EnablePayObject checks the picked part and its root (llviewermenu.cpp:7097-7116).
            var takesMoney = entity.Flags.HasFlag(ObjectFlags.TakesMoney)
                || root.Flags.HasFlag(ObjectFlags.TakesMoney);
            // Tools > Scripts enablement mirrors QueueObjects (llviewermenu.cpp:8070-8106): every
            // selected linkset part must be scripted and modifiable before the queue runs.
            var canScript = ResolveObservedLinkset(entity, observed).Any(part =>
                part.Flags.HasFlag(ObjectFlags.Scripted) && IsModifiable(part, root));
            return new ObjectInteractionState(
                entity.Flags.HasFlag(ObjectFlags.HandlesTouch),
                entity.ClickAction,
                sittable,
                IsSeatedOnObservedObject(entity, observed),
                saleType,
                entity.Properties?.SalePrice ?? 0,
                WorldObjectOpenRules.CanOpen(root.Flags),
                canTake,
                canDelete,
                takesMoney,
                entity.Flags.HasFlag(ObjectFlags.OwnedByYou),
                client.Chat.IsMuted(entity.Id),
                canScript,
                canCopy);
        }

        private static bool IsModifiable(WorldObjectSnapshot part, WorldObjectSnapshot root)
        {
            return part.Flags.HasFlag(ObjectFlags.CanModify)
                || part.Flags.HasFlag(ObjectFlags.OwnedByYou)
                || root.Flags.HasFlag(ObjectFlags.CanModify)
                || root.Flags.HasFlag(ObjectFlags.OwnedByYou);
        }

        /// <summary>
        /// The observed linkset parts that share <paramref name="entity"/>'s resolved root. Children can
        /// stream before their parent, so an unresolved chain falls back to the deepest observed part,
        /// the same partial-family rule Derender and the static-cell invalidation use.
        /// </summary>
        private static IReadOnlyList<WorldObjectSnapshot> ResolveObservedLinkset(
            WorldObjectSnapshot entity,
            IReadOnlyList<WorldObjectSnapshot> observed)
        {
            var byLocalId = new Dictionary<(ulong Region, uint LocalId), WorldObjectSnapshot>();
            foreach (var candidate in observed)
            {
                if (candidate.LocalId != 0)
                {
                    byLocalId[(candidate.RegionHandle, candidate.LocalId)] = candidate;
                }
            }

            var root = ResolveObservedRoot(entity, byLocalId);
            var parts = new List<WorldObjectSnapshot>();
            foreach (var candidate in observed)
            {
                if (ResolveObservedRoot(candidate, byLocalId).Id == root.Id)
                {
                    parts.Add(candidate);
                }
            }

            return parts;
        }

        private static WorldObjectSnapshot ResolveObservedRoot(
            WorldObjectSnapshot entity,
            IReadOnlyDictionary<(ulong Region, uint LocalId), WorldObjectSnapshot> byLocalId)
        {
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
            // The group name cache covers notices that arrive before the roster lists the group; failing that the
            // well row is renamed once the lookup returns, as LLGroupNotificationListItem does.
            var groupName = _groupMap.TryGetValue(notice.GroupId, out var group)
                ? group.Name
                : _session.Client?.Names.FindCachedGroupName(notice.GroupId)?.Name;
            var groupNameKnown = groupName is not null;
            groupName ??= "Group";
            var summary = notice.HasAttachment ? $"{notice.Subject} (with attachment)" : notice.Subject;
            AddSystemMessage($"Group notice from {groupName}, {notice.SenderName}: {summary}", ChatMessageKind.Notice);
            var noticeEntry = new NotificationHistoryEntry(
                NotificationHistoryTab.GroupNotices,
                "GroupNotice",
                string.IsNullOrWhiteSpace(notice.Subject) ? "Group notice" : notice.Subject,
                notice.Text,
                $"{notice.SenderName}, {groupName}",
                DateTimeOffset.UtcNow)
            {
                Notice = notice,
                GroupId = notice.GroupId,
                GroupName = groupName,
            };
            Notifications.Add(noticeEntry);
            if (groupNameKnown == false)
            {
                _ = RenameNoticeEntryAsync(noticeEntry, notice);
            }
            if (_settings.AnnounceNotifications == true)
            {
                Announcer.Announce($"Group notice from {groupName}: {notice.Subject}. {notice.Text}", AnnouncementPriority.Polite);
            }
        }

        private async Task RenameNoticeEntryAsync(NotificationHistoryEntry entry, GroupNoticeEvent notice)
        {
            if (_session.Client is not { } client)
            {
                return;
            }

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_sessionLifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var name = await client.Names.ResolveGroupNameAsync(notice.GroupId, timeout.Token).ConfigureAwait(true);
                if (string.IsNullOrWhiteSpace(name.Name) == false)
                {
                    entry.GroupName = name.Name;
                    entry.Sender = $"{notice.SenderName}, {name.Name}";
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // The row keeps the generic "Group" label.
            }
        }

        private void HandleGroupNoticePage(GroupNoticePageEvent page)
        {
            var groupName = _groupMap.TryGetValue(page.GroupId, out var group) ? group.Name : "Group";
            GroupNoticesUpdated?.Invoke(this, new GroupNoticesPayload(page.GroupId, groupName, page.Notices));
        }

        private void HandleGroupInvitation(GroupInvitationEvent invitation)
        {
            if (AutoDeclines(invitation) == true)
            {
                return;
            }

            invitation = invitation with { SenderName = RlvFilterText(invitation.SenderName, filterLocation: false) };
            var fee = invitation.Fee > 0 ? $" Joining costs L${invitation.Fee}." : string.Empty;
            var text = $"{invitation.SenderName} invited you to join a group. {invitation.Text}{fee}";
            AddSystemMessage(text, ChatMessageKind.Notice);
            var invitedGroupName = _groupMap.TryGetValue(invitation.GroupId, out var invitedGroup)
                ? invitedGroup.Name
                : _session.Client?.Names.FindCachedGroupName(invitation.GroupId)?.Name ?? string.Empty;
            Notifications.Add(new NotificationHistoryEntry(
                NotificationHistoryTab.GroupInvitations,
                "JoinGroup",
                string.IsNullOrWhiteSpace(invitedGroupName) ? "Group invitation" : invitedGroupName,
                string.IsNullOrWhiteSpace(invitation.Text) ? "You are invited to join a group." : invitation.Text,
                invitation.SenderName,
                DateTimeOffset.UtcNow)
            {
                Invitation = invitation,
                GroupId = invitation.GroupId,
                GroupName = invitedGroupName,
            });
            Announcer.Announce(text, AnnouncementPriority.Polite);
            GroupInvitationReceived?.Invoke(this, invitation);
        }

        private void HandleFriendshipOffer(FriendshipOfferEvent offer)
        {
            if (AutoDeclines(offer) == true)
            {
                return;
            }

            offer = offer with { SenderName = RlvContactName(offer.SenderId, offer.SenderName) };
            TrackFriendshipOffer(offer);
            var text = $"{offer.SenderName} wants to be your friend: {offer.Text}";
            AddSystemMessage(text, ChatMessageKind.Notice);
            Announcer.Announce($"{offer.SenderName} sent a friendship offer.", AnnouncementPriority.Polite);
            FriendshipOfferReceived?.Invoke(this, offer);
        }

        private void HandleFriendshipAccepted(FriendshipAcceptedEvent accepted)
        {
            accepted = accepted with { SenderName = RlvContactName(accepted.SenderId, accepted.SenderName) };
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
            var changed = new List<FriendViewModel>();
            foreach (var id in agentIds)
            {
                if (_friendMap.TryGetValue(id, out var friend))
                {
                    if (friend.Online != online)
                    {
                        if (online == false)
                        {
                            NoteLastSeen([id]);
                        }

                        friend.UpdatePresence(online);
                        changed.Add(friend);
                    }
                }
            }

            if (changed.Count > 0)
            {
                SortFriends();
                NotifyRosterSummaries();
                SayFriendPresence(changed, online);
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
            if (AutoDeclines(offer) == true)
            {
                return;
            }

            offer = offer with { SenderName = RlvContactName(offer.SenderId, offer.SenderName) };
            TrackInventoryOffer(offer);
            if (IsFlood(FloodKind.Request, offer.SenderId, offer.SenderName))
            {
                // Still in Notifications, where it can be answered
                return;
            }

            if (AutoAccepts(offer) == true)
            {
                PlayMessageSound(MessageSounds.ItemOffer);
                _ = RespondToInventoryOfferAsync(offer, accept: true);
                return;
            }

            var text = $"{offer.SenderName} offered you an inventory item: {offer.Text}";
            AddSystemMessage(text, ChatMessageKind.Notice);
            Announcer.Announce(text, AnnouncementPriority.Polite);
            PlayMessageSound(MessageSounds.ItemOffer);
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
                RefreshNameTagDirectory(name.AgentId);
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

    /// <summary>The three bulk script actions in menu_viewer.xml Tools > Scripts.</summary>
    public enum ObjectScriptAction
    {
        Reset,
        Start,
        Stop,
        Delete,
        CompileMono,
        CompileLsl,
        CompileLslLuau,
        CompileLua,
    }

    /// <summary>Result of one bulk script action: parts read, script items found, applied and skipped, plus the first failure.</summary>
    public sealed record ObjectScriptActionOutcome(int Parts, int Scripts, int Applied, int Failed, string? Error = null);

    /// <summary>Result of an Edit-window transform application; the confirmed snapshot on success.</summary>
    public sealed record ObjectTransformOutcome(bool Success, WorldObjectSnapshot? Snapshot = null, string? Error = null);

    /// <summary>Result of a multi-root Edit-window transform; every root is confirmed on success.</summary>
    public sealed record ObjectTransformBatchOutcome(
        bool Success,
        IReadOnlyList<WorldObjectSnapshot>? Snapshots = null,
        string? Error = null);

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
        bool CanDelete = false,
        bool TakesMoney = false,
        bool OwnedBySelf = false,
        bool IsMuted = false,
        bool CanScript = false,
        bool CanCopy = false);

    /// <summary>
    /// Keeps the <paramref name="capacity"/> smallest-distance items seen, in a bounded max-heap,
    /// and drains them nearest first. Ties keep the order they were offered in, so the result
    /// equals a stable <c>OrderBy(distance).Take(capacity)</c> over the same sequence without
    /// sorting every candidate.
    /// </summary>
    internal sealed class NearestSelector<T>
    {
        private static readonly IComparer<(double Distance, int Sequence)> s_farthestFirst =
            Comparer<(double Distance, int Sequence)>.Create((left, right) => CompareKeys(right, left));

        private readonly PriorityQueue<T, (double Distance, int Sequence)> _heap;
        private readonly int _capacity;
        private int _sequence;

        public NearestSelector(int capacity)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(capacity);
            _capacity = capacity;
            _heap = new PriorityQueue<T, (double Distance, int Sequence)>(capacity, s_farthestFirst);
        }

        public int Count => _heap.Count;

        public void Clear()
        {
            _heap.Clear();
            _sequence = 0;
        }

        public void Offer(T item, double distance)
        {
            var key = (distance, _sequence++);
            if (_heap.Count < _capacity)
            {
                _heap.Enqueue(item, key);
                return;
            }

            if (_capacity == 0 || _heap.TryPeek(out _, out var farthest) == false)
            {
                return;
            }

            if (CompareKeys(key, farthest) < 0)
            {
                _heap.DequeueEnqueue(item, key);
            }
        }

        /// <summary>Appends the kept items to <paramref name="destination"/>, nearest first, and resets the selector.</summary>
        public void DrainAscending(List<T> destination)
        {
            ArgumentNullException.ThrowIfNull(destination);
            var start = destination.Count;
            while (_heap.TryDequeue(out var item, out _) == true)
            {
                destination.Add(item);
            }

            // The heap yields the farthest first; keys are unique, so reversing gives the exact ascending order.
            destination.Reverse(start, destination.Count - start);
            _sequence = 0;
        }

        private static int CompareKeys((double Distance, int Sequence) left, (double Distance, int Sequence) right)
        {
            // double.CompareTo matches the default comparer OrderBy uses (NaN sorts first).
            var byDistance = left.Distance.CompareTo(right.Distance);
            return byDistance != 0 ? byDistance : left.Sequence.CompareTo(right.Sequence);
        }
    }

    /// <summary>Reorders observable roster collections in place without quadratic IndexOf scans.</summary>
    internal static class RosterOrdering
    {
        /// <summary>
        /// Moves the items of <paramref name="collection"/> into the order of <paramref name="ordered"/>
        /// (a permutation of the same items). Positions before the current index are already final,
        /// so the item is searched for only from that index on, and an already ordered list costs one
        /// pass with no change notifications.
        /// </summary>
        internal static void ApplyOrder<T>(ObservableCollection<T> collection, IReadOnlyList<T> ordered)
            where T : class
        {
            var comparer = EqualityComparer<T>.Default;
            for (var index = 0; index < ordered.Count && index < collection.Count; index++)
            {
                var item = ordered[index];
                if (comparer.Equals(collection[index], item) == true)
                {
                    continue;
                }

                var current = FindFrom(collection, item, index + 1);
                if (current < 0)
                {
                    current = collection.IndexOf(item);
                }

                if (current >= 0 && current != index)
                {
                    collection.Move(current, index);
                }
            }
        }

        /// <summary>
        /// Applies a desired list without clearing the collection: removes items that are no longer
        /// wanted, inserts new ones and moves the rest, raising only the notifications a change needs.
        /// </summary>
        internal static void Sync<T>(ObservableCollection<T> target, IReadOnlyList<T> desired)
            where T : class
        {
            var comparer = EqualityComparer<T>.Default;
            if (target.Count > 0)
            {
                var desiredSet = new HashSet<T>(desired);
                for (var index = target.Count - 1; index >= 0; index--)
                {
                    if (desiredSet.Contains(target[index]) == false)
                    {
                        target.RemoveAt(index);
                    }
                }
            }

            HashSet<T>? present = null;
            for (var index = 0; index < desired.Count; index++)
            {
                var item = desired[index];
                if (index < target.Count && comparer.Equals(target[index], item) == true)
                {
                    continue;
                }

                present ??= new HashSet<T>(target);
                if (present.Add(item) == true)
                {
                    target.Insert(Math.Min(index, target.Count), item);
                    continue;
                }

                var existing = FindFrom(target, item, index + 1);
                if (existing < 0)
                {
                    existing = target.IndexOf(item);
                }

                if (existing >= 0 && existing != index)
                {
                    target.Move(existing, index);
                }
            }

            while (target.Count > desired.Count)
            {
                target.RemoveAt(target.Count - 1);
            }
        }

        private static int FindFrom<T>(ObservableCollection<T> collection, T item, int start)
            where T : class
        {
            var comparer = EqualityComparer<T>.Default;
            for (var index = start; index < collection.Count; index++)
            {
                if (comparer.Equals(collection[index], item) == true)
                {
                    return index;
                }
            }

            return -1;
        }
    }
}
