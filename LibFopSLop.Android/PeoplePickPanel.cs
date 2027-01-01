using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Phone;

/// <summary>One more way on, above the people.</summary>
internal sealed record PickDetour(Geometry Icon, string Title, string Detail, Action Pressed);

/// <summary>Chooses people for something: one with a tap, several with check marks and a button that says what comes of it.</summary>
internal sealed class PeoplePickPanel : Decorator, IGoesBack, IReleasable
{
    private const int MostInSection = 10;
    private static readonly string[] s_order = [ResidentPickerEntry.OnlineFriend, ResidentPickerEntry.IsRecent, ResidentPickerEntry.IsNearby, ResidentPickerEntry.OfflineFriend];

    private readonly MainViewModel _viewModel;
    private readonly ResidentPickerViewModel _picker;
    private readonly Action<ResidentPickerResult?> _done;
    private readonly PickDetour? _detour;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 16) };
    private readonly TextBox _search = PhoneStyle.SearchBox("Find a person");
    private readonly TextBlock _chosen = PhoneStyle.Text(brush: PhoneStyle.Quiet, size: 14);
    private readonly StackPanel _accept = new() { Spacing = 8, Margin = new Thickness(16, 8, 16, 12), IsVisible = false };
    private readonly HashSet<string> _opened = [];
    private string _searchedFor = string.Empty;

    public PeoplePickPanel(MainViewModel viewModel, ResidentPickerViewModel picker, Action close, Action<ResidentPickerResult?> done, PickDetour? detour = null)
    {
        _viewModel = viewModel;
        _picker = picker;
        _done = done;
        _detour = detour;
        _search.Margin = new Thickness(16, 0, 16, 8);
        _search.TextChanged += (_, _) =>
        {
            _searchedFor = string.Empty;
            _opened.Clear();
            picker.Query = _search.Text ?? string.Empty;
            Fill();
        };
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _ = SearchAsync();
            }
        };
        _chosen.MaxLines = 2;
        _chosen.TextTrimming = TextTrimming.CharacterEllipsis;
        _accept.Children.Add(_chosen);
        _accept.Children.Add(PhoneStyle.Button(picker.Request.AcceptLabel, () => done(picker.Result), isMain: true));
        var content = new DockPanel();
        DockPanel.SetDock(_search, Dock.Top);
        DockPanel.SetDock(_accept, Dock.Bottom);
        content.Children.Add(_search);
        content.Children.Add(_accept);
        content.Children.Add(new PageScroller { Content = _list });
        Child = PhoneStyle.PageOf(picker.Request.Title, close, content);
        Fill();
    }

    private bool IsForOne => _picker.Request.Maximum == 1;

    private string Wanted => _picker.Query.Trim();

    /// <summary>Closed without an answer; after one it says nothing new.</summary>
    public void Release() => _done(null);

    /// <summary>Back leaves the search first.</summary>
    public bool GoBack()
    {
        if (string.IsNullOrEmpty(_search.Text))
        {
            return false;
        }

        _search.Text = string.Empty;
        return true;
    }

    private void Fill()
    {
        _list.Children.Clear();
        if (Wanted.Length == 0)
        {
            if (_picker.Request.Hint.Length > 0)
            {
                _list.Children.Add(Line(_picker.Request.Hint));
            }

            if (_detour is { } detour)
            {
                _list.Children.Add(PhoneStyle.Row(detour.Icon, detour.Title, detour.Detail, detour.Pressed));
            }
        }

        foreach (var section in _picker.Rows.GroupBy(static row => row.Detail).OrderBy(static section => Array.IndexOf(s_order, section.Key) is var place && place < 0 ? s_order.Length : place))
        {
            _list.Children.Add(PhoneStyle.Heading(HeadingOf(section.Key)));
            var count = section.Count();
            var isShort = _opened.Contains(section.Key) == false && count > MostInSection + 1;
            foreach (var row in isShort ? section.Take(MostInSection) : section)
            {
                _list.Children.Add(RowOf(row));
            }

            if (isShort)
            {
                _list.Children.Add(PhoneStyle.Row(PhoneIcons.Down, $"Show all {count}", string.Empty, () =>
                {
                    _opened.Add(section.Key);
                    Fill();
                }));
            }
        }

        if (Wanted.Length > 0 && _searchedFor != Wanted)
        {
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Search, $"Search for \"{Wanted}\"", "People in all of Second Life", () => _ = SearchAsync()));
        }
        else if (Wanted.Length > 0 && (_picker.Rows.Count == 0 || _picker.IsSearching))
        {
            _list.Children.Add(Line(_picker.Status));
        }
        else if (_picker.Rows.Count == 0)
        {
            _list.Children.Add(Line("No friends, and nobody else is here. Type a name to find somebody."));
        }
    }

    private static string HeadingOf(string detail) => detail switch
    {
        ResidentPickerEntry.OnlineFriend => "Friends online",
        ResidentPickerEntry.OfflineFriend => "Friends offline",
        ResidentPickerEntry.IsNearby or ResidentPickerEntry.IsRecent => detail,
        _ => "People in all of Second Life",
    };

    /// <summary>Among all residents, when asked for: each search goes to the grid.</summary>
    private async Task SearchAsync()
    {
        if (_picker.CanSearch == false)
        {
            return;
        }

        // Takes the keyboard away from over what is found
        TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
        var wanted = _searchedFor = Wanted;
        var searching = _picker.SearchAsync(_viewModel.SessionToken);
        Fill();
        await searching.ConfigureAwait(true);
        if (wanted == Wanted)
        {
            Fill();
        }
    }

    private Button RowOf(ResidentPickerRow person)
    {
        var mark = new Decorator { VerticalAlignment = VerticalAlignment.Center };
        Button? row = null;
        row = PhoneStyle.Row(null, person.Name, string.Empty, () =>
        {
            person.IsChosen = person.IsChosen == false;
            if (IsForOne)
            {
                _done(_picker.Result);
                return;
            }

            Mark();
            _chosen.Text = _picker.ChosenText;
            _accept.IsVisible = _picker.CanAccept;
        }, IsForOne ? null : mark).InTwoLines();
        row.MinHeight = 56;
        var picture = PersonMenu.Picture(person.Name.Length > 0 ? person.Name[..1].ToUpperInvariant() : "?", PhoneStyle.Raised, PictureOf(person.Entry.AgentId));
        DockPanel.SetDock(picture, Dock.Left);
        ((DockPanel)row.Content!).Children.Insert(0, picture);
        if (IsForOne == false)
        {
            Mark();
        }

        return row;

        void Mark()
        {
            mark.Child = person.IsChosen
                ? new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = PhoneStyle.Accent, Child = PhoneIcons.Draw(PhoneIcons.Check, 16, PhoneStyle.OnAccent) }
                : PhoneIcons.Draw(PhoneIcons.NotChosen, brush: PhoneStyle.Quiet);
            AutomationProperties.SetName(row!, $"{person.Name}, {(person.IsChosen ? "chosen" : "not chosen")}");
        }
    }

    // Only what is there already: nobody stays long on this page
    private Bitmap? PictureOf(Guid id) =>
        _viewModel.Friends.FirstOrDefault(friend => friend.AgentId == id)?.AvatarImage ?? _viewModel.NearbyAvatars.FirstOrDefault(person => person.AgentId == id)?.AvatarImage;

    private static TextBlock Line(string text)
    {
        var line = PhoneStyle.Text(text, PhoneStyle.Quiet);
        line.Margin = new Thickness(16, 8);
        return line;
    }
}
