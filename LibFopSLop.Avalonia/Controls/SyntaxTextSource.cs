using System.Globalization;
using Avalonia.Media.TextFormatting;
using LibFopSLop.Avalonia.Scripting;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// The coloured runs of a script for a text layout. The framework's own source looks through all spans for every run, which for a
    /// script of 64,000 characters took longer than the layout itself; this one finds the span by halving, and ends a run at the line's end.
    /// </summary>
    public sealed class SyntaxTextSource : ITextSource
    {
        private const char ZeroWidthJoiner = '\u200D';

        private readonly string _text;
        private readonly IReadOnlyList<SyntaxSpan> _spans;
        private readonly TextRunProperties _plain;
        private readonly Func<SyntaxColor, TextRunProperties> _propertiesOf;

        /// <summary><paramref name="spans"/> are in the order of the text and do not overlap.</summary>
        public SyntaxTextSource(string text, IReadOnlyList<SyntaxSpan> spans, TextRunProperties plain, Func<SyntaxColor, TextRunProperties> propertiesOf)
        {
            _text = text;
            _spans = spans;
            _plain = plain;
            _propertiesOf = propertiesOf;
        }

        public TextRun? GetTextRun(int textSourceIndex)
        {
            if (textSourceIndex >= _text.Length)
            {
                return null;
            }

            var next = FirstEndingAfter(textSourceIndex);
            var end = _text.Length;
            var properties = _plain;
            if (next < _spans.Count)
            {
                var span = _spans[next];
                if (span.Start <= textSourceIndex)
                {
                    end = span.Start + span.Length;
                    properties = _propertiesOf(span.Color);
                }
                else
                {
                    end = span.Start;
                }
            }

            end = Math.Min(end, _text.Length);
            var lineEnd = _text.IndexOf('\n', textSourceIndex, end - textSourceIndex);
            if (lineEnd >= 0)
            {
                end = lineEnd + 1;
            }

            while (end < _text.Length && BelongsToPrevious(end))
            {
                end++;
            }

            return new TextCharacters(_text.AsMemory(textSourceIndex, end - textSourceIndex), properties);
        }

        /// <summary>
        /// Where the line begins from which on two texts are to be laid out anew: the first line with another character or another colour.
        /// </summary>
        public static int FirstChangedLine(string before, IReadOnlyList<SyntaxSpan> spansBefore, string after, IReadOnlyList<SyntaxSpan> spansAfter)
        {
            var changed = before.AsSpan().CommonPrefixLength(after);
            var most = Math.Min(spansBefore.Count, spansAfter.Count);
            var same = 0;
            while (same < most && spansBefore[same] == spansAfter[same])
            {
                same++;
            }

            if (same < spansBefore.Count)
            {
                changed = Math.Min(changed, spansBefore[same].Start);
            }

            if (same < spansAfter.Count)
            {
                changed = Math.Min(changed, spansAfter[same].Start);
            }

            return changed == 0 ? 0 : after.LastIndexOf('\n', changed - 1) + 1;
        }

        /// <summary>A line break of two characters, or a character shown as one with the one before it, is not divided among runs.</summary>
        private bool BelongsToPrevious(int index)
        {
            var character = _text[index];
            if (character == '\n')
            {
                return _text[index - 1] == '\r';
            }

            if (character < '\u0300')
            {
                return false;
            }

            return character == ZeroWidthJoiner
                || _text[index - 1] == ZeroWidthJoiner
                || char.GetUnicodeCategory(character) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark
                || (char.IsLowSurrogate(character) && char.IsHighSurrogate(_text[index - 1]));
        }

        private int FirstEndingAfter(int index)
        {
            var low = 0;
            var high = _spans.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (_spans[middle].Start + _spans[middle].Length <= index)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return low;
        }
    }
}
