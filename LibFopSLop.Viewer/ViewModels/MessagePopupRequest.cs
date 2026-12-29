using LibFopSLop.Avalonia.Models;

namespace LibFopSLop.Avalonia.ViewModels;

/// <summary>A message to show in the corner of the screen when another program is in front.</summary>
public sealed record MessagePopupRequest(ConversationViewModel Conversation, ChatMessage Message);
