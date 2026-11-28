using System.Buffers.Binary;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ServerMuteSendsTypedEntryAndSuppressesThenRestoresChat()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var mutedAgent = Guid.Parse("cccc4444-5555-6666-7777-888888888888");
            var text = $"Fixture mute {Guid.NewGuid():N}";
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var chats = client.Subscribe<NearbyChatEvent>();
                await using var reader = chats.ReadAllAsync(token).GetAsyncEnumerator(token);
                var applying = client.Chat.AddServerMuteAsync(mutedAgent, "Muted Resident", ObjectMuteType.Agent, ObjectMuteFlags.MuteObjectSounds, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.UpdateMuteListEntry, token);
                Assert.Equal(mutedAgent, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));
                var name = "Muted Resident";
                Assert.Equal((byte)name.Length, request.Body[48]);
                Assert.Equal(name, Encoding.UTF8.GetString(request.Body.AsSpan(49, name.Length)));
                var typeOffset = 49 + name.Length;
                Assert.Equal((int)ObjectMuteType.Agent, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(typeOffset)));
                Assert.Equal(ObjectMuteFlags.MuteObjectSounds, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(typeOffset + 4)));
                var entry = await applying;
                Assert.Equal(ObjectMuteType.Agent, entry.Type);
                Assert.True(client.Chat.IsMuted(mutedAgent));
                Assert.Single(client.Chat.AppliedServerMutes);

                // Nearby object chat owned by the muted resident is filtered locally, and the same text is delivered after removal.
                grid.Simulator.Send(MessageId.ChatFromSimulator, 105, NearbyObjectChat(mutedAgent, Guid.NewGuid(), text), PacketFlags.None);
                grid.Simulator.Send(MessageId.StartPingCheck, 106, [1, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                var removing = client.Chat.RemoveServerMuteAsync(mutedAgent, "Muted Resident", token);
                var removeRequest = await grid.Simulator.ExpectAsync(MessageId.RemoveMuteListEntry, token);
                Assert.Equal(mutedAgent, new Guid(removeRequest.Body.AsSpan(32, 16), bigEndian: true));
                await removing;
                Assert.False(client.Chat.IsMuted(mutedAgent));
                Assert.Empty(client.Chat.AppliedServerMutes);
                grid.Simulator.Send(MessageId.ChatFromSimulator, 107, NearbyObjectChat(mutedAgent, Guid.NewGuid(), text), PacketFlags.None);
                Assert.Equal(text, (await ExpectEventAsync<NearbyChatEvent>(reader, item => item.Text == text)).Text);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ServerMuteRejectsUnauthorizedAndRecursiveRemovals()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await Assert.ThrowsAsync<MuteListException>(() => client.Chat.RemoveServerMuteAsync(GridFixture.Session, "Never muted", token));
                await Assert.ThrowsAsync<MuteListException>(() => client.Chat.AddServerMuteAsync(GridFixture.Session, "By name", ObjectMuteType.ByName, 0, token));
                await Assert.ThrowsAsync<MuteListException>(() => client.Chat.AddServerMuteAsync(GridFixture.Session, "External", ObjectMuteType.External, 0, token));
                await Assert.ThrowsAsync<MuteListException>(() => client.Chat.AddServerMuteAsync(GridFixture.Session, "Bad flags", ObjectMuteType.Agent, 0x10, token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MuteListNotificationsArePublishedAndMalformedBodiesIgnored()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var updates = client.Subscribe<MuteListUpdateAvailableEvent>();
                await using var updateReader = updates.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.MuteListUpdate, 105, MuteUpdateBody(GridFixture.Agent, "abc123.tmp"), PacketFlags.None);
                var update = await ExpectEventAsync<MuteListUpdateAvailableEvent>(updateReader, item => item.FileName == "abc123.tmp");
                Assert.Equal(GridFixture.Agent, update.AgentId);

                using var cached = client.Subscribe<MuteListCachePreferredEvent>();
                await using var cachedReader = cached.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.UseCachedMuteList, 106, GridFixture.Agent.ToByteArray(bigEndian: true), PacketFlags.None);
                var preferred = await ExpectEventAsync<MuteListCachePreferredEvent>(cachedReader, item => item.AgentId == GridFixture.Agent);
                Assert.Equal(GridFixture.Agent, preferred.AgentId);

                grid.Simulator.Send(MessageId.MuteListUpdate, 107, new byte[20], PacketFlags.None);
                grid.Simulator.Send(MessageId.UseCachedMuteList, 108, new byte[8], PacketFlags.None);
                grid.Simulator.Send(MessageId.StartPingCheck, 109, [1, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.False(SimMessages.TryReadMuteListUpdate([.. MuteUpdateBody(GridFixture.Agent, "abc"), 0], out _, out _));
                Assert.False(SimMessages.TryReadUseCachedMuteList(new byte[8], out _));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] MuteUpdateBody(Guid agentId, string fileName)
        {
            var name = Encoding.UTF8.GetBytes(fileName);
            var body = new byte[16 + 1 + name.Length];
            agentId.TryWriteBytes(body.AsSpan(0), bigEndian: true, out _);
            body[16] = checked((byte)name.Length);
            name.CopyTo(body, 17);
            return body;
        }

        [Fact]
        public async Task MuteListRequestAsksForTheStoredFileWithTheSavedCrc()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Chat.RequestServerMuteListAsync(0x11223344, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.MuteListRequest, token);
                Assert.Equal(36, request.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(0x11223344u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(32)));

                using var offers = client.Subscribe<MuteListUpdateAvailableEvent>();
                await using var reader = offers.ReadAllAsync(token).GetAsyncEnumerator(token);
                var fileName = "mutes-" + Guid.NewGuid().ToString("N")[..8] + ".txt";
                grid.Simulator.Send(MessageId.MuteListUpdate, 107, MuteListUpdateBody(fileName));
                var offer = await ExpectEventAsync<MuteListUpdateAvailableEvent>(reader, item => item.FileName == fileName);
                Assert.Equal(fileName, offer.FileName);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] MuteListUpdateBody(string fileName)
        {
            var nameBytes = Encoding.UTF8.GetBytes(fileName);
            var body = new byte[16 + 1 + nameBytes.Length + 1];
            GridFixture.Agent.ToByteArray(bigEndian: true).CopyTo(body, 0);
            body[16] = (byte)(nameBytes.Length + 1);
            nameBytes.CopyTo(body, 17);
            body[^1] = 0;
            return body;
        }    }
}
