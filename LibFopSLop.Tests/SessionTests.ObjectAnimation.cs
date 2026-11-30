using System.Buffers.Binary;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ObjectAnimationPublishesAndRetainsSignaledSequencesPerObject()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var first = Guid.Parse("bbbb3333-4444-5555-6666-777777777777");
            var second = Guid.Parse("bbbb3333-4444-5555-6666-888888888888");
            var animated = Guid.Parse("bbbb3333-4444-5555-6666-999999999999");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<ObjectAnimationSignaledEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.ObjectAnimation, 105, ObjectAnimationBody(animated, [(first, 3), (second, 1)]), PacketFlags.None);
                var signaled = await ExpectEventAsync<ObjectAnimationSignaledEvent>(reader, item => item.State.ObjectId == animated);
                Assert.Equal(2, signaled.State.Animations.Count);
                Assert.Equal(3, signaled.State.Animations[first]);
                Assert.Equal(1, signaled.State.Animations[second]);

                grid.Simulator.Send(MessageId.ObjectAnimation, 106, ObjectAnimationBody(animated, [(first, 4)]), PacketFlags.None);
                var replaced = await ExpectEventAsync<ObjectAnimationSignaledEvent>(reader, item => item.State.Animations.Count == 1);
                Assert.Equal(4, replaced.State.Animations[first]);
                Assert.Null(client.Animations.GetObjectState(second));
                Assert.Equal(4, client.Animations.GetObjectState(animated)!.Animations[first]);
                Assert.Single(client.Animations.GetObjectStates());

                // KillObject drops the dead object's signaled animation state.
                grid.Simulator.Send(MessageId.ObjectUpdate, 107,
                    ObjectFull(53, animated, new System.Numerics.Vector3(1, 2, 3), ObjectFlags.None));
                await WaitForAsync(() => client.Objects.GetObserved().Any(item => item.Id == animated), token);
                grid.Simulator.Send(MessageId.KillObject, 108, [1, 53, 0, 0, 0]);
                await WaitForAsync(() => client.Animations.GetObjectState(animated) is null, token);
                Assert.Empty(client.Animations.GetObjectStates());
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void ObjectAnimationParserRejectsTruncatedAndOversizedBodies()
        {
            var body = ObjectAnimationBody(GridFixture.Agent, [(GridFixture.Session, 7)]);
            Assert.True(SimMessages.TryReadObjectAnimation(body, 128, out var sender, out var animations));
            Assert.Equal(GridFixture.Agent, sender);
            Assert.Equal(7, animations[0].SequenceId);
            Assert.False(SimMessages.TryReadObjectAnimation(body[..^3], 128, out _, out _));
            Assert.False(SimMessages.TryReadObjectAnimation([.. body, 0], 128, out _, out _));
            var twoRows = ObjectAnimationBody(GridFixture.Agent, [(GridFixture.Session, 1), (GridFixture.Agent, 2)]);
            Assert.False(SimMessages.TryReadObjectAnimation(twoRows, 1, out _, out _));
            Assert.True(SimMessages.TryReadObjectAnimation(ObjectAnimationBody(GridFixture.Agent, []), 128, out _, out var empty));
            Assert.Empty(empty);
        }

        private static byte[] ObjectAnimationBody(Guid senderId, (Guid AnimationId, int SequenceId)[] animations)
        {
            var body = new byte[16 + 1 + animations.Length * 20];
            senderId.TryWriteBytes(body.AsSpan(0), bigEndian: true, out _);
            body[16] = checked((byte)animations.Length);
            for (var index = 0; index < animations.Length; index++)
            {
                var offset = 17 + index * 20;
                animations[index].AnimationId.TryWriteBytes(body.AsSpan(offset), bigEndian: true, out _);
                BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset + 16), animations[index].SequenceId);
            }

            return body;
        }
    }
}
