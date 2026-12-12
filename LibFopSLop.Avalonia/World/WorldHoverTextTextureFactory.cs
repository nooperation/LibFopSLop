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
    /// transparent bitmap so the pass draws one textured quad.
    /// </summary>
    public static class WorldHoverTextTextureFactory
    {
        internal const bool OutputIsPremultipliedAlpha = true;

        private const double FontSize = 14;
        private const double ShadowOffset = 1;
        private const double Padding = 2;
        private const double LineGap = 1;
        private const double MaximumTextWidth = 240;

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
            // LLHUDText draws a black shadow behind the colored text; keep it translucent so dense
            // scenes do not read as black blocks.
            var shadow = new ImmutableSolidColorBrush(Color.FromArgb(ToByte(alpha * 0.8f), 0, 0, 0));

            var lines = text.Replace("\r", string.Empty, StringComparison.Ordinal)
                .Split('\n');
            var formatted = new List<FormattedText>(lines.Length);
            var width = 0.0;
            var height = 0.0;
            var first = true;
            foreach (var line in lines)
            {
                var entry = CreateText(line, brush, scale);
                formatted.Add(entry);
                width = Math.Max(width, entry.Width);
                height += first ? entry.Height : LineGap * scale + entry.Height;
                first = false;
            }

            if (formatted.Count == 0 || width <= 0 || height <= 0)
            {
                return null;
            }

            var bitmapWidth = Math.Max(1, (int)Math.Ceiling(width + 2 * Padding * scale + ShadowOffset * scale));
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
                    var shadowed = CreateText(lines[lineIndex], shadow, scale);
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

        private static FormattedText CreateText(string text, IBrush brush, double scale)
        {
            var formatted = new FormattedText(
                text.Length == 0 ? " " : text,
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                Typeface.Default,
                FontSize * scale,
                brush);
            var maximumWidth = MaximumTextWidth * scale;
            if (formatted.Width > maximumWidth)
            {
                formatted.MaxTextWidth = maximumWidth;
                formatted.Trimming = TextTrimming.CharacterEllipsis;
            }

            return formatted;
        }

        private static byte ToByte(float value)
        {
            return (byte)Math.Clamp((int)MathF.Round(value * byte.MaxValue), 0, byte.MaxValue);
        }
    }
}
