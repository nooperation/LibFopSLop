using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What was paid and received, kept in the account's folder.</summary>
    public sealed partial class MainViewModel
    {
        private readonly MoneyLog _moneyLog = new();
        private readonly BalanceReconciler _balanceReconciler = new();
        private DispatcherTimer? _balanceTimer;
        private string? _moneyLogPath;
        private Task _moneyLogWrite = Task.CompletedTask;

        /// <summary>Raised on the UI thread after a payment or a cleared list.</summary>
        public event EventHandler? MoneyLogChanged;

        /// <summary>Newest first; names that <c>@shownames</c> hides are left out.</summary>
        public IReadOnlyList<MoneyLogEntry> FindPayments(DateTimeOffset? since, string? text)
        {
            return _moneyLog.Find(since, text)
                .Select(entry => entry.PartyIsGroup == false && RlvHidesName(entry.PartyId) ? entry with { PartyName = "Someone" } : entry)
                .ToArray();
        }

        private async Task LoadMoneyLogAsync()
        {
            var path = Path.Combine(ViewerPaths.AccountDirectory(_settings.PathAccountName), MoneyLog.FileName);
            _moneyLogPath = path;
            await _moneyLogWrite.ConfigureAwait(true);
            string[] lines;
            try
            {
                lines = await Task.Run(() => File.Exists(path) ? File.ReadAllLines(path) : []).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                DiagnosticsHub.Record("money-log", "The payments could not be read.", new { error = exception.Message });
                return;
            }

            if (_moneyLogPath != path)
            {
                return;
            }

            foreach (var line in lines)
            {
                if (MoneyLog.ParseLine(line) is { } entry)
                {
                    _moneyLog.Add(entry);
                }
            }

            if (lines.Length > MoneyLog.Largest * 2)
            {
                RewriteMoneyLog();
            }

            MoneyLogChanged?.Invoke(this, EventArgs.Empty);
        }

        private void AddPayment(MoneyBalance balance, MoneyTransaction transaction, string partyName, DateTimeOffset when)
        {
            var paid = transaction.SourceId == _selfId;
            if (paid == false && transaction.DestinationId != _selfId)
            {
                return;
            }

            var entry = new MoneyLogEntry(
                balance.TransactionId,
                when,
                paid ? -transaction.Amount : transaction.Amount,
                paid ? transaction.DestinationId : transaction.SourceId,
                paid ? transaction.DestinationIsGroup : transaction.SourceIsGroup,
                partyName,
                NotificationHistoryViewModel.ReasonFromTransactionType(transaction.Type, transaction.ItemDescription),
                balance.Amount);
            AddPayment(entry);
        }

        private void AddPayment(MoneyLogEntry entry)
        {
            if (_moneyLog.Add(entry) == false)
            {
                return;
            }

            if (_moneyLogPath is { } path)
            {
                WriteMoneyLog(() =>
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.AppendAllText(path, MoneyLog.ToLine(entry) + "\n");
                });
            }

            DiagnosticsHub.Record("money-log", "Payment listed.", new { entry.Amount, entry.PartyName, entry.Reason, entry.Balance });
            MoneyLogChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>What a payment the grid reported did to the balance.</summary>
        private void NotePayment(MoneyBalance balance, MoneyTransaction transaction)
        {
            var amount = transaction.SourceId == _selfId ? -transaction.Amount : transaction.DestinationId == _selfId ? transaction.Amount : 0;
            if (balance.Success && amount != 0)
            {
                _balanceReconciler.PaymentReported(balance.TransactionId, amount, DateTimeOffset.Now);
                WatchBalance();
            }
        }

        private void NoteBalanceChange(int change)
        {
            _balanceReconciler.BalanceChanged(change, DateTimeOffset.Now);
            WatchBalance();
        }

        private void WatchBalance()
        {
            if (_balanceTimer is null)
            {
                _balanceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _balanceTimer.Tick += (_, _) => TakeUnexplainedBalance();
            }

            _balanceTimer.Start();
        }

        private void TakeUnexplainedBalance()
        {
            var now = DateTimeOffset.Now;
            var change = _balanceReconciler.Take(now);
            if (change != 0)
            {
                AddPayment(new MoneyLogEntry(Guid.Empty, now, change, Guid.Empty, false, string.Empty, change < 0 ? "a fee, such as an upload" : "balance went up", Balance ?? 0));
            }

            if (_balanceReconciler.Unexplained == 0)
            {
                _balanceTimer?.Stop();
            }
        }

        public void ClearMoneyLog()
        {
            _moneyLog.Clear();
            RewriteMoneyLog();
            MoneyLogChanged?.Invoke(this, EventArgs.Empty);
        }

        private void RewriteMoneyLog()
        {
            if (_moneyLogPath is { } path)
            {
                var lines = _moneyLog.Entries.Select(MoneyLog.ToLine).ToArray();
                WriteMoneyLog(() => File.WriteAllLines(path, lines));
            }
        }

        private void WriteMoneyLog(Action write)
        {
            _moneyLogWrite = _moneyLogWrite.ContinueWith(
                _ =>
                {
                    try
                    {
                        write();
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        DiagnosticsHub.Record("money-log", "The payments could not be saved.", new { error = exception.Message });
                    }
                },
                TaskScheduler.Default);
        }

        private void ForgetMoneyLog()
        {
            _moneyLogPath = null;
            _balanceTimer?.Stop();
            _balanceReconciler.Clear();
            _moneyLog.Clear();
            MoneyLogChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
