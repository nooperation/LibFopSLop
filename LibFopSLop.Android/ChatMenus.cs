using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Phone;

/// <summary>What can be done with a whole chat, the same from the list and from its title.</summary>
internal sealed class ChatMenus(MainViewModel viewModel, CardStack cards, Action<ConversationViewModel> openPeople, Action<Guid, string> openGroup, Action openNearby, Action<ConversationViewModel> addPeople)
{
    /// <summary>A group was made quiet, or is not any more.</summary>
    public event Action? QuietChanged;

    public bool IsQuiet(ConversationViewModel chat) => chat.Kind == ConversationKind.Group && viewModel.IsGroupQuiet(chat.TargetId);

    /// <param name="find">Looks for words in the chat; only where the chat is on the screen.</param>
    public void Show(ConversationViewModel chat, Action? find = null)
    {
        var choices = new List<CardChoice>();
        if (find is not null)
        {
            choices.Add(FindIn(find));
        }

        if (chat.Kind == ConversationKind.Nearby)
        {
            choices.Add(new CardChoice("Who is near you", openNearby) { Icon = PhoneIcons.People });
            cards.Show(new PhoneCard(chat, chat.ShownTitle, "Everybody near you reads what is said here.", choices) { IsMenu = true });
            return;
        }

        if (chat.HasParticipants)
        {
            choices.Add(new CardChoice($"Who is here ({chat.ParticipantCount})", () => openPeople(chat)) { Icon = PhoneIcons.People });
        }

        if (chat.CanAddPeople)
        {
            choices.Add(new CardChoice(chat.Kind == ConversationKind.Direct ? "Start a chat with more people" : "Add people", () => addPeople(chat)) { Icon = PhoneIcons.AddPerson });
        }

        if (chat.Kind == ConversationKind.Group)
        {
            choices.Add(new CardChoice("About the group", () => openGroup(chat.TargetId, chat.Title)) { Icon = PhoneIcons.About });
            choices.Add(IsQuiet(chat)
                ? new CardChoice("Tell me about new messages again", () => SetQuiet(chat, false)) { Icon = PhoneIcons.Bell }
                : new CardChoice("Make it quiet", () => AskHowLong(chat)) { Icon = PhoneIcons.Quiet });
        }

        choices.Add(new CardChoice(chat.IsPinned ? "Do not keep at the top" : "Keep at the top", () => viewModel.SetChatPinned(chat, chat.IsPinned == false)) { Icon = PhoneIcons.Star });
        if (chat.HasUnread)
        {
            choices.Add(new CardChoice("Mark as read", chat.MarkRead) { Icon = PhoneIcons.Eye });
        }

        choices.Add(new CardChoice(chat.Kind == ConversationKind.Direct ? "Close the chat" : "Leave the chat", () => viewModel.CloseOrLeave(chat)) { Icon = PhoneIcons.Close, IsGrave = true });
        cards.Show(new PhoneCard(chat, chat.ShownTitle, chat.KindDescription, choices) { IsMenu = true });
    }

    public static CardChoice FindIn(Action find) => new("Find in this chat", find) { Icon = PhoneIcons.Search };

    private void AskHowLong(ConversationViewModel chat)
    {
        var choices = MainViewModel.GroupPauses
            .Select(pause => new CardChoice($"For {pause.Label}", () =>
            {
                viewModel.PauseGroup(chat.TargetId, chat.Title, pause.Length);
                QuietChanged?.Invoke();
            }) { Icon = PhoneIcons.Clock })
            .Append(new CardChoice("Until I change it", () => SetQuiet(chat, true)) { Icon = PhoneIcons.Quiet })
            .ToArray();
        cards.Show(new PhoneCard(chat, $"Make {chat.ShownTitle} quiet", "You stay in the group and can read the chat at any time. New messages are not announced or counted.", choices) { IsMenu = true });
    }

    private void SetQuiet(ConversationViewModel chat, bool isQuiet)
    {
        viewModel.SetGroupQuiet(chat.TargetId, chat.Title, isQuiet);
        QuietChanged?.Invoke();
    }
}
