using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>What <see cref="UrlPermissionWindow"/> asks about.</summary>
    /// <param name="Heading">The question.</param>
    /// <param name="Reason">Who wants the address opened.</param>
    /// <param name="Note">What opening it does.</param>
    /// <param name="Message">Text from the object that asks, or empty. Shown as plain text.</param>
    /// <param name="CanStopAsking">Offer to stop asking for clicked links.</param>
    public sealed record UrlPermissionRequest(
        Uri Address,
        UrlUse Use,
        LinkSafetyReport Safety,
        string Heading,
        string Reason,
        string Note,
        string Message = "",
        bool CanStopAsking = false);

    public enum UrlPermissionChoice
    {
        Allow,
        AllowDomain,
        AllowAddress,
        Block,
        BlockDomain,
        BlockAddress,
    }

    /// <param name="Rule">The rule to remember, or null for an answer that holds once.</param>
    public sealed record UrlPermissionAnswer(bool Allowed, UrlRule? Rule, bool StopAsking);

    /// <summary>
    /// Asks before anything connects to an address the resident did not type (LS4, UF2, UF3). Closing the window blocks once.
    /// </summary>
    public partial class UrlPermissionWindow : Window
    {
        private readonly UrlPermissionRequest? _request;

        public UrlPermissionWindow()
        {
            InitializeComponent();
        }

        public UrlPermissionWindow(UrlPermissionRequest request)
            : this()
        {
            _request = request;
            Title = request.Heading;
            HeadingText.Text = request.Heading;
            ReasonText.Text = request.Reason;
            ReasonText.IsVisible = request.Reason.Length > 0;
            NoteText.Text = request.Note;
            MessagePanel.IsVisible = request.Message.Length > 0;
            // Plain text: a real Second Life link in a script's message would lend its badge to the address below.
            MessageText.Text = request.Message;
            HostText.Text = request.Safety.Host;
            var address = LinkBadges.CreateAddress(request.Address.AbsoluteUri, request.Safety, 18);
            AutomationProperties.SetName(address, "Full address: " + LinkSafety.TrueAddress(request.Address));
            AddressHost.Content = address;
            LinkBadges.AddStatus(StatusPanel, request.Safety);
            StatusPanel.IsVisible = StatusPanel.Children.Count > 0;
            StopAskingBox.IsVisible = request.CanStopAsking;

            var allowDomain = UrlRules.AllowDomain(request.Address);
            var blockDomain = UrlRules.BlockDomain(request.Address);
            SetButton(AllowButton, "Allow this time");
            SetButton(AllowDomainButton, $"Always allow {allowDomain}");
            SetButton(AllowAddressButton, "Always allow this exact address");
            SetButton(BlockButton, "Block this time");
            SetButton(BlockDomainButton, $"Always block {blockDomain}");
            SetButton(BlockAddressButton, "Always block this exact address");
            // The harmless answer has the focus, so a stray Enter or Space does not connect.
            Opened += (_, _) => BlockButton.Focus();
        }

        internal UrlPermissionRequest? Request => _request;

        /// <summary>The button texts, for diagnostics.</summary>
        internal IReadOnlyList<string> ButtonTexts =>
        [
            .. new[] { AllowButton, AllowDomainButton, AllowAddressButton, BlockButton, BlockDomainButton, BlockAddressButton }
                .Select(button => AutomationProperties.GetName(button) ?? string.Empty),
        ];

        /// <summary>Answers as the matching button does.</summary>
        internal void Answer(UrlPermissionChoice choice, bool? stopAsking = null)
        {
            if (_request is null)
            {
                return;
            }

            if (stopAsking is { } stop)
            {
                StopAskingBox.IsChecked = stop;
            }

            Close(CreateAnswer(_request, choice, StopAskingBox.IsVisible == true && StopAskingBox.IsChecked == true));
        }

        /// <summary>The answer a button gives. Only an allowed link can stop the question.</summary>
        internal static UrlPermissionAnswer CreateAnswer(UrlPermissionRequest request, UrlPermissionChoice choice, bool stopAsking)
        {
            var allowed = choice is UrlPermissionChoice.Allow or UrlPermissionChoice.AllowDomain or UrlPermissionChoice.AllowAddress;
            var rule = choice switch
            {
                UrlPermissionChoice.AllowDomain => new UrlRule { Allow = true, Scope = UrlRuleScope.Domain, Pattern = UrlRules.AllowDomain(request.Address), Use = request.Use },
                UrlPermissionChoice.AllowAddress => new UrlRule { Allow = true, Scope = UrlRuleScope.Address, Pattern = UrlRules.AddressPattern(request.Address), Use = request.Use },
                UrlPermissionChoice.BlockDomain => new UrlRule { Scope = UrlRuleScope.Domain, Pattern = UrlRules.BlockDomain(request.Address), Use = request.Use },
                UrlPermissionChoice.BlockAddress => new UrlRule { Scope = UrlRuleScope.Address, Pattern = UrlRules.AddressPattern(request.Address), Use = request.Use },
                _ => null,
            };
            return new UrlPermissionAnswer(allowed, rule, allowed && stopAsking);
        }

        private static void SetButton(Button button, string text)
        {
            // A TextBlock, so an underscore in a host is not read as an access key and a long host wraps.
            button.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
            AutomationProperties.SetName(button, text);
        }

        private void OnAllow(object? sender, RoutedEventArgs e) => Answer(UrlPermissionChoice.Allow);

        private void OnAllowDomain(object? sender, RoutedEventArgs e) => Answer(UrlPermissionChoice.AllowDomain);

        private void OnAllowAddress(object? sender, RoutedEventArgs e) => Answer(UrlPermissionChoice.AllowAddress);

        private void OnBlock(object? sender, RoutedEventArgs e) => Answer(UrlPermissionChoice.Block);

        private void OnBlockDomain(object? sender, RoutedEventArgs e) => Answer(UrlPermissionChoice.BlockDomain);

        private void OnBlockAddress(object? sender, RoutedEventArgs e) => Answer(UrlPermissionChoice.BlockAddress);
    }
}
