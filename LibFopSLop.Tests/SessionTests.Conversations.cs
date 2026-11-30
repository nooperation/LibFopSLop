using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ResidentEventsKeepObjectOwnerIdentityAndReplyToFriendshipByTransaction()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            await using var events = client.ReadEventsAsync().GetAsyncEnumerator(token);
            var sender = Guid.Parse("00000000-0000-0000-0000-000000000042");
            var id = Guid.Parse("00000000-0000-0000-0000-000000000043");
            try
            {
                await grid.ConnectAsync(client, token);
                Send(104, 19, "Named object", "Task text");
                Assert.Equal(new ObjectInstantMessageEvent(id, sender, false, "Named object", "Task text", false),
                    await ExpectEventAsync<ObjectInstantMessageEvent>(events, _ => true));

                Send(105, 31, "Named object", "Task alert");
                Assert.Equal(new ObjectInstantMessageEvent(null, sender, false, "Named object", "Task alert", true),
                    await ExpectEventAsync<ObjectInstantMessageEvent>(events, _ => true));

                Send(106, 20, "Peer", "Not available");
                Assert.Equal(new DoNotDisturbMessageEvent(sender, "Peer", "Not available"),
                    await ExpectEventAsync<DoNotDisturbMessageEvent>(events, _ => true));

                Send(107, 38, "Peer", "Friendship offer");
                Assert.Equal(new FriendshipOfferEvent(sender, "Peer", id, "Friendship offer") { SourceRegionHandle = GridFixture.RegionHandle },
                    await ExpectEventAsync<FriendshipOfferEvent>(events, _ => true));
                await client.Friends.RespondToOfferAsync(id, false, token);
                var response = await grid.Simulator.ExpectAsync((MessageId)0xFFFF012A, token);
                Assert.Equal(48, response.Body.Length);
                Assert.Equal(id, new Guid(response.Body.AsSpan(32), bigEndian: true));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }

            void Send(uint sequence, byte dialog, string name, string text)
            {
                var message = new SimInstantMessage(sender, GridFixture.Agent, id, (InstantDialog)dialog, name, text, false);
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, sequence, SimMessages.InstantMessage(sender, Guid.Empty, message));
            }
        }

        [Fact]
        public async Task FriendshipAcceptanceSendsTheOnlineNotificationGenericMessage()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var accepted = client.Subscribe<FriendshipAcceptedEvent>();
            await using var reader = accepted.ReadAllAsync(token).GetAsyncEnumerator(token);
            var sender = Guid.NewGuid();
            var transaction = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                var message = new SimInstantMessage(sender, GridFixture.Agent, transaction, InstantDialog.FriendshipAccepted,
                    "Peer", string.Empty, false);
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 104, SimMessages.InstantMessage(sender, Guid.Empty, message));
                var observed = await ExpectEventAsync<FriendshipAcceptedEvent>(reader, item => item.SenderId == sender);
                Assert.Equal("Peer", observed.SenderName);
                var notification = await grid.Simulator.ExpectAsync(MessageId.GenericMessage, token);
                Assert.True(SimMessages.TryReadGenericMessage(notification.Body, out var generic));
                Assert.Equal(GridFixture.Agent, generic.AgentId);
                Assert.Equal("requestonlinenotification", generic.Method);
                Assert.Equal([sender.ToString("D")], generic.Parameters);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void GenericMessageEmptyParametersUseTheViewerNullPlaceholder()
        {
            var body = SimMessages.GenericMessage(GridFixture.Agent, GridFixture.Session, "emptymutelist", []);
            Assert.True(SimMessages.TryReadGenericMessage(body, out var generic));
            Assert.Equal(GridFixture.Agent, generic.AgentId);
            Assert.Equal("emptymutelist", generic.Method);
            Assert.Equal([string.Empty], generic.Parameters);
        }

        [Fact]
        public async Task OfflineDirectMessageUsesTheViewerOfflineFlag()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var recipient = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Chat.SendDirectAsync(recipient, "Stored for later", offline: true, token);
                var packet = await grid.Simulator.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(packet.Body, out var message, out _));
                Assert.Equal(InstantDialog.Direct, message.Dialog);
                Assert.Equal(recipient, message.Recipient);
                Assert.True(message.IsOffline);
                Assert.Equal("Stored for later", message.Text);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SystemGodAndNoticeDialogsPublishTypedEvents()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            await using var events = client.ReadEventsAsync().GetAsyncEnumerator(token);
            var sender = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                var system = new SimInstantMessage(Guid.Empty, GridFixture.Agent, Guid.Empty, InstantDialog.Direct,
                    string.Empty, "System notice", false);
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 104,
                    SimMessages.InstantMessage(Guid.Empty, Guid.Empty, system));
                Assert.Equal(new SystemInstantMessageEvent(Guid.Empty, string.Empty, "System notice", InstantDialog.Direct, false),
                    await ExpectEventAsync<SystemInstantMessageEvent>(events, item => item.IsGodBroadcast == false));

                var broadcast = new SimInstantMessage(sender, Guid.Empty, Guid.Empty, InstantDialog.Direct,
                    "Godlike", "Broadcast", false);
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 105,
                    SimMessages.InstantMessage(sender, Guid.Empty, broadcast));
                Assert.Equal(new SystemInstantMessageEvent(sender, "Godlike", "Broadcast", InstantDialog.Direct, true),
                    await ExpectEventAsync<SystemInstantMessageEvent>(events, item => item.IsGodBroadcast == true));

                var conversation = Guid.NewGuid();
                var url = new SimInstantMessage(sender, GridFixture.Agent, conversation, InstantDialog.GotoUrl,
                    "Peer", "Visit this", false);
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 106,
                    SimMessages.InstantMessage(sender, Guid.Empty, url, System.Text.Encoding.UTF8.GetBytes("https://example.invalid/page ")));
                Assert.Equal(new InstantMessageNoticeEvent(sender, "Peer", conversation, InstantDialog.GotoUrl,
                    "Visit this", "https://example.invalid/page"),
                    await ExpectEventAsync<InstantMessageNoticeEvent>(events, item => item.Dialog == InstantDialog.GotoUrl));

                var box = new SimInstantMessage(sender, GridFixture.Agent, conversation, InstantDialog.MessageBox,
                    "Peer", "Box text", false);
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 107,
                    SimMessages.InstantMessage(sender, Guid.Empty, box));
                Assert.Equal(new InstantMessageNoticeEvent(sender, "Peer", conversation, InstantDialog.MessageBox,
                    "Box text", string.Empty),
                    await ExpectEventAsync<InstantMessageNoticeEvent>(events, item => item.Dialog == InstantDialog.MessageBox));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DoNotDisturbAnswersAFriendshipOfferWithoutASession()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var events = client.Subscribe<FriendshipOfferEvent>();
            await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
            var sender = Guid.NewGuid();
            var transaction = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Agent.SetDoNotDisturbAsync(true, "Busy now", token);
                var offer = new SimInstantMessage(sender, GridFixture.Agent, transaction, InstantDialog.FriendshipOffered,
                    "Peer", "Friendship offer", false);
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 104, SimMessages.InstantMessage(sender, Guid.Empty, offer));
                var received = await ExpectEventAsync<FriendshipOfferEvent>(reader, item => item.SenderId == sender);
                Assert.False(received.IsOffline);
                var reply = await grid.Simulator.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(reply.Body, out var dnd, out _));
                Assert.Equal(InstantDialog.DoNotDisturb, dnd.Dialog);
                Assert.Equal(sender, dnd.Recipient);
                Assert.Equal(Guid.Empty, dnd.Conversation);
                Assert.Equal("Busy now", dnd.Text);

                await client.Friends.RespondToOfferAsync(transaction, false, token);
                var decline = await grid.Simulator.ExpectAsync(MessageId.DeclineFriendship, token);
                Assert.Equal(transaction, new Guid(decline.Body.AsSpan(32, 16), bigEndian: true));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MutedFriendshipOfferIsDeclinedWithoutPublishing()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var events = client.Subscribe<FriendshipOfferEvent>();
            await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
            var muted = Guid.NewGuid();
            var allowed = Guid.NewGuid();
            var mutedTransaction = Guid.NewGuid();
            var allowedTransaction = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                client.Chat.Mute(muted);
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 104, SimMessages.InstantMessage(muted, Guid.Empty,
                    new SimInstantMessage(muted, GridFixture.Agent, mutedTransaction, InstantDialog.FriendshipOffered,
                        "Muted Peer", "Muted offer", false)));
                var decline = await grid.Simulator.ExpectAsync(MessageId.DeclineFriendship, token);
                Assert.Equal(mutedTransaction, new Guid(decline.Body.AsSpan(32, 16), bigEndian: true));

                // The muted offer produced no event; the next visible offer is the unmuted sender's.
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 105, SimMessages.InstantMessage(allowed, Guid.Empty,
                    new SimInstantMessage(allowed, GridFixture.Agent, allowedTransaction, InstantDialog.FriendshipOffered,
                        "Allowed Peer", "Allowed offer", false)));
                var received = await ExpectEventAsync<FriendshipOfferEvent>(reader, item => item.SenderId == allowed);
                Assert.Equal(allowedTransaction, received.TransactionId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task OfflineFriendshipOfferIsPublishedAndAcceptedThroughTheCapability()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var offers = client.Subscribe<FriendshipOfferEvent>();
            await using var reader = offers.ReadAllAsync(token).GetAsyncEnumerator(token);
            var sender = Guid.NewGuid();
            var transaction = Guid.NewGuid();
            var requests = new List<HttpRequestMessage>();
            grid.FriendshipHandler = async (request, cancellationToken) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Contains("from=" + sender.ToString("D"), request.RequestUri!.Query);
                requests.Add(request);
                await Task.CompletedTask;
                return GridFixture.Ok("<llsd><map><key>success</key><boolean>1</boolean></map></llsd>");
            };
            try
            {
                await grid.ConnectAsync(client, token);
                var offer = new SimInstantMessage(sender, GridFixture.Agent, transaction, InstantDialog.FriendshipOffered,
                    "Peer", "Offline offer", false) { IsOffline = true };
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 104, SimMessages.InstantMessage(sender, Guid.Empty, offer));
                var received = await ExpectEventAsync<FriendshipOfferEvent>(reader, item => item.SenderId == sender);
                Assert.True(received.IsOffline);
                await client.Friends.RespondToOfferAsync(transaction, true, token);
                Assert.Single(requests);
                Assert.Contains(sender, client.Friends.Buddies.Select(buddy => buddy.AgentId));
                Assert.Contains(sender, client.Friends.RecentPeople);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task TaskInventoryOfferCanBeDeclinedOnlyOnce()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            await using var events = client.ReadEventsAsync().GetAsyncEnumerator(token);
            var sender = Guid.Parse("00000000-0000-0000-0000-000000000042");
            var transaction = Guid.Parse("00000000-0000-0000-0000-000000000043");
            try
            {
                await grid.ConnectAsync(client, token);
                var offer = new SimInstantMessage(sender, GridFixture.Agent, transaction, (InstantDialog)9, "Scripted object", "A fixture", false);
                var incoming = SimMessages.InstantMessage(sender, Guid.Empty, offer);
                incoming[^6] = 6;
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 104, incoming);

                var received = await ExpectEventAsync<InventoryOfferEvent>(events, _ => true);
                Assert.Equal(new InventoryOfferEvent(sender, "Scripted object", transaction, InventoryOfferSource.Object, 6, null, "A fixture"), received);
                await client.Inventory.RespondToOfferAsync(transaction, null, token);
                var response = await grid.Simulator.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.Equal(11, response.Body[82]);
                Assert.Equal(sender, new Guid(response.Body.AsSpan(33, 16), bigEndian: true));
                Assert.Equal(transaction, new Guid(response.Body.AsSpan(83, 16), bigEndian: true));
                Assert.Equal(new byte[] { 1, 0, 0 }, response.Body[^8..^5]);
                await Assert.ThrowsAsync<InvalidOperationException>(() => client.Inventory.RespondToOfferAsync(transaction, null, token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task StoredDirectMessagesExposeTheSimulatorTimestamp()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            await using var events = client.ReadEventsAsync().GetAsyncEnumerator(token);
            var sender = Guid.Parse("00000000-0000-0000-0000-000000000042");
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Chat.RequestOfflineMessagesAsync(token);
                var retrieval = await grid.Simulator.ExpectAsync(MessageId.RetrieveInstantMessages, token);
                Assert.Equal(32, retrieval.Body.Length);

                var message = new SimInstantMessage(sender, GridFixture.Agent, Guid.Empty, InstantDialog.Direct, "Peer", "Stored text", false);
                var incoming = SimMessages.InstantMessage(sender, Guid.Empty, message);
                incoming[81] = 1;
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(incoming.AsSpan(99), 1700000000);
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 104, incoming);
                var received = await ExpectEventAsync<InstantMessageReceivedEvent>(events, _ => true);
                Assert.Equal(new InstantMessageReceivedEvent(sender, "Peer", "Stored text")
                {
                    IsOffline = true,
                    SentAt = new DateTimeOffset(2023, 11, 14, 22, 13, 20, TimeSpan.Zero),
                }, received);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ConferenceWaitsForStartReplyAndRequiresAcceptingAnInvitation()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            await using var events = client.ReadEventsAsync(token).GetAsyncEnumerator();
            var peer = Guid.Parse("00000000-0000-0000-0000-000000000042");
            var created = Guid.Parse("00000000-0000-0000-0000-000000000043");
            var invited = Guid.Parse("00000000-0000-0000-0000-000000000044");
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));

                var start = client.Chat.StartConferenceAsync([peer], token);
                var startPost = await grid.ConferencePosts.Reader.ReadAsync(token);
                Assert.Equal("start conference", startPost.Body.Descendants("key").Single(key => key.Value == "method").ElementsAfterSelf().First().Value);
                Assert.Equal("webrtc", startPost.Body.Descendants("key").Single(key => key.Value == "voice_server_type").ElementsAfterSelf().First().Value);
                Assert.Equal(peer.ToString("D"), startPost.Body.Descendants("array").Single().Element("uuid")?.Value);
                var temporary = startPost.Body.Descendants("key").Single(key => key.Value == "session-id").ElementsAfterSelf().First().Value;
                startPost.Response.SetResult();
                Assert.False(start.IsCompleted);

                var poll = await grid.Polls.Reader.ReadAsync(token);
                poll.Batch.SetResult(Batch(2, $"""
                    <map><key>message</key><string>ChatterBoxSessionStartReply</string><key>body</key><map>
                    <key>success</key><boolean>true</boolean><key>temp_session_id</key><uuid>{temporary}</uuid>
                    <key>session_id</key><uuid>{created:D}</uuid></map></map>
                    <map><key>message</key><string>ChatterBoxInvitation</string><key>body</key><map>
                    <key>instantmessage</key><map><key>message_params</key><map><key>id</key><uuid>{invited:D}</uuid>
                    <key>from_id</key><uuid>{peer:D}</uuid><key>from_name</key><string>Peer</string>
                    <key>message</key><string>Invitation text</string></map></map></map></map>
                    """));
                Assert.Equal(created, await start);
                Assert.Equal(new ConferenceInvitationEvent(invited, peer, "Peer", "Invitation text"), await ExpectEventAsync<ConferenceInvitationEvent>(events, _ => true));

                var pending = await Assert.ThrowsAsync<ConferenceException>(() => client.Chat.SendConferenceMessageAsync(invited, "not joined yet", token));
                Assert.Equal("ConferenceNotJoined", pending.Code);
                var accept = client.Chat.AcceptConferenceAsync(invited, token);
                var acceptPost = await grid.ConferencePosts.Reader.ReadAsync(token);
                Assert.Equal("accept invitation", acceptPost.Body.Descendants("string").Single().Value);
                Assert.Equal(invited.ToString("D"), acceptPost.Body.Descendants("uuid").Single().Value);
                acceptPost.Response.SetResult();
                await accept;

                await client.Chat.SendConferenceMessageAsync(invited, "joined", token);
                var packet = await grid.Simulator.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(packet.Body, out var outgoing));
                Assert.Equal(InstantDialog.SessionMessage, outgoing.Dialog);
                Assert.Equal(invited, outgoing.Conversation);
                Assert.Equal("joined", outgoing.Text);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
        [Fact]
        public async Task MatureAccessResidentAutoDeclinesAdultLuresAndReportsLureRegionData()
        {
            var peer = new SimulatorFixture();
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(GridFixture.Ok("<llsd><map/></llsd>")), async (client, token) =>
            {
                using var offers = client.Subscribe<TeleportMessageEvent>();
                using var blocked = client.Subscribe<TeleportLureBlockedEvent>();
                await using var offerReader = offers.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var blockedReader = blocked.ReadAllAsync(token).GetAsyncEnumerator(token);
                var sender = Guid.Parse("aaaa5555-6666-7777-8888-999999999999");
                var adultTransaction = Guid.NewGuid();
                peer.Send(MessageId.ImprovedInstantMessage, 120, LureMessage(sender, adultTransaction,
                    "1024|2048|10|20|30|40|50|60|A"));
                var declined = await ExpectEventAsync<TeleportLureBlockedEvent>(blockedReader, _ => true);
                Assert.Equal(adultTransaction, declined.TransactionId);
                Assert.Equal((byte)42, declined.RegionAccess);
                Assert.Equal(((ulong)1024 << 32) | 2048, declined.RegionHandle);

                var notice = await peer.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(notice.Body, out var textReply, out _));
                Assert.Equal(InstantDialog.Direct, textReply.Dialog);
                Assert.Equal(adultTransaction, textReply.Conversation);
                Assert.Equal("The Resident cannot visit this region.", textReply.Text);
                var decline = await peer.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(decline.Body, out var declineReply, out var emptyBucket));
                Assert.Equal(InstantDialog.TeleportDeclined, declineReply.Dialog);
                Assert.Equal(adultTransaction, declineReply.Conversation);
                Assert.Equal(string.Empty, declineReply.Text);
                Assert.Equal(new byte[] { 0 }, emptyBucket.ToArray());

                var pgTransaction = Guid.NewGuid();
                peer.Send(MessageId.ImprovedInstantMessage, 123, LureMessage(sender, pgTransaction,
                    "1024|2048|11|21|31|41|51|61|PG"));
                var offer = await ExpectEventAsync<TeleportMessageEvent>(offerReader, _ => true);
                Assert.Equal(pgTransaction, offer.TransactionId);
                Assert.Equal(((ulong)1024 << 32) | 2048, offer.RegionHandle);
                Assert.Equal(new Vector3(11, 21, 31), offer.RegionPosition);
                Assert.Equal(new Vector3(41, 51, 61), offer.LookAt);
                Assert.Equal((byte)13, offer.RegionAccess);
                Assert.False(offer.RequiresMaturityIncrease);
            }, peer, LureLogin("M", "M"));
        }

        [Fact]
        public async Task AdultWithLowerPreferenceSeesAdultLuresRequireAMaturityIncrease()
        {
            var peer = new SimulatorFixture();
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(GridFixture.Ok("<llsd><map/></llsd>")), async (client, token) =>
            {
                using var offers = client.Subscribe<TeleportMessageEvent>();
                await using var offerReader = offers.ReadAllAsync(token).GetAsyncEnumerator(token);
                var sender = Guid.Parse("bbbb5555-6666-7777-8888-999999999999");
                var mature = Guid.NewGuid();
                peer.Send(MessageId.ImprovedInstantMessage, 120, LureMessage(sender, mature,
                    "1024|2048|10|20|30|40|50|60|M"));
                var matureOffer = await ExpectEventAsync<TeleportMessageEvent>(offerReader, item => item.TransactionId == mature);
                Assert.Equal((byte)21, matureOffer.RegionAccess);
                Assert.False(matureOffer.RequiresMaturityIncrease);

                var adult = Guid.NewGuid();
                peer.Send(MessageId.ImprovedInstantMessage, 121, LureMessage(sender, adult,
                    "1024|2048|10|20|30|40|50|60|A"));
                var adultOffer = await ExpectEventAsync<TeleportMessageEvent>(offerReader, item => item.TransactionId == adult);
                Assert.Equal((byte)42, adultOffer.RegionAccess);
                Assert.True(adultOffer.RequiresMaturityIncrease);
            }, peer, LureLogin("A", "M"));
        }

        private static LoginData LureLogin(string accessMax, string preferred)
        {
            var baseline = OfferLogin();
            return new LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode, GridFixture.Simulator, GridFixture.RegionHandle,
                GridFixture.Seed)
            {
                Inventory = baseline.Inventory,
                Library = baseline.Library,
                Benefits = baseline.Benefits,
                AgentAccessMax = accessMax,
                AgentRegionAccess = preferred,
            };
        }

        private static byte[] LureMessage(Guid sender, Guid transaction, string lure)
        {
            var message = new SimInstantMessage(sender, GridFixture.Agent, transaction, InstantDialog.TeleportOffer, "Sender", "Join me", false);
            var bucket = System.Text.Encoding.UTF8.GetBytes(lure + "\0");
            return SimMessages.InstantMessage(sender, Guid.Empty, message, bucket);
        }

        [Fact]
        public void LureBucketParsesRegionAccessAndRejectsMalformedFields()
        {
            Assert.True(SimMessages.TryReadLureBucket(System.Text.Encoding.UTF8.GetBytes("1024|2048|1|2|3|4|5|6|A"), out var adult));
            Assert.Equal(((ulong)1024 << 32) | 2048, adult.RegionHandle);
            Assert.Equal(new Vector3(1, 2, 3), adult.Position);
            Assert.Equal(new Vector3(4, 5, 6), adult.LookAt);
            Assert.Equal((byte)42, adult.RegionAccess);
            Assert.True(SimMessages.TryReadLureBucket(System.Text.Encoding.UTF8.GetBytes("0|0|1|2|3|4|5|6"), out var none));
            Assert.Equal((byte)0, none.RegionAccess);
            Assert.False(SimMessages.TryReadLureBucket(System.Text.Encoding.UTF8.GetBytes("1|2|3"), out _));
            Assert.False(SimMessages.TryReadLureBucket(System.Text.Encoding.UTF8.GetBytes("1|2|3|4|5|6|7|x|A"), out _));
        }

    }
}

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ChatSessionRequestVerbsCarryTheViewerBodiesAndFallBackOnBadRequest()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var peer = Guid.Parse("00000000-0000-0000-0000-000000000042");
            var other = Guid.Parse("00000000-0000-0000-0000-000000000043");
            var session = Guid.Parse("00000000-0000-0000-0000-000000000044");
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));

                var p2p = client.Chat.StartP2PVoiceAsync(peer, cancellationToken: token);
                var p2pPost = await grid.ConferencePosts.Reader.ReadAsync(token);
                Assert.Equal("start p2p voice", Method(p2pPost.Body));
                Assert.Equal(peer.ToString("D"), KeyValue(p2pPost.Body, "params"));
                Assert.Equal("webrtc", KeyValue(p2pPost.Body, "voice_server_type"));
                p2pPost.Response.SetResult();
                var p2pSession = await p2p;
                Assert.Equal(KeyValue(p2pPost.Body, "session-id"), p2pSession.ToString("D"));

                var invite = client.Chat.InviteToConferenceAsync(session, [other], token);
                var invitePost = await grid.ConferencePosts.Reader.ReadAsync(token);
                Assert.Equal("invite", Method(invitePost.Body));
                Assert.Equal(other.ToString("D"), invitePost.Body.Descendants("array").Single().Element("uuid")?.Value);
                invitePost.Response.SetResult();
                await invite;

                var mute = client.Chat.MuteConferenceSpeakerAsync(session, peer, muteText: true, muteVoice: false, token);
                var mutePost = await grid.ConferencePosts.Reader.ReadAsync(token);
                Assert.Equal("mute update", Method(mutePost.Body));
                Assert.Equal(peer.ToString("D"), KeyValue(mutePost.Body, "agent_id"));
                Assert.Equal("true", KeyValue(mutePost.Body, "text"));
                Assert.Equal("false", KeyValue(mutePost.Body, "voice"));
                mutePost.Response.SetResult();
                await mute;

                var moderation = client.Chat.UpdateConferenceModerationAsync(session, true, token);
                var moderationPost = await grid.ConferencePosts.Reader.ReadAsync(token);
                Assert.Equal("session update", Method(moderationPost.Body));
                Assert.Equal("true", KeyValue(moderationPost.Body, "voice"));
                moderationPost.Response.SetResult();
                await moderation;

                using var histories = client.Subscribe<ConferenceHistoryReceivedEvent>();
                await using var historyReader = histories.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.ConferenceReplyBody = $"<llsd><array><map><key>from_id</key><uuid>{peer:D}</uuid><key>from</key><string>Peer</string>" +
                    "<key>message</key><string>Earlier text</string><key>time</key><integer>1234</integer></map></array></llsd>";
                var history = client.Chat.FetchConferenceHistoryAsync(session, token);
                var historyPost = await grid.ConferencePosts.Reader.ReadAsync(token);
                Assert.Equal("fetch history", Method(historyPost.Body));
                historyPost.Response.SetResult();
                var entry = Assert.Single(await history);
                Assert.Equal(new ConferenceHistoryEntry(peer, "Peer", "Earlier text", 1234), entry);
                var historyEvent = await ExpectEventAsync<ConferenceHistoryReceivedEvent>(historyReader, _ => true);
                Assert.Equal(session, historyEvent.SessionId);
                grid.ConferenceReplyBody = "";

                var decline = client.Chat.DeclineConferenceAsync(session, p2pVoice: true, token);
                var declinePost = await grid.ConferencePosts.Reader.ReadAsync(token);
                Assert.Equal("decline p2p voice", Method(declinePost.Body));
                declinePost.Response.SetResult();
                await decline;

                grid.ConferenceFailureStatus = System.Net.HttpStatusCode.BadRequest;
                var fallback = client.Chat.StartConferenceAsync([peer], token);
                var fallbackPost = await grid.ConferencePosts.Reader.ReadAsync(token);
                Assert.Equal("start conference", Method(fallbackPost.Body));
                var temporary = KeyValue(fallbackPost.Body, "session-id");
                fallbackPost.Response.SetResult();
                var legacy = await grid.Simulator.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(legacy.Body, out var legacyMessage, out var bucket));
                Assert.Equal(InstantDialog.SessionConferenceStart, legacyMessage.Dialog);
                Assert.Equal(Guid.Parse(temporary), legacyMessage.Conversation);
                Assert.Equal(peer.ToByteArray(bigEndian: true), bucket.ToArray());
                Assert.Equal(temporary, (await fallback).ToString("D"));
                grid.ConferenceFailureStatus = null;
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }

            static string Method(System.Xml.Linq.XElement body)
            {
                return KeyValue(body, "method");
            }

            static string KeyValue(System.Xml.Linq.XElement body, string key)
            {
                return body.Descendants("key").First(element => element.Value == key).ElementsAfterSelf().First().Value;
            }
        }
    }
}
