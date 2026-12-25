using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record RenderExceptionRow(Guid AgentId, string Name, string Setting)
    {
        public override string ToString() => Setting.Length == 0 ? Name : $"{Name}, {Setting}";
    }

    /// <summary>
    /// Avatar display exceptions (<c>LLFloaterAvatarRenderSettings</c>, llfloateravatarrendersettings.cpp:126-246):
    /// every resident with an Always/Never full-detail override, named through the name cache, with
    /// "Always full detail", "Never full detail" and "Remove from exceptions" on right-click
    /// (menu_avatar_rendering_settings.xml) and an Add someone search. Rebuilds only when the override map changes.
    /// </summary>
    public partial class AvatarRenderSettingsWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly Dictionary<Guid, string> _names = [];
        private readonly CancellationTokenSource _closed = new();

        public AvatarRenderSettingsWindow()
        {
            InitializeComponent();
        }

        public AvatarRenderSettingsWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            owner.PropertyChanged += OnOwnerPropertyChanged;
            ExceptionList.ContextRequested += OnExceptionContextRequested;
            SearchResults.SelectionChanged += (_, _) => AddAlwaysButton.IsEnabled = AddNeverButton.IsEnabled = SearchResults.SelectedItem is RenderExceptionRow;
            Closed += (_, _) =>
            {
                owner.PropertyChanged -= OnOwnerPropertyChanged;
                _closed.Cancel();
                _closed.Dispose();
            };
            _ = RebuildAsync();
        }

        private void OnOwnerPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.AvatarRenderModes))
            {
                _ = RebuildAsync();
            }
        }

        private async Task RebuildAsync()
        {
            if (_owner is null)
            {
                return;
            }

            var modes = _owner.AvatarRenderModes.ToArray();
            var unnamed = modes.Select(pair => pair.Key).Where(id => _names.ContainsKey(id) == false).ToArray();
            ExceptionList.ItemsSource = BuildRows(modes);
            if (unnamed.Length == 0)
            {
                return;
            }

            try
            {
                foreach (var (id, name) in await _owner.ResolveResidentNamesAsync(unnamed, _closed.Token).ConfigureAwait(true))
                {
                    _names[id] = name;
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                DiagnosticsHub.Record("render-exceptions", "Names unavailable.", new { error = error.GetType().Name, error.Message });
                return;
            }
            catch (OperationCanceledException)
            {
                return;
            }

            ExceptionList.ItemsSource = BuildRows(_owner.AvatarRenderModes.ToArray());
        }

        private List<RenderExceptionRow> BuildRows(KeyValuePair<Guid, WorldAvatarRenderMode>[] modes)
        {
            var rows = new List<RenderExceptionRow>(modes.Length);
            foreach (var (id, mode) in modes)
            {
                if (mode == WorldAvatarRenderMode.Normal)
                {
                    continue;
                }

                rows.Add(new RenderExceptionRow(id, _names.GetValueOrDefault(id) ?? id.ToString("D"), MainViewModel.AvatarRenderExceptionLabel(mode)));
            }

            rows.Sort(static (left, right) => string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase));
            return rows;
        }

        private void OnExceptionContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (_owner is null || ExceptionList.SelectedItem is not RenderExceptionRow row)
            {
                return;
            }

            var owner = _owner;
            var current = owner.AvatarRenderModeFor(row.AgentId);
            var menu = new ContextMenu();
            menu.Items.Add(MenuItem("Always full detail", current == WorldAvatarRenderMode.AlwaysRender, () => owner.SetAvatarRenderMode(row.AgentId, WorldAvatarRenderMode.AlwaysRender)));
            menu.Items.Add(MenuItem("Never full detail", current == WorldAvatarRenderMode.NeverRender, () => owner.SetAvatarRenderMode(row.AgentId, WorldAvatarRenderMode.NeverRender)));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem("Remove from exceptions", false, () => owner.SetAvatarRenderMode(row.AgentId, WorldAvatarRenderMode.Normal)));
            menu.Open(ExceptionList);
            e.Handled = true;
        }

        private static MenuItem MenuItem(string header, bool isChecked, Action action)
        {
            var item = new MenuItem { Header = header, ToggleType = isChecked ? MenuItemToggleType.CheckBox : MenuItemToggleType.None, IsChecked = isChecked };
            item.Click += (_, _) => action();
            return item;
        }

        private async void OnSearchClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || string.IsNullOrWhiteSpace(SearchBox.Text))
            {
                return;
            }

            SearchStatus.Text = "Searching...";
            try
            {
                var matches = await _owner.SearchResidentsForPickerAsync(SearchBox.Text.Trim(), _closed.Token).ConfigureAwait(true);
                foreach (var (id, name) in matches)
                {
                    _names[id] = name;
                }

                SearchResults.ItemsSource = matches.Select(match => new RenderExceptionRow(match.Id, match.Name, string.Empty)).ToArray();
                SearchStatus.Text = matches.Count == 0 ? "No one found." : string.Empty;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception error)
            {
                SearchStatus.Text = ErrorText.Describe(error);
            }
        }

        private void OnAddAlwaysClick(object? sender, RoutedEventArgs e) => AddSelected(WorldAvatarRenderMode.AlwaysRender);

        private void OnAddNeverClick(object? sender, RoutedEventArgs e) => AddSelected(WorldAvatarRenderMode.NeverRender);

        private void AddSelected(WorldAvatarRenderMode mode)
        {
            if (_owner is not null && SearchResults.SelectedItem is RenderExceptionRow row)
            {
                _owner.SetAvatarRenderMode(row.AgentId, mode);
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
