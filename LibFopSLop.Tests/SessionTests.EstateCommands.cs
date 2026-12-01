using System.Buffers.Binary;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task EstateOwnerCommandSendsTheViewerBodyAndRequiresEstateRights()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var invoice = Guid.NewGuid();

            using (var grid = new NameGrid(GridFixture.Agent, "fixturebot"))
            {
                await using var client = grid.CreateClient(enableDisplayNames: false);
                try
                {
                    await grid.ConnectAsync(client, token, estateManager: true, simOwner: GridFixture.Session);
                    await client.Regions.SendEstateCommandAsync("estatechangeinfo", invoice, ["1", "2"],
                        cancellationToken: token);
                    var command = await grid.Simulator.ExpectAsync(MessageId.EstateOwnerMessage, token);
                    Assert.Equal(89, command.Body.Length);
                    Assert.True(command.Flags.HasFlag(PacketFlags.Reliable));
                    Assert.True(command.Flags.HasFlag(PacketFlags.ZeroCoded));
                    Assert.Equal(GridFixture.Agent, new Guid(command.Body.AsSpan(0, 16), bigEndian: true));
                    Assert.Equal(GridFixture.Session, new Guid(command.Body.AsSpan(16, 16), bigEndian: true));
                    Assert.Equal(Guid.Empty, new Guid(command.Body.AsSpan(32, 16), bigEndian: true));
                    Assert.Equal(17, command.Body[48]);
                    Assert.Equal("estatechangeinfo", Encoding.UTF8.GetString(command.Body, 49, 16));
                    Assert.Equal(invoice, new Guid(command.Body.AsSpan(66, 16), bigEndian: true));
                    Assert.Equal(2, command.Body[82]);
                    Assert.Equal(2, command.Body[83]);
                    Assert.Equal((byte)'1', command.Body[84]);
                    Assert.Equal(0, command.Body[85]);
                    Assert.Equal(2, command.Body[86]);
                    Assert.Equal((byte)'2', command.Body[87]);
                    Assert.Equal(0, command.Body[88]);

                    // An empty parameter list still sends the viewer's single empty row.
                    var emptyInvoice = Guid.NewGuid();
                    await client.Regions.SendEstateCommandAsync("regioninfo", emptyInvoice, cancellationToken: token);
                    var empty = await grid.Simulator.ExpectAsync(MessageId.EstateOwnerMessage, token);
                    Assert.Equal(79, empty.Body.Length);
                    Assert.Equal(1, empty.Body[empty.Body.Length - 2]);
                    Assert.Equal(0, empty.Body[^1]);

                    await Assert.ThrowsAsync<ArgumentException>(() =>
                        client.Regions.SendEstateCommandAsync("", Guid.NewGuid(), cancellationToken: token));

                    // A null invoice is allowed, as the viewer's godlike/telehub requests use it.
                    await client.Regions.SendEstateCommandAsync("regioninfo", Guid.Empty, cancellationToken: token);
                    await grid.Simulator.ExpectAsync(MessageId.EstateOwnerMessage, token);
                }
                finally
                {
                    grid.Simulator.ClosePeer();
                }
            }

            using (var grid = new NameGrid(GridFixture.Agent, "fixturebot"))
            {
                await using var client = grid.CreateClient(enableDisplayNames: false);
                try
                {
                    // A non-estate agent cannot send estate commands.
                    await grid.ConnectAsync(client, token);
                    var denied = await Assert.ThrowsAsync<EstateException>(() =>
                        client.Regions.SendEstateCommandAsync("regioninfo", invoice, cancellationToken: token));
                    Assert.Equal("EstatePermissionRequired", denied.Code);
                    Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.EstateOwnerMessage,
                        TimeSpan.FromMilliseconds(200), token));
                }
                finally
                {
                    grid.Simulator.ClosePeer();
                }
            }
        }

        [Fact]
        public async Task EstateOwnerMessageRepliesAreParsedAndPublished()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<EstateOwnerMessageReceivedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var invoice = Guid.NewGuid();
                var body = SimMessages.EstateOwnerMessage(GridFixture.Agent, GridFixture.Session, "telehub", invoice,
                    ["info", "ui", "1.5"]);
                grid.Simulator.Send(MessageId.EstateOwnerMessage, 230, body, PacketFlags.Reliable);
                var received = await ExpectEventAsync<EstateOwnerMessageReceivedEvent>(reader,
                    item => item.Message.Invoice == invoice);
                Assert.Equal(GridFixture.RegionHandle, received.RegionHandle);
                Assert.Equal("telehub", received.Message.Method);
                Assert.Equal(GridFixture.Agent, received.Message.AgentId);
                Assert.Equal(GridFixture.Session, received.Message.SessionId);
                Assert.Equal(Guid.Empty, received.Message.TransactionId);
                Assert.Equal(["info", "ui", "1.5"], received.Message.Parameters);

                Assert.False(SimMessages.TryReadEstateOwnerMessage(body[..^1], out _));
                Assert.False(SimMessages.TryReadEstateOwnerMessage([.. body, 0], out _));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
