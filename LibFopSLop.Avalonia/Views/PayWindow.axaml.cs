using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record PayWindowResult(int Amount, string Description);

    public partial class PayWindow : Window
    {
        public PayWindow()
        {
            InitializeComponent();
        }

        public PayWindow(string targetName, string balanceText, int suggestedAmount, bool messageAllowed = true)
            : this()
        {
            TargetText.Text = $"Pay {targetName}";
            // RLV @sendim: the payment message is an IM to the resident, so it is locked when they may not be sent one
            // (llfloaterpay.cpp payment_message, RlvActions::canSendIM).
            DescriptionBox.IsEnabled = messageAllowed;
            BalanceText.Text = $"Current balance: {balanceText}";
            if (suggestedAmount > 0)
            {
                AmountBox.Text = suggestedAmount.ToString();
            }

            Opened += (_, _) =>
            {
                AmountBox.Focus();
                AmountBox.SelectAll();
            };
        }

        private void OnPayClick(object? sender, RoutedEventArgs e)
        {
            if (!int.TryParse(AmountBox.Text?.Trim(), out var amount) || amount <= 0)
            {
                ErrorText.Text = "Enter a payment amount greater than zero.";
                ErrorText.IsVisible = true;
                AmountBox.Focus();
                return;
            }

            Close(new PayWindowResult(amount, DescriptionBox.IsEnabled ? DescriptionBox.Text?.Trim() ?? string.Empty : string.Empty));
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            Close(null);
        }
    }
}
