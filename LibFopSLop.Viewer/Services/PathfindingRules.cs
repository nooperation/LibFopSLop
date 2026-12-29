using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What may be changed on pathfinding linksets, and what a change also does (llpathfindinglinkset.cpp, llpathfindinglinksetlist.cpp).</summary>
    public static class PathfindingRules
    {
        public static IReadOnlyList<PathfindingLinksetUse> Uses { get; } =
        [
            PathfindingLinksetUse.Walkable,
            PathfindingLinksetUse.StaticObstacle,
            PathfindingLinksetUse.DynamicObstacle,
            PathfindingLinksetUse.MaterialVolume,
            PathfindingLinksetUse.ExclusionVolume,
            PathfindingLinksetUse.DynamicPhantom,
        ];

        public static string UseName(PathfindingLinksetUse use) => use switch
        {
            PathfindingLinksetUse.Walkable => "Walkable",
            PathfindingLinksetUse.StaticObstacle => "Static obstacle",
            PathfindingLinksetUse.DynamicObstacle => "Movable obstacle",
            PathfindingLinksetUse.MaterialVolume => "Material volume",
            PathfindingLinksetUse.ExclusionVolume => "Exclusion volume",
            PathfindingLinksetUse.DynamicPhantom => "Movable phantom",
            _ => "Unknown",
        };

        /// <summary>The use with the official floater's note on what stands in the way of changing it.</summary>
        public static string UseText(PathfindingLinkset linkset) => (linkset.Modifiable, linkset.CanBeVolume) switch
        {
            (true, true) => UseName(linkset.Use),
            (false, true) => $"{UseName(linkset.Use)} (restricted)",
            (true, false) => $"{UseName(linkset.Use)} (concave)",
            (false, false) => $"{UseName(linkset.Use)} (restricted, concave)",
        };

        /// <summary>The uses that at least one of the linksets can take (LLPathfindingLinksetList::determinePossibleStates).</summary>
        public static IReadOnlyList<PathfindingLinksetUse> PossibleUses(IReadOnlyCollection<PathfindingLinkset> linksets) =>
            [.. Uses.Where(use => linksets.Any(linkset => CanTake(linkset, use)))];

        private static bool CanTake(PathfindingLinkset linkset, PathfindingLinksetUse use) =>
            (linkset.Modifiable || IsPhantom(use) == IsPhantom(linkset.Use)) && (linkset.CanBeVolume || IsVolume(use) == false);

        /// <summary>What to ask before the change (LLFloaterPathfindingLinksets::applyEdit); null when it does nothing unexpected.</summary>
        public static string? Warning(IReadOnlyCollection<PathfindingLinkset> linksets, PathfindingLinksetUse use)
        {
            var parts = new List<string>();
            if (linksets.Any(linkset => linkset.Modifiable && IsPhantom(linkset.Use) != IsPhantom(use)))
            {
                parts.Add(IsPhantom(use) ? "Some of these objects become phantom: you can walk through them." : "Some of these objects stop being phantom.");
            }

            if (linksets.Any(linkset => linkset.Modifiable == false && IsPhantom(linkset.Use) != IsPhantom(use)))
            {
                parts.Add($"You may not modify some of them. They become “{UseName(WithToggledPhantom(use))}” instead of “{UseName(use)}”.");
            }

            if (IsVolume(use) && linksets.Any(static linkset => linkset.CanBeVolume == false))
            {
                parts.Add($"Some have a concave shape and cannot be “{UseName(use)}”. Their use does not change.");
            }

            return parts.Count == 0 ? null : string.Join("\n\n", parts);
        }

        /// <summary>A walkability from a text box: 0 to 100, or null for text that is no number.</summary>
        public static int? ReadWalkability(string? text) => int.TryParse(text?.Trim().TrimEnd('%'), out var value) ? Math.Clamp(value, 0, 100) : null;

        private static bool IsPhantom(PathfindingLinksetUse use) =>
            use is PathfindingLinksetUse.MaterialVolume or PathfindingLinksetUse.ExclusionVolume or PathfindingLinksetUse.DynamicPhantom;

        private static bool IsVolume(PathfindingLinksetUse use) => use is PathfindingLinksetUse.MaterialVolume or PathfindingLinksetUse.ExclusionVolume;

        private static PathfindingLinksetUse WithToggledPhantom(PathfindingLinksetUse use) => use switch
        {
            PathfindingLinksetUse.Walkable => PathfindingLinksetUse.MaterialVolume,
            PathfindingLinksetUse.StaticObstacle => PathfindingLinksetUse.ExclusionVolume,
            PathfindingLinksetUse.DynamicObstacle => PathfindingLinksetUse.DynamicPhantom,
            PathfindingLinksetUse.MaterialVolume => PathfindingLinksetUse.Walkable,
            PathfindingLinksetUse.ExclusionVolume => PathfindingLinksetUse.StaticObstacle,
            _ => PathfindingLinksetUse.DynamicObstacle,
        };
    }
}
