using System;
using System.Collections.Generic;
using System.Linq;

namespace LibFopSLop.Rlv
{
    public class RlvPermissionsService
    {
        private readonly IRestrictionProvider _restrictionProvider;
        private static readonly char[] _invalidMessageCharacters = new char[] { '(', ')', '"', '-', '*', '=', '_', '^' };

        internal RlvPermissionsService(IRestrictionProvider restrictionProvider)
        {
            _restrictionProvider = restrictionProvider;
        }

        internal static bool TryGetRestrictionValueMax(IRestrictionProvider restrictionProvider, RlvRestrictionType restrictionType, out float val)
        {
            var restriction = restrictionProvider.GetRestrictionsByType(restrictionType);
            if (restriction.Count == 0)
            {
                val = default;
                return false;
            }

            // Only a zoom multiplier can be left out, and then it is 1
            val = restriction
                .Select(n => n.Args.Count > 0 && n.Args[0] is float number ? number : 1f)
                .Max();

            return true;
        }

        internal static bool TryGetRestrictionValueMin(IRestrictionProvider restrictionProvider, RlvRestrictionType restrictionType, out float val)
        {
            var restriction = restrictionProvider.GetRestrictionsByType(restrictionType);
            if (restriction.Count == 0)
            {
                val = default;
                return false;
            }

            val = restriction
                .Select(n => n.Args.Count > 0 && n.Args[0] is float number ? number : 1f)
                .Min();

            return true;
        }

        internal static bool TryGetOptionalRestrictionValueMin(IRestrictionProvider restrictionProvider, RlvRestrictionType restrictionType, float defaultVal, out float val)
        {
            var restrictions = restrictionProvider.GetRestrictionsByType(restrictionType);
            if (restrictions.Count == 0)
            {
                val = defaultVal;
                return false;
            }

            // The smallest distance given wins; a restriction sent without one only means the default applies when no
            // other restriction gives a distance (the reference's distance modifiers)
            var limits = restrictions
                .Where(n => n.Args.Count > 0 && n.Args[0] is float)
                .Select(n => (float)n.Args[0])
                .ToList();
            val = limits.Count > 0 ? limits.Min() : defaultVal;

            return true;
        }

        /// <summary>
        /// Whether an avatar <paramref name="distance"/> metres away (null: not in view, as far as can be) lies in the
        /// range the distance options of <paramref name="type"/> leave open: the largest minimum to the smallest maximum
        /// across every object, as the reference's modifiers combine them.
        /// </summary>
        private bool IsInsideImDistanceRange(RlvRestrictionType type, float? distance)
        {
            var minimum = (float?)null;
            var maximum = float.MaxValue;
            foreach (var restriction in _restrictionProvider.GetRestrictionsByType(type))
            {
                if (restriction.Args.Count == 0 || restriction.Args[0] is not float low)
                {
                    continue;
                }

                minimum = MathF.Max(minimum ?? 0, low);
                if (restriction.Args.Count > 1 && restriction.Args[1] is float high)
                {
                    maximum = MathF.Min(maximum, high);
                }
            }

            if (minimum is not { } min)
            {
                return false;
            }

            var actual = distance ?? float.MaxValue;
            return min < maximum && min <= actual && actual <= maximum;
        }

        private bool CheckSecureRestriction(Guid? userId, string? groupName, RlvRestrictionType normalType, RlvRestrictionType? secureType, RlvRestrictionType? fromToType, float? distance = null)
        {
            // Explicit restrictions
            if (fromToType != null)
            {
                var isRestrictedBySendImTo = _restrictionProvider.GetRestrictionsByType(fromToType.Value)
                    .Where(n => n.Args.Count == 1 &&
                        ((userId != null && n.Args[0] is Guid restrictedId && userId == restrictedId) ||
                        (groupName != null && n.Args[0] is string restrictedGroupName && (string.Equals(restrictedGroupName, "allgroups", StringComparison.OrdinalIgnoreCase) || string.Equals(restrictedGroupName, groupName, StringComparison.OrdinalIgnoreCase))))
                    ).Any();
                if (isRestrictedBySendImTo)
                {
                    return false;
                }
            }

            var sendImRestrictions = _restrictionProvider.GetRestrictionsByType(normalType);
            var sendImExceptions = sendImRestrictions
                .Where(n => n.IsException && n.Args.Count == 1 &&
                    ((userId != null && n.Args[0] is Guid restrictedId && userId == restrictedId) ||
                    (groupName != null && n.Args[0] is string restrictedGroupName && (string.Equals(restrictedGroupName, "allgroups", StringComparison.OrdinalIgnoreCase) || string.Equals(restrictedGroupName, groupName, StringComparison.OrdinalIgnoreCase))))
                ).ToList();

            // Secure restrictions
            if (secureType != null)
            {
                var sendImRestrictionsSecure = _restrictionProvider.GetRestrictionsByType(secureType.Value);
                foreach (var item in sendImRestrictionsSecure)
                {
                    var hasException = sendImExceptions
                        .Where(n => n.Sender == item.Sender)
                        .Any();
                    if (hasException)
                    {
                        continue;
                    }

                    return false;
                }
            }

            // Normal restrictions; an avatar inside the range the distance options leave open is let through
            if (userId != null && groupName == null
                && normalType is RlvRestrictionType.SendIm or RlvRestrictionType.RecvIm or RlvRestrictionType.StartIm
                && IsInsideImDistanceRange(normalType, distance))
            {
                return true;
            }

            var permissiveMode = IsPermissive();
            foreach (var restriction in sendImRestrictions.Where(n => !n.IsException && (n.Args.Count == 0 || n.Args[0] is float)))
            {
                var hasException = sendImExceptions
                    .Where(n => permissiveMode || n.Sender == restriction.Sender)
                    .Any();
                if (hasException)
                {
                    continue;
                }

                return false;
            }

            return true;
        }

