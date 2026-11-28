using System.Text;
using System.Xml.Linq;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class TaskNotecardUploadTests
    {
        [Fact]
        public async Task TaskNotecardUploadUsesTheViewerMetadataAndReturnsTheAssetId()
        {
            var token = TestContext.Current.CancellationToken;
            var objectId = new Guid("aaaa1111-2222-3333-4444-555566667777");
            var itemId = new Guid("bbbb1111-2222-3333-4444-555566667777");
            var assetId = new Guid("cccc1111-2222-3333-4444-555566667777");
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["UpdateNotecardTaskInventory"] = new("https://example.invalid/task-note") });
            var calls = 0;
            using var http = new GridHttp(new StubHttpHandler(async (request, ct) =>
            {
                calls++;
                Assert.Equal(HttpMethod.Post, request.Method);
                if (request.RequestUri!.AbsolutePath == "/task-note")
                {
                    var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                    Assert.Equal(2, body.Entries.Count);
                    Assert.Equal(objectId, Assert.IsType<LlsdXml.Scalar<Guid>>(body.Entries["task_id"]).Data);
                    Assert.Equal(itemId, Assert.IsType<LlsdXml.Scalar<Guid>>(body.Entries["item_id"]).Data);
                    return GridFixture.Ok("<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/task-note-upload</uri></map></llsd>");
                }

                Assert.Equal("/task-note-upload", request.RequestUri.AbsolutePath);
                // The viewer posts uploader bodies through LLCore defaults, so the uploader receives llsd+xml.
                Assert.Equal(LlsdXml.MediaType, request.Content!.Headers.ContentType!.MediaType);
                Assert.Equal("note text"u8.ToArray(), await request.Content.ReadAsByteArrayAsync(ct));
                return GridFixture.Ok("<llsd><map><key>state</key><string>complete</string><key>new_asset</key><uuid>" +
                    assetId.ToString("D") + "</uuid></map></llsd>");
            }));

            var uploaded = await http.UploadTaskNotecardAsync(grants, objectId, itemId, "note text"u8.ToArray(), token);
            Assert.Equal(assetId, uploaded);
            Assert.Equal(2, calls);
        }
    }
}