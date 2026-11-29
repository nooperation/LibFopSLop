using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task PersonalScriptUploadAppliesTheUploaderAnswerWithoutASourceReadback(bool compiled)
        {
            var peer = new SimulatorFixture();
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
                    var flag = compiled == true ? "true" : "false";
                    var errors = compiled == true ? "" : "<string>Syntax error</string>";
                    return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_asset</key><uuid>{GridFixture.Session:D}</uuid><key>compiled</key><boolean>{flag}</boolean><key>errors</key><array>{errors}</array></map></llsd>");
                }
                Assert.Equal(ManagementItemPath(s_managementItem), path);
                using var item = NotecardItem(s_managementItem, s_managementFolder, GridFixture.Agent, 0x7FFFFFFF, Guid.Empty);
                var xml = (await item.Content.ReadAsStringAsync(token)).Replace("<key>inv_type</key><string>notecard</string>", "<key>inv_type</key><string>script</string>")
                    .Replace("notecard", "lsltext");
                return GridFixture.Ok(xml);
            }, async (client, token) =>
            {
                using var events = client.Subscribe<PersonalScriptCompilationEvent>();
                var result = await client.Inventory.UploadScriptAsync(s_managementItem, "test", token);
                Assert.Equal(compiled, result.Compiled);
                Assert.Equal(GridFixture.Session, result.UploadedAssetId);
                Assert.Equal(compiled == true ? 0 : 1, result.Errors.Count);

                // The viewer applies the uploader answer without fetching the source back.
                Assert.Null(await peer.TryExpectAsync(MessageId.TransferRequest, TimeSpan.FromMilliseconds(200), token));
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                Assert.Same(result, (await ExpectEventAsync<PersonalScriptCompilationEvent>(reader, _ => true)).Result);
            }, peer, personalScripts: true);
        }

        [Fact]
        public async Task PersonalScriptUploadRejectsNonModifiableItemsWithoutUploading()
        {
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                Assert.Equal(ManagementItemPath(s_managementItem), request.RequestUri!.AbsolutePath);
                using var item = NotecardItem(s_managementItem, s_managementFolder, GridFixture.Agent, 32768, Guid.Empty);
                var xml = (await item.Content.ReadAsStringAsync(token)).Replace("<key>inv_type</key><string>notecard</string>", "<key>inv_type</key><string>script</string>")
                    .Replace("notecard", "lsltext");
                return GridFixture.Ok(xml);
            }, async (client, token) =>
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.Inventory.UploadScriptAsync(s_managementItem, "test", token));
                Assert.Equal("OwnedCopyableModifiablePersonalScriptRequired", error.Message);
            }, personalScripts: true);
        }
    }
}
