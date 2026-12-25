using System.Globalization;
using System.Text;

namespace LibFopSLop.Protocol
{
    /// <summary>Bounded reader for the LLSD notation format the viewer uses for streaming payloads.</summary>
    public static class LlsdNotation
    {
        private const int MaximumDepth = 32;
        private const int MaximumItems = 4096;

        public static bool TryRead(string text, out LlsdXml.Value value)
        {
            ArgumentNullException.ThrowIfNull(text);
            value = new LlsdXml.Undefined();
            var start = 0;
            var length = text.Length;
            while (length > start && (char.IsWhiteSpace(text[length - 1]) == true || text[length - 1] == '\0'))
            {
                // Uploaded bodies are sometimes NUL padded; the viewer treats the buffer as text.
                length--;
            }

            text = text[..length];
            if (text.TrimStart().StartsWith("<?", StringComparison.Ordinal) == true)
            {
                // Skip the "<? llsd/notation ?>" header the viewer writes.
                var end = text.IndexOf("?>", start, StringComparison.Ordinal);
                if (end < 0)
                {
                    return false;
                }

                start = end + 2;
            }

            var reader = new Reader(text[start..]);
            var items = 0;
            if (reader.TryValue(0, ref items, out var parsed) == false)
            {
                return false;
            }

            if (reader.SkipWhitespace() == false || reader.AtEnd == false)
            {
                return false;
            }

            value = parsed;
            return true;
        }

        /// <summary>The header line the viewer writes for notation payloads (llsdserialize.cpp:63-64, 253-254).</summary>
        public const string Header = "<? llsd/notation ?>";

        /// <summary>Writes the viewer's compact notation form, optionally with its header line.</summary>
        public static string Write(LlsdXml.Value value, bool includeHeader = true)
        {
            ArgumentNullException.ThrowIfNull(value);
            var builder = new StringBuilder();
            if (includeHeader == true)
            {
                builder.Append(Header).Append('\n');
            }

            WriteValue(builder, value, 0);
            return builder.ToString();
        }

