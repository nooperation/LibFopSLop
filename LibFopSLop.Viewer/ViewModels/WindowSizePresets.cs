using System.Globalization;
using System.Text.RegularExpressions;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One Set Window Size choice (floater_window_size.xml combo items).</summary>
    public sealed record WindowSizePreset(string Label, int Width, int Height)
    {
        public string Value => Format(Width, Height);

        public override string ToString() => Label;

        internal static string Format(int width, int height) => string.Create(CultureInfo.InvariantCulture, $"{width} x {height}");
    }

    /// <summary>
    /// Set Window Size (WS1, <c>LLFloaterWindowSize</c>, llfloaterwindowsize.cpp:40-120): the upstream resolution list, the
    /// "<width> x <height>" parser, and the current size listed first when it is not a preset.
    /// </summary>
    public static partial class WindowSizePresets
    {
        public static IReadOnlyList<WindowSizePreset> Standard { get; } =
        [
            new("1000 x 700 (default)", 1000, 700),
            new("1024 x 768 (4:3 XGA)", 1024, 768),
            new("1280 x 720 (16:9 HDTV)", 1280, 720),
            new("1280 x 800 (5:8 WXGA)", 1280, 800),
            new("1280 x 1024 (5:4 SXGA)", 1280, 1024),
            new("1440 x 900 (8:5 WSXGA)", 1440, 900),
            new("1600 x 900 (16:9 HD+)", 1600, 900),
            new("1600 x 1200 (4:3 UXGA)", 1600, 1200),
            new("1680 x 1050 (8:5 WSXGA+)", 1680, 1050),
            new("1920 x 1080 (16:9 HDTV)", 1920, 1080),
            new("1920 x 1200 (8:5 WUXGA)", 1920, 1200),
        ];

        /// <summary>The largest side accepted; LLWindow refuses absurd sizes and so does the OS.</summary>
        public const int MaximumSide = 16384;

        [GeneratedRegex("^([0-9]+)[^0-9]+([0-9]+)$", RegexOptions.CultureInvariant)]
        private static partial Regex SizePattern();

        /// <summary>extractWindowSizeFromString: a whole-string match of (digits)(non-digits)(digits).</summary>
        public static bool TryParse(string? text, out int width, out int height)
        {
            width = 0;
            height = 0;
            var match = text is null ? null : SizePattern().Match(text.Trim());
            if (match is not { Success: true }
                || int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedWidth) == false
                || int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedHeight) == false
                || parsedWidth is <= 0 or > MaximumSide
                || parsedHeight is <= 0 or > MaximumSide)
            {
                return false;
            }

            width = parsedWidth;
            height = parsedHeight;
            return true;
        }

        /// <summary>initWindowSizeControls: the presets, with the current size added on top unless it is one of them.</summary>
        public static (IReadOnlyList<WindowSizePreset> Items, WindowSizePreset Current) ForCurrent(int width, int height)
        {
            var match = Standard.FirstOrDefault(preset => preset.Width == width && preset.Height == height);
            if (match is not null)
            {
                return (Standard, match);
            }

            var current = new WindowSizePreset(WindowSizePreset.Format(width, height), width, height);
            return ([current, .. Standard], current);
        }
    }
}
