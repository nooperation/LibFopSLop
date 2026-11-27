using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task DirFindQueryIsSentAndPeopleReplyIsMatchedByQueryId()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var searching = client.Directory.FindPeopleAsync("fixture", start: 10, onlineOnly: true, cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.DirFindQuery, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                var queryId = new Guid(request.Body.AsSpan(32, 16), bigEndian: true);
                Assert.NotEqual(Guid.Empty, queryId);
                var textSize = request.Body[48];
                Assert.Equal((byte)8, textSize);
                Assert.Equal("fixture", System.Text.Encoding.UTF8.GetString(request.Body, 49, textSize - 1));
                var flags = BitConverter.ToUInt32(request.Body, 49 + textSize);
                Assert.True((flags & DirFindFlags.People) != 0);
                Assert.True((flags & DirFindFlags.Online) != 0);
                Assert.Equal(DirFindFlags.IncludeNewViewer, flags & DirFindFlags.IncludeNewViewer);
                Assert.Equal(10, BitConverter.ToInt32(request.Body, 53 + textSize));

                var personId = new Guid("77777777-6666-5555-4444-333333333333");
                grid.Simulator.Send(MessageId.DirPeopleReply, 106, PeopleReplyBody(GridFixture.Agent, queryId, [("Fixture", "Bot", "Testers", true, 42)]), PacketFlags.Reliable);
                var people = await searching;
                Assert.Single(people);
                Assert.Equal(personId, people[0].AgentId);
                Assert.Equal("Fixture", people[0].FirstName);
                Assert.Equal("Fixture Bot", people[0].DisplayName);
                Assert.True(people[0].Online);
                Assert.Equal(42, people[0].Reputation);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DirGroupsReplyIsMatchedAndForeignRepliesAreIgnored()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var searching = client.Directory.FindGroupsAsync("coders", cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.DirFindQuery, token);
                var queryId = new Guid(request.Body.AsSpan(32, 16), bigEndian: true);
                var groupId = new Guid("12341234-5678-5678-5678-123412341234");

                // A reply for a different query id and a reply for a different agent must both be ignored.
                grid.Simulator.Send(MessageId.DirGroupsReply, 106, GroupsReplyBody(GridFixture.Agent, Guid.NewGuid(), []), PacketFlags.Reliable);
                grid.Simulator.Send(MessageId.DirGroupsReply, 107, GroupsReplyBody(Guid.NewGuid(), queryId, []), PacketFlags.Reliable);
                grid.Simulator.Send(MessageId.DirGroupsReply, 108, GroupsReplyBody(GridFixture.Agent, queryId, [(groupId, "Bad Coders", 2, 0.5f)]), PacketFlags.Reliable);
                var groups = await searching;
                Assert.Single(groups);
                Assert.Equal(groupId, groups[0].GroupId);
                Assert.Equal("Bad Coders", groups[0].Name);
                Assert.Equal(2, groups[0].Members);
                Assert.Equal(0.5f, groups[0].SearchOrder, 5);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DirectoryQueryTimesOutWhenTheDatasourceDoesNotAnswer()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var searching = client.Directory.FindPeopleAsync("nobody", cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.DirFindQuery, token);
                await AdvanceDelayAsync(grid, token, TimeSpan.FromSeconds(20));
                var error = await Assert.ThrowsAsync<ObjectException>(() => searching);
                Assert.Equal("DirectoryQueryTimeout", error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DirPlacesQuerySendsCategoryAndPairsRowsWithStatuses()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var searching = client.Directory.FindPlacesAsync("sandbox", category: 3, cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.DirPlacesQuery, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                var queryId = new Guid(request.Body.AsSpan(32, 16), bigEndian: true);
                var textSize = request.Body[48];
                Assert.Equal("sandbox", System.Text.Encoding.UTF8.GetString(request.Body, 49, textSize - 1));
                var flags = BitConverter.ToUInt32(request.Body, 49 + textSize);
                Assert.True((flags & DirFindFlags.IncludePg) != 0);
                Assert.True((flags & DirFindFlags.DwellSort) != 0);
                Assert.Equal((byte)3, request.Body[53 + textSize]);
                // The viewer no longer supports region-name filtering, so the name is an empty string with a zero length.
                Assert.Equal(0, request.Body[54 + textSize]);
                Assert.Equal(0, BitConverter.ToInt32(request.Body, 55 + textSize));

                grid.Simulator.Send(MessageId.DirPlacesReply, 106, PlacesReplyBody(GridFixture.Agent, queryId,
                    [("Sandbox Park", true, false, 12.5f)], [0x1u]), PacketFlags.Reliable);
                var places = await searching;
                Assert.Single(places);
                Assert.Equal("Sandbox Park", places[0].Name);
                Assert.True(places[0].ForSale);
                Assert.False(places[0].Auction);
                Assert.Equal(12.5f, places[0].Dwell, 4);
                Assert.Equal(0x1u, places[0].Status);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DirLandQuerySendsSearchTypeAndMatchesTheReply()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var searching = client.Directory.FindLandAsync(DirLandSearchType.Mainland, DirFindFlags.LimitByPrice, price: 5000, cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.DirLandQuery, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(68, request.Body.Length);
                var queryId = new Guid(request.Body.AsSpan(32, 16), bigEndian: true);
                Assert.Equal(DirFindFlags.LimitByPrice, BitConverter.ToUInt32(request.Body, 48));
                Assert.Equal(DirLandSearchType.Mainland, BitConverter.ToUInt32(request.Body, 52));
                Assert.Equal(5000, BitConverter.ToInt32(request.Body, 56));
                Assert.Equal(0, BitConverter.ToInt32(request.Body, 60));
                Assert.Equal(0, BitConverter.ToInt32(request.Body, 64));

                grid.Simulator.Send(MessageId.DirLandReply, 106, LandReplyBody(GridFixture.Agent, queryId,
                    [("Seaside Lot", false, true, 4000, 1024)]), PacketFlags.Reliable);
                var land = await searching;
                Assert.Single(land);
                Assert.Equal("Seaside Lot", land[0].Name);
                Assert.True(land[0].ForSale);
                Assert.False(land[0].Auction);
                Assert.Equal(4000, land[0].SalePrice);
                Assert.Equal(1024, land[0].ActualArea);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] LandReplyBody(Guid agent, Guid queryId,
            (string Name, bool Auction, bool ForSale, int SalePrice, int ActualArea)[] rows)
        {
            var body = new System.Collections.Generic.List<byte>();
            body.AddRange(agent.ToByteArray(bigEndian: true));
            body.AddRange(queryId.ToByteArray(bigEndian: true));
            body.Add(checked((byte)rows.Length));
            var parcelId = new Guid("fedcbafe-dcba-fedc-bafe-dcbafedcbafe");
            foreach (var row in rows)
            {
                body.AddRange(parcelId.ToByteArray(bigEndian: true));
                AddString8(body, row.Name);
                body.Add(row.Auction ? (byte)1 : (byte)0);
                body.Add(row.ForSale ? (byte)1 : (byte)0);
                body.AddRange(BitConverter.GetBytes(row.SalePrice));
                body.AddRange(BitConverter.GetBytes(row.ActualArea));
            }

            return body.ToArray();
        }

        [Fact]
        public async Task DirEventsReplyIsMatchedAndRowsPairWithStatuses()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var searching = client.Directory.FindEventsAsync("0|live music", cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.DirFindQuery, token);
                var queryId = new Guid(request.Body.AsSpan(32, 16), bigEndian: true);
                var textSize = request.Body[48];
                Assert.Equal("0|live music", System.Text.Encoding.UTF8.GetString(request.Body, 49, textSize - 1));
                var flags = BitConverter.ToUInt32(request.Body, 49 + textSize);
                Assert.True((flags & DirFindFlags.Events) != 0);

                var owner = new Guid("12345678-9abc-def0-1234-56789abcdef0");
                grid.Simulator.Send(MessageId.DirEventsReply, 106, EventsReplyBody(GridFixture.Agent, queryId,
                    [("Live Music Night", 77u, "1/2/2026", 1767312000u, 0x1u)], [0x2u]), PacketFlags.Reliable);
                var events = await searching;
                Assert.Single(events);
                Assert.Equal("Live Music Night", events[0].Name);
                Assert.Equal(77u, events[0].EventId);
                Assert.Equal("1/2/2026", events[0].Date);
                Assert.Equal(1767312000u, events[0].UnixTime);
                Assert.Equal(0x2u, events[0].Status);
                Assert.Equal(owner, events[0].OwnerId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] EventsReplyBody(Guid agent, Guid queryId,
            (string Name, uint EventId, string Date, uint UnixTime, uint EventFlags)[] rows, uint[] statuses)
        {
            var body = new System.Collections.Generic.List<byte>();
            body.AddRange(agent.ToByteArray(bigEndian: true));
            body.AddRange(queryId.ToByteArray(bigEndian: true));
            body.Add(checked((byte)rows.Length));
            var owner = new Guid("12345678-9abc-def0-1234-56789abcdef0");
            foreach (var row in rows)
            {
                body.AddRange(owner.ToByteArray(bigEndian: true));
                AddString8(body, row.Name);
                body.AddRange(BitConverter.GetBytes(row.EventId));
                AddString8(body, row.Date);
                body.AddRange(BitConverter.GetBytes(row.UnixTime));
                body.AddRange(BitConverter.GetBytes(row.EventFlags));
            }

            body.Add(checked((byte)statuses.Length));
            foreach (var status in statuses)
            {
                body.AddRange(BitConverter.GetBytes(status));
            }

            return body.ToArray();
        }

        private static byte[] PlacesReplyBody(Guid agent, Guid queryId,
            (string Name, bool ForSale, bool Auction, float Dwell)[] rows, uint[] statuses)
        {
            var body = new System.Collections.Generic.List<byte>();
            body.AddRange(agent.ToByteArray(bigEndian: true));
            body.Add(1);
            body.AddRange(queryId.ToByteArray(bigEndian: true));
            body.Add(checked((byte)rows.Length));
            var parcelId = new Guid("abcdefab-cdef-abcd-efab-cdefabcdefab");
            foreach (var row in rows)
            {
                body.AddRange(parcelId.ToByteArray(bigEndian: true));
                AddString8(body, row.Name);
                body.Add(row.ForSale ? (byte)1 : (byte)0);
                body.Add(row.Auction ? (byte)1 : (byte)0);
                body.AddRange(BitConverter.GetBytes(row.Dwell));
            }

            body.Add(checked((byte)statuses.Length));
            foreach (var status in statuses)
            {
                body.AddRange(BitConverter.GetBytes(status));
            }

            return body.ToArray();
        }

        private static byte[] PeopleReplyBody(Guid agent, Guid queryId, (string First, string Last, string Group, bool Online, int Reputation)[] rows)
        {
            var personId = new Guid("77777777-6666-5555-4444-333333333333");
            var body = new System.Collections.Generic.List<byte>();
            body.AddRange(agent.ToByteArray(bigEndian: true));
            body.AddRange(queryId.ToByteArray(bigEndian: true));
            body.Add(checked((byte)rows.Length));
            foreach (var row in rows)
            {
                body.AddRange(personId.ToByteArray(bigEndian: true));
                AddString8(body, row.First);
                AddString8(body, row.Last);
                AddString8(body, row.Group);
                body.Add(row.Online ? (byte)1 : (byte)0);
                body.AddRange(BitConverter.GetBytes(row.Reputation));
            }

            return body.ToArray();
        }

        private static byte[] GroupsReplyBody(Guid agent, Guid queryId, (Guid GroupId, string Name, int Members, float SearchOrder)[] rows)
        {
            var body = new System.Collections.Generic.List<byte>();
            body.AddRange(agent.ToByteArray(bigEndian: true));
            body.AddRange(queryId.ToByteArray(bigEndian: true));
            body.Add(checked((byte)rows.Length));
            foreach (var row in rows)
            {
                body.AddRange(row.GroupId.ToByteArray(bigEndian: true));
                AddString8(body, row.Name);
                body.AddRange(BitConverter.GetBytes(row.Members));
                body.AddRange(BitConverter.GetBytes(row.SearchOrder));
            }

            return body.ToArray();
        }

        private static void AddString8(System.Collections.Generic.List<byte> body, string value)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(value);
            body.Add(checked((byte)(bytes.Length + 1)));
            body.AddRange(bytes);
            body.Add(0);
        }
    }
}
