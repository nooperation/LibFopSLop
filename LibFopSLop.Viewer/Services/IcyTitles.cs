using System.Text;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Takes the song titles out of a Shoutcast or Icecast stream. After every <c>icy-metaint</c> bytes of audio comes one
    /// length byte, counted in sixteens, and that much text: <c>StreamTitle='Artist - Song';StreamUrl='...';</c>.
    /// </summary>
    internal sealed class IcyTitles(int interval)
    {
        private const string TitleStart = "StreamTitle='";

        private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        private readonly byte[] _text = new byte[255 * 16];
        private readonly int _interval = interval;
        private int _audioLeft = interval;
        private int _textLength;
        private int _textFilled;

        /// <summary>The title that came last; empty when the station sent an empty one.</summary>
        public string Title { get; private set; } = string.Empty;

        /// <summary>Moves the audio in <paramref name="data"/> to its front and returns how many bytes of it there are.</summary>
        public int KeepAudio(Span<byte> data)
        {
            var kept = 0;
            var position = 0;
            while (position < data.Length)
            {
                if (_audioLeft > 0)
                {
                    var audio = Math.Min(_audioLeft, data.Length - position);
                    data.Slice(position, audio).CopyTo(data[kept..]);
                    kept += audio;
                    position += audio;
                    _audioLeft -= audio;
                    continue;
                }

                if (_textLength == 0)
                {
                    _textLength = data[position++] * 16;
                    _textFilled = 0;
                }
                else
                {
                    var text = Math.Min(_textLength - _textFilled, data.Length - position);
                    data.Slice(position, text).CopyTo(_text.AsSpan(_textFilled));
                    _textFilled += text;
                    position += text;
                }

                if (_textFilled == _textLength)
                {
                    Title = ReadTitle(_text.AsSpan(0, _textLength)) ?? Title;
                    _textLength = 0;
                    _audioLeft = _interval;
                }
            }

            return kept;
        }

        private static string? ReadTitle(ReadOnlySpan<byte> bytes)
        {
            bytes = bytes.TrimEnd((byte)0);
            string text;
            try
            {
                text = StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                text = Encoding.Latin1.GetString(bytes);
            }

            var start = text.IndexOf(TitleStart, StringComparison.OrdinalIgnoreCase);
            if (start < 0)
            {
                return null;
            }

            // A title may hold an apostrophe, so only one before a semicolon ends it
            start += TitleStart.Length;
            var end = text.IndexOf("';", start, StringComparison.Ordinal);
            return (end < 0 ? text[start..].TrimEnd('\'') : text[start..end]).Trim();
        }
    }
}
