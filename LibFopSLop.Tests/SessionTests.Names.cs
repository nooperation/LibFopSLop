using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task NameRequestsResolveAgentAndGroupNamesThroughTheLegacyCache()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var agentId = new Guid("11111111-aaaa-bbbb-cccc-222222222222");
                var residentId = new Guid("33333333-aaaa-bbbb-cccc-444444444444");
                var groupId = new Guid("55555555-aaaa-bbbb-cccc-666666666666");
                using var resolved = client.Subscribe<AgentNamesResolvedEvent>();
                await using var resolvedReader = resolved.ReadAllAsync(token).GetAsyncEnumerator(token);

                var resolving = client.Names.ResolveAgentNamesAsync([agentId, residentId], token);
                var request = await grid.Simulator.ExpectAsync(MessageId.UUIDNameRequest, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(2, request.Body[0]);
                Assert.Equal(agentId, new Guid(request.Body.AsSpan(1, 16), bigEndian: true));
                Assert.Equal(residentId, new Guid(request.Body.AsSpan(17, 16), bigEndian: true));

                grid.Simulator.Send(MessageId.UUIDNameReply, 130, NameReplyBody([(agentId, "Fixture", "Bot"), (residentId, "Solo Resident", "")]), PacketFlags.Reliable);
                var names = await resolving;
                Assert.Equal(("Fixture", "Bot", "Fixture Bot"), (names[0].FirstName, names[0].LastName, names[0].FullName));
                // The viewer turns an empty last name into "Resident" and trims a duplicated suffix.
                Assert.Equal(("Solo", "Resident", "Solo Resident"), (names[1].FirstName, names[1].LastName, names[1].FullName));
                Assert.True(await resolvedReader.MoveNextAsync());
                Assert.Equal(2, resolvedReader.Current.Names.Count);

                var groupResolving = client.Names.ResolveGroupNameAsync(groupId, token);
                var groupRequest = await grid.Simulator.ExpectAsync(MessageId.UUIDGroupNameRequest, token);
                Assert.Equal(1, groupRequest.Body[0]);
                grid.Simulator.Send(MessageId.UUIDGroupNameReply, 131, GroupNameReplyBody([(groupId, "Bad Coders")]), PacketFlags.Reliable);
                var group = await groupResolving;
                Assert.Equal(("Bad Coders", groupId), (group.Name, group.GroupId));

                // Cached ids answer without another request.
                Assert.Equal("Fixture Bot", client.Names.FindCachedAgentName(agentId)?.FullName);
                Assert.Equal("Bad Coders", client.Names.FindCachedGroupName(groupId)?.Name);
                Assert.Equal("Solo Resident", (await client.Names.ResolveAgentNameAsync(residentId, token)).FullName);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task BulkDisplayNamesFallBackToLegacyNamesForBadIds()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var resolvedId = new Guid("11111111-1111-1111-1111-111111111111");
            var unresolvedId = new Guid("22222222-2222-2222-2222-222222222222");
            grid.LookupHandler = (_, _) => Task.FromResult(GridFixture.Ok($"""
                <llsd><map>
                <key>agents</key><array><map><key>id</key><uuid>{resolvedId:D}</uuid>
                <key>username</key><string>resolved.user</string>
                <key>display_name</key><string>Resolved User</string></map></array>
                <key>bad_ids</key><array><uuid>{unresolvedId:D}</uuid></array>
                </map></llsd>
                """));
            await using var client = grid.CreateClient(enableDisplayNames: true);
            try
            {
                await grid.ConnectAsync(client, token);
                var resolving = client.Names.GetManyAsync([resolvedId, unresolvedId], token);
                var request = await grid.Simulator.ExpectAsync(MessageId.UUIDNameRequest, token);
                Assert.Equal(1, request.Body[0]);
                Assert.Equal(unresolvedId, new Guid(request.Body.AsSpan(1, 16), bigEndian: true));
                grid.Simulator.Send(MessageId.UUIDNameReply, 130,
                    NameReplyBody([(unresolvedId, "Legacy", "Resident")]), PacketFlags.Reliable);
                var names = await resolving;
                Assert.Equal(2, names.Count);
                Assert.Equal((resolvedId, "Resolved User"), (names[0].AgentId, names[0].DisplayName));
                Assert.Equal((unresolvedId, "legacy.resident", "Legacy Resident"),
                    (names[1].AgentId, names[1].Username, names[1].DisplayName));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task NameResolutionTimesOutWhenTheSimulatorNeverAnswers()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var resolving = client.Names.ResolveAgentNameAsync(new Guid("77777777-aaaa-bbbb-cccc-888888888888"), token);
                await grid.Simulator.ExpectAsync(MessageId.UUIDNameRequest, token);
                var clock = grid.Clock;
                var failure = Assert.ThrowsAsync<RegionException>(() => resolving);
                // The deadline timer is created after the request is sent, so advance in steps until it fires.
                for (var attempt = 0; attempt < 60 && failure.IsCompleted == false; attempt++)
                {
                    clock.Advance(TimeSpan.FromSeconds(1));
                    await Task.Delay(5, token);
                }

                var error = await failure;
                Assert.Equal("NameResolutionTimeout", error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task OneNameWithoutAnswerDoesNotCostTheOthers()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var known = new Guid("77777777-aaaa-bbbb-cccc-000000000001");
            var gone = new Guid("77777777-aaaa-bbbb-cccc-000000000002");
            try
            {
                await grid.ConnectAsync(client, token);
                var resolving = client.Names.ResolveAgentNamesAsync([gone, known], token);
                await grid.Simulator.ExpectAsync(MessageId.UUIDNameRequest, token);
                grid.Simulator.Send(MessageId.UUIDNameReply, 130, NameReplyBody([(known, "Known", "Resident")]), PacketFlags.Reliable);
                for (var attempt = 0; attempt < 60 && resolving.IsCompleted == false; attempt++)
                {
                    grid.Clock.Advance(TimeSpan.FromSeconds(1));
                    await Task.Delay(5, token);
                }

                Assert.Equal(known, Assert.Single(await resolving).AgentId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] NameReplyBody((Guid Id, string First, string Last)[] rows)
        {
            var body = new System.Collections.Generic.List<byte> { checked((byte)rows.Length) };
            foreach (var row in rows)
            {
                body.AddRange(row.Id.ToByteArray(bigEndian: true));
                AddString8(body, row.First);
                AddString8(body, row.Last);
            }

            return body.ToArray();
        }

        private static byte[] GroupNameReplyBody((Guid Id, string Name)[] rows)
        {
            var body = new System.Collections.Generic.List<byte> { checked((byte)rows.Length) };
            foreach (var row in rows)
            {
                body.AddRange(row.Id.ToByteArray(bigEndian: true));
                AddString8(body, row.Name);
            }

            return body.ToArray();
        }
    }
}
