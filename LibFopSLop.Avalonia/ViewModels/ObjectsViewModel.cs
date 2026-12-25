using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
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

    public sealed record ObjectSearchTextOption(ObjectSearchText Value, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>A line of the Find objects window.</summary>
    public sealed class FoundObjectRow(FoundObject found) : ObservableObject
    {
        private string _person = string.Empty;

        public FoundObject Found { get; private set; } = found;

        public string Name => Found.Label;

        public string Description => Found.Description;

        public string Distance => Found.Distance is { } distance ? $"{distance:0} m" : string.Empty;

        public string Price => Found.IsForSale ? $"L${Found.SalePrice:N0}" : string.Empty;

        public string LandImpact => Found.LandImpact?.ToString("N0") ?? string.Empty;

        public string Parts => Found.Parts?.ToString("N0") ?? string.Empty;

        public string Person => _person;

        public string? Hint => Found.HoverText.Length > 0 && Found.Description.Length > 0
            ? $"{Found.Description}\n{Found.HoverText}"
            : Found.Description.Length > 0 ? Found.Description
            : Found.HoverText.Length > 0 ? Found.HoverText
            : null;

        public string AccessibleName => string.Join(", ", new[]
        {
            Name,
            Description,
            Found.Distance is { } distance ? $"{distance:0} meters away" : string.Empty,
            Found.IsForSale ? $"for sale at {Price}" : string.Empty,
            Found.LandImpact is null ? string.Empty : $"land impact {LandImpact}",
            Person,
        }.Where(static part => part.Length > 0));

        public void Update(FoundObject found, string person)
        {
            var isSame = Found with { Distance = null, Position = null } == found with { Distance = null, Position = null }
                && Math.Round(Found.Distance ?? -1) == Math.Round(found.Distance ?? -1)
                && _person == person;
            Found = found;
            _person = person;
            if (isSame == false)
            {
                // Every text of the line comes from these two
                OnPropertyChanged(string.Empty);
            }
        }
    }

    /// <summary>
    /// Finds objects in the region by name, people, price and what they do. The region only tells the names of what is
    /// selected, so the search asks for them in blocks, the nearest objects first.
    /// </summary>
    public sealed class ObjectsViewModel : ObservableObject, IDisposable
    {
        private const int MaximumRows = 1000;
        private const int MaximumBeacons = 128;

        // A block of this size fits one message; the next one goes out when most of it was answered
        private const int RequestBlock = 250;
        private const int MostRequests = 2;
        private static readonly TimeSpan s_answerWait = TimeSpan.FromSeconds(8);
        private readonly MainViewModel _owner;
        private readonly DispatcherTimer _timer;
        private readonly Dictionary<Guid, FoundObjectRow> _rows = [];
        private readonly Dictionary<Guid, string> _residentNames = [];
        private readonly Dictionary<Guid, string> _groupNames = [];
        private static readonly TimeSpan s_nameRetry = TimeSpan.FromSeconds(20);
        private readonly HashSet<Guid> _namesAsked = [];
        private DateTimeOffset _noNamesBefore;
        private readonly Dictionary<Guid, ObjectPropertiesFamily> _familyCache = [];
        private readonly Dictionary<Guid, (int Count, DateTimeOffset At)> _requests = [];
        private readonly Dictionary<Guid, int?> _landImpact = [];
        private SecondLifeClient? _client;
        private ulong _region;
        private ObjectPeople _people = ObjectPeople.None;
        private bool _refreshAgain;
        private bool _isAsking;
        private bool _isReadingAgain;
        private bool _isReadingNames;
        private bool _isReadingCosts;
        private bool _isDisposed;
        private string _filterText = string.Empty;
        private ObjectDistanceOption _selectedDistance;
        private ObjectOwnerOption _selectedOwner;
        private ObjectSearchTextOption _selectedTextIn;
        private ObjectSearchTextOption _selectedPerson;
        private bool _clickableOnly;
        private bool _scriptedOnly;
        private bool _sittableOnly;
        private bool _forSaleOnly;
        private bool _physicalOnly;
        private bool _temporaryOnly;
        private bool _takesMoneyOnly;
        private bool _copyableOnly;
        private bool _thisParcelOnly;
        private bool _withWorn;
        private bool _withParts;
        private bool _markInWorld;
        private string _leastPrice = string.Empty;
        private string _mostPrice = string.Empty;
        private ObjectSearchSort _sort;
        private bool _isDescending;
        private string _status = "Reading nearby objects…";
        private IReadOnlyList<FoundObject> _matching = [];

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
            _selectedDistance = DistanceOptions[^1];
            TextOptions =
            [
                new(ObjectSearchText.Object, "Names and texts"),
                new(ObjectSearchText.Owner, "Owner"),
                new(ObjectSearchText.Group, "Group"),
                new(ObjectSearchText.Creator, "Creator"),
                new(ObjectSearchText.LastOwner, "Last owner"),
            ];
            _selectedTextIn = TextOptions[0];
            PersonOptions = TextOptions.Skip(1).ToArray();
            _selectedPerson = PersonOptions[0];
            OwnerOptions.Add(new ObjectOwnerOption(null, "All owners"));
            _selectedOwner = OwnerOptions[0];
            RefreshCommand = new RelayCommand(AskAgain);
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _timer.Tick += (_, _) => Refresh();
            _timer.Start();
            Refresh();
        }

        public ResetCollection<FoundObjectRow> Objects { get; } = [];
        public ObservableCollection<ObjectOwnerOption> OwnerOptions { get; } = [];
        public IReadOnlyList<ObjectDistanceOption> DistanceOptions { get; }
        public IReadOnlyList<ObjectSearchTextOption> TextOptions { get; }
        public IReadOnlyList<ObjectSearchTextOption> PersonOptions { get; }

        /// <summary>Raised around a change of the list, so that the window can keep what is selected.</summary>
        public event EventHandler? ListChanging;

        public event EventHandler? ListChanged;

        /// <summary>Everything that fits, also what is beyond the lines shown.</summary>
        public IReadOnlyList<FoundObject> Matching => _matching;

        public string FilterText { get => _filterText; set => SetAndRefresh(ref _filterText, value ?? string.Empty); }

        public ObjectSearchTextOption SelectedTextIn
        {
            get => _selectedTextIn;
            set
            {
                if (value is null)
                {
                    return;
                }

                // Who is searched for is also shown
                if (value.Value != ObjectSearchText.Object)
                {
                    SelectedPerson = value;
                }

                SetAndRefresh(ref _selectedTextIn, value);
            }
        }

        /// <summary>Whose names the last column shows.</summary>
        public ObjectSearchTextOption SelectedPerson
        {
            get => _selectedPerson;
            set
            {
                if (value is not null)
                {
                    SetAndRefresh(ref _selectedPerson, value);
                }
            }
        }

        public ObjectDistanceOption SelectedDistance
        {
            get => _selectedDistance;
            set
            {
                if (value is not null)
                {
                    SetAndRefresh(ref _selectedDistance, value);
                }
            }
        }

        public ObjectOwnerOption SelectedOwner
        {
            get => _selectedOwner;
            set
            {
                if (value is not null)
                {
                    SetAndRefresh(ref _selectedOwner, value);
                }
            }
        }

        public bool ClickableOnly { get => _clickableOnly; set => SetAndRefresh(ref _clickableOnly, value); }

        public bool ScriptedOnly { get => _scriptedOnly; set => SetAndRefresh(ref _scriptedOnly, value); }

        public bool SittableOnly { get => _sittableOnly; set => SetAndRefresh(ref _sittableOnly, value); }

        public bool ForSaleOnly { get => _forSaleOnly; set => SetAndRefresh(ref _forSaleOnly, value); }

        public bool PhysicalOnly { get => _physicalOnly; set => SetAndRefresh(ref _physicalOnly, value); }

        public bool TemporaryOnly { get => _temporaryOnly; set => SetAndRefresh(ref _temporaryOnly, value); }

        public bool TakesMoneyOnly { get => _takesMoneyOnly; set => SetAndRefresh(ref _takesMoneyOnly, value); }

        public bool CopyableOnly { get => _copyableOnly; set => SetAndRefresh(ref _copyableOnly, value); }

        /// <summary>Only what stands on the parcel the user is on; changes as they walk to another.</summary>
        public bool ThisParcelOnly { get => _thisParcelOnly; set => SetAndRefresh(ref _thisParcelOnly, value); }

        public bool WithWorn { get => _withWorn; set => SetAndRefresh(ref _withWorn, value); }

        public bool WithParts { get => _withParts; set => SetAndRefresh(ref _withParts, value); }

        public string LeastPrice { get => _leastPrice; set => SetAndRefresh(ref _leastPrice, value ?? string.Empty); }

        public string MostPrice { get => _mostPrice; set => SetAndRefresh(ref _mostPrice, value ?? string.Empty); }

        /// <summary>Beacons on the nearest objects of the list.</summary>
        public bool MarkInWorld { get => _markInWorld; set => SetAndRefresh(ref _markInWorld, value); }

        public ObjectSearchSort Sort => _sort;

        public bool IsDescending => _isDescending;

        public string Status { get => _status; private set => SetProperty(ref _status, value); }

        public string CountSummary => _matching.Count <= Objects.Count
            ? $"{Objects.Count:N0} object{(Objects.Count == 1 ? string.Empty : "s")}."
            : $"The first {Objects.Count:N0} of {_matching.Count:N0} objects.";

        public RelayCommand RefreshCommand { get; }

        public ObjectSearchFilter Filter => new()
        {
            Text = _filterText,
            TextIn = _selectedTextIn.Value,
            MostDistance = _selectedDistance.MaximumMeters,
            OwnerId = _selectedOwner.OwnerId,
            Clickable = _clickableOnly,
            Scripted = _scriptedOnly,
            Sittable = _sittableOnly,
            ForSale = _forSaleOnly,
            LeastPrice = ReadPrice(_leastPrice),
            MostPrice = ReadPrice(_mostPrice),
            Physical = _physicalOnly,
            Temporary = _temporaryOnly,
            TakesMoney = _takesMoneyOnly,
            Copyable = _copyableOnly,
            WithWorn = _withWorn,
            WithParts = _withParts,
        };

        /// <summary>A second time the same column turns the order round.</summary>
        public void SortBy(ObjectSearchSort sort)
        {
            _isDescending = _sort == sort && _isDescending == false;
            _sort = sort;
            OnPropertyChanged(nameof(Sort));
            OnPropertyChanged(nameof(IsDescending));
            Refresh();
        }

        public string PersonName(FoundObject found, ObjectSearchText who) => _people.NameOf(found, who);

        /// <summary>Diagnostics: how long the last and the longest refresh held the user interface.</summary>
        internal (double Last, double Longest) RefreshMilliseconds { get; private set; }

        /// <summary>Ends when the list shows what is asked for now.</summary>
        internal Task Refreshed { get; private set; } = Task.CompletedTask;

        public void Refresh()
        {
            _refreshAgain = true;
            if (Refreshed.IsCompleted)
            {
                Refreshed = RefreshAsync();
            }
        }

        private async Task RefreshAsync()
        {
            while (_refreshAgain && _isDisposed == false)
            {
                _refreshAgain = false;
                if (_owner.State != SessionState.Connected || _owner.Client is not { } client)
                {
                    _matching = [];
                    SyncRows([]);
                    Status = "Sign in to look for objects.";
                    return;
                }

                try
                {
                    var started = Stopwatch.GetTimestamp();
                    var self = client.Avatar.Location;
                    var region = client.Regions.Current?.Handle ?? self?.RegionHandle ?? 0;
                    if (_client != client || _region != region)
                    {
                        _client = client;
                        _region = region;
                        _requests.Clear();
                        _familyCache.Clear();
                        _landImpact.Clear();
                    }

                    // Copies, because the search runs beside the user interface: a full region has 20,000 objects
                    _people = new ObjectPeople(
                        _residentNames.ToDictionary(static name => name.Key, name => name.Key == _owner.SelfId ? "You" : _owner.RlvNameFor(name.Key, name.Value)),
                        new Dictionary<Guid, string>(_groupNames));
                    var people = _people;
                    var families = new Dictionary<Guid, ObjectPropertiesFamily>(_familyCache);
                    var landImpact = new Dictionary<Guid, int?>(_landImpact);
                    var filter = Filter;
                    if (_thisParcelOnly)
                    {
                        var parcel = client.Parcels.Current;
                        filter = filter with { Land = place => parcel?.ContainsPosition(place) == true };
                    }

                    var (sort, isDescending, person) = (_sort, _isDescending, _selectedPerson.Value);
                    var held = Stopwatch.GetElapsedTime(started);
                    var (found, matching, owners) = await Task.Run(() =>
                    {
                        var all = Collect(client.Objects.GetObserved(), region, self?.Position, families, landImpact);
                        return (
                            all,
                            ObjectSearch.Order(
                                all.Where(item => filter.Matches(item, who => people.NameOf(item, who))),
                                sort,
                                isDescending,
                                item => people.NameOf(item, person)).ToArray(),
                            ListOwners(all, people));
                    }).ConfigureAwait(true);
                    if (_isDisposed)
                    {
                        return;
                    }

                    started = Stopwatch.GetTimestamp();
                    _matching = matching;
                    UpdateOwnerOptions(owners);
                    SyncRows(_matching.Take(MaximumRows).ToArray());
                    UpdateBeacons();
                    AskForProperties(client, found);
                    ReadPeople(client, found);
                    ReadLandImpact(client);
                    var milliseconds = (held + Stopwatch.GetElapsedTime(started)).TotalMilliseconds;
                    RefreshMilliseconds = (milliseconds, Math.Max(milliseconds, RefreshMilliseconds.Longest));
                }
                catch (InvalidOperationException exception)
                {
                    // Between two regions
                    DiagnosticsHub.Record("object-search", "Refresh failed.", new { error = exception.Message });
                    Status = "The object list is not available until the region is ready.";
                }
            }
        }

        private static List<FoundObject> Collect(
            IReadOnlyList<WorldObjectSnapshot> observed,
            ulong region,
            Vector3? self,
            Dictionary<Guid, ObjectPropertiesFamily> families,
            Dictionary<Guid, int?> landImpact)
        {
            var parents = new Dictionary<uint, WorldObjectSnapshot>();
            var partCounts = new Dictionary<uint, int>();
            foreach (var snapshot in observed)
            {
                if (snapshot.RegionHandle == region)
                {
                    parents[snapshot.LocalId] = snapshot;
                    if (snapshot.ParentLocalId != 0 && snapshot.Pcode != 47)
                    {
                        partCounts[snapshot.ParentLocalId] = partCounts.GetValueOrDefault(snapshot.ParentLocalId) + 1;
                    }
                }
            }

            var found = new List<FoundObject>();
            foreach (var snapshot in observed)
            {
                if (snapshot.Pcode is 47 or 95 or 111 or 255 || snapshot.RegionHandle != region)
                {
                    continue;
                }

                var root = snapshot;
                while (root.ParentLocalId != 0 && parents.TryGetValue(root.ParentLocalId, out var parent) && parent.Pcode != 47 && parent != root)
                {
                    root = parent;
                }

                // Parts and worn things have their place relative to the parent; the root's or the wearer's says enough
                var isWorn = root.ParentLocalId != 0;
                var place = isWorn ? parents.GetValueOrDefault(root.ParentLocalId)?.Position : root.Position;
                var item = FoundObject.From(
                    snapshot,
                    families.GetValueOrDefault(snapshot.Id),
                    self is { } from && place is { } to ? Vector3.Distance(from, to) : null) with
                {
                    Position = place,
                    IsWorn = isWorn,
                    IsPart = root != snapshot,
                    Parts = root == snapshot ? snapshot.LinksetPrimCount ?? partCounts.GetValueOrDefault(snapshot.LocalId) + 1 : null,
                    LandImpact = landImpact.GetValueOrDefault(snapshot.Id),
                };
                found.Add(item);
            }

            return found;
        }

        /// <summary>Forgets what the region told, for what was renamed, sold or built up since.</summary>
        private void AskAgain()
        {
            _requests.Clear();
            _familyCache.Clear();
            _landImpact.Clear();
            _noNamesBefore = default;
            ForgetUnansweredNames();
            _isReadingAgain = true;
            Refresh();
        }

        private void AskForProperties(SecondLifeClient client, List<FoundObject> all)
        {
            var found = all.Where(item => (item.IsWorn == false || _withWorn) && (item.IsPart == false || _withParts)).ToArray();
            var now = DateTimeOffset.UtcNow;
            var asked = 0;
            var waiting = 0;
            var open = new List<FoundObject>();
            foreach (var item in found)
            {
                var request = _requests.GetValueOrDefault(item.Id);
                asked += item.IsKnown || request.Count >= MostRequests ? 1 : 0;
                if (request.Count > 0 && item.IsKnown == false && now - request.At < s_answerWait)
                {
                    waiting++;
                }
                else if (item.IsKnown ? _isReadingAgain && request.Count == 0 : request.Count < MostRequests)
                {
                    open.Add(item);
                }
            }

            Status = found.Length == 0 ? "Nothing here yet."
                : asked < found.Length ? $"Reading names: {asked:N0} of {found.Length:N0} objects."
                : $"There are {found.Length:N0} here.";
            _isReadingAgain &= open.Count > 0;
            if (_isAsking || waiting > RequestBlock / 10 || open.Count == 0)
            {
                return;
            }

            // Selecting a moving object that the user may move would stop it; the shorter answer needs no selection
            var block = open.OrderBy(static item => item.IsKnown).ThenBy(static item => item.Distance ?? double.MaxValue).Take(RequestBlock).ToArray();
            foreach (var item in block)
            {
                _requests[item.Id] = (_requests.GetValueOrDefault(item.Id).Count + 1, now);
            }

            var moving = block.Where(static item => item.Flags.HasFlag(ObjectFlags.Physics)).Select(static item => item.Id).ToArray();
            _isAsking = true;
            _ = AskAsync(client, block.Select(static item => item.Id).Except(moving).ToArray(), moving);
        }

        private async Task AskAsync(SecondLifeClient client, Guid[] ids, Guid[] moving)
        {
            try
            {
                var count = await client.Objects.RequestPropertiesAsync(ids, _owner.SessionToken).ConfigureAwait(true);
                DiagnosticsHub.Record("object-search", "Asked for properties.", new { count, moving = moving.Length });
                foreach (var id in moving.Take(20))
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
                    deadline.CancelAfter(TimeSpan.FromSeconds(3));
                    try
                    {
                        _familyCache[id] = await client.Objects.GetPropertiesFamilyAsync(id, deadline.Token).ConfigureAwait(true);
                    }
                    catch (Exception exception) when (exception is ObjectException || (exception is OperationCanceledException && _owner.SessionToken.IsCancellationRequested == false))
                    {
                        // It moved on or is gone
                    }
                }
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("object-search", "Asking for properties failed.", new { error = exception.Message });
            }
            finally
            {
                _isAsking = false;
            }
        }

        private void ReadPeople(SecondLifeClient client, List<FoundObject> found)
        {
            if (_isReadingNames || DateTimeOffset.UtcNow < _noNamesBefore)
            {
                return;
            }

            var residents = new HashSet<Guid>();
            var groups = new HashSet<Guid>();
            foreach (var item in found)
            {
                Add(residents, item.IsGroupOwned ? Guid.Empty : item.OwnerId);
                Add(groups, item.GroupId);
                if (Shows(ObjectSearchText.Creator))
                {
                    Add(residents, item.CreatorId);
                }

                if (Shows(ObjectSearchText.LastOwner))
                {
                    Add(residents, item.LastOwnerId);
                }
            }

            if (residents.Count + groups.Count > 0)
            {
                _isReadingNames = true;
                _ = ReadPeopleAsync(client, residents.Take(100).ToArray(), groups.Take(100).ToArray());
            }

            bool Shows(ObjectSearchText who) => _selectedPerson.Value == who || _selectedTextIn.Value == who;

            void Add(HashSet<Guid> ids, Guid id)
            {
                if (id != Guid.Empty && _namesAsked.Contains(id) == false)
                {
                    ids.Add(id);
                }
            }
        }

        /// <summary>So that they are asked for again.</summary>
        private void ForgetUnansweredNames()
        {
            _namesAsked.RemoveWhere(id => _residentNames.ContainsKey(id) == false && _groupNames.ContainsKey(id) == false);
        }

        private async Task ReadPeopleAsync(SecondLifeClient client, Guid[] residents, Guid[] groups)
        {
            _namesAsked.UnionWith(residents);
            _namesAsked.UnionWith(groups);
            try
            {
                if (residents.Length > 0)
                {
                    IReadOnlyDictionary<Guid, AvatarDisplayName> displayNames = new Dictionary<Guid, AvatarDisplayName>();
                    try
                    {
                        displayNames = await _owner.GetDisplayNamesAsync(residents, _owner.SessionToken).ConfigureAwait(true);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        // The old names are enough
                    }

                    foreach (var name in await client.Names.ResolveAgentNamesAsync(residents, _owner.SessionToken).ConfigureAwait(true))
                    {
                        var display = displayNames.GetValueOrDefault(name.AgentId);
                        _residentNames[name.AgentId] = _owner.FormatResidentName(name.AgentId, name.FullName, display?.Username, display?.DisplayName);
                    }
                }

                if (groups.Length > 0)
                {
                    foreach (var group in await client.Names.ResolveGroupNamesAsync(groups, _owner.SessionToken).ConfigureAwait(true))
                    {
                        _groupNames[group.GroupId] = group.Name;
                    }
                }
            }
            catch (Exception exception)
            {
                _noNamesBefore = DateTimeOffset.UtcNow + s_nameRetry;
                ForgetUnansweredNames();
                DiagnosticsHub.Record("object-search", "Reading names failed.", new { error = exception.Message });
            }
            finally
            {
                _isReadingNames = false;
            }
        }

        private void ReadLandImpact(SecondLifeClient client)
        {
            if (_isReadingCosts)
            {
                return;
            }

            // Sorted by land impact, the ones not known yet are at the end, so all have to be read
            var ids = _matching.Take(_sort == ObjectSearchSort.LandImpact ? int.MaxValue : MaximumRows)
                .Where(item => item.IsWorn == false && item.IsPart == false && _landImpact.ContainsKey(item.Id) == false)
                .Take(200)
                .Select(static item => item.Id)
                .ToArray();
            if (ids.Length > 0)
            {
                _isReadingCosts = true;
                _ = ReadLandImpactAsync(client, ids);
            }
        }

        private async Task ReadLandImpactAsync(SecondLifeClient client, Guid[] ids)
        {
            try
            {
                foreach (var fetch in await client.Objects.GetServerCostResultsAsync(ids, _owner.SessionToken).ConfigureAwait(true))
                {
                    _landImpact[fetch.ObjectId] = fetch.Cost is { } cost ? (int)Math.Round(cost.LinkedSetResourceCost, MidpointRounding.AwayFromZero) : null;
                }
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("object-search", "Reading land impact failed.", new { error = exception.Message });
            }
            finally
            {
                // Without an answer they are not asked for again and again
                foreach (var id in ids)
                {
                    _landImpact.TryAdd(id, null);
                }

                _isReadingCosts = false;
            }
        }

        private void UpdateBeacons()
        {
            _owner.MarkFoundObjects(_markInWorld == false ? [] : _matching
                .Where(static item => item.Position is not null)
                .OrderBy(static item => item.Distance ?? double.MaxValue)
                .Take(MaximumBeacons)
                .Select((item, index) => new WorldDebugBeacon
                {
                    Position = item.Position!.Value,
                    ObjectId = item.Id,

                    // More labels than this only cover each other
                    Label = index < 20 ? item.Label : string.Empty,
                    WidthPixels = 2f,
                })
                .ToArray());
        }

        private static ObjectOwnerOption[] ListOwners(List<FoundObject> found, ObjectPeople people) => found
            .Where(static item => item.IsGroupOwned == false && item.OwnerId != Guid.Empty)
            .DistinctBy(static item => item.OwnerId)
            .Select(item => new ObjectOwnerOption(item.OwnerId, people.NameOf(item, ObjectSearchText.Owner) is { Length: > 0 } name ? name : item.OwnerId.ToString("D")[..8]))
            .OrderBy(static option => option.Label, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

        private void UpdateOwnerOptions(ObjectOwnerOption[] owners)
        {
            var selected = _selectedOwner.OwnerId;
            var wanted = owners.Prepend(new ObjectOwnerOption(null, "All owners")).ToList();
            if (selected is not null && wanted.Any(option => option.OwnerId == selected) == false)
            {
                // Someone whose last object went away stays chosen
                wanted.Add(_selectedOwner);
            }

            if (OwnerOptions.SequenceEqual(wanted))
            {
                return;
            }

            OwnerOptions.Clear();
            foreach (var option in wanted)
            {
                OwnerOptions.Add(option);
            }

            _selectedOwner = wanted.First(option => option.OwnerId == selected);
            OnPropertyChanged(nameof(SelectedOwner));
        }

        private void SyncRows(IReadOnlyList<FoundObject> found)
        {
            var wanted = new List<FoundObjectRow>(found.Count);
            foreach (var item in found)
            {
                if (_rows.TryGetValue(item.Id, out var row) == false)
                {
                    _rows[item.Id] = row = new FoundObjectRow(item);
                }

                row.Update(item, PersonName(item, _selectedPerson.Value));
                wanted.Add(row);
            }

            if (Objects.SequenceEqual(wanted) == false)
            {
                ListChanging?.Invoke(this, EventArgs.Empty);
                var kept = wanted.ToHashSet();
                foreach (var gone in Objects.Where(row => kept.Contains(row) == false).ToArray())
                {
                    _rows.Remove(gone.Found.Id);
                }

                // A few changes one by one keep the keyboard's place in the list; many at once are too slow that way
                var changes = Math.Abs(wanted.Count - Objects.Count) + wanted.Zip(Objects).Count(static pair => ReferenceEquals(pair.First, pair.Second) == false);
                if (changes > 100)
                {
                    Objects.ReplaceAll(wanted);
                    ListChanged?.Invoke(this, EventArgs.Empty);
                    OnPropertyChanged(nameof(CountSummary));
                    return;
                }

                for (var index = Objects.Count - 1; index >= 0; index--)
                {
                    if (kept.Contains(Objects[index]) == false)
                    {
                        Objects.RemoveAt(index);
                    }
                }

                for (var index = 0; index < wanted.Count; index++)
                {
                    if (index < Objects.Count && ReferenceEquals(Objects[index], wanted[index]))
                    {
                        continue;
                    }

                    var existing = Objects.IndexOf(wanted[index]);
                    if (existing >= 0)
                    {
                        Objects.Move(existing, index);
                    }
                    else
                    {
                        Objects.Insert(index, wanted[index]);
                    }
                }

                ListChanged?.Invoke(this, EventArgs.Empty);
            }

            OnPropertyChanged(nameof(CountSummary));
        }

        private static int? ReadPrice(string text) => int.TryParse(text.Trim(), out var price) && price >= 0 ? price : null;

        private void SetAndRefresh<T>(ref T field, T value, [CallerMemberName] string propertyName = "")
        {
            if (SetProperty(ref field, value, propertyName))
            {
                Refresh();
            }
        }

        public void Dispose()
        {
            _isDisposed = true;
            _timer.Stop();
            _owner.MarkFoundObjects([]);
        }
    }
}
