using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData(0x7FFFFFFF, true)]
        [InlineData(0x8000, false)]
        public async Task NotecardOfferUsesNamedAisTypeAndRequiresTransferPermission(int mask, bool permitted)
        {
            var peer = new SimulatorFixture();
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(
                NotecardItem(s_managementItem, s_managementFolder, GridFixture.Agent, mask, Guid.NewGuid())), async (client, token) =>
            {
                if (permitted == false)
                {
                    await Assert.ThrowsAsync<InvalidOperationException>(() => client.Inventory.OfferItemAsync(GridFixture.Session, s_managementItem, token));
                    return;
                }
                using var unmuted = client.Subscribe<MuteListAutoRemovedEvent>();
                await using var unmutedReader = unmuted.ReadAllAsync(token).GetAsyncEnumerator(token);
                await client.Chat.AddServerMuteAsync(GridFixture.Session, "Muted Peer", ObjectMuteType.Agent, cancellationToken: token);
                var transaction = await client.Inventory.OfferItemAsync(GridFixture.Session, s_managementItem, token);
                var automatic = await ExpectEventAsync<MuteListAutoRemovedEvent>(unmutedReader, item => item.AgentId == GridFixture.Session);
                Assert.Equal(MuteAutoRemoval.Inventory, automatic.Reason);
                Assert.Equal("Muted Peer", automatic.Name);
                Assert.False(client.Chat.IsMuted(GridFixture.Session));
                var packet = await peer.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(packet.Body, out var message, out var bucket));
                Assert.Equal(InstantDialog.InventoryOffered, message.Dialog);
                Assert.Equal(transaction, message.Conversation);
                Assert.Equal(GridFixture.Session, message.Recipient);
                Assert.Equal(17, bucket.Length);
                Assert.Equal(7, bucket[0]);
                Assert.Equal(s_managementItem, new Guid(bucket[1..], bigEndian: true));
            }, peer);
        }

        [Fact]
        public async Task AnItemThatCannotBeCopiedIsOfferedOnlyWhenItMayLeaveTheInventory()
        {
            var peer = new SimulatorFixture();
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(
                NotecardItem(s_managementItem, s_managementFolder, GridFixture.Agent, 0x7FFFFFFF & ~0x8000, Guid.NewGuid())), async (client, token) =>
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => client.Inventory.OfferItemAsync(GridFixture.Session, s_managementItem, token));
                using var removals = client.Subscribe<InventoryItemRemovedEvent>();
                await using var removed = removals.ReadAllAsync(token).GetAsyncEnumerator(token);
                await client.Inventory.OfferItemAsync(GridFixture.Session, s_managementItem, giveAway: true, token);
                await ExpectEventAsync<InventoryItemRemovedEvent>(removed, item => item.ItemId == s_managementItem);
                var packet = await peer.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(packet.Body, out _, out var bucket));
                Assert.Equal(s_managementItem, new Guid(bucket[1..], bigEndian: true));
            }, peer);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task FolderOfferBucketsTheFolderSubfoldersAndGiveableItems(bool noCopyInside)
        {
            var peer = new SimulatorFixture();
            var sub = Guid.NewGuid();
            var shirt = Guid.NewGuid();
            var worn = Guid.NewGuid();
            var locked = Guid.NewGuid();
            var note = Guid.NewGuid();
            static string Item(Guid id, Guid parent, string type, int mask) => $"""
                <key>{id:D}</key><map><key>item_id</key><uuid>{id:D}</uuid><key>parent_id</key><uuid>{parent:D}</uuid>
                <key>name</key><string>Item</string><key>desc</key><string></string>
                <key>type</key><string>{type}</string><key>inv_type</key><string>{type}</string>
                <key>asset_id</key><uuid>{Guid.NewGuid():D}</uuid><key>permissions</key><map>
                <key>owner_id</key><uuid>{GridFixture.Agent:D}</uuid><key>owner_mask</key><integer>{mask}</integer></map></map>
                """;
            await WithInventoryManagementClientAsync((request, _) =>
            {
                Assert.Equal(ManagementFolderPath(s_managementFolder), request.RequestUri!.AbsolutePath);
                Assert.Equal("?depth=50", request.RequestUri.Query);
                var items = Item(shirt, s_managementFolder, "clothing", 0x7FFFFFFF)
                    + Item(worn, sub, "clothing", 0x7FFFFFFF)
                    // No transfer: LLGiveable leaves it out.
                    + Item(locked, sub, "notecard", 0x7FFFFFFF & ~0x2000)
                    + Item(note, sub, "notecard", noCopyInside ? 0x7FFFFFFF & ~0x8000 : 0x7FFFFFFF);
                return Task.FromResult(GridFixture.Ok($"""
                    <llsd><map><key>category_id</key><uuid>{s_managementFolder:D}</uuid><key>parent_id</key><uuid>{s_managementRoot:D}</uuid>
                    <key>name</key><string>Gift box</string><key>type_default</key><integer>-1</integer><key>version</key><integer>3</integer>
                    <key>_embedded</key><map><key>categories</key><map><key>{sub:D}</key><map>
                    <key>category_id</key><uuid>{sub:D}</uuid><key>parent_id</key><uuid>{s_managementFolder:D}</uuid>
                    <key>name</key><string>Inner</string><key>type_default</key><integer>-1</integer><key>version</key><integer>1</integer></map></map>
                    <key>items</key><map>{items}</map><key>links</key><map/></map></map></llsd>
                    """));
            }, async (client, token) =>
            {
                if (noCopyInside)
                {
                    await Assert.ThrowsAsync<InvalidOperationException>(() => client.Inventory.OfferFolderAsync(GridFixture.Session, s_managementFolder, [worn], token));
                }

                using var removals = client.Subscribe<InventoryItemRemovedEvent>();
                await using var removed = removals.ReadAllAsync(token).GetAsyncEnumerator(token);
                var transaction = await client.Inventory.OfferFolderAsync(GridFixture.Session, s_managementFolder, [worn], giveAway: noCopyInside, token);
                if (noCopyInside)
                {
                    await ExpectEventAsync<InventoryItemRemovedEvent>(removed, item => item.ItemId == note);
                }

                var packet = await peer.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(packet.Body, out var message, out var bucket));
                Assert.Equal(InstantDialog.InventoryOffered, message.Dialog);
                Assert.Equal(transaction, message.Conversation);
                Assert.Equal("Gift box", message.Text);
                // Folder, subfolder, shirt, notecard: the worn shirt and the no-transfer notecard stay home.
                Assert.Equal(4 * 17, bucket.Length);
                Assert.Equal(8, bucket[0]);
                Assert.Equal(s_managementFolder, new Guid(bucket[1..17], bigEndian: true));
                Assert.Equal(8, bucket[17]);
                Assert.Equal(sub, new Guid(bucket[18..34], bigEndian: true));
                var given = new[] { (bucket[34], new Guid(bucket[35..51], bigEndian: true)), (bucket[51], new Guid(bucket[52..68], bigEndian: true)) };
                Assert.Contains(((byte)5, shirt), given);
                Assert.Contains(((byte)7, note), given);
            }, peer);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ResidentOfferHandlesDeliveredCopyAndConfirmsItsParent(bool accept)
        {
            var peer = new SimulatorFixture();
            var parent = s_managementFolder;
            var moved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reads = 0;
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                Assert.Equal(HttpMethod.Get, request.Method);
                if (path == ManagementItemPath(s_managementItem))
                {
                    if (Interlocked.Increment(ref reads) >= 3 && accept == false)
                    {
                        await moved.Task.WaitAsync(token);
                    }
                    return NotecardItem(s_managementItem, parent, GridFixture.Agent, 0x7FFFFFFF, Guid.Empty);
                }
                if (path == ManagementFolderPath(s_managementSpecial))
                {
                    return ManagementFolder(s_managementSpecial, s_managementRoot, 14);
                }
                if (path == "/ais/category/current/links")
                {
                    return GridFixture.Ok(FolderContents(s_cof, s_managementRoot, "Current", 46, 1));
                }
                return ManagementOrdinaryFolder(request);
            }, async (client, token) =>
            {
                await using var events = client.ReadEventsAsync().GetAsyncEnumerator(token);
                var transaction = Guid.NewGuid();
                var message = new SimInstantMessage(GridFixture.Session, GridFixture.Agent, transaction, InstantDialog.InventoryOffered, "Peer", "Fixture", false);
                var bucket = new byte[17];
                bucket[0] = 7;
                s_managementItem.TryWriteBytes(bucket.AsSpan(1), bigEndian: true, out _);
                peer.Send(MessageId.ImprovedInstantMessage, 110, SimMessages.InstantMessage(GridFixture.Session, Guid.Empty, message, bucket));
                var offered = await ExpectEventAsync<InventoryOfferEvent>(events, _ => true);
                Assert.Equal(s_managementItem, offered.ItemId);

                var responding = client.Inventory.RespondToOfferAsync(transaction, accept == true ? s_managementFolder : null, token);
                if (accept == false)
                {
                    var packet = await peer.ExpectAsync(MessageId.MoveInventoryItem, token);
                    Assert.Equal(s_managementItem, new Guid(packet.Body.AsSpan(34, 16), bigEndian: true));
                    Assert.Equal(s_managementSpecial, new Guid(packet.Body.AsSpan(50, 16), bigEndian: true));
                    peer.Ack(111, packet.Sequence);
                    Assert.False(responding.IsCompleted);
                    parent = s_managementSpecial;
                    moved.SetResult();
                }
                await responding.WaitAsync(token);
                var result = await ExpectEventAsync<InventoryOfferHandledEvent>(events, _ => true);
                Assert.Equal(new InventoryOfferHandledEvent(transaction, s_managementItem, accept, parent), result);
                await Assert.ThrowsAsync<InvalidOperationException>(() => client.Inventory.RespondToOfferAsync(transaction, null, token));
            }, peer, OfferLogin(), TimeProvider.System);
        }

        [Fact]
        public async Task ResidentOfferOwnershipFailurePreservesThePendingDecision()
        {
            var peer = new SimulatorFixture();
            var owner = GridFixture.Session;
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == ManagementItemPath(s_managementItem)
                ? NotecardItem(s_managementItem, s_managementFolder, owner, 0x7FFFFFFF, Guid.Empty)
                : ManagementOrdinaryFolder(request)), async (client, token) =>
            {
                await using var events = client.ReadEventsAsync().GetAsyncEnumerator(token);
                var transaction = Guid.NewGuid();
                var message = new SimInstantMessage(GridFixture.Session, GridFixture.Agent, transaction, InstantDialog.InventoryOffered, "Peer", "Fixture", false);
                var bucket = new byte[17];
                bucket[0] = 7;
                s_managementItem.TryWriteBytes(bucket.AsSpan(1), bigEndian: true, out _);
                peer.Send(MessageId.ImprovedInstantMessage, 110, SimMessages.InstantMessage(GridFixture.Session, Guid.Empty, message, bucket));
                await ExpectEventAsync<InventoryOfferEvent>(events, _ => true);
                await Assert.ThrowsAsync<InvalidOperationException>(() => client.Inventory.RespondToOfferAsync(transaction, s_managementFolder, token));
                owner = GridFixture.Agent;
                await client.Inventory.RespondToOfferAsync(transaction, s_managementFolder, token);
                Assert.Equal(transaction, (await ExpectEventAsync<InventoryOfferHandledEvent>(events, _ => true)).TransactionId);
            }, peer, OfferLogin());
        }

        private static LoginData OfferLogin()
        {
            return new LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode, GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed)
            {
                Inventory = new LoginInventory(s_managementRoot, [new LoginInventoryFolder(s_managementSpecial, s_managementRoot, "Trash", 14, 1)]),
            };
        }
    }
}
