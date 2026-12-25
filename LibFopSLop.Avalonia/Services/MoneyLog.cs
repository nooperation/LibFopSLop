using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>One payment. <paramref name="Amount"/> is negative when the user paid.</summary>
    public sealed record MoneyLogEntry(
        Guid TransactionId,
        DateTimeOffset When,
        int Amount,
        Guid PartyId,
        bool PartyIsGroup,
        string PartyName,
        string Reason,
        int Balance);

    /// <summary>
    /// The L$ paid and received by one account, oldest first, kept in a file with one JSON line for each payment. UI thread only;
    /// the caller writes the lines.
    /// </summary>
    public sealed class MoneyLog
    {
        public const string FileName = "money_log.jsonl";

        /// <summary>The most payments that are kept.</summary>
        public const int Largest = 5000;

        private readonly List<MoneyLogEntry> _entries = [];
        private readonly HashSet<Guid> _transactions = [];

        public IReadOnlyList<MoneyLogEntry> Entries => _entries;

        /// <summary>Adds a payment, except one that is there already: the grid can report a transaction twice.</summary>
        public bool Add(MoneyLogEntry entry)
        {
            if (entry.Amount == 0 || (entry.TransactionId != Guid.Empty && _transactions.Add(entry.TransactionId) == false))
            {
                return false;
            }

            var index = _entries.Count;
            while (index > 0 && _entries[index - 1].When > entry.When)
            {
                index--;
            }

            _entries.Insert(index, entry);
            if (_entries.Count > Largest)
            {
                _transactions.Remove(_entries[0].TransactionId);
                _entries.RemoveAt(0);
            }

            return true;
        }

        public void Clear()
        {
            _entries.Clear();
            _transactions.Clear();
        }

        /// <summary>The payments from <paramref name="since"/> on whose name or reason holds <paramref name="text"/>, newest first.</summary>
        public IReadOnlyList<MoneyLogEntry> Find(DateTimeOffset? since, string? text)
        {
            var wanted = text?.Trim() ?? string.Empty;
            return _entries
                .Where(entry => (since is null || entry.When >= since)
                    && (wanted.Length == 0
                        || entry.PartyName.Contains(wanted, StringComparison.CurrentCultureIgnoreCase)
                        || entry.Reason.Contains(wanted, StringComparison.CurrentCultureIgnoreCase)))
                .Reverse()
                .ToArray();
        }

        public static (long Received, long Paid) Totals(IEnumerable<MoneyLogEntry> entries)
        {
            var received = 0L;
            var paid = 0L;
            foreach (var entry in entries)
            {
                if (entry.Amount > 0)
                {
                    received += entry.Amount;
                }
                else
                {
                    paid -= entry.Amount;
                }
            }

            return (received, paid);
        }

        public static string ToLine(MoneyLogEntry entry) => JsonSerializer.Serialize(entry);

        /// <summary>Null for a line that is damaged, such as the last one after a crash.</summary>
        public static MoneyLogEntry? ParseLine(string line)
        {
            try
            {
                var entry = JsonSerializer.Deserialize<MoneyLogEntry>(line);
                return entry is null ? null : entry with { PartyName = entry.PartyName ?? string.Empty, Reason = entry.Reason ?? string.Empty };
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>For a spreadsheet. Names and reasons come from other people, so none may start a formula.</summary>
        public static string ToCsv(IEnumerable<MoneyLogEntry> entries)
        {
            var csv = new StringBuilder("Time,Amount,Name,For,Balance\r\n");
            foreach (var entry in entries)
            {
                csv.Append(entry.When.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(',')
                    .Append(entry.Amount.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(CsvField(entry.PartyName)).Append(',')
                    .Append(CsvField(entry.Reason)).Append(',')
                    .Append(entry.Balance.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            }

            return csv.ToString();
        }

        private static string CsvField(string text)
        {
            var safe = text.Length > 0 && "=+-@\t\r".Contains(text[0]) ? "'" + text : text;
            return $"\"{safe.Replace("\"", "\"\"")}\"";
        }
    }
}
