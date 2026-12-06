using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LibFopSLop.Avalonia.Views
{
    public partial class OfferWindow : Window
    {
        public OfferWindow()
        {
            InitializeComponent();
            Opened += (_, _) => MessageText.Focus();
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
            string blockLabel = "Block")
            : this()
        {
            Title = title;
            HeadingText.Text = heading;
            SenderText.Text = sender;
            SenderText.IsVisible = !string.IsNullOrWhiteSpace(sender);
            MessageText.Text = message;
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

        /// <summary>True when the reader chose Block; the dialog closes with a decline result.</summary>
        public bool BlockRequested { get; private set; }

        private void OnAcceptClick(object? sender, RoutedEventArgs e)
        {
            Close(true);
        }

        private void OnDeclineClick(object? sender, RoutedEventArgs e)
        {
            Close(false);
        }

        private void OnBlockClick(object? sender, RoutedEventArgs e)
        {
            BlockRequested = true;
            Close(false);
        }
    }
}
