using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task EstateCovenantRequestIsSentAndTheReplyIsReturned()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var requesting = client.Parcels.GetCovenantAsync(token);
                var request = await grid.Simulator.ExpectAsync(MessageId.EstateCovenantRequest, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(32, request.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));

                var covenantId = new Guid("c0c0c0c0-1111-2222-3333-444444444444");
                var owner = new Guid("0000aaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
                grid.Simulator.Send(MessageId.EstateCovenantReply, 106,
                    CovenantBody(covenantId, 1700000000, "Sandbox Island", owner), PacketFlags.Reliable);
                var covenant = await requesting;
                Assert.Equal(covenantId, covenant.CovenantId);
                Assert.Equal(1700000000u, covenant.CovenantTimestamp);
                Assert.Equal("Sandbox Island", covenant.EstateName);
                Assert.Equal(owner, covenant.EstateOwnerId);
                Assert.True(covenant.HasCovenant);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EstateCovenantWithoutACovenantAssetReportsNoCovenant()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<EstateCovenantEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.EstateCovenantReply, 106,
                    CovenantBody(Guid.Empty, 0, "No Covenant Estate", Guid.Empty), PacketFlags.Reliable);
                var observed = await ExpectEventAsync<EstateCovenantEvent>(reader, item => item.Covenant.EstateName == "No Covenant Estate");
                Assert.False(observed.Covenant.HasCovenant);
                Assert.Equal(Guid.Empty, observed.Covenant.CovenantId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] CovenantBody(Guid covenantId, uint timestamp, string estateName, Guid ownerId)
        {
            var nameBytes = System.Text.Encoding.UTF8.GetBytes(estateName);
            var body = new byte[16 + 4 + 1 + nameBytes.Length + 1 + 16];
            covenantId.ToByteArray(bigEndian: true).CopyTo(body, 0);
            BitConverter.TryWriteBytes(body.AsSpan(16), timestamp);
            body[20] = checked((byte)(nameBytes.Length + 1));
            nameBytes.CopyTo(body, 21);
            body[21 + nameBytes.Length] = 0;
            ownerId.ToByteArray(bigEndian: true).CopyTo(body, 22 + nameBytes.Length);
            return body;
        }
    }
}
