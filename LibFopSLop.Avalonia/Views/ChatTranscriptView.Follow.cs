using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// The transcript follows new lines only while its end is in view. Whoever scrolls up to read stays there, and a button tells
    /// what came below (llchathistory.cpp:1340-1375). Another button leads up to the "New messages" line.
    /// </summary>
    public partial class ChatTranscriptView
    {
        private const double EndTolerance = 4;
        private const double OlderButtonDistance = 60;
        private const double OlderButtonRoom = 48;
        private readonly LinesBelow _linesBelow = new();
        private bool _isFollowing = true;
        private int _opening;
        // The "New messages" line that was in view once, which needs no button any more
        private ChatMessage? _reachedUnseen;

        private bool IsAtEnd => TranscriptScroller.Offset.Y >= TranscriptScroller.Extent.Height - TranscriptScroller.Viewport.Height - EndTolerance;

        /// <summary>
        /// Another chat is shown from its end. Until it is laid out the text and the view change their size one after the other, and the
        /// place moves with them, which is nobody scrolling up.
        /// </summary>
        private void OpenAtEnd()
        {
            _opening++;
            Follow();
            ScrollToEnd();
            // After the late scroll of ScrollToEnd
            DispatcherTimer.RunOnce(() =>
            {
                _opening--;
                if (_isFollowing)
                {
                    ScrollToEnd();
                }
            }, TimeSpan.FromMilliseconds(200));
        }

        private void Follow()
        {
            _isFollowing = true;
            _linesBelow.Clear();
            UpdateJumpButtons();
        }

        private void OnTranscriptScrollChanged(object? sender, ScrollChangedEventArgs e)
        {
            if (e.ExtentDelta.Y != 0 || e.ViewportDelta.Y != 0)
            {
                // More text or another size, unless somebody scrolled up in the same moment
                if (_opening == 0 && e.ExtentDelta.Y > 0 && e.OffsetDelta.Y < 0)
                {
                    _isFollowing = IsAtEnd;
                }

                if (_isFollowing)
                {
                    ScrollToEnd();
                }
            }
            else if (e.OffsetDelta.Y != 0 && _opening == 0)
            {
                _isFollowing = IsAtEnd;
                if (_isFollowing)
                {
                    _linesBelow.Clear();
                }
            }

            UpdateJumpButtons();
        }

        /// <summary>Draws everything again with more above, and keeps the lines being read where they are.</summary>
        private void RenderInPlace()
        {
            var fromEnd = TranscriptScroller.Extent.Height - TranscriptScroller.Offset.Y;
            _opening++;
            Render();
            TranscriptScroller.UpdateLayout();
            TranscriptScroller.Offset = TranscriptScroller.Offset.WithY(Math.Max(0, TranscriptScroller.Extent.Height - fromEnd));
            TranscriptScroller.UpdateLayout();
            _opening--;
            _isFollowing = IsAtEnd;
            UpdateJumpButtons();
        }

        private async void OnOlderClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { } viewModel && _conversation is { } conversation)
            {
                // Somebody reads up there from now on, also when all of it fits in the view
                _isFollowing = false;
                await viewModel.LoadOlderMessagesAsync(conversation);
            }
        }

        private void NoteLinesBelow(System.Collections.IList? added)
        {
            foreach (var message in added?.OfType<ChatMessage>() ?? [])
            {
                _linesBelow.Add(message.SenderLabel);
            }

            UpdateJumpButtons();
        }

        /// <summary>Keeps the lines being read in place when the oldest line goes.</summary>
        private void KeepPlaceWithout(double height)
        {
            if (_isFollowing == false)
            {
                TranscriptScroller.Offset = TranscriptScroller.Offset.WithY(Math.Max(0, TranscriptScroller.Offset.Y - height));
            }
        }

        /// <summary>Where the "New messages" line is in the scrolled text; null without one.</summary>
        private double? UnseenPosition()
        {
            if (_drawnUnseen is not { } unseen || ReferenceEquals(unseen, _reachedUnseen)
                || _transcriptSpans.FindIndex(span => ReferenceEquals(span.Message, unseen)) is not (>= 0 and var row))
            {
                return null;
            }

            return ChatTranscript.TopOf(row);
        }

        private void UpdateJumpButtons()
        {
            var below = _isFollowing ? string.Empty : _linesBelow.Text;
            LinesBelowButton.Content = below + " ↓";
            LinesBelowButton.IsVisible = below.Length > 0;

            var unseen = UnseenPosition();
            var top = TranscriptScroller.Offset.Y;
            if (unseen >= top && unseen < top + TranscriptScroller.Viewport.Height && TopLevel.GetTopLevel(this) is Window window && ForegroundWindow.Is(window))
            {
                _reachedUnseen = _drawnUnseen;
                unseen = null;
            }

            UnseenAboveButton.IsVisible = unseen < top;
            var hasOlder = _conversation is { HasOlder: true };
            OlderButton.IsVisible = hasOlder && top < OlderButtonDistance;
            // Room for the button above the first line
            ChatTranscript.Padding = new Thickness(16, hasOlder ? OlderButtonRoom : 10, 16, 10);
            OlderButton.IsEnabled = _conversation?.IsLoadingOlder != true;
        }

        private void OnLinesBelowClick(object? sender, RoutedEventArgs e)
        {
            Follow();
            TranscriptScroller.ScrollToEnd();
        }

        private void OnUnseenAboveClick(object? sender, RoutedEventArgs e)
        {
            if (UnseenPosition() is { } position)
            {
                _isFollowing = false;
                _reachedUnseen = _drawnUnseen;
                TranscriptScroller.Offset = TranscriptScroller.Offset.WithY(position);
            }
        }

        /// <summary>
        /// For diagnostics: the pointer goes to a text in the last line that has it, and is pressed there <paramref name="clicks"/> times, or is
        /// dragged to <paramref name="dragTo"/>. False when a text is not there.
        /// </summary>
        internal bool Point(string text, int clicks, string dragTo)
        {
            if (TopLevel.GetTopLevel(this) is not { } root || Find(text, atEnd: false) is not { } from || (dragTo.Length > 0 && Find(dragTo, atEnd: true) is null))
            {
                return false;
            }

            var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
            var pressed = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
            var moving = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other);
            var released = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
            ChatTranscript.RaiseEvent(new PointerEventArgs(PointerMovedEvent, ChatTranscript, pointer, root, from, 0, new PointerPointProperties(), KeyModifiers.None));
            for (var click = 1; click <= clicks; click++)
            {
                ChatTranscript.RaiseEvent(new PointerPressedEventArgs(ChatTranscript, pointer, root, from, 0, pressed, KeyModifiers.None, click));
                var to = from;
                if (dragTo.Length > 0 && Find(dragTo, atEnd: true) is { } target)
                {
                    to = target;
                    ChatTranscript.RaiseEvent(new PointerEventArgs(PointerMovedEvent, ChatTranscript, pointer, root, to, 0, moving, KeyModifiers.None));
                }

                ChatTranscript.RaiseEvent(new PointerReleasedEventArgs(ChatTranscript, pointer, root, to, 0, released, KeyModifiers.None, MouseButton.Left));
            }

            return true;

            Point? Find(string wanted, bool atEnd)
            {
                var row = _transcriptSpans.FindLastIndex(span => span.Line.Text.Contains(wanted, StringComparison.Ordinal));
                return row < 0
                    ? null
                    : ChatTranscript.TranslatePoint(ChatTranscript.PointOf(new ChatPlace(row, _transcriptSpans[row].Line.Text.IndexOf(wanted, StringComparison.Ordinal) + (atEnd ? wanted.Length : 0))), root);
            }
        }

        /// <summary>For diagnostics: scrolls when <paramref name="to"/> is given, and tells where the transcript is.</summary>
        internal object ScrollState(double? to)
        {
            if (to is { } offset)
            {
                TranscriptScroller.Offset = TranscriptScroller.Offset.WithY(offset < 0 ? double.MaxValue : offset);
                TranscriptScroller.UpdateLayout();
            }

            return new
            {
                offset = TranscriptScroller.Offset.Y,
                extent = TranscriptScroller.Extent.Height,
                viewport = TranscriptScroller.Viewport.Height,
                following = _isFollowing,
                below = LinesBelowButton.IsVisible ? LinesBelowButton.Content as string : null,
                unseenAbove = UnseenAboveButton.IsVisible,
                older = OlderButton.IsVisible,
                firstLine = FirstVisibleLine(),
                lines = _transcriptSpans.Count,
                layouts = ChatTranscript.LayoutCount,
                selected = ChatTranscript.SelectedText,
            };
        }

        private string FirstVisibleLine()
        {
            return ChatTranscript.TryGetPlace(new Point(40, TranscriptScroller.Offset.Y + 12), out var place, out _)
                ? _transcriptSpans[place.Line].Message.Text
                : string.Empty;
        }
    }
}
