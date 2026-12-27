using Avalonia;
using Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia;

/// <summary>Small windows with messages in the corner of the screen while another program is in front.</summary>
public partial class MainWindow
{
    private const int MaximumMessagePopups = 3;
    private const int MessagePopupMargin = 12;

    private readonly List<MessagePopupWindow> _messagePopups = [];

    internal IReadOnlyList<MessagePopupWindow> MessagePopups => _messagePopups;

    private void OnMessagePopupRequested(object? sender, MessagePopupRequest request)
    {
        if (_viewModel is not { } viewModel)
        {
            return;
        }

        if (WhyNoMessagePopup() is { } reason)
        {
            DiagnosticsHub.Record("message-popup", "Not shown.", new { reason });
            return;
        }

        var popup = _messagePopups.Find(open => ReferenceEquals(open.Conversation, request.Conversation));
        if (popup is null)
        {
            if (_messagePopups.Count >= MaximumMessagePopups && _messagePopups.Find(static open => open.HasReply == false) is { } oldest)
            {
                oldest.Close();
            }

            popup = new MessagePopupWindow(viewModel, request.Conversation);
            popup.Add(request.Message);
            var opened = popup;
            popup.OpenRequested += (_, _) =>
            {
                opened.Close();
                RestoreFromNotificationArea();
                if (WindowState == WindowState.Minimized)
                {
                    WindowState = WindowState.Normal;
                }

                Activate();
                ShowConversation(viewModel, request.Conversation);
            };
            popup.Closed += (_, _) =>
            {
                _messagePopups.Remove(opened);
                PlaceMessagePopups();
            };
            popup.SizeChanged += (_, _) => PlaceMessagePopups();
            _messagePopups.Add(popup);
            // Without an owner: a window owned by a minimised one is not shown
            popup.Show();
        }
        else
        {
            popup.Add(request.Message);
        }

        PlaceMessagePopups();
        DiagnosticsHub.Record("message-popup", "Shown.", new { request.Conversation.Title, lines = popup.ShownLines.Count, open = _messagePopups.Count });
    }

    private string? WhyNoMessagePopup()
    {
        if ((ForegroundWindow.IsOfThisProgram() ?? IsActive) && _messagePopups.Exists(ForegroundWindow.Is) == false)
        {
            return "The viewer is in front.";
        }

        return ForegroundWindow.WantsNoInterruption() ? "A program fills the screen, or a presentation is on." : null;
    }

    /// <summary>From the lower right corner upwards, the first one lowest.</summary>
    private void PlaceMessagePopups()
    {
        if ((Screens.Primary ?? Screens.All.FirstOrDefault()) is not { } screen)
        {
            return;
        }

        var bottom = (double)screen.WorkingArea.Bottom;
        foreach (var popup in _messagePopups)
        {
            var size = popup.Bounds.Size * screen.Scaling;
            var margin = MessagePopupMargin * screen.Scaling;
            bottom -= size.Height + margin;
            var place = new PixelPoint((int)(screen.WorkingArea.Right - size.Width - margin), Math.Max(screen.WorkingArea.Y, (int)bottom));
            if (popup.Position != place)
            {
                popup.Position = place;
            }
        }
    }

    /// <summary>The messages are seen in the viewer now. An answer begun moves to the chat's own box.</summary>
    private void CloseReadMessagePopups(bool isInFront)
    {
        if (_messagePopups.Count == 0)
        {
            return;
        }

        foreach (var popup in _messagePopups.ToArray())
        {
            if (isInFront || popup.Conversation is { IsReadInOwnWindow: true } || _viewModel?.Conversations.Contains(popup.Conversation!) == false)
            {
                popup.Close();
            }
        }
    }
}
