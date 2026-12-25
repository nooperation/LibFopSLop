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
                Assert.Equal(0u, flags & DirFindFlags.IncludeNewViewer);
                Assert.Equal(10, BitConverter.ToInt32(request.Body, 53 + textSize));

                var personId = new Guid("77777777-6666-5555-4444-333333333333");
                grid.Simulator.Send(MessageId.DirPeopleReply, 106, PeopleReplyBody(GridFixture.Agent, queryId, [("Fixture", "Bot", "Testers", true, 42)]), PacketFlags.Reliable);
                await AdvanceDelayAsync(grid, token, TimeSpan.FromMilliseconds(500));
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
        public async Task DirPeopleReplyAccumulatesPacketsUntilTheQuietWindow()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var searching = client.Directory.FindPeopleAsync("fixture", cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.DirFindQuery, token);
                var queryId = new Guid(request.Body.AsSpan(32, 16), bigEndian: true);
                grid.Simulator.Send(MessageId.DirPeopleReply, 106, PeopleReplyBody(GridFixture.Agent, queryId, [("First", "Page", "Testers", true, 1)]), PacketFlags.Reliable);
                while (grid.Clock.HasOneShotTimer(TimeSpan.FromMilliseconds(500)) == false)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                }

                // The first quiet window is not over when the second page arrives; it restarts.
                grid.Clock.Advance(TimeSpan.FromMilliseconds(300));
                grid.Simulator.Send(MessageId.DirPeopleReply, 107, PeopleReplyBody(GridFixture.Agent, queryId, [("Second", "Page", "Testers", false, 2)]), PacketFlags.Reliable);
                await AdvanceDelayAsync(grid, token, TimeSpan.FromMilliseconds(500));
                var people = await searching;
                Assert.Equal(2, people.Count);
                Assert.Equal(["First", "Second"], people.Select(person => person.FirstName));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LegacyAvatarPickerAccumulatesPagesUntilTheQuietWindow()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var searching = client.Names.SearchLegacyAsync("fixture", token);
                var request = await grid.Simulator.ExpectAsync(MessageId.AvatarPickerRequest, token);
                var queryId = new Guid(request.Body.AsSpan(32, 16), bigEndian: true);
                var firstId = Guid.NewGuid();
                var secondId = Guid.NewGuid();
                grid.Simulator.Send(MessageId.AvatarPickerReply, 106, PickerReplyBody(GridFixture.Agent, queryId, [(firstId, "First", "Page")]), PacketFlags.Reliable);
                while (grid.Clock.HasOneShotTimer(TimeSpan.FromMilliseconds(500)) == false)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                }

                grid.Clock.Advance(TimeSpan.FromMilliseconds(300));
                grid.Simulator.Send(MessageId.AvatarPickerReply, 107, PickerReplyBody(GridFixture.Agent, queryId, [(Guid.Empty, "No", "Body"), (secondId, "Second", "Page")]), PacketFlags.Reliable);
                await AdvanceDelayAsync(grid, token, TimeSpan.FromMilliseconds(500));
                var names = await searching;
                Assert.Equal([firstId, secondId], names.Select(name => name.AgentId));
                Assert.Equal(["First Page", "Second Page"], names.Select(name => $"{name.FirstName} {name.LastName}"));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] PickerReplyBody(Guid agent, Guid queryId, (Guid Id, string First, string Last)[] rows)
        {
            var body = new System.Collections.Generic.List<byte>();
            body.AddRange(agent.ToByteArray(bigEndian: true));
            body.AddRange(queryId.ToByteArray(bigEndian: true));
            body.Add(checked((byte)rows.Length));
            foreach (var row in rows)
            {
                body.AddRange(row.Id.ToByteArray(bigEndian: true));
                AddString8(body, row.First);
                AddString8(body, row.Last);
            }

            return body.ToArray();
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
                await AdvanceDelayAsync(grid, token, TimeSpan.FromMilliseconds(500));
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

                grid.Simulator.Send(MessageId.DirPlacesReply, 106, PlacesReplyBody(GridFixture.Agent, queryId, [("Sandbox Park", true, false, 12.5f)], [0x1u]), PacketFlags.Reliable);
                await AdvanceDelayAsync(grid, token, TimeSpan.FromMilliseconds(500));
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
        public async Task DirEventsQueryBuildsTheViewerDateCategoryPrefix()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var flags = DirFindFlags.DateEvents | DirFindFlags.IncludePg | DirFindFlags.IncludeMature;
                var searching = client.Directory.FindEventsAsync("music", "u", 3, flags, cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.DirFindQuery, token);
                var queryId = new Guid(request.Body.AsSpan(32, 16), bigEndian: true);
                var textSize = request.Body[48];
                Assert.Equal("u|3|music", System.Text.Encoding.UTF8.GetString(request.Body, 49, textSize - 1));
                Assert.Equal(flags, BitConverter.ToUInt32(request.Body, 49 + textSize));
                grid.Simulator.Send(MessageId.DirEventsReply, 106, EventsReplyBody(GridFixture.Agent, queryId, [], [0x2u]));
                await AdvanceDelayAsync(grid, token, TimeSpan.FromMilliseconds(500));
                Assert.Empty(await searching);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("A", "A", DirFindFlags.IncludePg | DirFindFlags.IncludeMature | DirFindFlags.IncludeAdult)]
        [InlineData("A", "M", DirFindFlags.IncludePg | DirFindFlags.IncludeMature)]
        [InlineData("M", "A", DirFindFlags.IncludePg | DirFindFlags.IncludeMature)]
        [InlineData("A", "PG", DirFindFlags.IncludePg)]
        public async Task APlainEventSearchCoversEveryRatingTheResidentChose(string maximum, string preferred, uint ratings)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var login = new Protocol.Http.LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode, GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed)
            {
                AgentAccessMax = maximum,
                AgentRegionAccess = preferred,
            };
            await using var client = grid.CreateClient(enableDisplayNames: false, login: login);
            try
            {
                await grid.ConnectAsync(client, token);
                var searching = client.Directory.FindEventsAsync("music", cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.DirFindQuery, token);
                var queryId = new Guid(request.Body.AsSpan(32, 16), bigEndian: true);
                var textSize = request.Body[48];
                Assert.Equal("u|0|music", System.Text.Encoding.UTF8.GetString(request.Body, 49, textSize - 1));
                Assert.Equal(DirFindFlags.DateEvents | ratings, BitConverter.ToUInt32(request.Body, 49 + textSize));
                grid.Simulator.Send(MessageId.DirEventsReply, 106, EventsReplyBody(GridFixture.Agent, queryId, [], [0x2u]));
                await AdvanceDelayAsync(grid, token, TimeSpan.FromMilliseconds(500));
                Assert.Empty(await searching);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DirPlacesStatusOnlyReplyIsPublishedAndMaturityFlagsAreAccepted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var statuses = client.Subscribe<DirectoryQueryStatusEvent>();
            await using var reader = statuses.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var flags = DirFindFlags.IncludePg | DirFindFlags.IncludeMature | DirFindFlags.IncludeAdult | DirFindFlags.DwellSort;
                var searching = client.Directory.FindPlacesAsync("banned", flags, cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.DirPlacesQuery, token);
                var queryId = new Guid(request.Body.AsSpan(32, 16), bigEndian: true);
                var textSize = request.Body[48];
                Assert.Equal(flags, BitConverter.ToUInt32(request.Body, 49 + textSize));
                grid.Simulator.Send(MessageId.DirPlacesReply, 106, PlacesReplyBody(GridFixture.Agent, queryId, [], [0x2u]), PacketFlags.Reliable);
                var status = await ExpectEventAsync<DirectoryQueryStatusEvent>(reader, item => item.QueryId == queryId && item.Kind == DirectoryQueryKind.Places);
                Assert.Equal([0x2u], status.Statuses);
                await AdvanceDelayAsync(grid, token, TimeSpan.FromMilliseconds(500));
                Assert.Empty(await searching);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DirClassifiedQuerySendsPackedFlagsAndPairsRowsWithStatuses()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var searching = client.Directory.FindClassifiedsAsync("music", category: 7, includeMature: false, includeAdult: true, cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.DirClassifiedQuery, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                var queryId = new Guid(request.Body.AsSpan(32, 16), bigEndian: true);
                var textSize = request.Body[48];
                Assert.Equal("music", System.Text.Encoding.UTF8.GetString(request.Body, 49, textSize - 1));
                var offset = 49 + textSize;
                Assert.Equal((uint)(ClassifiedFlags.QueryIncludePg | ClassifiedFlags.QueryIncludeAdult | ClassifiedFlags.Mature), BitConverter.ToUInt32(request.Body, offset));
                Assert.Equal(7u, BitConverter.ToUInt32(request.Body, offset + 4));
                Assert.Equal(0, BitConverter.ToInt32(request.Body, offset + 8));

                grid.Simulator.Send(MessageId.DirClassifiedReply, 107, ClassifiedReplyBody(GridFixture.Agent, queryId,
                    [("Live Music", 0x20, 1_700_000_000u, 1_700_086_400u, 50)], [0x8u]), PacketFlags.Reliable);
                await AdvanceDelayAsync(grid, token, TimeSpan.FromMilliseconds(500));
                var classifieds = await searching;
                Assert.Single(classifieds);
                Assert.Equal("Live Music", classifieds[0].Name);
                Assert.Equal(0x20, classifieds[0].ClassifiedFlags);
                Assert.True(classifieds[0].IsAutoRenew);
                Assert.False(classifieds[0].IsMature);
                Assert.Equal(50, classifieds[0].PriceForListing);
                Assert.Equal(0x8u, classifieds[0].Status);
                Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), classifieds[0].CreationDate);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SimAlertMessagesUpdateHealthFrozenStateAndCollisions()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.Null(client.Regions.Health);
                Assert.False(client.Regions.IsFrozen);
                using var health = client.Subscribe<SimHealthEvent>();
                await using var healthReader = health.ReadAllAsync(token).GetAsyncEnumerator(token);
                using var frozen = client.Subscribe<FrozenStateChangedEvent>();
                await using var frozenReader = frozen.ReadAllAsync(token).GetAsyncEnumerator(token);
                using var collisions = client.Subscribe<CollisionAlertEvent>();
                await using var collisionReader = collisions.ReadAllAsync(token).GetAsyncEnumerator(token);

                grid.Simulator.Send(MessageId.HealthMessage, 120, BitConverter.GetBytes(87.5f), PacketFlags.None);
                var healthEvent = await ReadSubscribedAsync(healthReader);
                Assert.Equal(87.5f, healthEvent.Health, 4);
                Assert.Equal(87.5f, client.Regions.Health);

                grid.Simulator.Send(MessageId.ViewerFrozenMessage, 121, [1], PacketFlags.None);
                var frozenEvent = await ReadSubscribedAsync(frozenReader);
                Assert.True(frozenEvent.Frozen);
                Assert.True(client.Regions.IsFrozen);

                var body = new System.Collections.Generic.List<byte> { 1 };
                var victim = new Guid("11111111-2222-3333-4444-555555555555");
                var perp = new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa");
                body.AddRange(victim.ToByteArray(bigEndian: true));
                body.AddRange(perp.ToByteArray(bigEndian: true));
                body.AddRange(BitConverter.GetBytes(1_700_000_123u));
                body.AddRange(BitConverter.GetBytes(2.5f));
                body.Add(3);
                grid.Simulator.Send(MessageId.MeanCollisionAlert, 122, body.ToArray(), PacketFlags.None);
                var collisionEvent = await ReadSubscribedAsync(collisionReader);
                var row = Assert.Single(collisionEvent.Collisions);
                Assert.Equal((victim, perp, 1_700_000_123u, 2.5f, (byte)3), (row.Victim, row.Perpetrator, row.Time, row.Magnitude, row.CollisionType));

                // A repeated state must not publish a second frozen event.
                grid.Simulator.Send(MessageId.ViewerFrozenMessage, 123, [1], PacketFlags.None);
                grid.Simulator.Send(MessageId.HealthMessage, 124, BitConverter.GetBytes(50f), PacketFlags.None);
                await ReadSubscribedAsync(healthReader);
                Assert.Equal(50f, client.Regions.Health);
                Assert.True(client.Regions.IsFrozen);

                grid.Simulator.Send(MessageId.ViewerFrozenMessage, 125, [0], PacketFlags.None);
                Assert.False((await ReadSubscribedAsync(frozenReader)).Frozen);
                Assert.False(client.Regions.IsFrozen);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static async Task<T> ReadSubscribedAsync<T>(System.Collections.Generic.IAsyncEnumerator<T> reader)
        {
            Assert.True(await reader.MoveNextAsync());
            return reader.Current;
        }

        private static byte[] ClassifiedReplyBody(Guid agent, Guid queryId, (string Name, byte Flags, uint CreationDate, uint ExpirationDate, int Price)[] rows, uint[] statuses)
        {
            var classifiedId = new Guid("9a9a9a9a-1111-2222-3333-444444444444");
            var body = new System.Collections.Generic.List<byte>();
            body.AddRange(agent.ToByteArray(bigEndian: true));
            body.AddRange(queryId.ToByteArray(bigEndian: true));
            body.Add(checked((byte)rows.Length));
            foreach (var row in rows)
            {
                body.AddRange(classifiedId.ToByteArray(bigEndian: true));
                AddString8(body, row.Name);
                body.Add(row.Flags);
                body.AddRange(BitConverter.GetBytes(row.CreationDate));
                body.AddRange(BitConverter.GetBytes(row.ExpirationDate));
                body.AddRange(BitConverter.GetBytes(row.Price));
            }

            body.Add(checked((byte)statuses.Length));
            foreach (var status in statuses)
            {
                body.AddRange(BitConverter.GetBytes(status));
            }

            return body.ToArray();
        }
        private static byte[] EventsReplyBody(Guid agent, Guid queryId, (string Name, uint EventId, string Date, uint UnixTime, uint EventFlags)[] rows, uint[] statuses)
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

        private static byte[] PlacesReplyBody(Guid agent, Guid queryId, (string Name, bool ForSale, bool Auction, float Dwell)[] rows, uint[] statuses)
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
