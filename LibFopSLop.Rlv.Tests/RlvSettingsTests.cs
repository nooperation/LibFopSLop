using LibFopSLop.Rlv.Tests.Mocking;

namespace LibFopSLop.Rlv.Tests
{
    /// <summary>The user's RLV settings (<see cref="RlvSettings"/>) and the reference behaviour each one switches.</summary>
    public class RlvSettingsTests : RestrictionsBase
    {
        private readonly RlvObject _other = new("Sender 2", new Guid("eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee"));

        private Task Send(string command, RlvObject? sender = null)
        {
            sender ??= _sender;
            return _rlv.ProcessMessage(command, sender.Id, sender.Name);
        }

        [Fact]
        public void DefaultsFollowTheReference()
        {
            var settings = new RlvSettings();

            Assert.True(settings.CanOoc);
            Assert.True(settings.ShowEllipsis);
            Assert.True(settings.SharedWear);
            Assert.True(settings.TemporaryAttachments);
            Assert.False(settings.ForbidGiveToRlv);
            Assert.False(settings.NoSetEnv);
        }

        [Fact]
        public async Task OocChatIsFilteredWhenTheSettingIsOff()
        {
            await Send("@sendchat=n");
            Assert.Equal("((brb))", _rlv.Chat.FilterOutgoing("((brb))", RlvChatVolume.Normal, 0).Text);

            _rlv.Settings.CanOoc = false;

            Assert.Equal("...", _rlv.Chat.FilterOutgoing("((brb))", RlvChatVolume.Normal, 0).Text);
        }

        [Fact]
        public async Task WithoutTheEllipsisBlockedChatIsDropped()
        {
            _rlv.Settings.ShowEllipsis = false;
            await Send("@sendchat=n,recvchat=n,recvemote=n");

            var outgoing = _rlv.Chat.FilterOutgoing("Hello there", RlvChatVolume.Normal, 0);
            Assert.False(outgoing.Send);
            Assert.Equal(string.Empty, _rlv.Chat.FilterIncoming("Hello there", Guid.NewGuid()));
            Assert.Equal(string.Empty, _rlv.Chat.FilterIncoming("/me waves", Guid.NewGuid()));
        }

        [Fact]
        public async Task NoSetEnvRefusesTheRestrictionAndGetDebugReportsIt()
        {
            var replies = _actionCallbacks.RecordReplies();
            _rlv.Settings.NoSetEnv = true;
            _rlv.Settings.ForbidGiveToRlv = true;

            Assert.False(await _rlv.ProcessMessage("@setenv=n", _sender.Id, _sender.Name));
            Assert.True(_rlv.Permissions.CanSetEnv());
            await Send("@getdebug_restrainedlovenosetenv=1234,getdebug_RestrainedLoveForbidGiveToRLV=1235");

            Assert.Equal([(1234, "1"), (1235, "1")], replies);
        }

        [Fact]
        public async Task SetEnvAndSetDebugForceAreRefusedWhileAnotherObjectHoldsTheLock()
        {
            _actionCallbacks.Setup(e => e.SetEnvAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(Task.FromResult(true));
            _actionCallbacks.Setup(e => e.SetDebugAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(Task.FromResult(true));
            await Send("@setenv=n,setdebug=n", _other);

            Assert.False(await _rlv.ProcessMessage("@setenv_daytime:0.5=force", _sender.Id, _sender.Name));
            Assert.False(await _rlv.ProcessMessage("@setdebug_renderresolutiondivisor:2=force", _sender.Id, _sender.Name));
            // The holder itself still may
            Assert.True(await _rlv.ProcessMessage("@setenv_daytime:0.5=force", _other.Id, _other.Name));
            Assert.True(await _rlv.ProcessMessage("@setdebug_renderresolutiondivisor:2=force", _other.Id, _other.Name));

            _actionCallbacks.Verify(e => e.SetEnvAsync("daytime", "0.5", It.IsAny<CancellationToken>()), Times.Once);
            _actionCallbacks.Verify(e => e.SetDebugAsync("RenderResolutionDivisor", "2", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task WithoutSharedWearObjectsNamingNoPointAreSkipped()
        {
            var root = new RlvSharedFolder(Guid.NewGuid(), "#RLV");
            var toys = root.AddChild(Guid.NewGuid(), "Toys");
            var pointless = toys.AddItem(Guid.NewGuid(), "Ball", false, null, null, null, null);
            var named = toys.AddItem(Guid.NewGuid(), "Bat (right hand)", false, null, null, null, null);
            var shirt = toys.AddItem(Guid.NewGuid(), "Shirt", false, null, null, null, null);
            shirt.WearableType = RlvWearableType.Shirt;
            var hat = toys.AddChild(Guid.NewGuid(), "Hat (skull)").AddItem(Guid.NewGuid(), "Hat", false, null, null, null, null);
            IReadOnlyList<AttachmentRequest>? attached = null;

            _queryCallbacks.Setup(e => e.TryGetInventoryMapAsync(default)).ReturnsAsync((true, new InventoryMap(root, [])));
            _actionCallbacks.Setup(e => e.AttachAsync(It.IsAny<IReadOnlyList<AttachmentRequest>>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask).Callback<IReadOnlyList<AttachmentRequest>, CancellationToken>((requests, _) => attached = requests);

            await Send("@attachall:toys=force");
            Assert.Contains(attached!, request => request.ItemId == pointless.Id && request.AttachmentPoint == RlvAttachmentPoint.Default);

            _rlv.Settings.SharedWear = false;
            await Send("@attachall:toys=force");

            // The ball names no point and neither does its folder; the bat, the shirt and the hat in "Hat (skull)" are worn
            Assert.Equal(new[] { named.Id, shirt.Id, hat.Id }.Order(), attached!.Select(request => request.ItemId).Order());
        }
    }
}
