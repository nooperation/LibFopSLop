using System.Text;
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

        private static byte[] NearbyObjectChat(Guid owner, Guid objectId, string text)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            var name = Encoding.UTF8.GetBytes("Fixture object\0");
            writer.Write(checked((byte)name.Length));
            writer.Write(name);
            writer.Write(objectId.ToByteArray(bigEndian: true));
            writer.Write(owner.ToByteArray(bigEndian: true));
            writer.Write((byte)ChatSource.Object);
            writer.Write((byte)NearbyChatKind.Normal);
            writer.Write((byte)ChatAudibility.Fully);
            writer.Write(new byte[12]);
            var message = Encoding.UTF8.GetBytes(text + "\0");
            writer.Write(checked((ushort)message.Length));
            writer.Write(message);
            return stream.ToArray();
        }
    }
}
