using System.Threading.Channels;
using System.Xml.Linq;
using LibFopSLop.Client;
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
            await using var client = new SecondLifeClient(new SessionServices(
                (_, _, _, _) => Task.FromResult(GridFixture.Login()), http.GrantSeedAsync, _ => simulator, new ManualClock(), http));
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

                if (conflict)
                {
                    await Assert.ThrowsAsync<InvalidOperationException>(() => client.Appearance.SetGestureActiveAsync(gesture.TargetId, true, token));
                    Assert.False(written);
                    Assert.Equal(2, readCount);
                    return;
                }

                var result = await client.Appearance.SetGestureActiveAsync(gesture.TargetId, true, token);
                Assert.True(result.LinksChanged);
                Assert.Equal(18, result.CurrentOutfit.Folder.Version);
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