        private static void WriteValue(StringBuilder builder, LlsdXml.Value value, int depth)
        {
            if (depth > MaximumDepth)
            {
                throw new ArgumentException("LLSD values nested too deeply.", nameof(value));
            }

            switch (value)
            {
                case LlsdXml.Undefined:
                    builder.Append('!');
                    return;
                case LlsdXml.Map map:
                    builder.Append('{');
                    var first = true;
                    foreach (var entry in map.Entries)
                    {
                        if (first == false)
                        {
                            builder.Append(',');
                        }

                        first = false;
                        builder.Append('\'');
                        WriteEscaped(builder, entry.Key);
                        builder.Append("':");
                        WriteValue(builder, entry.Value, depth + 1);
                    }

                    builder.Append('}');
                    return;
                case LlsdXml.Array array:
                    builder.Append('[');
                    for (var index = 0; index < array.Items.Count; index++)
                    {
                        if (index > 0)
                        {
                            builder.Append(',');
                        }

                        WriteValue(builder, array.Items[index], depth + 1);
                    }

                    builder.Append(']');
                    return;
                case LlsdXml.Scalar<bool> boolean:
                    builder.Append(boolean.Data == true ? "true" : "false");
                    return;
                case LlsdXml.Scalar<int> integer:
                    builder.Append('i').Append(integer.Data.ToString(CultureInfo.InvariantCulture));
                    return;
                case LlsdXml.Scalar<uint> unsigned:
                    builder.Append('i').Append(unsigned.Data.ToString(CultureInfo.InvariantCulture));
                    return;
                case LlsdXml.Scalar<double> real:
                    builder.Append('r').Append(real.Data.ToString("R", CultureInfo.InvariantCulture));
                    return;
                case LlsdXml.Scalar<DateTimeOffset> date:
                    builder.Append("d\"").Append(date.Data.ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", CultureInfo.InvariantCulture)).Append('"');
                    return;
                case LlsdXml.Scalar<Guid> uuid:
                    builder.Append('u').Append(uuid.Data.ToString("D", CultureInfo.InvariantCulture));
                    return;
                case LlsdXml.Scalar<string> text:
                    builder.Append('\'');
                    WriteEscaped(builder, text.Data);
                    builder.Append('\'');
                    return;
                case LlsdXml.Scalar<Uri> uri:
                    builder.Append("l\"");
                    WriteEscaped(builder, uri.Data.ToString());
                    builder.Append('"');
                    return;
                default:
                    throw new ArgumentException($"Unsupported LLSD value type {value.GetType().Name}.", nameof(value));
            }
        }

        private static void WriteEscaped(StringBuilder builder, string text)
        {
            foreach (var character in text)
            {
                switch (character)
                {
                    case '\\':
                        builder.Append("\\\\");
                        break;
                    case '\'':
                        builder.Append("\\'");
                        break;
                    case '\n':
                        builder.Append("\\n");
                        break;
                    case '\t':
                        builder.Append("\\t");
                        break;
                    case '\r':
                        builder.Append("\\r");
                        break;
                    default:
                        builder.Append(character);
                        break;
                }
            }
        }

        private ref struct Reader(string text)
        {
            private readonly string _text = text;
            private int _position;

            public readonly bool AtEnd => _position >= _text.Length;

            public bool SkipWhitespace()
            {
                while (_position < _text.Length && char.IsWhiteSpace(_text[_position]) == true)
                {
                    _position++;
                }

                return true;
            }

            public bool TryValue(int depth, ref int items, out LlsdXml.Value value)
            {
                value = new LlsdXml.Undefined();
                if (depth > MaximumDepth || items > MaximumItems)
                {
                    return false;
                }

                SkipWhitespace();
                if (AtEnd == true)
                {
                    return false;
                }

                items++;
                var current = _text[_position];
                return current switch
                {
                    '{' => TryMap(depth, ref items, out value),
                    '[' => TryArray(depth, ref items, out value),
                    '"' or '\'' => TryQuoted(out var text) && SetScalar(text, out value),
                    'i' => TryInteger(out value),
                    'r' => TryReal(out value),
                    'u' => TryUuid(out value),
                    'd' => TryDate(out value),
                    '!' => TryUndefined(out value),
                    '1' or 't' or 'T' => TryBoolean("true", true, out value),
                    '0' or 'f' or 'F' => TryBoolean("false", false, out value),
                    'b' => TryBinary(out value),
                    's' => TrySizedString(out var sized) && SetScalar(sized, out value),
                    'l' => TryUri(out value),
                    _ => false,
                };
            }

            private bool TryMap(int depth, ref int items, out LlsdXml.Value value)
            {
                value = new LlsdXml.Undefined();
                _position++;
                var entries = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal);
                SkipWhitespace();
                if (AtEnd == false && _text[_position] == '}')
                {
                    _position++;
                    value = new LlsdXml.Map(entries);
                    return true;
                }

                while (true)
                {
                    SkipWhitespace();
                    if (TryKey(out var key) == false)
                    {
                        return false;
                    }

                    SkipWhitespace();
                    if (AtEnd == true || _text[_position] != ':')
                    {
                        return false;
                    }

                    _position++;
                    if (TryValue(depth + 1, ref items, out var entry) == false || entries.TryAdd(key, entry) == false)
                    {
                        return false;
                    }

                    SkipWhitespace();
                    if (AtEnd == true)
                    {
                        return false;
                    }

                    if (_text[_position] == ',')
                    {
                        _position++;
                        continue;
                    }

                    if (_text[_position] == '}')
                    {
                        _position++;
                        value = new LlsdXml.Map(entries);
                        return true;
                    }

                    return false;
                }
            }

            private bool TryArray(int depth, ref int items, out LlsdXml.Value value)
            {
                value = new LlsdXml.Undefined();
                _position++;
                var entries = new List<LlsdXml.Value>();
                SkipWhitespace();
                if (AtEnd == false && _text[_position] == ']')
                {
                    _position++;
                    value = new LlsdXml.Array(entries);
                    return true;
                }

                while (true)
                {
                    if (TryValue(depth + 1, ref items, out var entry) == false)
                    {
                        return false;
                    }

                    entries.Add(entry);
                    SkipWhitespace();
                    if (AtEnd == true)
                    {
                        return false;
                    }

                    if (_text[_position] == ',')
                    {
                        _position++;
                        continue;
                    }

                    if (_text[_position] == ']')
                    {
                        _position++;
                        value = new LlsdXml.Array(entries);
                        return true;
                    }

                    return false;
                }
            }

            private bool TryKey(out string key)
            {
                key = string.Empty;
                if (AtEnd == true)
                {
                    return false;
                }

                if (_text[_position] is '"' or '\'')
                {
                    return TryQuoted(out key);
                }

                var start = _position;
                while (_position < _text.Length && (char.IsLetterOrDigit(_text[_position]) == true || _text[_position] is '_' or '-' or '.'))
                {
                    _position++;
                }

                if (_position == start)
                {
                    return false;
                }

                key = _text[start.._position];
                return true;
            }

            private bool TryQuoted(out string value)
            {
                value = string.Empty;
                if (AtEnd == true || _text[_position] is not ('"' or '\''))
                {
                    return false;
                }

                var quote = _text[_position++];
                var builder = new StringBuilder();
                while (_position < _text.Length)
                {
                    var current = _text[_position++];
                    if (current == quote)
                    {
                        value = builder.ToString();
                        return true;
                    }

                    if (current != '\\')
                    {
                        builder.Append(current);
                        continue;
                    }

                    if (AtEnd == true)
                    {
                        return false;
                    }

                    var escaped = _text[_position++];
                    if (escaped == 'x')
                    {
                        if (_position + 2 > _text.Length
                            || byte.TryParse(_text.AsSpan(_position, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code) == false)
                        {
                            return false;
                        }

                        _position += 2;
                        builder.Append((char)code);
                        continue;
                    }

                    builder.Append(escaped switch
                    {
                        'a' => '\a',
                        'v' => '\v',
                        'n' => '\n',
                        't' => '\t',
                        'r' => '\r',
                        'b' => '\b',
                        'f' => '\f',
                        _ => escaped,
                    });
                }

                return false;
            }

            private bool SetScalar(string text, out LlsdXml.Value value)
            {
                value = new LlsdXml.Scalar<string>(text);
                return true;
            }

            private bool TryInteger(out LlsdXml.Value value)
            {
                value = new LlsdXml.Undefined();
                _position++;
                var start = _position;
                while (_position < _text.Length && (char.IsDigit(_text[_position]) == true || _text[_position] is '-' or '+'))
                {
                    _position++;
                }

                return int.TryParse(_text.AsSpan(start, _position - start), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                    && SetInteger(parsed, out value);
            }

            private bool SetInteger(int parsed, out LlsdXml.Value value)
            {
                value = new LlsdXml.Scalar<int>(parsed);
                return true;
            }

            private bool TryReal(out LlsdXml.Value value)
            {
                value = new LlsdXml.Undefined();
                _position++;
                var start = _position;
                while (_position < _text.Length && (char.IsDigit(_text[_position]) == true || _text[_position] is '-' or '+' or '.' or 'e' or 'E'))
                {
                    _position++;
                }

                return double.TryParse(_text.AsSpan(start, _position - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                    && SetReal(parsed, out value);
            }

            private bool SetReal(double parsed, out LlsdXml.Value value)
            {
                value = new LlsdXml.Scalar<double>(parsed);
                return true;
            }

            private bool TryUuid(out LlsdXml.Value value)
            {
                value = new LlsdXml.Undefined();
                _position++;
                if (AtEnd == false && _text[_position] is '"' or '\'')
                {
                    return TryQuoted(out var text) == true && Guid.TryParse(text, out var id) == true && SetUuid(id, out value);
                }

                // The viewer writes u<uuid> without quotes (llsdserialize.cpp:1618-1620).
                var start = _position;
                while (_position < _text.Length && (char.IsAsciiHexDigit(_text[_position]) == true || _text[_position] == '-'))
                {
                    _position++;
                }

                return Guid.TryParse(_text.AsSpan(start, _position - start), out var parsed) == true && SetUuid(parsed, out value);
            }

            private bool SetUuid(Guid id, out LlsdXml.Value value)
            {
                value = new LlsdXml.Scalar<Guid>(id);
                return true;
            }

            private bool TryDate(out LlsdXml.Value value)
            {
                value = new LlsdXml.Undefined();
                _position++;
                if (TryQuoted(out var text) == false || DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var parsed) == false)
                {
                    return false;
                }

                value = new LlsdXml.Scalar<DateTimeOffset>(parsed);
                return true;
            }

            /// <summary>
            /// Binary notation: b16"hex", b64"base64" or b(length)"raw characters". The viewer writes all three
            /// (llsdserialize.cpp:1007-1065, 1638-1665); b16 and b64 are the forms an LLSD map payload uses.
            /// </summary>
            private bool TryBinary(out LlsdXml.Value value)
            {
                value = new LlsdXml.Undefined();
                var start = _position;
                _position++; // 'b'
                while (_position < _text.Length && _text[_position] != '"')
                {
                    _position++;
                }

                if (AtEnd == true)
                {
                    return false;
                }

                var prefix = _text[start.._position];
                _position++; // opening quote
                if (prefix.StartsWith("b16", StringComparison.Ordinal) == true)
                {
                    if (TryQuotedBody(out var hex) == false || hex.Length % 2 != 0)
                    {
                        return false;
                    }

                    var bytes = new byte[hex.Length / 2];
                    for (var index = 0; index < bytes.Length; index++)
                    {
                        if (byte.TryParse(hex.AsSpan(index * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed) == false)
                        {
                            return false;
                        }

                        bytes[index] = parsed;
                    }

                    value = new LlsdXml.Scalar<ReadOnlyMemory<byte>>(bytes);
                    return true;
                }

                if (prefix.StartsWith("b64", StringComparison.Ordinal) == true)
                {
                    if (TryQuotedBody(out var encoded) == false)
                    {
                        return false;
                    }

                    try
                    {
                        value = new LlsdXml.Scalar<ReadOnlyMemory<byte>>(Convert.FromBase64String(encoded));
                        return true;
                    }
                    catch (FormatException)
                    {
                        return false;
                    }
                }

                if (prefix.StartsWith("b(", StringComparison.Ordinal) == true && prefix.EndsWith(')') == true
                    && int.TryParse(prefix.AsSpan(2, prefix.Length - 3), NumberStyles.Integer, CultureInfo.InvariantCulture, out var length)
                    && length >= 0)
                {
                    if (TryQuotedBody(out var raw) == false || raw.Length < length)
                    {
                        return false;
                    }

                    var bytes = new byte[length];
                    for (var index = 0; index < length; index++)
                    {
                        if (raw[index] > byte.MaxValue)
                        {
                            return false;
                        }

                        bytes[index] = (byte)raw[index];
                    }

                    value = new LlsdXml.Scalar<ReadOnlyMemory<byte>>(bytes);
                    return true;
                }

                return false;
            }

            private bool TryQuotedBody(out string value)
            {
                value = string.Empty;
                var builder = new StringBuilder();
                while (_position < _text.Length)
                {
                    var current = _text[_position++];
                    if (current == '"')
                    {
                        value = builder.ToString();
                        return true;
                    }

                    builder.Append(current);
                }

                return false;
            }

            private bool TryUndefined(out LlsdXml.Value value)
            {
                value = new LlsdXml.Undefined();
                _position++;
                return true;
            }

            /// <summary>
            /// Booleans are 1, 0, a single letter or the whole word, in either case (llsdserialize.cpp:640,711-764). Regions
            /// write 1 and 0, so a material override with a double-sided setting depends on them.
            /// </summary>
            private bool TryBoolean(string word, bool parsed, out LlsdXml.Value value)
            {
                value = new LlsdXml.Scalar<bool>(parsed);
                if (char.IsAsciiDigit(_text[_position]))
                {
                    _position++;
                    return true;
                }

                var start = _position;
                while (_position < _text.Length && char.IsAsciiLetter(_text[_position]))
                {
                    _position++;
                }

                return _position == start + 1 || _text.AsSpan(start, _position - start).Equals(word, StringComparison.OrdinalIgnoreCase);
            }

            /// <summary>s(size)"raw data": the size counts UTF-8 bytes, and the text may hold quotes (llsdserialize.cpp:644).</summary>
            private bool TrySizedString(out string value)
            {
                value = string.Empty;
                var open = _position + 1;
                var close = _text.IndexOf(')', _position);
                if (open >= _text.Length || _text[open] != '(' || close < 0 || close + 1 >= _text.Length || _text[close + 1] is not ('"' or '\'')
                    || int.TryParse(_text.AsSpan(open + 1, close - open - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var size) == false)
                {
                    return false;
                }

                var quote = _text[close + 1];
                var start = close + 2;
                var end = start;
                while (size > 0 && end < _text.Length && Rune.TryGetRuneAt(_text, end, out var rune))
                {
                    size -= rune.Utf8SequenceLength;
                    end += rune.Utf16SequenceLength;
                }

                if (size != 0 || end >= _text.Length || _text[end] != quote)
                {
                    return false;
                }

                value = _text[start..end];
                _position = end + 1;
                return true;
            }

            private bool TryUri(out LlsdXml.Value value)
            {
                value = new LlsdXml.Undefined();
                _position++;
                if (TryQuoted(out var text) == false || Uri.TryCreate(text, UriKind.RelativeOrAbsolute, out var address) == false)
                {
                    return false;
                }

                value = new LlsdXml.Scalar<Uri>(address);
                return true;
            }
        }
    }
}
