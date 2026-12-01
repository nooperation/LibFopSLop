using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ChatterBoxSessionRepliesSurfaceSpeakersFailuresUpdatesAndForceClose()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var started = client.Subscribe<ChatSessionStartedEvent>();
            using var failed = client.Subscribe<ChatSessionEventFailedEvent>();
            using var updated = client.Subscribe<ChatSessionUpdatedEvent>();
            using var closed = client.Subscribe<ChatSessionForceClosedEvent>();
            await using var startedReader = started.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var failedReader = failed.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var updatedReader = updated.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var closedReader = closed.ReadAllAsync(token).GetAsyncEnumerator(token);
            var peer = Guid.Parse("00000000-0000-0000-0000-000000000042");
            var created = Guid.Parse("00000000-0000-0000-0000-000000000043");
            var stranger = Guid.Parse("00000000-0000-0000-0000-000000000044");
            var group = Guid.Parse("00000000-0000-0000-0000-000000000045");
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));

                var start = client.Chat.StartConferenceAsync([peer], token);
                var startPost = await grid.ConferencePosts.Reader.ReadAsync(token);
                var temporary = Guid.Parse(startPost.Body.Descendants("key").Single(key => key.Value == "session-id").ElementsAfterSelf().First().Value);
                startPost.Response.SetResult();
                Assert.False(start.IsCompleted);

                var poll = await grid.Polls.Reader.ReadAsync(token);
                poll.Batch.SetResult(Batch(2, $"""
                    <map><key>message</key><string>ChatterBoxSessionStartReply</string><key>body</key><map>
                    <key>success</key><boolean>true</boolean><key>temp_session_id</key><uuid>{temporary}</uuid>
                    <key>session_id</key><uuid>{created:D}</uuid>
                    <key>agent_info</key><map><key>{peer:D}</key><map>
                    <key>is_moderator</key><boolean>true</boolean><key>mutes</key><map><key>text</key><boolean>false</boolean></map>
                    </map></map>
                    <key>session_info</key><map><key>moderated_mode</key><map><key>voice</key><boolean>true</boolean></map></map>
                    </map></map>
                    """));
                Assert.Equal(created, await start);
                var sessionStarted = await ExpectEventAsync<ChatSessionStartedEvent>(startedReader, _ => true);
                Assert.Equal(created, sessionStarted.SessionId);
                var speakers = Assert.IsType<LlsdXml.Map>(sessionStarted.Speakers);
                var speaker = Assert.IsType<LlsdXml.Map>(speakers.Entries[peer.ToString("D")]);
                Assert.True(Assert.IsType<LlsdXml.Scalar<bool>>(speaker.Entries["is_moderator"]).Data);
                var sessionInfo = Assert.IsType<LlsdXml.Map>(sessionStarted.SessionInfo);
                Assert.True(sessionInfo.Entries.ContainsKey("moderated_mode"));

                // A rejected start carries the server's error text on the exception.
                var rejected = client.Chat.StartConferenceAsync([peer], token);
                var rejectedPost = await grid.ConferencePosts.Reader.ReadAsync(token);
                var rejectedTemporary = Guid.Parse(rejectedPost.Body.Descendants("key").Single(key => key.Value == "session-id").ElementsAfterSelf().First().Value);
                rejectedPost.Response.SetResult();
                var rejectPoll = await grid.Polls.Reader.ReadAsync(token);
                rejectPoll.Batch.SetResult(Batch(3, $"""
                    <map><key>message</key><string>ChatterBoxSessionStartReply</string><key>body</key><map>
                    <key>success</key><boolean>false</boolean><key>temp_session_id</key><uuid>{rejectedTemporary}</uuid>
                    <key>error</key><string>session_limit_reached</string></map></map>
                    """));
                var rejectedError = await Assert.ThrowsAsync<ConferenceException>(() => rejected);
                Assert.Equal("ConferenceStartRejected", rejectedError.Code);
                Assert.Equal("session_limit_reached", rejectedError.Detail);

                // Unknown sessions are ignored like the viewer's hasSession guard; known-session rows are published in order.
                poll = await grid.Polls.Reader.ReadAsync(token);
                poll.Batch.SetResult(Batch(4, $"""
                    <map><key>message</key><string>ChatterBoxSessionEventReply</string><key>body</key><map>
                    <key>success</key><boolean>false</boolean><key>session_id</key><uuid>{stranger:D}</uuid>
                    <key>event</key><string>invite</string><key>error</key><string>ignored</string></map></map>
                    <map><key>message</key><string>ChatterBoxSessionUpdate</string><key>body</key><map>
                    <key>session_id</key><uuid>{stranger:D}</uuid>
                    <key>info</key><map><key>moderated_mode</key><map><key>voice</key><boolean>false</boolean></map></map></map></map>
                    <map><key>message</key><string>ForceCloseChatterBoxSession</string><key>body</key><map>
                    <key>session_id</key><uuid>{stranger:D}</uuid><key>reason</key><string>ignored</string></map></map>
                    <map><key>message</key><string>ChatterBoxSessionEventReply</string><key>body</key><map>
                    <key>success</key><boolean>false</boolean><key>session_id</key><uuid>{created:D}</uuid>
                    <key>event</key><string>mute update</string><key>error</key><string>not_allowed</string></map></map>
                    <map><key>message</key><string>ChatterBoxSessionUpdate</string><key>body</key><map>
                    <key>session_id</key><uuid>{created:D}</uuid>
                    <key>info</key><map><key>moderated_mode</key><map><key>voice</key><boolean>true</boolean></map></map></map></map>
                    <map><key>message</key><string>ForceCloseChatterBoxSession</string><key>body</key><map>
                    <key>session_id</key><uuid>{created:D}</uuid><key>reason</key><string>closed_by_moderator</string></map></map>
                    """));
                var eventFailed = await ExpectEventAsync<ChatSessionEventFailedEvent>(failedReader, _ => true);
                Assert.Equal((created, "mute update", "not_allowed"), (eventFailed.SessionId, eventFailed.Event, eventFailed.Error));
                var sessionUpdated = await ExpectEventAsync<ChatSessionUpdatedEvent>(updatedReader, _ => true);
                Assert.Equal(created, sessionUpdated.SessionId);
                var updateInfo = Assert.IsType<LlsdXml.Map>(sessionUpdated.Info);
                Assert.True(updateInfo.Entries.ContainsKey("moderated_mode"));
                var forceClosed = await ExpectEventAsync<ChatSessionForceClosedEvent>(closedReader, _ => true);
                Assert.Equal((created, "closed_by_moderator"), (forceClosed.SessionId, forceClosed.Reason));

                // Closing removes the session, so a later conference send is rejected.
                var afterClose = await Assert.ThrowsAsync<ConferenceException>(() =>
                    client.Chat.SendConferenceMessageAsync(created, "after close", token));
                Assert.Equal("ConferenceNotJoined", afterClose.Code);

                // A rejected group-chat start exposes the server's error text on the group exception.
                var groupStart = client.Groups.StartChatAsync(group, token);
                poll = await grid.Polls.Reader.ReadAsync(token);
                poll.Batch.SetResult(Batch(5, $"""
                    <map><key>message</key><string>ChatterBoxSessionStartReply</string><key>body</key><map>
                    <key>success</key><boolean>false</boolean><key>temp_session_id</key><uuid>{group:D}</uuid>
                    <key>error</key><string>group_closed</string></map></map>
                    """));
                var groupError = await Assert.ThrowsAsync<GroupException>(() => groupStart);
                Assert.Equal("GroupChatStartRejected", groupError.Code);
                Assert.Equal("group_closed", groupError.Detail);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
