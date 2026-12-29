using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Per-avatar render override, matching LLVOAvatar::VisualMuteSettings (llvoavatar.h:517-522).
    /// Persisted like LLRenderMuteList's saved visual-mute setting (llmutelist.cpp:1134-1162).
    /// </summary>
    public enum WorldAvatarRenderMode
    {
        /// <summary>AV_RENDER_NORMALLY: the complexity limit applies normally.</summary>
        Normal = 0,

        /// <summary>AV_DO_NOT_RENDER: always draw this resident as a jelly doll.</summary>
        NeverRender = 1,

        /// <summary>AV_ALWAYS_RENDER: never jelly-doll this resident; blocking still hides them.</summary>
        AlwaysRender = 2,
    }

    /// <summary>
    /// Official RenderAvatarComplexityMode (llvoavatar.h:506-513): whether the complexity/area limits
    /// apply to everyone, spare friends, or apply only to friends.
    /// </summary>
    public enum WorldAvatarComplexityMode
    {
        /// <summary>AV_RENDER_LIMIT_BY_COMPLEXITY: the limits apply to everyone.</summary>
        LimitByComplexity = 0,

        /// <summary>AV_RENDER_ALWAYS_SHOW_FRIENDS: friends are exempt from the limits.</summary>
        AlwaysShowFriends = 1,

        /// <summary>AV_RENDER_ONLY_SHOW_FRIENDS: friends are exempt and everyone else is a jelly doll.</summary>
        OnlyShowFriends = 2,
    }

    /// <summary>
    /// Official visual-mute rules from LLVOAvatar::getOverallAppearance and calcMutedAVColor
    /// (llvoavatar.cpp:12077-12170), shared by the view model's jelly-doll scan and the tests.
    /// </summary>
    public static class WorldAvatarMuting
    {
        /// <summary>
        /// LLColor4::grey4 (v4color.cpp:61). COLORIZE_JELLYDOLLS is not defined in the official source
        /// tree, so the released viewer draws every muting-derived jelly doll in this grey; the UUID
        /// spectrum is only the optional colourised build, exposed here as an opt-in setting.
        /// </summary>
        public static readonly Vector4 Grey4 = new(0.3f, 0.3f, 0.3f, 1f);

        /// <summary>
        /// The official priority for a non-self, non-blocked avatar: AV_ALWAYS_RENDER wins over
        /// AV_DO_NOT_RENDER, which wins over the complexity limit and the attachment surface-area
        /// limit (getOverallAppearance checks the visual mute setting before isTooComplex). The
        /// complexity mode then exempts friends (AlwaysShowFriends or OnlyShowFriends) and, in
        /// OnlyShowFriends, forces every non-friend into a jelly doll even below both limits
        /// (llvoavatar.cpp:8823-8872).
        /// </summary>
        public static bool IsJellyDoll(
            WorldAvatarRenderMode mode,
            bool overComplexityLimit,
            bool overSurfaceAreaLimit = false,
            bool isFriend = false,
            WorldAvatarComplexityMode complexityMode = WorldAvatarComplexityMode.LimitByComplexity)
        {
            if (mode == WorldAvatarRenderMode.AlwaysRender)
            {
                return false;
            }

            if (mode == WorldAvatarRenderMode.NeverRender)
            {
                return true;
            }

            if (complexityMode == WorldAvatarComplexityMode.OnlyShowFriends && !isFriend)
            {
                return true;
            }

            var exemptFriend = isFriend && complexityMode != WorldAvatarComplexityMode.LimitByComplexity;
            return (overComplexityLimit || overSurfaceAreaLimit) && !exemptFriend;
        }

        /// <summary>
        /// The flat colour a jelly doll is drawn with. calcMutedAVColor forces AV_DO_NOT_RENDER (and
        /// blocked) avatars to grey4; the over-limit doll is grey4 unless the optional colourised
        /// build is enabled, in which case it takes the UUID-derived spectrum toned to 0.28.
        /// </summary>
        public static Vector4 JellyColor(Guid avatarId, WorldAvatarRenderMode mode, bool colorize)
        {
            return colorize && mode == WorldAvatarRenderMode.Normal
                ? WorldAvatarComplexityEstimator.MutedColor(avatarId)
                : Grey4;
        }
    }
}
