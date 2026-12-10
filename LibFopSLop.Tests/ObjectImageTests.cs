using System.Buffers.Binary;
using System.Text;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed class ObjectImageTests
    {
        [Fact]
        public void ObjectImageWriterAndParserUseAgentDataAndSingleFaceRows()
        {
            var textureEntry = SingleFaceEntry(2, SampleFace());
            var body = SimMessages.ObjectImage(GridFixture.Agent, GridFixture.Session, 43, "http://example.invalid/media", textureEntry);

            Assert.Equal(BuildBody(GridFixture.Agent, GridFixture.Session, (43u, "http://example.invalid/media", textureEntry)), body);
            Assert.True(SimMessages.TryReadObjectImage(body, out var rows));
            var row = Assert.Single(rows);
            Assert.Equal(43u, row.LocalId);
            Assert.Equal("http://example.invalid/media", row.MediaUrl);
            Assert.Equal(textureEntry, row.TextureEntry);
        }

        [Fact]
        public void ObjectImageParserReadsMultipleRowsAndEmptyFields()
        {
            var first = SingleFaceEntry(0, SampleFace());
            var body = BuildBody(GridFixture.Agent, GridFixture.Session,
                (7u, "", []),
                (9u, "http://example.invalid/second", first));

            Assert.True(SimMessages.TryReadObjectImage(body, out var rows));
            Assert.Equal(2, rows.Length);
            Assert.Equal((7u, ""), (rows[0].LocalId, rows[0].MediaUrl));
            Assert.Empty(rows[0].TextureEntry);
            Assert.Equal((9u, "http://example.invalid/second"), (rows[1].LocalId, rows[1].MediaUrl));
            Assert.Equal(first, rows[1].TextureEntry);
        }

        [Fact]
        public void ObjectImageParserAcceptsAnEmptyRowSet()
        {
            var body = BuildBody(GridFixture.Agent, GridFixture.Session);
            Assert.True(SimMessages.TryReadObjectImage(body, out var rows));
            Assert.Empty(rows);
        }

        [Fact]
        public void ObjectImageParserRejectsTruncatedMalformedAndTrailingData()
        {
            var textureEntry = SingleFaceEntry(1, SampleFace());
            var body = BuildBody(GridFixture.Agent, GridFixture.Session, (43u, "url", textureEntry));

            Assert.False(SimMessages.TryReadObjectImage([], out _));
            Assert.False(SimMessages.TryReadObjectImage(body.AsSpan(0, 32), out _));
            Assert.False(SimMessages.TryReadObjectImage(body.AsSpan(0, body.Length - 1), out _));
            Assert.False(SimMessages.TryReadObjectImage([.. body, 0], out _));

            var missingRow = BuildBody(GridFixture.Agent, GridFixture.Session, (43u, "url", textureEntry));
            missingRow[32] = 2;
            Assert.False(SimMessages.TryReadObjectImage(missingRow, out _));

            var badMediaLength = BuildBody(GridFixture.Agent, GridFixture.Session, (43u, "url", textureEntry));
            badMediaLength[37] = 200;
            Assert.False(SimMessages.TryReadObjectImage(badMediaLength, out _));

            var badTextureLength = BuildBody(GridFixture.Agent, GridFixture.Session, (43u, "", textureEntry));
            BinaryPrimitives.WriteUInt16LittleEndian(badTextureLength.AsSpan(38), 1000);
            Assert.False(SimMessages.TryReadObjectImage(badTextureLength, out _));
        }

        [Fact]
        public void SingleFaceTextureEntryDecodesTheFixedViewerLayout()
        {
            var face = SampleFace();
            var entry = SingleFaceEntry(3, face);

            Assert.True(SimTextureEntries.TryDecodeSingleFace(entry, out var index, out var decoded));
            Assert.Equal(3, index);
            Assert.Equal(face, decoded);

            Assert.False(SimTextureEntries.TryDecodeSingleFace(entry.AsSpan(0, 53), out _, out _));
            Assert.False(SimTextureEntries.TryDecodeSingleFace([.. entry, 0], out _, out _));
            entry[0] = 45;
            Assert.False(SimTextureEntries.TryDecodeSingleFace(entry, out _, out _));
        }

        private static SimTextureFace SampleFace()
        {
            return new SimTextureFace(
                new Guid("11111111-2222-3333-4444-555555555555"),
                10,
                20,
                30,
                40,
                1.5f,
                2.5f,
                100,
                -200,
                500,
                0xE2,
                0x06,
                128,
                new Guid("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"));
        }

        /// <summary>Packs a single face the way LLTextureEntry::pack does for ObjectImage (face header + 53 bytes).</summary>
        private static byte[] SingleFaceEntry(int face, SimTextureFace value)
        {
            var entry = new byte[54];
            entry[0] = checked((byte)face);
            value.TextureId.TryWriteBytes(entry.AsSpan(1), bigEndian: true, out _);
            entry[17] = value.Red;
            entry[18] = value.Green;
            entry[19] = value.Blue;
            entry[20] = value.Alpha;
            BinaryPrimitives.WriteSingleLittleEndian(entry.AsSpan(21), value.ScaleS);
            BinaryPrimitives.WriteSingleLittleEndian(entry.AsSpan(25), value.ScaleT);
            BinaryPrimitives.WriteInt16LittleEndian(entry.AsSpan(29), value.OffsetS);
            BinaryPrimitives.WriteInt16LittleEndian(entry.AsSpan(31), value.OffsetT);
            BinaryPrimitives.WriteInt16LittleEndian(entry.AsSpan(33), value.Rotation);
            entry[35] = value.BumpShinyFullbright;
            entry[36] = value.MediaFlags;
            entry[37] = value.Glow;
            value.MaterialId.TryWriteBytes(entry.AsSpan(38), bigEndian: true, out _);
            return entry;
        }

        private static byte[] BuildBody(Guid agent, Guid session, params (uint LocalId, string MediaUrl, byte[] TextureEntry)[] rows)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(agent.ToByteArray(bigEndian: true));
            writer.Write(session.ToByteArray(bigEndian: true));
            writer.Write(checked((byte)rows.Length));
            foreach (var row in rows)
            {
                writer.Write(row.LocalId);
                byte[] media = row.MediaUrl.Length == 0 ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(row.MediaUrl + "\0");
                writer.Write(checked((byte)media.Length));
                writer.Write(media);
                writer.Write(checked((ushort)row.TextureEntry.Length));
                writer.Write(row.TextureEntry);
            }

            return stream.ToArray();
        }
    }
}
