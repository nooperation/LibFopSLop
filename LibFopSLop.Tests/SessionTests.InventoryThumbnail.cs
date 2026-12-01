using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task InventoryThumbnailUploadPostsEachSelectionFormAndTheJp2()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var image = new byte[] { 0xFF, 0x4F, 0xFF, 0x51, 9, 8, 7 };
            var item = new Guid("11111111-2222-3333-4444-555555555555");
            var category = new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa");
            var task = new Guid("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
            var bodies = new List<XElement>();
            var uploads = 0;
            grid.InventoryThumbnailUploadHandler = async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                bodies.Add(XElement.Parse(await request.Content!.ReadAsStringAsync(ct)));
                return GridFixture.Ok(
                    "<llsd><map><key>uploader</key><string>https://example.invalid/thumbnail-uploader</string></map></llsd>");
            };
            grid.ThumbnailUploaderHandler = async (request, _) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("application/jp2", request.Content!.Headers.ContentType?.MediaType);
                Assert.Equal(image, await request.Content.ReadAsByteArrayAsync());
                uploads++;
                var asset = new Guid($"00000000-0000-0000-0000-{uploads:D12}");
                return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string>" +
                    $"<key>new_asset</key><uuid>{asset:D}</uuid></map></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.Equal(new Guid("00000000-0000-0000-0000-000000000001"),
                    await client.Inventory.UploadThumbnailAsync(item, image, cancellationToken: token));
                Assert.Equal(new Guid("00000000-0000-0000-0000-000000000002"),
                    await client.Inventory.UploadThumbnailAsync(category, image, isCategory: true,
                        cancellationToken: token));
                Assert.Equal(new Guid("00000000-0000-0000-0000-000000000003"),
                    await client.Inventory.UploadThumbnailAsync(item, image, taskId: task, cancellationToken: token));
                Assert.Equal(3, uploads);

                var itemBody = bodies[0].Element("map")!;
                Assert.Equal("item_id", itemBody.Elements("key").Single().Value);
                Assert.Equal(item.ToString("D"), itemBody.Elements("key").Single().ElementsAfterSelf().First().Value);
                var categoryBody = bodies[1].Element("map")!;
                Assert.Equal("category_id", categoryBody.Elements("key").Single().Value);
                var taskBody = bodies[2].Element("map")!;
                Assert.Equal(new[] { "item_id", "task_id" }, taskBody.Elements("key").Select(key => key.Value));
                Assert.Equal(task.ToString("D"), taskBody.Elements("key").Last().ElementsAfterSelf().First().Value);

                await Assert.ThrowsAsync<ArgumentException>(() =>
                    client.Inventory.UploadThumbnailAsync(item, ReadOnlyMemory<byte>.Empty, cancellationToken: token));
                await Assert.ThrowsAsync<ArgumentException>(() =>
                    client.Inventory.UploadThumbnailAsync(item, image, taskId: task, isCategory: true,
                        cancellationToken: token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Inventory.UploadThumbnailAsync(Guid.Empty, image, cancellationToken: token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task InventoryThumbnailUploadWithoutTheCapabilityReportsCapabilityNotGranted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<GridException>(() =>
                    client.Inventory.UploadThumbnailAsync(Guid.NewGuid(), new byte[] { 1 }, cancellationToken: token));
                Assert.Equal(GridErrorCode.CapabilityNotGranted, error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
