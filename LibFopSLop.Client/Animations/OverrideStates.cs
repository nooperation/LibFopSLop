using System.Collections.Frozen;

namespace LibFopSLop.Client.Animations
{
    /// <summary>
    /// The names states go by in overrider notecards and folders, and the built-in animations that show them
    /// (llanimationstates.cpp:52-166).
    /// </summary>
    public static class OverrideStates
    {
        private static readonly (OverrideState State, string Label, string[] OtherNames)[] s_names =
        [
            (OverrideState.Standing, "Standing", ["Stand.1", "Stand.2", "Stand.3"]),
            (OverrideState.Walking, "Walking", ["Walk.N"]),
            (OverrideState.Running, "Running", []),
            (OverrideState.Sitting, "Sitting", ["Sit.N"]),
            (OverrideState.SittingOnGround, "Sitting on ground", ["Sit.G"]),
            (OverrideState.Crouching, "Crouching", ["Crouch"]),
            (OverrideState.CrouchWalking, "Crouch walking", ["Walk.C"]),
            (OverrideState.Landing, "Landing", ["Land.N"]),
            (OverrideState.SoftLanding, "Soft landing", []),
            (OverrideState.StandingUp, "Standing up", ["Stand.U"]),
            (OverrideState.Falling, "Falling", []),
            (OverrideState.FlyingDown, "Flying down", ["Hover.D"]),
            (OverrideState.FlyingUp, "Flying up", ["Hover.U"]),
            (OverrideState.Flying, "Flying", ["Fly.N"]),
            (OverrideState.FlyingSlow, "Flying slow", []),
            (OverrideState.Hovering, "Hovering", ["Hover.N"]),
            (OverrideState.Jumping, "Jumping", ["Jump.N"]),
            (OverrideState.PreJumping, "Pre jumping", ["Jump.P"]),
            (OverrideState.TurningRight, "Turning right", ["Turn.R"]),
            (OverrideState.TurningLeft, "Turning left", ["Turn.L"]),
            (OverrideState.Typing, "Typing", []),
            (OverrideState.Floating, "Floating", ["Swim.H"]),
            (OverrideState.SwimmingForward, "Swimming forward", ["Swim.N"]),
            (OverrideState.SwimmingUp, "Swimming up", ["Swim.U"]),
            (OverrideState.SwimmingDown, "Swimming down", ["Swim.D"]),
            (OverrideState.Always, "Always", []),
        ];

