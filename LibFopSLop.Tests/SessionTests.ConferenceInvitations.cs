using System.Net;
using System.Text;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ConferenceInvitationsCarryOfflineTimeAndSessionNameAndDndSuppressesThem()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var invites = client.Subscribe<ConferenceInvitationEvent>();
            await using var reader = invites.ReadAllAsync(token).GetAsyncEnumerator(token);
            var peer = Guid.Parse("00000000-0000-0000-0000-000000000042");
            var invited = Guid.Parse("00000000-0000-0000-0000-000000000043");
            var suppressed = Guid.Parse("00000000-0000-0000-0000-000000000044");
            var second = Guid.Parse("00000000-0000-0000-0000-000000000045");
            var bucket = Convert.ToBase64String(Encoding.UTF8.GetBytes("Fixture Session\0"));
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1, $"""
                    <map><key>message</key><string>ChatterBoxInvitation</string><key>body</key><map>
                    <key>instantmessage</key><map><key>message_params</key><map>
                    <key>id</key><uuid>{invited:D}</uuid><key>from_id</key><uuid>{peer:D}</uuid>
                    <key>from_name</key><string>Peer</string><key>message</key><string>Invitation text</string>
                    <key>offline</key><integer>1</integer><key>timestamp</key><integer>1700000000</integer>
                    <key>data</key><map><key>binary_bucket</key><binary>{bucket}</binary></map>
                    </map></map></map></map>
                    """));
                var invite = await ExpectEventAsync<ConferenceInvitationEvent>(reader, _ => true);
                Assert.Equal((invited, peer, "Peer", "Invitation text"),
                    (invite.ConferenceId, invite.SenderId, invite.SenderName, invite.InitialText));
                Assert.True(invite.IsOffline);
                Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000), invite.SentAt);
                Assert.Equal("Fixture Session", invite.SessionName);

                await client.Agent.SetDoNotDisturbAsync(true, cancellationToken: token);
                var dndPoll = await grid.Polls.Reader.ReadAsync(token);
                dndPoll.Batch.SetResult(Batch(2, $"""
                    <map><key>message</key><string>ChatterBoxInvitation</string><key>body</key><map>
                    <key>instantmessage</key><map><key>message_params</key><map>
                    <key>id</key><uuid>{suppressed:D}</uuid><key>from_id</key><uuid>{peer:D}</uuid>
                    <key>from_name</key><string>Peer</string><key>message</key><string>Hidden</string>
                    </map></map></map></map>
                    """));
                // The next poll request arrives only after the DND invitation has been dispatched.
                var afterDnd = await grid.Polls.Reader.ReadAsync(token);
                await client.Agent.SetDoNotDisturbAsync(false, cancellationToken: token);
                afterDnd.Batch.SetResult(Batch(3, $"""
                    <map><key>message</key><string>ChatterBoxInvitation</string><key>body</key><map>
                    <key>instantmessage</key><map><key>message_params</key><map>
                    <key>id</key><uuid>{second:D}</uuid><key>from_id</key><uuid>{peer:D}</uuid>
                    <key>from_name</key><string>Peer</string><key>message</key><string>Visible</string>
                    </map></map></map></map>
                    """));
                var visible = await ExpectEventAsync<ConferenceInvitationEvent>(reader, _ => true);
                Assert.Equal(second, visible.ConferenceId);
                Assert.False(visible.IsOffline);
                Assert.Null(visible.SentAt);
                Assert.Equal(string.Empty, visible.SessionName);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AutoAcceptPostsTheInvitationAndSkipsMutedSendersWhenEnabled()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false, autoAcceptConferenceInvitations: true);
            using var invites = client.Subscribe<ConferenceInvitationEvent>();
            using var accepted = client.Subscribe<ConferenceInvitationAcceptedEvent>();
            await using var inviteReader = invites.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var acceptedReader = accepted.ReadAllAsync(token).GetAsyncEnumerator(token);
            var peer = Guid.Parse("00000000-0000-0000-0000-000000000042");
            var mutedSession = Guid.Parse("00000000-0000-0000-0000-000000000043");
            var activeSession = Guid.Parse("00000000-0000-0000-0000-000000000044");
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));

                client.Chat.Mute(peer);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(2, InvitationBatch(mutedSession, peer, "Muted")));
                var muted = await ExpectEventAsync<ConferenceInvitationEvent>(inviteReader, _ => true);
                Assert.Equal(mutedSession, muted.ConferenceId);

                client.Chat.Unmute(peer);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(3, InvitationBatch(activeSession, peer, "Active")));
                var active = await ExpectEventAsync<ConferenceInvitationEvent>(inviteReader, _ => true);
                Assert.Equal(activeSession, active.ConferenceId);

                var post = await grid.ConferencePosts.Reader.ReadAsync(token);
                Assert.Equal("accept invitation", KeyValue(post.Body, "method"));
                Assert.Equal(activeSession.ToString("D"), KeyValue(post.Body, "session-id"));
                post.Response.SetResult();
                var acceptedEvent = await ExpectEventAsync<ConferenceInvitationAcceptedEvent>(acceptedReader, _ => true);
                Assert.Equal(activeSession, acceptedEvent.SessionId);

                // A wrong auto-accept for the muted invitation would have posted too; drain briefly and check.
                var drain = System.Diagnostics.Stopwatch.StartNew();
                while (drain.Elapsed < TimeSpan.FromMilliseconds(250))
                {
                    while (grid.ConferencePosts.Reader.TryRead(out var extra))
                    {
                        Assert.NotEqual(mutedSession.ToString("D"), KeyValue(extra.Body, "session-id"));
                        extra.Response.SetResult();
                    }

                    await Task.Delay(10, token);
                }
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }

            static string InvitationBatch(Guid session, Guid sender, string text)
            {
                return $"""
                    <map><key>message</key><string>ChatterBoxInvitation</string><key>body</key><map>
                    <key>instantmessage</key><map><key>message_params</key><map>
                    <key>id</key><uuid>{session:D}</uuid><key>from_id</key><uuid>{sender:D}</uuid>
                    <key>from_name</key><string>Peer</string><key>message</key><string>{text}</string>
                    </map></map></map></map>
                    """;
            }
        }

        [Fact]
        public async Task AutoFetchHistoryRunsWhenTheStartReplyContainsSessionInfo()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false, autoFetchConferenceHistory: true);
            using var histories = client.Subscribe<ConferenceHistoryReceivedEvent>();
            await using var historyReader = histories.ReadAllAsync(token).GetAsyncEnumerator(token);
            var peer = Guid.Parse("00000000-0000-0000-0000-000000000042");
            var created = Guid.Parse("00000000-0000-0000-0000-000000000043");
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));

                var start = client.Chat.StartConferenceAsync([peer], token);
                var startPost = await grid.ConferencePosts.Reader.ReadAsync(token);
                var temporary = Guid.Parse(KeyValue(startPost.Body, "session-id"));
                startPost.Response.SetResult();
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(2, $"""
                    <map><key>message</key><string>ChatterBoxSessionStartReply</string><key>body</key><map>
                    <key>success</key><boolean>true</boolean><key>temp_session_id</key><uuid>{temporary}</uuid>
                    <key>session_id</key><uuid>{created:D}</uuid>
                    <key>session_info</key><map><key>session_name</key><string>Fixture</string></map>
                    </map></map>
                    """));
                Assert.Equal(created, await start);

                var historyPost = await grid.ConferencePosts.Reader.ReadAsync(token);
                Assert.Equal("fetch history", KeyValue(historyPost.Body, "method"));
                Assert.Equal(created.ToString("D"), KeyValue(historyPost.Body, "session-id"));
                grid.ConferenceReplyBody = $"<llsd><array><map><key>from_id</key><uuid>{peer:D}</uuid>" +
                    "<key>from</key><string>Peer</string><key>message</key><string>Earlier</string><key>time</key><integer>99</integer>" +
                    "</map></array></llsd>";
                historyPost.Response.SetResult();
                var history = await ExpectEventAsync<ConferenceHistoryReceivedEvent>(historyReader, _ => true);
                Assert.Equal(created, history.SessionId);
                Assert.Equal(new ConferenceHistoryEntry(peer, "Peer", "Earlier", 99), Assert.Single(history.Entries));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AcceptConferenceMaps404ToSessionDoesNotExist()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var invites = client.Subscribe<ConferenceInvitationEvent>();
            await using var inviteReader = invites.ReadAllAsync(token).GetAsyncEnumerator(token);
            var peer = Guid.Parse("00000000-0000-0000-0000-000000000042");
            var invited = Guid.Parse("00000000-0000-0000-0000-000000000043");
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1, $"""
                    <map><key>message</key><string>ChatterBoxInvitation</string><key>body</key><map>
                    <key>instantmessage</key><map><key>message_params</key><map>
                    <key>id</key><uuid>{invited:D}</uuid><key>from_id</key><uuid>{peer:D}</uuid>
                    <key>from_name</key><string>Peer</string><key>message</key><string>Gone</string>
                    </map></map></map></map>
                    """));
                _ = await ExpectEventAsync<ConferenceInvitationEvent>(inviteReader, _ => true);

                grid.ConferenceFailureStatus = HttpStatusCode.NotFound;
                var accept = client.Chat.AcceptConferenceAsync(invited, token);
                var post = await grid.ConferencePosts.Reader.ReadAsync(token);
                post.Response.SetResult();
                var error = await Assert.ThrowsAsync<ConferenceException>(() => accept);
                Assert.Equal("SessionDoesNotExist", error.Code);
                var again = await Assert.ThrowsAsync<ConferenceException>(() => client.Chat.AcceptConferenceAsync(invited, token));
                Assert.Equal("ConferenceInvitationNotPending", again.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ConferenceStartUsesTheRegionVoiceServerTypeFromSimulatorFeatures()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.SimulatorFeaturesHandler = (_, _) => Task.FromResult(GridFixture.Ok(
                "<llsd><map><key>VoiceServerType</key><string>vivox</string></map></llsd>"));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var peer = Guid.Parse("00000000-0000-0000-0000-000000000042");
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));
                _ = await client.Features.GetAsync(token);

                grid.ConferenceFailureStatus = HttpStatusCode.BadRequest;
                var start = client.Chat.StartConferenceAsync([peer], token);
                var post = await grid.ConferencePosts.Reader.ReadAsync(token);
                Assert.Equal("vivox", KeyValue(post.Body, "voice_server_type"));
                var temporary = KeyValue(post.Body, "session-id");
                post.Response.SetResult();
                var legacy = await grid.Simulator.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(legacy.Body, out var message, out _));
                Assert.Equal(InstantDialog.SessionConferenceStart, message.Dialog);
                Assert.Equal(temporary, (await start).ToString("D"));
                grid.ConferenceFailureStatus = null;
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static string KeyValue(XElement body, string key)
        {
            return body.Descendants("key").Single(element => element.Value == key).ElementsAfterSelf().First().Value;
        }
    }
}