        #region Issuer-exempt checks
        // A force command is refused only when an object other than the one that sent it holds the blocking
        // restriction; the issuer's own restriction never stops its own force command. These are the reference's
        // "has behaviour except" checks.

        /// <summary>Distance at which a local teleport stops being local: further than this on the ground plane is a location teleport.</summary>
        public const float LocalTeleportMaxDistance = 256.0f;

        /// <summary>Default limit of <c>@tplocal</c>, <c>@sittp</c> and <c>@fartouch</c> when no distance is given.</summary>
        public const float DefaultDistanceLimit = 1.5f;

        internal bool IsRestrictedExcept(RlvRestrictionType restrictionType, Guid exceptSender)
        {
            return _restrictionProvider
                .GetRestrictionsByType(restrictionType)
                .Any(n => n.IsException == false && n.Sender != exceptSender);
        }

        private bool TryGetOptionalRestrictionValueMinExcept(RlvRestrictionType restrictionType, float defaultVal, Guid exceptSender, out float val)
        {
            var restrictions = _restrictionProvider
                .GetRestrictionsByType(restrictionType)
                .Where(n => n.IsException == false && n.Sender != exceptSender)
                .ToList();
            val = defaultVal;
            if (restrictions.Count == 0)
            {
                return false;
            }

            // As with the reference's distance modifiers: the smallest distance given wins, and a restriction sent
            // without a distance only means the default applies when no other gives one
            var limits = restrictions
                .Where(n => n.Args.Count > 0 && n.Args[0] is float)
                .Select(n => (float)n.Args[0])
                .ToList();
            if (limits.Count > 0)
            {
                val = limits.Min();
            }

            return true;
        }

        /// <summary>Whether a force command from <paramref name="exceptSender"/> may start flying.</summary>
        public bool CanFly(Guid exceptSender)
        {
            return IsRestrictedExcept(RlvRestrictionType.Fly, exceptSender) == false;
        }

        /// <summary>Whether the avatar may stand up, ignoring <c>@unsit</c> held by <paramref name="exceptSender"/>.</summary>
        public bool CanUnsit(Guid exceptSender)
        {
            return IsRestrictedExcept(RlvRestrictionType.Unsit, exceptSender) == false;
        }

        /// <summary>Whether the avatar may sit on the ground, ignoring <c>@sit</c> held by <paramref name="exceptSender"/>.</summary>
        public bool CanSitGround(Guid exceptSender)
        {
            return IsRestrictedExcept(RlvRestrictionType.Sit, exceptSender) == false;
        }

        /// <summary>Whether a location teleport is allowed, ignoring <c>@tploc</c> held by <paramref name="exceptSender"/>.</summary>
        public bool CanTpLoc(Guid exceptSender)
        {
            return IsRestrictedExcept(RlvRestrictionType.TpLoc, exceptSender) == false;
        }

        /// <summary>Whether the active group may change, ignoring <c>@setgroup</c> held by <paramref name="exceptSender"/>.</summary>
        public bool CanSetGroup(Guid exceptSender)
        {
            return IsRestrictedExcept(RlvRestrictionType.SetGroup, exceptSender) == false;
        }

        /// <summary>Whether any object holds a restriction of this type (exceptions not counted).</summary>
        public bool IsRestricted(RlvRestrictionType restrictionType)
        {
            return _restrictionProvider
                .GetRestrictionsByType(restrictionType)
                .Any(n => n.IsException == false);
        }

