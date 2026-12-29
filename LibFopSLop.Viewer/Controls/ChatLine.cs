using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>A part of a line drawn one way.</summary>
    public sealed class ChatLinePart(int start, int length, IBrush foreground, IBrush? background, FontStyle style, FontWeight weight)
    {
        public int Start { get; } = start;

        public int Length { get; } = length;

        public IBrush Foreground { get; } = foreground;

        public IBrush? Background { get; } = background;

        public FontStyle Style { get; } = style;

        public FontWeight Weight { get; } = weight;

        public bool IsUnderlined { get; set; }
    }

    /// <summary>One entry of <see cref="ChatLines"/>; it may wrap and may hold line breaks.</summary>
    public sealed class ChatLine
    {
        private readonly System.Text.StringBuilder _text = new();
        private readonly List<ChatLinePart> _parts = [];
        private string? _whole;

        public string Text => _whole ??= _text.ToString();

        public int Length => _text.Length;

        public IReadOnlyList<ChatLinePart> Parts => _parts;

        /// <summary>The size for <see cref="MeasuredWidth"/>, kept when the layout is let go.</summary>
        internal double Height { get; set; }

        internal double NaturalWidth { get; set; }

        internal double MeasuredWidth { get; set; } = double.NaN;

        internal bool IsOneRow { get; set; }

        internal TextLayout? Layout { get; set; }

        /// <summary>Null for empty text. Only before the line is shown.</summary>
        public ChatLinePart? Add(string text, IBrush foreground, IBrush? background = null, FontStyle style = FontStyle.Normal, FontWeight weight = FontWeight.Normal)
        {
            if (text.Length == 0)
            {
                return null;
            }

            var part = new ChatLinePart(_text.Length, text.Length, foreground, background, style, weight);
            _text.Append(text);
            _whole = null;
            _parts.Add(part);
            return part;
        }

        internal void DropLayout()
        {
            Layout?.Dispose();
            Layout = null;
        }
    }
}
