using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The places at which a group tag is worn by itself.</summary>
    public partial class GroupTagPlacesWindow : Window
    {
        private readonly MainViewModel? _owner;

        public GroupTagPlacesWindow()
        {
            InitializeComponent();
        }

        public GroupTagPlacesWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            Refresh();
            // The user may have walked on since the window opened
            Activated += (_, _) => UpdateButtons();
        }

        private GroupTagPlace? Chosen => PlaceList.SelectedItem as GroupTagPlace;

        public void Refresh() => Fill(Chosen);

        private void Fill(GroupTagPlace? chosen)
        {
            if (_owner is not { } owner)
            {
                return;
            }

            var picked = (GroupBox.SelectedItem as GroupChoice)?.Id;
            GroupChoice[] groups = [new(Guid.Empty, "No tag"), .. owner.Groups.OrderBy(static group => group.Name, StringComparer.CurrentCultureIgnoreCase).Select(static group => new GroupChoice(group.GroupId, group.Name))];
            var active = picked ?? owner.Groups.FirstOrDefault(static group => group.IsActive)?.GroupId ?? Guid.Empty;
            GroupBox.ItemsSource = groups;
            GroupBox.SelectedItem = groups.FirstOrDefault(group => group.Id == active) ?? groups[0];
            var places = owner.GroupTagPlaces;
            PlaceList.ItemsSource = places;
            PlaceList.SelectedItem = chosen is not null && places.Contains(chosen) ? chosen : places.FirstOrDefault();
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            RemoveButton.IsEnabled = Chosen is not null;
            var here = _owner?.GroupTagPlaceHere;
            ParcelButton.IsEnabled = here is not null;
            RegionButton.IsEnabled = here is not null;
            StatusText.Text = here is { } place ? $"You are on {place.Parcel} in {place.Region}." : "Where you are is not known, or a restriction hides it.";
        }

        private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateButtons();

        private void OnAddParcelClick(object? sender, RoutedEventArgs e) => Add(wholeRegion: false);

        private void OnAddRegionClick(object? sender, RoutedEventArgs e) => Add(wholeRegion: true);

        private void Add(bool wholeRegion)
        {
            if (GroupBox.SelectedItem is GroupChoice group && _owner?.SetGroupTagHere(group.Id, group.Name, wholeRegion) is { } place)
            {
                Fill(place);
            }
        }

        private void OnRemoveClick(object? sender, RoutedEventArgs e)
        {
            if (Chosen is { } place)
            {
                var index = PlaceList.SelectedIndex;
                _owner?.RemoveGroupTagPlace(place);
                Fill(null);
                PlaceList.ChooseNear(index);
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

        private sealed record GroupChoice(Guid Id, string Name)
        {
            public override string ToString() => Name;
        }
    }
}
