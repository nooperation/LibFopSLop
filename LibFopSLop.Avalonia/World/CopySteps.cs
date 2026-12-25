using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Where the copies of a row go. Each is one step further than the one before it, seen from that one, and turned by the
    /// same angle more: without a turn that is a straight row, with one a ring or, with a step upwards, a spiral stair.
    /// </summary>
    public static class CopySteps
    {
        /// <summary>How far the copy with this number (the first is 1) is from the original, and how it is turned.</summary>
        public static (Vector3 Offset, Quaternion Turn) At(int number, Vector3 step, float degrees)
        {
            var offset = Vector3.Zero;
            for (var index = 0; index < number; index++)
            {
                offset += Vector3.Transform(step, TurnBy(index, degrees));
            }

            return (offset, TurnBy(number, degrees));
        }

        /// <summary>The turn that closes a ring of the original and this many copies.</summary>
        public static float RingDegrees(int copies) => 360f / (Math.Max(copies, 1) + 1);

        private static Quaternion TurnBy(int times, float degrees) =>
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, times * degrees % 360f * MathF.PI / 180f);
    }
}
