using System.Buffers.Binary;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        private static readonly Guid s_classifiedId = Guid.Parse("eeee1111-2222-3333-4444-555555555555");
        private static readonly Guid s_pickId = Guid.Parse("eeee9999-2222-3333-4444-555555555555");
        private static readonly Guid s_targetAvatar = Guid.Parse("dddd1111-2222-3333-4444-555555555555");

        [Fact]
        public async Task ClassifiedsUseTheGenericMessageRequestAndConfirmTheMatchingReply()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var requesting = client.Avatar.GetClassifiedsAsync(s_targetAvatar, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.GenericMessage, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(Guid.Empty, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));
                var generic = ReadGenericMessage(request.Body);
                Assert.Equal("avatarclassifiedsrequest", generic.Method);
                Assert.Equal(Guid.Empty, generic.Invoice);
                Assert.Equal(new[] { s_targetAvatar.ToString("D") }, generic.Parameters);
                grid.Simulator.Send(MessageId.AvatarClassifiedReply, 105, ClassifiedsBody(s_targetAvatar, [(s_classifiedId, "Fixture Classified")]));
                var classifieds = await requesting;
                var only = Assert.Single(classifieds);
                Assert.Equal(s_classifiedId, only.ClassifiedId);
                Assert.Equal("Fixture Classified", only.Name);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ClassifiedsForAnotherAvatarPublishAnEventAndTimeOut()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<AvatarClassifiedsReceivedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var requesting = client.Avatar.GetClassifiedsAsync(s_targetAvatar, token);
                await grid.Simulator.ExpectAsync(MessageId.GenericMessage, token);
                grid.Simulator.Send(MessageId.AvatarClassifiedReply, 105, ClassifiedsBody(GridFixture.Agent, [(s_classifiedId, "Own")]));
                var observed = await ExpectEventAsync<AvatarClassifiedsReceivedEvent>(reader, item => item.TargetId == GridFixture.Agent);
                Assert.Equal("Own", Assert.Single(observed.Classifieds).Name);
                await AdvanceDelayAsync(grid, token, TimeSpan.FromSeconds(20));
                var error = await Assert.ThrowsAsync<AvatarPropertiesException>(() => requesting);
                Assert.Equal("AvatarClassifiedsTimeout", error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task PickInfoRequestsBothIdentifiersAndReadsTheStoredPick()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var requesting = client.Avatar.GetPickAsync(s_targetAvatar, s_pickId, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.GenericMessage, token);
                var generic = ReadGenericMessage(request.Body);
                Assert.Equal("pickinforequest", generic.Method);
                Assert.Equal(new[] { s_targetAvatar.ToString("D"), s_pickId.ToString("D") }, generic.Parameters);
                grid.Simulator.Send(MessageId.PickInfoReply, 105, PickInfoBody(s_pickId, s_targetAvatar, "Pick Name", "Pick description"));
                var pick = await requesting;
                Assert.Equal(s_pickId, pick.PickId);
                Assert.Equal(s_targetAvatar, pick.CreatorId);
                Assert.Equal("Pick Name", pick.Name);
                Assert.Equal("Pick description", pick.Description);
                Assert.Equal(128.5, pick.PositionX);
                Assert.Equal(64.25, pick.PositionY);
                Assert.Equal(22.75, pick.PositionZ);
                Assert.Equal("Fixture Sim", pick.SimName);
                Assert.Equal(3, pick.SortOrder);
                Assert.True(pick.Enabled);
                Assert.False(pick.TopPick);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SavingANewPickSendsUpdateThenConfirmsItByReadback()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var draft = new AvatarPickDraft("Saved pick", "Saved description", Guid.Empty, 128.5, 64.25, 22.75);
                var saving = client.Avatar.SavePickAsync(draft, cancellationToken: token);
                var update = await grid.Simulator.ExpectAsync(MessageId.PickInfoUpdate, token);
                Assert.True((update.Flags & PacketFlags.Reliable) != 0);
                Assert.Equal(GridFixture.Agent, new Guid(update.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(update.Body.AsSpan(16, 16), bigEndian: true));
                var writtenPickId = new Guid(update.Body.AsSpan(32, 16), bigEndian: true);
                Assert.NotEqual(Guid.Empty, writtenPickId);
                Assert.Equal(GridFixture.Agent, new Guid(update.Body.AsSpan(48, 16), bigEndian: true));
                Assert.Equal((byte)0, update.Body[64]);
                Assert.Equal(Guid.Empty, new Guid(update.Body.AsSpan(65, 16), bigEndian: true));

                var request = await grid.Simulator.ExpectAsync(MessageId.GenericMessage, token);
                var generic = ReadGenericMessage(request.Body);
                Assert.Equal("pickinforequest", generic.Method);
                Assert.Equal(GridFixture.Agent.ToString("D"), generic.Parameters[0]);
                Assert.Equal(writtenPickId.ToString("D"), generic.Parameters[1]);
                grid.Simulator.Send(MessageId.PickInfoReply, 105, PickInfoBody(writtenPickId, GridFixture.Agent, draft.Name, draft.Description));
                var saved = await saving;
                Assert.Equal(writtenPickId, saved.PickId);
                Assert.Equal(draft.Name, saved.Name);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DeletingAPickRequiresTheReadbackToStopAnswering()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var deleting = client.Avatar.DeletePickAsync(s_pickId, token);
                var delete = await grid.Simulator.ExpectAsync(MessageId.PickDelete, token);
                Assert.Equal(s_pickId, new Guid(delete.Body.AsSpan(32, 16), bigEndian: true));
                await grid.Simulator.ExpectAsync(MessageId.GenericMessage, token);
                await AdvanceDelayAsync(grid, token, TimeSpan.FromSeconds(20));
                await deleting;
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DeletingAPickFailsWhenThePickIsStillReadable()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var deleting = client.Avatar.DeletePickAsync(s_pickId, token);
                await grid.Simulator.ExpectAsync(MessageId.PickDelete, token);
                await grid.Simulator.ExpectAsync(MessageId.GenericMessage, token);
                grid.Simulator.Send(MessageId.PickInfoReply, 105, PickInfoBody(s_pickId, GridFixture.Agent, "Still here", ""));
                var error = await Assert.ThrowsAsync<AvatarPropertiesException>(() => deleting);
                Assert.Equal("AvatarPickStillReadable", error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ClassifiedInfoRequestsOneClassifiedAndReadsTheDetail()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var requesting = client.Avatar.GetClassifiedAsync(s_classifiedId, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ClassifiedInfoRequest, token);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(s_classifiedId, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(48, request.Body.Length);
                grid.Simulator.Send(MessageId.ClassifiedInfoReply, 105, ClassifiedInfoBody(s_classifiedId));
                var classified = await requesting;
                Assert.Equal(s_classifiedId, classified.ClassifiedId);
                Assert.Equal(GridFixture.Agent, classified.CreatorId);
                Assert.Equal("Fixture Classified", classified.Name);
                Assert.Equal("Classified description", classified.Description);
                Assert.Equal(128.5, classified.PositionX);
                Assert.Equal(22.75, classified.PositionZ);
                Assert.Equal("Fixture Parcel", classified.ParcelName);
                Assert.Equal(50, classified.PriceForListing);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void AvatarPropertyParsersRejectTruncatedBodies()
        {
            Assert.False(SimMessages.TryReadAvatarClassifiedReply(new byte[] { 9 }, out _, out _, out _));
            Assert.False(SimMessages.TryReadPickInfoReply(new byte[] { 9 }, out _));
            Assert.False(SimMessages.TryReadClassifiedInfoReply(new byte[] { 9 }, out _));
            var classifieds = ClassifiedsBody(s_targetAvatar, [(s_classifiedId, "Name")]);
            Assert.False(SimMessages.TryReadAvatarClassifiedReply(classifieds[..^2], out _, out _, out _));
            var pick = PickInfoBody(s_pickId, s_targetAvatar, "Name", "Desc");
            Assert.False(SimMessages.TryReadPickInfoReply(pick[..^1], out _));
            var classified = ClassifiedInfoBody(s_classifiedId);
            Assert.False(SimMessages.TryReadClassifiedInfoReply(classified[..^1], out _));
            Assert.True(SimMessages.TryReadPickInfoReply(pick, out var parsed));
            Assert.Equal(s_pickId, parsed.PickId);
        }

        private static (string Method, Guid Invoice, string[] Parameters) ReadGenericMessage(byte[] body)
        {
            var offset = 48;
            var methodLength = body[offset];
            var method = Encoding.UTF8.GetString(body, offset + 1, methodLength - 1);
            offset += 1 + methodLength;
            var invoice = new Guid(body.AsSpan(offset, 16), bigEndian: true);
            offset += 16;
            var count = body[offset];
            offset += 1;
            var parameters = new string[count];
            for (var index = 0; index < count; index++)
            {
                var length = body[offset];
                parameters[index] = Encoding.UTF8.GetString(body, offset + 1, length - 1);
                offset += 1 + length;
            }

            Assert.Equal(body.Length, offset);
            return (method, invoice, parameters);
        }

        private static byte[] ClassifiedsBody(Guid targetId, (Guid ClassifiedId, string Name)[] rows)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write(targetId.ToByteArray(bigEndian: true));
            writer.Write(checked((byte)rows.Length));
            foreach (var row in rows)
            {
                writer.Write(row.ClassifiedId.ToByteArray(bigEndian: true));
                WriteString8(writer, row.Name);
            }

            return stream.ToArray();
        }

        [Fact]
        public async Task EditingAPickPreservesTheReadbackParcelId()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var pickId = Guid.Parse("eeee0000-0000-0000-0000-000000000003");
            var parcelId = Guid.Parse("eeee0000-0000-0000-0000-000000000004");
            try
            {
                await grid.ConnectAsync(client, token);
                var draft = new AvatarPickDraft("Edited pick", "Edited description", Guid.Empty, 128.5, 64.25, 22.75);
                var saving = client.Avatar.SavePickAsync(draft, pickId, token);

                // Edit first reads the stored pick so its parcel id can be sent back unchanged.
                var preRead = await grid.Simulator.ExpectAsync(MessageId.GenericMessage, token);
                Assert.Equal("pickinforequest", ReadGenericMessage(preRead.Body).Method);
                grid.Simulator.Send(MessageId.PickInfoReply, 105, PickInfoBody(pickId, GridFixture.Agent, "Old pick", "Old description", parcelId));

                var update = await grid.Simulator.ExpectAsync(MessageId.PickInfoUpdate, token);
                Assert.Equal(parcelId, new Guid(update.Body.AsSpan(65, 16), bigEndian: true));

                var readback = await grid.Simulator.ExpectAsync(MessageId.GenericMessage, token);
                Assert.Equal("pickinforequest", ReadGenericMessage(readback.Body).Method);
                grid.Simulator.Send(MessageId.PickInfoReply, 106, PickInfoBody(pickId, GridFixture.Agent, draft.Name, draft.Description, parcelId));
                Assert.Equal(parcelId, (await saving).ParcelId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MovingAPickWaitsUntilTheNewPlaceIsStored()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var parcelId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                var draft = new AvatarPickDraft("Moved pick", "Same text", Guid.Empty, 90, 64.25, 22.75, ParcelId: parcelId);
                var saving = client.Avatar.SavePickAsync(draft, s_pickId, token);
                await grid.Simulator.ExpectAsync(MessageId.PickInfoUpdate, token);
                await grid.Simulator.ExpectAsync(MessageId.GenericMessage, token);
                grid.Simulator.Send(MessageId.PickInfoReply, 105, PickInfoBody(s_pickId, GridFixture.Agent, draft.Name, draft.Description, parcelId));
                var interval = TimeSpan.FromMilliseconds(500);
                while (grid.Clock.HasOneShotTimer(interval) == false)
                {
                    await Task.Delay(5, token);
                }

                grid.Clock.Advance(interval);
                await grid.Simulator.ExpectAsync(MessageId.GenericMessage, token);
                grid.Simulator.Send(MessageId.PickInfoReply, 106, PickInfoBody(s_pickId, GridFixture.Agent, draft.Name, draft.Description, parcelId, x: 90));
                Assert.Equal(90, (await saving).PositionX);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task NewPickNamesTheParcelAtItsPosition()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var parcelId = Guid.NewGuid();
            var asked = string.Empty;
            grid.ParcelHandler = async (request, cancellationToken) =>
            {
                asked = await request.Content!.ReadAsStringAsync(cancellationToken);
                return GridFixture.Ok($"<llsd><map><key>parcel_id</key><uuid>{parcelId:D}</uuid></map></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var dwells = client.Subscribe<ParcelDwellReceivedEvent>();
            try
            {
                await grid.ConnectAsync(client, token);
                await using var dwellReader = dwells.ReadAllAsync(token).GetAsyncEnumerator(token);

                // A parcel with the same number, read in whatever region the avatar was before
                grid.Simulator.Send(MessageId.ParcelProperties, 104, ParcelPropertiesBody(sequenceId: 0, localId: 42));
                grid.Simulator.Send(MessageId.ParcelDwellReply, 105, ParcelDwellBody(42, 1.5f));
                await ExpectEventAsync<ParcelDwellReceivedEvent>(dwellReader, item => item.Dwell.LocalId == 42);

                var draft = new AvatarPickDraft("Parcel pick", "Description", Guid.Empty, (1000 * 256) + 12.5, (1001 * 256) + 20, 30);
                var saving = client.Avatar.SavePickAsync(draft, cancellationToken: token);
                var update = await grid.Simulator.ExpectAsync(MessageId.PickInfoUpdate, token);
                Assert.Equal(parcelId, new Guid(update.Body.AsSpan(65, 16), bigEndian: true));
                var handle = Convert.ToBase64String([0x00, 0x03, 0xE8, 0x00, 0x00, 0x03, 0xE9, 0x00]);
                Assert.Contains(handle, asked, StringComparison.Ordinal);
                Assert.Contains("12.5", asked, StringComparison.Ordinal);

                await grid.Simulator.ExpectAsync(MessageId.GenericMessage, token);
                var pickId = new Guid(update.Body.AsSpan(32, 16), bigEndian: true);
                grid.Simulator.Send(MessageId.PickInfoReply, 106, PickInfoBody(pickId, GridFixture.Agent, draft.Name, draft.Description, parcelId, x: draft.PositionX, y: draft.PositionY, z: draft.PositionZ));
                Assert.Equal(parcelId, (await saving).ParcelId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] PickInfoBody(Guid pickId, Guid creatorId, string name, string description, Guid? parcelId = null, double x = 128.5, double y = 64.25, double z = 22.75)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write(pickId.ToByteArray(bigEndian: true));
            writer.Write(creatorId.ToByteArray(bigEndian: true));
            writer.Write((byte)0);
            writer.Write((parcelId ?? Guid.Empty).ToByteArray(bigEndian: true));
            WriteString8(writer, name);
            WriteString16(writer, description);
            writer.Write(Guid.Empty.ToByteArray(bigEndian: true));
            WriteString8(writer, "Resident");
            WriteString8(writer, "Original Resident");
            WriteString8(writer, "Fixture Sim");
            writer.Write(x);
            writer.Write(y);
            writer.Write(z);
            writer.Write(3);
            writer.Write((byte)1);
            return stream.ToArray();
        }

        [Fact]
        public async Task ClassifiedSaveAndDeleteSendTheViewerBodies()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var snapshot = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                var draft = new ClassifiedDraft(3, "Fixture Listing", "Listing details", Guid.Empty, snapshot, 100.5, 200.25, 30.75, 1, 50);
                var saving = client.Avatar.SaveClassifiedAsync(draft, cancellationToken: token);
                var update = await grid.Simulator.ExpectAsync(MessageId.ClassifiedInfoUpdate, token);
                Assert.Equal(152, update.Body.Length);
                var id = new Guid(update.Body.AsSpan(32, 16), bigEndian: true);
                Assert.NotEqual(Guid.Empty, id);
                Assert.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(update.Body.AsSpan(48)));
                var nameLength = update.Body[52];
                Assert.Equal("Fixture Listing", Encoding.UTF8.GetString(update.Body, 53, nameLength - 1));
                var descriptionOffset = 53 + nameLength;
                var descriptionLength = BinaryPrimitives.ReadUInt16LittleEndian(update.Body.AsSpan(descriptionOffset));
                Assert.Equal("Listing details", Encoding.UTF8.GetString(update.Body, descriptionOffset + 2, descriptionLength - 1));
                var parcelOffset = descriptionOffset + 2 + descriptionLength;
                Assert.Equal(Guid.Empty, new Guid(update.Body.AsSpan(parcelOffset, 16), bigEndian: true));
                Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(update.Body.AsSpan(parcelOffset + 16)));
                Assert.Equal(snapshot, new Guid(update.Body.AsSpan(parcelOffset + 20, 16), bigEndian: true));
                Assert.Equal(100.5, BinaryPrimitives.ReadDoubleLittleEndian(update.Body.AsSpan(parcelOffset + 36)));
                Assert.Equal(200.25, BinaryPrimitives.ReadDoubleLittleEndian(update.Body.AsSpan(parcelOffset + 44)));
                Assert.Equal(30.75, BinaryPrimitives.ReadDoubleLittleEndian(update.Body.AsSpan(parcelOffset + 52)));
                Assert.Equal((byte)1, update.Body[parcelOffset + 60]);
                Assert.Equal(50, BinaryPrimitives.ReadInt32LittleEndian(update.Body.AsSpan(parcelOffset + 61)));

                var request = await grid.Simulator.ExpectAsync(MessageId.ClassifiedInfoRequest, token);
                Assert.Equal(id, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));
                // The row as it was before the change is not taken for the answer
                grid.Simulator.Send(MessageId.ClassifiedInfoReply, 105, ClassifiedInfoBody(id));
                var again = grid.Simulator.ExpectAsync(MessageId.ClassifiedInfoRequest, token);
                while (await Task.WhenAny(again, Task.Delay(50, token)) != again)
                {
                    grid.Clock.Advance(TimeSpan.FromMilliseconds(500));
                }

                await again;
                grid.Simulator.Send(MessageId.ClassifiedInfoReply, 106, ClassifiedInfoBody(id, "Fixture Listing", "Listing details", snapshot));
                Assert.Equal("Fixture Listing", (await saving).Name);

                await client.Avatar.DeleteClassifiedAsync(id, token);
                var delete = await grid.Simulator.ExpectAsync(MessageId.ClassifiedDelete, token);
                Assert.Equal(id, new Guid(delete.Body.AsSpan(32, 16), bigEndian: true));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AClassifiedThatIsNotStoredYetIsAskedForAgain()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var id = Guid.NewGuid();
                var draft = new ClassifiedDraft(3, "Fixture Listing", "Listing details", Guid.Empty, Guid.Empty, 100.5, 200.25, 30.75, 0, 50);
                var saving = client.Avatar.SaveClassifiedAsync(draft, id, token);
                await grid.Simulator.ExpectAsync(MessageId.ClassifiedInfoUpdate, token);
                await grid.Simulator.ExpectAsync(MessageId.ClassifiedInfoRequest, token);

                // No answer to the first request
                var again = grid.Simulator.ExpectAsync(MessageId.ClassifiedInfoRequest, token);
                while (await Task.WhenAny(again, Task.Delay(50, token)) != again)
                {
                    grid.Clock.Advance(TimeSpan.FromMilliseconds(500));
                }

                await again;
                grid.Simulator.Send(MessageId.ClassifiedInfoReply, 105, ClassifiedInfoBody(id, "Fixture Listing", "Listing details"));
                Assert.Equal(id, (await saving).ClassifiedId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] ClassifiedInfoBody(Guid classifiedId, string name = "Fixture Classified", string description = "Classified description", Guid snapshotId = default)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write(classifiedId.ToByteArray(bigEndian: true));
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write(1700000000u);
            writer.Write(1800000000u);
            writer.Write(12u);
            WriteString8(writer, name);
            WriteString16(writer, description);
            writer.Write(Guid.Empty.ToByteArray(bigEndian: true));
            writer.Write(1u);
            writer.Write(snapshotId.ToByteArray(bigEndian: true));
            WriteString8(writer, "Fixture Sim");
            writer.Write(128.5);
            writer.Write(64.25);
            writer.Write(22.75);
            WriteString8(writer, "Fixture Parcel");
            writer.Write((byte)0);
            writer.Write(50);
            return stream.ToArray();
        }

        private static void WriteString8(BinaryWriter writer, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            writer.Write(checked((byte)(bytes.Length + 1)));
            writer.Write(bytes);
            writer.Write((byte)0);
        }

        private static void WriteString16(BinaryWriter writer, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            writer.Write(checked((ushort)(bytes.Length + 1)));
            writer.Write(bytes);
            writer.Write((byte)0);
        }
    }
}
