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
        public void ViewerStyleEmbeddedItemBlockParsesAndRoundTrips()
        {
            var item = new Guid("11111111-2222-3333-4444-555555555555");
            var parent = new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa");
            var asset = new Guid("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
            var agent = new Guid("12121212-3434-5656-7878-909090909090");
            var raw = new StringBuilder();
            raw.Append("ext char index 0\ninv_item\t0\n{\n");
            raw.Append($"\titem_id\t{item:D}\n\tparent_id\t{parent:D}\n");
            raw.Append("\tpermissions 0\n\t{\n\t\tbase_mask\t7fffffff\n\t\towner_mask\t7fffffff\n");
            raw.Append("\t\tgroup_mask\t00000000\n\t\teveryone_mask\t00000000\n\t\tnext_owner_mask\t7fffffff\n");
            raw.Append($"\t\tcreator_id\t{agent:D}\n\t\towner_id\t{agent:D}\n\t\tlast_owner_id\t{agent:D}\n");
            raw.Append("\t\tgroup_id\t00000000-0000-0000-0000-000000000000\n\t}\n");
            raw.Append($"\tasset_id\t{asset:D}\n\ttype\tlandmark\n\tinv_type\tlandmark\n\tflags\t00000000\n");
            raw.Append("\tsale_info\t0\n\t{\n\t\tsale_type\tnot\n\t\tsale_price\t0\n\t}\n");
            raw.Append("\tname\tLandmark probe|\n\tdesc\tEmbedded description|\n\tcreation_date\t1700000000\n}\n");
            var embedded = new NotecardEmbeddedItem(item, parent, asset, "landmark", "landmark", "Landmark probe", "Embedded description", 0)
            {
                Raw = Encoding.UTF8.GetBytes(raw.ToString()),
            };

            var encoded = NotecardCodec.Encode("viewer-style embed", [embedded]);
            var contents = NotecardCodec.DecodeContents(encoded);

            Assert.False(contents.EmbeddedItemsUnparsed);
            var parsed = Assert.Single(contents.Items);
            Assert.Equal((item, parent, asset, "landmark", "landmark", "Landmark probe", "Embedded description"),
                (parsed.ItemId, parsed.ParentId, parsed.AssetId, parsed.AssetType, parsed.InventoryType, parsed.Name, parsed.Description));
            Assert.Equal(encoded, NotecardCodec.Encode(contents.Text, contents.Items));
        }

        [Fact]
        public void ServerNormalizedEmbeddedItemIndentationParses()
        {
            // The grid re-serializes embedded items with the inv_item brace and closing braces indented; a
            // notecard saved by the viewer (column-0 braces) and the stored form must both parse.
            var item = new Guid("11111111-2222-3333-4444-555555555555");
            var raw = new StringBuilder();
            raw.Append("ext char index 0\n\tinv_item\t0\n\t{\n");
            raw.Append($"\t\titem_id\t{item:D}\n");
            raw.Append("\t\tparent_id\t00000000-0000-0000-0000-000000000002\n");
            raw.Append("\t\tpermissions 0\n\t\t{\n\t\t\tbase_mask\t7fffffff\n\t\t}\n");
            raw.Append("\t\tasset_id\t00000000-0000-0000-0000-000000000003\n");
            raw.Append("\t\ttype\tlandmark\n\t\tinv_type\tlandmark\n\t\tflags\t00000000\n");
            raw.Append("\t\tsale_info\t0\n\t\t{\n\t\t\tsale_type\tnot\n\t\t\tsale_price\t10\n\t\t}\n");
            raw.Append("\t\tname\tStored embed|\n\t\tdesc\tStored description|\n");
            raw.Append("\t\tcreation_date\t1700000000\n\t}\n");
            var embedded = new NotecardEmbeddedItem(item, Guid.Empty, Guid.Empty, "landmark", "landmark", "Stored embed", "Stored description", 0)
            {
                Raw = Encoding.UTF8.GetBytes(raw.ToString()),
            };

            var contents = NotecardCodec.DecodeContents(NotecardCodec.Encode("stored", [embedded]));

            Assert.False(contents.EmbeddedItemsUnparsed);
            var parsed = Assert.Single(contents.Items);
            Assert.Equal((item, "landmark", "Stored embed"), (parsed.ItemId, parsed.AssetType, parsed.Name));
        }

        [Fact]
        public void CreatedEmbeddedItemsRoundTripWithTheirTextCharacters()
        {
            // Item n is the code point 0x100000 + n in the text (LLTextEditor::FIRST_EMBEDDED_CHAR), and its block
            // carries "ext char index n" (LLNotecard::exportEmbeddedItemsStream).
            var agent = Guid.NewGuid();
            var landmark = NotecardCodec.CreateEmbeddedItem(0, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "landmark", "landmark",
                "Landing | point", "Line\nbreak", agent, agent, 0x7FFFFFFF, 0x7FFFFFFF, 0x0008E000);
            var notecard = NotecardCodec.CreateEmbeddedItem(1, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "notecard", "notecard",
                "Rules", string.Empty, agent, agent, 0x7FFFFFFF, 0x7FFFFFFF, 0x7FFFFFFF);
            var text = $"See {landmark.Character} and {notecard.Character}.\n";

            var contents = NotecardCodec.DecodeContents(NotecardCodec.Encode(text, [landmark, notecard]));

            Assert.False(contents.EmbeddedItemsUnparsed);
            Assert.Equal(text, contents.Text);
            Assert.Equal(2, contents.Items.Count);
            Assert.Equal((0, "landmark", "Landing   point", "Line break"), (contents.Items[0].CharIndex, contents.Items[0].AssetType, contents.Items[0].Name, contents.Items[0].Description));
            Assert.Equal((1, "notecard", "Rules"), (contents.Items[1].CharIndex, contents.Items[1].AssetType, contents.Items[1].Name));
            Assert.Equal(char.ConvertFromUtf32(0x100001), contents.Items[1].Character);
            Assert.Contains(contents.Items[1].Character, contents.Text, StringComparison.Ordinal);
        }

        [Fact]
        public void AShadowIdDecodesToTheAssetId()
        {
            // shadow_id = asset id XOR MAGIC_ID 3c115e51-04f4-523c-9fa6-98aff1034730 in LLUUID byte order
            // (llinventory.cpp:759-764): XOR with zero gives the magic itself, and with the magic gives zero.
            static string Block(string shadow) =>
                "ext char index 0\ninv_item\t0\n{\n\titem_id\t11111111-2222-3333-4444-555555555555\n"
                + $"\tshadow_id\t{shadow}\n\ttype\ttexture\n\tinv_type\ttexture\n\tname\tPicture|\n\tdesc\t|\n}}\n";
            NotecardEmbeddedItem Item(string shadow) => new(Guid.Empty, Guid.Empty, Guid.Empty, "texture", "texture", "Picture", string.Empty, 0)
            {
                Raw = Encoding.UTF8.GetBytes(Block(shadow)),
            };

            var magic = NotecardCodec.DecodeContents(NotecardCodec.Encode("x", [Item("3c115e51-04f4-523c-9fa6-98aff1034730")]));
            var asset = NotecardCodec.DecodeContents(NotecardCodec.Encode("x", [Item("3c115e51-04f4-523c-9fa6-98aff1034731")]));

            Assert.Equal(Guid.Empty, Assert.Single(magic.Items).AssetId);
            Assert.Equal(new Guid("00000000-0000-0000-0000-000000000001"), Assert.Single(asset.Items).AssetId);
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
