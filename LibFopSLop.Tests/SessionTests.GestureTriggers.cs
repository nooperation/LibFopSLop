using System.Text;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData("wave", (byte)0xFF, 0u)]
        [InlineData("", (byte)0x41, 2u)]
        public async Task ActivatingAGestureDeactivatesActiveGesturesWithTheSameTrigger(string trigger, byte key, uint mask)
        {
            var peer = new SimulatorFixture();
            var bodyParts = RequiredBodyParts();
            var active = new OutfitEntry(Guid.NewGuid(), "Active wave", "", InventoryAis.Gesture, null);
            var incoming = new OutfitEntry(Guid.NewGuid(), "New wave", "", InventoryAis.Gesture, null);
            var loginOnly = new OutfitEntry(Guid.NewGuid(), "Login wave", "", InventoryAis.Gesture, null);
            var entries = bodyParts.Append(active).ToArray();
            var linkIds = entries.ToDictionary(entry => entry.TargetId, _ => Guid.NewGuid());
            linkIds[incoming.TargetId] = Guid.NewGuid();
            var activeAsset = Guid.NewGuid();
            var incomingAsset = Guid.NewGuid();
            var loginAsset = Guid.NewGuid();
            var gestureAsset = GestureCodec.Encode(new GestureFile(key, mask, trigger, string.Empty, [new GestureChatStep("hello")]));
            var written = false;
            var nextSequence = 300u;
            var login = new LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode, GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed)
            {
                Gestures =
                [
                    new LoginGesture(active.TargetId, activeAsset),
                    new LoginGesture(loginOnly.TargetId, loginAsset),
                ],
            };
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/ais/category/current/links")
                {
                    Assert.Equal(HttpMethod.Get, request.Method);
                    var links = written ? bodyParts.Append(incoming) : entries;
                    return GridFixture.Ok(EditingOutfitSnapshot(links, linkIds, written ? 18 : 17));
                }
                if (path == $"/ais/item/{active.TargetId:D}")
                {
                    return GridFixture.Ok($"<llsd><map>{EditingItem(active)}<key>asset_id</key><uuid>{activeAsset:D}</uuid></map></llsd>");
                }
                if (path == $"/ais/item/{incoming.TargetId:D}")
                {
                    return GridFixture.Ok($"<llsd><map>{EditingItem(incoming)}<key>asset_id</key><uuid>{incomingAsset:D}</uuid></map></llsd>");
                }
                if (path == $"/ais/category/{s_cof:D}/links")
                {
                    Assert.Equal(HttpMethod.Put, request.Method);
                    var payload = XElement.Parse(await request.Content!.ReadAsStringAsync(token));
                    var targets = payload.Descendants("uuid").Select(node => Guid.Parse(node.Value)).ToArray();
                    Assert.Equal(bodyParts.Append(incoming).Select(entry => entry.TargetId), targets);
                    Assert.DoesNotContain(active.TargetId, targets);
                    written = true;
                    return GridFixture.Ok("<llsd><map/></llsd>");
                }

                return ManagementOrdinaryFolder(request);
            }, async (client, token) =>
            {
                async Task ReplyGestureAsync(Guid itemId, Guid assetId)
                {
                    var transfer = await peer.ExpectAsync(MessageId.TransferRequest, token);
                    Assert.True(SimMessages.TryReadInventoryAssetParameters(transfer.Body.AsSpan(30), out var parameters));
                    Assert.Equal((itemId, assetId, (short)21), (parameters.ItemId, parameters.AssetId, parameters.AssetType));
                    var id = new Guid(transfer.Body.AsSpan(0, 16), bigEndian: true);
                    peer.Send(MessageId.TransferInfo, nextSequence++, TransferFixture.Info(id, gestureAsset.Length, parameters with { AssetId = assetId }).Body);
                    peer.Send(MessageId.TransferPacket, nextSequence++, TransferFixture.Data(id, 0, 1, Encoding.UTF8.GetString(gestureAsset)).Body);
                }

                var activating = client.Appearance.SetGestureActiveAsync(incoming.TargetId, true, token);
                await ReplyGestureAsync(incoming.TargetId, incomingAsset);
                await ReplyGestureAsync(active.TargetId, activeAsset);
                await ReplyGestureAsync(loginOnly.TargetId, loginAsset);

                var deactivateActive = await peer.ExpectAsync(MessageId.DeactivateGestures, token);
                Assert.Equal(57, deactivateActive.Body.Length);
                Assert.Equal(1, deactivateActive.Body[36]);
                Assert.Equal(active.TargetId, new Guid(deactivateActive.Body.AsSpan(37, 16), bigEndian: true));

                var activateNew = await peer.ExpectAsync(MessageId.ActivateGestures, token);
                Assert.Equal(73, activateNew.Body.Length);
                Assert.Equal(incoming.TargetId, new Guid(activateNew.Body.AsSpan(37, 16), bigEndian: true));
                Assert.Equal(incomingAsset, new Guid(activateNew.Body.AsSpan(53, 16), bigEndian: true));

                var deactivateLogin = await peer.ExpectAsync(MessageId.DeactivateGestures, token);
                Assert.Equal(loginOnly.TargetId, new Guid(deactivateLogin.Body.AsSpan(37, 16), bigEndian: true));

                var result = await activating.WaitAsync(token);
                Assert.True(result.LinksChanged);
                Assert.Contains(result.CurrentOutfit.Links, link => link.TargetId == incoming.TargetId);
                Assert.DoesNotContain(result.CurrentOutfit.Links, link => link.TargetId == active.TargetId);
                Assert.DoesNotContain(client.Appearance.GetLoginActiveGestures(), gesture => gesture.ItemId == loginOnly.TargetId);
            }, peer, login);
        }

        [Fact]
        public async Task GesturesThatTheServersCouldNotGiveAreFoundLaterAndNotLostAgain()
        {
            var peer = new SimulatorFixture();
            var wave = new OutfitEntry(Guid.NewGuid(), "Wave", "", InventoryAis.Gesture, null);
            var entries = RequiredBodyParts().Append(wave).ToArray();
            var linkIds = entries.ToDictionary(entry => entry.TargetId, _ => Guid.NewGuid());
            var asset = Guid.NewGuid();
            var file = GestureCodec.Encode(new GestureFile(0xFF, 0, "wave", string.Empty, [new GestureChatStep("hello")]));
            bool itemFails = true, outfitFails = false;
            await WithInventoryManagementClientAsync((request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if ((outfitFails && path == "/ais/category/current/links") || (itemFails && path == $"/ais/item/{wave.TargetId:D}"))
                {
                    return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
                }

                return Task.FromResult(path switch
                {
                    "/ais/category/current/links" => GridFixture.Ok(EditingOutfitSnapshot(entries, linkIds, 17)),
                    _ when path == $"/ais/item/{wave.TargetId:D}" => GridFixture.Ok($"<llsd><map>{EditingItem(wave)}<key>asset_id</key><uuid>{asset:D}</uuid><key>permissions</key><map><key>owner_id</key><uuid>{GridFixture.Agent:D}</uuid><key>owner_mask</key><integer>2147483647</integer></map></map></llsd>"),
                    _ => ManagementOrdinaryFolder(request),
                });
            }, async (client, token) =>
            {
                using var failures = client.Subscribe<GestureLoadFailedEvent>();
                await using var reader = failures.ReadAllAsync(token).GetAsyncEnumerator(token);
                Assert.Equal(0, await client.Gestures.RefreshActiveAsync(token));
                Assert.True(client.Gestures.IsIncomplete);
                Assert.True(await reader.MoveNextAsync());
                Assert.True(reader.Current.IsPassing);

                itemFails = false;
                var again = client.Gestures.RefreshActiveAsync(token);
                var transfer = await peer.ExpectAsync(MessageId.TransferRequest, token);
                Assert.True(SimMessages.TryReadInventoryAssetParameters(transfer.Body.AsSpan(30), out var parameters));
                var id = new Guid(transfer.Body.AsSpan(0, 16), bigEndian: true);
                peer.Send(MessageId.TransferInfo, 300, TransferFixture.Info(id, file.Length, parameters with { AssetId = asset }).Body);
                peer.Send(MessageId.TransferPacket, 301, TransferFixture.Data(id, 0, 1, Encoding.UTF8.GetString(file)).Body);
                Assert.Equal(1, await again);
                Assert.False(client.Gestures.IsIncomplete);

                // Without the outfit list the gestures that are there stay
                outfitFails = true;
                Assert.Equal(1, await client.Gestures.RefreshActiveAsync(token));
                Assert.True(client.Gestures.IsIncomplete);
            }, peer);
        }

        [Fact]
        public async Task DeactivatingALoginListedGestureDropsItFromTheLoginList()
        {
            // Active only through the login response (no COF link): the deactivation must reach the simulator and
            // the login list, or the next gesture load would restore it.
            var peer = new SimulatorFixture();
            var bodyParts = RequiredBodyParts();
            var loginOnly = new OutfitEntry(Guid.NewGuid(), "Login wave", "", InventoryAis.Gesture, null);
            var linkIds = bodyParts.ToDictionary(entry => entry.TargetId, _ => Guid.NewGuid());
            var loginAsset = Guid.NewGuid();
            var login = new LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode, GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed)
            {
                Gestures = [new LoginGesture(loginOnly.TargetId, loginAsset)],
            };
            await WithInventoryManagementClientAsync((request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/ais/category/current/links")
                {
                    return Task.FromResult(GridFixture.Ok(EditingOutfitSnapshot(bodyParts, linkIds, 17)));
                }
                if (path == $"/ais/item/{loginOnly.TargetId:D}")
                {
                    return Task.FromResult(GridFixture.Ok($"<llsd><map>{EditingItem(loginOnly)}<key>asset_id</key><uuid>{loginAsset:D}</uuid></map></llsd>"));
                }

                return Task.FromResult(ManagementOrdinaryFolder(request));
            }, async (client, token) =>
            {
                Assert.Contains(client.Appearance.GetLoginActiveGestures(), gesture => gesture.ItemId == loginOnly.TargetId);
                var deactivating = client.Appearance.SetGestureActiveAsync(loginOnly.TargetId, false, token);
                var deactivate = await peer.ExpectAsync(MessageId.DeactivateGestures, token);
                Assert.Equal(loginOnly.TargetId, new Guid(deactivate.Body.AsSpan(37, 16), bigEndian: true));
                var result = await deactivating.WaitAsync(token);
                Assert.False(result.LinksChanged);
                Assert.DoesNotContain(client.Appearance.GetLoginActiveGestures(), gesture => gesture.ItemId == loginOnly.TargetId);
            }, peer, login);
        }
    }
}
