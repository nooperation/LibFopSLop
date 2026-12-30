using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>The saved outfits to change into. The grid puts them on, so it works without the world too.</summary>
internal sealed class OutfitsPanel : Decorator
{
    private const int RowsAtOnce = 60;
    private const int FewOutfits = 12;

    private readonly MainViewModel _viewModel;
    private readonly CardStack _cards;
    private readonly Action _openWorn;
    private readonly TextBox _filter = PhoneStyle.SearchBox("Find an outfit");
    private readonly TextBlock _status = NoticePages.Said(string.Empty);
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 24) };
    private OutfitsViewModel? _outfits;
    private int _shown = RowsAtOnce;

    public OutfitsPanel(MainViewModel viewModel, CardStack cards, Action openWorn, Action close)
    {
        _viewModel = viewModel;
        _cards = cards;
        _openWorn = openWorn;
        _filter.Margin = new Thickness(16, 0, 16, 8);
        _filter.IsVisible = false;
        _filter.TextChanged += (_, _) =>
        {
            if (_outfits is { } outfits)
            {
                outfits.Filter = _filter.Text ?? string.Empty;
                Fill();
            }
        };
        var content = new DockPanel();
        DockPanel.SetDock(_filter, Dock.Top);
        DockPanel.SetDock(_status, Dock.Top);
        content.Children.Add(_filter);
        content.Children.Add(_status);
        content.Children.Add(new PageScroller { Content = _list });
        Child = PhoneStyle.PageOf("Outfits", close, content);
        // The pictures are held only while the page is seen
        AttachedToVisualTree += (_, _) =>
        {
            _outfits = new OutfitsViewModel(viewModel) { Filter = _filter.Text ?? string.Empty };
            _outfits.PropertyChanged += OnChanged;
            _ = _outfits.LoadAsync();
            Fill();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (_outfits is { } outfits)
            {
                outfits.PropertyChanged -= OnChanged;
                outfits.Dispose();
                _outfits = null;
            }
        };
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OutfitsViewModel.Status))
        {
            ShowStatus();
        }
        else if (e.PropertyName == nameof(OutfitsViewModel.CanChange))
        {
            Fill();
        }
    }

    private void ShowStatus() => _status.Text = _outfits is null ? string.Empty : _outfits.CanChange ? _outfits.Status : "One moment…";

    private void Fill()
    {
        if (_outfits is not { } outfits)
        {
            return;
        }

        ShowStatus();
        _list.Children.Clear();
        _filter.IsVisible = outfits.Filter.Length > 0 || outfits.Outfits.Count > FewOutfits;
        _list.IsEnabled = outfits.CanChange;
        if (outfits.Filter.Length == 0)
        {
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Person, "What you wear now", "Take single things off", _openWorn));
            if (_viewModel.Client?.Appearance.RememberedOutfits > 0)
            {
                _list.Children.Add(PhoneStyle.Row(PhoneIcons.Undo, "Undo the last change", "Wear what you wore before", () => _ = outfits.UndoAsync()));
            }

            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Plus, "Save what you wear", "As a new outfit", AskName));
            _list.Children.Add(PhoneStyle.Heading("Saved outfits"));
        }

        foreach (var outfit in outfits.Outfits.Take(_shown))
        {
            _list.Children.Add(RowOf(outfits, outfit));
        }

        if (outfits.Outfits.Count > _shown)
        {
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Down, "Show more", $"{_shown} of {outfits.Outfits.Count}", () =>
            {
                _shown += RowsAtOnce;
                Fill();
            }));
        }
    }

    private Button RowOf(OutfitsViewModel outfits, OutfitRowViewModel outfit)
    {
        var detail = string.Join(" · ", new[] { outfit.IsWorn ? "You wear it now" : string.Empty, outfit.IsFavorite ? "Favorite" : string.Empty }.Where(static part => part.Length > 0));
        var picture = new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(8),
            Background = PhoneStyle.Raised,
            VerticalAlignment = VerticalAlignment.Center,
            Child = PhoneIcons.Draw(PhoneIcons.Hanger),
        };
        var row = PhoneStyle.Row(null, outfit.Name, detail, () => Ask(outfits, outfit), outfit.IsWorn ? PhoneIcons.Draw(PhoneIcons.Chosen, brush: PhoneStyle.Name) : null);
        row.MinHeight = 64;
        DockPanel.SetDock(picture, Dock.Left);
        ((DockPanel)row.Content!).Children.Insert(0, picture);
        AutomationProperties.SetName(row, outfit.AccessibleName);
        _ = ShowPictureAsync(outfit, picture);
        return row;
    }

    private static async Task ShowPictureAsync(OutfitRowViewModel outfit, Border frame)
    {
        await outfit.ShowPictureAsync().ConfigureAwait(true);
        if (outfit.Picture is { } picture)
        {
            frame.Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
            frame.Child = null;
        }
    }

    private void Ask(OutfitsViewModel outfits, OutfitRowViewModel outfit)
    {
        var choices = new List<CardChoice>
        {
            new(outfit.IsWorn ? "Wear it again as it was saved" : "Wear it", () => _ = outfits.WearAsync(outfit), isMain: true) { Icon = PhoneIcons.Hanger },
            new("Add it to what you wear", () => _ = outfits.AddAsync(outfit)) { Icon = PhoneIcons.Plus },
            new("Take off what is in it", () => _ = outfits.TakeOffAsync(outfit)) { Icon = PhoneIcons.Minus },
            new(outfit.IsFavorite ? "Remove from favorites" : "Add to favorites", () => _ = outfits.ToggleFavoriteAsync(outfit)) { Icon = PhoneIcons.Star },
            new("Remove the outfit", () => AskRemove(outfits, outfit)) { Icon = PhoneIcons.Close, IsGrave = true },
        };
        _cards.Show(new PhoneCard(nameof(OutfitsPanel), outfit.Name, outfit.IsWorn ? "You wear this outfit now." : string.Empty, choices) { IsMenu = true });
    }

    private void AskName()
    {
        var name = PhoneStyle.Box("Name of the outfit");
        _cards.Show(new PhoneCard(nameof(AskName), "Save what you wear", "It becomes a new outfit in the list. Your things stay where they are.",
        [
            new CardChoice("Save", () =>
            {
                if (name.Text?.Trim() is not { Length: > 0 } wanted)
                {
                    return false;
                }

                _ = _outfits?.SaveAsAsync(wanted);
                return true;
            }, IsMain: true),
            new CardChoice("Cancel", static () => { }),
        ], Extra: name) { TypeInto = name });
    }

    private void AskRemove(OutfitsViewModel outfits, OutfitRowViewModel outfit) => _cards.Show(new PhoneCard(nameof(AskRemove), $"Remove the outfit {outfit.Name}?", "It goes to the Trash. The clothes in it stay in your things, and what you wear stays on.",
    [
        new CardChoice("Remove", () => _ = outfits.TrashAsync(outfit), isMain: true),
        new CardChoice("Cancel", static () => { }),
    ]));
}

