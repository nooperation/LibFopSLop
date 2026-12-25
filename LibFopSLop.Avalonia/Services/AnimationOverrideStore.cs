using System.Text.Json;
using LibFopSLop.Client.Animations;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>The user's animation sets and which of them is in use; one file in the account's folder.</summary>
    public sealed class AnimationOverrideStore
    {
        public const string FileName = "animation_overrides.json";

        private static readonly JsonSerializerOptions s_options = new() { WriteIndented = true };

        public bool Enabled { get; set; }

        /// <summary>The name of the set in use.</summary>
        public string Selected { get; set; } = string.Empty;

        public List<AnimationOverrideSet> Sets { get; set; } = [];

        /// <summary>The selected set, else the first one.</summary>
        public AnimationOverrideSet? Current()
        {
            return Find(Selected) ?? Sets.FirstOrDefault();
        }

        public AnimationOverrideSet? Find(string name)
        {
            return Sets.FirstOrDefault(set => string.Equals(set.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Adds a set and selects it. A name that is taken gets a number.</summary>
        public void Add(AnimationOverrideSet set)
        {
            var name = string.IsNullOrWhiteSpace(set.Name) ? "My animations" : set.Name.Trim();
            set.Name = name;
            for (var number = 2; Find(set.Name) is not null; number++)
            {
                set.Name = $"{name} {number}";
            }

            Sets.Add(set);
            Selected = set.Name;
        }

        public string Serialize()
        {
            return JsonSerializer.Serialize(this, s_options);
        }

        /// <summary>Reads a saved file, leaving out what is damaged. Null when it is no such file.</summary>
        public static AnimationOverrideStore? Parse(string json)
        {
            AnimationOverrideStore? store;
            try
            {
                store = JsonSerializer.Deserialize<AnimationOverrideStore>(json, s_options);
            }
            catch (JsonException)
            {
                return null;
            }

            if (store is null)
            {
                return null;
            }

            store.Selected ??= string.Empty;
            store.Sets = [.. (store.Sets ?? []).Where(static set => set is { Name.Length: > 0, States: not null })];
            foreach (var set in store.Sets)
            {
                set.States = set.States
                    .Where(static pair => Enum.IsDefined(pair.Key) && pair.Value is { Steps: not null })
                    .ToDictionary(static pair => pair.Key, static pair => pair.Value);
                foreach (var state in set.States.Values)
                {
                    state.CycleSeconds = double.IsFinite(state.CycleSeconds) ? Math.Clamp(state.CycleSeconds, 0, 86400) : 0;
                    state.Steps = [.. state.Steps.Where(static step => step?.Animations is { Count: > 0 } animations
                        && animations.All(static animation => animation is { Name: not null } && animation.AssetId != Guid.Empty))];
                }
            }

            return store;
        }
    }
}
