using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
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
                var leave = client.LeaveGroupAsync(group, token);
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
                await client.SendGroupNoticeAsync(group, "Subject", "Text", token);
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
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));

                var start = client.StartGroupChatAsync(group, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(request.Body, out var im));
                Assert.Equal(InstantDialog.GroupChatStart, im.Dialog);
                Assert.Equal(group, im.Recipient);
                Assert.Equal(group, im.Conversation);
                Assert.False(start.IsCompleted);
                var notOpen = Assert.Throws<GroupException>(() => { _ = client.SendGroupChatAsync(group, "hello", token); });
                Assert.Equal("GroupChatNotOpen", notOpen.Code);

                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(2, $"""
                    <map><key>message</key><string>ChatterBoxSessionStartReply</string><key>body</key><map>
                    <key>success</key><boolean>true</boolean><key>temp_session_id</key><uuid>{group:D}</uuid>
                    <key>session_id</key><uuid>{session:D}</uuid></map></map>
                    """));
                await start;
                await client.SendGroupChatAsync(group, "hello", token);
                var delivery = await grid.Simulator.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(delivery.Body, out var text));
                Assert.Equal(InstantDialog.SessionMessage, text.Dialog);
                Assert.Equal(group, text.Recipient);
                Assert.Equal(session, text.Conversation);
                Assert.Equal("hello", text.Text);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}