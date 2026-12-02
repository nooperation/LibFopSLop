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
            bool showDecline = true)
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
            if (!showAccept && showDecline)
            {
                DeclineButton.Content = declineLabel;
                DeclineButton.IsCancel = true;
            }
        }

        private void OnAcceptClick(object? sender, RoutedEventArgs e)
        {
            Close(true);
        }

        private void OnDeclineClick(object? sender, RoutedEventArgs e)
        {
            Close(false);
        }
    }
}
