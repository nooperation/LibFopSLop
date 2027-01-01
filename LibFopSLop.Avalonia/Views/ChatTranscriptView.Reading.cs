using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Reading with the keyboard. Tab goes to the newest message, or to the first new one, and the arrow keys from message to message.
    /// The text is a single control, of which a screen reader knows only all of the text. So a frame with the words of one message
    /// takes the focus; there are two, because only a focus that goes elsewhere is always read.
    /// </summary>
    public partial class ChatTranscriptView
    {
        private const double FrameRoom = 6;
        // The buttons that lie over the text at its top and bottom
        private const double ButtonRoom = 48;
        private MessageReader _reader = null!;
        private ChatMessage? _readMessage;
        // The "New messages" line where reading has begun once
        private ChatMessage? _readUnseen;
        private bool _isReaderPosted;

        private bool IsReading => _reader.IsFocused;

        private void StartReading()
        {
            _reader = ReaderOne;
            foreach (var reader in new[] { ReaderOne, ReaderTwo })
            {
                reader.GotFocus += OnReaderGotFocus;
                reader.LostFocus += OnReaderLostFocus;
                reader.KeyDown += OnReaderKeyDown;
                reader.ContextRequested += (_, e) => e.Handled = OpenReadMessageMenu();
            }

            ChatTranscript.KeyDown += OnTranscriptKeyDown;
            ChatTranscript.SizeChanged += (_, _) => PostReader();
        }

        private int ReadRow => _readMessage is { } message ? _transcriptSpans.FindIndex(span => ReferenceEquals(span.Message, message)) : -1;

        private void OnReaderGotFocus(object? sender, FocusChangedEventArgs e)
        {
            // A menu or another window gives the focus back to the message it was on
            if (e.NavigationMethod != NavigationMethod.Tab && ReadRow >= 0)
            {
                PlaceReader(isFirst: false);
                return;
            }

            var unseen = _drawnUnseen is { } first && ReferenceEquals(first, _readUnseen) == false ? _transcriptSpans.FindIndex(span => ReferenceEquals(span.Message, first)) : -1;
            _readUnseen = _drawnUnseen;
            GoTo(unseen >= 0 ? unseen : _transcriptSpans.Count - 1, isFirst: true);
        }

        private void OnReaderLostFocus(object? sender, FocusChangedEventArgs e)
        {
            if (ReferenceEquals(sender, _reader) && _opening == 0)
            {
                _isFollowing = IsAtEnd;
                UpdateJumpButtons();
            }
        }

        // After a click into the text, which has the focus then
        private void OnTranscriptKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Up or Key.Down && _transcriptSpans.Count > 0)
            {
                var row = Math.Clamp(ChatTranscript.SelectionStart.Line, 0, _transcriptSpans.Count - 1);
                ChatTranscript.ClearSelection();
                Move(row);
                e.Handled = true;
            }
        }

        private void OnReaderKeyDown(object? sender, KeyEventArgs e)
        {
            if (_transcriptSpans.Count == 0)
            {
                return;
            }

            if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.C && ChatTranscript.HasSelection == false && _readMessage is { } message)
            {
                CopyMessage(message);
                e.Handled = true;
                return;
            }

            if (e.KeyModifiers != KeyModifiers.None)
            {
                // Copying what is selected and selecting everything, as in the text itself
                if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.C or Key.A)
                {
                    ChatTranscript.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = e.Key, KeyModifiers = e.KeyModifiers });
                    e.Handled = true;
                }

                return;
            }

            var row = Math.Max(0, ReadRow);
            int? target = e.Key switch
            {
                Key.Up => row - 1,
                Key.Down => row + 1,
                Key.PageUp => row - RowsPerPage(row),
                Key.PageDown => row + RowsPerPage(row),
                Key.Home => 0,
                Key.End => _transcriptSpans.Count - 1,
                _ => null,
            };
            if (target is { } to)
            {
                Move(Math.Clamp(to, 0, _transcriptSpans.Count - 1));
                e.Handled = true;
            }
            else if (e.Key is Key.Enter or Key.Space)
            {
                e.Handled = OpenReadMessageMenu();
            }
        }

        /// <summary>As many messages as fit in the view, from their mean height.</summary>
        private int RowsPerPage(int row)
        {
            var height = ChatTranscript.TopOf(_transcriptSpans.Count) - ChatTranscript.TopOf(0);
            return Math.Max(1, (int)(TranscriptScroller.Viewport.Height / Math.Max(1, height / _transcriptSpans.Count)) - 1);
        }

        private void Move(int row)
        {
            if (row == ReadRow && IsReading)
            {
                return;
            }

            _readMessage = _transcriptSpans[row].Message;
            var before = _reader;
            _reader = ReferenceEquals(before, ReaderOne) ? ReaderTwo : ReaderOne;
            _reader.IsVisible = true;
            GoTo(row, isFirst: false);
            _reader.Focus(NavigationMethod.Directional);
            before.IsVisible = false;
        }

        private void GoTo(int row, bool isFirst)
        {
            _readMessage = row >= 0 ? _transcriptSpans[row].Message : null;
            PlaceReader(isFirst);
            if (row < 0)
            {
                return;
            }

            if (row == _transcriptSpans.Count - 1)
            {
                Follow();
                TranscriptScroller.ScrollToEnd();
                return;
            }

            // New lines must not push the message that is read out of the view
            _isFollowing = false;
            var room = Math.Min(ButtonRoom, TranscriptScroller.Viewport.Height / 4);
            var (top, bottom) = (ChatTranscript.TopOf(row) - room, ChatTranscript.TopOf(row + 1) + room);
            var offset = TranscriptScroller.Offset.Y;
            if (top < offset || bottom - top > TranscriptScroller.Viewport.Height)
            {
                offset = top;
            }
            else if (bottom > offset + TranscriptScroller.Viewport.Height)
            {
                offset = bottom - TranscriptScroller.Viewport.Height;
            }

            TranscriptScroller.Offset = TranscriptScroller.Offset.WithY(Math.Max(0, offset));
            UpdateJumpButtons();
        }

        /// <summary>The frame stays on its message when lines come, go or change their height.</summary>
        private void PostReader()
        {
            if (_isReaderPosted == false)
            {
                _isReaderPosted = true;
                Dispatcher.UIThread.Post(() =>
                {
                    _isReaderPosted = false;
                    PlaceReader(isFirst: false);
                }, DispatcherPriority.Background);
            }
        }

        private void PlaceReader(bool isFirst)
        {
            var row = ReadRow;
            if (IsReading && row < 0 && _readMessage is not null && _transcriptSpans.Count > 0)
            {
                // The limit of the chat took it away, and all before it
                row = 0;
                _readMessage = _transcriptSpans[0].Message;
            }
            else if (row < 0 || IsReading == false)
            {
                // Waits at the newest message, where Tab will find it
                row = _transcriptSpans.Count - 1;
            }

            if (row < 0)
            {
                _reader.Margin = default;
                _reader.Height = ButtonRoom;
                AutomationProperties.SetName(_reader, $"{_conversation?.TranscriptName}. {_conversation?.EmptyState}");
                AutomationProperties.SetHelpText(_reader, string.Empty);
                return;
            }

            var span = _transcriptSpans[row];
            var top = ChatTranscript.TopOf(row);
            _reader.Margin = new Thickness(FrameRoom, Math.Max(0, top - 2), FrameRoom, 0);
            _reader.Height = Math.Max(0, ChatTranscript.TopOf(row + 1) - top + 4);
            var links = span.Links ?? [];
            AutomationProperties.SetName(_reader, SpokenMessage.Of(
                span.Message,
                [.. links.Select(static link => new SpokenMessage.Link(link.Match.Start, link.Match.End, LinkMarks.Remove(link.Label) + link.Match.Query, link.Safety.HasWarning))],
                DividersOf(span)));
            AutomationProperties.SetHelpText(_reader, SpokenMessage.Help(links.Count, isFirst));
            AutomationProperties.SetPositionInSet(_reader, row + 1);
            AutomationProperties.SetSizeOfSet(_reader, _transcriptSpans.Count);
        }

        /// <summary>A message that got a translation or a count is another one in its place.</summary>
        private void FollowReplaced(System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (_readMessage is { } message && e.OldItems is { } old && e.NewItems is { } replaced
                && old.IndexOf(message) is >= 0 and var index && index < replaced.Count)
            {
                _readMessage = (ChatMessage)replaced[index]!;
            }
        }

        /// <summary>Before other lines are laid out: a frame far down would hold the height of the old ones.</summary>
        private void ForgetReaderPlace()
        {
            if (IsReading == false)
            {
                _reader.Margin = default;
                _reader.Height = 0;
            }

            PostReader();
        }

        /// <summary>The day and "New messages" above a message.</summary>
        private static string DividersOf(ChatTranscriptSpan span)
        {
            var start = span.Line.Text.IndexOf(span.Message.TimestampText, StringComparison.Ordinal);
            return start <= 0 || span.Message.TimestampText.Length == 0
                ? string.Empty
                : string.Join(", ", span.Line.Text[..start].Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(static line => line.Trim(' ', '-', '─', '—')));
        }

        private void CopyMessage(ChatMessage message)
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                _ = clipboard.SetTextAsync(message.CopyText);
            }
        }

        private bool OpenReadMessageMenu()
        {
            if (ReadRow is not (>= 0 and var row))
            {
                return false;
            }

            var span = _transcriptSpans[row];
            var menu = BuildTranscriptMenu(span.Message);
            var at = 0;
            foreach (var link in span.Links ?? [])
            {
                if (_host?.BuildChatLinkMenu(link.Match, link.Label, link.Safety) is not { } linkMenu)
                {
                    continue;
                }

                var entry = new MenuItem { Header = new TextBlock { Text = $"Link: {link.Label}", MaxWidth = 420, TextTrimming = global::Avalonia.Media.TextTrimming.CharacterEllipsis } };
                AutomationProperties.SetName(entry, $"{(link.Safety.HasWarning ? "Suspicious link" : "Link")}: {link.Label}");
                AutomationProperties.SetHelpText(entry, link.Match.Url);
                var choices = linkMenu.Items.ToArray();
                linkMenu.Items.Clear();
                foreach (var choice in choices)
                {
                    entry.Items.Add(choice);
                }

                menu.Items.Insert(at++, entry);
            }

            if (at > 0)
            {
                menu.Items.Insert(at, new Separator());
            }

            menu.Open(_reader);
            return true;
        }
    }
}
