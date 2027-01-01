using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// The messages of one conversation as selectable text, with clickable senders and links. The main window has one for the
    /// selected conversation, and so has every <see cref="ChatWindow"/>.
    /// </summary>
    public partial class ChatTranscriptView : UserControl
    {
        private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
        private static readonly Cursor TextCursor = new(StandardCursorType.Ibeam);
        private MainWindow? _host;
        private MainViewModel? _viewModel;
        private ConversationViewModel? _conversation;
        // One for each line of ChatTranscript, in order
        private readonly List<ChatTranscriptSpan> _transcriptSpans = [];
        private ConversationViewModel? _renderedConversation;
        // Theme brushes for the transcript, resolved once per theme (cleared on theme change).
        private TranscriptBrushes? _transcriptBrushes;
        private bool _transcriptScrollPosted;
        private bool _transcriptScrollTimerPending;
        // A rendered row shows a link label that waits for a name (agent, group, experience, parcel): the transcript is
        // redrawn when the view model reports new names.
        private bool _transcriptHasLookupLinks;
        private bool _transcriptLinkRefreshPosted;
        private ChatTranscriptLink? _hoveredTranscriptLink;

        /// <summary>One line of the transcript. The positions are in its own text, which begins with the dividers above the message.</summary>
        private sealed record ChatTranscriptSpan(
            ChatLine Line,
            ChatMessage Message,
            int SenderStart,
            int SenderEnd,
            IReadOnlyList<ChatTranscriptLink>? Links,
            int ResendStart = int.MaxValue);

        /// <summary>A clickable link drawn in a line.</summary>
        private sealed record ChatTranscriptLink(int Start, int End, SlUrlMatch Match, string Label, LinkSafetyReport Safety, ChatLine Line, IReadOnlyList<ChatLinePart> Parts);

        private const string SendAgain = "Send again";

        /// <summary>The message drawn below the "New messages" line.</summary>
        private ChatMessage? _drawnUnseen;

        public ChatTranscriptView()
        {
            InitializeComponent();
            StartReading();
            TranscriptScroller.AddHandler(PointerWheelChangedEvent, OnTranscriptWheel, RoutingStrategies.Tunnel);
            // Brushes are resolved from theme resources; a variant change can alter them.
            ActualThemeVariantChanged += (_, _) => _transcriptBrushes = null;
        }

        /// <summary>The conversation shown.</summary>
        public ConversationViewModel? Conversation
        {
            get => _conversation;
            set
            {
                if (_conversation is not null)
                {
                    _conversation.DisplayMessages.CollectionChanged -= OnMessagesChanged;
                    _conversation.PropertyChanged -= OnConversationPropertyChanged;
                }

                _conversation = value;
                _readMessage = null;
                DataContext = value;
                if (value is not null)
                {
                    value.DisplayMessages.CollectionChanged += OnMessagesChanged;
                    value.PropertyChanged += OnConversationPropertyChanged;
                }

                Render();
                OpenAtEnd();
            }
        }

        /// <summary>Starts following the names, colours and settings the rows are drawn with. The host opens links and menus.</summary>
        internal void Attach(MainWindow host, MainViewModel viewModel)
        {
            _host = host;
            _viewModel = viewModel;
            viewModel.ChatLinkLabelsChanged += OnLinkLabelsChanged;
            viewModel.ChatAlertsChanged += OnChatAlertsChanged;
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
            ViewerThemeManager.ThemeChanged += OnThemeChanged;
            ChatTranscript.FontSize = viewModel.ChatFontSize;
        }

        /// <summary>For a window that closes: the view model and the theme outlive it.</summary>
        internal void Detach()
        {
            Conversation = null;
            if (_viewModel is { } viewModel)
            {
                viewModel.ChatLinkLabelsChanged -= OnLinkLabelsChanged;
                viewModel.ChatAlertsChanged -= OnChatAlertsChanged;
                viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            }

            ViewerThemeManager.ThemeChanged -= OnThemeChanged;
            _viewModel = null;
            _host = null;
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.ChatFontSize) && _viewModel is { } viewModel)
            {
                ChatTranscript.FontSize = viewModel.ChatFontSize;
            }
        }

        private void OnChatAlertsChanged(object? sender, EventArgs e) => Render();

        private void OnConversationPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            // The mark is part of a row, so a mark already drawn has to go
            if (e.PropertyName == nameof(ConversationViewModel.FirstUnseen) && _drawnUnseen is not null)
            {
                Render();
            }
            else if (e.PropertyName is nameof(ConversationViewModel.HasOlder) or nameof(ConversationViewModel.IsLoadingOlder))
            {
                UpdateJumpButtons();
            }
        }

        private void OnThemeChanged(object? sender, EventArgs e)
        {
            _transcriptBrushes = null;
            Dispatcher.UIThread.Post(Render, DispatcherPriority.Background);
        }

        private void OnLinkLabelsChanged(object? sender, EventArgs e)
        {
            if (_transcriptHasLookupLinks == false || _transcriptLinkRefreshPosted == true)
            {
                return;
            }

            _transcriptLinkRefreshPosted = true;
            Dispatcher.UIThread.Post(() =>
            {
                _transcriptLinkRefreshPosted = false;
                var offset = TranscriptScroller.Offset;
                var atEnd = TranscriptScroller.Offset.Y >= TranscriptScroller.ScrollBarMaximum.Y - 2;
                Render();
                if (atEnd == true)
                {
                    TranscriptScroller.ScrollToEnd();
                }
                else
                {
                    TranscriptScroller.Offset = offset;
                }
            }, DispatcherPriority.Background);
        }

        private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (_conversation is not { } conversation)
            {
                return;
            }

            if (e.Action == NotifyCollectionChangedAction.Replace)
            {
                FollowReplaced(e);
            }

            if (conversation.IsInsertingOlder)
            {
                RenderInPlace();
                return;
            }

            // New rows append their runs and a trimmed oldest row drops its runs; anything else (a reset
            // from history, the find filter or a clear, or an unexpected edit) re-renders everything.
            var updated = e.Action switch
            {
                NotifyCollectionChangedAction.Add => TryAppendTranscript(conversation, e),
                NotifyCollectionChangedAction.Remove => TryTrimTranscriptFront(conversation, e),
                NotifyCollectionChangedAction.Replace => TryReplaceTranscriptRow(conversation, e),
                _ => false,
            };
            if (updated == false)
            {
                Render();
            }

            // What the user wrote, and a list that is filled anew, are shown at the end
            if (e.Action == NotifyCollectionChangedAction.Reset || e is { Action: NotifyCollectionChangedAction.Add, NewItems: { } added } && added.OfType<ChatMessage>().Any(static message => message.IsOwn))
            {
                Follow();
            }

            PostReader();
            if (_isFollowing)
            {
                ScrollToEnd();
            }
            else if (e.Action == NotifyCollectionChangedAction.Add)
            {
                NoteLinesBelow(e.NewItems);
            }
        }

        private void ScrollToEnd()
        {
            if (_viewModel is not { } viewModel
                || !viewModel.Settings.AutoScrollTranscript
                || ChatTranscript.HasSelection)
            {
                return;
            }

            // Coalesced: a burst of rows in one dispatcher tick shares one queued scroll and one late
            // follow-up scroll (after the new text has been laid out).
            if (_transcriptScrollPosted == false)
            {
                _transcriptScrollPosted = true;
                Dispatcher.UIThread.Post(() =>
                {
                    _transcriptScrollPosted = false;
                    ScrollIfFollowing();
                }, DispatcherPriority.Background);
            }

            if (_transcriptScrollTimerPending == false)
            {
                _transcriptScrollTimerPending = true;
                DispatcherTimer.RunOnce(() =>
                {
                    _transcriptScrollTimerPending = false;
                    ScrollIfFollowing();
                }, TimeSpan.FromMilliseconds(150));
            }

            void ScrollIfFollowing()
            {
                if (_isFollowing)
                {
                    TranscriptScroller.ScrollToEnd();
                }
            }
        }

        /// <summary>Turns the mouse wheel over the transcript, for diagnostics; returns where it is scrolled to.</summary>
        internal double Wheel(double delta, bool control)
        {
            var modifiers = control ? KeyModifiers.Control : KeyModifiers.None;
            var properties = new PointerPointProperties(control ? RawInputModifiers.Control : RawInputModifiers.None, PointerUpdateKind.Other);
            ChatTranscript.RaiseEvent(new PointerWheelEventArgs(ChatTranscript, new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true), this, default, 0, properties, modifiers, new global::Avalonia.Vector(0, delta))
            {
                RoutedEvent = PointerWheelChangedEvent,
            });
            return TranscriptScroller.Offset.Y;
        }

        private void OnTranscriptWheel(object? sender, PointerWheelEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.Control || e.Delta.Y == 0)
            {
                return;
            }

            _viewModel?.StepChatFontSize(Math.Sign(e.Delta.Y));
            e.Handled = true;
        }

        private void Render()
        {
            var conversation = _conversation;
            var keepSelection = ReferenceEquals(_renderedConversation, conversation);
            _renderedConversation = conversation;
            _transcriptSpans.Clear();
            _transcriptHasLookupLinks = false;
            _drawnUnseen = null;
            // Closes the hover of a link or a name that is about to go.
            SetHoveredSender(null);
            SetHoveredTranscriptLink(null);

            var brushes = GetTranscriptBrushes();
            foreach (var message in conversation?.DisplayMessages ?? [])
            {
                _transcriptSpans.Add(BuildTranscriptRow(message, _transcriptSpans.Count > 0 ? _transcriptSpans[^1].Message : null, brushes));
            }

            ChatTranscript.Foreground = brushes.Text;
            ChatTranscript.SetLines(_transcriptSpans.Select(static span => span.Line), keepSelection);
            ForgetReaderPlace();
        }

        private bool TryAppendTranscript(ConversationViewModel conversation, NotifyCollectionChangedEventArgs e)
        {
            if (ReferenceEquals(_renderedConversation, conversation) == false
                || e.NewItems is not { Count: > 0 } newItems
                || e.NewStartingIndex != _transcriptSpans.Count
                || conversation.DisplayMessages.Count != _transcriptSpans.Count + newItems.Count)
            {
                return false;
            }

            foreach (ChatMessage message in newItems)
            {
                var span = BuildTranscriptRow(message, _transcriptSpans.Count > 0 ? _transcriptSpans[^1].Message : null, GetTranscriptBrushes());
                _transcriptSpans.Add(span);
                ChatTranscript.Add(span.Line);
            }

            return true;
        }

        private bool TryReplaceTranscriptRow(ConversationViewModel conversation, NotifyCollectionChangedEventArgs e)
        {
            var row = e.NewStartingIndex;
            if (ReferenceEquals(_renderedConversation, conversation) == false
                || conversation.DisplayMessages.Count != _transcriptSpans.Count
                || row < 0
                || row >= _transcriptSpans.Count)
            {
                return false;
            }

            SetHoveredSender(null);
            SetHoveredTranscriptLink(null);
            _transcriptSpans[row] = BuildTranscriptRow(conversation.DisplayMessages[row], row > 0 ? _transcriptSpans[row - 1].Message : null, GetTranscriptBrushes());
            ChatTranscript.Replace(row, _transcriptSpans[row].Line);
            return true;
        }

        /// <summary>Drops the oldest line when the limit of a chat takes its message away.</summary>
        private bool TryTrimTranscriptFront(ConversationViewModel conversation, NotifyCollectionChangedEventArgs e)
        {
            if (ReferenceEquals(_renderedConversation, conversation) == false
                || e.OldStartingIndex != 0
                || e.OldItems is not { Count: 1 } oldItems
                || _transcriptSpans.Count < 2
                || ReferenceEquals(_transcriptSpans[0].Message, oldItems[0]) == false
                || conversation.DisplayMessages.Count != _transcriptSpans.Count - 1)
            {
                return false;
            }

            _transcriptSpans.RemoveAt(0);
            KeepPlaceWithout(ChatTranscript.RemoveFirst());
            return true;
        }

        private ChatTranscriptSpan BuildTranscriptRow(ChatMessage message, ChatMessage? previous, TranscriptBrushes brushes)
        {
            var line = new ChatLine();
            var style = FontStyle.Normal;
            var weight = FontWeight.Normal;
            ChatLinePart? AddText(string text, IBrush brush, IBrush? background = null) => line.Add(text, brush, background, style, weight);

            void AddDivider(string text, IBrush brush)
            {
                AddText(ChatDividers.Line(text) + "\n", brush);
            }

            if (_viewModel is { Settings.ShowChatDividers: true })
            {
                if (ChatDividers.Day(previous?.Timestamp, message.Timestamp, TrueTime.Now) is { } day)
                {
                    AddDivider(day, brushes.Timestamp);
                }

                if (ReferenceEquals(message, _conversation?.FirstUnseen))
                {
                    AddDivider(ChatDividers.NewMessages, brushes.Mention);
                    _drawnUnseen = message;
                }
            }

            var messageBackground = message.Kind switch
            {
                ChatMessageKind.Error => brushes.ErrorBackground,
                ChatMessageKind.System or ChatMessageKind.Server or ChatMessageKind.Notice => brushes.SystemBackground,
                _ => message.IsOwn == true ? brushes.OwnBackground : null,
            };
            var messageTextBrush = message.IsHistory ? brushes.History : brushes.Text;
            AddText(message.TimestampText, brushes.Timestamp, messageBackground);
            AddText(message.ContextPrefix, brushes.Context, messageBackground);
            var senderStart = line.Length;
            AddText(
                message.SenderLabel,
                message.IsHistory ? brushes.History : ChatSenderBrush(message, brushes),
                messageBackground);
            var senderEnd = line.Length;
            const string objectMarker = " (object)";
            if (message.SenderKind == ChatSenderKind.Object
                && message.SenderSuffix.StartsWith(objectMarker, StringComparison.Ordinal))
            {
                // The object marker is part of the clickable sender target so a blank object
                // name still has a visible way to open the owner's profile.
                AddText(objectMarker, messageTextBrush, messageBackground);
                senderEnd = line.Length;
                AddText(message.IsEmote ? string.Empty : $"{message.SenderSuffix[objectMarker.Length..]} ", messageTextBrush, messageBackground);
            }
            else if (message.IsEmote == false && (message.SenderLabel.Length > 0 || message.SenderSuffix.Length > 0))
            {
                AddText($"{message.SenderSuffix} ", messageTextBrush, messageBackground);
            }

            // An emote and a whisper lean, a shout is bold and nothing else (llchathistory.cpp:1405-1418); the name does neither
            var isShout = message.Kind == ChatMessageKind.Shout;
            style = isShout == false && (message.IsEmote || message.Kind == ChatMessageKind.Whisper) ? FontStyle.Italic : FontStyle.Normal;
            weight = isShout ? FontWeight.Bold : FontWeight.Normal;

            // The message body, with the resident's alert texts on their own background (TA1).
            var alerts = _viewModel is { Settings.ChatAlertHighlight: true } alertModel ? alertModel.ChatAlerts : ChatAlertMatcher.Empty;
            void AddBody(string text, IBrush brush, IBrush? background, List<ChatLinePart>? collected = null)
            {
                var start = 0;
                foreach (var (from, to) in alerts.Find(text))
                {
                    Collect(AddText(text[start..from], brush, background));
                    Collect(AddText(text[from..to], brushes.AlertText, brushes.AlertBackground));
                    start = to;
                }

                Collect(AddText(text[start..], brush, background));

                void Collect(ChatLinePart? part)
                {
                    if (part is not null)
                    {
                        collected?.Add(part);
                    }
                }
            }

            List<ChatTranscriptLink>? rowLinks = null;
            var body = message.MessageText;
            var links = message.Links;
            if (links.Count == 0)
            {
                AddBody(body, messageTextBrush, messageBackground);
            }
            else
            {
                // LLTextBase::appendTextImpl (lltextbase.cpp:2410-2505): the text before each link, then its label in the link
                // style, then an http link's query in grey; name links and <nolink> text are plain.
                var names = _viewModel?.ChatLinkNames;
                var selfId = _viewModel?.SelfId ?? Guid.Empty;
                var cursor = 0;
                foreach (var link in links)
                {
                    AddBody(body[cursor..link.Start], messageTextBrush, messageBackground);
                    cursor = link.End;
                    var label = SlUrlMatcher.ResolveLabel(link, names);
                    if (link.LabelLookup != SlUrlLabelLookup.None)
                    {
                        _transcriptHasLookupLinks = true;
                    }

                    if (link.IsLink == false)
                    {
                        AddBody(label, messageTextBrush, messageBackground);
                        continue;
                    }

                    var safety = LinkSafety.Check(link, label, body);
                    var linkStart = line.Length;
                    // Part of the link for the pointer, so the hover explains the badge.
                    if (LinkBadges.AddTo(line, safety))
                    {
                        AddText(" ", messageTextBrush, messageBackground);
                    }

                    var linkParts = new List<ChatLinePart>(2);
                    IBrush? linkBackground = messageBackground;
                    IBrush linkBrush = brushes.Link;
                    if (link.IsMention == true)
                    {
                        (linkBrush, linkBackground) = link.Id == selfId && selfId != Guid.Empty
                            ? (brushes.SelfMention, brushes.SelfMentionBackground)
                            : (brushes.Mention, brushes.MentionBackground);
                    }

                    AddBody(label, linkBrush, linkBackground, linkParts);
                    AddBody(link.Query, brushes.LinkQuery, linkBackground, linkParts);

                    if (link.Underline == SlUrlUnderline.Always)
                    {
                        foreach (var part in linkParts)
                        {
                            part.IsUnderlined = true;
                        }
                    }

                    if (line.Length > linkStart)
                    {
                        rowLinks ??= [];
                        rowLinks.Add(new ChatTranscriptLink(linkStart, line.Length, link, label, safety, line, linkParts));
                    }
                }

                AddBody(body[cursor..], messageTextBrush, messageBackground);
            }

            if (message.Translation.Length > 0)
            {
                // Plain text also where it looks like a link: what a service answers is not what was said
                AddBody($" ({message.Translation})", brushes.History, messageBackground);
            }

            style = FontStyle.Normal;
            weight = FontWeight.Normal;
            AddText(message.RepeatsText, brushes.Timestamp, messageBackground);

            if (message.IsUndelivered == false)
            {
                return new ChatTranscriptSpan(line, message, senderStart, senderEnd, rowLinks);
            }

            AddText($"  {ChatMessage.UndeliveredText} ", brushes.Error, messageBackground);
            var resendStart = line.Length;
            if (AddText(SendAgain.Replace(' ', '\u00A0'), brushes.Link, messageBackground) is { } resend)
            {
                resend.IsUnderlined = true;
            }

            return new ChatTranscriptSpan(line, message, senderStart, senderEnd, rowLinks, resendStart);
        }

        private TranscriptBrushes GetTranscriptBrushes()
        {
            return _transcriptBrushes ??= new TranscriptBrushes(
                ChatBrush("ViewerChatText", Brushes.Black),
                ChatBrush("ViewerChatTimestamp", Brushes.Gray),
                ChatBrush("ViewerChatContext", Brushes.Gray),
                ChatBrush("ViewerChatHistoryText", Brushes.Gray),
                ChatBrush("ViewerChatSenderNearby", Brushes.SteelBlue),
                ChatBrush("ViewerChatSenderWhisper", Brushes.MediumPurple),
                ChatBrush("ViewerChatSenderShout", Brushes.DarkOrange),
                ChatBrush("ViewerChatSenderDirect", Brushes.SeaGreen),
                ChatBrush("ViewerChatSenderGroup", Brushes.MediumVioletRed),
                ChatBrush("ViewerChatSenderConference", Brushes.Teal),
                ChatBrush("ViewerChatSenderSystem", Brushes.Gray),
                ChatBrush("ViewerChatSenderServer", Brushes.DarkOrange),
                ChatBrush("ViewerChatSenderNotice", Brushes.Olive),
                ChatBrush("ViewerChatSenderPresence", Brushes.SteelBlue),
                ChatBrush("ViewerChatSenderError", Brushes.Firebrick),
                ChatBrush("ViewerChatSenderObject", Brushes.DarkOrange),
                ChatBrush("ViewerChatSenderLinden", Brushes.Green),
                ChatBrush("ViewerChatOwnBackground", Brushes.Transparent),
                ChatBrush("ViewerChatSystemBackground", Brushes.Transparent),
                ChatBrush("ViewerChatErrorBackground", Brushes.Transparent),
                ChatBrush("ViewerChatLink", Brushes.DodgerBlue),
                ChatBrush("ViewerChatLinkQuery", Brushes.Gray),
                ChatBrush("ViewerChatMention", Brushes.DodgerBlue),
                ChatBrush("ViewerChatMentionBackground", Brushes.Transparent),
                ChatBrush("ViewerChatSelfMentionBackground", Brushes.Transparent),
                ChatBrush("ViewerChatAlertBackground", Brushes.Plum),
                ChatBrush("ViewerChatSelfMention", Brushes.DodgerBlue),
                ChatBrush("ViewerChatAlertText", Brushes.Black));
        }

        private IBrush ChatBrush(string key, IBrush fallback)
        {
            return this.TryFindResource(key, out var value) && value is IBrush brush ? brush : fallback;
        }

        private IBrush ChatSenderBrush(ChatMessage message, TranscriptBrushes brushes)
        {
            if (message.SenderKind == ChatSenderKind.Agent && _viewModel?.LabelBrushFor(message.SenderId) is { } labelBrush)
            {
                return labelBrush;
            }

            if (message.SenderKind == ChatSenderKind.Object)
            {
                return brushes.Object;
            }

            if (message.Kind == ChatMessageKind.Server)
            {
                return brushes.Server;
            }

            if (message.SenderKind == ChatSenderKind.System)
            {
                return message.Kind switch
                {
                    ChatMessageKind.Error => brushes.Error,
                    ChatMessageKind.Notice => brushes.Notice,
                    _ => brushes.System,
                };
            }

            if (IsLindenName(message.SenderName) == true)
            {
                return brushes.Linden;
            }

            return message.Kind switch
            {
                ChatMessageKind.Whisper => brushes.Whisper,
                ChatMessageKind.Shout => brushes.Shout,
                ChatMessageKind.Direct => brushes.Direct,
                ChatMessageKind.Group => brushes.Group,
                ChatMessageKind.Conference => brushes.Conference,
                ChatMessageKind.System => brushes.System,
                ChatMessageKind.Server => brushes.Server,
                ChatMessageKind.Notice => brushes.Notice,
                ChatMessageKind.Presence => brushes.Presence,
                ChatMessageKind.Error => brushes.Error,
                _ => brushes.Nearby,
            };
        }

        private sealed record TranscriptBrushes(
            IBrush Text,
            IBrush Timestamp,
            IBrush Context,
            IBrush History,
            IBrush Nearby,
            IBrush Whisper,
            IBrush Shout,
            IBrush Direct,
            IBrush Group,
            IBrush Conference,
            IBrush System,
            IBrush Server,
            IBrush Notice,
            IBrush Presence,
            IBrush Error,
            IBrush Object,
            IBrush Linden,
            IBrush OwnBackground,
            IBrush SystemBackground,
            IBrush ErrorBackground,
            IBrush Link,
            IBrush LinkQuery,
            IBrush Mention,
            IBrush MentionBackground,
            IBrush SelfMentionBackground,
            IBrush AlertBackground,
            IBrush SelfMention,
            IBrush AlertText);

        private static bool IsLindenName(string name)
        {
            return name.EndsWith(" Linden", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Linden Lab", StringComparison.OrdinalIgnoreCase);
        }

        private void OnChatTranscriptTapped(object? sender, TappedEventArgs e)
        {
            if (_viewModel is null
                || ChatTranscript.HasSelection
                || ChatTranscript.TryGetPlace(e.GetPosition(ChatTranscript), out var place, out var onText) == false)
            {
                return;
            }

            e.Handled = UsePlace(_viewModel, place, onText);
        }

        /// <summary>What a click at this place of the text does. False when there is nothing to click.</summary>
        private bool UsePlace(MainViewModel viewModel, ChatPlace place, bool onText)
        {
            var span = _transcriptSpans[place.Line];
            if (IsOnSender(span, place.Offset))
            {
                viewModel.RequestResidentProfile(span.Message.ProfileAgentId, span.Message.SenderLabel);
                return true;
            }

            if (onText && place.Offset >= span.ResendStart && _conversation is { } conversation)
            {
                _ = viewModel.SendAgainAsync(conversation, span.Message);
                return true;
            }

            if (onText && FindTranscriptLink(place) is { } link)
            {
                if (link.Match is GridTimeMatch)
                {
                    _host?.BuildChatLinkMenu(link.Match, link.Label, link.Safety).Open(ChatTranscript);
                    return true;
                }

                _ = _host?.OpenChatLinkAsync(link.Match, link.Label, link.Safety);
                return true;
            }

            return false;
        }

        /// <summary>Clicks a word of the last message with <paramref name="text"/>, as drawn (diagnostics).</summary>
        internal bool ClickWord(string text, string word)
        {
            var row = _transcriptSpans.FindLastIndex(span => span.Message.Text.Contains(text, StringComparison.OrdinalIgnoreCase));
            var offset = row < 0 ? -1 : _transcriptSpans[row].Line.Text.LastIndexOf(word, StringComparison.Ordinal);
            return offset >= 0 && _viewModel is { } viewModel && UsePlace(viewModel, new ChatPlace(row, offset), onText: true);
        }

        private void OnChatTranscriptPointerMoved(object? sender, PointerEventArgs e)
        {
            var hasPlace = ChatTranscript.TryGetPlace(e.GetPosition(ChatTranscript), out var place, out var onText);
            var hovered = hasPlace && IsOnSender(_transcriptSpans[place.Line], place.Offset) ? _transcriptSpans[place.Line].Message : null;
            var link = hasPlace && onText && hovered is null ? FindTranscriptLink(place) : null;
            SetHoveredSender(hovered is { SenderKind: ChatSenderKind.Agent } ? hovered : null);
            SetHoveredTranscriptLink(link);
            var isOnResend = hasPlace && onText && place.Offset >= _transcriptSpans[place.Line].ResendStart;
            ChatTranscript.Cursor = hovered is not null || link is not null || isOnResend ? HandCursor : TextCursor;
        }

        private void OnChatTranscriptPointerExited(object? sender, PointerEventArgs e)
        {
            SetHoveredSender(null);
            SetHoveredTranscriptLink(null);
        }

        private void OnChatTranscriptContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (_conversation is not { } conversation)
            {
                return;
            }

            ChatMessage? message = null;
            if (e.TryGetPosition(ChatTranscript, out var point)
                && ChatTranscript.TryGetPlace(point, out var place, out var onText))
            {
                // A right-click on a link opens that link's menu (the menu_url_*.xml menus), as the official text controls do.
                if (onText && FindTranscriptLink(place) is { } link)
                {
                    var linkMenu = _host?.BuildChatLinkMenu(link.Match, link.Label, link.Safety);
                    linkMenu?.Open(ChatTranscript);
                    e.Handled = true;
                    return;
                }

                message = _transcriptSpans[place.Line].Message;
            }

            if (message is null && ChatTranscript.HasSelection)
            {
                message = _transcriptSpans[ChatTranscript.SelectionStart.Line].Message;
            }

            message ??= conversation.DisplayMessages.LastOrDefault();
            var menu = BuildTranscriptMenu(message);
            menu.Open(ChatTranscript);
            e.Handled = true;
        }

        /// <summary>The menu of the last message with <paramref name="text"/> (diagnostics).</summary>
        internal IReadOnlyList<string> UseMessageMenu(string text, string choose)
        {
            var message = _conversation?.DisplayMessages.LastOrDefault(entry => entry.Text.Contains(text, StringComparison.OrdinalIgnoreCase));
            var items = message is null ? [] : BuildTranscriptMenu(message).Items.OfType<MenuItem>().ToArray();
            items.FirstOrDefault(item => choose.Length > 0 && string.Equals(item.Header as string, choose, StringComparison.Ordinal))
                ?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            return items.Select(static item => item.Header as string ?? string.Empty).ToArray();
        }

        /// <summary>Raised with a quote to put above what is typed.</summary>
        internal event Action<string>? QuoteRequested;

        /// <summary>What is selected when it is a part of this message, or all of it.</summary>
        private string SelectedPartOf(ChatMessage message)
        {
            var selected = LinkMarks.Remove(ChatTranscript.SelectedText).Trim();
            return selected.Length > 0 && message.Text.Contains(selected, StringComparison.Ordinal) ? selected : message.Text;
        }

        private ContextMenu BuildTranscriptMenu(ChatMessage? message)
        {
            var menu = new ContextMenu();
            if (message is { IsUndelivered: true } && _viewModel is { } sender && _conversation is { } sentTo)
            {
                var again = new MenuItem { Header = SendAgain };
                again.Click += (_, _) => _ = sender.SendAgainAsync(sentTo, message);
                menu.Items.Add(again);
            }

            var hasSelection = ChatTranscript.HasSelection;
            var copy = new MenuItem
            {
                Header = hasSelection ? "Copy" : "Copy this message",
                IsEnabled = hasSelection || message is not null,
            };
            copy.Click += (_, _) =>
            {
                if (hasSelection)
                {
                    ChatTranscript.Copy();
                }
                else if (message is not null)
                {
                    CopyMessage(message);
                }
            };
            menu.Items.Add(copy);
            if (message is { Kind: <= ChatMessageKind.Conference, Text.Length: > 0 } && _conversation is { CanType: true })
            {
                var quote = new MenuItem { Header = "Quote" };
                var quoted = SelectedPartOf(message);
                quote.Click += (_, _) => QuoteRequested?.Invoke(ChatQuote.Of(message.SenderLabel, quoted));
                menu.Items.Add(quote);
            }

            var selectAll = new MenuItem { Header = "Select all" };
            selectAll.Click += (_, _) => ChatTranscript.SelectAll();
            menu.Items.Add(selectAll);
            if (_viewModel is { IsConnected: true } keeper && _conversation is { } shown && message is not null)
            {
                var isKept = keeper.IsKept(shown, message);
                var keep = new MenuItem { Header = isKept ? "Stop keeping this message" : "Keep this message" };
                keep.Click += (_, _) => keeper.SetKept(shown, message, isKept == false);
                menu.Items.Add(keep);
            }

            if (_viewModel is { CanTranslateChat: true } viewModel && _conversation is { } conversation && message is { Translation.Length: 0 })
            {
                var translate = new MenuItem { Header = $"Translate into {viewModel.TranslationLanguageName}" };
                translate.Click += async (_, _) => await viewModel.TranslateMessageAsync(conversation, message, isAsked: true);
                menu.Items.Add(translate);
            }

            if (message is { IsSenderInteractive: true })
            {
                menu.Items.Add(new Separator());
                _host?.AddChatSenderActions(menu, message);
            }

            AddChatParticipantsMenu(menu);
            return menu;
        }

        private void AddChatParticipantsMenu(ContextMenu menu)
        {
            if (_conversation is not { } conversation)
            {
                return;
            }

            var participants = conversation.DisplayMessages
                .Where(message => message.IsSenderInteractive)
                .GroupBy(message => message.ProfileAgentId)
                .Select(group => group.First())
                .Take(50)
                .ToArray();
            if (participants.Length == 0)
            {
                return;
            }

            var people = new MenuItem { Header = "People in this chat" };
            foreach (var participant in participants)
            {
                var item = new MenuItem
                {
                    Header = participant.SenderKind == ChatSenderKind.Object
                        ? $"{participant.SenderLabel} (object owner)"
                        : participant.SenderLabel,
                };
                item.Click += (_, _) => _viewModel?.RequestResidentProfile(
                    participant.ProfileAgentId,
                    participant.SenderLabel);
                people.Items.Add(item);
            }

            menu.Items.Add(new Separator());
            menu.Items.Add(people);
        }

        private static bool IsOnSender(ChatTranscriptSpan span, int offset) => span.Message.IsSenderInteractive && offset >= span.SenderStart && offset < span.SenderEnd;

        private ChatTranscriptLink? FindTranscriptLink(ChatPlace place)
        {
            return _transcriptSpans[place.Line].Links?.FirstOrDefault(link => place.Offset >= link.Start && place.Offset < link.End);
        }

        // The hover shows the true address in large letters (LinkBadges.CreateHover); agent /about and /inspect links underline
        // only under the pointer (LLUrlEntryAgent::underlineOnHoverOnly, llurlentry.cpp:745-750).
        private void SetHoveredTranscriptLink(ChatTranscriptLink? link)
        {
            if (ReferenceEquals(_hoveredTranscriptLink, link) == true)
            {
                return;
            }

            if (_hoveredTranscriptLink is { Match.Underline: SlUrlUnderline.OnHover } previous)
            {
                ChatTranscript.SetUnderlined(previous.Line, previous.Parts, underlined: false);
            }

            _hoveredTranscriptLink = link;
            if (link is { Match.Underline: SlUrlUnderline.OnHover })
            {
                ChatTranscript.SetUnderlined(link.Line, link.Parts, underlined: true);
            }

            // Closed first: an open tip keeps the content it was opened with.
            ToolTip.SetIsOpen(ChatTranscript, false);
            ToolTip.SetTip(ChatTranscript, link is null ? null : LinkBadges.CreateHover(link.Match, link.Safety));
            ToolTip.SetIsOpen(ChatTranscript, link is not null);
        }

        /// <summary>
        /// Diagnostics: hovers the last transcript link whose address holds <paramref name="url"/> (empty ends the hover) and
        /// reports whether its tip opened.
        /// </summary>
        internal bool HoverTranscriptLink(string url)
        {
            var link = url.Length == 0
                ? null
                : _transcriptSpans.SelectMany(span => span.Links ?? []).LastOrDefault(candidate => (candidate.Match.Url.Length == 0 ? candidate.Label : candidate.Match.Url).Contains(url, StringComparison.OrdinalIgnoreCase));
            SetHoveredTranscriptLink(link);
            return ToolTip.GetIsOpen(ChatTranscript);
        }

        /// <summary>The transcript text drawn as an alert highlight, for diagnostics.</summary>
        internal IReadOnlyList<string> DescribeAlertHighlights()
        {
            var background = GetTranscriptBrushes().AlertBackground;
            return _transcriptSpans
                .SelectMany(span => span.Line.Parts.Where(part => ReferenceEquals(part.Background, background)).Select(part => span.Line.Text.Substring(part.Start, part.Length)))
                .ToArray();
        }

        /// <summary>The links of the selected conversation's last rows, for the diagnostics <c>chatLinks</c> snapshot.</summary>
        internal object DescribeTranscriptLinks(int rows)
        {
            var conversation = _conversation;
            if (conversation is null || _viewModel is not { } viewModel)
            {
                return new { rows = Array.Empty<object>() };
            }

            var messages = conversation.DisplayMessages;
            var selected = messages.Skip(Math.Max(0, messages.Count - Math.Clamp(rows, 1, 200)))
                .Where(message => message.Links.Count > 0)
                .Select(message => new
                {
                    text = message.MessageText,
                    links = message.Links.Select(link => new
                    {
                        kind = link.Kind.ToString(),
                        start = link.Start,
                        length = link.Length,
                        url = link.Url,
                        label = SlUrlMatcher.ResolveLabel(link, viewModel.ChatLinkNames),
                        query = link.Query,
                        tooltip = link.Tooltip,
                        isLink = link.IsLink,
                        underline = link.Underline.ToString(),
                        id = link.Id,
                    }).ToArray(),
                })
                .ToArray();
            var rendered = _transcriptSpans.Sum(span => span.Links?.Count ?? 0);
            return new { rows = selected, renderedLinks = rendered };
        }
    }
}
