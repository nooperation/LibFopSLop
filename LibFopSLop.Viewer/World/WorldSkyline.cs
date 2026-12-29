using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Ultra-lite draws 48 m of the world, and a street ended in bare sky. Large objects go on to a longer distance: they are
    /// few (some 1,700 of 20,000 around the middle of a busy city) and cheap from there, as the detail falls with the distance.
    /// What is see-through is left out. Their textures come last and at 128 pixels; until then they show the average colour
    /// (<see cref="TextureColors"/>).
    /// </summary>
    internal static class WorldSkyline
    {
        public const float DefaultDistance = 256f;

        /// <summary>Half the diagonal an object needs in metres, about 12 pixels at 256 m.</summary>
        public const float MinimumRadius = 5f;

        private static float s_distance;

        /// <summary>How far large objects are drawn; 0 when they end with everything else.</summary>
        public static float Distance
        {
            get => Volatile.Read(ref s_distance);
            set => Volatile.Write(ref s_distance, float.IsFinite(value) ? Math.Clamp(value, 0f, 512f) : 0f);
        }

        /// <summary>
        /// Where the build measures the skyline from: the middle of the 48 m cube the camera is in. Measured from the camera
        /// itself, each build had some large objects crossing the far edge, and every cell they stand in was put together again.
        /// </summary>
        public static Vector3 BuildCentre(Vector3 camera) => new(
            (MathF.Floor(camera.X / BuildStep) + 0.5f) * BuildStep,
            (MathF.Floor(camera.Y / BuildStep) + 0.5f) * BuildStep,
            (MathF.Floor(camera.Z / BuildStep) + 0.5f) * BuildStep);

        internal const float BuildStep = 48f;

        /// <summary>The far plane for a draw distance, with the room behind it that every view has.</summary>
        public static float FarPlane(float drawDistance) => FarPlane(drawDistance, Distance);

        internal static float FarPlane(float drawDistance, float skyline) => MathF.Max(drawDistance, skyline) + 64f;

        /// <summary>How far an object of this size is drawn when everything else ends at <paramref name="ordinary"/>.</summary>
        public static float Reach(float radius, float ordinary) => Reach(radius, ordinary, Distance);

        internal static float Reach(float radius, float ordinary, float skyline) =>
            radius >= MinimumRadius ? MathF.Max(ordinary, skyline) : ordinary;

        /// <summary>True when an object or a batch of this size at this distance is part of the skyline.</summary>
        /// <param name="distance">From the camera to its centre.</param>
        public static bool Includes(float distance, float radius) => Includes(distance, radius, Distance);

        internal static bool Includes(float distance, float radius, float skyline) =>
            skyline > 0f && radius >= MinimumRadius && distance - radius <= skyline;

        public static bool Includes(Vector3 camera, Vector3 position, Vector3 scale) =>
            Distance > 0f && Includes(Vector3.Distance(camera, position), scale.Length() * 0.5f);
    }
}