/// <summary>What is worn at the moment, to take single things off.</summary>
internal sealed class WornPanel : Decorator
{
    private readonly MainViewModel _viewModel;
    private readonly CardStack _cards;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 24) };
    private bool _isBusy;

    public WornPanel(MainViewModel viewModel, CardStack cards, Action close)
    {
        _viewModel = viewModel;
        _cards = cards;
        Child = PhoneStyle.PageOf("What you wear", close, new PageScroller { Content = _list });
        AttachedToVisualTree += (_, _) =>
        {
            viewModel.CurrentOutfitChanged += OnOutfitChanged;
            _ = LoadAsync();
        };
        DetachedFromVisualTree += (_, _) => viewModel.CurrentOutfitChanged -= OnOutfitChanged;
    }

    // What the change brings along has no names yet
    private void OnOutfitChanged(object? sender, InventoryContents outfit)
    {
        if (_isBusy == false)
        {
            _ = LoadAsync();
        }
    }

    private Task LoadAsync() => RunAsync("Loading…", static _ => Task.CompletedTask);

    private async Task RunAsync(string doing, Func<SecondLifeClient, Task> change)
    {
        if (_isBusy || _viewModel.Client is not { } client)
        {
            return;
        }

        _isBusy = true;
        _list.IsEnabled = false;
        if (_list.Children.Count == 0)
        {
            _list.Children.Add(NoticePages.Said(doing));
        }

        var trouble = string.Empty;
        try
        {
            await change(client).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            trouble = ErrorText.Describe(exception);
        }

        IReadOnlyList<WornThing>? worn = null;
        try
        {
            worn = WornThings.Of(await client.Appearance.FetchCurrentOutfitAsync(_viewModel.SessionToken).ConfigureAwait(true));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            trouble = ErrorText.Describe(exception);
        }

        _isBusy = false;
        _list.IsEnabled = true;
        Fill(worn, trouble);
    }

    private void Fill(IReadOnlyList<WornThing>? worn, string trouble)
    {
        _list.Children.Clear();
        if (trouble.Length > 0)
        {
            _list.Children.Add(NoticePages.Said(trouble, isTrouble: true));
        }

        if (worn is null)
        {
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Hanger, "Try again", string.Empty, () => _ = LoadAsync()));
            return;
        }

        foreach (var kind in worn.GroupBy(static thing => thing.Kind))
        {
            var (title, icon) = kind.Key switch
            {
                WornKind.Attached => ("Attached to you", PhoneIcons.World),
                WornKind.Clothing => ("Clothing", PhoneIcons.Hanger),
                WornKind.Body => ("Body", PhoneIcons.Person),
                _ => ("Other things", PhoneIcons.World),
            };
            _list.Children.Add(PhoneStyle.Heading($"{title} ({kind.Count()})"));
            foreach (var thing in kind)
            {
                if (thing.CanTakeOff)
                {
                    _list.Children.Add(PhoneStyle.Row(icon, thing.Name, string.Empty, () => Ask(thing)).InTwoLines());
                }
                else
                {
                    // Something to read, not to tap: a body can only be exchanged for another
                    var line = PhoneStyle.Line(thing.Name, PhoneStyle.Quiet);
                    line.Margin = new Thickness(56, 12, 16, 12);
                    _list.Children.Add(line);
                }
            }
        }
    }

    private void Ask(WornThing thing) => _cards.Show(new PhoneCard(nameof(WornPanel), thing.Name, "It stays in your things.",
    [
        new CardChoice("Take it off", () => _ = RunAsync("One moment…", client => client.Appearance.RemoveItemAsync(thing.LinkId, _viewModel.SessionToken)), isMain: true) { Icon = PhoneIcons.Minus },
    ]) { IsMenu = true });
}
