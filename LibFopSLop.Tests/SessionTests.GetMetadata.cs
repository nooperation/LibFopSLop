using System.Xml.Linq;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task GetMetadataResolvesTheAssociatedScriptExperience()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var objectId = new Guid("11111111-2222-3333-4444-555555555555");
            var itemId = new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa");
            var experience = new Guid("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
            var posts = 0;
            grid.GetMetadataHandler = async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType?.MediaType);
                var map = XElement.Parse(await request.Content.ReadAsStringAsync(ct)).Element("map")!;
                Assert.Equal(objectId.ToString("D"), map.Elements("key").Single(key => key.Value == "object-id").ElementsAfterSelf().First().Value);
                Assert.Equal(itemId.ToString("D"), map.Elements("key").Single(key => key.Value == "item-id").ElementsAfterSelf().First().Value);
                var fields = map.Elements("key").Single(key => key.Value == "fields").ElementsAfterSelf().First();
                Assert.Equal("array", fields.Name.LocalName);
                Assert.Equal("experience", fields.Element("string")!.Value);
                posts++;
                return GridFixture.Ok(posts switch
                {
                    1 => $"<llsd><map><key>experience</key><uuid>{experience:D}</uuid></map></llsd>",
                    2 => "<llsd><map/></llsd>",
                    // The grid answers <undef /> for a plain script; the viewer treats it as "no experience".
                    _ => "<llsd><undef /></llsd>",
                });
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.Equal(experience, await client.Objects.GetScriptExperienceAsync(objectId, itemId, token));
                Assert.Null(await client.Objects.GetScriptExperienceAsync(objectId, itemId, token));
                Assert.Null(await client.Objects.GetScriptExperienceAsync(objectId, itemId, token));

                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Objects.GetScriptExperienceAsync(Guid.Empty, itemId, token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Objects.GetScriptExperienceAsync(objectId, Guid.Empty, token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GetMetadataWithoutTheCapabilityReportsCapabilityNotGranted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<GridException>(() =>
                    client.Objects.GetScriptExperienceAsync(Guid.NewGuid(), Guid.NewGuid(), token));
                Assert.Equal(GridErrorCode.CapabilityNotGranted, error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
