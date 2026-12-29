using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// "Name is online" (FriendOnlineOffline with ChatOnlineNotification, llcallingcard.cpp:700-787): a line in nearby chat and
    /// one in the open conversation with that friend. The official viewer shows a passing note instead of the first.
    /// </summary>
    public sealed partial class MainViewModel
    {
        // More at once than this, as after signing in, becomes one line with a count
        private const int NamedFriends = 8;

        private void SayFriendPresence(IReadOnlyList<FriendViewModel> friends, bool online)
        {
            friends = friends.Where(friend => PeopleLists.IsWatched(_settings.PeopleLists, _settings.FriendNoticeList, friend.AgentId)).ToArray();
            if (_settings.FriendOnlineNotices == false || friends.Count == 0)
            {
                return;
            }

            var status = online ? "online" : "offline";
            var names = friends.Take(NamedFriends).Select(friend => RlvContactName(friend.AgentId, friend.FormattedName));
            var more = friends.Count > NamedFriends ? $" and {friends.Count - NamedFriends} more" : string.Empty;
            var text = $"{string.Join(", ", names)}{more} {(friends.Count == 1 ? "is" : "are")} {status}.";
            AddSystemMessage(text, ChatMessageKind.System);
            DiagnosticsHub.Record("friend-presence", text, new { online, ids = friends.Select(static friend => friend.AgentId).ToArray() });
            foreach (var friend in friends)
            {
                if (Conversations.FirstOrDefault(conversation => conversation.Kind == ConversationKind.Direct && conversation.TargetId == friend.AgentId) is { } open)
                {
                    AddMessageTo(open, "System", Guid.Empty, $"{RlvContactName(friend.AgentId, friend.FormattedName)} is {status}.", ChatMessageKind.System, markUnread: false, isOwn: false);
                }
            }
        }
    }
}
