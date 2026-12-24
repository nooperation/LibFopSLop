using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.RegularExpressions;

namespace LibFopSLop.Rlv
{
    public static class RlvCommon
    {
        internal static readonly ImmutableDictionary<string, RlvWearableType> RlvWearableTypeMap = new Dictionary<string, RlvWearableType>()
        {
            {"gloves", RlvWearableType.Gloves},
            {"jacket", RlvWearableType.Jacket},
            {"pants", RlvWearableType.Pants},
            {"shirt", RlvWearableType.Shirt},
            {"shoes", RlvWearableType.Shoes},
            {"skirt", RlvWearableType.Skirt},
            {"socks", RlvWearableType.Socks},
            {"underpants", RlvWearableType.Underpants},
            {"undershirt", RlvWearableType.Undershirt},
            {"skin", RlvWearableType.Skin},
            {"eyes", RlvWearableType.Eyes},
            {"hair", RlvWearableType.Hair},
            {"shape", RlvWearableType.Shape},
            {"alpha", RlvWearableType.Alpha},
            {"tattoo", RlvWearableType.Tattoo},
            {"physics", RlvWearableType.Physics },
            {"universal", RlvWearableType.Universal},
        }.ToImmutableDictionary(StringComparer.OrdinalIgnoreCase);

        internal static readonly ImmutableDictionary<string, RlvAttachmentPoint> RlvAttachmentPointMap = new Dictionary<string, RlvAttachmentPoint>()
        {
            {"None", RlvAttachmentPoint.Default},
            {"Chest", RlvAttachmentPoint.Chest},
            {"Skull", RlvAttachmentPoint.Skull},
            {"Left Shoulder", RlvAttachmentPoint.LeftShoulder},
            {"Right Shoulder", RlvAttachmentPoint.RightShoulder},
            {"Left Hand", RlvAttachmentPoint.LeftHand},
            {"Right Hand", RlvAttachmentPoint.RightHand},
            {"Left Foot", RlvAttachmentPoint.LeftFoot},
            {"Right Foot", RlvAttachmentPoint.RightFoot},
            {"Spine", RlvAttachmentPoint.Spine},
            {"Pelvis", RlvAttachmentPoint.Pelvis},
            {"Mouth", RlvAttachmentPoint.Mouth},
            {"Chin", RlvAttachmentPoint.Chin},
            {"Left Ear", RlvAttachmentPoint.LeftEar},
            {"Right Ear", RlvAttachmentPoint.RightEar},
            {"Left Eyeball", RlvAttachmentPoint.LeftEyeball},
            {"Right Eyeball", RlvAttachmentPoint.RightEyeball},
            {"Nose", RlvAttachmentPoint.Nose},
            {"R Upper Arm", RlvAttachmentPoint.RightUpperArm},
            {"R Forearm", RlvAttachmentPoint.RightForearm},
            {"L Upper Arm", RlvAttachmentPoint.LeftUpperArm},
            {"L Forearm", RlvAttachmentPoint.LeftForearm},
            {"Right Hip", RlvAttachmentPoint.RightHip},
            {"R Upper Leg", RlvAttachmentPoint.RightUpperLeg},
            {"R Lower Leg", RlvAttachmentPoint.RightLowerLeg},
            {"Left Hip", RlvAttachmentPoint.LeftHip},
            {"L Upper Leg", RlvAttachmentPoint.LeftUpperLeg},
            {"L Lower Leg", RlvAttachmentPoint.LeftLowerLeg},
            {"Stomach", RlvAttachmentPoint.Stomach},
            {"Left Pec", RlvAttachmentPoint.LeftPec},
            {"Right Pec", RlvAttachmentPoint.RightPec},
            {"Center 2", RlvAttachmentPoint.HUDCenter2},
            {"Top Right", RlvAttachmentPoint.HUDTopRight},
            {"Top", RlvAttachmentPoint.HUDTop},
            {"Top Left", RlvAttachmentPoint.HUDTopLeft},
            {"Center", RlvAttachmentPoint.HUDCenter},
            {"Bottom Left", RlvAttachmentPoint.HUDBottomLeft},
            {"Bottom", RlvAttachmentPoint.HUDBottom},
            {"Bottom Right", RlvAttachmentPoint.HUDBottomRight},
            {"Neck", RlvAttachmentPoint.Neck},
            {"Root", RlvAttachmentPoint.AvatarCenter}, // RLV hack, "root" is "avatar center"
            {"Avatar Center", RlvAttachmentPoint.AvatarCenter},
            {"Left Ring Finger", RlvAttachmentPoint.LeftHandRing},
            {"Right Ring Finger", RlvAttachmentPoint.RightHandRing},
            {"Tail Base", RlvAttachmentPoint.TailBase},
            {"Tail Tip", RlvAttachmentPoint.TailTip},
            {"Left Wing", RlvAttachmentPoint.LeftWing},
            {"Right Wing", RlvAttachmentPoint.RightWing},
            {"Jaw", RlvAttachmentPoint.Jaw},
            {"Alt Left Ear", RlvAttachmentPoint.AltLeftEar},
            {"Alt Right Ear", RlvAttachmentPoint.AltRightEar},
            {"Alt Left Eye", RlvAttachmentPoint.AltLeftEye},
            {"Alt Right Eye", RlvAttachmentPoint.AltRightEye},
            {"Tongue", RlvAttachmentPoint.Tongue},
            {"Groin", RlvAttachmentPoint.Groin},
            {"Left Hind Foot", RlvAttachmentPoint.LeftHindFoot},
            {"Right Hind Foot", RlvAttachmentPoint.RightHindFoot},
        }.ToImmutableDictionary(StringComparer.OrdinalIgnoreCase);

