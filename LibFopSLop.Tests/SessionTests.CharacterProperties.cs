using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task CharacterPropertiesReadsThePathfindingCharacters()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var first = new Guid("11111111-2222-3333-4444-555555555555");
            var second = new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa");
            var owner = new Guid("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
            var hollow = new Guid("dddddddd-eeee-ffff-0000-111111111111");
            grid.CharacterPropertiesHandler = (request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                return Task.FromResult(GridFixture.Ok($"""
                    <llsd><map>
                    <key>{first:D}</key><map>
                    <key>name</key><string>Character One</string>
                    <key>description</key><string>First character</string>
                    <key>owner</key><uuid>{owner:D}</uuid>
                    <key>owner_is_group</key><boolean>true</boolean>
                    <key>position</key><array><real>1.5</real><real>2.5</real><real>3.5</real></array>
                    <key>cpu_time</key><real>0.25</real>
                    <key>horizontal</key><boolean>false</boolean>
                    <key>length</key><real>1.8</real>
                    <key>radius</key><real>0.4</real>
                    </map>
                    <key>{second:D}</key><map>
                    <key>name</key><string>Character Two</string>
                    <key>position</key><array><integer>4</integer><integer>5</integer><integer>6</integer></array>
                    </map>
                    <key>not-a-uuid</key><map><key>name</key><string>Ignored</string></map>
                    <key>{hollow:D}</key><string>not an object</string>
                    </map></llsd>
                    """));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var characters = await client.Features.GetPathfindingCharactersAsync(token);
                Assert.Equal(2, characters.Count);
                var character = characters.Single(row => row.Id == first);
                Assert.Equal(new PathfindingCharacter(first, "Character One", "First character", owner, true,
                    new Vector3(1.5f, 2.5f, 3.5f), 0.25f, false, 1.8f, 0.4f), character);

                var partial = characters.Single(row => row.Id == second);
                Assert.Equal(("Character Two", string.Empty, Guid.Empty, false),
                    (partial.Name, partial.Description, partial.OwnerId, partial.OwnerIsGroup));
                Assert.Equal(new Vector3(4, 5, 6), partial.Position);
                Assert.Equal((0f, false, 0f, 0f), (partial.CpuTime, partial.Horizontal, partial.Length, partial.Radius));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task CharacterPropertiesTreatsAnUndefinedAnswerAsNoCharacters()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.CharacterPropertiesHandler = (_, _) => Task.FromResult(GridFixture.Ok("<llsd><undef /></llsd>"));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                // A region without pathfinding answers <undef>; the viewer builds an empty character list.
                Assert.Empty(await client.Features.GetPathfindingCharactersAsync(token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task CharacterPropertiesWithoutTheCapabilityReportsCapabilityNotGranted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<GridException>(() =>
                    client.Features.GetPathfindingCharactersAsync(token));
                Assert.Equal(GridErrorCode.CapabilityNotGranted, error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
