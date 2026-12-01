using System.Xml.Linq;
using LibFopSLop.Protocol;

namespace LibFopSLop.Tests
{
    public sealed class LlsdXmlTests
    {
        [Fact]
        public void ReadsTypedValuesInAMapAndArray()
        {
            var document = XDocument.Parse("""
                <llsd><map><key>event</key><array>
                    <string>  </string><boolean>1</boolean><integer>-42</integer><real>3.5</real>
                    <uuid>12345678-1234-1234-1234-123456789abc</uuid><date>2025-01-02T03:04:05Z</date>
                    <uri>https://example.invalid/cap</uri><binary encoding="base64">AQ I=</binary><undef />
                    <map><key>nested</key><integer /></map>
                </array></map></llsd>
                """, LoadOptions.PreserveWhitespace);

            var map = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(document));
            var values = Assert.IsType<LlsdXml.Array>(map.Entries["event"]).Items;

            Assert.Collection(values,
                item => Assert.Equal("  ", Assert.IsType<LlsdXml.Scalar<string>>(item).Data),
                item => Assert.True(Assert.IsType<LlsdXml.Scalar<bool>>(item).Data),
                item => Assert.Equal(-42, Assert.IsType<LlsdXml.Scalar<int>>(item).Data),
                item => Assert.Equal(3.5, Assert.IsType<LlsdXml.Scalar<double>>(item).Data),
                item => Assert.Equal(Guid.Parse("12345678-1234-1234-1234-123456789abc"), Assert.IsType<LlsdXml.Scalar<Guid>>(item).Data),
                item => Assert.Equal(new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero), Assert.IsType<LlsdXml.Scalar<DateTimeOffset>>(item).Data),
                item => Assert.Equal(new Uri("https://example.invalid/cap"), Assert.IsType<LlsdXml.Scalar<Uri>>(item).Data),
                item => Assert.Equal(new byte[] { 1, 2 }, Assert.IsType<LlsdXml.Scalar<ReadOnlyMemory<byte>>>(item).Data.ToArray()),
                item => Assert.IsType<LlsdXml.Undefined>(item),
                item => Assert.Equal(0, Assert.IsType<LlsdXml.Scalar<int>>(Assert.IsType<LlsdXml.Map>(item).Entries["nested"]).Data));
        }

        [Theory]
        [InlineData("2147483648", 2147483648u)]
        [InlineData("4294967295", uint.MaxValue)]
        public void PreservesUnsignedIntegersAboveTheSignedLimit(string text, uint expected)
        {
            var document = XDocument.Parse($"<llsd><integer>{text}</integer></llsd>");

            var value = Assert.IsType<LlsdXml.Scalar<uint>>(LlsdXml.Read(document));

            Assert.Equal(expected, value.Data);
            Assert.Equal(document.Root!.ToString(SaveOptions.DisableFormatting), LlsdXml.Write(value));
        }

        [Theory]
        [InlineData("<llsd><undef /><undef /></llsd>", LlsdXml.ParseError.InvalidEnvelope)]
        [InlineData("<llsd><map><key>x</key><undef /><key>x</key><undef /></map></llsd>", LlsdXml.ParseError.InvalidKey)]
        [InlineData("<llsd><map><key>x</key></map></llsd>", LlsdXml.ParseError.MissingValue)]
        [InlineData("<llsd><integer>private-value</integer></llsd>", LlsdXml.ParseError.InvalidValue)]
        [InlineData("<llsd><integer>4294967296</integer></llsd>", LlsdXml.ParseError.InvalidValue)]
        [InlineData("<llsd><integer>-2147483649</integer></llsd>", LlsdXml.ParseError.InvalidValue)]
        [InlineData("<llsd><binary encoding=\"base16\">01</binary></llsd>", LlsdXml.ParseError.InvalidValue)]
        public void RejectsInvalidDocumentsWithoutEchoingValues(string xml, LlsdXml.ParseError expected)
        {
            var document = XDocument.Parse(xml);

            var failure = Assert.Throws<LlsdXml.ParseException>(() => LlsdXml.Read(document));

            Assert.Equal(expected, failure.Error);
            Assert.Null(failure.InnerException);
            Assert.DoesNotContain("private-value", failure.Message);
        }

        [Fact]
        public void RejectsValuesNestedPastTheDepthLimit()
        {
            var document = XDocument.Parse("<llsd>" + string.Concat(Enumerable.Repeat("<array>", 32)) +
                "<undef />" + string.Concat(Enumerable.Repeat("</array>", 32)) + "</llsd>");

            var failure = Assert.Throws<LlsdXml.ParseException>(() => LlsdXml.Read(document));

            Assert.Equal(LlsdXml.ParseError.TooDeep, failure.Error);
        }
    }
}
