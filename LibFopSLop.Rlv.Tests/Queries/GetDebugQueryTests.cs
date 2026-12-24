using LibFopSLop.Rlv.Tests.Mocking;

namespace LibFopSLop.Rlv.Tests.Queries
{
    public class GetDebugQueryTests : RestrictionsBase
    {
        #region @getdebug_<setting>=<channel_number>
        [Theory]
        [InlineData("RenderResolutionDivisor", "RenderResolutionDivisor")]
        [InlineData("aspectratio", "AspectRatio")]
        [InlineData("WINDLIGHTUSEATMOSSHADERS", "WindLightUseAtmosShaders")]
        [InlineData("avatarsex", "AvatarSex")]
        public async Task GetDebug_AskTheHostWithTheSettingsOwnSpelling(string settingName, string canonicalName)
        {
            var actual = _actionCallbacks.RecordReplies();

            _queryCallbacks.Setup(e =>
                e.TryGetDebugSettingValueAsync(canonicalName, It.IsAny<CancellationToken>())
            ).ReturnsAsync((true, "42"));

            Assert.True(await _rlv.ProcessMessage($"@getdebug_{settingName}=1234", _sender.Id, _sender.Name));
            Assert.Equal([(1234, "42")], actual);
        }

        [Fact]
        public async Task GetDebug_OtherSettingsAnswerEmpty()
        {
            var actual = _actionCallbacks.RecordReplies();

            Assert.True(await _rlv.ProcessMessage("@getdebug_renderfarclip=1234", _sender.Id, _sender.Name));

            Assert.Equal([(1234, "")], actual);
            _queryCallbacks.Verify(e => e.TryGetDebugSettingValueAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }
        #endregion

    }
}
