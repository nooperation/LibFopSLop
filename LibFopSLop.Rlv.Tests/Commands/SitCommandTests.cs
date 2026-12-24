using LibFopSLop.Rlv.Tests.Mocking;

namespace LibFopSLop.Rlv.Tests.Commands
{
    public class SitCommandTests : RestrictionsBase
    {
        #region @sit:<uuid>=force
        private void SetObjectExists(Guid objectId)
        {
            _queryCallbacks.Setup(e =>
                e.ObjectExistsAsync(objectId, default)
            ).ReturnsAsync(true);
        }

        private void SetIsSitting(bool isCurrentlySitting)
        {
            _queryCallbacks.Setup(e =>
                e.IsSittingAsync(default)
            ).ReturnsAsync(isCurrentlySitting);
        }


        [Fact]
        public async Task ForceSit_Default()
        {
            var objectId1 = new Guid("00000000-0000-4000-8000-000000000000");
            SetObjectExists(objectId1);
            SetIsSitting(false);

            _actionCallbacks
                .Setup(e => e.SitAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // Act
            await _rlv.ProcessMessage($"@sit:{objectId1}=force", _sender.Id, _sender.Name);

            // Assert
            _actionCallbacks.Verify(e =>
                e.SitAsync(objectId1, It.IsAny<CancellationToken>()),
                Times.Once);

            _actionCallbacks.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task ForceSit_RestrictedUnsit_WhileStanding()
        {
            var objectId1 = new Guid("00000000-0000-4000-8000-000000000000");
            SetObjectExists(objectId1);
            SetIsSitting(false);

            await _rlv.ProcessMessage("@unsit=n", _sender.Id, _sender.Name);

            _actionCallbacks
                .Setup(e => e.SitAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // Act
            await _rlv.ProcessMessage($"@sit:{objectId1}=force", _sender.Id, _sender.Name);

            // Assert
            _actionCallbacks.Verify(e =>
                e.SitAsync(objectId1, It.IsAny<CancellationToken>()),
                Times.Once);

            _actionCallbacks.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task ForceSit_RestrictedUnsit_WhileSeated()
        {
            var objectId1 = new Guid("00000000-0000-4000-8000-000000000000");
            SetObjectExists(objectId1);
            SetIsSitting(true);

            await _rlv.ProcessMessage("@unsit=n", _sender.Id, _sender.Name);

            _actionCallbacks
                .Setup(e => e.SitAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // Act
            Assert.False(await _rlv.ProcessMessage($"@sit:{objectId1}=force", _sender.Id, _sender.Name));

            // Assert
            _actionCallbacks.VerifyNoOtherCalls();
        }


        [Fact]
        public async Task ForceSit_RestrictedSit()
        {
            var objectId1 = new Guid("00000000-0000-4000-8000-000000000000");
            SetObjectExists(objectId1);
            SetIsSitting(true);

            await _rlv.ProcessMessage("@sit=n", _sender.Id, _sender.Name);

            _actionCallbacks
                .Setup(e => e.SitAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // Act
            Assert.False(await _rlv.ProcessMessage($"@sit:{objectId1}=force", _sender.Id, _sender.Name));

            // Assert
            _actionCallbacks.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task ForceSit_RestrictedStandTp()
        {
            var objectId1 = new Guid("00000000-0000-4000-8000-000000000000");
            SetObjectExists(objectId1);
            SetIsSitting(true);

            await _rlv.ProcessMessage("@standtp=n", _sender.Id, _sender.Name);

            _actionCallbacks
                .Setup(e => e.SitAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // Act
            Assert.False(await _rlv.ProcessMessage($"@sit:{objectId1}=force", _sender.Id, _sender.Name));

            // Assert
            _actionCallbacks.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task ForceSit_InvalidObject()
        {
            var objectId1 = new Guid("00000000-0000-4000-8000-000000000000");
            // SetupSitTarget(objectId1, true); <-- Don't setup sit target for this test

            _actionCallbacks
                .Setup(e => e.SitAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // Act
            Assert.False(await _rlv.ProcessMessage($"@sit:{objectId1}=force", _sender.Id, _sender.Name));

            // Assert
            _actionCallbacks.VerifyNoOtherCalls();
        }
        [Fact]
        public async Task ForceSit_IgnoresInteract()
        {
            var objectId1 = new Guid("00000000-0000-4000-8000-000000000000");
            SetObjectExists(objectId1);
            await _rlv.ProcessMessage("@interact=n", new Guid("22222222-2222-4222-8222-222222222222"), "Other");

            Assert.True(await _rlv.ProcessMessage($"@sit:{objectId1}=force", _sender.Id, _sender.Name));
            _actionCallbacks.Verify(e => e.SitAsync(objectId1, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task ForceSit_OwnSitRestriction_StillRefuses()
        {
            // Unlike the other force commands, @sit:<uuid>=force is checked against the issuer's own @sit too
            var objectId1 = new Guid("00000000-0000-4000-8000-000000000000");
            SetObjectExists(objectId1);
            await _rlv.ProcessMessage("@sit=n", _sender.Id, _sender.Name);

            Assert.False(await _rlv.ProcessMessage($"@sit:{objectId1}=force", _sender.Id, _sender.Name));
        }

        [Fact]
        public async Task ForceSit_NullKey_SitsOnTheGround()
        {
            Assert.True(await _rlv.ProcessMessage($"@sit:{Guid.Empty}=force", _sender.Id, _sender.Name));
            _actionCallbacks.Verify(e => e.SitGroundAsync(It.IsAny<CancellationToken>()), Times.Once);
        }

        #endregion
    }
}
