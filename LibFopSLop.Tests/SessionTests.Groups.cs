using System.Buffers.Binary;
using System.Text;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task GroupRoleAssignmentsCountReceivedBlocksAndSkipNullPairs()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var group = Guid.NewGuid();
            var second = new GroupRoleMember(Guid.NewGuid(), Guid.NewGuid());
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

                // A reply for another request id is ignored.
                grid.Simulator.Send(MessageId.GroupRoleMembersReply, 104, page);

                // First counted block: one valid pair out of TotalPairs=2.
                request.Body.AsSpan(48, 16).CopyTo(page.AsSpan(32));
                grid.Simulator.Send(MessageId.GroupRoleMembersReply, 105, page);
                grid.Simulator.Send(MessageId.StartPingCheck, 106, [42, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.False(lookup.IsCompleted);

                // A null-member block is skipped from the result but still completes the block count.
                page.AsSpan(69, 16).Clear();
                grid.Simulator.Send(MessageId.GroupRoleMembersReply, 107, page);
                var assignments = await lookup.WaitAsync(token);
                Assert.Single(assignments);
                Assert.Equal(second, assignments[0]);

                // Packets after completion are ignored.
                second.AgentId.TryWriteBytes(page.AsSpan(69), bigEndian: true, out _);
                grid.Simulator.Send(MessageId.GroupRoleMembersReply, 108, page);
                Assert.Single(await lookup);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GroupRoleAssignmentsAddTheEveryoneRoleForKnownMembers()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var group = Guid.NewGuid();
            var ownerId = Guid.NewGuid();
            var officerId = Guid.NewGuid();
            grid.GroupMemberHandler = (_, _) => Task.FromResult(GridFixture.Ok($"""
                <llsd><map><key>group_id</key><uuid>{group:D}</uuid>
                <key>titles</key><array><string>Member</string></array>
                <key>members</key><map>
                <key>{ownerId:D}</key><map><key>owner</key><boolean>1</boolean></map>
                <key>{officerId:D}</key><map></map>
                </map></map></llsd>
                """));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var role = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                // The viewer only knows members fetched into LLGroupMgr; fetch the roster first.
                await client.Groups.GetMembersAsync(group, token);

                var lookup = client.Groups.GetRoleMembersAsync(group, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.GroupRoleMembersRequest, token);
                var page = new byte[85];
                request.Body.AsSpan(0, 16).CopyTo(page);
                request.Body.AsSpan(32, 16).CopyTo(page.AsSpan(16));
                request.Body.AsSpan(48, 16).CopyTo(page.AsSpan(32));
                page[48] = 1;
                page[52] = 1;
                role.TryWriteBytes(page.AsSpan(53), bigEndian: true, out _);
                ownerId.TryWriteBytes(page.AsSpan(69), bigEndian: true, out _);
                grid.Simulator.Send(MessageId.GroupRoleMembersReply, 105, page);
                var assignments = await lookup.WaitAsync(token);

                Assert.Equal(3, assignments.Count);
                Assert.Contains(new GroupRoleMember(role, ownerId), assignments);
                Assert.Contains(new GroupRoleMember(Guid.Empty, ownerId), assignments);
                Assert.Contains(new GroupRoleMember(Guid.Empty, officerId), assignments);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GroupRolePowersUpdateAllowsTheEveryoneRole()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var group = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Groups.UpdateRolePowersAsync(group, Guid.Empty, 0x0000000000000040UL, token);
                var change = await grid.Simulator.ExpectAsync(MessageId.GroupRoleUpdate, token);
                Assert.Equal(group, new Guid(change.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(Guid.Empty, new Guid(change.Body.AsSpan(49, 16), bigEndian: true));
                Assert.Equal(0x40UL, BinaryPrimitives.ReadUInt64LittleEndian(change.Body.AsSpan(68)));
                Assert.Equal((byte)2, change.Body[76]);

                await client.Groups.UpdateRoleAsync(group, Guid.Empty, "Everyone", "desc", "tit", 0,
                    GroupsClient.GroupRoleUpdateKind.Data, token);
                var data = await grid.Simulator.ExpectAsync(MessageId.GroupRoleUpdate, token);
                Assert.Equal((byte)1, data.Body[^1]);
                Assert.Equal((byte)9, data.Body[65]);
                Assert.Equal("Everyone", Encoding.UTF8.GetString(data.Body, 66, 8));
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
        public async Task LiveGroupNoticeReadsTheGroupFromTheBucketAndTheOfferFromTheSessionId()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var notices = client.Subscribe<GroupNoticeEvent>();
            using var requested = client.Subscribe<RequestedGroupNoticeEvent>();
            await using var noticeReader = notices.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var requestedReader = requested.ReadAllAsync(token).GetAsyncEnumerator(token);
            var group = Guid.Parse("00000000-0000-0000-0000-000000000042");
            var transaction = Guid.Parse("00000000-0000-0000-0000-0000000000a7");
            var sender = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                // notice_bucket_header_t (llimprocessing.cpp:708-733): has_inventory, asset_type, group id, then the
                // NUL-terminated item name. The live session id is the attachment's transaction id.
                var name = System.Text.Encoding.UTF8.GetBytes("Gift");
                var bucket = new byte[18 + name.Length + 1];
                bucket[0] = 1;
                bucket[1] = 6;
                group.TryWriteBytes(bucket.AsSpan(2), bigEndian: true, out _);
                name.CopyTo(bucket, 18);
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 104, SimMessages.InstantMessage(sender, Guid.Empty,
                    new SimInstantMessage(sender, GridFixture.Agent, transaction, InstantDialog.GroupNotice, "Fixture Resident", "Subject|Text", false),
                    bucket));
                var received = await ExpectEventAsync<GroupNoticeEvent>(noticeReader, item => item.GroupId == group);
                Assert.Equal(("Fixture Resident", "Subject", "Text", true),
                    (received.SenderName, received.Subject, received.Text, received.HasAttachment));
                Assert.Equal((transaction, 6, "Gift"),
                    (received.AttachmentTransactionId, received.AttachmentAssetType, received.AttachmentName));

                // A GroupNoticeRequested answer carries the same deferred offer without opening it.
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 105, SimMessages.InstantMessage(sender, Guid.Empty,
                    new SimInstantMessage(sender, GridFixture.Agent, transaction, InstantDialog.GroupNoticeRequested, "Fixture Resident", "Subject|Text", false),
                    bucket));
                var requestedNotice = await ExpectEventAsync<RequestedGroupNoticeEvent>(requestedReader, item => item.Notice.GroupId == group);
                Assert.True(requestedNotice.Notice.HasAttachment);
                Assert.Equal(transaction, requestedNotice.Notice.AttachmentTransactionId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task OfflineGroupInvitationIsAnsweredThroughTheCapabilityAndRefreshesAgentData()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var peer = new SimulatorFixture();
            var group = Guid.NewGuid();
            var role = Guid.NewGuid();
            var requests = 0;
            await WithInventoryManagementClientAsync(async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("/group-invite", request.RequestUri!.AbsolutePath);
                var body = await request.Content!.ReadAsStringAsync(ct);
                Assert.Contains($"<uuid>{group:D}</uuid>", body);
                requests++;
                return GridFixture.Ok("<llsd><map><key>success</key><boolean>1</boolean></map></llsd>");
            }, async (client, ct) =>
            {
                using var invitations = client.Subscribe<GroupInvitationEvent>();
                await using var reader = invitations.ReadAllAsync(ct).GetAsyncEnumerator(ct);
                var bucket = new byte[20];
                role.TryWriteBytes(bucket.AsSpan(4), bigEndian: true, out _);
                var message = new SimInstantMessage(
                    group,
                    GridFixture.Agent,
                    Guid.Empty,
                    InstantDialog.GroupInvitation,
                    "Inviter",
                    "Join our group",
                    true)
                {
                    IsOffline = true
                };

                var body = SimMessages.OfflineInstantMessageBody(message, bucket, 1, Guid.Empty, System.Numerics.Vector3.Zero, 0);
                Assert.True(SimMessages.TryReadInstantMessage(body, out var parsed, out var parsedBucket));
                Assert.Equal((InstantDialog.GroupInvitation, true, GridFixture.Agent), (parsed.Dialog, parsed.FromGroup, parsed.Recipient));
                Assert.Equal(20, parsedBucket.Length);
                peer.Send(MessageId.ImprovedInstantMessage, 110, body);
                var invite = await ExpectEventAsync<GroupInvitationEvent>(reader, item => item.GroupId == group);
                Assert.Equal((Guid.Empty, group, true, role), (invite.InvitationId, invite.PendingId, invite.IsOffline, invite.RoleId));

                await client.Groups.RespondToInvitationAsync(invite.PendingId, accept: true, cancellationToken: ct);
                Assert.Equal(1, requests);
                // The viewer refreshes the agent's group data after a successful capability response.
                await peer.ExpectAsync(MessageId.AgentDataUpdateRequest, ct);
            }, peer, groupInvite: true);
        }

        [Fact]
        public async Task AnInvitationThatCostsMoneyIsAcceptedOnlyForTheSumThatWasAgreedTo()
        {
            var requests = 0;
            await WithInventoryManagementClientAsync(
                (request, _) =>
                {
                    Assert.Equal("/group-invite", request.RequestUri!.AbsolutePath);
                    requests++;
                    return Task.FromResult(GridFixture.Ok("<llsd><map><key>success</key><boolean>1</boolean></map></llsd>"));
                },
                async (client, ct) =>
                {
                    var invitation = new GroupInvitationEvent(Guid.NewGuid(), Guid.Empty, Guid.Empty, "Inviter", "Join our group", 50) { IsOffline = true };
                    foreach (var agreed in new[] { 0, 49, 51 })
                    {
                        var error = await Assert.ThrowsAsync<GroupException>(() => client.Groups.RespondToInvitationAsync(invitation, accept: true, agreed, ct));
                        Assert.Equal("GroupInvitationFeeNotAgreed", error.Code);
                    }

                    Assert.Equal(0, requests);
                    await client.Groups.RespondToInvitationAsync(invitation, accept: true, 50, ct);
                    Assert.Equal(1, requests);
                },
                groupInvite: true);
        }

        [Fact]
        public async Task DeprecatedUdpGroupMembershipMessagesFeedTheSameStateAsEventQueueGet()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var memberships = client.Subscribe<GroupMembershipEvent>();
            using var ended = client.Subscribe<GroupMembershipEndedEvent>();
            await using var membershipReader = memberships.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var endedReader = ended.ReadAllAsync(token).GetAsyncEnumerator(token);
            var group = Guid.NewGuid();
            var insignia = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                using (var stream = new MemoryStream())
                using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
                {
                    writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
                    writer.Write((byte)1);
                    writer.Write(group.ToByteArray(bigEndian: true));
                    writer.Write(0x8010UL);
                    writer.Write((byte)1);
                    writer.Write(insignia.ToByteArray(bigEndian: true));
                    writer.Write(25);
                    var name = Encoding.UTF8.GetBytes("Fixture Group");
                    writer.Write((byte)(name.Length + 1));
                    writer.Write(name);
                    writer.Write((byte)0);
                    grid.Simulator.Send(MessageId.AgentGroupDataUpdate, 110, stream.ToArray());
                }

                var membership = await ExpectEventAsync<GroupMembershipEvent>(membershipReader, item => item.GroupId == group);
                Assert.Equal(("Fixture Group", 0x8010UL, true, insignia, 25),
                    (membership.Name, membership.GroupPowers, membership.AcceptNotices, membership.InsigniaId, membership.Contribution));

                var drop = new byte[32];
                GridFixture.Agent.ToByteArray(bigEndian: true).CopyTo(drop, 0);
                group.ToByteArray(bigEndian: true).CopyTo(drop, 16);
                grid.Simulator.Send(MessageId.AgentDropGroup, 111, drop);
                var removal = await ExpectEventAsync<GroupMembershipEndedEvent>(endedReader, item => item.GroupId == group);
                Assert.Equal(group, removal.GroupId);
                await grid.Simulator.ExpectAsync(MessageId.AgentDataUpdateRequest, token);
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
                    <key>GroupPowers</key><binary>gAAAAAAAAAI=</binary>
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

        [Fact]
        public async Task CreateGroupValidatesTheViewerNameAndRefreshesOnSuccess()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var createdGroup = Guid.NewGuid();
            var insignia = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                var creating = client.Groups.CreateAsync(" Test Group ", "Rules", showInList: true, insigniaId: insignia,
                    membershipFee: 25, openEnrollment: true, allowPublish: false, maturePublish: true, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.CreateGroupRequest, token);
                Assert.Equal(76, request.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(11, request.Body[32]);
                Assert.Equal("Test Group", System.Text.Encoding.UTF8.GetString(request.Body, 33, 10));
                Assert.Equal(6, BinaryPrimitives.ReadUInt16LittleEndian(request.Body.AsSpan(44)));
                Assert.Equal("Rules", System.Text.Encoding.UTF8.GetString(request.Body, 46, 5));
                Assert.Equal(1, request.Body[52]);
                Assert.Equal(insignia, new Guid(request.Body.AsSpan(53, 16), bigEndian: true));
                Assert.Equal(25, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(69)));
                Assert.Equal(new byte[] { 1, 0, 1 }, request.Body[73..76]);

                grid.Simulator.Send(MessageId.CreateGroupReply, 105, CreateGroupReplyBody(createdGroup, true, string.Empty));
                var result = await creating;
                Assert.True(result.Success);
                Assert.Equal(createdGroup, result.GroupId);
                var provisional = Assert.Single(client.Groups.Memberships, item => item.GroupId == createdGroup);
                Assert.Equal(("new group", ulong.MaxValue, 0, true, true),
                    (provisional.Name, provisional.GroupPowers, provisional.Contribution, provisional.AcceptNotices, provisional.ListInProfile));
                var refresh = await grid.Simulator.ExpectAsync(MessageId.AgentDataUpdateRequest, token);
                Assert.Equal(GridFixture.Agent, new Guid(refresh.Body.AsSpan(0, 16), bigEndian: true));

                await Assert.ThrowsAsync<ArgumentException>(() =>
                    client.Groups.CreateAsync("abc", cancellationToken: token));
                await Assert.ThrowsAsync<ArgumentException>(() =>
                    client.Groups.CreateAsync("Groupé", cancellationToken: token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task JoinGroupChecksTheLoginMembershipLimitBeforeSending()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot",
                benefits: new ViewerBenefits { GroupMembershipLimit = 0 });
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<GroupException>(() => client.Groups.JoinAsync(Guid.NewGuid(), token));
                Assert.Equal("GroupMembershipLimitReached", error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task JoinGroupCorrelatesTheReplyAndRefreshesOnSuccess()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var group = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                var joining = client.Groups.JoinAsync(group, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.JoinGroupRequest, token);
                Assert.Equal(48, request.Body.Length);
                Assert.Equal(group, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));
                grid.Simulator.Send(MessageId.JoinGroupReply, 105, JoinGroupReplyBody(Guid.NewGuid(), true));
                grid.Simulator.Send(MessageId.StartPingCheck, 106, [42, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.False(joining.IsCompleted);
                grid.Simulator.Send(MessageId.JoinGroupReply, 107, JoinGroupReplyBody(group, true));
                var result = await joining;
                Assert.True(result.Success);
                Assert.Equal(group, result.GroupId);
                await grid.Simulator.ExpectAsync(MessageId.AgentDataUpdateRequest, token);

                // An unsolicited successful reply still refreshes agent/group data.
                var unsolicitedGroup = Guid.NewGuid();
                grid.Simulator.Send(MessageId.JoinGroupReply, 108, JoinGroupReplyBody(unsolicitedGroup, true));
                var unsolicitedRefresh = await grid.Simulator.ExpectAsync(MessageId.AgentDataUpdateRequest, token);
                Assert.Equal(GridFixture.Agent, new Guid(unsolicitedRefresh.Body.AsSpan(0, 16), bigEndian: true));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] CreateGroupReplyBody(Guid group, bool success, string message)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(message + "\0");
            var body = new byte[16 + 16 + 1 + 1 + bytes.Length];
            GridFixture.Agent.TryWriteBytes(body, bigEndian: true, out _);
            group.TryWriteBytes(body.AsSpan(16), bigEndian: true, out _);
            body[32] = success ? (byte)1 : (byte)0;
            body[33] = checked((byte)bytes.Length);
            bytes.CopyTo(body, 34);
            return body;
        }

        private static byte[] JoinGroupReplyBody(Guid group, bool success)
        {
            var body = new byte[33];
            GridFixture.Agent.TryWriteBytes(body, bigEndian: true, out _);
            group.TryWriteBytes(body.AsSpan(16), bigEndian: true, out _);
            body[32] = success ? (byte)1 : (byte)0;
            return body;
        }

        [Fact]
        public async Task GroupBanListCarriesDatesAndBanUpdateRefreshes()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var group = Guid.NewGuid();
            var datedId = Guid.NewGuid();
            var undatedId = Guid.NewGuid();
            var target = Guid.NewGuid();
            var gets = 0;
            XElement? postBody = null;
            grid.GroupApiHandler = async (request, cancellationToken) =>
            {
                Assert.Equal($"?group_id={group:D}", request.RequestUri!.Query);
                if (request.Method == HttpMethod.Get)
                {
                    Interlocked.Increment(ref gets);
                }
                else
                {
                    Assert.Equal(HttpMethod.Post, request.Method);
                    postBody = XElement.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                }

                return GridFixture.Ok($"""
                    <llsd><map><key>group_id</key><uuid>{group:D}</uuid>
                    <key>ban_list</key><map>
                    <key>{datedId:D}</key><map><key>ban_date</key><date>2026-01-02T03:04:05Z</date></map>
                    <key>{undatedId:D}</key><map/>
                    </map></map></llsd>
                    """);
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var bans = await client.Groups.GetBanListAsync(group, token);
                Assert.Equal(2, bans.Count);
                var dated = bans.Single(ban => ban.AgentId == datedId);
                Assert.Equal(2026, dated.BanDate?.Year);
                Assert.Equal(1, dated.BanDate?.Month);
                Assert.Equal(2, dated.BanDate?.Day);
                Assert.Null(bans.Single(ban => ban.AgentId == undatedId).BanDate);

                var applied = await client.Groups.SetBanAndReadAsync(group, target, true, refresh: true, token);
                Assert.Equal(2, applied.Count);
                Assert.Equal(2, gets);
                var body = Assert.IsType<XElement>(postBody).Element("map")!;
                string Field(string key) => body.Elements("key").Single(element => element.Value == key).ElementsAfterSelf().First().Value;
                Assert.Equal("1", Field("ban_action"));
                Assert.Contains(target, body.Descendants("uuid").Select(element => Guid.Parse(element.Value)));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task EjectionMessageCountsOnlyWhenTheRosterAgrees(bool isStillMember)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var group = Guid.NewGuid();
            var officer = Guid.NewGuid();
            var reads = 0;
            var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            grid.GroupMemberHandler = (_, _) =>
            {
                Interlocked.Increment(ref reads);
                read.TrySetResult();
                var self = isStillMember ? $"<key>{GridFixture.Agent:D}</key><map/>" : string.Empty;
                return Task.FromResult(GridFixture.Ok($"""
                    <llsd><map><key>group_id</key><uuid>{group:D}</uuid>
                    <key>titles</key><array><string>Member</string></array>
                    <key>defaults</key><map><key>default_powers</key><string>0</string></map>
                    <key>members</key><map><key>{officer:D}</key><map/>{self}</map></map></llsd>
                    """));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var memberships = client.Subscribe<GroupMembershipEvent>();
            using var ended = client.Subscribe<GroupMembershipEndedEvent>();
            await using var membershipReader = memberships.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var endedReader = ended.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(3, $"""
                    <map><key>message</key><string>AgentGroupDataUpdate</string><key>body</key><map>
                    <key>AgentData</key><array><map><key>AgentID</key><uuid>{GridFixture.Agent:D}</uuid></map></array>
                    <key>GroupData</key><array><map><key>GroupID</key><uuid>{group:D}</uuid>
                    <key>GroupName</key><string>Fixture Group</string></map></array></map></map>
                    """));
                await ExpectEventAsync<GroupMembershipEvent>(membershipReader, item => item.GroupId == group);

                var message = new SimInstantMessage(officer, GridFixture.Agent, Guid.Empty, InstantDialog.Direct, "Officer Resident",
                    "You have been ejected from 'Fixture Group' by Officer Resident.", false);
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 120, SimMessages.InstantMessage(officer, Guid.Empty, message));
                await AdvanceDelayAsync(grid, token, TimeSpan.FromSeconds(1));
                if (isStillMember)
                {
                    await read.Task.WaitAsync(token);
                    await Task.Delay(300, token);
                    Assert.Contains(client.Groups.Memberships, membership => membership.GroupId == group);
                }
                else
                {
                    await ExpectEventAsync<GroupMembershipEndedEvent>(endedReader, item => item.GroupId == group);
                    Assert.Equal(1, reads);
                }
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GroupBanAnsweredWithoutListIsTaken()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var posts = 0;
            grid.GroupApiHandler = (_, _) =>
            {
                Interlocked.Increment(ref posts);
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Created) { Content = new StringContent(string.Empty) });
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.Empty(await client.Groups.SetBanAndReadAsync(Guid.NewGuid(), Guid.NewGuid(), true, refresh: false, token));
                Assert.Equal(1, posts);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GroupMemberDataSendsSortSelectorAndAppliesViewerDefaults()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var group = Guid.NewGuid();
            var ownerId = Guid.NewGuid();
            var officerId = Guid.NewGuid();
            XElement? requestBody = null;
            grid.GroupMemberHandler = async (request, cancellationToken) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                requestBody = XElement.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                return GridFixture.Ok($"""
                    <llsd><map><key>group_id</key><uuid>{group:D}</uuid>
                    <key>titles</key><array><string>Member</string><string>Officer</string></array>
                    <key>defaults</key><map><key>default_powers</key><string>0000000000000002</string></map>
                    <key>members</key><map>
                    <key>{ownerId:D}</key><map><key>donated_square_meters</key><integer>10</integer>
                    <key>last_login</key><string>Online</string><key>owner</key><boolean>1</boolean></map>
                    <key>{officerId:D}</key><map><key>title</key><integer>1</integer>
                    <key>powers</key><string>0x8</string><key>donated_square_meters</key><integer>20</integer>
                    <key>last_login</key><string>2026-11-28</string></map>
                    </map></map></llsd>
                    """);
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var roster = await client.Groups.GetMembersAsync(group, "donated", true, token);
                var body = Assert.IsType<XElement>(requestBody).Element("map")!;
                string Field(string key) => body.Elements("key").Single(element => element.Value == key).ElementsAfterSelf().First().Value;
                Assert.Equal(group.ToString("D"), Field("group_id"));
                Assert.Equal("2", Field("sort_column"));
                Assert.Equal("1", Field("sort_descending"));
                Assert.DoesNotContain("page_start", body.Elements("key").Select(element => element.Value));

                Assert.Equal(2, roster.Count);
                var owner = roster.Single(member => member.AgentId == ownerId);
                Assert.True(owner.IsOwner);
                Assert.Equal("Member", owner.Title);
                Assert.Equal(10, owner.Contribution);
                Assert.Equal(2UL, owner.Powers);
                Assert.Equal("Online", owner.OnlineStatus);
                var officer = roster.Single(member => member.AgentId == officerId);
                Assert.False(officer.IsOwner);
                Assert.Equal("Officer", officer.Title);
                Assert.Equal(20, officer.Contribution);
                Assert.Equal(8UL, officer.Powers);
                Assert.Equal("2026-11-28", officer.OnlineStatus);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AMemberOnTwoPagesOfTheRosterIsListedOnce()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var group = Guid.NewGuid();
            var people = Enumerable.Range(0, 120).Select(_ => Guid.NewGuid()).ToArray();
            var requests = 0;
            grid.GroupMemberHandler = (_, _) =>
            {
                // Somebody joined after the first page, so its last member moved to the second
                var page = requests++ == 0 ? people[..100] : people[99..];
                var members = string.Concat(page.Select(id => $"<key>{id:D}</key><map><key>last_login</key><string>Online</string></map>"));
                return Task.FromResult(GridFixture.Ok(
                    $"<llsd><map><key>group_id</key><uuid>{group:D}</uuid><key>titles</key><array><string>Member</string></array><key>members</key><map>{members}</map></map></llsd>"));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var roster = await client.Groups.GetMembersAsync(group, token);
                Assert.Equal(people.Order(), roster.Select(member => member.AgentId).Order());
                Assert.Equal(2, requests);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GroupMembersLegacyUsesTheViewerWireLayoutAndWaitsForEveryDistinctMember()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var group = new Guid("00000000-0000-0000-0000-000000000042");
            var first = new SimGroupMember(Guid.NewGuid(), 100, "Online", 0x8000000000000002UL, "Officer", false);
            var second = new SimGroupMember(Guid.NewGuid(), 5, "12/25/2026", 0x1UL, "Member", true);
            try
            {
                await grid.ConnectAsync(client, token);
                var lookup = client.Groups.GetMembersLegacyAsync(group, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.GroupMembersRequest, token);
                Assert.Equal(64, request.Body.Length);
                Assert.Equal(group, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));
                var requestId = new Guid(request.Body.AsSpan(48, 16), bigEndian: true);
                Assert.NotEqual(Guid.Empty, requestId);

                grid.Simulator.Send(MessageId.GroupMembersReply, 104,
                    GroupMembersReplyBody(requestId, 2, first, new SimGroupMember(Guid.Empty, 0, string.Empty, 0, string.Empty, false)));
                grid.Simulator.Send(MessageId.StartPingCheck, 105, [42, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.False(lookup.IsCompleted);

                grid.Simulator.Send(MessageId.GroupMembersReply, 106, GroupMembersReplyBody(requestId, 2, first, second));
                var members = await lookup.WaitAsync(token);
                Assert.Equal(2, members.Count);
                Assert.Contains(first, members);
                Assert.Contains(second, members);

                // This fixture grants no GroupMemberData capability, so the viewer-compatible roster call falls back to UDP.
                var fallback = client.Groups.GetMembersAsync(group, token);
                var fallbackRequest = await grid.Simulator.ExpectAsync(MessageId.GroupMembersRequest, token);
                var fallbackId = new Guid(fallbackRequest.Body.AsSpan(48, 16), bigEndian: true);
                grid.Simulator.Send(MessageId.GroupMembersReply, 107,
                    GroupMembersReplyBody(fallbackId, 0, new SimGroupMember(Guid.Empty, 0, string.Empty, 0, string.Empty, false)));
                Assert.Empty(await fallback.WaitAsync(token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] GroupMembersReplyBody(Guid requestId, int total, params SimGroupMember[] rows)
        {
            var body = new List<byte>();
            AddGroupGuid(body, GridFixture.Agent);
            AddGroupGuid(body, new Guid("00000000-0000-0000-0000-000000000042"));
            AddGroupGuid(body, requestId);
            var count = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(count, total);
            body.AddRange(count);
            body.Add(checked((byte)rows.Length));
            foreach (var row in rows)
            {
                AddGroupGuid(body, row.AgentId);
                var contribution = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(contribution, row.Contribution);
                body.AddRange(contribution);
                AddGroupString8(body, row.OnlineStatus);
                var powers = new byte[8];
                BinaryPrimitives.WriteUInt64LittleEndian(powers, row.Powers);
                body.AddRange(powers);
                AddGroupString8(body, row.Title);
                body.Add(row.IsOwner ? (byte)1 : (byte)0);
            }

            return body.ToArray();
        }

        private static void AddGroupGuid(List<byte> body, Guid value)
        {
            var bytes = new byte[16];
            value.TryWriteBytes(bytes, bigEndian: true, out _);
            body.AddRange(bytes);
        }

        private static void AddGroupString8(List<byte> body, string value)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(value + '\0');
            body.Add(checked((byte)bytes.Length));
            body.AddRange(bytes);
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
