using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Phone;

/// <summary>
/// A message for another chat than the one on the screen, at the upper edge for some seconds; a tap opens its chat, a
/// push upwards sends it away. Before, only the number on the tab told of it, and in a chat or the 3D world nothing did.
/// </summary>
internal sealed class MessageBanner : Border
{
    private const double PushedAway = 16;
    private static readonly TimeSpan s_shown = TimeSpan.FromSeconds(5);

    private readonly TextBlock _from = PhoneStyle.Line(size: 14, isBold: true);
    private readonly TextBlock _text = PhoneStyle.Text(brush: PhoneStyle.Quiet, size: 14);
    private readonly Decorator _picture = new() { Margin = new Thickness(0, 0, 12, 0) };
    private readonly Button _row;
    private readonly DispatcherTimer _hide;
    private ConversationViewModel? _chat;
    private double? _pressedAt;

    public MessageBanner(Action<ConversationViewModel> opened)
    {
        IsVisible = false;
        MaxWidth = 480;
        Margin = new Thickness(12, 8, 12, 0);
        VerticalAlignment = VerticalAlignment.Top;
        Background = PhoneStyle.Raised;
        CornerRadius = new CornerRadius(16);
        BoxShadow = BoxShadows.Parse("0 4 12 0 #80000000");
        ClipToBounds = false;
        _text.MaxLines = 2;
        _text.TextTrimming = TextTrimming.CharacterEllipsis;
        AutomationProperties.SetAccessibilityView(_from, AccessibilityView.Raw);
        AutomationProperties.SetAccessibilityView(_text, AccessibilityView.Raw);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(_from);
        texts.Children.Add(_text);
        var content = new DockPanel();
        DockPanel.SetDock(_picture, Dock.Left);
        content.Children.Add(_picture);
        content.Children.Add(texts);
        _row = new Button
        {
            Content = content,
            Padding = new Thickness(12, 10, 16, 10),
            MinHeight = PhoneStyle.TouchHeight,
            Background = Brushes.Transparent,
            BorderThickness = default,
            CornerRadius = new CornerRadius(16),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        _row.Click += (_, _) =>
        {
            if (_chat is { } chat)
            {
                Hide();
                opened(chat);
            }
        };
        Child = _row;
        // Before the button, which would take the finger for a tap
        AddHandler(PointerPressedEvent, (_, e) => _pressedAt = e.GetPosition(this).Y, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, (_, _) => _pressedAt = null, RoutingStrategies.Tunnel);
        _hide = new DispatcherTimer { Interval = s_shown };
        _hide.Tick += (_, _) => Hide();
    }

    public void Show(ConversationViewModel chat, ChatMessage message, string text)
    {
        _chat = chat;
        var isDirect = chat.Kind == ConversationKind.Direct;
        // In a group: who said it, and where
        _from.Text = isDirect || message.SenderLabel.Length == 0 ? chat.ShownTitle : $"{message.SenderLabel} · {chat.ShownTitle}";
        _text.Text = text;
        _picture.Child = chat.Kind == ConversationKind.Nearby
            ? PersonMenu.Picture(string.Empty, PhoneStyle.Card, null)
            : PersonMenu.Picture(chat.Initial, chat.InitialBrush, chat.AvatarImage);
        AutomationProperties.SetName(_row, $"{_from.Text}: {text}. Opens the chat.");
        IsVisible = true;
        _hide.Stop();
        _hide.Start();
        DiagnosticsHub.Record("phone-banner", "A message is shown at the top.", new { chat = chat.TargetId, from = _from.Text });
    }

    public void Hide()
    {
        _hide.Stop();
        _pressedAt = null;
        _chat = null;
        IsVisible = false;
    }

    /// <summary>The chat was opened some other way, or closed.</summary>
    public void HideFor(ConversationViewModel? chat)
    {
        if (ReferenceEquals(chat, _chat))
        {
            Hide();
        }
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_pressedAt is { } start && start - e.GetPosition(this).Y > PushedAway)
        {
            Hide();
        }
    }
}
