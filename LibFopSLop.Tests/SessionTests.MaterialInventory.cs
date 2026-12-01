using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData(false, true)]
        [InlineData(true, false)]
        public async Task MaterialSaveRequiresBothMaterialCapabilities(bool materials, bool taskGranted)
        {
            await WithInventoryManagementClientAsync((_, _) =>
            {
                return Task.FromException<HttpResponseMessage>(new InvalidOperationException("No request should leave the process."));
            }, async (client, token) =>
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => client.Inventory.SaveMaterialAssetAsync(s_managementItem, "material"u8.ToArray(), token));
                Assert.Equal("MaterialInventoryUnsupported", error.Message);
            }, materials: materials, materialsTaskGranted: taskGranted);
        }

        [Fact]
        public async Task MaterialSaveUsesTheAgentCapabilityAndConfirmsTheAsset()
        {
            var itemId = s_managementItem;
            var oldAsset = Guid.NewGuid();
            var newAsset = Guid.NewGuid();
            var currentAsset = oldAsset;
            var payload = "material-bytes"u8.ToArray();
            byte[]? uploaded = null;
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == ManagementItemPath(itemId))
                {
                    return MaterialInventoryItem(itemId, s_managementFolder, currentAsset);
                }
                if (path == "/material-agent")
                {
                    return GridFixture.Ok("<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/material-uploader</uri></map></llsd>");
                }
                Assert.Equal("/material-uploader", path);
                uploaded = await request.Content!.ReadAsByteArrayAsync(token);
                currentAsset = newAsset;
                return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_asset</key><uuid>{newAsset:D}</uuid></map></llsd>");
            }, async (client, token) =>
            {
                Assert.Equal(newAsset, await client.Inventory.SaveMaterialAssetAsync(itemId, payload, token));
                Assert.Equal(payload, uploaded);
                Assert.Equal(newAsset, currentAsset);
            }, materials: true);
        }

        [Fact]
        public async Task TaskMaterialSaveRequiresBothMaterialCapabilities()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var itemId = new Guid("12340000-0000-0000-0000-000000000007");
            grid.TaskInventoryHandler = (_, _) => Task.FromResult(GridFixture.Ok(
                $"<llsd><map><key>inventory_serial</key><integer>1</integer><key>contents</key><array>{NotecardItemMap(itemId, s_objectId, Guid.NewGuid(), name: "Material", assetType: "material", inventoryType: "material")}</array></map></llsd>"));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            await using var reader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104,
                    ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.CanModify));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var error = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => client.Objects.SaveMaterialAsync(s_objectId, itemId, new MaterialAsset(MaterialAsset.CurrentVersion, "{}"), token));
                Assert.Equal("MaterialInventoryUnsupported", error.Message);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static HttpResponseMessage MaterialInventoryItem(Guid id, Guid parent, Guid asset)
        {
            return GridFixture.Ok($"""
                <llsd><map><key>item_id</key><uuid>{id:D}</uuid><key>parent_id</key><uuid>{parent:D}</uuid>
                <key>name</key><string>Material</string><key>desc</key><string>Description</string>
                <key>type</key><string>material</string><key>inv_type</key><string>material</string>
                <key>asset_id</key><uuid>{asset:D}</uuid>
                <key>permissions</key><map><key>owner_id</key><uuid>{GridFixture.Agent:D}</uuid>
                <key>owner_mask</key><integer>2147483647</integer></map></map></llsd>
                """);
        }
    }
}
