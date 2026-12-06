using System.Buffers.Binary;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed class RegionHandshakeFlagsTests
    {
        [Fact]
        public void HandshakePreservesLegacyAndExtendedRegionFlags()
        {
            const ulong SkipScripts = 1UL << 13;
            const int BaseRegionInfoSize = 207;
            var legacy = new byte[BaseRegionInfoSize];
            BinaryPrimitives.WriteUInt32LittleEndian(legacy, (uint)SkipScripts);
            Assert.True(SimMessages.TryReadHandshake(legacy, out _, out _, out var legacyFlags));
            Assert.Equal(SkipScripts, legacyFlags);
            Assert.True(new RegionEnteredEvent("Sandbox", 0) { Flags = legacyFlags }.ScriptExecutionDisabled);
            const int RegionIdSize = 16;
            const int CpuFieldsSize = 8;
            const int ProductStringPrefixes = 3;
            var countOffset = BaseRegionInfoSize + RegionIdSize + CpuFieldsSize + ProductStringPrefixes;
            var extended = new byte[countOffset + 1 + 16];
            legacy.CopyTo(extended, 0);
            extended[countOffset] = 1;
            const ulong ExtendedFlags = 1UL << 40;
            BinaryPrimitives.WriteUInt64LittleEndian(extended.AsSpan(countOffset + 1), ExtendedFlags);
            BinaryPrimitives.WriteUInt64LittleEndian(extended.AsSpan(countOffset + 9), 1);
            Assert.True(SimMessages.TryReadHandshake(extended, out var serverBake, out _, out var extendedFlags));
            Assert.True(serverBake);
            Assert.Equal(ExtendedFlags, extendedFlags);
            Assert.False(new RegionEnteredEvent("Sandbox", 0) { Flags = extendedFlags }.ScriptExecutionDisabled);
        }

        [Fact]
        public void HandshakeSnapshotCarriesEstateOwnerColoAndProtocols()
        {
            var body = BuildFullHandshake();
            Assert.True(SimMessages.TryReadHandshake(body, out SimRegionHandshake handshake));
            Assert.Equal(("Sandbox Island", 0x2Fu), (handshake.SimName, handshake.RegionFlags));
            Assert.Equal((byte)13, handshake.SimAccess);
            Assert.Equal(new Guid("11111111-1111-1111-1111-111111111111"), handshake.SimOwner);
            Assert.True(handshake.IsEstateManager);
            Assert.Equal((25.5f, 1.75f), (handshake.WaterHeight, handshake.BillableFactor));
            Assert.Equal(new Guid("22222222-2222-2222-2222-222222222222"), handshake.RegionId);
            Assert.Equal((-1, 100), (handshake.CpuClassId, handshake.CpuRatio));
            Assert.Equal(("dc4", "023", "Mainland"), (handshake.ColoName, handshake.ProductSku, handshake.ProductName));
            Assert.Equal(0x0000_0200_0000_0000UL, handshake.RegionFlagsExtended);
            Assert.Equal(1UL, handshake.RegionProtocols);
            Assert.True(handshake.SupportsServerBake);
            Assert.Equal(Enumerable.Range(1, 8).Select(index => new Guid(index, 0, 0, new byte[8])), handshake.TerrainTextureIds);
            Assert.Equal(new[] { 10f, 20f, 30f, 40f }, handshake.TerrainHeightStarts);
            Assert.Equal(new[] { 5f, 6f, 7f, 8f }, handshake.TerrainHeightRanges);

            // A legacy simulator that stops after RegionInfo leaves the optional fields null.
            var legacy = BuildFullHandshake(includeRegionId: false);
            Assert.True(SimMessages.TryReadHandshake(legacy, out SimRegionHandshake old));
            Assert.Equal(Guid.Empty, old.RegionId);
            Assert.Null(old.ColoName);
            Assert.False(old.SupportsServerBake);
        }

        private static byte[] BuildFullHandshake(bool includeRegionId = true)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(0x2Fu);
            writer.Write((byte)13);
            var name = System.Text.Encoding.UTF8.GetBytes("Sandbox Island\0");
            writer.Write(checked((byte)name.Length));
            writer.Write(name);
            writer.Write(new Guid("11111111-1111-1111-1111-111111111111").ToByteArray(bigEndian: true));
            writer.Write(true);
            writer.Write(25.5f);
            writer.Write(1.75f);
            writer.Write(new Guid("33333333-3333-3333-3333-333333333333").ToByteArray(bigEndian: true));
            for (var index = 1; index <= 8; index++)
            {
                writer.Write(new Guid(index, 0, 0, new byte[8]).ToByteArray(bigEndian: true));
            }

            foreach (var height in new[] { 10f, 20f, 30f, 40f, 5f, 6f, 7f, 8f })
            {
                writer.Write(height);
            }

            if (includeRegionId == true)
            {
                writer.Write(new Guid("22222222-2222-2222-2222-222222222222").ToByteArray(bigEndian: true));
                writer.Write(-1);
                writer.Write(100);
                foreach (var text in new[] { "dc4", "023", "Mainland" })
                {
                    var bytes = System.Text.Encoding.UTF8.GetBytes(text + "\0");
                    writer.Write(checked((byte)bytes.Length));
                    writer.Write(bytes);
                }

                writer.Write((byte)1);
                writer.Write(0x0000_0200_0000_0000UL);
                writer.Write(1UL);
            }

            return stream.ToArray();
        }
    }
}
