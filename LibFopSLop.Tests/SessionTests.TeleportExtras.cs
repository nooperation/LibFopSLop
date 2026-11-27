using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task LandmarkTeleportSendsTheZerocodedRequestAndSurfacesFailure()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                // Mostly-zero bytes so the zerocoded template entry actually compresses and sets the flag.
                var landmark = new Guid("00000000-0000-0000-0000-0000000000aa");
                var teleporting = client.Teleport.ToLandmarkAsync(landmark, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.TeleportLandmarkRequest, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.True((request.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(48, request.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(landmark, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));

                grid.Simulator.Send(MessageId.TeleportFailed, 106, TeleportFailedBody(GridFixture.Agent, "generic"), PacketFlags.Reliable);
                var failure = await Assert.ThrowsAsync<RemoteTeleportException>(() => teleporting);
                Assert.Equal("RemoteTeleportFailed", failure.Code);
                Assert.Equal("generic", failure.Detail);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LureAndRegionIdTeleportsSendTheirViewerBodies()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var lure = new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa");
                var luring = client.Teleport.ToLureAsync(lure, 0x8, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.TeleportLureRequest, token);
                Assert.False((request.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(52, request.Body.Length);
                Assert.Equal(lure, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(0x8u, BitConverter.ToUInt32(request.Body, 48));
                grid.Simulator.Send(MessageId.TeleportFailed, 107, TeleportFailedBody(GridFixture.Agent, "no loot"), PacketFlags.Reliable);
                await Assert.ThrowsAsync<RemoteTeleportException>(() => luring);

                var regionId = new Guid("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                var byId = client.Teleport.ToRegionIdAsync(regionId, new Vector3(4, 5, 6), new Vector3(0, 1, 0), token);
                var regionRequest = await grid.Simulator.ExpectAsync(MessageId.TeleportRequest, token);
                Assert.Equal(72, regionRequest.Body.Length);
                Assert.Equal(regionId, new Guid(regionRequest.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(6f, BitConverter.ToSingle(regionRequest.Body, 56));
                Assert.Equal(1f, BitConverter.ToSingle(regionRequest.Body, 64));
                grid.Simulator.Send(MessageId.TeleportFailed, 108, TeleportFailedBody(GridFixture.Agent, "offline"), PacketFlags.Reliable);
                await Assert.ThrowsAsync<RemoteTeleportException>(() => byId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task TeleportProgressAndScriptTeleportRequestsArePublished()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var progress = client.Subscribe<TeleportProgressEvent>();
                using var scripts = client.Subscribe<ScriptTeleportRequestedEvent>();
                await using var progressReader = progress.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var scriptReader = scripts.ReadAllAsync(token).GetAsyncEnumerator(token);

                grid.Simulator.Send(MessageId.TeleportProgress, 106, ProgressBody(GridFixture.Agent, 0x20, "contacting"), PacketFlags.Reliable);
                var stage = await ExpectEventAsync<TeleportProgressEvent>(progressReader, item => item.Message == "contacting");
                Assert.Equal(0x20u, stage.Flags);

                grid.Simulator.Send(MessageId.TeleportProgress, 107, ProgressBody(Guid.NewGuid(), 0x40, "other"), PacketFlags.Reliable);
                grid.Simulator.Send(MessageId.ScriptTeleportRequest, 108,
                    ScriptTeleportBody("object", "Sandbox Island", new Vector3(1, 2, 3), new Vector3(0, 0, 1), flags: null), PacketFlags.Reliable);
                var offered = await ExpectEventAsync<ScriptTeleportRequestedEvent>(scriptReader, item => item.SimName == "Sandbox Island");
                Assert.Equal("object", offered.ObjectName);
                Assert.Equal(new Vector3(1, 2, 3), offered.Position);
                Assert.Equal(3u, offered.Flags);

                grid.Simulator.Send(MessageId.ScriptTeleportRequest, 109,
                    ScriptTeleportBody("beacon", "Omidyar", Vector3.Zero, Vector3.UnitY, flags: 1u), PacketFlags.Reliable);
                var beacon = await ExpectEventAsync<ScriptTeleportRequestedEvent>(scriptReader, item => item.SimName == "Omidyar");
                Assert.Equal(1u, beacon.Flags);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] TeleportFailedBody(Guid agent, string reason)
        {
            var reasonBytes = System.Text.Encoding.UTF8.GetBytes(reason);
            var body = new byte[16 + 1 + reasonBytes.Length + 1 + 1];
            agent.ToByteArray(bigEndian: true).CopyTo(body, 0);
            body[16] = checked((byte)(reasonBytes.Length + 1));
            reasonBytes.CopyTo(body, 17);
            body[17 + reasonBytes.Length] = 0;
            body[18 + reasonBytes.Length] = 0;
            return body;
        }

        private static byte[] ProgressBody(Guid agent, uint flags, string message)
        {
            var messageBytes = System.Text.Encoding.UTF8.GetBytes(message);
            var body = new byte[16 + 4 + 1 + messageBytes.Length + 1];
            agent.ToByteArray(bigEndian: true).CopyTo(body, 0);
            BitConverter.TryWriteBytes(body.AsSpan(16), flags);
            body[20] = checked((byte)(messageBytes.Length + 1));
            messageBytes.CopyTo(body, 21);
            body[21 + messageBytes.Length] = 0;
            return body;
        }

        private static byte[] ScriptTeleportBody(string objectName, string simName, Vector3 position, Vector3 lookAt, uint? flags)
        {
            var objectBytes = System.Text.Encoding.UTF8.GetBytes(objectName);
            var simBytes = System.Text.Encoding.UTF8.GetBytes(simName);
            var optionsSize = flags.HasValue ? 1 + 4 : 0;
            var body = new byte[1 + objectBytes.Length + 1 + 1 + simBytes.Length + 1 + 12 + 12 + optionsSize];
            var offset = 0;
            body[offset++] = checked((byte)(objectBytes.Length + 1));
            objectBytes.CopyTo(body, offset);
            offset += objectBytes.Length;
            body[offset++] = 0;
            body[offset++] = checked((byte)(simBytes.Length + 1));
            simBytes.CopyTo(body, offset);
            offset += simBytes.Length;
            body[offset++] = 0;
            BitConverter.TryWriteBytes(body.AsSpan(offset), position.X);
            BitConverter.TryWriteBytes(body.AsSpan(offset + 4), position.Y);
            BitConverter.TryWriteBytes(body.AsSpan(offset + 8), position.Z);
            offset += 12;
            BitConverter.TryWriteBytes(body.AsSpan(offset), lookAt.X);
            BitConverter.TryWriteBytes(body.AsSpan(offset + 4), lookAt.Y);
            BitConverter.TryWriteBytes(body.AsSpan(offset + 8), lookAt.Z);
            offset += 12;
            if (flags.HasValue == true)
            {
                body[offset++] = 1;
                BitConverter.TryWriteBytes(body.AsSpan(offset), flags.Value);
            }

            return body;
        }
    }
}
