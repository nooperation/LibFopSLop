using LibFopSLop.Client;

namespace LibFopSLop.Tests
{
    public sealed class PermissionDefaultsTests
    {
        [Fact]
        public void MasksFollowLLFloaterPerms()
        {
            var none = new PermissionDefaults(false, false, false, false, false);
            Assert.Equal(0x80000u, none.NextOwnerMask);
            Assert.Equal(0u, none.GroupMask);
            Assert.Equal(0u, none.EveryoneMask);

            var all = new PermissionDefaults(true, true, true, true, true);
            Assert.Equal(0x8E000u, all.NextOwnerMask);
            Assert.Equal(0x8C000u, all.GroupMask);
            Assert.Equal(0x8000u, all.EveryoneMask);
            Assert.Equal(new AssetUploadPermissions(0x8000, 0x8C000, 0x8E000), all.ToUploadPermissions());
        }

        [Fact]
        public void OfficialDefaultsMatchSettingsXml()
        {
            Assert.Equal(0x82000u, PermissionDefaults.Official(PermissionDefaultsCategory.Objects).NextOwnerMask);
            Assert.Equal(0x82000u, PermissionDefaults.Official(PermissionDefaultsCategory.Uploads).NextOwnerMask);
            Assert.Equal(0x82000u, PermissionDefaults.Official(PermissionDefaultsCategory.Scripts).NextOwnerMask);
            Assert.Equal(0x8E000u, PermissionDefaults.Official(PermissionDefaultsCategory.Notecards).NextOwnerMask);
            Assert.Equal(0x8E000u, PermissionDefaults.Official(PermissionDefaultsCategory.Gestures).NextOwnerMask);
            Assert.Equal(0x82000u, PermissionDefaults.Official(PermissionDefaultsCategory.Wearables).NextOwnerMask);
            Assert.Equal(0x86000u, PermissionDefaults.Official(PermissionDefaultsCategory.Settings).NextOwnerMask);
            Assert.Equal(0x86000u, PermissionDefaults.Official(PermissionDefaultsCategory.Materials).NextOwnerMask);
            Assert.Equal(ClientSession.DefaultWearableNextOwnerMask, PermissionDefaults.Official(PermissionDefaultsCategory.Wearables).NextOwnerMask);
            foreach (var category in Enum.GetValues<PermissionDefaultsCategory>())
            {
                Assert.Equal(0u, PermissionDefaults.Official(category).GroupMask);
                Assert.Equal(0u, PermissionDefaults.Official(category).EveryoneMask);
            }
        }

        [Fact]
        public void RowsRoundTripThroughJson()
        {
            var row = new PermissionDefaults(true, false, true, true, false);
            var json = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, PermissionDefaults> { ["Notecards"] = row });
            var back = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, PermissionDefaults>>(json);
            Assert.Equal(row, back!["Notecards"]);
        }
    }
}
