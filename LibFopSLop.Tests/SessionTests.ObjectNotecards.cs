using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        private static readonly Guid s_notecardSource = new("12340000-0000-0000-0000-0000000000a1");
        private static readonly Guid s_notecardTask = new("12340000-0000-0000-0000-0000000000a2");
        private static readonly Guid s_notecardDuplicate = new("12340000-0000-0000-0000-0000000000a3");

        [Theory]
        [InlineData("success")]
        [InlineData("copy-only")]
        [InlineData("normalized")]
        [InlineData("no-copy")]
        [InlineData("non-canonical")]
        [InlineData("embedded")]
        [InlineData("already")]
        [InlineData("not-root")]
        [InlineData("cancel")]
        [InlineData("timeout")]
        [InlineData("ambiguous")]
        [InlineData("metadata")]
        [InlineData("last-owner")]
        [InlineData("task-asset")]
        [InlineData("task-bytes")]
        [InlineData("personal-bytes")]
        public async Task TaskNotecardInsertionRequiresReliableUpdateTaskInventoryExactAssetsAndRetainedOriginal(string outcome)
        {
            var peer = new SimulatorFixture();
            var clock = new ManualClock();
            var text = "LibFopSLop task note\nexact \u20ac bytes";
            var content = NotecardCodec.Encode(text);
            var sourceBytes = outcome == "embedded"
                ? Encoding.UTF8.GetBytes(NotecardCodecTests.EmbeddedNotecard(text))
                : content;
            var taskBytes = outcome == "task-bytes" ? NotecardCodec.Encode(text + "\nchanged") : content;
            var retainedBytes = outcome == "personal-bytes" ? NotecardCodec.Encode(text + "\nchanged") : content;
            var personalAsset = Guid.NewGuid();
            var alternateAsset = Guid.NewGuid();
            var personalMask = outcome switch
            {
                "no-copy" => (uint)ObjectPermissionBits.Modify,
                "copy-only" => (uint)ObjectPermissionBits.Copy,
                _ => 0x7fffffffu,
            };
            var personalName = outcome == "non-canonical" ? "Fixture |" : "Fixture";
            var personal = NotecardItemMap(s_notecardSource, s_managementFolder, personalAsset, personalMask, name: personalName);
            var lastOwner = outcome switch
            {
                "normalized" => GridFixture.Agent,
                "last-owner" => GridFixture.Session,
                _ => (Guid?)null,
            };
            var taskItem = NotecardItemMap(
                s_notecardTask,
                s_objectId,
                personalAsset,
                ownerMask: personalMask,
                nextOwnerMask: outcome == "metadata" ? 0 : 57344,
                creationDate: outcome == "normalized" ? 456 : 123,
                lastOwner: lastOwner);
            var contents = taskItem;
            if (outcome == "ambiguous")
            {
                contents += NotecardItemMap(s_notecardDuplicate, s_objectId, personalAsset);
            }

            var baseline = outcome == "already" ? NotecardItemMap(s_notecardSource, s_objectId, personalAsset) : "";
            var readback = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var awaitingReadback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reads = 0;
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/task-inventory")
                {
                    var count = Interlocked.Increment(ref reads);
                    if (count == 1)
                    {
                        return GridFixture.Ok(NotecardInventoryXml(baseline));
                    }
                    if (count == 2)
                    {
                        awaitingReadback.TrySetResult();
                        return await readback.Task.WaitAsync(token);
                    }
                    return GridFixture.Ok(NotecardInventoryXml(contents));
                }
                if (path == ManagementItemPath(s_notecardSource))
                {
                    return GridFixture.Ok("<llsd>" + personal + "</llsd>");
                }
                return ManagementOrdinaryFolder(request);
            }, async (client, token) =>
            {
                var incoming = 110u;
                using var changes = client.Subscribe<ObjectChangedEvent>();
                using var insertions = client.Subscribe<ObjectNotecardInsertedEvent>();
                await using var changed = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var receipts = insertions.ReadAllAsync(token).GetAsyncEnumerator(token);
                var position = new Vector3(120, 130, 25);
                peer.Send(MessageId.ObjectUpdate, incoming++, ObjectFull(43, s_objectId, position, ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(changed, _ => true);
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var inserting = client.Objects.InsertNotecardAsync(s_objectId, s_notecardSource, cancellation.Token);
                await peer.ExpectAsync(MessageId.ObjectSelect, token);
                peer.Send(MessageId.ObjectProperties, incoming++, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                if (outcome == "no-copy")
                {
                    Assert.Equal("OwnedCopyablePersonalNotecardRequired", (await Assert.ThrowsAsync<InvalidOperationException>(() => inserting)).Message);
                    return;
                }
                if (outcome == "non-canonical")
                {
                    Assert.Equal("PersonalNotecardInsertionMetadataUnsupported", (await Assert.ThrowsAsync<ObjectException>(() => inserting)).Code);
                    return;
                }
                if (outcome == "already")
                {
                    Assert.Equal("PersonalNotecardAlreadyInTaskInventory", (await Assert.ThrowsAsync<ObjectException>(() => inserting)).Code);
                    return;
                }

                await ReplyTransferAsync(Guid.Empty, s_notecardSource, personalAsset, sourceBytes, personalAsset);
                if (outcome == "embedded")
                {
                    Assert.Equal("NotecardEmbeddedInventoryUnsupported", (await Assert.ThrowsAsync<NotecardFormatException>(() => inserting)).Code);
                    return;
                }

                await peer.ExpectAsync(MessageId.RequestMultipleObjects, token);
                peer.Send(MessageId.ObjectUpdate, incoming++, ObjectFull(47, s_objectId, position, ObjectFlags.None, parentLocalId: outcome == "not-root" ? 7u : 0u));
                if (outcome == "not-root")
                {
                    Assert.Equal("PersonalNotecardInsertionRequiresWorldRoot", (await Assert.ThrowsAsync<ObjectException>(() => inserting)).Code);
                    return;
                }

                var packet = await peer.ExpectAsync(MessageId.UpdateTaskInventory, token);
                Assert.True((packet.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(47u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(32)));
                Assert.Equal(0, packet.Body[36]);
                Assert.Equal(s_notecardSource, new Guid(packet.Body.AsSpan(37, 16), bigEndian: true));
                Assert.Equal(s_objectId, new Guid(packet.Body.AsSpan(53, 16), bigEndian: true));
                Assert.Equal(GridFixture.Agent, new Guid(packet.Body.AsSpan(69, 16), bigEndian: true));
                Assert.Equal(GridFixture.Agent, new Guid(packet.Body.AsSpan(85, 16), bigEndian: true));
                Assert.Equal(Guid.Empty, new Guid(packet.Body.AsSpan(101, 16), bigEndian: true));
                Assert.Equal(0x7fffffffu, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(117)));
                Assert.Equal(personalMask, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(121)));
                Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(125)));
                Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(129)));
                Assert.Equal(57344u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(133)));
                Assert.Equal(0, packet.Body[137]);
                Assert.Equal(Guid.Empty, new Guid(packet.Body.AsSpan(138, 16), bigEndian: true));
                Assert.Equal(7, packet.Body[154]);
                Assert.Equal(7, packet.Body[155]);
                Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(156)));
                Assert.Equal(0, packet.Body[160]);
                Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(161)));
                var nameLength = CheckTerminatedString(packet.Body.AsSpan(165), "Fixture");
                var descriptionOffset = 165 + nameLength;
                var descriptionLength = CheckTerminatedString(packet.Body.AsSpan(descriptionOffset), "Description");
                var now = checked((int)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                Assert.InRange(BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(descriptionOffset + descriptionLength)), now - 120, now + 120);
                Assert.Equal(195, packet.Body.Length);
                peer.Ack(incoming++, packet.Sequence);
                await awaitingReadback.Task.WaitAsync(token);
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
                    Assert.Equal("PersonalNotecardInsertionTimeoutInspectContents", (await Assert.ThrowsAsync<ObjectException>(() => inserting)).Code);
                    return;
                }

                readback.SetResult(GridFixture.Ok(NotecardInventoryXml(contents)));
                if (outcome is "ambiguous" or "metadata" or "last-owner")
                {
                    var expected = outcome == "ambiguous" ? "PersonalNotecardInsertionAmbiguousInspectContents" : "PersonalNotecardInsertionMetadataMismatch";
                    Assert.Equal(expected, (await Assert.ThrowsAsync<ObjectException>(() => inserting)).Code);
                    return;
                }

                await ReplyTransferAsync(s_objectId, s_notecardTask, personalAsset, taskBytes, outcome == "task-asset" ? alternateAsset : personalAsset);
                if (outcome is "task-asset" or "task-bytes")
                {
                    await ReplyTransferAsync(Guid.Empty, s_notecardSource, personalAsset, content, personalAsset);
                    Assert.Equal("PersonalNotecardInsertionTaskAssetMismatch", (await Assert.ThrowsAsync<ObjectException>(() => inserting)).Code);
                    return;
                }

                await ReplyTransferAsync(Guid.Empty, s_notecardSource, personalAsset, retainedBytes, personalAsset);
                if (outcome == "personal-bytes")
                {
                    Assert.Equal("PersonalNotecardInsertionSourceRetentionUnconfirmed", (await Assert.ThrowsAsync<ObjectException>(() => inserting)).Code);
                    return;
                }

                var refresh = await peer.ExpectAsync(MessageId.RequestMultipleObjects, token);
                Assert.Equal(47u, BinaryPrimitives.ReadUInt32LittleEndian(refresh.Body.AsSpan(34)));
                peer.Send(MessageId.ObjectUpdate, incoming++, ObjectFull(48, s_objectId, position, ObjectFlags.None));
                var insertedItem = await inserting.WaitAsync(token);
                Assert.Equal(
                    (s_notecardTask, s_objectId, 7, 7),
                    (insertedItem.Details.Item.Id, insertedItem.Details.Item.ParentId, insertedItem.Details.Item.AssetType, insertedItem.Details.Item.InventoryType));
                Assert.True(await receipts.MoveNextAsync());
                Assert.Equal(
                    (s_objectId, s_notecardSource, s_notecardTask, personalAsset),
                    (receipts.Current.ObjectId, receipts.Current.SourceItemId, receipts.Current.Item.Details.Item.Id, receipts.Current.AssetId));

                async Task ReplyTransferAsync(Guid objectId, Guid itemId, Guid requestedAsset, byte[] data, Guid resolvedAsset)
                {
                    var transfer = await peer.ExpectAsync(MessageId.TransferRequest, token);
                    Assert.True(SimMessages.TryReadInventoryAssetParameters(transfer.Body.AsSpan(30), out var parameters));
                    Assert.Equal(GridFixture.Agent, parameters.AgentId);
                    Assert.Equal(GridFixture.Session, parameters.SessionId);
                    Assert.Equal(GridFixture.Agent, parameters.OwnerId);
                    Assert.Equal(objectId, parameters.ObjectId);
                    Assert.Equal(itemId, parameters.ItemId);
                    Assert.Equal(requestedAsset, parameters.AssetId);
                    Assert.Equal(7, parameters.AssetType);
                    var id = new Guid(transfer.Body.AsSpan(0, 16), bigEndian: true);
                    peer.Send(MessageId.TransferInfo, incoming++, TransferFixture.Info(id, data.Length, parameters with { AssetId = resolvedAsset }).Body);
                    peer.Send(MessageId.TransferPacket, incoming++, TransferFixture.Data(id, 0, 1, Encoding.UTF8.GetString(data)).Body);
                }
            }, peer, time: clock, taskInventory: true);
        }

        [Theory]
        [InlineData("success")]
        [InlineData("embedded")]
        [InlineData("no-copy")]
        [InlineData("group")]
        [InlineData("script")]
        [InlineData("missing")]
        [InlineData("never-saved")]
        public async Task TaskNotecardReadUsesTaskAuthorizedCopyableNotecardTransfer(string outcome)
        {
            var peer = new SimulatorFixture();
            var text = "Fixture \u20ac\nexact text";
            var content = NotecardCodec.Encode(text);
            var bytes = outcome == "embedded"
                ? Encoding.UTF8.GetBytes(NotecardCodecTests.EmbeddedNotecard(text))
                : content;
            var taskAsset = outcome == "never-saved" ? Guid.Empty : Guid.NewGuid();
            var item = NotecardItemMap(
                s_notecardTask,
                s_objectId,
                taskAsset,
                ownerMask: outcome == "no-copy" ? 0u : 0x7fffffffu,
                groupOwned: outcome == "group",
                assetType: outcome == "script" ? "lsltext" : "notecard",
                inventoryType: outcome == "script" ? "script" : "notecard");
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == "/task-inventory"
                ? GridFixture.Ok(NotecardInventoryXml(outcome == "missing" ? "" : item))
                : ManagementOrdinaryFolder(request)), async (client, token) =>
            {
                var incoming = 110u;
                using var changes = client.Subscribe<ObjectChangedEvent>();
                using var reads = client.Subscribe<ObjectNotecardReadEvent>();
                await using var changed = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var receipts = reads.ReadAllAsync(token).GetAsyncEnumerator(token);
                var position = new Vector3(120, 130, 25);
                peer.Send(MessageId.ObjectUpdate, incoming++, ObjectFull(43, s_objectId, position, ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(changed, _ => true);
                var reading = client.Objects.GetNotecardAsync(s_objectId, s_notecardTask, token);
                await peer.ExpectAsync(MessageId.ObjectSelect, token);
                peer.Send(MessageId.ObjectProperties, incoming++, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object", ownerMask: (uint)ObjectPermissionBits.Copy));
                if (outcome == "missing")
                {
                    Assert.Equal("ObjectInventoryItemNotFound", (await Assert.ThrowsAsync<ObjectException>(() => reading)).Code);
                    return;
                }
                if (outcome is "no-copy" or "group" or "script")
                {
                    Assert.Equal("OwnedCopyableTaskNotecardRequired", (await Assert.ThrowsAsync<ObjectException>(() => reading)).Code);
                    return;
                }

                if (outcome == "never-saved")
                {
                    var empty = await reading.WaitAsync(token);
                    Assert.Equal((Guid.Empty, string.Empty), (empty.AssetId, empty.Text));
                    return;
                }

                var transfer = await peer.ExpectAsync(MessageId.TransferRequest, token);
                Assert.True(SimMessages.TryReadInventoryAssetParameters(transfer.Body.AsSpan(30), out var parameters));
                Assert.Equal(GridFixture.Agent, parameters.AgentId);
                Assert.Equal(GridFixture.Session, parameters.SessionId);
                Assert.Equal(GridFixture.Agent, parameters.OwnerId);
                Assert.Equal(s_objectId, parameters.ObjectId);
                Assert.Equal(s_notecardTask, parameters.ItemId);
                Assert.Equal(taskAsset, parameters.AssetId);
                Assert.Equal(7, parameters.AssetType);
                var id = new Guid(transfer.Body.AsSpan(0, 16), bigEndian: true);
                peer.Send(MessageId.TransferInfo, incoming++, TransferFixture.Info(id, bytes.Length, parameters).Body);
                peer.Send(MessageId.TransferPacket, incoming++, TransferFixture.Data(id, 0, 1, Encoding.UTF8.GetString(bytes)).Body);
                var note = await reading.WaitAsync(token);
                Assert.Equal((s_objectId, s_notecardTask, taskAsset), (note.ObjectId, note.ItemId, note.AssetId));
                Assert.Equal(text, note.Text);
                Assert.Equal(1, note.PacketCount);
                if (outcome == "embedded")
                {
                    var embedded = Assert.Single(note.Items);
                    Assert.Equal("Embedded", embedded.Name);
                    Assert.NotEmpty(embedded.Raw);
                }
                else
                {
                    Assert.Empty(note.Items);
                }

                Assert.DoesNotContain(text, note.ToString());
                Assert.True(await receipts.MoveNextAsync());
                Assert.Equal(note, receipts.Current.Notecard);
            }, peer, taskInventory: true);
        }

        [Fact]
        public async Task TaskNotecardSavePreservesEmbeddedInventoryAndUsesTheTaskCapability()
        {
            var peer = new SimulatorFixture();
            var taskAsset = Guid.NewGuid();
            var newAsset = Guid.NewGuid();
            var previous = Encoding.UTF8.GetBytes(NotecardCodecTests.EmbeddedNotecard("old"));
            var reads = 0;
            byte[]? uploaded = null;
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/task-inventory")
                {
                    var asset = Interlocked.Increment(ref reads) == 1 ? taskAsset : newAsset;
                    return GridFixture.Ok(NotecardInventoryXml(NotecardItemMap(s_notecardTask, s_objectId, asset)));
                }
                if (path == "/task-note")
                {
                    var metadata = XElement.Parse(await request.Content!.ReadAsStringAsync(token));
                    Assert.Equal(s_objectId.ToString("D"), metadata.Descendants("key").Single(key => key.Value == "task_id").ElementsAfterSelf().First().Value);
                    Assert.Equal(s_notecardTask.ToString("D"), metadata.Descendants("key").Single(key => key.Value == "item_id").ElementsAfterSelf().First().Value);
                    return GridFixture.Ok("<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/task-uploader</uri></map></llsd>");
                }
                if (path == "/task-uploader")
                {
                    uploaded = await request.Content!.ReadAsByteArrayAsync(token);
                    return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_asset</key><uuid>{newAsset:D}</uuid></map></llsd>");
                }
                return ManagementOrdinaryFolder(request);
            }, async (client, token) =>
            {
                using var changes = client.Subscribe<ObjectChangedEvent>();
                await using var changed = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                peer.Send(MessageId.ObjectUpdate, 110, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(changed, _ => true);
                var saving = client.Objects.SaveNotecardAsync(s_objectId, s_notecardTask, "replacement", token);
                await peer.ExpectAsync(MessageId.ObjectSelect, token);
                peer.Send(MessageId.ObjectProperties, 111, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object", ownerMask: 0x7fffffff));
                var packet = await peer.ExpectAsync(MessageId.TransferRequest, token);
                Assert.True(SimMessages.TryReadInventoryAssetParameters(packet.Body.AsSpan(30), out var parameters));
                Assert.Equal(taskAsset, parameters.AssetId);
                var id = new Guid(packet.Body.AsSpan(0, 16), bigEndian: true);
                peer.Send(MessageId.TransferInfo, 112, TransferFixture.Info(id, previous.Length, parameters).Body);
                peer.Send(MessageId.TransferPacket, 113, TransferFixture.Data(id, 0, 1, Encoding.UTF8.GetString(previous)).Body);

                var saved = await saving.WaitAsync(token);
                Assert.Equal((newAsset, "replacement"), (saved.AssetId, saved.Text));
                Assert.Single(saved.Items);
                Assert.NotNull(uploaded);
                var contents = NotecardCodec.DecodeContents(uploaded);
                Assert.Equal("replacement", contents.Text);
                var item = Assert.Single(contents.Items);
                Assert.Equal("Embedded", item.Name);
                Assert.Equal(NotecardCodec.DecodeContents(previous).Items[0].Raw, item.Raw);
            }, peer, taskInventory: true, notecards: true);
        }

        [Fact]
        public async Task TaskNotecardSaveFallsBackToTheLegacyAssetSystemWhenEitherCapabilityIsMissing()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var oldAsset = Guid.NewGuid();
            var newAsset = Guid.Empty;
            var previous = Encoding.UTF8.GetBytes(NotecardCodecTests.EmbeddedNotecard("old"));
            var reads = 0;
            grid.TaskInventoryHandler = (request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                var asset = Interlocked.Increment(ref reads) == 1 ? oldAsset : newAsset;
                return Task.FromResult(GridFixture.Ok(NotecardInventoryXml(NotecardItemMap(s_notecardTask, s_objectId, asset))));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                using var changes = client.Subscribe<ObjectChangedEvent>();
                using var uploads = client.Subscribe<AssetUploadCompletedEvent>();
                await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var uploadReader = uploads.ReadAllAsync(token).GetAsyncEnumerator(token);
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 130, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);

                var saving = client.Objects.SaveNotecardAsync(s_objectId, s_notecardTask, "replacement", token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 131, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object", ownerMask: 0x7fffffff));

                var transfer = await grid.Simulator.ExpectAsync(MessageId.TransferRequest, token);
                Assert.True(SimMessages.TryReadInventoryAssetParameters(transfer.Body.AsSpan(30), out var parameters));
                Assert.Equal((s_objectId, oldAsset), (parameters.ObjectId, parameters.AssetId));
                var transferId = new Guid(transfer.Body.AsSpan(0, 16), bigEndian: true);
                grid.Simulator.Send(MessageId.TransferInfo, 132, TransferFixture.Info(transferId, previous.Length, parameters).Body);
                grid.Simulator.Send(MessageId.TransferPacket, 133, TransferFixture.Data(transferId, 0, 1, Encoding.UTF8.GetString(previous)).Body);

                var upload = await grid.Simulator.ExpectAsync(MessageId.AssetUploadRequest, token);
                var transactionId = new Guid(upload.Body.AsSpan(0, 16), bigEndian: true);
                Assert.Equal(7, upload.Body[16]);
                var inlineLength = BinaryPrimitives.ReadUInt16LittleEndian(upload.Body.AsSpan(19));
                var uploaded = NotecardCodec.DecodeContents(upload.Body.AsSpan(21, inlineLength));
                Assert.Equal("replacement", uploaded.Text);
                Assert.Equal(NotecardCodec.DecodeContents(previous).Items[0].Raw, Assert.Single(uploaded.Items).Raw);
                newAsset = LegacyAssetId(transactionId, GridFixture.SecureSession);
                grid.Simulator.Send(MessageId.AssetUploadComplete, 134, AssetUploadCompleteBody(newAsset, 7, true), PacketFlags.Reliable);
                var uploadCompleted = await ExpectEventAsync<AssetUploadCompletedEvent>(uploadReader, _ => true);
                Assert.Equal((newAsset, (sbyte)7, true), (uploadCompleted.AssetId, uploadCompleted.AssetType, uploadCompleted.Success));

                var update = await grid.Simulator.ExpectAsync(MessageId.UpdateTaskInventory, token);
                Assert.Equal(43u, BinaryPrimitives.ReadUInt32LittleEndian(update.Body.AsSpan(32)));
                Assert.Equal(s_notecardTask, new Guid(update.Body.AsSpan(37, 16), bigEndian: true));
                Assert.Equal(s_objectId, new Guid(update.Body.AsSpan(53, 16), bigEndian: true));
                Assert.Equal(transactionId, new Guid(update.Body.AsSpan(138, 16), bigEndian: true));

                var saved = await saving.WaitAsync(token);
                Assert.Equal((newAsset, "replacement"), (saved.AssetId, saved.Text));
                Assert.Single(saved.Items);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static int CheckTerminatedString(ReadOnlySpan<byte> source, string expected)
        {
            var length = source[0];
            Assert.Equal(checked((byte)(expected.Length + 1)), length);
            Assert.Equal(expected, Encoding.UTF8.GetString(source.Slice(1, expected.Length)));
            Assert.Equal(0, source[length]);
            return length + 1;
        }

        private static string NotecardInventoryXml(string contents)
        {
            return $"<llsd><map><key>inventory_serial</key><integer>2</integer><key>contents</key><array>{contents}</array></map></llsd>";
        }

        private static string NotecardItemMap(
            Guid itemId,
            Guid parentId,
            Guid assetId,
            uint ownerMask = 0x7fffffffu,
            int nextOwnerMask = 57344,
            int creationDate = 123,
            Guid? lastOwner = null,
            bool groupOwned = false,
            string name = "Fixture",
            string description = "Description",
            string assetType = "notecard",
            string inventoryType = "notecard")
        {
            var lastOwnerXml = lastOwner is { } owner ? $"<key>last_owner_id</key><uuid>{owner:D}</uuid>" : "";
            var groupXml = groupOwned == true ? "<key>is_owner_group</key><boolean>true</boolean>" : "";
            return $"""
                <map><key>item_id</key><uuid>{itemId:D}</uuid><key>parent_id</key><uuid>{parentId:D}</uuid>
                <key>name</key><string>{name}</string><key>desc</key><string>{description}</string>
                <key>type</key><string>{assetType}</string><key>inv_type</key><string>{inventoryType}</string>
                <key>flags</key><integer>0</integer><key>asset_id</key><uuid>{assetId:D}</uuid>
                <key>created_at</key><integer>{creationDate}</integer>
                <key>sale_info</key><map><key>sale_type</key><string>not</string><key>sale_price</key><integer>0</integer></map>
                <key>permissions</key><map><key>creator_id</key><uuid>{GridFixture.Agent:D}</uuid>
                <key>owner_id</key><uuid>{GridFixture.Agent:D}</uuid>{lastOwnerXml}
                <key>group_id</key><uuid>{Guid.Empty:D}</uuid>
                <key>base_mask</key><integer>2147483647</integer><key>owner_mask</key><integer>{ownerMask}</integer>
                <key>group_mask</key><integer>0</integer><key>everyone_mask</key><integer>0</integer>
                <key>next_owner_mask</key><integer>{nextOwnerMask}</integer>{groupXml}</map></map>
                """;
        }
    }
}
