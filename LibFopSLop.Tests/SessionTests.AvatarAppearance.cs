using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task PeerAvatarAppearanceIsPublishedFromMainAndNeighborCircuits()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<AvatarAppearanceReceivedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);

                var peer = Guid.NewGuid();
                var attachment = Guid.NewGuid();
                grid.Simulator.Send(MessageId.AvatarAppearance, 104, AppearanceBody(peer, 7, attachment: (attachment, (byte)5)));
                var main = await ExpectEventAsync(reader, (AvatarAppearanceReceivedEvent item) => item.AvatarId == peer);
                Assert.Equal((1, 7), (main.Appearance.AppearanceVersion, main.Appearance.CofVersion));
                var row = Assert.Single(main.Appearance.Attachments);
                Assert.Equal((attachment, (byte)5), (row.ObjectId, row.AttachmentPoint));

                var neighborPeer = Guid.NewGuid();
                grid.Simulator.Send(MessageId.EnableSimulator, 106, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                grid.Neighbor.Send(MessageId.AvatarAppearance, 105, AppearanceBody(neighborPeer, 9));
                var neighbor = await ExpectEventAsync(reader, (AvatarAppearanceReceivedEvent item) => item.AvatarId == neighborPeer);
                Assert.Equal((1, 9), (neighbor.Appearance.AppearanceVersion, neighbor.Appearance.CofVersion));
                Assert.Empty(neighbor.Appearance.Attachments);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }
    }
}