        /// <summary>Whether <paramref name="sender"/> itself holds a restriction of this type.</summary>
        public bool IsRestrictedBy(RlvRestrictionType restrictionType, Guid sender)
        {
            return _restrictionProvider
                .GetRestrictionsByType(restrictionType)
                .Any(n => n.IsException == false && n.Sender == sender);
        }

        /// <summary>
        /// Whether a teleport of this length is allowed as a local teleport (<c>@sittp</c> and <c>@tplocal</c>, both
        /// measured in 3D), ignoring restrictions held by <paramref name="exceptSender"/> when it is given. Standing up
        /// (<c>@unsit</c>) is checked separately.
        /// </summary>
        public bool CanTeleportLocally(float distance, Guid? exceptSender = null)
        {
            var sender = exceptSender ?? Guid.Empty;
            if (TryGetOptionalRestrictionValueMinExcept(RlvRestrictionType.SitTp, DefaultDistanceLimit, sender, out var sitLimit) && distance >= sitLimit)
            {
                return false;
            }

            if (TryGetOptionalRestrictionValueMinExcept(RlvRestrictionType.TpLocal, DefaultDistanceLimit, sender, out var localLimit)
                && distance >= Math.Min(localLimit, LocalTeleportMaxDistance))
            {
                return false;
            }

            return true;
        }
        #endregion

