using System.Buffers.Binary;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task KickUserPublishesTheReasonAndStartsAnOrderlyLogout()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var kicks = client.Subscribe<SimulatorKickEvent>();
            using var logouts = client.Subscribe<LogoutEvent>();
            await using var kickReader = kicks.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var logoutReader = logouts.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var body = KickUserBody("Maintenance");
                Assert.True(SimMessages.TryReadKickUser(body, out var parsed));
                Assert.Equal("Maintenance", parsed.Reason);
                grid.Simulator.Send(MessageId.KickUser, 110, body, PacketFlags.Reliable);
                var kick = await ExpectEventAsync<SimulatorKickEvent>(kickReader, _ => true);
                Assert.Equal("Maintenance", kick.Reason);

                var request = await grid.Simulator.ExpectAsync(MessageId.LogoutRequest, token);
                grid.Simulator.Ack(111, request.Sequence);
                grid.Simulator.Send(MessageId.LogoutReply, 112, LogoutBody());
                var logout = await ExpectEventAsync<LogoutEvent>(logoutReader, _ => true);
                Assert.Equal(LogoutOutcome.PeerConfirmed, logout.Outcome);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] KickUserBody(string reason)
        {
            var reasonBytes = Encoding.UTF8.GetBytes(reason);
            var body = new byte[sizeof(uint) + sizeof(ushort) + 2 * 16 + sizeof(ushort) + reasonBytes.Length];
            BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(sizeof(uint)), 0);
            GridFixture.Agent.TryWriteBytes(body.AsSpan(sizeof(uint) + sizeof(ushort)), bigEndian: true, out _);
            GridFixture.Session.TryWriteBytes(body.AsSpan(sizeof(uint) + sizeof(ushort) + 16), bigEndian: true, out _);
            var reasonOffset = sizeof(uint) + sizeof(ushort) + 32;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(reasonOffset), checked((ushort)reasonBytes.Length));
            reasonBytes.CopyTo(body, reasonOffset + sizeof(ushort));
            return body;
        }
    }
}
