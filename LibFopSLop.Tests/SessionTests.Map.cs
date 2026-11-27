using System.Buffers.Binary;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task MapLookupRequiresMatchingRegionAndOwnAgentRatherThanAck(bool timeout, bool nonexistent)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var regions = client.Subscribe<MapRegionsEvent>();
            await using var reader = regions.ReadAllAsync(token).GetAsyncEnumerator(token);
            const string Name = "Fixture + Region (Test)";
            try
            {
                await grid.ConnectAsync(client, token);
                var lookup = client.Map.GetRegionAsync(Name, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.MapNameRequest, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.False((request.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(32)));
                Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(36)));
                Assert.Equal(0, request.Body[40]);
                Assert.Equal(Name, Encoding.UTF8.GetString(request.Body.AsSpan(42, request.Body[41] - 1)));
                grid.Simulator.Ack(104, request.Sequence);
                grid.Simulator.Send(MessageId.MapBlockReply, 105, MapReplyBody(GridFixture.Session, Name));
                await ExpectEventAsync<MapRegionsEvent>(reader, _ => true);
                Assert.False(lookup.IsCompleted);
                grid.Simulator.Send(MessageId.MapBlockReply, 106, MapReplyBody(GridFixture.Agent, Name, flags: 0));
                await ExpectEventAsync<MapRegionsEvent>(reader, _ => true);
                Assert.False(lookup.IsCompleted);
                grid.Simulator.Send(MessageId.MapBlockReply, 107, MapReplyBody(GridFixture.Agent, ""));
                await ExpectEventAsync<MapRegionsEvent>(reader, _ => true);
                Assert.False(lookup.IsCompleted);
                if (timeout == true)
                {
                    grid.Clock.Advance(TimeSpan.FromSeconds(21));
                    Assert.Equal("MapRegionConfirmationTimeout", (await Assert.ThrowsAsync<MapException>(() => lookup)).Code);
                    return;
                }

                grid.Simulator.Send(MessageId.MapBlockReply, 108, MapReplyBody(GridFixture.Agent, Name.ToLowerInvariant(), access: nonexistent == true ? byte.MaxValue : (byte)13));
                if (nonexistent == true)
                {
                    Assert.Equal("MapRegionDoesNotExist", (await Assert.ThrowsAsync<MapException>(() => lookup)).Code);
                    return;
                }
                var region = await lookup;
                Assert.Equal(Name.ToLowerInvariant(), region.Name);
                Assert.Equal(((ulong)1000 * 256 << 32) | ((ulong)1100 * 256), region.RegionHandle);
                Assert.Equal(20, region.WaterHeight);
                Assert.Equal(7, region.Agents);
                Assert.Equal(GridFixture.Session, region.ImageId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("")]
        [InlineData("Region\nname")]
        [InlineData("invalid-unicode")]
        [InlineData("oversized-name")]
        public async Task MapLookupRejectsInvalidNamesBeforeConnection(string name)
        {
            if (name == "invalid-unicode")
            {
                name = new string((char)0xd800, 1);
            }
            if (name == "oversized-name")
            {
                name = new string('x', byte.MaxValue);
            }

            await using var client = new SecondLifeClient();
            await Assert.ThrowsAnyAsync<ArgumentException>(() => client.Map.GetRegionAsync(name, TestContext.Current.CancellationToken));
        }

        [Fact]
        public void MapReplyRequiresAllTypedFields()
        {
            var body = MapReplyBody(GridFixture.Agent, "Region");
            Assert.True(SimMessages.TryReadMapRegions(body, out _, out _, out _));
            Assert.False(SimMessages.TryReadMapRegions(body.AsSpan(0, body.Length - 1), out _, out _, out _));
        }

        private static byte[] MapReplyBody(Guid agentId, string name, uint flags = 2, byte access = 13)
        {
            using var body = new MemoryStream();
            using var writer = new BinaryWriter(body);
            writer.Write(agentId.ToByteArray(bigEndian: true));
            writer.Write(flags);
            writer.Write((byte)2);
            WriteMapRegion(writer, name, 1000, 1100, access);
            WriteMapRegion(writer, name.ToLowerInvariant(), 0, 0, byte.MaxValue);
            return body.ToArray();
        }

        private static void WriteMapRegion(BinaryWriter writer, string name, ushort x, ushort y, byte access)
        {
            writer.Write(x);
            writer.Write(y);
            var text = Encoding.UTF8.GetBytes(name);
            writer.Write((byte)(text.Length + 1));
            writer.Write(text);
            writer.Write((byte)0);
            writer.Write(access);
            writer.Write(123u);
            writer.Write((byte)20);
            writer.Write((byte)7);
            writer.Write(GridFixture.Session.ToByteArray(bigEndian: true));
        }
    }
}
