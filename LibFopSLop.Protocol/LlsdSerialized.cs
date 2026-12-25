using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace LibFopSLop.Protocol
{
    /// <summary>
    /// Format-detecting LLSD reader matching the viewer's <c>LLSDSerialize::deserialize</c>
    /// (<c>llsdserialize.cpp:276-400</c>): a <c>&lt;?llsd/binary?&gt;</c>, <c>&lt;?llsd/notation?&gt;</c> or
    /// <c>&lt;?xml</c>/<c>&lt;llsd&gt;</c> header selects the parser; without one, text starting with <c>&lt;</c>
    /// is XML and anything else is notation.
    /// </summary>
    public static class LlsdSerialized
    {
        public static bool TryRead(ReadOnlySpan<byte> payload, out LlsdXml.Value value)
        {
            value = new LlsdXml.Undefined();
            var length = payload.Length;
            while (length > 0 && payload[length - 1] == 0)
            {
                length--;
            }

            payload = payload[..length];
            var start = 0;
            while (start < payload.Length && payload[start] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                start++;
            }

            if (start == payload.Length)
            {
                return false;
            }

            var body = payload[start..];
            try
            {
                if (HasHeader(body, "binary"))
                {
                    value = LlsdBinary.Read(body);
                    return true;
                }

                if (HasHeader(body, "notation"))
                {
                    return LlsdNotation.TryRead(Encoding.UTF8.GetString(body), out value);
                }

                if (HasHeader(body, "xml"))
                {
                    // "<? LLSD/XML ?>", as simulators send in AlertInfo, is not a declaration an XML reader accepts
                    body = body[(body.IndexOf((byte)'>') + 1)..];
                }

                if (body.TrimStart(" \t\r\n"u8) is [(byte)'<', ..])
                {
                    var document = XDocument.Parse(Encoding.UTF8.GetString(body).TrimStart());
                    value = LlsdXml.Read(document);
                    return true;
                }

                return LlsdNotation.TryRead(Encoding.UTF8.GetString(body), out value);
            }
            catch (Exception error) when (error is FormatException or XmlException or InvalidOperationException or ArgumentException)
            {
                value = new LlsdXml.Undefined();
                return false;
            }
        }

        /// <summary>Reads a map's scalar entries as invariant strings; nested containers are skipped.</summary>
        public static IReadOnlyDictionary<string, string> ReadStringMap(ReadOnlySpan<byte> payload)
        {
            if (TryRead(payload, out var value) == false || value is not LlsdXml.Map map || map.Entries.Count == 0)
            {
                return EmptyMap;
            }

            var result = new Dictionary<string, string>(map.Entries.Count, StringComparer.Ordinal);
            foreach (var (key, entry) in map.Entries)
            {
                var text = ScalarText(entry);
                if (text is not null)
                {
                    result[key] = text;
                }
            }

            return result;
        }

        private static readonly IReadOnlyDictionary<string, string> EmptyMap = new Dictionary<string, string>(0);

        private static string? ScalarText(LlsdXml.Value value)
        {
            return value switch
            {
                LlsdXml.Scalar<string> text => text.Data,
                LlsdXml.Scalar<int> number => number.Data.ToString(System.Globalization.CultureInfo.InvariantCulture),
                LlsdXml.Scalar<double> real => real.Data.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                LlsdXml.Scalar<bool> flag => flag.Data ? "1" : "0",
                LlsdXml.Scalar<Guid> id => id.Data.ToString(),
                LlsdXml.Scalar<Uri> uri => uri.Data.ToString(),
                LlsdXml.Scalar<DateTimeOffset> date => date.Data.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                _ => null,
            };
        }

        private static bool HasHeader(ReadOnlySpan<byte> body, string kind)
        {
            if (body.Length < 4 || body[0] != (byte)'<' || body[1] != (byte)'?')
            {
                return false;
            }

            var end = body.IndexOf((byte)'>');
            if (end < 0)
            {
                return false;
            }

            var header = Encoding.ASCII.GetString(body[..end]);
            return header.Contains("llsd/" + kind, StringComparison.OrdinalIgnoreCase);
        }
    }
}
