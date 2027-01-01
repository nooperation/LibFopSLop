using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The user's own internet radio stations, which play on wherever the avatar goes.</summary>
    public partial class StationsWindow : Window
    {
        private readonly MainWindow? _shell;
        private readonly MainViewModel? _owner;

        public StationsWindow()
        {
            InitializeComponent();
        }

        public StationsWindow(MainWindow shell, MainViewModel owner)
            : this()
        {
            _shell = shell;
            _owner = owner;
            owner.PropertyChanged += OnOwnerChanged;
            Closed += (_, _) => owner.PropertyChanged -= OnOwnerChanged;
            Fill(null);
        }

        private MusicStation? Chosen => StationList.SelectedItem as MusicStation;

        private void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(MainViewModel.IsMusicOn) or nameof(MainViewModel.HasParcelMusic))
            {
                UpdateButtons();
            }
        }

        private void Fill(MusicStation? chosen)
        {
            var stations = _owner?.MusicStations ?? [];
            StationList.ItemsSource = stations;
            StationList.SelectedItem = chosen ?? stations.FirstOrDefault();
            StatusText.Text = stations.Count == 0
                ? "Add a station by the address of its stream. It plays on wherever you go, until you stop it."
                : "A station plays on wherever you go, until you stop it.";
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            PlayButton.IsEnabled = Chosen is not null;
            RemoveButton.IsEnabled = Chosen is not null;
            StopButton.IsEnabled = _owner?.IsMusicOn == true;
            ParcelButton.IsEnabled = _owner?.HasParcelMusic == true;
        }

        private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateButtons();

        private void OnStationDoubleTapped(object? sender, TappedEventArgs e) => Play();

        private void OnPlayClick(object? sender, RoutedEventArgs e) => Play();

        private async void Play()
        {
            if (_shell?.Music is not { } music || Chosen is not { } station)
            {
                return;
            }

            StatusText.Text = $"Connecting to {station.Name}…";
            StatusText.Text = await music.PlayStationAsync(station) switch
            {
                MusicState.Playing => $"Playing {station.Name}.",
                MusicState.Blocked => $"{station.Name} is not played: its address is blocked.",
                MusicState.Stopped => string.Empty,
                _ => $"{station.Name} could not be played.",
            };
        }

        private void OnStopClick(object? sender, RoutedEventArgs e)
        {
            _shell?.Music?.Stop();
            StatusText.Text = "Stopped.";
        }

        private void OnParcelClick(object? sender, RoutedEventArgs e)
        {
            if (_owner?.CurrentParcel is { MusicUrl.Length: > 0 } parcel)
            {
                NameBox.Text = parcel.Name;
                AddressBox.Text = parcel.MusicUrl;
            }
        }

        private void OnAddClick(object? sender, RoutedEventArgs e)
        {
            if (MusicStation.Create(NameBox.Text, AddressBox.Text) is not { } station)
            {
                StatusText.Text = "That is not a web address. It begins with http:// or https://.";
                AddressBox.Focus();
                return;
            }

            _owner?.AddMusicStation(station);
            NameBox.Text = string.Empty;
            AddressBox.Text = string.Empty;
            Fill(station);
        }

        private void OnRemoveClick(object? sender, RoutedEventArgs e)
        {
            if (Chosen is { } station)
            {
                var index = StationList.SelectedIndex;
                _owner?.RemoveMusicStation(station);
                Fill(null);
                StationList.ChooseNear(index);
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
