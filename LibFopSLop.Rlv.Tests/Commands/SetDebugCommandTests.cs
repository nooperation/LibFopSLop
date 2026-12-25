using LibFopSLop.Rlv.Tests.Mocking;

namespace LibFopSLop.Rlv.Tests.Commands
{
    public class SetDebugCommandTests : RestrictionsBase
    {

        #region @setdebug_<setting>:<value>=force
        [Fact]
        public async Task SetDebug_WritableSettingWithItsOwnSpelling()
        {
            _actionCallbacks
                .Setup(e => e.SetDebugAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(Task.FromResult(true));

            Assert.True(await _rlv.ProcessMessage("@setdebug_RenderResolutionDivisor:4=force", _sender.Id, _sender.Name));

            _actionCallbacks.Verify(e => e.SetDebugAsync("RenderResolutionDivisor", "4", It.IsAny<CancellationToken>()), Times.Once);
            _actionCallbacks.VerifyNoOtherCalls();
        }

        [Theory]
        [InlineData("@setdebug_unknownsetting:1=force")]
        [InlineData("@setdebug_aspectratio:1.5=force")]
        [InlineData("@setdebug_windlightuseatmosshaders:0=force")]
        [InlineData("@setdebug_restrainedlovenosetenv:1=force")]
        [InlineData("@setdebug_renderresolutiondivisor:-2=force")]
        [InlineData("@setdebug_renderresolutiondivisor:two=force")]
        [InlineData("@setdebug_avatarsex:maybe=force")]
        public async Task SetDebug_RefusedOutsideTheReferenceList(string command)
        {
            Assert.False(await _rlv.ProcessMessage(command, _sender.Id, _sender.Name));

            _actionCallbacks.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task SetDebug_AvatarSexIsKeptAndReadBack()
        {
            var replies = _actionCallbacks.RecordReplies();

            Assert.True(await _rlv.ProcessMessage("@setdebug_avatarsex:1=force", _sender.Id, _sender.Name));
            await _rlv.ProcessMessage("@getdebug_avatarsex=1234", _sender.Id, _sender.Name);

            Assert.Equal([(1234, "1")], replies);
            _queryCallbacks.Verify(e => e.TryGetDebugSettingValueAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task SetDebug_FailsWhenTheViewerCannotApplyIt()
        {
            _actionCallbacks
                .Setup(e => e.SetDebugAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(Task.FromResult(false));

            Assert.False(await _rlv.ProcessMessage("@setdebug_RenderResolutionDivisor:4=force", _sender.Id, _sender.Name));
        }

        [Fact]
        public async Task SetDebug_Invalid()
        {
            _actionCallbacks
                .Setup(e => e.SetDebugAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(Task.FromResult(true));

            // Act
            Assert.False(await _rlv.ProcessMessage($"@setdebug_:42=force", _sender.Id, _sender.Name));

            // Assert
            _actionCallbacks.VerifyNoOtherCalls();
        }
        #endregion
    }
}
