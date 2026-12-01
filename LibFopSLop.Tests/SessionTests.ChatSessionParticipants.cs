using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ChatterBoxAgentListUpdatesSeedBeforeStartAndTrackEnterLeaveAndModeratorState()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var participants = client.Subscribe<ChatSessionParticipantsChangedEvent>();
            await using var reader = participants.ReadAllAsync(token).GetAsyncEnumerator(token);
            var peer = Guid.Parse("00000000-0000-0000-0000-000000000042");
            var seated = Guid.Parse("00000000-0000-0000-0000-000000000043");
            var late = Guid.Parse("00000000-0000-0000-0000-000000000044");
            var stranger = Guid.Parse("00000000-0000-0000-0000-000000000045");
            var created = Guid.Parse("00000000-0000-0000-0000-000000000046");
            var ignored = Guid.Parse("00000000-0000-0000-0000-000000000047");
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));

                // The session does not exist yet, so this body is queued like the viewer's pending updates.
                var queued = await grid.Polls.Reader.ReadAsync(token);
                queued.Batch.SetResult(Batch(2, $"""
                    <map><key>message</key><string>ChatterBoxSessionAgentListUpdates</string><key>body</key><map>
                    <key>session_id</key><uuid>{created:D}</uuid><key>agent_updates</key><map>
                    <key>{peer:D}</key><map><key>transition</key><string>ENTER</string><key>info</key><map>
                    <key>is_moderator</key><boolean>true</boolean>
                    <key>mutes</key><map><key>text</key><boolean>true</boolean></map></map></map></map></map></map>
                    """));

                var start = client.Chat.StartConferenceAsync([peer], token);
                var startPost = await grid.ConferencePosts.Reader.ReadAsync(token);
                var temporary = Guid.Parse(startPost.Body.Descendants("key").Single(key => key.Value == "session-id").ElementsAfterSelf().First().Value);
                startPost.Response.SetResult();
                var poll = await grid.Polls.Reader.ReadAsync(token);
                poll.Batch.SetResult(Batch(3, $"""
                    <map><key>message</key><string>ChatterBoxSessionStartReply</string><key>body</key><map>
                    <key>success</key><boolean>true</boolean><key>temp_session_id</key><uuid>{temporary}</uuid>
                    <key>session_id</key><uuid>{created:D}</uuid>
                    <key>agent_info</key><map><key>{seated:D}</key><map>
                    <key>is_moderator</key><boolean>false</boolean></map></map>
                    </map></map>
                    """));
                Assert.Equal(created, await start);
                var seeded = await ExpectEventAsync<ChatSessionParticipantsChangedEvent>(reader, _ => true);
                Assert.Equal(created, seeded.SessionId);
                var seededRows = seeded.Changes.ToDictionary(row => row.AgentId);
                Assert.Equal(2, seededRows.Count);
                Assert.Equal((true, true, true), (seededRows[peer].InSession, seededRows[peer].IsModerator == true, seededRows[peer].MutedText == true));
                Assert.Equal((true, false, (bool?)null), (seededRows[seated].InSession, seededRows[seated].IsModerator == true, seededRows[seated].MutedText));
                Assert.Equal(new[] { peer, seated }, client.Chat.GetSessionParticipants(created).Select(row => row.AgentId));

                // agent_updates wins over the legacy updates map in the same body; info-only rows for an
                // unknown speaker are ignored, and a LEAVE keeps the last moderator/mute values.
                poll = await grid.Polls.Reader.ReadAsync(token);
                poll.Batch.SetResult(Batch(4, $"""
                    <map><key>message</key><string>ChatterBoxSessionAgentListUpdates</string><key>body</key><map>
                    <key>session_id</key><uuid>{created:D}</uuid>
                    <key>agent_updates</key><map>
                    <key>{peer:D}</key><map><key>transition</key><string>LEAVE</string></map>
                    <key>{seated:D}</key><map><key>transition</key><string>ENTER</string><key>info</key><map>
                    <key>is_moderator</key><boolean>true</boolean><key>mutes</key><map><key>text</key><boolean>false</boolean></map></map></map>
                    <key>{ignored:D}</key><map><key>info</key><map><key>is_moderator</key><boolean>true</boolean></map></map>
                    </map>
                    <key>updates</key><map><key>{late:D}</key><string>ENTER</string></map></map></map>
                    """));

                var applied = await ExpectEventAsync<ChatSessionParticipantsChangedEvent>(reader, _ => true);
                var appliedRows = applied.Changes.ToDictionary(row => row.AgentId);
                Assert.Equal(2, appliedRows.Count);
                Assert.Equal((false, true, true), (appliedRows[peer].InSession, appliedRows[peer].IsModerator == true, appliedRows[peer].MutedText == true));
                Assert.True(appliedRows[seated].InSession);
                Assert.True(appliedRows[seated].IsModerator);
                Assert.False(appliedRows[seated].MutedText);
                Assert.False(appliedRows.ContainsKey(late));

                // The legacy map still works when it is the only form present.
                poll = await grid.Polls.Reader.ReadAsync(token);
                poll.Batch.SetResult(Batch(5, $"""
                    <map><key>message</key><string>ChatterBoxSessionAgentListUpdates</string><key>body</key><map>
                    <key>session_id</key><uuid>{created:D}</uuid>
                    <key>updates</key><map><key>{peer:D}</key><string>ENTER</string><key>{late:D}</key><string>ENTER</string></map></map></map>
                    """));
                var legacy = await ExpectEventAsync<ChatSessionParticipantsChangedEvent>(reader, _ => true);
                var legacyRows = legacy.Changes.ToDictionary(row => row.AgentId);
                Assert.Equal((true, true), (legacyRows[peer].InSession, legacyRows[peer].IsModerator == true));
                Assert.Equal((true, (bool?)null), (legacyRows[late].InSession, legacyRows[late].IsModerator));
                Assert.Equal(new[] { peer, seated, late }, client.Chat.GetSessionParticipants(created).Select(row => row.AgentId));

                // An unknown session's rows neither publish nor disturb the known list.
                poll = await grid.Polls.Reader.ReadAsync(token);
                poll.Batch.SetResult(Batch(6, $"""
                    <map><key>message</key><string>ChatterBoxSessionAgentListUpdates</string><key>body</key><map>
                    <key>session_id</key><uuid>{stranger:D}</uuid><key>agent_updates</key><map>
                    <key>{stranger:D}</key><map><key>transition</key><string>ENTER</string></map></map></map></map>
                    <map><key>message</key><string>ChatterBoxSessionAgentListUpdates</string><key>body</key><map>
                    <key>session_id</key><uuid>{created:D}</uuid><key>agent_updates</key><map>
                    <key>{late:D}</key><map><key>transition</key><string>LEAVE</string></map></map></map></map>
                    """));
                var leave = await ExpectEventAsync<ChatSessionParticipantsChangedEvent>(reader, _ => true);
                Assert.Equal(created, leave.SessionId);
                Assert.Equal(late, Assert.Single(leave.Changes).AgentId);
                Assert.False(Assert.Single(leave.Changes).InSession);
                Assert.Equal(new[] { peer, seated }, client.Chat.GetSessionParticipants(created).Select(row => row.AgentId));

                // Force-close clears the participant list with the rest of the session state.
                poll = await grid.Polls.Reader.ReadAsync(token);
                poll.Batch.SetResult(Batch(7, $"""
                    <map><key>message</key><string>ForceCloseChatterBoxSession</string><key>body</key><map>
                    <key>session_id</key><uuid>{created:D}</uuid><key>reason</key><string>closed_by_moderator</string></map></map>
                    """));
                await WaitForAsync(() => client.Chat.GetSessionParticipants(created).Count == 0, token);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
