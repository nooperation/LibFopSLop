using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task OfflineMessageCapabilityRowsEnterTheInstantMessagePipeline()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var directSender = Guid.NewGuid();
            var friendSender = Guid.NewGuid();
            var offerSender = Guid.NewGuid();
            var friendTransaction = Guid.NewGuid();
            var offerTransaction = Guid.NewGuid();
            var assetId = Guid.NewGuid();
            var noticeSender = Guid.NewGuid();
            var noticeTransaction = Guid.NewGuid();
            var noticeGroup = Guid.NewGuid();
            var invitedGroup = Guid.NewGuid();
            var giftTransaction = Guid.NewGuid();
            var bucket = new byte[17];
            bucket[0] = 2;
            assetId.TryWriteBytes(bucket.AsSpan(1), bigEndian: true, out _);
            var offline = $"""
                <llsd><array>
                {OfflineRow(directSender, "Direct Sender", "Hello offline", 0, Guid.NewGuid(), 1_700_000_001, null)}
                {OfflineRow(friendSender, "Friend Sender", "Be my friend", 38, friendTransaction, 1_700_000_002, null)}
                {OfflineRow(offerSender, "Offer Sender", "Take this", 4, offerTransaction, 1_700_000_003, bucket)}
                {OfflineRow(noticeSender, "Notice Sender", "Subject|Body", 32, noticeTransaction, 1_700_000_004,
                    System.Text.Encoding.UTF8.GetBytes("7|7|Card"), noticeGroup)}
                {OfflineRow(giftTransaction, "New Friend", "Hello", 38, Guid.Empty, 1_700_000_007, null, assetId)}
                {OfflineRow(directSender, "Inviter", "Join us", 3, Guid.Empty, 1_700_000_005, new byte[20], invitedGroup)}
                {OfflineRow(directSender, "Giver", "Object's gift", 9, Guid.Empty, 1_700_000_006, [10], giftTransaction)}
                </array></llsd>
                """;
            var simulator = new SimulatorFixture();
            using var http = new GridHttp(new StubHttpHandler((request, _) =>
            {
                if (request.RequestUri == GridFixture.Seed)
                {
                    return Task.FromResult(GridFixture.Ok("""
                        <llsd><map>
                        <key>ReadOfflineMsgs</key><uri>https://example.invalid/offline</uri>
                        <key>AcceptFriendship</key><uri>https://example.invalid/friendship</uri>
                        <key>AcceptGroupInvite</key><uri>https://example.invalid/group-invite</uri>
                        </map></llsd>
                        """));
                }

                Assert.Equal("https://example.invalid/offline", request.RequestUri!.AbsoluteUri);
                return Task.FromResult(GridFixture.Ok(offline));
            }));
            var login = new LoginData(GridFixture.Agent, GridFixture.Session, GridFixture.CircuitCode, GridFixture.Simulator,
                GridFixture.RegionHandle, GridFixture.Seed);
            await using var client = new SecondLifeClient(new SessionServices(
                (_, _, _, _) => Task.FromResult(login), http.GrantSeedAsync, _ => simulator, new ManualClock(), http));
            using var messages = client.Subscribe<InstantMessageReceivedEvent>();
            using var friendship = client.Subscribe<FriendshipOfferEvent>();
            using var offers = client.Subscribe<InventoryOfferEvent>();
            using var notices = client.Subscribe<GroupNoticeEvent>();
            using var invitations = client.Subscribe<GroupInvitationEvent>();
            await using var invitationReader = invitations.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var noticeReader = notices.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var messageReader = messages.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var friendshipReader = friendship.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var offerReader = offers.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                var connecting = client.ConnectAsync("Fixture", "fixture-password", cancellationToken: token);
                var opener = await simulator.ExpectAsync(MessageId.UseCircuitCode, token);
                simulator.Ack(100, opener.Sequence);
                await simulator.ExpectAsync(MessageId.CompleteAgentMovement, token);
                simulator.Send(MessageId.RegionHandshake, 101, new byte[207]);
                var reply = await simulator.ExpectAsync(MessageId.RegionHandshakeReply, token);
                simulator.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent));
                simulator.Ack(103, reply.Sequence);
                await connecting.WaitAsync(token);

                var rows = await client.Chat.FetchOfflineMessagesAsync(token);
                Assert.Equal(7, rows.Count);

                // Each row is converted to an ImprovedInstantMessage-shaped packet and handled by the same
                // offer/text pipeline as live traffic (llimprocessing.cpp:1680-1708).
                var direct = await ExpectEventAsync<InstantMessageReceivedEvent>(messageReader, item => item.SenderId == directSender);
                Assert.Equal(("Direct Sender", "Hello offline", true), (direct.SenderName, direct.Text, direct.IsOffline));
                Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_700_000_001), direct.SentAt);

                var friend = await ExpectEventAsync<FriendshipOfferEvent>(friendshipReader, item => item.SenderId == friendSender);
                Assert.Equal((friendTransaction, "Be my friend", true), (friend.TransactionId, friend.Text, friend.IsOffline));
                Assert.Equal(GridFixture.RegionHandle, friend.SourceRegionHandle);

                // The grid stores a friendship offer without a transaction id
                var newFriend = await ExpectEventAsync<FriendshipOfferEvent>(friendshipReader, _ => true);
                Assert.Equal((giftTransaction, giftTransaction, true), (newFriend.SenderId, newFriend.TransactionId, newFriend.IsOffline));

                var offer = await ExpectEventAsync<InventoryOfferEvent>(offerReader, item => item.SenderId == offerSender);
                Assert.Equal((offerTransaction, InventoryOfferSource.Resident, 2, assetId, "Take this"),
                    (offer.TransactionId, offer.Source, offer.AssetType, offer.ItemId, offer.Text));

                // An object's gift without a transaction id is answered by its asset_id (llimprocessing.cpp:943)
                var gift = await ExpectEventAsync<InventoryOfferEvent>(offerReader, item => item.Source == InventoryOfferSource.Object);
                Assert.Equal((giftTransaction, 10), (gift.TransactionId, gift.AssetType));

                // The grid stores an invitation without the group mark: the resident is the sender, the group is in asset_id
                var invitation = await ExpectEventAsync<GroupInvitationEvent>(invitationReader, _ => true);
                Assert.Equal((invitedGroup, invitedGroup, "Inviter", true), (invitation.GroupId, invitation.PendingId, invitation.SenderName, invitation.IsOffline));

                // An offline group notice row names its group in asset_id (processNewMessage's aux_id) with a text
                // bucket "asset_type|wearable_type|item_name" (llimprocessing.cpp:685-705, 1697-1714).
                var notice = await ExpectEventAsync<GroupNoticeEvent>(noticeReader, item => item.SenderName == "Notice Sender");
                Assert.Equal((noticeGroup, "Subject", "Body", true, noticeTransaction, 7, "Card"),
                    (notice.GroupId, notice.Subject, notice.Text, notice.HasAttachment, notice.AttachmentTransactionId, notice.AttachmentAssetType, notice.AttachmentName));
            }
            finally
            {
                simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task OfflineMessagesAreRequestedAutomaticallyOnceTheMuteListLoads()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var sender = Guid.NewGuid();
            var conversation = Guid.NewGuid();
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var fetches = 0;
            grid.OfflineMessagesHandler = (request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Interlocked.Increment(ref fetches);
                return Task.FromResult(GridFixture.Ok($"<llsd><array>{OfflineRow(sender, "Offline Sender", "Queued",
                    0, conversation, 1_700_000_001, null)}</array></llsd>"));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var messages = client.Subscribe<InstantMessageReceivedEvent>();
            await using var reader = messages.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.MuteListRequest, token);

                // UseCachedMuteList completes the startup mute load without an xfer; the idle poll may now request
                // offline messages automatically (llimprocessing.cpp:1540-1571).
                grid.Simulator.Send(MessageId.UseCachedMuteList, 105, GridFixture.Agent.ToByteArray(bigEndian: true));
                var message = await ExpectEventAsync<InstantMessageReceivedEvent>(reader, item => item.SenderId == sender);
                Assert.Equal(("Offline Sender", "Queued", true), (message.SenderName, message.Text, message.IsOffline));
                Assert.Equal(1, Volatile.Read(ref fetches));

                // The automatic request consumed the session's single offline-message attempt.
                var again = await client.Chat.RetrieveOfflineMessagesAsync(true, token);
                Assert.Equal("AlreadyRequested", again.Method);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task OfflineMessagesFallBackToTheLegacyRequestWhenTheCapabilityIsAbsent()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.MuteListRequest, token);
                grid.Simulator.Send(MessageId.UseCachedMuteList, 106, GridFixture.Agent.ToByteArray(bigEndian: true));

                // Without ReadOfflineMsgs the viewer sends RetrieveInstantMessages instead.
                var legacy = await grid.Simulator.ExpectAsync(MessageId.RetrieveInstantMessages, token);
                Assert.Equal(GridFixture.Agent, new Guid(legacy.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(legacy.Body.AsSpan(16, 16), bigEndian: true));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MuteListTimeoutFallsBackToTheCacheAndUnblocksOfflineMessages()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var missing = client.Subscribe<MuteListCacheMissingEvent>();
            await using var reader = missing.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.MuteListRequest, token);
                await WaitForAsync(() => grid.Clock.HasOneShotTimer(TimeSpan.FromSeconds(30)), token);

                // LLMuteList::updateLoadState waits 30 seconds, then tries the per-account cache once.
                grid.Clock.Advance(TimeSpan.FromSeconds(31));
                await ExpectEventAsync<MuteListCacheMissingEvent>(reader, _ => true);
                await grid.Simulator.ExpectAsync(MessageId.RetrieveInstantMessages, token);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static string OfflineRow(Guid from, string fromName, string text, int dialog, Guid transaction, uint timestamp,
            byte[]? bucket, Guid asset = default)
        {
            var bucketXml = bucket is null
                ? ""
                : $"<key>binary_bucket</key><binary encoding=\"base64\">{Convert.ToBase64String(bucket)}</binary>";
            return $"""
                <map>
                <key>from_agent_id</key><uuid>{from:D}</uuid>
                <key>to_agent_id</key><uuid>{GridFixture.Agent:D}</uuid>
                <key>from_agent_name</key><string>{fromName}</string>
                <key>message</key><string>{text}</string>
                <key>dialog</key><integer>{dialog}</integer>
                <key>timestamp</key><integer>{timestamp}</integer>
                <key>offline</key><integer>1</integer>
                <key>transaction-id</key><uuid>{transaction:D}</uuid>
                <key>asset_id</key><uuid>{asset:D}</uuid>
                <key>region_id</key><uuid>{Guid.Empty:D}</uuid>
                <key>local_x</key><real>10</real><key>local_y</key><real>20</real><key>local_z</key><real>30</real>
                <key>parent_estate_id</key><integer>1</integer>
                {bucketXml}
                </map>
                """;
        }
    }
}
