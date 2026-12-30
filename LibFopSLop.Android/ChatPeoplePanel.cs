using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Phone;

/// <summary>Who is in a group chat or conference; a tap tells what can be done with them.</summary>
internal sealed class ChatPeoplePanel : Decorator
{
    private const int MostShown = 100;

    private readonly MainViewModel _viewModel;
    private readonly CardStack _cards;
    private readonly ConversationViewModel _chat;
    private readonly PersonPages _pages;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 16) };
    private readonly TextBox _search = PhoneStyle.SearchBox("Find in this chat");
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(2) };
    private ChatParticipantViewModel[] _shown = [];
    private bool _isFilled;

    public ChatPeoplePanel(MainViewModel viewModel, CardStack cards, ConversationViewModel chat, PersonPages pages, Action close)
    {
        _viewModel = viewModel;
        _cards = cards;
        _chat = chat;
        _pages = pages;
        _search.TextChanged += (_, _) => Fill();
        _refresh.Tick += (_, _) => Fill();
        Child = PhoneStyle.PageOf(_search, close, new PageScroller { Content = _list });
        AttachedToVisualTree += (_, _) =>
        {
            Fill();
            _refresh.Start();
        };
        DetachedFromVisualTree += (_, _) => _refresh.Stop();
    }

    private void Fill()
    {
        var wanted = _search.Text?.Trim() ?? string.Empty;
        var people = _chat.Participants.Where(person => person.Name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        // Rows must not be changed for others under a finger
        if ((_isFilled && people.SequenceEqual(_shown)) || _list.Children.OfType<Button>().Any(static row => row.IsPressed))
        {
            return;
        }

        _isFilled = true;
        _shown = people;
        _list.Children.Clear();
        _list.Children.Add(PhoneStyle.Heading($"In {_chat.ShownTitle} ({people.Length})"));
        foreach (var person in people.Take(MostShown))
        {
            _list.Children.Add(RowOf(person));
        }

        var rest = people.Length == 0 ? "Nobody by that name." : people.Length > MostShown ? $"And {people.Length - MostShown} more. Type a name to find somebody." : string.Empty;
        if (rest.Length > 0)
        {
            var line = PhoneStyle.Text(rest, PhoneStyle.Quiet);
            line.Margin = new Thickness(16, 8);
            _list.Children.Add(line);
        }
    }

    private Button RowOf(ChatParticipantViewModel person)
    {
        var isSelf = person.AgentId == _viewModel.SelfId;
        var details = new[] { isSelf ? "You" : string.Empty, person.IsModerator ? "Moderator" : string.Empty, person.IsTextMuted ? "Text chat turned off" : string.Empty };
        var detail = string.Join(", ", details.Where(static part => part.Length > 0));
        var row = PhoneStyle.Row(null, person.Name, detail, () =>
        {
            if (isSelf)
            {
                _pages.OpenProfile(person.AgentId, person.Name);
            }
            else
            {
                _cards.Show(PersonMenu.For(_viewModel, person.AgentId, person.Name, _pages, detail));
            }
        });
        var picture = PersonMenu.Picture(person.Name.Length > 0 ? person.Name[..1].ToUpperInvariant() : "?", PhoneStyle.Raised, null);
        DockPanel.SetDock(picture, Dock.Left);
        ((DockPanel)row.Content!).Children.Insert(0, picture);
        return row;
    }
}
