using System.Xml.Linq;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class OfflineGroupInviteTests
    {
        private static readonly Guid GroupId = new("aaaa1111-2222-3333-4444-555566667777");

        [Fact]
        public async Task OfflineGroupInviteUsesTheViewerBodyAndSuccessFlag()
        {
            var token = TestContext.Current.CancellationToken;
            var grants = new RegionCapabilities(new Dictionary<string, Uri>
            {
                ["AcceptGroupInvite"] = new("https://example.invalid/accept"),
                ["DeclineGroupInvite"] = new("https://example.invalid/decline"),
            });
            var calls = 0;
            using var http = new GridHttp(new StubHttpHandler(async (request, ct) =>
            {
                calls++;
                Assert.Equal(HttpMethod.Post, request.Method);
                var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                Assert.Equal(GroupId, Assert.IsType<LlsdXml.Scalar<Guid>>(body.Entries["group"]).Data);
                var success = request.RequestUri!.AbsolutePath == "/accept" ? "1" : "0";
                return GridFixture.Ok("<llsd><map><key>success</key><boolean>" + success + "</boolean></map></llsd>");
            }));

            Assert.True(await http.RespondToOfflineGroupInviteAsync(grants, GroupId, accept: true, token));
            Assert.False(await http.RespondToOfflineGroupInviteAsync(grants, GroupId, accept: false, token));
            Assert.Equal(2, calls);
        }
    }
}
