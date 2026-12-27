using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels;

/// <summary>
/// Another account signs in without the viewer having been closed. The official viewer ends when its user signs out, so nothing
/// of the first account can be left there. Here the chats and windows stay for the same account, which is what one wants after
/// a lost connection, and go when it is another one: a private chat would be shown to, and answered by, the wrong person.
/// </summary>
public sealed partial class MainViewModel
{
    // Whose chats are on screen. Empty until the first sign-in.
    private Guid _chatsOf;

    /// <summary>The windows show the account before; the main window closes them.</summary>
    internal event EventHandler? AccountChanged;

    /// <summary>Called when a sign-in has worked and before anything of the new session is shown or read.</summary>
    private void NoteAccount(Guid account)
    {
        var before = _chatsOf;
        _chatsOf = account;
        if (before == Guid.Empty || before == account)
        {
            return;
        }

        var chats = Conversations.Count - 1;
        ForgetAccountState();
        DiagnosticsHub.Record("account", "Another account: the chats of the one before are closed.", new { chats });
        AccountChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ForgetAccountState()
    {
        // First the text box, or selecting another chat would keep its text as a draft
        SetInputWithoutTyping(string.Empty);
        _draftChangedAt = null;
        SelectedConversation = _nearbyConversation;
        foreach (var conversation in Conversations.Where(conversation => conversation != _nearbyConversation).ToArray())
        {
            // Not closed in the sense of the user: the list of open chats of that account stays as it is
            conversation.PropertyChanged -= OnConversationPropertyChanged;
            Conversations.Remove(conversation);
        }

        _nearbyConversation.StartOver();
        _closedChats.Clear();
        _groupChatSessionIds.Clear();
        _conferenceTitles.Clear();
        _sendingAgain.Clear();
        _pendingFriendshipOffers.Clear();
        _pendingInventoryOffers.Clear();
        _pendingTeleportOffers.Clear();
        _expectedItems.Clear();
        _removedObjects.Clear();
        _answeredInventoryOffers.Clear();
        _friendshipsEndedHere.Clear();
        _recentPeople.Clear();
        _visitors.Clear();
        lock (_rlvLogGate)
        {
            _rlvCommandLog.Clear();
            _rlvReplyLog.Clear();
        }

        SignedInAt = default;
        OnPropertyChanged(nameof(UnreadSummary));
        OnPropertyChanged(nameof(HasUnreadConversations));
        NextUnreadCommand.RaiseCanExecuteChanged();
        MarkAllReadCommand.RaiseCanExecuteChanged();
    }
}
