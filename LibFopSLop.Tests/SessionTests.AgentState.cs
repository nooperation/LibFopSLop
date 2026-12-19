using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task EditingAndHideTitleAreIndependentAgentUpdateBits()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);

                // AGENT_STATE_EDITING is 0x10 in State (byte 56); AU_FLAGS_HIDETITLE is 0x01 in Flags (byte 113).
                await client.Movement.SetEditingAsync(true, token);
                var editing = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.Equal(0x10, editing.Body[56]);
                Assert.Equal(0, editing.Body[113]);

                await client.Movement.SetHideGroupTitleAsync(true, token);
                var hidden = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.Equal(0x10, hidden.Body[56]);
                Assert.Equal(1, hidden.Body[113]);

                await client.Movement.SetEditingAsync(false, token);
                var cleared = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.Equal(0, cleared.Body[56]);
                Assert.Equal(1, cleared.Body[113]);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData(1, 0)]
        [InlineData(2, 0)]
        [InlineData(0x04, 2)]
        [InlineData(0x08, 0)]
        public void AgentStateRejectsUndefinedBits(byte state, byte flags)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => MovementClient.ValidateAgentState(state, flags));
        }

        [Fact]
        public void AgentStateAcceptsTheOfficialBits()
        {
            MovementClient.ValidateAgentState(MovementClient.AgentStateTyping | MovementClient.AgentStateEditing, MovementClient.AgentFlagHideTitle);
        }
    }
}
