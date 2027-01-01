using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The window that opens links and supplies their names (the main window).</summary>
    public interface ILinkHost
    {
        ISlUrlNameSource? LinkNames { get; }

        Guid LinkSelfId { get; }

        /// <summary>Raised when a name a label was waiting for has arrived.</summary>
        event EventHandler? LinkLabelsChanged;

        Task<string> OpenLinkAsync(SlUrlMatch match, string label, LinkSafetyReport safety, bool trusted);

        ContextMenu BuildLinkMenu(SlUrlMatch match, string label, LinkSafetyReport safety, bool trusted);
    }

    /// <summary>
    /// Links in a read-only text block, the way the official text widgets draw and open them (<c>LLTextBase</c> with
    /// <c>parse_urls</c>): <c>LinkText.Text</c> replaces the block's text, scanned with <see cref="SlUrlMatcher"/>, and
    /// <c>LinkText.Trusted</c> is the widget's <c>trusted_content</c>. Untrusted text (chat, profiles, notices, object
    /// and parcel descriptions, scripted dialogs) cannot run the commands the official viewer keeps for the viewer's own
    /// text, and shows no inline icons (lltextbase.cpp:2410-2505, llcommandhandler.cpp:100-170).
    /// </summary>
    public static class LinkText
    {
        private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

        public static readonly AttachedProperty<string?> TextProperty =
            AvaloniaProperty.RegisterAttached<TextBlock, string?>("Text", typeof(LinkText));

        public static readonly AttachedProperty<bool> TrustedProperty =
            AvaloniaProperty.RegisterAttached<TextBlock, bool>("Trusted", typeof(LinkText));

        /// <summary>When the text was written, for the day of a time in it (<see cref="GridTimes"/>); null when that is not known.</summary>
        public static readonly AttachedProperty<DateTimeOffset?> WrittenAtProperty =
            AvaloniaProperty.RegisterAttached<TextBlock, DateTimeOffset?>("WrittenAt", typeof(LinkText));

        private static readonly AttachedProperty<LinkState?> StateProperty =
            AvaloniaProperty.RegisterAttached<TextBlock, LinkState?>("State", typeof(LinkText));

        static LinkText()
        {
            TextProperty.Changed.AddClassHandler<TextBlock>((block, _) => Render(block));
            TrustedProperty.Changed.AddClassHandler<TextBlock>((block, _) => Render(block));
            WrittenAtProperty.Changed.AddClassHandler<TextBlock>((block, _) => Render(block));
        }

        /// <summary>Set by the main window when it starts.</summary>
        public static ILinkHost? Host { get; set; }

        public static string? GetText(TextBlock block) => block.GetValue(TextProperty);

        public static void SetText(TextBlock block, string? value) => block.SetValue(TextProperty, value);

        public static bool GetTrusted(TextBlock block) => block.GetValue(TrustedProperty);

        public static void SetTrusted(TextBlock block, bool value) => block.SetValue(TrustedProperty, value);

        public static DateTimeOffset? GetWrittenAt(TextBlock block) => block.GetValue(WrittenAtProperty);

        public static void SetWrittenAt(TextBlock block, DateTimeOffset? value) => block.SetValue(WrittenAtProperty, value);

        /// <summary>The links drawn in a block now, for diagnostics.</summary>
        public static IReadOnlyList<(SlUrlMatch Match, string Label)> RenderedLinks(TextBlock block)
        {
            return block.GetValue(StateProperty)?.Links.Select(link => (link.Match, link.Label)).ToArray()
                ?? [];
        }

        /// <summary>Diagnostics: every link-text block in the open windows, with its trust and links.</summary>
        public static IReadOnlyList<object> DescribeOpenWindows()
        {
            if (global::Avalonia.Application.Current?.ApplicationLifetime is not global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            {
                return [];
            }

            var result = new List<object>();
            foreach (var window in desktop.Windows)
            {
                foreach (var block in window.GetVisualDescendants().OfType<TextBlock>())
                {
                    var text = GetText(block);
                    if (string.IsNullOrEmpty(text) == true)
                    {
                        continue;
                    }

                    result.Add(new
                    {
                        window = window.Title,
                        name = global::Avalonia.Automation.AutomationProperties.GetName(block),
                        visible = block.IsEffectivelyVisible,
                        trusted = GetTrusted(block),
                        text = text.Length > 160 ? text[..160] : text,
                        links = RenderedLinks(block).Select(link => new { kind = link.Match.Kind.ToString(), label = link.Label, url = link.Match.Url }).ToArray(),
                    });
                }
            }

            return result;
        }

        /// <summary>A link as an entry of a menu, with everything that can be done with it: the way to a link without a mouse.</summary>
        internal static MenuItem EntryFor(ILinkHost host, SlUrlMatch match, string label, LinkSafetyReport safety, bool trusted)
        {
            var entry = new MenuItem { Header = new TextBlock { Text = $"Link: {label}", MaxWidth = 420, TextTrimming = TextTrimming.CharacterEllipsis } };
            AutomationProperties.SetName(entry, $"{(safety.HasWarning ? "Suspicious link" : "Link")}: {label}");
            AutomationProperties.SetHelpText(entry, match.Url);
            var menu = host.BuildLinkMenu(match, label, safety, trusted);
            var choices = menu.Items.ToArray();
            menu.Items.Clear();
            foreach (var choice in choices)
            {
                entry.Items.Add(choice);
            }

            return entry;
        }

        private static void Render(TextBlock block)
        {
            var state = block.GetValue(StateProperty);
            if (state is null)
            {
                state = new LinkState(block);
                block.SetValue(StateProperty, state);
            }

            state.Render();
        }

        private sealed record RenderedLink(int Start, int End, SlUrlMatch Match, string Label, LinkSafetyReport Safety, IReadOnlyList<Run> Runs);

        private sealed class LinkState
        {
            private readonly TextBlock _block;
            private readonly List<RenderedLink> _links = [];
            private ILinkHost? _subscribedHost;
            private RenderedLink? _hovered;
            private bool _waitsForNames;
            private bool _isTabStop;

            public LinkState(TextBlock block)
            {
                _block = block;
                block.AddHandler(InputElement.PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
                block.AddHandler(InputElement.PointerExitedEvent, (_, _) => SetHovered(null), RoutingStrategies.Bubble);
                block.AddHandler(InputElement.TappedEvent, OnTapped, RoutingStrategies.Bubble, handledEventsToo: true);
                block.AddHandler(Control.ContextRequestedEvent, OnContextRequested, RoutingStrategies.Tunnel);
                block.KeyDown += OnKeyDown;
                block.AttachedToVisualTree += (_, _) => OnAttached();
                block.DetachedFromVisualTree += (_, _) =>
                {
                    SetHovered(null);
                    Unsubscribe();
                };
                if (TopLevel.GetTopLevel(block) is not null)
                {
                    Subscribe();
                }
            }

            public IReadOnlyList<RenderedLink> Links => _links;

            public void Render()
            {
                RenderText();
                OfferKeyboard();
            }

            /// <summary>
            /// Tab stops at a text with links, and Enter shows them. Not in the row of a list, where the arrow keys would stop working:
            /// the window shows that text elsewhere too.
            /// </summary>
            private void OfferKeyboard()
            {
                var wanted = _links.Count > 0 && _block.FindAncestorOfType<ListBoxItem>() is null;
                if (wanted)
                {
                    AutomationProperties.SetHelpText(_block, SpokenMessage.Help(_links.Count, isFirst: false));
                }
                else if (_isTabStop)
                {
                    _block.ClearValue(AutomationProperties.HelpTextProperty);
                }

                if (_block is not SelectableTextBlock && wanted != _isTabStop)
                {
                    _block.Focusable = wanted;
                }

                _isTabStop = wanted;
            }

            private void OnKeyDown(object? sender, KeyEventArgs e)
            {
                if (_isTabStop == false || e.Key is not (Key.Enter or Key.Space) || e.KeyModifiers != KeyModifiers.None || Host is not { } host)
                {
                    return;
                }

                e.Handled = true;
                var menu = new ContextMenu();
                foreach (var link in _links)
                {
                    menu.Items.Add(EntryFor(host, link.Match, link.Label, link.Safety, GetTrusted(_block)));
                }

                menu.Open(_block);
            }

            private void RenderText()
            {
                // Closes the hover of a link that is about to go.
                SetHovered(null);
                _links.Clear();
                _waitsForNames = false;
                var text = GetText(_block) ?? string.Empty;
                var trusted = GetTrusted(_block);
                var matches = text.Length == 0 ? [] : GridTimes.AddTo(SlUrlMatcher.FindAll(text, trusted), text, GetWrittenAt(_block));
                var inlines = _block.Inlines;
                if (matches.Count == 0 || inlines is null)
                {
                    _block.Inlines?.Clear();
                    _block.Text = text;
                    return;
                }

                var host = Host;
                var names = host?.LinkNames;
                var selfId = host?.LinkSelfId ?? Guid.Empty;
                var linkBrush = Brush("ViewerChatLink", Brushes.DodgerBlue);
                var queryBrush = Brush("ViewerChatLinkQuery", Brushes.Gray);
                var mentionBrush = Brush("ViewerChatMention", Brushes.DodgerBlue);
                var selfMentionBrush = Brush("ViewerChatSelfMention", Brushes.DodgerBlue);
                var mentionBackground = Brush("ViewerChatMentionBackground", Brushes.Transparent);
                var selfMentionBackground = Brush("ViewerChatSelfMentionBackground", Brushes.Transparent);
                var position = 0;
                var runs = new List<Inline>();
                Run? Add(string value, IBrush? foreground = null, IBrush? background = null)
                {
                    if (value.Length == 0)
                    {
                        return null;
                    }

                    var run = new Run(value);
                    if (foreground is not null)
                    {
                        run.Foreground = foreground;
                    }

                    if (background is not null)
                    {
                        run.Background = background;
                    }

                    runs.Add(run);
                    position += value.Length;
                    return run;
                }

                var cursor = 0;
                foreach (var match in matches)
                {
                    Add(text[cursor..match.Start]);
                    cursor = match.End;
                    var label = SlUrlMatcher.ResolveLabel(match, names);
                    if (match.LabelLookup != SlUrlLabelLookup.None)
                    {
                        _waitsForNames = true;
                    }

                    if (match.IsLink == false)
                    {
                        Add(label);
                        continue;
                    }

                    var safety = LinkSafety.Check(match, label, text);
                    var start = position;
                    if (LinkBadges.CreateRun(safety) is { } badge)
                    {
                        runs.Add(badge);
                        position += badge.Text!.Length;
                        Add(" ");
                    }

                    var linkRuns = new List<Run>(2);
                    var foreground = linkBrush;
                    IBrush? background = null;
                    if (match.IsMention == true)
                    {
                        (foreground, background) = match.Id == selfId && selfId != Guid.Empty
                            ? (selfMentionBrush, selfMentionBackground)
                            : (mentionBrush, mentionBackground);
                    }

                    if (Add(label, foreground, background) is { } labelRun)
                    {
                        linkRuns.Add(labelRun);
                    }

                    if (match.Query.Length > 0 && Add(match.Query, queryBrush, background) is { } queryRun)
                    {
                        linkRuns.Add(queryRun);
                    }

                    if (match.Underline == SlUrlUnderline.Always)
                    {
                        foreach (var run in linkRuns)
                        {
                            run.TextDecorations = TextDecorations.Underline;
                        }
                    }

                    if (position > start)
                    {
                        _links.Add(new RenderedLink(start, position, match, label, safety, linkRuns));
                    }
                }

                Add(text[cursor..]);
                inlines.Clear();
                inlines.AddRange(runs);
            }

            private IBrush Brush(string key, IBrush fallback)
            {
                return _block.TryFindResource(key, _block.ActualThemeVariant, out var value) == true && value is IBrush brush
                    ? brush
                    : fallback;
            }

            private void OnAttached()
            {
                Subscribe();
                if (_waitsForNames == true)
                {
                    // Names that came while the text was out of the window (another tab) were not heard.
                    Render();
                }
                else
                {
                    OfferKeyboard();
                }
            }

            private void Subscribe()
            {
                if (Host is not { } host || ReferenceEquals(_subscribedHost, host) == true)
                {
                    return;
                }

                Unsubscribe();
                _subscribedHost = host;
                host.LinkLabelsChanged += OnLabelsChanged;
            }

            private void Unsubscribe()
            {
                if (_subscribedHost is { } host)
                {
                    host.LinkLabelsChanged -= OnLabelsChanged;
                    _subscribedHost = null;
                }
            }

            private void OnLabelsChanged(object? sender, EventArgs e)
            {
                if (_waitsForNames == true)
                {
                    Render();
                }
            }

            private RenderedLink? LinkAt(Point point)
            {
                if (_links.Count == 0 || _block.TextLayout is not { } layout)
                {
                    return null;
                }

                var local = new Point(point.X - _block.Padding.Left, point.Y - _block.Padding.Top);
                var hit = layout.HitTestPoint(local);
                if (hit.IsInside == false)
                {
                    return null;
                }

                var index = hit.TextPosition;
                foreach (var link in _links)
                {
                    if (index >= link.Start && index < link.End)
                    {
                        return link;
                    }
                }

                return null;
            }

            private void OnPointerMoved(object? sender, PointerEventArgs e)
            {
                SetHovered(LinkAt(e.GetPosition(_block)));
            }

            private void SetHovered(RenderedLink? link)
            {
                if (ReferenceEquals(_hovered, link) == true)
                {
                    return;
                }

                if (_hovered is { Match.Underline: SlUrlUnderline.OnHover } previous)
                {
                    foreach (var run in previous.Runs)
                    {
                        run.TextDecorations = null;
                    }
                }

                _hovered = link;
                if (link is { Match.Underline: SlUrlUnderline.OnHover })
                {
                    foreach (var run in link.Runs)
                    {
                        run.TextDecorations = TextDecorations.Underline;
                    }
                }

                _block.Cursor = link is null ? null : HandCursor;
                // Closed first: an open tip keeps the content it was opened with.
                ToolTip.SetIsOpen(_block, false);
                ToolTip.SetTip(_block, link is null ? null : LinkBadges.CreateHover(link.Match, link.Safety));
                ToolTip.SetIsOpen(_block, link is not null);
            }

            private void OnTapped(object? sender, TappedEventArgs e)
            {
                if (Host is not { } host || LinkAt(e.GetPosition(_block)) is not { } link)
                {
                    return;
                }

                // A drag that selected text is not a click.
                if (_block is SelectableTextBlock selectable && selectable.SelectionStart != selectable.SelectionEnd)
                {
                    return;
                }

                e.Handled = true;
                if (link.Match is GridTimeMatch)
                {
                    host.BuildLinkMenu(link.Match, link.Label, link.Safety, GetTrusted(_block)).Open(_block);
                    return;
                }

                _ = host.OpenLinkAsync(link.Match, link.Label, link.Safety, GetTrusted(_block));
            }

            private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
            {
                if (Host is not { } host
                    || e.TryGetPosition(_block, out var point) == false
                    || LinkAt(point) is not { } link)
                {
                    return;
                }

                e.Handled = true;
                host.BuildLinkMenu(link.Match, link.Label, link.Safety, GetTrusted(_block)).Open(_block);
                DiagnosticsHub.Record("chat-link", "Text link menu opened.", new { kind = link.Match.Kind.ToString() });
            }
        }
    }
}
