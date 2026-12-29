using System.Globalization;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>One visited location: title ("Parcel, Region" or "Region"), global position in metres and arrival time.</summary>
    public sealed record TeleportHistoryEntry(string Title, double GlobalX, double GlobalY, double GlobalZ, DateTimeOffset Date)
    {
        /// <summary>The region name when known (our extra <c>region</c> key; official files do not carry it).</summary>
        public string RegionName { get; init; } = string.Empty;

        public ulong RegionHandle => ((ulong)(uint)(Math.Floor(GlobalX / 256.0) * 256.0) << 32) | (uint)(Math.Floor(GlobalY / 256.0) * 256.0);

        public System.Numerics.Vector3 LocalPosition => new(
            (float)(GlobalX - Math.Floor(GlobalX / 256.0) * 256.0),
            (float)(GlobalY - Math.Floor(GlobalY / 256.0) * 256.0),
            (float)GlobalZ);
    }

    /// <summary>
    /// The persistent teleport history (<c>LLTeleportHistoryStorage</c>, <c>llteleporthistorystorage.cpp</c>): rows
    /// kept oldest first, one LLSD notation map per line in <c>teleport_history.txt</c>
    /// (<c>{'date':d"…",'global_pos':[r…,r…,r…],'title':'…'}</c>). Adding a row with the same title within 5 m of an
    /// existing one replaces it but keeps the old position, so repeated history teleports do not climb; rows stay
    /// sorted by date. Not thread-safe: the UI thread owns it and saves a serialized copy elsewhere.
    /// </summary>
    public sealed class TeleportHistoryStore
    {
        public const string FileName = "teleport_history.txt";
        private const double MaximumGlobalOffset = 5.0;

        private readonly List<TeleportHistoryEntry> _items = [];

        public long Revision { get; private set; }

        public int Count => _items.Count;

        /// <summary>Replaces the rows with the parsable lines (malformed lines stop the load, as upstream).</summary>
        public void Load(IEnumerable<string> lines)
        {
            _items.Clear();
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                if (TryParseLine(line, out var entry) == false)
                {
                    break;
                }

                _items.Add(entry);
            }

            _items.Sort(static (a, b) => a.Date.CompareTo(b.Date));
            Revision++;
        }

        public void Add(TeleportHistoryEntry entry)
        {
            for (var index = 0; index < _items.Count; index++)
            {
                var existing = _items[index];
                if (existing.Title == entry.Title && Distance(existing, entry) < MaximumGlobalOffset)
                {
                    entry = entry with { GlobalX = existing.GlobalX, GlobalY = existing.GlobalY, GlobalZ = existing.GlobalZ };
                    _items.RemoveAt(index);
                    break;
                }
            }

            _items.Add(entry);
            if (_items.Count > 1 && _items[^2].Date > entry.Date)
            {
                _items.Sort(static (a, b) => a.Date.CompareTo(b.Date));
            }

            Revision++;
        }

        public bool Remove(TeleportHistoryEntry entry)
        {
            var removed = _items.Remove(entry);
            if (removed)
            {
                Revision++;
            }

            return removed;
        }

        public void Clear()
        {
            _items.Clear();
            Revision++;
        }

        /// <summary>Rows newest first.</summary>
        public IReadOnlyList<TeleportHistoryEntry> Snapshot()
        {
            var result = new TeleportHistoryEntry[_items.Count];
            for (var index = 0; index < result.Length; index++)
            {
                result[index] = _items[_items.Count - 1 - index];
            }

            return result;
        }

        public IReadOnlyList<string> Serialize()
        {
            var lines = new string[_items.Count];
            for (var index = 0; index < lines.Length; index++)
            {
                lines[index] = FormatLine(_items[index]);
            }

            return lines;
        }

        public static string FormatLine(TeleportHistoryEntry entry)
        {
            var map = new Dictionary<string, LlsdXml.Value>(4, StringComparer.Ordinal)
            {
                ["date"] = new LlsdXml.Scalar<DateTimeOffset>(entry.Date.ToUniversalTime()),
                ["global_pos"] = new LlsdXml.Array(
                [
                    new LlsdXml.Scalar<double>(entry.GlobalX),
                    new LlsdXml.Scalar<double>(entry.GlobalY),
                    new LlsdXml.Scalar<double>(entry.GlobalZ),
                ]),
                ["title"] = new LlsdXml.Scalar<string>(entry.Title),
            };
            if (entry.RegionName.Length > 0)
            {
                map["region"] = new LlsdXml.Scalar<string>(entry.RegionName);
            }

            return LlsdNotation.Write(new LlsdXml.Map(map), includeHeader: false);
        }

        public static bool TryParseLine(string line, out TeleportHistoryEntry entry)
        {
            entry = null!;
            if (LlsdNotation.TryRead(line, out var value) == false || value is not LlsdXml.Map map)
            {
                return false;
            }

            var title = map.Entries.GetValueOrDefault("title") is LlsdXml.Scalar<string> text ? text.Data : string.Empty;
            if (map.Entries.GetValueOrDefault("global_pos") is not LlsdXml.Array { Items.Count: 3 } position
                || ReadReal(position.Items[0]) is not { } x
                || ReadReal(position.Items[1]) is not { } y
                || ReadReal(position.Items[2]) is not { } z)
            {
                return false;
            }

            var date = map.Entries.GetValueOrDefault("date") switch
            {
                LlsdXml.Scalar<DateTimeOffset> stamp => stamp.Data,
                LlsdXml.Scalar<string> stampText when DateTimeOffset.TryParse(stampText.Data, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var parsed) => parsed,
                _ => DateTimeOffset.UnixEpoch,
            };
            var region = map.Entries.GetValueOrDefault("region") is LlsdXml.Scalar<string> regionText ? regionText.Data : string.Empty;
            entry = new TeleportHistoryEntry(title, x, y, z, date) { RegionName = region };
            return true;
        }

        private static double? ReadReal(LlsdXml.Value value)
        {
            return value switch
            {
                LlsdXml.Scalar<double> real when double.IsFinite(real.Data) => real.Data,
                LlsdXml.Scalar<int> integer => integer.Data,
                _ => null,
            };
        }

        private static double Distance(TeleportHistoryEntry a, TeleportHistoryEntry b)
        {
            var dx = a.GlobalX - b.GlobalX;
            var dy = a.GlobalY - b.GlobalY;
            var dz = a.GlobalZ - b.GlobalZ;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
    }
}
