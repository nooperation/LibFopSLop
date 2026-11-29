using System.Xml.Linq;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class TaskSpecialAssetUploadTests
    {
        public static TheoryData<string> Capabilities => new()
        {
            "UpdateGestureTaskInventory",
            "UpdateMaterialTaskInventory",
            "UpdateSettingsAgentInventory",
        };

        [Theory]
        [MemberData(nameof(Capabilities))]
        public async Task TaskAssetUploadPostsTaskAndItemMetadataThenTheBytes(string capability)
        {
            var token = TestContext.Current.CancellationToken;
            var calls = 0;
            var asset = "<? llsd/notation ?>\n{'type':'sky'}"u8.ToArray();
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { [capability] = new("https://example.invalid/task-update") });
            using var http = new GridHttp(new StubHttpHandler(async (request, ct) =>
            {
                calls++;
                Assert.Equal(HttpMethod.Post, request.Method);
                if (request.RequestUri!.AbsolutePath == "/task-update")
                {
                    Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType!.MediaType);
                    var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content.ReadAsStringAsync(ct))));
                    Assert.Equal(2, body.Entries.Count);
                    Assert.Equal(GridFixture.Agent, Assert.IsType<LlsdXml.Scalar<Guid>>(body.Entries["task_id"]).Data);
                    Assert.Equal(GridFixture.Session, Assert.IsType<LlsdXml.Scalar<Guid>>(body.Entries["item_id"]).Data);
                    return GridFixture.Ok("<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/task-uploader</uri></map></llsd>");
                }

                Assert.Equal("/task-uploader", request.RequestUri.AbsolutePath);
                Assert.Equal(LlsdXml.MediaType, request.Content!.Headers.ContentType!.MediaType);
                Assert.Equal(asset, await request.Content.ReadAsByteArrayAsync(ct));
                return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_asset</key><uuid>{GridFixture.Session:D}</uuid></map></llsd>");
            }));

            var uploaded = capability switch
            {
                "UpdateGestureTaskInventory" => await http.UploadGestureTaskAsync(grants, GridFixture.Agent, GridFixture.Session, asset, token),
                "UpdateMaterialTaskInventory" => await http.UploadMaterialTaskAsync(grants, GridFixture.Agent, GridFixture.Session, asset, token),
                _ => await http.UploadTaskSettingsAsync(grants, GridFixture.Agent, GridFixture.Session, asset, token),
            };
            Assert.Equal(2, calls);
            Assert.Equal(GridFixture.Session, uploaded);
        }

        [Theory]
        [MemberData(nameof(Capabilities))]
        public async Task TaskAssetUploadRejectsAMissingGrant(string capability)
        {
            var token = TestContext.Current.CancellationToken;
            using var http = new GridHttp(new StubHttpHandler((_, _) =>
            {
                throw new InvalidOperationException("No request should leave the process.");
            }));
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { [capability] = new("https://example.invalid/task-update") });
            var other = new RegionCapabilities(new Dictionary<string, Uri>());

            var error = await Assert.ThrowsAsync<GridException>(() => capability switch
            {
                "UpdateGestureTaskInventory" => http.UploadGestureTaskAsync(other, GridFixture.Agent, GridFixture.Session, new byte[] { 1 }, token),
                "UpdateMaterialTaskInventory" => http.UploadMaterialTaskAsync(other, GridFixture.Agent, GridFixture.Session, new byte[] { 1 }, token),
                _ => http.UploadTaskSettingsAsync(other, GridFixture.Agent, GridFixture.Session, new byte[] { 1 }, token),
            });
            Assert.Equal(GridErrorCode.CapabilityNotGranted, error.Code);
            _ = grants;
        }
    }
}
