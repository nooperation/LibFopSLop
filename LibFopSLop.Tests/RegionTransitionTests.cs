using System.Buffers.Binary;
using System.Net;
using System.Numerics;
using System.Text;
using System.Xml.Linq;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed class RegionTransitionTests
    {
        [Fact]
        public void EnableSimulatorReadsNetworkOrderEndpointAndHandle()
        {
            var body = EnableSimulatorBody(0x0000040000000800, IPAddress.Parse("203.0.113.7"), 13000);
            Assert.True(SimMessages.TryReadEnableSimulator(body, out var simulator));
            Assert.Equal(0x0000040000000800UL, simulator.RegionHandle);
            Assert.Equal(new IPEndPoint(IPAddress.Parse("203.0.113.7"), 13000), simulator.EndPoint);
            Assert.False(SimMessages.TryReadEnableSimulator(body[..^1], out _));
            Assert.False(SimMessages.TryReadEnableSimulator([.. body, 0], out _));
        }

        [Fact]
        public void CrossedRegionReadsEndpointSeedAndArrivalPose()
        {
            var body = CrossedRegionBody("https://example.invalid/seed", new Vector3(128, 129, 30), new Vector3(0, 1, 0));
            Assert.True(SimMessages.TryReadCrossedRegion(body, out var region));
            Assert.Equal(GridFixture.Agent, region.AgentId);
            Assert.Equal(GridFixture.Session, region.SessionId);
            Assert.Equal(0x0000040100000800UL, region.Simulator.RegionHandle);
            Assert.Equal(13001, region.Simulator.EndPoint.Port);
            Assert.Equal("https://example.invalid/seed", region.SeedCapability);
            Assert.Equal(new Vector3(128, 129, 30), region.Position);
            Assert.Equal(new Vector3(0, 1, 0), region.LookAt);
            Assert.False(SimMessages.TryReadCrossedRegion(body[..^6], out _));
        }

        [Fact]
        public void TeleportFinishReadsDestinationAndFlags()
        {
            var body = TeleportFinishBody("https://example.invalid/seed", simAccess: 13, teleportFlags: 0x00000010);
            Assert.True(SimMessages.TryReadTeleportFinish(body, out var finish));
            Assert.Equal(GridFixture.Agent, finish.AgentId);
            Assert.Equal(42u, finish.LocationId);
            Assert.Equal(13002, finish.Simulator.EndPoint.Port);
            Assert.Equal("https://example.invalid/seed", finish.SeedCapability);
            Assert.Equal(13, finish.SimAccess);
            Assert.Equal(0x10u, finish.TeleportFlags);
            Assert.False(SimMessages.TryReadTeleportFinish(body[..^2], out _));
        }

        [Fact]
        public void TeleportStartAndConfirmEnableSimulatorValidateTheirBodies()
        {
            var start = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(start, 0x20);
            Assert.True(SimMessages.TryReadTeleportStart(start, out var flags));
            Assert.Equal(0x20u, flags);
            Assert.False(SimMessages.TryReadTeleportStart([1, 2], out _));

            var confirm = new byte[32];
            GridFixture.Agent.ToByteArray(bigEndian: true).CopyTo(confirm, 0);
            GridFixture.Session.ToByteArray(bigEndian: true).CopyTo(confirm, 16);
            Assert.True(SimMessages.TryReadConfirmEnableSimulator(confirm, out var agent, out var session));
            Assert.Equal(GridFixture.Agent, agent);
            Assert.Equal(GridFixture.Session, session);
            Assert.False(SimMessages.TryReadConfirmEnableSimulator([.. confirm, 0], out _, out _));

            Assert.True(SimMessages.TryReadDisableSimulator([], out var acknowledged));
            Assert.True(acknowledged);
            Assert.False(SimMessages.TryReadDisableSimulator([0], out _));
        }

        [Fact]
        public void TeleportCancelUsesTheAgentDataOnlyBody()
        {
            var body = SimMessages.TeleportCancel(GridFixture.Agent, GridFixture.Session);
            Assert.Equal(32, body.Length);
            Assert.Equal(GridFixture.Agent, new Guid(body.AsSpan(0, 16), bigEndian: true));
            Assert.Equal(GridFixture.Session, new Guid(body.AsSpan(16, 16), bigEndian: true));
        }

        private static byte[] EnableSimulatorBody(ulong handle, IPAddress address, int port)
        {
            var body = new byte[14];
            BinaryPrimitives.WriteUInt64LittleEndian(body, handle);
            address.GetAddressBytes().CopyTo(body, 8);
            BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(12), checked((ushort)port));
            return body;
        }

        private static byte[] CrossedRegionBody(string seed, Vector3 position, Vector3 lookAt)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write(GridFixture.Session.ToByteArray(bigEndian: true));
            writer.Write(IPAddress.Parse("198.51.100.9").GetAddressBytes());
            var port = new byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(port, 13001);
            stream.Write(port);
            writer.Write(0x0000040100000800UL);
            var seedBytes = Encoding.UTF8.GetBytes(seed);
            writer.Write(checked((ushort)(seedBytes.Length + 1)));
            writer.Write(seedBytes);
            writer.Write((byte)0);
            WriteVector(writer, position);
            WriteVector(writer, lookAt);
            return stream.ToArray();
        }

        private static byte[] TeleportFinishBody(string seed, byte simAccess, uint teleportFlags)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write(42u);
            writer.Write(IPAddress.Parse("198.51.100.10").GetAddressBytes());
            var port = new byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(port, 13002);
            stream.Write(port);
            writer.Write(0x0000040100000900UL);
            var seedBytes = Encoding.UTF8.GetBytes(seed);
            writer.Write(checked((ushort)(seedBytes.Length + 1)));
            writer.Write(seedBytes);
            writer.Write((byte)0);
            writer.Write(simAccess);
            writer.Write(teleportFlags);
            return stream.ToArray();
        }

        private static void WriteVector(BinaryWriter writer, Vector3 value)
        {
            writer.Write(value.X);
            writer.Write(value.Y);
            writer.Write(value.Z);
        }

        [Fact]
        public async Task TheLastAcknowledgementNeverEndsTheAgentsQueue()
        {
            // The simulator takes done=true as the end of the agent's queue in that region for good: an agent that came
            // back got a new queue that delivered nothing, so teleports and parcel reads hung.
            var body = string.Empty;
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["EventQueueGet"] = new("https://example.invalid/queue") });
            using var http = new GridHttp(new StubHttpHandler(async (request, token) =>
            {
                body = await request.Content!.ReadAsStringAsync(token);
                return GridFixture.Ok("<llsd><undef /></llsd>");
            }));

            await http.AcknowledgeEventQueueAsync(grants, new LlsdXml.Scalar<int>(7), TestContext.Current.CancellationToken);

            var map = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(body)));
            Assert.Equal(new LlsdXml.Scalar<int>(7), map.Entries["ack"]);
            Assert.Equal(new LlsdXml.Scalar<bool>(false), map.Entries["done"]);
        }
    }
}
