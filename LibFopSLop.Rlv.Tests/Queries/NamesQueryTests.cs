using LibFopSLop.Rlv.Tests.Mocking;

namespace LibFopSLop.Rlv.Tests.Queries
{
    public class NamesQueryTests : RestrictionsBase
    {
        private static readonly Guid OtherObject = new("22222222-2222-4222-8222-222222222222");
        private static readonly Guid FolderId = new("99999999-0000-4000-8000-0000000000ff");

        private void SetupWorn()
        {
            var items = new[]
            {
                new RlvInventoryItem(new Guid("99999999-0000-4000-8000-000000000001"), "Collar", false, FolderId, RlvAttachmentPoint.Neck, new Guid("99999999-0000-4000-8000-000000000011"), null, null),
                new RlvInventoryItem(new Guid("99999999-0000-4000-8000-000000000002"), "Hat (nostrip)", false, FolderId, RlvAttachmentPoint.Skull, new Guid("99999999-0000-4000-8000-000000000012"), null, null),
                new RlvInventoryItem(new Guid("99999999-0000-4000-8000-000000000003"), "Hud", false, FolderId, RlvAttachmentPoint.HUDTopLeft, new Guid("99999999-0000-4000-8000-000000000013"), null, null),
                new RlvInventoryItem(new Guid("99999999-0000-4000-8000-000000000004"), "Shape", false, FolderId, null, null, RlvWearableType.Shape, null),
                new RlvInventoryItem(new Guid("99999999-0000-4000-8000-000000000005"), "Shirt", false, FolderId, null, null, RlvWearableType.Shirt, null),
                new RlvInventoryItem(new Guid("99999999-0000-4000-8000-000000000006"), "Pants", false, FolderId, null, null, RlvWearableType.Pants, null),
            };

            var inventoryMap = new InventoryMap(new RlvSharedFolder(new Guid("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"), "#RLV"), items);
            _queryCallbacks.Setup(e => e.TryGetInventoryMapAsync(default)).ReturnsAsync((true, inventoryMap));
        }

        private async Task<string> QueryAsync(string command)
        {
            var replies = _actionCallbacks.RecordReplies();
            await _rlv.ProcessMessage($"@{command}=1234", _sender.Id, _sender.Name);
            var reply = Assert.Single(replies);
            Assert.Equal(1234, reply.Channel);
            return reply.Text;
        }

        [Theory]
        [InlineData("getattachnames", "Skull,Top Left,Neck")]
        [InlineData("getattachnames:head", "Skull")]
        [InlineData("getattachnames:hud", "Top Left")]
        [InlineData("getattachnames:torso", "Neck")]
        [InlineData("getattachnames:legs", "")]
        [InlineData("getremattachnames", "Top Left,Neck")]
        public async Task AttachNames(string command, string expected)
        {
            SetupWorn();
            Assert.Equal(expected, await QueryAsync(command));
        }

        [Fact]
        public async Task RemAttachNames_LeaveOutLockedPoints()
        {
            SetupWorn();
            await _rlv.ProcessMessage("@remattach:neck=n", OtherObject, "Other");
            Assert.Equal("Top Left", await QueryAsync("getremattachnames"));
        }

        [Fact]
        public async Task AddAttachNames_LeaveOutLockedPoints()
        {
            SetupWorn();
            await _rlv.ProcessMessage("@addattach:skull=n", OtherObject, "Other");
            var names = (await QueryAsync("getaddattachnames:head")).Split(',');
            Assert.DoesNotContain("Skull", names);
            Assert.Contains("Chin", names);
            Assert.Equal(7, names.Length);
        }

        [Fact]
        public async Task LockedLayersAndPointsCanBeHiddenFromOtherObjects()
        {
            SetupWorn();
            await _rlv.ProcessMessage("@remattach:neck=n,remoutfit:shirt=n", OtherObject, "Other");
            Assert.Equal("1", await QueryAsync("getattach:neck"));
            Assert.Equal("00110000000010000", await QueryAsync("getoutfit"));

            _rlv.Settings.HideLockedAttachments = true;
            _rlv.Settings.HideLockedLayers = true;
            Assert.Equal("0", await QueryAsync("getattach:neck"));
            Assert.Equal("1", await QueryAsync("getattach:top left"));
            // An item force detach never takes off counts as locked
            Assert.Equal("0", await QueryAsync("getattach:skull"));
            // The shape cannot be taken off either, but body parts are never hidden
            Assert.Equal("00100000000010000", await QueryAsync("getoutfit"));

            // The object that holds the only lock is told the truth
            await _rlv.ProcessMessage("@clear", OtherObject, "Other");
            await _rlv.ProcessMessage("@remattach:neck=n,remoutfit:shirt=n", _sender.Id, _sender.Name);
            Assert.Equal("1", await QueryAsync("getattach:neck"));
            Assert.Equal("00110000000010000", await QueryAsync("getoutfit"));
        }

        [Fact]
        public async Task OutfitNames()
        {
            SetupWorn();
            Assert.Equal("shape,shirt,pants", await QueryAsync("getoutfitnames"));
            // Body parts are never removable
            Assert.Equal("shirt,pants", await QueryAsync("getremoutfitnames"));
        }

        [Fact]
        public async Task OutfitNames_LocksAreApplied()
        {
            SetupWorn();
            await _rlv.ProcessMessage("@remoutfit:shirt=n,addoutfit:pants=n,remoutfit:shape=n", OtherObject, "Other");

            Assert.Equal("pants", await QueryAsync("getremoutfitnames"));
            var addable = (await QueryAsync("getaddoutfitnames")).Split(',');
            Assert.DoesNotContain("pants", addable);
            // A locked body part leaves nothing to wear on its layer; a locked shirt can still be worn over
            Assert.DoesNotContain("shape", addable);
            Assert.Contains("shirt", addable);
            Assert.Contains("skin", addable);
        }

        [Fact]
        public async Task HeightOffset_HundredthsOfAMetreWithTwoDecimals()
        {
            _queryCallbacks.Setup(e => e.TryGetHeightOffsetAsync(default)).ReturnsAsync((true, -0.0525));
            Assert.Equal("-5.25", await QueryAsync("getheightoffset"));
        }

        [Theory]
        [InlineData("getcommand:sitg", "sitground")]
        [InlineData("getcommand:sitground;force", "sitground")]
        [InlineData("getcommand:sitground;add", "")]
        // A comma would split the line into commands, so a script picks another separator
        [InlineData("getcommand:attachnames;reply;/", "getaddattachnames/getattachnames/getremattachnames")]
        [InlineData("getcommand:getdebug_avatar;reply", "getdebug_avatarsex")]
        [InlineData("getcommand:setenv_daytime;force", "setenv_daytime")]
        [InlineData("getcommand:tplocal", "tplocal")]
        public async Task GetCommand(string command, string expected)
        {
            Assert.Equal(expected, await QueryAsync(command));
        }

        [Fact]
        public async Task GetCommand_FlyIsListedOnceAndUnknownKindFails()
        {
            Assert.Equal("fly", await QueryAsync("getcommand:fly"));
            Assert.False(await _rlv.ProcessMessage("@getcommand:fly;other=1234", _sender.Id, _sender.Name));
        }
    }
}
