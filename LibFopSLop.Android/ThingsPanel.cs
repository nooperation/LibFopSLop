using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>Instead of being opened, an item is chosen for something.</summary>
internal sealed record ThingChoice(string Title, Func<InventoryItem, bool> CanChoose, string Refusal, Action<InventoryItem?> Chosen);

/// <summary>The inventory, one folder at a time: notecards, landmarks and pictures first, for they are of use on a phone.</summary>
internal sealed class ThingsPanel : Decorator, IGoesBack, IReleasable
{
    private const int RowsAtOnce = 60;
    private const int FewItems = 12;
    private const int FewFolders = 3;
    private const int MostNewest = 200;
    // No folder of the grid: what came in last, wherever it lies
    private static readonly InventoryFolder s_newest = new(Guid.NewGuid(), Guid.Empty, "Newest things", -1, 0);
    private static readonly TimeSpan s_typingPause = TimeSpan.FromMilliseconds(250);

    private readonly MainViewModel _viewModel;
    private readonly ItemPages _items;
    private readonly ThingChoice? _choice;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 24) };
    private readonly TextBox _filter = PhoneStyle.SearchBox("Find in your things");
    private readonly TextBlock _title = PhoneStyle.Text(size: 20, isBold: true);
    private readonly PageScroller _scroller;
    private readonly Stack<InventoryFolder> _way = [];
    private readonly Stack<(double Offset, int Shown)> _leftAt = [];
    private InventoryContents? _contents;
    private string _trouble = string.Empty;
    private string _sought = string.Empty;
    private readonly DispatcherTimer _typing = new() { Interval = s_typingPause };
    private (string Text, IReadOnlyList<(InventoryFolder Folder, string Within)> Folders, IReadOnlyList<(InventoryItem Item, string Within)> Items)? _found;
    private bool _showsAllFolders;
    private int _shown = RowsAtOnce;

    public ThingsPanel(MainViewModel viewModel, ItemPages items, Action close, ThingChoice? choice = null)
    {
        _viewModel = viewModel;
        _items = items;
        _choice = choice;
        _title.TextWrapping = TextWrapping.NoWrap;
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _title.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetHeadingLevel(_title, 1);
        _filter.Margin = new Thickness(16, 0, 16, 8);
        _filter.TextChanged += (_, _) =>
        {
            _shown = RowsAtOnce;
            _typing.Stop();
            if (_way.Count > 0)
            {
                Fill();
            }
            else if (SoughtEverywhere.Length == 0)
            {
                _found = null;
                Fill();
            }
            else if (_found?.Text != SoughtEverywhere)
            {
                _typing.Start();
            }
        };
        _typing.Tick += (_, _) => _ = FindAsync();
        AttachedToVisualTree += (_, _) => viewModel.InventoryCache.SyncCompleted += OnAllRead;
        DetachedFromVisualTree += (_, _) =>
        {
            viewModel.InventoryCache.SyncCompleted -= OnAllRead;
            _typing.Stop();
        };
        _scroller = new PageScroller { Content = _list };
        var content = new DockPanel();
        DockPanel.SetDock(_filter, Dock.Top);
        content.Children.Add(_filter);
        content.Children.Add(_scroller);
        var head = new DockPanel { HorizontalSpacing = 8 };
        if (choice is null)
        {
            var write = PhoneStyle.IconButton(PhoneIcons.Plus, "Write a note", () => items.WriteNote(ReadAgain));
            DockPanel.SetDock(write, Dock.Right);
            head.Children.Add(write);
        }

        head.Children.Add(_title);
        Child = PhoneStyle.PageOf(head, () =>
        {
            if (GoBack() == false)
            {
                close();
            }
        }, content);
        Fill();
    }

    /// <summary>Closed without a choice; after one it says nothing new.</summary>
    public void Release() => _choice?.Chosen(null);

    public static Geometry IconOf(int? assetType) => assetType switch
    {
        OwnThings.Notecard => PhoneIcons.Note,
        OwnThings.Landmark => PhoneIcons.Place,
        OwnThings.Texture => PhoneIcons.Picture,
        OwnThings.CallingCard or OwnThings.BodyPart => PhoneIcons.Person,
        OwnThings.Clothing => PhoneIcons.Hanger,
        OwnThings.Gesture => PhoneIcons.Play,
        _ => PhoneIcons.World,
    };

    /// <summary>To the folder around this one; false when there is none.</summary>
    public bool GoBack()
    {
        if (_way.TryPop(out _) == false)
        {
            if (string.IsNullOrWhiteSpace(_filter.Text))
            {
                return false;
            }

            _filter.Text = string.Empty;
            return true;
        }

        _ = EnterAsync(_leftAt.Pop());
        return true;
    }

    private string SoughtEverywhere => _filter.Text?.Trim() ?? string.Empty;

    // Comes from another thread
    private void OnAllRead(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_way.Count == 0 ? SoughtEverywhere.Length > 0 : IsNewest)
        {
            ReadAgain();
        }
    });

    private bool IsNewest => _way.TryPeek(out var folder) && folder.Id == s_newest.Id;

    /// <summary>Through all folders, beside the screen's thread: there may be a hundred thousand things.</summary>
    private async Task FindAsync()
    {
        _typing.Stop();
        var sought = SoughtEverywhere;
        if (_viewModel.Client?.Inventory.GetSkeleton() is not { } skeleton)
        {
            Fill();
            return;
        }

        var cache = _viewModel.InventoryCache;
        var (folders, items) = await Task.Run(() => (OwnThings.FindFolders(skeleton, sought), OwnThings.FindItems(skeleton, cache, sought))).ConfigureAwait(true);
        // Something else may be on the page by now
        if (_way.Count == 0 && sought == SoughtEverywhere)
        {
            if (_found?.Text != sought)
            {
                _showsAllFolders = false;
                _scroller.Offset = default;
            }

            _found = (sought, folders, items);
            Fill();
        }
    }

    private void Open(InventoryFolder folder)
    {
        if (_way.Count == 0)
        {
            _sought = _filter.Text ?? string.Empty;
        }

        _way.Push(folder);
        _leftAt.Push((_scroller.Offset.Y, _shown));
        _ = EnterAsync();
    }

    private async Task EnterAsync((double Offset, int Shown)? leftAt = null)
    {
        TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
        (_contents, _trouble) = (null, string.Empty);
        // Back among the folders the search is still there
        _filter.Text = _way.Count == 0 ? _sought : string.Empty;
        _shown = leftAt?.Shown ?? RowsAtOnce;
        _scroller.Offset = default;
        if (_way.TryPeek(out var folder) == false || _viewModel.Client is not { } client)
        {
            Fill();
            ScrollTo(leftAt?.Offset);
            return;
        }

        if (folder.Id == s_newest.Id)
        {
            Fill();
            await ReadNewestAsync().ConfigureAwait(true);
            ScrollTo(leftAt?.Offset);
            return;
        }

        _contents = OwnThings.KnownContents(_viewModel.InventoryCache, folder);
        Fill();
        if (_contents is not null)
        {
            ScrollTo(leftAt?.Offset);
            return;
        }

        InventoryContents? contents = null;
        var trouble = string.Empty;
        try
        {
            contents = await client.Inventory.FetchFolderAsync(folder.Id, InventorySource.Personal, _viewModel.SessionToken).ConfigureAwait(true);
            _viewModel.InventoryCache.Store(contents, InventorySource.Personal);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            trouble = ErrorText.Describe(exception);
        }

        // Somebody may have gone on meanwhile
        if (_way.TryPeek(out var current) && current.Id == folder.Id)
        {
            (_contents, _trouble) = (contents, trouble);
            Fill();
            ScrollTo(leftAt?.Offset);
        }
    }

    private async Task ReadNewestAsync()
    {
        if (_viewModel.Client?.Inventory.GetSkeleton() is { } skeleton)
        {
            var cache = _viewModel.InventoryCache;
            var items = await Task.Run(() => OwnThings.Newest(skeleton, cache, MostNewest)).ConfigureAwait(true);
            if (IsNewest)
            {
                _contents = new InventoryContents(s_newest, [], items, []);
                Fill();
            }
        }
    }

    /// <summary>Back to where a folder was left, which needs its rows to be laid out.</summary>
    private void ScrollTo(double? offset)
    {
        if (offset is > 0)
        {
            _scroller.UpdateLayout();
            _scroller.Offset = new Vector(0, offset.Value);
        }
    }

    private void Fill()
    {
        _list.Children.Clear();
        var folder = _way.TryPeek(out var current) ? current : null;
        _title.Text = folder?.Name ?? _choice?.Title ?? "Your things";
        _filter.IsVisible = folder is null || (_contents is { } filled && filled.Items.Count + filled.Links.Count > FewItems);
        _filter.PlaceholderText = folder is null ? "Find in your things" : IsNewest ? "Find in these" : "Find in this folder";
        AutomationProperties.SetName(_filter, _filter.PlaceholderText);
        if (_viewModel.Client?.Inventory.GetSkeleton() is not { } skeleton)
        {
            Say("Your things are not loaded yet.");
            return;
        }

        if (folder is null && SoughtEverywhere.Length > 0)
        {
            FillFound();
            return;
        }

        if (folder is null)
        {
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Clock, s_newest.Name, "What came in last", () => Open(s_newest)));
            var first = OwnThings.FirstFolders(skeleton);
            foreach (var known in first)
            {
                _list.Children.Add(PhoneStyle.Row(IconOf(known.PreferredType == 15 ? OwnThings.Texture : known.PreferredType), known.Name, string.Empty, () => Open(known)));
            }

            var trash = _choice is null ? OwnThings.TrashOf(skeleton) : null;
            if (trash is not null)
            {
                _list.Children.Add(PhoneStyle.Row(PhoneIcons.Trash, trash.Name, string.Empty, () => Open(trash)));
            }

            _list.Children.Add(PhoneStyle.Heading("Other folders"));
            AddFolders(OwnThings.FoldersIn(skeleton, skeleton.RootId).Except(first).Where(inner => inner.Id != trash?.Id));
            return;
        }

        var wanted = _filter.IsVisible ? _filter.Text?.Trim() ?? string.Empty : string.Empty;
        var folders = OwnThings.FoldersIn(skeleton, folder.Id).Where(inner => inner.Name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        // Whoever looks into the Trash mostly wants back what went there last
        var isTrash = folder.Id == OwnThings.TrashOf(skeleton)?.Id;
        if (isTrash && wanted.Length == 0 && _contents is { } thrown && folders.Length + thrown.Items.Count + thrown.Links.Count > 0)
        {
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Close, "Empty the Trash", string.Empty, () => _items.EmptyTrash(ReadAgain), brush: PhoneStyle.Trouble));
        }

        if (isTrash == false || _contents is null)
        {
            AddFolders(folders);
        }

        if (_contents is not { } contents)
        {
            Say(_trouble.Length > 0 ? _trouble : "Loading…");
            if (_trouble.Length > 0)
            {
                _list.Children.Add(PhoneStyle.Row(PhoneIcons.Folder, "Try again", string.Empty, () => _ = EnterAsync()));
            }

            return;
        }

        var items = OwnThings.ItemsOf(contents, wanted);
        var within = IsNewest ? skeleton.Folders.DistinctBy(static known => known.Id).ToDictionary(static known => known.Id, static known => known.Name) : null;
        AddItems([.. items.Select(item => (item, within?.GetValueOrDefault(item.ParentId) is { } place && item.ParentId != skeleton.RootId ? $"{DetailOf(item)} · in {place}" : DetailOf(item)))]);
        if (IsNewest && _viewModel.InventoryCache.IsSyncing)
        {
            Say("Your things are still being read. There may be more.");
            return;
        }

        if (isTrash)
        {
            AddFolders(folders);
        }

        if (items.Count == 0 && folders.Length == 0)
        {
            Say(wanted.Length > 0 ? $"Nothing here is called \"{wanted}\"." : "This folder is empty.");
        }
    }

    private void FillFound()
    {
        if (_found is not { } found)
        {
            Say("Looking…");
            return;
        }

        if (found.Folders.Count > 0)
        {
            _list.Children.Add(PhoneStyle.Heading("Folders"));
            // One more row than that would only be the one to show it
            var shown = _showsAllFolders ? RowsAtOnce : found.Folders.Count <= FewFolders + 1 ? found.Folders.Count : FewFolders;
            foreach (var (place, within) in found.Folders.Take(shown))
            {
                _list.Children.Add(RowOf(place, within.Length > 0 ? $"In {within}" : string.Empty));
            }

            if (_showsAllFolders == false && found.Folders.Count > shown)
            {
                _list.Children.Add(PhoneStyle.Row(PhoneIcons.Down, "Show more folders", $"{shown} of {found.Folders.Count}", () =>
                {
                    _showsAllFolders = true;
                    Fill();
                }));
            }
        }

        if (found.Items.Count > 0)
        {
            _list.Children.Add(PhoneStyle.Heading("Things"));
            // What can be chosen first; the rest shows that it was found
            AddItems([.. found.Items.OrderByDescending(entry => _choice?.CanChoose(entry.Item) ?? true).Select(static entry => (entry.Item, entry.Within.Length > 0 ? $"{KindOf(entry.Item)} · in {entry.Within}" : KindOf(entry.Item)))]);
        }

        if (_viewModel.InventoryCache.IsSyncing)
        {
            Say("Your things are still being read. There may be more.");
        }
        else if (found.Items.Count == 0 && found.Folders.Count == 0)
        {
            Say($"Nothing you have is called \"{found.Text}\".");
        }
    }

    private void AddItems(IReadOnlyList<(InventoryItem Item, string Detail)> items)
    {
        foreach (var (item, detail) in items.Take(_shown))
        {
            var isOffered = _choice is null || _choice.CanChoose(item);
            var row = PhoneStyle.Row(IconOf(item.AssetType), item.Name, isOffered ? detail : _choice!.Refusal, () => Tapped(item)).InTwoLines();
            row.IsEnabled = isOffered;
            _list.Children.Add(CanChange(item) ? WithMenu(row, item.Name, () => _items.ShowMenu(item, detail, ReadAgain)) : row);
        }

        if (items.Count > _shown)
        {
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Down, "Show more", $"{_shown} of {items.Count}", () =>
            {
                _shown += RowsAtOnce;
                Fill();
            }));
        }
    }

    /// <summary>A link stands for something that lies elsewhere: thrown away here it would be gone there.</summary>
    private bool CanChange(InventoryItem item) => _choice is null && (_way.TryPeek(out var folder) == false || IsNewest || item.ParentId == folder.Id);

    private Control RowOf(InventoryFolder folder, string detail)
    {
        var row = PhoneStyle.Row(PhoneIcons.Folder, folder.Name, detail, () => Open(folder)).InTwoLines();
        return _choice is null && OwnThings.CanChange(folder) ? WithMenu(row, folder.Name, () => _items.ShowMenu(folder, detail, ReadAgain)) : row;
    }

    private static DockPanel WithMenu(Button row, string name, Action showMenu)
    {
        var more = PhoneStyle.IconButton(PhoneIcons.More, $"More for {name}", showMenu);
        more.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(more, Dock.Right);
        var line = new DockPanel();
        line.Children.Add(more);
        line.Children.Add(row);
        return line;
    }

    /// <summary>After a change, without leaving the place in the list.</summary>
    private void ReadAgain()
    {
        if (_way.TryPeek(out var folder) == false)
        {
            if (SoughtEverywhere.Length > 0)
            {
                _ = FindAsync();
            }
            else
            {
                Fill();
            }
        }
        else if (IsNewest)
        {
            _ = ReadNewestAsync();
        }
        else if (_contents is { } contents && _viewModel.InventoryCache.FindFolderItems(folder.Id, InventorySource.Personal, static _ => true) is { } items)
        {
            _contents = contents with { Items = items };
            Fill();
        }
    }

    private void Tapped(InventoryItem item)
    {
        if (_choice is null)
        {
            _ = _items.OpenAsync(item);
        }
        else
        {
            _choice.Chosen(item);
        }
    }

    private void AddFolders(IEnumerable<InventoryFolder> folders)
    {
        foreach (var folder in folders)
        {
            _list.Children.Add(RowOf(folder, string.Empty));
        }
    }

    private static string DetailOf(InventoryItem item)
    {
        var kind = KindOf(item);
        return item.CreatedAt is { } seconds and > 0
            ? $"{kind} · {DateTimeOffset.FromUnixTimeSeconds(seconds).ToLocalTime().ToString("d", CultureInfo.CurrentCulture)}"
            : kind;
    }

    private static string KindOf(InventoryItem item) => InventoryText.AssetKind(item.AssetType, item.InventoryType);

    private void Say(string text)
    {
        var line = PhoneStyle.Text(text, PhoneStyle.Quiet);
        line.Margin = new Thickness(16, 8);
        _list.Children.Add(line);
    }
}
