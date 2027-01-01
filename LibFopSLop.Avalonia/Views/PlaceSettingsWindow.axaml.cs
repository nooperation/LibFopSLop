using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The places that have settings of their own.</summary>
    public partial class PlaceSettingsWindow : Window
    {
        private readonly MainViewModel? _owner;

        public PlaceSettingsWindow()
        {
            InitializeComponent();
        }

        public PlaceSettingsWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            ShowValues(null);
            Fill(null);
            // The user may have walked on since the window opened
            Activated += (_, _) => UpdateButtons();
        }

        private PlaceSettings? Chosen => PlaceList.SelectedItem as PlaceSettings;

        private IEnumerable<(PlaceSetting Setting, CheckBox Check, Slider Slider)> Rows =>
        [
            (PlaceSetting.DrawDistance, DrawDistanceCheck, DrawDistanceSlider),
            (PlaceSetting.AllSounds, AllSoundsCheck, AllSoundsSlider),
            (PlaceSetting.Music, MusicCheck, MusicSlider),
            (PlaceSetting.Sounds, SoundsCheck, SoundsSlider),
            (PlaceSetting.Ambient, AmbientCheck, AmbientSlider),
            (PlaceSetting.Voice, VoiceCheck, VoiceSlider),
        ];

        private void Fill(PlaceSettings? chosen)
        {
            var places = _owner?.PlaceSettings ?? [];
            PlaceList.ItemsSource = places;
            PlaceList.SelectedItem = chosen;
            UpdateButtons();
        }

        /// <summary>The values of a place, and for the rest the user's usual ones.</summary>
        private void ShowValues(PlaceSettings? place)
        {
            if (_owner is not { } owner)
            {
                return;
            }

            foreach (var (setting, check, slider) in Rows)
            {
                var value = 0d;
                check.IsChecked = place?.Values.TryGetValue(setting, out value) == true;
                slider.Value = check.IsChecked == true ? value : owner.GetUsualSetting(setting);
            }

            var people = 0d;
            PeopleCheck.IsChecked = place?.Values.TryGetValue(PlaceSetting.People, out people) == true;
            PeopleBox.SelectedIndex = (int)people;
        }

        private Dictionary<PlaceSetting, double> ReadValues()
        {
            var values = Rows.Where(static row => row.Check.IsChecked == true).ToDictionary(static row => row.Setting, static row => row.Slider.Value);
            if (PeopleCheck.IsChecked == true)
            {
                values[PlaceSetting.People] = PeopleBox.SelectedIndex;
            }

            return values;
        }

        private void UpdateButtons()
        {
            var here = _owner?.GroupTagPlaceHere;
            var hasValues = ReadValues().Count > 0;
            RemoveButton.IsEnabled = Chosen is not null;
            ChangeButton.IsEnabled = Chosen is not null && hasValues;
            ParcelButton.IsEnabled = here is not null && hasValues;
            RegionButton.IsEnabled = here is not null && hasValues;
            StatusText.Text = here is { } place ? $"You are on {place.Parcel} in {place.Region}." : "Where you are is not known, or a restriction hides it.";
        }

        private void OnCheckChanged(object? sender, RoutedEventArgs e) => UpdateButtons();

        private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (Chosen is { } place)
            {
                ShowValues(place);
            }

            UpdateButtons();
        }

        private void OnAddParcelClick(object? sender, RoutedEventArgs e)
        {
            if (_owner?.GroupTagPlaceHere is { } here)
            {
                Keep(here.Region, here.Parcel);
            }
        }

        private void OnAddRegionClick(object? sender, RoutedEventArgs e)
        {
            if (_owner?.GroupTagPlaceHere is { } here)
            {
                Keep(here.Region, null);
            }
        }

        private void OnChangeClick(object? sender, RoutedEventArgs e)
        {
            if (Chosen is { } place)
            {
                Keep(place.RegionName, place.ParcelName);
            }
        }

        private void Keep(string region, string? parcel)
        {
            if (_owner?.SetPlaceSettings(region, parcel, ReadValues()) is { } place)
            {
                Fill(place);
            }
        }

        private void OnRemoveClick(object? sender, RoutedEventArgs e)
        {
            if (Chosen is { } place)
            {
                var index = PlaceList.SelectedIndex;
                _owner?.RemovePlaceSettings(place);
                Fill(null);
                PlaceList.ChooseNear(index);
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
