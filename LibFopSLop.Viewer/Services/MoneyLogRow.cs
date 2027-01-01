using System.Globalization;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A payment as the lists of both apps show it.</summary>
    public sealed record MoneyLogRow(MoneyLogEntry Entry)
    {
        public string Sum => $"L${Math.Abs((long)Entry.Amount).ToString("N0", CultureInfo.CurrentCulture)}";

        public string Title => Entry.PartyId == Guid.Empty ? "Second Life" : Entry.PartyName;

        public string AmountText => (Entry.Amount > 0 ? "+" : "−") + Sum;

        public string BalanceSum => $"L${Entry.Balance.ToString("N0", CultureInfo.CurrentCulture)}";

        private string BalanceText => $"balance {BalanceSum}";

        public string Detail
        {
            get
            {
                var time = Entry.When.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);
                return Entry.Reason.Length == 0 ? $"{time}, {BalanceText}" : $"{time}, {Entry.Reason}, {BalanceText}";
            }
        }

        /// <summary>"Received from X, L$5".</summary>
        public string Sentence => $"{(Entry.Amount > 0 ? "Received from" : "Paid to")} {Title}, {Sum}";

        public string AccessibleName => $"{Sentence}, {Detail}";
    }
}
