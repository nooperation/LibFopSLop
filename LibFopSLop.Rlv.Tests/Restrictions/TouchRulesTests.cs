namespace LibFopSLop.Rlv.Tests.Restrictions
{
    /// <summary>The reference's touch rules that cut across the individual touch restrictions.</summary>
    public class TouchRulesTests : RestrictionsBase
    {
        private static readonly Guid Linkset = new("00000000-0000-4000-8000-000000000001");
        private static readonly Guid OtherObject = new("22222222-2222-4222-8222-222222222222");
        private static readonly Guid Wearer = new("55555555-5555-4555-8555-555555555555");

        [Fact]
        public async Task TouchMe_OverridesEveryOtherTouchRestriction()
        {
            await _rlv.ProcessMessage("@touchall=n,fartouch:1=n,interact=n", OtherObject, "Other");
            await _rlv.ProcessMessage("@touchme=add", Linkset, "Linkset");

            Assert.True(_rlv.Permissions.CanTouch(RlvPermissionsService.TouchLocation.RezzedInWorld, Linkset, null, 20.0f));
            Assert.False(_rlv.Permissions.CanTouch(RlvPermissionsService.TouchLocation.RezzedInWorld, OtherObject, null, 0.5f));
        }

        [Fact]
        public async Task FarTouch_WithoutDistance_Uses1Point5Metres()
        {
            await _rlv.ProcessMessage("@fartouch=n", OtherObject, "Other");

            Assert.True(_rlv.Permissions.CanTouch(RlvPermissionsService.TouchLocation.RezzedInWorld, Linkset, null, 1.5f));
            Assert.False(_rlv.Permissions.CanTouch(RlvPermissionsService.TouchLocation.RezzedInWorld, Linkset, null, 1.6f));
        }

        [Fact]
        public async Task FarTouch_DoesNotApplyToOwnAttachmentsOrHuds()
        {
            await _rlv.ProcessMessage("@fartouch:1=n", OtherObject, "Other");

            Assert.True(_rlv.Permissions.CanTouch(RlvPermissionsService.TouchLocation.AttachedSelf, Linkset, null, 3.0f));
            Assert.True(_rlv.Permissions.CanTouch(RlvPermissionsService.TouchLocation.Hud, Linkset, null, 3.0f));
            Assert.False(_rlv.Permissions.CanTouch(RlvPermissionsService.TouchLocation.AttachedOther, Linkset, Wearer, 3.0f));
        }

        [Fact]
        public async Task TouchAttach_ExceptionByAttachmentOrWearer()
        {
            await _rlv.ProcessMessage("@touchattach=n", OtherObject, "Other");
            Assert.False(_rlv.Permissions.CanTouch(RlvPermissionsService.TouchLocation.AttachedOther, Linkset, Wearer, null));

            await _rlv.ProcessMessage($"@touchattach:{Wearer}=add", OtherObject, "Other");
            Assert.True(_rlv.Permissions.CanTouch(RlvPermissionsService.TouchLocation.AttachedOther, Linkset, Wearer, null));

            await _rlv.ProcessMessage($"@touchattach:{Wearer}=rem,touchattach:{Linkset}=add", OtherObject, "Other");
            Assert.True(_rlv.Permissions.CanTouch(RlvPermissionsService.TouchLocation.AttachedOther, Linkset, Wearer, null));
            Assert.True(_rlv.Permissions.CanTouch(RlvPermissionsService.TouchLocation.AttachedSelf, Linkset, null, null));
        }

        [Fact]
        public async Task TouchAttachOther_WithWearer_BlocksOnlyThatWearer()
        {
            await _rlv.ProcessMessage($"@touchattachother:{Wearer}=n", OtherObject, "Other");

            Assert.False(_rlv.Permissions.CanTouch(RlvPermissionsService.TouchLocation.AttachedOther, Linkset, Wearer, null));
            Assert.True(_rlv.Permissions.CanTouch(RlvPermissionsService.TouchLocation.AttachedOther, Linkset, OtherObject, null));
        }
    }
}
