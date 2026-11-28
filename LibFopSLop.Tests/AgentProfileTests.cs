using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class AgentProfileTests
    {
        private static readonly Guid Peer = new("aaaa1111-2222-3333-4444-555566667777");

        [Fact]
        public async Task AgentProfileCapabilityReadsTheModernDocument()
        {
            var token = TestContext.Current.CancellationToken;
            var groupId = new Guid("11111111-2222-3333-4444-555555555555");
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["AgentProfile"] = new("https://example.invalid/profile") });
            using var http = new GridHttp(new StubHttpHandler((request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/profile/" + Peer.ToString("D"), request.RequestUri!.AbsolutePath);
                return Task.FromResult(GridFixture.Ok("<llsd><map>" +
                    $"<key>id</key><uuid>{Peer:D}</uuid>" +
                    "<key>sl_image_id</key><uuid>00000000-0000-0000-0000-000000000001</uuid>" +
                    "<key>fl_image_id</key><uuid>00000000-0000-0000-0000-000000000002</uuid>" +
                    "<key>partner_id</key><uuid>00000000-0000-0000-0000-000000000000</uuid>" +
                    "<key>sl_about_text</key><string>about</string><key>fl_about_text</key><string>first</string>" +
                    "<key>member_since</key><string>2006-01-01T00:00:00Z</string><key>hide_age</key><boolean>1</boolean>" +
                    "<key>customer_type</key><string>Resident</string><key>notes</key><string>notes</string>" +
                    "<key>online</key><boolean>1</boolean><key>allow_publish</key><boolean>1</boolean>" +
                    "<key>identified</key><boolean>1</boolean><key>transacted</key><boolean>0</boolean>" +
                    "<key>caption</key><string>Special</string>" +
                    $"<key>groups</key><array><map><key>id</key><uuid>{groupId:D}</uuid><key>name</key><string>Group</string>" +
                    "<key>image_id</key><uuid>00000000-0000-0000-0000-000000000003</uuid></map></array>" +
                    "<key>picks</key><array><map><key>id</key><uuid>00000000-0000-0000-0000-000000000004</uuid>" +
                    "<key>name</key><string>Pick</string></map></array>" +
                    "</map></llsd>"));
            }));

            var profile = await http.GetAgentProfileAsync(grants, Peer, token);
            Assert.Equal(Peer, profile.AgentId);
            Assert.Equal("about", profile.SlAboutText);
            Assert.Equal("first", profile.FlAboutText);
            Assert.Equal("2006-01-01T00:00:00Z", profile.MemberSince);
            Assert.True(profile.HideAge);
            Assert.Equal("Resident", profile.CustomerType);
            Assert.Equal("notes", profile.Notes);
            Assert.True(profile.Online);
            Assert.True(profile.AllowPublish);
            Assert.True(profile.Identified);
            Assert.False(profile.Transacted);
            Assert.Equal("Special", profile.CaptionText);
            var group = Assert.Single(profile.Groups);
            Assert.Equal(groupId, group.GroupId);
            Assert.Equal("Group", group.Name);
            Assert.Equal("Pick", Assert.Single(profile.Picks).Name);
        }

        [Fact]
        public async Task AgentProfileRejectsAMismatchedIdentity()
        {
            var token = TestContext.Current.CancellationToken;
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["AgentProfile"] = new("https://example.invalid/profile") });
            using var http = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(GridFixture.Ok(
                $"<llsd><map><key>id</key><uuid>{GridFixture.Agent:D}</uuid></map></llsd>"))));

            var error = await Assert.ThrowsAsync<GridException>(() => http.GetAgentProfileAsync(grants, Peer, token));
            Assert.Equal(GridErrorCode.InvalidCapabilityResponse, error.Code);
        }

        [Fact]
        public async Task OfflineFriendshipCapabilitiesUseTheViewerQueryAndSuccessFlag()
        {
            var token = TestContext.Current.CancellationToken;
            var grants = new RegionCapabilities(new Dictionary<string, Uri>
            {
                ["AcceptFriendship"] = new("https://example.invalid/friend"),
                ["DeclineFriendship"] = new("https://example.invalid/decline"),
            });
            using var http = new GridHttp(new StubHttpHandler((request, _) =>
            {
                if (request.RequestUri!.AbsolutePath == "/friend")
                {
                    Assert.Equal(HttpMethod.Post, request.Method);
                    Assert.Equal("?from=" + Peer.ToString("D") + "&agent_name=%22Fixture%20Bot%22", request.RequestUri.Query);
                }
                else
                {
                    Assert.Equal(HttpMethod.Delete, request.Method);
                    Assert.Equal("?from=" + Peer.ToString("D"), request.RequestUri.Query);
                }

                return Task.FromResult(GridFixture.Ok("<llsd><map><key>success</key><boolean>1</boolean></map></llsd>"));
            }));

            Assert.True(await http.AcceptOfflineFriendshipAsync(grants, Peer, "Fixture Bot", token));
            Assert.True(await http.DeclineOfflineFriendshipAsync(grants, Peer, token));
        }
    }
}