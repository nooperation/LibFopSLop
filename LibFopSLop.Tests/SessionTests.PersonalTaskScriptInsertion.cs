using System.Buffers.Binary;
using System.Numerics;
using System.Threading.Channels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task PersonalScriptInsertionRequiresRuntimeReplyCapabilityBeforeMutation()
        {
            await WithInventoryManagementClientAsync((_, _) => throw new InvalidOperationException("No inventory request should be sent."), async (client, token) =>
            {
                var error = await Assert.ThrowsAsync<GridException>(() => client.Objects.InsertScriptAsync(s_objectId, s_managementItem, cancellationToken: token));
                Assert.Equal(GridErrorCode.CapabilityNotGranted, error.Code);
            });
        }

        [Theory]
        [InlineData(0x8000 | 0x2000, false)]
        [InlineData(0x4000 | 0x2000, true)]
        [InlineData(0x2000, true)]
        public async Task AScriptOneMayNotReadIsInsertedAndConfirmedByTheContents(int ownerMask, bool moves)
        {
            var peer = new SimulatorFixture();
            var sourceId = new Guid("12340000-0000-0000-0000-000000000001");
            var reads = 0;
            var personal = TaskMetadataItemXml().Replace(s_objectId.ToString("D"), s_managementFolder.ToString("D"))
                .Replace(GridFixture.Session.ToString("D"), Guid.Empty.ToString("D"))
                .Replace("<binary>/////w==</binary>", $"<integer>{ownerMask}</integer>");
            var inserted = personal.Replace(s_managementFolder.ToString("D"), s_objectId.ToString("D")).Replace(sourceId.ToString("D"), s_managementSpecial.ToString("D"));
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/queue")
                {
                    await Task.Delay(Timeout.Infinite, token);
                }

                if (path == "/task-inventory")
                {
                    var there = Interlocked.Increment(ref reads) > 1;
                    return GridFixture.Ok($"<llsd><map><key>inventory_serial</key><integer>{(there ? 2 : 1)}</integer><key>contents</key><array>{(there ? inserted : "")}</array></map></llsd>");
                }

                return path == ManagementItemPath(sourceId) ? GridFixture.Ok("<llsd>" + personal + "</llsd>") : ManagementOrdinaryFolder(request);
            }, async (client, token) =>
            {
                var incoming = 110u;
                using var changes = client.Subscribe<ObjectChangedEvent>();
                using var all = client.Subscribe<ClientEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                var position = new Vector3(120, 130, 25);
                peer.Send(MessageId.ObjectUpdate, incoming++, ObjectFull(43, s_objectId, position, ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var inserting = client.Objects.InsertScriptAsync(s_objectId, sourceId, running: true, token);
                await peer.ExpectAsync(MessageId.ObjectSelect, token);
                peer.Send(MessageId.ObjectProperties, incoming++, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await peer.ExpectAsync(MessageId.RequestMultipleObjects, token);
                peer.Send(MessageId.ObjectUpdate, incoming++, ObjectFull(47, s_objectId, position, ObjectFlags.None));
                var packet = await peer.ExpectAsync(MessageId.RezScript, token);
                Assert.Equal(1, packet.Body[52]);
                peer.Ack(incoming++, packet.Sequence);

                var result = await inserting.WaitAsync(token);
                Assert.Equal(s_managementSpecial, result.Item.Details.Item.Id);
                Assert.Null(result.State);
                var removed = false;
                await foreach (var change in all.ReadAllAsync(token))
                {
                    removed |= change is InventoryItemRemovedEvent gone && gone.ItemId == sourceId;
                    if (change is ObjectScriptInsertedEvent)
                    {
                        break;
                    }
                }

                Assert.Equal(moves, removed);
            }, peer, eventQueue: true, taskInventory: true);
        }

        [Theory]
        [InlineData("success", false)]
        [InlineData("success", true)]
        [InlineData("no-copy", false)]
        [InlineData("timeout", false)]
        [InlineData("cancel", false)]
        [InlineData("ambiguous", false)]
        [InlineData("metadata", false)]
        [InlineData("normalized", false)]
        [InlineData("last-owner", false)]
        [InlineData("source-change", false)]
        [InlineData("task-source", false)]
        [InlineData("runtime", true)]
        public async Task PersonalScriptInsertionRequiresTaskSourceRuntimeAndRetainedPersonalOriginal(string outcome, bool running)
        {
            var peer = new SimulatorFixture();
            var clock = new ManualClock();
            var sourceId = new Guid("12340000-0000-0000-0000-000000000001");
            var polls = Channel.CreateUnbounded<TaskCompletionSource<HttpResponseMessage>>();
            var readback = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reads = 0;
            var personal = TaskMetadataItemXml().Replace(s_objectId.ToString("D"), s_managementFolder.ToString("D"))
                .Replace(GridFixture.Session.ToString("D"), Guid.Empty.ToString("D"));
            if (outcome == "no-copy")
            {
                personal = personal.Replace("<binary>/////w==</binary>", "<integer>16384</integer>");
            }
            var inserted = TaskMetadataItemXml().Replace(sourceId.ToString("D"), s_managementSpecial.ToString("D"))
                .Replace(GridFixture.Session.ToString("D"), Guid.Empty.ToString("D"));
            if (outcome == "metadata")
            {
                inserted = inserted.Replace("<key>next_owner_mask</key><integer>57344</integer>", "<key>next_owner_mask</key><integer>0</integer>");
            }
            if (outcome is "normalized" or "last-owner")
            {
                var lastOwner = outcome == "normalized" ? GridFixture.Agent : GridFixture.Session;
                inserted = inserted.Replace("<key>creator_id</key>", $"<key>last_owner_id</key><uuid>{lastOwner:D}</uuid><key>creator_id</key>")
                    .Replace("<key>created_at</key><integer>123</integer>", "<key>created_at</key><integer>456</integer>");
            }
            var contents = inserted;
            if (outcome == "ambiguous")
            {
                contents += inserted.Replace(s_managementSpecial.ToString("D"), s_managementLink.ToString("D"));
            }
            var inventoryXml = $"<llsd><map><key>inventory_serial</key><integer>2</integer><key>contents</key><array>{contents}</array></map></llsd>";
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/queue")
                {
                    var poll = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                    await polls.Writer.WriteAsync(poll, token);
                    return await poll.Task.WaitAsync(token);
                }
                if (path == "/task-inventory")
                {
                    if (++reads == 1)
                    {
                        return GridFixture.Ok("<llsd><map><key>inventory_serial</key><integer>1</integer><key>contents</key><array/></map></llsd>");
                    }
                    if (reads == 2)
                    {
                        waiting.TrySetResult();
                        return await readback.Task.WaitAsync(token);
                    }
                    return GridFixture.Ok(inventoryXml);
                }
                if (path == ManagementItemPath(sourceId))
                {
                    return GridFixture.Ok("<llsd>" + personal + "</llsd>");
                }
                return ManagementOrdinaryFolder(request);
            }, async (client, token) =>
            {
                var incoming = 110u;
                using var changes = client.Subscribe<ObjectChangedEvent>();
                using var events = client.Subscribe<ObjectScriptInsertedEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                var position = new Vector3(120, 130, 25);
                peer.Send(MessageId.ObjectUpdate, incoming++, ObjectFull(43, s_objectId, position, ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var inserting = client.Objects.InsertScriptAsync(s_objectId, sourceId, running, cancellation.Token);
                await peer.ExpectAsync(MessageId.ObjectSelect, token);
                peer.Send(MessageId.ObjectProperties, incoming++, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                if (outcome == "no-copy")
                {
                    Assert.Equal("OwnedPersonalScriptRequired", (await Assert.ThrowsAsync<InvalidOperationException>(() => inserting)).Message);
                    return;
                }
                await ReplySourceAsync(Guid.Empty, "test");
                await peer.ExpectAsync(MessageId.RequestMultipleObjects, token);
                peer.Send(MessageId.ObjectUpdate, incoming++, ObjectFull(47, s_objectId, position, ObjectFlags.None));
                var packet = await peer.ExpectAsync(MessageId.RezScript, token);
                Assert.True((packet.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(47u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(48)));
                Assert.Equal(running == true ? 1 : 0, packet.Body[52]);
                Assert.Equal(sourceId, new Guid(packet.Body.AsSpan(53, 16), bigEndian: true));
                Assert.Equal(s_objectId, new Guid(packet.Body.AsSpan(69, 16), bigEndian: true));
                Assert.Equal(57344u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(149)));
                Assert.Equal(Guid.Empty, new Guid(packet.Body.AsSpan(154, 16), bigEndian: true));
                Assert.Equal(0, packet.Body[^1]);
                peer.Ack(incoming++, packet.Sequence);
                await waiting.Task.WaitAsync(token);
                Assert.False(inserting.IsCompleted);
                if (outcome == "cancel")
                {
                    cancellation.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => inserting);
                    return;
                }
                if (outcome == "timeout")
                {
                    clock.Advance(TimeSpan.FromSeconds(21));
                    Assert.Equal("PersonalScriptInsertionTimeoutInspectContents", (await Assert.ThrowsAsync<ObjectException>(() => inserting)).Code);
                    return;
                }
                readback.SetResult(GridFixture.Ok(inventoryXml));
                if (outcome is "ambiguous" or "metadata" or "last-owner")
                {
                    var expected = outcome == "ambiguous" ? "PersonalScriptInsertionAmbiguousInspectContents" : "PersonalScriptInsertionMetadataMismatch";
                    Assert.Equal(expected, (await Assert.ThrowsAsync<ObjectException>(() => inserting)).Code);
                    return;
                }
                await peer.ExpectAsync(MessageId.GetScriptRunning, token);
                var flag = running == true && outcome != "runtime" ? "<boolean>true</boolean>" : "<boolean>false</boolean>";
                var reply = ScriptStateReplyXml(s_managementSpecial, flag);
                (await polls.Reader.ReadAsync(token)).SetResult(GridFixture.Ok($"<llsd><map><key>id</key><integer>1</integer><key>events</key><array>{reply}</array></map></llsd>"));
                if (outcome == "runtime")
                {
                    while (clock.HasOneShotTimer(TimeSpan.FromMilliseconds(200)) == false)
                    {
                        token.ThrowIfCancellationRequested();
                        await Task.Yield();
                    }
                    clock.Advance(TimeSpan.FromSeconds(21));
                    Assert.Equal("PersonalScriptInsertionTimeoutInspectContents", (await Assert.ThrowsAsync<ObjectException>(() => inserting)).Code);
                    return;
                }
                await peer.ExpectAsync(MessageId.ObjectSelect, token);
                peer.Send(MessageId.ObjectProperties, incoming++, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                await ReplySourceAsync(s_objectId, outcome == "task-source" ? "edit" : "test");
                await ReplySourceAsync(Guid.Empty, outcome == "source-change" ? "edit" : "test");
                if (outcome is "task-source" or "source-change")
                {
                    var expected = outcome == "task-source" ? "PersonalScriptInsertionTaskSourceMismatch" : "PersonalScriptInsertionSourceRetentionUnconfirmed";
                    Assert.Equal(expected, (await Assert.ThrowsAsync<ObjectException>(() => inserting)).Code);
                    return;
                }
                await peer.ExpectAsync(MessageId.RequestMultipleObjects, token);
                peer.Send(MessageId.ObjectUpdate, incoming++, ObjectFull(47, s_objectId, position, ObjectFlags.None));
                var result = await inserting.WaitAsync(token);
                Assert.Equal((sourceId, s_managementSpecial, GridFixture.Session, running), (result.SourceItemId, result.Item.Details.Item.Id, result.AssetId, result.State.Running));
                await using var receipts = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                Assert.True(await receipts.MoveNextAsync());
                Assert.Equal(result, receipts.Current.Result);

                async Task ReplySourceAsync(Guid objectId, string text)
                {
                    var transfer = await peer.ExpectAsync(MessageId.TransferRequest, token);
                    Assert.True(SimMessages.TryReadInventoryAssetParameters(transfer.Body.AsSpan(30), out var parameters));
                    Assert.Equal(objectId, parameters.ObjectId);
                    Assert.Equal(objectId == Guid.Empty ? sourceId : s_managementSpecial, parameters.ItemId);
                    Assert.Equal(10, parameters.AssetType);
                    Assert.Equal(GridFixture.Agent, parameters.OwnerId);
                    var id = new Guid(transfer.Body.AsSpan(0, 16), bigEndian: true);
                    var resolved = parameters with { AssetId = GridFixture.Session };
                    peer.Send(MessageId.TransferInfo, incoming++, TransferFixture.Info(id, 4, resolved).Body);
                    peer.Send(MessageId.TransferPacket, incoming++, TransferFixture.Data(id, 0, 1, text).Body);
                }
            }, peer, time: clock, eventQueue: true, taskInventory: true);
        }
    }
}
