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
                    CreatedItemBody(itemId, folderId, assetId, callback: 7), PacketFlags.Reliable);
                var observed = await ExpectEventAsync<InventoryItemNotifiedEvent>(reader, item => item.ItemId == itemId);
                Assert.Equal(folderId, observed.FolderId);
                Assert.Equal(assetId, observed.AssetId);
                Assert.Equal(7u, observed.Callback);
                Assert.False(observed.Bulk);
                Assert.NotEqual(Guid.Empty, observed.TransactionId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] CreatedItemBody(Guid itemId, Guid folderId, Guid assetId, uint callback)
        {
            var body = new System.Collections.Generic.List<byte>();
            body.AddRange(GridFixture.Agent.ToByteArray(bigEndian: true));
            body.Add(1); // InventoryData.Approved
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
