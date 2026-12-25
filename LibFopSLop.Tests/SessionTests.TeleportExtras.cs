using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task LandmarkTeleportSendsTheZerocodedRequestAndSurfacesFailure()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                // Mostly-zero bytes so the zerocoded template entry actually compresses and sets the flag.
                var landmark = new Guid("00000000-0000-0000-0000-0000000000aa");
                var teleporting = client.Teleport.ToLandmarkAsync(landmark, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.TeleportLandmarkRequest, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.True((request.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(48, request.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(landmark, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));

                grid.Simulator.Send(MessageId.TeleportFailed, 106, TeleportFailedBody(GridFixture.Agent, "generic"), PacketFlags.Reliable);
                var failure = await Assert.ThrowsAsync<RemoteTeleportException>(() => teleporting);
                Assert.Equal("RemoteTeleportFailed", failure.Code);
                Assert.Equal("generic", failure.Detail);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task UnsolicitedTeleportStartBlocksANewTeleportUntilCancel()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var started = client.Subscribe<RemoteTeleportStartedEvent>();
                await using var reader = started.ReadAllAsync(token).GetAsyncEnumerator(token);
                var flags = new byte[4];
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(flags, 0x4);
                grid.Simulator.Send(MessageId.TeleportStart, 105, flags, PacketFlags.None);
                var update = await ExpectEventAsync<RemoteTeleportStartedEvent>(reader, _ => true);
                Assert.Equal(0x4u, update.TeleportFlags);
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    client.Teleport.ToLandmarkAsync(Guid.NewGuid(), token));
                grid.Simulator.Send(MessageId.TeleportCancel, 106, new byte[20], PacketFlags.None);
                grid.Simulator.Send(MessageId.StartPingCheck, 107, [42, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                var teleporting = client.Teleport.ToLandmarkAsync(Guid.NewGuid(), token);
                await grid.Simulator.ExpectAsync(MessageId.TeleportLandmarkRequest, token);
                grid.Simulator.Send(MessageId.TeleportFailed, 108, TeleportFailedBody(GridFixture.Agent, "stop"), PacketFlags.Reliable);
                await Assert.ThrowsAsync<RemoteTeleportException>(() => teleporting);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task TeleportFailedAlertSuppliesTheAlertIdAndRegionName()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var landmark = new Guid("00000000-0000-0000-0000-0000000000ab");
            try
            {
                await grid.ConnectAsync(client, token);
                var teleporting = client.Teleport.ToLandmarkAsync(landmark, token);
                await grid.Simulator.ExpectAsync(MessageId.TeleportLandmarkRequest, token);
                var extra = LlsdNotation.Write(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    ["REGION_NAME"] = new LlsdXml.Scalar<string>("Secret Isle"),
                }));
                grid.Simulator.Send(MessageId.TeleportFailed, 106, TeleportFailedBody(GridFixture.Agent, "Blocked from [REGION_NAME]", "RegionEntryAccessBlocked", extra), PacketFlags.Reliable);
                var failure = await Assert.ThrowsAsync<RemoteTeleportException>(() => teleporting);
                Assert.Equal("RegionEntryAccessBlocked", failure.AlertId);
                Assert.Equal("Secret Isle", failure.RegionName);
                Assert.Equal("Blocked from Secret Isle", failure.Detail);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("RegionTPAccessBlocked", "<? LLSD/XML ?>\n<llsd><map><key>REGION_NAME</key><string>Grown Isle</string><key>_region_access</key><integer>42</integer></map></llsd>\n")]
        [InlineData("TeleportEntryAccessBlocked", "{'REGION_NAME':'Grown Isle','_region_access':i42}")]
        public async Task ATeleportRefusedForTheRegionsRatingTellsTheRating(string alertName, string extra)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var refusals = client.Subscribe<TeleportRatingRefusedEvent>();
            await using var reader = refusals.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var teleporting = client.Teleport.ToRegionAsync(NeighborHandle, new Vector3(12, 34, 56), new Vector3(0, 1, 0), token);
                await grid.Simulator.ExpectAsync(MessageId.TeleportLocationRequest, token);
                grid.Simulator.Send(MessageId.TeleportFailed, 106, TeleportFailedBody(GridFixture.Agent, "No entry", alertName, extra), PacketFlags.Reliable);
                Assert.Equal(MaturityPreference.Adult, (await Assert.ThrowsAsync<RemoteTeleportException>(() => teleporting)).RefusedRating);
                var refused = await ExpectEventAsync<TeleportRatingRefusedEvent>(reader, _ => true);
                Assert.Equal(new TeleportRatingRefusedEvent(NeighborHandle, "Grown Isle", MaturityPreference.Adult, true), refused);
                Assert.True(client.Teleport.CanTryAgain);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ATeleportRefusedByAFullRegionCanBeRepeated()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var full = client.Subscribe<TeleportRegionFullEvent>();
            await using var fullReader = full.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.False(client.Teleport.CanTryAgain);
                await Assert.ThrowsAsync<InvalidOperationException>(() => client.Teleport.TryAgainAsync(token));

                var teleporting = client.Teleport.ToRegionAsync(NeighborHandle, new Vector3(12, 34, 56), new Vector3(0, 1, 0), token);
                var first = await grid.Simulator.ExpectAsync(MessageId.TeleportLocationRequest, token);
                grid.Simulator.Send(MessageId.TeleportFailed, 106, TeleportFailedBody(GridFixture.Agent, "No room", "FullRegionTryAgain"), PacketFlags.Reliable);
                Assert.True((await Assert.ThrowsAsync<RemoteTeleportException>(() => teleporting)).IsRegionFull);
                await ExpectEventAsync<TeleportRegionFullEvent>(fullReader, item => item.DestinationHandle == NeighborHandle);

                var again = client.Teleport.TryAgainAsync(token);
                var second = await grid.Simulator.ExpectAsync(MessageId.TeleportLocationRequest, token);
                Assert.Equal(first.Body, second.Body);
                Assert.Equal(1, client.Teleport.RequestCount);
                grid.Simulator.Send(MessageId.TeleportFailed, 107, TeleportFailedBody(GridFixture.Agent, "blocked_tport"), PacketFlags.Reliable);
                Assert.False((await Assert.ThrowsAsync<RemoteTeleportException>(() => again)).IsRegionFull);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LureFlagsDefaultToViaLureAndGodlikeUsesDisableCancel()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var lure = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                var normal = client.Teleport.ToLureAsync(lure, token);
                var normalRequest = await grid.Simulator.ExpectAsync(MessageId.TeleportLureRequest, token);
                Assert.Equal(TeleportFlags.ViaLure, BitConverter.ToUInt32(normalRequest.Body, 48));
                grid.Simulator.Send(MessageId.TeleportFailed, 105, TeleportFailedBody(GridFixture.Agent, "normal"), PacketFlags.Reliable);
                await Assert.ThrowsAsync<RemoteTeleportException>(() => normal);

                var godlike = client.Teleport.ToGodlikeLureAsync(lure, token);
                var godlikeRequest = await grid.Simulator.ExpectAsync(MessageId.TeleportLureRequest, token);
                Assert.Equal(TeleportFlags.ViaGodlikeLure | TeleportFlags.DisableCancel, BitConverter.ToUInt32(godlikeRequest.Body.AsSpan(48)));
                grid.Simulator.Send(MessageId.TeleportFailed, 106, TeleportFailedBody(GridFixture.Agent, "godlike"), PacketFlags.Reliable);
                await Assert.ThrowsAsync<RemoteTeleportException>(() => godlike);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MultiTargetLurePacksEveryRecipientInOneStartLure()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var first = Guid.NewGuid();
            var second = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Teleport.OfferAsync([first, second], "Come here", appendSlurl: false, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.StartLure, token);
                Assert.Equal(0, request.Body[32]);
                var textLength = request.Body[33];
                Assert.Equal("Come here", System.Text.Encoding.UTF8.GetString(request.Body, 34, textLength - 1));
                var countOffset = 34 + textLength;
                Assert.Equal(2, request.Body[countOffset]);
                Assert.Equal(first, new Guid(request.Body.AsSpan(countOffset + 1, 16), bigEndian: true));
                Assert.Equal(second, new Guid(request.Body.AsSpan(countOffset + 17, 16), bigEndian: true));
                await Assert.ThrowsAsync<ArgumentException>(() =>
                    client.Teleport.OfferAsync(Enumerable.Repeat(Guid.NewGuid(), 251).ToArray(), "too many", false, token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task NullLandmarkTeleportsHomeAndCompletesThroughTeleportLocal()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var target = new Vector3(20, 30, 40);
            try
            {
                await grid.ConnectAsync(client, token);
                var teleporting = client.Teleport.ToLandmarkAsync(Guid.Empty, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.TeleportLandmarkRequest, token);
                Assert.Equal(48, request.Body.Length);
                Assert.Equal(Guid.Empty, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));
                grid.Simulator.Send(MessageId.TeleportLocal, 105, LocalTeleportBody(GridFixture.Agent, target));
                var entered = await teleporting;
                Assert.Equal(GridFixture.RegionHandle, entered.RegionHandle);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LureTeleportSendsTheViewerBodyAndSurfacesFailure()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var lure = new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa");
                var luring = client.Teleport.ToLureAsync(lure, 0x8, token);
                var request = await grid.Simulator.ExpectAsync(MessageId.TeleportLureRequest, token);
                Assert.False((request.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(52, request.Body.Length);
                Assert.Equal(lure, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(0x8u, BitConverter.ToUInt32(request.Body, 48));
                grid.Simulator.Send(MessageId.TeleportFailed, 107, TeleportFailedBody(GridFixture.Agent, "no loot"), PacketFlags.Reliable);
                await Assert.ThrowsAsync<RemoteTeleportException>(() => luring);

            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task TeleportProgressAndScriptTeleportRequestsArePublished()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var progress = client.Subscribe<TeleportProgressEvent>();
                using var scripts = client.Subscribe<ScriptTeleportRequestedEvent>();
                await using var progressReader = progress.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var scriptReader = scripts.ReadAllAsync(token).GetAsyncEnumerator(token);

                var teleporting = client.Teleport.ToLandmarkAsync(Guid.NewGuid(), token);
                await grid.Simulator.ExpectAsync(MessageId.TeleportLandmarkRequest, token);

                grid.Simulator.Send(MessageId.TeleportProgress, 106, ProgressBody(GridFixture.Agent, 0x20, "contacting"), PacketFlags.Reliable);
                var stage = await ExpectEventAsync<TeleportProgressEvent>(progressReader, item => item.Message == "contacting");
                Assert.Equal(0x20u, stage.Flags);

                grid.Simulator.Send(MessageId.TeleportProgress, 107, ProgressBody(Guid.NewGuid(), 0x40, "other"), PacketFlags.Reliable);
                grid.Simulator.Send(MessageId.TeleportProgress, 110, ProgressBody(GridFixture.Agent, 0x80, "still-mine"), PacketFlags.Reliable);
                var own = await ExpectEventAsync<TeleportProgressEvent>(progressReader, item => item.Message == "still-mine");
                Assert.Equal(0x80u, own.Flags);
                grid.Simulator.Send(
                    MessageId.ScriptTeleportRequest,
                    108,
                    ScriptTeleportBody("object", "Sandbox Island", new Vector3(1, 2, 3), new Vector3(0, 0, 1), flags: null),
                    PacketFlags.Reliable);
                var offered = await ExpectEventAsync<ScriptTeleportRequestedEvent>(scriptReader, item => item.SimName == "Sandbox Island");
                Assert.Equal("object", offered.ObjectName);
                Assert.Equal(new Vector3(1, 2, 3), offered.Position);
                Assert.Equal(3u, offered.Flags);

                grid.Simulator.Send(MessageId.ScriptTeleportRequest, 109, ScriptTeleportBody("beacon", "Omidyar", Vector3.Zero, Vector3.UnitY, flags: 1u), PacketFlags.Reliable);
                var beacon = await ExpectEventAsync<ScriptTeleportRequestedEvent>(scriptReader, item => item.SimName == "Omidyar");
                Assert.Equal(1u, beacon.Flags);

                // An empty Options block keeps the viewer's show-map/focus-map defaults.
                grid.Simulator.Send(MessageId.ScriptTeleportRequest, 112, [.. ScriptTeleportBody("empty", "Empty Options", Vector3.Zero, Vector3.UnitZ, flags: null), 0], PacketFlags.Reliable);
                var empty = await ExpectEventAsync<ScriptTeleportRequestedEvent>(scriptReader, item => item.SimName == "Empty Options");
                Assert.Equal(3u, empty.Flags);

                grid.Simulator.Send(MessageId.TeleportFailed, 111, TeleportFailedBody(GridFixture.Agent, "done"), PacketFlags.Reliable);
                await Assert.ThrowsAsync<RemoteTeleportException>(() => teleporting);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] TeleportFailedBody(Guid agent, string reason, string? alertMessage = null, string? extraParameters = null)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            writer.Write(agent.ToByteArray(bigEndian: true));
            WriteTeleportString(writer, reason);
            if (alertMessage is null)
            {
                writer.Write((byte)0);
            }
            else
            {
                writer.Write((byte)1);
                WriteTeleportString(writer, alertMessage);
                WriteTeleportString(writer, extraParameters ?? string.Empty);
            }

            return stream.ToArray();
        }

        private static void WriteTeleportString(BinaryWriter writer, string value)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(value);
            writer.Write(checked((byte)(bytes.Length + 1)));
            writer.Write(bytes);
            writer.Write((byte)0);
        }

        private static byte[] ProgressBody(Guid agent, uint flags, string message)
        {
            var messageBytes = System.Text.Encoding.UTF8.GetBytes(message);
            var body = new byte[16 + 4 + 1 + messageBytes.Length + 1];
            agent.ToByteArray(bigEndian: true).CopyTo(body, 0);
            BitConverter.TryWriteBytes(body.AsSpan(16), flags);
            body[20] = checked((byte)(messageBytes.Length + 1));
            messageBytes.CopyTo(body, 21);
            body[21 + messageBytes.Length] = 0;
            return body;
        }

        private static byte[] ScriptTeleportBody(string objectName, string simName, Vector3 position, Vector3 lookAt, uint? flags)
        {
            var objectBytes = System.Text.Encoding.UTF8.GetBytes(objectName);
            var simBytes = System.Text.Encoding.UTF8.GetBytes(simName);
            var optionsSize = flags.HasValue ? 1 + 4 : 0;
            var body = new byte[1 + objectBytes.Length + 1 + 1 + simBytes.Length + 1 + 12 + 12 + optionsSize];
            var offset = 0;
            body[offset++] = checked((byte)(objectBytes.Length + 1));
            objectBytes.CopyTo(body, offset);
            offset += objectBytes.Length;
            body[offset++] = 0;
            body[offset++] = checked((byte)(simBytes.Length + 1));
            simBytes.CopyTo(body, offset);
            offset += simBytes.Length;
            body[offset++] = 0;
            BitConverter.TryWriteBytes(body.AsSpan(offset), position.X);
            BitConverter.TryWriteBytes(body.AsSpan(offset + 4), position.Y);
            BitConverter.TryWriteBytes(body.AsSpan(offset + 8), position.Z);
            offset += 12;
            BitConverter.TryWriteBytes(body.AsSpan(offset), lookAt.X);
            BitConverter.TryWriteBytes(body.AsSpan(offset + 4), lookAt.Y);
            BitConverter.TryWriteBytes(body.AsSpan(offset + 8), lookAt.Z);
            offset += 12;
            if (flags.HasValue == true)
            {
                body[offset++] = 1;
                BitConverter.TryWriteBytes(body.AsSpan(offset), flags.Value);
            }

            return body;
        }
    }
}
