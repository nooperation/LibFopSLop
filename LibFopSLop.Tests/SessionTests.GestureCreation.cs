using System.Buffers.Binary;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task GestureCreationSendsGestureAssetTypeAndGestureInventoryType()
        {
            var peer = new SimulatorFixture();
            await WithInventoryManagementClientAsync((request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                return Task.FromResult(request.RequestUri!.AbsolutePath == ManagementItemPath(s_managementSpecial)
                    ? GestureItem(s_managementSpecial, s_managementFolder)
                    : ManagementOrdinaryFolder(request));
            }, async (client, token) =>
            {
                var creating = client.Inventory.CreateGestureAsync(s_managementFolder, "Fixture", "Description", token);
                var packet = await peer.ExpectAsync(MessageId.CreateInventoryItem, token);
                Assert.Equal(new byte[] { 21, 20, 0 }, packet.Body.AsSpan(72, 3).ToArray());
                var callback = BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(32));
                peer.Ack(110, packet.Sequence);
                peer.Send(MessageId.UpdateCreateInventoryItem, 112, InventoryCopyCallback(callback, false));
                var item = await creating.WaitAsync(token);
                Assert.Equal((s_managementSpecial, s_managementFolder), (item.Id, item.ParentId));
                Assert.Equal(21, item.AssetType);
                Assert.Equal(20, item.InventoryType);
            }, peer);
        }

        private static HttpResponseMessage GestureItem(Guid id, Guid parent)
        {
            return GridFixture.Ok($"""
                <llsd><map><key>item_id</key><uuid>{id:D}</uuid><key>parent_id</key><uuid>{parent:D}</uuid>
                <key>name</key><string>Fixture</string><key>desc</key><string>Description</string>
                <key>type</key><string>gesture</string><key>inv_type</key><string>gesture</string>
                <key>asset_id</key><uuid>{Guid.Empty:D}</uuid><key>permissions</key><map>
                <key>owner_id</key><uuid>{GridFixture.Agent:D}</uuid><key>owner_mask</key><integer>2147483647</integer></map></map></llsd>
                """);
        }
    }
}