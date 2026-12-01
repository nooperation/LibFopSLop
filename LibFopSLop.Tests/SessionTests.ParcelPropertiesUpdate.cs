using System.Buffers.Binary;
using System.Text;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ParcelPropertiesUpdateFallsBackToUdpWhenTheCapabilityIsMissing()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var reading = client.Parcels.GetParcelByIdAsync(1234, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 220,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, status: 0, bitmap: new byte[512]));
                var parcel = await reading;

                var updating = client.Parcels.UpdateParcelPropertiesAsync(
                    parcel with { Name = "Edited parcel" }, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 221,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, status: 0, bitmap: new byte[512]));
                await updating;
                var update = await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesUpdate, token);
                Assert.True(update.Flags.HasFlag(PacketFlags.Reliable));
                Assert.True(update.Flags.HasFlag(PacketFlags.ZeroCoded));
                Assert.Equal(1234, BinaryPrimitives.ReadInt32LittleEndian(update.Body.AsSpan(32)));
                Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(update.Body.AsSpan(36)));
                Assert.Equal(parcel.ParcelFlags, BinaryPrimitives.ReadUInt32LittleEndian(update.Body.AsSpan(40)));
                Assert.Equal(14, update.Body[48]);
                Assert.Equal("Edited parcel", Encoding.UTF8.GetString(update.Body, 49, 13));

                // A parcel owned by someone else is refused before either transport is used.
                var denied = client.Parcels.UpdateParcelPropertiesAsync(
                    parcel with { OwnerId = Guid.NewGuid() }, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 222,
                    ParcelPropertiesBody(-10000, ownerId: Guid.NewGuid(), status: 0, bitmap: new byte[512]));
                Assert.Equal("ParcelPermissionRequired",
                    (await Assert.ThrowsAsync<ParcelException>(() => denied)).Code);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ParcelPropertiesUpdate,
                    TimeSpan.FromMilliseconds(200), token));

                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Parcels.UpdateParcelPropertiesAsync(parcel with { LocalId = 0 }, cancellationToken: token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ParcelPropertiesUpdatePostsTheLlsdBodyWhenTheCapabilityIsGranted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            XElement? posted = null;
            grid.ParcelPropertiesUpdateHandler = async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType?.MediaType);
                posted = XElement.Parse(await request.Content.ReadAsStringAsync(ct));
                return GridFixture.Ok("<llsd><map/></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var reading = client.Parcels.GetParcelByIdAsync(1234, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 223,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, status: 0, bitmap: new byte[512]));
                var parcel = await reading;

                var updating = client.Parcels.UpdateParcelPropertiesAsync(
                    parcel with { Name = "Capability parcel", Description = "LLSD edit" }, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
                grid.Simulator.Send(MessageId.ParcelProperties, 224,
                    ParcelPropertiesBody(-10000, ownerId: GridFixture.Agent, status: 0, bitmap: new byte[512]));
                await updating;

                Assert.NotNull(posted);
                var map = posted!.Element("map")!;
                Assert.Equal("AAAAAQ==", Entry(map, "flags").Value);
                Assert.Equal("1234", Entry(map, "local_id").Value);
                Assert.Equal("Capability parcel", Entry(map, "name").Value);
                Assert.Equal("LLSD edit", Entry(map, "description").Value);
                var parcelFlags = parcel.ParcelFlags;
                Assert.Equal(Convert.ToBase64String(new[]
                {
                    (byte)(parcelFlags >> 24), (byte)(parcelFlags >> 16), (byte)(parcelFlags >> 8), (byte)parcelFlags,
                }), Entry(map, "parcel_flags").Value);
                Assert.Equal(SimMessages.LegacyParcelMediaType, Entry(map, "media_type").Value);
                Assert.Equal("true", Entry(map, "see_avs").Value);
                Assert.Equal(3, Entry(map, "user_location").Elements("real").Count());
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ParcelPropertiesUpdate,
                    TimeSpan.FromMilliseconds(200), token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static XElement Entry(XElement map, string key)
        {
            return map.Elements("key").Single(element => element.Value == key).ElementsAfterSelf().First();
        }
    }
}
