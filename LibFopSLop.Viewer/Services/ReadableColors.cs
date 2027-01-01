using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Colours that can be read on each other, after the contrast rules of WCAG 2: 4.5 to 1 for text, 3 to 1 for the edge of a
    /// field. Computed, because every theme can be changed by the user, and a colour that is fine as text may not be as a background.
    /// </summary>
    public static class ReadableColors
    {
        public const double ForText = 4.5;
        public const double ForEdges = 3;
        private const int Steps = 20;

        /// <summary>From 1 (the same) to 21 (black and white). Both must be opaque, see <see cref="Over"/>.</summary>
        public static double Contrast(Color one, Color other)
        {
            var (first, second) = (Luminance(one), Luminance(other));
            return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
        }

        /// <summary>What a see-through colour looks like on another.</summary>
        public static Color Over(Color color, Color under) => Mix(under, Color.FromRgb(color.R, color.G, color.B), color.A / 255d);

        /// <summary>Black or white, whichever can be read better.</summary>
        public static Color On(Color background) =>
            Contrast(Colors.White, background) >= Contrast(Colors.Black, background) ? Colors.White : Colors.Black;

        /// <summary>The text colour itself (as it looks there, when it is see-through) when it can be read on the background, else the nearest one that can.</summary>
        public static Color Readable(Color text, Color background, double wanted = ForText)
        {
            return FirstThat(Over(text, background), On(background), candidate => Contrast(candidate, background) >= wanted);
        }

        /// <summary>
        /// The background itself when all the texts can be read on it, else one nearer to what lies under it. A text that cannot be
        /// read there either does not count: the background would vanish and help nobody.
        /// </summary>
        public static Color Behind(Color background, Color under, IReadOnlyList<Color> texts)
        {
            Color[] readable = [.. texts.Where(text => Contrast(text, under) >= ForText)];
            return FirstThat(Over(background, under), under, candidate => readable.All(text => Contrast(text, candidate) >= ForText));
        }

        /// <summary>A round or square field with a white letter in it.</summary>
        public static IBrush Tile(string color) => new ImmutableSolidColorBrush(
            FirstThat(Color.Parse(color), Colors.Black, static candidate => Contrast(Colors.White, candidate) >= ForText));

        private static Color FirstThat(Color from, Color to, Func<Color, bool> isGood)
        {
            for (var step = 0; step < Steps; step++)
            {
                var candidate = Mix(from, to, step / (double)Steps);
                if (isGood(candidate))
                {
                    return candidate;
                }
            }

            return to;
        }

        private static Color Mix(Color from, Color to, double share)
        {
            return Color.FromRgb(Part(from.R, to.R), Part(from.G, to.G), Part(from.B, to.B));

            byte Part(byte one, byte other) => (byte)Math.Round(one + ((other - one) * share));
        }

        private static double Luminance(Color color)
        {
            return (0.2126 * Linear(color.R)) + (0.7152 * Linear(color.G)) + (0.0722 * Linear(color.B));

            static double Linear(byte part)
            {
                var value = part / 255d;
                return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            }
        }
    }

    /// <summary>The colours behind the first letter of a name where there is no picture.</summary>
    public static class InitialBrushes
    {
        private static readonly IBrush[] s_all =
        [
            .. new[] { "#3D7DD8", "#25935F", "#B64E86", "#8E6BC8", "#2B8F98", "#C0611F", "#5E6B7A" }.Select(ReadableColors.Tile),
        ];

        /// <summary>Always the same for the same one.</summary>
        public static IBrush Of(Guid id) => s_all[(id.GetHashCode() & 0x7FFFFFFF) % s_all.Length];
    }
}
