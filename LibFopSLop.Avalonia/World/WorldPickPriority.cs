namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// LLToolPie::handleMouseDown's transparent-versus-visible pick priority
    /// (lltoolpie.cpp:118-169). The left button always computes both picks; a transparent
    /// attachment or actionable surface wins, then a visible attachment or actionable surface,
    /// and a plain transparent pick is the default (movement, floors, glass).
    /// </summary>
    public static class WorldPickPriority
    {
        public static bool ChooseTransparentPick(
            bool transparentIsAttachment,
            bool transparentActionable,
            bool visibleIsAttachment,
            bool visibleActionable)
        {
            // 1. Transparent attachment.
            if (transparentIsAttachment == true)
            {
                return true;
            }

            // 2. Transparent actionable.
            if (transparentActionable == true)
            {
                return true;
            }

            // 3. Visible attachment.
            if (visibleIsAttachment == true)
            {
                return false;
            }

            // 4. Visible actionable.
            if (visibleActionable == true)
            {
                return false;
            }

            // 5. Default: transparent.
            return true;
        }
    }
}
