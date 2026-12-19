using System;
using System.Linq;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Protocol.Wire;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ParcelIconTests
    {
        // PF_ALLOW_FLY | PF_ALLOW_OTHER_SCRIPTS | PF_CREATE_OBJECTS | PF_ALLOW_VOICE_CHAT: an open parcel.
        private const uint OpenParcel = (1u << 0) | (1u << 1) | (1u << 6) | (1u << 29);
        private const ulong VoiceRegion = 1UL << 28;

        [Fact]
        public void OpenParcelInAVoiceRegionShowsNothing()
        {
            Assert.Empty(MainViewModel.BuildParcelIcons(Parcel(OpenParcel), VoiceRegion, 100, connected: true));
            Assert.Empty(MainViewModel.BuildParcelIcons(null, VoiceRegion, 100, connected: true));
            Assert.Empty(MainViewModel.BuildParcelIcons(Parcel(0), 0, 100, connected: false));
        }

        [Fact]
        public void ClosedParcelShowsEveryRestrictionInTheOfficialOrder()
        {
            var parcel = Parcel((1u << 5) | (1u << 21)) with { SeeAvs = false };
            var labels = MainViewModel.BuildParcelIcons(parcel, 0, 73, connected: true).Select(icon => icon.Label).ToArray();
            Assert.Equal(["No voice", "No fly", "No push", "No build", "No scripts", "Damage 73%", "Avatars hidden"], labels);
        }

        [Fact]
        public void RegionFlagsOverrideAnOpenParcel()
        {
            // BLOCK_FLY, RESTRICT_PUSHOBJECT, ALLOW_DAMAGE and ESTATE_SKIP_SCRIPTS.
            var region = VoiceRegion | (1UL << 19) | (1UL << 22) | (1UL << 0) | (1UL << 21);
            var icons = MainViewModel.BuildParcelIcons(Parcel(OpenParcel), region, 100, connected: true);
            Assert.Equal(["No fly", "No push", "No scripts", "Damage 100%"], icons.Select(icon => icon.Label).ToArray());
            Assert.StartsWith("An administrator has temporarily stopped scripts", icons[2].Explanation);
        }

        [Fact]
        public void ScriptExplanationFollowsTheRegionState()
        {
            var regionSkip = MainViewModel.BuildParcelIcons(Parcel(OpenParcel), VoiceRegion | (1UL << 13), 100, connected: true);
            Assert.Equal("This region is not running any scripts.", Assert.Single(regionSkip).Explanation);
            var parcelOnly = MainViewModel.BuildParcelIcons(Parcel(OpenParcel & ~(1u << 1)), VoiceRegion, 100, connected: true);
            Assert.StartsWith("This land has outside scripts disabled.", Assert.Single(parcelOnly).Explanation);
        }

        private static SimParcelProperties Parcel(uint flags)
        {
            return new SimParcelProperties(
                0, 0, 1, Guid.Empty, false, Guid.Empty, 512, flags, 0, "Test", string.Empty, string.Empty, string.Empty,
                Guid.Empty, 0, 0f, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0f, 0, false, false, false, false, false, 0);
        }
    }
}
