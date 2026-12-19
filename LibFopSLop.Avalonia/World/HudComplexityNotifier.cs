namespace LibFopSLop.Avalonia.World
{
    /// <summary>EWarnLevel (llavatarrendernotifier.h:154-160), least to most important.</summary>
    public enum HudComplexityWarning
    {
        None = -1,
        Textures = 0,
        Cramped,
        Heavy,
        Cost,
        Memory,
    }

    /// <summary>The HUD figures the warning rules compare; ObjectId is empty for the HUD total.</summary>
    public readonly record struct HudComplexityFigures(
        Guid ObjectId,
        long ObjectsCost,
        int ObjectsCount,
        long TexturesCost,
        int TexturesCount,
        int LargeTexturesCount,
        long TexturesMemoryBytes)
    {
        public static HudComplexityFigures From(in WorldHudComplexity hud, Guid itemId) => new(
            itemId, hud.ObjectsCost, hud.ObjectsCount, hud.TexturesCost, hud.TexturesCount, hud.LargeTexturesCount, hud.TexturesMemoryBytes);
    }

    /// <summary>The thresholds (RenderHUD*Warning settings and RenderAvatarMaxComplexity, :407-411).</summary>
    public readonly record struct HudComplexityLimits(
        uint MaxRenderCost,
        uint MaxObjects = 1000,
        uint MaxTextures = 200,
        uint MaxOversizedTextures = 6,
        uint MaxTextureMemoryBytes = 32_000_000);

    /// <summary>A HUD warning to show: the level and the object (empty id = "Your HUD").</summary>
    public sealed record HudComplexityNotice(HudComplexityWarning Level, Guid ObjectId, int ListIndex);

    /// <summary>LLHUDRenderNotifier (llavatarrendernotifier.cpp:279-470) on an explicit clock in seconds.</summary>
    public sealed class HudComplexityNotifier
    {
        private HudComplexityFigures _reported;
        private HudComplexityWarning _reportedWarning = HudComplexityWarning.None;
        private double _popUpDeadline;

        public HudComplexityFigures Latest { get; private set; }

        /// <summary>getWarningType (:405-460): the most important limit newly exceeded relative to <paramref name="compare"/>.</summary>
        public static HudComplexityWarning WarningType(in HudComplexityFigures value, in HudComplexityFigures compare, in HudComplexityLimits limits)
        {
            if (compare.TexturesMemoryBytes < value.TexturesMemoryBytes && value.TexturesMemoryBytes > limits.MaxTextureMemoryBytes)
            {
                return HudComplexityWarning.Memory;
            }

            if ((compare.ObjectsCost < value.ObjectsCost || compare.TexturesCost < value.TexturesCost)
                && limits.MaxRenderCost > 0
                && value.ObjectsCost + value.TexturesCost > limits.MaxRenderCost)
            {
                return HudComplexityWarning.Cost;
            }

            if (compare.LargeTexturesCount < value.LargeTexturesCount && value.LargeTexturesCount > limits.MaxOversizedTextures)
            {
                return HudComplexityWarning.Heavy;
            }

            if (compare.TexturesCount < value.TexturesCount && value.TexturesCount > limits.MaxTextures)
            {
                return HudComplexityWarning.Cramped;
            }

            if (compare.ObjectsCount < value.ObjectsCount && value.ObjectsCount > limits.MaxObjects)
            {
                return HudComplexityWarning.Textures;
            }

            return HudComplexityWarning.None;
        }

        /// <summary>
        /// The reason sentence (strings.xml hud_render_*). As upstream, the enum names and sentences are crossed: the
        /// object-count warning (WARN_TEXTURES) reads "too many textures" and the texture-count one (WARN_CRAMPED) reads
        /// "too many objects" (e_hud_messages, :281-288).
        /// </summary>
        public static string Reason(HudComplexityWarning level, string details) => level switch
        {
            HudComplexityWarning.Textures => $"{details} contains too many textures",
            HudComplexityWarning.Cramped => $"{details} contains too many objects",
            HudComplexityWarning.Heavy => $"{details} contains a lot of large textures",
            HudComplexityWarning.Cost => $"{details} contains a lot of expensive objects and textures",
            HudComplexityWarning.Memory => $"{details} uses a lot of texture memory",
            _ => string.Empty,
        };

        /// <summary>HUDComplexityWarning text.</summary>
        public static string NoticeText(HudComplexityWarning level, string details) =>
            $"{Reason(level, details)}, it is likely to negatively affect your performance.";

        /// <summary>updateNotificationHUD (:300-397). <paramref name="noticeVisible"/> is whether a HUD warning is still up.</summary>
        public HudComplexityNotice? Update(
            IReadOnlyList<HudComplexityFigures> huds,
            in HudComplexityLimits limits,
            double now,
            bool noticeVisible,
            double popUpDelaySeconds)
        {
            var total = default(HudComplexityFigures);
            var report = default(HudComplexityFigures);
            var reportIndex = -1;
            var level = HudComplexityWarning.None;
            for (var index = 0; index < huds.Count; index++)
            {
                var hud = huds[index];
                var objectLevel = WarningType(hud, report, limits);
                if (objectLevel != HudComplexityWarning.None)
                {
                    level = objectLevel;
                    report = hud;
                    reportIndex = index;
                }

                total = total with
                {
                    ObjectsCost = total.ObjectsCost + hud.ObjectsCost,
                    ObjectsCount = total.ObjectsCount + hud.ObjectsCount,
                    TexturesCost = total.TexturesCost + hud.TexturesCost,
                    TexturesCount = total.TexturesCount + hud.TexturesCount,
                    LargeTexturesCount = total.LargeTexturesCount + hud.LargeTexturesCount,
                    TexturesMemoryBytes = total.TexturesMemoryBytes + hud.TexturesMemoryBytes,
                };
            }

            Latest = total;
            HudComplexityNotice? notice = null;
            if (now >= _popUpDeadline || noticeVisible)
            {
                if (level != HudComplexityWarning.None)
                {
                    // The most complex HUD object, shown once unless the object or its warning changes.
                    if (_reported.ObjectId != report.ObjectId || _reportedWarning != level)
                    {
                        notice = new HudComplexityNotice(level, report.ObjectId, reportIndex);
                        _reported = report;
                        _reportedWarning = level;
                    }
                }
                else
                {
                    if (_reported.ObjectId != Guid.Empty)
                    {
                        _reported = default;
                        _reportedWarning = HudComplexityWarning.None;
                    }

                    level = WarningType(total, _reported, limits);
                    if (level != HudComplexityWarning.None && _reportedWarning != level)
                    {
                        notice = new HudComplexityNotice(level, Guid.Empty, -1);
                    }

                    _reported = total;
                    _reportedWarning = level;
                }
            }

            if (notice is not null)
            {
                // displayHUDNotification resets the pop-up timer.
                _popUpDeadline = now + popUpDelaySeconds;
            }

            return notice;
        }
    }
}
