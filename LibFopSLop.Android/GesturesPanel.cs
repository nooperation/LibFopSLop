using Avalonia.Controls;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>The gestures, to play with a tap. The grid moves the avatar, so others see them without the world being open here.</summary>
internal sealed class GesturesPanel : Decorator
{
    private const int RowsAtOnce = 60;
    private const int FewGestures = 12;

    private readonly MainViewModel _viewModel;
    private readonly CardStack _cards;
    private readonly Action<string> _tell;
    private readonly Action? _played;
    private readonly TextBox _filter = PhoneStyle.SearchBox("Find a gesture");
    private readonly StackPanel _list = new() { Margin = new global::Avalonia.Thickness(0, 0, 0, 24) };
    private readonly Dictionary<Guid, GestureRow> _known = [];
    private IReadOnlyList<InventoryItem> _items = [];
    private Entry[]? _filled;
    private volatile bool _isStale = true;
    private bool _isLoading = true;
    private bool _isBusy;
    private int _shown = RowsAtOnce;

    /// <param name="played">Called when one begins; in the world that is the moment to look at it.</param>
    public GesturesPanel(MainViewModel viewModel, CardStack cards, Action<string> tell, Action? played, Action close)
    {
        _viewModel = viewModel;
        _cards = cards;
        _tell = tell;
        _played = played;
        _filter.Margin = new global::Avalonia.Thickness(16, 0, 16, 8);
        _filter.IsVisible = false;
        _filter.TextChanged += (_, _) =>
        {
            _shown = RowsAtOnce;
            Fill();
        };
        var content = new DockPanel();
        DockPanel.SetDock(_filter, Dock.Top);
        content.Children.Add(_filter);
        content.Children.Add(new PageScroller { Content = _list });
        Child = PhoneStyle.PageOf("Gestures", close, content);
        // Gestures end by themselves, and nothing tells so
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => Fill());
        timer.Stop();
        AttachedToVisualTree += (_, _) =>
        {
            viewModel.InventoryCache.FolderUpdated += OnFolderUpdated;
            viewModel.InventoryCache.SyncCompleted += OnSyncCompleted;
            _isStale = true;
            Fill();
            timer.Start();
            _ = LoadAsync();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            timer.Stop();
            viewModel.InventoryCache.FolderUpdated -= OnFolderUpdated;
            viewModel.InventoryCache.SyncCompleted -= OnSyncCompleted;
        };
    }

    private void OnFolderUpdated(object? sender, Guid e) => _isStale = true;

    private void OnSyncCompleted(object? sender, EventArgs e) => _isStale = true;

    private async Task LoadAsync()
    {
        try
        {
            await _viewModel.LoadGestureFoldersAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Signed out
        }
        catch (Exception exception)
        {
            _tell(ErrorText.Describe(exception));
        }
        finally
        {
            _isLoading = false;
            _isStale = true;
            Fill();
        }
    }

    private void Fill()
    {
        if (_isStale)
        {
            _isStale = false;
            _items = _viewModel.ListGestureItems();
        }

        var active = _viewModel.Client?.Gestures.Active ?? [];
        var owned = _items.Select(static item => item.Id).ToHashSet();
        var wanted = _filter.Text?.Trim() ?? string.Empty;
        var entries = active.Where(gesture => owned.Contains(gesture.ItemId) == false).Select(static gesture => (Id: gesture.ItemId, Item: (InventoryItem?)null))
            .Concat(_items.Select(static item => (Id: item.Id, Item: (InventoryItem?)item)))
            .Select(gesture => EntryOf(gesture.Id, gesture.Item, active))
            .ToArray();
        var matching = entries
            .Where(entry => entry.Name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase) || entry.Detail.Contains(wanted, StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(static entry => entry.IsActive)
            .ToArray();
        // Rows must not be changed for others under a finger
        if ((_filled is not null && matching.SequenceEqual(_filled) && _list.Children.Count > 0) || _list.Children.OfType<Button>().Any(static row => row.IsPressed))
        {
            return;
        }

        _filled = matching;
        _filter.IsVisible = wanted.Length > 0 || entries.Length > FewGestures;
        _list.Children.Clear();
        if (matching.Length == 0)
        {
            // Asked again with the next tick while it may still change
            _filled = _isLoading ? null : matching;
            _list.Children.Add(NoticePages.Said(wanted.Length > 0 ? "No gesture is called like that." : _isLoading ? "One moment…" : "You have no gestures."));
            return;
        }

        foreach (var section in matching.Take(_shown).GroupBy(static entry => entry.IsActive))
        {
            _list.Children.Add(PhoneStyle.Heading(section.Key ? "In use" : "Not in use"));
            foreach (var entry in section)
            {
                _list.Children.Add(RowOf(entry));
            }
        }

        if (matching.Length > _shown)
        {
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Down, "Show more", $"{_shown} of {matching.Length}", () =>
            {
                _shown += RowsAtOnce;
                _filled = null;
                Fill();
            }));
        }
    }

    private Entry EntryOf(Guid id, InventoryItem? item, IReadOnlyList<ActiveGesture> active)
    {
        if (_known.TryGetValue(id, out var row) == false)
        {
            row = new GestureRow(id);
            _known.Add(id, row);
        }

        _viewModel.UpdateGestureRow(row, item);
        // What one does is known only of those in use
        var does = active.FirstOrDefault(gesture => gesture.ItemId == id) is { } gesture ? GestureSummary.Of(gesture.Steps) : string.Empty;
        return new Entry(id, row.Name, string.Join(" · ", new[] { row.Trigger, does }.Where(static part => part.Length > 0)), row.IsActive, row.IsPlaying);
    }

    private Button RowOf(Entry entry) =>
        PhoneStyle.Row(entry.IsPlaying ? PhoneIcons.Stop : PhoneIcons.Play, entry.Name, entry.IsPlaying ? "Playing. Tap to stop" : entry.Detail, () => Tapped(entry));

    private void Tapped(Entry entry)
    {
        if (entry.IsPlaying)
        {
            // It may have ended just now, and must not begin again
            _viewModel.Client?.Gestures.Stop(entry.Id);
            Fill();
        }
        else if (entry.IsActive)
        {
            _ = PlayAsync(entry);
        }
        else
        {
            _cards.Show(new PhoneCard(nameof(GesturesPanel), $"Play {entry.Name}?", "It is added to the gestures in use. What it does is not known before: it may also say something in nearby chat.",
            [
                new CardChoice("Play", () => _ = PlayAsync(entry), isMain: true),
                new CardChoice("Cancel", static () => { }),
            ]));
        }
    }

    private async Task PlayAsync(Entry entry)
    {
        if (_isBusy)
        {
            return;
        }

        _isBusy = true;
        try
        {
            var told = await _viewModel.PlayOrStopGestureAsync(entry.Id, entry.Name).ConfigureAwait(true);
            if (entry.IsActive == false)
            {
                // For one in use the row itself shows what happens
                _tell(told);
            }

            if (TopLevel.GetTopLevel(this) is not null)
            {
                _played?.Invoke();
            }
        }
        catch (OperationCanceledException)
        {
            // Signed out
        }
        catch (Exception exception)
        {
            _tell(ErrorText.Describe(exception));
        }
        finally
        {
            _isBusy = false;
            Fill();
        }
    }

    private sealed record Entry(Guid Id, string Name, string Detail, bool IsActive, bool IsPlaying);
}
