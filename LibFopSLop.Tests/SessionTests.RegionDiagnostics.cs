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
        public async Task RegionInfoRequestReturnsTypedCoreAndOptionalBlocks()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<RegionInfoReceivedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var requesting = client.Diagnostics.GetRegionInfoAsync(token);
                var request = await grid.Simulator.ExpectAsync(MessageId.RequestRegionInfo, token);
                Assert.Equal(32, request.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                grid.Simulator.Send(MessageId.RegionInfo, 105, RegionInfoBody(withProduct: true, extended: true, withChatRanges: true, withCombat: true));
                var info = await requesting;
                Assert.Equal("Sandbox Island", info.SimName);
                Assert.Equal(42u, info.EstateId);
                Assert.Equal(0, info.SimAccess);
                Assert.Equal(20, info.MaxAgents);
                Assert.Equal(1.5f, info.WaterHeight);
                Assert.Equal(-100, info.PricePerMetre);
                Assert.True(info.UseEstateSun);
                Assert.Equal("Premium", info.ProductSku);
                Assert.Equal(120u, info.MaxAgents32);
                Assert.Equal(0x0000_0002_0000_0000UL, info.RegionFlagsExtended);
                Assert.Equal(
                    (10f, 20f, 30f, 1f, 2f, 3f, 0x2u),
                    (info.ChatWhisperRange, info.ChatNormalRange, info.ChatShoutRange, info.ChatWhisperOffset, info.ChatNormalOffset, info.ChatShoutOffset, info.ChatFlags));
                Assert.Equal((0x5u, (byte)0, 0.5f, 1.5f, 2.5f, 3.5f), (info.CombatFlags, info.OnDeath, info.DamageThrottle, info.RegenerationRate, info.InvulnerabilityTime, info.DamageLimit));
                Assert.Equal("Sandbox Island", (await ExpectEventAsync<RegionInfoReceivedEvent>(reader, item => item.Info.SimName == "Sandbox Island")).Info.SimName);
                var current = client.Regions.Current!;
                Assert.Equal(info.SimName, current.Name);
                Assert.Equal(info.RegionFlagsExtended ?? info.RegionFlags, current.Flags);
                Assert.Equal(info.SimAccess, current.SimAccess);
                Assert.Equal(info.WaterHeight, current.WaterHeight);
                Assert.Equal(info.BillableFactor, current.BillableFactor);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void CombatSettingsAreReadBehindAnEmptyChatBlock()
        {
            Assert.True(SimMessages.TryReadRegionInfo(RegionInfoBody(withProduct: true, extended: true, withCombat: true, emptyChatRanges: true), out var info));
            Assert.Null(info.ChatNormalRange);
            Assert.Equal((0x5u, (byte)0, 3.5f), (info.CombatFlags, info.OnDeath, info.DamageLimit));
        }

        [Fact]
        public async Task SimStatsAndWorldTimeAreObservedAndRetained()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                using var statsEvents = client.Subscribe<SimStatsReceivedEvent>();
                await using var statsReader = statsEvents.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.SimStats, 105, SimStatsBody(), PacketFlags.None);
                var stats = await ExpectEventAsync<SimStatsReceivedEvent>(statsReader, item => item.Stats.Stats.Count == 2);
                Assert.Equal(1024u, stats.Stats.RegionX);
                Assert.Equal(2048u, stats.Stats.RegionY);
                Assert.Equal(15000u, stats.Stats.ObjectCapacity);
                Assert.Equal(45f, stats.Stats.Stats[0]);
                Assert.Equal(7, stats.Stats.Pid);
                Assert.Equal(3UL, stats.Stats.RegionFlagsExtended);
                Assert.Equal(45f, client.Diagnostics.LastSimStats!.Stats[0]);
                Assert.Equal(3UL, client.Regions.Current!.Flags);
                Assert.Equal(15000u, client.Regions.Current.ObjectCapacity);

                using var timeEvents = client.Subscribe<WorldTimeReceivedEvent>();
                await using var timeReader = timeEvents.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.SimulatorViewerTimeMessage, 106, WorldTimeBody(), PacketFlags.None);
                var time = await ExpectEventAsync<WorldTimeReceivedEvent>(timeReader, _ => true);
                Assert.Equal(3600u, time.Time.SecPerDay);
                Assert.Equal(new Vector3(0, 0, 1), time.Time.SunDirection);
                Assert.Equal(1.25f, time.Time.SunPhase);
                Assert.Equal(3600u, client.Diagnostics.WorldTime!.SecPerDay);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SimStatsBlockFlyDropsAnAgentThatWasFlying()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            const uint FlyControl = 1u << 13;
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Movement.SetFlyingAsync(true, token);
                while (true)
                {
                    var update = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                    if ((BitConverter.ToUInt32(update.Body, 109) & FlyControl) != 0)
                    {
                        break;
                    }
                }

                grid.Simulator.Send(MessageId.SimStats, 106, SimStatsBody(extended: (1UL << 19) | 3UL), PacketFlags.None);
                while (true)
                {
                    var update = await grid.Simulator.ExpectAsync(MessageId.AgentUpdate, token);
                    if ((BitConverter.ToUInt32(update.Body, 109) & FlyControl) == 0)
                    {
                        break;
                    }
                }

                Assert.True((client.Regions.Current!.Flags & (1UL << 19)) != 0);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DiagnosticsRejectConcurrentRequestsAndMalformedBodies()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var first = client.Diagnostics.GetRegionInfoAsync(token);
                await grid.Simulator.ExpectAsync(MessageId.RequestRegionInfo, token);
                var busy = await Assert.ThrowsAsync<RegionDiagnosticsException>(() => client.Diagnostics.GetRegionInfoAsync(token));
                Assert.Equal("RegionInfoRequestInProgress", busy.Code);
                grid.Simulator.Send(MessageId.RegionInfo, 105, RegionInfoBody(withProduct: false, extended: false));
                var info = await first;
                Assert.Null(info.ProductSku);
                Assert.Null(info.RegionFlagsExtended);

                grid.Simulator.Send(MessageId.SimStats, 106, new byte[8], PacketFlags.None);
                grid.Simulator.Send(MessageId.SimulatorViewerTimeMessage, 107, new byte[8], PacketFlags.None);
                Assert.Null(client.Diagnostics.LastSimStats);
                Assert.Null(client.Diagnostics.WorldTime);
                Assert.False(SimMessages.TryReadSimWorldTime(WorldTimeBody()[..^1], out _));
                Assert.False(SimMessages.TryReadSimStats(SimStatsBody()[..6], 256, out _));
                // Truncated optional trailing blocks are tolerated because they are optional by template order.
                Assert.True(SimMessages.TryReadSimStats(SimStatsBody()[..^3], 256, out var partialStats));
                Assert.Null(partialStats.RegionFlagsExtended);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static byte[] RegionInfoBody(bool withProduct, bool extended, bool withChatRanges = false, bool withCombat = false, bool emptyChatRanges = false)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write(GridFixture.Session.ToByteArray(bigEndian: true));
            var name = Encoding.UTF8.GetBytes("Sandbox Island\0");
            writer.Write(checked((byte)name.Length));
            writer.Write(name);
            writer.Write(42u);
            writer.Write(1u);
            writer.Write(0x0000_0002u);
            writer.Write((byte)0);
            writer.Write((byte)20);
            writer.Write(10f);
            writer.Write(1f);
            writer.Write(1.5f);
            writer.Write(100f);
            writer.Write(-100f);
            writer.Write(-100);
            writer.Write(1000);
            writer.Write(2000);
            writer.Write((byte)1);
            writer.Write(12f);
            if (withProduct == true)
            {
                foreach (var text in new[] { "Premium", "Mainland" })
                {
                    var bytes = Encoding.UTF8.GetBytes(text + "\0");
                    writer.Write(checked((byte)bytes.Length));
                    writer.Write(bytes);
                }

                writer.Write(120u);
                writer.Write(130u);
                writer.Write(15000u);
            }

            if (extended == true)
            {
                writer.Write((byte)1);
                writer.Write(0x0000_0002_0000_0000UL);
            }

            if (withChatRanges == true)
            {
                writer.Write((byte)1);
                writer.Write(10f);
                writer.Write(20f);
                writer.Write(30f);
                writer.Write(1f);
                writer.Write(2f);
                writer.Write(3f);
                writer.Write(0x2u);
            }

            if (emptyChatRanges == true)
            {
                writer.Write((byte)0);
            }

            if (withCombat == true)
            {
                writer.Write((byte)1);
                writer.Write(0x5u);
                writer.Write((byte)0);
                writer.Write(0.5f);
                writer.Write(1.5f);
                writer.Write(2.5f);
                writer.Write(3.5f);
            }

            return stream.ToArray();
        }

        private static byte[] SimStatsBody(ulong extended = 3UL, uint objectCapacity = 15000u)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(1024u);
            writer.Write(2048u);
            writer.Write(0x2u);
            writer.Write(objectCapacity);
            writer.Write((byte)2);
            writer.Write(0u);
            writer.Write(45f);
            writer.Write(1u);
            writer.Write(30f);
            writer.Write(7);
            writer.Write((byte)1);
            writer.Write(extended);
            return stream.ToArray();
        }

        private static byte[] WorldTimeBody()
        {
            var body = new byte[8 + 4 + 4 + 12 + 4 + 12];
            BinaryPrimitives.WriteUInt64LittleEndian(body, 1_000_000);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), 3600);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(12), 86400);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(16), 0);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(20), 0);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(24), 1);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(28), 1.25f);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(32), 0);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(36), 0.5f);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(40), 0);
            return body;
        }
    }
}
