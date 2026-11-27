using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task GroupAccountSummaryUsesTheViewerRequestAndEchoesTheInterval()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var group = Guid.Parse("55555555-2222-3333-4444-555555555555");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var requesting = client.Groups.GetAccountSummaryAsync(group, 7, 0, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.GroupAccountSummaryRequest, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(72, request.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(group, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));
                var requestId = new Guid(request.Body.AsSpan(48, 16), bigEndian: true);
                Assert.NotEqual(Guid.Empty, requestId);
                Assert.Equal(7, BitConverter.ToInt32(request.Body, 64));
                Assert.Equal(0, BitConverter.ToInt32(request.Body, 68));
                grid.Simulator.Send(MessageId.GroupAccountSummaryReply, 105,
                    GroupAccountSummaryBody(group, requestId, 7, 0, balance: 1250, credits: 4000, debits: 2750));
                var summary = await requesting;
                Assert.Equal(group, summary.GroupId);
                Assert.Equal(requestId, summary.RequestId);
                Assert.Equal(1250, summary.Balance);
                Assert.Equal(4000, summary.TotalCredits);
                Assert.Equal(2750, summary.TotalDebits);
                Assert.Equal(3, summary.NonExemptMembers);
                Assert.Equal("2026-01-01", summary.StartDate);
                Assert.Equal("2026-02-01", summary.LastTaxDate);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GroupAccountDetailsRejectAnotherIntervalAndPublishUnsolicitedReplies()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var group = Guid.Parse("55555555-2222-3333-4444-666666666666");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<GroupAccountDetailsReceivedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var requesting = client.Groups.GetAccountDetailsAsync(group, 1, 1, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.GroupAccountDetailsRequest, token);
                Assert.Equal(1, BitConverter.ToInt32(request.Body, 64));
                Assert.Equal(1, BitConverter.ToInt32(request.Body, 68));
                var requestId = new Guid(request.Body.AsSpan(48, 16), bigEndian: true);

                // An unsolicited reply for the same group publishes an event and leaves the pending read alone.
                grid.Simulator.Send(MessageId.GroupAccountDetailsReply, 105,
                    GroupAccountDetailsBody(group, Guid.NewGuid(), 1, 1, [("Other", 5)]));
                var observed = await ExpectEventAsync<GroupAccountDetailsReceivedEvent>(reader, item => item.Details.GroupId == group);
                Assert.Equal(5, observed.Details.Total);

                grid.Simulator.Send(MessageId.GroupAccountDetailsReply, 106,
                    GroupAccountDetailsBody(group, requestId, 1, 1, [("Tier payment", -100), ("Land use fee", -25)]));
                var details = await requesting;
                Assert.Equal(-125, details.Total);
                Assert.Equal(2, details.Rows.Count);
                Assert.Equal("Land use fee", details.Rows[1].Description);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GroupAccountTransactionsParseRowsAndTimesOutWithoutAReply()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var group = Guid.Parse("55555555-2222-3333-4444-777777777777");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var requesting = client.Groups.GetAccountTransactionsAsync(group, 30, 0, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.GroupAccountTransactionsRequest, token);
                Assert.Equal(30, BitConverter.ToInt32(request.Body, 64));
                var requestId = new Guid(request.Body.AsSpan(48, 16), bigEndian: true);
                grid.Simulator.Send(MessageId.GroupAccountTransactionsReply, 105,
                    GroupAccountTransactionsBody(group, requestId, 30, 0,
                    [("2026-01-02 03:04", "Resident One", 1, "Object sale", 100)]));
                var transactions = await requesting;
                var row = Assert.Single(transactions.Rows);
                Assert.Equal("Resident One", row.User);
                Assert.Equal(1, row.Type);
                Assert.Equal("Object sale", row.Item);
                Assert.Equal(100, row.Amount);

                var timingOut = client.Groups.GetAccountTransactionsAsync(group, 30, 0, token);
                await grid.Simulator.ExpectAsync(MessageId.GroupAccountTransactionsRequest, token);
                await AdvanceDelayAsync(grid, token, TimeSpan.FromSeconds(20));
                var error = await Assert.ThrowsAsync<GroupException>(() => timingOut);
                Assert.Equal("GroupAccountTransactionsTimeout", error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GroupAccountRepliesWithAnotherIntervalAreRejected()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var group = Guid.Parse("55555555-2222-3333-4444-888888888888");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var requesting = client.Groups.GetAccountSummaryAsync(group, 7, 0, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.GroupAccountSummaryRequest, token);
                var requestId = new Guid(request.Body.AsSpan(48, 16), bigEndian: true);
                grid.Simulator.Send(MessageId.GroupAccountSummaryReply, 105,
                    GroupAccountSummaryBody(group, requestId, 1, 0, 0, 0, 0));
                var error = await Assert.ThrowsAsync<GroupException>(() => requesting);
                Assert.Equal("GroupAccountIntervalMismatch", error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GroupAccountRequestsValidateTheViewerIntervals()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Groups.GetAccountSummaryAsync(Guid.Empty, 7, 0, token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Groups.GetAccountSummaryAsync(GridFixture.Agent, 2, 0, token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Groups.GetAccountDetailsAsync(GridFixture.Agent, 7, 2, token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] GroupAccountSummaryBody(Guid group, Guid requestId, int intervalDays, int currentInterval,
            int balance, int credits, int debits)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write(group.ToByteArray(bigEndian: true));
            writer.Write(requestId.ToByteArray(bigEndian: true));
            writer.Write(intervalDays);
            writer.Write(currentInterval);
            WriteString8(writer, "2026-01-01");
            writer.Write(balance);
            writer.Write(credits);
            writer.Write(debits);
            for (var tax = 0; tax < 10; tax++)
            {
                writer.Write(tax);
            }

            writer.Write(3);
            WriteString8(writer, "2026-02-01");
            WriteString8(writer, "2026-02-02");
            return stream.ToArray();
        }

        private static byte[] GroupAccountDetailsBody(Guid group, Guid requestId, int intervalDays, int currentInterval,
            (string Description, int Amount)[] rows)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write(group.ToByteArray(bigEndian: true));
            writer.Write(requestId.ToByteArray(bigEndian: true));
            writer.Write(intervalDays);
            writer.Write(currentInterval);
            WriteString8(writer, "2026-01-01");
            writer.Write(checked((byte)rows.Length));
            foreach (var row in rows)
            {
                WriteString8(writer, row.Description);
                writer.Write(row.Amount);
            }

            return stream.ToArray();
        }

        private static byte[] GroupAccountTransactionsBody(Guid group, Guid requestId, int intervalDays,
            int currentInterval, (string Time, string User, int Type, string Item, int Amount)[] rows)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write(group.ToByteArray(bigEndian: true));
            writer.Write(requestId.ToByteArray(bigEndian: true));
            writer.Write(intervalDays);
            writer.Write(currentInterval);
            WriteString8(writer, "2026-01-01");
            writer.Write(checked((byte)rows.Length));
            foreach (var row in rows)
            {
                WriteString8(writer, row.Time);
                WriteString8(writer, row.User);
                writer.Write(row.Type);
                WriteString8(writer, row.Item);
                writer.Write(row.Amount);
            }

            return stream.ToArray();
        }
    }
}
