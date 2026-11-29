using System.Buffers.Binary;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task GroupRoleAssignmentsWaitForAllDistinctPairsAndIgnoreAnotherRequest()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var group = Guid.NewGuid();
            var first = new GroupRoleMember(Guid.Empty, Guid.NewGuid());
            var second = new GroupRoleMember(Guid.NewGuid(), first.AgentId);
            try
            {
                await grid.ConnectAsync(client, token);
                var lookup = client.Groups.GetRoleMembersAsync(group, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.GroupRoleMembersRequest, token);
                var page = new byte[85];
                request.Body.AsSpan(0, 16).CopyTo(page);
                request.Body.AsSpan(32, 16).CopyTo(page.AsSpan(16));
                Guid.NewGuid().TryWriteBytes(page.AsSpan(32), bigEndian: true, out _);
                page[48] = 2;
                page[52] = 1;
                second.RoleId.TryWriteBytes(page.AsSpan(53), bigEndian: true, out _);
                second.AgentId.TryWriteBytes(page.AsSpan(69), bigEndian: true, out _);
                grid.Simulator.Send(MessageId.GroupRoleMembersReply, 104, page);

                request.Body.AsSpan(48, 16).CopyTo(page.AsSpan(32));
                page.AsSpan(53, 16).Clear();
                grid.Simulator.Send(MessageId.GroupRoleMembersReply, 105, page);
                grid.Simulator.Send(MessageId.GroupRoleMembersReply, 106, page);
                grid.Simulator.Send(MessageId.StartPingCheck, 107, [42, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.False(lookup.IsCompleted);

                second.RoleId.TryWriteBytes(page.AsSpan(53), bigEndian: true, out _);
                grid.Simulator.Send(MessageId.GroupRoleMembersReply, 108, page);
                var assignments = await lookup.WaitAsync(token);
                Assert.Equal(2, assignments.Count);
                Assert.Contains(first, assignments);
                Assert.Contains(second, assignments);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GroupRoleCreationUsesTheServerAssignedId()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var group = Guid.NewGuid();
            var serverRole = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                var create = client.Groups.CreateRoleAsync(group, "Test", string.Empty, string.Empty, 0, token);
                var baseline = await grid.Simulator.ExpectAsync(MessageId.GroupRoleDataRequest, token);
                var reply = new byte[53];
                baseline.Body.AsSpan(0, 16).CopyTo(reply);
                baseline.Body.AsSpan(32, 32).CopyTo(reply.AsSpan(16));
                grid.Simulator.Send(MessageId.GroupRoleDataReply, 104, reply);

                var change = await grid.Simulator.ExpectAsync(MessageId.GroupRoleUpdate, token);
                Assert.Equal(group, new Guid(change.Body.AsSpan(32, 16), bigEndian: true));
                Assert.NotEqual(serverRole, new Guid(change.Body.AsSpan(49, 16), bigEndian: true));
                Assert.Equal(new byte[] { 5, 84, 101, 115, 116, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 4 }, change.Body[65..]);
                var refresh = await grid.Simulator.ExpectAsync(MessageId.GroupRoleDataRequest, token);
                var updated = new byte[89];
                reply.CopyTo(updated, 0);
                refresh.Body.AsSpan(48, 16).CopyTo(updated.AsSpan(32));
                updated[48] = 1;
                updated[52] = 1;
                serverRole.TryWriteBytes(updated.AsSpan(53), bigEndian: true, out _);
                new byte[] { 5, 84, 101, 115, 116, 0 }.CopyTo(updated, 69);
                grid.Simulator.Send(MessageId.GroupRoleDataReply, 105, updated);
                Assert.Equal(new SimGroupRole(serverRole, "Test", string.Empty, string.Empty, 0, 0), await create.WaitAsync(token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GroupSettingsAndEjectUseSeparateViewerPacketLayouts()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var group = Guid.NewGuid();
            var target = Guid.NewGuid();
            var insignia = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Groups.UpdateSettingsAsync(group, new GroupSettings("Rules", true, insignia, 25, false, true, false), token);
                var update = await grid.Simulator.ExpectAsync(MessageId.UpdateGroupInfo, token);
                Assert.Equal(group, new Guid(update.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(new byte[] { 6, 0, 82, 117, 108, 101, 115, 0, 1 }, update.Body[48..57]);
                Assert.Equal(insignia, new Guid(update.Body.AsSpan(57, 16), bigEndian: true));
                Assert.Equal(25, BinaryPrimitives.ReadInt32LittleEndian(update.Body.AsSpan(73, 4)));
                Assert.Equal(new byte[] { 0, 1, 0 }, update.Body[77..]);

                var eject = client.Groups.EjectMemberAsync(group, target, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.EjectGroupMemberRequest, token);
                Assert.Equal(65, request.Body.Length);
                Assert.Equal(1, request.Body[48]);
                Assert.Equal(target, new Guid(request.Body.AsSpan(49), bigEndian: true));
                var reply = new byte[33];
                GridFixture.Agent.TryWriteBytes(reply, bigEndian: true, out _);
                target.TryWriteBytes(reply.AsSpan(16), bigEndian: true, out _);
                grid.Simulator.Send(MessageId.EjectGroupMemberReply, 104, reply);
                group.TryWriteBytes(reply.AsSpan(16), bigEndian: true, out _);
                reply[32] = 1;
                grid.Simulator.Send(MessageId.EjectGroupMemberReply, 105, reply);
                await eject.WaitAsync(token);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GroupLeaveWaitsForTheMatchingSuccessfulReply()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var group = Guid.Parse("00000000-0000-0000-0000-000000000042");
            try
            {
                await grid.ConnectAsync(client, token);
                var leave = client.Groups.LeaveAsync(group, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.LeaveGroupRequest, token);
                Assert.Equal(48, request.Body.Length);
                Assert.Equal(group, new Guid(request.Body.AsSpan(32), bigEndian: true));
                Assert.False(leave.IsCompleted);

                var reply = new byte[33];
                GridFixture.Agent.TryWriteBytes(reply, bigEndian: true, out _);
                group.TryWriteBytes(reply.AsSpan(16), bigEndian: true, out _);
                reply[32] = 1;
                grid.Simulator.Send(MessageId.LeaveGroupReply, 104, reply);
                await leave.WaitAsync(token);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GroupNoticeSendsTheSubjectAndTextAndReportsAReceivedNotice()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            await using var events = client.ReadEventsAsync(token).GetAsyncEnumerator();
            var group = Guid.Parse("00000000-0000-0000-0000-000000000042");
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Groups.SendNoticeAsync(group, "Subject", "Text", token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(request.Body, out var notice));
                Assert.Equal(InstantDialog.GroupNotice, notice.Dialog);
                Assert.Equal(group, notice.Recipient);
                Assert.Equal(Guid.Empty, notice.Conversation);
                Assert.Equal("Subject|Text", notice.Text);

                // Replace the outbound one-byte empty bucket with the simulator's 19-byte notice header.
                var incoming = new byte[request.Body.Length + 18];
                request.Body.AsSpan(0, request.Body.Length - 8).CopyTo(incoming);
                incoming[32] = 1;
                incoming[request.Body.Length - 8] = 19;
                group.TryWriteBytes(incoming.AsSpan(request.Body.Length - 4), bigEndian: true, out _);
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 104, incoming);

                var received = await ExpectEventAsync<GroupNoticeEvent>(events, _ => true);
                Assert.Equal(new GroupNoticeEvent(group, "Fixture Resident", "Subject", "Text", false), received);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GroupChatRequiresAStartReplyAndUsesTheConfirmedSessionId()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var group = Guid.Parse("00000000-0000-0000-0000-000000000042");
            var session = Guid.Parse("00000000-0000-0000-0000-000000000043");
            await using var events = client.ReadEventsAsync(token).GetAsyncEnumerator();
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));

                var start = client.Groups.StartChatAsync(group, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(request.Body, out var im));
                Assert.Equal(InstantDialog.GroupChatStart, im.Dialog);
                Assert.Equal(group, im.Recipient);
                Assert.Equal(group, im.Conversation);
                Assert.False(start.IsCompleted);
                var notOpen = Assert.Throws<GroupException>(() => { _ = client.Groups.SendChatAsync(group, "hello", token); });
                Assert.Equal("GroupChatNotOpen", notOpen.Code);

                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(2, $"""
                    <map><key>message</key><string>ChatterBoxSessionStartReply</string><key>body</key><map>
                    <key>success</key><boolean>true</boolean><key>temp_session_id</key><uuid>{group:D}</uuid>
                    <key>session_id</key><uuid>{session:D}</uuid></map></map>
                    """));
                await start;
                await client.Groups.SendChatAsync(group, "hello", token);
                var delivery = await grid.Simulator.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(delivery.Body, out var text));
                Assert.Equal(InstantDialog.SessionMessage, text.Dialog);
                Assert.Equal(group, text.Recipient);
                Assert.Equal(session, text.Conversation);
                Assert.Equal("hello", text.Text);

                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(3, $"""
                    <map><key>message</key><string>AgentGroupDataUpdate</string><key>body</key><map>
                    <key>AgentData</key><array><map><key>AgentID</key><uuid>{GridFixture.Agent:D}</uuid></map></array>
                    <key>GroupData</key><array><map><key>GroupID</key><uuid>{group:D}</uuid>
                    <key>GroupName</key><string>Fixture Group</string></map></array></map></map>
                    <map><key>message</key><string>AgentDropGroup</string><key>body</key><map>
                    <key>AgentData</key><array><map><key>AgentID</key><uuid>{GridFixture.Agent:D}</uuid><key>GroupID</key><uuid>{group:D}</uuid></map></array>
                    </map></map>
                    """));
                var ended = await ExpectEventAsync<GroupMembershipEndedEvent>(events, _ => true);
                Assert.Equal(group, ended.GroupId);
                var removed = Assert.Throws<GroupException>(() => { _ = client.Groups.SendChatAsync(group, "hello", token); });
                Assert.Equal("GroupChatNotOpen", removed.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
        [Fact]
        public async Task AgentDataUpdateSurfacesActiveGroupTitlePowersAndName()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var active = client.Subscribe<ActiveGroupEvent>();
            await using var reader = active.ReadAllAsync(token).GetAsyncEnumerator(token);
            var group = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.AgentDataUpdate, 104, ActiveGroupBody(group, "Fixture Group", "Officer", 0x8000000000000002UL));
                var update = await ExpectEventAsync<ActiveGroupEvent>(reader, _ => true);
                Assert.Equal(group, update.GroupId);
                Assert.Equal("Fixture Group", update.GroupName);
                Assert.Equal("Officer", update.GroupTitle);
                Assert.Equal(0x8000000000000002UL, update.GroupPowers);
                Assert.Equal(update, client.Groups.ActiveGroup);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AgentGroupDataUpdateSurfacesMembershipDetails()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var memberships = client.Subscribe<GroupMembershipEvent>();
            await using var reader = memberships.ReadAllAsync(token).GetAsyncEnumerator(token);
            var group = Guid.NewGuid();
            var insignia = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                var poll = await grid.Polls.Reader.ReadAsync(token);
                poll.Batch.SetResult(Batch(1, $"""
                    <map><key>message</key><string>AgentGroupDataUpdate</string><key>body</key><map>
                    <key>AgentData</key><array><map><key>AgentID</key><uuid>{GridFixture.Agent:D}</uuid></map></array>
                    <key>GroupData</key><array><map>
                    <key>GroupID</key><uuid>{group:D}</uuid>
                    <key>GroupInsigniaID</key><uuid>{insignia:D}</uuid>
                    <key>GroupPowers</key><string>0x8000000000000002</string>
                    <key>AcceptNotices</key><boolean>true</boolean>
                    <key>Contribution</key><integer>42</integer>
                    <key>GroupName</key><string>Fixture Group</string></map></array>
                    <key>NewGroupData</key><array><map><key>ListInProfile</key><boolean>true</boolean></map></array>
                    </map></map>
                    """));
                var membership = await ExpectEventAsync<GroupMembershipEvent>(reader, _ => true);
                Assert.Equal(group, membership.GroupId);
                Assert.Equal("Fixture Group", membership.Name);
                Assert.Equal(insignia, membership.InsigniaId);
                Assert.Equal(0x8000000000000002UL, membership.GroupPowers);
                Assert.True(membership.AcceptNotices);
                Assert.Equal(42, membership.Contribution);
                Assert.True(membership.ListInProfile);
                Assert.Equal(membership, Assert.Single(client.Groups.Memberships));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] ActiveGroupBody(Guid group, string groupName, string groupTitle, ulong powers)
        {
            var firstName = "Fixture\0"u8.ToArray();
            var lastName = "Resident\0"u8.ToArray();
            var title = System.Text.Encoding.UTF8.GetBytes(groupTitle + '\0');
            var name = System.Text.Encoding.UTF8.GetBytes(groupName + '\0');
            var body = new byte[16 + 1 + firstName.Length + 1 + lastName.Length + 1 + title.Length + 16 + 8 + 1 + name.Length];
            var offset = 0;
            GridFixture.Agent.TryWriteBytes(body, bigEndian: true, out _);
            offset += 16;
            body[offset++] = checked((byte)firstName.Length);
            firstName.CopyTo(body, offset);
            offset += firstName.Length;
            body[offset++] = checked((byte)lastName.Length);
            lastName.CopyTo(body, offset);
            offset += lastName.Length;
            body[offset++] = checked((byte)title.Length);
            title.CopyTo(body, offset);
            offset += title.Length;
            group.TryWriteBytes(body.AsSpan(offset), bigEndian: true, out _);
            offset += 16;
            BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(offset), powers);
            offset += 8;
            body[offset++] = checked((byte)name.Length);
            name.CopyTo(body, offset);
            return body;
        }
    }
}
