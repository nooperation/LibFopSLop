using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task WalkToGlobalTargetTurnsForwardAndCompletesOnArrival()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var positions = client.Subscribe<AvatarPositionEvent>();
            await using var reader = positions.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, SeatedAvatarBody(GridFixture.Agent, 0, new Vector3(110, 130, 25)));
                await ExpectEventAsync<AvatarPositionEvent>(reader, update => update.Position.X == 110);

                var originX = (double)(GridFixture.RegionHandle >> 32);
                var originY = (double)(GridFixture.RegionHandle & 0xFFFF_FFFF);
                var walking = client.Movement.WalkToAsync(
                    new Vector3((float)(originX + 120), (float)(originY + 130), 25),
                    token);

                Packet approach;
                do
                {
                    approach = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                } while ((Controls(approach) & (uint)MovementControls.Forward) == 0);
                Assert.False(walking.IsCompleted);

                grid.Simulator.Send(MessageId.ObjectUpdate, 105, SeatedAvatarBody(GridFixture.Agent, 0, new Vector3(120, 130, 25)));
                await ExpectEventAsync<AvatarPositionEvent>(reader, update => update.Position.X == 120);
                grid.Clock.Advance(TimeSpan.FromMilliseconds(100));
                await walking.WaitAsync(TimeSpan.FromSeconds(5), token);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
