using System.Numerics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    public enum PathfindingWindowMode
    {
        Linksets,
        Characters,
    }

    /// <summary>
    /// The region's pathfinding linksets or characters. menu_object.xml's "Show in linksets" and "Show in characters" open it with
    /// the clicked objects chosen.
    /// </summary>
    public partial class PathfindingWindow : Window
    {
        private const int MaximumBeacons = 128;
        private readonly MainViewModel? _owner;
        private readonly PathfindingViewModel? _viewModel;
        private HashSet<Guid> _chosen = [];
        private bool _isRestoring;
        private IReadOnlyList<PathfindingLinksetUse> _shownUses = [];

        public PathfindingWindow()
        {
            InitializeComponent();
        }

        public PathfindingWindow(MainViewModel owner, PathfindingWindowMode mode, IReadOnlyList<Guid> selectedIds)
            : this()
        {
            _owner = owner;
            Mode = mode;
            _viewModel = new PathfindingViewModel(owner, mode == PathfindingWindowMode.Characters);
            _chosen = [.. selectedIds];
            Title = mode == PathfindingWindowMode.Linksets ? "Pathfinding objects" : "Pathfinding characters";
            RowsList.ItemTemplate = (IDataTemplate?)RowsList.FindResource(mode == PathfindingWindowMode.Linksets ? "LinksetTemplate" : "CharacterTemplate")
                ?? (IDataTemplate?)((Border)RowsList.Parent!).Resources[mode == PathfindingWindowMode.Linksets ? "LinksetTemplate" : "CharacterTemplate"];
            DataContext = _viewModel;
            _viewModel.RowsChanging += (_, _) => _isRestoring = true;
            _viewModel.RowsChanged += (_, _) => RestoreSelection();
            Opened += (_, _) => _ = _viewModel.LoadAsync();
            Closed += (_, _) => _owner.RequestDebugBeacons([]);
            UpdateHeaders();
            ShowChosen();
        }

        internal PathfindingWindowMode Mode { get; }

        private PathfindingRow[] Selected => RowsList.SelectedItems?.OfType<PathfindingRow>().ToArray() ?? [];

        /// <summary>Chooses these objects in the open window.</summary>
        public void Choose(IReadOnlyList<Guid> ids)
        {
            _chosen = [.. ids];
            RestoreSelection();
            _ = _viewModel?.LoadAsync();
            Activate();
        }

        private void RestoreSelection()
        {
            _isRestoring = true;
            RowsList.SelectedItems?.Clear();
            foreach (var row in _viewModel?.Rows.Where(row => _chosen.Contains(row.Id)) ?? [])
            {
                RowsList.SelectedItems?.Add(row);
            }

            _isRestoring = false;
            if (Selected is [var first, ..])
            {
                RowsList.ScrollIntoView(first);
            }

            ShowChosen();
        }

        private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_isRestoring)
            {
                return;
            }

            _chosen = [.. Selected.Select(static row => row.Id)];
            ShowChosen();
        }

        /// <summary>The buttons, the edit fields and the beacons for what is chosen now.</summary>
        private void ShowChosen()
        {
            var rows = Selected;
            LookButton.IsEnabled = rows.Length == 1;
            TeleportButton.IsEnabled = rows.Length == 1;
            ProfileButton.IsEnabled = rows is [{ OwnerId: var ownerId }] && ownerId != Guid.Empty;
            ReturnButton.IsEnabled = rows.Length > 0;
            DeleteButton.IsEnabled = rows.Length > 0 && rows.All(row => row.OwnerId == _owner?.SelfId);
            CopyIdButton.IsEnabled = rows.Length > 0;
            ShowEditFields(rows);
            ShowBeacons(rows);
        }

        private void ShowEditFields(PathfindingRow[] rows)
        {
            var linksets = rows.Select(static row => row.Linkset).OfType<PathfindingLinkset>().ToArray();
            EditPanel.IsEnabled = linksets.Length > 0;
            _shownUses = PathfindingRules.PossibleUses(linksets);
            UseBox.ItemsSource = _shownUses.Select(PathfindingRules.UseName).ToArray();
            UseBox.SelectedIndex = linksets.Length == 0 ? -1 : _shownUses.ToList().IndexOf(linksets[0].Use);
            ABox.Text = Shared(static linkset => linkset.WalkabilityA);
            BBox.Text = Shared(static linkset => linkset.WalkabilityB);
            CBox.Text = Shared(static linkset => linkset.WalkabilityC);
            DBox.Text = Shared(static linkset => linkset.WalkabilityD);

            // An empty box is left as it is in every object; the official floater writes the first one's value into all
            string Shared(Func<PathfindingLinkset, int> value) => linksets.Length > 0 && linksets.All(linkset => value(linkset) == value(linksets[0]))
                ? value(linksets[0]).ToString()
                : string.Empty;
        }

        private void ShowBeacons(PathfindingRow[] rows)
        {
            var color = Mode == PathfindingWindowMode.Linksets ? new Vector4(0.2f, 0.4f, 1f, 1f) : new Vector4(1f, 0.2f, 0.2f, 1f);
            _owner?.RequestDebugBeacons(BeaconsCheck.IsChecked == true
                ? [.. rows.Take(MaximumBeacons).Select(row => new WorldDebugBeacon { Position = row.Position, Label = row.Label, Color = color, WidthPixels = 6f })]
                : []);
        }

        private void UpdateHeaders()
        {
            if (_viewModel is null)
            {
                return;
            }

            foreach (var button in LinksetHeaders.Children.Concat(CharacterHeaders.Children).OfType<Button>())
            {
                var text = ((string)button.Content!).TrimEnd(' ', '↓', '↑');
                var isSorted = SortOf(button) == _viewModel.Sort;
                button.Content = isSorted ? $"{text} {(_viewModel.IsDescending ? "↓" : "↑")}" : text;
                AutomationProperties.SetName(button, isSorted ? $"{text}, sorted {(_viewModel.IsDescending ? "downwards" : "upwards")}" : $"Sort by {text}");
            }
        }

        private static PathfindingSort SortOf(Control button) => Enum.Parse<PathfindingSort>((string)button.Tag!);

        private void OnHeaderClick(object? sender, RoutedEventArgs e)
        {
            _viewModel?.SortBy(SortOf((Control)sender!));
            UpdateHeaders();
        }

        private void OnRefreshClick(object? sender, RoutedEventArgs e) => _ = _viewModel?.LoadAsync();

        private void OnRebakeClick(object? sender, RoutedEventArgs e) => _ = _viewModel?.RebakeAsync();

        private void OnBeaconsClick(object? sender, RoutedEventArgs e) => ShowBeacons(Selected);

        private void OnLookClick(object? sender, RoutedEventArgs e) => LookAt(Selected.FirstOrDefault());

        private void OnRowsDoubleTapped(object? sender, TappedEventArgs e)
        {
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is PathfindingRow row)
            {
                LookAt(row);
                e.Handled = true;
            }
        }

        private void LookAt(PathfindingRow? row)
        {
            if (row is not null)
            {
                _owner?.ZoomToObject(row.Id, row.Position);
            }
        }

        private void OnTeleportClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is { } owner && Selected is [var row])
            {
                _ = owner.TeleportToObjectAsync(row.Id, row.Label);
            }
        }

        private void OnProfileClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not { } owner || Selected is not [var row])
            {
                return;
            }

            if (row.OwnerIsGroup)
            {
                owner.RequestGroupInfo(row.OwnerId, row.Owner);
            }
            else
            {
                owner.RequestResidentProfile(row.OwnerId, row.Owner);
            }
        }

        private void OnReturnClick(object? sender, RoutedEventArgs e) => _ = ThenReadAsync(static (owner, ids) => owner.ReturnObjectsAsync(ids));

        private void OnDeleteClick(object? sender, RoutedEventArgs e) => _ = ThenReadAsync(static (owner, ids) => owner.DeleteObjectsAsync(ids));

        private async Task ThenReadAsync(Func<MainViewModel, Guid[], Task> act)
        {
            if (_owner is { } owner && _viewModel is { } viewModel && Selected is { Length: > 0 } rows)
            {
                await act(owner, [.. rows.Select(static row => row.Id)]);
                await viewModel.LoadAsync();
            }
        }

        private async void OnCopyIdClick(object? sender, RoutedEventArgs e)
        {
            if (Clipboard is { } clipboard)
            {
                await global::Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, string.Join(Environment.NewLine, Selected.Select(static row => row.Id)));
                _owner?.Announcer.Announce("Copied to the clipboard.", AnnouncementPriority.Polite);
            }
        }

        private void OnApplyClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is not { } viewModel || UseBox.SelectedIndex is var index && (index < 0 || index >= _shownUses.Count))
            {
                return;
            }

            _ = viewModel.ApplyAsync(
                Selected,
                _shownUses[index],
                PathfindingRules.ReadWalkability(ABox.Text),
                PathfindingRules.ReadWalkability(BBox.Text),
                PathfindingRules.ReadWalkability(CBox.Text),
                PathfindingRules.ReadWalkability(DBox.Text));
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
