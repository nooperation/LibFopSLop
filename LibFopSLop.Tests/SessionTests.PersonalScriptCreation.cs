using System.Buffers.Binary;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData("udp")]
        [InlineData("bulk")]
        [InlineData("timeout")]
        [InlineData("cancel")]
        [InlineData("wrong-type")]
        [InlineData("wrong-owner")]
        [InlineData("metadata")]
        [InlineData("folder")]
        public async Task PersonalScriptCreationRequiresCallbackAndOwnedConsistentReadback(string outcome)
        {
            var peer = new SimulatorFixture();
            var clock = new ManualClock();
            var itemReads = 0;
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                if (request.RequestUri!.AbsolutePath != ManagementItemPath(s_managementSpecial))
                {
                    return ManagementOrdinaryFolder(request);
                }

                var owner = outcome == "wrong-owner" ? GridFixture.Session : GridFixture.Agent;
                using var note = NotecardItem(s_managementSpecial, s_managementFolder, owner, 0x7FFFFFFF, Guid.Empty);
                var xml = await note.Content.ReadAsStringAsync(token);
                if (outcome != "wrong-type")
                {
                    xml = xml.Replace("<key>inv_type</key><string>notecard</string>", "<key>inv_type</key><string>script</string>").Replace("notecard", "lsltext");
                }
                if (++itemReads == 2 && outcome == "metadata")
                {
                    xml = xml.Replace("<string>Fixture</string>", "<string>Concurrent name</string>");
                }
                return GridFixture.Ok(xml);
            }, async (client, token) =>
            {
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                using var events = client.Subscribe<PersonalScriptCreatedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var creating = client.Inventory.CreateScriptAsync(s_managementFolder, "Fixture", "Description", cancellation.Token);
                var packet = await peer.ExpectAsync(MessageId.CreateInventoryItem, token);
                Assert.True((packet.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(s_managementFolder, new Guid(packet.Body.AsSpan(36, 16), bigEndian: true));
                Assert.Equal(Guid.Empty, new Guid(packet.Body.AsSpan(52, 16), bigEndian: true));
                Assert.Equal(0x7FFFFFFFu, BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(68)));
                Assert.Equal(new byte[] { 10, 10, 0 }, packet.Body.AsSpan(72, 3).ToArray());
                var callback = BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(32));
                Assert.NotEqual(0u, callback);
                peer.Ack(110, packet.Sequence);
                peer.Send(MessageId.StartPingCheck, 111, [42, 0, 0, 0, 0], PacketFlags.None);
                await peer.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.False(creating.IsCompleted);
                if (outcome == "timeout")
                {
                    clock.Advance(TimeSpan.FromSeconds(21));
                    Assert.Contains("Inspect the destination", (await Assert.ThrowsAsync<TimeoutException>(() => creating)).Message);
                    return;
                }
                if (outcome == "cancel")
                {
                    cancellation.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => creating);
                    return;
                }

                var bulk = outcome == "bulk";
                var kind = bulk == true ? MessageId.BulkUpdateInventory : MessageId.UpdateCreateInventoryItem;
                peer.Send(kind, 112, InventoryCopyCallback(callback, bulk)[..^1]);
                peer.Send(kind, 113, InventoryCopyCallback(callback + 1, bulk));
                var body = InventoryCopyCallback(callback, bulk);
                if (outcome == "folder")
                {
                    s_managementRoot.TryWriteBytes(body.AsSpan(50), bigEndian: true, out _);
                }
                peer.Send(kind, 114, body);
                if (outcome is "wrong-type" or "wrong-owner")
                {
                    Assert.Equal("OwnedCopyableModifiablePersonalScriptRequired", (await Assert.ThrowsAsync<InvalidOperationException>(() => creating)).Message);
                    return;
                }
                if (outcome is "metadata" or "folder")
                {
                    var expected = outcome == "folder" ? "PersonalScriptCreationFolderMismatch" : "PersonalScriptCreationReadbackMismatch";
                    Assert.Equal(expected, (await Assert.ThrowsAsync<InvalidOperationException>(() => creating)).Message);
                    return;
                }

                var item = await creating.WaitAsync(token);
                Assert.Equal((s_managementSpecial, s_managementFolder, 10, 10), (item.Id, item.ParentId, item.AssetType, item.InventoryType));
                Assert.True(await reader.MoveNextAsync());
                Assert.Equal(item, reader.Current.Item);
            }, peer, time: clock);
        }
    }
}
