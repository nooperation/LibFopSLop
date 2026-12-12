using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>Rasterized RGBA pixels for one name tag, in top-down row order.</summary>
    /// <remarks>
    /// The pixels are premultiplied alpha (the RenderTargetBitmap/WriteableBitmap format), so the
    /// viewport blends the tag quads with <c>glBlendFunc(GL_ONE, GL_ONE_MINUS_SRC_ALPHA)</c>.
    /// </remarks>
    public sealed record WorldNameTagTextureData(int Width, int Height, byte[] Rgba);

    /// <summary>
    /// Draws the floating name tag into a bitmap with Avalonia's RenderTargetBitmap: a black
    /// translucent rounded bubble with a subtle border and top band, the display name centered in
    /// pale green, and the smaller username line below in the same hue dimmed to 83% (the official
    /// viewer's <c>username_color = name_tag_color * 0.83f</c>).
    /// </summary>
    public static class WorldNameTagTextureFactory
    {
        /// <summary>
        /// True when the returned pixels are premultiplied alpha. The viewport's name-tag pass must
        /// use GL_ONE / GL_ONE_MINUS_SRC_ALPHA blending while this stays true.
        /// </summary>
        internal const bool OutputIsPremultipliedAlpha = true;

        // Sizes in DIPs; multiplied by the window render scaling when rasterized so the tag stays
        // the same physical size on high-DPI screens.
        private const double DisplayFontSize = 15;
        private const double UsernameFontSize = 12;
        private const double HorizontalPadding = 12;
        private const double VerticalPadding = 6;
        private const double LineGap = 2;
        private const double CornerRadius = 7;
        private const double MaximumTextWidth = 240;

        private static readonly IBrush DisplayNameBrush = new ImmutableSolidColorBrush(Color.Parse("#CCE5A0"));
        private static readonly IBrush UsernameBrush = new ImmutableSolidColorBrush(Color.Parse("#AABE8D"));
        private static readonly IBrush BackgroundBrush = new ImmutableSolidColorBrush(Color.FromArgb(204, 0, 0, 0));
        private static readonly IBrush TopBandBrush = new ImmutableSolidColorBrush(Color.FromArgb(14, 255, 255, 255));
        private static readonly IPen BorderPen = new Pen(new ImmutableSolidColorBrush(Color.FromArgb(40, 255, 255, 255)), 1);

        /// <summary>
        /// Rasterizes a tag for the given lines at <paramref name="pixelScale"/> device pixels per
        /// DIP. Returns null when there is no primary line. The status line (Away / Do Not Disturb)
        /// and the group title are drawn above the name in that order, as
        /// LLVOAvatar::idleUpdateNameTagText adds them. The bitmap includes the bubble, so the
        /// viewport draws it as a single textured screen-space quad.
        /// </summary>
        public static WorldNameTagTextureData? Create(string primaryLine, string secondaryLine, string statusLine, string titleLine, double pixelScale)
        {
            if (string.IsNullOrWhiteSpace(primaryLine))
            {
                return null;
            }

            var scale = Math.Clamp(double.IsFinite(pixelScale) ? pixelScale : 1.0, 0.5, 4.0);
            var status = string.IsNullOrWhiteSpace(statusLine)
                ? null
                : CreateText(statusLine.Trim(), UsernameFontSize * scale, UsernameBrush, scale);
            var title = string.IsNullOrWhiteSpace(titleLine)
                ? null
                : CreateText(titleLine.Trim(), UsernameFontSize * scale, UsernameBrush, scale);
            var primary = CreateText(primaryLine.Trim(), DisplayFontSize * scale, DisplayNameBrush, scale);
            var secondary = string.IsNullOrWhiteSpace(secondaryLine)
                ? null
                : CreateText(secondaryLine.Trim(), UsernameFontSize * scale, UsernameBrush, scale);

            var textWidth = Math.Max(
                primary.Width,
                Math.Max(title?.Width ?? 0, Math.Max(status?.Width ?? 0, secondary?.Width ?? 0)));
            var width = Math.Max(1, (int)Math.Ceiling(textWidth + 2 * HorizontalPadding * scale));
            var height = Math.Max(
                1,
                (int)Math.Ceiling(2 * VerticalPadding * scale
                    + (status is null ? 0 : status.Height + LineGap * scale)
                    + (title is null ? 0 : title.Height + LineGap * scale)
                    + primary.Height
                    + (secondary is null ? 0 : LineGap * scale + secondary.Height)));
            var pixelSize = new PixelSize(width, height);
            using var renderTarget = new RenderTargetBitmap(pixelSize, new Vector(96, 96));
            using (var context = renderTarget.CreateDrawingContext())
            {
                var bounds = new Rect(0.5, 0.5, width - 1, height - 1);
                var rounded = new RoundedRect(bounds, CornerRadius * scale, CornerRadius * scale);
                context.DrawRectangle(BackgroundBrush, BorderPen, rounded);
                // The official bubble paints a faint rounded "label top" band over the upper half.
                using (context.PushClip(rounded))
                {
                    context.FillRectangle(TopBandBrush, new Rect(0, 0, width, Math.Ceiling(height * 0.45)));
                }

                var y = VerticalPadding * scale;
                if (status is not null)
                {
                    context.DrawText(status, new Point((width - status.Width) / 2, y));
                    y += status.Height + LineGap * scale;
                }

                if (title is not null)
                {
                    context.DrawText(title, new Point((width - title.Width) / 2, y));
                    y += title.Height + LineGap * scale;
                }

                context.DrawText(primary, new Point((width - primary.Width) / 2, y));
                if (secondary is not null)
                {
                    y += primary.Height + LineGap * scale;
                    context.DrawText(secondary, new Point((width - secondary.Width) / 2, y));
                }
            }

            using var readback = new WriteableBitmap(pixelSize, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using var framebuffer = readback.Lock();
            renderTarget.CopyPixels(framebuffer);
            return new WorldNameTagTextureData(width, height, CopyRgba(framebuffer, width, height));
        }

        private static FormattedText CreateText(string text, double fontSize, IBrush brush, double scale)
        {
            var formatted = new FormattedText(
                text,
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                Typeface.Default,
                fontSize,
                brush);
            var maximumWidth = MaximumTextWidth * scale;
            if (formatted.Width > maximumWidth)
            {
                formatted.MaxTextWidth = maximumWidth;
                formatted.Trimming = TextTrimming.CharacterEllipsis;
            }

            return formatted;
        }

        /// <summary>
        /// Copies a BGRA framebuffer into tightly packed RGBA rows for a GL texture upload. Color
        /// channels are not un-premultiplied: the pass blends with GL_ONE as documented above.
        /// </summary>
        internal static byte[] CopyRgba(ILockedFramebuffer framebuffer, int width, int height)
        {
            var rowBytes = width * 4;
            var sourceRow = new byte[Math.Max(rowBytes, framebuffer.RowBytes)];
            var rgba = new byte[checked(rowBytes * height)];
            var bgra = framebuffer.Format == PixelFormat.Bgra8888;
            for (var y = 0; y < height; y++)
            {
                var source = IntPtr.Add(framebuffer.Address, y * framebuffer.RowBytes);
                Marshal.Copy(source, sourceRow, 0, Math.Min(sourceRow.Length, framebuffer.RowBytes));
                var destination = y * rowBytes;
                for (var x = 0; x < width; x++)
                {
                    var sourceIndex = x * 4;
                    var destinationIndex = destination + sourceIndex;
                    rgba[destinationIndex] = bgra ? sourceRow[sourceIndex + 2] : sourceRow[sourceIndex];
                    rgba[destinationIndex + 1] = sourceRow[sourceIndex + 1];
                    rgba[destinationIndex + 2] = bgra ? sourceRow[sourceIndex] : sourceRow[sourceIndex + 2];
                    rgba[destinationIndex + 3] = sourceRow[sourceIndex + 3];
                }
            }

            return rgba;
        }
    }
}
