using System.Buffers.Binary;
using System.Xml.Linq;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task NotecardCreationRequiresCallbackAndPersonalReadback(bool bulk, bool timeout)
        {
            var peer = new SimulatorFixture();
            var clock = new ManualClock();
            await WithInventoryManagementClientAsync((request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                return Task.FromResult(request.RequestUri!.AbsolutePath == ManagementItemPath(s_managementSpecial)
                    ? NotecardItem(s_managementSpecial, s_managementFolder, GridFixture.Agent, 0x7FFFFFFF, Guid.Empty)
                    : ManagementOrdinaryFolder(request));
            }, async (client, token) =>
            {
                var creating = client.Inventory.CreateNotecardAsync(s_managementFolder, "Fixture", "Description", token);
                var packet = await peer.ExpectAsync(MessageId.CreateInventoryItem, token);
                Assert.True((packet.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(s_managementFolder, new Guid(packet.Body.AsSpan(36, 16), bigEndian: true));
                Assert.Equal(Guid.Empty, new Guid(packet.Body.AsSpan(52, 16), bigEndian: true));
                Assert.Equal(0x7FFFFFFFu, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(68)));
                Assert.Equal(new byte[] { 7, 7, 0 }, packet.Body.AsSpan(72, 3).ToArray());
                var callback = BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(32));
                peer.Ack(110, packet.Sequence);
                peer.Send(MessageId.StartPingCheck, 111, [42, 0, 0, 0, 0], PacketFlags.None);
                await peer.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.False(creating.IsCompleted);
                if (timeout == true)
                {
                    clock.Advance(TimeSpan.FromSeconds(21));
                    Assert.Contains("Inspect the destination", (await Assert.ThrowsAsync<TimeoutException>(() => creating)).Message);
                    return;
                }
                var kind = bulk ? MessageId.BulkUpdateInventory : MessageId.UpdateCreateInventoryItem;
                peer.Send(kind, 112, InventoryCopyCallback(callback, bulk)[..^1]);
                peer.Send(kind, 113, InventoryCopyCallback(callback + 1, bulk));
                peer.Send(kind, 114, InventoryCopyCallback(callback, bulk));
                var item = await creating.WaitAsync(token);
                Assert.Equal((s_managementSpecial, s_managementFolder), (item.Id, item.ParentId));
            }, peer, time: clock);
        }

        [Fact]
        public async Task NotecardSaveConfirmsAssetAndDownloadUsesPersonalInventoryAuthorization()
        {
            var peer = new SimulatorFixture();
            var assetId = Guid.NewGuid();
            var currentAsset = Guid.Empty;
            var content = NotecardCodec.Encode("Fixture €\nexact text");
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/notecard")
                {
                    var metadata = XElement.Parse(await request.Content!.ReadAsStringAsync(token));
                    Assert.Equal("item_id", metadata.Descendants("key").Single().Value);
                    Assert.Equal(s_managementItem, Guid.Parse(metadata.Descendants("uuid").Single().Value));
                    return GridFixture.Ok("<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/uploader</uri></map></llsd>");
                }
                if (path == "/uploader")
                {
                    Assert.Equal(content, await request.Content!.ReadAsByteArrayAsync(token));
                    currentAsset = assetId;
                    return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_asset</key><uuid>{assetId:D}</uuid></map></llsd>");
                }
                return path == ManagementItemPath(s_managementItem)
                    ? NotecardItem(s_managementItem, s_managementFolder, GridFixture.Agent, 0x7FFFFFFF, currentAsset)
                    : ManagementOrdinaryFolder(request);
            }, async (client, token) =>
            {
                Assert.Equal(assetId, await client.Inventory.SaveNotecardAsync(s_managementItem, "Fixture €\nexact text", token));
                var reading = client.Inventory.GetNotecardAsync(s_managementItem, token);
                var packet = await peer.ExpectAsync(MessageId.TransferRequest, token);
                Assert.True(SimMessages.TryReadInventoryAssetParameters(packet.Body.AsSpan(30), out var parameters));
                Assert.Equal(Guid.Empty, parameters.ObjectId);
                Assert.Equal(GridFixture.Agent, parameters.OwnerId);
                Assert.Equal(s_managementItem, parameters.ItemId);
                Assert.Equal(assetId, parameters.AssetId);
                Assert.Equal(7, parameters.AssetType);
                var transferId = new Guid(packet.Body.AsSpan(0, 16), bigEndian: true);
                peer.Send(MessageId.TransferInfo, 110, TransferFixture.Info(transferId, content.Length, parameters).Body);
                peer.Send(MessageId.TransferPacket, 111, TransferFixture.Data(transferId, 0, 1, System.Text.Encoding.UTF8.GetString(content)).Body);
                var note = await reading.WaitAsync(token);
                Assert.Equal("Fixture €\nexact text", note.Text);
                Assert.Equal(assetId, note.AssetId);
                Assert.DoesNotContain(note.Text, note.ToString());
            }, peer, notecards: true);
        }

        [Fact]
        public async Task NewNotecardWithoutAnAssetOpensEmpty()
        {
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(
                request.RequestUri!.AbsolutePath == ManagementItemPath(s_managementItem)
                    ? NotecardItem(s_managementItem, s_managementFolder, GridFixture.Agent, 0x7FFFFFFF, Guid.Empty)
                    : ManagementOrdinaryFolder(request)), async (client, token) =>
            {
                var note = await client.Inventory.GetNotecardAsync(s_managementItem, token);
                Assert.Equal(string.Empty, note.Text);
                Assert.Equal(Guid.Empty, note.AssetId);
                Assert.False(note.HasUnparsedEmbeddedItems);
            });
        }

        [Fact]
        public async Task NewNotecardFirstSaveUploadsItsAsset()
        {
            var peer = new SimulatorFixture();
            var assetId = Guid.NewGuid();
            var currentAsset = Guid.Empty;
            var content = NotecardCodec.Encode("first save");
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/notecard")
                {
                    return GridFixture.Ok("<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/uploader</uri></map></llsd>");
                }

                if (path == "/uploader")
                {
                    Assert.Equal(content, await request.Content!.ReadAsByteArrayAsync(token));
                    currentAsset = assetId;
                    return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_asset</key><uuid>{assetId:D}</uuid></map></llsd>");
                }

                return path == ManagementItemPath(s_managementItem)
                    ? NotecardItem(s_managementItem, s_managementFolder, GridFixture.Agent, 0x7FFFFFFF, currentAsset)
                    : ManagementOrdinaryFolder(request);
            }, async (client, token) =>
            {
                var empty = await client.Inventory.GetNotecardAsync(s_managementItem, token);
                Assert.Equal(Guid.Empty, empty.AssetId);
                Assert.Equal(string.Empty, empty.Text);

                Assert.Equal(assetId, await client.Inventory.SaveNotecardAsync(s_managementItem, "first save", token));
                Assert.Equal(assetId, currentAsset);

                var reading = client.Inventory.GetNotecardAsync(s_managementItem, token);
                var packet = await peer.ExpectAsync(MessageId.TransferRequest, token);
                Assert.True(SimMessages.TryReadInventoryAssetParameters(packet.Body.AsSpan(30), out var parameters));
                Assert.Equal(assetId, parameters.AssetId);
                var transferId = new Guid(packet.Body.AsSpan(0, 16), bigEndian: true);
                peer.Send(MessageId.TransferInfo, 110, TransferFixture.Info(transferId, content.Length, parameters).Body);
                peer.Send(MessageId.TransferPacket, 111, TransferFixture.Data(transferId, 0, 1, System.Text.Encoding.UTF8.GetString(content)).Body);
                var note = await reading.WaitAsync(token);
                Assert.Equal(("first save", assetId), (note.Text, note.AssetId));
            }, peer, notecards: true);
        }

        [Fact]
        public async Task NotecardReadRecoversTextFromDamagedEmbeddedInventory()
        {
            var peer = new SimulatorFixture();
            var assetId = Guid.NewGuid();
            var content = System.Text.Encoding.UTF8.GetBytes(
                "Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 1\n{\next char index 0\ninv_item\t0\nitem_id not-a-guid\n}\n}\nText length 5\nhello}\n");
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(
                request.RequestUri!.AbsolutePath == ManagementItemPath(s_managementItem)
                    ? NotecardItem(s_managementItem, s_managementFolder, GridFixture.Agent, 0x7FFFFFFF, assetId)
                    : ManagementOrdinaryFolder(request)), async (client, token) =>
            {
                var reading = client.Inventory.GetNotecardAsync(s_managementItem, token);
                var packet = await peer.ExpectAsync(MessageId.TransferRequest, token);
                Assert.True(SimMessages.TryReadInventoryAssetParameters(packet.Body.AsSpan(30), out var parameters));
                var transferId = new Guid(packet.Body.AsSpan(0, 16), bigEndian: true);
                peer.Send(MessageId.TransferInfo, 110, TransferFixture.Info(transferId, content.Length, parameters).Body);
                peer.Send(MessageId.TransferPacket, 111, TransferFixture.Data(transferId, 0, 1, System.Text.Encoding.UTF8.GetString(content)).Body);
                var note = await reading.WaitAsync(token);
                Assert.Equal(("hello", assetId), (note.Text, note.AssetId));
                Assert.True(note.HasUnparsedEmbeddedItems);
                Assert.Empty(note.Items);
            }, peer, notecards: true);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(16384)]
        public async Task NotecardReadRejectsMissingCopyPermissionBeforeTransfer(int mask)
        {
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == ManagementItemPath(s_managementItem)
                ? NotecardItem(s_managementItem, s_managementFolder, GridFixture.Agent, mask, Guid.NewGuid())
                : ManagementOrdinaryFolder(request)), async (client, token) =>
            {
                Assert.Equal("OwnedCopyablePersonalNotecardRequired", (await Assert.ThrowsAsync<InvalidOperationException>(() => client.Inventory.GetNotecardAsync(s_managementItem, token))).Message);
            });
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task SingleItemDeletionRequiresTrashAndNeverUsesChildrenPurge(bool inTrash)
        {
            var deletes = 0;
            var login = new LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode, GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed)
            {
                Inventory = new LoginInventory(s_managementRoot, [new LoginInventoryFolder(s_managementSpecial, s_managementRoot, "Trash", 14, 1)]),
            };
            await WithInventoryManagementClientAsync((request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (request.Method == HttpMethod.Delete)
                {
                    Assert.Equal(ManagementItemPath(s_managementItem), path);
                    deletes++;
                    return Task.FromResult(GridFixture.Ok("<llsd><map/></llsd>"));
                }
                if (path == ManagementItemPath(s_managementItem))
                {
                    return Task.FromResult(NotecardItem(s_managementItem, inTrash ? s_managementSpecial : s_managementFolder, GridFixture.Agent, 0x7FFFFFFF, Guid.Empty));
                }
                return Task.FromResult(path == ManagementFolderPath(s_managementSpecial)
                    ? ManagementFolder(s_managementSpecial, s_managementRoot, 14)
                    : ManagementOrdinaryFolder(request));
            }, async (client, token) =>
            {
                if (inTrash == true)
                {
                    await client.Inventory.DeleteTrashedItemAsync(s_managementItem, token);
                    Assert.Equal(1, deletes);
                }
                else
                {
                    await Assert.ThrowsAsync<InvalidOperationException>(() => client.Inventory.DeleteTrashedItemAsync(s_managementItem, token));
                    Assert.Equal(0, deletes);
                }
            }, login: login);
        }

        [Fact]
        public async Task NotecardSavePreservesEmbeddedInventoryAndReadsItBack()
        {
            var peer = new SimulatorFixture();
            var currentAsset = Guid.NewGuid();
            var newAsset = Guid.NewGuid();
            var previous = System.Text.Encoding.UTF8.GetBytes(NotecardCodecTests.EmbeddedNotecard("old"));
            byte[]? uploaded = null;
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/notecard")
                {
                    return GridFixture.Ok("<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/uploader</uri></map></llsd>");
                }
                if (path == "/uploader")
                {
                    uploaded = await request.Content!.ReadAsByteArrayAsync(token);
                    currentAsset = newAsset;
                    return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_asset</key><uuid>{newAsset:D}</uuid></map></llsd>");
                }
                return path == ManagementItemPath(s_managementItem)
                    ? NotecardItem(s_managementItem, s_managementFolder, GridFixture.Agent, 0x7FFFFFFF, currentAsset)
                    : ManagementOrdinaryFolder(request);
            }, async (client, token) =>
            {
                var saving = client.Inventory.SaveNotecardAsync(s_managementItem, "replacement", token);
                var packet = await peer.ExpectAsync(MessageId.TransferRequest, token);
                Assert.True(SimMessages.TryReadInventoryAssetParameters(packet.Body.AsSpan(30), out var parameters));
                var id = new Guid(packet.Body.AsSpan(0, 16), bigEndian: true);
                peer.Send(MessageId.TransferInfo, 110, TransferFixture.Info(id, previous.Length, parameters).Body);
                peer.Send(MessageId.TransferPacket, 111, TransferFixture.Data(id, 0, 1, System.Text.Encoding.UTF8.GetString(previous)).Body);
                Assert.Equal(newAsset, await saving);
                Assert.NotNull(uploaded);
                var contents = NotecardCodec.DecodeContents(uploaded);
                Assert.Equal("replacement", contents.Text);
                var uploadedItem = Assert.Single(contents.Items);
                Assert.Equal(("Embedded", "Desc", 0u), (uploadedItem.Name, uploadedItem.Description, uploadedItem.Flags));
                Assert.Equal(NotecardCodec.DecodeContents(previous).Items[0].Raw, uploadedItem.Raw);

                var reading = client.Inventory.GetNotecardAsync(s_managementItem, token);
                var readRequest = await peer.ExpectAsync(MessageId.TransferRequest, token);
                Assert.True(SimMessages.TryReadInventoryAssetParameters(readRequest.Body.AsSpan(30), out var readParameters));
                Assert.Equal(newAsset, readParameters.AssetId);
                var readId = new Guid(readRequest.Body.AsSpan(0, 16), bigEndian: true);
                peer.Send(MessageId.TransferInfo, 112, TransferFixture.Info(readId, uploaded.Length, readParameters).Body);
                peer.Send(MessageId.TransferPacket, 113, TransferFixture.Data(readId, 0, 1, System.Text.Encoding.UTF8.GetString(uploaded)).Body);
                var note = await reading.WaitAsync(token);
                Assert.Equal(("replacement", newAsset), (note.Text, note.AssetId));
                Assert.Single(note.Items);
            }, peer, notecards: true);
        }

        [Fact]
        public async Task PersonalNotecardSaveFallsBackToTheLegacyAssetSystemWhenEitherCapabilityIsMissing()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var itemId = s_managementItem;
            var folderId = s_managementFolder;
            var oldAsset = Guid.NewGuid();
            var currentAsset = oldAsset;
            var newAsset = Guid.Empty;
            Guid? patchedHash = null;
            var previous = System.Text.Encoding.UTF8.GetBytes(NotecardCodecTests.EmbeddedNotecard("old"));
            grid.InventoryHandler = async (request, ct) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == $"/inventory/item/{itemId:D}" && request.Method == HttpMethod.Patch)
                {
                    var body = XElement.Parse(await request.Content!.ReadAsStringAsync(ct));
                    patchedHash = Guid.Parse(body.Descendants("uuid").Single().Value);
                    currentAsset = newAsset;
                    return GridFixture.Ok("<llsd><map/></llsd>");
                }
                return path == $"/inventory/item/{itemId:D}"
                    ? NotecardItem(itemId, folderId, GridFixture.Agent, 0x7FFFFFFF, currentAsset)
                    : Folder(request);
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var saving = client.Inventory.SaveNotecardAsync(itemId, "replacement", token);

                var transfer = await grid.Simulator.ExpectAsync(MessageId.TransferRequest, token);
                Assert.True(SimMessages.TryReadInventoryAssetParameters(transfer.Body.AsSpan(30), out var parameters));
                Assert.Equal(oldAsset, parameters.AssetId);
                var transferId = new Guid(transfer.Body.AsSpan(0, 16), bigEndian: true);
                grid.Simulator.Send(MessageId.TransferInfo, 110, TransferFixture.Info(transferId, previous.Length, parameters).Body);
                grid.Simulator.Send(MessageId.TransferPacket, 111, TransferFixture.Data(transferId, 0, 1, System.Text.Encoding.UTF8.GetString(previous)).Body);

                var upload = await grid.Simulator.ExpectAsync(MessageId.AssetUploadRequest, token);
                var transactionId = new Guid(upload.Body.AsSpan(0, 16), bigEndian: true);
                Assert.Equal(7, upload.Body[16]);
                Assert.Equal(0, upload.Body[17]);
                Assert.Equal(0, upload.Body[18]);
                var inlineLength = BinaryPrimitives.ReadUInt16LittleEndian(upload.Body.AsSpan(19));
                var uploaded = NotecardCodec.DecodeContents(upload.Body.AsSpan(21, inlineLength));
                Assert.Equal("replacement", uploaded.Text);
                Assert.Equal(NotecardCodec.DecodeContents(previous).Items[0].Raw, Assert.Single(uploaded.Items).Raw);
                newAsset = LegacyAssetId(transactionId, GridFixture.SecureSession);
                grid.Simulator.Send(MessageId.AssetUploadComplete, 120, AssetUploadCompleteBody(newAsset, 7, true), PacketFlags.Reliable);

                Assert.Equal(newAsset, await saving.WaitAsync(token));
                Assert.Equal(transactionId, patchedHash);
                Assert.Equal(newAsset, currentAsset);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }

            static HttpResponseMessage Folder(HttpRequestMessage request)
            {
                var categoryId = Guid.Parse(request.RequestUri!.AbsolutePath.Split('/')[3]);
                return GridFixture.Ok($"""
                    <llsd><map><key>category_id</key><uuid>{categoryId:D}</uuid><key>parent_id</key><uuid>{Guid.Empty:D}</uuid>
                    <key>name</key><string>Root</string><key>type_default</key><integer>8</integer><key>version</key><integer>1</integer>
                    <key>_embedded</key><map><key>categories</key><map/><key>items</key><map/><key>links</key><map/></map></map></llsd>
                    """);
            }
        }

        private static HttpResponseMessage NotecardItem(Guid id, Guid parent, Guid owner, int mask, Guid asset)
        {
            return GridFixture.Ok($"""
                <llsd><map><key>item_id</key><uuid>{id:D}</uuid><key>parent_id</key><uuid>{parent:D}</uuid>
                <key>name</key><string>Fixture</string><key>desc</key><string>Description</string>
                <key>type</key><string>notecard</string><key>inv_type</key><string>notecard</string>
                <key>asset_id</key><uuid>{asset:D}</uuid><key>permissions</key><map>
                <key>owner_id</key><uuid>{owner:D}</uuid><key>owner_mask</key><integer>{mask}</integer></map></map></llsd>
                """);
        }

    }
}
