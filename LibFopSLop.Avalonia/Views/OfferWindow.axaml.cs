using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class OfferWindow : Window
    {
        public OfferWindow()
        {
            InitializeComponent();
            Interruption.BeginAt(this, MessageText);
        }

        public OfferWindow(
            string title,
            string heading,
            string message,
            string sender = "",
            string acceptLabel = "Accept",
            string declineLabel = "Decline",
            bool showAccept = true,
            bool showDecline = true,
            bool showBlock = false,
            string blockLabel = "Block",
            bool trusted = true)
            : this()
        {
            Title = title;
            HeadingText.Text = heading;
            SenderText.Text = sender;
            SenderText.IsVisible = !string.IsNullOrWhiteSpace(sender);
            // LLToastNotifyPanel parses links with trusted_content from isNotificationContentTrusted
            // (lltoastnotifypanel.cpp:309-349), which trusts every offer. Here only the viewer's own and the region's
            // alerts are: an offer shows what a resident or object wrote.
            LinkText.SetTrusted(MessageText, trusted);
            LinkText.SetText(MessageText, message);
            AcceptButton.Content = acceptLabel;
            DeclineButton.Content = declineLabel;
            AutomationProperties.SetName(AcceptButton, acceptLabel);
            AutomationProperties.SetName(DeclineButton, declineLabel);
            AcceptButton.IsVisible = showAccept;
            DeclineButton.IsVisible = showDecline;
            BlockButton.Content = blockLabel;
            BlockButton.IsVisible = showBlock;
            AutomationProperties.SetName(BlockButton, blockLabel);
            if (!showAccept && showDecline)
            {
                DeclineButton.Content = declineLabel;
                DeclineButton.IsCancel = true;
            }
        }

        /// <summary>
        /// A non-modal offer toast (LLToastNotifyPanel). Its buttons answer the offer; closing it unanswered leaves the
        /// offer for the notification well (<see cref="ClosedUnanswered"/>), and answering it elsewhere closes it.
        /// </summary>
        public OfferWindow(PendingOffer offer)
            : this(offer.Title, offer.Heading, offer.Message, offer.Detail, offer.AcceptLabel, offer.DeclineLabel,
                offer.ShowAccept, offer.ShowDecline, offer.ShowBlock,
                trusted: false)
        {
            Offer = offer;
            DeclineButton.IsCancel = false;
            OpenButton.Content = offer.OpenLabel;
            OpenButton.IsVisible = offer.OpenLabel is not null;
            offer.Answered += OnOfferAnswered;
            Closed += (_, _) =>
            {
                offer.Answered -= OnOfferAnswered;
                if (offer.IsAnswered == false)
                {
                    ClosedUnanswered?.Invoke(this, offer);
                }
            };
        }

        public PendingOffer? Offer { get; }

        /// <summary>Raised when the toast closes without an answer, so the offer can wait in the notification well.</summary>
        public event EventHandler<PendingOffer>? ClosedUnanswered;

        /// <summary>True when the reader chose Block; the dialog closes with a decline result.</summary>
        public bool BlockRequested { get; private set; }

        private void OnOfferAnswered(object? sender, OfferChoice choice)
        {
            Dispatcher.UIThread.Post(Close);
        }

        private void Answer(OfferChoice choice, bool dialogResult)
        {
            if (Offer is { } offer)
            {
                _ = offer.RespondAsync(choice);
                return;
            }

            BlockRequested = choice == OfferChoice.Block;
            Close(dialogResult);
        }

        private void OnAcceptClick(object? sender, RoutedEventArgs e) => Answer(OfferChoice.Accept, true);

        private void OnOpenClick(object? sender, RoutedEventArgs e) => Answer(OfferChoice.AcceptAndOpen, true);

        private void OnDeclineClick(object? sender, RoutedEventArgs e) => Answer(OfferChoice.Decline, false);

        private void OnBlockClick(object? sender, RoutedEventArgs e) => Answer(OfferChoice.Block, false);
    }
}
