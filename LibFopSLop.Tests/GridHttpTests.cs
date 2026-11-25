using System.Net;
using System.Xml.Linq;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class GridHttpTests
    {
        [Fact]
        public async Task LoginBuildsLegacyRequestAndDecodesCircuitDetails()
        {
            using var grid = new GridHttp(new StubHttpHandler(async (request, token) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("https://login.agni.lindenlab.com/cgi-bin/login.cgi", request.RequestUri?.AbsoluteUri);
                Assert.Equal("text/xml", request.Content?.Headers.ContentType?.MediaType);
                var xml = XElement.Parse(await request.Content!.ReadAsStringAsync(token));
                Assert.Equal("login_to_simulator", xml.Element("methodName")?.Value);
                var members = xml.Descendants("member").ToDictionary(element => element.Element("name")!.Value, element => element.Element("value")!.Value);
                Assert.Equal("Example", members["first"]);
                Assert.Equal("Resident", members["last"]);
                Assert.Equal("$1$900150983cd24fb0d6963f7d28e17f72", members["passwd"]);
                Assert.Equal("uri:Example Region&128&64&25", members["start"]);
                Assert.Equal("0", members["agree_to_tos"]);
                return GridFixture.Ok(GridFixture.LoginResponse());
            }));

            var result = await grid.LoginAsync("Example", "abc", "Example Region/128/64/25", TestContext.Current.CancellationToken);

            Assert.Equal(GridFixture.Agent, result.Agent);
            Assert.Equal(GridFixture.Session, result.Session);
            Assert.Equal(GridFixture.CircuitCode, result.CircuitCode);
            Assert.Equal(GridFixture.Simulator, result.Simulator);
            Assert.Equal(GridFixture.RegionHandle, result.RegionHandle);
            Assert.Equal(GridFixture.Seed, result.Seed);
        }

        [Theory]
        [InlineData("false", "key", GridErrorCode.LoginRejected)]
        [InlineData("false", "mfa_challenge", GridErrorCode.MfaRequired)]
        [InlineData("false", "tos", GridErrorCode.TermsRequired)]
        [InlineData("false", "critical", GridErrorCode.CriticalMessageRequired)]
        [InlineData("indeterminate", "", GridErrorCode.LoginContinuationNotSupported)]
        [InlineData("true", "", GridErrorCode.InvalidLoginResponse)]
        public async Task RejectionOrIncompleteLoginDoesNotExposeRemoteText(string status, string reason, GridErrorCode code)
        {
            const string RemoteText = "private response details";
            using var grid = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(GridFixture.Ok(GridFixture.Response(
                ("login", "string", status), ("reason", "string", reason), ("message", "string", RemoteText))))));

            var failure = await Assert.ThrowsAsync<GridException>(() =>
                grid.LoginAsync("Example", "abc", "last", TestContext.Current.CancellationToken));

            Assert.Equal(code, failure.Code);
            Assert.DoesNotContain(RemoteText, failure.ToString());
            Assert.Null(failure.InnerException);
        }

        [Fact]
        public async Task SeedPostsLlsdAndRejectsAnErrorMap()
        {
            using var grid = new GridHttp(new StubHttpHandler(async (request, token) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal(GridFixture.Seed, request.RequestUri);
                Assert.Equal("application/llsd+xml", request.Content?.Headers.ContentType?.MediaType);
                var xml = XElement.Parse(await request.Content!.ReadAsStringAsync(token));
                Assert.Equal("ServerReleaseNotes", xml.Element("array")?.Element("string")?.Value);
                return GridFixture.Ok("<llsd><map><key>error</key><string>private cap details</string></map></llsd>");
            }));

            var failure = await Assert.ThrowsAsync<GridException>(() =>
                grid.GrantSeedAsync(GridFixture.Login(), TestContext.Current.CancellationToken));

            Assert.Equal(GridErrorCode.SeedRejected, failure.Code);
            Assert.DoesNotContain("private cap details", failure.Message);
        }

        [Fact]
        public async Task LoginDoesNotFollowRedirect()
        {
            var requests = 0;
            using var grid = new GridHttp(new StubHttpHandler((_, _) =>
            {
                requests++;
                var response = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
                response.Headers.Location = new Uri("https://example.invalid/redirect");
                return Task.FromResult(response);
            }));

            var failure = await Assert.ThrowsAsync<GridException>(() =>
                grid.LoginAsync("Example", "abc", "last", TestContext.Current.CancellationToken));

            Assert.Equal(GridErrorCode.RedirectNotSupported, failure.Code);
            Assert.Equal(1, requests);
        }
    }
}