using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task CopyFromNotecardPostsTheViewerBody()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var notecard = new Guid("11111111-2222-3333-4444-555555555555");
            var embedded = new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa");
            var objectId = new Guid("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
            var folder = new Guid("dddddddd-eeee-ffff-0000-111111111111");
            grid.CopyInventoryFromNotecardHandler = async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType?.MediaType);
                var map = XElement.Parse(await request.Content.ReadAsStringAsync(ct)).Element("map")!;
                string Value(string key) => map.Elements("key").Single(item => item.Value == key)
                    .ElementsAfterSelf().First().Value;
                Assert.Equal(notecard.ToString("D"), Value("notecard-id"));
                Assert.Equal(objectId.ToString("D"), Value("object-id"));
                Assert.Equal(embedded.ToString("D"), Value("item-id"));
                Assert.Equal(folder.ToString("D"), Value("folder-id"));
                Assert.Equal("7", Value("callback-id"));
                return GridFixture.Ok("<llsd><map/></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Inventory.CopyFromNotecardAsync(notecard, embedded, objectId, folder, callbackId: 7,
                    cancellationToken: token);

                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Inventory.CopyFromNotecardAsync(Guid.Empty, embedded, cancellationToken: token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Inventory.CopyFromNotecardAsync(notecard, Guid.Empty, cancellationToken: token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task CopyFromNotecardWithoutTheCapabilityReportsCapabilityNotGranted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<GridException>(() =>
                    client.Inventory.CopyFromNotecardAsync(Guid.NewGuid(), Guid.NewGuid(), cancellationToken: token));
                Assert.Equal(GridErrorCode.CapabilityNotGranted, error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
