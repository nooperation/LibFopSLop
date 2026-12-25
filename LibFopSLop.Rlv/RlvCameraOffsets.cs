using System.Globalization;
using System.Numerics;

namespace LibFopSLop.Rlv
{
    /// <summary>
    /// The default camera as scripts set it, in the avatar's frame (x forward, y left, z up, metres). A null part
    /// leaves the user's own view alone.
    /// </summary>
    /// <param name="Eye">Eye offset from a point one metre above the avatar.</param>
    /// <param name="EyeScale">Multiplies the eye offset.</param>
    /// <param name="Focus">Focus offset from the avatar.</param>
    public readonly record struct RlvCameraOffsets(Vector3? Eye, float? EyeScale, Vector3? Focus)
    {
        public bool IsEmpty => Eye is null && EyeScale is null && Focus is null;
    }

    public enum RlvCameraMode
    {
        /// <summary>Back to the default view behind the avatar.</summary>
        Reset,
        ThirdPerson,
        Mouselook,
    }

    /// <summary>A vector option, written back the way scripts send it (<c>x/y/z</c>).</summary>
    internal sealed record RlvOffset(float X, float Y, float Z)
    {
        public Vector3 ToVector()
        {
            return new Vector3(X, Y, Z);
        }

        public override string ToString()
        {
            return string.Create(CultureInfo.InvariantCulture, $"{X}/{Y}/{Z}");
        }
    }
}
