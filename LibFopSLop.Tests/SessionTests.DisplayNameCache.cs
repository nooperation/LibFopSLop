using System.Net.Http.Headers;
using LibFopSLop.Client;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task DisplayNamesHonorCacheControlMaxAge()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var resident = new Guid("11111111-2222-3333-4444-555555555555");
            var lookups = 0;
            grid.LookupHandler = (_, _) =>
            {
                lookups++;
                var response = GridFixture.Ok($"""
                    <llsd><map><key>agents</key><array><map><key>id</key><uuid>{resident:D}</uuid>
                    <key>username</key><string>resident.user</string>
                    <key>display_name</key><string>Resident User</string></map></array></map></llsd>
                    """);
                response.Headers.CacheControl = new CacheControlHeaderValue
                {
                    MaxAge = TimeSpan.FromSeconds(lookups == 1 ? 30 : 0),
                };
                return Task.FromResult(response);
            };
            await using var client = grid.CreateClient(enableDisplayNames: true);
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.Equal(resident, (await client.Names.GetAsync(resident, token)).AgentId);
                Assert.Equal(1, lookups);

                // A second read inside max-age is served from the local cache.
                Assert.Equal("Resident User", (await client.Names.GetAsync(resident, token)).DisplayName);
                Assert.Equal(1, lookups);

                // max-age is measured from the answer; after it elapses the cap is queried again.
                grid.Clock.Advance(TimeSpan.FromSeconds(31));
                Assert.Equal("Resident User", (await client.Names.GetAsync(resident, token)).DisplayName);
                Assert.Equal(2, lookups);

                // The second answer carried max-age=0, so the next read re-requests immediately.
                Assert.Equal("Resident User", (await client.Names.GetAsync(resident, token)).DisplayName);
                Assert.Equal(3, lookups);

                var many = await client.Names.GetManyAsync([resident], token);
                Assert.Equal(resident, Assert.Single(many).AgentId);
                Assert.Equal(4, lookups);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
