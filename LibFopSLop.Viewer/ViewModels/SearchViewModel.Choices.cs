using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The category, the ratings and the order of a directory search.</summary>
    public sealed partial class SearchViewModel
    {
        private readonly List<SearchResultRow> _received = [];
        private IReadOnlyList<SearchTopic> _topics = [];
        private int _topicIndex;
        private int _orderIndex;
        private bool _showGeneral = true;
        private bool _showModerate = true;
        private bool _showAdult = true;

        /// <summary>The categories of what is searched; none for people and groups.</summary>
        public IReadOnlyList<SearchTopic> Topics
        {
            get => _topics;
            private set
            {
                if (SetProperty(ref _topics, value))
                {
                    OnPropertyChanged(nameof(HasTopics));
                }
            }
        }

        public bool HasTopics => Topics.Count > 1;

        public int TopicIndex { get => _topicIndex; set => SetProperty(ref _topicIndex, value); }

        /// <summary>Places, events and ads have a rating; the grid leaves it out of what it says of people.</summary>
        public bool HasRatings => Category is SearchCategory.Places or SearchCategory.Events or SearchCategory.Classifieds;

        public bool ShowGeneral { get => _showGeneral; set => SetProperty(ref _showGeneral, value); }

        public bool ShowModerate { get => _showModerate; set => SetProperty(ref _showModerate, value); }

        public bool ShowAdult { get => _showAdult; set => SetProperty(ref _showAdult, value); }

        /// <summary>What the resident chose to see in Preferences goes before the boxes here.</summary>
        public bool MayShowModerate => AllowedRating >= MaturityPreference.Mature;

        public bool MayShowAdult => AllowedRating >= MaturityPreference.Adult;

        public IReadOnlyList<string> Orders { get; private set; } = OrdersFor(SearchCategory.People);

        public int OrderIndex
        {
            get => _orderIndex;
            set
            {
                if (SetProperty(ref _orderIndex, value))
                {
                    Reorder();
                    // Another order is chosen to see its beginning
                    SelectedResult = Results.FirstOrDefault();
                }
            }
        }

        private MaturityPreference AllowedRating => _owner.Client is { } client && _owner.IsConnected ? client.Agent.PreferredContentAccess : MaturityPreference.Pg;

        internal static IReadOnlyList<string> OrdersFor(SearchCategory category)
        {
            const string received = "As the grid lists them";
            return category switch
            {
                SearchCategory.Groups => [received, "By name", "Most members first", "Fewest members first"],
                SearchCategory.Places => [received, "By name", "Most traffic first", "Least traffic first"],
                SearchCategory.Events => [received, "By name", "Latest first", "Earliest first"],
                SearchCategory.Classifieds => [received, "By name", "Most paid first", "Least paid first"],
                _ => [received, "By name"],
            };
        }

        /// <summary>After another kind of search was chosen, and once at the start.</summary>
        private void ShowChoices()
        {
            Topics = Category switch
            {
                SearchCategory.Places => SearchChoices.PlaceTopics,
                SearchCategory.Events when _owner.IsConnected && _owner.Client is { } client =>
                    SearchChoices.Topics(client.Agent.EventCategories.Select(static topic => (topic.CategoryId, topic.Name))),
                SearchCategory.Classifieds when _owner.IsConnected && _owner.Client is { } client =>
                    SearchChoices.Topics(client.Agent.ClassifiedCategories.Select(static topic => (topic.CategoryId, topic.Name))),
                _ => [],
            };
            TopicIndex = Topics.Count > 0 ? 0 : -1;
            var isByName = OrderIndex == (int)SearchOrder.Name;
            Orders = OrdersFor(Category);
            OnPropertyChanged(nameof(Orders));
            _orderIndex = isByName ? (int)SearchOrder.Name : 0;
            OnPropertyChanged(nameof(OrderIndex));
            OnPropertyChanged(nameof(HasRatings));
            OnPropertyChanged(nameof(MayShowModerate));
            OnPropertyChanged(nameof(MayShowAdult));
        }

        private int ChosenTopic => TopicIndex >= 0 && TopicIndex < Topics.Count ? Topics[TopicIndex].Id : 0;

        private uint ChosenRatings => SearchChoices.RatingFlags(ShowGeneral, ShowModerate, ShowAdult, AllowedRating);

        /// <summary>Opens the map at a place or an event.</summary>
        public async Task ShowOnMapAsync(SearchResultRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            if (_owner.Client is not { } client)
            {
                return;
            }

            try
            {
                Status = $"Looking up {row.Title}…";
                switch (row.Payload)
                {
                    case DirectoryPlace place:
                        var parcel = await client.Parcels.RequestParcelInfoAsync(place.ParcelId, _owner.SessionToken).ConfigureAwait(true);
                        ShowOnMap(row.Title, parcel.SimName, parcel.GlobalPosition.X, parcel.GlobalPosition.Y, parcel.GlobalPosition.Z);
                        break;
                    case DirectoryEvent searchEvent:
                        var info = await client.Directory.GetEventInfoAsync(searchEvent.EventId, _owner.SessionToken).ConfigureAwait(true);
                        ShowOnMap(row.Title, info.SimName, info.GlobalX, info.GlobalY, info.GlobalZ);
                        break;
                }
            }
            catch (Exception exception)
            {
                Status = "The place could not be found.";
                ReportError(exception);
            }
        }

        private void ShowOnMap(string name, string region, double globalX, double globalY, double globalZ)
        {
            var gridX = (int)Math.Floor(globalX / 256);
            var gridY = (int)Math.Floor(globalY / 256);
            _owner.RequestMapFocus(new LandmarkTarget(
                name,
                region,
                RegionsClient.HandleFromGlobal(gridX * 256.0, gridY * 256.0),
                gridX,
                gridY,
                (float)(globalX - (gridX * 256.0)),
                (float)(globalY - (gridY * 256.0)),
                (float)globalZ)
            {
                MarkerLabel = name,
            });
            Status = $"{name} is on the map.";
        }

        /// <summary>Puts the rows that are listed into the chosen order; the chosen row stays chosen.</summary>
        private void Reorder()
        {
            var selected = SelectedResult;
            var detail = DetailText;
            var rows = SearchChoices.Sort(_received, (SearchOrder)Math.Clamp(OrderIndex, 0, (int)SearchOrder.LeastFirst), static row => row.Title, static row => row.Payload);
            for (var index = 0; index < rows.Count; index++)
            {
                var from = Results.IndexOf(rows[index]);
                if (from < 0)
                {
                    Results.Insert(index, rows[index]);
                }
                else if (from != index)
                {
                    Results.Move(from, index);
                }
            }

            if (selected is not null && Results.Contains(selected))
            {
                SelectedResult = selected;
                DetailText = detail;
            }
        }
    }
}
