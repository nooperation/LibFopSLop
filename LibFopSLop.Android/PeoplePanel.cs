using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>Who is near, which friends are online, and the groups; a tap tells what can be done with them.</summary>
internal sealed class PeoplePanel : Decorator, IGoesBack
{
    private const int MostNearby = 50;
    private const int MostAtFirst = 5;
    private const string OfflineFriends = "Friends offline";
    private const string Everyone = "People in all of Second Life";
    private const string OtherGroups = "Groups in all of Second Life";

    private readonly MainViewModel _viewModel;
    private readonly CardStack _cards;
    private readonly PersonPages _pages;
    private readonly Action<GroupViewModel> _openGroup;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 16) };
    private readonly TextBox _search = PhoneStyle.SearchBox("Find a person or group");
    private readonly DispatcherTimer _refresh;
    private readonly HashSet<Guid> _asked = [];
    private CancellationTokenSource? _pictures;
    private Entry[] _shown = [];
    private Entry[] _found = [];
    private string _foundFor = string.Empty;
    private string _foundText = string.Empty;
    private bool _showsAllFriends;
    private readonly HashSet<string> _opened = [];
    private string _state = string.Empty;

    public PeoplePanel(MainViewModel viewModel, CardStack cards, Action? close, PersonPages pages, Action<GroupViewModel> openGroup)
    {
        _viewModel = viewModel;
        _cards = cards;
        _pages = pages;
        _openGroup = openGroup;
        _search.TextChanged += (_, _) => Fill();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Wanted.Length > 0)
            {
                e.Handled = true;
                _ = SearchAsync();
            }
        };
        Child = PhoneStyle.PageOf(_search, close, new PageScroller { Content = _list });
        _refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _refresh.Tick += (_, _) => Fill();
        AttachedToVisualTree += (_, _) =>
        {
            _pictures = CancellationTokenSource.CreateLinkedTokenSource(viewModel.SessionToken);
            Fill();
            _refresh.Start();
            _ = viewModel.LoadFriendImagesAsync(viewModel.SessionToken);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _refresh.Stop();
            _pictures?.Cancel();
        };
    }

    private const string Searching = "Searching…";

    private sealed record Entry(string Section, Guid Id, string Name, string Detail, string Initial, Bitmap? Picture);

    private string Wanted => _search.Text?.Trim() ?? string.Empty;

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

    private void OfferVoice()
    {
        if (_pages.Voice.IsOn)
        {
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Headset, "Voice nearby", "Listen and talk", _pages.OpenVoice, PhoneIcons.Draw(PhoneIcons.Next, brush: PhoneStyle.Quiet)));
        }
    }

    private void Fill()
    {
        var wanted = Wanted;
        var nearby = _viewModel.NearbyAvatars
            .Where(person => person.AgentId != _viewModel.SelfId)
            .OrderBy(static person => person.Distance ?? double.MaxValue)
            .Take(MostNearby)
            .ToArray();
        LoadPictures(nearby);
        var entries = nearby.Select(static person => new Entry("Nearby", person.AgentId, person.DisplayName, Join(person.DistanceText, person.IsFriend ? "friend" : string.Empty, person.IsVoiceMuted ? "voice muted" : person.InVoice ? "in voice" : string.Empty), person.Initial, person.AvatarImage))
            .Concat(_viewModel.Friends.Where(friend => friend.Online || wanted.Length > 0 || _showsAllFriends).OrderByDescending(static friend => friend.Online).Select(friend => new Entry(wanted.Length > 0 ? "Friends" : friend.Online ? "Friends online" : OfflineFriends, friend.AgentId, friend.FormattedName, friend.StatusText, friend.Initial, friend.AvatarImage)))
            .Concat(_viewModel.Groups.Select(group => new Entry("Groups", group.GroupId, group.Name, Join(group.IsActive ? "Active group" : string.Empty, _viewModel.IsGroupQuiet(group.GroupId) ? "Quiet" : string.Empty), group.Initial, group.Insignia)))
            .Where(entry => entry.Name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase))
            .ToArray();
        if (wanted.Length > 0 && _foundFor == wanted)
        {
            entries = [.. entries, .. _found.Where(found => entries.Any(entry => entry.Id == found.Id) == false)];
        }

        var offline = _showsAllFriends || wanted.Length > 0 ? 0 : _viewModel.Friends.Count(static friend => friend.Online == false);
        // What stands between and under the people
        var state = $"{wanted}|{_foundFor == wanted}|{_foundText}|{offline}|{_opened.Count}|{_pages.Voice.IsOn}";
        // Rows must not be changed for others under a finger
        if ((_list.Children.Count > 0 && state == _state && entries.SequenceEqual(_shown)) || _list.Children.OfType<Button>().Any(static row => row.IsPressed))
        {
            return;
        }

        _shown = entries;
        _state = state;
        _list.Children.Clear();
        if (wanted.Length == 0 && nearby.Length == 0)
        {
            _list.Children.Add(PhoneStyle.Heading("Nearby"));
            OfferVoice();
            _list.Children.Add(Nothing("Nobody else is here."));
        }

        var isOfflineOffered = offline == 0;
        foreach (var section in entries.GroupBy(static entry => entry.Section))
        {
            if (section.Key == "Groups")
            {
                OfferOffline();
            }

            _list.Children.Add(PhoneStyle.Heading($"{section.Key} ({section.Count()})"));
            if (section.Key == "Nearby" && wanted.Length == 0)
            {
                OfferVoice();
            }

            var isShort = section.Key is Everyone or OtherGroups && _opened.Contains(section.Key) == false && section.Count() > MostAtFirst + 1;
            foreach (var entry in isShort ? section.Take(MostAtFirst) : section)
            {
                _list.Children.Add(RowOf(entry));
            }

            if (isShort)
            {
                _list.Children.Add(PhoneStyle.Row(PhoneIcons.Down, $"Show all {section.Count()}", string.Empty, () =>
                {
                    _opened.Add(section.Key);
                    Fill();
                }));
            }
        }

        OfferOffline();
        if (wanted.Length == 0)
        {
            return;
        }

        if (_foundFor == wanted)
        {
            if (_foundText.Length > 0)
            {
                _list.Children.Add(Nothing(_foundText));
            }
        }
        else
        {
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Search, $"Search for \"{wanted}\"", "People and groups in all of Second Life", () => _ = SearchAsync()));
        }

        void OfferOffline()
        {
            if (isOfflineOffered)
            {
                return;
            }

            isOfflineOffered = true;
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.People, $"{OfflineFriends} ({offline})", "They get messages when they are back", () =>
            {
                _showsAllFriends = true;
                Fill();
            }));
        }
    }

    /// <summary>Among all residents, when asked for: each search goes to the grid.</summary>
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
        _opened.Clear();
        Fill();
        var text = string.Empty;
        Entry[] found = [];
        try
        {
            var people = _viewModel.SearchResidentsForPickerAsync(wanted, _viewModel.SessionToken);
            var groups = wanted.Length < FoundPlace.ShortestText ? Task.FromResult<IReadOnlyList<DirectoryGroup>>([]) : _viewModel.FindGroupsAsync(wanted, _viewModel.SessionToken);
            try
            {
                await Task.WhenAll(people, groups).ConfigureAwait(true);
            }
            catch (Exception) when (_viewModel.SessionToken.IsCancellationRequested == false && (people.IsCompletedSuccessfully || groups.IsCompletedSuccessfully))
            {
                // One of the two is better than nothing
            }

            found = [.. (people.IsCompletedSuccessfully ? people.Result : []).Where(person => person.Id != _viewModel.SelfId).DistinctBy(static person => person.Id)
                .Select(static person => new Entry(Everyone, person.Id, person.Name, string.Empty, person.Name.Length > 0 ? person.Name[..1].ToUpperInvariant() : "?", null)),
                .. (groups.IsCompletedSuccessfully ? groups.Result : [])
                .Select(static group => new Entry(OtherGroups, group.GroupId, group.Name, group.Members == 1 ? "1 member" : $"{group.Members:N0} members", group.Name.Length > 0 ? group.Name[..1].ToUpperInvariant() : "?", null))];
            text = found.Length == 0 ? $"No person or group called \"{wanted}\" was found." : string.Empty;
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

    private Button RowOf(Entry entry)
    {
        var isGroup = entry.Section == "Groups";
        var row = PhoneStyle.Row(null, entry.Name, entry.Detail, () =>
        {
            if (entry.Section == OtherGroups)
            {
                _pages.OpenGroup(entry.Id, entry.Name);
            }
            else if (isGroup == false)
            {
                _cards.Show(PersonMenu.For(_viewModel, entry.Id, entry.Name, _pages, entry.Detail));
            }
            else if (_viewModel.Groups.FirstOrDefault(group => group.GroupId == entry.Id) is { } group)
            {
                _openGroup(group);
            }
        });
        var picture = PersonMenu.Picture(entry.Initial, PhoneStyle.Raised, entry.Picture);
        DockPanel.SetDock(picture, Dock.Left);
        ((DockPanel)row.Content!).Children.Insert(0, picture);
        return row;
    }

    private void LoadPictures(IEnumerable<RadarAvatarViewModel> people)
    {
        if (_viewModel.Client is not { } client || _pictures is not { IsCancellationRequested: false } pictures)
        {
            return;
        }

        var missing = people.Where(person => person.HasNoAvatarImage && _asked.Add(person.AgentId)).ToArray();
        if (missing.Length > 0)
        {
            _ = LoadAsync();
        }

        async Task LoadAsync()
        {
            // One after the other: nobody waits for them
            for (var index = 0; index < missing.Length; index++)
            {
                if (pictures.IsCancellationRequested)
                {
                    // The page may only be covered: the others are asked for when it is seen again
                    _asked.ExceptWith(missing.Skip(index).Select(static person => person.AgentId));
                    return;
                }

                // One that is broken off is not asked for again, so closing the page ends it only between two
                await missing[index].EnsureAvatarImageAsync(client, _viewModel.SessionToken).ConfigureAwait(true);
            }
        }
    }

    private static TextBlock Nothing(string text)
    {
        var line = PhoneStyle.Text(text, PhoneStyle.Quiet);
        line.Margin = new Thickness(16, 8);
        return line;
    }

    private static string Join(params string[] parts) => string.Join(", ", parts.Where(static part => part.Length > 0));
}
