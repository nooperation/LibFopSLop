using LibFopSLop.Rlv.Tests.Mocking;

namespace LibFopSLop.Rlv.Tests.Commands
{
    public class SetGroupCommandTests : RestrictionsBase
    {
        #region @setgroup:<uuid|group_name>[;<role>]=force

        [Fact]
        public async Task SetGroup_ByName()
        {
            _actionCallbacks
                .Setup(e => e.SetGroupAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
             .Returns(Task.CompletedTask);

            // Act
            await _rlv.ProcessMessage("@setgroup:Group Name=force", _sender.Id, _sender.Name);

            // Assert
            _actionCallbacks.Verify(e =>
                e.SetGroupAsync("group name", null, It.IsAny<CancellationToken>()),
                Times.Once);

            _actionCallbacks.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task SetGroup_ByNameAndRole()
        {
            _actionCallbacks
                .Setup(e => e.SetGroupAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
             .Returns(Task.CompletedTask);

            // Act
            await _rlv.ProcessMessage("@setgroup:Group Name;Admin Role=force", _sender.Id, _sender.Name);

            // Assert
            _actionCallbacks.Verify(e =>
                e.SetGroupAsync("group name", "admin role", It.IsAny<CancellationToken>()),
                Times.Once);

            _actionCallbacks.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task SetGroup_ById()
        {
            var objectId1 = new Guid("00000000-0000-4000-8000-000000000000");

            _actionCallbacks
                .Setup(e => e.SetGroupAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // Act
            await _rlv.ProcessMessage($"@setgroup:{objectId1}=force", _sender.Id, _sender.Name);

            // Assert
            _actionCallbacks.Verify(e =>
                e.SetGroupAsync(objectId1, null, It.IsAny<CancellationToken>()),
                Times.Once);

            _actionCallbacks.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task SetGroup_ByIdAndRole()
        {
            var objectId1 = new Guid("00000000-0000-4000-8000-000000000000");

            _actionCallbacks
                .Setup(e => e.SetGroupAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // Act
            await _rlv.ProcessMessage($"@setgroup:{objectId1};Admin Role=force", _sender.Id, _sender.Name);

            // Assert
            _actionCallbacks.Verify(e =>
                e.SetGroupAsync(objectId1, "admin role", It.IsAny<CancellationToken>()),
                Times.Once);

            _actionCallbacks.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task SetGroup_SetGroupFromAnotherObject_IsRefused()
        {
            await _rlv.ProcessMessage("@setgroup=n", new Guid("22222222-2222-4222-8222-222222222222"), "Other");

            Assert.False(await _rlv.ProcessMessage("@setgroup:Group Name=force", _sender.Id, _sender.Name));
            _actionCallbacks.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task SetGroup_OwnSetGroup_IsAllowed()
        {
            await _rlv.ProcessMessage("@setgroup=n", _sender.Id, _sender.Name);

            Assert.True(await _rlv.ProcessMessage("@setgroup:Group Name=force", _sender.Id, _sender.Name));
            _actionCallbacks.Verify(e => e.SetGroupAsync("group name", null, It.IsAny<CancellationToken>()), Times.Once);
        }

        #endregion
    }
}
