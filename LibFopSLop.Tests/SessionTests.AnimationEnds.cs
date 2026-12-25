using System.Buffers.Binary;
using System.Net;
using LibFopSLop.Client;
using LibFopSLop.Client.Animations;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task AnOwnAnimationThatRanOutIsStoppedOnceForEachStart()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var downloads = 0;
            grid.ViewerAssetHandler = (_, _) =>
            {
                Interlocked.Increment(ref downloads);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(AnimationHeader(0.3f, 0.1f, loops: false)) });
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var ends = client.Subscribe<OwnAnimationEndedEvent>();
            await using var reader = ends.ReadAllAsync(token).GetAsyncEnumerator(token);
            var animationId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.AvatarAnimation, 104, AnimationStateBody(GridFixture.Agent, animationId, true, sequence: 7));
                await WaitForAsync(() => Volatile.Read(ref downloads) == 1, token);
                await WaitForAsync(() => grid.Clock.HasOneShotTimer(TimeSpan.FromMilliseconds(200)), token);
                grid.Clock.Advance(TimeSpan.FromMilliseconds(250));
                var stop = await ExpectAnimationRequestAsync(grid.Simulator, animationId, token);
                Assert.Equal(0, stop.Body[49]);
                var ended = await ExpectEventAsync<OwnAnimationEndedEvent>(reader, _ => true);
                Assert.Equal(0.2, ended.Length.TotalSeconds, 3);

                // The simulator repeats the state before it takes the stop in
                grid.Simulator.Send(MessageId.AvatarAnimation, 105, AnimationStateBody(GridFixture.Agent, animationId, true, sequence: 7));
                await Task.Delay(100, token);
                grid.Clock.Advance(TimeSpan.FromMilliseconds(250));
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.AgentAnimation, TimeSpan.FromMilliseconds(500), token));

                grid.Simulator.Send(MessageId.AvatarAnimation, 106, AnimationStateBody(GridFixture.Agent, animationId, true, sequence: 8));
                await WaitForAsync(() => grid.Clock.HasOneShotTimer(TimeSpan.FromMilliseconds(200)), token);
                grid.Clock.Advance(TimeSpan.FromMilliseconds(250));
                Assert.Equal(0, (await ExpectAnimationRequestAsync(grid.Simulator, animationId, token)).Body[49]);
                Assert.Equal(1, downloads);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LoopingStoppedAndForeignAnimationsAreLeftAlone()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var looping = Guid.NewGuid();
            var stopped = Guid.NewGuid();
            var downloads = 0;
            grid.ViewerAssetHandler = (request, _) =>
            {
                Interlocked.Increment(ref downloads);
                var loops = request.RequestUri!.Query.Contains(looping.ToString("D"), StringComparison.Ordinal);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(AnimationHeader(0.4f, 0f, loops)) });
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.TryExpectAsync(MessageId.AgentAnimation, TimeSpan.FromMilliseconds(150), token);
                grid.Simulator.Send(MessageId.ObjectUpdateCompressed, 103, CompressedNonPrimitive(70, GridFixture.Session, 47, System.Numerics.Vector3.Zero));
                grid.Simulator.Send(MessageId.AvatarAnimation, 104, AnimationStateBody(GridFixture.Session, Guid.NewGuid(), true));
                grid.Simulator.Send(MessageId.AvatarAnimation, 105, AnimationStateBody(GridFixture.Agent, stopped, true));
                await WaitForAsync(() => Volatile.Read(ref downloads) == 1, token);
                grid.Simulator.Send(MessageId.AvatarAnimation, 106, AnimationStateBody(GridFixture.Agent, looping, true));
                await WaitForAsync(() => Volatile.Read(ref downloads) == 2, token);
                await Task.Delay(100, token);
                grid.Clock.Advance(TimeSpan.FromSeconds(1));
                while (await grid.Simulator.TryExpectAsync(MessageId.AgentAnimation, TimeSpan.FromMilliseconds(500), token) is { } packet)
                {
                    // What the client sent on entry is resent when the clock jumps
                    Assert.DoesNotContain(new Guid(packet.Body.AsSpan(33, 16), bigEndian: true), new[] { looping, stopped });
                }

                Assert.Equal(2, downloads);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void AnimationLengthsAreReadFromTheHeader()
        {
            Assert.Equal(1.5, AnimationLength.Read(AnimationHeader(2f, 0.5f, false))!.Value.TotalSeconds, 3);
            Assert.Equal(1.5, AnimationLength.Read(AnimationHeader(2f, 0.5f, false, "express_smile"))!.Value.TotalSeconds, 3);
            Assert.Equal(TimeSpan.Zero, AnimationLength.Read(AnimationHeader(1f, 3f, false)));
            Assert.Null(AnimationLength.Read(AnimationHeader(2f, 0.5f, true)));
            Assert.Null(AnimationLength.Read(AnimationHeader(0f, 0f, false)));
            Assert.Null(AnimationLength.Read(AnimationHeader(float.NaN, 0f, false)));
            var whole = AnimationHeader(2f, 0.5f, false);
            for (var length = 0; length < whole.Length; length++)
            {
                Assert.Null(AnimationLength.Read(whole.AsSpan(0, length)));
            }

            Assert.Equal(1.4, AnimationLength.OfEmote(new Guid("b7c7c833-e3d3-c4e3-9fc0-131237446312"))!.Value.TotalSeconds, 3);
            Assert.Null(AnimationLength.OfEmote(Guid.NewGuid()));
        }

        private static byte[] AnimationHeader(float duration, float easeOut, bool loops, string expression = "")
        {
            var body = new byte[12 + expression.Length + 1 + 20];
            BinaryPrimitives.WriteUInt16LittleEndian(body, 1);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(8), duration);
            System.Text.Encoding.ASCII.GetBytes(expression, body.AsSpan(12));
            var rest = body.AsSpan(12 + expression.Length + 1);
            BinaryPrimitives.WriteInt32LittleEndian(rest[8..], loops ? 1 : 0);
            BinaryPrimitives.WriteSingleLittleEndian(rest[16..], easeOut);
            return body;
        }
    }
}
