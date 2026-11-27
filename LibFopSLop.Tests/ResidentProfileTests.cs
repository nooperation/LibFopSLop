using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class ResidentProfileTests
    {
        [Theory]
        [InlineData("minimal")]
        [InlineData("full")]
        [InlineData("wrong-id")]
        [InlineData("bad-boolean")]
        [InlineData("duplicate-groups")]
        public void ResidentProfilePreservesOptionalStateAndRejectsMalformedIdentityOrFields(string variant)
        {
            var id = variant == "wrong-id" ? GridFixture.Session : GridFixture.Agent;
            var group = $"<map><key>id</key><uuid>{GridFixture.Session:D}</uuid><key>name</key><string>Fixture Group</string><key>image_id</key><uuid>{Guid.Empty:D}</uuid></map>";
            var fields = variant switch
            {
                "full" => $"<key>online</key><boolean>false</boolean><key>hide_age</key><boolean>true</boolean><key>member_since</key><date>2020-01-01T00:00:00Z</date><key>sl_about_text</key><string>Fixture</string><key>notes</key><string>Fixture notes</string><key>groups</key><array>{group}</array>",
                "bad-boolean" => "<key>online</key><integer>1</integer>",
                "duplicate-groups" => $"<key>groups</key><array>{group}{group}</array>",
                _ => "",
            };
            var body = LlsdXml.Read(XDocument.Parse($"<llsd><map><key>id</key><uuid>{id:D}</uuid>{fields}</map></llsd>"));
            if (variant is "wrong-id" or "bad-boolean" or "duplicate-groups")
            {
                var error = Assert.Throws<GridException>(() => ResidentProfile.Read(body, GridFixture.Agent));
                Assert.Equal(GridErrorCode.InvalidCapabilityResponse, error.Code);
                return;
            }

            var profile = ResidentProfile.Read(body, GridFixture.Agent);
            if (variant == "minimal")
            {
                Assert.Null(profile.Online);
                Assert.Null(profile.HideAge);
                Assert.Null(profile.MemberSince);
                Assert.Null(profile.Groups);
                return;
            }

            Assert.False(profile.Online);
            Assert.True(profile.HideAge);
            Assert.Equal("Fixture", profile.About);
            Assert.Equal("Fixture notes", profile.Notes);
            Assert.Equal(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), profile.MemberSince);
            Assert.Null(Assert.Single(profile.Groups!).ImageId);
        }
    }

    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ResidentProfileReadUsesAvatarChildResourceAndPublishesValidatedEvent()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.ResidentProfileHandler = (request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal($"/profile/{GridFixture.Agent:D}", request.RequestUri!.AbsolutePath);
                return Task.FromResult(GridFixture.Ok($"<llsd><map><key>id</key><uuid>{GridFixture.Agent:D}</uuid><key>online</key><boolean>true</boolean></map></llsd>"));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var profiles = client.Subscribe<ResidentProfileReceivedEvent>();
            await using var reader = profiles.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var profile = await client.Avatar.GetProfileAsync(GridFixture.Agent, token);
                Assert.True(profile.Online);
                await ExpectEventAsync<ResidentProfileReceivedEvent>(reader, item => item.Profile == profile);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
