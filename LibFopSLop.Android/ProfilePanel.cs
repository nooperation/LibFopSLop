using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Phone;

/// <summary>Where a resident's name leads to: the chat with them, their voice, and who they are.</summary>
/// <param name="OpenVoice">The page of the voice the user is in.</param>
/// <param name="OpenVoiceOf">How loud one of those in it is heard.</param>
internal sealed record PersonPages(Action<Guid, string> OpenChat, Action<Guid, string> OpenProfile, Action<Guid, string> OpenGroup, Action<Guid, string> Give, Action<Guid, string> OpenPicture,
    PhoneVoice Voice, Action OpenVoice, Action<Guid, string> OpenVoiceOf);

/// <summary>Who somebody is, as they tell it themselves. To read; it is written on the desktop.</summary>
internal sealed class ProfilePanel : Decorator, IReleasable
{
    private const int GroupsAtFirst = 5;

    private readonly MainViewModel _viewModel;
    private readonly CardStack _cards;
    private readonly PersonPages _pages;
    private readonly ProfileViewModel _profile;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 24) };
    private bool _isWaiting;
    private bool _showsAllGroups;

    public ProfilePanel(MainViewModel viewModel, CardStack cards, Guid id, string name, PersonPages pages, Action close)
    {
        _viewModel = viewModel;
        _cards = cards;
        _pages = pages;
        _profile = new ProfileViewModel(viewModel, id, name);
        Child = PhoneStyle.PageOf("Profile", close, new PageScroller { Content = _list });
        _profile.PropertyChanged += OnChanged;
        _profile.ProfileGroups.CollectionChanged += OnGroupsChanged;
        Fill();
        _ = _profile.LoadAsync();
    }

    /// <summary>The page is closed for good, not only covered by another one.</summary>
    public void Release()
    {
        _profile.PropertyChanged -= OnChanged;
        _profile.ProfileGroups.CollectionChanged -= OnGroupsChanged;
        _profile.Detach();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => FillSoon();

    private void OnGroupsChanged(object? sender, NotifyCollectionChangedEventArgs e) => FillSoon();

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

        Section("About", _profile.About.Trim() is { Length: > 0 } about ? about : _profile.IsSelf ? "You have written nothing about yourself yet." : "They have written nothing about themselves.");
        Section("In Second Life since", _profile.MemberSince);
        if (_profile.HasPartner)
        {
            _list.Children.Add(PhoneStyle.Heading("Partner"));
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Person, _profile.PartnerName, string.Empty, () => _pages.OpenProfile(_profile.PartnerId, _profile.PartnerName)));
        }

        Section("Real life", _profile.FirstLifeAbout.Trim());
        Section("Your notes, only for you", _profile.Notes.Trim());
        var groups = _profile.ProfileGroups;
        if (groups.Count > 0)
        {
            _list.Children.Add(PhoneStyle.Heading($"Groups ({groups.Count})"));
            var isShort = _showsAllGroups == false && groups.Count > GroupsAtFirst + 1;
            foreach (var group in isShort ? groups.Take(GroupsAtFirst) : groups)
            {
                _list.Children.Add(PhoneStyle.Row(PhoneIcons.People, group.Name, string.Empty, () => _pages.OpenGroup(group.GroupId, group.Name)));
            }

            if (isShort)
            {
                _list.Children.Add(PhoneStyle.Row(PhoneIcons.Down, $"Show all {groups.Count}", string.Empty, () =>
                {
                    _showsAllGroups = true;
                    Fill();
                }));
            }
        }
    }

    private void Section(string heading, string text)
    {
        if (text.Length > 0)
        {
            _list.Children.Add(PhoneStyle.Heading(heading));
            Add(PhoneStyle.Text(text));
        }
    }

    private void Add(TextBlock text)
    {
        text.Margin = new Thickness(16, 4, 16, 8);
        _list.Children.Add(text);
    }
}
