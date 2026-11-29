using LibFopSLop.Client;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task EventQueueParcelPropertiesReachesTheParcelState()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var parcels = client.Subscribe<ParcelPropertiesReceivedEvent>();
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));
                var poll = await grid.Polls.Reader.ReadAsync(token);
                poll.Batch.SetResult(Batch(2, """
                    <map><key>message</key><string>ParcelProperties</string><key>body</key><map>
                    <key>ParcelData</key><array><map>
                    <key>RequestResult</key><integer>0</integer><key>SequenceID</key><integer>9</integer>
                    <key>LocalID</key><integer>77</integer><key>OwnerID</key><uuid>11111111-2222-3333-4444-555555555555</uuid>
                    <key>Name</key><string>EQ parcel</string><key>ParcelFlags</key><integer>1</integer>
                    </map></array></map></map>
                    """));
                await using var reader = parcels.ReadAllAsync(token).GetAsyncEnumerator(token);
                Assert.True(await reader.MoveNextAsync());
                Assert.Equal(77, reader.Current.Parcel.LocalId);
                Assert.Equal("EQ parcel", client.Parcels.Current?.Name);
                await grid.Polls.Reader.ReadAsync(token);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