        public bool CanFly()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.Fly).Count == 0;
        }
        public bool CanJump()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.Jump).Count == 0;
        }
        public bool CanTempRun()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.TempRun).Count == 0;
        }
        public bool CanAlwaysRun()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.AlwaysRun).Count == 0;
        }
        public bool CanUnsit()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.Unsit).Count == 0;
        }
        public bool CanSit()
        {
            if (!CanInteract())
            {
                return false;
            }

            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.Sit).Count == 0;
        }

        #region TP

        public bool CanTpLm()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.TpLm).Count == 0;
        }
        public bool CanTpLoc()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.TpLoc).Count == 0;
        }
        public bool CanSitTp(out float maxDistance)
        {
            return TryGetOptionalRestrictionValueMin(_restrictionProvider, RlvRestrictionType.SitTp, 1.5f, out maxDistance);
        }
        public bool CanTpLocal(out float maxDistance)
        {
            // With no distance the limit is 1.5 m, as in the reference (it used to be 0 here)
            return TryGetOptionalRestrictionValueMin(_restrictionProvider, RlvRestrictionType.TpLocal, DefaultDistanceLimit, out maxDistance);
        }
        public bool CanStandTp()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.StandTp).Count == 0;
        }

        public bool CanTPLure(Guid? userId)
        {
            return CheckSecureRestriction(userId, null, RlvRestrictionType.TpLure, RlvRestrictionType.TpLureSec, null);
        }

        public bool CanTpRequest(Guid? userId)
        {
            return CheckSecureRestriction(userId, null, RlvRestrictionType.TpRequest, RlvRestrictionType.TpRequestSec, null);
        }

        public bool IsAutoAcceptTp(Guid? userId = null)
        {
            var restrictions = _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.AcceptTp);
            foreach (var restriction in restrictions)
            {
                if (restriction.Args.Count == 0)
                {
                    return true;
                }

                if (restriction.Args[0] is Guid allowedUserID && allowedUserID == userId)
                {
                    return true;
                }
            }

            return false;
        }

        public bool IsAutoAcceptTpRequest(Guid? userId = null)
        {
            var restrictions = _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.AcceptTpRequest);
            foreach (var restriction in restrictions)
            {
                if (restriction.Args.Count == 0)
                {
                    return true;
                }

                if (restriction.Args[0] is Guid allowedUserID && allowedUserID == userId)
                {
                    return true;
                }
            }

            return false;
        }
        #endregion

        public bool CanShowInv()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.ShowInv).Count == 0;
        }
        public bool CanViewNote()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.ViewNote).Count == 0;
        }
        public bool CanViewScript()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.ViewScript).Count == 0;
        }
        public bool CanViewTexture()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.ViewTexture).Count == 0;
        }

        public bool CanDefaultWear()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.DefaultWear).Count == 0;
        }
        public bool CanSetGroup()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.SetGroup).Count == 0;
        }
        public bool CanSetDebug()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.SetDebug).Count == 0;
        }
        public bool CanSetEnv()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.SetEnv).Count == 0;
        }
        public bool CanAllowIdle()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.AllowIdle).Count == 0;
        }
        public bool CanInteract()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.Interact).Count == 0;
        }
        public bool CanShowWorldMap()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.ShowWorldMap).Count == 0;
        }
        public bool CanShowMiniMap()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.ShowMiniMap).Count == 0;
        }
        public bool CanShowLoc()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.ShowLoc).Count == 0;
        }
        public bool CanShowNearby()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.ShowNearby).Count == 0;
        }

        public bool IsAutoDenyPermissions()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.DenyPermission).Count != 0;
        }

        #region Camera

        public CameraRestrictions GetCameraRestrictions()
        {
            var restrictions = new CameraRestrictions(_restrictionProvider, ForcedCameraOffsets);
            return restrictions;
        }

        /// <summary>Offsets set by <c>@setcam_eyeoffset=force</c> and its relatives.</summary>
        internal RlvCameraOffsets ForcedCameraOffsets
        {
            get
            {
                lock (_forcedOffsetsGate)
                {
                    return _forcedCameraOffsets;
                }
            }
            set
            {
                lock (_forcedOffsetsGate)
                {
                    _forcedCameraOffsets = value;
                }
            }
        }

        private readonly object _forcedOffsetsGate = new();
        private RlvCameraOffsets _forcedCameraOffsets;

        /// <summary>False while another object holds <c>@setcam</c> (RlvActions::canChangeCameraFOV).</summary>
        internal bool CanUseCamera(Guid sender)
        {
            return IsRestrictedExcept(RlvRestrictionType.SetCam, sender) == false;
        }

        #endregion

        #region Chat
        /// <param name="distance">How far away the resident is, for the distance options; null when they are not in view.</param>
        public bool CanStartIM(Guid userId, float? distance = null)
        {
            return CheckSecureRestriction(userId, null, RlvRestrictionType.StartIm, null, RlvRestrictionType.StartImTo, distance);
        }

        /// <param name="distance">How far away the resident is, for the distance options; null when they are not in view.</param>
        public bool CanSendIM(string message, Guid? userId, string? groupName = null, float? distance = null)
        {
            return CheckSecureRestriction(userId, groupName, RlvRestrictionType.SendIm, RlvRestrictionType.SendImSec, RlvRestrictionType.SendImTo, distance);
        }

        /// <param name="distance">How far away the resident is, for the distance options; null when they are not in view.</param>
        public bool CanReceiveIM(string message, Guid? userId, string? groupName = null, float? distance = null)
        {
            return CheckSecureRestriction(userId, groupName, RlvRestrictionType.RecvIm, RlvRestrictionType.RecvImSec, RlvRestrictionType.RecvImFrom, distance);
        }

        public bool CanReceiveChat(string message, Guid userId)
        {
            if (message.StartsWith("/me ", StringComparison.OrdinalIgnoreCase))
            {
                return CheckSecureRestriction(userId, null, RlvRestrictionType.RecvEmote, RlvRestrictionType.RecvEmoteSec, RlvRestrictionType.RecvEmoteFrom);
            }
            else
            {
                return CheckSecureRestriction(userId, null, RlvRestrictionType.RecvChat, RlvRestrictionType.RecvChatSec, RlvRestrictionType.RecvChatFrom);
            }
        }

        public bool CanChatShout()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.ChatShout).Count == 0;
        }
        public bool CanChatWhisper()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.ChatWhisper).Count == 0;
        }
        public bool CanChatNormal()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.ChatNormal).Count == 0;
        }
        public bool CanSendChat()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.SendChat).Count == 0;
        }
        public bool CanEmote()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.Emote).Count == 0;
        }
        public bool CanSendGesture()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.SendGesture).Count == 0;
        }

        public bool TryGetRedirChatChannels(out IReadOnlyList<int> channels)
        {
            channels = _restrictionProvider
                .GetRestrictionsByType(RlvRestrictionType.RedirChat)
                .Where(n => n.Args.Count == 1 && n.Args[0] is int)
                .Select(n => (int)n.Args[0])
                .Distinct()
                .ToList();

            return channels.Count > 0;
        }

        public bool TryGetRedirEmoteChannels(out IReadOnlyList<int> channels)
        {
            channels = _restrictionProvider
                .GetRestrictionsByType(RlvRestrictionType.RedirEmote)
                .Where(n => n.Args.Count == 1 && n.Args[0] is int)
                .Select(n => (int)n.Args[0])
                .Distinct()
                .ToList();

            return channels.Count > 0;
        }

        private bool CanChatOnChannelPrivateChannel(int channel)
        {
            var sendChannelExceptRestrictions = _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.SendChannelExcept);

            foreach (var restriction in sendChannelExceptRestrictions)
            {
                if (restriction.Args.Count == 0)
                {
                    continue;
                }

                if (restriction.Args[0] is not int restrictedChannel)
                {
                    continue;
                }

                if (channel == restrictedChannel)
                {
                    return false;
                }
            }

            var sendChannelRestrictionsSecure = _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.SendChannelSec);
            var sendChannelRestrictions = _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.SendChannel);
            var channelExceptions = sendChannelRestrictions
                .Where(n =>
                    n.IsException &&
                    n.Args.Count > 0 &&
                    n.Args[0] is int exceptionChannel &&
                    exceptionChannel == channel
                )
                .ToList();

            foreach (var restriction in sendChannelRestrictionsSecure)
            {
                var hasSecureException = channelExceptions
                    .Where(n => n.Sender == restriction.Sender)
                    .Any();
                if (hasSecureException)
                {
                    continue;
                }

                return false;
            }

            var permissiveMode = IsPermissive();
            foreach (var restriction in sendChannelRestrictions.Where(n => !n.IsException && n.Args.Count == 0))
            {
                var hasException = channelExceptions
                    .Where(n => permissiveMode || n.Sender == restriction.Sender)
                    .Any();
                if (hasException)
                {
                    continue;
                }

                return false;
            }

            return true;
        }

        public bool CanChat(int channel, string message)
        {
            if (channel == 0)
            {
                // @emote=add is an exception that lifts the emote truncation under @sendchat=n; it never blocks an
                // emote, so it has no part in this check. RlvChatFilter applies the truncation.
                if (!CanSendChat())
                {
                    // TODO: Implement weird hacked on restrictions from @sendchat?
                    //  emotes and messages beginning with a slash ('/') will go through,
                    //  truncated to strings of 30 and 15 characters long respectively (likely
                    //  to change later). Messages with special signs like ()"-*=_^ are prohibited,
                    //  and will be discarded. When a period ('.') is present, the rest of the
                    //  message is discarded. 

                    if (message.IndexOfAny(_invalidMessageCharacters) != -1)
                    {
                        return false;
                    }

                    if (!message.StartsWith("/", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
            }
            else
            {
                if (!CanChatOnChannelPrivateChannel(channel))
                {
                    return false;
                }
            }

            return true;
        }

        #endregion

        public bool CanShowNames(Guid? userId)
        {
            return CheckSecureRestriction(userId, null, RlvRestrictionType.ShowNames, RlvRestrictionType.ShowNamesSec, null);
        }

        /// <summary>
        /// Whether an avatar's name tag shows: no <c>@shownametags</c>, an exception for the avatar, or the avatar
        /// closer than the smallest <c>@shownametags:&lt;distance&gt;</c> (none given: no distance shows tags).
        /// </summary>
        /// <param name="distance">How far away the avatar is; null asks about tags in general.</param>
        public bool CanShowNameTags(Guid? userId, float? distance = null)
        {
            if (CheckSecureRestriction(userId, null, RlvRestrictionType.ShowNameTags, null, null))
            {
                return true;
            }

            if (distance is not { } actual)
            {
                return false;
            }

            var visible = _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.ShowNameTags)
                .Where(n => n.Args.Count == 1 && n.Args[0] is float)
                .Select(n => (float)n.Args[0])
                .DefaultIfEmpty(0)
                .Min();
            return visible != 0 && actual < visible;
        }

        public bool CanShare(Guid? userId)
        {
            return CheckSecureRestriction(userId, null, RlvRestrictionType.Share, RlvRestrictionType.ShareSec, null);
        }

        /// <summary>Whether inventory may still be given to someone: no restriction, or at least one exception to it.</summary>
        public bool CanShareWithAnyone()
        {
            return CanShare(null) == true
                || _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.Share)
                    .Any(restriction => restriction.IsException && restriction.Args is [Guid resident] && CanShare(resident));
        }

        public bool IsAutoAcceptPermissions()
        {
            if (IsAutoDenyPermissions())
            {
                return false;
            }

            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.AcceptPermission).Count != 0;
        }


        public bool IsPermissive()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.Permissive).Count == 0;
        }

        /// <summary><c>@buy</c>: buying an object or its contents, and paying an object (RlvActions::canBuyObject, canPayObject).</summary>
        public bool CanBuy()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.Buy).Count == 0;
        }

        /// <summary><c>@pay</c>: paying a resident (RlvActions::canPayAvatar).</summary>
        public bool CanPay()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.Pay).Count == 0;
        }

        /// <summary><c>@viewtransparent</c>: the highlight-transparent view.</summary>
        public bool CanViewTransparent()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.ViewTransparent).Count == 0;
        }

        /// <summary><c>@viewwireframe</c>: the wireframe view.</summary>
        public bool CanViewWireframe()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.ViewWireframe).Count == 0;
        }

        /// <summary><c>@showself</c> hides your own avatar and its attachments; <c>@showselfhead</c> only the head.</summary>
        public bool CanShowSelf()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.ShowSelf).Count == 0;
        }

        /// <summary><c>@showselfhead</c>: your own head and what is worn on it (RLV_BHVR_SHOWSELFHEAD).</summary>
        public bool CanShowSelfHead()
        {
            return CanShowSelf() && _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.ShowSelfHead).Count == 0;
        }

        public bool CanRez()
        {
            if (!CanInteract())
            {
                return false;
            }

            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.Rez).Count == 0;
        }

        public enum ObjectLocation
        {
            Hud,
            Attached,
            RezzedInWorld
        }
        public bool CanEdit(ObjectLocation objectLocation, Guid? objectId)
        {
            if (!CanInteract())
            {
                return false;
            }

            var canEditObject = CheckSecureRestriction(objectId, null, RlvRestrictionType.Edit, null, RlvRestrictionType.EditObj);
            if (!canEditObject)
            {
                return false;
            }

            if (objectLocation == ObjectLocation.RezzedInWorld)
            {
                var hasEditWorldRestriction = _restrictionProvider
                    .GetRestrictionsByType(RlvRestrictionType.EditWorld)
                    .Count != 0;
                if (hasEditWorldRestriction)
                {
                    return false;
                }
            }

            if (objectLocation == ObjectLocation.Attached)
            {
                var hasEditAttachRestriction = _restrictionProvider
                    .GetRestrictionsByType(RlvRestrictionType.EditAttach)
                    .Count != 0;
                if (hasEditAttachRestriction)
                {
                    return false;
                }
            }

            return true;
        }

        #region Touch
        public bool TryGetMaxFarTouchDistance(out float maxDistance)
        {
            return TryGetOptionalRestrictionValueMin(_restrictionProvider, RlvRestrictionType.FarTouch, 1.5f, out maxDistance);
        }

        private bool CanTouchHud(Guid objectId)
        {
            // @touchhud:<uuid>=n blocks that one HUD, as the RLV specification says (RD1 in docs/rlv-todo.md)
            return !_restrictionProvider
                .GetRestrictionsByType(RlvRestrictionType.TouchHud)
                .Where(n => n.Args.Count == 0 || (n.Args[0] is Guid restrictedObjectId && restrictedObjectId == objectId))
                .Any();
        }

        private bool HasTouchAttachException(Guid id)
        {
            return _restrictionProvider
                .GetRestrictionsByType(RlvRestrictionType.TouchAttach)
                .Any(n => n.IsException && n.Args[0] is Guid allowedId && allowedId == id);
        }

        public enum TouchLocation
        {
            Hud,
            AttachedSelf,
            AttachedOther,
            RezzedInWorld
        }

        /// <summary>
        /// Whether the user may touch an object, by the reference's rules. Touch restrictions apply to a whole linkset
        /// and are tested on its root, so <paramref name="primId"/> is the root of the touched linkset.
        /// </summary>
        /// <param name="location">Where the object is</param>
        /// <param name="primId">Root of the touched linkset</param>
        /// <param name="userId">Wearer, for an attachment on another avatar</param>
        /// <param name="distance">Distance from the avatar to the touched point, when known (for <c>@fartouch</c>)</param>
        public bool CanTouch(TouchLocation location, Guid primId, Guid? userId, float? distance)
        {
            // @touchme from the linkset itself overrides every other touch restriction
            if (_restrictionProvider
                .GetRestrictionsByType(RlvRestrictionType.TouchMe)
                .Any(n => n.Sender == primId))
            {
                return true;
            }

            // @interact does not reach HUDs. The reference gates click actions with it rather than touch; here it
            // also blocks touching, as the RLVa documentation describes it.
            if (location != TouchLocation.Hud && !CanInteract())
            {
                return false;
            }

            // @touchall covers rezzed objects and attachments, not HUDs
            if (location != TouchLocation.Hud && _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.TouchAll).Count != 0)
            {
                return false;
            }

            if (_restrictionProvider
                .GetRestrictionsByType(RlvRestrictionType.TouchThis)
                .Any(n => n.Args.Count == 1 && n.Args[0] is Guid restrictedItemId && restrictedItemId == primId))
            {
                return false;
            }

            switch (location)
            {
                case TouchLocation.RezzedInWorld:
                {
                    var touchWorldRestrictions = _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.TouchWorld);
                    var hasException = touchWorldRestrictions
                        .Any(n => n.IsException && n.Args.Count == 1 && n.Args[0] is Guid allowedObjectId && allowedObjectId == primId);
                    if (!hasException && touchWorldRestrictions.Any(n => n.Args.Count == 0))
                    {
                        return false;
                    }

                    return IsWithinFarTouch(distance);
                }
                case TouchLocation.AttachedOther:
                {
                    // @touchattach and a bare @touchattachother block other avatars' attachments unless the attachment
                    // or its wearer is a @touchattach exception; @touchattachother:<wearer> blocks that wearer's
                    var restricted = IsRestricted(RlvRestrictionType.TouchAttach)
                        || _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.TouchAttachOther).Any(n => n.Args.Count == 0);
                    var excepted = HasTouchAttachException(primId) || (userId is { } wearer && HasTouchAttachException(wearer));
                    if (restricted && !excepted)
                    {
                        return false;
                    }

                    if (userId is { } wearerId && _restrictionProvider
                        .GetRestrictionsByType(RlvRestrictionType.TouchAttachOther)
                        .Any(n => n.Args.Count == 1 && n.Args[0] is Guid restrictedUserId && restrictedUserId == wearerId))
                    {
                        return false;
                    }

                    return IsWithinFarTouch(distance);
                }
                case TouchLocation.AttachedSelf:
                {
                    // Own attachments are never subject to @fartouch
                    var restricted = IsRestricted(RlvRestrictionType.TouchAttach) || IsRestricted(RlvRestrictionType.TouchAttachSelf);
                    return !restricted || HasTouchAttachException(primId);
                }
                case TouchLocation.Hud:
                default:
                {
                    return CanTouchHud(primId);
                }
            }
        }

        private bool IsWithinFarTouch(float? distance)
        {
            if (distance is not { } actual)
            {
                return true;
            }

            return !TryGetMaxFarTouchDistance(out var maxTouchDistance) || actual <= maxTouchDistance;
        }
        #endregion

        public enum HoverTextLocation
        {
            World,
            Hud
        }
        public bool CanShowHoverText(HoverTextLocation location, Guid? objectId)
        {
            if (_restrictionProvider.GetRestrictionsByType(RlvRestrictionType.ShowHoverTextAll).Count != 0)
            {
                return false;
            }

            if (_restrictionProvider
                .GetRestrictionsByType(RlvRestrictionType.ShowHoverText)
                .Where(n => n.Args.Count == 1 && n.Args[0] is Guid restrictedObjectId && restrictedObjectId == objectId)
                .Any())
            {
                return false;
            }

            if (location == HoverTextLocation.Hud)
            {
                if (_restrictionProvider.GetRestrictionsByType(RlvRestrictionType.ShowHoverTextHud).Count != 0)
                {
                    return false;
                }
            }
            else if (location == HoverTextLocation.World)
            {
                if (_restrictionProvider.GetRestrictionsByType(RlvRestrictionType.ShowHoverTextWorld).Count != 0)
                {
                    return false;
                }
            }

            return true;
        }

        #region Attach / Detach
        private bool CanUnsharedWear()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.UnsharedWear).Count == 0;
        }
        private bool CanUnsharedUnwear(Guid? exceptSender = null)
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.UnsharedUnwear).All(n => n.Sender == exceptSender);
        }
        private bool CanSharedWear()
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.SharedWear).Count == 0;
        }
        private bool CanSharedUnwear(Guid? exceptSender = null)
        {
            return _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.SharedUnwear).All(n => n.Sender == exceptSender);
        }

        private bool CanAttachWearable(RlvWearableType? typeToRemove)
        {
            return !_restrictionProvider
                .GetRestrictionsByType(RlvRestrictionType.AddOutfit)
                .Where(n => n.Args.Count == 0 || (n.Args[0] is RlvWearableType restrictedType && typeToRemove == restrictedType))
                .Any();
        }
        private bool CanDetachWearable(RlvWearableType? typeToRemove, Guid? exceptSender = null)
        {
            return !_restrictionProvider
                .GetRestrictionsByType(RlvRestrictionType.RemOutfit)
                .Where(n => n.Sender != exceptSender)
                .Where(n => n.Args.Count == 0 || (n.Args[0] is RlvWearableType restrictedType && typeToRemove == restrictedType))
                .Any();
        }
        private bool CanDetachAttached(RlvAttachmentPoint? attachmentPoint, Guid? exceptSender = null)
        {
            return !_restrictionProvider
                .GetRestrictionsByType(RlvRestrictionType.RemAttach)
                .Where(n => n.Sender != exceptSender)
                .Where(n => n.Args.Count == 0 || (n.Args[0] is RlvAttachmentPoint restrictedAttachmentPoint && attachmentPoint == restrictedAttachmentPoint))
                .Any();
        }
        private bool CanAttachAttached(RlvAttachmentPoint? attachmentPoint)
        {
            return !_restrictionProvider
                .GetRestrictionsByType(RlvRestrictionType.AddAttach)
                .Where(n => n.Args.Count == 0 || (n.Args[0] is RlvAttachmentPoint restrictedAttachmentPoint && attachmentPoint == restrictedAttachmentPoint))
                .Any();
        }

        /// <summary>Whether anything may be worn on a layer at all (<c>@addoutfit</c>).</summary>
        public bool CanWearOnLayer(RlvWearableType layer)
        {
            return CanAttachWearable(layer);
        }

        /// <summary>Whether anything may be attached to a point at all (<c>@addattach</c>).</summary>
        public bool CanAttachToPoint(RlvAttachmentPoint point)
        {
            return CanAttachAttached(point);
        }

        public bool CanAttach(RlvInventoryItem item, bool isShared)
        {
            return CanAttach(
                item.FolderId,
                isShared,
                item.AttachedTo,
                item.WornOn
            );
        }
        /// <summary>
        /// Whether an object may be attached. One that names no point needs at least one point that still takes objects
        /// (RlvAttachmentLocks::canAttach, rlvlocks.h:426-436).
        /// </summary>
        public bool CanAttachObject(Guid? folderId, bool isShared, RlvAttachmentPoint? attachmentPoint)
        {
            return CanAttach(folderId, isShared, attachmentPoint, null)
                && (attachmentPoint is not null || Enum.GetValues<RlvAttachmentPoint>().Any(point => point != RlvAttachmentPoint.Default && CanAttachAttached(point)));
        }

        public bool CanAttach(Guid? objectFolderId, bool isShared, RlvAttachmentPoint? attachmentPoint, RlvWearableType? wearableType)
        {
            if (wearableType != null && !CanAttachWearable(wearableType))
            {
                return false;
            }

            if (attachmentPoint != null && !CanAttachAttached(attachmentPoint))
            {
                return false;
            }

            if (isShared)
            {
                if (!CanSharedWear())
                {
                    return false;
                }

                if (!objectFolderId.HasValue)
                {
                    return false;
                }

                if (_restrictionProvider.TryGetLockedFolder(objectFolderId.Value, out var lockedFolder))
                {
                    if (!lockedFolder.CanAttach)
                    {
                        return false;
                    }
                }
            }
            else
            {
                if (!CanUnsharedWear())
                {
                    return false;
                }
            }

            return true;
        }

        public bool CanDetach(RlvInventoryItem item)
        {
            return CanDetach(item, null);
        }

        /// <summary>Whether the item may be taken off, ignoring the locks <paramref name="exceptSender"/> holds.</summary>
        internal bool CanDetach(RlvInventoryItem item, Guid? exceptSender)
        {
            return CanDetach(
                item.Id,
                item.AttachedPrimId,
                item.FolderId,
                item.Folder != null,
                item.AttachedTo,
                item.WornOn,
                exceptSender
            );
        }
        public bool CanDetach(Guid? itemId, Guid? primId, Guid? folderId, bool isShared, RlvAttachmentPoint? attachmentPoint, RlvWearableType? wearableType)
        {
            return CanDetach(itemId, primId, folderId, isShared, attachmentPoint, wearableType, null);
        }
        private bool CanDetach(Guid? itemId, Guid? primId, Guid? folderId, bool isShared, RlvAttachmentPoint? attachmentPoint, RlvWearableType? wearableType, Guid? exceptSender)
        {
            if (wearableType != null && !CanDetachWearable(wearableType, exceptSender))
            {
                return false;
            }

            if (attachmentPoint != null && !CanDetachAttached(attachmentPoint, exceptSender))
            {
                return false;
            }

            var detachRestrictions = _restrictionProvider.GetRestrictionsByType(RlvRestrictionType.Detach);
            foreach (var restriction in detachRestrictions)
            {
                if (restriction.Sender == exceptSender)
                {
                    continue;
                }

                if (restriction.Args.Count == 0)
                {
                    if (primId != null && primId == restriction.Sender)
                    {
                        return false;
                    }
                }
                else if (restriction.Args[0] is RlvAttachmentPoint restrictedAttachmentPoint && attachmentPoint == restrictedAttachmentPoint)
                {
                    return false;
                }
            }

            if (isShared)
            {
                if (!CanSharedUnwear(exceptSender))
                {
                    return false;
                }

                if (!folderId.HasValue)
                {
                    return false;
                }

                if (_restrictionProvider.TryGetLockedFolder(folderId.Value, out var lockedFolder))
                {
                    if (!lockedFolder.CanDetach && lockedFolder.DetachRestrictions.Any(n => n.Sender != exceptSender))
                    {
                        return false;
                    }
                }
            }
            else
            {
                if (!CanUnsharedUnwear(exceptSender))
                {
                    return false;
                }
            }

            return true;
        }
        #endregion
    }
}
