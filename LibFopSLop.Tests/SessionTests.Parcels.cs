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
        public async Task ParcelRequestUsesSelectedSequenceAndConfirmsMatchingReply()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<ParcelPropertiesReceivedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var requesting = client.Parcels.GetParcelAtAsync(new Vector3(101.5f, 63.25f, 25), token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                Assert.Equal(32 + sizeof(int) + 4 * sizeof(float) + sizeof(byte), request.Body.Length);
                Assert.Equal(-10000, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(32)));
                Assert.Equal(100f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(36)));
                Assert.Equal(60f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(40)));
                Assert.Equal(104f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(44)));
                Assert.Equal(64f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(48)));
                Assert.Equal((byte)1, request.Body[52]);
                grid.Simulator.Send(MessageId.ParcelProperties, 105, ParcelPropertiesBody(sequenceId: -10000));
                var parcel = await requesting;
                Assert.Equal("Sandbox Island plot", parcel.Name);
                Assert.Equal(128, parcel.Area);
                Assert.True(parcel.AllowsFly);
                Assert.True(parcel.AllowsCreateObjects);
                Assert.False(parcel.UsesBanList);
                Assert.Equal(GridFixture.Session, parcel.OwnerId);
                Assert.Equal("music.example/stream", parcel.MusicUrl);
                Assert.Equal(parcel.Name, (await ExpectEventAsync<ParcelPropertiesReceivedEvent>(reader, item => item.Parcel.Name == "Sandbox Island plot")).Parcel.Name);
                // Selected replies update the selected parcel, not the agent parcel.
                Assert.Equal(parcel.Name, client.Parcels.Selected!.Name);
                Assert.Null(client.Parcels.Current);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ParcelPropertiesDefaultAbsentRegionOverridesToTrue()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var parcels = client.Subscribe<ParcelPropertiesReceivedEvent>();
                await using var reader = parcels.ReadAllAsync(token).GetAsyncEnumerator(token);

                // processParcelProperties starts both overrides at true and reads each only when its block exists.
                grid.Simulator.Send(MessageId.ParcelProperties, 105, ParcelPropertiesBody(sequenceId: 0, allowAccess: null));
                var defaulted = await ExpectEventAsync<ParcelPropertiesReceivedEvent>(reader, item => item.Parcel.SequenceId == 0);
                Assert.True(defaulted.Parcel.AllowAccessOverride);
                Assert.True(defaulted.Parcel.RegionAllowEnvironmentOverride);

                grid.Simulator.Send(MessageId.ParcelProperties, 106, ParcelPropertiesBody(sequenceId: 1, allowAccess: 0));
                var explicitFalse = await ExpectEventAsync<ParcelPropertiesReceivedEvent>(reader, item => item.Parcel.SequenceId == 1);
                Assert.False(explicitFalse.Parcel.AllowAccessOverride);
                Assert.True(explicitFalse.Parcel.RegionAllowEnvironmentOverride);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ParcelDwellCanBeAddressedToANeighbourRegion()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);

                var requesting = client.Parcels.GetDwellAsync(4321, NeighborHandle, token);
                var request = await grid.Neighbor.ExpectAsync(MessageId.ParcelDwellRequest, token);
                Assert.Equal(4321, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(32)));
                grid.Neighbor.Send(MessageId.ParcelDwellReply, 102, ParcelDwellBody(4321, 1.5f));
                Assert.Equal(1.5f, (await requesting).Dwell);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task HoverParcelUsesTheViewerSequenceAndDoesNotReplaceTheAgentParcel()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var parcels = client.Subscribe<ParcelPropertiesReceivedEvent>();
                using var hovered = client.Subscribe<ParcelHoveredEvent>();
                await using var parcelReader = parcels.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var hoverReader = hovered.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.ParcelProperties, 105, ParcelPropertiesBody(sequenceId: 0));
                await ExpectEventAsync<ParcelPropertiesReceivedEvent>(parcelReader, _ => true);
                Assert.Equal(1234, client.Parcels.Current!.LocalId);

                await client.Parcels.GetHoveredParcelAsync(new Vector3(12.5f, 8.5f, 0), token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                Assert.Equal(-50000, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(32)));
                Assert.Equal(12f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(36)));
                Assert.Equal(8f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(40)));
                Assert.Equal(16f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(44)));
                Assert.Equal(12f, BinaryPrimitives.ReadSingleLittleEndian(request.Body.AsSpan(48)));
                Assert.Equal(0, request.Body[52]);

                grid.Simulator.Send(MessageId.ParcelProperties, 106, ParcelPropertiesBody(-50000, localId: 4321));
                var hover = await ExpectEventAsync<ParcelHoveredEvent>(hoverReader, _ => true);
                Assert.Equal(4321, hover.Parcel.LocalId);
                Assert.Equal(1234, client.Parcels.Current!.LocalId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ParcelSelectionRequestCanTargetANeighbourRegion()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 120, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 121, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);

                var requesting = client.Parcels.GetParcelAtAsync(new Vector3(40, 50, 0), NeighborHandle, token);
                var request = await grid.Neighbor.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                Assert.Equal(-10000, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(32)));
                Assert.Equal(1, request.Body[52]);
                grid.Neighbor.Send(MessageId.ParcelProperties, 122, ParcelPropertiesBody(-10000, localId: 7777), PacketFlags.Reliable);
                var parcel = await requesting;
                Assert.Equal(7777, parcel.LocalId);
                Assert.Equal(7777, client.Parcels.Selected!.LocalId);
                Assert.Null(client.Parcels.Current);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ParcelNoDataFailsThePendingSelectionWithoutTouchingState()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var reading = client.Parcels.GetParcelAtAsync(new Vector3(10, 10, 0), token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 105, ParcelPropertiesBody(-10000, requestResult: -1));
                var error = await Assert.ThrowsAsync<ParcelException>(() => reading);
                Assert.Equal("ParcelNoData", error.Code);
                Assert.Null(client.Parcels.Selected);
                Assert.Null(client.Parcels.Current);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ParcelReplySequencesRouteSelectedCollisionAndAgentParcels()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var collisions = client.Subscribe<ParcelCollisionReceivedEvent>();
                await using var collisionReader = collisions.ReadAllAsync(token).GetAsyncEnumerator(token);

                grid.Simulator.Send(
                    MessageId.ParcelProperties,
                    105,
                    ParcelPropertiesBody(-10000, localId: 1111, allowAccess: 1, includeEnvironment: true, environmentVersion: 7, environmentOverride: 1));
                await Task.Delay(20, token);
                var selected = Assert.IsType<SimParcelProperties>(client.Parcels.Selected);
                Assert.Equal(1111, selected.LocalId);
                Assert.False(selected.SnapSelection);
                Assert.Equal(0, selected.SelfCount);
                Assert.Equal(1, selected.OtherCount);
                Assert.Equal(0, selected.PublicCount);
                Assert.Equal(1600000000, selected.ClaimDate);
                Assert.Equal(128, selected.Area);
                Assert.Equal(15000, selected.SimWideMaxPrims);
                Assert.Equal(9000, selected.SimWideTotalPrims);
                Assert.Equal(5, selected.SelectedPrims);
                Assert.Equal(7, selected.ParcelEnvironmentVersion);
                Assert.True(selected.RegionAllowEnvironmentOverride);
                Assert.Null(client.Parcels.Current);

                grid.Simulator.Send(MessageId.ParcelProperties, 106, ParcelPropertiesBody(-30000, localId: 2222));
                var collision = await ExpectEventAsync<ParcelCollisionReceivedEvent>(collisionReader, item => item.Parcel.LocalId == 2222);
                Assert.Equal(2222, collision.Parcel.LocalId);
                Assert.Null(client.Parcels.Current);

                grid.Simulator.Send(MessageId.ParcelProperties, 107, ParcelPropertiesBody(0, localId: 3333));
                grid.Simulator.Send(MessageId.ParcelProperties, 108, ParcelPropertiesBody(1, localId: 4444));
                grid.Simulator.Send(MessageId.ParcelProperties, 109, ParcelPropertiesBody(1, localId: 5555));
                await Task.Delay(20, token);
                Assert.Equal(4444, client.Parcels.Current!.LocalId);
                Assert.Equal(1111, client.Parcels.Selected!.LocalId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task PlacesQuerySendsTheViewerShapeAndPublishesEveryReply()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var groupId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                using var replies = client.Subscribe<PlacesReplyReceivedEvent>();
                await using var reader = replies.ReadAllAsync(token).GetAsyncEnumerator(token);
                var transaction = Guid.NewGuid();
                var reading = client.Parcels.QueryPlacesAsync(groupId, transaction, "beach", DirFindFlags.GroupOwned, 4, "Sandbox", token);
                var request = await grid.Simulator.ExpectAsync(MessageId.PlacesQuery, token);
                Assert.Equal(85, request.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(groupId, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(transaction, new Guid(request.Body.AsSpan(48, 16), bigEndian: true));
                Assert.Equal(6, request.Body[64]);
                Assert.Equal("beach", Encoding.UTF8.GetString(request.Body, 65, 5));
                Assert.Equal(0, request.Body[70]);
                Assert.Equal(DirFindFlags.GroupOwned, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(71)));
                Assert.Equal(4, unchecked((sbyte)request.Body[75]));
                Assert.Equal(8, request.Body[76]);
                Assert.Equal("Sandbox", Encoding.UTF8.GetString(request.Body, 77, 7));

                var owner = Guid.NewGuid();
                grid.Simulator.Send(
                    MessageId.PlacesReply,
                    110,
                    PlacesReplyBody(
                        GridFixture.Agent,
                        groupId,
                        transaction,
                        (owner, "Beach", "Sand and water", 1024, 1024, (byte)1, 1000.5f, 2000.25f, 21f, "Sandbox", Guid.Empty, 3.5f, 5000),
                        (Guid.Empty, "Null row", "", 0, 0, (byte)0, 0f, 0f, 0f, "", Guid.Empty, 0f, 0)));
                await AdvanceDelayAsync(grid, token, TimeSpan.FromMilliseconds(500));
                var rows = await reading;
                Assert.Equal(2, rows.Count);
                Assert.Equal(new SimPlaceRow(owner, "Beach", "Sand and water", 1024, 1024, 1, 1000.5f, 2000.25f, 21f, "Sandbox", Guid.Empty, 3.5f, 5000), rows[0]);
                var pushed = await ExpectEventAsync<PlacesReplyReceivedEvent>(reader, item => item.QueryId == groupId);
                Assert.Equal(transaction, pushed.TransactionId);
                Assert.Equal(rows, pushed.Rows);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] PlacesReplyBody(
            Guid agent,
            Guid queryId,
            Guid transactionId,
            params (Guid OwnerId, string Name, string Desc, int ActualArea, int BillableArea, byte Flags, float GlobalX,
                float GlobalY, float GlobalZ, string SimName, Guid SnapshotId, float Dwell, int Price)[] rows)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(agent.ToByteArray(bigEndian: true));
            writer.Write(queryId.ToByteArray(bigEndian: true));
            writer.Write(transactionId.ToByteArray(bigEndian: true));
            writer.Write(checked((byte)rows.Length));
            foreach (var row in rows)
            {
                writer.Write(row.OwnerId.ToByteArray(bigEndian: true));
                foreach (var text in new[] { row.Name, row.Desc })
                {
                    var bytes = Encoding.UTF8.GetBytes(text);
                    writer.Write(checked((byte)bytes.Length));
                    writer.Write(bytes);
                }
                writer.Write(row.ActualArea);
                writer.Write(row.BillableArea);
                writer.Write(row.Flags);
                writer.Write(row.GlobalX);
                writer.Write(row.GlobalY);
                writer.Write(row.GlobalZ);
                var simName = Encoding.UTF8.GetBytes(row.SimName);
                writer.Write(checked((byte)simName.Length));
                writer.Write(simName);
                writer.Write(row.SnapshotId.ToByteArray(bigEndian: true));
                writer.Write(row.Dwell);
                writer.Write(row.Price);
            }

            return stream.ToArray();
        }

        [Fact]
        public async Task LandStatRequestSendsTheViewerShapeAndResolvesTheReply()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var taskId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                using var reports = client.Subscribe<LandStatReportReceivedEvent>();
                await using var reader = reports.ReadAllAsync(token).GetAsyncEnumerator(token);
                var reading = client.Parcels.GetLandStatsAsync(LandStatFlags.ReportTopColliders, LandStatFlags.ByOwner | LandStatFlags.ByParcelName, "Alice", token);
                var request = await grid.Simulator.ExpectAsync(MessageId.LandStatRequest, token);
                Assert.Equal(51, request.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(LandStatFlags.ReportTopColliders, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(32)));
                Assert.Equal(LandStatFlags.ByOwner | LandStatFlags.ByParcelName, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(36)));
                Assert.Equal(6, request.Body[40]);
                Assert.Equal("Alice", Encoding.UTF8.GetString(request.Body, 41, 5));
                Assert.Equal(0, request.Body[46]);
                Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(47)));

                var busy = await Assert.ThrowsAsync<ParcelException>(() => client.Parcels.GetLandStatsAsync(LandStatFlags.ReportTopScripts, 0, string.Empty, token));
                Assert.Equal("LandStatRequestInProgress", busy.Code);

                grid.Simulator.Send(
                    MessageId.LandStatReply,
                    111,
                    LandStatReplyBody(LandStatFlags.ReportTopColliders, LandStatFlags.ByOwner, 1, (7u, taskId, 10.5f, 20.25f, 30f, 12.75f, "Crate", "Alice Resident")));
                var report = await reading;
                Assert.Equal(LandStatFlags.ReportTopColliders, report.ReportType);
                Assert.Equal(LandStatFlags.ByOwner, report.RequestFlags);
                Assert.Equal(1u, report.TotalObjectCount);
                Assert.Equal(new SimLandStatEntry(7u, taskId, 10.5f, 20.25f, 30f, 12.75f, "Crate", "Alice Resident"), Assert.Single(report.Rows));
                var pushed = await ExpectEventAsync<LandStatReportReceivedEvent>(reader, item => item.Report.Rows.Count == 1);
                Assert.Equal(report, pushed.Report);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] LandStatReplyBody(uint reportType, uint requestFlags, uint totalObjectCount,
            params (uint TaskLocalId, Guid TaskId, float X, float Y, float Z, float Score, string Name, string Owner)[] rows)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(reportType);
            writer.Write(requestFlags);
            writer.Write(totalObjectCount);
            writer.Write(checked((byte)rows.Length));
            foreach (var row in rows)
            {
                writer.Write(row.TaskLocalId);
                writer.Write(row.TaskId.ToByteArray(bigEndian: true));
                writer.Write(row.X);
                writer.Write(row.Y);
                writer.Write(row.Z);
                writer.Write(row.Score);
                foreach (var text in new[] { row.Name, row.Owner })
                {
                    var bytes = Encoding.UTF8.GetBytes(text);
                    writer.Write(checked((byte)(bytes.Length + 1)));
                    writer.Write(bytes);
                    writer.Write((byte)0);
                }
            }

            return stream.ToArray();
        }

        [Fact]
        public async Task SelectedParcelReplyRequestsEveryAccessListSectionAndDwell()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 105, ParcelPropertiesBody(-10000));
                var access = await grid.Simulator.ExpectAsync(MessageId.ParcelAccessListRequest, token);
                Assert.Equal(44, access.Body.Length);
                Assert.Equal(27u, BinaryPrimitives.ReadUInt32LittleEndian(access.Body.AsSpan(36)));
                Assert.Equal(1234, BinaryPrimitives.ReadInt32LittleEndian(access.Body.AsSpan(40)));
                var dwell = await grid.Simulator.ExpectAsync(MessageId.ParcelDwellRequest, token);
                Assert.Equal(1234, BinaryPrimitives.ReadInt32LittleEndian(dwell.Body.AsSpan(32)));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ParcelMediaUpdateAppliesOnlyChangesAndPublishesCommands()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var mediaId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                using var parcels = client.Subscribe<ParcelPropertiesReceivedEvent>();
                await using var parcelReader = parcels.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.ParcelProperties, 105, ParcelPropertiesBody(sequenceId: 0));
                await ExpectEventAsync<ParcelPropertiesReceivedEvent>(parcelReader, item => item.Parcel.LocalId == 1234);

                using var updates = client.Subscribe<ParcelMediaUpdatedEvent>();
                await using var updateReader = updates.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.ParcelMediaUpdate, 106, ParcelMediaBody("https://media.example/new", mediaId, 1, "text/html", "Fixture media", 640, 480, 1));
                var changed = await ExpectEventAsync<ParcelMediaUpdatedEvent>(updateReader, item => item.LocalId == 1234);
                Assert.True(changed.Changed);
                Assert.Equal(new ParcelMediaState("https://media.example/new", mediaId, 1, "text/html", "Fixture media",
                    640, 480, 1), changed.Media);
                var parcel = Assert.IsType<SimParcelProperties>(client.Parcels.Current);
                Assert.Equal("https://media.example/new", parcel.MediaUrl);
                Assert.Equal(mediaId, parcel.MediaId);
                Assert.Equal(1, parcel.MediaAutoScale);
                Assert.Equal("text/html", parcel.MediaType);
                Assert.Equal("Fixture media", parcel.MediaDescription);
                Assert.Equal(640, parcel.MediaWidth);
                Assert.Equal(480, parcel.MediaHeight);
                Assert.Equal(1, parcel.MediaLoop);

                grid.Simulator.Send(MessageId.ParcelMediaUpdate, 107, ParcelMediaBody("https://media.example/new", mediaId, 1, "text/html", "Fixture media", 640, 480, 1));
                var unchanged = await ExpectEventAsync<ParcelMediaUpdatedEvent>(updateReader, item => item.LocalId == 1234);
                Assert.False(unchanged.Changed);

                using var commands = client.Subscribe<ParcelMediaCommandEvent>();
                await using var commandReader = commands.ReadAllAsync(token).GetAsyncEnumerator(token);
                var commandBody = new byte[12];
                BinaryPrimitives.WriteUInt32LittleEndian(commandBody, 1u << 2);
                BinaryPrimitives.WriteUInt32LittleEndian(commandBody.AsSpan(4), 2);
                BinaryPrimitives.WriteSingleLittleEndian(commandBody.AsSpan(8), 1.5f);
                grid.Simulator.Send(MessageId.ParcelMediaCommandMessage, 108, commandBody, PacketFlags.None);
                var command = await ExpectEventAsync<ParcelMediaCommandEvent>(commandReader, _ => true);
                Assert.Equal(1u << 2, command.Flags);
                Assert.Equal(2u, command.Command);
                Assert.Equal(1.5f, command.Time);
                Assert.Equal(1234, command.LocalId);

                grid.Simulator.Send(MessageId.ParcelMediaCommandMessage, 109, ParcelCommandBody(1u << 0, 0, 0), PacketFlags.None);
                grid.Simulator.Send(MessageId.ParcelMediaCommandMessage, 110, ParcelCommandBody(1u << 2, 2, 0), PacketFlags.None);
                using var playback = client.Subscribe<ParcelMediaPlaybackUpdatedEvent>();
                await using var playbackReader = playback.ReadAllAsync(token).GetAsyncEnumerator(token);
                var playing = await ExpectEventAsync<ParcelMediaPlaybackUpdatedEvent>(playbackReader, item => item.State.Mode == ParcelMediaPlaybackMode.Playing);
                Assert.Equal(new ParcelMediaPlaybackState(ParcelMediaPlaybackMode.Playing, "https://media.example/new", 1234, 0, 1),
                    playing.State);

                grid.Simulator.Send(MessageId.ParcelMediaCommandMessage, 111, ParcelCommandBody(1u << 1, 1, 0), PacketFlags.None);
                Assert.Equal(ParcelMediaPlaybackMode.Paused,
                    (await ExpectEventAsync<ParcelMediaPlaybackUpdatedEvent>(playbackReader, item => item.State.Mode == ParcelMediaPlaybackMode.Paused)).State.Mode);

                grid.Simulator.Send(MessageId.ParcelMediaCommandMessage, 112, ParcelCommandBody(1u << 6, 6, 5.25f), PacketFlags.None);
                var seek = await ExpectEventAsync<ParcelMediaPlaybackUpdatedEvent>(playbackReader, item => item.State.Position == 5.25f);
                Assert.Equal(5.25f, seek.State.Position);
                Assert.Equal(ParcelMediaPlaybackMode.Paused, seek.State.Mode);

                grid.Simulator.Send(MessageId.ParcelMediaCommandMessage, 113, ParcelCommandBody(1u << 2, 2, 0), PacketFlags.None);
                var resumed = await ExpectEventAsync<ParcelMediaPlaybackUpdatedEvent>(playbackReader, item => item.State.Mode == ParcelMediaPlaybackMode.Playing && item.State.Position == 5.25f);
                Assert.Equal(ParcelMediaPlaybackMode.Playing, resumed.State.Mode);
                Assert.Equal(5.25f, resumed.State.Position);

                grid.Simulator.Send(MessageId.ParcelMediaCommandMessage, 114, ParcelCommandBody(1u << 0, 0, 0), PacketFlags.None);
                Assert.Equal(ParcelMediaPlaybackMode.Stopped,
                    (await ExpectEventAsync<ParcelMediaPlaybackUpdatedEvent>(playbackReader, item => item.State.Mode == ParcelMediaPlaybackMode.Stopped && item.State.Position == 5.25f)).State.Mode);
                Assert.Equal(ParcelMediaPlaybackMode.Stopped, client.Parcels.MediaPlayback!.Mode);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] ParcelCommandBody(uint flags, uint command, float time)
        {
            var body = new byte[12];
            BinaryPrimitives.WriteUInt32LittleEndian(body, flags);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), command);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(8), time);
            return body;
        }

        private static byte[] ParcelMediaBody(string url, Guid mediaId, byte autoScale, string mediaType, string description, int width, int height, byte loop)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            WriteParcelString8(writer, url);
            writer.Write(mediaId.ToByteArray(bigEndian: true));
            writer.Write(autoScale);
            WriteParcelString8(writer, mediaType);
            WriteParcelString8(writer, description);
            writer.Write(width);
            writer.Write(height);
            writer.Write(loop);
            return stream.ToArray();
        }

        private static void WriteParcelString8(BinaryWriter writer, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            writer.Write(checked((byte)(bytes.Length + 1)));
            writer.Write(bytes);
            writer.Write((byte)0);
        }

        [Fact]
        public async Task ParcelObjectOwnersReadsTypedRowsAndPublishesLaterPages()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var owner = Guid.NewGuid();
            var group = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<ParcelObjectOwnersReceivedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var requesting = client.Parcels.GetObjectOwnersAsync(1234, cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ParcelObjectOwnersRequest, token);
                Assert.Equal(36, request.Body.Length);
                Assert.Equal(1234, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(32)));
                var busy = await Assert.ThrowsAsync<ParcelException>(() =>
                    client.Parcels.GetObjectOwnersAsync(1234, cancellationToken: token));
                Assert.Equal("ParcelObjectOwnersRequestInProgress", busy.Code);

                grid.Simulator.Send(MessageId.ParcelObjectOwnersReply, 105, ParcelObjectOwnersBody((owner, false, 3, true), (Guid.Empty, false, 9, false), (group, true, 5, false)));
                var owners = await requesting;
                Assert.Equal(2, owners.Count);
                Assert.Equal(new ParcelObjectOwner(owner, false, 3, true), owners[0]);
                Assert.Equal(new ParcelObjectOwner(group, true, 5, false), owners[1]);
                var pushed = await ExpectEventAsync<ParcelObjectOwnersReceivedEvent>(reader, item => item.ParcelLocalId == 1234);
                Assert.Equal(2, pushed.Owners.Count);

                grid.Simulator.Send(MessageId.ParcelObjectOwnersReply, 106, ParcelObjectOwnersBody((group, true, 6, true)));
                var later = await ExpectEventAsync<ParcelObjectOwnersReceivedEvent>(reader, item => item.Owners[0].Count == 6);
                Assert.Equal(0, later.ParcelLocalId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] ParcelObjectOwnersBody(params (Guid OwnerId, bool GroupOwned, int Count, bool Online)[] rows)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(checked((byte)rows.Length));
            foreach (var row in rows)
            {
                writer.Write(row.OwnerId.ToByteArray(bigEndian: true));
                writer.Write(row.GroupOwned ? (byte)1 : (byte)0);
                writer.Write(row.Count);
                writer.Write(row.Online ? (byte)1 : (byte)0);
            }

            return stream.ToArray();
        }

        [Fact]
        public async Task ParcelOverlayChunksDecodeIntoOwnershipAndLineQueries()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var handle = GridFixture.RegionHandle;
            try
            {
                await grid.ConnectAsync(client, token);
                using var updates = client.Subscribe<ParcelOverlayUpdatedEvent>();
                await using var reader = updates.ReadAllAsync(token).GetAsyncEnumerator(token);
                var chunk = new byte[1024];
                chunk[0] = (byte)((byte)ParcelOwnershipCell.Self | 0x40);
                chunk[1] = (byte)ParcelOwnershipCell.Owned;
                grid.Simulator.Send(MessageId.ParcelOverlay, 105, ParcelOverlayBody(0, chunk), PacketFlags.None);
                var update = await ExpectEventAsync<ParcelOverlayUpdatedEvent>(reader, item => item.SequenceId == 0);
                Assert.Equal(handle, update.RegionHandle);
                Assert.Equal(1024, update.Data.Length);
                var overlay = Assert.IsType<ParcelOverlaySnapshot>(client.Parcels.CurrentOverlay);
                Assert.Equal(1, overlay.ChunksReceived);
                Assert.False(overlay.IsComplete);
                Assert.Equal(0x43, overlay.FlagsAt(new System.Numerics.Vector3(2, 2, 0)));
                Assert.True(overlay.IsOwnedSelf(new System.Numerics.Vector3(2, 2, 0)));
                Assert.True(overlay.IsOwnedOther(new System.Numerics.Vector3(6, 2, 0)));
                Assert.Equal(ParcelOwnershipCell.Available, overlay.OwnershipAt(new System.Numerics.Vector3(250, 250, 0)));

                grid.Simulator.Send(MessageId.ParcelOverlay, 106, ParcelOverlayBody(4, chunk), PacketFlags.None);
                grid.Simulator.Send(MessageId.ParcelOverlay, 107, ParcelOverlayBody(1, new byte[100]), PacketFlags.None);
                grid.Simulator.Send(MessageId.StartPingCheck, 108, [42, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                for (var sequence = 1; sequence < 4; sequence++)
                {
                    grid.Simulator.Send(MessageId.ParcelOverlay, (uint)(109 + sequence), ParcelOverlayBody(sequence, new byte[1024]), PacketFlags.None);
                }

                await ExpectEventAsync<ParcelOverlayUpdatedEvent>(reader, item => item.SequenceId == 3);
                overlay = Assert.IsType<ParcelOverlaySnapshot>(client.Parcels.GetOverlay(handle));
                Assert.True(overlay.IsComplete);
                Assert.Equal(4, overlay.ChunksReceived);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] ParcelOverlayBody(int sequenceId, byte[] data)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(sequenceId);
            writer.Write(checked((ushort)data.Length));
            writer.Write(data);
            return stream.ToArray();
        }

        [Fact]
        public async Task ParcelByIdRequestUsesSelectedSequenceAndLocalId()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var reading = client.Parcels.GetParcelByIdAsync(1234, cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                Assert.Equal(40, request.Body.Length);
                Assert.Equal(-10000, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(32)));
                Assert.Equal(1234, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(36)));
                grid.Simulator.Send(MessageId.ParcelProperties, 105, ParcelPropertiesBody(sequenceId: -10000));
                var parcel = await reading;
                Assert.Equal("Sandbox Island plot", parcel.Name);
                Assert.Equal(1234, parcel.LocalId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ParcelAccessListReadsOneSectionAndFiltersNullEntries()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var allowed = Guid.NewGuid();
            var banned = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                using var received = client.Subscribe<ParcelAccessListReceivedEvent>();
                await using var reader = received.ReadAllAsync(token).GetAsyncEnumerator(token);
                var reading = client.Parcels.GetAccessListAsync(1234, ParcelAccessListKind.Ban, cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ParcelAccessListRequest, token);
                Assert.Equal(44, request.Body.Length);
                Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(32)));
                Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(36)));
                Assert.Equal(1234, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(40)));

                grid.Simulator.Send(MessageId.ParcelAccessListReply, 105, ParcelAccessListBody(9999, 2, (banned, 0, 0u)));
                grid.Simulator.Send(MessageId.StartPingCheck, 106, [42, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.False(reading.IsCompleted);

                grid.Simulator.Send(MessageId.ParcelAccessListReply, 107, ParcelAccessListBody(1234, 2, (allowed, 100, 3u), (Guid.Empty, 0, 0u), (banned, 200, 4u), (allowed, 300, 5u)));
                var entries = await AfterTheQuietAsync(grid, reading, token);
                Assert.Equal(2, entries.Count);
                Assert.Equal(new ParcelAccessEntry(allowed, 300, 5u), entries[0]);
                Assert.Equal(new ParcelAccessEntry(banned, 200, 4u), entries[1]);
                var pushed = await ExpectEventAsync<ParcelAccessListReceivedEvent>(reader, item => item.ParcelLocalId == 1234);
                Assert.Equal(2u, pushed.Flags);
                Assert.Equal(entries, pushed.Entries);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ParcelAccessListAddsUpThePacketsOfALongList()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var rows = Enumerable.Range(0, 60).Select(static index => (Guid.NewGuid(), index, 0u)).ToArray();
            try
            {
                await grid.ConnectAsync(client, token);
                var reading = client.Parcels.GetAccessListAsync(1234, ParcelAccessListKind.Ban, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelAccessListRequest, token);
                // The short last packet may well come first
                grid.Simulator.Send(MessageId.ParcelAccessListReply, 105, ParcelAccessListBody(1234, 2, rows[48..]));
                grid.Simulator.Send(MessageId.ParcelAccessListReply, 106, ParcelAccessListBody(1234, 2, rows[..48]));
                grid.Simulator.Send(MessageId.StartPingCheck, 108, [42, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.Equal(60, (await AfterTheQuietAsync(grid, reading, token)).Count);

                // An empty list needs no wait
                var empty = client.Parcels.GetAccessListAsync(1234, ParcelAccessListKind.Ban, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelAccessListRequest, token);
                grid.Simulator.Send(MessageId.ParcelAccessListReply, 107, ParcelAccessListBody(1234, 2, (Guid.Empty, 0, 0u)));
                Assert.Empty(await empty);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        /// <summary>Lets the test clock run until the reader sees that no more packets come.</summary>
        private static async Task<T> AfterTheQuietAsync<T>(NameGrid grid, Task<T> reading, CancellationToken token)
        {
            while (reading.IsCompleted == false)
            {
                grid.Clock.Advance(TimeSpan.FromMilliseconds(100));
                await Task.Delay(10, token);
            }

            return await reading;
        }

        private static byte[] ParcelAccessListBody(int localId, uint flags, params (Guid Id, int Time, uint Flags)[] rows)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write(0);
            writer.Write(flags);
            writer.Write(localId);
            writer.Write(checked((byte)rows.Length));
            foreach (var row in rows)
            {
                writer.Write(row.Id.ToByteArray(bigEndian: true));
                writer.Write(row.Time);
                writer.Write(row.Flags);
            }

            return stream.ToArray();
        }

        [Fact]
        public async Task ParcelDwellRoundTripsAndParcelRejectsConcurrentOrOutOfRegionRequests()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var dwells = client.Subscribe<ParcelDwellReceivedEvent>();
                await using var reader = dwells.ReadAllAsync(token).GetAsyncEnumerator(token);
                var requesting = client.Parcels.GetDwellAsync(1234, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ParcelDwellRequest, token);
                Assert.Equal(1234, BinaryPrimitives.ReadInt32LittleEndian(request.Body.AsSpan(32)));
                grid.Simulator.Send(MessageId.ParcelDwellReply, 104, ParcelDwellBody(9999, 9f));
                grid.Simulator.Send(MessageId.StartPingCheck, 105, [42, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.False(requesting.IsCompleted);
                grid.Simulator.Send(MessageId.ParcelDwellReply, 106, ParcelDwellBody(1234, 2.5f));
                var dwell = await requesting;
                Assert.Equal(2.5f, dwell.Dwell);
                Assert.Equal(2.5f, (await ExpectEventAsync<ParcelDwellReceivedEvent>(reader, item => item.Dwell.LocalId == 1234)).Dwell.Dwell);

                await Assert.ThrowsAnyAsync<ArgumentException>(() => client.Parcels.GetParcelAtAsync(new Vector3(300, 10, 0), token));
                var first = client.Parcels.GetParcelAtAsync(new Vector3(10, 10, 0), token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequest, token);
                var busy = await Assert.ThrowsAsync<ParcelException>(() => client.Parcels.GetParcelAtAsync(new Vector3(20, 20, 0), token));
                Assert.Equal("ParcelRequestInProgress", busy.Code);
                grid.Simulator.Send(MessageId.ParcelProperties, 107, ParcelPropertiesBody(sequenceId: -10000));
                Assert.Equal("Sandbox Island plot", (await first).Name);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] ParcelPropertiesBody(int sequenceId, int localId = 1234, int requestResult = 1,
            byte? allowAccess = 0, bool includeEnvironment = false, int environmentVersion = 0, byte environmentOverride = 0,
            uint? parcelFlags = null, byte[]? bitmap = null, Guid? ownerId = null, bool isGroupOwned = false,
            Guid? groupId = null, byte status = 1, uint auctionId = 0, int salePrice = 0, Guid? authBuyerId = null)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(requestResult);
            writer.Write(sequenceId);
            writer.Write((byte)0);
            writer.Write(0);
            writer.Write(1);
            writer.Write(0);
            writer.Write(localId);
            writer.Write((ownerId ?? GridFixture.Session).ToByteArray(bigEndian: true));
            writer.Write((byte)(isGroupOwned ? 1 : 0));
            writer.Write(auctionId);
            writer.Write(1600000000);
            writer.Write(100);
            writer.Write(50);
            writer.Write(0f);
            writer.Write(0f);
            writer.Write(0f);
            writer.Write(128f);
            writer.Write(128f);
            writer.Write(0f);
            var packedBitmap = bitmap ?? new byte[8];
            writer.Write(checked((ushort)packedBitmap.Length));
            writer.Write(packedBitmap);
            writer.Write(128);
            writer.Write(status);
            writer.Write(15000);
            writer.Write(9000);
            writer.Write(64);
            writer.Write(40);
            writer.Write(30);
            writer.Write(10);
            writer.Write(20);
            writer.Write(5);
            writer.Write(1f);
            writer.Write(3600);
            writer.Write(parcelFlags ?? ((1u << 0) | (1u << 6) | (1u << 25)));
            writer.Write(salePrice);
            foreach (var text in new[] { "Sandbox Island plot", "A fixture parcel", "music.example/stream", "http://media.example" })
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                writer.Write(checked((byte)bytes.Length));
                writer.Write(bytes);
            }

            writer.Write(Guid.Empty.ToByteArray(bigEndian: true));
            writer.Write((byte)0);
            writer.Write((groupId ?? GridFixture.Agent).ToByteArray(bigEndian: true));
            writer.Write(0);
            writer.Write(0f);
            writer.Write((byte)0);
            writer.Write((authBuyerId ?? Guid.Empty).ToByteArray(bigEndian: true));
            writer.Write(Guid.Empty.ToByteArray(bigEndian: true));
            writer.Write(new byte[24]);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)0);
            if (allowAccess is { } access)
            {
                writer.Write(access);
            }

            if (includeEnvironment == true)
            {
                writer.Write(environmentVersion);
                writer.Write(environmentOverride);
            }

            return stream.ToArray();
        }

        private static byte[] ParcelDwellBody(int localId, float dwell)
        {
            var body = new byte[16 + 4 + 16 + 4];
            GridFixture.Agent.TryWriteBytes(body.AsSpan(0), bigEndian: true, out _);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(16), localId);
            GridFixture.Session.TryWriteBytes(body.AsSpan(20), bigEndian: true, out _);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(36), dwell);
            return body;
        }

        [Fact]
        public async Task ParcelInfoRequestResolvesTheTypedCurrentParcelLookup()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<ParcelInfoReceivedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var parcelId = new Guid("aaaa5555-6666-7777-8888-9999aaaabbbb");
                var requesting = client.Parcels.RequestParcelInfoAsync(parcelId, token);
                var peerRequesting = client.Parcels.RequestParcelInfoAsync(parcelId, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ParcelInfoRequest, token);
                Assert.Equal(48, request.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(parcelId, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));

                grid.Simulator.Send(MessageId.ParcelInfoReply, 104, ParcelInfoBody(Guid.NewGuid()));
                grid.Simulator.Send(MessageId.StartPingCheck, 105, [42, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.False(requesting.IsCompleted);
                Assert.False(peerRequesting.IsCompleted);

                grid.Simulator.Send(MessageId.ParcelInfoReply, 106, ParcelInfoBody(parcelId));
                var info = await requesting;
                Assert.Equal(parcelId, (await peerRequesting).ParcelId);
                Assert.Equal(parcelId, info.ParcelId);
                Assert.Equal(GridFixture.Session, info.OwnerId);
                Assert.Equal("Sandbox Island", info.SimName);
                Assert.Equal("Fixture parcel", info.Name);
                Assert.Equal("Fixture description", info.Description);
                Assert.Equal(1024, info.ActualArea);
                Assert.Equal(512, info.BillableArea);
                Assert.Equal((byte)3, info.Flags);
                Assert.Equal(1000f, info.GlobalPosition.X, 0.01f);
                Assert.Equal(2000f, info.GlobalPosition.Y, 0.01f);
                Assert.Equal(25.5f, info.GlobalPosition.Z, 0.01f);
                Assert.Equal(12.5f, info.Dwell, 0.01f);
                Assert.Equal(5000, info.SalePrice);
                Assert.Equal(7, info.AuctionId);
                var observed = await ExpectEventAsync<ParcelInfoReceivedEvent>(reader, item => item.Parcel.ParcelId == parcelId);
                Assert.Equal("Fixture parcel", observed.Parcel.Name);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] ParcelInfoBody(Guid parcelId)
        {
            var buffer = new List<byte>();
            buffer.AddRange(GridFixture.Agent.ToByteArray(bigEndian: true));
            buffer.AddRange(parcelId.ToByteArray(bigEndian: true));
            buffer.AddRange(GridFixture.Session.ToByteArray(bigEndian: true));
            AddString8ForParcelInfo(buffer, "Fixture parcel");
            AddString8ForParcelInfo(buffer, "Fixture description");
            AddInt32(buffer, 1024);
            AddInt32(buffer, 512);
            buffer.Add(3);
            AddSingle(buffer, 1000f);
            AddSingle(buffer, 2000f);
            AddSingle(buffer, 25.5f);
            AddString8ForParcelInfo(buffer, "Sandbox Island");
            buffer.AddRange(new Guid("bbbb5555-6666-7777-8888-9999aaaabbbb").ToByteArray(bigEndian: true));
            AddSingle(buffer, 12.5f);
            AddInt32(buffer, 5000);
            AddInt32(buffer, 7);
            return buffer.ToArray();
        }

        private static void AddString8ForParcelInfo(List<byte> buffer, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            buffer.Add((byte)(bytes.Length + 1));
            buffer.AddRange(bytes);
            buffer.Add(0);
        }

        private static void AddInt32(List<byte> buffer, int value)
        {
            var bytes = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
            buffer.AddRange(bytes);
        }

        private static void AddSingle(List<byte> buffer, float value)
        {
            var bytes = new byte[sizeof(float)];
            BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
            buffer.AddRange(bytes);
        }
    }
}
