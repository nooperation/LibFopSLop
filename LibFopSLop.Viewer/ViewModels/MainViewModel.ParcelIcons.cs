using System;
using System.Collections.Generic;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One parcel property chip next to the location (LLPanelTopInfoBar / LLLocationInputCtrl parcel icons).</summary>
    public sealed record ParcelIconItem(string Label, string Explanation)
    {
        public string AutomationName => $"{Label}. {Explanation}";
    }

    /// <summary>
    /// The parcel property icons (llpaneltopinfobar.cpp:97-121,309-353, NavBarShowParcelProperties on by default): no
    /// voice, no fly, no push, no build, no scripts, damage with the health percentage, and avatars hidden from outside.
    /// Rebuilt only when the agent parcel, the region flags or the health change.
    /// </summary>
    public partial class MainViewModel
    {
        // llparcelflags.h
        private const uint ParcelAllowFly = 1u << 0;
        private const uint ParcelAllowOtherScripts = 1u << 1;
        private const uint ParcelAllowDamage = 1u << 5;
        private const uint ParcelCreateObjects = 1u << 6;
        private const uint ParcelRestrictPushObject = 1u << 21;
        private const uint ParcelAllowVoiceChat = 1u << 29;
        // llregionflags.h
        private const ulong RegionAllowDamage = 1UL << 0;
        private const ulong RegionSkipScripts = 1UL << 13;
        private const ulong RegionBlockFly = 1UL << 19;
        private const ulong RegionEstateSkipScripts = 1UL << 21;
        private const ulong RegionRestrictPushObject = 1UL << 22;
        private const ulong RegionAllowVoice = 1UL << 28;

        // notifications.xml texts for onParcelIconClick (llpaneltopinfobar.cpp:402-440).
        private const string NoVoiceText = "This area has voice chat disabled. You won't be able to hear anyone talking.";
        private const string NoFlyText = "This area has flying disabled. You can't fly here.";
        private const string PushRestrictedText = "This area does not allow pushing. You can't push others here unless you own the land.";
        private const string NoBuildText = "This area has building disabled. You can't build or rez objects here.";
        private const string ScriptsStoppedText = "An administrator has temporarily stopped scripts in this region.";
        private const string ScriptsNotRunningText = "This region is not running any scripts.";
        private const string NoOutsideScriptsText = "This land has outside scripts disabled. No scripts will work here except those belonging to the land owner.";
        private const string NotSafeText = "This land has damage enabled. You can be hurt here. If you die, you might be teleported to your home location, region telehub or parcel landing point.";
        private const string SeeAvatarsText = "This parcel hides avatars and text chat from another parcel. You can't see other residents outside the parcel, and those outside are not able to see you. Regular text chat on channel 0 is also blocked.";

        private ulong _agentRegionFlags;
        private int _parcelIconHealth = 100;
        private IReadOnlyList<ParcelIconItem> _parcelIcons = Array.Empty<ParcelIconItem>();

        /// <summary>The visible parcel property chips, in the official order.</summary>
        public IReadOnlyList<ParcelIconItem> ParcelIcons => _parcelIcons;

        public bool HasParcelIcons => _parcelIcons.Count > 0;

        /// <summary>Clicking a chip explains it (LLPanelTopInfoBar::onParcelIconClick).</summary>
        public void ExplainParcelIcon(ParcelIconItem icon)
        {
            AddSystemMessage(icon.Explanation, ChatMessageKind.Notice);
        }

        private void SetAgentRegionFlags(ulong flags)
        {
            if (_agentRegionFlags != flags)
            {
                _agentRegionFlags = flags;
                RefreshParcelIcons();
            }
        }

        private void SetParcelIconHealth(float health)
        {
            var percent = (int)health;
            if (percent != _parcelIconHealth)
            {
                _parcelIconHealth = percent;
                RefreshParcelIcons();
            }
        }

        private void RefreshParcelIcons()
        {
            var icons = BuildParcelIcons(CurrentParcel, _agentRegionFlags, _parcelIconHealth, IsConnected);
            if (SameParcelIcons(icons, _parcelIcons))
            {
                return;
            }

            _parcelIcons = icons;
            OnPropertyChanged(nameof(ParcelIcons));
            OnPropertyChanged(nameof(HasParcelIcons));
        }

        /// <summary>The LLViewerParcelMgr::allowAgent* tests (llviewerparcelmgr.cpp:703-759) as chips.</summary>
        internal static IReadOnlyList<ParcelIconItem> BuildParcelIcons(SimParcelProperties? parcel, ulong regionFlags, int health, bool connected)
        {
            if (connected == false || parcel is null)
            {
                return Array.Empty<ParcelIconItem>();
            }

            var flags = parcel.ParcelFlags;
            var icons = new List<ParcelIconItem>(4);
            if ((regionFlags & RegionAllowVoice) == 0 || (flags & ParcelAllowVoiceChat) == 0)
            {
                icons.Add(new ParcelIconItem("No voice", NoVoiceText));
            }

            if ((regionFlags & RegionBlockFly) != 0 || (flags & ParcelAllowFly) == 0)
            {
                icons.Add(new ParcelIconItem("No fly", NoFlyText));
            }

            if ((regionFlags & RegionRestrictPushObject) != 0 || (flags & ParcelRestrictPushObject) != 0)
            {
                icons.Add(new ParcelIconItem("No push", PushRestrictedText));
            }

            // "Anyone can build" only (allowAgentBuild(parcel)); the group/owner exceptions do not hide the icon.
            if ((flags & ParcelCreateObjects) == 0)
            {
                icons.Add(new ParcelIconItem("No build", NoBuildText));
            }

            var estateSkip = (regionFlags & RegionEstateSkipScripts) != 0;
            var regionSkip = (regionFlags & RegionSkipScripts) != 0;
            if (estateSkip || regionSkip || (flags & ParcelAllowOtherScripts) == 0)
            {
                icons.Add(new ParcelIconItem(
                    "No scripts",
                    estateSkip ? ScriptsStoppedText : regionSkip ? ScriptsNotRunningText : NoOutsideScriptsText));
            }

            if ((regionFlags & RegionAllowDamage) != 0 || (flags & ParcelAllowDamage) != 0)
            {
                icons.Add(new ParcelIconItem($"Damage {health}%", NotSafeText));
            }

            if (parcel.SeeAvs == false)
            {
                icons.Add(new ParcelIconItem("Avatars hidden", SeeAvatarsText));
            }

            return icons;
        }

        private static bool SameParcelIcons(IReadOnlyList<ParcelIconItem> left, IReadOnlyList<ParcelIconItem> right)
        {
            if (left.Count != right.Count)
            {
                return false;
            }

            for (var index = 0; index < left.Count; index++)
            {
                if (left[index] != right[index])
                {
                    return false;
                }
            }

            return true;
        }
    }
}
