using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class PreferencesWindow : Window
    {
        private PreferencesViewModel? _viewModel;
        private MainViewModel? _owner;
        private DispatcherTimer? _dataOutputTimer;

        public PreferencesWindow()
        {
            InitializeComponent();
            // On the way down: a row takes Enter and Space to choose itself
            SearchResults.AddHandler(KeyDownEvent, OnResultKeyDown, RoutingStrategies.Tunnel);
        }

        public PreferencesWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            _viewModel = new PreferencesViewModel(owner);
            DataContext = _viewModel;
            // Like the official updateDataOutput, the Data sent to scripts rows refresh only while they are on screen.
            _dataOutputTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => RefreshDataOutput());
            _dataOutputTimer.Start();
            _ = _viewModel.LoadPrivacyAsync();
        }

        private async void OnClearHistoryClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null)
            {
                return;
            }

            // The official button asks first (ConfirmClearCache) and then purges the teleport history.
            var confirmed = await new ConfirmWindow("Clear History", "Remove your teleport history?").ShowDialog<bool>(this);
            if (confirmed)
            {
                _owner.ClearTeleportHistory();
            }
        }

        private async void OnMeasureDiskCache(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is not null)
            {
                await _viewModel.MeasureDiskCacheAsync();
            }
        }

        private async void OnTestProxyClick(object? sender, RoutedEventArgs e) => await _viewModel.TestProxyAsync();

        private async void OnTestTranslationClick(object? sender, RoutedEventArgs e) => await _viewModel.TestTranslationAsync();

        private async void OnClearDiskCache(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is not null
                && await new ConfirmWindow(
                    "Delete stored pictures and shapes?",
                    "Everything you see is fetched from Second Life again, which takes a while after this. Your inventory, chat logs and preferences stay.",
                    "Delete",
                    "Cancel").ShowDialog<bool>(this))
            {
                await _viewModel.ClearDiskCacheAsync();
            }
        }

        private void OnPlayChatAlertSample(object? sender, RoutedEventArgs e) => _viewModel?.PlayChatAlertSample();

        private async void OnUrlRulesClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null)
            {
                await new UrlRulesWindow(_owner).ShowDialog(this);
            }
        }

        private async void OnImportChatLogsClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null)
            {
                await new ChatLogImportWindow(_owner).ShowDialog(this);
            }
        }

        private void OnBlockListClick(object? sender, RoutedEventArgs e)
        {
            if (_owner?.ShowMutesCommand.CanExecute(null) == true)
            {
                _owner.ShowMutesCommand.Execute(null);
            }
        }

        private void RefreshDataOutput()
        {
            if (_viewModel is null || GameControlDataOutput.IsExpanded == false || GameControlDataOutput.IsEffectivelyVisible == false)
            {
                return;
            }

            LibFopSLop.Client.GameControlSnapshot? snapshot = null;
            try
            {
                snapshot = _owner?.Client?.GameControl.Snapshot;
            }
            catch (InvalidOperationException)
            {
                // Not connected.
            }

            _viewModel.GameControl.RefreshDataOutput(snapshot);
        }

        /// <summary>Diagnostics: opens the Data sent to scripts section and refreshes it now.</summary>
        internal void ShowDataOutput()
        {
            GameControlDataOutput.IsExpanded = true;
            RefreshDataOutput();
        }

        protected override void OnClosed(EventArgs e)
        {
            _dataOutputTimer?.Stop();
            _dataOutputTimer = null;
            base.OnClosed(e);
        }

        /// <summary>Diagnostics: selects the tab whose header matches <paramref name="header"/> (case-insensitive).</summary>
        internal bool SelectTab(string header)
        {
            foreach (var item in PreferenceTabs.Items)
            {
                if (item is TabItem tab && string.Equals(tab.Header as string, header, StringComparison.OrdinalIgnoreCase))
                {
                    PreferenceTabs.SelectedItem = tab;
                    return true;
                }
            }

            return false;
        }

        /// <summary>Diagnostics: the page view model, for scripted edits before Save.</summary>
        internal PreferencesViewModel? ViewModel => _viewModel;

        /// <summary>Diagnostics: applies the edited page as the Save button does.</summary>
        internal bool SaveForDiagnostics() => _viewModel?.Apply() == true;

        private void OnSaveClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is null || _viewModel.Apply() == true)
            {
                Close(true);
            }
        }

        private async void OnAutoReplaceLists(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _viewModel is null)
            {
                return;
            }

            // The lists window saves the enabled flag itself; carry this page's unsaved choice in and its result out.
            _owner.AutoReplaceEnabled = _viewModel.AutoReplace;
            await new AutoReplaceWindow(_owner).ShowDialog(this);
            _viewModel.AutoReplace = _owner.AutoReplaceEnabled;
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            Close(false);
        }
    }
}
