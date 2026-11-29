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

        [Fact]
        public async Task EmptyMuteListGenericMessageClearsServerMutesAndPublishes()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var downloading = client.Chat.DownloadServerMutesAsync("mutes.txt", token);
                var request = await grid.Simulator.ExpectAsync(MessageId.RequestXfer, token);
                var id = BinaryPrimitives.ReadUInt64LittleEndian(request.Body);
                var payload = Encoding.UTF8.GetBytes("1 dddd1111-1111-1111-1111-111111111111 Muted|0\n");
                var data = new byte[sizeof(int) + payload.Length];
                BinaryPrimitives.WriteInt32LittleEndian(data, payload.Length);
                payload.CopyTo(data, sizeof(int));
                SendXferBody(grid, id, 200, 0, true, data);
                await grid.Simulator.ExpectAsync(MessageId.ConfirmXferPacket, token);
                Assert.Single(await downloading);
                Assert.Single(client.Chat.ServerMutes);

                using var cleared = client.Subscribe<MuteListClearedEvent>();
                await using var reader = cleared.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.GenericMessage, 201, GenericMessageBody("emptymutelist", []), PacketFlags.Reliable);
                await ExpectEventAsync<MuteListClearedEvent>(reader, _ => true);
                Assert.Empty(client.Chat.ServerMutes);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DownloadedMuteFlagsAndLegacyNamesFilterTextChatLikeTheViewer()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var chats = client.Subscribe<NearbyChatEvent>();
            await using var reader = chats.ReadAllAsync(token).GetAsyncEnumerator(token);
            var allowText = Guid.Parse("dddd1111-1111-1111-1111-111111111111");
            var mutedSounds = Guid.Parse("dddd2222-2222-2222-2222-222222222222");
            var legacyOwner = Guid.Parse("dddd3333-3333-3333-3333-333333333333");
            try
            {
                await grid.ConnectAsync(client, token);
                var downloading = client.Chat.DownloadServerMutesAsync("mutes.txt", token);
                var request = await grid.Simulator.ExpectAsync(MessageId.RequestXfer, token);
                var id = BinaryPrimitives.ReadUInt64LittleEndian(request.Body);
                var payload = Encoding.UTF8.GetBytes($"1 {allowText:D} Allow Text|1\n1 {mutedSounds:D} Muted Sounds|8\n"
                    + "0 00000000-0000-0000-0000-000000000000 Legacy Name|0\n");
                var data = new byte[sizeof(int) + payload.Length];
                BinaryPrimitives.WriteInt32LittleEndian(data, payload.Length);
                payload.CopyTo(data, sizeof(int));
                SendXferBody(grid, id, 200, 0, true, data);
                await grid.Simulator.ExpectAsync(MessageId.ConfirmXferPacket, token);
                var entries = await downloading;
                Assert.Equal(3, entries.Count);

                grid.Simulator.Send(MessageId.ChatFromSimulator, 201,
                    NearbyObjectChat(allowText, Guid.NewGuid(), "allow text", senderName: "Allow Text"), PacketFlags.None);
                Assert.Equal("allow text", (await ExpectEventAsync<NearbyChatEvent>(reader, _ => true)).Text);

                grid.Simulator.Send(MessageId.ChatFromSimulator, 202,
                    NearbyObjectChat(mutedSounds, Guid.NewGuid(), "muted sounds", senderName: "Muted Sounds"), PacketFlags.None);
                await PingAsync(grid, 203, token);
                grid.Simulator.Send(MessageId.ChatFromSimulator, 204, NearbyObjectChat(allowText, Guid.NewGuid(), "after muted"),
                    PacketFlags.None);
                Assert.Equal("after muted", (await ExpectEventAsync<NearbyChatEvent>(reader, _ => true)).Text);

                grid.Simulator.Send(MessageId.ChatFromSimulator, 205,
                    NearbyObjectChat(legacyOwner, Guid.NewGuid(), "legacy", senderName: "Legacy Name"), PacketFlags.None);
                await PingAsync(grid, 206, token);
                grid.Simulator.Send(MessageId.ChatFromSimulator, 207, NearbyObjectChat(allowText, Guid.NewGuid(), "after legacy"),
                    PacketFlags.None);
                Assert.Equal("after legacy", (await ExpectEventAsync<NearbyChatEvent>(reader, _ => true)).Text);

                await client.Chat.RemoveServerMuteAsync(mutedSounds, "Muted Sounds", token);
                var remove = await grid.Simulator.ExpectAsync(MessageId.RemoveMuteListEntry, token);
                Assert.Equal(mutedSounds, new Guid(remove.Body.AsSpan(32, 16), bigEndian: true));
                grid.Simulator.Send(MessageId.ChatFromSimulator, 208,
                    NearbyObjectChat(mutedSounds, Guid.NewGuid(), "after removal", senderName: "Muted Sounds"), PacketFlags.None);
                Assert.Equal("after removal", (await ExpectEventAsync<NearbyChatEvent>(reader, _ => true)).Text);

                await client.Chat.RemoveServerMuteByNameAsync("Legacy Name", token);
                var legacyRemove = await grid.Simulator.ExpectAsync(MessageId.RemoveMuteListEntry, token);
                Assert.Equal(Guid.Empty, new Guid(legacyRemove.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal((byte)11, legacyRemove.Body[48]);
                grid.Simulator.Send(MessageId.ChatFromSimulator, 209,
                    NearbyObjectChat(legacyOwner, Guid.NewGuid(), "legacy after removal", senderName: "Legacy Name"), PacketFlags.None);
                Assert.Equal("legacy after removal", (await ExpectEventAsync<NearbyChatEvent>(reader, _ => true)).Text);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MutingAnObservedRootAlsoFiltersItsChildObjectChat()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var chats = client.Subscribe<NearbyChatEvent>();
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = chats.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var changeReader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            var root = Guid.Parse("eeee1111-2222-3333-4444-555555555555");
            var child = Guid.Parse("eeee6666-7777-8888-9999-aaaaaaaaaaaa");
            var owner = Guid.Parse("eeeebbbb-cccc-dddd-eeee-ffffffffffff");
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 120, ObjectFull(10, root, new System.Numerics.Vector3(10, 10, 10), ObjectFlags.None));
                grid.Simulator.Send(MessageId.ObjectUpdate, 121,
                    ObjectFull(11, child, new System.Numerics.Vector3(10, 10, 10), ObjectFlags.None, parentLocalId: 10));
                await ExpectEventAsync<ObjectChangedEvent>(changeReader, item => item.Object.Id == child);

                var applying = client.Chat.AddServerMuteAsync(root, "Root", ObjectMuteType.Object, 0, token);
                await grid.Simulator.ExpectAsync(MessageId.UpdateMuteListEntry, token);
                await applying;
                grid.Simulator.Send(MessageId.ChatFromSimulator, 122,
                    NearbyObjectChat(owner, child, "child muted", senderName: "Child object"), PacketFlags.None);
                await PingAsync(grid, 123, token);
                grid.Simulator.Send(MessageId.ChatFromSimulator, 124, NearbyObjectChat(owner, Guid.NewGuid(), "allowed after child"),
                    PacketFlags.None);
                Assert.Equal("allowed after child", (await ExpectEventAsync<NearbyChatEvent>(reader, _ => true)).Text);

                await client.Chat.RemoveServerMuteAsync(root, "Root", token);
                await grid.Simulator.ExpectAsync(MessageId.RemoveMuteListEntry, token);
                grid.Simulator.Send(MessageId.ChatFromSimulator, 125,
                    NearbyObjectChat(owner, child, "child after removal", senderName: "Child object"), PacketFlags.None);
                Assert.Equal("child after removal", (await ExpectEventAsync<NearbyChatEvent>(reader, _ => true)).Text);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static async Task PingAsync(NameGrid grid, uint sequence, CancellationToken token)
        {
            grid.Simulator.Send(MessageId.StartPingCheck, sequence, [1, 0, 0, 0, 0], PacketFlags.None);
            await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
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
                // Startup requests the stored list with the cache CRC; without a cache directory that CRC is zero.
                var automatic = await grid.Simulator.ExpectAsync(MessageId.MuteListRequest, token);
                Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(automatic.Body.AsSpan(32)));
                await client.Chat.RequestServerMuteListAsync(0x11223344, token);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.MuteListRequest, TimeSpan.FromMilliseconds(200), token));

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

        [Fact]
        public async Task MuteListRequestUsesThePerAccountCacheCrc()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var directory = Path.Combine(Path.GetTempPath(), "libfopslop-mute-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var path = Path.Combine(directory, GridFixture.Agent.ToString("D") + ".cached_mute");
                var bytes = Encoding.UTF8.GetBytes("1 dddd1111-1111-1111-1111-111111111111 Cached|0\n");
                await File.WriteAllBytesAsync(path, bytes, token);
                using var grid = new NameGrid(GridFixture.Agent, "fixturebot") { MuteCacheDirectory = directory };
                await using var client = grid.CreateClient(enableDisplayNames: false);
                try
                {
                    await grid.ConnectAsync(client, token);
                    var request = await grid.Simulator.ExpectAsync(MessageId.MuteListRequest, token);
                    var crc = BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(32));
                    Assert.Equal(ClientSession.Crc32(bytes), crc);
                    Assert.NotEqual(0u, crc);
                }
                finally
                {
                    grid.Simulator.ClosePeer();
                }
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        [Fact]
        public async Task UseCachedMuteListRestoresThePerAccountCacheFile()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var directory = Path.Combine(Path.GetTempPath(), "libfopslop-mute-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var mutedId = Guid.Parse("dddd1111-1111-1111-1111-111111111111");
                var path = Path.Combine(directory, GridFixture.Agent.ToString("D") + ".cached_mute");
                await File.WriteAllTextAsync(path,
                    $"1 {mutedId:D} Cached Agent|0\n0 00000000-0000-0000-0000-000000000000 Legacy Name|0\n", token);
                using var grid = new NameGrid(GridFixture.Agent, "fixturebot") { MuteCacheDirectory = directory };
                await using var client = grid.CreateClient(enableDisplayNames: false);
                try
                {
                    await grid.ConnectAsync(client, token);
                    await grid.Simulator.ExpectAsync(MessageId.MuteListRequest, token);
                    using var loaded = client.Subscribe<MuteListCacheLoadedEvent>();
                    using var preferred = client.Subscribe<MuteListCachePreferredEvent>();
                    await using var reader = loaded.ReadAllAsync(token).GetAsyncEnumerator(token);
                    grid.Simulator.Send(MessageId.UseCachedMuteList, 107,
                        GridFixture.Agent.ToByteArray(bigEndian: true), PacketFlags.Reliable);
                    var restored = await ExpectEventAsync<MuteListCacheLoadedEvent>(reader, _ => true);
                    Assert.Equal(2, restored.Entries.Count);
                    Assert.Equal(mutedId, restored.Entries[0].Id);
                    Assert.Equal("Cached Agent", restored.Entries[0].Name);
                    Assert.Equal("Legacy Name", restored.Entries[1].Name);
                    Assert.Contains(client.Chat.ServerMutes, entry => entry.Id == mutedId);
                    Assert.Empty(client.Chat.AppliedServerMutes);
                }
                finally
                {
                    grid.Simulator.ClosePeer();
                }
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        [Fact]
        public async Task DownloadedMuteListIsSavedToThePerAccountCache()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var directory = Path.Combine(Path.GetTempPath(), "libfopslop-mute-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                using var grid = new NameGrid(GridFixture.Agent, "fixturebot") { MuteCacheDirectory = directory };
                await using var client = grid.CreateClient(enableDisplayNames: false);
                try
                {
                    await grid.ConnectAsync(client, token);
                    await grid.Simulator.ExpectAsync(MessageId.MuteListRequest, token);
                    var downloading = client.Chat.DownloadServerMutesAsync("mutes.txt", token);
                    var request = await grid.Simulator.ExpectAsync(MessageId.RequestXfer, token);
                    var id = BinaryPrimitives.ReadUInt64LittleEndian(request.Body);
                    var payload = Encoding.UTF8.GetBytes("1 dddd1111-1111-1111-1111-111111111111 Saved Mute|0\n");
                    var data = new byte[sizeof(int) + payload.Length];
                    BinaryPrimitives.WriteInt32LittleEndian(data, payload.Length);
                    payload.CopyTo(data, sizeof(int));
                    SendXferBody(grid, id, 200, 0, true, data);
                    await grid.Simulator.ExpectAsync(MessageId.ConfirmXferPacket, token);
                    Assert.Single(await downloading);
                    var cachePath = Path.Combine(directory, GridFixture.Agent.ToString("D") + ".cached_mute");
                    Assert.True(File.Exists(cachePath));
                    var cached = ClientSession.ParseMuteList(await File.ReadAllBytesAsync(cachePath, token));
                    var entry = Assert.Single(cached);
                    Assert.Equal("Saved Mute", entry.Name);
                    Assert.Equal(0u, entry.Flags);
                }
                finally
                {
                    grid.Simulator.ClosePeer();
                }
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        [Fact]
        public async Task RegionChangeRetriesTheMuteListRequestOnlyOnce()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var startup = await grid.Simulator.ExpectAsync(MessageId.MuteListRequest, token);
                Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(startup.Body.AsSpan(32)));
                // No answer arrived, so a region change retries once, and only once per session.
                await client.GetConnectedSession().RetryMuteListAfterRegionChangeAsync();
                var retry = await grid.Simulator.ExpectAsync(MessageId.MuteListRequest, token);
                Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(retry.Body.AsSpan(32)));
                await client.GetConnectedSession().RetryMuteListAfterRegionChangeAsync();
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.MuteListRequest, TimeSpan.FromMilliseconds(200), token));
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
