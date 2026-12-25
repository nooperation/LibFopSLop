using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Lists what sounds nearby, and silences a sound or blocks its object.</summary>
    public partial class NearbySoundsWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly ObservableCollection<NearbySoundRow> _rows = [];
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

        public NearbySoundsWindow()
        {
            InitializeComponent();
        }

        public NearbySoundsWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            SoundList.ItemsSource = _rows;
            SoundList.SelectionChanged += (_, _) => UpdateButtons();
            _timer.Tick += (_, _) => Refresh();
            Closed += (_, _) => _timer.Stop();
            Refresh();
            _timer.Start();
        }

        private NearbySoundRow? Selected => SoundList.SelectedItem as NearbySoundRow;

        private void Refresh()
        {
            if (_owner is not { } owner)
            {
                return;
            }

            // New sources go on top; the others keep their place and the selection
            var heard = owner.HeardSounds;
            var current = heard.ToHashSet();
            for (var index = _rows.Count - 1; index >= 0; index--)
            {
                if (current.Contains(_rows[index].Entry) == false)
                {
                    _rows.RemoveAt(index);
                }
            }

            var shown = _rows.Select(static row => row.Entry).ToHashSet();
            var at = 0;
            foreach (var entry in heard)
            {
                if (shown.Contains(entry))
                {
                    break;
                }

                _rows.Insert(at++, new NearbySoundRow(entry));
            }

            foreach (var row in _rows)
            {
                owner.DescribeHeardSound(row);
            }

            var silenced = owner.SilencedSoundCount;
            StatusText.Text = (_rows.Count == 0 ? "Nothing has made a sound here yet." : "What you heard here, the newest source first.")
                + (silenced == 0 ? string.Empty : $" {silenced} {(silenced == 1 ? "sound is" : "sounds are")} silenced.");
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            var row = Selected;
            PlayButton.IsEnabled = row is not null;
            SilenceButton.IsEnabled = row is not null;
            SilenceButton.Content = row?.IsSilenced == true ? "Hear this sound again" : "Silence this sound";
            BlockButton.IsEnabled = row is { Entry.IsAvatar: false } && row.Entry.OwnerId != _owner?.SelfId;
            OwnerButton.IsEnabled = row is not null && row.Entry.OwnerId != Guid.Empty && _owner?.RlvHidesName(row.Entry.OwnerId) == false;
            OwnerButton.Content = row?.Entry.IsAvatar == true ? "Profile" : "Owner's profile";
            HearAllButton.IsEnabled = _owner?.SilencedSoundCount > 0;
        }

        private void OnPlayClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is { } row)
            {
                _owner?.PlayHeardSound(row.Entry);
            }
        }

        private void OnSilenceClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is { } row)
            {
                _owner?.SilenceSound(row.Entry.SoundId, row.Name, silence: row.IsSilenced == false);
                Refresh();
            }
        }

        private async void OnBlockClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is { } row && _owner is { } owner)
            {
                await owner.MuteObjectAsync(row.Entry.SourceId, row.Name);
            }
        }

        private void OnOwnerClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is { } row && _owner is { } owner)
            {
                owner.RequestResidentProfile(row.Entry.OwnerId, owner.ChatLinkNames.FindAgentName(row.Entry.OwnerId, LibFopSLop.Client.SlUrlLabelLookup.Agent) ?? string.Empty);
            }
        }

        private void OnHearAllClick(object? sender, RoutedEventArgs e)
        {
            _owner?.HearAllSounds();
            Refresh();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
