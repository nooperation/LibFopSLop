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
        public void EmbeddedNotecardExposesItsItemsAndStillRejectsOverwrite()
        {
            var asset = Encoding.UTF8.GetBytes(EmbeddedNotecard("hello"));
            var contents = NotecardCodec.DecodeContents(asset);
            Assert.Equal("hello", contents.Text);
            var item = Assert.Single(contents.Items);
            Assert.Equal(new Guid("00000000-0000-0000-0000-000000000001"), item.ItemId);
            Assert.Equal(new Guid("00000000-0000-0000-0000-000000000002"), item.ParentId);
            Assert.Equal(("notecard", "notecard", "Embedded", "Desc", 0u), (item.AssetType, item.InventoryType, item.Name, item.Description, item.Flags));
            Assert.Equal("NotecardEmbeddedInventoryUnsupported", Assert.Throws<NotecardFormatException>(() => NotecardCodec.Decode(asset)).Code);
        }

        [Fact]
        public void EmbeddedNotecardWritesItsOriginalItemBlocksBack()
        {
            var asset = Encoding.UTF8.GetBytes(EmbeddedNotecard("hello €"));
            var contents = NotecardCodec.DecodeContents(asset);
            var item = Assert.Single(contents.Items);
            Assert.NotEmpty(item.Raw);
            Assert.Equal(asset, NotecardCodec.Encode(contents.Text, contents.Items));

            var again = NotecardCodec.DecodeContents(NotecardCodec.Encode("changed", contents.Items));
            Assert.Equal("changed", again.Text);
            var rewritten = Assert.Single(again.Items);
            Assert.Equal(
                (item.ItemId, item.ParentId, item.AssetId, item.Name, item.Description, item.Flags),
                (rewritten.ItemId, rewritten.ParentId, rewritten.AssetId, rewritten.Name, rewritten.Description, rewritten.Flags));
            Assert.Equal(item.Raw, rewritten.Raw);
            Assert.Throws<ArgumentException>(() => NotecardCodec.Encode("x", [item with { Raw = [] }]));
        }

        internal static string EmbeddedNotecard(string text)
        {
            const string item = "00000000-0000-0000-0000-000000000001";
            const string parent = "00000000-0000-0000-0000-000000000002";
            return "Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 1\n{\next char index 0\n" +
                "inv_item\t0\n{\n" +
                $"\titem_id\t{item}\n\tparent_id\t{parent}\n" +
                "\tpermissions\n\t{\n\t\tbase_mask\t7fffffff\n\t}\n" +
                "\ttype\tnotecard\n\tinv_type\tnotecard\n\tname\tEmbedded|\n\tdesc\tDesc|\n}\n}\n}\n" +
                $"Text length {Encoding.UTF8.GetByteCount(text)}\n{text}}}\n";
        }

        [Fact]
        public void VersionOneAndBomPrefixedNotecardsRemainReadable()
        {
            var versionOne = Encoding.UTF8.GetBytes(
                "Linden text version 1\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length 5\nhello}\n");
            Assert.Equal("hello", NotecardCodec.Decode(versionOne));

            var withBom = Encoding.UTF8.GetPreamble()
                .Concat(Encoding.UTF8.GetBytes("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length 5\nhello}\n"))
                .ToArray();
            Assert.Equal("hello", NotecardCodec.Decode(withBom));
        }

        [Fact]
        public void DamagedEmbeddedItemsFallBackToTheTextPayload()
        {
            var asset = Encoding.UTF8.GetBytes(
                "Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 1\n{\next char index 0\ninv_item\t0\nitem_id not-a-guid\n}\n}\nText length 5\nhello}\n");

            var contents = NotecardCodec.DecodeContents(asset);

            Assert.Equal("hello", contents.Text);
            Assert.Empty(contents.Items);
            Assert.True(contents.EmbeddedItemsUnparsed);
        }

        [Fact]
        public void MissingFooterStillExposesTheTextPayload()
        {
            var asset = Encoding.UTF8.GetBytes(
                "Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length 5\nhello");

            Assert.Equal("hello", NotecardCodec.Decode(asset));
        }

        [Fact]
        public void TextLengthLineInsideTheBodyDoesNotHijackRecovery()
        {
            const string text = "Intro\nText length 5\nhello}\nEnd";
            var asset = Encoding.UTF8.GetBytes(
                "Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 1\n{\next char index 0\ninv_item\t0\nitem_id not-a-guid\n}\n}\n" +
                $"Text length {Encoding.UTF8.GetByteCount(text)}\n{text}}}\n");

            var contents = NotecardCodec.DecodeContents(asset);

            Assert.Equal(text, contents.Text);
            Assert.True(contents.EmbeddedItemsUnparsed);
        }

        [Fact]
        public void NotecardRejectsEmbeddedInventoryMalformedLengthAndInvalidUtf8()
        {
            var body = Encoding.UTF8.GetString(NotecardCodec.Encode("hello"));
            Assert.Equal("NotecardEmbeddedInventoryUnsupported", Assert.Throws<NotecardFormatException>(() => NotecardCodec.Decode(Encoding.UTF8.GetBytes(EmbeddedNotecard("hello")))).Code);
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
