using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// Merges client-composed wearable face materials over an avatar's baked materials. The compositor only
    /// produces a handful of body-region faces; every other face keeps whatever the appearance service sent.
    /// </summary>
    public static class SecondLifeAvatarComposition
    {
        public static IReadOnlyList<WorldSurfaceMaterial> Apply(
            IReadOnlyList<WorldSurfaceMaterial> materials,
            IReadOnlyDictionary<int, WorldSurfaceMaterial> overrides)
        {
            ArgumentNullException.ThrowIfNull(materials);
            ArgumentNullException.ThrowIfNull(overrides);
            if (overrides.Count == 0)
            {
                return materials;
            }

            var required = 0;
            foreach (var face in overrides.Keys)
            {
                required = Math.Max(required, face + 1);
            }

            var changed = materials.Count < required;
            if (changed == false)
            {
                foreach (var pair in overrides)
                {
                    if (materials[pair.Key] != pair.Value)
                    {
                        changed = true;
                        break;
                    }
                }
            }

            if (changed == false)
            {
                return materials;
            }

            var merged = new WorldSurfaceMaterial[Math.Max(materials.Count, required)];
            for (var index = 0; index < materials.Count; index++)
            {
                merged[index] = materials[index];
            }

            foreach (var pair in overrides)
            {
                merged[pair.Key] = pair.Value;
            }

            // The layers can come before the avatar's own faces do, as when signing in again
            WorldSurfaceMaterial.FillGaps(merged);

            return Array.AsReadOnly(merged);
        }
    }
}