        private static readonly FrozenDictionary<Guid, OverrideState> s_byAnimation = new Dictionary<Guid, OverrideState>
        {
            [new("2408fe9e-df1d-1d7d-f4ff-1384fa7b350f")] = OverrideState.Standing,
            [new("15468e00-3400-bb66-cecc-646d7c14458e")] = OverrideState.Standing,
            [new("370f3a20-6ca6-9971-848c-9a01bc42ae3c")] = OverrideState.Standing,
            [new("42b46214-4b44-79ae-deb8-0df61424ff4b")] = OverrideState.Standing,
            [new("f22fed8b-a5ed-2c93-64d5-bdd8b93c889f")] = OverrideState.Standing,
            [new("6ed24bd8-91aa-4b12-ccc7-c97c857ab4e0")] = OverrideState.Walking,
            [new("33339176-7ddc-9397-94a4-bf3403cbc8f5")] = OverrideState.Walking,
            [new("f5fc7433-043d-e819-8298-f519a119b688")] = OverrideState.Walking,
            [new("d60c41d2-7c24-7074-d3fa-6101cea22a51")] = OverrideState.Walking,
            [new("05ddbff8-aaa9-92a1-2b74-8fe77a29b445")] = OverrideState.Running,
            [new("1ab1b236-cd08-21e6-0cbc-0d923fc6eca2")] = OverrideState.Running,
            [new("85995026-eade-5d78-d364-94a64512cb66")] = OverrideState.Running,
            [new("1a5fe8ac-a804-8a5d-7cbd-56bd83184568")] = OverrideState.Sitting,
            [new("b1709c8d-ecd3-54a1-4f28-d55ac0840782")] = OverrideState.Sitting,
            [new("245f3c54-f1c0-bf2e-811f-46d8eeb386e7")] = OverrideState.Sitting,
            [new("1c7600d6-661f-b87b-efe2-d7421eb93c86")] = OverrideState.SittingOnGround,
            [new("1a2bd58e-87ff-0df8-0b4c-53e047b0bb6e")] = OverrideState.SittingOnGround,
            [new("201f3fdf-cb1f-dbec-201f-7333e328ae7c")] = OverrideState.Crouching,
            [new("47f5f6fb-22e5-ae44-f871-73aaaf4a6022")] = OverrideState.CrouchWalking,
            [new("7a17b059-12b2-41b1-570a-186368b6aa6f")] = OverrideState.Landing,
            [new("f4f00d6e-b9fe-9292-f4cb-0ae06ea58d57")] = OverrideState.SoftLanding,
            [new("3da1d753-028a-5446-24f3-9c9b856d9422")] = OverrideState.StandingUp,
            [new("666307d9-a860-572d-6fd4-c3ab8865c094")] = OverrideState.Falling,
            [new("20f063ea-8306-2562-0b07-5c853b37b31e")] = OverrideState.FlyingDown,
            [new("62c5de58-cb33-5743-3d07-9e4cd4352864")] = OverrideState.FlyingUp,
            [new("aec4610c-757f-bc4e-c092-c6e9caf18daf")] = OverrideState.Flying,
            [new("2b5a38b2-5e00-3a97-a495-4c826bc443e6")] = OverrideState.FlyingSlow,
            [new("4ae8016b-31b9-03bb-c401-b1ea941db41d")] = OverrideState.Hovering,
            [new("2305bd75-1ca9-b03b-1faa-b176b8a8c49e")] = OverrideState.Jumping,
            [new("7a4e87fe-de39-6fcb-6223-024b00893244")] = OverrideState.PreJumping,
            [new("2d6daa51-3192-6794-8e2e-a15f8338ec30")] = OverrideState.TurningRight,
            [new("56e0ba0d-4a9f-7f27-6117-32f2ebbf6135")] = OverrideState.TurningLeft,
            [new("c541c47f-e0c0-058b-ad1a-d6ae3a4584d9")] = OverrideState.Typing,
        }.ToFrozenDictionary();

        /// <summary>Every state, in the order lists show them.</summary>
        public static IReadOnlyList<OverrideState> All { get; } = [.. s_names.Select(static entry => entry.State)];

        public static string Label(OverrideState state)
        {
            return s_names[(int)state].Label;
        }

        /// <summary>The state a built-in animation shows, or null for any other animation.</summary>
        public static OverrideState? OfAnimation(Guid animationId)
        {
            return s_byAnimation.TryGetValue(animationId, out var state) ? state : null;
        }

        /// <summary>Finds a state by any of the names notecards and folders use.</summary>
        public static OverrideState? Parse(string name)
        {
            var wanted = name.Trim();
            foreach (var (state, label, otherNames) in s_names)
            {
                if (string.Equals(label, wanted, StringComparison.OrdinalIgnoreCase)
                    || otherNames.Contains(wanted, StringComparer.OrdinalIgnoreCase))
                {
                    return state;
                }
            }

            return null;
        }

        /// <summary>The state under water, where there is one.</summary>
        internal static OverrideState? UnderWater(OverrideState state)
        {
            return state switch
            {
                OverrideState.Hovering => OverrideState.Floating,
                OverrideState.Flying => OverrideState.SwimmingForward,
                OverrideState.FlyingUp => OverrideState.SwimmingUp,
                OverrideState.FlyingDown => OverrideState.SwimmingDown,
                _ => null,
            };
        }
    }
}
