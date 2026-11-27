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
                var transaction = await client.Inventory.OfferItemAsync(GridFixture.Session, s_managementItem, token);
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
