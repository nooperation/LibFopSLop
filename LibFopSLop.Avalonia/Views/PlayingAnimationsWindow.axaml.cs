using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>What plays on the own avatar, who started it, and a way to stop one.</summary>
    public partial class PlayingAnimationsWindow : Window
    {
        private readonly MainViewModel? _owner;
        private bool _stopping;

        public PlayingAnimationsWindow()
        {
            InitializeComponent();
        }

        public PlayingAnimationsWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            AnimationList.SelectionChanged += (_, _) => UpdateButtons();
            var timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Fill());
            Closed += (_, _) => timer.Stop();
            Fill();
            timer.Start();
        }

        private PlayingAnimation? Selected => AnimationList.SelectedItem as PlayingAnimation;

        private void Fill()
        {
            if (_owner is null)
            {
                return;
            }

            var playing = _owner.ListPlayingAnimations();
            if (AnimationList.ItemsSource is IEnumerable<PlayingAnimation> shown && shown.SequenceEqual(playing))
            {
                return;
            }

            var selected = Selected?.AnimationId;
            AnimationList.ItemsSource = playing;
            AnimationList.SelectedItem = playing.FirstOrDefault(row => row.AnimationId == selected);
            CountText.Text = playing.Count switch
            {
                0 => "Nothing plays on your avatar.",
                1 => "1 animation plays on your avatar.",
                _ => $"{playing.Count} animations play on your avatar.",
            };
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            StopButton.IsEnabled = Selected is not null && _stopping == false;
            CopyButton.IsEnabled = Selected is not null;
        }

        private async void OnStopClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is not { } playing || _owner is not { } owner)
            {
                return;
            }

            _stopping = true;
            UpdateButtons();
            StatusText.Show(await owner.StopPlayingAnimationAsync(playing));
            _stopping = false;
            Fill();
            UpdateButtons();
        }

        private async void OnCopyClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is { } playing && Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(playing.AnimationId.ToString());
                StatusText.Show("UUID copied.");
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
