using System.Text;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task MutedOwnersAndObjectsCannotOverflowChatSubscriptionsAndUnmuteRestoresDelivery()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var nearby = client.Subscribe<NearbyChatEvent>(1);
            using var instant = client.Subscribe<ObjectInstantMessageEvent>(1);
            await using var nearbyReader = nearby.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var instantReader = instant.ReadAllAsync(token).GetAsyncEnumerator(token);
            var mutedOwner = Guid.Parse("11111111-1111-1111-1111-111111111111");
            var mutedObject = Guid.Parse("22222222-2222-2222-2222-222222222222");
            var allowedOwner = Guid.Parse("33333333-3333-3333-3333-333333333333");
            var allowedObject = Guid.Parse("44444444-4444-4444-4444-444444444444");
            client.Chat.Mute(mutedOwner);
            client.Chat.Mute(mutedObject);
            var sequence = 104u;
            try
            {
                await grid.ConnectAsync(client, token);
                for (var index = 0; index < 100; index++)
                {
                    Send(mutedOwner, Guid.NewGuid(), "Muted owner spam");
                    Send(allowedOwner, mutedObject, "Muted object spam");
                }

                grid.Simulator.Send(MessageId.StartPingCheck, sequence++, [99, 0, 0, 0, 0]);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Send(allowedOwner, allowedObject, "Allowed message");
                Assert.Equal("Allowed message", (await ExpectEventAsync<NearbyChatEvent>(nearbyReader, _ => true)).Text);
                Assert.Equal("Allowed message", (await ExpectEventAsync<ObjectInstantMessageEvent>(instantReader, _ => true)).Text);

                client.Chat.Unmute(mutedOwner);
                Send(mutedOwner, allowedObject, "Owner unmuted");
                Assert.Equal("Owner unmuted", (await ExpectEventAsync<NearbyChatEvent>(nearbyReader, _ => true)).Text);
                Assert.Equal("Owner unmuted", (await ExpectEventAsync<ObjectInstantMessageEvent>(instantReader, _ => true)).Text);
                Assert.True(client.Chat.IsMuted(mutedObject));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }

            void Send(Guid owner, Guid objectId, string text)
            {
                grid.Simulator.Send(MessageId.ChatFromSimulator, sequence++, NearbyObjectChat(owner, objectId, text));
                var message = new SimInstantMessage(owner, GridFixture.Agent, objectId, InstantDialog.ObjectMessage, "Fixture object", text, false);
                grid.Simulator.Send(MessageId.ImprovedInstantMessage, sequence++, SimMessages.InstantMessage(owner, Guid.Empty, message));
            }
        }

        [Fact]
        public async Task SpeechMovesTheHandsOnlyWhenWanted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                while (await grid.Simulator.TryExpectAsync(MessageId.AgentAnimation, TimeSpan.FromMilliseconds(300), token) is not null)
                {
                    // What signing in sends
                }

                client.Chat.AnimatesSpeech = false;
                await client.Chat.SendNearbyAsync("still", token);
                await grid.Simulator.ExpectAsync(MessageId.ChatFromViewer, token);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.AgentAnimation, TimeSpan.FromMilliseconds(300), token));

                client.Chat.AnimatesSpeech = true;
                await client.Chat.SendNearbyAsync("moving", token);
                var animation = await grid.Simulator.ExpectAsync(MessageId.AgentAnimation, token);
                Assert.Equal(Guid.Parse("5c682a95-6da4-a463-0bf6-0f5b7be129d1"), new Guid(animation.Body.AsSpan(33, 16), bigEndian: true));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task TypingIndicatorsArePublishedAndMutedSourcesAreDropped()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var typing = client.Subscribe<NearbyChatTypingEvent>();
            using var nearby = client.Subscribe<NearbyChatEvent>();
            await using var reader = typing.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var nearbyReader = nearby.ReadAllAsync(token).GetAsyncEnumerator(token);
            var source = Guid.Parse("55555555-5555-5555-5555-555555555555");
            try
            {
                await grid.ConnectAsync(client, token);
                // Consume the region-entry AgentUpdate so the typing-state updates below are distinct.
                await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                grid.Simulator.Send(MessageId.ChatFromSimulator, 104, NearbyObjectChat(source, source, "barely", audible: (byte)ChatAudibility.Barely));
                grid.Simulator.Send(MessageId.ChatFromSimulator, 105, NearbyObjectChat(source, source, "fully", audible: (byte)ChatAudibility.Fully));
                Assert.Equal("fully", (await ExpectEventAsync<NearbyChatEvent>(nearbyReader, _ => true)).Text);

                grid.Simulator.Send(MessageId.ChatFromSimulator, 106, NearbyObjectChat(source, source, string.Empty, chatType: 4));
                var started = await ExpectEventAsync<NearbyChatTypingEvent>(reader, _ => true);
                Assert.True(started.Typing);
                Assert.Equal(source, started.SourceId);

                grid.Simulator.Send(MessageId.ChatFromSimulator, 107, NearbyObjectChat(source, source, string.Empty, chatType: 5));
                var stopped = await ExpectEventAsync<NearbyChatTypingEvent>(reader, _ => true);
                Assert.False(stopped.Typing);

                client.Chat.Mute(source);
                grid.Simulator.Send(MessageId.ChatFromSimulator, 108, NearbyObjectChat(source, source, string.Empty, chatType: 4));
                grid.Simulator.Send(MessageId.StartPingCheck, 109, [1, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                client.Chat.Unmute(source);

                await client.Chat.SendTypingAsync(true, token);
                // The typing animation starts before the CHAT_TYPE_START row (llfloaterimnearbychat.cpp:813-832).
                var typingAnimation = await grid.Simulator.ExpectAsync(MessageId.AgentAnimation, token);
                Assert.Equal(Guid.Parse("c541c47f-e0c0-058b-ad1a-d6ae3a4584d9"), new Guid(typingAnimation.Body.AsSpan(33, 16), bigEndian: true));
                Assert.NotEqual(0, typingAnimation.Body[49]);
                var typingRow = await grid.Simulator.ExpectAsync(MessageId.ChatFromViewer, token);
                Assert.Equal(0, typingRow.Body[32]);
                Assert.Equal(4, typingRow.Body[34]);
                // LLAgent::startTyping sets AGENT_STATE_TYPING (0x04), carried in AgentUpdate byte 56.
                var typingUpdate = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.Equal(0x04, typingUpdate.Body[56]);
                grid.Simulator.Ack(110, typingRow.Sequence);
                await client.Chat.SendTypingAsync(false, token);
                var stopAnimation = await grid.Simulator.ExpectAsync(MessageId.AgentAnimation, token);
                Assert.Equal(Guid.Parse("c541c47f-e0c0-058b-ad1a-d6ae3a4584d9"), new Guid(stopAnimation.Body.AsSpan(33, 16), bigEndian: true));
                Assert.Equal(0, stopAnimation.Body[49]);
                var stoppedRow = await grid.Simulator.ExpectAsync(MessageId.ChatFromViewer, token);
                Assert.Equal(5, stoppedRow.Body[34]);
                var stoppedUpdate = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                Assert.Equal(0, stoppedUpdate.Body[56]);
                grid.Simulator.Ack(111, stoppedRow.Sequence);

                // Without the animation the typing state still goes out, and the stop moves nothing either
                await client.Chat.SendTypingAsync(true, token, animate: false);
                foreach (var kind in new byte[] { 4, 5 })
                {
                    var first = await grid.Simulator.ExpectAnyAsync([MessageId.AgentAnimation, MessageId.ChatFromViewer], token);
                    Assert.Equal(MessageId.ChatFromViewer, first.Message);
                    Assert.Equal(kind, first.Body[34]);
                    if (kind == 4)
                    {
                        await client.Chat.SendTypingAsync(false, token, animate: false);
                    }
                }
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MutedGroupsAndSendersSuppressNoticesInvitationsAndAutoDeclineOffers()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var invitations = client.Subscribe<GroupInvitationEvent>();
            using var notices = client.Subscribe<GroupNoticeEvent>();
            using var offers = client.Subscribe<InventoryOfferEvent>();
            await using var invitationReader = invitations.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var noticeReader = notices.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var offerReader = offers.ReadAllAsync(token).GetAsyncEnumerator(token);
            using var objectMessages = client.Subscribe<ObjectInstantMessageEvent>();
            using var answers = client.Subscribe<DoNotDisturbMessageEvent>();
            await using var objectReader = objectMessages.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var answerReader = answers.ReadAllAsync(token).GetAsyncEnumerator(token);
            var mutedGroup = Guid.Parse("11112222-3333-4444-5555-666666666666");
            var allowedGroup = Guid.Parse("77778888-9999-aaaa-bbbb-cccccccccccc");
            var mutedSender = Guid.Parse("dddd1111-2222-3333-4444-555555555555");
            var allowedSender = Guid.Parse("dddd6666-7777-8888-9999-aaaaaaaaaaaa");
            client.Chat.Mute(mutedGroup);
            client.Chat.Mute(mutedSender);
            try
            {
                await grid.ConnectAsync(client, token);
                var sequence = 120u;
                SendInvitation(mutedGroup, mutedGroup);
                SendInvitation(allowedGroup, allowedGroup);
                var invitation = await ExpectEventAsync<GroupInvitationEvent>(invitationReader, _ => true);
                Assert.Equal(allowedGroup, invitation.GroupId);

                SendNotice(mutedGroup, mutedGroup);
                SendNotice(allowedGroup, allowedGroup);
                var notice = await ExpectEventAsync<GroupNoticeEvent>(noticeReader, _ => true);
                Assert.Equal(allowedGroup, notice.GroupId);

                SendResidentOffer(mutedSender, Guid.NewGuid());
                var decline = await grid.Simulator.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(decline.Body, out var declined, out var bucket));
                Assert.Equal(InstantDialog.InventoryDeclined, declined.Dialog);
                Assert.Equal(mutedSender, declined.Recipient);
                Assert.Equal(new byte[] { 0 }, bucket.ToArray());

                SendResidentOffer(allowedSender, Guid.NewGuid());
                var resident = await ExpectEventAsync<InventoryOfferEvent>(offerReader, _ => true);
                Assert.Equal(allowedSender, resident.SenderId);

                SendTaskOffer(mutedSender, Guid.NewGuid());
                decline = await grid.Simulator.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(decline.Body, out declined, out bucket));
                Assert.Equal(InstantDialog.TaskInventoryDeclined, declined.Dialog);

                await client.Agent.SetDoNotDisturbAsync(true, cancellationToken: token);
                SendTaskOffer(allowedSender, Guid.NewGuid());
                decline = await grid.Simulator.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(decline.Body, out declined, out bucket));
                Assert.Equal(InstantDialog.TaskInventoryDeclined, declined.Dialog);

                // Do Not Disturb drops what other people's objects write, and keeps the user's own
                var strangersObject = Guid.NewGuid();
                var ownObject = Guid.NewGuid();
                SendObjectMessage(strangersObject, allowedSender);
                SendObjectMessage(ownObject, GridFixture.Agent);
                var objectMessage = await ExpectEventAsync<ObjectInstantMessageEvent>(objectReader, _ => true);
                Assert.Equal(ownObject, objectMessage.ObjectId);
                await client.Agent.SetDoNotDisturbAsync(false, cancellationToken: token);
                SendObjectMessage(strangersObject, allowedSender);
                Assert.Equal(strangersObject, (await ExpectEventAsync<ObjectInstantMessageEvent>(objectReader, _ => true)).ObjectId);

                // The automatic answer of a muted resident is not shown (llimprocessing.cpp:1189-1194)
                SendAnswer(mutedSender);
                SendAnswer(allowedSender);
                Assert.Equal(allowedSender, (await ExpectEventAsync<DoNotDisturbMessageEvent>(answerReader, _ => true)).SenderId);

                void SendObjectMessage(Guid objectId, Guid owner)
                {
                    var message = new SimInstantMessage(owner, GridFixture.Agent, objectId, InstantDialog.ObjectMessage, "Object", "Written", false);
                    grid.Simulator.Send(MessageId.ImprovedInstantMessage, sequence++, SimMessages.InstantMessage(owner, Guid.Empty, message));
                }

                void SendAnswer(Guid sender)
                {
                    var message = new SimInstantMessage(sender, GridFixture.Agent, Guid.NewGuid(), InstantDialog.DoNotDisturb, "Sender", "Busy", false);
                    grid.Simulator.Send(MessageId.ImprovedInstantMessage, sequence++, SimMessages.InstantMessage(sender, Guid.Empty, message));
                }

                void SendInvitation(Guid group, Guid invitation)
                {
                    var inviteBucket = new byte[20];
                    group.TryWriteBytes(inviteBucket.AsSpan(4), bigEndian: true, out _);
                    var message = new SimInstantMessage(group, GridFixture.Agent, invitation, InstantDialog.GroupInvitation, "Group Sender", "Join us", true);
                    var incoming = SimMessages.InstantMessage(group, Guid.Empty, message, inviteBucket);
                    incoming[32] = 1; // inbound FromGroup flag
                    grid.Simulator.Send(MessageId.ImprovedInstantMessage, sequence++, incoming);
                }

                void SendNotice(Guid group, Guid senderGroup)
                {
                    var noticeBucket = new byte[19];
                    group.TryWriteBytes(noticeBucket.AsSpan(2), bigEndian: true, out _);
                    var message = new SimInstantMessage(senderGroup, GridFixture.Agent, Guid.Empty, InstantDialog.GroupNotice, "Notice Sender", "Subject|Text", true);
                    var incoming = SimMessages.InstantMessage(senderGroup, Guid.Empty, message, noticeBucket);
                    incoming[32] = 1; // inbound FromGroup flag
                    grid.Simulator.Send(MessageId.ImprovedInstantMessage, sequence++, incoming);
                }

                void SendResidentOffer(Guid sender, Guid transaction)
                {
                    var offerBucket = new byte[17];
                    offerBucket[0] = 7;
                    Guid.NewGuid().TryWriteBytes(offerBucket.AsSpan(1), bigEndian: true, out _);
                    var message = new SimInstantMessage(sender, GridFixture.Agent, transaction, InstantDialog.InventoryOffered, "Sender", "Offer", false);
                    grid.Simulator.Send(MessageId.ImprovedInstantMessage, sequence++, SimMessages.InstantMessage(sender, Guid.Empty, message, offerBucket));
                }

                void SendTaskOffer(Guid sender, Guid transaction)
                {
                    var message = new SimInstantMessage(sender, GridFixture.Agent, transaction, InstantDialog.TaskInventoryOffered, "Object", "Offer", false);
                    grid.Simulator.Send(MessageId.ImprovedInstantMessage, sequence++, SimMessages.InstantMessage(sender, Guid.Empty, message, [7]));
                }
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GroupNoticeAttachmentPacksItemAndOwnerInTheViewerBucket()
        {
            var peer = new SimulatorFixture();
            var group = Guid.Parse("00000000-0000-0000-0000-000000000042");
            await WithInventoryManagementClientAsync((request, _) => Task.FromResult(
                request.RequestUri!.AbsolutePath == ManagementItemPath(s_managementItem)
                    ? NotecardItem(s_managementItem, s_managementFolder, GridFixture.Agent, 0x7FFFFFFF, Guid.NewGuid())
                    : ManagementOrdinaryFolder(request)), async (client, token) =>
            {
                await client.Groups.SendNoticeAsync(group, "Subject", "Text", s_managementItem, token);
                var packet = await peer.ExpectAsync(MessageId.ImprovedInstantMessage, token);
                Assert.True(SimMessages.TryReadInstantMessage(packet.Body, out var message, out var bucket));
                Assert.Equal(InstantDialog.GroupNotice, message.Dialog);
                Assert.Equal(group, message.Recipient);
                Assert.Equal("Subject|Text", message.Text);
                Assert.Equal(0, bucket[^1]);
                var xml = XDocument.Parse(System.Text.Encoding.UTF8.GetString(bucket[..^1]));
                var values = xml.Descendants().Where(element => element.Name == "uuid").Select(element => element.Value).ToArray();
                Assert.Contains(s_managementItem.ToString("D"), values);
                Assert.Contains(GridFixture.Agent.ToString("D"), values);
            }, peer, OfferLogin());
        }

        [Fact]
        public async Task MutedLindenAgentChatIsDeliveredWhileMutedResidentChatStaysSuppressed()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var nearby = client.Subscribe<NearbyChatEvent>();
            await using var reader = nearby.ReadAllAsync(token).GetAsyncEnumerator(token);
            var linden = Guid.Parse("66666666-6666-6666-6666-666666666666");
            var resident = Guid.Parse("77777777-7777-7777-7777-777777777777");
            client.Chat.Mute(linden);
            client.Chat.Mute(resident);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ChatFromSimulator, 104, NearbyObjectChat(linden, linden, "Linden greeting", senderName: "Governor Linden", sourceType: (byte)ChatSource.Agent));
                var lindenChat = await ExpectEventAsync<NearbyChatEvent>(reader, item => item.Text == "Linden greeting");
                Assert.Equal(ChatSource.Agent, lindenChat.Source);

                grid.Simulator.Send(MessageId.ChatFromSimulator, 105, NearbyObjectChat(resident, resident, "Resident greeting", senderName: "Muted Resident", sourceType: (byte)ChatSource.Agent));
                grid.Simulator.Send(MessageId.StartPingCheck, 106, [2, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                using var noChat = new CancellationTokenSource();
                await using var absence = nearby.ReadAllAsync(noChat.Token).GetAsyncEnumerator(noChat.Token);
                var pending = absence.MoveNextAsync().AsTask();
                await Task.Delay(TimeSpan.FromMilliseconds(100), token);
                Assert.False(pending.IsCompleted);
                noChat.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] NearbyObjectChat(
            Guid owner,
            Guid objectId,
            string text,
            byte chatType = (byte)NearbyChatKind.Normal,
            byte audible = (byte)ChatAudibility.Fully,
            string senderName = "Fixture object",
            byte sourceType = (byte)ChatSource.Object)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            var name = Encoding.UTF8.GetBytes(senderName + "\0");
            writer.Write(checked((byte)name.Length));
            writer.Write(name);
            writer.Write(objectId.ToByteArray(bigEndian: true));
            writer.Write(owner.ToByteArray(bigEndian: true));
            writer.Write(sourceType);
            writer.Write(chatType);
            writer.Write(audible);
            writer.Write(new byte[12]);
            var message = Encoding.UTF8.GetBytes(text + "\0");
            writer.Write(checked((ushort)message.Length));
            writer.Write(message);
            return stream.ToArray();
        }
    }
}
