using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Experiences floater (XP1): lists load once when the window opens; Refresh re-reads them.</summary>
    public partial class ExperiencesWindow : Window
    {
        private readonly MainViewModel? _owner;

        public ExperiencesWindow()
        {
            InitializeComponent();
            // Of the tabs and of the lists in them
            AddHandler(SelectingItemsControl.SelectionChangedEvent, (_, _) => ProfileButton.IsEnabled = ShownChoice is not null);
        }

        /// <summary>The experience chosen in the tab that is open.</summary>
        private Guid? ShownChoice => Tabs.SelectedItem is TabItem { Content: Control content }
            && content.GetLogicalDescendants().OfType<ListBox>().FirstOrDefault() is { SelectedItem: { } chosen }
            ? chosen switch
            {
                ExperienceEventItem entry => entry.ExperienceId,
                ExperienceItem item => item.Id,
                _ => null,
            }
            : null;

        public ExperiencesWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            ViewModel = new ExperiencesViewModel(owner);
            DataContext = ViewModel;
            Opened += async (_, _) => await ViewModel.RefreshAsync();
            EventHandler<Guid> preferenceChanged = async (_, _) => await ViewModel.RefreshAsync();
            owner.ExperiencePreferenceChanged += preferenceChanged;
            Closed += (_, _) => owner.ExperiencePreferenceChanged -= preferenceChanged;
        }

        public ExperiencesViewModel? ViewModel { get; }

        /// <summary>Selects a tab by header (diagnostics).</summary>
        internal void SelectTab(string header)
        {
            foreach (var item in Tabs.Items.OfType<TabItem>())
            {
                if (string.Equals(item.Header as string, header, StringComparison.OrdinalIgnoreCase))
                {
                    Tabs.SelectedItem = item;
                    return;
                }
            }
        }

        private void OpenSelected(object? source)
        {
            if (source is ListBox { SelectedItem: ExperienceItem item })
            {
                _owner?.RequestExperienceProfile(item.Id);
            }
            else if (ViewModel?.Selected is { } selected)
            {
                _owner?.RequestExperienceProfile(selected.Id);
            }
        }

        private void OnListDoubleTapped(object? sender, TappedEventArgs e) => OpenSelected(sender);

        private void OnEventDoubleTapped(object? sender, TappedEventArgs e)
        {
            if (EventsList.SelectedItem is ExperienceEventItem entry)
            {
                _owner?.RequestExperienceProfile(entry.ExperienceId);
            }
        }

        private void OnProfileClick(object? sender, RoutedEventArgs e)
        {
            if (ShownChoice is { } id)
            {
                _owner?.RequestExperienceProfile(id);
            }
        }

        private async void OnSearchKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && ViewModel is { } model)
            {
                e.Handled = true;
                await model.SearchAsync(0);
            }
        }

        /// <summary>LLFloaterExperiences::sendPurchaseRequest; the service may charge, so the default answer is No.</summary>
        private async void OnAcquireClick(object? sender, RoutedEventArgs e)
        {
            if (_owner?.Client is not { } client || ViewModel is not { } model)
            {
                return;
            }

            var confirmed = await new ConfirmWindow("Acquire experience",
                "Acquire a new experience for this account? The grid may charge for it.", "Acquire", "Cancel").ShowDialog<bool>(this);
            if (confirmed == false)
            {
                return;
            }

            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var result = await client.Experiences.AcquireAsync(timeout.Token);
                DiagnosticsHub.Record("experiences", "Experience acquire requested.", new { owned = result.Experiences.Count, result.CanPurchase });
            }
            catch (Exception error) when (error is HttpRequestException or InvalidOperationException or OperationCanceledException)
            {
                DiagnosticsHub.Record("experiences", "Experience acquire failed.", new { error = error.Message });
            }

            await model.RefreshAsync();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
