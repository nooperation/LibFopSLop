using System.Collections.ObjectModel;
using System.Numerics;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed record ObjectDistanceOption(string Label, double? MaximumMeters)
    {
        public override string ToString() => Label;
    }

    public sealed record ObjectOwnerOption(Guid? OwnerId, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>Filters and actions for every object the simulator currently streams.</summary>
    public sealed class ObjectsViewModel : ObservableObject, IDisposable
    {
        private const int MaximumRows = 500;
        private readonly MainViewModel _owner;
        private readonly DispatcherTimer _timer;
        private readonly Dictionary<Guid, RadarObjectViewModel> _map = [];
        private readonly Dictionary<Guid, string> _ownerNames = [];
        private readonly Dictionary<Guid, ObjectPropertiesFamily> _familyCache = [];
        private readonly HashSet<Guid> _familyAttempted = [];
        private DateTimeOffset _lastOwnerResolution = DateTimeOffset.MinValue;
        private bool _resolvingOwners;
        private bool _resolvingFamilies;
        private string _filterText = string.Empty;
        private ObjectDistanceOption _selectedDistance;
        private ObjectOwnerOption _selectedOwner;
        private bool _clickableOnly;
        private bool _scriptedOnly;
        private bool _sittableOnly;
        private string _status = "Reading nearby objects…";
        private int _matchingCount;

        public ObjectsViewModel(MainViewModel owner)
        {
            _owner = owner;
            DistanceOptions =
            [
                new("16 m", 16),
                new("32 m", 32),
                new("64 m", 64),
                new("96 m", 96),
                new("128 m", 128),
                new("256 m", 256),
                new("Any distance", null),
            ];
            _selectedDistance = DistanceOptions[3];
            OwnerOptions.Add(new ObjectOwnerOption(null, "All owners"));
            _selectedOwner = OwnerOptions[0];
            RefreshCommand = new RelayCommand(Refresh);
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _timer.Tick += (_, _) => Refresh();
            _timer.Start();
            Refresh();
        }

        public ObservableCollection<RadarObjectViewModel> Objects { get; } = [];
        public ObservableCollection<ObjectOwnerOption> OwnerOptions { get; } = [];
        public IReadOnlyList<ObjectDistanceOption> DistanceOptions { get; }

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

        public ObjectOwnerOption SelectedOwner
        {
            get => _selectedOwner;
            set
            {
                if (value is not null && SetProperty(ref _selectedOwner, value))
                {
                    Refresh();
                }
            }
        }

        public bool ClickableOnly
        {
            get => _clickableOnly;
            set
            {
                if (SetProperty(ref _clickableOnly, value))
                {
                    Refresh();
                }
            }
        }

        public bool ScriptedOnly
        {
            get => _scriptedOnly;
            set
            {
                if (SetProperty(ref _scriptedOnly, value))
                {
                    Refresh();
                }
            }
        }

        public bool SittableOnly
        {
            get => _sittableOnly;
            set
            {
                if (SetProperty(ref _sittableOnly, value))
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

        public string CountSummary => _matchingCount <= Objects.Count
            ? $"Showing {Objects.Count} object{(Objects.Count == 1 ? string.Empty : "s")}."
            : $"Showing the nearest {Objects.Count} of {_matchingCount} matching objects.";

        public RelayCommand RefreshCommand { get; }

        public void Refresh()
        {
            if (_owner.State != SessionState.Connected || _owner.Client is not { } client)
            {
                Objects.Clear();
                _map.Clear();
                _matchingCount = 0;
                Status = "Sign in to browse nearby objects.";
                OnPropertyChanged(nameof(CountSummary));
                return;
            }

            try
            {
                var self = client.Avatar.Location;
                var currentRegion = client.Regions.Current?.Handle ?? self?.RegionHandle ?? 0;
                var observed = client.Objects.GetObserved();
                var ownerIds = new HashSet<Guid>();
                foreach (var snapshot in observed)
                {
                    if (snapshot.Pcode is 47 or 95 or 111 or 255
                        || snapshot.ParentLocalId != 0
                        || (currentRegion != 0 && snapshot.RegionHandle != currentRegion))
                    {
                        continue;
                    }

                    var candidateOwner = snapshot.Flags.HasFlag(ObjectFlags.GroupOwned)
                        ? Guid.Empty
                        : snapshot.OwnerId != Guid.Empty
                            ? snapshot.OwnerId
                            : snapshot.Properties?.OwnerId is { } observedOwner && observedOwner != Guid.Empty
                                ? observedOwner
                                : _familyCache.TryGetValue(snapshot.Id, out var family) ? family.OwnerId : Guid.Empty;
                    if (candidateOwner != Guid.Empty)
                    {
                        ownerIds.Add(candidateOwner);
                    }
                }

                UpdateOwnerOptions(ownerIds);
                var selectedOwnerId = SelectedOwner?.OwnerId;
                var candidates = new List<Candidate>();
                foreach (var snapshot in observed)
                {
                    if (snapshot.Pcode is 47 or 95 or 111 or 255 || snapshot.ParentLocalId != 0)
                    {
                        continue;
                    }

                    if (currentRegion != 0 && snapshot.RegionHandle != currentRegion)
                    {
                        continue;
                    }

                    var distance = DistanceBetween(self, snapshot.Position);
                    if (_selectedDistance.MaximumMeters is { } maximum && distance is { } measured && measured > maximum)
                    {
                        continue;
                    }

                    var family = _familyCache.GetValueOrDefault(snapshot.Id);
                    var ownerId = snapshot.Flags.HasFlag(ObjectFlags.GroupOwned)
                        ? Guid.Empty
                        : snapshot.OwnerId != Guid.Empty
                            ? snapshot.OwnerId
                            : snapshot.Properties?.OwnerId is { } observedOwner && observedOwner != Guid.Empty
                                ? observedOwner
                                : family?.OwnerId ?? Guid.Empty;
                    var isGroupOwned = snapshot.Flags.HasFlag(ObjectFlags.GroupOwned);
                    if (selectedOwnerId is { } selectedOwner && ownerId != selectedOwner)
                    {
                        continue;
                    }

                    var isWorn = snapshot.AttachmentState is > 0;
                    var isWornByMe = isWorn && ownerId != Guid.Empty && ownerId == _owner.SelfId;
                    var isWornByOther = isWorn && !isWornByMe;
                    var isClickable = snapshot.Flags.HasFlag(ObjectFlags.HandlesTouch)
                        || snapshot.ClickAction is ObjectClickAction.Touch or ObjectClickAction.Sit
                            or ObjectClickAction.Buy or ObjectClickAction.Pay or ObjectClickAction.Open
                            or ObjectClickAction.Play or ObjectClickAction.OpenMedia or ObjectClickAction.Zoom;
                    var isSittable = snapshot.ClickAction == ObjectClickAction.Sit
                        || !string.IsNullOrWhiteSpace(snapshot.Properties?.SitName);
                    if (ClickableOnly && !isClickable)
                    {
                        continue;
                    }

                    if (ScriptedOnly && !snapshot.Flags.HasFlag(ObjectFlags.Scripted))
                    {
                        continue;
                    }

                    if (SittableOnly && !isSittable)
                    {
                        continue;
                    }

                    var name = family?.Name is { Length: > 0 } familyName
                        ? familyName
                        : snapshot.Properties?.Name is { Length: > 0 } observedName
                            ? observedName
                            : snapshot.Text ?? string.Empty;
                    var description = family?.Description is { Length: > 0 } familyDescription
                        ? familyDescription
                        : snapshot.Properties?.Description ?? string.Empty;
                    if (FilterText.Length > 0
                        && !name.Contains(FilterText, StringComparison.CurrentCultureIgnoreCase)
                        && !description.Contains(FilterText, StringComparison.CurrentCultureIgnoreCase))
                    {
                        continue;
                    }

                    candidates.Add(new Candidate(
                        snapshot,
                        name,
                        description,
                        distance,
                        ownerId,
                        isGroupOwned,
                        isWornByMe,
                        isWornByOther,
                        isClickable,
                        isSittable,
                        snapshot.Flags.HasFlag(ObjectFlags.Scripted),
                        snapshot.Flags.HasFlag(ObjectFlags.OwnedByYou),
                        snapshot.Flags.HasFlag(ObjectFlags.TakesMoney)));
                }

                _matchingCount = candidates.Count;
                var ordered = candidates
                    .OrderBy(candidate => candidate.Distance ?? double.MaxValue)
                    .ThenBy(candidate => candidate.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Take(MaximumRows)
                    .ToArray();
                var seen = new HashSet<Guid>();
                var rows = new List<RadarObjectViewModel>(ordered.Length);
                foreach (var candidate in ordered)
                {
                    var snapshot = candidate.Snapshot;
                    seen.Add(snapshot.Id);
                    if (!_map.TryGetValue(snapshot.Id, out var row))
                    {
                        row = new RadarObjectViewModel(_owner, snapshot.Id, snapshot.LocalId, candidate.Name, candidate.Description);
                        _map.Add(snapshot.Id, row);
                    }

                    row.Update(
                        candidate.Name,
                        candidate.Description,
                        FormatPosition(snapshot.Position),
                        candidate.Distance,
                        string.Empty);
                    row.UpdateMetadata(
                        candidate.OwnerId,
                        row.OwnerName,
                        candidate.IsGroupOwned,
                        candidate.IsScripted,
                        candidate.IsClickable,
                        candidate.IsSittable,
                        candidate.IsWornByMe,
                        candidate.IsWornByOther,
                        candidate.IsOwnedByMe,
                        candidate.TakesMoney);
                    rows.Add(row);
                }

                foreach (var stale in _map.Keys.Where(id => !seen.Contains(id)).ToArray())
                {
                    _map.Remove(stale);
                }

                SyncObjects(rows);
                Status = Objects.Count == 0
                    ? "No objects match the current filters."
                    : "Object list updated.";
                OnPropertyChanged(nameof(CountSummary));
                ResolveOwnerNames();
                ResolveMissingFamilies(ordered);
            }
            catch (InvalidOperationException)
            {
                Status = "The object list is not available until the region is ready.";
            }
            catch (Exception exception)
            {
                Status = $"Could not read nearby objects: {ErrorText.Describe(exception)}";
            }
        }

        private void ResolveOwnerNames()
        {
            var now = DateTimeOffset.UtcNow;
            if (_resolvingOwners || now - _lastOwnerResolution < TimeSpan.FromSeconds(10))
            {
                return;
            }

            var ids = _map.Values
                .Where(row => row.HasOwner)
                .Select(row => row.OwnerId)
                .Concat(OwnerOptions.Skip(1).Select(option => option.OwnerId).Where(id => id is not null).Select(id => id!.Value))
                .Where(id => id != Guid.Empty && _ownerNames.ContainsKey(id) == false)
                .Distinct()
                .Take(100)
                .ToArray();
            if (ids.Length == 0)
            {
                return;
            }

            _lastOwnerResolution = now;
            _ = ResolveOwnerNamesAsync(ids);
        }

        private void UpdateOwnerOptions(IReadOnlySet<Guid> ids)
        {
            var selected = SelectedOwner?.OwnerId;
            var desired = ids
                .Select(id => (Id: id, Label: GetOwnerLabel(id)))
                .OrderBy(entry => entry.Label, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            var existingIds = OwnerOptions.Skip(1).Select(option => option.OwnerId).Where(id => id is not null).Select(id => id!.Value).ToHashSet();
            var desiredIds = desired.Select(entry => entry.Id).ToHashSet();
            if (existingIds.SetEquals(desiredIds) == false)
            {
                OwnerOptions.Clear();
                OwnerOptions.Add(new ObjectOwnerOption(null, "All owners"));
                foreach (var entry in desired)
                {
                    OwnerOptions.Add(new ObjectOwnerOption(entry.Id, entry.Label));
                }
            }
            else
            {
                for (var index = 1; index < OwnerOptions.Count; index++)
                {
                    var option = OwnerOptions[index];
                    if (option.OwnerId is { } id)
                    {
                        var label = GetOwnerLabel(id);
                        if (option.Label != label)
                        {
                            OwnerOptions[index] = new ObjectOwnerOption(id, label);
                        }
                    }
                }
            }

            var selectedOption = selected is { } selectedId
                ? OwnerOptions.FirstOrDefault(option => option.OwnerId == selectedId)
                : null;
            _selectedOwner = selectedOption ?? OwnerOptions[0];
            OnPropertyChanged(nameof(SelectedOwner));
        }

        private string GetOwnerLabel(Guid ownerId)
        {
            if (ownerId == _owner.SelfId)
            {
                return "You";
            }

            if (_ownerNames.TryGetValue(ownerId, out var resolved))
            {
                return resolved;
            }

            return ownerId.ToString("D")[..8];
        }

        private async Task ResolveOwnerNamesAsync(IReadOnlyList<Guid> ids)
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            _resolvingOwners = true;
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

                var names = await client.Names.ResolveAgentNamesAsync(ids, _owner.SessionToken).ConfigureAwait(true);
                var legacyNames = names.ToDictionary(name => name.AgentId, name => name.FullName);
                foreach (var id in ids)
                {
                    var legacy = legacyNames.GetValueOrDefault(id);
                    if (string.IsNullOrWhiteSpace(legacy))
                    {
                        continue;
                    }

                    var display = displayNames.GetValueOrDefault(id);
                    _ownerNames[id] = _owner.FormatResidentName(legacy, display?.Username, display?.DisplayName);
                }

                foreach (var row in _map.Values.Where(row => ids.Contains(row.OwnerId)))
                {
                    if (_ownerNames.TryGetValue(row.OwnerId, out var ownerName))
                    {
                        row.UpdateOwnerName(ownerName);
                    }
                }

                UpdateOwnerOptions(OwnerOptions.Skip(1).Select(option => option.OwnerId).Where(id => id is not null).Select(id => id!.Value).ToHashSet());
            }
            catch (Exception)
            {
            }
            finally
            {
                _resolvingOwners = false;
            }
        }

        /// <summary>
        /// ObjectUpdate often omits names and owner ids. ObjectPropertiesFamily fills those in for
        /// the nearest rows in bounded batches so the list and owner filter become useful without
        /// requesting every object in a busy region at once.
        /// </summary>
        private void ResolveMissingFamilies(IReadOnlyList<Candidate> candidates)
        {
            if (_resolvingFamilies)
            {
                return;
            }

            var ids = new List<Guid>(30);
            foreach (var candidate in candidates)
            {
                if (_familyCache.ContainsKey(candidate.Snapshot.Id) == false
                    && _familyAttempted.Add(candidate.Snapshot.Id))
                {
                    ids.Add(candidate.Snapshot.Id);
                    if (ids.Count == 30)
                    {
                        break;
                    }
                }
            }

            if (ids.Count == 0)
            {
                return;
            }

            _resolvingFamilies = true;
            _ = ResolveFamiliesAsync(ids);
        }

        private async Task ResolveFamiliesAsync(IReadOnlyList<Guid> ids)
        {
            var client = _owner.Client;
            if (client is null)
            {
                _resolvingFamilies = false;
                return;
            }

            var changed = false;
            try
            {
                foreach (var id in ids)
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
                    deadline.CancelAfter(TimeSpan.FromSeconds(5));
                    try
                    {
                        var family = await client.Objects
                            .GetPropertiesFamilyAsync(id, deadline.Token)
                            .ConfigureAwait(true);
                        _familyCache[id] = family;
                        if (_map.TryGetValue(id, out var row))
                        {
                            row.UpdateFamily(family.Name, family.Description, family.OwnerId);
                            changed = true;
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            finally
            {
                _resolvingFamilies = false;
            }

            if (changed)
            {
                Refresh();
            }
        }

        private void SyncObjects(List<RadarObjectViewModel> desired)
        {
            var desiredSet = new HashSet<RadarObjectViewModel>(desired);
            for (var index = Objects.Count - 1; index >= 0; index--)
            {
                if (!desiredSet.Contains(Objects[index]))
                {
                    Objects.RemoveAt(index);
                }
            }

            for (var index = 0; index < desired.Count; index++)
            {
                var existing = Objects.IndexOf(desired[index]);
                if (existing < 0)
                {
                    Objects.Insert(Math.Min(index, Objects.Count), desired[index]);
                }
                else if (existing != index)
                {
                    Objects.Move(existing, index);
                }
            }

            while (Objects.Count > desired.Count)
            {
                Objects.RemoveAt(Objects.Count - 1);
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

        public void Dispose()
        {
            _timer.Stop();
        }

        private sealed record Candidate(
            WorldObjectSnapshot Snapshot,
            string Name,
            string Description,
            double? Distance,
            Guid OwnerId,
            bool IsGroupOwned,
            bool IsWornByMe,
            bool IsWornByOther,
            bool IsClickable,
            bool IsSittable,
            bool IsScripted,
            bool IsOwnedByMe,
            bool TakesMoney);
    }
}
