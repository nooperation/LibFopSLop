using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task NavMeshGenerationStatusReadsRebakesAndFollowsStatusUpdates()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var region = new Guid("11111111-2222-3333-4444-555555555555");
            var gets = 0;
            var posts = 0;
            grid.NavMeshGenerationStatusHandler = async (request, ct) =>
            {
                if (request.Method == HttpMethod.Get)
                {
                    gets++;
                    return GridFixture.Ok(gets == 1
                        ? $"<llsd><map><key>region_id</key><uuid>{region:D}</uuid><key>version</key><integer>3</integer>" +
                          "<key>status</key><string>building</string></map></llsd>"
                        : "<llsd><map><key>version</key><integer>0</integer><key>status</key><string>complete</string></map></llsd>");
                }

                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType?.MediaType);
                var map = XElement.Parse(await request.Content.ReadAsStringAsync(ct)).Element("map")!;
                Assert.Equal("command", map.Element("key")!.Value);
                Assert.Equal("rebuild", map.Element("string")!.Value);
                posts++;
                return posts == 1
                    ? GridFixture.Ok("<llsd><map/></llsd>")
                    : new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError);
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<NavMeshStatusChangedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);

                var status = await client.Features.GetNavMeshStatusAsync(token);
                Assert.Equal(new NavMeshStatus(region, 3, NavMeshBuildStatus.Building), status);
                Assert.Equal(status, client.Features.CurrentNavMeshStatus);
                Assert.Equal(status, (await ExpectEventAsync<NavMeshStatusChangedEvent>(reader, item => item.Status == status)).Status);

                // The GET form may omit region_id; the current region id is used instead.
                var sparse = await client.Features.GetNavMeshStatusAsync(token);
                Assert.Equal(client.Regions.Current!.RegionId, sparse.RegionId);
                Assert.Equal((0u, NavMeshBuildStatus.Complete), (sparse.Version, sparse.Status));

                Assert.True(await client.Features.RebakeNavMeshAsync(token));
                Assert.False(await client.Features.RebakeNavMeshAsync(token));

                var poll = await grid.Polls.Reader.ReadAsync(token);
                poll.Batch.SetResult(Batch(1, $"""
                    <map><key>message</key><string>NavMeshStatusUpdate</string><key>body</key><map>
                    <key>region_id</key><uuid>{region:D}</uuid><key>version</key><integer>4</integer>
                    <key>status</key><string>pending</string></map></map>
                    """));
                var pushed = await ExpectEventAsync<NavMeshStatusChangedEvent>(reader,
                    item => item.Status.Version == 4);
                Assert.Equal((region, NavMeshBuildStatus.Pending), (pushed.Status.RegionId, pushed.Status.Status));
                Assert.Equal(pushed.Status, client.Features.CurrentNavMeshStatus);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task NavMeshGenerationStatusWithoutTheCapabilityReportsErrors()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<GridException>(() =>
                    client.Features.GetNavMeshStatusAsync(token));
                Assert.Equal(GridErrorCode.CapabilityNotGranted, error.Code);
                Assert.False(await client.Features.RebakeNavMeshAsync(token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
