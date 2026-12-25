using System.Collections.ObjectModel;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One line of the group's money: a fee or income of the week, or a payment.</summary>
    public sealed record GroupPaymentRow(string Time, string Text, int Amount)
    {
        public string AmountText => $"L${Amount:N0}";
        public string AccessibleName => $"{Time} {Text}, {AmountText}";

        /// <summary>The words of LLGroupMoneySalesTabEventHandler::processReply (llpanelgrouplandmoney.cpp).</summary>
        public static GroupPaymentRow From(GroupAccountTransaction payment)
        {
            var verb = payment.Type switch
            {
                5000 => "bought",
                5001 => "paid you",
                5006 => "bought pass to",
                5008 => "paid into",
                9003 => "paid fee for event",
                9004 => "paid prize for event",
                _ => string.Empty,
            };
            return new GroupPaymentRow(payment.Time, string.Join(' ', new[] { payment.User, verb, payment.Item }.Where(static part => part.Length > 0)), payment.Amount);
        }
    }

    /// <summary>Weeks of the group's money (SUMMARY_INTERVAL of seven days, eight weeks back).</summary>
    public sealed partial class GroupWindowViewModel
    {
        private const int WeekDays = 7;
        private const int OldestWeek = 8;
        private int _accountWeek;
        private string _paymentsStatus = string.Empty;

        public ObservableCollection<GroupPaymentRow> Payments { get; } = [];
        public AsyncRelayCommand EarlierWeekCommand { get; private set; } = null!;
        public AsyncRelayCommand LaterWeekCommand { get; private set; } = null!;
        public string PaymentsStatus { get => _paymentsStatus; private set => SetProperty(ref _paymentsStatus, value); }

        private void CreatePaymentCommands()
        {
            EarlierWeekCommand = new AsyncRelayCommand(() => ShowWeekAsync(1), () => IsMember && !IsBusy && _accountWeek < OldestWeek, ReportError);
            LaterWeekCommand = new AsyncRelayCommand(() => ShowWeekAsync(-1), () => IsMember && !IsBusy && _accountWeek > 0, ReportError);
        }

        private Task ShowWeekAsync(int step)
        {
            _accountWeek = Math.Clamp(_accountWeek + step, 0, OldestWeek);
            return LoadAccountAsync();
        }

        private async Task LoadPaymentsAsync(SecondLifeClient client, CancellationToken token)
        {
            Payments.Clear();
            PaymentsStatus = "Loading…";
            try
            {
                var details = await client.Groups.GetAccountDetailsAsync(GroupId, WeekDays, _accountWeek, token).ConfigureAwait(true);
                foreach (var row in details.Rows.Where(static row => row.Amount != 0))
                {
                    Payments.Add(new GroupPaymentRow(string.Empty, row.Description, row.Amount));
                }

                var payments = await client.Groups.GetAccountTransactionsAsync(GroupId, WeekDays, _accountWeek, token).ConfigureAwait(true);
                foreach (var payment in payments.Rows.Where(static payment => payment.Amount != 0))
                {
                    Payments.Add(GroupPaymentRow.From(payment));
                }

                PaymentsStatus = $"Week from {payments.StartDate}{(Payments.Count == 0 ? ": nothing was paid." : string.Empty)}";
            }
            catch (Exception exception) when (exception is not OperationCanceledException || token.IsCancellationRequested)
            {
                PaymentsStatus = "The payments are not available to you.";
                DiagnosticsHub.Record("group", "The payments could not be read.", new { group = GroupId, error = exception.Message });
            }
        }
    }
}
