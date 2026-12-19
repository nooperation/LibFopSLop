using System.Buffers.Binary;
using System.Text;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        private static readonly byte[] s_wearableAsset = Encoding.ASCII.GetBytes(
            "LLWearable version 22\nMy Shape\n\n\tpermissions 0\n\t{\n\t}\ntype 0\nparameters 1\n33 .5\ntextures 0\n");

        [Fact]
        public async Task WearableSaveStoresALegacyBodyPartAssetAndPatchesTheItemHash()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var itemId = s_managementItem;
            var currentAsset = Guid.NewGuid();
            var newAsset = Guid.Empty;
            XElement? patch = null;
            grid.InventoryHandler = async (request, ct) =>
            {
                Assert.Equal($"/inventory/item/{itemId:D}", request.RequestUri!.AbsolutePath);
                if (request.Method == HttpMethod.Patch)
                {
                    patch = XElement.Parse(await request.Content!.ReadAsStringAsync(ct));
                    currentAsset = newAsset;
                    return GridFixture.Ok("<llsd><map/></llsd>");
                }

                return WearableItem(itemId, s_managementFolder, currentAsset, 0x7FFFFFFF);
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var saving = client.Inventory.SaveWearableAsync(itemId, s_wearableAsset, "Renamed Shape", token);

                var upload = await grid.Simulator.ExpectAsync(MessageId.AssetUploadRequest, token);
                var transactionId = new Guid(upload.Body.AsSpan(0, 16), bigEndian: true);
                Assert.Equal(13, upload.Body[16]); // AT_BODYPART
                var inlineLength = BinaryPrimitives.ReadUInt16LittleEndian(upload.Body.AsSpan(19));
                Assert.Equal(s_wearableAsset, upload.Body.AsSpan(21, inlineLength).ToArray());
                newAsset = LegacyAssetId(transactionId, GridFixture.SecureSession);
                grid.Simulator.Send(MessageId.AssetUploadComplete, 120, AssetUploadCompleteBody(newAsset, 13, true), PacketFlags.Reliable);

                Assert.Equal(newAsset, await saving.WaitAsync(token));
                Assert.NotNull(patch);
                var keys = patch!.Descendants("key").Select(key => key.Value).ToArray();
                Assert.Equal(["hash_id", "name"], keys.Order());
                Assert.Equal(transactionId, Guid.Parse(patch.Descendants("uuid").Single().Value));
                Assert.Equal("Renamed Shape", patch.Descendants("string").Single().Value);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task WearableSaveRefusesANoModifyItemBeforeUploading()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var itemId = s_managementItem;
            grid.InventoryHandler = (_, _) => Task.FromResult(WearableItem(itemId, s_managementFolder, Guid.NewGuid(), 0x7FFFFFFF & ~0x4000));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => client.Inventory.SaveWearableAsync(itemId, s_wearableAsset, null, token));
                Assert.Equal("WearableNotModifiable", error.Message);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task CreateWearableUploadsThenCreatesAWearableItemWithTheDefaultNextOwnerMask()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var itemId = s_managementSpecial;
            var assetId = Guid.Empty;
            var folderId = s_managementFolder;
            grid.InventoryHandler = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
            {
                var path when path == $"/inventory/category/{folderId:D}/children" => GridFixture.Ok($"""
                    <llsd><map><key>category_id</key><uuid>{folderId:D}</uuid><key>parent_id</key><uuid>{Guid.Empty:D}</uuid>
                    <key>name</key><string>Root</string><key>type_default</key><integer>8</integer><key>version</key><integer>1</integer>
                    <key>_embedded</key><map><key>categories</key><map/><key>items</key><map/><key>links</key><map/></map></map></llsd>
                    """),
                var path when path == $"/inventory/item/{itemId:D}" => WearableItem(itemId, folderId, assetId, 0x7FFFFFFF, "New Shape"),
                var path => throw new InvalidOperationException("Unexpected inventory request " + path),
            });
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var creating = client.Inventory.CreateWearableAsync(s_managementFolder, "New Shape", string.Empty, 0, s_wearableAsset, cancellationToken: token);

                var upload = await grid.Simulator.ExpectAsync(MessageId.AssetUploadRequest, token);
                var transactionId = new Guid(upload.Body.AsSpan(0, 16), bigEndian: true);
                Assert.Equal(13, upload.Body[16]);
                assetId = LegacyAssetId(transactionId, GridFixture.SecureSession);
                grid.Simulator.Send(MessageId.AssetUploadComplete, 120, AssetUploadCompleteBody(assetId, 13, true), PacketFlags.Reliable);

                var create = await grid.Simulator.ExpectAsync(MessageId.CreateInventoryItem, token);
                Assert.Equal(s_managementFolder, new Guid(create.Body.AsSpan(36, 16), bigEndian: true));
                Assert.Equal(transactionId, new Guid(create.Body.AsSpan(52, 16), bigEndian: true));
                // PERM_MOVE | PERM_TRANSFER: getNextOwnerPerms("Wearables") with the settings.xml defaults
                // (WearablesNextOwnerCopy 0, WearablesNextOwnerModify 0, WearablesNextOwnerTransfer 1).
                Assert.Equal(0x82000u, BinaryPrimitives.ReadUInt32LittleEndian(create.Body.AsSpan(68)));
                Assert.Equal(new byte[] { 13, 18, 0 }, create.Body.AsSpan(72, 3).ToArray());
                var callback = BinaryPrimitives.ReadUInt32LittleEndian(create.Body.AsSpan(32));
                grid.Simulator.Ack(122, create.Sequence);
                grid.Simulator.Send(MessageId.UpdateCreateInventoryItem, 123, InventoryCopyCallback(callback, false, itemId, inventoryType: 18));

                var created = await creating.WaitAsync(token);
                Assert.Equal(itemId, created.Id);
                Assert.Equal(assetId, created.AssetId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static HttpResponseMessage WearableItem(Guid id, Guid parent, Guid assetId, int ownerMask, string name = "My Shape")
        {
            return GridFixture.Ok($"""
                <llsd><map><key>item_id</key><uuid>{id:D}</uuid><key>parent_id</key><uuid>{parent:D}</uuid>
                <key>name</key><string>{name}</string><key>desc</key><string></string>
                <key>type</key><string>bodypart</string><key>inv_type</key><string>wearable</string>
                <key>asset_id</key><uuid>{assetId:D}</uuid><key>flags</key><integer>0</integer><key>permissions</key><map>
                <key>owner_id</key><uuid>{GridFixture.Agent:D}</uuid><key>owner_mask</key><integer>{ownerMask}</integer>
                <key>next_owner_mask</key><integer>581632</integer></map></map></llsd>
                """);
        }
    }
}
