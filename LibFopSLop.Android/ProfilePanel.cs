using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol;

namespace LibFopSLop.Phone;

/// <summary>Where a resident's name leads to: the chat with them, their voice, and who they are.</summary>
/// <param name="OpenPick">One of the places in somebody's profile: whose, which, and what it is called.</param>
/// <param name="OpenVoice">The page of the voice the user is in.</param>
/// <param name="OpenVoiceOf">How loud one of those in it is heard.</param>
internal sealed record PersonPages(Action<Guid, string> OpenChat, Action<Guid, string> OpenProfile, Action<Guid, string> OpenGroup, Action<Guid, string> Give, Action<Guid, string> OpenPicture, Action<Guid, Guid, string> OpenPick,
    PhoneVoice Voice, Action OpenVoice, Action<Guid, string> OpenVoiceOf, Action<Guid, string> ShowOnMap);

/// <summary>Who somebody is, as they tell it themselves. The own texts can be written here, and notes about others.</summary>
internal sealed class ProfilePanel : Decorator, IReleasable
{
    private const int RowsAtFirst = 5;

    // panel_profile_secondlife.xml:541
    private const int LongestText = 65000;

    private readonly MainViewModel _viewModel;
    private readonly CardStack _cards;
    private readonly PersonPages _pages;
    private readonly PlacePages _places;
    private readonly ProfileViewModel _profile;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 24) };
    // Left without saving, by Back for example: it is there again the next time
    private readonly Dictionary<ResidentProfileField, string> _drafts = [];
    private bool _isWaiting;
    private readonly HashSet<string> _openSections = [];
    private readonly Dictionary<Guid, Bitmap?> _groupPictures = [];
    private readonly List<(Guid Picture, Border Round)> _groupRounds = [];
    private readonly CancellationTokenSource _closed;
    private readonly PickWriter _writer;
    private bool _isLoadingPictures;
    private readonly List<Action> _rights = [];
    private FriendViewModel? _friend;
    private Button? _mapRow;

    public ProfilePanel(MainViewModel viewModel, CardStack cards, Guid id, string name, PersonPages pages, PlacePages places, Action close)
    {
        _viewModel = viewModel;
        _cards = cards;
        _pages = pages;
        _places = places;
        _writer = new PickWriter(viewModel, cards);
        _closed = CancellationTokenSource.CreateLinkedTokenSource(viewModel.SessionToken);
        _profile = new ProfileViewModel(viewModel, id, name);
        Child = PhoneStyle.PageOf("Profile", close, new PageScroller { Content = _list });
        _profile.PropertyChanged += OnChanged;
        _profile.ProfileGroups.CollectionChanged += OnListChanged;
        _profile.ProfilePicks.CollectionChanged += OnListChanged;
        viewModel.OwnPickChanged += OnPickChanged;
        Fill();
        _ = _profile.LoadAsync();
    }

    /// <summary>The page is closed for good, not only covered by another one.</summary>
    public void Release()
    {
        _profile.PropertyChanged -= OnChanged;
        _profile.ProfileGroups.CollectionChanged -= OnListChanged;
        _profile.ProfilePicks.CollectionChanged -= OnListChanged;
        _viewModel.OwnPickChanged -= OnPickChanged;
        Follow(null);
        _closed.Cancel();
        _closed.Dispose();
        _profile.Detach();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => FillSoon();

    private void OnListChanged(object? sender, NotifyCollectionChangedEventArgs e) => FillSoon();

    private void OnPickChanged(Guid id, string? name)
    {
        if (_profile.IsSelf == false)
        {
            return;
        }

        var known = _profile.ProfilePicks.FirstOrDefault(pick => pick.PickId == id);
        if (name is null)
        {
            if (known is not null)
            {
                _profile.ProfilePicks.Remove(known);
            }
        }
        else if (known is null)
        {
            _profile.ProfilePicks.Add(new ProfilePickItemViewModel(id, name));
        }
        else
        {
            known.ApplyName(name);
            FillSoon();
        }
    }

    /// <summary>Once for all that comes together.</summary>
    private void FillSoon()
    {
        if (_isWaiting)
        {
            return;
        }

        _isWaiting = true;
        Dispatcher.UIThread.Post(() =>
        {
            _isWaiting = false;
            Fill();
        }, DispatcherPriority.Background);
    }

    private void Fill()
    {
        _list.Children.Clear();
        _groupRounds.Clear();
        var name = _profile.DisplayName;
        var picture = PersonMenu.HeadPicture(name, _profile.AvatarImage, () => _pages.OpenPicture(_profile.AvatarImageAssetId, name));
        DockPanel.SetDock(picture, Dock.Left);
        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(PhoneStyle.Text(name, size: 20, isBold: true));
        // Whether others are online is told for some friends only
        string[] facts = [_profile.Online, _profile.IsFriend ? "Friend" : string.Empty];
        if (_profile.IsOtherResident && string.Join(" · ", facts.Where(static fact => fact.Length > 0)) is { Length: > 0 } status)
        {
            texts.Children.Add(PhoneStyle.Text(status, PhoneStyle.Quiet, 14));
        }

        var head = new DockPanel { HorizontalSpacing = 16, Margin = new Thickness(16, 8, 16, 16) };
        head.Children.Add(picture);
        head.Children.Add(texts);
        _list.Children.Add(head);

        if (_profile.IsOtherResident)
        {
            var actions = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*"), Margin = new Thickness(16, 0, 16, 8) };
            actions.Children.Add(PhoneStyle.Button("Message", () => _pages.OpenChat(_profile.AgentId, _profile.DisplayName), isMain: true));
            var more = PhoneStyle.Button("More", () => _cards.Show(PersonMenu.For(_viewModel, _profile.AgentId, _profile.DisplayName, _pages, place: PersonMenuPlace.Profile)));
            Grid.SetColumn(more, 2);
            actions.Children.Add(more);
            _list.Children.Add(actions);
        }

        if (_profile.HasError)
        {
            Add(PhoneStyle.Text(_profile.ErrorMessage, PhoneStyle.Trouble));
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Person, "Try again", string.Empty, () => _ = _profile.LoadAsync()));
            return;
        }

        if (_profile.IsLoading)
        {
            Add(PhoneStyle.Text("Loading…", PhoneStyle.Quiet));
            return;
        }

        if (_profile.IsSelf)
        {
            Written("About", _profile.About, "You have written nothing about yourself yet.", ResidentProfileField.SecondLifeDescription);
        }
        else
        {
            Section("About", _profile.About.Trim() is { Length: > 0 } about ? about : "They have written nothing about themselves.");
        }

        // The month is enough to tell a newcomer from an old hand; the day would be read the wrong way round by half the world
        Section("In Second Life since", _profile.MemberSinceDay is { } day
            ? $"{day.ToString("Y", CultureInfo.CurrentCulture)}, {AccountAge.Text(day, DateOnly.FromDateTime(TrueTime.UtcNow.UtcDateTime))}"
            : _profile.MemberSince);
        if (_profile.HasPartner)
        {
            _list.Children.Add(PhoneStyle.Heading("Partner"));
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Person, _profile.PartnerName, string.Empty, () => _pages.OpenProfile(_profile.PartnerId, _profile.PartnerName)));
        }

        if (_profile.IsSelf)
        {
            Written("Real life", _profile.FirstLifeAbout, "Nothing yet. Others see what you write here.", ResidentProfileField.FirstLifeDescription);
        }
        else
        {
            Section("Real life", _profile.FirstLifeAbout.Trim());
            Written("Your notes", _profile.Notes, "Nothing yet. Only you see what you write here.", ResidentProfileField.Notes);
            AddRights();
        }

        Rows("Picks", _profile.ProfilePicks, pick => PhoneStyle.Row(PhoneIcons.Place, pick.Name, string.Empty, () => _pages.OpenPick(_profile.AgentId, pick.PickId, pick.Name)));
        AddPickRow();
        Rows("Groups", _profile.ProfileGroups, GroupRow);
        _ = LoadGroupPicturesAsync();
    }

    /// <summary>What a friend may see and do.</summary>
    private void AddRights()
    {
        Follow(_viewModel.FindFriend(_profile.AgentId));
        _rights.Clear();
        if (_friend is not { } friend)
        {
            return;
        }

        _list.Children.Add(PhoneStyle.Heading("As your friend, they may"));
        AddRight("See when you are online", string.Empty, () => friend.CanSeeOnline, isOn => friend.CanSeeOnline = isOn);
        _mapRow = AddRight("See where you are", "On the map, while you are online", () => friend.CanSeeMap, isOn => friend.CanSeeMap = isOn);
        AddRight("Edit your objects", "Also delete or take them", () => friend.CanModifyObjects, isOn => friend.CanModifyObjects = isOn);
        UpdateRights();
    }

    private Button AddRight(string title, string detail, Func<bool> read, Action<bool> set)
    {
        var (row, update) = PhoneStyle.SwitchRow(title, detail, read, set);
        _rights.Add(update);
        _list.Children.Add(row);
        return row;
    }

    private void Follow(FriendViewModel? friend)
    {
        if (_friend == friend)
        {
            return;
        }

        if (_friend is not null)
        {
            _friend.PropertyChanged -= OnFriendChanged;
        }

        _friend = friend;
        if (friend is not null)
        {
            friend.PropertyChanged += OnFriendChanged;
        }
    }

    private void OnFriendChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FriendViewModel.RightsText) or nameof(FriendViewModel.CanModifyObjects))
        {
            UpdateRights();
        }
    }

    /// <summary>In place, so that the switches are seen to move: one right can take another with it.</summary>
    private void UpdateRights()
    {
        foreach (var update in _rights)
        {
            update();
        }

        if (_mapRow is not null && _friend is not null)
        {
            _mapRow.IsEnabled = _friend.CanChangeMap;
        }
    }

    /// <summary>The own picks begin with the place one is at, as nearly everybody makes them.</summary>
    private void AddPickRow()
    {
        if (_profile.IsSelf == false || _viewModel.PickPlaceHere() is not { } here)
        {
            return;
        }

        if (_profile.ProfilePicks.Count == 0)
        {
            _list.Children.Add(PhoneStyle.Heading("Picks"));
        }

        if (_viewModel.HasRoomForPick(_profile.ProfilePicks.Count) == false)
        {
            Add(PhoneStyle.Text("You have as many picks as your account may have.", PhoneStyle.Quiet, 14));
            return;
        }

        _list.Children.Add(PhoneStyle.Row(PhoneIcons.Plus, "Recommend this place", here.Name, () =>
        {
            // One may have gone on since the page was opened
            if (_viewModel.PickPlaceHere() is { } place)
            {
                _writer.New(place);
            }
        }));
    }

    /// <summary>The first few; all of them can be more than the rest of the page.</summary>
    private void Rows<T>(string heading, IReadOnlyList<T> all, Func<T, Button> rowOf)
    {
        if (all.Count == 0)
        {
            return;
        }

        _list.Children.Add(PhoneStyle.Heading($"{heading} ({all.Count})"));
        var isShort = _openSections.Contains(heading) == false && all.Count > RowsAtFirst + 1;
        foreach (var one in isShort ? all.Take(RowsAtFirst) : all)
        {
            _list.Children.Add(rowOf(one));
        }

        if (isShort)
        {
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Down, $"Show all {all.Count}", string.Empty, () =>
            {
                _openSections.Add(heading);
                Fill();
            }));
        }
    }

    private Button GroupRow(ProfileGroupItemViewModel group)
    {
        var row = PhoneStyle.Row(null, group.Name, string.Empty, () => _pages.OpenGroup(group.GroupId, group.Name));
        var round = PersonMenu.Picture(group.Name.Length > 0 ? group.Name[..1].ToUpperInvariant() : "?", PhoneStyle.Raised, _groupPictures.GetValueOrDefault(group.InsigniaId));
        DockPanel.SetDock(round, Dock.Left);
        ((DockPanel)row.Content!).Children.Insert(0, round);
        _groupRounds.Add((group.InsigniaId, round));
        return row;
    }

    /// <summary>One after the other, and only of the rows that are there: nobody waits for them.</summary>
    private async Task LoadGroupPicturesAsync()
    {
        if (_isLoadingPictures || _viewModel.Client is not { } client)
        {
            return;
        }

        _isLoadingPictures = true;
        try
        {
            while (_closed.IsCancellationRequested == false
                && _groupRounds.FirstOrDefault(row => row.Picture != Guid.Empty && _groupPictures.ContainsKey(row.Picture) == false) is { Round: not null } next)
            {
                // Asked for once, also when it does not come
                _groupPictures[next.Picture] = null;
                try
                {
                    _groupPictures[next.Picture] = await _viewModel.Textures.GetTextureAsync(client, next.Picture, _closed.Token, TextureImageService.RowDimension).ConfigureAwait(true);
                }
                catch (Exception)
                {
                    // The letter stays
                }

                if (_groupPictures[next.Picture] is { } picture)
                {
                    // The rows may have been made again meanwhile
                    foreach (var (_, round) in _groupRounds.Where(row => row.Picture == next.Picture))
                    {
                        PersonMenu.Fill(round, picture);
                    }
                }
            }
        }
        finally
        {
            _isLoadingPictures = false;
        }
    }

    private void Section(string heading, string text)
    {
        if (text.Length > 0)
        {
            _list.Children.Add(PhoneStyle.Heading(heading));
            LinkedText.AddPart(_list, text, _viewModel, _places);
        }
    }

    /// <summary>A text the user can write: all of it is tapped, the pen tells so.</summary>
    private void Written(string heading, string text, string whenEmpty, ResidentProfileField field)
    {
        text = text.Trim();
        _list.Children.Add(PhoneStyle.Heading(heading));
        var words = PhoneStyle.Text(text.Length > 0 ? text : whenEmpty, text.Length > 0 ? null : PhoneStyle.Quiet);
        var row = PhoneStyle.Row(null, heading, string.Empty, () => Write(heading, text, field), PhoneIcons.Draw(PhoneIcons.Edit, brush: PhoneStyle.Quiet));
        if (row.Content is DockPanel content)
        {
            content.Children.RemoveAt(content.Children.Count - 1);
            content.Children.Add(words);
            words.VerticalAlignment = VerticalAlignment.Center;
        }

        AutomationProperties.SetName(row, $"Edit {heading}, {words.Text}");
        _list.Children.Add(row);
    }

    private void Write(string heading, string text, ResidentProfileField field)
    {
        var box = PhoneStyle.Box(heading);
        box.AcceptsReturn = true;
        box.TextWrapping = TextWrapping.Wrap;
        box.VerticalContentAlignment = VerticalAlignment.Top;
        box.MinHeight = 120;
        box.MaxHeight = 220;
        box.MaxLength = LongestText;
        TextInputOptions.SetMultiline(box, true);
        TextInputOptions.SetReturnKeyType(box, TextInputReturnKeyType.Return);
        TextInputOptions.SetAutoCapitalization(box, true);
        box.Text = _drafts.GetValueOrDefault(field, text);
        box.CaretIndex = box.Text.Length;
        var trouble = PhoneStyle.Text(size: 14);
        trouble.IsVisible = false;
        var extra = new StackPanel { Spacing = 8 };
        extra.Children.Add(box);
        extra.Children.Add(trouble);
        AutomationProperties.SetLiveSetting(trouble, AutomationLiveSetting.Polite);
        var isSaving = false;
        var isLeft = false;
        _cards.Show(new PhoneCard(box, heading, field == ResidentProfileField.Notes ? "Only you see this." : "Everybody can read this.",
        [
            new CardChoice("Save", () =>
            {
                if (isSaving == false)
                {
                    _ = SaveAsync();
                }

                return false;
            }, IsMain: true),
            new CardChoice("Cancel", () => { _drafts.Remove(field); }),
        ], Dismissed: () =>
        {
            isLeft = true;
            _drafts[field] = box.Text ?? string.Empty;
        }, Extra: extra) { TypeInto = box });

        async Task SaveAsync()
        {
            isSaving = true;
            box.IsReadOnly = true;
            Tell("Saving…", PhoneStyle.Quiet);
            // Kept as a draft too: the card can be left while the grid is asked
            var written = _drafts[field] = box.Text?.Trim() ?? string.Empty;
            var problem = await _profile.SaveTextAsync(field, written).ConfigureAwait(true);
            isSaving = false;
            box.IsReadOnly = false;
            if (problem.Length > 0)
            {
                if (isLeft)
                {
                    _viewModel.Announcer.Announce(problem, AnnouncementPriority.Assertive);
                }

                Tell(problem, PhoneStyle.Trouble);
                return;
            }

            _drafts.Remove(field);
            _viewModel.Announcer.Announce("Saved.", AnnouncementPriority.Polite);
            _cards.Remove(box);
        }

        void Tell(string what, IBrush brush)
        {
            trouble.Text = what;
            trouble.Foreground = brush;
            trouble.IsVisible = true;
        }
    }

    private void Add(TextBlock text)
    {
        text.Margin = new Thickness(16, 4, 16, 8);
        _list.Children.Add(text);
    }
}
