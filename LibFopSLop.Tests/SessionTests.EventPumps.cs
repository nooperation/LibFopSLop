using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task BufferedSubscriptionKeepsEveryEventInOrderAfterItsChannelFills()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var events = new ClientEventHub();
            using var buffered = events.Subscribe<InventoryItemRemovedEvent>(2).BufferOnOverflow(64);
            var published = new List<InventoryItemRemovedEvent>();
            for (var index = 0; index < 10; index++)
            {
                var update = new InventoryItemRemovedEvent(new Guid(index + 1, 0, 0, new byte[8]));
                published.Add(update);
                Assert.True(events.TryWrite(update));
            }

            Assert.True(events.TryComplete());
            Assert.Equal(8, buffered.OverflowedEvents);
            Assert.Equal(8, buffered.PeakBufferedEvents);

            var delivered = new List<InventoryItemRemovedEvent>();
            await foreach (var update in buffered.ReadAllAsync(token))
            {
                delivered.Add(update);
            }

            // Completion waited for the overflow queue to drain instead of cutting the stream short.
            Assert.Equal(published, delivered);
            Assert.Equal(0, buffered.BufferedEvents);
        }

        [Fact]
        public async Task BufferedSubscriptionFaultsOnlyPastItsBufferCap()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var events = new ClientEventHub();
            using var buffered = events.Subscribe<InventoryItemRemovedEvent>(1).BufferOnOverflow(2);
            for (var index = 0; index < 4; index++)
            {
                Assert.True(events.TryWrite(new InventoryItemRemovedEvent(new Guid(index + 1, 0, 0, new byte[8]))));
            }

            var reader = buffered.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using (reader)
            {
                var seen = 0;
                var failure = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                {
                    while (await reader.MoveNextAsync())
                    {
                        seen++;
                    }
                });
                Assert.Contains("fell behind", failure.Message);
                Assert.Equal(3, seen);
            }
        }

        [Fact]
        public async Task AvatarTexturesRequestSendsTheOfficialGenericMessage()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var sending = client.RequestAvatarTexturesAsync(s_targetAvatar, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.GenericMessage, token);
                await sending;
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                var generic = ReadGenericMessage(request.Body);
                Assert.Equal("avatartexturesrequest", generic.Method);
                Assert.Equal(new[] { s_targetAvatar.ToString("D") }, generic.Parameters);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
