using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>A day of a chat as it was saved, to read and not to write in, with the days before and after it.</summary>
internal sealed class SavedChatPanel : Decorator
{
    private static readonly TimeSpan s_shownFound = TimeSpan.FromSeconds(1.5);

    private readonly MainViewModel _viewModel;
    private readonly string _chat;
    private readonly bool _isDirect;
    private readonly PageList _lines = new() { Background = Brushes.Transparent, SelectionMode = SelectionMode.Single };
    private readonly TextBlock _day = PhoneStyle.Line(brush: PhoneStyle.Quiet, size: 13);
    private readonly TextBlock _trouble = PhoneStyle.Text(brush: PhoneStyle.Quiet);
    private readonly DockPanel _foot = new() { Margin = new Thickness(8), LastChildFill = false };
    private IReadOnlyList<SavedMessage> _messages = [];

    /// <param name="openChat">Null when the chat cannot be opened any more.</param>
    public SavedChatPanel(MainViewModel viewModel, string title, SavedMessage message, bool isDirect, Action? openChat, Action close)
    {
        _viewModel = viewModel;
        _chat = message.Chat;
        _isDirect = isDirect;
        AutomationProperties.SetName(_lines, "Messages");
        ScrollViewer.SetHorizontalScrollBarVisibility(_lines, ScrollBarVisibility.Disabled);
        _lines.ItemTemplate = new FuncDataTemplate<SavedMessage>((line, _) => line is null ? null : LineOf(line));
        _lines.Styles.Add(new Style(static selector => selector.OfType<ListBoxItem>())
        {
            Setters = { new Setter(TemplatedControl.PaddingProperty, new Thickness(12, 3)), new Setter(MinHeightProperty, 0d), new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch) },
        });
        // To read only: a tap chooses nothing
        _lines.SelectionChanged += (_, _) => _lines.SelectedItem = null;

