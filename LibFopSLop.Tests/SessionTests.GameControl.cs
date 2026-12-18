using System.Buffers.Binary;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public void GameControlDataDropsTrailingZeroAxesAndEmptyButtonBlocks()
        {
            var agent = Guid.NewGuid();
            var session = Guid.NewGuid();
            short[] axes = [100, -200, 0, 0, 0, 0];
            short[] modeAxes = [0, 0, 32767, 0, 0];
            var body = SimMessages.GameControlData(agent, session, 7, (byte)GameControlMode.Captive, axes, 0, modeAxes, 0x41);

            Assert.Equal(agent, new Guid(body.AsSpan(0, 16), bigEndian: true));
            Assert.Equal(session, new Guid(body.AsSpan(16, 16), bigEndian: true));
            Assert.Equal(7, body[32]);
            Assert.Equal(3, body[33]);
            var offset = 34;
            Assert.Equal(2, body[offset++]);
            Assert.Equal(100, BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(offset)));
            Assert.Equal(-200, BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(offset + 2)));
            offset += 4;
            Assert.Equal(0, body[offset++]);
            Assert.Equal(3, body[offset++]);
            Assert.Equal(0, BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(offset)));
            Assert.Equal(32767, BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(offset + 4)));
            offset += 6;
            Assert.Equal(1, body[offset++]);
            Assert.Equal(0x41u, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset)));
            Assert.Equal(offset + 4, body.Length);

            var idle = SimMessages.GameControlData(agent, session, 0, 0, [0, 0, 0, 0, 0, 0, 5], 0, [], 0);
            Assert.Equal(34 + 4, idle.Length);
        }

        [Fact]
        public void GameControlScheduleSendsChangesAtOnceAndBacksOffResends()
        {
            var scheduler = new GameControlScheduler();
            var agent = Guid.NewGuid();
            var t = TimeSpan.FromSeconds(10);

            // Never sent: due immediately, packet 0.
            Assert.True(scheduler.TryTakeDue(t, agent, agent, out var first));
            Assert.Equal(0, first[32]);
            Assert.False(scheduler.TryTakeDue(t + TimeSpan.FromMilliseconds(99), agent, agent, out _));
            Assert.True(scheduler.TryTakeDue(t + TimeSpan.FromMilliseconds(101), agent, agent, out var resend));
            Assert.Equal(1, resend[32]);
            t += TimeSpan.FromMilliseconds(101);
            // Second resend waits 400 ms.
            Assert.False(scheduler.TryTakeDue(t + TimeSpan.FromMilliseconds(399), agent, agent, out _));
            Assert.True(scheduler.TryTakeDue(t + TimeSpan.FromMilliseconds(401), agent, agent, out _));
            t += TimeSpan.FromMilliseconds(401);

            // A change pulls the deadline in to the 1/45 s floor and restarts the backoff.
            scheduler.Update(GameControlMode.Avatar, [1000], 0, [], 0, t);
            Assert.False(scheduler.TryTakeDue(t + TimeSpan.FromMilliseconds(20), agent, agent, out _));
            Assert.True(scheduler.TryTakeDue(t + TimeSpan.FromMilliseconds(23), agent, agent, out var changed));
            Assert.Equal(1, changed[34]);
            t += TimeSpan.FromMilliseconds(23);
            Assert.False(scheduler.TryTakeDue(t + TimeSpan.FromMilliseconds(99), agent, agent, out _));

            // An identical update is not a change.
            scheduler.Update(GameControlMode.Avatar, [1000], 0, [], 0, t);
            Assert.False(scheduler.TryTakeDue(t + TimeSpan.FromMilliseconds(50), agent, agent, out _));

            // Repeated changes never push an already pending deadline later.
            scheduler.Update(GameControlMode.Avatar, [2000], 0, [], 0, t);
            scheduler.Update(GameControlMode.Avatar, [3000], 0, [], 0, t + TimeSpan.FromMilliseconds(20));
            Assert.True(scheduler.TryTakeDue(t + TimeSpan.FromMilliseconds(23), agent, agent, out _));

            scheduler.SendEnabled = false;
            scheduler.Update(GameControlMode.Flycam, [], 1, [], 0, t + TimeSpan.FromSeconds(1));
            Assert.False(scheduler.TryTakeDue(t + TimeSpan.FromSeconds(5), agent, agent, out _));
        }

        [Fact]
        public void GameControlSendFloorTracksTheSimulatorFrameRate()
        {
            var scheduler = new GameControlScheduler();
            var agent = Guid.NewGuid();
            var t = TimeSpan.FromSeconds(10);
            Assert.True(scheduler.TryTakeDue(t, agent, agent, out _));

            // A 10 fps simulator: changes wait 100 ms; the first resend waits max(100 ms, floor).
            scheduler.SetServerFrameRate(10f);
            scheduler.Update(GameControlMode.Avatar, [5], 0, [], 0, t);
            Assert.False(scheduler.TryTakeDue(t + TimeSpan.FromMilliseconds(99), agent, agent, out _));
            Assert.True(scheduler.TryTakeDue(t + TimeSpan.FromMilliseconds(101), agent, agent, out _));
            t += TimeSpan.FromMilliseconds(101);

            // Above 45 fps and invalid values fall back to the 45 Hz floor; 0.5 fps clamps to 1 Hz.
            scheduler.SetServerFrameRate(90f);
            scheduler.Update(GameControlMode.Avatar, [6], 0, [], 0, t);
            Assert.True(scheduler.TryTakeDue(t + TimeSpan.FromMilliseconds(23), agent, agent, out _));
            t += TimeSpan.FromMilliseconds(23);
            scheduler.SetServerFrameRate(0.5f);
            // The pending 100 ms resend is never pushed later by a change (std::min in scheduleImmediateResend).
            scheduler.Update(GameControlMode.Avatar, [7], 0, [], 0, t);
            Assert.True(scheduler.TryTakeDue(t + TimeSpan.FromMilliseconds(101), agent, agent, out _));
            t += TimeSpan.FromMilliseconds(101);
            // After that send the next one waits the 1 s floor, change or not.
            scheduler.Update(GameControlMode.Avatar, [8], 0, [], 0, t);
            Assert.False(scheduler.TryTakeDue(t + TimeSpan.FromMilliseconds(999), agent, agent, out _));
            Assert.True(scheduler.TryTakeDue(t + TimeSpan.FromMilliseconds(1001), agent, agent, out _));
            scheduler.SetServerFrameRate(float.NaN);
        }

        [Fact]
        public async Task GameControlDataIsSentOnlyWhereTheRegionEnablesIt()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var enabled = false;
            grid.SimulatorFeaturesHandler = (_, _) => Task.FromResult(GridFixture.Ok(
                $"<llsd><map><key>GameControlEnabled</key><boolean>{(enabled ? "true" : "false")}</boolean></map></llsd>"));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.False((await client.Features.GetAsync(token)).GameControlEnabled);
                client.GameControl.Submit(GameControlMode.Avatar, [0, -16383], 1u << 11, [0, 32767], 1u << 11);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.GameControlData, TimeSpan.FromMilliseconds(400), token));
                Assert.Equal(0, client.GameControl.Snapshot.Sent);

                enabled = true;
                Assert.True((await client.Features.RefreshAsync(token)).GameControlEnabled);
                client.GameControl.Submit(GameControlMode.Captive, [0, -16383], 1u << 11, [0, 32767], 1u << 11);
                var packet = await grid.Simulator.ExpectAsync(MessageId.GameControlData, token);
                Assert.True((packet.Flags & PacketFlags.Reliable) == 0);
                Assert.Equal(GridFixture.Agent, new Guid(packet.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(packet.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(0, packet.Body[32]);
                Assert.Equal((byte)GameControlMode.Captive, packet.Body[33]);
                Assert.Equal(2, packet.Body[34]);
                Assert.Equal(-16383, BinaryPrimitives.ReadInt16LittleEndian(packet.Body.AsSpan(37)));
                Assert.Equal(1, packet.Body[39]);
                Assert.Equal(1u << 11, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(40)));

                // The session tick repeats the unchanged state with a growing period.
                grid.Clock.Advance(TimeSpan.FromMilliseconds(250));
                var resend = await grid.Simulator.ExpectAsync(MessageId.GameControlData, token);
                Assert.Equal(1, resend.Body[32]);
                Assert.Equal(packet.Body.AsSpan(33).ToArray(), resend.Body.AsSpan(33).ToArray());
                var snapshot = client.GameControl.Snapshot;
                Assert.True(snapshot.RegionEnabled);
                Assert.True(snapshot.Sent >= 2);
                Assert.Equal(GameControlMode.Captive, snapshot.Mode);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
