using System.Net;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task MainRegionEventQueueExhaustionForcesDisconnect()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var diagnostics = client.Subscribe<EventQueueDiagnosticEvent>();
            await using var reader = diagnostics.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);

                // Fifteen retries are allowed; the sixteenth consecutive failure forces a disconnect
                // (lleventpoll.cpp:291-350). Each retry waits 1+3n seconds on the session clock, which
                // adds up past the 100 s heartbeat timeout, so answer a ping between retries.
                var poll = await grid.Polls.Reader.ReadAsync(token);
                for (var failure = 0; failure < 16; failure++)
                {
                    poll.Batch.SetException(new HttpRequestException("fixture", null, HttpStatusCode.NotImplemented));
                    if (failure == 15)
                    {
                        break;
                    }

                    var wait = TimeSpan.FromSeconds(1 + 3 * failure);
                    await WaitForAsync(() => grid.Clock.HasOneShotTimer(wait), token);
                    grid.Clock.Advance(wait);
                    grid.Simulator.Send(MessageId.StartPingCheck, (uint)(300 + failure), [42, 0, 0, 0, 0], PacketFlags.None);
                    await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                    poll = await grid.Polls.Reader.ReadAsync(token);
                }

                var exhausted = await ExpectEventAsync<EventQueueDiagnosticEvent>(reader,
                    item => item.Code == "EventQueueFailed");
                Assert.Equal("EventQueueFailed", exhausted.Code);
                await grid.Simulator.ExpectAsync(MessageId.LogoutRequest, token);
                grid.Simulator.Send(MessageId.LogoutReply, 120, LogoutBody());
                Assert.Equal(LogoutOutcome.PeerConfirmed, await client.DisconnectAsync(token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