        var name = PhoneStyle.Line(title, size: 18, isBold: true);
        AutomationProperties.SetHeadingLevel(name, 1);
        var head = new DockPanel { HorizontalSpacing = 8 };
        if (openChat is not null)
        {
            var open = PhoneStyle.IconButton(PhoneIcons.Chat, "Open the chat", openChat);
            DockPanel.SetDock(open, Dock.Right);
            head.Children.Add(open);
        }

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(name);
        texts.Children.Add(_day);
        head.Children.Add(texts);
        _trouble.Margin = new Thickness(16, 8);
        _trouble.IsVisible = false;
        var content = new DockPanel();
        DockPanel.SetDock(_foot, Dock.Bottom);
        DockPanel.SetDock(_trouble, Dock.Top);
        content.Children.Add(_foot);
        content.Children.Add(_trouble);
        content.Children.Add(_lines);
        Child = PhoneStyle.PageOf(head, close, content);
        _ = ShowAsync(DateOnly.FromDateTime(message.Time), message);
    }

    /// <summary>The words as the chat shows them, where links have names.</summary>
    public static string WordsOf(MainViewModel viewModel, SavedMessage message) => MessageParts.Text(message.Text, SlUrlMatcher.FindAll(message.Text), viewModel.ChatLinkNames);

    /// <param name="message">What to show of the day; its beginning when null.</param>
    private async Task ShowAsync(DateOnly day, SavedMessage? message)
    {
        _day.Text = ChatPanel.DayOf(new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue)));
        foreach (var button in _foot.Children.OfType<Button>())
        {
            button.IsEnabled = false;
        }

        IReadOnlyList<DateOnly> days = [];
        try
        {
            (_messages, days) = await _viewModel.ReadSavedDayAsync(_chat, day).ConfigureAwait(true);
            _trouble.Text = _messages.Count == 0 ? "These messages are not saved any more." : string.Empty;
        }
        catch (Exception exception)
        {
            _messages = [];
            _trouble.Text = ErrorText.Describe(exception);
        }

        _trouble.IsVisible = _trouble.Text.Length > 0;
        _lines.ItemsSource = _messages;
        ShowDays(day, days);
        if (_messages.Count > 0)
        {
            ShowLine(message is null ? 0 : Math.Max(0, _messages.ToList().IndexOf(message)), isFound: message is not null);
        }
    }

    private void ShowDays(DateOnly day, IReadOnlyList<DateOnly> days)
    {
        _foot.Children.Clear();
        if (days.LastOrDefault(other => other < day) is var before && before != default)
        {
            Add(before, PhoneIcons.Previous, "Earlier", Dock.Left);
        }

        if (days.FirstOrDefault(other => other > day) is var after && after != default)
        {
            Add(after, PhoneIcons.Next, "Later", Dock.Right);
        }

        _foot.IsVisible = _foot.Children.Count > 0;

        void Add(DateOnly other, Geometry icon, string where, Dock side)
        {
            var text = other.ToString(other.Year == DateTime.Now.Year ? "d MMM" : "d MMM yyyy", CultureInfo.CurrentCulture);
            var button = PhoneStyle.Button(text, () => _ = ShowAsync(other, null));
            button.HorizontalAlignment = HorizontalAlignment.Left;
            var content = new DockPanel { HorizontalSpacing = 8 };
            var picture = PhoneIcons.Draw(icon, 16);
            DockPanel.SetDock(picture, side);
            content.Children.Add(picture);
            content.Children.Add(PhoneStyle.Text(text));
            button.Content = content;
            AutomationProperties.SetName(button, $"{where}: {text}");
            DockPanel.SetDock(button, side);
            _foot.Children.Add(button);
        }
    }

    private void ShowLine(int index, bool isFound)
    {
        // The list is measured first, then the line has its place, then it can be moved from the edge
        Dispatcher.UIThread.Post(() =>
        {
            _lines.ScrollIntoView(index);
            Dispatcher.UIThread.Post(() =>
            {
                if (isFound == false || _lines.ContainerFromIndex(index) is not ContentControl line || _lines.Scroll is not { } scroll)
                {
                    return;
                }

                if (line.TranslatePoint(default, _lines)?.Y is { } top)
                {
                    scroll.Offset = scroll.Offset.WithY(Math.Max(0, scroll.Offset.Y + top - scroll.Viewport.Height / 3));
                }

                line.Background = PhoneStyle.Raised;
                DispatcherTimer.RunOnce(() => line.ClearValue(TemplatedControl.BackgroundProperty), s_shownFound);
            }, DispatcherPriority.Background);
        }, DispatcherPriority.Background);
    }

    private Control LineOf(SavedMessage message)
    {
        var words = WordsOf(_viewModel, message);
        if (message.Sender.Length == 0)
        {
            var note = PhoneStyle.Text(words, PhoneStyle.Quiet, 14);
            note.Margin = new Thickness(8, 3);
            return note;
        }

        var isOwn = message.Sender == _viewModel.SelfName;
        var content = new StackPanel { Spacing = 2 };
        if (isOwn == false && _isDirect == false)
        {
            content.Children.Add(PhoneStyle.Text(message.Sender, PhoneStyle.Name, 14, isBold: true));
        }

        var time = PhoneStyle.Line(ChatMessage.FormatTimestamp(new DateTimeOffset(message.Time), _viewModel.Settings), PhoneStyle.Quiet, 12);
        time.HorizontalAlignment = HorizontalAlignment.Right;
        content.Children.Add(new FootedText(PhoneStyle.Text(words), time));
        return new Border
        {
            Background = isOwn ? PhoneStyle.Own : PhoneStyle.Card,
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(12, 6),
            Margin = isOwn ? new Thickness(48, 0, 0, 0) : new Thickness(0, 0, 48, 0),
            HorizontalAlignment = isOwn ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            MaxWidth = 520,
            Child = content,
        };
    }
}
