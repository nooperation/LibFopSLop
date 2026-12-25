using System.Numerics;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task PauseAndResumeShareOneIncreasingSerialNumber()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Agent.PauseAsync(token);
                var pause = await grid.Simulator.ExpectAsync(MessageId.AgentPause, token);
                Assert.True((pause.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(36, pause.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(pause.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(pause.Body.AsSpan(16, 16), bigEndian: true));
                var pauseSerial = BitConverter.ToUInt32(pause.Body, 32);
                Assert.Equal(1u, pauseSerial);

                await client.Agent.ResumeAsync(token);
                var resume = await grid.Simulator.ExpectAsync(MessageId.AgentResume, token);
                Assert.Equal(36, resume.Body.Length);
                Assert.Equal(pauseSerial + 1, BitConverter.ToUInt32(resume.Body, 32));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task TheNextRegionIsToldTheReportedViewportAndFieldOfView()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Agent.SetFieldOfViewAsync(1.25f, token);
                await client.Agent.SetViewportSizeAsync(768, 1024, token);

                var pending = client.Teleport.ToRegionAsync(NeighborHandle, new Vector3(10, 20, 30), Vector3.UnitY, token);
                await grid.Simulator.ExpectAsync(MessageId.TeleportLocationRequest, token);
                grid.Simulator.Send(MessageId.CrossedRegion, 106, CrossedRegionBody(GridFixture.Seed.AbsoluteUri, NeighborHandle, new Vector3(10, 20, 30)), PacketFlags.Reliable);
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                var reply = await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                grid.Neighbor.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent, NeighborHandle));
                grid.Neighbor.Ack(103, reply.Sequence);
                await pending.WaitAsync(token);

                var size = await grid.Neighbor.ExpectAsync(MessageId.AgentHeightWidth, token);
                Assert.Equal(768, BitConverter.ToUInt16(size.Body, 40));
                Assert.Equal(1024, BitConverter.ToUInt16(size.Body, 42));
                var fov = await grid.Neighbor.ExpectAsync(MessageId.AgentFOV, token);
                Assert.Equal(1.25f, BitConverter.ToSingle(fov.Body, 40), 5);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task FieldOfViewAndViewportCarryTheCircuitCodeAndRejectBadValues()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Agent.SetFieldOfViewAsync(1.25f, token);
                var fov = await grid.Simulator.ExpectAsync(MessageId.AgentFOV, token);
                Assert.Equal(44, fov.Body.Length);
                Assert.Equal(GridFixture.CircuitCode, BitConverter.ToUInt32(fov.Body, 32));
                Assert.Equal(0u, BitConverter.ToUInt32(fov.Body, 36));
                Assert.Equal(1.25f, BitConverter.ToSingle(fov.Body, 40), 5);

                await client.Agent.SetViewportSizeAsync(768, 1024, token);
                var size = await grid.Simulator.ExpectAsync(MessageId.AgentHeightWidth, token);
                Assert.Equal(44, size.Body.Length);
                Assert.Equal(GridFixture.CircuitCode, BitConverter.ToUInt32(size.Body, 32));
                Assert.Equal(768, BitConverter.ToUInt16(size.Body, 40));
                Assert.Equal(1024, BitConverter.ToUInt16(size.Body, 42));

                // A repeat is suppressed; out-of-range finite values clamp to the camera limits.
                await client.Agent.SetFieldOfViewAsync(1.25f, token);
                await client.Agent.SetFieldOfViewAsync(0f, token);
                var clampedLow = await grid.Simulator.ExpectAsync(MessageId.AgentFOV, token);
                Assert.Equal(0.1f, BitConverter.ToSingle(clampedLow.Body, 40), 5);
                Assert.Equal(0.1f, client.Agent.FieldOfView!.Value, 5);
                await client.Agent.SetFieldOfViewAsync(5f, token);
                var clampedHigh = await grid.Simulator.ExpectAsync(MessageId.AgentFOV, token);
                Assert.Equal(3.1f, BitConverter.ToSingle(clampedHigh.Body, 40), 5);
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Agent.SetFieldOfViewAsync(float.NaN, token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Agent.SetViewportSizeAsync(0, 1024, token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task VelocityInterpolationTogglesBetweenTheTwoMessages()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Agent.SetVelocityInterpolationAsync(true, token);
                var on = await grid.Simulator.ExpectAsync(MessageId.VelocityInterpolateOn, token);
                Assert.Equal(32, on.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(on.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(on.Body.AsSpan(16, 16), bigEndian: true));

                await client.Agent.SetVelocityInterpolationAsync(false, token);
                var off = await grid.Simulator.ExpectAsync(MessageId.VelocityInterpolateOff, token);
                Assert.Equal(32, off.Body.Length);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
