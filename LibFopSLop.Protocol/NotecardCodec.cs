using System.Buffers.Text;
using System.Globalization;
using System.Text;

namespace LibFopSLop.Protocol
{
    public sealed class NotecardFormatException : Exception
    {
        public NotecardFormatException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }

    public static class NotecardCodec
    {
        public const int MaximumTextBytes = 65536;
        public const int MaximumAssetBytes = MaximumTextBytes + 1024;
        private const string Header = "Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length ";
        private static readonly UTF8Encoding s_utf8 = new(false, true);

        public static byte[] Encode(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            if (text.Contains('\0') == true)
            {
                throw new ArgumentException("Notecard text cannot contain null characters.", nameof(text));
            }
            byte[] content;
            try
            {
                ArgumentOutOfRangeException.ThrowIfGreaterThan(s_utf8.GetByteCount(text), MaximumTextBytes, nameof(text));
                content = s_utf8.GetBytes(text);
            }
            catch (EncoderFallbackException)
            {
                throw new ArgumentException("Notecard text must contain valid Unicode.", nameof(text));
            }
            var prefix = Encoding.ASCII.GetBytes(Header + content.Length.ToString(CultureInfo.InvariantCulture) + "\n");
            var body = new byte[prefix.Length + content.Length + 2];
            prefix.CopyTo(body, 0);
            content.CopyTo(body, prefix.Length);
            "}\n"u8.CopyTo(body.AsSpan(prefix.Length + content.Length));
            return body;
        }

        public static string Decode(ReadOnlySpan<byte> asset)
        {
            if (asset.Length > MaximumAssetBytes
                || ReadLine(ref asset).SequenceEqual("Linden text version 2"u8) == false
                || ReadLine(ref asset).SequenceEqual("{"u8) == false
                || ReadLine(ref asset).SequenceEqual("LLEmbeddedItems version 1"u8) == false
                || ReadLine(ref asset).SequenceEqual("{"u8) == false)
            {
                throw new NotecardFormatException("NotecardHeaderUnsupported");
            }
            if (ReadLine(ref asset).SequenceEqual("count 0"u8) == false)
            {
                throw new NotecardFormatException("NotecardEmbeddedInventoryUnsupported");
            }
            if (ReadLine(ref asset).SequenceEqual("}"u8) == false)
            {
                throw new NotecardFormatException("NotecardHeaderMalformed");
            }

            var lengthLine = ReadLine(ref asset);
            var lengthPrefix = "Text length "u8;
            if (lengthLine.StartsWith(lengthPrefix) == false
                || Utf8Parser.TryParse(lengthLine[lengthPrefix.Length..], out int length, out var consumed) == false
                || consumed != lengthLine.Length - lengthPrefix.Length
                || length < 0
                || length > MaximumTextBytes
                || asset.Length < length)
            {
                throw new NotecardFormatException("NotecardTextLengthInvalid");
            }
            var footer = asset[length..];
            if (footer.SequenceEqual("}\n"u8) == false && footer.SequenceEqual("}\n\0"u8) == false)
            {
                throw new NotecardFormatException("NotecardFooterMalformed");
            }
            var content = asset[..length];
            if (content.Contains((byte)0) == true)
            {
                throw new NotecardFormatException("NotecardTextContainsNull");
            }
            try
            {
                return s_utf8.GetString(content);
            }
            catch (DecoderFallbackException)
            {
                throw new NotecardFormatException("NotecardTextInvalidUtf8");
            }
        }

        private static ReadOnlySpan<byte> ReadLine(ref ReadOnlySpan<byte> bytes)
        {
            var end = bytes.IndexOf((byte)'\n');
            if (end < 0 || end > 128)
            {
                throw new NotecardFormatException("NotecardHeaderMalformed");
            }
            var line = bytes[..end];
            bytes = bytes[(end + 1)..];
            if (line.IsEmpty == false && line[^1] == '\r')
            {
                return line[..^1];
            }
            return line;
        }
    }
}
