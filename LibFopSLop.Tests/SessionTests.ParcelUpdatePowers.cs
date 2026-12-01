using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        // roles_constants.h: the powers the viewer's About Land panels check per field group.
        private const ulong GroupPowerLandSetSaleInfo = 1UL << 14;
        private const ulong GroupPowerLandFindPlaces = 1UL << 17;
        private const ulong GroupPowerLandChangeIdentity = 1UL << 18;
        private const ulong GroupPowerLandSetLandingPoint = 1UL << 19;
        private const ulong GroupPowerLandChangeMedia = 1UL << 20;
        private const ulong GroupPowerLandOptions = 1UL << 22;
        private const ulong GroupPowerLandManageAllowed = 1UL << 29;

        [Fact]
        public async Task ParcelUpdateGroupMemberNeedsThePerFieldPowers()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                var group = Guid.NewGuid();
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.AgentGroupDataUpdate, 160,
                    GroupPowersBody(group, GroupPowerLandOptions));
                await WaitForAsync(() => client.Groups.Memberships.Any(item => item.GroupId == group), token);

                var body = ParcelPropertiesBody(-10000, localId: 1234, ownerId: group, groupId: group,
                    isGroupOwned: true, status: 0, bitmap: new byte[512]);
                var parcel = await FetchParcelAsync(client, grid, body, 161, token);

                // GP_LAND_OPTIONS is enough for the Options tab, so one option flag may change.
                await ExpectParcelUpdateAcceptedAsync(client, grid, body, 162, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(
                        parcel with { ParcelFlags = parcel.ParcelFlags & ~(1u << 0) }, cancellationToken: token));

                await ExpectParcelUpdateRefusedAsync(client, grid, body, 163, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(parcel with { Name = "Renamed" },
                        cancellationToken: token));
                await ExpectParcelUpdateRefusedAsync(client, grid, body, 164, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(parcel with { LandingType = 2 },
                        cancellationToken: token));
                await ExpectParcelUpdateRefusedAsync(client, grid, body, 165, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(parcel with { SalePrice = 500 },
                        cancellationToken: token));
                await ExpectParcelUpdateRefusedAsync(client, grid, body, 166, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(parcel with { MediaDescription = "New media" },
                        cancellationToken: token));
                await ExpectParcelUpdateRefusedAsync(client, grid, body, 167, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(parcel with { Category = 3 },
                        cancellationToken: token));
                await ExpectParcelUpdateRefusedAsync(client, grid, body, 168, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(parcel with { PassPrice = 250 },
                        cancellationToken: token));
                await ExpectParcelUpdateRefusedAsync(client, grid, body, 169, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(parcel with { GroupId = Guid.NewGuid() },
                        cancellationToken: token));
                await ExpectParcelUpdateRefusedAsync(client, grid, body, 170, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(
                        parcel with { ParcelFlags = parcel.ParcelFlags | (1u << 9) }, cancellationToken: token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ParcelUpdateGroupMemberWithNarrowerPowersCanUseTheMatchingTabs()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                var group = Guid.NewGuid();
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.AgentGroupDataUpdate, 120, GroupPowersBody(group,
                    GroupPowerLandChangeIdentity | GroupPowerLandSetLandingPoint | GroupPowerLandChangeMedia
                    | GroupPowerLandFindPlaces | GroupPowerLandManageAllowed | GroupPowerLandSetSaleInfo));
                await WaitForAsync(() => client.Groups.Memberships.Any(item => item.GroupId == group), token);

                var body = ParcelPropertiesBody(-10000, localId: 1234, ownerId: group, groupId: group,
                    isGroupOwned: true, status: 0, allowAccess: 1, bitmap: new byte[512]);
                var parcel = await FetchParcelAsync(client, grid, body, 121, token);

                await ExpectParcelUpdateAcceptedAsync(client, grid, body, 122, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(parcel with { Name = "Identity edit" },
                        cancellationToken: token));
                await ExpectParcelUpdateAcceptedAsync(client, grid, body, 123, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(parcel with { LandingType = 1 },
                        cancellationToken: token));
                await ExpectParcelUpdateAcceptedAsync(client, grid, body, 124, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(parcel with { MediaDescription = "Media edit" },
                        cancellationToken: token));
                await ExpectParcelUpdateAcceptedAsync(client, grid, body, 125, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(parcel with { Category = 4 },
                        cancellationToken: token));
                await ExpectParcelUpdateAcceptedAsync(client, grid, body, 126, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(parcel with { PassPrice = 300 },
                        cancellationToken: token));
                await ExpectParcelUpdateAcceptedAsync(client, grid, body, 127, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(
                        parcel with { ParcelFlags = parcel.ParcelFlags | (1u << 9) }, cancellationToken: token));
                await ExpectParcelUpdateAcceptedAsync(client, grid, body, 128, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(parcel with { SalePrice = 750 },
                        cancellationToken: token));

                // The Options tab and the owner-only controls still need their own powers.
                await ExpectParcelUpdateRefusedAsync(client, grid, body, 129, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(
                        parcel with { ParcelFlags = parcel.ParcelFlags & ~(1u << 0) }, cancellationToken: token));
                await ExpectParcelUpdateRefusedAsync(client, grid, body, 130, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(
                        parcel with { ParcelFlags = parcel.ParcelFlags | (1u << 13) }, cancellationToken: token));
                await ExpectParcelUpdateRefusedAsync(client, grid, body, 131, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(parcel with { GroupId = Guid.NewGuid() },
                        cancellationToken: token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ParcelPropertiesUpdateSaleChangesNeedNoAuctionAndAResaleRegion()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;

            using (var grid = new NameGrid(GridFixture.Agent, "fixturebot"))
            {
                await using var client = grid.CreateClient(enableDisplayNames: false);
                try
                {
                    await grid.ConnectAsync(client, token);
                    var body = ParcelPropertiesBody(-10000, localId: 1234, ownerId: GridFixture.Agent, status: 0,
                        bitmap: new byte[512]);
                    var parcel = await FetchParcelAsync(client, grid, body, 140, token);
                    await ExpectParcelUpdateAcceptedAsync(client, grid, body, 141, token, () =>
                        client.Parcels.UpdateParcelPropertiesAsync(parcel with { SalePrice = 1000 },
                            cancellationToken: token));
                }
                finally
                {
                    grid.Simulator.ClosePeer();
                }
            }

            using (var grid = new NameGrid(GridFixture.Agent, "fixturebot"))
            {
                await using var client = grid.CreateClient(enableDisplayNames: false);
                try
                {
                    // REGION_FLAGS_BLOCK_LAND_RESELL disables the owner's For Sale controls.
                    await grid.ConnectAsync(client, token, regionFlags: 1u << 7);
                    var body = ParcelPropertiesBody(-10000, localId: 1234, ownerId: GridFixture.Agent, status: 0,
                        bitmap: new byte[512]);
                    var parcel = await FetchParcelAsync(client, grid, body, 142, token);
                    await ExpectParcelUpdateRefusedAsync(client, grid, body, 143, token, () =>
                        client.Parcels.UpdateParcelPropertiesAsync(parcel with { SalePrice = 1000 },
                            cancellationToken: token));
                }
                finally
                {
                    grid.Simulator.ClosePeer();
                }
            }
        }

        [Fact]
        public async Task ParcelPropertiesUpdateOwnerSaleNeedsNoActiveAuction()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var body = ParcelPropertiesBody(-10000, localId: 1234, ownerId: GridFixture.Agent, auctionId: 7,
                    status: 0, bitmap: new byte[512]);
                var parcel = await FetchParcelAsync(client, grid, body, 150, token);
                await ExpectParcelUpdateRefusedAsync(client, grid, body, 151, token, () =>
                    client.Parcels.UpdateParcelPropertiesAsync(parcel with { SalePrice = 1000 },
                        cancellationToken: token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static async Task<SimParcelProperties> FetchParcelAsync(SecondLifeClient client, NameGrid grid,
            byte[] body, uint sequence, CancellationToken token)
        {
            Assert.True(SimMessages.TryReadParcelProperties(body, out var parsed));
            Assert.Equal(1234, parsed.LocalId);
            var reading = client.Parcels.GetParcelByIdAsync(1234, cancellationToken: token);
            await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
            grid.Simulator.Send(MessageId.ParcelProperties, sequence, body);
            return await reading;
        }

        private static async Task ExpectParcelUpdateAcceptedAsync(SecondLifeClient client, NameGrid grid,
            byte[] body, uint sequence, CancellationToken token, Func<Task> update)
        {
            var updating = update();
            await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
            grid.Simulator.Send(MessageId.ParcelProperties, sequence, body);
            await updating;
            await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesUpdate, token);
        }

        private static async Task ExpectParcelUpdateRefusedAsync(SecondLifeClient client, NameGrid grid,
            byte[] body, uint sequence, CancellationToken token, Func<Task> update)
        {
            var updating = update();
            await grid.Simulator.ExpectAsync(MessageId.ParcelPropertiesRequestByID, token);
            grid.Simulator.Send(MessageId.ParcelProperties, sequence, body);
            var denied = await Assert.ThrowsAsync<ParcelException>(() => updating);
            Assert.Equal("ParcelPermissionRequired", denied.Code);
            Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ParcelPropertiesUpdate,
                TimeSpan.FromMilliseconds(200), token));
        }
    }
}
