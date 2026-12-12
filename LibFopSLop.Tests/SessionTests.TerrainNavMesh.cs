using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task TerrainNavMeshPropertiesReadsTheTerrainLinkset()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var gets = 0;
            grid.TerrainNavMeshPropertiesHandler = (request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                gets++;
                return Task.FromResult(GridFixture.Ok(gets == 1
                    ? """
                      <llsd><map>
                      <key>phantom</key><boolean>false</boolean>
                      <key>navmesh_category</key><integer>0</integer>
                      <key>can_be_volume</key><boolean>false</boolean>
                      <key>A</key><integer>10</integer><key>B</key><integer>20</integer>
                      <key>C</key><integer>30</integer><key>D</key><integer>40</integer>
                      </map></llsd>
                      """
                    : "<llsd><map><key>A</key><integer>1</integer></map></llsd>"));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var terrain = await client.Features.GetPathfindingTerrainLinksetAsync(token);
                Assert.Equal(new PathfindingTerrainLinkset(PathfindingLinksetUse.Walkable, false, 10, 20, 30, 40), terrain);

                // A response without a category leaves the use unknown; the coefficients still parse.
                var sparse = await client.Features.GetPathfindingTerrainLinksetAsync(token);
                Assert.Equal(PathfindingLinksetUse.Unknown, sparse.Use);
                Assert.Equal((1, 0, 0, 0), (sparse.WalkabilityA, sparse.WalkabilityB, sparse.WalkabilityC, sparse.WalkabilityD));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task TerrainNavMeshPropertiesPutsOnlyChangedCoefficients()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var puts = new List<XElement>();
            grid.TerrainNavMeshPropertiesHandler = async (request, ct) =>
            {
                if (request.Method == HttpMethod.Get)
                {
                    return GridFixture.Ok("""
                        <llsd><map>
                        <key>phantom</key><boolean>false</boolean>
                        <key>navmesh_category</key><integer>0</integer>
                        <key>can_be_volume</key><boolean>false</boolean>
                        <key>A</key><integer>10</integer><key>B</key><integer>20</integer>
                        <key>C</key><integer>30</integer><key>D</key><integer>40</integer>
                        </map></llsd>
                        """);
                }

                Assert.Equal(HttpMethod.Put, request.Method);
                puts.Add(XElement.Parse(await request.Content!.ReadAsStringAsync(ct)));
                return GridFixture.Ok("<llsd><map/></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Features.SetPathfindingTerrainLinksetAsync(walkabilityA: 60, walkabilityB: 20, cancellationToken: token);

                var body = Assert.Single(puts).Element("map")!;
                var keys = body.Elements("key").Select(key => key.Value).ToArray();
                Assert.Equal(["A"], keys);
                Assert.Equal("60", body.Elements("key").Single().ElementsAfterSelf().First().Value);

                // No changed coefficients means no PUT.
                await client.Features.SetPathfindingTerrainLinksetAsync(walkabilityA: 10, walkabilityD: 40, cancellationToken: token);
                Assert.Single(puts);

                // Out-of-range values are clamped like the viewer.
                await client.Features.SetPathfindingTerrainLinksetAsync(walkabilityC: 250, cancellationToken: token);
                Assert.Equal("100", puts[1].Element("map")!.Elements("key").Single().ElementsAfterSelf().First().Value);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task TerrainNavMeshPropertiesUsesDefaultsForAnUndefinedAnswer()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.TerrainNavMeshPropertiesHandler = (_, _) => Task.FromResult(GridFixture.Ok("<llsd><undef /></llsd>"));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                // LLPathfindingLinkset's terrain constructor defaults to unknown use and zero coefficients.
                Assert.Equal(new PathfindingTerrainLinkset(PathfindingLinksetUse.Unknown, false, 0, 0, 0, 0),
                    await client.Features.GetPathfindingTerrainLinksetAsync(token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task TerrainNavMeshPropertiesWithoutTheCapabilityReportsCapabilityNotGranted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<GridException>(() =>
                    client.Features.GetPathfindingTerrainLinksetAsync(token));
                Assert.Equal(GridErrorCode.CapabilityNotGranted, error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
