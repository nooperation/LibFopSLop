using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task CreateFolderUsesTheLegacyCreateInventoryCategoryCapabilityWithoutAis()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var parent = new Guid("11111111-2222-3333-4444-555555555555");
            var created = new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa");
            var posts = 0;
            grid.CreateInventoryCategoryHandler = async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType?.MediaType);
                var map = XElement.Parse(await request.Content.ReadAsStringAsync(ct)).Element("map")!;
                string Value(string key) => map.Elements("key").Single(item => item.Value == key)
                    .ElementsAfterSelf().First().Value;
                Assert.NotEqual(Guid.Empty, Guid.Parse(Value("folder_id")));
                Assert.Equal(parent.ToString("D"), Value("parent_id"));
                Assert.Equal("-1", Value("type"));
                Assert.Equal("Legacy folder", Value("name"));
                posts++;
                return GridFixture.Ok($"""
                    <llsd><map>
                    <key>folder_id</key><uuid>{created:D}</uuid>
                    <key>parent_id</key><uuid>{parent:D}</uuid>
                    <key>type</key><integer>-1</integer>
                    <key>name</key><string>Legacy folder</string>
                    </map></llsd>
                    """);
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var folder = await client.Inventory.CreateFolderAsync(parent, "Legacy folder", token);
                Assert.Equal(new InventoryFolder(created, parent, "Legacy folder", -1, null), folder);
                Assert.Equal(1, posts);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task CreateFolderWithoutAnyInventoryCapabilityReportsCapabilityNotGranted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<GridException>(() =>
                    client.Inventory.CreateFolderAsync(Guid.NewGuid(), "No capability", token));
                Assert.Equal(GridErrorCode.CapabilityNotGranted, error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
