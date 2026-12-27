using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// The marks that tell links apart (LS1-LS3): a green badge for Linden Lab sites and an amber one for links that try to
    /// look like something else, plus the large hover text with the true address. A sender cannot draw either badge: chat
    /// text has no way to set a background colour. The colours are fixed for the same reason.
    /// </summary>
    public static class LinkBadges
    {
        private const int LongestShownAddress = 700;

        public static readonly IBrush OfficialBackground = new SolidColorBrush(Color.Parse("#146C43")).ToImmutable();
        public static readonly IBrush OfficialForeground = Brushes.White;
        public static readonly IBrush WarningBackground = new SolidColorBrush(Color.Parse("#FFB900")).ToImmutable();
        public static readonly IBrush WarningForeground = Brushes.Black;

        /// <summary>The user's clock, for the times in Second Life time.</summary>
        public static bool Use24HourClock { get; set; }

        static LinkBadges()
        {
            SelectableTextBlock.CopyingToClipboardEvent.AddClassHandler<SelectableTextBlock>(OnCopying);
        }

        /// <summary>Puts the badge of a link into a chat line; false when it needs none.</summary>
        public static bool AddTo(ChatLine line, LinkSafetyReport report)
        {
            return line.Add(
                LinkMarks.For(report),
                report.HasWarning ? WarningForeground : OfficialForeground,
                report.HasWarning ? WarningBackground : OfficialBackground,
                weight: FontWeight.Bold) is not null;
        }

        /// <summary>The badge run for a link, or null when it needs none.</summary>
        public static Run? CreateRun(LinkSafetyReport report)
        {
            var mark = LinkMarks.For(report);
            if (mark.Length == 0)
            {
                return null;
            }

            return new Run(mark)
            {
                FontWeight = FontWeight.Bold,
                Foreground = report.HasWarning ? WarningForeground : OfficialForeground,
                Background = report.HasWarning ? WarningBackground : OfficialBackground,
            };
        }

        /// <summary>The hover text of a link: its warnings, where it goes, and the full true address in large letters.</summary>
        public static ToolTip CreateHover(SlUrlMatch match, LinkSafetyReport report)
        {
            var stack = new StackPanel { Spacing = 8, Margin = new Thickness(6) };
            if (match is GridTimeMatch time)
            {
                stack.Children.Add(new TextBlock { Text = time.Describe(TrueTime.Now, Use24HourClock), FontSize = 17, TextWrapping = TextWrapping.Wrap });
                return new ToolTip { Content = stack, MaxWidth = 760 };
            }

            AddStatus(stack, report);
            stack.Children.Add(CreateAddress(match.Url, report, 22));
            var note = HoverNote(match, report);
            if (note.Length > 0)
            {
                stack.Children.Add(new TextBlock { Text = note, FontSize = 15, TextWrapping = TextWrapping.Wrap });
            }

            // The theme limits tooltips to a width that would break long addresses into slivers.
            return new ToolTip { Content = stack, MaxWidth = 760 };
        }

        /// <summary>The hover as plain text, for diagnostics.</summary>
        public static string DescribeHover(SlUrlMatch match, LinkSafetyReport report)
        {
            if (match is GridTimeMatch time)
            {
                return time.Describe(TrueTime.Now, Use24HourClock);
            }

            var lines = new List<string>();
            lines.AddRange(LinkSafety.Describe(report));
            if (report.IsOfficial == true)
            {
                lines.Add(OfficialText);
            }

            lines.Add(ShownAddress(match.Url, report));
            lines.Add(HoverNote(match, report));
            return string.Join('\n', lines.Where(line => line.Length > 0));
        }

        /// <summary>The badge line and warning lines above an address, in the hover and the permission window.</summary>
        internal static void AddStatus(Panel panel, LinkSafetyReport report)
        {
            foreach (var warning in LinkSafety.Describe(report))
            {
                panel.Children.Add(new Border
                {
                    Background = WarningBackground,
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(10, 6),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Child = new TextBlock
                    {
                        Text = "\u26A0  " + warning,
                        Foreground = WarningForeground,
                        FontSize = 17,
                        FontWeight = FontWeight.SemiBold,
                        TextWrapping = TextWrapping.Wrap,
                    },
                });
            }

            if (report.IsOfficial == true)
            {
                panel.Children.Add(new Border
                {
                    Background = OfficialBackground,
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(10, 6),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Child = new TextBlock
                    {
                        Text = "\u2713  " + OfficialText,
                        Foreground = OfficialForeground,
                        FontSize = 17,
                        FontWeight = FontWeight.SemiBold,
                        TextWrapping = TextWrapping.Wrap,
                    },
                });
            }
        }

        /// <summary>The full address with its real host in bold.</summary>
        internal static SelectableTextBlock CreateAddress(string url, LinkSafetyReport report, double fontSize)
        {
            var text = ShownAddress(url, report);
            var block = new SelectableTextBlock { FontSize = fontSize, TextWrapping = TextWrapping.Wrap };
            // The host follows "//" and any "name@" part; both are drawn plain so the eye lands on the real site.
            var start = report.IsWeb == true ? text.IndexOf("//", StringComparison.Ordinal) + 2 : -1;
            if (start >= 2 && report.Address is { UserInfo.Length: > 0 })
            {
                start = text.IndexOf('@', start) + 1;
            }

            var end = start < 2 ? -1 : text.IndexOf(report.Host, start, StringComparison.OrdinalIgnoreCase);
            if (end < 0 || report.Host.Length == 0)
            {
                block.Text = text;
                return block;
            }

            block.Inlines ??= [];
            block.Inlines.Add(new Run(text[..end]));
            block.Inlines.Add(new Run(text.Substring(end, report.Host.Length)) { FontWeight = FontWeight.Bold, TextDecorations = TextDecorations.Underline });
            block.Inlines.Add(new Run(text[(end + report.Host.Length)..]));
            return block;
        }

        private const string OfficialText = "Official Second Life site";

        private static string ShownAddress(string url, LinkSafetyReport report)
        {
            var text = report.Address is { } address
                ? LinkSafety.TrueAddress(address)
                : url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) == true ? url[7..] : url;
            return text.Length <= LongestShownAddress
                ? text
                : $"{text[..LongestShownAddress]}... ({text.Length - LongestShownAddress} more characters)";
        }

        private static string HoverNote(SlUrlMatch match, LinkSafetyReport report)
        {
            if (match.Kind == SlUrlKind.Email)
            {
                return "Writes an email in your mail program";
            }

            if (report.IsWeb == true && SlUrl.Parse(match.Url).Type == SlUrlType.Invalid)
            {
                return "Opens in your web browser";
            }

            if (report.IsWeb == false && match.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase) == true)
            {
                return "This address is not valid, so it will not open";
            }

            // Links the viewer handles itself keep the official hint ("Click to teleport to this location").
            return match.Tooltip.Length > 0 && match.Tooltip.Contains("://", StringComparison.Ordinal) == false
                ? match.Tooltip
                : "Opens in this viewer";
        }

        private static void OnCopying(SelectableTextBlock block, RoutedEventArgs e)
        {
            var text = block.SelectedText;
            if (e.Handled == true || text.Contains(LinkMarks.Edge, StringComparison.Ordinal) == false)
            {
                return;
            }

            var clean = LinkMarks.Remove(text);
            if (string.Equals(clean, text, StringComparison.Ordinal) == false && TopLevel.GetTopLevel(block)?.Clipboard is { } clipboard)
            {
                e.Handled = true;
                _ = clipboard.SetTextAsync(clean);
            }
        }
    }
}
