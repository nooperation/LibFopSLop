using System.Globalization;
using System.Text;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Recently and frequently used emoji (LLFloaterEmojiPicker::onEmojiUsed/loadState/saveState): up to 20 of each,
    /// stored per account as the official comma lists ("code,code" and "code:count,code:count"). On load the frequency
    /// counts are rebased so the least used entry counts 1.
    /// </summary>
    public sealed class EmojiUsageState
    {
        public const int MaximumEntries = 20;
        public const string FileName = "emoji_floater_state.txt";

        private readonly List<int> _recent = new(MaximumEntries + 1);
        private readonly List<(int CodePoint, int Count)> _frequent = new(MaximumEntries + 1);

        public IReadOnlyList<int> Recent => _recent;

        public IReadOnlyList<(int CodePoint, int Count)> Frequent => _frequent;

        public void Use(int codePoint)
        {
            var at = _recent.IndexOf(codePoint);
            if (at != 0)
            {
                if (at > 0)
                {
                    _recent.RemoveAt(at);
                }

                _recent.Insert(0, codePoint);
            }

            var index = _frequent.FindIndex(entry => entry.CodePoint == codePoint);
            if (index >= 0)
            {
                _frequent[index] = (codePoint, _frequent[index].Count + 1);
                while (index > 0 && _frequent[index - 1].Count <= _frequent[index].Count)
                {
                    (_frequent[index - 1], _frequent[index]) = (_frequent[index], _frequent[index - 1]);
                    index--;
                }
            }
            else
            {
                // New entries go before the run of other count-1 entries.
                index = _frequent.Count;
                while (index > 0 && _frequent[index - 1].Count <= 1)
                {
                    index--;
                }

                _frequent.Insert(index, (codePoint, 1));
            }
        }

        public string Serialize()
        {
            var builder = new StringBuilder();
            for (var index = 0; index < Math.Min(_recent.Count, MaximumEntries); index++)
            {
                builder.Append(index == 0 ? string.Empty : ",").Append(_recent[index].ToString(CultureInfo.InvariantCulture));
            }

            builder.Append('\n');
            for (var index = 0; index < Math.Min(_frequent.Count, MaximumEntries); index++)
            {
                builder.Append(index == 0 ? string.Empty : ",")
                    .Append(_frequent[index].CodePoint.ToString(CultureInfo.InvariantCulture))
                    .Append(':')
                    .Append(_frequent[index].Count.ToString(CultureInfo.InvariantCulture));
            }

            return builder.Append('\n').ToString();
        }

        public static EmojiUsageState Parse(string? text)
        {
            var state = new EmojiUsageState();
            if (string.IsNullOrEmpty(text))
            {
                return state;
            }

            var lines = text.Split('\n');
            foreach (var token in lines[0].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code) && code > 0
                    && state._recent.Contains(code) == false)
                {
                    state._recent.Add(code);
                    if (state._recent.Count == MaximumEntries)
                    {
                        break;
                    }
                }
            }

            if (lines.Length > 1)
            {
                foreach (var token in lines[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var pair = token.Split(':');
                    if (pair.Length != 2
                        || int.TryParse(pair[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var code) == false || code <= 0
                        || int.TryParse(pair[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) == false)
                    {
                        continue;
                    }

                    var index = state._frequent.FindIndex(entry => entry.CodePoint == code);
                    if (index >= 0)
                    {
                        state._frequent[index] = (code, state._frequent[index].Count + count);
                    }
                    else
                    {
                        state._frequent.Add((code, count));
                        if (state._frequent.Count == MaximumEntries)
                        {
                            break;
                        }
                    }
                }

                if (state._frequent.Count > 0)
                {
                    var delta = state._frequent[^1].Count - 1;
                    for (var index = 0; index < state._frequent.Count; index++)
                    {
                        state._frequent[index] = (state._frequent[index].CodePoint, Math.Max(0, state._frequent[index].Count - delta));
                    }
                }
            }

            return state;
        }
    }
}
