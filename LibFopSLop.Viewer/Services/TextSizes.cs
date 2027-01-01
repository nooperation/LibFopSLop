using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Microsoft.Win32;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// The sizes of all text in the windows, as resources: <c>{DynamicResource Text12}</c> is what has 12 points at a text size of
    /// 100 %. A number in a window would stay small for somebody who needs large text.
    /// </summary>
    public static class TextSizes
    {
        private const double Usual = 14;
        private const double UsualOfHints = 12;

        /// <summary>The sizes there are. Smaller than 12 is hard to read for many, so there is none.</summary>
        public static readonly IReadOnlyList<int> All = [12, 13, 14, 15, 16, 18, 20, 22, 24, 28, 30, 40];

        public static double Applied { get; private set; } = 1;

        /// <summary>"Make text bigger" in the accessibility settings of Windows: 1 to 2.25.</summary>
        public static double OfWindows { get; private set; } = 1;

        /// <returns>Whether it is another one than before.</returns>
        public static bool ReadWindows()
        {
            var before = OfWindows;
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Accessibility");
                    OfWindows = FromPercent(key?.GetValue("TextScaleFactor"));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                }
            }

            return before != OfWindows;
        }

        public static double FromPercent(object? percent) => percent is int value and >= 100 and <= 225 ? value / 100d : 1;

        public static double Of(double size, double scale) => Math.Round(size * scale);

        /// <summary>For a text a control paints itself. What is painted once has to be painted again when <see cref="Applied"/> changes.</summary>
        public static double Painted(double size) => Of(size, Applied);

        /// <summary>For a text or a button made in code, one of <see cref="All"/>.</summary>
        public static T InSize<T>(this T text, int size) where T : Control
        {
            ArgumentNullException.ThrowIfNull(text);
            text.Bind(TextElement.FontSizeProperty, text.GetResourceObservable(NameOf(size)));
            return text;
        }

        public static void Apply(double scale)
        {
            if (Application.Current is { } app && (Applied != scale || app.Resources.ContainsKey(NameOf(All[0])) == false))
            {
                Applied = scale;
                Fill(app.Resources, scale);
            }
        }

        public static void Fill(IResourceDictionary resources, double scale)
        {
            ArgumentNullException.ThrowIfNull(resources);
            foreach (var size in All)
            {
                resources[NameOf(size)] = Of(size, scale);
            }

            resources["LineOfText14"] = Of(20, scale);
            // The name of a region and the position in the toolbar
            resources["RoomForPlace"] = Of(160, scale);
            // What the theme gives buttons, boxes, lists and menus, and hints
            resources["ControlContentThemeFontSize"] = Of(Usual, scale);
            resources["ToolTipContentThemeFontSize"] = Of(UsualOfHints, scale);
        }

        private static string NameOf(int size) => $"Text{size}";
    }
}
