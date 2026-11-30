using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task AnimationControlRequiresOwnSignaledStateRatherThanAckOrPeerState(bool playing)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var states = client.Subscribe<AvatarAnimationStateEvent>();
            await using var reader = states.ReadAllAsync(token).GetAsyncEnumerator(token);
            var animationId = s_objectId;
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 103, CompressedNonPrimitive(70, GridFixture.Session, 47, Vector3.Zero));
                grid.Simulator.Send(MessageId.AvatarAnimation, 104, AnimationStateBody(GridFixture.Agent, animationId, playing == false));
                await ExpectEventAsync<AvatarAnimationStateEvent>(reader, update => update.State.AvatarId == GridFixture.Agent);
                var changing = client.Animations.SetPlayingAsync(animationId, playing, token);
                var request = await ExpectAnimationRequestAsync(grid.Simulator, animationId, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.False((request.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(52, request.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(1, request.Body[32]);
                Assert.Equal(animationId, new Guid(request.Body.AsSpan(33, 16), bigEndian: true));
                Assert.Equal(playing == true ? 1 : 0, request.Body[49]);
                Assert.Equal(new byte[] { 1, 0 }, request.Body[50..]);
                if (playing == false)
                {
                    Assert.Equal(SimMessages.StopAnimation(GridFixture.Agent, GridFixture.Session, animationId), request.Body);
                }

                grid.Simulator.Ack(105, request.Sequence);
                grid.Simulator.Send(MessageId.AvatarAnimation, 106, AnimationStateBody(GridFixture.Session, animationId, playing));
                await ExpectEventAsync<AvatarAnimationStateEvent>(reader, update => update.State.AvatarId == GridFixture.Session);
                Assert.False(changing.IsCompleted);
                grid.Simulator.Send(MessageId.AvatarAnimation, 107, AnimationStateBody(GridFixture.Agent, animationId, playing == false));
                await ExpectEventAsync<AvatarAnimationStateEvent>(reader, update => update.State.AvatarId == GridFixture.Agent);
                Assert.False(changing.IsCompleted);
                grid.Simulator.Send(MessageId.AvatarAnimation, 108, AnimationStateBody(GridFixture.Agent, animationId, playing, sourceId: GridFixture.Session));
                var confirmed = await changing;
                Assert.Equal(GridFixture.Agent, confirmed.AvatarId);
                Assert.Equal(playing, confirmed.Animations.Any(animation => animation.Id == animationId));
                if (playing == true)
                {
                    Assert.Equal(GridFixture.Session, Assert.Single(confirmed.Animations).SourceObjectId);
                }

                Assert.Same(confirmed, await client.Animations.SetPlayingAsync(animationId, playing, token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AnimationSnapshotsApplyEveryUpdatePerAvatarAndDoNotReplaceOwnStateWithPeerState()
        {
            using var deadline = Watchdog();
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var states = client.Subscribe<AvatarAnimationStateEvent>();
            await using var reader = states.ReadAllAsync(deadline.Token).GetAsyncEnumerator(deadline.Token);
            try
            {
                await grid.ConnectAsync(client, deadline.Token);
                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 103, CompressedNonPrimitive(70, GridFixture.Session, 47, Vector3.Zero));
                grid.Simulator.Send(MessageId.AvatarAnimation, 200, AnimationStateBody(GridFixture.Session, s_objectId, true));
                await ExpectEventAsync<AvatarAnimationStateEvent>(reader, update => update.State.AvatarId == GridFixture.Session);
                grid.Simulator.Send(MessageId.AvatarAnimation, 104, AnimationStateBody(GridFixture.Agent, s_objectId, true));
                await ExpectEventAsync<AvatarAnimationStateEvent>(reader, update => update.State.AvatarId == GridFixture.Agent);

                // The viewer applies every AvatarAnimation packet, even when an unreliable datagram arrives with a lower
                // transport sequence than the previous one.
                grid.Simulator.Send(MessageId.AvatarAnimation, 150, AnimationStateBody(GridFixture.Session, s_objectId, false), PacketFlags.None);
                var peerStopped = await ExpectEventAsync<AvatarAnimationStateEvent>(reader, update =>
                    update.State.AvatarId == GridFixture.Session && update.State.Animations.Count == 0);
                grid.Simulator.Send(MessageId.AvatarAnimation, 102, AnimationStateBody(GridFixture.Agent, s_objectId, false), PacketFlags.None);
                var selfStopped = await ExpectEventAsync<AvatarAnimationStateEvent>(reader, update =>
                    update.State.AvatarId == GridFixture.Agent && update.State.Animations.Count == 0);
                grid.Simulator.Send(MessageId.AvatarAnimation, 203, AnimationStateBody(GridFixture.Session, s_objectId, true, sequence: 9));
                var next = await ExpectEventAsync<AvatarAnimationStateEvent>(reader, update =>
                    update.State.AvatarId == GridFixture.Session && update.State.Animations.Count == 1);
                Assert.Equal(9, Assert.Single(next.State.Animations).Sequence);
                Assert.Same(selfStopped.State, client.Animations.GetObserved());
                Assert.Same(next.State, client.Animations.GetObserved(GridFixture.Session));
                Assert.Equal(2, client.Animations.GetObservedStates().Count);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AnimationControlTimesOutWithoutSignaledConfirmation()
        {
            using var deadline = Watchdog();
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var failures = client.Subscribe<AnimationUpdateUnconfirmedEvent>();
            await using var reader = failures.ReadAllAsync(deadline.Token).GetAsyncEnumerator(deadline.Token);
            try
            {
                await grid.ConnectAsync(client, deadline.Token);
                var changing = client.Animations.StartAsync(s_objectId, deadline.Token);
                var request = await ExpectAnimationRequestAsync(grid.Simulator, s_objectId, deadline.Token);
                grid.Simulator.Ack(104, request.Sequence);
                grid.Clock.Advance(TimeSpan.FromSeconds(21));
                var error = await Assert.ThrowsAsync<AnimationException>(() => changing);
                Assert.Equal("AnimationStateConfirmationTimeout", error.Code);
                var failure = await ExpectEventAsync<AnimationUpdateUnconfirmedEvent>(reader, _ => true);
                Assert.Equal(error.Code, failure.Code);
                Assert.Equal(s_objectId, failure.AnimationId);
                Assert.True(failure.Playing);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AvatarAnimationsFromUnseenAvatarsAreDropped()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var states = client.Subscribe<AvatarAnimationStateEvent>();
            await using var reader = states.ReadAllAsync(token).GetAsyncEnumerator(token);
            var unknown = Guid.Parse("cccc1111-2222-3333-4444-555555555555");
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.AvatarAnimation, 104, AnimationStateBody(unknown, s_objectId, true));
                grid.Simulator.Send(MessageId.AvatarAnimation, 105, AnimationStateBody(GridFixture.Agent, s_objectId, true));
                var first = await ExpectEventAsync<AvatarAnimationStateEvent>(reader, _ => true);
                Assert.Equal(GridFixture.Agent, first.State.AvatarId);

                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 106, CompressedNonPrimitive(70, unknown, 47, Vector3.Zero));
                grid.Simulator.Send(MessageId.AvatarAnimation, 107, AnimationStateBody(unknown, s_objectId, true));
                var observed = await ExpectEventAsync<AvatarAnimationStateEvent>(reader, item => item.State.AvatarId == unknown);
                Assert.Single(observed.State.Animations);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task StopAllWithRevocationStandsASittingAgent()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var states = client.Subscribe<AvatarAnimationStateEvent>();
            await using var reader = states.ReadAllAsync(token).GetAsyncEnumerator(token);
            var sitGround = Guid.Parse("1a2bd58e-87ff-0df8-0b4c-53e047b0bb6e");
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.AvatarAnimation, 104, AnimationStateBody(GridFixture.Agent, sitGround, true));
                await ExpectEventAsync<AvatarAnimationStateEvent>(reader, update =>
                    update.State.AvatarId == GridFixture.Agent && update.State.Animations.Any(animation => animation.Id == sitGround));

                await client.Animations.StopAllAsync(revokePermissions: true, token);

                Packet stand;
                do
                {
                    stand = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                } while ((Controls(stand) & 0x10000u) == 0);
                Assert.Equal(0x10000u, Controls(stand) & 0x10000u);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task StopAllStopsSignaledAnimationsResetsOverridesAndReassertsStand()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var states = client.Subscribe<AvatarAnimationStateEvent>();
            await using var reader = states.ReadAllAsync(token).GetAsyncEnumerator(token);
            var animationId = s_objectId;
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.AvatarAnimation, 104, AnimationStateBody(GridFixture.Agent, animationId, true));
                await ExpectEventAsync<AvatarAnimationStateEvent>(reader, update => update.State.AvatarId == GridFixture.Agent);

                await client.Animations.StopAllAsync(revokePermissions: false, token);

                Packet stop;
                do
                {
                    stop = await grid.Simulator.ExpectAsync(MessageId.AgentAnimation, token);
                } while (new Guid(stop.Body.AsSpan(33, 16), bigEndian: true) != animationId);

                Assert.Equal(1, stop.Body[32]);
                Assert.Equal(0, stop.Body[49]);
                var reset = await grid.Simulator.ExpectAsync(MessageId.AgentAnimation, token);
                Assert.Equal(Guid.Empty, new Guid(reset.Body.AsSpan(33, 16), bigEndian: true));
                Assert.Equal(0, reset.Body[49]);
                var stand = await grid.Simulator.ExpectAsync(MessageId.AgentAnimation, token);
                Assert.Equal(ClientSession.StandAnimation, new Guid(stand.Body.AsSpan(33, 16), bigEndian: true));
                Assert.Equal(1, stand.Body[49]);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SelfStandUpAnimationClearsFlying()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var standUp = Guid.Parse("3da1d753-028a-5446-24f3-9c9b856d9422");
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Movement.SetFlyingAsync(true, token);
                Packet flying;
                do
                {
                    flying = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                } while ((Controls(flying) & 0x2000u) == 0);

                grid.Simulator.Send(MessageId.AvatarAnimation, 106, AnimationStateBody(GridFixture.Agent, standUp, true), PacketFlags.Reliable);
                Packet grounded;
                do
                {
                    grounded = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                } while ((Controls(grounded) & 0x2000u) != 0);

                Assert.Equal(0u, Controls(grounded) & 0x2000u);
                Assert.Contains(client.Animations.GetObserved()!.Animations, animation => animation.Id == standUp);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AnimationControlRejectsEmptyAssetBeforeConnectionAccess()
        {
            await using var client = new SecondLifeClient();
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Animations.StartAsync(Guid.Empty, TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Animations.StopAsync(Guid.Empty, TestContext.Current.CancellationToken));
        }

        [Fact]
        public void AnimationSnapshotsRejectTruncatedRowsAndPhysicalEvents()
        {
            var body = AnimationStateBody(GridFixture.Agent, s_objectId, true);
            Assert.True(SimMessages.TryReadAvatarAnimations(body, out var agent, out _, out _));
            Assert.Equal(GridFixture.Agent, agent);
            Assert.False(SimMessages.TryReadAvatarAnimations(body.AsSpan(0, body.Length - 3), out _, out _, out _));
            body[^1] = 1;
            Assert.False(SimMessages.TryReadAvatarAnimations(body, out _, out _, out _));
        }

        private static async Task<Packet> ExpectAnimationRequestAsync(SimulatorFixture simulator, Guid animationId, CancellationToken token)
        {
            Packet request;
            do
            {
                request = await simulator.ExpectAsync(MessageId.AgentAnimation, token);
            } while (new Guid(request.Body.AsSpan(33, 16), bigEndian: true) != animationId);

            return request;
        }

        private static byte[] AnimationStateBody(Guid avatarId, Guid animationId, bool playing, int sequence = 7, Guid? sourceId = null)
        {
            const int GuidSize = 16;
            const int AnimationSize = GuidSize + sizeof(int);
            var sourceCount = playing == true && sourceId.HasValue == true ? 1 : 0;
            var body = new byte[GuidSize + 3 + (playing == true ? AnimationSize : 0) + sourceCount * GuidSize];
            avatarId.TryWriteBytes(body, bigEndian: true, out _);
            var offset = GuidSize;
            body[offset++] = playing == true ? (byte)1 : (byte)0;
            if (playing == true)
            {
                animationId.TryWriteBytes(body.AsSpan(offset), bigEndian: true, out _);
                offset += GuidSize;
                BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset), sequence);
                offset += sizeof(int);
            }

            body[offset++] = (byte)sourceCount;
            if (sourceCount == 1)
            {
                sourceId!.Value.TryWriteBytes(body.AsSpan(offset), bigEndian: true, out _);
                offset += GuidSize;
            }

            body[offset] = 0; // No physical-avatar events.
            return body;
        }
    }
}
