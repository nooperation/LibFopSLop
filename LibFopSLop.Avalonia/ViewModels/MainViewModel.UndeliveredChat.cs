using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels;

public sealed partial class MainViewModel
{
    private readonly HashSet<ChatMessage> _sendingAgain = [];

    /// <summary>Marks the line that Second Life did not confirm; one that is not shown as said is quoted instead, so its text is not lost.</summary>
    private void NoteUndelivered(ChatDeliveryUnconfirmedEvent lost)
    {
        if (lost.Text is null)
        {
            AddSystemMessage("Second Life did not confirm an answer or a request you sent a moment ago. It may not have arrived.", ChatMessageKind.Error);
            return;
        }

        var conversation = lost.Target == Guid.Empty
            ? _nearbyConversation
            : Conversations.FirstOrDefault(candidate => candidate.TargetId == lost.Target && candidate.Kind != ConversationKind.Nearby);
        var line = lost.Channel == 0 ? conversation?.FindUnconfirmed(lost.Text) : null;
        DiagnosticsHub.Record("chat", "A line was not confirmed.", new { conversation = conversation?.Kind.ToString(), lost.Channel, isMarked = line is not null });
        if (line is not null && conversation!.ReplaceMessage(line, line.AsUndelivered()))
        {
            // The file has the line already, as if it had been said
            SaveChatLine(conversation, ChatMessage.Create(
                TrueTime.Now,
                Guid.Empty,
                "System",
                $"{ChatMessage.UndeliveredText} {line.MessageText}",
                ChatMessageKind.Error,
                isOwn: false,
                _settings,
                contextName: null));
            Announcer.Announce($"This may not have arrived: {line.MessageText}. Its menu has Send again.", AnnouncementPriority.Polite);
            return;
        }

        var where = lost.Channel == 0 ? string.Empty : $" on channel {lost.Channel}";
        AddMessageTo(conversation ?? _nearbyConversation, "System", Guid.Empty, $"This may not have arrived{where}: {lost.Text}", ChatMessageKind.Error, markUnread: false, isOwn: false);
    }

    /// <summary>Sends a line again that was not confirmed. It moves to the end, where the others see it too.</summary>
    public async Task SendAgainAsync(ConversationViewModel conversation, ChatMessage message)
    {
        if (message.IsUndelivered == false || _session.Client is not { } client || IsConnected == false || _sendingAgain.Add(message) == false)
        {
            return;
        }

        try
        {
            var kind = message.Kind switch
            {
                ChatMessageKind.Whisper => NearbyChatKind.Whisper,
                ChatMessageKind.Shout => NearbyChatKind.Shout,
                _ => NearbyChatKind.Normal,
            };
            if (await SendPartAsync(client, conversation, message.Text, 0, _sessionLifetime.Token, kind).ConfigureAwait(true))
            {
                conversation.RemoveMessage(message);
            }
        }
        finally
        {
            _sendingAgain.Remove(message);
        }
    }
}
