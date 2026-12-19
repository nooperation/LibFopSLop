using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task AvatarRenderInfoReadsWeightsAndOverLimitCounts()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var other = new Guid("11111111-2222-3333-4444-555555555555");
            grid.AvatarRenderInfoHandler = (request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                return Task.FromResult(GridFixture.Ok($"""
                    <llsd><map>
                    <key>agents</key><map>
                    <key>{other:D}</key><map><key>weight</key><integer>84211</integer></map>
                    <key>not-a-uuid</key><map><key>weight</key><integer>5</integer></map>
                    </map>
                    <key>reportinglimit</key><integer>7</integer>
                    <key>overlimit</key><integer>2</integer>
                    </map></llsd>
                    """));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var report = await client.Avatar.GetRenderInfoAsync(cancellationToken: token);
                Assert.Equal(84211, Assert.Single(report.Weights, pair => pair.Key == other).Value);
                Assert.Single(report.Weights);
                Assert.Equal((7, 2), (report.ReportingCount, report.OverLimitCount));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AvatarRenderInfoPostsPositiveWeightsWithTheJellyFlag()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var shown = new Guid("11111111-2222-3333-4444-555555555555");
            var skipped = new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa");
            string? posted = null;
            grid.AvatarRenderInfoHandler = async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                posted = await request.Content!.ReadAsStringAsync(ct);
                return GridFixture.Ok("<llsd><map><key>error</key><map><key>identifier</key><string>X</string><key>message</key><string>busy</string></map></map></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await client.Avatar.ReportRenderInfoAsync(
                    new Dictionary<Guid, AvatarRenderInfoEntry>
                    {
                        [shown] = new(150000, true),
                        [skipped] = new(0, false),
                    },
                    cancellationToken: token);
                Assert.Equal("X: busy", error);
                var document = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(System.Xml.Linq.XDocument.Parse(posted!)));
                var agents = Assert.IsType<LlsdXml.Map>(document.Entries["agents"]);
                var entry = Assert.IsType<LlsdXml.Map>(Assert.Single(agents.Entries).Value);
                Assert.Equal(shown.ToString("D"), Assert.Single(agents.Entries).Key);
                Assert.Equal(150000, Assert.IsType<LlsdXml.Scalar<int>>(entry.Entries["weight"]).Data);
                Assert.True(Assert.IsType<LlsdXml.Scalar<bool>>(entry.Entries["tooComplex"]).Data);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
