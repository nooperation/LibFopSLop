using System.Collections.ObjectModel;
using System.Numerics;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed record AttachmentScopeOption(string Label, int Mode)
    {
        public override string ToString() => Label;
    }

    public sealed record AttachmentAvatarOption(Guid? AgentId, string Label)
    {
        public override string ToString() => Label;
    }

    public sealed class AttachmentRowViewModel : ObservableObject
    {
        private string _avatarName;
        private string _attachmentName;
        private string _pointText;
        private string _distanceText;
        private double? _distance;
        private bool _isClickable;
        private bool _isSittable;
        private bool _isOwnedByMe;
        private bool _takesMoney;

        public AttachmentRowViewModel(
            MainViewModel owner,
            Guid objectId,
            Guid ownerId,
            Guid attachmentItemId,
            string avatarName,
            string attachmentName,
            byte attachmentPoint,
            string pointText,
            double? distance,
            bool isClickable,
            bool isSittable,
            bool isOwnedByMe,
            bool takesMoney)
        {
            ObjectId = objectId;
            OwnerId = ownerId;
            AttachmentItemId = attachmentItemId;
            _avatarName = avatarName;
            _attachmentName = attachmentName;
            AttachmentPoint = attachmentPoint;
            _pointText = pointText;
            _distance = distance;
            _distanceText = FormatDistance(distance);
            _isClickable = isClickable;
            _isSittable = isSittable;
            _isOwnedByMe = isOwnedByMe;
            _takesMoney = takesMoney;
            ProfileCommand = new RelayCommand(() => owner.RequestResidentProfile(ownerId, _avatarName));
            PropertiesCommand = new RelayCommand(() => owner.RequestObjectProperties(objectId, DisplayName));
            TouchCommand = new AsyncRelayCommand(
                () => owner.TouchObjectAsync(objectId, DisplayName),
                () => IsClickable,
                exception => owner.Announcer.Announce(ErrorText.Describe(exception), AnnouncementPriority.Assertive));
            SitCommand = new AsyncRelayCommand(
                () => owner.SitOnObjectAsync(objectId, DisplayName),
                () => IsSittable,
                exception => owner.Announcer.Announce(ErrorText.Describe(exception), AnnouncementPriority.Assertive));
            TakeCommand = new AsyncRelayCommand(
                () => owner.TakeObjectAsync(objectId, DisplayName),
                () => IsOwnedByMe,
                exception => owner.Announcer.Announce(ErrorText.Describe(exception), AnnouncementPriority.Assertive));
            PayCommand = new RelayCommand(
                () => owner.RequestPayAsync(objectId, DisplayName, isObject: true),
                () => TakesMoney);
        }

        public Guid ObjectId { get; }
        public Guid OwnerId { get; }
        public Guid AttachmentItemId { get; }
        public byte AttachmentPoint { get; }
        public double? Distance => _distance;
        public string DisplayName => _attachmentName;
        public RelayCommand ProfileCommand { get; }
        public RelayCommand PropertiesCommand { get; }
        public AsyncRelayCommand TouchCommand { get; }
        public AsyncRelayCommand SitCommand { get; }
        public AsyncRelayCommand TakeCommand { get; }
        public RelayCommand PayCommand { get; }

        public bool IsClickable
        {
            get => _isClickable;
            private set
            {
                if (SetProperty(ref _isClickable, value))
                {
                    TouchCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public bool IsSittable
        {
            get => _isSittable;
            private set
            {
                if (SetProperty(ref _isSittable, value))
                {
                    SitCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public bool IsOwnedByMe
        {
            get => _isOwnedByMe;
            private set
            {
                if (SetProperty(ref _isOwnedByMe, value))
                {
                    TakeCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public bool TakesMoney
        {
            get => _takesMoney;
            private set
            {
                if (SetProperty(ref _takesMoney, value))
                {
                    PayCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string AvatarName
        {
            get => _avatarName;
            private set
            {
                if (SetProperty(ref _avatarName, value))
                {
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public string AttachmentName
        {
            get => _attachmentName;
            private set
            {
                if (SetProperty(ref _attachmentName, value))
                {
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public string PointText
        {
            get => _pointText;
            private set
            {
                if (SetProperty(ref _pointText, value))
                {
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public string DistanceText
        {
            get => _distanceText;
            private set => SetProperty(ref _distanceText, value);
        }

        public string AccessibleName => $"{AttachmentName} on {AvatarName}, {PointText}, {DistanceText}";

        public void Update(
            string avatarName,
            string attachmentName,
            string pointText,
            double? distance,
            bool isClickable,
            bool isSittable,
            bool isOwnedByMe,
            bool takesMoney)
        {
            AvatarName = avatarName;
            if (string.IsNullOrWhiteSpace(attachmentName) == false)
            {
                AttachmentName = attachmentName;
            }

            PointText = pointText;
            _distance = distance;
            DistanceText = FormatDistance(distance);
            IsClickable = isClickable;
            IsSittable = isSittable;
            IsOwnedByMe = isOwnedByMe;
            TakesMoney = takesMoney;
        }

        public void UpdateAttachmentName(string attachmentName)
        {
            if (string.IsNullOrWhiteSpace(attachmentName) == false)
            {
                AttachmentName = attachmentName;
            }
        }

        public void UpdateAvatarName(string avatarName)
        {
            AvatarName = avatarName;
        }

        internal static string FormatDistance(double? distance)
        {
            return distance is { } value ? $"{value:0} m" : "distance unknown";
        }
    }

    /// <summary>A dedicated browser for attachments observed on nearby avatars.</summary>
    public sealed class AttachmentsViewModel : ObservableObject, IDisposable
    {
        private const int MaximumRows = 500;
        private readonly MainViewModel _owner;
        private readonly DispatcherTimer _timer;
        private readonly Dictionary<Guid, AttachmentRowViewModel> _rows = [];
        private readonly Dictionary<Guid, string> _names = [];
        private readonly HashSet<Guid> _resolving = [];
        private readonly HashSet<Guid> _resolvingAttachmentNames = [];

        /// <summary>Names asked for, by object. The filter needs them also for attachments that have no row.</summary>
        private readonly Dictionary<Guid, string> _attachmentNames = [];
        private AttachmentScopeOption _selectedScope;
        private AttachmentAvatarOption _selectedAvatar;
        private ObjectDistanceOption _selectedDistance;
        private string _filterText = string.Empty;
        private string _status = "Reading attachments…";
        private int _matchingCount;

        public AttachmentsViewModel(MainViewModel owner)
        {
            _owner = owner;
            ScopeOptions =
            [
                new("Everyone", 0),
                new("Just me", 1),
                new("Just others", 2),
            ];
            AvatarOptions = [new AttachmentAvatarOption(null, "All avatars")];
            DistanceOptions =
            [
                new("16 m", 16),
                new("32 m", 32),
                new("64 m", 64),
                new("128 m", 128),
                new("256 m", 256),
                new("Any distance", null),
            ];
            _selectedScope = ScopeOptions[0];
            _selectedAvatar = AvatarOptions[0];
            _selectedDistance = DistanceOptions[4];
            RefreshCommand = new RelayCommand(Refresh);
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _timer.Tick += (_, _) => Refresh();
            _timer.Start();
            Refresh();
        }

        public ObservableCollection<AttachmentRowViewModel> Attachments { get; } = [];
        public ObservableCollection<AttachmentAvatarOption> AvatarOptions { get; }
        public IReadOnlyList<AttachmentScopeOption> ScopeOptions { get; }
        public IReadOnlyList<ObjectDistanceOption> DistanceOptions { get; }
        public RelayCommand RefreshCommand { get; }

        public string FilterText
        {
            get => _filterText;
            set
            {
                if (SetProperty(ref _filterText, value))
                {
                    Refresh();
                }
            }
        }

        public AttachmentScopeOption SelectedScope
        {
            get => _selectedScope;
            set
            {
                if (value is not null && SetProperty(ref _selectedScope, value))
                {
                    Refresh();
                }
            }
        }

        public AttachmentAvatarOption SelectedAvatar
        {
            get => _selectedAvatar;
            set
            {
                if (value is not null && SetProperty(ref _selectedAvatar, value))
                {
                    Refresh();
                }
            }
        }

        public ObjectDistanceOption SelectedDistance
        {
            get => _selectedDistance;
            set
            {
                if (value is not null && SetProperty(ref _selectedDistance, value))
                {
                    Refresh();
                }
            }
        }

        public string Status
        {
            get => _status;
            private set => SetProperty(ref _status, value);
        }

        public string CountSummary => _matchingCount <= Attachments.Count
            ? $"Showing {Attachments.Count} attachment{(Attachments.Count == 1 ? string.Empty : "s")}."
            : $"Showing the nearest {Attachments.Count} of {_matchingCount} matching attachments.";

        public void Refresh()
        {
            if (_owner.State != SessionState.Connected || _owner.Client is not { } client)
            {
                Attachments.Clear();
                _rows.Clear();
                _attachmentNames.Clear();
                _matchingCount = 0;
                Status = "Sign in to browse attachments.";
                OnPropertyChanged(nameof(CountSummary));
                return;
            }

            try
            {
                var self = client.Avatar.Location;
                var currentRegion = client.Regions.Current?.Handle ?? self?.RegionHandle ?? 0;
                var avatarIds = new SortedSet<Guid>();
                var candidates = new List<Candidate>();
                var observed = client.Objects.GetObserved();
                var byLocalId = new Dictionary<(ulong Region, uint LocalId), WorldObjectSnapshot>(observed.Count);
                foreach (var item in observed)
                {
                    byLocalId[(item.RegionHandle, item.LocalId)] = item;
                }

                var seenItems = new HashSet<(Guid OwnerId, Guid ItemId)>();
                foreach (var snapshot in observed)
                {
                    if (snapshot.AttachmentState is not { } state || AttachmentStateCodec.IsAttachment(state) == false)
                    {
                        continue;
                    }

                    if (currentRegion != 0 && snapshot.RegionHandle != currentRegion)
                    {
                        continue;
                    }

                    // Only attachment roots reliably carry the wearer link. The snapshot's OwnerID is
                    // often null in full object updates (llviewerobject.cpp:1351-1353), so the parent
                    // avatar local id is the authoritative fallback.
                    var root = FindAttachmentRoot(snapshot, byLocalId);
                    var ownerId = ResolveAttachmentOwner(client, root);
                    if (ownerId == Guid.Empty)
                    {
                        continue;
                    }

                    if (root.AttachmentItemId != Guid.Empty
                        && seenItems.Add((ownerId, root.AttachmentItemId)) == false)
                    {
                        continue;
                    }

                    avatarIds.Add(ownerId);
                    var name = root.Properties?.Name;
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        _attachmentNames.TryGetValue(root.Id, out name);
                    }

                    var distance = ownerId == _owner.SelfId
                        ? 0d
                        : self is not null && _owner.TryGetAvatarPosition(ownerId, out var avatarPosition)
                            ? Vector3.Distance(self.Position, avatarPosition)
                            : (double?)null;
                    var isClickable = root.Flags.HasFlag(ObjectFlags.HandlesTouch)
                        || root.ClickAction is ObjectClickAction.Touch or ObjectClickAction.Sit
                            or ObjectClickAction.Buy or ObjectClickAction.Pay or ObjectClickAction.Open
                            or ObjectClickAction.Play or ObjectClickAction.OpenMedia or ObjectClickAction.Zoom;
                    var isSittable = root.ClickAction == ObjectClickAction.Sit
                        || string.IsNullOrWhiteSpace(root.Properties?.SitName) == false;
                    candidates.Add(new Candidate(
                        root.Id,
                        root.LocalId,
                        ownerId,
                        root.AttachmentItemId,
                        name ?? string.Empty,
                        AttachmentStateCodec.DecodePoint(root.AttachmentState ?? state),
                        distance,
                        isClickable,
                        isSittable,
                        root.Flags.HasFlag(ObjectFlags.OwnedByYou) || ownerId == _owner.SelfId,
                        root.Flags.HasFlag(ObjectFlags.TakesMoney)));
                }

                UpdateAvatarOptions(avatarIds);
                var selectedOwner = SelectedAvatar?.AgentId;
                var scope = SelectedScope?.Mode ?? 0;
                var rows = new List<AttachmentRowViewModel>();
                var unnamed = new List<Candidate>();
                foreach (var candidate in candidates)
                {
                    if (scope == 1 && candidate.OwnerId != _owner.SelfId)
                    {
                        continue;
                    }

                    if (scope == 2 && candidate.OwnerId == _owner.SelfId)
                    {
                        continue;
                    }

                    if (selectedOwner is { } ownerFilter && candidate.OwnerId != ownerFilter)
                    {
                        continue;
                    }

                    if (SelectedDistance.MaximumMeters is { } maximum
                        && candidate.Distance is { } measured
                        && measured > maximum)
                    {
                        continue;
                    }

                    if (candidate.Name.Length == 0)
                    {
                        unnamed.Add(candidate);
                    }

                    var avatarName = GetAvatarName(candidate.OwnerId);
                    if (FilterText.Length > 0
                        && candidate.Name.Contains(FilterText, StringComparison.CurrentCultureIgnoreCase) == false
                        && avatarName.Contains(FilterText, StringComparison.CurrentCultureIgnoreCase) == false)
                    {
                        continue;
                    }

                    rows.Add(CreateOrUpdate(candidate, avatarName));
                }

                _matchingCount = rows.Count;
                var ordered = rows
                    .OrderBy(row => row.Distance ?? double.MaxValue)
                    .ThenBy(row => row.AvatarName, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(row => row.AttachmentName, StringComparer.CurrentCultureIgnoreCase)
                    .Take(MaximumRows)
                    .ToArray();
                Sync(ordered);
                Status = Attachments.Count == 0
                    ? "No attachments match the current filters."
                    : "Attachment list updated.";
                OnPropertyChanged(nameof(CountSummary));
                ResolveNames(avatarIds);
                var asked = unnamed
                    .OrderBy(candidate => candidate.Distance ?? double.MaxValue)
                    .Where(candidate => _resolvingAttachmentNames.Add(candidate.ObjectId))
                    .Take(50)
                    .ToArray();
                if (asked.Length > 0)
                {
                    _ = ResolveAttachmentNamesAsync(asked);
                }
            }
            catch (InvalidOperationException)
            {
                Status = "Attachments are not available until the region is ready.";
            }
            catch (Exception exception)
            {
                Status = $"Could not read attachments: {ErrorText.Describe(exception)}";
            }
        }

        private AttachmentRowViewModel CreateOrUpdate(Candidate candidate, string avatarName)
        {
            var pointText = DescribePoint(candidate.Point);
            if (_rows.TryGetValue(candidate.ObjectId, out var row))
            {
                row.Update(
                    avatarName,
                    candidate.Name,
                    pointText,
                    candidate.Distance,
                    candidate.IsClickable,
                    candidate.IsSittable,
                    candidate.IsOwnedByMe,
                    candidate.TakesMoney);
                return row;
            }

            row = new AttachmentRowViewModel(
                _owner,
                candidate.ObjectId,
                candidate.OwnerId,
                candidate.AttachmentItemId,
                avatarName,
                string.IsNullOrWhiteSpace(candidate.Name)
                    ? $"Attachment #{candidate.LocalId}"
                    : candidate.Name,
                candidate.Point,
                pointText,
                candidate.Distance,
                candidate.IsClickable,
                candidate.IsSittable,
                candidate.IsOwnedByMe,
                candidate.TakesMoney);
            _rows.Add(candidate.ObjectId, row);
            return row;
        }

        private void Sync(IReadOnlyList<AttachmentRowViewModel> desired)
        {
            var desiredSet = new HashSet<AttachmentRowViewModel>(desired);
            for (var index = Attachments.Count - 1; index >= 0; index--)
            {
                if (desiredSet.Contains(Attachments[index]) == false)
                {
                    Attachments.RemoveAt(index);
                }
            }

            for (var index = 0; index < desired.Count; index++)
            {
                var existing = Attachments.IndexOf(desired[index]);
                if (existing < 0)
                {
                    Attachments.Insert(Math.Min(index, Attachments.Count), desired[index]);
                }
                else if (existing != index)
                {
                    Attachments.Move(existing, index);
                }
            }

            var active = desired.Select(row => row.ObjectId).ToHashSet();
            foreach (var stale in _rows.Keys.Where(id => active.Contains(id) == false).ToArray())
            {
                _rows.Remove(stale);
            }
        }

        private void UpdateAvatarOptions(IReadOnlySet<Guid> avatarIds)
        {
            var selected = SelectedAvatar?.AgentId;
            var desired = avatarIds.Select(id => (Id: id, Label: GetAvatarName(id))).ToArray();
            var existingIds = AvatarOptions.Skip(1).Select(option => option.AgentId).Where(id => id is not null).ToHashSet();
            var desiredIds = desired.Select(entry => (Guid?)entry.Id).ToHashSet();
            if (existingIds.SetEquals(desiredIds) == false)
            {
                AvatarOptions.Clear();
                AvatarOptions.Add(new AttachmentAvatarOption(null, "All avatars"));
                foreach (var entry in desired)
                {
                    AvatarOptions.Add(new AttachmentAvatarOption(entry.Id, entry.Label));
                }
            }
            else
            {
                for (var index = 1; index < AvatarOptions.Count; index++)
                {
                    var option = AvatarOptions[index];
                    if (option.AgentId is { } id)
                    {
                        var label = GetAvatarName(id);
                        if (option.Label != label)
                        {
                            AvatarOptions[index] = new AttachmentAvatarOption(id, label);
                        }
                    }
                }
            }

            _selectedAvatar = selected is { } selectedId
                ? AvatarOptions.FirstOrDefault(option => option.AgentId == selectedId) ?? AvatarOptions[0]
                : AvatarOptions[0];
            OnPropertyChanged(nameof(SelectedAvatar));
        }

        private string GetAvatarName(Guid ownerId)
        {
            if (ownerId == _owner.SelfId)
            {
                return "You";
            }

            if (_names.TryGetValue(ownerId, out var known))
            {
                return known;
            }

            return ownerId.ToString("D")[..8];
        }

        private void ResolveNames(IReadOnlyCollection<Guid> ids)
        {
            var unresolved = ids
                .Where(id => _names.ContainsKey(id) == false && _resolving.Add(id))
                .ToArray();
            if (unresolved.Length == 0)
            {
                return;
            }

            _ = ResolveNamesAsync(unresolved);
        }

        private async Task ResolveNamesAsync(IReadOnlyList<Guid> ids)
        {
            try
            {
                IReadOnlyDictionary<Guid, AvatarDisplayName> displayNames = new Dictionary<Guid, AvatarDisplayName>();
                try
                {
                    displayNames = await _owner.GetDisplayNamesAsync(ids, _owner.SessionToken).ConfigureAwait(true);
                }
                catch (Exception)
                {
                }

                var names = await _owner.Client!.Names.ResolveAgentNamesAsync(ids, _owner.SessionToken).ConfigureAwait(true);
                var legacyNames = names.ToDictionary(name => name.AgentId, name => name.FullName);
                foreach (var id in ids)
                {
                    var legacy = legacyNames.GetValueOrDefault(id);
                    if (string.IsNullOrWhiteSpace(legacy))
                    {
                        continue;
                    }

                    var display = displayNames.GetValueOrDefault(id);
                    _names[id] = _owner.FormatResidentName(legacy, display?.Username, display?.DisplayName);
                }

                foreach (var row in _rows.Values)
                {
                    if (_names.TryGetValue(row.OwnerId, out var name))
                    {
                        row.UpdateAvatarName(name);
                    }
                }

                Refresh();
            }
            catch (Exception)
            {
            }
            finally
            {
                foreach (var id in ids)
                {
                    _resolving.Remove(id);
                }
            }
        }

        private async Task ResolveAttachmentNamesAsync(IReadOnlyList<Candidate> candidates)
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            try
            {
                foreach (var candidate in candidates)
                {
                    string? name = null;
                    if (candidate.OwnerId == _owner.SelfId && candidate.AttachmentItemId != Guid.Empty)
                    {
                        if (_owner.InventoryCache.TryGetItem(candidate.AttachmentItemId, out var cached))
                        {
                            name = cached.Name;
                        }
                        else
                        {
                            try
                            {
                                var details = await client.Inventory
                                    .FetchItemDetailsAsync(candidate.AttachmentItemId, InventorySource.Personal, _owner.SessionToken)
                                    .ConfigureAwait(true);
                                name = details.Item.Name;
                                _owner.InventoryCache.RememberItem(details.Item);
                            }
                            catch (Exception exception) when (exception is not OperationCanceledException)
                            {
                            }
                        }
                    }

                    if (string.IsNullOrWhiteSpace(name))
                    {
                        try
                        {
                            var properties = await client.Objects
                                .GetPropertiesAsync(candidate.ObjectId, _owner.SessionToken)
                                .ConfigureAwait(true);
                            name = string.IsNullOrWhiteSpace(properties.Name) ? "(no name)" : properties.Name; // Else it is asked for again and again
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                        }
                    }

                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    _attachmentNames[candidate.ObjectId] = name;
                    if (_rows.TryGetValue(candidate.ObjectId, out var row))
                    {
                        row.UpdateAttachmentName(name);
                    }
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                foreach (var candidate in candidates)
                {
                    _resolvingAttachmentNames.Remove(candidate.ObjectId);
                }
            }
        }

        /// <summary>Walks child prims up to the attachment root, whose parent is the avatar.</summary>
        private static WorldObjectSnapshot FindAttachmentRoot(
            WorldObjectSnapshot snapshot,
            IReadOnlyDictionary<(ulong Region, uint LocalId), WorldObjectSnapshot> byLocalId)
        {
            var current = snapshot;
            var visited = new HashSet<(ulong Region, uint LocalId)>();
            while (current.ParentLocalId != 0
                && visited.Add((current.RegionHandle, current.LocalId))
                && byLocalId.TryGetValue((current.RegionHandle, current.ParentLocalId), out var parent))
            {
                current = parent;
            }

            return current;
        }

        private Guid ResolveAttachmentOwner(SecondLifeClient client, WorldObjectSnapshot root)
        {
            if (root.OwnerId != Guid.Empty)
            {
                return root.OwnerId;
            }

            if (root.AttachmentItemId != Guid.Empty
                && client.Appearance.Self is { } selfAppearance
                && selfAppearance.Attachments.Any(attachment => attachment.ObjectId == root.Id))
            {
                return _owner.SelfId;
            }

            if (root.ParentLocalId == 0)
            {
                return Guid.Empty;
            }

            var selfLocalId = client.Avatar.LocalId;
            if (selfLocalId != 0 && root.ParentLocalId == selfLocalId)
            {
                return _owner.SelfId;
            }

            return _owner.TryResolveAvatarLocalId(root.RegionHandle, root.ParentLocalId, out var agentId, out _)
                ? agentId
                : Guid.Empty;
        }

        private static string DescribePoint(byte point)
        {
            if (Enum.IsDefined(typeof(AttachmentPoint), point))
            {
                var name = ((AttachmentPoint)point).ToString();
                return name.StartsWith("Hud", StringComparison.Ordinal)
                    ? "HUD " + SplitWords(name[3..])
                    : SplitWords(name);
            }

            return $"attachment point {point}";
        }

        private static string SplitWords(string value)
        {
            var builder = new System.Text.StringBuilder(value.Length + 4);
            foreach (var character in value)
            {
                if (char.IsUpper(character) && builder.Length > 0)
                {
                    builder.Append(' ');
                }

                builder.Append(char.ToLowerInvariant(character));
            }

            return builder.ToString();
        }

        public void Dispose()
        {
            _timer.Stop();
        }

        private sealed record Candidate(
            Guid ObjectId,
            uint LocalId,
            Guid OwnerId,
            Guid AttachmentItemId,
            string Name,
            byte Point,
            double? Distance,
            bool IsClickable,
            bool IsSittable,
            bool IsOwnedByMe,
            bool TakesMoney);
    }
}
