using System.Buffers.Binary;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public void InstantMessageMetadataRoundTrips()
        {
            var metadata = NoticeMetadata("TestNotice", "hello");
            var message = new SimInstantMessage(Guid.NewGuid(), GridFixture.Agent, Guid.NewGuid(), InstantDialog.Direct, "Peer", "Hello", false);
            var raw = SimMessages.InstantMessage(message.Sender, Guid.Empty, message, [], metadata);
            Assert.True(PacketCodec.TryDecode(PacketCodec.Encode(MessageId.ImprovedInstantMessage, 1, raw), out var packet));
            Assert.Equal(raw, packet.Body);
            Assert.True(SimMessages.TryReadInstantMessage(packet.Body, out var parsed, out var bucket, out var parsedMetadata));
            Assert.Equal(metadata, parsedMetadata.ToArray());
            Assert.Empty(bucket.ToArray());
            Assert.Equal("Hello", parsed.Text);
            var decoded = Assert.IsType<LlsdXml.Map>(LlsdBinary.Read(parsedMetadata));
            var notice = Assert.IsType<LlsdXml.Map>(decoded.Entries["notice"]);
            Assert.Equal("TestNotice", Assert.IsType<LlsdXml.Scalar<string>>(notice.Entries["id"]).Data);
        }

        [Fact]
        public async Task InstantMessageMetadataNoticeAndObjectSlurlArePublished()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var messages = client.Subscribe<InstantMessageReceivedEvent>();
            using var objectMessages = client.Subscribe<ObjectInstantMessageEvent>();
            await using var messageReader = messages.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var objectReader = objectMessages.ReadAllAsync(token).GetAsyncEnumerator(token);
            var sender = Guid.NewGuid();
            var conversation = Guid.NewGuid();
            var objectId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);

                // ImprovedInstantMessage MetaData is binary LLSD; the viewer exposes notice.id and notice.data.
                var direct = new SimInstantMessage(sender, GridFixture.Agent, conversation, InstantDialog.Direct, "Peer", "Hello", false);
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 120, SimMessages.InstantMessage(sender, Guid.Empty, direct, [], NoticeMetadata("TestNotice", "hello")), PacketFlags.Reliable);
                var received = await ExpectEventAsync<InstantMessageReceivedEvent>(messageReader, item => item.SenderId == sender);
                var metadata = Assert.IsType<LlsdXml.Map>(received.Metadata);
                Assert.True(metadata.Entries.ContainsKey("notice"));
                Assert.Equal("TestNotice", received.NoticeId);
                var noticeData = Assert.IsType<LlsdXml.Map>(received.NoticeData);
                Assert.Equal("hello", Assert.IsType<LlsdXml.Scalar<string>>(noticeData.Entries["data"]).Data);

                // Object IMs carry a NUL-terminated slurl bucket; the viewer stops at the first NUL.
                var objectMessage = new SimInstantMessage(sender, GridFixture.Agent, objectId, InstantDialog.ObjectMessage, "Object", "Touched", false);
                var bucket = Encoding.UTF8.GetBytes("secondlife://Fixture/1/2/3\0ignored");
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, 121, SimMessages.InstantMessage(sender, Guid.Empty, objectMessage, bucket), PacketFlags.Reliable);
                var observed = await ExpectEventAsync<ObjectInstantMessageEvent>(objectReader, item => item.ObjectId == objectId);
                Assert.Equal("secondlife://Fixture/1/2/3", observed.Slurl);
                Assert.False(observed.IsAlert);
                Assert.Null(observed.Metadata);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DirectMessageToOfflineBuddyUsesTheViewerOfflineFlag()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var friend = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);

                // An offline presence notification primes the status consumed when the friendship forms.
                grid.Simulator.Send(MessageId.OfflineNotification, 130, PresenceBody(friend), PacketFlags.Reliable);
                grid.Simulator.Send(
                    MessageId.ImprovedInstantMessage,
                    131,
                    SimMessages.InstantMessage(
                        friend,
                        Guid.Empty,
                        new SimInstantMessage(friend, GridFixture.Agent, Guid.NewGuid(), InstantDialog.FriendshipAccepted, "Friend", "", false)),
                    PacketFlags.Reliable);
                await WaitForAsync(() => client.Friends.Buddies.Any(buddy => buddy.AgentId == friend), token);
                Assert.False(Assert.Single(client.Friends.Buddies, buddy => buddy.AgentId == friend).Online);

                await client.Chat.SendDirectAsync(friend, "Offline note", token);
                var packet = await grid.Simulator.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(packet.Body, out var message, out _));
                Assert.Equal(friend, message.Recipient);
                Assert.True(message.IsOffline);
                Assert.Equal("Offline note", message.Text);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GodlikeLureAutoAcceptsWithTheViewerLureFlags()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var offers = client.Subscribe<TeleportMessageEvent>();
            await using var offerReader = offers.ReadAllAsync(token).GetAsyncEnumerator(token);
            var sender = Guid.NewGuid();
            var lure = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);

                var godlike = new SimInstantMessage(sender, GridFixture.Agent, lure, InstantDialog.GodlikeTeleportOffer, "God", "Come here", false);
                grid.Simulator.Send(
                    MessageId.ImprovedInstantMessage,
                    122,
                    SimMessages.InstantMessage(
                        sender,
                        Guid.Empty,
                        godlike,
                        Encoding.UTF8.GetBytes("1024|2048|10|20|30|1|2|3|PG")),
                    PacketFlags.Reliable);
                var offer = await ExpectEventAsync<TeleportMessageEvent>(offerReader, item => item.Godlike);
                Assert.Equal(lure, offer.TransactionId);
                Assert.Equal(((ulong)1024 << 32) | 2048, offer.RegionHandle);
                Assert.Equal(new System.Numerics.Vector3(10, 20, 30), offer.RegionPosition);
                Assert.Equal(new System.Numerics.Vector3(1, 2, 3), offer.LookAt);
                Assert.False(offer.RequiresMaturityIncrease);

                // The viewer force-accepts and sends TeleportLureRequest (llagent.cpp:4390-4421).
                var request = await grid.Simulator.ExpectAsync(MessageId.TeleportLureRequest, token);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(lure, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(TeleportFlags.ViaGodlikeLure | TeleportFlags.DisableCancel, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(48, 4)));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GodlikeLureForBlockedMaturityIsDeclinedWithTheViewerMessages()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var blocked = client.Subscribe<TeleportLureBlockedEvent>();
            await using var blockedReader = blocked.ReadAllAsync(token).GetAsyncEnumerator(token);
            var sender = Guid.NewGuid();
            var lure = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);

                // An empty agent_access_max is the viewer's teen account: mature and adult destinations are blocked.
                var godlike = new SimInstantMessage(sender, GridFixture.Agent, lure, InstantDialog.GodlikeTeleportOffer, "God", "Come here", false);
                grid.Simulator.Send(
                    MessageId.ImprovedInstantMessage,
                    123,
                    SimMessages.InstantMessage(
                        sender,
                        Guid.Empty,
                        godlike,
                        Encoding.UTF8.GetBytes("1024|2048|10|20|30|1|2|3|M")),
                    PacketFlags.Reliable);
                var denied = await ExpectEventAsync<TeleportLureBlockedEvent>(blockedReader, item => item.TransactionId == lure);
                Assert.Equal(((ulong)1024 << 32) | 2048, denied.RegionHandle);
                Assert.Equal((byte)21, denied.RegionAccess);

                var notice = await grid.Simulator.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(notice.Body, out var noticeMessage, out _));
                Assert.Equal((GridFixture.Agent, sender, lure, InstantDialog.Direct), (noticeMessage.Sender, noticeMessage.Recipient, noticeMessage.Conversation, noticeMessage.Dialog));
                Assert.Equal("The Resident cannot visit this region.", noticeMessage.Text);

                var decline = await grid.Simulator.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(decline.Body, out var declineMessage, out _));
                Assert.Equal((GridFixture.Agent, sender, lure, InstantDialog.TeleportDeclined), (declineMessage.Sender, declineMessage.Recipient, declineMessage.Conversation, declineMessage.Dialog));
                Assert.Equal(string.Empty, declineMessage.Text);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GodlikeLureForHigherMaturityPublishesTheIncreaseWithoutTeleporting()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var login = new LoginData(
                GridFixture.Agent,
                GridFixture.Session,
                GridFixture.CircuitCode,
                GridFixture.Simulator,
                GridFixture.RegionHandle,
                GridFixture.Seed)
            {
                AgentAccessMax = "A",
                AgentRegionAccess = "M"
            };
            await using var client = grid.CreateClient(enableDisplayNames: false, login: login);
            using var offers = client.Subscribe<TeleportMessageEvent>();
            await using var offerReader = offers.ReadAllAsync(token).GetAsyncEnumerator(token);
            var sender = Guid.NewGuid();
            var lure = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);

                var godlike = new SimInstantMessage(sender, GridFixture.Agent, lure, InstantDialog.GodlikeTeleportOffer, "God", "Come here", false);
                grid.Simulator.Send(
                    MessageId.ImprovedInstantMessage,
                    124,
                    SimMessages.InstantMessage(
                        sender,
                        Guid.Empty,
                        godlike,
                        Encoding.UTF8.GetBytes("1024|2048|10|20|30|1|2|3|A")),
                    PacketFlags.Reliable);
                var offer = await ExpectEventAsync<TeleportMessageEvent>(offerReader, item => item.Godlike);
                Assert.True(offer.RequiresMaturityIncrease);
                Assert.Equal((byte)42, offer.RegionAccess);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        /// <summary>Builds { notice: { id: "&lt;id&gt;", data: { data: "&lt;text&gt;" } } } as binary LLSD.</summary>
        private static byte[] NoticeMetadata(string id, string text)
        {
            using var stream = new MemoryStream();
            stream.WriteByte((byte)'{');
            WriteUInt32(stream, 1);
            WriteKey(stream, "notice");
            stream.WriteByte((byte)'{');
            WriteUInt32(stream, 2);
            WriteKey(stream, "id");
            WriteString(stream, id);
            WriteKey(stream, "data");
            stream.WriteByte((byte)'{');
            WriteUInt32(stream, 1);
            WriteKey(stream, "data");
            WriteString(stream, text);
            stream.WriteByte((byte)'}');
            stream.WriteByte((byte)'}');
            stream.WriteByte((byte)'}');
            return stream.ToArray();
        }

        private static void WriteKey(MemoryStream stream, string key)
        {
            // Map keys are 'k' followed by a length-prefixed string without the leading 's' tag.
            stream.WriteByte((byte)'k');
            var bytes = Encoding.UTF8.GetBytes(key);
            WriteUInt32(stream, (uint)bytes.Length);
            stream.Write(bytes);
        }

        private static void WriteString(MemoryStream stream, string value)
        {
            stream.WriteByte((byte)'s');
            var bytes = Encoding.UTF8.GetBytes(value);
            WriteUInt32(stream, (uint)bytes.Length);
            stream.Write(bytes);
        }

        private static void WriteUInt32(MemoryStream stream, uint value)
        {
            Span<byte> buffer = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
            stream.Write(buffer);
        }
    }
}