        internal static readonly ImmutableDictionary<RlvAttachmentPoint, string> RlvAttachmentPointToNameMap = RlvAttachmentPointMap
            .Where(n => n.Key != "Root") // Skip rlv hack otherwise we have duplicate keys for AvatarCenter
            .ToImmutableDictionary(k => k.Value, v => v.Key);

        /// <summary>The RLV name of an attachment point (for example <c>Left Hand</c>), or null for an unknown one.</summary>
        public static string? GetAttachmentPointName(RlvAttachmentPoint attachmentPoint)
        {
            return RlvAttachmentPointToNameMap.TryGetValue(attachmentPoint, out var name) ? name : null;
        }

        /// <summary>The attachment group names <c>@getattachnames</c> and its relatives take.</summary>
        internal static readonly ImmutableArray<string> AttachGroupNames = ["head", "torso", "arms", "legs", "hud"];

        /// <summary>
        /// The attachment group of a point, from the <c>group</c> attribute in avatar_lad.xml: arms 0, 1, 3, 4; head 2;
        /// legs 5, 7; torso 6; HUD 9. The extra points (group 8: tail, wings, ears, hind feet...) are in none.
        /// </summary>
        internal static string? GetAttachGroup(RlvAttachmentPoint point)
        {
            switch (point)
            {
                case RlvAttachmentPoint.RightHand:
                case RlvAttachmentPoint.RightShoulder:
                case RlvAttachmentPoint.RightUpperArm:
                case RlvAttachmentPoint.RightForearm:
                case RlvAttachmentPoint.LeftShoulder:
                case RlvAttachmentPoint.LeftUpperArm:
                case RlvAttachmentPoint.LeftForearm:
                case RlvAttachmentPoint.LeftHand:
                    return "arms";
                case RlvAttachmentPoint.Skull:
                case RlvAttachmentPoint.Mouth:
                case RlvAttachmentPoint.Chin:
                case RlvAttachmentPoint.LeftEar:
                case RlvAttachmentPoint.RightEar:
                case RlvAttachmentPoint.LeftEyeball:
                case RlvAttachmentPoint.RightEyeball:
                case RlvAttachmentPoint.Nose:
                    return "head";
                case RlvAttachmentPoint.LeftFoot:
                case RlvAttachmentPoint.LeftHip:
                case RlvAttachmentPoint.LeftUpperLeg:
                case RlvAttachmentPoint.LeftLowerLeg:
                case RlvAttachmentPoint.RightFoot:
                case RlvAttachmentPoint.RightHip:
                case RlvAttachmentPoint.RightUpperLeg:
                case RlvAttachmentPoint.RightLowerLeg:
                    return "legs";
                case RlvAttachmentPoint.Chest:
                case RlvAttachmentPoint.Spine:
                case RlvAttachmentPoint.Pelvis:
                case RlvAttachmentPoint.Stomach:
                case RlvAttachmentPoint.LeftPec:
                case RlvAttachmentPoint.RightPec:
                case RlvAttachmentPoint.Neck:
                case RlvAttachmentPoint.AvatarCenter:
                    return "torso";
                case RlvAttachmentPoint.HUDCenter2:
                case RlvAttachmentPoint.HUDTopRight:
                case RlvAttachmentPoint.HUDTop:
                case RlvAttachmentPoint.HUDTopLeft:
                case RlvAttachmentPoint.HUDCenter:
                case RlvAttachmentPoint.HUDBottomLeft:
                case RlvAttachmentPoint.HUDBottom:
                case RlvAttachmentPoint.HUDBottomRight:
                    return "hud";
                default:
                    return null;
            }
        }

        internal static bool IsBodyPart(RlvWearableType layer)
        {
            return layer is RlvWearableType.Skin or RlvWearableType.Shape or RlvWearableType.Eyes or RlvWearableType.Hair;
        }

        /// <summary>
        /// Whether force removal leaves an item alone: "nostrip" in its name, or in the name of the folder holding it
        /// (a link inside a nostrip folder is still removed: the folder rule counts only for the item itself).
        /// </summary>
        internal static bool IsNoStrip(RlvInventoryItem item)
        {
            if (item.Name.Contains("nostrip", StringComparison.OrdinalIgnoreCase) || (item.IsLink && item.TargetNoStrip))
            {
                return true;
            }

            return !item.IsLink && item.Folder != null && item.Folder.Name.Contains("nostrip", StringComparison.OrdinalIgnoreCase);
        }

        private static readonly Regex _attachmentPointTagRegex = new(@"\((?<tag>[^\)]+)\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        public static bool TryGetAttachmentPointFromItemName(string itemName, [NotNullWhen(true)] out RlvAttachmentPoint? attachmentPoint)
        {
            attachmentPoint = null;

            var attachmentPointTag = _attachmentPointTagRegex
                .Matches(itemName)
                .Cast<Match>()
                .Where(n => n.Success && n.Groups["tag"].Success)
                .Select(n => n.Groups["tag"].Value)
                .ToList();

            for (var i = attachmentPointTag.Count - 1; i >= 0; i--)
            {
                if (RlvAttachmentPointMap.TryGetValue(attachmentPointTag[i].ToLowerInvariant(), out var attachmentPointTemp))
                {
                    attachmentPoint = attachmentPointTemp;
                    return true;
                }
            }

            return false;
        }
    }
}
