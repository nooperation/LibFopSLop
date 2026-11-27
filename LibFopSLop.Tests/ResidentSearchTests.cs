using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class ResidentSearchTests
    {
        [Theory]
        [InlineData("found")]
        [InlineData("empty")]
        [InlineData("duplicate")]
        [InlineData("missing-name")]
        [InlineData("rejected")]
        public async Task ResidentSearchEscapesQueryAndValidatesCompleteRows(string response)
        {
            var token = TestContext.Current.CancellationToken;
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["AvatarPickerSearch"] = new("https://example.invalid/picker?scope=fixture") });
            var calls = 0;
            using var http = new GridHttp(new StubHttpHandler((request, _) =>
            {
                calls++;
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/picker/", request.RequestUri!.AbsolutePath);
                Assert.Equal("?scope=fixture&page_size=100&names=A%20B%20%26%20%2B%C3%A9", request.RequestUri.Query);
                var row = $"<map><key>id</key><uuid>{GridFixture.Agent:D}</uuid><key>username</key><string>fixturebot</string><key>display_name</key><string>Fixture Bot</string></map>";
                var contents = response switch
                {
                    "found" => row,
                    "duplicate" => row + row,
                    "missing-name" => $"<map><key>id</key><uuid>{GridFixture.Agent:D}</uuid></map>",
                    _ => "",
                };
                var body = response == "rejected"
                    ? "<key>failure_reason</key><string>private remote error</string>"
                    : $"<key>agents</key><array>{contents}</array>";
                return Task.FromResult(GridFixture.Ok($"<llsd><map>{body}</map></llsd>"));
            }));
            if (response is "found" or "empty")
            {
                var result = await http.SearchResidentsAsync(grants, "A.B & +\u00e9", token);
                Assert.Equal(response == "found" ? 1 : 0, result.Matches.Count);
                Assert.False(result.MayHaveMore);
                if (response == "found")
                {
                    Assert.Equal(GridFixture.Agent, Assert.Single(result.Matches).AgentId);
                }
            }
            else
            {
                var error = await Assert.ThrowsAsync<GridException>(() => http.SearchResidentsAsync(grants, "A.B & +\u00e9", token));
                Assert.Equal(response == "rejected" ? GridErrorCode.ResidentSearchRejected : GridErrorCode.InvalidCapabilityResponse, error.Code);
                Assert.DoesNotContain("private remote error", error.ToString());
            }

            Assert.Equal(1, calls);
        }

        [Theory]
        [InlineData("")]
        [InlineData("bad\nquery")]
        [InlineData("invalid-unicode")]
        public async Task InvalidResidentSearchIsRejectedBeforeConnection(string query)
        {
            await using var client = new SecondLifeClient();
            var submitted = query == "invalid-unicode" ? new string('\ud800', 1) : query;
            await Assert.ThrowsAnyAsync<ArgumentException>(() => client.Names.SearchAsync(submitted, TestContext.Current.CancellationToken));
        }
    }

    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ResidentSearchDoesNotRequireDisplayNameChangeSupport()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.ResidentSearchHandler = (_, _) => Task.FromResult(GridFixture.Ok(
                $"<llsd><map><key>agents</key><array><map><key>id</key><uuid>{GridFixture.Agent:D}</uuid><key>username</key><string>fixturebot</string><key>display_name</key><string>Fixture Bot</string></map></array></map></llsd>"));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var result = await client.Names.SearchAsync("fixturebot", token);
                Assert.Equal(GridFixture.Agent, Assert.Single(result.Matches).AgentId);
                var byId = await client.Names.GetAsync(GridFixture.Agent, token);
                Assert.Equal(GridFixture.Agent, byId.AgentId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
