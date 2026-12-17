using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>Rasterized RGBA pixels for one object hover text, in top-down row order.</summary>
    /// <remarks>
    /// Premultiplied alpha (the RenderTargetBitmap/WriteableBitmap format); the viewport's text pass
    /// blends with <c>glBlendFunc(GL_ONE, GL_ONE_MINUS_SRC_ALPHA)</c>.
    /// </remarks>
    public sealed record WorldHoverTextTextureData(int Width, int Height, byte[] Rgba);

    /// <summary>
    /// Draws llSetText hover text into a bitmap for the screen-space text pass. The official viewer
    /// renders object text through LLHUDText in the object's TextColor (with the wire alpha un-flipped
    /// by the client) plus a black drop shadow; this factory bakes the colored text and shadow into a
    /// transparent bitmap so the pass draws one textured quad. Like LLHUDText every line is centred,
    /// long lines wrap on word boundaries at 1000 px with no ellipsis (HUD_TEXT_MAX_WIDTH_NO_BUBBLE,
    /// llhudtext.cpp:55,279-290), and the 1 px drop shadow uses the text alpha (llhudtext.cpp:135).
    /// </summary>
    public static class WorldHoverTextTextureFactory
    {
        internal const bool OutputIsPremultipliedAlpha = true;

        private const double FontSize = 14;
        private const double ShadowOffset = 1;
        private const double Padding = 2;
        private const double LineGap = 1;
        private const double MaximumTextWidth = 1000;

        /// <summary>
        /// Rasterizes the text at <paramref name="pixelScale"/> device pixels per DIP. Returns null for
        /// whitespace or fully transparent colors. Newlines start new lines like LLHUDText.
        /// </summary>
        public static WorldHoverTextTextureData? Create(string text, Vector4 color, double pixelScale)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            var alpha = Math.Clamp(float.IsFinite(color.W) ? color.W : 1f, 0f, 1f);
            if (alpha <= 0.01f)
            {
                return null;
            }

            var scale = Math.Clamp(double.IsFinite(pixelScale) ? pixelScale : 1.0, 0.5, 4.0);
            var brush = new ImmutableSolidColorBrush(Color.FromArgb(
                ToByte(alpha),
                ToByte(color.X),
                ToByte(color.Y),
                ToByte(color.Z)));
            // LLHUDText's drop shadow is black at the text alpha.
            var shadow = new ImmutableSolidColorBrush(Color.FromArgb(ToByte(alpha), 0, 0, 0));

            var lines = text.Replace("\r", string.Empty, StringComparison.Ordinal)
                .Split('\n');
            // First pass: wrap each line at the 1000 px limit to find the widest wrapped line.
            var width = 0.0;
            foreach (var line in lines)
            {
                width = Math.Max(width, CreateText(line, brush, scale, MaximumTextWidth * scale).Width);
            }

            // Second pass: lay every line out centred in that width. Greedy wrapping at a limit no
            // smaller than the widest wrapped line keeps the same breaks as the 1000 px pass.
            var layoutWidth = Math.Max(1.0, Math.Ceiling(width));
            var formatted = new List<FormattedText>(lines.Length);
            var height = 0.0;
            var first = true;
            foreach (var line in lines)
            {
                var entry = CreateText(line, brush, scale, layoutWidth);
                formatted.Add(entry);
                height += first ? entry.Height : LineGap * scale + entry.Height;
                first = false;
            }

            if (formatted.Count == 0 || width <= 0 || height <= 0)
            {
                return null;
            }

            var bitmapWidth = Math.Max(1, (int)Math.Ceiling(layoutWidth + 2 * Padding * scale + ShadowOffset * scale));
            var bitmapHeight = Math.Max(1, (int)Math.Ceiling(height + 2 * Padding * scale + ShadowOffset * scale));
            var pixelSize = new PixelSize(bitmapWidth, bitmapHeight);
            using var renderTarget = new RenderTargetBitmap(pixelSize, new global::Avalonia.Vector(96, 96));
            using (var context = renderTarget.CreateDrawingContext())
            {
                var y = Padding * scale;
                for (var lineIndex = 0; lineIndex < formatted.Count; lineIndex++)
                {
                    var entry = formatted[lineIndex];
                    var x = Padding * scale;
                    var shadowed = CreateText(lines[lineIndex], shadow, scale, layoutWidth);
                    context.DrawText(shadowed, new Point(x + ShadowOffset * scale, y + ShadowOffset * scale));
                    context.DrawText(entry, new Point(x, y));
                    y += entry.Height;
                    if (lineIndex < formatted.Count - 1)
                    {
                        y += LineGap * scale;
                    }
                }
            }

            using var readback = new WriteableBitmap(pixelSize, new global::Avalonia.Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using var framebuffer = readback.Lock();
            renderTarget.CopyPixels(framebuffer);
            return new WorldHoverTextTextureData(bitmapWidth, bitmapHeight, WorldNameTagTextureFactory.CopyRgba(framebuffer, bitmapWidth, bitmapHeight));
        }

        private static FormattedText CreateText(string text, IBrush brush, double scale, double maximumWidth)
        {
            var formatted = new FormattedText(
                text.Length == 0 ? " " : text,
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                Typeface.Default,
                FontSize * scale,
                brush)
            {
                // Word-boundary wrapping (maxDrawableChars WORD_BOUNDARY_IF_POSSIBLE), centred lines.
                MaxTextWidth = maximumWidth,
                TextAlignment = TextAlignment.Center,
            };
            return formatted;
        }

        private static byte ToByte(float value)
        {
            return (byte)Math.Clamp((int)MathF.Round(value * byte.MaxValue), 0, byte.MaxValue);
        }
    }
}
