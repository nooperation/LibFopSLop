using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record PayWindowResult(int Amount, string Description);

    /// <summary>What the pay window needs to know.</summary>
    /// <param name="AskPrices">For an object only: the prices its script set.</param>
    /// <param name="AskOwner">For an object only: who gets the money; empty when unknown.</param>
    public sealed record PayWindowRequest(
        string TargetName,
        int? Balance,
        int SuggestedAmount,
        int ConfirmAbove,
        bool MessageAllowed = true,
        Func<CancellationToken, Task<string>>? AskOwner = null,
        Func<CancellationToken, Task<PayChoices>>? AskPrices = null);

    public partial class PayWindow : Window
    {
        private readonly CancellationTokenSource _closed = new();
        private readonly PayWindowRequest? _request;
        private bool _isAsking;
        private string _ownerName = string.Empty;

        public PayWindow()
        {
            InitializeComponent();
        }

        public PayWindow(PayWindowRequest request)
            : this()
        {
            _request = request;
            var isObject = request.AskPrices is not null;
            TargetText.Text = $"Pay {request.TargetName}";
            BalanceText.Text = $"Current balance: {(request.Balance is { } balance ? Money(balance) : "unknown")}";
            // RLV @sendim: the payment message is an IM to the resident, so it is locked when they may not be sent one
            // (llfloaterpay.cpp payment_message, RlvActions::canSendIM). An object gets none.
            DescriptionBox.IsEnabled = request.MessageAllowed;
            DescriptionPanel.IsVisible = isObject == false;
            SpokenQuestion.Explain(AmountBox, $"{TargetText.Text}.", $"{BalanceText.Text}.", "Payments cannot be undone.");
            Closed += (_, _) => _closed.Cancel();
            if (request.AskPrices is { } askPrices)
            {
                AmountPanel.IsVisible = false;
                PayButton.IsVisible = false;
                StatusText.IsVisible = true;
                StatusText.Text = "Asking the object for its prices…";
                Opened += async (_, _) => await ShowPricesAsync(askPrices);
                if (request.AskOwner is { } askOwner)
                {
                    Opened += async (_, _) => await ShowOwnerAsync(askOwner);
                }
            }
            else
            {
                Show(PayChoices.ForResident);
                Opened += (_, _) => FocusAmount();
            }
        }

        private static string Money(int amount) => $"L${amount.ToString("N0", CultureInfo.CurrentCulture)}";

        private async Task ShowOwnerAsync(Func<CancellationToken, Task<string>> askOwner)
        {
            try
            {
                _ownerName = await askOwner(_closed.Token);
                OwnerText.Text = $"The money goes to the owner, {_ownerName}.";
                OwnerText.IsVisible = _ownerName.Length > 0;
            }
            catch (OperationCanceledException)
            {
                // The window was closed, or no answer came in time
            }
        }

        private async Task ShowPricesAsync(Func<CancellationToken, Task<PayChoices>> askPrices)
        {
            try
            {
                var choices = await askPrices(_closed.Token);
                if (_closed.IsCancellationRequested)
                {
                    return;
                }

                StatusText.IsVisible = choices.IsEmpty || choices == PayChoices.Unknown;
                StatusText.Text = choices.IsEmpty ? "This object does not take money now." : "The object did not tell its price. You can type an amount.";
                Show(choices);
                FocusAmount();
            }
            catch (OperationCanceledException)
            {
                // The window was closed
            }
        }

        private void Show(PayChoices choices)
        {
            QuickButtons.Children.Clear();
            foreach (var amount in choices.Buttons)
            {
                var button = new Button { Content = Money(amount), MinWidth = 80 };
                AutomationProperties.SetName(button, $"Pay {Money(amount)}");
                button.Click += async (_, _) => await PayAsync(amount);
                QuickButtons.Children.Add(button);
            }

            QuickButtons.IsVisible = choices.Buttons.Count > 0;
            AmountPanel.IsVisible = choices.CanTypeAmount;
            PayButton.IsVisible = choices.CanTypeAmount;
            var suggested = _request is { SuggestedAmount: > 0 } request ? request.SuggestedAmount : choices.Amount;
            if (suggested > 0)
            {
                AmountBox.Text = suggested.ToString(CultureInfo.InvariantCulture);
            }
        }

        private void FocusAmount()
        {
            if (AmountPanel.IsVisible)
            {
                AmountBox.Focus();
                AmountBox.SelectAll();
            }
        }

        private void ShowError(string text)
        {
            ErrorText.Text = text;
            ErrorText.IsVisible = true;
        }

        private async void OnPayClick(object? sender, RoutedEventArgs e)
        {
            var problem = PayChoices.Problem(AmountBox.Text, _request?.Balance, out var amount);
            if (problem.Length > 0)
            {
                ShowError(problem);
                AmountBox.Focus();
                return;
            }

            await PayAsync(amount);
        }

        private async Task PayAsync(int amount)
        {
            if (_request is not { } request || _isAsking)
            {
                return;
            }

            if (request.Balance is { } balance && amount > balance)
            {
                ShowError($"You do not have {Money(amount)}.");
                return;
            }

            if (PayChoices.NeedsConfirmation(amount, request.ConfirmAbove))
            {
                _isAsking = true;
                var payee = _ownerName.Length > 0 ? $"{_ownerName} for {request.TargetName}" : request.TargetName;
                var isSure = await new ConfirmWindow("Pay", $"Confirm that you want to pay {Money(amount)} to {payee}.", "Pay", "Cancel").ShowDialog<bool>(this);
                _isAsking = false;
                if (isSure == false)
                {
                    return;
                }
            }

            var description = DescriptionPanel.IsVisible && DescriptionBox.IsEnabled ? DescriptionBox.Text?.Trim() : null;
            Close(new PayWindowResult(amount, description ?? string.Empty));
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            Close(null);
        }
    }
}
