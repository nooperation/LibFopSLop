using System.Buffers.Binary;
using System.Numerics;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task PersonalGestureSaveFallsBackToTheLegacyAssetSystemWhenEitherCapabilityIsMissing()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var itemId = s_managementItem;
            var oldAsset = Guid.NewGuid();
            var newAsset = Guid.Empty;
            var currentAsset = oldAsset;
            Guid? patchedHash = null;
            grid.InventoryHandler = async (request, ct) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path != $"/inventory/item/{itemId:D}")
                {
                    throw new InvalidOperationException("Unexpected inventory request " + path);
                }

                if (request.Method == HttpMethod.Patch)
                {
                    var body = XElement.Parse(await request.Content!.ReadAsStringAsync(ct));
                    patchedHash = Guid.Parse(body.Descendants("uuid").Single().Value);
                    currentAsset = newAsset;
                    return GridFixture.Ok("<llsd><map/></llsd>");
                }

                return GestureItem(itemId, s_managementFolder, currentAsset);
            };
            var baseLogin = GridFixture.Login();
            var login = new LoginData(baseLogin.Agent, baseLogin.Session, baseLogin.CircuitCode, baseLogin.Simulator, baseLogin.RegionHandle, baseLogin.Seed)
            {
                SecureSession = GridFixture.SecureSession,
                Gestures = [new LoginGesture(itemId, oldAsset)],
            };
            await using var client = grid.CreateClient(enableDisplayNames: false, login: login);
            try
            {
                await grid.ConnectAsync(client, token);
                var saving = client.Inventory.SaveGestureAsync(itemId, new GestureFile(0, 0, "trigger", string.Empty, []), token);

                var upload = await grid.Simulator.ExpectAsync(MessageId.AssetUploadRequest, token);
                var transactionId = new Guid(upload.Body.AsSpan(0, 16), bigEndian: true);
                Assert.Equal(21, upload.Body[16]);
                Assert.Equal(0, upload.Body[17]);
                Assert.Equal(0, upload.Body[18]);
                var inlineLength = BinaryPrimitives.ReadUInt16LittleEndian(upload.Body.AsSpan(19));
                Assert.Equal("trigger", GestureCodec.Decode(upload.Body.AsSpan(21, inlineLength).ToArray()).Trigger);
                newAsset = LegacyAssetId(transactionId, GridFixture.SecureSession);
                grid.Simulator.Send(MessageId.AssetUploadComplete, 120, AssetUploadCompleteBody(newAsset, 21, true), PacketFlags.Reliable);

                Assert.Equal(newAsset, await saving.WaitAsync(token));
                Assert.Equal(transactionId, patchedHash);
                Assert.Equal(newAsset, currentAsset);
                // The saved gesture was active at login, so the client re-informs the server with the new asset.
                var activation = await grid.Simulator.ExpectAsync(MessageId.ActivateGestures, token);
                Assert.Equal(itemId, new Guid(activation.Body.AsSpan(37, 16), bigEndian: true));
                Assert.Equal(newAsset, new Guid(activation.Body.AsSpan(53, 16), bigEndian: true));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task TaskGestureSaveFallsBackToTheLegacyAssetSystemWhenEitherCapabilityIsMissing()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var itemId = new Guid("12340000-0000-0000-0000-000000000006");
            var newAsset = Guid.Empty;
            grid.TaskInventoryHandler = (_, _) => Task.FromResult(GridFixture.Ok(
                $"<llsd><map><key>inventory_serial</key><integer>1</integer><key>contents</key><array>{NotecardItemMap(itemId, s_objectId, Guid.NewGuid(), name: "Gesture", assetType: "gesture", inventoryType: "gesture")}</array></map></llsd>"));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            await using var reader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.CanModify));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var saving = client.Objects.SaveGestureAsync(s_objectId, itemId, new GestureFile(0, 0, "trigger", string.Empty, []), token);

                var upload = await grid.Simulator.ExpectAsync(MessageId.AssetUploadRequest, token);
                var transactionId = new Guid(upload.Body.AsSpan(0, 16), bigEndian: true);
                Assert.Equal(21, upload.Body[16]);
                newAsset = LegacyAssetId(transactionId, GridFixture.SecureSession);
                grid.Simulator.Send(MessageId.AssetUploadComplete, 130, AssetUploadCompleteBody(newAsset, 21, true), PacketFlags.Reliable);

                var update = await grid.Simulator.ExpectAsync(MessageId.UpdateTaskInventory, token);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(update.Body.AsSpan(32)));
                Assert.Equal(itemId, new Guid(update.Body.AsSpan(37, 16), bigEndian: true));
                Assert.Equal(s_objectId, new Guid(update.Body.AsSpan(53, 16), bigEndian: true));
                Assert.Equal(transactionId, new Guid(update.Body.AsSpan(138, 16), bigEndian: true));
                Assert.Equal(newAsset, await saving.WaitAsync(token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
