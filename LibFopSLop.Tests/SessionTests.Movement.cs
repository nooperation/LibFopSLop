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
        public async Task AgentUpdateCameraCenterCarriesTheAvatarRelativeCameraOffset()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var initial = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                var avatarCenter = ReadVector(initial.Body.AsSpan(57));
                Assert.Equal(Vector3.Zero, client.Camera.CenterOffset);

                client.Camera.CenterOffset = new Vector3(1, 2, 3);
                // Advancing the clock may first retransmit the unacked initial update; wait for a fresh one.
                var expected = avatarCenter + new Vector3(1, 2, 3);
                var matched = false;
                for (var attempt = 0; attempt < 6 && matched == false; attempt++)
                {
                    grid.Clock.Advance(TimeSpan.FromSeconds(1));
                    var moved = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                    matched = ReadVector(moved.Body.AsSpan(57)) == expected;
                }

                Assert.True(matched, "The AgentUpdate camera centre never carried the configured offset.");
                Assert.Throws<ArgumentOutOfRangeException>(() => client.Camera.CenterOffset = new Vector3(float.NaN, 0, 0));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SetLookUpdatesTheFacingAndSendsAnAgentUpdate()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);

                await client.Movement.SetLookAsync(0.25f, 0.5f, token);
                var update = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                // BodyRotation sends the quaternion XYZ only; Z is sin(yaw/2).
                Assert.Equal(MathF.Sin(0.125f), BinaryPrimitives.ReadSingleLittleEndian(update.Body.AsSpan(40)), 4);
                var heading = client.Avatar.Heading;
                Assert.Equal(0.25f, MathF.Atan2(heading.Y, heading.X), 3);
                Assert.Equal(0.5f, MathF.Asin(heading.Z), 3);

                // The official mouselook pitch clamps just inside the poles.
                await client.Movement.SetLookAsync(0.25f, 3f, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.InRange(client.Avatar.Heading.Z, 0.999f, 1f);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MouselookTogglesTheAgentUpdateControlFlag()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);

                await client.Movement.SetMouselookAsync(true, token);
                var firstPerson = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                // AGENT_CONTROL_MOUSELOOK is 0x00040000 (indra_constants.h).
                Assert.True((Controls(firstPerson) & 0x00040000u) != 0);

                await client.Movement.SetMouselookAsync(false, token);
                var thirdPerson = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.True((Controls(thirdPerson) & 0x00040000u) == 0);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MouselookSendsTheCameraBasisAsHeadRotation()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                await client.Movement.SetMouselookAsync(true, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);

                const float yaw = 0.25f;
                const float pitch = 0.5f;
                await client.Movement.SetLookAsync(yaw, pitch, token);
                var update = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);

                // LLAgent::getHeadRotation in mouselook returns the camera basis: its X axis is the look
                // direction. The writer sends XYZ only; W is the nonnegative root.
                var x = BinaryPrimitives.ReadSingleLittleEndian(update.Body.AsSpan(44));
                var y = BinaryPrimitives.ReadSingleLittleEndian(update.Body.AsSpan(48));
                var z = BinaryPrimitives.ReadSingleLittleEndian(update.Body.AsSpan(52));
                var lengthSquared = (x * x) + (y * y) + (z * z);
                Assert.InRange(lengthSquared, 0f, 1f);
                var headRotation = new Quaternion(x, y, z, MathF.Sqrt(MathF.Max(0f, 1f - lengthSquared)));
                var look = Vector3.Transform(Vector3.UnitX, headRotation);
                var expected = new Vector3(
                    MathF.Cos(yaw) * MathF.Cos(pitch),
                    MathF.Sin(yaw) * MathF.Cos(pitch),
                    MathF.Sin(pitch));
                Assert.True(Vector3.Distance(look, expected) < 0.001f);
                // A body-yaw-only head rotation would leave X and Y at zero; the pitch must be present.
                Assert.True(MathF.Abs(x) > 0.01f || MathF.Abs(y) > 0.01f);
                // BodyRotation still carries the yaw only (Z = sin(yaw/2)).
                Assert.Equal(MathF.Sin(yaw / 2), BinaryPrimitives.ReadSingleLittleEndian(update.Body.AsSpan(40)), 4);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AwayTogglesTheAgentUpdateControlFlag()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                // InitializeAvatar clears a stale busy/DND animation after the first update.
                var busyStop = await grid.Simulator.ExpectAsync(MessageId.AgentAnimation, token);
                Assert.Equal(Guid.Parse("efcf670c-2d18-8128-973a-034ebc806b67"), new Guid(busyStop.Body.AsSpan(33, 16), bigEndian: true));

                await client.Movement.SetAwayAsync(true, token);
                // LLAgent::setAFK starts the away animation before setting the control flag; other
                // viewers derive the (Away) tag and slump pose from this signaled animation.
                var awayAnimation = await grid.Simulator.ExpectAsync(MessageId.AgentAnimation, token);
                Assert.Equal(Guid.Parse("fd037134-85d4-f241-72c6-4f42164fedee"), new Guid(awayAnimation.Body.AsSpan(33, 16), bigEndian: true));
                Assert.NotEqual(0, awayAnimation.Body[49]);
                var away = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                // AGENT_CONTROL_AWAY is 0x08000000 and LLAgent::setAFK sends the stop control with it.
                Assert.True((Controls(away) & 0x08000000u) != 0);
                Assert.True((Controls(away) & 0x00004000u) != 0);

                await client.Movement.SetAwayAsync(false, token);
                var backAnimation = await grid.Simulator.ExpectAsync(MessageId.AgentAnimation, token);
                Assert.Equal(Guid.Parse("fd037134-85d4-f241-72c6-4f42164fedee"), new Guid(backAnimation.Body.AsSpan(33, 16), bigEndian: true));
                Assert.Equal(0, backAnimation.Body[49]);
                var back = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.True((Controls(back) & 0x08000000u) == 0);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MouseButtonSendsTheModeSpecificScriptClickControl()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);

                // script_trigger_lbutton sends the mouselook button pair in first person
                // (llviewerinput.cpp:942-955; AGENT_CONTROL_ML_LBUTTON_DOWN/UP are 0x40000000/0x80000000).
                await client.Movement.SetMouselookAsync(true, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                await client.Movement.SetMouseButtonAsync(true, token);
                var mouseLookDown = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.True((Controls(mouseLookDown) & 0x40000000u) != 0);
                Assert.True((Controls(mouseLookDown) & 0x10000000u) == 0);

                await client.Movement.SetMouseButtonAsync(false, token);
                var mouseLookUp = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.True((Controls(mouseLookUp) & 0x80000000u) != 0);

                // The third-person pair is AGENT_CONTROL_LBUTTON_DOWN/UP (0x10000000/0x20000000).
                await client.Movement.SetMouselookAsync(false, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                await client.Movement.SetMouseButtonAsync(true, token);
                var leftDown = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.True((Controls(leftDown) & 0x10000000u) != 0);
                Assert.True((Controls(leftDown) & 0x40000000u) == 0);

                await client.Movement.SetMouseButtonAsync(false, token);
                var leftUp = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.True((Controls(leftUp) & 0x20000000u) != 0);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task CrouchHoldsTheDownControlUntilJumpOrFlightClearsIt()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);

                // Shift+C latches the crouch: the update carries UP_NEG (0x20) with FAST_UP (0x1000)
                // (LLAgent::isCrouching drives the per-frame moveUp(-1)). Unacked updates can be
                // retransmitted ahead of the fresh one, so every read skips until the wanted packet.
                await client.Movement.SetCrouchAsync(true, token);
                var crouched = await ExpectAgentUpdateAsync(grid.Simulator, packet => (Controls(packet) & 0x00000020u) != 0, token);
                Assert.True((Controls(crouched) & 0x00001000u) != 0);
                Assert.True(client.Movement.Crouching);
                Assert.True(client.Movement.Diagnostics.Crouching);

                // The crouch persists across a newly composed periodic update (a different sequence),
                // unlike a held push-down key.
                grid.Clock.Advance(TimeSpan.FromSeconds(1));
                var repeated = await ExpectAgentUpdateAsync(
                    grid.Simulator,
                    packet => packet.Sequence != crouched.Sequence && (Controls(packet) & 0x00000020u) != 0,
                    token);
                Assert.NotSame(crouched, repeated);

                // Jumping clears it (LLAgent::moveUp(positive), llagent.cpp:798).
                await client.Movement.JumpAsync(token);
                await ExpectAgentUpdateAsync(grid.Simulator, packet => (Controls(packet) & 0x00000010u) != 0, token);
                Assert.False(client.Movement.Crouching);

                // Crouching again then flying clears it (LLAgent::setFlying, llagent.cpp:931).
                await client.Movement.SetCrouchAsync(true, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                await client.Movement.SetFlyingAsync(true, token);
                var flying = await ExpectAgentUpdateAsync(grid.Simulator, packet => (Controls(packet) & 0x00002000u) != 0, token);
                Assert.True((Controls(flying) & 0x00000020u) == 0);
                Assert.False(client.Movement.Crouching);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static async Task<Packet> ExpectAgentUpdateAsync(
            SimulatorFixture simulator,
            Func<Packet, bool> matches,
            CancellationToken token)
        {
            for (var attempt = 0; attempt < 8; attempt++)
            {
                var packet = await simulator.ExpectAsync(MessageId.AgentUpdate, token);
                if (matches(packet))
                {
                    return packet;
                }
            }

            throw new InvalidOperationException("No matching AgentUpdate arrived.");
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
        public async Task AnalogTurnRateScalesTheHeldYaw()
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
                static float Yaw(Packet frame) => 2 * MathF.Asin(BinaryPrimitives.ReadSingleLittleEndian(frame.Body.AsSpan(40)));

                // Half deflection turns at 45 degrees/s (LLAgent: yaw(YAW_RATE * mYawKey * dt)).
                client.Movement.SetTurnRates(0.5f, 1f);
                await client.Movement.SetInputAsync(MovementControls.TurnLeft, token);
                var first = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                grid.Clock.Advance(TimeSpan.FromMilliseconds(200));
                var half = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.Equal(MathF.PI / 2 * 0.2f * 0.5f, Yaw(half) - Yaw(first), 3);

                client.Movement.SetTurnRates(1f, 1f);
                grid.Clock.Advance(TimeSpan.FromMilliseconds(200));
                var full = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.Equal(MathF.PI / 2 * 0.2f, Yaw(full) - Yaw(half), 3);
                Assert.Throws<ArgumentOutOfRangeException>(() => client.Movement.SetTurnRates(float.NaN, 1f));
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

        [Fact]
        public async Task YawTurnsTheBodyWithoutChangingPitch()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);

                await client.Movement.SetLookAsync(0.25f, 0.5f, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);

                // LLAgent::yaw adds to the body yaw and leaves the look pitch alone.
                await client.Movement.YawAsync(0.75f, token);
                var update = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                // BodyRotation sends the quaternion XYZ only; Z is sin(yaw/2).
                Assert.Equal(MathF.Sin(0.5f), BinaryPrimitives.ReadSingleLittleEndian(update.Body.AsSpan(40)), 4);
                var heading = client.Avatar.Heading;
                Assert.Equal(1f, MathF.Atan2(heading.Y, heading.X), 3);
                Assert.Equal(0.5f, MathF.Asin(heading.Z), 3);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task YawIsIgnoredWhileAScriptHoldsAYawControl()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ScriptControlsChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                await client.Movement.SetLookAsync(0.25f, 0.5f, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);

                // A script takes CONTROL_YAW_POS (bit 8) without passing it on.
                grid.Simulator.Send(MessageId.ScriptControlChange, 210, [1, 1, 0, 1, 0, 0, 0]);
                await ExpectEventAsync<ScriptControlsChangedEvent>(reader, _ => true);
                Assert.True(client.Scripts.IsControlGrabbed(8));

                // LLAgent::yaw is a no-op while rotateGrabbed() is true, even with pass-on
                // (llagent.cpp:1524-1530,3502-3506): no AgentUpdate, no heading change.
                var before = client.Avatar.Heading;
                await client.Movement.YawAsync(0.75f, token);
                Assert.Equal(before.X, client.Avatar.Heading.X, 6);
                Assert.Equal(before.Y, client.Avatar.Heading.Y, 6);

                // Releasing the control lets the next yaw through.
                grid.Simulator.Send(MessageId.ScriptControlChange, 211, [1, 0, 0, 1, 0, 0, 0]);
                await ExpectEventAsync<ScriptControlsChangedEvent>(reader, _ => true);
                Assert.False(client.Scripts.IsControlGrabbed(8));
                await client.Movement.YawAsync(0.75f, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                var heading = client.Avatar.Heading;
                Assert.Equal(1f, MathF.Atan2(heading.Y, heading.X), 3);
                Assert.Equal(0.5f, MathF.Asin(heading.Z), 3);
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
