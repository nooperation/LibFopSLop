using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ClassifiedStatsAndTrackingUseTheirCapabilities()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var classified = Guid.NewGuid();
            var parcel = Guid.NewGuid();
            XElement? statsBody = null;
            XElement? trackBody = null;
            grid.ClassifiedStatsHandler = async (request, cancellationToken) =>
            {
                statsBody = XElement.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                return GridFixture.Ok("""
                    <llsd><map>
                    <key>teleport_clicks</key><integer>1</integer>
                    <key>map_clicks</key><integer>2</integer>
                    <key>profile_clicks</key><integer>3</integer>
                    <key>search_teleport_clicks</key><integer>4</integer>
                    <key>search_map_clicks</key><integer>5</integer>
                    <key>search_profile_clicks</key><integer>6</integer>
                    </map></llsd>
                    """);
            };
            grid.ClassifiedTrackingHandler = async (request, cancellationToken) =>
            {
                trackBody = XElement.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                return GridFixture.Ok("");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var stats = await client.Avatar.GetClassifiedStatsAsync(classified, token);
                Assert.Equal(new ClassifiedStats(1, 2, 3, 4, 5, 6), stats);
                Assert.Equal(classified.ToString("D"), Field(statsBody!, "classified_id"));

                await client.Avatar.TrackClassifiedClickAsync("map", true, classified, parcel, (10.5, 20.5, 30.5),
                    "Fixture Region", token);
                Assert.Equal(("map", "true", classified.ToString("D"), parcel.ToString("D"), "Fixture Region"),
                    (Field(trackBody!, "type"), Field(trackBody!, "from_search"), Field(trackBody!, "classified_id"),
                        Field(trackBody!, "parcel_id"), Field(trackBody!, "region_name")));
                var destination = trackBody!.Element("map")!.Elements("key").Single(element => element.Value == "dest_pos_global")
                    .ElementsAfterSelf().First().Elements("real").Select(element => double.Parse(element.Value)).ToArray();
                Assert.Equal(new[] { 10.5, 20.5, 30.5 }, destination);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }

            static string Field(XElement body, string key)
                => body.Element("map")!.Elements("key").Single(element => element.Value == key).ElementsAfterSelf().First().Value;
        }

        [Fact]
        public async Task ExperienceUpdatePostsThePackageAndReturnsTheServerMap()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var experienceId = Guid.NewGuid();
            XElement? body = null;
            grid.ExperienceUpdateHandler = async (request, cancellationToken) =>
            {
                body = XElement.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                return GridFixture.Ok($"""
                    <llsd><map><key>public_id</key><uuid>{experienceId:D}</uuid>
                    <key>name</key><string>Renamed</string>
                    <key>removed</key><map><key>description</key><boolean>1</boolean></map>
                    </map></llsd>
                    """);
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var fields = new Dictionary<string, LlsdXml.Value>
                {
                    ["name"] = new LlsdXml.Scalar<string>("Renamed"),
                    ["properties"] = new LlsdXml.Scalar<int>(4),
                };
                var updated = await client.Experiences.UpdateAsync(experienceId, fields, token);
                Assert.Equal("Renamed", Assert.IsType<LlsdXml.Scalar<string>>(updated.Entries["name"]).Data);
                Assert.True(Assert.IsType<LlsdXml.Map>(updated.Entries["removed"]).Entries.ContainsKey("description"));
                var map = body!.Element("map")!;
                string Field(string key) => map.Elements("key").Single(element => element.Value == key).ElementsAfterSelf().First().Value;
                Assert.Equal(experienceId.ToString("D"), Field("public_id"));
                Assert.Equal("Renamed", Field("name"));
                Assert.Equal("4", Field("properties"));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
