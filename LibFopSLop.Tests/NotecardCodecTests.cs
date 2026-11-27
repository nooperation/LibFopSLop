using System.Text;
using LibFopSLop.Protocol;

namespace LibFopSLop.Tests
{
    public sealed class NotecardCodecTests
    {
        [Theory]
        [InlineData("")]
        [InlineData("Hello €\n}\nText length 12")]
        public void PlainNotecardPreservesExactTextAndUsesUtf8ByteLength(string text)
        {
            var encoded = NotecardCodec.Encode(text);
            var expected = $"Linden text version 2\n{{\nLLEmbeddedItems version 1\n{{\ncount 0\n}}\nText length {Encoding.UTF8.GetByteCount(text)}\n{text}}}\n";
            Assert.Equal(Encoding.UTF8.GetBytes(expected), encoded);
            Assert.Equal(text, NotecardCodec.Decode(encoded));
        }

        [Fact]
        public void NotecardRejectsEmbeddedInventoryMalformedLengthAndInvalidUtf8()
        {
            var body = Encoding.UTF8.GetString(NotecardCodec.Encode("hello"));
            Assert.Equal("NotecardEmbeddedInventoryUnsupported", Assert.Throws<NotecardFormatException>(() => NotecardCodec.Decode(Encoding.UTF8.GetBytes(body.Replace("count 0", "count 1")))).Code);
            Assert.Equal("NotecardTextLengthInvalid", Assert.Throws<NotecardFormatException>(() => NotecardCodec.Decode(Encoding.UTF8.GetBytes(body.Replace("Text length 5", "Text length 99999")))).Code);
            var invalid = NotecardCodec.Encode("x");
            invalid[^3] = 0xFF;
            Assert.Equal("NotecardTextInvalidUtf8", Assert.Throws<NotecardFormatException>(() => NotecardCodec.Decode(invalid)).Code);
            Assert.Throws<ArgumentException>(() => NotecardCodec.Encode("x\0y"));
            Assert.Throws<ArgumentException>(() => NotecardCodec.Encode("\uD800"));
            Assert.Throws<ArgumentOutOfRangeException>(() => NotecardCodec.Encode(new string('€', 21846)));
            var maximum = new string('x', NotecardCodec.MaximumTextBytes);
            Assert.Equal(maximum, NotecardCodec.Decode(NotecardCodec.Encode(maximum)));
        }
    }
}
