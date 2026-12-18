using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData("success", false)]
        [InlineData("success", true)]
        [InlineData("uncorrelated", true)]
        [InlineData("opaque-asset", false)]
        [InlineData("delayed", false)]
        [InlineData("ambiguous", false)]
        [InlineData("reject", false)]
        [InlineData("timeout", false)]
        [InlineData("cancel", false)]
        public async Task ObjectTakeCopyRequiresNewMatchingItemAndOwnedInventoryReadback(string outcome, bool bulk)
        {
            var peer = new SimulatorFixture();
            var clock = new ManualClock();
            var assetId = Guid.NewGuid();
            var inventoryAvailable = false;
            var delayedReadback = outcome == "delayed";
            var readbackPending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == ManagementItemPath(s_managementSpecial) || path == ManagementItemPath(s_managementLink))
                {
                    var id = path == ManagementItemPath(s_managementSpecial) ? s_managementSpecial : s_managementLink;
                    using var note = NotecardItem(id, s_managementFolder, GridFixture.Agent, 0x7FFFFFFF, outcome == "opaque-asset" ? Guid.Empty : assetId);
                    return GridFixture.Ok((await note.Content.ReadAsStringAsync(token)).Replace("notecard", "object")
                        .Replace("<key>owner_id</key>", $"<key>creator_id</key><uuid>{GridFixture.Agent:D}</uuid><key>owner_id</key>"));
                }
                using var folder = ManagementOrdinaryFolder(request);
                var xml = await folder.Content.ReadAsStringAsync(token);
                if (inventoryAvailable == true && path == ManagementFolderPath(s_managementFolder))
                {
                    if (delayedReadback == true)
                    {
                        delayedReadback = false;
                        readbackPending.TrySetResult();
                        return GridFixture.Ok(xml);
                    }
                    var ids = outcome == "ambiguous" ? new[] { s_managementSpecial, s_managementLink } : [s_managementSpecial];
                    var items = string.Concat(ids.Select(id => $"""
                        <key>{id:D}</key><map><key>item_id</key><uuid>{id:D}</uuid><key>parent_id</key><uuid>{s_managementFolder:D}</uuid>
                        <key>name</key><string>Fixture</string><key>desc</key><string>Description</string><key>type</key><string>object</string></map>
                        """));
                    xml = xml.Replace("<key>items</key><map/>", $"<key>items</key><map>{items}</map>");
                }
                return GridFixture.Ok(xml);
            }, async (client, token) =>
            {
                using var events = client.Subscribe<ObjectChangedEvent>();
                using var completed = client.Subscribe<ObjectInventoryCopyCreatedEvent>();
                using var derezAcks = client.Subscribe<ObjectDeRezAcknowledgedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var derezAckReader = derezAcks.ReadAllAsync(token).GetAsyncEnumerator(token);
                peer.Send(MessageId.ObjectUpdate, 110, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.CanCopy));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var copying = client.Objects.TakeCopyAsync(s_objectId, s_managementFolder, cancellation.Token);
                await peer.ExpectAsync(MessageId.ObjectSelect, token);
                peer.Send(MessageId.ObjectProperties, 111, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Fixture"));
                await peer.ExpectAsync(MessageId.RequestMultipleObjects, token);
                peer.Send(MessageId.ObjectUpdate, 112, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.CanCopy));
                var request = await peer.ExpectAsync(MessageId.DeRezObject, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(88, request.Body.Length);
                Assert.Equal(Guid.Empty, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(1, request.Body[48]);
                Assert.Equal(s_managementFolder, new Guid(request.Body.AsSpan(49, 16), bigEndian: true));
                var transaction = new Guid(request.Body.AsSpan(65, 16), bigEndian: true);
                Assert.NotEqual(Guid.Empty, transaction);
                Assert.Equal(new byte[] { 1, 0, 1 }, request.Body.AsSpan(81, 3).ToArray());
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(84)));
                peer.Ack(113, request.Sequence);
                var ack = new byte[17];
                transaction.TryWriteBytes(ack, bigEndian: true, out _);
                ack[16] = outcome == "reject" ? (byte)0 : (byte)1;
                peer.Send(MessageId.DeRezAck, 114, ack);
                peer.Send(MessageId.StartPingCheck, 115, [42, 0, 0, 0, 0], PacketFlags.None);
                await peer.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.Equal(new ObjectDeRezAcknowledgedEvent(transaction, outcome != "reject"),
                    await ExpectEventAsync<ObjectDeRezAcknowledgedEvent>(derezAckReader, _ => true));
                if (outcome == "reject")
                {
                    Assert.Equal("ObjectInventoryCopyRejected", (await Assert.ThrowsAsync<ObjectException>(() => copying)).Code);
                    return;
                }
                Assert.False(copying.IsCompleted);
                if (outcome == "timeout")
                {
                    // The 20 s write timeout is armed after the DeRezObject send returns, which can lag the peer
                    // receiving it under load; advancing before it exists would leave the copy waiting forever.
                    while (clock.HasOneShotTimer(TimeSpan.FromSeconds(20)) == false)
                    {
                        token.ThrowIfCancellationRequested();
                        await Task.Yield();
                    }
                    clock.Advance(TimeSpan.FromSeconds(21));
                    Assert.Equal("ObjectInventoryCopyTimeoutInspectDestination", (await Assert.ThrowsAsync<ObjectException>(() => copying)).Code);
                    return;
                }
                if (outcome == "cancel")
                {
                    cancellation.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copying);
                    return;
                }

                var kind = bulk == true ? MessageId.BulkUpdateInventory : MessageId.UpdateCreateInventoryItem;
                var body = InventoryCopyCallback(0, bulk);
                Guid.NewGuid().TryWriteBytes(body.AsSpan(bulk == true ? 16 : 17), bigEndian: true, out _);
                s_managementRoot.TryWriteBytes(body.AsSpan(bulk == true ? 54 : 50), bigEndian: true, out _);
                peer.Send(kind, 116, body);
                peer.Send(MessageId.StartPingCheck, 117, [43, 0, 0, 0, 0], PacketFlags.None);
                await peer.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.False(copying.IsCompleted);
                var responseTransaction = outcome == "uncorrelated" ? Guid.Empty : transaction;
                responseTransaction.TryWriteBytes(body.AsSpan(bulk == true ? 16 : 17), bigEndian: true, out _);
                s_managementFolder.TryWriteBytes(body.AsSpan(bulk == true ? 54 : 50), bigEndian: true, out _);
                inventoryAvailable = true;
                peer.Send(kind, 118, body[..^1]);
                peer.Send(kind, 119, body);
                if (outcome == "delayed")
                {
                    await readbackPending.Task.WaitAsync(token);
                    while (clock.HasOneShotTimer(TimeSpan.FromMilliseconds(250)) == false)
                    {
                        token.ThrowIfCancellationRequested();
                        await Task.Yield();
                    }
                    clock.Advance(TimeSpan.FromMilliseconds(250));
                }
                if (outcome == "ambiguous")
                {
                    Assert.Equal("ObjectInventoryCopyAmbiguousInspectDestination", (await Assert.ThrowsAsync<ObjectException>(() => copying)).Code);
                    return;
                }
                await peer.ExpectAsync(MessageId.RequestMultipleObjects, token);
                peer.Send(MessageId.ObjectUpdate, 120, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.CanCopy));
                var item = await copying.WaitAsync(token);
                Assert.Equal(s_managementSpecial, item.Id);
                await using var results = completed.ReadAllAsync(token).GetAsyncEnumerator(token);
                Assert.Equal(new ObjectInventoryCopyCreatedEvent(s_objectId, transaction, item.Id, s_managementFolder, outcome == "opaque-asset" ? null : assetId, responseTransaction == transaction),
                    await ExpectEventAsync<ObjectInventoryCopyCreatedEvent>(results, _ => true));
            }, peer, time: clock);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ObjectTakeCopyAdmitsAnotherOwnersTransferableCopyableRoot(bool transfer)
        {
            var peer = new SimulatorFixture();
            var owner = Guid.Parse("ffff1111-2222-3333-4444-555555555555");
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(ManagementOrdinaryFolder(request)), async (client, token) =>
            {
                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                peer.Send(MessageId.ObjectUpdate, 110, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.CanCopy));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var copying = client.Objects.TakeCopyAsync(s_objectId, s_managementFolder, token);
                await peer.ExpectAsync(MessageId.ObjectSelect, token);
                peer.Send(MessageId.ObjectProperties, 111,
                    ObjectPropertiesBody(s_objectId, owner, "Fixture", ownerMask: transfer ? (uint)ObjectPermissionBits.Transfer : 0));
                await peer.ExpectAsync(MessageId.RequestMultipleObjects, token);
                peer.Send(MessageId.ObjectUpdate, 112, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.CanCopy));
                if (transfer == false)
                {
                    Assert.Equal("OwnedCopyableWorldRootRequired", (await Assert.ThrowsAsync<ObjectException>(() => copying)).Code);
                    peer.Send(MessageId.StartPingCheck, 113, [42, 0, 0, 0, 0], PacketFlags.None);
                    await peer.ExpectAsync(MessageId.CompletePingCheck, token);
                    Assert.Null(await peer.TryExpectAsync(MessageId.DeRezObject, TimeSpan.FromMilliseconds(200), token));
                    return;
                }

                var request = await peer.ExpectAsync(MessageId.DeRezObject, token);
                Assert.Equal(1, request.Body[48]);
                var transaction = new Guid(request.Body.AsSpan(65, 16), bigEndian: true);
                var ack = new byte[17];
                transaction.TryWriteBytes(ack, bigEndian: true, out _);
                peer.Send(MessageId.DeRezAck, 114, ack, PacketFlags.Reliable);
                Assert.Equal("ObjectInventoryCopyRejected", (await Assert.ThrowsAsync<ObjectException>(() => copying)).Code);
            }, peer);
        }

        [Fact]
        public async Task ObjectTakeCopyRejectsNoCopyRootBeforeDerez()
        {
            var peer = new SimulatorFixture();
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(ManagementOrdinaryFolder(request)), async (client, token) =>
            {
                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                peer.Send(MessageId.ObjectUpdate, 110, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var copying = client.Objects.TakeCopyAsync(s_objectId, s_managementFolder, token);
                await peer.ExpectAsync(MessageId.ObjectSelect, token);
                peer.Send(MessageId.ObjectProperties, 111, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Fixture"));
                await peer.ExpectAsync(MessageId.RequestMultipleObjects, token);
                peer.Send(MessageId.ObjectUpdate, 112, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                Assert.Equal("OwnedCopyableWorldRootRequired", (await Assert.ThrowsAsync<ObjectException>(() => copying)).Code);
            }, peer);
        }

        [Theory]
        [InlineData("valid")]
        [InlineData("conflicting")]
        [InlineData("malformed")]
        public async Task InventoryMetadataDecodesViewerShadowAssetIdsAndRejectsInvalidAlternatives(string variant)
        {
            var assetId = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");
            var encodedId = Guid.Parse("3c007c62-40a1-344b-173f-32143ddea9cf");
            await WithInventoryManagementClientAsync(async (_, token) =>
            {
                using var note = NotecardItem(s_managementItem, s_managementFolder, GridFixture.Agent, 0x7FFFFFFF, encodedId);
                var xml = (await note.Content.ReadAsStringAsync(token)).Replace("<key>asset_id</key>", "<key>shadow_id</key>");
                if (variant == "conflicting")
                {
                    xml = xml.Replace("<key>shadow_id</key>", $"<key>asset_id</key><uuid>{Guid.Empty:D}</uuid><key>shadow_id</key>");
                }
                if (variant == "malformed")
                {
                    xml = xml.Replace($"<uuid>{encodedId:D}</uuid>", "<string>invalid</string>");
                }
                return GridFixture.Ok(xml);
            }, async (client, token) =>
            {
                if (variant == "valid")
                {
                    Assert.Equal(assetId, (await client.Inventory.FetchItemDetailsAsync(s_managementItem, cancellationToken: token)).AssetId);
                    return;
                }
                var error = await Assert.ThrowsAsync<GridException>(() => client.Inventory.FetchItemDetailsAsync(s_managementItem, cancellationToken: token));
                Assert.Equal(GridErrorCode.InvalidCapabilityResponse, error.Code);
            });
        }
    }
}
