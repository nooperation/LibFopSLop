using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia;

/// <summary>Conversations in windows of their own.</summary>
public partial class MainWindow
{
    private readonly List<ChatWindow> _chatWindows = [];

    /// <summary>The window a question goes over: the chat window in use, which may be all that is open.</summary>
    private Window DialogOwner => _chatWindows.Find(static window => window.IsActive) ?? (Window)this;

    /// <summary>Opens a conversation in its own window, or brings that window to the front.</summary>
    internal ChatWindow? OpenChatWindow(ConversationViewModel conversation)
    {
        if (_viewModel is not { } viewModel)
        {
            return null;
        }

        var window = _chatWindows.Find(open => ReferenceEquals(open.Conversation, conversation));
        if (window is null)
        {
            window = new ChatWindow(this, viewModel, conversation);
            TakeInventoryDrops(window);
            _chatWindows.Add(window);
            window.Closed += (_, _) => _chatWindows.Remove(window);
            window.TakeDraft(viewModel.TakeDraft(conversation));
            // Without an owner, so that it stays when this window is minimised
            window.Show();
            DiagnosticsHub.Record("chat-window", "Chat window opened.", new { conversation.TargetId, conversation.Title });
        }
        else
        {
            if (window.WindowState == WindowState.Minimized)
            {
                window.WindowState = WindowState.Normal;
            }

            window.Activate();
        }

        return window;
    }

    private void OnChatWindowMenuClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel?.SelectedConversation is { } conversation)
        {
            OpenChatWindow(conversation);
        }
    }

    internal void ApplyChatWindowsOnTop(bool onTop)
    {
        foreach (var window in _chatWindows)
        {
            window.SetOnTop(onTop);
        }
    }

    internal void ApplyChatWindowSolidity()
    {
        foreach (var window in _chatWindows)
        {
            window.ShowSolidity();
        }
    }

    private void CloseChatWindows()
    {
        foreach (var window in _chatWindows.ToArray())
        {
            window.Close();
        }
    }
}
