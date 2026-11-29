using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task InventoryNotificationsAreFilteredAndPublished()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var saved = client.Subscribe<InventoryAssetSavedEvent>();
                using var folders = client.Subscribe<InventoryFoldersRemovedEvent>();
                using var objects = client.Subscribe<InventoryObjectsRemovedEvent>();
                using var containers = client.Subscribe<ContainerDerezedEvent>();
                await using var savedReader = saved.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var folderReader = folders.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var containerReader = containers.ReadAllAsync(token).GetAsyncEnumerator(token);

                var itemId = new Guid("11111111-aaaa-bbbb-cccc-222222222222");
                var assetId = new Guid("33333333-dddd-eeee-ffff-444444444444");
                grid.Simulator.Send(MessageId.SaveAssetIntoInventory, 106, SavedBody(GridFixture.Agent, itemId, assetId), PacketFlags.Reliable);
                var savedEvent = await ExpectEventAsync<InventoryAssetSavedEvent>(savedReader, item => item.ItemId == itemId);
                Assert.Equal(assetId, savedEvent.NewAssetId);

                // A reply for another agent must not be published.
                grid.Simulator.Send(MessageId.SaveAssetIntoInventory, 107, SavedBody(Guid.NewGuid(), itemId, assetId), PacketFlags.Reliable);

                var folderId = new Guid("55555555-6666-7777-8888-999999999999");
                grid.Simulator.Send(MessageId.RemoveInventoryFolder, 108, FolderBody(folderId), PacketFlags.Reliable);
                var removedFolders = await ExpectEventAsync<InventoryFoldersRemovedEvent>(folderReader, item => item.FolderIds.Contains(folderId));
                Assert.Single(removedFolders.FolderIds);

                var removedItem = new Guid("aaaaaaaa-1111-2222-3333-bbbbbbbbbbbb");
                var objectsBody = ObjectsBody([folderId], [removedItem]);
                grid.Simulator.Send(MessageId.RemoveInventoryObjects, 109, objectsBody, PacketFlags.Reliable);
                var removedObjects = await ExpectEventAsync<InventoryObjectsRemovedEvent>(objectReader, item => item.ItemIds.Contains(removedItem));
                Assert.Equal([folderId], removedObjects.FolderIds);

                var container = new Guid("cccccccc-4444-5555-6666-dddddddddddd");
                grid.Simulator.Send(MessageId.DerezContainer, 110, ContainerBody(container, delete: true), PacketFlags.Reliable);
                var derezzed = await ExpectEventAsync<ContainerDerezedEvent>(containerReader, item => item.ObjectId == container);
                Assert.True(derezzed.Delete);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ChangeItemFlagsAndFolderMoveSendTheViewerBodies()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var itemId = new Guid("12121212-3434-5656-7878-909090909090");
                await client.Inventory.ChangeItemFlagsAsync(itemId, 0x80000000, token);
                var flagsPacket = await grid.Simulator.ExpectAsync(MessageId.ChangeInventoryItemFlags, token);
                Assert.True((flagsPacket.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(GridFixture.Agent, new Guid(flagsPacket.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(flagsPacket.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(1, flagsPacket.Body[32]);
                Assert.Equal(itemId, new Guid(flagsPacket.Body.AsSpan(33, 16), bigEndian: true));
                Assert.Equal(0x80000000u, BitConverter.ToUInt32(flagsPacket.Body, 49));

                var folderId = new Guid("13131313-3535-5757-7979-919191919191");
                var parentId = new Guid("14141414-3636-5858-8080-929292929292");
                await client.Inventory.MoveFolderAsync(folderId, parentId, stamp: false, token);
                var movePacket = await grid.Simulator.ExpectAsync(MessageId.MoveInventoryFolder, token);
                Assert.Equal(32 + 1 + 1 + 32, movePacket.Body.Length);
                Assert.Equal(0, movePacket.Body[32]);
                Assert.Equal(1, movePacket.Body[33]);
                Assert.Equal(folderId, new Guid(movePacket.Body.AsSpan(34, 16), bigEndian: true));
                Assert.Equal(parentId, new Guid(movePacket.Body.AsSpan(50, 16), bigEndian: true));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task UpdateCreateInventoryItemPublishesTheTypedItemNotification()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var notified = client.Subscribe<InventoryItemNotifiedEvent>();
                await using var reader = notified.ReadAllAsync(token).GetAsyncEnumerator(token);
                var itemId = new Guid("abcabcab-1111-2222-3333-cdecdecdecde");
                var folderId = new Guid("fedffedf-4444-5555-6666-77778888fedf");
                var assetId = new Guid("99999999-aaaa-bbbb-cccc-dddddddddddd");
                grid.Simulator.Send(MessageId.UpdateCreateInventoryItem, 106,
                    CreatedItemBody(itemId, folderId, assetId, callback: 7, approved: false), PacketFlags.Reliable);
                var observed = await ExpectEventAsync<InventoryItemNotifiedEvent>(reader, item => item.ItemId == itemId);
                Assert.Equal(folderId, observed.FolderId);
                Assert.Equal(assetId, observed.AssetId);
                Assert.Equal(7u, observed.Callback);
                Assert.False(observed.Bulk);
                Assert.False(observed.SimApproved);
                Assert.NotEqual(Guid.Empty, observed.TransactionId);
                Assert.Equal(GridFixture.Agent, observed.CreatorId);
                Assert.Equal(GridFixture.Agent, observed.OwnerId);
                Assert.Equal(0x7fffffffu, observed.BaseMask);
                Assert.Equal(0x7fffffffu, observed.NextOwnerMask);
                Assert.Equal(10, observed.AssetType);
                Assert.Equal(7, observed.InventoryType);
                Assert.Equal(-1, observed.SalePrice);
                Assert.Equal("Live note", observed.Name);
                Assert.Equal("Temporary", observed.Description);
                Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1760000000), observed.CreationDate);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MoveInventoryItemPushPublishesEveryAcceptedRow()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var first = Guid.NewGuid();
            var second = Guid.NewGuid();
            var folder = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                using var moved = client.Subscribe<InventoryItemsMovedEvent>();
                await using var reader = moved.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.MoveInventoryItem, 107,
                    MoveInventoryBody([(first, folder, "Renamed"), (second, folder, string.Empty)]), PacketFlags.Reliable);
                var observed = await ExpectEventAsync<InventoryItemsMovedEvent>(reader, item => item.Moves.Any(row => row.ItemId == first));
                Assert.Equal(2, observed.Moves.Count);
                Assert.Equal(new InventoryMovedItem(first, folder, "Renamed"), observed.Moves[0]);
                Assert.Equal(new InventoryMovedItem(second, folder, string.Empty), observed.Moves[1]);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MoveItemsSendsOneBatchedRequestWithRenames()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var first = Guid.NewGuid();
            var second = Guid.NewGuid();
            var folder = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                var sending = client.Inventory.MoveItemsAsync(
                    [new InventoryMovedItem(first, folder, "Renamed"), new InventoryMovedItem(second, folder, string.Empty)],
                    stamp: true, token);
                await sending;
                var packet = await grid.Simulator.ExpectAsync(MessageId.MoveInventoryItem, token);
                Assert.Equal(GridFixture.Agent, new Guid(packet.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(packet.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(1, packet.Body[32]);
                Assert.Equal(2, packet.Body[33]);
                Assert.Equal(first, new Guid(packet.Body.AsSpan(34, 16), bigEndian: true));
                Assert.Equal(folder, new Guid(packet.Body.AsSpan(50, 16), bigEndian: true));
                Assert.Equal("Renamed", System.Text.Encoding.UTF8.GetString(packet.Body, 67, packet.Body[66] - 1));
                var secondOffset = 67 + packet.Body[66];
                Assert.Equal(second, new Guid(packet.Body.AsSpan(secondOffset, 16), bigEndian: true));
                Assert.Equal(folder, new Guid(packet.Body.AsSpan(secondOffset + 16, 16), bigEndian: true));
                Assert.Equal(0, packet.Body[secondOffset + 32]);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] MoveInventoryBody((Guid ItemId, Guid FolderId, string NewName)[] rows)
        {
            var body = new List<byte>();
            body.AddRange(GridFixture.Agent.ToByteArray(bigEndian: true));
            body.AddRange(GridFixture.Session.ToByteArray(bigEndian: true));
            body.Add(0);
            body.Add(checked((byte)rows.Length));
            foreach (var row in rows)
            {
                body.AddRange(row.ItemId.ToByteArray(bigEndian: true));
                body.AddRange(row.FolderId.ToByteArray(bigEndian: true));
                AddInventoryString8(body, row.NewName);
            }

            return body.ToArray();
        }

        [Fact]
        public async Task EventQueueBulkUpdateAppliesItemsWithoutAPendingCopy()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var itemId = Guid.NewGuid();
            var folderId = Guid.NewGuid();
            var assetId = Guid.NewGuid();
            var transaction = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                using var notified = client.Subscribe<InventoryItemNotifiedEvent>();
                await using var reader = notified.ReadAllAsync(token).GetAsyncEnumerator(token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1, $"""
                    <map><key>message</key><string>BulkUpdateInventory</string><key>body</key><map>
                    <key>AgentData</key><array><map><key>AgentID</key><uuid>{GridFixture.Agent:D}</uuid>
                    <key>TransactionID</key><uuid>{transaction:D}</uuid></map></array>
                    <key>ItemData</key><array><map>
                    <key>ItemID</key><uuid>{itemId:D}</uuid><key>FolderID</key><uuid>{folderId:D}</uuid>
                    <key>CallbackID</key><integer>9</integer><key>CreatorID</key><uuid>{GridFixture.Agent:D}</uuid>
                    <key>OwnerID</key><uuid>{GridFixture.Agent:D}</uuid><key>GroupID</key><uuid>{Guid.Empty:D}</uuid>
                    <key>BaseMask</key><integer>2147483647</integer><key>OwnerMask</key><integer>2147483647</integer>
                    <key>GroupMask</key><integer>0</integer><key>EveryoneMask</key><integer>0</integer>
                    <key>NextOwnerMask</key><integer>2147483647</integer><key>GroupOwned</key><boolean>0</boolean>
                    <key>AssetID</key><uuid>{assetId:D}</uuid><key>Type</key><integer>10</integer>
                    <key>InvType</key><integer>7</integer><key>Flags</key><integer>0</integer>
                    <key>SaleType</key><integer>0</integer><key>SalePrice</key><integer>-1</integer>
                    <key>Name</key><string>Event note</string><key>Description</key><string>From queue</string>
                    <key>CreationDate</key><integer>1760000000</integer><key>CRC</key><integer>0</integer>
                    </map></array></map></map>
                    """));
                var observed = await ExpectEventAsync<InventoryItemNotifiedEvent>(reader, item => item.ItemId == itemId);
                Assert.Equal(folderId, observed.FolderId);
                Assert.Equal(assetId, observed.AssetId);
                Assert.Equal(9u, observed.Callback);
                Assert.Equal(transaction, observed.TransactionId);
                Assert.True(observed.Bulk);
                Assert.Equal("Event note", observed.Name);
                Assert.Equal(10, observed.AssetType);
                Assert.Equal(7, observed.InventoryType);
                Assert.Equal(-1, observed.SalePrice);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task BulkUpdateInventoryPublishesFolderRowsWithoutAPendingCopy()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var folders = client.Subscribe<InventoryFolderNotifiedEvent>();
                await using var reader = folders.ReadAllAsync(token).GetAsyncEnumerator(token);
                var folderId = Guid.NewGuid();
                var parentId = Guid.NewGuid();
                var body = new List<byte>();
                body.AddRange(GridFixture.Agent.ToByteArray(bigEndian: true));
                body.AddRange(Guid.NewGuid().ToByteArray(bigEndian: true));
                body.Add(1);
                body.AddRange(folderId.ToByteArray(bigEndian: true));
                body.AddRange(parentId.ToByteArray(bigEndian: true));
                body.Add(unchecked((byte)8));
                AddInventoryString8(body, "Created Folder");
                body.Add(0);
                grid.Simulator.Send(MessageId.BulkUpdateInventory, 106, body.ToArray(), PacketFlags.Reliable);
                var observed = await ExpectEventAsync<InventoryFolderNotifiedEvent>(reader, item => item.FolderId == folderId);
                Assert.Equal(parentId, observed.ParentId);
                Assert.Equal(8, observed.PreferredType);
                Assert.Equal("Created Folder", observed.Name);
                Assert.True(observed.Bulk);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task UpdateCreateNotificationSchedulesTheViewerAisItemRefresh()
        {
            var peer = new SimulatorFixture();
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(
                request.RequestUri!.AbsolutePath == ManagementItemPath(s_managementItem)
                    ? NotecardItem(s_managementItem, s_managementFolder, GridFixture.Agent, 0x7FFFFFFF, Guid.NewGuid())
                    : ManagementOrdinaryFolder(request)), async (client, token) =>
            {
                using var notified = client.Subscribe<InventoryItemNotifiedEvent>();
                using var refreshed = client.Subscribe<InventoryItemRefreshedEvent>();
                await using var notifiedReader = notified.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var refreshedReader = refreshed.ReadAllAsync(token).GetAsyncEnumerator(token);
                peer.Send(MessageId.UpdateCreateInventoryItem, 120,
                    CreatedItemBody(s_managementItem, s_managementFolder, Guid.NewGuid(), callback: 9), PacketFlags.Reliable);
                await ExpectEventAsync<InventoryItemNotifiedEvent>(notifiedReader, item => item.ItemId == s_managementItem);
                var item = await ExpectEventAsync<InventoryItemRefreshedEvent>(refreshedReader, row => row.Item.Item.Id == s_managementItem);
                Assert.Equal("Fixture", item.Item.Item.Name);
                Assert.Equal(GridFixture.Agent, item.Item.OwnerId);
            }, peer, OfferLogin());
        }

        private static byte[] CreatedItemBody(Guid itemId, Guid folderId, Guid assetId, uint callback, bool approved = true)
        {
            var body = new System.Collections.Generic.List<byte>();
            body.AddRange(GridFixture.Agent.ToByteArray(bigEndian: true));
            body.Add(approved ? (byte)1 : (byte)0); // SimApproved
            body.AddRange(Guid.NewGuid().ToByteArray(bigEndian: true)); // TransactionID
            body.Add(1); // one item row
            body.AddRange(itemId.ToByteArray(bigEndian: true));
            body.AddRange(folderId.ToByteArray(bigEndian: true));
            body.AddRange(BitConverter.GetBytes(callback));
            body.AddRange(GridFixture.Agent.ToByteArray(bigEndian: true)); // creator
            body.AddRange(GridFixture.Agent.ToByteArray(bigEndian: true)); // owner
            body.AddRange(Guid.Empty.ToByteArray(bigEndian: true)); // group
            for (var index = 0; index < 5; index++)
            {
                body.AddRange(BitConverter.GetBytes(0x7fffffff));
            }

            body.Add(0); // group owned
            body.AddRange(assetId.ToByteArray(bigEndian: true));
            body.Add(10); // asset type (LSL text)
            body.Add(7); // inventory type (notecard)
            body.AddRange(BitConverter.GetBytes(0u));
            body.Add(0); // sale type
            body.AddRange(BitConverter.GetBytes(-1));
            AddInventoryString8(body, "Live note");
            AddInventoryString8(body, "Temporary");
            body.AddRange(BitConverter.GetBytes(1760000000));
            body.AddRange(BitConverter.GetBytes(0u));
            return body.ToArray();
        }

        private static void AddInventoryString8(System.Collections.Generic.List<byte> body, string value)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(value);
            body.Add(checked((byte)(bytes.Length + 1)));
            body.AddRange(bytes);
            body.Add(0);
        }

        private static byte[] SavedBody(Guid agent, Guid itemId, Guid assetId)
        {
            var body = new byte[48];
            agent.ToByteArray(bigEndian: true).CopyTo(body, 0);
            itemId.ToByteArray(bigEndian: true).CopyTo(body, 16);
            assetId.ToByteArray(bigEndian: true).CopyTo(body, 32);
            return body;
        }

        private static byte[] FolderBody(Guid folderId)
        {
            var body = new byte[32 + 1 + 16];
            GridFixture.Agent.ToByteArray(bigEndian: true).CopyTo(body, 0);
            GridFixture.Session.ToByteArray(bigEndian: true).CopyTo(body, 16);
            body[32] = 1;
            folderId.ToByteArray(bigEndian: true).CopyTo(body, 33);
            return body;
        }

        private static byte[] ObjectsBody(Guid[] folderIds, Guid[] itemIds)
        {
            var body = new System.Collections.Generic.List<byte>();
            body.AddRange(GridFixture.Agent.ToByteArray(bigEndian: true));
            body.AddRange(GridFixture.Session.ToByteArray(bigEndian: true));
            body.Add(checked((byte)folderIds.Length));
            foreach (var folderId in folderIds)
            {
                body.AddRange(folderId.ToByteArray(bigEndian: true));
            }

            body.Add(checked((byte)itemIds.Length));
            foreach (var itemId in itemIds)
            {
                body.AddRange(itemId.ToByteArray(bigEndian: true));
            }

            return body.ToArray();
        }

        private static byte[] ContainerBody(Guid objectId, bool delete)
        {
            var body = new byte[17];
            objectId.ToByteArray(bigEndian: true).CopyTo(body, 0);
            body[16] = delete ? (byte)1 : (byte)0;
            return body;
        }
    }
}
