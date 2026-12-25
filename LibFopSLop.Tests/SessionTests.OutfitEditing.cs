using System.Text;
using System.Threading.Channels;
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
        [InlineData(OutfitFolderMode.Replace)]
        [InlineData(OutfitFolderMode.Add)]
        public void OutfitFolderModeSelectsBodyPartsBaseOutfitAndLayers(OutfitFolderMode mode)
        {
            var existingBody = RequiredBodyParts();
            var newShape = BodyPart(0);
            var oldShirt = new OutfitEntry(Guid.NewGuid(), "Old shirt", "@400", InventoryAis.Clothing, 4);
            var newShirt = new OutfitEntry(Guid.NewGuid(), "New shirt", "", InventoryAis.Clothing, 4);
            var oldBase = new OutfitEntry(Guid.NewGuid(), "Old outfit", "", OutfitEntry.FolderLink, null);
            var source = new InventoryFolder(Guid.NewGuid(), s_root, "New outfit", InventoryAis.SavedOutfit, 3);

            var result = OutfitComposition.ApplyFolder([.. existingBody, oldShirt, oldBase], [newShape, newShirt], source, mode);

            var add = mode == OutfitFolderMode.Add;
            Assert.All(existingBody.Skip(1), part => Assert.Contains(part, result));
            Assert.Equal(add ? existingBody[0] : newShape, Assert.Single(result, entry => entry.LayerType == 0));
            Assert.Equal(add ? oldBase.TargetId : source.Id, Assert.Single(result, entry => entry.IsFolder).TargetId);
            Assert.Equal(add ? "@401" : "@400", Assert.Single(result, entry => entry.TargetId == newShirt.TargetId).Description);
            Assert.Equal(add, result.Contains(oldShirt));
        }

        [Fact]
        public void TakeOffFolderRemovesClothingAttachmentsAndGesturesButKeepsBodyParts()
        {
            var body = RequiredBodyParts();
            var shirt = new OutfitEntry(Guid.NewGuid(), "Shirt", "@400", InventoryAis.Clothing, 4);
            var pants = new OutfitEntry(Guid.NewGuid(), "Pants", "@500", InventoryAis.Clothing, 5);
            var hat = new OutfitEntry(Guid.NewGuid(), "Hat", "", InventoryAis.Object, null);
            var wave = new OutfitEntry(Guid.NewGuid(), "Wave", "", InventoryAis.Gesture, null);
            var baseOutfit = new OutfitEntry(Guid.NewGuid(), "Outfit", "", OutfitEntry.FolderLink, null);
            var current = OutfitComposition.Normalize([.. body, shirt, pants, hat, wave, baseOutfit]);

            // The folder holds the shirt, the hat, the gesture, a body part that is worn and a sock that is not.
            var sock = new OutfitEntry(Guid.NewGuid(), "Sock", "", InventoryAis.Clothing, 7);
            var result = OutfitComposition.TakeOffFolder(current, [shirt, hat, wave, body[0], sock]);

            Assert.DoesNotContain(result, entry => entry.TargetId == shirt.TargetId || entry.TargetId == hat.TargetId || entry.TargetId == wave.TargetId);
            Assert.Contains(result, entry => entry.TargetId == pants.TargetId);
            Assert.Contains(result, entry => entry.TargetId == body[0].TargetId);
            Assert.Contains(result, entry => entry.TargetId == baseOutfit.TargetId);
        }

        [Fact]
        public void OutfitCompositionRejectsRemovingARequiredBodyPart()
        {
            Assert.Throws<InvalidOperationException>(() => OutfitComposition.Normalize(RequiredBodyParts().Skip(1)));
        }

        [Fact]
        public void OutfitClothingMovesWithinItsTypeOnly()
        {
            var inner = new OutfitEntry(Guid.NewGuid(), "Inner", "@400", InventoryAis.Clothing, 4);
            var outer = new OutfitEntry(Guid.NewGuid(), "Outer", "@401", InventoryAis.Clothing, 4);
            var pants = new OutfitEntry(Guid.NewGuid(), "Pants", "@500", InventoryAis.Clothing, 5);
            var entries = OutfitComposition.MoveLayer([.. RequiredBodyParts(), inner, outer, pants], outer.TargetId, 0);

            Assert.Contains(outer with { Description = "@400" }, entries);
            Assert.Contains(inner with { Description = "@401" }, entries);
            Assert.Contains(pants, entries);
        }

        [Fact]
        public void OutfitClothingMoveClampsToTheViewerLayerEnd()
        {
            // llappearancemgr.cpp:reorderWearable clamps an index at or past the group size to the last slot.
            var inner = new OutfitEntry(Guid.NewGuid(), "Inner", "@400", InventoryAis.Clothing, 4);
            var outer = new OutfitEntry(Guid.NewGuid(), "Outer", "@401", InventoryAis.Clothing, 4);

            var entries = OutfitComposition.MoveLayer([.. RequiredBodyParts(), inner, outer], inner.TargetId, 7);

            Assert.Contains(inner with { Description = "@401" }, entries);
            Assert.Contains(outer with { Description = "@400" }, entries);
        }

        [Fact]
        public void OutfitClothingMoveWithOneLayerLeavesTheOrderUnchanged()
        {
            // llappearancemgr.cpp:reorderWearable refuses to reorder a single-item group.
            var shirt = new OutfitEntry(Guid.NewGuid(), "Shirt", "@402", InventoryAis.Clothing, 4);

            var entries = OutfitComposition.MoveLayer([.. RequiredBodyParts(), shirt], shirt.TargetId, 0);

            Assert.Contains(shirt with { Description = "@400" }, entries);
            Assert.Single(entries, entry => entry.LayerType == 4);
        }

        [Fact]
        public void OutfitClothingMoveRejectsANegativeIndex()
        {
            var shirt = new OutfitEntry(Guid.NewGuid(), "Shirt", "@400", InventoryAis.Clothing, 4);
            var pants = new OutfitEntry(Guid.NewGuid(), "Pants", "@500", InventoryAis.Clothing, 5);

            Assert.Throws<ArgumentOutOfRangeException>(() => OutfitComposition.MoveLayer([.. RequiredBodyParts(), shirt, pants], shirt.TargetId, -1));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void OutfitBatchAddReplacesEachKindOnceAndKeepsEverySetMember(bool replace)
        {
            var oldShirt = new OutfitEntry(Guid.NewGuid(), "Old shirt", "@400", InventoryAis.Clothing, 4);
            var pants = new OutfitEntry(Guid.NewGuid(), "Pants", "@500", InventoryAis.Clothing, 5);
            var shirtA = new OutfitEntry(Guid.NewGuid(), "Shirt A", "", InventoryAis.Clothing, 4);
            var shirtB = new OutfitEntry(Guid.NewGuid(), "Shirt B", "", InventoryAis.Clothing, 4);
            var shapeA = BodyPart(0);
            var shapeB = BodyPart(0);
            var baseOutfit = new OutfitEntry(Guid.NewGuid(), "Outfit", "", OutfitEntry.FolderLink, null);

            var result = OutfitComposition.AddItems([.. RequiredBodyParts(), oldShirt, pants, baseOutfit], [shirtA, shirtB, shapeA, shapeB], replace);

            Assert.Equal(replace == false, result.Any(entry => entry.TargetId == oldShirt.TargetId));
            Assert.Contains(result, entry => entry.TargetId == shirtA.TargetId);
            Assert.Contains(result, entry => entry.TargetId == shirtB.TargetId);
            Assert.Contains(pants, result);
            Assert.Contains(baseOutfit, result);
            Assert.Equal(shapeB.TargetId, Assert.Single(result, entry => entry.AssetType == InventoryAis.BodyPart && entry.LayerType == 0).TargetId);
        }

        [Fact]
        public void OutfitBatchRemoveDropsOnlyTheChosenItems()
        {
            var shirt = new OutfitEntry(Guid.NewGuid(), "Shirt", "@400", InventoryAis.Clothing, 4);
            var pants = new OutfitEntry(Guid.NewGuid(), "Pants", "@500", InventoryAis.Clothing, 5);
            var hud = new OutfitEntry(Guid.NewGuid(), "HUD", "", InventoryAis.Object, null);
            var baseOutfit = new OutfitEntry(Guid.NewGuid(), "Outfit", "", OutfitEntry.FolderLink, null);

            var result = OutfitComposition.RemoveItems([.. RequiredBodyParts(), shirt, pants, hud, baseOutfit], [shirt.TargetId, hud.TargetId]);

            Assert.DoesNotContain(result, entry => entry.TargetId == shirt.TargetId || entry.TargetId == hud.TargetId);
            Assert.Contains(pants, result);
            Assert.Contains(baseOutfit, result);
            var body = RequiredBodyParts();
            Assert.Throws<InvalidOperationException>(() => OutfitComposition.RemoveItems(body, [body[0].TargetId]));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task OutfitEditReadsBackNewVersionBeforeQueuingGesture(bool conflict)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var simulator = new SimulatorFixture();
            var gesture = new OutfitEntry(Guid.NewGuid(), "Gesture", "", InventoryAis.Gesture, null);
            var asset = Guid.NewGuid();
            var entries = RequiredBodyParts();
            var linkIds = entries.ToDictionary(entry => entry.TargetId, _ => Guid.NewGuid());
            linkIds[gesture.TargetId] = Guid.NewGuid();
            var reads = Channel.CreateUnbounded<int>();
            var written = false;
            var readCount = 0;
            using var http = new GridHttp(new StubHttpHandler(async (request, ct) =>
            {
                var uri = request.RequestUri!;
                if (uri == GridFixture.Seed)
                {
                    return GridFixture.Ok("<llsd><map><key>InventoryAPIv3</key><uri>https://example.invalid/ais</uri></map></llsd>");
                }
                if (uri.AbsolutePath == "/ais/category/current/links")
                {
                    Assert.Equal(HttpMethod.Get, request.Method);
                    readCount++;
                    var version = written || (conflict && readCount > 1) ? 18 : 17;
                    reads.Writer.TryWrite(version);
                    var links = written ? entries.Append(gesture) : entries;
                    return GridFixture.Ok(EditingOutfitSnapshot(links, linkIds, version));
                }
                if (uri.AbsolutePath == $"/ais/item/{gesture.TargetId:D}")
                {
                    Assert.Equal(HttpMethod.Get, request.Method);
                    return GridFixture.Ok($"<llsd><map>{EditingItem(gesture)}<key>asset_id</key><uuid>{asset:D}</uuid></map></llsd>");
                }

                Assert.Equal($"/ais/category/{s_cof:D}/links", uri.AbsolutePath);
                Assert.Equal(HttpMethod.Put, request.Method);
                Assert.StartsWith("?tid=", uri.Query);
                var payload = XElement.Parse(await request.Content!.ReadAsStringAsync(ct));
                Assert.Equal(entries.Append(gesture).Select(entry => entry.TargetId), payload.Descendants("uuid").Select(node => Guid.Parse(node.Value)));
                Assert.All(payload.Descendants("integer"), node => Assert.Equal("24", node.Value));
                written = true;
                return GridFixture.Ok("<llsd><map/></llsd>");
            }));
            await using var client = new SecondLifeClient(new SessionServices((_, _, _, _) => Task.FromResult(GridFixture.Login()), http.GrantSeedAsync, _ => simulator, new ManualClock(), http));
            try
            {
                var connecting = client.ConnectAsync("Fixture", "fixture-password", cancellationToken: token);
                var opener = await simulator.ExpectAsync(MessageId.UseCircuitCode, token);
                simulator.Ack(100, opener.Sequence);
                await simulator.ExpectAsync(MessageId.CompleteAgentMovement, token);
                simulator.Send(MessageId.RegionHandshake, 101, new byte[207]);
                var handshake = await simulator.ExpectAsync(MessageId.RegionHandshakeReply, token);
                simulator.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent));
                simulator.Ack(103, handshake.Sequence);
                await connecting.WaitAsync(token);

                using var outfits = client.Subscribe<CurrentOutfitChangedEvent>();
                var activating = client.Appearance.SetGestureActiveAsync(gesture.TargetId, true, token);
                var assetBytes = GestureCodec.Encode(new GestureFile(0xFF, 0, "wave", string.Empty, [new GestureChatStep("hello")]));
                var transfer = await simulator.ExpectAsync(MessageId.TransferRequest, token);
                Assert.True(SimMessages.TryReadInventoryAssetParameters(transfer.Body.AsSpan(30), out var parameters));
                Assert.Equal((gesture.TargetId, asset, (short)21), (parameters.ItemId, parameters.AssetId, parameters.AssetType));
                var transferId = new Guid(transfer.Body.AsSpan(0, 16), bigEndian: true);
                simulator.Send(MessageId.TransferInfo, 1100, TransferFixture.Info(transferId, assetBytes.Length, parameters).Body);
                simulator.Send(MessageId.TransferPacket, 1101, TransferFixture.Data(transferId, 0, 1, Encoding.UTF8.GetString(assetBytes)).Body);

                if (conflict)
                {
                    await Assert.ThrowsAsync<InvalidOperationException>(() => activating);
                    Assert.False(written);
                    Assert.Equal(2, readCount);
                    return;
                }

                var result = await activating;
                Assert.True(result.LinksChanged);
                Assert.Equal(18, result.CurrentOutfit.Folder.Version);
                Assert.Same(result.CurrentOutfit, (await outfits.ReadAsync(token)).CurrentOutfit);
                Assert.Equal(gesture.TargetId, Assert.Single(result.CurrentOutfit.Links, link => link.TargetId == gesture.TargetId).TargetId);
                Assert.Equal(1, result.SimulatorRequestsQueued);
                Assert.Equal(OutfitInitializationStage.Unavailable, result.BakeStage);
                Assert.Equal(17, await reads.Reader.ReadAsync(token));
                Assert.Equal(17, await reads.Reader.ReadAsync(token));
                Assert.Equal(18, await reads.Reader.ReadAsync(token));

                var packet = await simulator.ExpectAsync(MessageId.ActivateGestures, token);
                Assert.Equal(73, packet.Body.Length);
                Assert.True(packet.Flags.HasFlag(PacketFlags.Reliable));
                Assert.Equal(1, packet.Body[36]);
                Assert.Equal(gesture.TargetId, new Guid(packet.Body.AsSpan(37, 16), bigEndian: true));
                Assert.Equal(asset, new Guid(packet.Body.AsSpan(53, 16), bigEndian: true));
            }
            finally
            {
                simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task AnObjectTakenOffBeforeItArrivesIsDetachedWhenItDoes(bool wornAgain)
        {
            // The region ignores the detach of an object that is still on its way
            using var deadline = Watchdog();
            var token = deadline.Token;
            var simulator = new SimulatorFixture();
            var hud = new OutfitEntry(Guid.NewGuid(), "HUD", "", InventoryAis.Object, null);
            var entries = RequiredBodyParts();
            var linkIds = entries.ToDictionary(entry => entry.TargetId, _ => Guid.NewGuid());
            linkIds[hud.TargetId] = Guid.NewGuid();
            var worn = entries.ToArray();
            var version = 17;
            using var http = new GridHttp(new StubHttpHandler(async (request, ct) =>
            {
                var uri = request.RequestUri!;
                if (uri == GridFixture.Seed)
                {
                    return GridFixture.Ok("<llsd><map><key>InventoryAPIv3</key><uri>https://example.invalid/ais</uri></map></llsd>");
                }
                if (uri.AbsolutePath == "/ais/category/current/links")
                {
                    return GridFixture.Ok(EditingOutfitSnapshot(worn, linkIds, version));
                }
                if (uri.AbsolutePath == $"/ais/item/{hud.TargetId:D}")
                {
                    return GridFixture.Ok(($"""
                        <llsd><map>{EditingItem(hud)}<key>permissions</key><map><key>owner_id</key><uuid>{GridFixture.Agent:D}</uuid>
                        <key>group_mask</key><integer>0</integer><key>everyone_mask</key><integer>0</integer>
                        <key>next_owner_mask</key><integer>581632</integer></map></map></llsd>
                        """));
                }

                Assert.Equal($"/ais/category/{s_cof:D}/links", uri.AbsolutePath);
                var ids = XElement.Parse(await request.Content!.ReadAsStringAsync(ct)).Descendants("uuid").Select(node => Guid.Parse(node.Value)).ToArray();
                worn = [.. ids.Select(id => entries.Append(hud).Single(entry => entry.TargetId == id))];
                version++;
                return GridFixture.Ok("<llsd><map/></llsd>");
            }));
            await using var client = new SecondLifeClient(new SessionServices((_, _, _, _) => Task.FromResult(GridFixture.Login()), http.GrantSeedAsync, _ => simulator, new ManualClock(), http));
            try
            {
                var connecting = client.ConnectAsync("Fixture", "fixture-password", cancellationToken: token);
                var opener = await simulator.ExpectAsync(MessageId.UseCircuitCode, token);
                simulator.Ack(100, opener.Sequence);
                await simulator.ExpectAsync(MessageId.CompleteAgentMovement, token);
                simulator.Send(MessageId.RegionHandshake, 101, new byte[207]);
                var handshake = await simulator.ExpectAsync(MessageId.RegionHandshakeReply, token);
                simulator.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent));
                simulator.Ack(103, handshake.Sequence);
                await connecting.WaitAsync(token);

                simulator.Send(MessageId.ObjectUpdate, 104, SeatedAvatarBody(GridFixture.Agent, 0, new System.Numerics.Vector3(128, 128, 25), localId: 40));
                while (client.Avatar.LocalId == 0)
                {
                    await Task.Delay(5, token);
                }

                await client.Appearance.AddItemAsync(hud.TargetId, cancellationToken: token);
                await simulator.ExpectAsync(MessageId.RezMultipleAttachmentsFromInv, token);
                await client.Appearance.RemoveItemsAsync([hud.TargetId], token);
                await simulator.ExpectAsync(MessageId.DetachAttachmentIntoInv, token);
                if (wornAgain)
                {
                    await client.Appearance.AddItemAsync(hud.TargetId, cancellationToken: token);
                    await simulator.ExpectAsync(MessageId.RezMultipleAttachmentsFromInv, token);
                }

                simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(
                    41,
                    Guid.NewGuid(),
                    System.Numerics.Vector3.Zero,
                    ObjectFlags.None,
                    parentLocalId: 40,
                    state: 0xF8,
                    nameValues: $"AttachItemID STRING RW S {hud.TargetId:D}\n"));
                var detach = await simulator.TryExpectAsync(MessageId.ObjectDetach, TimeSpan.FromMilliseconds(400), token);
                Assert.Equal(wornAgain, detach is null);
            }
            finally
            {
                simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task OutfitAddRezzesAnObjectOnlyWhenItIsNotAlreadyAttached(bool attached)
        {
            // LLAgentWearables::findAttachmentsAddRemoveInfo: a requested object that is already worn is left alone, so a
            // COF rewrite that re-links a worn object never re-rezzes it.
            using var deadline = Watchdog();
            var token = deadline.Token;
            var simulator = new SimulatorFixture();
            var hud = new OutfitEntry(Guid.NewGuid(), "HUD", "", InventoryAis.Object, null);
            var entries = RequiredBodyParts();
            var linkIds = entries.ToDictionary(entry => entry.TargetId, _ => Guid.NewGuid());
            linkIds[hud.TargetId] = Guid.NewGuid();
            var written = false;
            using var http = new GridHttp(new StubHttpHandler((request, _) =>
            {
                var uri = request.RequestUri!;
                if (uri == GridFixture.Seed)
                {
                    return Task.FromResult(GridFixture.Ok("<llsd><map><key>InventoryAPIv3</key><uri>https://example.invalid/ais</uri></map></llsd>"));
                }
                if (uri.AbsolutePath == "/ais/category/current/links")
                {
                    return Task.FromResult(GridFixture.Ok(EditingOutfitSnapshot(written ? entries.Append(hud) : entries, linkIds, written ? 18 : 17)));
                }
                if (uri.AbsolutePath == $"/ais/item/{hud.TargetId:D}")
                {
                    return Task.FromResult(GridFixture.Ok($"""
                        <llsd><map>{EditingItem(hud)}<key>permissions</key><map><key>owner_id</key><uuid>{GridFixture.Agent:D}</uuid>
                        <key>group_mask</key><integer>0</integer><key>everyone_mask</key><integer>0</integer>
                        <key>next_owner_mask</key><integer>581632</integer></map></map></llsd>
                        """));
                }

                Assert.Equal($"/ais/category/{s_cof:D}/links", uri.AbsolutePath);
                written = true;
                return Task.FromResult(GridFixture.Ok("<llsd><map/></llsd>"));
            }));
            await using var client = new SecondLifeClient(new SessionServices((_, _, _, _) => Task.FromResult(GridFixture.Login()), http.GrantSeedAsync, _ => simulator, new ManualClock(), http));
            try
            {
                var connecting = client.ConnectAsync("Fixture", "fixture-password", cancellationToken: token);
                var opener = await simulator.ExpectAsync(MessageId.UseCircuitCode, token);
                simulator.Ack(100, opener.Sequence);
                await simulator.ExpectAsync(MessageId.CompleteAgentMovement, token);
                simulator.Send(MessageId.RegionHandshake, 101, new byte[207]);
                var handshake = await simulator.ExpectAsync(MessageId.RegionHandshakeReply, token);
                simulator.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent));
                simulator.Ack(103, handshake.Sequence);
                await connecting.WaitAsync(token);

                simulator.Send(MessageId.ObjectUpdate, 104, SeatedAvatarBody(GridFixture.Agent, 0, new System.Numerics.Vector3(128, 128, 25), localId: 40));
                var hudObject = Guid.NewGuid();
                if (attached)
                {
                    simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(
                        41,
                        hudObject,
                        System.Numerics.Vector3.Zero,
                        ObjectFlags.None,
                        parentLocalId: 40,
                        state: 0xF8,
                        nameValues: $"AttachItemID STRING RW S {hud.TargetId:D}\n"));
                }

                while (client.Avatar.LocalId == 0 || (attached && client.Objects.FindObserved(hudObject) is null))
                {
                    await Task.Delay(5, token);
                }

                var result = await client.Appearance.AddItemAsync(hud.TargetId, cancellationToken: token);
                Assert.True(result.LinksChanged);
                Assert.Equal(1, result.SimulatorRequestsQueued);
                var rez = await simulator.TryExpectAsync(MessageId.RezMultipleAttachmentsFromInv, TimeSpan.FromMilliseconds(400), token);
                Assert.Equal(attached == false, rez is not null);
            }
            finally
            {
                simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task AttachItemQueuesTheChosenPointWithTheAddFlag(bool add)
        {
            var peer = new SimulatorFixture();
            var item = Guid.NewGuid();
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(
                request.RequestUri!.AbsolutePath == ManagementItemPath(item)
                    ? LifecycleItem(item, s_managementFolder, GridFixture.Agent)
                    : ManagementOrdinaryFolder(request)), async (client, token) =>
                {
                    await client.Appearance.AttachItemAsync(item, AttachmentPoint.RightHand, add, token);
                    var packet = await peer.ExpectAsync(MessageId.RezMultipleAttachmentsFromInv, token);
                    Assert.True(packet.Flags.HasFlag(PacketFlags.Reliable));
                    Assert.True(packet.Flags.HasFlag(PacketFlags.ZeroCoded));
                    Assert.Equal(1, packet.Body[48]);
                    Assert.Equal(1, packet.Body[50]);
                    Assert.Equal(item, new Guid(packet.Body.AsSpan(51, 16), bigEndian: true));
                    Assert.Equal(GridFixture.Agent, new Guid(packet.Body.AsSpan(67, 16), bigEndian: true));
                    Assert.Equal((byte)((byte)AttachmentPoint.RightHand | (add ? 0x80 : 0)), packet.Body[83]);
                }, peer, time: TimeProvider.System);
        }

        [Fact]
        public async Task AttachItemWearsTheLinkedBaseObjectAndItsMetadata()
        {
            var peer = new SimulatorFixture();
            var link = Guid.NewGuid();
            var target = Guid.NewGuid();
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(
                request.RequestUri!.AbsolutePath == ManagementItemPath(link)
                    ? GridFixture.Ok($"""
                        <llsd><map><key>item_id</key><uuid>{link:D}</uuid><key>parent_id</key><uuid>{s_managementFolder:D}</uuid>
                        <key>linked_id</key><uuid>{target:D}</uuid><key>type</key><string>link</string>
                        <key>name</key><string>Link name</string><key>desc</key><string>Link description</string></map></llsd>
                        """)
                    : request.RequestUri.AbsolutePath == ManagementItemPath(target)
                        ? LifecycleItem(target, s_managementFolder, GridFixture.Agent)
                        : ManagementOrdinaryFolder(request)), async (client, token) =>
                {
                    await client.Appearance.AttachItemAsync(link, AttachmentPoint.Default, add: false, token);
                    var packet = await peer.ExpectAsync(MessageId.RezMultipleAttachmentsFromInv, token);
                    // The packet names the base item because the viewer looks up the linked UUID in gInventory.
                    Assert.Equal(target, new Guid(packet.Body.AsSpan(51, 16), bigEndian: true));
                    Assert.Equal(0, packet.Body[83]);
                    var (name, description) = AttachmentTexts(packet.Body.AsSpan(100));
                    Assert.Equal(("Fixture", "Description"), (name, description));
                }, peer, time: TimeProvider.System);
        }

        [Fact]
        public async Task AGestureAskedForByALinkSaysWhatTheLinkPointsTo()
        {
            var link = Guid.NewGuid();
            var target = Guid.NewGuid();
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(
                request.RequestUri!.AbsolutePath == ManagementItemPath(link)
                    ? GridFixture.Ok($"""
                        <llsd><map><key>item_id</key><uuid>{link:D}</uuid><key>parent_id</key><uuid>{s_managementFolder:D}</uuid>
                        <key>linked_id</key><uuid>{target:D}</uuid><key>type</key><string>link</string>
                        <key>name</key><string>Link name</string><key>desc</key><string></string></map></llsd>
                        """)
                    : ManagementOrdinaryFolder(request)), async (client, token) =>
                {
                    var error = await Assert.ThrowsAsync<InventoryLinkException>(() => client.Inventory.GetGestureItemAsync(link, token));
                    Assert.Equal(target, error.TargetId);
                }, new SimulatorFixture(), time: TimeProvider.System);
        }

        [Fact]
        public async Task AttachItemRejectsANonObjectInventoryItem()
        {
            var peer = new SimulatorFixture();
            var item = Guid.NewGuid();
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(
                request.RequestUri!.AbsolutePath == ManagementItemPath(item)
                    ? ManagementItem("Shirt", "Cloth", item)
                    : ManagementOrdinaryFolder(request)), async (client, token) =>
                {
                    var error = await Assert.ThrowsAsync<ObjectException>(() =>
                        client.Appearance.AttachItemAsync(item, AttachmentPoint.Chest, cancellationToken: token));
                    Assert.Equal("AttachmentRequiresInventoryObject", error.Code);
                }, peer, time: TimeProvider.System);
        }

        private static (string Name, string Description) AttachmentTexts(ReadOnlySpan<byte> row)
        {
            // Each string is a byte length (including its NUL), the UTF-8 bytes, then the NUL.
            var nameLength = row[0] - 1;
            var name = System.Text.Encoding.UTF8.GetString(row.Slice(1, nameLength));
            var descriptionLength = row[nameLength + 2] - 1;
            var description = System.Text.Encoding.UTF8.GetString(row.Slice(nameLength + 3, descriptionLength));
            return (name, description);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task UndoWearsWhatWasWornBefore(bool deleted)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var simulator = new SimulatorFixture();
            var shirt = new OutfitEntry(Guid.NewGuid(), "Shirt", "@400", InventoryAis.Clothing, 4);
            var pants = new OutfitEntry(Guid.NewGuid(), "Pants", "@500", InventoryAis.Clothing, 5);
            OutfitEntry[] all = [.. RequiredBodyParts(), shirt, pants];
            var linkIds = all.ToDictionary(entry => entry.TargetId, _ => Guid.NewGuid());
            var worn = all;
            var version = 17;
            using var http = new GridHttp(new StubHttpHandler(async (request, ct) =>
            {
                var uri = request.RequestUri!;
                if (uri == GridFixture.Seed)
                {
                    return GridFixture.Ok("<llsd><map><key>InventoryAPIv3</key><uri>https://example.invalid/ais</uri></map></llsd>");
                }

                if (uri.AbsolutePath == "/ais/category/current/links")
                {
                    return GridFixture.Ok(EditingOutfitSnapshot(worn, linkIds, version));
                }

                if (uri.AbsolutePath.StartsWith("/ais/item/", StringComparison.Ordinal))
                {
                    var asked = uri.AbsolutePath.EndsWith(shirt.TargetId.ToString("D"), StringComparison.Ordinal) ? shirt : pants;
                    return deleted && asked == shirt ? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound) : GridFixture.Ok($"<llsd><map>{EditingItem(asked)}</map></llsd>");
                }

                Assert.Equal(HttpMethod.Put, request.Method);
                var ids = XElement.Parse(await request.Content!.ReadAsStringAsync(ct)).Descendants("uuid").Select(node => Guid.Parse(node.Value)).ToArray();
                worn = [.. ids.Select(id => all.Single(entry => entry.TargetId == id))];
                version++;
                return GridFixture.Ok("<llsd><map/></llsd>");
            }));
            await using var client = new SecondLifeClient(new SessionServices((_, _, _, _) => Task.FromResult(GridFixture.Login()), http.GrantSeedAsync, _ => simulator, new ManualClock(), http));
            try
            {
                var connecting = client.ConnectAsync("Fixture", "fixture-password", cancellationToken: token);
                var opener = await simulator.ExpectAsync(MessageId.UseCircuitCode, token);
                simulator.Ack(100, opener.Sequence);
                await simulator.ExpectAsync(MessageId.CompleteAgentMovement, token);
                simulator.Send(MessageId.RegionHandshake, 101, new byte[207]);
                var handshake = await simulator.ExpectAsync(MessageId.RegionHandshakeReply, token);
                simulator.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent));
                simulator.Ack(103, handshake.Sequence);
                await connecting.WaitAsync(token);

                Assert.Null(await client.Appearance.UndoOutfitChangeAsync(token));
                await client.Appearance.RemoveItemsAsync([shirt.TargetId], token);
                await client.Appearance.RemoveItemsAsync([pants.TargetId], token);
                Assert.Equal(4, worn.Length);
                Assert.Equal(2, client.Appearance.RememberedOutfits);

                var first = await client.Appearance.UndoOutfitChangeAsync(token);
                Assert.Empty(first!.Missing);
                Assert.Contains(pants, worn);
                Assert.DoesNotContain(shirt, worn);

                var second = await client.Appearance.UndoOutfitChangeAsync(token);
                Assert.Equal(deleted, second is null);
                Assert.Equal(deleted == false, worn.Contains(shirt));
                Assert.Contains(pants, worn);
                Assert.Equal(0, client.Appearance.RememberedOutfits);
            }
            finally
            {
                simulator.ClosePeer();
            }
        }

        [Fact]
        public void RestoringAnOutfitKeepsABodyPartThatIsGone()
        {
            var now = RequiredBodyParts();
            var shape = BodyPart(0);
            var shirt = new OutfitEntry(Guid.NewGuid(), "Shirt", "@400", InventoryAis.Clothing, 4);
            var pants = new OutfitEntry(Guid.NewGuid(), "Pants", "@500", InventoryAis.Clothing, 5);

            // The skin, hair and eyes of the earlier outfit no longer exist
            var restored = OutfitComposition.Restore([.. now, pants], [shape, shirt]);

            Assert.Contains(shape, restored);
            Assert.DoesNotContain(now[0], restored);
            Assert.All(now.Skip(1), part => Assert.Contains(part, restored));
            Assert.Contains(shirt, restored);
            Assert.DoesNotContain(pants, restored);
        }

        private static OutfitEntry[] RequiredBodyParts()
        {
            return Enumerable.Range(0, 4).Select(BodyPart).ToArray();
        }

        private static OutfitEntry BodyPart(int type)
        {
            return new(Guid.NewGuid(), $"Part {type}", "", InventoryAis.BodyPart, type);
        }

        private static string EditingItem(OutfitEntry entry)
        {
            return $"""
            <key>item_id</key><uuid>{entry.TargetId:D}</uuid><key>parent_id</key><uuid>{s_root:D}</uuid>
            <key>name</key><string>{entry.Name}</string><key>desc</key><string>{entry.Description}</string>
            <key>type</key><integer>{entry.AssetType}</integer><key>flags</key><integer>{entry.LayerType ?? 0}</integer>
            """;
        }

        private static string EditingOutfitSnapshot(IEnumerable<OutfitEntry> entries, Dictionary<Guid, Guid> linkIds, int version)
        {
            var links = string.Concat(entries.Select(entry => $"""
                <key>{linkIds[entry.TargetId]:D}</key><map><key>item_id</key><uuid>{linkIds[entry.TargetId]:D}</uuid>
                <key>parent_id</key><uuid>{s_cof:D}</uuid><key>linked_id</key><uuid>{entry.TargetId:D}</uuid><key>type</key><integer>24</integer>
                <key>name</key><string>{entry.Name}</string><key>desc</key><string>{entry.Description}</string>
                <key>_embedded</key><map><key>item</key><map>{EditingItem(entry)}</map></map></map>
                """));
            return $"<llsd><map>{FolderFields(s_cof, s_root, "Outfit", 46, version)}<key>_embedded</key><map><key>links</key><map>{links}</map></map></map></llsd>";
        }
    }
}
