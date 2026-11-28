using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task LegacySessionInviteLureAcceptAndFriendshipDeclineAreRouted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            await using var events = client.ReadEventsAsync().GetAsyncEnumerator(token);
            var sender = Guid.Parse("00000000-0000-0000-0000-000000000050");
            var session = Guid.Parse("00000000-0000-0000-0000-000000000051");
            try
            {
                await grid.ConnectAsync(client, token);

                // IM_SESSION_INVITE (13) is the legacy ad-hoc conference invitation the viewer still accepts.
                Send(108, 13, session, "Conference invite", "Peer");
                var invitation = await ExpectEventAsync<ConferenceInvitationEvent>(events, _ => true);
                Assert.Equal((session, sender, "Peer", "Conference invite"),
                    (invitation.ConferenceId, invitation.SenderId, invitation.SenderName, invitation.InitialText));

                // A repeated invite for the same session is ignored.
                Send(109, 13, session, "Again", "Peer");
                // The invite is pending, so a conference acceptance can be attempted for it; the capability path
                // itself is covered by the conference tests.

                // IM_LURE_ACCEPTED (23) confirms the recipient took the offer and clears it from the pending set.
                Send(111, 23, session, "Accepted", "Peer");
                var accepted = await ExpectEventAsync<TeleportMessageEvent>(events, item => item.Kind == TeleportMessageKind.Accepted);
                Assert.Equal((sender, "Peer", session), (accepted.SenderId, accepted.SenderName, accepted.TransactionId));

                // IM_FRIENDSHIP_DECLINED_DEPRECATED (40) clears a pending offer and publishes the decline.
                Send(112, 38, session, "Friend?", "Peer");
                await ExpectEventAsync<FriendshipOfferEvent>(events, _ => true);
                Send(113, 40, session, "No thanks", "Peer");
                var declined = await ExpectEventAsync<FriendshipDeclinedEvent>(events, _ => true);
                Assert.Equal((sender, "Peer"), (declined.SenderId, declined.SenderName));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }

            void Send(uint sequence, byte dialog, Guid conversation, string text, string name)
            {
                var message = new SimInstantMessage(sender, GridFixture.Agent, conversation, (InstantDialog)dialog, name, text, false);
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, sequence, SimMessages.InstantMessage(sender, Guid.Empty, message));
            }
        }
    }
}