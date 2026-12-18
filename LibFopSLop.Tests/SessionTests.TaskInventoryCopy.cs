using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData("success")]
        [InlineData("opaque")]
        [InlineData("no-copy")]
        [InlineData("move")]
        [InlineData("timeout")]
        [InlineData("cancel")]
        [InlineData("disappeared")]
        [InlineData("asset")]
        [InlineData("ambiguous")]
        public async Task TaskItemCopiesRequireNewPersonalItemAndRetainedSource(string outcome)
        {
            var peer = new SimulatorFixture();
            var clock = new ManualClock();
            var available = false;
            var sourceId = Guid.Parse("12340000-0000-0000-0000-000000000001");
            var source = TaskMetadataItemXml();
            if (outcome == "opaque")
            {
                source = source.Replace($"<uuid>{GridFixture.Session:D}</uuid>", $"<uuid>{Guid.Empty:D}</uuid>");
            }
            if (outcome is "no-copy" or "move")
            {
                source = source.Replace("<binary>/////w==</binary>", "<integer>0</integer>");
            }
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/task-inventory")
                {
                    var contents = available == true && outcome is "disappeared" or "move" ? "" : source;
                    return GridFixture.Ok($"<llsd><map><key>inventory_serial</key><integer>1</integer><key>contents</key><array>{contents}</array></map></llsd>");
                }
                if (path == ManagementItemPath(s_managementSpecial) || path == ManagementItemPath(s_managementLink))
                {
                    var id = path == ManagementItemPath(s_managementSpecial) ? s_managementSpecial : s_managementLink;
                    var assetId = outcome switch
                    {
                        "asset" => Guid.NewGuid(),
                        "opaque" => Guid.Empty,
                        _ => GridFixture.Session,
                    };
                    using var item = NotecardItem(id, s_managementFolder, GridFixture.Agent, 0x7FFFFFFF, assetId);
                    var xml = (await item.Content.ReadAsStringAsync(token)).Replace("<key>inv_type</key><string>notecard</string>", "<key>inv_type</key><string>script</string>")
                        .Replace("notecard", "lsltext").Replace("<string>Fixture</string>", "<string>Script</string>")
                        .Replace("<key>owner_id</key>", $"<key>creator_id</key><uuid>{GridFixture.Agent:D}</uuid><key>owner_id</key>");
                    return GridFixture.Ok(xml);
                }
                using var folder = ManagementOrdinaryFolder(request);
                var folderXml = await folder.Content.ReadAsStringAsync(token);
                if (available == true && path == ManagementFolderPath(s_managementFolder))
                {
                    var ids = outcome == "ambiguous" ? new[] { s_managementSpecial, s_managementLink } : [s_managementSpecial];
                    var items = string.Concat(ids.Select(id => $"""
                        <key>{id:D}</key><map><key>item_id</key><uuid>{id:D}</uuid><key>parent_id</key><uuid>{s_managementFolder:D}</uuid>
                        <key>name</key><string>Script</string><key>desc</key><string>Description</string><key>type</key><string>lsltext</string><key>inv_type</key><string>script</string></map>
                        """));
                    folderXml = folderXml.Replace("<key>items</key><map/>", $"<key>items</key><map>{items}</map>");
                }
                return GridFixture.Ok(folderXml);
            }, async (client, token) =>
            {
                using var events = client.Subscribe<ObjectChangedEvent>();
                using var completed = client.Subscribe<ObjectInventoryItemCopiedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var position = new Vector3(120, 130, 25);
                peer.Send(MessageId.ObjectUpdate, 110, ObjectFull(43, s_objectId, position, ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var copying = outcome == "move"
                    ? client.Objects.MoveInventoryItemAsync(s_objectId, sourceId, s_managementFolder, cancellation.Token)
                    : client.Objects.CopyInventoryItemAsync(s_objectId, sourceId, s_managementFolder, cancellation.Token);
                await peer.ExpectAsync(MessageId.ObjectSelect, token);
                peer.Send(MessageId.ObjectProperties, 111, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                if (outcome == "no-copy")
                {
                    Assert.Equal("OwnedCopyableTaskInventoryItemRequired", (await Assert.ThrowsAsync<ObjectException>(() => copying)).Code);
                    return;
                }
                await peer.ExpectAsync(MessageId.RequestMultipleObjects, token);
                peer.Send(MessageId.ObjectUpdate, 112, ObjectFull(47, s_objectId, position, ObjectFlags.None));
                var packet = await peer.ExpectAsync(MessageId.MoveTaskInventory, token);
                Assert.True((packet.Flags & PacketFlags.Reliable) != 0);
                Assert.False((packet.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(68, packet.Body.Length);
                Assert.Equal(s_managementFolder, new Guid(packet.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(47u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(48)));
                Assert.Equal(sourceId, new Guid(packet.Body.AsSpan(52, 16), bigEndian: true));
                peer.Ack(113, packet.Sequence);
                peer.Send(MessageId.StartPingCheck, 114, [42, 0, 0, 0, 0], PacketFlags.None);
                await peer.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.False(copying.IsCompleted);
                if (outcome == "cancel")
                {
                    cancellation.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copying);
                    return;
                }
                if (outcome == "timeout")
                {
                    // Under parallel test load another 20 s one-shot timer can be pending before the copy registers
                    // its own deadline; advancing once then left the copy waiting until the watchdog fired. Keep
                    // advancing past each pending 20 s deadline until the copy settles.
                    while (copying.IsCompleted == false)
                    {
                        token.ThrowIfCancellationRequested();
                        if (clock.HasOneShotTimer(TimeSpan.FromSeconds(20)) == true)
                        {
                            clock.Advance(TimeSpan.FromSeconds(21));
                        }

                        await Task.Yield();
                    }

                    Assert.Equal("TaskInventoryCopyTimeoutInspectDestination", (await Assert.ThrowsAsync<ObjectException>(() => copying)).Code);
                    return;
                }
                available = true;
                var notification = InventoryCopyCallback(0, false);
                s_managementFolder.TryWriteBytes(notification.AsSpan(50, 16), bigEndian: true, out _);
                peer.Send(MessageId.UpdateCreateInventoryItem, 115, notification);
                var expectedError = outcome switch
                {
                    "asset" => "TaskInventoryCopyAssetConflict",
                    "disappeared" => "TaskInventoryCopySourcePreservationUnconfirmed",
                    "ambiguous" => "TaskInventoryCopyAmbiguousInspectDestination",
                    _ => null,
                };
                if (expectedError is not null)
                {
                    Assert.Equal(expectedError, (await Assert.ThrowsAsync<ObjectException>(() => copying)).Code);
                    return;
                }
                await peer.ExpectAsync(MessageId.RequestMultipleObjects, token);
                peer.Send(MessageId.ObjectUpdate, 116, ObjectFull(47, s_objectId, position, ObjectFlags.None));
                var result = await copying.WaitAsync(token);
                Assert.Equal(s_managementSpecial, result.Id);
                await using var receipts = completed.ReadAllAsync(token).GetAsyncEnumerator(token);
                var receipt = await ExpectEventAsync<ObjectInventoryItemCopiedEvent>(receipts, _ => true);
                Assert.Equal(new ObjectInventoryItemCopiedEvent(s_objectId, sourceId, result, outcome == "opaque" ? null : GridFixture.Session, outcome != "opaque")
                {
                    Moved = outcome == "move",
                }, receipt);
            }, peer, time: clock, taskInventory: true);
        }
    }
}
