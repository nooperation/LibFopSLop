namespace LibFopSLop.Avalonia.World
{
    /// <summary>A notice to show: AgentComplexity or AgentComplexityWithVisibility.</summary>
    public sealed record AvatarComplexityNotice(string Name, uint Complexity, string Text, bool ShowOverLimit);

    /// <summary>
    /// LLAvatarRenderNotifier's decision rules (llavatarrendernotifier.cpp:51-277) on an explicit clock in seconds. The
    /// owner shows the notices; this class only decides when one is due and what it says.
    /// </summary>
    public sealed class AvatarComplexityNotifier
    {
        public const double OverLimitUpdateDelaySeconds = 70.0; // OVER_LIMIT_UPDATE_DELAY
        public const float RenderAllowedChangeFraction = 0.1f;  // RENDER_ALLOWED_CHANGE_PCT

        private int _agentsCount;
        private int _overLimitAgents;
        private float _overLimitPct;
        private uint _agentComplexity;
        private bool _notifyOutfitLoading;
        private int? _lastCofVersion;
        private int _lastRezzed = -1;
        private double _popUpDeadline;

        public AvatarComplexityNotifier(double now)
        {
            _popUpDeadline = now + OverLimitUpdateDelaySeconds;
        }

        public int LatestAgentsCount { get; private set; }

        public int LatestOverLimitAgents { get; private set; }

        public float LatestOverLimitPct { get; private set; }

        public uint LatestAgentComplexity { get; private set; }

        public uint ShownAgentComplexity => _agentComplexity;

        public bool NotifyOutfitLoading => _notifyOutfitLoading;

        /// <summary>Whether the last notice shown was the over-limit (visibility) one.</summary>
        public bool ShowOverLimit { get; private set; }

        /// <summary>The over-limit sentence (overLimitMessage, :79-110; strings.xml av_render_*).</summary>
        public static string OverLimitMessage(float overLimitPct) => overLimitPct switch
        {
            >= 99f => "You may not be rendered by anyone around you.",
            >= 75f => "You may not be rendered by most of those around you.",
            >= 50f => "You may not be rendered by over half of those around you.",
            > 10f => "You may not be rendered by everyone around you.",
            _ => "Everyone can see you now.",
        };

        /// <summary>
        /// updateNotificationRegion (:164-196). <paramref name="noticeVisible"/> is whether a complexity notice is still up;
        /// <paramref name="popUpDelaySeconds"/> is ComplexityChangesPopUpDelay.
        /// </summary>
        public AvatarComplexityNotice? UpdateRegion(int agentCount, int overLimit, double now, bool noticeVisible, double popUpDelaySeconds)
        {
            if (agentCount <= 0)
            {
                return null;
            }

            LatestAgentsCount = agentCount > overLimit ? agentCount - 1 : agentCount;
            LatestOverLimitAgents = overLimit;
            LatestOverLimitPct = LatestAgentsCount != 0 ? ((float)overLimit / LatestAgentsCount) * 100f : 0f;
            if (_agentsCount == LatestAgentsCount && _overLimitAgents == LatestOverLimitAgents)
            {
                return null;
            }

            if ((now >= _popUpDeadline || (noticeVisible && ShowOverLimit))
                && (_overLimitPct > 0 || LatestOverLimitPct > 0)
                && MathF.Abs(_overLimitPct - LatestOverLimitPct) > LatestOverLimitPct * RenderAllowedChangeFraction)
            {
                _popUpDeadline = now + popUpDelaySeconds;
                return Display(showOverLimit: true);
            }

            return null;
        }

        /// <summary>
        /// updateNotificationState + updateNotificationAgent (:198-277): <paramref name="rezzed"/> is the self avatar's
        /// appearance-loaded state and <paramref name="cofVersion"/> the current outfit version.
        /// </summary>
        public AvatarComplexityNotice? UpdateAgent(uint complexity, bool rezzed, int? cofVersion, double now)
        {
            LatestAgentComplexity = complexity;
            if (rezzed == false && _lastRezzed < 0)
            {
                // Wearables not loaded yet: nothing to show.
                return null;
            }

            if (_notifyOutfitLoading == false)
            {
                // The first formed COF is the baseline; a later version or a drop in rez status means an outfit action.
                if (_lastCofVersion is null && cofVersion is not null && rezzed)
                {
                    _lastCofVersion = cofVersion;
                }
                else if (_lastCofVersion is not null && cofVersion is not null && cofVersion != _lastCofVersion)
                {
                    _notifyOutfitLoading = true;
                    _lastCofVersion = cofVersion;
                }

                var rezzedStatus = rezzed ? 1 : 0;
                if (rezzedStatus < _lastRezzed)
                {
                    _notifyOutfitLoading = true;
                }

                _lastRezzed = rezzedStatus;
                if (LatestOverLimitAgents > 0)
                {
                    // Some users can't see the agent already: report complexity growth.
                    _notifyOutfitLoading = true;
                }

                if (_notifyOutfitLoading == false)
                {
                    _agentComplexity = LatestAgentComplexity;
                    return null;
                }
            }

            if (_agentComplexity == LatestAgentComplexity)
            {
                return null;
            }

            // A complexity change is always shown and hides 'over limit'; the next over-limit update waits for the server.
            _popUpDeadline = now + OverLimitUpdateDelaySeconds;
            return Display(showOverLimit: false);
        }

        private AvatarComplexityNotice Display(bool showOverLimit)
        {
            _agentComplexity = LatestAgentComplexity;
            ShowOverLimit = showOverLimit;
            var text = $"Your avatar complexity is {LatestAgentComplexity:N0}.";
            if (showOverLimit == false)
            {
                return new AvatarComplexityNotice("AgentComplexity", LatestAgentComplexity, text, false);
            }

            _agentsCount = LatestAgentsCount;
            _overLimitAgents = LatestOverLimitAgents;
            _overLimitPct = LatestOverLimitPct;
            return new AvatarComplexityNotice(
                "AgentComplexityWithVisibility",
                LatestAgentComplexity,
                text + " " + OverLimitMessage(LatestOverLimitPct),
                true);
        }
    }
}
