using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>Where to go: home, the favourite landmarks, the places visited last, and all that a search finds.</summary>
internal sealed class PlacesPanel : Decorator, IGoesBack
{
    private const int MostRecent = 20;

    private const int LongestDescription = 400;
    private static readonly Uri s_guide = new("https://secondlife.com/destinations");
    private const string Searching = "Searching…";

    private readonly MainViewModel _viewModel;
    private readonly CardStack _cards;
    private readonly PlacePages _pages;
    private readonly Action _left;
    private readonly Action _openMap;
    private readonly PhoneMusic _music;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 16) };
    private readonly TextBox _search = PhoneStyle.SearchBox("Find a place");
    private IReadOnlyList<FoundPlace> _found = [];
    private string _foundFor = string.Empty;
    private string _foundText = string.Empty;
    private bool _isReading;
    private bool _isWithAdult;

    /// <param name="left">A teleport was asked for.</param>
    public PlacesPanel(MainViewModel viewModel, CardStack cards, Action? close, PlacePages pages, Action left, Action openMap, PhoneMusic music)
    {
        _viewModel = viewModel;
        _cards = cards;
        _pages = pages;
        _left = left;
        _openMap = openMap;
        _music = music;
        _search.TextChanged += (_, _) => Fill();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Wanted.Length > 0)
            {
                e.Handled = true;
                if (Written(Wanted) is { } place)
                {
                    ShowPlace(place.Region, place.Text, place);
                }
                else
                {
                    _ = SearchAsync();
                }
            }
        };
        Child = PhoneStyle.PageOf(_search, close, new PageScroller { Content = _list });
        AttachedToVisualTree += (_, _) =>
        {
            viewModel.PropertyChanged += OnChanged;
            music.Player.Changed += Fill;
            _ = FillAsync();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            viewModel.PropertyChanged -= OnChanged;
            music.Player.Changed -= Fill;
        };
    }

    private string Wanted => _search.Text?.Trim() ?? string.Empty;

    /// <summary>A link, or a region with coordinates: nothing to search for.</summary>
    private static LinkedPlace? Written(string text)
    {
        // A single word would be taken for a region too
        if (text.Contains('/') == false)
        {
            return null;
        }

        return LinkedPlace.Of(text) ?? (MainViewModel.TryParseDestination(text, out var region, out var position) ? new LinkedPlace(region, position) : null);
    }

    /// <summary>Back leaves the search first.</summary>
    public bool GoBack()
    {
        if (Wanted.Length == 0)
        {
            return false;
        }

        _search.Text = string.Empty;
        return true;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.RegionSummary) or nameof(MainViewModel.ParcelSummaryText) or nameof(MainViewModel.HasParcelMusic) or nameof(MainViewModel.FavoritePlaces) or nameof(MainViewModel.MusicTitle))
        {
            Fill();
        }
    }

    private void Go(AsyncRelayCommand command)
    {
        if (command.CanExecute(null))
        {
            _left();
            command.Execute(null);
        }
    }

    private async Task FillAsync()
    {
        Fill();
        if (_viewModel.HasReadFavoritePlaces == false)
        {
            await _viewModel.RefreshFavoritePlacesAsync().ConfigureAwait(true);
        }
    }

    private void Fill()
    {
        var wanted = Wanted;
        var region = _viewModel.RegionSummary;
        var parcel = region;
        _list.Children.Clear();
        if (wanted.Length == 0)
        {
            parcel = _viewModel.RlvHidesLocation || string.IsNullOrWhiteSpace(_viewModel.CurrentParcel?.Name) ? region : _viewModel.CurrentParcel.Name;
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Here, parcel, parcel == region ? "You are here" : $"You are here, in {region}", () => AskHere(parcel)));
            foreach (var entry in MusicMenu.For(_music))
            {
                _list.Children.Add(PhoneStyle.Row(entry.Icon, entry.Title, entry.Detail, entry.Act));
            }

            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Map, "Map", "Look around and choose a place", _openMap));
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Home, "Home", "Where your home is set", AskHome));
            // The web page of each place there has a button that leads back into the app
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Open, "Destination Guide", "Places to discover, in the browser", () => _pages.OpenPage(s_guide)));
        }
        else if (Written(wanted) is { } written)
        {
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Place, written.Text, "Region and coordinates", () => ShowPlace(written.Region, written.Text, written)));
            return;
        }

        var favorites = _viewModel.FavoritePlaces.Where(place => IsWanted(place.Name)).ToArray();
        if (favorites.Length > 0)
        {
            _list.Children.Add(PhoneStyle.Heading("Favorites"));
            foreach (var place in favorites)
            {
                _list.Children.Add(PhoneStyle.Row(PhoneIcons.Star, place.Name, PlaceText.OfLandmark(place.Description)?.Text ?? place.Description, () => AskFavorite(place)).InTwoLines());
            }
        }

        // The first row is where one is already
        var recent = _viewModel.TeleportHistory.Snapshot()
            .Where(place => place.RegionName.Length > 0 && IsWanted(place.Title) && (wanted.Length > 0 || place.RegionName != region || PlaceText.ParcelOf(place.Title, region) != parcel))
            .DistinctBy(static place => place.Title).Take(MostRecent).ToArray();
        if (recent.Length > 0)
        {
            _list.Children.Add(PhoneStyle.Heading("Visited last"));
            foreach (var place in recent)
            {
                var linked = new LinkedPlace(place.RegionName, place.LocalPosition);
                var name = PlaceText.ParcelOf(place.Title, place.RegionName);
                var day = ChatPanel.DayOf(place.Date);
                _list.Children.Add(PhoneStyle.Row(PhoneIcons.Clock, name, name == place.RegionName ? day : $"{place.RegionName} · {day}", () => ShowPlace(name, linked.Text, linked)).InTwoLines());
            }
        }

        if (wanted.Length == 0)
        {
            return;
        }

        if (_foundFor != wanted)
        {
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Search, $"Search for \"{wanted}\"", "In all of Second Life", () => _ = SearchAsync()));
            return;
        }

        if (_found.Count > 0)
        {
            _list.Children.Add(PhoneStyle.Heading("In all of Second Life"));
            foreach (var place in _found)
            {
                _list.Children.Add(PhoneStyle.Row(PhoneIcons.Place, place.Name, place.Detail, () => _ = ChooseAsync(place)).InTwoLines());
            }
        }

        if (_foundText.Length > 0)
        {
            var line = PhoneStyle.Text(_foundText, PhoneStyle.Quiet);
            line.Margin = new Thickness(16, 8);
            _list.Children.Add(line);
        }

        // A phone is looked at among people: what may embarrass is asked for
        if (_foundText != Searching && _isWithAdult == false && _viewModel.MayFindAdultPlaces && wanted.Length >= FoundPlace.ShortestText)
        {
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Search, "Adult places are left out", "Search again with them", () =>
            {
                _isWithAdult = true;
                _foundFor = string.Empty;
                _ = SearchAsync();
            }));
        }

        bool IsWanted(string name) => name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase);
    }

    private async Task SearchAsync()
    {
        var wanted = Wanted;
        if (wanted.Length == 0 || (_foundFor == wanted && _foundText == Searching))
        {
            return;
        }

        // Takes the keyboard away from over what is found
        TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
        (_foundFor, _foundText, _found) = (wanted, Searching, []);
        Fill();
        var text = string.Empty;
        IReadOnlyList<FoundPlace> found = [];
        try
        {
            found = await _viewModel.FindPlacesAsync(wanted, _isWithAdult, _viewModel.SessionToken).ConfigureAwait(true);
            text = found.Count > 0 ? string.Empty
                : wanted.Length < FoundPlace.ShortestText ? "Type at least three letters."
                : $"No place called \"{wanted}\" was found.";
        }
        catch (Exception exception)
        {
            text = exception is OperationCanceledException ? string.Empty : ErrorText.Describe(exception);
        }

        if (_foundFor == wanted)
        {
            (_foundText, _found) = (text, found);
            Fill();
        }
    }

    /// <summary>What it is comes before going there: the directory gives no more than a name.</summary>
    private async Task ChooseAsync(FoundPlace found)
    {
        if (found.Place is { } region)
        {
            ShowPlace(found.Name, "Region", region);
            return;
        }

        if (_isReading)
        {
            return;
        }

        _isReading = true;
        try
        {
            var info = await _viewModel.ReadPlaceAsync(found.ParcelId, _viewModel.SessionToken).ConfigureAwait(true);
            if (TopLevel.GetTopLevel(this) is not null)
            {
                var about = info.Description.Trim();
                about = about.Length > LongestDescription ? about[..LongestDescription] + "…" : about;
                ShowPlace(found.Name, about.Length > 0 ? $"In {info.SimName}\n\n{about}" : $"In {info.SimName}", FoundPlace.PlaceOf(info.SimName, info.GlobalPosition));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            _cards.Show(new PhoneCard(nameof(PlacesPanel), found.Name, ErrorText.Describe(exception), []) { IsMenu = true });
        }
        finally
        {
            _isReading = false;
        }
    }

    private void ShowPlace(string name, string about, LinkedPlace place)
    {
        TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
        _cards.Show(new PhoneCard(nameof(PlacesPanel), name, about,
        [
            new CardChoice("Teleport", () =>
            {
                _search.Text = string.Empty;
                _pages.Go(place);
            }, isMain: true) { Icon = PhoneIcons.Place },
            .. _pages.LookAt(place),
        ]) { IsMenu = true });
    }

    private void AskHere(string name)
    {
        var here = _viewModel.PlaceHere;
        var saved = _viewModel.FavoritePlaces.FirstOrDefault(place => PlaceText.IsSame(PlaceText.OfLandmark(place.Description), here));
        _cards.Show(new PhoneCard(nameof(PlacesPanel), name, here is null ? "Where you are is not known, or hidden by a restriction." : here.Text, here is null ? [] :
        [
            saved is null
                ? new CardChoice("Save to favorites", () => _ = _viewModel.AddFavoritePlaceAsync(), isMain: true) { Icon = PhoneIcons.Star }
                : new CardChoice($"Saved as \"{saved.Name}\"", () => AskFavorite(saved)) { Icon = PhoneIcons.Star },
            .. _pages.LookAt(here),
        ]) { IsMenu = true });
    }

    private void AskHome() => _cards.Show(new PhoneCard(nameof(PlacesPanel), "Home", string.Empty,
    [
        new CardChoice("Teleport home", () => Go(_viewModel.HomeCommand), isMain: true) { Icon = PhoneIcons.Home },
        new CardChoice("Make this place my home", () => _viewModel.SetHomeCommand.Execute(null)) { Icon = PhoneIcons.Here },
    ]) { IsMenu = true });

    private void AskFavorite(FavoritePlace place) => _cards.Show(new PhoneCard(nameof(PlacesPanel), place.Name, place.Description,
    [
        new CardChoice("Teleport", () =>
        {
            _left();
            _ = _viewModel.TeleportToLandmarkAsync(place.ItemId, InventorySource.Personal, place.Name);
        }, isMain: true) { Icon = PhoneIcons.Place },
        new CardChoice("Show on the map", () => _ = FindAsync(place, _pages.ShowOnMap)) { Icon = PhoneIcons.Map },
        new CardChoice("Copy a link", () => _ = FindAsync(place, _pages.CopyLink)) { Icon = PhoneIcons.Copy },
        new CardChoice("Rename", () => AskName(place)) { Icon = PhoneIcons.Note },
        new CardChoice("Remove from favorites", () => AskRemove(place)) { Icon = PhoneIcons.Close, IsGrave = true },
    ]) { IsMenu = true });

    /// <summary>A landmark names its place by numbers only the grid can read.</summary>
    private async Task FindAsync(FavoritePlace favorite, Action<LinkedPlace> use)
    {
        if (_isReading || _viewModel.Client is not { } client)
        {
            return;
        }

        _isReading = true;
        try
        {
            var target = await LandmarkService.ResolveAsync(client, favorite.ItemId, InventorySource.Personal, favorite.Name, _viewModel.SessionToken).ConfigureAwait(true);
            if (TopLevel.GetTopLevel(this) is null)
            {
                return;
            }

            if (target.IsRegionKnown)
            {
                use(new LinkedPlace(target.RegionName, new System.Numerics.Vector3(target.LocalX, target.LocalY, target.LocalZ)));
                return;
            }

            _cards.Show(new PhoneCard(nameof(PlacesPanel), favorite.Name, "Its region is not on the map. It may be gone.", []) { IsMenu = true });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            _cards.Show(new PhoneCard(nameof(PlacesPanel), favorite.Name, ErrorText.Describe(exception), []) { IsMenu = true });
        }
        finally
        {
            _isReading = false;
        }
    }

    private void AskName(FavoritePlace place)
    {
        var name = PhoneStyle.Box("Name");
        name.Text = place.Name;
        name.MaxLength = InventoryNames.MaximumNameLength;
        name.SelectAll();
        var trouble = PhoneStyle.Text(brush: PhoneStyle.Trouble, size: 14);
        trouble.IsVisible = false;
        var extra = new StackPanel { Spacing = 8 };
        extra.Children.Add(name);
        extra.Children.Add(trouble);
        _cards.Show(new PhoneCard(nameof(AskName), "Rename the place", string.Empty,
        [
            new CardChoice("Save", () =>
            {
                var wanted = InventoryNames.Plain(name.Text?.Trim() ?? string.Empty);
                if (InventoryNames.Problem(wanted) is { } problem)
                {
                    trouble.Text = problem;
                    trouble.IsVisible = true;
                    return false;
                }

                if (wanted != place.Name)
                {
                    _ = _viewModel.RenameFavoritePlaceAsync(place, wanted);
                }

                return true;
            }, IsMain: true),
            new CardChoice("Cancel", static () => { }),
        ], Extra: extra) { TypeInto = name });
    }

    private void AskRemove(FavoritePlace place) => _cards.Show(new PhoneCard(nameof(AskRemove), $"Remove {place.Name}?", place.LinkId == Guid.Empty ? "The landmark goes to the Trash." : "The landmark itself stays in your things.",
    [
        new CardChoice("Remove", () => _ = _viewModel.RemoveFavoritePlaceAsync(place), isMain: true),
        new CardChoice("Cancel", static () => { }),
    ]));
}
