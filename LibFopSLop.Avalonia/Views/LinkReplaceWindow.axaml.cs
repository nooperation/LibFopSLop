using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Replace Links floater (llfloaterlinkreplace.cpp). The two items come from the inventory selection instead of
    /// drag-and-drop targets; broken links are found by their target id like any other link.
    /// </summary>
    public partial class LinkReplaceWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly InventoryViewModel? _inventory;
        private (Guid Id, string Name) _source;
        private (Guid Id, string Name) _target;
        private CancellationTokenSource? _work;

        public LinkReplaceWindow()
        {
            InitializeComponent();
        }

        public LinkReplaceWindow(MainViewModel owner, InventoryViewModel inventory, InventoryTreeNodeViewModel source)
            : this()
        {
            _owner = owner;
            _inventory = inventory;
            SetSource(source);
            Closed += (_, _) => _work?.Cancel();
        }

        private static (Guid Id, string Name)? ItemOf(InventoryTreeNodeViewModel? node) =>
            node is { IsItem: true, IsFolderLink: false } && node.TargetId != Guid.Empty ? (node.TargetId, node.Name) : null;

        private void SetSource(InventoryTreeNodeViewModel? node)
        {
            if (ItemOf(node) is { } item)
            {
                _source = item;
                SourceBox.Text = item.Name;
            }

            UpdateState();
        }

        private void OnUseSelectedSourceClick(object? sender, RoutedEventArgs e) => SetSource(_inventory?.SelectedNode);

        private void OnUseSelectedTargetClick(object? sender, RoutedEventArgs e)
        {
            if (ItemOf(_inventory?.SelectedNode) is { } item)
            {
                _target = item;
                TargetBox.Text = item.Name;
            }

            UpdateState();
        }

        private void UpdateState()
        {
            if (_owner is null)
            {
                return;
            }

            var found = InventoryLinkReplacer.FindLinks(_owner.InventoryCache, _source.Id).Count;
            if (_source.Id == Guid.Empty)
            {
                StatusText.Text = "Select an item in inventory, then press Use selected.";
            }
            else if (_source.Id == _target.Id)
            {
                StatusText.Text = "The two items are the same.";
            }
            else
            {
                StatusText.Text = $"{found} link{(found == 1 ? string.Empty : "s")} found in loaded folders.";
            }

            StartButton.IsEnabled = _work is null && found > 0 && _target.Id != Guid.Empty && _source.Id != _target.Id;
            ScanButton.IsEnabled = _work is null;
        }

        private async void OnScanClick(object? sender, RoutedEventArgs e)
        {
            if (_owner?.Client is not { } client || _work is not null)
            {
                return;
            }

            _work = new CancellationTokenSource();
            UpdateState();
            try
            {
                var fetched = await InventoryLinkReplacer.ScanAsync(
                    client,
                    _owner.InventoryCache,
                    new Progress<int>(count => StatusText.Text = $"Loading folders: {count}…"),
                    _work.Token);
                _work = null;
                UpdateState();
                StatusText.Text = $"Loaded {fetched} folder{(fetched == 1 ? string.Empty : "s")}. " + StatusText.Text;
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                _work = null;
            }
        }

        private async void OnStartClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || _inventory is null || _work is not null)
            {
                return;
            }

            _owner.InventoryCache.TryGetItem(InventorySource.Personal, _source.Id, out var source);
            _owner.InventoryCache.TryGetItem(InventorySource.Personal, _target.Id, out var target);
            if (InventoryLinkReplacer.NeedsConfirmation(source, target) && _owner.ConfirmAsync is { } confirm
                && await confirm(
                    $"Replace links to {_source.Name}?",
                    $"{_source.Name} is a body part and {_target.Name} is not the same kind. Outfits using these links may not wear correctly.") == false)
            {
                return;
            }

            _work = new CancellationTokenSource();
            UpdateState();
            try
            {
                var result = await _inventory.ReplaceLinksAsync(
                    _source.Id,
                    _target.Id,
                    new Progress<int>(left => StatusText.Text = $"{left} link{(left == 1 ? string.Empty : "s")} left to replace…"),
                    _work.Token);
                _work = null;
                UpdateState();
                StatusText.Text = $"Replaced {result.Replaced} of {result.Found} links"
                    + (result.Skipped > 0 ? $"; {result.Skipped} in the current outfit left alone" : string.Empty)
                    + (result.Failed > 0 ? $"; {result.Failed} failed" : string.Empty) + ".";
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
            {
                StatusText.Text = exception.Message;
            }
            finally
            {
                _work = null;
                StartButton.IsEnabled = true;
                ScanButton.IsEnabled = true;
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
