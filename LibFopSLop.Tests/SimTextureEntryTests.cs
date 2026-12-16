using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed class SimTextureEntryTests
    {
        [Fact]
        public void SingleFaceTextureEntryMatchesTheViewerFieldLayoutAndRoundTrips()
        {
            var texture = new Guid("11111111-2222-3333-4444-555555555555");
            var material = new Guid("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
            var face = new SimTextureFace(texture, 10, 20, 30, 40, 1.5f, 2.5f, 100, -200, 500, 0x0A, 0x0B, 0x0C, material);
            var encoded = SimTextureEntries.Encode([face]);
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(texture.ToByteArray(bigEndian: true));
            writer.Write((byte)0);
            writer.Write(new byte[] { 245, 235, 225, 215 });
            writer.Write((byte)0);
            writer.Write(1.5f);
            writer.Write((byte)0);
            writer.Write(2.5f);
            writer.Write((byte)0);
            writer.Write((short)100);
            writer.Write((byte)0);
            writer.Write((short)-200);
            writer.Write((byte)0);
            writer.Write((short)500);
            writer.Write((byte)0);
            writer.Write((byte)0x0A);
            writer.Write((byte)0);
            writer.Write((byte)0x0B);
            writer.Write((byte)0);
            writer.Write((byte)0x0C);
            writer.Write((byte)0);
            writer.Write(material.ToByteArray(bigEndian: true));
            Assert.Equal(stream.ToArray(), encoded);
            Assert.Equal(new[] { face }, SimTextureEntries.Decode(encoded, 1));
        }

        [Fact]
        public void MultiFaceTextureEntryUsesDefaultAndExceptionGroupsAndRoundTrips()
        {
            var first = new Guid("00000000-0000-0000-0000-0000000000a1");
            var second = new Guid("00000000-0000-0000-0000-0000000000a2");
            SimTextureFace Make(Guid texture, byte red)
            {
                return new SimTextureFace(texture, red, 0, 0, 255, 1, 1, 0, 0, 0, 0, 0, 0, Guid.Empty);
            }

            SimTextureFace[] faces = [Make(first, 10), Make(first, 10), Make(first, 10), Make(second, 20), Make(second, 20), Make(second, 20)];
            var encoded = SimTextureEntries.Encode(faces);
            Assert.Equal(second, new Guid(encoded.AsSpan(0, 16), bigEndian: true));
            Assert.Equal((byte)0x07, encoded[16]);
            Assert.Equal(first, new Guid(encoded.AsSpan(17, 16), bigEndian: true));
            Assert.Equal((byte)0, encoded[33]);
            Assert.Equal(faces, SimTextureEntries.Decode(encoded, faces.Length));
        }

        [Fact]
        public void PublicSurfaceCodecReusesTextureEntryDecoderAndExposesRenderFlags()
        {
            var texture = Guid.NewGuid();
            var material = Guid.NewGuid();
            var encoded = SimTextureEntries.Encode([
                new SimTextureFace(texture, 10, 20, 30, 40, 1.5f, 2.5f, 100, -200, 500, 0xE2, 0, 128, material),
            ]);

            var face = Assert.Single(ObjectSurfaceCodec.DecodeTextureEntry(encoded, 1));

            Assert.Equal((texture, material), (face.TextureId, face.MaterialId));
            Assert.Equal((10, 20, 30, 40), (face.Red, face.Green, face.Blue, face.Alpha));
            Assert.Equal((1.5f, 2.5f, (short)100, (short)-200, (short)500), (face.ScaleS, face.ScaleT, face.OffsetS, face.OffsetT, face.Rotation));
            Assert.True(face.Fullbright);
            Assert.Equal((byte)3, face.Shiny);
            Assert.Equal((byte)2, face.Bumpmap);
            Assert.Equal((byte)128, face.Glow);
        }

        [Theory]
        [InlineData(0, 1)]
        [InlineData(4, 1)]
        [InlineData(8, 1)]
        [InlineData(16, 1)]
        [InlineData(40, 2)]
        public void TextureEntryRejectsTruncatedOrUnsupportedBlobs(int length, int faceCount)
        {
            Assert.Throws<SimTextureEntryException>(() => SimTextureEntries.Decode(new byte[length], faceCount));
        }

        [Fact]
        public void TextureEntryDecodeIsAsLenientAsParseTEMessage()
        {
            var texture = Guid.NewGuid();
            var material = Guid.NewGuid();
            var face = new SimTextureFace(texture, 10, 20, 30, 40, 1.5f, 2.5f, 100, -200, 500, 0x0A, 0x0B, 0x0C, material);
            var encoded = SimTextureEntries.Encode([face, face]);

            // No material-id section: every material id is zero (the viewer memsets material_data).
            var withoutMaterials = encoded[..^16];
            Assert.Equal(new[] { face with { MaterialId = Guid.Empty }, face with { MaterialId = Guid.Empty } },
                SimTextureEntries.Decode(withoutMaterials, 2));

            // The glow field left unterminated still decodes: the viewer appends a zero terminator to the blob.
            Assert.Equal(new[] { face with { MaterialId = Guid.Empty }, face with { MaterialId = Guid.Empty } },
                SimTextureEntries.Decode(encoded[..^17], 2));

            // Bytes after a terminated material field are ignored.
            byte[] trailing = [.. encoded, 0, 7, 7, 7];
            Assert.Equal(new[] { face, face }, SimTextureEntries.Decode(trailing, 2));

            // An all-zero blob is a valid (default-only) entry once the terminator is appended.
            var zeros = SimTextureEntries.Decode(new byte[65], 2);
            Assert.Equal(2, zeros.Length);
            Assert.All(zeros, item => Assert.Equal(Guid.Empty, item.TextureId));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(46)]
        public void TextureEntryEncodeRejectsUnsupportedFaceCounts(int faceCount)
        {
            Assert.Throws<SimTextureEntryException>(() => SimTextureEntries.Encode(new SimTextureFace[faceCount]));
        }
    }
}
