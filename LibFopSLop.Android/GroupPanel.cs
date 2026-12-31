using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Phone;

/// <summary>What a group is, and the way into it or out of it.</summary>
internal sealed class GroupPanel : Decorator
{
    private readonly MainViewModel _viewModel;
    private readonly PersonPages _pages;
    private readonly PlacePages _places;
    private readonly Action<GroupViewModel> _openChat;
    private readonly Action<Guid, string> _openNotices;
    private readonly Guid _id;
    private readonly string _name;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 24) };
    private GroupProfile? _profile;
    private Bitmap? _picture;
    private string _founder = string.Empty;
    private string _trouble = string.Empty;
    private bool _isBusy;

    public GroupPanel(MainViewModel viewModel, Guid id, string name, PersonPages pages, PlacePages places, Action<GroupViewModel> openChat, Action<Guid, string> openNotices, Action close)
    {
        _viewModel = viewModel;
        _id = id;
        _name = name;
        _pages = pages;
        _places = places;
        _openChat = openChat;
        _openNotices = openNotices;
        Child = PhoneStyle.PageOf("Group", close, new PageScroller { Content = _list });
        // Joining and leaving show here as soon as the grid tells of them
        AttachedToVisualTree += (_, _) =>
        {
            viewModel.Groups.CollectionChanged += OnGroupsChanged;
            Fill();
        };
        DetachedFromVisualTree += (_, _) => viewModel.Groups.CollectionChanged -= OnGroupsChanged;
        _ = LoadAsync();
    }

    private GroupViewModel? Mine => _viewModel.Groups.FirstOrDefault(group => group.GroupId == _id);

    private void OnGroupsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => Fill();

    private async Task LoadAsync()
    {
        if (_viewModel.Client is not { } client)
        {
            return;
        }

        _trouble = string.Empty;
        Fill();
        try
        {
            _profile = await client.Groups.GetProfileAsync(_id, _viewModel.SessionToken).ConfigureAwait(true);
            Fill();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            _trouble = ErrorText.Describe(exception);
            Fill();
            return;
        }

        try
        {
            _picture = await _viewModel.Textures.GetTextureAsync(client, _profile.Settings.InsigniaId, _viewModel.SessionToken).ConfigureAwait(true);
            if (_profile.FounderId != Guid.Empty)
            {
                _founder = (await client.Names.ResolveAgentNameAsync(_profile.FounderId, _viewModel.SessionToken).ConfigureAwait(true)).FullName;
            }
        }
        catch (Exception)
        {
            // The page is of use without them
        }

        Fill();
    }

    private void Fill()
    {
        _list.Children.Clear();
        var mine = Mine;
        // The small one of the list until the page's own is there, which has the id to open it
        var picture = _picture is null
            ? PersonMenu.Picture(_name.Length > 0 ? _name[..1].ToUpperInvariant() : "?", PhoneStyle.Accent, mine?.Insignia, PersonMenu.HeadSize)
            : PersonMenu.HeadPicture(_name, _picture, () => _pages.OpenPicture(_profile?.Settings.InsigniaId ?? Guid.Empty, _name));
        DockPanel.SetDock(picture, Dock.Left);
        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(PhoneStyle.Text(_name, size: 20, isBold: true));
        var members = _profile is null ? string.Empty : _profile.MemberCount == 1 ? "1 member" : $"{_profile.MemberCount:N0} members";
        string[] facts = [members, mine is null ? string.Empty : "You are in it"];
        texts.Children.Add(PhoneStyle.Text(string.Join(" \u00b7 ", facts.Where(static fact => fact.Length > 0)), PhoneStyle.Quiet, 14));
        var head = new DockPanel { HorizontalSpacing = 16, Margin = new Thickness(16, 8, 16, 16) };
        head.Children.Add(picture);
        head.Children.Add(texts);
        _list.Children.Add(head);

        if (mine is not null)
        {
            Wide(PhoneStyle.Button("Open the chat", () => _openChat(mine), isMain: true));
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Notice, "Notices", "What the group announced in the last two weeks", () => _openNotices(_id, _name)));
        }
        else if (_profile is { Settings: { OpenEnrollment: true } settings })
        {
            var join = PhoneStyle.Button(settings.EnrollmentFee > 0 ? $"Join for L${settings.EnrollmentFee:N0}" : "Join", () => _ = JoinAsync(settings.EnrollmentFee), isMain: true);
            join.IsEnabled = _isBusy == false;
            Wide(join);
        }

        if (_trouble.Length > 0)
        {
            Add(PhoneStyle.Text(_trouble, PhoneStyle.Trouble));
        }

        if (_profile is null)
        {
            if (_trouble.Length > 0)
            {
                _list.Children.Add(PhoneStyle.Row(PhoneIcons.People, "Try again", string.Empty, () => _ = LoadAsync()));
            }
            else
            {
                Add(PhoneStyle.Text("Loading\u2026", PhoneStyle.Quiet));
            }

            return;
        }

        if (mine is null && _profile.Settings.OpenEnrollment == false)
        {
            Add(PhoneStyle.Text("Only by invitation: ask someone in the group.", PhoneStyle.Quiet));
        }

        _list.Children.Add(PhoneStyle.Heading("About"));
        LinkedText.AddPart(_list, _profile.Settings.Charter.Trim() is { Length: > 0 } charter ? charter : "The group has written nothing about itself.", _viewModel, _places);
        if (_founder.Length > 0)
        {
            _list.Children.Add(PhoneStyle.Heading("Founded by"));
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Person, _founder, string.Empty, () => _pages.OpenProfile(_profile.FounderId, _founder)));
        }

        if (mine is not null)
        {
            // The view model asks before it leaves
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.SignOut, "Leave the group", string.Empty, () => _ = _viewModel.LeaveGroupAsync(mine), brush: PhoneStyle.Trouble));
        }
    }

    private async Task JoinAsync(int fee)
    {
        _isBusy = true;
        _trouble = string.Empty;
        Fill();
        try
        {
            await _viewModel.JoinGroupAsync(_id, _name, fee).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            _trouble = ErrorText.Describe(exception);
        }
        finally
        {
            _isBusy = false;
            Fill();
        }
    }

    private void Wide(Button button)
    {
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.Margin = new Thickness(16, 0, 16, 8);
        _list.Children.Add(button);
    }

    private void Add(TextBlock text)
    {
        text.Margin = new Thickness(16, 4, 16, 8);
        _list.Children.Add(text);
    }
}
