using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData("success")]
        [InlineData("delayed")]
        [InlineData("cancel")]
        [InlineData("rejected-retained")]
        [InlineData("rejected-stored")]
        [InlineData("timeout")]
        [InlineData("metadata")]
        [InlineData("no-modify")]
        public async Task PersonalScriptUpdatesConfirmStoredSourceSeparatelyFromCompilation(string outcome)
        {
            var peer = new SimulatorFixture();
            var clock = new ManualClock();
            var uploaded = false;
            var compiled = outcome.StartsWith("rejected", StringComparison.Ordinal) == false;
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/script-update")
                {
                    Assert.Equal(HttpMethod.Post, request.Method);
                    return GridFixture.Ok("<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/script-uploader</uri></map></llsd>");
                }
                if (path == "/script-uploader")
                {
                    Assert.Equal("test", await request.Content!.ReadAsStringAsync(token));
                    uploaded = true;
                    var flag = compiled == true ? "true" : "false";
                    var errors = compiled == true ? "" : "<string>Syntax error</string>";
                    return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_asset</key><uuid>{GridFixture.Session:D}</uuid><key>compiled</key><boolean>{flag}</boolean><key>errors</key><array>{errors}</array></map></llsd>");
                }
                Assert.Equal(ManagementItemPath(s_managementItem), path);
                var mask = outcome == "no-modify" ? 32768 : 0x7FFFFFFF;
                using var item = NotecardItem(s_managementItem, s_managementFolder, GridFixture.Agent, mask, Guid.Empty);
                var xml = (await item.Content.ReadAsStringAsync(token)).Replace("<key>inv_type</key><string>notecard</string>", "<key>inv_type</key><string>script</string>")
                    .Replace("notecard", "lsltext");
                if (uploaded == true && outcome == "metadata")
                {
                    xml = xml.Replace("<string>Fixture</string>", "<string>Unexpected concurrent name</string>");
                }
                return GridFixture.Ok(xml);
            }, async (client, token) =>
            {
                using var events = client.Subscribe<PersonalScriptCompilationEvent>();
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var updating = client.Inventory.UploadScriptAsync(s_managementItem, "test", cancellation.Token);
                var expectedError = outcome switch
                {
                    "metadata" => "PersonalScriptMetadataPreservationUnconfirmed",
                    "no-modify" => "OwnedCopyableModifiablePersonalScriptRequired",
                    _ => null,
                };
                if (expectedError is not null)
                {
                    Assert.Equal(expectedError, (await Assert.ThrowsAsync<InvalidOperationException>(() => updating)).Message);
                    Assert.Equal(outcome == "metadata", uploaded);
                    return;
                }
                var request = await peer.ExpectAsync(MessageId.TransferRequest, token);
                Assert.True(uploaded);
                Assert.False(updating.IsCompleted);
                Assert.True(SimMessages.TryReadInventoryAssetParameters(request.Body.AsSpan(30), out var parameters));
                var id = new Guid(request.Body.AsSpan(0, 16), bigEndian: true);
                peer.Ack(110, request.Sequence);
                if (outcome == "cancel")
                {
                    cancellation.Cancel();
                    await peer.ExpectAsync(MessageId.TransferAbort, token);
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updating);
                    return;
                }
                if (outcome == "timeout")
                {
                    clock.Advance(TimeSpan.FromSeconds(21));
                    await peer.ExpectAsync(MessageId.TransferAbort, token);
                    Assert.Equal("PersonalScriptSourceReadbackTimeout", (await Assert.ThrowsAsync<InvalidOperationException>(() => updating)).Message);
                    return;
                }
                var retained = outcome == "rejected-retained";
                var resolved = parameters with { AssetId = retained == true ? GridFixture.Agent : GridFixture.Session };
                var source = retained == true ? "old!" : "test";
                if (outcome == "delayed")
                {
                    peer.Send(MessageId.TransferInfo, 111, TransferFixture.Info(id, 4, parameters with { AssetId = GridFixture.Agent }).Body);
                    peer.Send(MessageId.TransferPacket, 112, TransferFixture.Data(id, 0, 1, "old!").Body);
                    while (clock.HasOneShotTimer(TimeSpan.FromMilliseconds(200)) == false)
                    {
                        token.ThrowIfCancellationRequested();
                        await Task.Yield();
                    }
                    Assert.False(updating.IsCompleted);
                    clock.Advance(TimeSpan.FromMilliseconds(200));
                    var next = await peer.ExpectAsync(MessageId.TransferRequest, token);
                    id = new Guid(next.Body.AsSpan(0, 16), bigEndian: true);
                    peer.Ack(113, next.Sequence);
                }
                peer.Send(MessageId.TransferInfo, 114, TransferFixture.Info(id, 4, resolved).Body);
                peer.Send(MessageId.TransferPacket, 115, TransferFixture.Data(id, 0, 1, source).Body);
                var result = await updating;
                Assert.Equal(compiled, result.Compiled);
                Assert.Equal(retained == false, result.SourceStored);
                Assert.Equal(resolved.AssetId, result.StoredAssetId);
                Assert.Equal(GridFixture.Session, result.UploadedAssetId);
                Assert.Equal(compiled == true ? 0 : 1, result.Errors.Count);
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                Assert.Same(result, (await ExpectEventAsync<PersonalScriptCompilationEvent>(reader, _ => true)).Result);
            }, peer, time: clock, personalScripts: true);
        }
    }
}
