using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public void BulkUpdateNotationParsesItemsFoldersAndRejectsAnotherAgent()
        {
            var agent = Guid.NewGuid();
            var itemId = Guid.NewGuid();
            var folderId = Guid.NewGuid();
            var parentFolderId = Guid.NewGuid();
            var assetId = Guid.NewGuid();
            var creatorId = Guid.NewGuid();
            var groupId = Guid.NewGuid();
            var payload = BulkInventoryPayload(agent, itemId, folderId, parentFolderId, assetId, creatorId, groupId);
            Assert.True(SimMessages.TryReadBulkUpdateInventory(payload, agent, out var items, out var folders));
            var item = Assert.Single(items);
            Assert.Equal((itemId, folderId, assetId), (item.ItemId, item.ParentId, item.AssetId));
            Assert.Equal((7u, 6, 6, 0x201u), (item.Callback, item.AssetType, item.InventoryType, item.Flags));
            Assert.Equal((creatorId, agent, groupId, true), (item.CreatorId, item.OwnerId, item.GroupId, item.GroupOwned));
            Assert.Equal((0x7FFFFFFFu, 0x0008F000u, 0u, 0u, 0x0008F000u),
                (item.BaseMask, item.OwnerMask, item.GroupMask, item.EveryoneMask, item.NextOwnerMask));
            Assert.Equal((2, 100), (item.SaleType, item.SalePrice));
            Assert.Equal(("Bulk Item", "Bulk description"), (item.Name, item.Description));
            Assert.Equal((1_700_000_000L, 0x12345678u), (item.CreatedAt, item.Crc));
            var folder = Assert.Single(folders);
            Assert.Equal((folderId, parentFolderId, -1, "Bulk Folder"),
                (folder.FolderId, folder.ParentId, folder.PreferredType, folder.Name));

            // Any item carrying another agent id rejects the whole message before rows or folders are applied.
            Assert.False(SimMessages.TryReadBulkUpdateInventory(payload, Guid.NewGuid(), out _, out _));

            // The viewer walks keys in sorted order, so an encrypted shadow_id overrides linked_id.
            var shadowKey = new Guid("3c115e51-04f4-523c-9fa6-98aff1034730");
            var shadow = assetId.ToByteArray(bigEndian: true);
            var keyBytes = shadowKey.ToByteArray(bigEndian: true);
            for (var index = 0; index < shadow.Length; index++)
            {
                shadow[index] ^= keyBytes[index];
            }

            var encrypted = new Guid(shadow, bigEndian: true);
            var shadowPayload = $$"""
                {'item_data':[{'agent_id':u{{agent:D}},'item_id':u{{itemId:D}},'parent_id':u{{folderId:D}},
                 'shadow_id':u{{encrypted:D}},'linked_id':u{{Guid.NewGuid():D}},'name':'Shadow'}]}
                """;
            Assert.True(SimMessages.TryReadBulkUpdateInventory(shadowPayload, agent, out var shadowItems, out _));
            Assert.Equal(assetId, Assert.Single(shadowItems).AssetId);

            Assert.False(SimMessages.TryReadBulkUpdateInventory("not llsd", agent, out _, out _));
        }

        [Fact]
        public async Task GenericBulkUpdateInventoryPublishesNotationItemAndFolderRows()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var notifications = client.Subscribe<InventoryItemNotifiedEvent>(capacity: 8);
            using var folders = client.Subscribe<InventoryFolderNotifiedEvent>(capacity: 8);
            await using var reader = notifications.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var folderReader = folders.ReadAllAsync(token).GetAsyncEnumerator(token);
            var itemId = Guid.NewGuid();
            var folderId = Guid.NewGuid();
            var parentFolderId = Guid.NewGuid();
            var invoice = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                // Parameter is a Variable 1 field, so real messages stay under 255 bytes; the wrong-agent packet
                // must be dropped as a whole and the compact item/folder packets must still route.
                grid.Simulator.Send(MessageId.GenericMessage, 105, GenericMessageBody("BulkUpdateInventory",
                    [ItemPayload(Guid.NewGuid(), itemId, parentFolderId, "Wrong")]), PacketFlags.Reliable);
                grid.Simulator.Send(MessageId.GenericMessage, 106, GenericMessageBody("BulkUpdateInventory",
                    [ItemPayload(GridFixture.Agent, itemId, parentFolderId, "Bulk Item")], invoice), PacketFlags.Reliable);
                grid.Simulator.Send(MessageId.GenericMessage, 107, GenericMessageBody("BulkUpdateInventory",
                    [FolderPayload(folderId, parentFolderId, "Bulk Folder")], invoice), PacketFlags.Reliable);

                var item = await ExpectEventAsync<InventoryItemNotifiedEvent>(reader, update => update.ItemId == itemId);
                Assert.Equal((parentFolderId, invoice, true, "Bulk Item"),
                    (item.FolderId, item.TransactionId, item.Bulk, item.Name));
                var folder = await ExpectEventAsync<InventoryFolderNotifiedEvent>(folderReader, update => update.FolderId == folderId);
                Assert.Equal((folderId, parentFolderId, -1, "Bulk Folder", invoice, true),
                    (folder.FolderId, folder.ParentId, folder.PreferredType, folder.Name, folder.TransactionId, folder.Bulk));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static string ItemPayload(Guid agent, Guid itemId, Guid folderId, string name)
        {
            var payload = $$""""
                {'item_data':[{'agent_id':u{{agent:D}},'item_id':u{{itemId:D}},'parent_id':u{{folderId:D}},'name':'{{name}}'}]}
                """";
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(payload) <= 254);
            return payload;
        }

        private static string FolderPayload(Guid folderId, Guid parentId, string name)
        {
            var payload = $$""""
                {'folder_data':[{'category_id':u{{folderId:D}},'parent_id':u{{parentId:D}},'type_default':i-1,'name':'{{name}}'}]}
                """";
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(payload) <= 254);
            return payload;
        }

        private static string BulkInventoryPayload(Guid agent, Guid itemId, Guid folderId, Guid parentFolderId,
            Guid assetId, Guid creatorId, Guid groupId)
        {
            return $$"""
                {
                 'item_data':[
                  {'agent_id':u{{agent:D}},'item_id':u{{itemId:D}},'parent_id':u{{folderId:D}},
                   'asset_id':u{{assetId:D}},'type':i6,'inv_type':'object','flags':b16"00000201",
                   'permissions':{'creator_id':u{{creatorId:D}},'owner_id':u{{agent:D}},'group_id':u{{groupId:D}},
                    'is_owner_group':true,'base_mask':i2147483647,'owner_mask':i585728,'group_mask':i0,
                    'everyone_mask':i0,'next_owner_mask':i585728},
                   'sale_info':{'sale_type':'copy','sale_price':i100},
                   'name':'Bulk Item','desc':'Bulk description','created_at':i1700000000,
                   'callback_id':i7,'crc':i305419896},
                  {'agent_id':u{{agent:D}},'item_id':u00000000-0000-0000-0000-000000000000,'name':'Null row'}
                 ],
                 'folder_data':[
                  {'category_id':u{{folderId:D}},'parent_id':u{{parentFolderId:D}},'type_default':i-1,'name':'Bulk Folder'},
                  {'category_id':u00000000-0000-0000-0000-000000000000,'parent_id':u{{parentFolderId:D}},'type_default':i-1,'name':'Null folder'}
                 ]
                }
                """;
        }
    }
}
