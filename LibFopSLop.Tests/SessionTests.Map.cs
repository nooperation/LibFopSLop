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

        [Fact]
        public async Task MapBlockRequestUsesTemplateFieldOrderAndResolvesHandleExistence()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var range = client.Map.GetRegionsAsync(1000, 1100, 1001, 1101, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.MapBlockRequest, token);
                Assert.Equal(49, request.Body.Length);
                Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(32)));
                Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(36)));
                Assert.Equal(0, request.Body[40]);
                Assert.Equal(1000, BinaryPrimitives.ReadUInt16LittleEndian(request.Body.AsSpan(41)));
                Assert.Equal(1001, BinaryPrimitives.ReadUInt16LittleEndian(request.Body.AsSpan(43)));
                Assert.Equal(1100, BinaryPrimitives.ReadUInt16LittleEndian(request.Body.AsSpan(45)));
                Assert.Equal(1101, BinaryPrimitives.ReadUInt16LittleEndian(request.Body.AsSpan(47)));
                grid.Simulator.Send(MessageId.MapBlockReply, 105, MapBlockReplyBody(0x2u, ("Fixture One", 1000, 1100, (byte)13), ("Fixture Two", 1001, 1101, (byte)13)));
                var rows = await range;
                Assert.Equal(2, rows.Count);
                Assert.Equal("Fixture One", rows[0].Name);
                Assert.Equal("Fixture Two", rows[1].Name);

                var handle = ((ulong)1001 * 256 << 32) | ((ulong)1101 * 256);
                var existence = client.Map.GetRegionByHandleAsync(handle, token);
                var existsRequest = await grid.Simulator.ExpectAsync(MessageId.MapBlockRequest, token);
                Assert.Equal(0x00010000u, BinaryPrimitives.ReadUInt32LittleEndian(existsRequest.Body.AsSpan(32)));
                Assert.Equal(1001, BinaryPrimitives.ReadUInt16LittleEndian(existsRequest.Body.AsSpan(41)));
                Assert.Equal(1001, BinaryPrimitives.ReadUInt16LittleEndian(existsRequest.Body.AsSpan(43)));
                Assert.Equal(1101, BinaryPrimitives.ReadUInt16LittleEndian(existsRequest.Body.AsSpan(45)));
                Assert.Equal(1101, BinaryPrimitives.ReadUInt16LittleEndian(existsRequest.Body.AsSpan(47)));
                grid.Simulator.Send(MessageId.MapBlockReply, 106, MapBlockReplyBody(0x00010000u, ("Fixture Two", 1001, 1101, (byte)13)));
                Assert.Equal(handle, (await existence)?.RegionHandle);

                var missing = client.Map.GetRegionByHandleAsync(handle, token);
                await grid.Simulator.ExpectAsync(MessageId.MapBlockRequest, token);
                grid.Simulator.Send(MessageId.MapBlockReply, 107, MapBlockReplyBody(0x00010000u, (string.Empty, 1001, 1101, byte.MaxValue)));
                Assert.Null(await missing);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] MapBlockReplyBody(uint flags, params (string Name, ushort X, ushort Y, byte Access)[] regions)
        {
            using var body = new MemoryStream();
            using var writer = new BinaryWriter(body);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write(flags);
            writer.Write(checked((byte)regions.Length));
            foreach (var region in regions)
            {
                WriteMapRegion(writer, region.Name, region.X, region.Y, region.Access);
            }

            return body.ToArray();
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

        [Theory]
        [InlineData("Fix", "fix")]
        [InlineData("Fi", "fi#")]
        public async Task FindsEveryRegionANameBegins(string typed, string asked)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var search = client.Map.FindRegionsAsync(typed, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.MapNameRequest, token);
                Assert.Equal(asked, Encoding.UTF8.GetString(request.Body.AsSpan(42, request.Body[41] - 1)));
                grid.Simulator.Send(MessageId.MapBlockReply, 105, MapRowsBody(("Fixture B", 1001, 13), ("Other", 1002, 13)));
                grid.Simulator.Send(MessageId.MapBlockReply, 106, MapRowsBody(("fixture a", 1003, 254), ("Fixture C", 0, byte.MaxValue)));
                Assert.Equal(["fixture a", "Fixture B"], (await search).Select(static region => region.Name));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] MapRowsBody(params (string Name, ushort X, byte Access)[] rows)
        {
            using var body = new MemoryStream();
            using var writer = new BinaryWriter(body);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write(2u);
            writer.Write((byte)rows.Length);
            foreach (var (name, x, access) in rows)
            {
                WriteMapRegion(writer, name, x, 1100, access);
            }

            return body.ToArray();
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
