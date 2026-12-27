using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task ObjectSeatingRequiresMatchingApprovalAndOwnAvatarParenting(bool parentFirst, bool autoPilot)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            using var avatars = client.Subscribe<AvatarChangedEvent>();
            using var approvals = client.Subscribe<AvatarSitResponseEvent>();
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var avatarReader = avatars.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var approvalReader = approvals.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, _ => true);
                var offset = new Vector3(0, 0, 0.25f);
                var sitting = client.Movement.SitOnAsync(s_objectId, offset, token);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(47, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                var request = await grid.Simulator.ExpectAsync(MessageId.AgentRequestSit, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.True((request.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(60, request.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(s_objectId, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(0.25f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(56)));
                grid.Simulator.Ack(106, request.Sequence);
                grid.Simulator.Send(MessageId.AvatarSitResponse, 107, SitResponseBody(GridFixture.Session));
                await ExpectEventAsync<AvatarSitResponseEvent>(approvalReader, update => update.ObjectId == GridFixture.Session);
                Assert.False(sitting.IsCompleted);
                grid.Simulator.Send(MessageId.ObjectUpdate, 108, SeatedAvatarBody(GridFixture.Session, 47));
                await ExpectEventAsync<AvatarChangedEvent>(avatarReader, update => update.Entity.Id == GridFixture.Session);
                Assert.False(sitting.IsCompleted);

                if (parentFirst == true)
                {
                    grid.Simulator.Send(MessageId.ObjectUpdate, 109, SeatedAvatarBody(GridFixture.Agent, 47));
                    await ExpectEventAsync<AvatarChangedEvent>(avatarReader, update => update.Entity.Id == GridFixture.Agent);
                    Assert.False(sitting.IsCompleted);
                    grid.Simulator.Send(MessageId.AvatarSitResponse, 110, SitResponseBody(s_objectId, autoPilot));
                }
                else
                {
                    grid.Simulator.Send(MessageId.AvatarSitResponse, 109, SitResponseBody(s_objectId));
                    await ExpectEventAsync<AvatarSitResponseEvent>(approvalReader, update => update.ObjectId == s_objectId);
                    Assert.False(sitting.IsCompleted);
                    grid.Simulator.Send(MessageId.ObjectUpdate, 110, SeatedAvatarBody(GridFixture.Agent, 47));
                }

                var avatar = await sitting;
                Assert.Equal(GridFixture.Agent, avatar.Id);
                Assert.Equal(47u, avatar.ParentLocalId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ApproachRequiredSeatWaitsForArrivalOrPreservesManualInterruption(bool interrupt)
        {
            using var deadline = Watchdog();
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            using var positions = client.Subscribe<AvatarPositionEvent>();
            await using var reader = objects.ReadAllAsync(deadline.Token).GetAsyncEnumerator(deadline.Token);
            await using var positionReader = positions.ReadAllAsync(deadline.Token).GetAsyncEnumerator(deadline.Token);
            try
            {
                await grid.ConnectAsync(client, deadline.Token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var sitting = client.Movement.SitOnAsync(s_objectId, deadline.Token);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, deadline.Token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await grid.Simulator.ExpectAsync(MessageId.AgentRequestSit, deadline.Token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, SeatedAvatarBody(GridFixture.Agent, 0, new Vector3(110, 130, 25)));
                await ExpectEventAsync<AvatarPositionEvent>(positionReader, _ => true);
                grid.Simulator.Send(MessageId.AvatarSitResponse, 107, SitResponseBody(s_objectId, autoPilot: true));
                Packet approach;
                do
                {
                    approach = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, deadline.Token);
                } while ((Controls(approach) & (uint)MovementControls.Forward) == 0);
                Assert.False(sitting.IsCompleted);
                if (interrupt == true)
                {
                    await client.Movement.SetInputAsync(MovementControls.StrafeLeft, deadline.Token);
                    var error = await Assert.ThrowsAsync<AvatarSeatingException>(() => sitting);
                    Assert.Equal("SitApproachInterrupted", error.Code);
                    grid.Clock.Advance(TimeSpan.FromMilliseconds(100));
                    var manual = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, deadline.Token);
                    Assert.True((Controls(manual) & (uint)MovementControls.StrafeLeft) != 0);
                    return;
                }

                // Background state the viewer sends while the avatar walks keeps the approach running
                // (only user movement resets the view and stops the official autopilot).
                await client.Movement.SetEditingAsync(true, deadline.Token);
                await client.Movement.SetDrawDistanceAsync(128, deadline.Token);
                await client.Movement.SetMouseButtonAsync(false, deadline.Token);
                Assert.False(sitting.IsCompleted);
                grid.Clock.Advance(TimeSpan.FromMilliseconds(100));
                Packet walking;
                do
                {
                    walking = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, deadline.Token);
                } while ((Controls(walking) & (uint)MovementControls.Forward) == 0);

                grid.Simulator.Send(MessageId.ObjectUpdate, 108, SeatedAvatarBody(GridFixture.Agent, 0, new Vector3(120, 130, 25)));
                await ExpectEventAsync<AvatarPositionEvent>(positionReader, update => update.Position.X == 120);
                grid.Clock.Advance(TimeSpan.FromMilliseconds(100));
                var confirmation = await grid.Simulator.ExpectAsync(MessageId.AgentSit, deadline.Token);
                Assert.True((confirmation.Flags & PacketFlags.Reliable) != 0);
                Assert.False((confirmation.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(32, confirmation.Body.Length);
                Assert.False(sitting.IsCompleted);
                grid.Simulator.Send(MessageId.ObjectUpdate, 109, SeatedAvatarBody(GridFixture.Agent, 43));
                Assert.Equal(43u, (await sitting).ParentLocalId);
                // Seated, the location is the seat composed with the seat-relative offset, not the approach end point.
                Assert.Equal(new Vector3(120, 130, 25.5f), client.Avatar.Location!.Position);

                // A script that moves its sitter sends the new seat-relative position as a terse update.
                grid.Simulator.Send(MessageId.ImprovedTerseObjectUpdate, 110,
                    ObjectTerse(42, new Vector3(1, 0, 1.5f), Quaternion.Identity, footPlane: Vector4.Zero));
                while (client.Avatar.Location!.Position != new Vector3(121, 130, 26.5f))
                {
                    await Task.Delay(5, deadline.Token);
                }
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task UnsolicitedSitResponseClearsFlying()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Movement.SetFlyingAsync(true, token);
                Packet flying;
                do
                {
                    flying = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                } while ((Controls(flying) & 0x2000u) == 0);

                grid.Simulator.Send(MessageId.AvatarSitResponse, 106, SitResponseBody(s_objectId), PacketFlags.Reliable);
                Packet seated;
                do
                {
                    seated = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                } while ((Controls(seated) & 0x2000u) != 0);

                Assert.Equal(0u, Controls(seated) & 0x2000u);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void SitResponseRejectsTruncationAndInvalidRotation()
        {
            var body = SitResponseBody(s_objectId);
            Assert.True(SimMessages.TryReadSitResponse(body, out var response));
            Assert.Equal(Quaternion.Identity, response.Rotation);
            Assert.False(SimMessages.TryReadSitResponse(body.AsSpan(0, body.Length - 1), out _));
            const int RotationOffset = 16 + 1 + 12;
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(RotationOffset), 2);
            Assert.False(SimMessages.TryReadSitResponse(body, out _));
        }

        [Fact]
        public async Task UnsolicitedAutoPilotSitResponseRunsTheApproachAndSendsAgentSit()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            using var responses = client.Subscribe<AvatarSitResponseEvent>();
            using var approaches = client.Subscribe<AvatarSitApproachReachedEvent>();
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var responseReader = responses.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var approachReader = approaches.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, Vector3.Zero, ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, _ => true);

                // No SitOnAsync is pending: the server-initiated approval must drive the same autopilot path.
                grid.Simulator.Send(MessageId.AvatarSitResponse, 105, SitResponseBody(s_objectId, autoPilot: true));
                var response = await ExpectEventAsync<AvatarSitResponseEvent>(responseReader, item => item.ObjectId == s_objectId);
                Assert.True(response.AutoPilot);
                var approached = await ExpectEventAsync<AvatarSitApproachReachedEvent>(approachReader, item => item.ObjectId == s_objectId);
                Assert.Equal(Vector3.Zero, approached.Target);
                var sit = await grid.Simulator.ExpectAsync(MessageId.AgentSit, token);
                Assert.Equal(GridFixture.Agent, new Guid(sit.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(sit.Body.AsSpan(16, 16), bigEndian: true));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ChangingSeatsWaitsForTheSimulatorBeforeItStandsUp(bool simulatorMoves)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            using var avatars = client.Subscribe<AvatarChangedEvent>();
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var avatarReader = avatars.ReadAllAsync(token).GetAsyncEnumerator(token);
            var before = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(50, before, new Vector3(110, 130, 25), ObjectFlags.None));
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, SeatedAvatarBody(GridFixture.Agent, 50));
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<AvatarChangedEvent>(avatarReader, update => update.Entity.ParentLocalId == 50);
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, update => update.Object.Id == s_objectId);

                var sitting = client.Movement.SitOnAsync(s_objectId, token);
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await grid.Simulator.ExpectAsync(MessageId.AgentRequestSit, token);
                grid.Simulator.Send(MessageId.AvatarSitResponse, 108, SitResponseBody(s_objectId, autoPilot: true));
                if (simulatorMoves == false)
                {
                    // Still on the old seat after the time it takes: up, and asked again
                    await AdvanceUntilAsync(StandUpAsync());
                    grid.Simulator.Send(MessageId.ObjectUpdate, 109, SeatedAvatarBody(GridFixture.Agent, 0, new Vector3(110, 130, 25)));
                    await AdvanceUntilAsync(grid.Simulator.ExpectAsync(MessageId.AgentRequestSit, token));
                    grid.Simulator.Send(MessageId.AvatarSitResponse, 110, SitResponseBody(s_objectId));
                }

                grid.Simulator.Send(MessageId.ObjectUpdate, 111, SeatedAvatarBody(GridFixture.Agent, 43));
                await AdvanceUntilAsync(sitting);
                Assert.Equal(s_objectId, client.Avatar.FindSeat(GridFixture.Agent)?.Id);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }

            async Task StandUpAsync()
            {
                const uint StandUp = 1 << 16;
                while ((Controls(await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token)) & StandUp) == 0)
                {
                }
            }

            async Task AdvanceUntilAsync(Task task)
            {
                while (task.IsCompleted == false)
                {
                    await Task.Delay(5, token);
                    grid.Clock.Advance(TimeSpan.FromMilliseconds(100));
                }

                await task;
            }
        }

        [Fact]
        public async Task AvatarsAreFoundWithTheirSeatAndWhatTheyWear()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            using var avatars = client.Subscribe<AvatarChangedEvent>();
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var avatarReader = avatars.ReadAllAsync(token).GetAsyncEnumerator(token);
            var (seat, cushion, other, hat) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            try
            {
                Assert.Empty(client.Avatar.GetObserved());
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, seat, new Vector3(120, 130, 25), ObjectFlags.None));
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(44, cushion, new Vector3(1, 0, 0), ObjectFlags.None, parentLocalId: 43));
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, SeatedAvatarBody(GridFixture.Agent, 44, new Vector3(0, 0, 0.5f)));
                grid.Simulator.Send(MessageId.ObjectUpdate, 107, SeatedAvatarBody(other, 0, new Vector3(140, 130, 25), localId: 60));
                grid.Simulator.Send(MessageId.ObjectUpdate, 108, ObjectFull(61, hat, new Vector3(0, 0, 0.1f), ObjectFlags.None, parentLocalId: 60, state: 0x20));
                await ExpectEventAsync<AvatarChangedEvent>(avatarReader, update => update.Entity.Id == other);
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, update => update.Object.Id == hat);

                // The objects hold no avatars; the avatars have a list of their own
                Assert.Null(client.Objects.FindObserved(other));
                Assert.Equal(2, client.Avatar.GetObserved().Count);
                Assert.Equal(seat, client.Avatar.FindSeat(GridFixture.Agent)?.Id);
                Assert.Null(client.Avatar.FindSeat(other));
                Assert.Equal(new Vector3(121, 130, 25.5f), client.Avatar.FindLocation(GridFixture.Agent)?.Position);
                Assert.Equal(new Vector3(140, 130, 25), client.Avatar.FindLocation(other)?.Position);

                // RLV asks whose hat it is, and how far away
                client.Rlv.Enabled = true;
                var collar = Guid.NewGuid();
                Assert.True(client.Rlv.CanTouch(hat));
                Assert.True(await client.Rlv.ProcessCommandAsync($"@touchattachother:{other}=n", collar, "Collar"));
                Assert.False(client.Rlv.CanTouch(hat));
                Assert.True(await client.Rlv.ProcessCommandAsync($"@touchattachother:{other}=y", collar, "Collar"));
                Assert.True(client.Rlv.CanTouch(hat));
                Assert.True(await client.Rlv.ProcessCommandAsync("@fartouch:5=n", collar, "Collar"));
                Assert.False(client.Rlv.CanTouch(hat));
                Assert.True(client.Rlv.CanTouch(cushion));

                // When the seat goes, who sat on it stays
                grid.Simulator.Send(MessageId.KillObject, 109, [1, 43, 0, 0, 0]);
                await ExpectEventAsync<AvatarChangedEvent>(avatarReader, update => update.Entity is { ParentLocalId: 0 } entity && entity.Id == GridFixture.Agent);
                Assert.Null(client.Avatar.FindSeat(GridFixture.Agent));
                grid.Simulator.Send(MessageId.KillObject, 110, [1, 60, 0, 0, 0]);
                await ExpectEventAsync<AvatarChangedEvent>(avatarReader, update => update is { Change: SceneChange.Removed });
                Assert.Null(client.Avatar.FindObserved(other));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] SitResponseBody(Guid objectId, bool autoPilot = false)
        {
            const int GuidSize = 16;
            const int VectorSize = 12;
            var body = new byte[GuidSize + 2 + 4 * VectorSize];
            objectId.TryWriteBytes(body, bigEndian: true, out _);
            body[GuidSize] = autoPilot == true ? (byte)1 : (byte)0;
            return body;
        }

        private static byte[] SeatedAvatarBody(Guid agentId, uint parentId, Vector3? position = null, byte localId = 42)
        {
            const int ObjectMotionOffset = 52;
            const int CollisionPlaneSize = 16;
            const int AvatarMotionSize = 76;
            const int ObjectParentOffset = 112;
            var original = ObjectFull(localId, agentId, position ?? new Vector3(0, 0, 0.5f), ObjectFlags.None);
            var body = new byte[original.Length + CollisionPlaneSize];
            original.AsSpan(0, ObjectMotionOffset).CopyTo(body);
            original.AsSpan(ObjectMotionOffset).CopyTo(body.AsSpan(ObjectMotionOffset + CollisionPlaneSize));
            body[36] = 47; // Avatar PCode.
            body[ObjectMotionOffset - 1] = AvatarMotionSize;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(ObjectParentOffset + CollisionPlaneSize), parentId);
            return body;
        }
    }
}
