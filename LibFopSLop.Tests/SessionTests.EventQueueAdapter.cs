using LibFopSLop.Client;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task EventQueueInventoryNotificationsReachTheSameHandlers()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var item = Guid.NewGuid();
            var folder = Guid.NewGuid();
            var asset = Guid.NewGuid();
            using var itemsRemoved = client.Subscribe<InventoryItemRemovedEvent>();
            using var foldersRemoved = client.Subscribe<InventoryFoldersRemovedEvent>();
            using var objectsRemoved = client.Subscribe<InventoryObjectsRemovedEvent>();
            using var assetsSaved = client.Subscribe<InventoryAssetSavedEvent>();
            using var moves = client.Subscribe<InventoryItemsMovedEvent>();
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));
                var poll = await grid.Polls.Reader.ReadAsync(token);
                poll.Batch.SetResult(Batch(2, $$"""
                    <map><key>message</key><string>RemoveInventoryItem</string><key>body</key><map>
                    <key>AgentData</key><array><map><key>AgentID</key><uuid>{{GridFixture.Agent:D}}</uuid><key>SessionID</key><uuid>{{GridFixture.Session:D}}</uuid></map></array>
                    <key>InventoryData</key><array><map><key>ItemID</key><uuid>{{item:D}}</uuid></map></array></map></map>
                    <map><key>message</key><string>RemoveInventoryFolder</string><key>body</key><map>
                    <key>AgentData</key><array><map><key>AgentID</key><uuid>{{GridFixture.Agent:D}}</uuid><key>SessionID</key><uuid>{{GridFixture.Session:D}}</uuid></map></array>
                    <key>FolderData</key><array><map><key>FolderID</key><uuid>{{folder:D}}</uuid></map></array></map></map>
                    <map><key>message</key><string>RemoveInventoryObjects</string><key>body</key><map>
                    <key>AgentData</key><array><map><key>AgentID</key><uuid>{{GridFixture.Agent:D}}</uuid><key>SessionID</key><uuid>{{GridFixture.Session:D}}</uuid></map></array>
                    <key>FolderData</key><array><map><key>FolderID</key><uuid>{{folder:D}}</uuid></map></array>
                    <key>ItemData</key><array><map><key>ItemID</key><uuid>{{item:D}}</uuid></map></array></map></map>
                    <map><key>message</key><string>SaveAssetIntoInventory</string><key>body</key><map>
                    <key>AgentData</key><array><map><key>AgentID</key><uuid>{{GridFixture.Agent:D}}</uuid></map></array>
                    <key>InventoryData</key><array><map><key>ItemID</key><uuid>{{item:D}}</uuid><key>NewAssetID</key><uuid>{{asset:D}}</uuid></map></array></map></map>
                    <map><key>message</key><string>MoveInventoryItem</string><key>body</key><map>
                    <key>AgentData</key><array><map><key>AgentID</key><uuid>{{GridFixture.Agent:D}}</uuid><key>SessionID</key><uuid>{{GridFixture.Session:D}}</uuid><key>Stamp</key><boolean>1</boolean></map></array>
                    <key>InventoryData</key><array><map><key>ItemID</key><uuid>{{item:D}}</uuid><key>FolderID</key><uuid>{{folder:D}}</uuid><key>NewName</key><string>Moved name</string></map></array></map></map>
                    """));
                await using var itemReader = itemsRemoved.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var folderReader = foldersRemoved.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var objectsReader = objectsRemoved.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var assetReader = assetsSaved.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var moveReader = moves.ReadAllAsync(token).GetAsyncEnumerator(token);
                Assert.True(await itemReader.MoveNextAsync());
                Assert.Equal(item, itemReader.Current.ItemId);
                Assert.True(await folderReader.MoveNextAsync());
                Assert.Equal(folder, Assert.Single(folderReader.Current.FolderIds));
                Assert.True(await objectsReader.MoveNextAsync());
                Assert.Equal((folder, item), (Assert.Single(objectsReader.Current.FolderIds), Assert.Single(objectsReader.Current.ItemIds)));
                Assert.True(await assetReader.MoveNextAsync());
                Assert.Equal((item, asset), (assetReader.Current.ItemId, assetReader.Current.NewAssetId));
                Assert.True(await moveReader.MoveNextAsync());
                Assert.Equal((item, folder, "Moved name"),
                    (Assert.Single(moveReader.Current.Moves).ItemId, moveReader.Current.Moves[0].FolderId, moveReader.Current.Moves[0].NewName));
                await grid.Polls.Reader.ReadAsync(token);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EventQueueRequiredVoiceVersionPublishesTheServerRequirement()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var required = client.Subscribe<RequiredVoiceVersionEvent>();
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));
                var poll = await grid.Polls.Reader.ReadAsync(token);
                poll.Batch.SetResult(Batch(2, """
                    <map><key>message</key><string>RequiredVoiceVersion</string><key>body</key><map>
                    <key>voice_server_type</key><string>webrtc</string>
                    <key>major_version</key><integer>3</integer></map></map>
                    """));
                await using var reader = required.ReadAllAsync(token).GetAsyncEnumerator(token);
                Assert.True(await reader.MoveNextAsync());
                Assert.Equal(("webrtc", 3), (reader.Current.VoiceServerType, reader.Current.MajorVersion));
                await grid.Polls.Reader.ReadAsync(token);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EventQueueParcelPropertiesReachesTheParcelState()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var parcels = client.Subscribe<ParcelPropertiesReceivedEvent>();
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));
                var poll = await grid.Polls.Reader.ReadAsync(token);
                poll.Batch.SetResult(Batch(2, """
                    <map><key>message</key><string>ParcelProperties</string><key>body</key><map>
                    <key>ParcelData</key><array><map>
                    <key>RequestResult</key><integer>0</integer><key>SequenceID</key><integer>9</integer>
                    <key>LocalID</key><integer>77</integer><key>OwnerID</key><uuid>11111111-2222-3333-4444-555555555555</uuid>
                    <key>Name</key><string>EQ parcel</string><key>ParcelFlags</key><integer>1</integer>
                    </map></array></map></map>
                    """));
                await using var reader = parcels.ReadAllAsync(token).GetAsyncEnumerator(token);
                Assert.True(await reader.MoveNextAsync());
                Assert.Equal(77, reader.Current.Parcel.LocalId);
                Assert.Equal("EQ parcel", client.Parcels.Current?.Name);
                await grid.Polls.Reader.ReadAsync(token);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
