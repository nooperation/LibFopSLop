using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record MoneyLogRow(MoneyLogEntry Entry)
    {
        public string Title => Entry.PartyId == Guid.Empty ? "Second Life" : Entry.PartyName;

        public string AmountText => (Entry.Amount > 0 ? "+" : "−") + "L$" + Math.Abs((long)Entry.Amount).ToString("N0", CultureInfo.CurrentCulture);

        public string Detail
        {
            get
            {
                var time = Entry.When.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);
                var balance = $"balance L${Entry.Balance.ToString("N0", CultureInfo.CurrentCulture)}";
                return Entry.Reason.Length == 0 ? $"{time}, {balance}" : $"{time}, {Entry.Reason}, {balance}";
            }
        }

        public string AccessibleName => $"{(Entry.Amount > 0 ? "Received from" : "Paid to")} {Title}, L${Math.Abs((long)Entry.Amount)}, {Detail}";
    }

    /// <summary>The L$ paid and received by this account, as this viewer saw them.</summary>
    public partial class MoneyLogWindow : Window
    {
        private readonly MainViewModel? _owner;
        private IReadOnlyList<MoneyLogEntry> _shown = [];

        public MoneyLogWindow()
        {
            InitializeComponent();
        }

        public MoneyLogWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            RangeBox.SelectedIndex = 2;
            owner.MoneyLogChanged += OnMoneyLogChanged;
            Closed += (_, _) => owner.MoneyLogChanged -= OnMoneyLogChanged;
            Fill();
        }

        private void OnMoneyLogChanged(object? sender, EventArgs e) => Fill();

        private void OnRangeChanged(object? sender, SelectionChangedEventArgs e) => Fill();

        private void OnFilterChanged(object? sender, TextChangedEventArgs e) => Fill();

        private void Fill()
        {
            if (_owner is null)
            {
                return;
            }

            var today = DateTimeOffset.Now.Date;
            DateTimeOffset? since = RangeBox.SelectedIndex switch
            {
                0 => new DateTimeOffset(today),
                1 => new DateTimeOffset(today.AddDays(-6)),
                2 => new DateTimeOffset(today.AddDays(-29)),
                _ => null,
            };
            _shown = _owner.FindPayments(since, FilterBox.Text);
            PaymentList.ItemsSource = _shown.Select(static entry => new MoneyLogRow(entry)).ToArray();
            var (received, paid) = MoneyLog.Totals(_shown);
            TotalsText.Text = _shown.Count == 0
                ? "No payments."
                : string.Create(CultureInfo.CurrentCulture, $"Received L${received:N0}, paid L${paid:N0}");
            StatusText.Text = "Seen by this viewer only";
            CopyButton.IsEnabled = _shown.Count > 0;
            ClearButton.IsEnabled = _owner.FindPayments(null, null).Count > 0;
        }

        private async void OnCopyClick(object? sender, RoutedEventArgs e)
        {
            if (Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(MoneyLog.ToCsv(_shown));
                StatusText.Text = $"Copied {_shown.Count} payment{(_shown.Count == 1 ? string.Empty : "s")}.";
            }
        }

        private async void OnClearClick(object? sender, RoutedEventArgs e)
        {
            var question = new ConfirmWindow("Clear payments?", "This deletes the whole list from this computer, not only the payments shown.", "Clear", "Cancel");
            if (await question.ShowDialog<bool>(this))
            {
                _owner?.ClearMoneyLog();
            }
        }

        private void OnPaymentContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (_owner is { } owner
                && (e.Source as global::Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is MoneyLogRow { Entry: { PartyIsGroup: false } entry }
                && entry.PartyId != Guid.Empty)
            {
                ResidentMenu.Build(owner, this, entry.PartyId, entry.PartyName).Open(PaymentList);
                e.Handled = true;
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
