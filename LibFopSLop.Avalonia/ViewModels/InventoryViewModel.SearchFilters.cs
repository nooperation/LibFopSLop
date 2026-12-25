using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What else the Search tab can look at: who made an item, its id and its permissions; and searches kept by name.</summary>
    public sealed partial class InventoryViewModel
    {
        private const int MakersAtOnce = 90;

        private readonly HashSet<Guid> _askedMakers = [];
        private bool _asksForMakers;
        private int _searchFieldIndex;
        private int _searchRightsIndex;
        private int _searchOriginIndex;

        /// <summary>In the order of <see cref="InventorySearchField"/>.</summary>
        public IReadOnlyList<string> SearchFields { get; } = ["Name, description, my note", "Maker's name", "Id"];

        /// <summary>In the order of <see cref="InventorySearchRights"/>.</summary>
        public IReadOnlyList<string> SearchRights { get; } =
        [
            "Any permissions",
            "I can copy it",
            "I cannot copy it",
            "I can change it",
            "I can give it away",
            "Full permissions",
        ];

        /// <summary>In the order of <see cref="InventorySearchOrigin"/>.</summary>
        public IReadOnlyList<string> SearchOrigins { get; } = ["Made by anyone", "Made by me", "Made by others"];

        public int SearchOriginIndex
        {
            get => _searchOriginIndex;
            set => SetSearchChoice(ref _searchOriginIndex, value, SearchOrigins.Count, nameof(SearchOriginIndex));
        }

        public int SearchFieldIndex
        {
            get => _searchFieldIndex;
            set => SetSearchChoice(ref _searchFieldIndex, value, SearchFields.Count, nameof(SearchFieldIndex));
        }

        public int SearchRightsIndex
        {
            get => _searchRightsIndex;
            set => SetSearchChoice(ref _searchRightsIndex, value, SearchRights.Count, nameof(SearchRightsIndex));
        }

        public IReadOnlyList<SavedInventorySearch> SavedSearches => _owner.Settings.InventorySearches;

        /// <summary>Keeps what is set now; one with the same name is replaced.</summary>
        public void SaveSearch(string name)
        {
            var trimmed = name.Trim();
            if (trimmed.Length == 0)
            {
                return;
            }

            var saved = new SavedInventorySearch(
                trimmed,
                SearchText,
                SearchFieldIndex,
                SearchKindIndex,
                SearchRightsIndex,
                SearchAgeIndex,
                SearchOrderIndex,
                SearchesTrash,
                SearchesFavorites,
                SearchOriginIndex);
            var others = SavedSearches.Where(search => IsNamed(search, trimmed) == false);
            _owner.Settings.InventorySearches = [.. others.Append(saved).OrderBy(static search => search.Name, StringComparer.CurrentCultureIgnoreCase)];
            _owner.Settings.Save();
        }

        public void DeleteSearch(string name)
        {
            _owner.Settings.InventorySearches = [.. SavedSearches.Where(search => IsNamed(search, name) == false)];
            _owner.Settings.Save();
        }

        public void UseSearch(SavedInventorySearch saved)
        {
            // The fields first, then one search instead of ten
            _searchText = saved.Text;
            _searchFieldIndex = Within(saved.Field, SearchFields.Count);
            _searchKindIndex = Within(saved.Kind, SearchKinds.Count);
            _searchRightsIndex = Within(saved.Rights, SearchRights.Count);
            _searchAgeIndex = Within(saved.Age, SearchAges.Count);
            _searchOrderIndex = Within(saved.Order, SearchOrders.Count);
            _searchOriginIndex = Within(saved.Origin, SearchOrigins.Count);
            _searchesTrash = saved.Trash;
            _searchesFavorites = saved.Favorites;
            foreach (var name in new[]
            {
                nameof(SearchText), nameof(SearchFieldIndex), nameof(SearchKindIndex), nameof(SearchRightsIndex), nameof(SearchAgeIndex),
                nameof(SearchOrderIndex), nameof(SearchOriginIndex), nameof(SearchesTrash), nameof(SearchesFavorites),
            })
            {
                OnPropertyChanged(name);
            }

            RunSearch();
        }

        private static int Within(int index, int count) => index >= 0 && index < count ? index : 0;

        private static bool IsNamed(SavedInventorySearch search, string name) => string.Equals(search.Name, name, StringComparison.CurrentCultureIgnoreCase);

        private InventorySearch CurrentSearch() => new(SearchText, SearchKindIndex == 0 ? 0 : SearchKindIndex + 1, SearchStart(), SearchesFavorites)
        {
            Field = (InventorySearchField)SearchFieldIndex,
            Rights = (InventorySearchRights)SearchRightsIndex,
            Origin = (InventorySearchOrigin)SearchOriginIndex,
            Self = _owner.Client?.Avatar.Id ?? Guid.Empty,
            FindMaker = MakerName,
            FindNote = _owner.ItemNote,
        };

        private void OnItemNotesChanged(object? sender, EventArgs e) => RefreshSearch();

        private string? MakerName(Guid maker)
        {
            return _owner.Client is { } client && _owner.State == SessionState.Connected ? client.Names.FindCachedAgentName(maker)?.FullName : null;
        }

        /// <summary>The grid gives names in small batches, so the rows of a search by maker fill up while they come in.</summary>
        private async Task AskForMakersAsync()
        {
            if (_asksForMakers || _owner.Client is not { } client || _owner.State != SessionState.Connected)
            {
                return;
            }

            var unknown = _owner.InventoryCache.FindItems(InventorySource.Personal, static _ => true)
                .Concat(_owner.InventoryCache.FindItems(InventorySource.Library, static _ => true))
                .Select(static item => item.CreatorId ?? Guid.Empty)
                .Where(maker => maker != Guid.Empty && _askedMakers.Contains(maker) == false && client.Names.FindCachedAgentName(maker) is null)
                .Distinct()
                .ToArray();
            if (unknown.Length == 0)
            {
                return;
            }

            _asksForMakers = true;
            var asked = 0;
            try
            {
                foreach (var batch in unknown.Chunk(MakersAtOnce))
                {
                    try
                    {
                        await client.Names.ResolveAgentNamesAsync(batch, _owner.SessionToken).ConfigureAwait(true);
                    }
                    catch (RegionException)
                    {
                        // Some have no name any more; those that came are kept
                    }

                    _askedMakers.UnionWith(batch);
                    asked += batch.Length;
                    if ((InventorySearchField)SearchFieldIndex != InventorySearchField.Maker || IsDeepSearching)
                    {
                        return;
                    }

                    RunSearch();
                    if (asked < unknown.Length)
                    {
                        SearchStatus = $"{SearchStatus} Asking for the names of makers, {asked:N0} of {unknown.Length:N0}…";
                    }
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException)
            {
                // Signed out meanwhile
            }
            finally
            {
                _asksForMakers = false;
                DiagnosticsHub.Record("inventory-search", "Names of makers asked for.", new { unknown = unknown.Length, asked });
            }
        }
    }
}
