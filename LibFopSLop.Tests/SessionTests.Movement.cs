using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task DefaultObjectPermissionsPostViewerMasksAndRetryAfterFiveSeconds()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var permissionAttempts = 0;
            var masks = new List<(int Group, int Everyone, int NextOwner)>();
            grid.PreferencesHandler = async (request, ct) =>
            {
                var document = System.Xml.Linq.XElement.Parse(await request.Content!.ReadAsStringAsync(ct));
                if (document.Descendants("key").Any(key => key.Value == "hover_height") == true)
                {
                    return GridFixture.Ok("");
                }

                permissionAttempts++;
                if (permissionAttempts == 1)
                {
                    return new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError);
                }

                var values = document.Descendants("integer").Select(element => int.Parse(element.Value)).ToArray();
                masks.Add((values[0], values[1], values[2]));
                return GridFixture.Ok("");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var updated = client.Subscribe<DefaultObjectPermissionsUpdatedEvent>();
            await using var reader = updated.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var setting = client.Agent.SetDefaultObjectPermissionsAsync(
                    ObjectPermissionBits.Copy,
                    ObjectPermissionBits.Modify | ObjectPermissionBits.Transfer,
                    ObjectPermissionBits.Copy | ObjectPermissionBits.Transfer,
                    token);
                while (grid.Clock.HasOneShotTimer(TimeSpan.FromSeconds(5)) == false)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                }
                grid.Clock.Advance(TimeSpan.FromSeconds(5));
                await setting;
                Assert.Equal(2, permissionAttempts);
                var posted = Assert.Single(masks);
                Assert.Equal((int)ObjectPermissionBits.Copy, posted.Group);
                Assert.Equal((int)(ObjectPermissionBits.Modify | ObjectPermissionBits.Transfer), posted.Everyone);
                Assert.Equal((int)(ObjectPermissionBits.Copy | ObjectPermissionBits.Transfer), posted.NextOwner);
                var result = await ExpectEventAsync<DefaultObjectPermissionsUpdatedEvent>(reader, _ => true);
                Assert.Equal(ObjectPermissionBits.Copy, result.Group);
                // Move is a valid default bit (getGroupPerms/getNextOwnerPerms use it); other object bits are not.
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Agent.SetDefaultObjectPermissionsAsync(
                    (ObjectPermissionBits)(1u << 0), ObjectPermissionBits.None, ObjectPermissionBits.Copy, token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task HoverHeightSetterPostsTheViewerBodyAndPublishesTheAppliedValue()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var posted = new System.Collections.Concurrent.ConcurrentQueue<double>();
            grid.PreferencesHandler = async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("/preferences", request.RequestUri!.AbsolutePath);
                var document = System.Xml.Linq.XElement.Parse(await request.Content!.ReadAsStringAsync(ct));
                var real = document.Descendants("real").Single().Value;
                posted.Enqueue(double.Parse(real, System.Globalization.CultureInfo.InvariantCulture));
                return GridFixture.Ok("");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var hover = client.Subscribe<HoverHeightUpdatedEvent>();
            await using var events = client.ReadEventsAsync(token).GetAsyncEnumerator();
            await using var hoverReader = hover.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                await ExpectEventAsync<AvatarHoverInitializationEvent>(events, _ => true);
                Assert.Equal(0f, client.Agent.HoverHeight);

                await client.Agent.SetHoverHeightAsync(1.25f, token);
                var updated = await ExpectEventAsync<HoverHeightUpdatedEvent>(hoverReader, _ => true);
                Assert.Equal(1.25f, updated.HoverHeight);
                Assert.Equal(1.25f, client.Agent.HoverHeight);
                Assert.Contains(0d, posted);
                Assert.Contains(1.25d, posted);
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Agent.SetHoverHeightAsync(float.NaN, token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData(null, 256f)]
        [InlineData(64f, 64f)]
        public async Task AgentUpdateFarUsesInitialDrawDistanceAndCanChangeWhileConnected(float? configuredDistance, float expectedDistance)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            if (configuredDistance is { } distance)
            {
                client.InitialDrawDistance = distance;
            }

            Assert.Throws<ArgumentOutOfRangeException>(() => { client.InitialDrawDistance = float.PositiveInfinity; });
            try
            {
                await grid.ConnectAsync(client, token);
                var initial = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.Equal(expectedDistance, BinaryPrimitives.ReadSingleLittleEndian(initial.Body.AsSpan(105)));
                Assert.Equal(expectedDistance, client.Movement.DrawDistance);

                await client.Movement.SetDrawDistanceAsync(128, token);
                var changed = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.Equal(128f, BinaryPrimitives.ReadSingleLittleEndian(changed.Body.AsSpan(105)));
                Assert.Equal(128f, client.Movement.DrawDistance);

                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Movement.SetDrawDistanceAsync(0, token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Movement.SetDrawDistanceAsync(float.NaN, token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AvatarStartupSendsViewportAndWalkModeAndUsesTheLatestSimulatorPosition()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            await using var events = client.ReadEventsAsync(token).GetAsyncEnumerator();
            try
            {
                await grid.ConnectAsync(client, token);
                var viewport = await grid.Simulator.ExpectAsync(MessageId.AgentHeightWidth, token);
                Assert.Equal(Convert.FromHexString("1234567800000000D0020005"), viewport.Body[32..]);
                Assert.True(viewport.Flags.HasFlag(PacketFlags.Reliable));
                var initial = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.Equal(0u, Controls(initial));
                var animation = await grid.Simulator.ExpectAsync(MessageId.AgentAnimation, token);
                Assert.Equal(Convert.FromHexString("01EFCF670C2D188128973A034EBC806B67000100"), animation.Body[32..]);
                var walk = await grid.Simulator.ExpectAsync(MessageId.SetAlwaysRun, token);
                Assert.Equal(new byte[] { 0 }, walk.Body[32..]);
                Assert.Equal(new AvatarHoverInitializationEvent(true), await ExpectEventAsync<AvatarHoverInitializationEvent>(events, _ => true));

                var full = new byte[240];
                BinaryPrimitives.WriteUInt64LittleEndian(full, GridFixture.RegionHandle);
                full[10] = 1;
                full[11] = 42;
                GridFixture.Agent.TryWriteBytes(full.AsSpan(16), bigEndian: true, out _);
                full[36] = 47;
                full[51] = 76;
                BinaryPrimitives.WriteSingleLittleEndian(full.AsSpan(68), 128);
                const int positionSequence = 104;
                grid.Simulator.Send(MessageId.ObjectUpdate, positionSequence, full);
                Assert.Equal(new Vector3(128, 0, 0), (await ExpectEventAsync<AvatarPositionEvent>(events, _ => true)).Position);

                var terse = new byte[74];
                BinaryPrimitives.WriteUInt64LittleEndian(terse, GridFixture.RegionHandle);
                terse[10] = 1;
                terse[11] = 60;
                terse[12] = 42;
                terse[17] = 1;
                BinaryPrimitives.WriteSingleLittleEndian(terse.AsSpan(34), 99);
                grid.Simulator.Send(MessageId.ImprovedTerseObjectUpdate, 105, terse[..^1]);
                BinaryPrimitives.WriteSingleLittleEndian(terse.AsSpan(34), 129);
                grid.Simulator.Send(MessageId.ImprovedTerseObjectUpdate, 106, terse);
                Assert.Equal(new AvatarPositionEvent(GridFixture.RegionHandle, new Vector3(129, 0, 0)), await ExpectEventAsync<AvatarPositionEvent>(events, _ => true));

                await client.Movement.StopAsync(token);
                var update = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.Equal(129f, BinaryPrimitives.ReadSingleLittleEndian(update.Body.AsSpan(57)));
                Assert.Equal(0x4000u, Controls(update));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MovementEndsOnTimeButFlightPersistsUntilDisabled()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                var walk = await grid.Simulator.ExpectAsync(MessageId.SetAlwaysRun, token);
                grid.Simulator.Ack(104, walk.Sequence);
                await client.Movement.SetRunningAsync(true, token);
                grid.Clock.Advance(TimeSpan.FromMilliseconds(100));
                var run = await grid.Simulator.ExpectAsync(MessageId.SetAlwaysRun, token);
                Assert.Equal(new byte[] { 1 }, run.Body[32..]);

                await client.Movement.SetFlyingAsync(true, token);
                Assert.Equal(0x2000u, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));
                await client.Movement.PulseAsync(MovementControls.Forward | MovementControls.Up | MovementControls.TurnLeft, TimeSpan.FromMilliseconds(500), token);
                var moving = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.Equal(0x3511u, Controls(moving));

                grid.Clock.Advance(TimeSpan.FromMilliseconds(200));
                var turning = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.Equal(Controls(moving), Controls(turning));
                Assert.NotEqual(BinaryPrimitives.ReadSingleLittleEndian(moving.Body.AsSpan(40)), BinaryPrimitives.ReadSingleLittleEndian(turning.Body.AsSpan(40)));

                grid.Clock.Advance(TimeSpan.FromMilliseconds(300));
                Assert.Equal(0x2000u, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));
                grid.Clock.Advance(TimeSpan.FromMilliseconds(100));
                Assert.Equal(0x2000u, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));
                await client.Movement.SitOnGroundAsync(token);
                Assert.Equal(0x20000u, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));
                await client.Movement.StandAsync(token);
                Assert.Equal(0x10000u, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));
                await client.Movement.PulseAsync(MovementControls.NudgeRight, TimeSpan.FromMilliseconds(100), token);
                Assert.Equal(0x400000u, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task HeldMovementSurvivesThePulseLimitAndStopsOnRelease()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var startup = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                grid.Simulator.Ack(104, startup.Sequence);

                await client.Movement.SetInputAsync(MovementControls.Forward, token);
                Assert.Equal(0x401u, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));

                grid.Clock.Advance(TimeSpan.FromSeconds(6));
                Assert.Equal(0x401u, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));

                await client.Movement.SetInputAsync(MovementControls.None, token);
                Assert.Equal(0u, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));

                grid.Clock.Advance(TimeSpan.FromSeconds(1));
                Assert.Equal(0u, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData(false, 0u)]
        [InlineData(true, 0x2000u)]
        public async Task JumpSendsAndReleasesUpwardInputWithoutChangingFlight(bool flying, uint flightControl)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                await client.Movement.SetFlyingAsync(flying, token);
                Assert.Equal(flightControl, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));

                await client.Movement.JumpAsync(token);
                const uint upwards = 0x1010;
                Assert.Equal(flightControl | upwards, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));

                grid.Clock.Advance(TimeSpan.FromMilliseconds(100));
                Assert.Equal(flightControl | upwards, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));

                grid.Clock.Advance(TimeSpan.FromMilliseconds(100));
                Assert.Equal(flightControl, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));

                grid.Clock.Advance(TimeSpan.FromMilliseconds(100));
                Assert.Equal(flightControl, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GroundJumpCompletesTheSimulatorSignaledPreJumpAfterInputRelease()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentAnimation, token);
                await client.Movement.JumpAsync(token);
                Assert.Equal(0x1010u, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));

                var preJump = new Guid("7a4e87fe-de39-6fcb-6223-024b00893244");
                var body = new byte[39];
                GridFixture.Agent.TryWriteBytes(body, bigEndian: true, out _);
                body[16] = 1;
                preJump.TryWriteBytes(body.AsSpan(17), bigEndian: true, out _);
                BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(33), 14);
                grid.Simulator.Send(MessageId.AvatarAnimation, 104, body);
                grid.Simulator.Send(MessageId.StartPingCheck, 105, [42, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);

                grid.Clock.Advance(TimeSpan.FromMilliseconds(150));
                Assert.Equal(0x1010u, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));

                grid.Clock.Advance(TimeSpan.FromMilliseconds(50));
                Assert.Equal(0u, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));
                var stop = await grid.Simulator.ExpectAsync(MessageId.AgentAnimation, token);
                Assert.True(stop.Flags.HasFlag(PacketFlags.Reliable));
                Assert.Equal(preJump, new Guid(stop.Body.AsSpan(33, 16), bigEndian: true));
                Assert.Equal((byte)0, stop.Body[49]);
                Assert.Equal(0x8000u, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));

                grid.Clock.Advance(TimeSpan.FromMilliseconds(100));
                Assert.Equal(0u, Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static uint Controls(Packet update)
        {
            return BinaryPrimitives.ReadUInt32LittleEndian(update.Body.AsSpan(109));
        }
    }
}
