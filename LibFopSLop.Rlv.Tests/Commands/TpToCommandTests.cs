using LibFopSLop.Rlv.Tests.Mocking;

namespace LibFopSLop.Rlv.Tests.Commands
{
    public class TpToCommandTests : RestrictionsBase
    {
        #region @tpto:<region_name>/<X_local>/<Y_local>/<Z_local>[;lookat]=force

        [Fact]
        public async Task TpTo_Default()
        {
            _actionCallbacks
                .Setup(e => e.TpToAsync(It.IsAny<float>(), It.IsAny<float>(), It.IsAny<float>(), It.IsAny<string?>(), It.IsAny<float?>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // Act
            await _rlv.ProcessMessage("@tpto:1.5/2.5/3.5=force", _sender.Id, _sender.Name);

            // Assert
            _actionCallbacks.Verify(e =>
                e.TpToAsync(1.5f, 2.5f, 3.5f, null, null, It.IsAny<CancellationToken>()),
                Times.Once);

            _actionCallbacks.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task TpTo_WithRegion()
        {
            _actionCallbacks
                .Setup(e => e.TpToAsync(It.IsAny<float>(), It.IsAny<float>(), It.IsAny<float>(), It.IsAny<string?>(), It.IsAny<float?>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // Act
            await _rlv.ProcessMessage("@tpto:Region Name/1.5/2.5/3.5=force", _sender.Id, _sender.Name);

            // Assert
            _actionCallbacks.Verify(e =>
                e.TpToAsync(1.5f, 2.5f, 3.5f, "region name", null, It.IsAny<CancellationToken>()),
                Times.Once);

            _actionCallbacks.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task TpTo_WithRegionAndLookAt()
        {
            _actionCallbacks
                .Setup(e => e.TpToAsync(It.IsAny<float>(), It.IsAny<float>(), It.IsAny<float>(), It.IsAny<string?>(), It.IsAny<float?>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // Act
            await _rlv.ProcessMessage("@tpto:Region Name/1.5/2.5/3.5;3.1415=force", _sender.Id, _sender.Name);

            // Assert
            _actionCallbacks.Verify(e =>
                e.TpToAsync(1.5f, 2.5f, 3.5f, "region name", 3.1415f, It.IsAny<CancellationToken>()),
                Times.Once);

            _actionCallbacks.VerifyNoOtherCalls();
        }

        private static readonly Guid OtherObject = new("22222222-2222-4222-8222-222222222222");

        private void SetupTeleport()
        {
            _actionCallbacks
                .Setup(e => e.TpToAsync(It.IsAny<float>(), It.IsAny<float>(), It.IsAny<float>(), It.IsAny<string?>(), It.IsAny<float?>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
        }

        private void SetupPosition(double x, double y, double z)
        {
            _queryCallbacks.Setup(e => e.TryGetGlobalPositionAsync(default)).ReturnsAsync((true, x, y, z));
        }

        [Fact]
        public async Task TpTo_UnsitFromAnotherObject_WhileSeated_IsRefused()
        {
            await _rlv.ProcessMessage("@unsit=n", OtherObject, "Other");
            _queryCallbacks.Setup(e => e.IsSittingAsync(default)).ReturnsAsync(true);
            SetupTeleport();

            Assert.False(await _rlv.ProcessMessage("@tpto:1.5/2.5/3.5=force", _sender.Id, _sender.Name));
            _actionCallbacks.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task TpTo_UnsitWhileStanding_IsAllowed()
        {
            await _rlv.ProcessMessage("@unsit=n", OtherObject, "Other");
            SetupTeleport();

            Assert.True(await _rlv.ProcessMessage("@tpto:1.5/2.5/3.5=force", _sender.Id, _sender.Name));
            _actionCallbacks.Verify(e => e.TpToAsync(1.5f, 2.5f, 3.5f, null, null, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task TpTo_OwnUnsitWhileSeated_IsAllowed()
        {
            await _rlv.ProcessMessage("@unsit=n", _sender.Id, _sender.Name);
            _queryCallbacks.Setup(e => e.IsSittingAsync(default)).ReturnsAsync(true);
            SetupTeleport();

            Assert.True(await _rlv.ProcessMessage("@tpto:1.5/2.5/3.5=force", _sender.Id, _sender.Name));
        }

        [Fact]
        public async Task TpTo_TpLocFromAnotherObject_IsRefused()
        {
            await _rlv.ProcessMessage("@tploc=n", OtherObject, "Other");
            SetupTeleport();

            Assert.False(await _rlv.ProcessMessage("@tpto:1.5/2.5/3.5=force", _sender.Id, _sender.Name));
            Assert.False(await _rlv.ProcessMessage("@tpto:Region Name/1.5/2.5/3.5=force", _sender.Id, _sender.Name));
            _actionCallbacks.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task TpTo_OwnTpLoc_IsAllowed()
        {
            // A collar holding @tploc=n can still teleport its own wearer
            await _rlv.ProcessMessage("@tploc=n", _sender.Id, _sender.Name);
            SetupTeleport();

            Assert.True(await _rlv.ProcessMessage("@tpto:1.5/2.5/3.5=force", _sender.Id, _sender.Name));
            Assert.True(await _rlv.ProcessMessage("@tpto:Region Name/1.5/2.5/3.5=force", _sender.Id, _sender.Name));
        }

        [Fact]
        public async Task TpTo_LocalDestination_IgnoresTpLoc()
        {
            await _rlv.ProcessMessage("@tploc=n", OtherObject, "Other");
            SetupPosition(256000.0, 256000.0, 20.0);
            SetupTeleport();

            Assert.True(await _rlv.ProcessMessage("@tpto:256100/256000/20=force", _sender.Id, _sender.Name));
        }

        [Fact]
        public async Task TpTo_LocalDestination_LimitedByTpLocal()
        {
            await _rlv.ProcessMessage("@tplocal:5=n", OtherObject, "Other");
            SetupPosition(256000.0, 256000.0, 20.0);
            SetupTeleport();

            Assert.False(await _rlv.ProcessMessage("@tpto:256000/256000/30=force", _sender.Id, _sender.Name));
            Assert.True(await _rlv.ProcessMessage("@tpto:256003/256000/20=force", _sender.Id, _sender.Name));
        }

        [Fact]
        public async Task TpTo_LocalDestination_LimitedBySitTp()
        {
            await _rlv.ProcessMessage("@sittp=n", OtherObject, "Other");
            SetupPosition(256000.0, 256000.0, 20.0);
            SetupTeleport();

            Assert.False(await _rlv.ProcessMessage("@tpto:256002/256000/20=force", _sender.Id, _sender.Name));
            Assert.True(await _rlv.ProcessMessage("@tpto:256001/256000/20=force", _sender.Id, _sender.Name));
        }

        [Fact]
        public async Task TpTo_FarDestination_IsLocationTeleport()
        {
            await _rlv.ProcessMessage("@tplocal:5=n", OtherObject, "Other");
            SetupPosition(256000.0, 256000.0, 20.0);
            SetupTeleport();

            // Over 256 m on the ground plane, so @tplocal does not apply and @tploc would
            Assert.True(await _rlv.ProcessMessage("@tpto:256300/256000/20=force", _sender.Id, _sender.Name));
            await _rlv.ProcessMessage("@tploc=n", OtherObject, "Other");
            Assert.False(await _rlv.ProcessMessage("@tpto:256300/256000/20=force", _sender.Id, _sender.Name));
        }

        [Fact]
        public async Task TpTo_RegionNearby_FollowsTheLocalRules()
        {
            await _rlv.ProcessMessage("@tploc=n", OtherObject, "Other");
            await _rlv.ProcessMessage("@tplocal:5=n", OtherObject, "Other");
            SetupPosition(256000.0, 256000.0, 20.0);
            _queryCallbacks.Setup(e => e.TryGetRegionOriginAsync("here", default)).ReturnsAsync((true, 256000.0, 256000.0));
            _queryCallbacks.Setup(e => e.TryGetRegionOriginAsync("next door", default)).ReturnsAsync((true, 256256.0, 256000.0));
            SetupTeleport();

            // Options arrive lowercased; region lookups ignore case
            // In the same region: a local teleport, so @tploc does not apply and @tplocal does
            Assert.True(await _rlv.ProcessMessage("@tpto:Here/3/0/20=force", _sender.Id, _sender.Name));
            Assert.False(await _rlv.ProcessMessage("@tpto:Here/10/0/20=force", _sender.Id, _sender.Name));
            // 256 m or more away on the ground plane: a location teleport, refused under @tploc
            Assert.False(await _rlv.ProcessMessage("@tpto:Next Door/0/0/20=force", _sender.Id, _sender.Name));
            // A region the host cannot find is a location teleport
            Assert.False(await _rlv.ProcessMessage("@tpto:Elsewhere/3/0/20=force", _sender.Id, _sender.Name));
        }

        #endregion
    }
}
