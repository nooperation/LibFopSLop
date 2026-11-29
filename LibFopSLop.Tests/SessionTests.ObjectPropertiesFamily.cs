using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task PropertiesFamilyRequestUsesNullFlagsAndConfirmsTheMatchingReply()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var owner = Guid.Parse("aaaa1111-2222-3333-4444-555555555555");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var requesting = client.Objects.GetPropertiesFamilyAsync(s_objectId, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.RequestObjectPropertiesFamily, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(52, request.Body.Length);
                Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(32)));
                Assert.Equal(s_objectId, new Guid(request.Body.AsSpan(36, 16), bigEndian: true));
                grid.Simulator.Send(MessageId.ObjectPropertiesFamily, 105,
                    PropertiesFamilyBody(s_objectId, owner, "Hover Name", "Hover description"));
                var family = await requesting;
                Assert.Equal(s_objectId, family.ObjectId);
                Assert.Equal(owner, family.OwnerId);
                Assert.Equal("Hover Name", family.Name);
                Assert.Equal("Hover description", family.Description);
                Assert.Equal(5, family.SalePrice);
                Assert.Equal(0x0100_0000u, family.Category);
                Assert.Equal(0u, family.RequestFlags);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task PayRequestFlagsAutoUnmuteTheOwner()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var owner = Guid.NewGuid();
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var removals = client.Subscribe<MuteListEntryRemovedEvent>();
            await using var removalReader = removals.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Chat.AddServerMuteAsync(owner, "Muted Owner", ObjectMuteType.Agent, cancellationToken: token);
                var requesting = client.Objects.GetPropertiesFamilyAsync(s_objectId, ObjectRequestFlags.Pay, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.RequestObjectPropertiesFamily, token);
                Assert.Equal(ObjectRequestFlags.Pay, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(32)));
                grid.Simulator.Send(MessageId.ObjectPropertiesFamily, 105,
                    PropertiesFamilyBody(s_objectId, owner, "Paid Object", string.Empty, ObjectRequestFlags.Pay));
                var family = await requesting;
                Assert.Equal(ObjectRequestFlags.Pay, family.RequestFlags);
                var removed = await ExpectEventAsync<MuteListEntryRemovedEvent>(removalReader, item => item.Id == owner);
                Assert.Equal(owner, removed.Id);
                var removal = await grid.Simulator.ExpectAsync(MessageId.RemoveMuteListEntry, token);
                Assert.Equal(owner, new Guid(removal.Body.AsSpan(32, 16), bigEndian: true));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task PropertiesFamilyIgnoresOtherObjectsAndTimesOut()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var other = Guid.Parse("bbbb1111-2222-3333-4444-555555555555");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<ObjectPropertiesFamilyReceivedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var requesting = client.Objects.GetPropertiesFamilyAsync(s_objectId, token);
                await grid.Simulator.ExpectAsync(MessageId.RequestObjectPropertiesFamily, token);
                grid.Simulator.Send(MessageId.ObjectPropertiesFamily, 105, PropertiesFamilyBody(other, Guid.Empty, "Other", ""));
                var observed = await ExpectEventAsync<ObjectPropertiesFamilyReceivedEvent>(reader, item => item.Family.ObjectId == other);
                Assert.Equal("Other", observed.Family.Name);
                await AdvanceDelayAsync(grid, token, TimeSpan.FromSeconds(20));
                var error = await Assert.ThrowsAsync<ObjectException>(() => requesting);
                Assert.Equal("ObjectPropertiesFamilyTimeout", error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task PropertiesFamilyRejectsAConcurrentRequestForTheSameObject()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var first = client.Objects.GetPropertiesFamilyAsync(s_objectId, token);
                await grid.Simulator.ExpectAsync(MessageId.RequestObjectPropertiesFamily, token);
                var busy = await Assert.ThrowsAsync<ObjectException>(() => client.Objects.GetPropertiesFamilyAsync(s_objectId, token));
                Assert.Equal("ObjectPropertiesFamilyRequestInProgress", busy.Code);
                grid.Simulator.Send(MessageId.ObjectPropertiesFamily, 105, PropertiesFamilyBody(s_objectId, GridFixture.Agent, "Root", ""));
                var family = await first;
                Assert.Equal(s_objectId, family.ObjectId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] PropertiesFamilyBody(Guid objectId, Guid owner, string name, string description,
            uint requestFlags = 0)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(requestFlags);
            writer.Write(objectId.ToByteArray(bigEndian: true));
            writer.Write(owner.ToByteArray(bigEndian: true));
            writer.Write(Guid.Empty.ToByteArray(bigEndian: true));
            for (var mask = 0; mask < 5; mask++)
            {
                writer.Write(0x7FFFFFFFu);
            }

            writer.Write(100);
            writer.Write((byte)2);
            writer.Write(5);
            writer.Write(0x0100_0000u);
            writer.Write(owner.ToByteArray(bigEndian: true));
            foreach (var text in new[] { name, description })
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                writer.Write(checked((byte)bytes.Length));
                writer.Write(bytes);
            }

            return stream.ToArray();
        }
    }
}
