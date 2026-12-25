using System.Text.Json.Serialization;

namespace LibFopSLop.Client.Animations
{
    /// <summary>What an avatar is doing, as far as its built-in animations tell.</summary>
    public enum OverrideState
    {
        Standing,
        Walking,
        Running,
        Sitting,
        SittingOnGround,
        Crouching,
        CrouchWalking,
        Landing,
        SoftLanding,
        StandingUp,
        Falling,
        FlyingDown,
        FlyingUp,
        Flying,
        FlyingSlow,
        Hovering,
        Jumping,
        PreJumping,
        TurningRight,
        TurningLeft,
        Typing,
        Floating,
        SwimmingForward,
        SwimmingUp,
        SwimmingDown,

        /// <summary>Plays the whole time, next to whatever the avatar does.</summary>
        Always,
    }

    /// <summary>An animation of the inventory.</summary>
    public sealed record OverrideAnimation(string Name, Guid AssetId, Guid ItemId = default);

    /// <summary>One entry of a state's list: usually one animation, or several that play together.</summary>
    [method: JsonConstructor]
    public sealed record OverrideStep(IReadOnlyList<OverrideAnimation> Animations)
    {
        public OverrideStep(OverrideAnimation animation)
            : this([animation])
        {
        }

        [JsonIgnore]
        public string Name => string.Join(", ", Animations.Select(static animation => animation.Name));
    }

    /// <summary>The animations that take the place of one state's own.</summary>
    public sealed class OverrideStateAnimations
    {
        public List<OverrideStep> Steps { get; set; } = [];

        /// <summary>Seconds until the next entry of the list plays; 0 stays with the same one.</summary>
        public double CycleSeconds { get; set; }

        /// <summary>Picks any entry instead of the next one.</summary>
        public bool Random { get; set; }

        [JsonIgnore]
        public bool IsEmpty => Steps.Count == 0;
    }

    /// <summary>A named collection of replacement animations.</summary>
    public sealed class AnimationOverrideSet
    {
        public string Name { get; set; } = string.Empty;

        /// <summary>Also replaces the sit on an object. Off by default: furniture usually brings its own.</summary>
        public bool ReplaceSits { get; set; }

        /// <summary>Leaves the sit alone while the seat itself animates the avatar.</summary>
        public bool YieldToSeat { get; set; } = true;

        /// <summary>Plays no stands in mouselook, where they move the view and a held weapon.</summary>
        public bool NoStandsInMouselook { get; set; }

        public Dictionary<OverrideState, OverrideStateAnimations> States { get; set; } = [];

        public OverrideStateAnimations For(OverrideState state)
        {
            if (States.TryGetValue(state, out var animations) == false)
            {
                animations = new OverrideStateAnimations();
                States[state] = animations;
            }

            return animations;
        }

        public bool Has(OverrideState state)
        {
            return States.TryGetValue(state, out var animations) && animations.IsEmpty == false;
        }

        [JsonIgnore]
        public int AnimationCount => States.Values.Sum(static state => state.Steps.Sum(static step => step.Animations.Count));
    }
}
