using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task CallingCardOfferIsPublishedAndAnsweredWithTheViewerBodies()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var offers = client.Subscribe<CallingCardOfferedEvent>();
                await using var reader = offers.ReadAllAsync(token).GetAsyncEnumerator(token);

                using var responses = client.Subscribe<CallingCardResponseEvent>();
                await using var responseReader = responses.ReadAllAsync(token).GetAsyncEnumerator(token);
                var source = new Guid("aaaa5555-bbbb-6666-cccc-7777dddd8888");
                var transactionId = new Guid("1234abcd-1234-abcd-1234-abcd1234abcd");
                using var avatars = client.Subscribe<AvatarChangedEvent>();
                await using var avatarReader = avatars.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, SeatedAvatarBody(source, 0, localId: 50));
                grid.Simulator.Send(MessageId.NameValuePair, 105,
                    NameValueBody(source, "FirstName STRING RW S Source", "LastName STRING RW S Resident"));
                await ExpectEventAsync<AvatarChangedEvent>(avatarReader,
                    item => item.Entity.Id == source && item.Entity.NameValues?.ContainsKey("FirstName") == true);
                grid.Simulator.Send(MessageId.OfferCallingCard, 106, OfferBody(source, transactionId), PacketFlags.Reliable);
                var offer = await ExpectEventAsync<CallingCardOfferedEvent>(reader, item => item.TransactionId == transactionId);
                Assert.Equal((source, "Source Resident"), (offer.SourceId, offer.SourceName));

                var folderId = new Guid("22223333-4444-5555-6666-777788889999");
                await client.CallingCards.AcceptAsync(transactionId, folderId, token);
                var accept = await grid.Simulator.ExpectAsync(MessageId.AcceptCallingCard, token);
                Assert.True((accept.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(GridFixture.Agent, new Guid(accept.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(accept.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(transactionId, new Guid(accept.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(1, accept.Body[48]);
                Assert.Equal(folderId, new Guid(accept.Body.AsSpan(49, 16), bigEndian: true));

                await client.CallingCards.DeclineAsync(transactionId, token);
                var decline = await grid.Simulator.ExpectAsync(MessageId.DeclineCallingCard, token);
                Assert.Equal(48, decline.Body.Length);
                Assert.Equal(transactionId, new Guid(decline.Body.AsSpan(32, 16), bigEndian: true));

                var recipient = new Guid("33334444-5555-6666-7777-888899990000");
                await client.CallingCards.OfferAsync(recipient, transactionId, token);
                var sent = await grid.Simulator.ExpectAsync(MessageId.OfferCallingCard, token);
                Assert.Equal(recipient, new Guid(sent.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(transactionId, new Guid(sent.Body.AsSpan(48, 16), bigEndian: true));

                grid.Simulator.Send(MessageId.AcceptCallingCard, 107, ResponseBody(transactionId, folderId), PacketFlags.Reliable);
                var accepted = await ExpectEventAsync<CallingCardResponseEvent>(responseReader, item => item.TransactionId == transactionId);
                Assert.True(accepted.Accepted);
                grid.Simulator.Send(MessageId.DeclineCallingCard, 108, ResponseBody(transactionId, null), PacketFlags.Reliable);
                var declined = await ExpectEventAsync<CallingCardResponseEvent>(responseReader, item => item.TransactionId == transactionId && item.Accepted == false);
                Assert.False(declined.Accepted);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MutedCallingCardOfferIsDeclinedWithoutPublishing()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var offers = client.Subscribe<CallingCardOfferedEvent>();
            await using var reader = offers.ReadAllAsync(token).GetAsyncEnumerator(token);
            var muted = Guid.NewGuid();
            var allowed = Guid.NewGuid();
            var mutedTransaction = Guid.NewGuid();
            var allowedTransaction = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                client.Chat.Mute(muted);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104, SeatedAvatarBody(muted, 0, localId: 50));
                grid.Simulator.Send(MessageId.NameValuePair, 105,
                    NameValueBody(muted, "FirstName STRING RW S Muted", "LastName STRING RW S Resident"));
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, SeatedAvatarBody(allowed, 0, localId: 51));
                grid.Simulator.Send(MessageId.NameValuePair, 107,
                    NameValueBody(allowed, "FirstName STRING RW S Allowed", "LastName STRING RW S Resident"));
                grid.Simulator.Send(MessageId.OfferCallingCard, 108, OfferBody(muted, mutedTransaction), PacketFlags.Reliable);
                var decline = await grid.Simulator.ExpectAsync(MessageId.DeclineCallingCard, token);
                Assert.Equal(mutedTransaction, new Guid(decline.Body.AsSpan(32, 16), bigEndian: true));

                grid.Simulator.Send(MessageId.OfferCallingCard, 109, OfferBody(allowed, allowedTransaction), PacketFlags.Reliable);
                var offer = await ExpectEventAsync<CallingCardOfferedEvent>(reader, item => item.TransactionId == allowedTransaction);
                Assert.Equal(allowed, offer.SourceId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task CallingCardOfferFromUnknownAvatarIsDropped()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var offers = client.Subscribe<CallingCardOfferedEvent>();
            await using var reader = offers.ReadAllAsync(token).GetAsyncEnumerator(token);
            var unknown = Guid.NewGuid();
            var known = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.OfferCallingCard, 105, OfferBody(unknown, Guid.NewGuid()), PacketFlags.Reliable);
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, SeatedAvatarBody(known, 0, localId: 52));
                grid.Simulator.Send(MessageId.NameValuePair, 107,
                    NameValueBody(known, "FirstName STRING RW S Known", "LastName STRING RW S Resident"));
                var knownTransaction = Guid.NewGuid();
                grid.Simulator.Send(MessageId.OfferCallingCard, 108, OfferBody(known, knownTransaction), PacketFlags.Reliable);
                var offer = await ExpectEventAsync<CallingCardOfferedEvent>(reader, item => item.TransactionId == knownTransaction);
                Assert.Equal(known, offer.SourceId);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.DeclineCallingCard, TimeSpan.FromMilliseconds(50), token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] ResponseBody(Guid transactionId, Guid? folderId)
        {
            var body = new byte[folderId is null ? 48 : 65];
            GridFixture.Agent.ToByteArray(bigEndian: true).CopyTo(body, 0);
            GridFixture.Session.ToByteArray(bigEndian: true).CopyTo(body, 16);
            transactionId.ToByteArray(bigEndian: true).CopyTo(body, 32);
            if (folderId is { } folder)
            {
                body[48] = 1;
                folder.ToByteArray(bigEndian: true).CopyTo(body, 49);
            }

            return body;
        }

        private static byte[] OfferBody(Guid sourceId, Guid transactionId)
        {
            var body = new byte[64];
            sourceId.ToByteArray(bigEndian: true).CopyTo(body, 0);
            GridFixture.Session.ToByteArray(bigEndian: true).CopyTo(body, 16);
            GridFixture.Agent.ToByteArray(bigEndian: true).CopyTo(body, 32);
            transactionId.ToByteArray(bigEndian: true).CopyTo(body, 48);
            return body;
        }
    }
}