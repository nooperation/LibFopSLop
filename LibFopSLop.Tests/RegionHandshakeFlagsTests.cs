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
    }
}
