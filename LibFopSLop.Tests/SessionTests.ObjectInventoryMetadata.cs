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
        [InlineData("delayed")]
        [InlineData("asset")]
        [InlineData("permissions")]
        [InlineData("running")]
        [InlineData("disappeared")]
        [InlineData("cancel")]
        [InlineData("timeout")]
        [InlineData("no-modify")]
        [InlineData("missing")]
        [InlineData("metadata")]
        [InlineData("empty")]
        [InlineData("multiline")]
        [InlineData("opaque")]
        public async Task TaskInventoryMetadataRequiresOwnedModifyAndPeerReadbackPreservingContents(string outcome)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var itemId = Guid.Parse("12340000-0000-0000-0000-000000000001");
            var item = TaskMetadataItemXml();
            if (outcome == "opaque")
            {
                item = item.Replace($"<uuid>{GridFixture.Session:D}</uuid>", $"<uuid>{Guid.Empty:D}</uuid>");
            }
            if (outcome == "no-modify")
            {
                item = item.Replace("<binary>/////w==</binary>", "<integer>0</integer>");
            }
            if (outcome == "metadata")
            {
                item = item.Replace("<key>base_mask</key><integer>2147483647</integer>", "");
            }
            var readback = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var awaitingReadback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reads = 0;
            grid.TaskInventoryHandler = (_, ct) =>
            {
                var count = ++reads;
                if (count == 1 || (outcome == "delayed" && count == 2))
                {
                    var contents = outcome == "missing" ? "" : item;
                    return Task.FromResult(GridFixture.Ok($"<llsd><map><key>inventory_serial</key><integer>1</integer><key>contents</key><array>{contents}</array></map></llsd>"));
                }
                awaitingReadback.TrySetResult();
                return readback.Task.WaitAsync(ct);
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            using var edits = client.Subscribe<ObjectInventoryItemMetadataChangedEvent>();
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, _ => true);
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var description = outcome switch
                {
                    "empty" => "",
                    "multiline" => "Edited\nline",
                    _ => "Edited",
                };
                var editing = client.Objects.UpdateInventoryMetadataAsync(s_objectId, itemId, "Renamed", description, cancellation.Token);
                await grid.Simulator.ExpectAsync(MessageId.ObjectSelect, token);
                grid.Simulator.Send(MessageId.ObjectProperties, 105, ObjectPropertiesBody(s_objectId, GridFixture.Agent, "Object"));
                var preflightError = outcome switch
                {
                    "no-modify" => "OwnedModifiableTaskInventoryItemRequired",
                    "missing" => "ObjectInventoryItemNotFound",
                    "metadata" => "TaskInventoryMetadataMissingBaseMask",
                    _ => null,
                };
                if (preflightError is not null)
                {
                    Assert.Equal(preflightError, (await Assert.ThrowsAsync<ObjectException>(() => editing)).Code);
                    return;
                }
                await grid.Simulator.ExpectAsync(MessageId.RequestMultipleObjects, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(47, s_objectId, new Vector3(120, 130, 25), ObjectFlags.None));
                var packet = await grid.Simulator.ExpectAsync(MessageId.UpdateTaskInventory, token);
                const int AgentDataSize = 2 * 16;
                const int UpdateDataSize = sizeof(uint) + sizeof(byte);
                const int InventoryTypeOffset = 5 * 16 + 5 * sizeof(uint) + sizeof(byte) + 16;
                Assert.True((packet.Flags & PacketFlags.Reliable) != 0);
                var expectedLength = outcome switch
                {
                    "empty" => 184,
                    "multiline" => 195,
                    _ => 190,
                };
                Assert.Equal(expectedLength, packet.Body.Length);
                Assert.Equal(47u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(AgentDataSize)));
                Assert.Equal(0, packet.Body[AgentDataSize + sizeof(uint)]);
                Assert.Equal(itemId, new Guid(packet.Body.AsSpan(AgentDataSize + UpdateDataSize, 16), bigEndian: true));
                Assert.Equal(s_objectId, new Guid(packet.Body.AsSpan(AgentDataSize + UpdateDataSize + 16, 16), bigEndian: true));
                Assert.Equal(new byte[] { 10, 10 }, packet.Body.AsSpan(AgentDataSize + UpdateDataSize + InventoryTypeOffset, 2).ToArray());
                grid.Simulator.Ack(107, packet.Sequence);
                Assert.False(editing.IsCompleted);
                if (outcome == "delayed")
                {
                    while (grid.Clock.HasOneShotTimer(TimeSpan.FromMilliseconds(200)) == false)
                    {
                        token.ThrowIfCancellationRequested();
                        await Task.Yield();
                    }
                    grid.Clock.Advance(TimeSpan.FromMilliseconds(200));
                }
                await awaitingReadback.Task.WaitAsync(token);
                if (outcome == "cancel")
                {
                    cancellation.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => editing);
                    return;
                }
                if (outcome == "timeout")
                {
                    grid.Clock.Advance(TimeSpan.FromSeconds(21));
                    Assert.Equal("TaskInventoryMetadataReadbackTimeout", (await Assert.ThrowsAsync<ObjectException>(() => editing)).Code);
                    return;
                }
                var updated = item.Replace("<string>Script</string>", "<string>Renamed</string>").Replace("<string>Description</string>", $"<string>{description}</string>");
                if (outcome == "asset")
                {
                    updated = updated.Replace($"<uuid>{GridFixture.Session:D}</uuid>", $"<uuid>{Guid.NewGuid():D}</uuid>");
                }
                if (outcome == "permissions")
                {
                    updated = updated.Replace("<key>next_owner_mask</key><integer>57344</integer>", "<key>next_owner_mask</key><integer>8192</integer>");
                }
                if (outcome == "running")
                {
                    updated = updated.Replace("<key>running</key><boolean>true</boolean>", "<key>running</key><boolean>false</boolean>");
                }
                if (outcome == "disappeared")
                {
                    updated = "";
                }
                readback.SetResult(GridFixture.Ok($"<llsd><map><key>inventory_serial</key><integer>2</integer><key>contents</key><array>{updated}</array></map></llsd>"));
                if (outcome is "asset" or "permissions" or "running" or "disappeared")
                {
                    var error = outcome == "disappeared" ? "TaskInventoryMetadataItemDisappeared" : "TaskInventoryMetadataPreservationUnconfirmed";
                    Assert.Equal(error, (await Assert.ThrowsAsync<ObjectException>(() => editing)).Code);
                    return;
                }
                var result = await editing.WaitAsync(token);
                Assert.Equal("Renamed", result.Details.Item.Name);
                Assert.Equal(description, result.Details.Item.Description);
                Assert.Equal(outcome == "opaque" ? Guid.Empty : GridFixture.Session, result.Details.AssetId);
                await using var editReader = edits.ReadAllAsync(token).GetAsyncEnumerator(token);
                var change = await ExpectEventAsync<ObjectInventoryItemMetadataChangedEvent>(editReader, _ => true);
                Assert.Equal("Script", change.Previous.Name);
                Assert.Equal(result.Details.Item, change.Item);
                Assert.Equal(2, change.InventorySerial);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("\u20ac", false)]
        [InlineData("pipe|", false)]
        [InlineData(" padded ", true)]
        public async Task TaskInventoryMetadataRejectsViewerSanitizedInputsBeforeConnecting(string text, bool name)
        {
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            Assert.Throws<ArgumentException>(() =>
            {
                _ = client.Objects.UpdateInventoryMetadataAsync(s_objectId, Guid.NewGuid(),
                    name: name == true ? text : null, description: name == true ? null : text, cancellationToken: TestContext.Current.CancellationToken);
            });
        }

        private static string TaskMetadataItemXml()
        {
            var metadata = $"""
                <key>creator_id</key><uuid>{GridFixture.Agent:D}</uuid><key>group_id</key><uuid>{Guid.Empty:D}</uuid>
                <key>base_mask</key><integer>2147483647</integer><key>group_mask</key><integer>0</integer>
                <key>everyone_mask</key><integer>0</integer><key>next_owner_mask</key><integer>57344</integer>
                """;
            var asset = $"""
                <key>asset_id</key><uuid>{GridFixture.Session:D}</uuid><key>created_at</key><integer>123</integer>
                <key>sale_info</key><map><key>sale_type</key><string>not</string><key>sale_price</key><integer>0</integer></map>
                """;
            return TaskInventoryItemXml(s_objectId, "lsltext").Replace("<key>owner_id</key>", metadata + "<key>owner_id</key>").Replace("<key>running</key>", asset + "<key>running</key>");
        }
    }
}
