using System.Globalization;
using System.Security.Cryptography;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Dice as games write them: "2d6", "d20+3". No text is one die of six sides.</summary>
    public readonly record struct Dice(int Count, int Sides, int Add)
    {
        public const int MostDice = 20;
        public const int MostSides = 1000;

        /// <summary>Reads the dice, or null when the text is no such thing or asks for too many.</summary>
        public static Dice? Parse(string text)
        {
            var body = text.Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
            if (body.Length == 0)
            {
                return new Dice(1, 6, 0);
            }

            var add = 0;
            var sign = body.IndexOfAny(['+', '-']);
            if (sign >= 0)
            {
                if (TryNumber(body[(sign + 1)..], 1_000_000, out add) == false)
                {
                    return null;
                }

                add = body[sign] == '-' ? -add : add;
                body = body[..sign];
            }

            // "20" alone is one die of twenty sides
            var middle = body.IndexOf('d');
            var count = 1;
            return (middle <= 0 || TryNumber(body[..middle], MostDice, out count)) && count > 0
                && TryNumber(body[(middle + 1)..], MostSides, out var sides) && sides > 1
                ? new Dice(count, sides, add)
                : null;
        }

        private static bool TryNumber(string text, int most, out int number) =>
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number <= most;

        /// <summary>Throws the dice and says what fell, as an emote.</summary>
        public string Throw() => Describe([.. Enumerable.Range(0, Count).Select(ThrowOne)]);

        private int ThrowOne(int index) => RandomNumberGenerator.GetInt32(1, Sides + 1);

        internal string Describe(IReadOnlyList<int> fallen)
        {
            var total = fallen.Sum() + Add;
            var extra = Add == 0 ? string.Empty : Add > 0 ? $" + {Add}" : $" - {-Add}";
            var parts = Count == 1 && Add == 0 ? string.Empty : $"{string.Join(" + ", fallen)}{extra} = ";
            return $"/me rolls {(Count == 1 ? string.Empty : Count)}d{Sides}{extra.Replace(" ", string.Empty, StringComparison.Ordinal)}: {parts}{total}";
        }
    }
}
