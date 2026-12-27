using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Protocol.Wire;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class RegionDetailsTests
    {
        private static SimRegionInfo Info(ulong flags) => new(
            "Ahern", 1, 1, (uint)flags, 21, 40, 1f, 2f, 20f, 4f, -4f, 1, 0, 0, false, 0f)
        {
            ProductName = "Mainland / Full Region",
            HardMaxAgents = 100,
            RegionFlagsExtended = flags,
        };

        [Fact]
        public void ReadOutsFollowTheOfficialFlagBits()
        {
            var details = new RegionDetailsViewModel(null!);
            details.ApplyRegionInfo(
                Info(RegionDetailsViewModel.BlockTerraformFlag | RegionDetailsViewModel.BlockFlyOverFlag | RegionDetailsViewModel.SkipScripts | RegionDetailsViewModel.AllowParcelChanges),
                "Second Life Server 2026.1",
                (256000UL << 32) | 256256UL);

            Assert.True(details.BlockTerraform);
            Assert.False(details.BlockFly);
            Assert.True(details.BlockFlyOver);
            Assert.True(details.DisableScripts);
            Assert.False(details.DisablePhysics);
            Assert.True(details.AllowLandResell);
            Assert.True(details.AllowJoinDivide);
            Assert.Equal("Ahern", details.RegionName);
            Assert.Equal("Mainland / Full Region", details.RegionType);
            Assert.Equal("Second Life Server 2026.1", details.Version);
            Assert.Equal("1000, 1001", details.GridPosition);
            Assert.Equal("Moderate", details.Maturity);
            Assert.Contains("(max 100)", details.AgentLimit);
            Assert.Equal("Purchased land in this region may be resold.", details.ResellableClause);
            Assert.Equal("Purchased land in this region may be joined or subdivided.", details.ChangeableClause);
        }

        [Fact]
        public void BlockedResaleAndFixedParcelsReadAsTheNegativeClauses()
        {
            var details = new RegionDetailsViewModel(null!);
            details.ApplyRegionInfo(Info(RegionDetailsViewModel.BlockLandResell), null, 0);

            Assert.False(details.AllowLandResell);
            Assert.Equal("Purchased land in this region may not be resold.", details.ResellableClause);
            Assert.Equal("Purchased land in this region may not be joined or subdivided.", details.ChangeableClause);
            Assert.Equal("-", details.Version);
            Assert.Equal("-", details.GridPosition);
        }

        [Fact]
        public void CombatSettingsAndChatDistancesAreShown()
        {
            var details = new RegionDetailsViewModel(null!);
            details.ApplyRegionInfo(Info(RegionDetailsViewModel.AllowDamage) with
            {
                CombatFlags = 0x6,
                OnDeath = 3,
                DamageThrottle = 0,
                DamageLimit = 25,
                RegenerationRate = 1,
                InvulnerabilityTime = 5,
                ChatWhisperRange = 10,
                ChatNormalRange = 20,
                ChatShoutRange = 100,
            }, null, 0);

            Assert.True(details.HasCombatSettings);
            Assert.Equal("Combat is enabled", details.CombatStatus);
            Assert.Equal((true, false, true), (details.RestrictCombatLog, details.AllowDamageAdjust, details.RestoreHealth));
            Assert.Equal(("No Action", "No limit", "25 a hit", "1 a second", "5 seconds"), (details.OnDeath, details.DamageThrottle, details.DamageLimit, details.HealthRegeneration, details.InvulnerabilityTime));
            Assert.Equal("whisper 10 m, say 20 m, shout 100 m", details.ChatRanges);
        }

        [Fact]
        public void ARegionThatTellsNoCombatSettingsHasNone()
        {
            var details = new RegionDetailsViewModel(null!);
            details.ApplyRegionInfo(Info(0), null, 0);

            Assert.False(details.HasCombatSettings);
            Assert.Equal(("Combat is disabled", "-", "-", "-"), (details.CombatStatus, details.OnDeath, details.DamageLimit, details.ChatRanges));
        }

        [Fact]
        public void TerrainShowsTheDetailTexturesAndPerCornerRanges()
        {
            var ids = Enumerable.Range(1, 8).Select(index => new Guid(index, 0, 0, new byte[8])).ToArray();
            var handshake = new SimRegionHandshake(0, 21, "Ahern", Guid.Empty, false, 20f, 1f, Guid.Empty)
            {
                TerrainTextureIds = ids,
                TerrainHeightStarts = [10f, 11f, 12f, 13f],
                TerrainHeightRanges = [50f, 51f, 52f, 53f],
            };
            var (textures, ranges) = RegionDetailsViewModel.BuildTerrain(handshake);

            Assert.Equal(ids[4..], textures.Select(texture => texture.TextureId));
            Assert.Equal("1 (Low)", textures[0].Label);
            Assert.Equal("4 (High)", textures[3].Label);
            Assert.Equal(["Southwest", "Northwest", "Southeast", "Northeast"], ranges.Select(range => range.Name));
            Assert.Equal(12f.ToString("0.0"), ranges[2].Low);
            Assert.Equal(52f.ToString("0.0"), ranges[2].High);
        }

        [Fact]
        public void CovenantTimestampZeroReadsNever()
        {
            Assert.Equal("There is no Covenant provided for this Estate.", RegionDetailsViewModel.NoCovenantText(Guid.Empty));
            Assert.Contains("sold by the Estate owner", RegionDetailsViewModel.NoCovenantText(Guid.NewGuid()));
            Assert.Equal("Last Modified: never", RegionDetailsViewModel.FormatCovenantModified(0));
            Assert.StartsWith("Last Modified: ", RegionDetailsViewModel.FormatCovenantModified(1_700_000_000));
            Assert.Contains("2023", RegionDetailsViewModel.FormatCovenantModified(1_700_000_000));
        }
    }
}
