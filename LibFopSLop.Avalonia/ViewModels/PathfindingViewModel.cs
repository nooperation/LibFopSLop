using System.Globalization;
using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    public enum PathfindingSort
    {
        Name,
        Description,
        Owner,
        Distance,
        Scripted,
        LandImpact,
        Use,
        CpuTime,
        Altitude,
    }

    /// <summary>One line of the pathfinding window: a linkset or a character.</summary>
    public sealed record PathfindingRow(
        Guid Id,
        string Name,
        string Description,
        Guid OwnerId,
        bool OwnerIsGroup,
        string Owner,
        Vector3 Position,
        double Metres,
        PathfindingLinkset? Linkset,
        PathfindingCharacter? Character)
    {
        public string Label => string.IsNullOrWhiteSpace(Name) ? "(unnamed)" : Name;
        public string Distance => $"{Metres:0} m";

        public override string ToString() => $"{Label}, owner {Owner}, {Distance}";

        public string Scripted => Linkset?.IsScripted switch
        {
            true => "Yes",
            false => "No",
            null => "?",
        };
        public string LandImpact => Linkset?.LandImpact.ToString("N0") ?? string.Empty;
        public string Use => Linkset is { } linkset ? PathfindingRules.UseText(linkset) : string.Empty;
        public string Walkability => Linkset is { } linkset
            ? $"{linkset.WalkabilityA} / {linkset.WalkabilityB} / {linkset.WalkabilityC} / {linkset.WalkabilityD}"
            : string.Empty;
        public string CpuTime => Character is { } character ? $"{character.CpuTime:0} µs" : string.Empty;
        public string Altitude => $"{Position.Z:0} m";
        public string Size => Character is { } character
            ? string.Create(CultureInfo.CurrentCulture, $"{character.Length:0.##} × {character.Radius:0.##} m{(character.Horizontal ? ", lying" : string.Empty)}")
            : string.Empty;
        public string AccessibleName => string.Join(", ", new[] { Label, Owner, $"{Metres:0} meters away", Use, Linkset is null ? CpuTime : $"walkability {Walkability}" }
            .Where(static part => part.Length > 0));
    }

    /// <summary>
    /// The region's pathfinding linksets or characters (floater_pathfinding_linksets.xml, floater_pathfinding_characters.xml):
    /// find, sort, look at and, for linksets, change what they are to characters.
    /// </summary>
    public sealed class PathfindingViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private readonly Dictionary<Guid, string> _names = [];
        private List<PathfindingRow> _all = [];
        private string _filter = string.Empty;
        private int _useFilterIndex;
        private PathfindingSort _sort = PathfindingSort.Name;
        private bool _isDescending;
        private string _status = "Reading…";
        private string _mapStatus = string.Empty;
        private bool _canRebake;
        private bool _isBusy;

        public PathfindingViewModel(MainViewModel owner, bool isCharacters)
        {
            _owner = owner;
            IsCharacters = isCharacters;
        }

        public bool IsCharacters { get; }

        public bool IsLinksets => IsCharacters == false;

        public ResetCollection<PathfindingRow> Rows { get; } = [];

        public IReadOnlyList<string> UseFilters { get; } = ["Any use", .. PathfindingRules.Uses.Select(PathfindingRules.UseName)];

        /// <summary>Raised before and after a change of the rows, for the window to keep the selection.</summary>
        public event EventHandler? RowsChanging;

        public event EventHandler? RowsChanged;

        public string Filter
        {
            get => _filter;
            set
            {
                if (SetProperty(ref _filter, value ?? string.Empty))
                {
                    ShowRows();
                }
            }
        }

        public int UseFilterIndex
        {
            get => _useFilterIndex;
            set
            {
                if (value >= 0 && value < UseFilters.Count && SetProperty(ref _useFilterIndex, value))
                {
                    ShowRows();
                }
            }
        }

        public PathfindingSort Sort => _sort;

        public bool IsDescending => _isDescending;

        public string Status
        {
            get => _status;
            private set => SetProperty(ref _status, value);
        }

        /// <summary>Whether the region's walking map (navmesh) follows what was built.</summary>
        public string MapStatus
        {
            get => _mapStatus;
            private set => SetProperty(ref _mapStatus, value);
        }

        /// <summary>The region lets this resident rebuild the walking map, and there is something to rebuild.</summary>
        public bool CanRebake
        {
            get => _canRebake;
            private set => SetProperty(ref _canRebake, value);
        }

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    OnPropertyChanged(nameof(IsReady));
                }
            }
        }

        public bool IsReady => _isBusy == false;

        public void SortBy(PathfindingSort sort)
        {
            _isDescending = _sort == sort && _isDescending == false;
            _sort = sort;
            ShowRows();
        }

        public async Task LoadAsync()
        {
            if (IsBusy)
            {
                return;
            }

            IsBusy = true;
            Status = "Reading…";
            try
            {
                await ReadAsync().ConfigureAwait(true);
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                _all = [];
                ShowRows();
                Status = Describe(exception);
                DiagnosticsHub.Record("pathfinding", "Reading failed.", new { characters = IsCharacters, error = exception.Message });
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task ReadAsync()
        {
            var token = _owner.SessionToken;
            var origin = _owner.Client?.Avatar.Location?.Position ?? Vector3.Zero;
            if (IsCharacters)
            {
                var characters = await _owner.LoadPathfindingCharactersAsync(token).ConfigureAwait(true);
                _all = [.. characters.Select(item => new PathfindingRow(item.Id, item.Name, item.Description, item.OwnerId, item.OwnerIsGroup, OwnerName(item.OwnerId, item.OwnerIsGroup),
                    item.Position, Vector3.Distance(origin, item.Position), null, item))];
            }
            else
            {
                var linksets = await _owner.LoadPathfindingLinksetsAsync(token).ConfigureAwait(true);
                _all = [.. linksets.Select(item => new PathfindingRow(item.Id, item.Name, item.Description, item.OwnerId, item.OwnerIsGroup, OwnerName(item.OwnerId, item.OwnerIsGroup),
                    item.Position, Vector3.Distance(origin, item.Position), item, null))];
            }

            ShowRows();
            await ReadOwnersAsync(token).ConfigureAwait(true);
            await ReadMapStatusAsync(token).ConfigureAwait(true);
        }

        private string OwnerName(Guid id, bool isGroup)
        {
            if (id == Guid.Empty)
            {
                return string.Empty;
            }

            if (id == _owner.SelfId)
            {
                return "You";
            }

            if (_names.TryGetValue(id, out var name) == false)
            {
                return "…";
            }

            return isGroup ? $"{name} (group)" : _owner.RlvNameFor(id, name);
        }

        private async Task ReadOwnersAsync(CancellationToken token)
        {
            var unknown = _all.Where(row => row.OwnerId != Guid.Empty && row.OwnerId != _owner.SelfId && _names.ContainsKey(row.OwnerId) == false)
                .DistinctBy(static row => row.OwnerId)
                .ToArray();
            foreach (var block in unknown.Where(static row => row.OwnerIsGroup == false).Chunk(100))
            {
                foreach (var (id, name) in await _owner.ResolveResidentNamesAsync([.. block.Select(static row => row.OwnerId)], token).ConfigureAwait(true))
                {
                    _names[id] = name;
                }
            }

            if (_owner.Client is { } client)
            {
                try
                {
                    foreach (var block in unknown.Where(static row => row.OwnerIsGroup).Chunk(100))
                    {
                        foreach (var group in await client.Names.ResolveGroupNamesAsync([.. block.Select(static row => row.OwnerId)], token).ConfigureAwait(true))
                        {
                            _names[group.GroupId] = group.Name;
                        }
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    DiagnosticsHub.Record("pathfinding", "Reading group names failed.", new { error = exception.Message });
                }
            }

            if (unknown.Length > 0)
            {
                _all = [.. _all.Select(row => row with { Owner = OwnerName(row.OwnerId, row.OwnerIsGroup) })];
                ShowRows();
            }
        }

        private async Task ReadMapStatusAsync(CancellationToken token)
        {
            if (_owner.Client is not { } client)
            {
                return;
            }

            try
            {
                var status = await client.Features.GetNavMeshStatusAsync(token).ConfigureAwait(true);
                var mayRebake = client.Features.CanModifyNavmesh ?? await client.Features.GetAgentStateAsync(token).ConfigureAwait(true);
                MapStatus = status.Status switch
                {
                    NavMeshBuildStatus.Pending => "The walking map of the region is waiting to be rebuilt; characters do not know the latest changes yet.",
                    NavMeshBuildStatus.Building => "The walking map of the region is being rebuilt.",
                    NavMeshBuildStatus.Repending => "The walking map is being rebuilt, and has to be rebuilt again after that.",
                    _ => "The walking map of the region is up to date.",
                };
                CanRebake = mayRebake && status.Status == NavMeshBuildStatus.Pending;
                DiagnosticsHub.Record("pathfinding", "Navmesh status.", new { status = status.Status.ToString(), version = status.Version, mayRebake });
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                MapStatus = string.Empty;
                CanRebake = false;
            }
        }

        public async Task RebakeAsync()
        {
            if (_owner.Client is not { } client || CanRebake == false)
            {
                return;
            }

            CanRebake = false;
            var accepted = await client.Features.RebakeNavMeshAsync(_owner.SessionToken).ConfigureAwait(true);
            MapStatus = accepted ? "The region was asked to rebuild its walking map." : "The region did not accept the request to rebuild its walking map.";
            DiagnosticsHub.Record("pathfinding", "Rebake requested.", new { accepted });
        }

        /// <summary>Changes the linksets, then reads the list again: the region may have accepted only a part.</summary>
        public async Task ApplyAsync(IReadOnlyList<PathfindingRow> rows, PathfindingLinksetUse use, int? a, int? b, int? c, int? d)
        {
            var linksets = rows.Select(static row => row.Linkset).OfType<PathfindingLinkset>().ToArray();
            if (IsBusy || linksets.Length == 0 || _owner.Client is not { } client)
            {
                return;
            }

            if (linksets.Any(linkset => client.Rlv.CanEdit(linkset.Id) == false))
            {
                Status = "RLV does not let you edit these objects now.";
                return;
            }

            if (PathfindingRules.Warning(linksets, use) is { } warning
                && (_owner.ConfirmAsync is not { } confirm || await confirm("Change the pathfinding use?", warning).ConfigureAwait(true) == false))
            {
                return;
            }

            IsBusy = true;
            Status = "Changing…";
            try
            {
                await client.Features.SetPathfindingLinksetsAsync([.. linksets.Select(linkset => new PathfindingLinksetUpdate(linkset.Id, use, a, b, c, d))], _owner.SessionToken).ConfigureAwait(true);
                await ReadAsync().ConfigureAwait(true);
                var ids = linksets.Select(static linkset => linkset.Id).ToHashSet();
                var now = _all.Where(row => ids.Contains(row.Id)).ToArray();
                var changed = now.Count(row => row.Linkset!.Use == use);
                Status = changed == ids.Count ? $"Changed. {Status}" : $"{changed} of {ids.Count} objects now have the use “{PathfindingRules.UseName(use)}”.";
                DiagnosticsHub.Record("pathfinding", "Linksets changed.", new { use = use.ToString(), asked = ids.Count, changed, now = now.Select(static row => row.AccessibleName).ToArray() });
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                Status = $"Not changed: {Describe(exception)}";
                DiagnosticsHub.Record("pathfinding", "Changing linksets failed.", new { use = use.ToString(), error = exception.Message });
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void ShowRows()
        {
            var words = _filter.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var use = _useFilterIndex == 0 ? PathfindingLinksetUse.Unknown : PathfindingRules.Uses[_useFilterIndex - 1];
            var found = _all.Where(row => (use == PathfindingLinksetUse.Unknown || row.Linkset?.Use == use)
                && words.All(word => row.Name.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                    || row.Description.Contains(word, StringComparison.CurrentCultureIgnoreCase)
                    || row.Owner.Contains(word, StringComparison.CurrentCultureIgnoreCase)));
            var rows = Order(found, _sort, _isDescending).ToArray();
            RowsChanging?.Invoke(this, EventArgs.Empty);
            Rows.ReplaceAll(rows);
            var what = IsCharacters ? "characters" : "linksets";
            Status = rows.Length == _all.Count ? $"{_all.Count:N0} {what}." : $"{rows.Length:N0} of {_all.Count:N0} {what}.";
            RowsChanged?.Invoke(this, EventArgs.Empty);
        }

        internal static IEnumerable<PathfindingRow> Order(IEnumerable<PathfindingRow> rows, PathfindingSort sort, bool descending)
        {
            var sorted = sort switch
            {
                PathfindingSort.Description => ByText(static row => row.Description),
                PathfindingSort.Owner => ByText(static row => row.Owner),
                PathfindingSort.Use => ByText(static row => row.Use),
                PathfindingSort.Scripted => ByText(static row => row.Scripted),
                PathfindingSort.Distance => ByNumber(static row => row.Metres),
                PathfindingSort.LandImpact => ByNumber(static row => row.Linkset?.LandImpact ?? 0),
                PathfindingSort.CpuTime => ByNumber(static row => row.Character?.CpuTime ?? 0),
                PathfindingSort.Altitude => ByNumber(static row => row.Position.Z),
                _ => ByText(static row => row.Name),
            };
            return sorted.ThenBy(static row => row.Metres).ThenBy(static row => row.Id);

            IOrderedEnumerable<PathfindingRow> ByText(Func<PathfindingRow, string> value) => descending
                ? rows.OrderByDescending(value, StringComparer.CurrentCultureIgnoreCase)
                : rows.OrderBy(value, StringComparer.CurrentCultureIgnoreCase);

            IOrderedEnumerable<PathfindingRow> ByNumber(Func<PathfindingRow, double> value) => descending ? rows.OrderByDescending(value) : rows.OrderBy(value);
        }

        private static bool IsExpected(Exception exception) =>
            exception is GridException or InvalidOperationException or ObjectException or HttpRequestException or OperationCanceledException;

        private static string Describe(Exception exception) => exception is GridException { Code: GridErrorCode.CapabilityNotGranted }
            ? "This region has no pathfinding."
            : ErrorText.Describe(exception);
    }
}
