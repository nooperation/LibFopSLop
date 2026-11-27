using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData("hidden-asset")]
        [InlineData("no-copy")]
        [InlineData("no-modify")]
        [InlineData("invalid-utf8")]
        public async Task PersonalScriptReadsUseInventoryIdentityAndEnforceViewerPermissions(string outcome)
        {
            var peer = new SimulatorFixture();
            var mask = outcome switch
            {
                "no-copy" => 16384,
                "no-modify" => 32768,
                _ => 0x7FFFFFFF,
            };
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                Assert.Equal(ManagementItemPath(s_managementItem), request.RequestUri!.AbsolutePath);
                using var item = NotecardItem(s_managementItem, s_managementFolder, GridFixture.Agent, mask, Guid.Empty);
                return GridFixture.Ok((await item.Content.ReadAsStringAsync(token))
                    .Replace("<key>inv_type</key><string>notecard</string>", "<key>inv_type</key><string>script</string>").Replace("notecard", "lsltext"));
            }, async (client, token) =>
            {
                using var events = client.Subscribe<PersonalScriptSourceReadEvent>();
                var reading = client.Inventory.GetScriptSourceAsync(s_managementItem, token);
                if (outcome is "no-copy" or "no-modify")
                {
                    Assert.Equal("OwnedCopyableModifiablePersonalScriptRequired", (await Assert.ThrowsAsync<InvalidOperationException>(() => reading)).Message);
                    return;
                }
                var request = await peer.ExpectAsync(MessageId.TransferRequest, token);
                Assert.True(SimMessages.TryReadInventoryAssetParameters(request.Body.AsSpan(30), out var parameters));
                Assert.Equal(Guid.Empty, parameters.ObjectId);
                Assert.Equal(Guid.Empty, parameters.AssetId);
                Assert.Equal(s_managementItem, parameters.ItemId);
                Assert.Equal(GridFixture.Agent, parameters.OwnerId);
                Assert.Equal(10, parameters.AssetType);
                var id = new Guid(request.Body.AsSpan(0, 16), bigEndian: true);
                peer.Ack(110, request.Sequence);
                Assert.False(reading.IsCompleted);
                var resolved = parameters with { AssetId = TransferFixture.Parameters.AssetId };
                peer.Send(MessageId.TransferInfo, 111, TransferFixture.Info(id, 4, resolved).Body);
                var data = TransferFixture.Data(id, 0, 1, "test").Body;
                if (outcome == "invalid-utf8")
                {
                    data[^1] = 0xFF;
                }
                peer.Send(MessageId.TransferPacket, 112, data);
                if (outcome == "invalid-utf8")
                {
                    Assert.Equal("PersonalScriptSourceInvalidUtf8", (await Assert.ThrowsAsync<InvalidOperationException>(() => reading)).Message);
                    return;
                }
                var script = await reading;
                Assert.Equal("test", script.Source);
                Assert.Equal(resolved.AssetId, script.AssetId);
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                Assert.Same(script, (await ExpectEventAsync<PersonalScriptSourceReadEvent>(reader, _ => true)).Script);
            }, peer);
        }
    }
}
