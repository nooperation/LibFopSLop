using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task RegionObjectsReadsThePathfindingLinksets()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var id = new Guid("11111111-2222-3333-4444-555555555555");
            var owner = new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa");
            grid.RegionObjectsHandler = (request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                return Task.FromResult(GridFixture.Ok($"""
                    <llsd><map>
                    <key>{id:D}</key><map>
                    <key>name</key><string>Fixture linkset</string>
                    <key>description</key><string>Linkset description</string>
                    <key>owner</key><uuid>{owner:D}</uuid>
                    <key>position</key><array><real>10</real><real>20</real><real>30</real></array>
                    <key>landimpact</key><integer>42</integer>
                    <key>modifiable</key><boolean>true</boolean>
                    <key>is_scripted</key><boolean>true</boolean>
                    <key>phantom</key><boolean>true</boolean>
                    <key>navmesh_category</key><integer>1</integer>
                    <key>can_be_volume</key><boolean>true</boolean>
                    <key>A</key><integer>10</integer><key>B</key><integer>20</integer>
                    <key>C</key><integer>30</integer><key>D</key><integer>40</integer>
                    </map>
                    <key>empty</key><map/>
                    <key>bad</key><string>not a linkset</string>
                    </map></llsd>
                    """));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var linkset = Assert.Single(await client.Features.GetPathfindingLinksetsAsync(token));
                Assert.Equal(new PathfindingLinkset(id, "Fixture linkset", "Linkset description", owner, false,
                    new System.Numerics.Vector3(10, 20, 30), 42, true, true, true, 1, true, 10, 20, 30, 40), linkset);
                Assert.Equal(PathfindingLinksetUse.ExclusionVolume, linkset.Use);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ObjectNavMeshPropertiesPutsOnlyChangedLinksetFields()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var id = new Guid("11111111-2222-3333-4444-555555555555");
            var puts = new List<XElement>();
            grid.RegionObjectsHandler = (_, _) => Task.FromResult(GridFixture.Ok($"""
                <llsd><map><key>{id:D}</key><map>
                <key>name</key><string>Fixture linkset</string>
                <key>position</key><array><real>10</real><real>20</real><real>30</real></array>
                <key>landimpact</key><integer>42</integer>
                <key>modifiable</key><boolean>true</boolean>
                <key>phantom</key><boolean>false</boolean>
                <key>navmesh_category</key><integer>0</integer>
                <key>A</key><integer>50</integer><key>B</key><integer>50</integer>
                <key>C</key><integer>50</integer><key>D</key><integer>50</integer>
                </map></map></llsd>
                """));
            grid.ObjectNavMeshPropertiesHandler = async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Put, request.Method);
                puts.Add(XElement.Parse(await request.Content!.ReadAsStringAsync(ct)));
                return GridFixture.Ok("<llsd><map/></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Features.SetPathfindingLinksetsAsync(
                    [new PathfindingLinksetUpdate(id, PathfindingLinksetUse.StaticObstacle, WalkabilityA: 60,
                        WalkabilityB: 50)], token);

                var body = Assert.Single(puts).Element("map")!;
                var fields = body.Elements("key").Single(key => key.Value == id.ToString("D"))
                    .ElementsAfterSelf().First();
                Assert.Equal("map", fields.Name.LocalName);
                string Value(string key) => fields.Elements("key").Single(item => item.Value == key)
                    .ElementsAfterSelf().First().Value;
                Assert.Equal("false", Value("phantom"));
                Assert.Equal("1", Value("navmesh_category"));
                Assert.Equal("60", Value("A"));
                Assert.Null(fields.Elements("key").SingleOrDefault(item => item.Value == "B"));
                Assert.Null(fields.Elements("key").SingleOrDefault(item => item.Value == "C"));
                Assert.Null(fields.Elements("key").SingleOrDefault(item => item.Value == "D"));

                // No changed fields means no PUT at all.
                await client.Features.SetPathfindingLinksetsAsync(
                    [new PathfindingLinksetUpdate(id, PathfindingLinksetUse.Walkable, WalkabilityA: 50)], token);
                Assert.Single(puts);

                var missing = await Assert.ThrowsAsync<GridException>(() =>
                    client.Features.SetPathfindingLinksetsAsync(
                        [new PathfindingLinksetUpdate(Guid.NewGuid(), PathfindingLinksetUse.Walkable)], token));
                Assert.Equal(GridErrorCode.InvalidCapabilityResponse, missing.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AConcaveLinksetIsNotMadeAVolume()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var id = new Guid("11111111-2222-3333-4444-555555555555");
            var puts = 0;
            grid.RegionObjectsHandler = (_, _) => Task.FromResult(GridFixture.Ok($"""
                <llsd><map><key>{id:D}</key><map>
                <key>name</key><string>Concave</string>
                <key>position</key><array><real>10</real><real>20</real><real>30</real></array>
                <key>landimpact</key><integer>1</integer>
                <key>modifiable</key><boolean>true</boolean>
                <key>can_be_volume</key><boolean>false</boolean>
                <key>phantom</key><boolean>false</boolean>
                <key>navmesh_category</key><integer>0</integer>
                <key>A</key><integer>50</integer><key>B</key><integer>50</integer>
                <key>C</key><integer>50</integer><key>D</key><integer>50</integer>
                </map></map></llsd>
                """));
            grid.ObjectNavMeshPropertiesHandler = (_, _) =>
            {
                puts++;
                return Task.FromResult(GridFixture.Ok("<llsd><map/></llsd>"));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Features.SetPathfindingLinksetsAsync([new PathfindingLinksetUpdate(id, PathfindingLinksetUse.ExclusionVolume)], token);
                Assert.Equal(0, puts);
                await client.Features.SetPathfindingLinksetsAsync([new PathfindingLinksetUpdate(id, PathfindingLinksetUse.DynamicPhantom)], token);
                Assert.Equal(1, puts);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task RegionObjectsTreatsAnUndefinedAnswerAsNoLinksets()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.RegionObjectsHandler = (_, _) => Task.FromResult(GridFixture.Ok("<llsd><undef /></llsd>"));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                // A region without pathfinding answers <undef>; the viewer builds an empty linkset list.
                Assert.Empty(await client.Features.GetPathfindingLinksetsAsync(token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task PathfindingLinksetsWithoutTheCapabilitiesReportCapabilityNotGranted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<GridException>(() =>
                    client.Features.GetPathfindingLinksetsAsync(token));
                Assert.Equal(GridErrorCode.CapabilityNotGranted, error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
