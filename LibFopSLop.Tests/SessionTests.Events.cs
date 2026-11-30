using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task EventQueueRetriesUnexpectedFailuresBeyondThreeWithIncreasingBackoff()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var poll = await grid.Polls.Reader.ReadAsync(token);
                for (var attempt = 0; attempt < 5; attempt++)
                {
                    Assert.Equal("undef", poll.Ack.Name.LocalName);
                    poll.Batch.SetException(new HttpRequestException(null, null, System.Net.HttpStatusCode.InternalServerError));
                    var wait = TimeSpan.FromSeconds(1 + 3 * attempt);
                    await WaitForAsync(() => grid.Clock.HasOneShotTimer(wait), token);
                    grid.Clock.Advance(wait);
                    poll = await grid.Polls.Reader.ReadAsync(token);
                }

                // Five retries are past the old three-failure limit; the queue is still polling.
                var logout = client.DisconnectAsync(token);
                await grid.Simulator.ExpectAsync(MessageId.LogoutRequest, token);
                await poll.Canceled.Task.WaitAsync(token);
                grid.Simulator.Send(MessageId.LogoutReply, 104, LogoutBody());
                Assert.Equal(LogoutOutcome.PeerConfirmed, await logout);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
        [Fact]
        public async Task EventInfoRequestReturnsTheEventRecordAndIgnoresForeignReplies()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var requesting = client.Directory.GetEventInfoAsync(4242, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.EventInfoRequest, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(4242u, BitConverter.ToUInt32(request.Body, 32));

                var foreign = EventReplyBody(GridFixture.Session, 4242, "Foreign");
                grid.Simulator.Send(MessageId.EventInfoReply, 160, foreign, PacketFlags.Reliable);
                var answer = EventReplyBody(GridFixture.Agent, 4242, "Fixture Concert");
                grid.Simulator.Send(MessageId.EventInfoReply, 161, answer, PacketFlags.Reliable);
                var info = await requesting;
                Assert.Equal(4242u, info.EventId);
                Assert.Equal("Fixture Concert", info.Name);
                Assert.Equal((1_700_000_000u, 3600u, 250u, 10u), (info.DateUtc, info.Duration, info.Cover, info.Amount));
                Assert.Equal((128.5, 64.25, 21.0), (info.GlobalX, info.GlobalY, info.GlobalZ));

                await client.Directory.SetEventNotificationAsync(4242, add: true, token);
                var add = await grid.Simulator.ExpectAsync(MessageId.EventNotificationAddRequest, token);
                Assert.Equal(4242u, BitConverter.ToUInt32(add.Body, 32));
                await client.Directory.SetEventNotificationAsync(4242, add: false, token);
                var remove = await grid.Simulator.ExpectAsync(MessageId.EventNotificationRemoveRequest, token);
                Assert.Equal(4242u, BitConverter.ToUInt32(remove.Body, 32));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EventInfoRequestTimesOutWhenTheDatasourceIsSilent()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var requesting = client.Directory.GetEventInfoAsync(99, token);
                await grid.Simulator.ExpectAsync(MessageId.EventInfoRequest, token);
                var clock = grid.Clock;
                var failure = Assert.ThrowsAsync<RegionException>(() => requesting);
                for (var attempt = 0; attempt < 60 && failure.IsCompleted == false; attempt++)
                {
                    clock.Advance(TimeSpan.FromSeconds(1));
                    await Task.Delay(5, token);
                }

                Assert.Equal("EventInfoTimeout", (await failure).Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EventNotificationStateIsSeededFromLoginAndUpdatedByAddRemove()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var login = new LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode,
                GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed)
            {
                EventNotifications =
                [
                    new LibFopSLop.Protocol.Http.LoginEventNotification(11, "Fixture event", "2026-11-29 12:00", 1_700_000_000),
                    new LibFopSLop.Protocol.Http.LoginEventNotification(22, "Second event", "2026-11-30 12:00", 1_700_100_000),
                ],
            };
            await using var client = grid.CreateClient(enableDisplayNames: false, login: login);
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.Equal(new uint[] { 11, 22 }, client.Agent.EventNotificationIds);

                await client.Directory.SetEventNotificationAsync(33, add: true, token);
                var add = await grid.Simulator.ExpectAsync(MessageId.EventNotificationAddRequest, token);
                Assert.Equal(33u, BitConverter.ToUInt32(add.Body, 32));
                Assert.Equal(new uint[] { 11, 22, 33 }, client.Agent.EventNotificationIds);

                await client.Directory.SetEventNotificationAsync(11, add: false, token);
                var remove = await grid.Simulator.ExpectAsync(MessageId.EventNotificationRemoveRequest, token);
                Assert.Equal(11u, BitConverter.ToUInt32(remove.Body, 32));
                Assert.Equal(new uint[] { 22, 33 }, client.Agent.EventNotificationIds);

                // Removing an event the agent is not subscribed to sends nothing, matching LLEventNotifier::remove.
                await client.Directory.SetEventNotificationAsync(44, add: false, token);
                grid.Simulator.Send(MessageId.StartPingCheck, 162, [3, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.EventNotificationRemoveRequest,
                    TimeSpan.FromMilliseconds(250), token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] EventReplyBody(Guid agent, uint eventId, string name)
        {
            var body = new List<byte>();
            body.AddRange(agent.ToByteArray(bigEndian: true));
            body.AddRange(BitConverter.GetBytes(eventId));
            AddString8(body, "Fixture Creator");
            AddString8(body, name);
            AddString8(body, "Music");
            AddString16(body, "Fixture description");
            AddString8(body, "2026-11-28 12:00");
            body.AddRange(BitConverter.GetBytes(1_700_000_000u));
            body.AddRange(BitConverter.GetBytes(3600u));
            body.AddRange(BitConverter.GetBytes(250u));
            body.AddRange(BitConverter.GetBytes(10u));
            AddString8(body, "Sandbox Island");
            body.AddRange(BitConverter.GetBytes(128.5));
            body.AddRange(BitConverter.GetBytes(64.25));
            body.AddRange(BitConverter.GetBytes(21.0));
            body.AddRange(BitConverter.GetBytes(0x1u));
            return body.ToArray();
        }

        private static void AddString16(List<byte> body, string value)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(value);
            body.AddRange(BitConverter.GetBytes(checked((ushort)(bytes.Length + 1))));
            body.AddRange(bytes);
            body.Add(0);
        }
    }
}