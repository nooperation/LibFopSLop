using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Protocol;

namespace LibFopSLop.Phone;

/// <summary>What was paid and received, the newest first, as this app saw it.</summary>
internal sealed class PaymentsPanel : Decorator
{
    private const int RowsAtOnce = 60;
    private const int FewPayments = 12;
    private const int DaysAddedUp = 30;

    private readonly MainViewModel _viewModel;
    private readonly CardStack _cards;
    private readonly PersonPages _people;
    private readonly Action<Guid, string> _openGroup;
    private readonly TextBox _filter = PhoneStyle.SearchBox("Find a name or a reason");
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 24) };
    private int _shown = RowsAtOnce;

    public PaymentsPanel(MainViewModel viewModel, CardStack cards, PersonPages people, Action<Guid, string> openGroup, Action close)
    {
        _viewModel = viewModel;
        _cards = cards;
        _people = people;
        _openGroup = openGroup;
        _filter.Margin = new Thickness(16, 0, 16, 8);
        _filter.TextChanged += (_, _) =>
        {
            _shown = RowsAtOnce;
            Fill();
        };
        var content = new DockPanel();
        DockPanel.SetDock(_filter, Dock.Top);
        content.Children.Add(_filter);
        content.Children.Add(new PageScroller { Content = _list });
        Child = PhoneStyle.PageOf("Payments", close, content);
        AttachedToVisualTree += (_, _) =>
        {
            viewModel.MoneyLogChanged += OnPaymentsChanged;
            Fill();
        };
        DetachedFromVisualTree += (_, _) => viewModel.MoneyLogChanged -= OnPaymentsChanged;
    }

    private void OnPaymentsChanged(object? sender, EventArgs e) => Fill();

    private void Fill()
    {
        var wanted = _filter.Text?.Trim() ?? string.Empty;
        var all = _viewModel.FindPayments(null, null);
        var payments = wanted.Length == 0 ? all : _viewModel.FindPayments(null, wanted);
        _filter.IsVisible = wanted.Length > 0 || all.Count > FewPayments;
        _list.Children.Clear();
        if (wanted.Length == 0)
        {
            _list.Children.Add(Summary(all));
        }

        if (payments.Count == 0)
        {
            _list.Children.Add(NoticePages.Said(wanted.Length > 0
                ? "No payment matches that."
                : "No payments yet. What you pay and receive while this app is signed in is listed here."));
            return;
        }

        foreach (var day in payments.Take(_shown).GroupBy(static entry => entry.When.ToLocalTime().Date))
        {
            _list.Children.Add(PhoneStyle.Heading(ChatPanel.DayOf(day.First().When)));
            foreach (var entry in day)
            {
                _list.Children.Add(RowOf(new MoneyLogRow(entry)));
            }
        }

        if (payments.Count > _shown)
        {
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Down, "Show more", $"{_shown} of {payments.Count}", () =>
            {
                _shown += RowsAtOnce;
                Fill();
            }));
            return;
        }

        if (wanted.Length == 0)
        {
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Close, "Clear the list", "Only on this phone; no money moves", AskToClear, brush: PhoneStyle.Trouble));
        }
    }

    private StackPanel Summary(IReadOnlyList<MoneyLogEntry> payments)
    {
        var (received, paid) = MoneyLog.Totals(payments.Where(static entry => entry.When >= TrueTime.Now.AddDays(-DaysAddedUp)));
        var summary = new StackPanel { Spacing = 2, Margin = new Thickness(16, 8) };
        summary.Children.Add(PhoneStyle.Text(_viewModel.BalanceText, size: 24, isBold: true));
        if (payments.Count > 0)
        {
            summary.Children.Add(PhoneStyle.Text(
                string.Create(CultureInfo.CurrentCulture, $"Last {DaysAddedUp} days: received L${received:N0}, paid L${paid:N0}"), PhoneStyle.Quiet, 14));
        }

        return summary;
    }

    private Button RowOf(MoneyLogRow payment)
    {
        var amount = PhoneStyle.Text(payment.AmountText, isBold: true);
        amount.TextWrapping = TextWrapping.NoWrap;
        amount.VerticalAlignment = VerticalAlignment.Center;
        var detail = payment.Entry.Reason.Length > 0 ? $"{TimeOf(payment)}, {payment.Entry.Reason}" : TimeOf(payment);
        var row = PhoneStyle.Row(payment.Entry.Amount > 0 ? PhoneIcons.Down : PhoneIcons.Up, payment.Title, detail, () => ShowPayment(payment), amount);
        AutomationProperties.SetName(row, $"{payment.Sentence}, {detail}");
        return row;
    }

    private static string TimeOf(MoneyLogRow payment) => payment.Entry.When.LocalDateTime.ToString("t", CultureInfo.CurrentCulture);

    private void ShowPayment(MoneyLogRow payment)
    {
        var entry = payment.Entry;
        var text = $"{(entry.Amount > 0 ? "You received" : "You paid")} {payment.Sum}\n{ChatPanel.DayOf(entry.When)}, {TimeOf(payment)}\n"
            + (entry.Reason.Length > 0 ? $"{entry.Reason}\n" : string.Empty)
            + $"Your balance after it: {payment.BalanceSum}";
        if (entry.PartyId != Guid.Empty && entry.PartyIsGroup == false && _viewModel.RlvHidesName(entry.PartyId) == false)
        {
            _cards.Show(PersonMenu.For(_viewModel, entry.PartyId, payment.Title, _people, text));
            return;
        }

        var choices = new List<CardChoice>();
        if (entry.PartyId != Guid.Empty && entry.PartyIsGroup)
        {
            choices.Add(new CardChoice("About the group", () => _openGroup(entry.PartyId, payment.Title)) { Icon = PhoneIcons.People });
        }

        choices.Add(new CardChoice("Close", static () => { }) { Icon = PhoneIcons.Close });
        _cards.Show(new PhoneCard(nameof(PaymentsPanel), payment.Title, text, choices) { IsMenu = true });
    }

    private void AskToClear() => _cards.Show(new PhoneCard(nameof(AskToClear), "Clear the list of payments?", "It cannot be brought back. Your L$ stay as they are.",
    [
        new CardChoice("Clear", () => _viewModel.ClearMoneyLog()) { IsGrave = true },
        new CardChoice("Cancel", static () => { }),
    ]));
}
