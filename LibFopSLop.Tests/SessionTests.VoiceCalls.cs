using LibFopSLop.Client;
using LibFopSLop.Client.Voice;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task WhoDoesNotWantToHearThoseNearbyIsInNoVoiceUntilTheyDo()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await using var session = new VoiceSession(client);
                session.IsNearbyWanted = false;
                session.Start();
                while (session.State != VoiceConnectionState.Idle)
                {
                    await Task.Delay(20, token);
                }

                session.IsNearbyWanted = true;
                while (session.State == VoiceConnectionState.Idle)
                {
                    await Task.Delay(20, token);
                }
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task VoiceCallInvitationsCarryTheChannelAndCallPostsReturnCredentials()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var invites = client.Subscribe<VoiceCallInvitationEvent>();
            await using var reader = invites.ReadAllAsync(token).GetAsyncEnumerator(token);
            var caller = Guid.Parse("00000000-0000-0000-0000-000000000052");
            var p2pSession = Guid.Parse("00000000-0000-0000-0000-000000000053");
            var groupSession = Guid.Parse("00000000-0000-0000-0000-000000000054");
            try
            {
                await grid.ConnectAsync(client, token);
                // The live p2p shape (Dore 2026-12-21): session_id as a string, the channel in the voice block.
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1, $"""
                    <map><key>message</key><string>ChatterBoxInvitation</string><key>body</key><map>
                    <key>from_id</key><uuid>{caller:D}</uuid><key>from_name</key><string>nopbot Resident</string>
                    <key>session_id</key><string>{p2pSession:D}</string><key>session_name</key><string></string>
                    <key>voice</key><map><key>channel_credentials</key><string>user:secret</string>
                    <key>channel_uri</key><string>{p2pSession:D}</string><key>invitation_type</key><integer>2</integer>
                    <key>voice_server_type</key><string>webrtc</string></map></map></map>
                    """));
                var p2p = await ExpectEventAsync<VoiceCallInvitationEvent>(reader, _ => true);
                Assert.Equal((p2pSession, caller, "nopbot Resident", true, false), (p2p.SessionId, p2p.CallerId, p2p.CallerName, p2p.P2P, p2p.AutoDeclined));
                Assert.Equal(new VoiceCallChannel(p2pSession.ToString("D"), "user:secret", "webrtc"), p2p.Channel);

                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(2, $"""
                    <map><key>message</key><string>ChatterBoxInvitation</string><key>body</key><map>
                    <key>from_id</key><uuid>{caller:D}</uuid><key>from_name</key><string>nopbot Resident</string>
                    <key>session_id</key><uuid>{groupSession:D}</uuid><key>session_name</key><string>Fixture Group</string>
                    <key>voice</key><map><key>invitation_type</key><integer>0</integer></map></map></map>
                    """));
                var group = await ExpectEventAsync<VoiceCallInvitationEvent>(reader, _ => true);
                Assert.Equal((groupSession, "Fixture Group", false), (group.SessionId, group.SessionName, group.P2P));
                Assert.Null(group.Channel);

                // ChatSessionRequest "call" (voiceCallCapCoro) returns voice_credentials.
                grid.ConferenceReplyBody = $"""
                    <llsd><map><key>voice_credentials</key><map><key>channel_uri</key><string>{groupSession:D}</string>
                    <key>channel_credentials</key><string>group:secret</string><key>voice_server_type</key><string>webrtc</string></map></map></llsd>
                    """;
                var call = client.Chat.RequestVoiceCallAsync(groupSession, token);
                var post = await grid.ConferencePosts.Reader.ReadAsync(token);
                Assert.Equal("call", KeyValue(post.Body, "method"));
                Assert.Equal(groupSession.ToString("D"), KeyValue(post.Body, "session-id"));
                Assert.Equal("webrtc", KeyValue(post.Body, "preferred_voice_server_type"));
                post.Response.SetResult();
                Assert.Equal(new VoiceCallChannel(groupSession.ToString("D"), "group:secret", "webrtc"), await call);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
