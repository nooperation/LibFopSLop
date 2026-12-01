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

        public PayWindow(string targetName, string balanceText, int suggestedAmount)
            : this()
        {
            TargetText.Text = $"Pay {targetName}";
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

            Close(new PayWindowResult(amount, DescriptionBox.Text?.Trim() ?? string.Empty));
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            Close(null);
        }
    }
}
