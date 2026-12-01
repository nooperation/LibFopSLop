using System.Buffers.Binary;
using System.Threading.Channels;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task LibraryWearLinksAndAttachesTheNewPersonalItem()
        {
            var peer = new SimulatorFixture();
            var bodyParts = RequiredBodyParts();
            var attachment = new OutfitEntry(s_managementSpecial, "Fixture", "Description", InventoryAis.Object, null);
            var linkIds = bodyParts.Append(attachment).ToDictionary(entry => entry.TargetId, _ => Guid.NewGuid());
            var written = false;
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == $"/library/item/{s_managementItem:D}")
                {
                    Assert.Equal(HttpMethod.Get, request.Method);
                    return LifecycleItem(s_managementItem, s_managementRoot, GridFixture.Session);
                }

                if (path == ManagementItemPath(s_managementSpecial))
                {
                    Assert.Equal(HttpMethod.Get, request.Method);
                    return LifecycleItem(s_managementSpecial, s_managementFolder, GridFixture.Agent);
                }

                if (path == "/ais/category/current/links")
                {
                    Assert.Equal(HttpMethod.Get, request.Method);
                    var entries = written ? bodyParts.Append(attachment) : bodyParts;
                    return GridFixture.Ok(EditingOutfitSnapshot(entries, linkIds, written ? 2 : 1));
                }

                if (path == $"/ais/category/{s_cof:D}/links")
                {
                    Assert.Equal(HttpMethod.Put, request.Method);
                    var payload = XElement.Parse(await request.Content!.ReadAsStringAsync(token));
                    var targets = payload.Descendants("uuid").Select(node => Guid.Parse(node.Value)).ToArray();
                    Assert.Equal(bodyParts.Append(attachment).Select(entry => entry.TargetId), targets);
                    Assert.DoesNotContain(s_managementItem, targets);
                    written = true;
                    return GridFixture.Ok("<llsd><map/></llsd>");
                }

                return ManagementOrdinaryFolder(request);
            }, async (client, token) =>
            {
                var wearing = client.Appearance.WearLibraryItemAsync(s_managementItem, s_managementFolder, token);
                var copy = await peer.ExpectAsync(MessageId.CopyInventoryItem, token);
                var callback = BinaryPrimitives.ReadUInt32LittleEndian(copy.Body.AsSpan(33));
                peer.Ack(110, copy.Sequence);
                peer.Send(MessageId.BulkUpdateInventory, 111, InventoryCopyCallback(callback, bulk: true));

                var (item, outfit) = await wearing.WaitAsync(token);
                Assert.Equal(s_managementSpecial, item.Id);
                Assert.True(outfit.LinksChanged);
                Assert.Equal(1, outfit.SimulatorRequestsQueued);
                Assert.Contains(outfit.CurrentOutfit.Links, link => link.TargetId == item.Id);
                var rez = await peer.ExpectAsync(MessageId.RezMultipleAttachmentsFromInv, token);
                Assert.Equal(item.Id, new Guid(rez.Body.AsSpan(51, 16), bigEndian: true));
                Assert.Equal(GridFixture.Agent, new Guid(rez.Body.AsSpan(67, 16), bigEndian: true));
            }, peer, time: TimeProvider.System);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task LibraryCopyRequiresMatchingSimulatorCallbackAndReadsBackNewPersonalItem(bool bulk, bool eventQueue)
        {
            var peer = new SimulatorFixture();
            var source = $"/library/item/{s_managementItem:D}";
            var serverCopyRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var updates = Channel.CreateUnbounded<string>();
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/queue")
                {
                    Assert.Equal(HttpMethod.Post, request.Method);
                    return GridFixture.Ok(await updates.Reader.ReadAsync(token));
                }

                Assert.Equal(HttpMethod.Get, request.Method);
                if (path == source)
                {
                    return LifecycleItem(s_managementItem, s_managementRoot, GridFixture.Session);
                }

                if (path == ManagementItemPath(s_managementSpecial))
                {
                    serverCopyRead.TrySetResult();
                    return LifecycleItem(s_managementSpecial, s_managementFolder, GridFixture.Agent);
                }

                return ManagementOrdinaryFolder(request);
            }, async (client, token) =>
            {
                var details = await client.Inventory.FetchItemDetailsAsync(s_managementItem, InventorySource.Library, token);
                Assert.Equal(GridFixture.Session, details.OwnerId);
                Assert.Equal(uint.MaxValue, details.BaseMask);
                Assert.Equal("object", details.AssetTypeName);

                var copying = client.Inventory.CopyItemAsync(s_managementItem, s_managementFolder, InventorySource.Library, token);
                var request = await peer.ExpectAsync(MessageId.CopyInventoryItem, token);
                Assert.Equal(86, request.Body.Length);
                Assert.Equal(PacketFlags.Reliable | PacketFlags.ZeroCoded, request.Flags & (PacketFlags.Reliable | PacketFlags.ZeroCoded));
                Assert.Equal(1, request.Body[32]);
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(37, 16), bigEndian: true));
                Assert.Equal(s_managementItem, new Guid(request.Body.AsSpan(53, 16), bigEndian: true));
                Assert.Equal(s_managementFolder, new Guid(request.Body.AsSpan(69, 16), bigEndian: true));
                var callback = BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(33));
                Assert.NotEqual(0u, callback);
                peer.Ack(110, request.Sequence);
                var kind = bulk ? MessageId.BulkUpdateInventory : MessageId.UpdateCreateInventoryItem;
                peer.Send(kind, 111, InventoryCopyCallback(callback + 1, bulk));
                peer.Send(kind, 112, InventoryCopyCallback(callback, bulk)[..^1]);
                peer.Send(MessageId.StartPingCheck, 113, [42, 0, 0, 0, 0], PacketFlags.None);
                await peer.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.False(serverCopyRead.Task.IsCompleted);
                Assert.False(copying.IsCompleted);

                if (eventQueue == true)
                {
                    await updates.Writer.WriteAsync(InventoryCopyEvent(callback), token);
                }
                else
                {
                    peer.Send(kind, 114, InventoryCopyCallback(callback, bulk));
                }

                var copy = await copying.WaitAsync(token);
                Assert.Equal((s_managementSpecial, s_managementFolder), (copy.Id, copy.ParentId));
                Assert.True(serverCopyRead.Task.IsCompletedSuccessfully);
            }, peer, time: TimeProvider.System, eventQueue: eventQueue);
        }

        [Fact]
        public async Task TrashAndRestoreReadBackParentAndPurgeUsesVerifiedTrashChildrenRoute()
        {
            var peer = new SimulatorFixture();
            var login = new LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode, GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed)
            {
                Inventory = new LoginInventory(s_managementRoot, [new LoginInventoryFolder(s_managementSpecial, s_managementRoot, "Localized", 14, 1)]),
            };
            var itemReads = 0;
            var trashed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var restored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var purged = false;
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (request.Method == HttpMethod.Delete)
                {
                    Assert.Equal(ManagementFolderPath(s_managementSpecial), path);
                    Assert.Empty(request.RequestUri.Query);
                    purged = true;
                    return GridFixture.Ok("<llsd><map/></llsd>");
                }

                Assert.Equal(HttpMethod.Get, request.Method);
                if (path == ManagementItemPath(s_managementItem))
                {
                    var read = Interlocked.Increment(ref itemReads);
                    if (read == 2)
                    {
                        await trashed.Task.WaitAsync(token);
                    }
                    if (read == 4)
                    {
                        await restored.Task.WaitAsync(token);
                    }

                    var parent = read is 2 or 3 ? s_managementSpecial : s_managementFolder;
                    return LifecycleItem(s_managementItem, parent, GridFixture.Agent);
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
                var moving = client.Inventory.TrashItemAsync(s_managementItem, token);
                var intoTrash = await peer.ExpectAsync(MessageId.MoveInventoryItem, token);
                Assert.Equal((byte)1, intoTrash.Body[32]);
                Assert.Equal(s_managementSpecial, new Guid(intoTrash.Body.AsSpan(50, 16), bigEndian: true));
                trashed.SetResult();
                peer.Ack(110, intoTrash.Sequence);
                Assert.Equal(s_managementSpecial, (await moving.WaitAsync(token)).ParentId);

                var restoring = client.Inventory.MoveItemAsync(s_managementItem, s_managementFolder, token);
                var outOfTrash = await peer.ExpectAsync(MessageId.MoveInventoryItem, token);
                Assert.Equal((byte)0, outOfTrash.Body[32]);
                Assert.Equal(s_managementFolder, new Guid(outOfTrash.Body.AsSpan(50, 16), bigEndian: true));
                restored.SetResult();
                peer.Ack(111, outOfTrash.Sequence);
                Assert.Equal(s_managementFolder, (await restoring.WaitAsync(token)).ParentId);

                await client.Inventory.PurgeTrashAsync(token);
                Assert.True(purged);
            }, peer, login, TimeProvider.System);
        }

        private static HttpResponseMessage LifecycleItem(Guid id, Guid parent, Guid owner)
        {
            return GridFixture.Ok($"""
            <llsd><map><key>item_id</key><uuid>{id:D}</uuid><key>parent_id</key><uuid>{parent:D}</uuid>
            <key>name</key><string>Fixture</string><key>desc</key><string>Description</string>
            <key>type</key><string>object</string><key>inv_type</key><string>object</string>
            <key>flags</key><integer>0</integer><key>permissions</key><map>
                <key>owner_id</key><uuid>{owner:D}</uuid><key>base_mask</key><integer>4294967295</integer>
                <key>group_mask</key><integer>0</integer><key>everyone_mask</key><integer>0</integer><key>next_owner_mask</key><integer>57344</integer>
            </map>
            </map></llsd>
            """);
        }

        private static byte[] InventoryCopyCallback(uint callback, bool bulk, Guid? itemId = null, sbyte inventoryType = 0,
            Guid? transactionId = null)
        {
            var body = new byte[176];
            GridFixture.Agent.TryWriteBytes(body, bigEndian: true, out _);
            if (bulk == false)
            {
                body[16] = 1; // SimApproved
            }
            if (transactionId is { } transaction)
            {
                transaction.TryWriteBytes(body.AsSpan(bulk ? 16 : 17), bigEndian: true, out _);
            }
            else if (bulk == true)
            {
                body[16] = 1; // A non-null transaction id for the bulk rows.
            }
            body[33] = 1;
            (itemId ?? s_managementSpecial).TryWriteBytes(body.AsSpan(34), bigEndian: true, out _);
            s_managementFolder.TryWriteBytes(body.AsSpan(bulk ? 54 : 50), bigEndian: true, out _);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(bulk ? 50 : 66), callback);
            body[156] = unchecked((byte)inventoryType);
            return body;
        }

        private static string InventoryCopyEvent(uint callback)
        {
            Span<byte> binary = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(binary, callback);
            return $"""
                <llsd><map><key>id</key><integer>1</integer><key>events</key><array><map>
                    <key>message</key><string>BulkUpdateInventory</string><key>body</key><map>
                        <key>AgentData</key><array><map><key>AgentID</key><uuid>{GridFixture.Agent:D}</uuid></map></array>
                        <key>ItemData</key><array><map>
                            <key>ItemID</key><uuid>{s_managementSpecial:D}</uuid><key>FolderID</key><uuid>{s_managementFolder:D}</uuid>
                            <key>CallbackID</key><binary encoding="base64">{Convert.ToBase64String(binary)}</binary>
                        </map></array>
                    </map>
                </map></array></map></llsd>
                """;
        }
    }
}
