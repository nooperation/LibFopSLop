using LibFopSLop.Client;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task AgentStateReadsCanModifyNavmeshAndAgentStateUpdatePublishesIt()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var calls = 0;
            grid.AgentStateHandler = (request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                calls++;
                return Task.FromResult(calls == 1
                    ? GridFixture.Ok("<llsd><map><key>can_modify_navmesh</key><boolean>true</boolean></map></llsd>")
                    : new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<AgentStateChangedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);

                Assert.True(await client.Features.GetAgentStateAsync(token));
                Assert.True(client.Features.CanModifyNavmesh);
                Assert.True((await ExpectEventAsync<AgentStateChangedEvent>(reader, item => item.CanModifyNavmesh)).CanModifyNavmesh);

                // The viewer reports a failed AgentState request as "cannot rebake".
                Assert.False(await client.Features.GetAgentStateAsync(token));
                Assert.False(client.Features.CanModifyNavmesh);
                Assert.False((await ExpectEventAsync<AgentStateChangedEvent>(reader, item => item.CanModifyNavmesh == false)).CanModifyNavmesh);

                var poll = await grid.Polls.Reader.ReadAsync(token);
                poll.Batch.SetResult(Batch(1, """
                    <map><key>message</key><string>AgentStateUpdate</string><key>body</key><map>
                    <key>can_modify_navmesh</key><boolean>true</boolean></map></map>
                    """));
                Assert.True((await ExpectEventAsync<AgentStateChangedEvent>(reader, item => item.CanModifyNavmesh)).CanModifyNavmesh);
                Assert.True(client.Features.CanModifyNavmesh);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AgentStateWithoutTheCapabilityReportsFalse()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.False(await client.Features.GetAgentStateAsync(token));
                Assert.False(client.Features.CanModifyNavmesh);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
