using System.Buffers.Binary;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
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

        [Fact]
        public async Task SavingAnActiveGestureReactivatesItWithTheNewAsset()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var peer = new SimulatorFixture();
            var oldAsset = Guid.NewGuid();
            var newAsset = Guid.NewGuid();
            var itemId = s_managementSpecial;
            var uploaded = false;
            var login = new LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode, GridFixture.Simulator,
                GridFixture.RegionHandle, GridFixture.Seed)
            {
                Gestures = [new LoginGesture(itemId, oldAsset)],
            };
            await WithInventoryManagementClientAsync((request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == ManagementItemPath(itemId))
                {
                    return Task.FromResult(GestureItem(itemId, s_managementFolder, uploaded ? newAsset : oldAsset));
                }

                if (path == "/gesture-upload")
                {
                    Assert.Equal(HttpMethod.Post, request.Method);
                    return Task.FromResult(GridFixture.Ok(
                        "<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/gesture-upload-final</uri></map></llsd>"));
                }

                if (path == "/gesture-upload-final")
                {
                    Assert.Equal(HttpMethod.Post, request.Method);
                    uploaded = true;
                    return Task.FromResult(GridFixture.Ok(
                        $"<llsd><map><key>state</key><string>complete</string><key>new_asset</key><uuid>{newAsset:D}</uuid></map></llsd>"));
                }

                throw new InvalidOperationException("Unexpected inventory request " + path);
            }, async (client, ct) =>
            {
                var saved = await client.Inventory.SaveGestureAsync(itemId,
                    new GestureFile(0, 0, "trigger", string.Empty, []), ct);
                Assert.Equal(newAsset, saved);
                // The viewer reloads and re-informs the server for an active gesture (llgesturemgr.cpp:497-513).
                var activation = await peer.ExpectAsync(MessageId.ActivateGestures, ct);
                Assert.Equal(GridFixture.Agent, new Guid(activation.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(1, activation.Body[36]);
                Assert.Equal(itemId, new Guid(activation.Body.AsSpan(37, 16), bigEndian: true));
                Assert.Equal(newAsset, new Guid(activation.Body.AsSpan(53, 16), bigEndian: true));
            }, peer, login, gestures: true);
        }

        private static HttpResponseMessage GestureItem(Guid id, Guid parent, Guid? assetId = null, string name = "Fixture")
        {
            return GridFixture.Ok($"""
                <llsd><map><key>item_id</key><uuid>{id:D}</uuid><key>parent_id</key><uuid>{parent:D}</uuid>
                <key>name</key><string>{name}</string><key>desc</key><string>Description</string>
                <key>type</key><string>gesture</string><key>inv_type</key><string>gesture</string>
                <key>asset_id</key><uuid>{assetId ?? Guid.Empty:D}</uuid><key>permissions</key><map>
                <key>owner_id</key><uuid>{GridFixture.Agent:D}</uuid><key>owner_mask</key><integer>2147483647</integer></map></map></llsd>
                """);
        }
    }
}