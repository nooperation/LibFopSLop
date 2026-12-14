using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Converts between an object's quaternion rotation and the viewer build floater's Euler degrees.
    /// The conversion is a direct port of LLQuaternion::getEulerAngles (indra/llmath/llquaternion.cpp)
    /// and LLMatrix3::setRot (indra/llmath/m3math.cpp): roll rotates about X, pitch about the old Y, and
    /// yaw about the original Z (the matrix is Rz * Ry * Rx for a column vector). The build floater
    /// displays those three angles in degrees (llpanelobject.cpp).
    /// </summary>
    public static class SecondLifeRotation
    {
        /// <summary>GIMBAL_THRESHOLD from indra/llmath/llmath.h (0.025 degrees from +/-90).</summary>
        private const float GimbalThreshold = 0.000436f;

        private const float DegreesPerRadian = 180f / MathF.PI;
        private const float RadiansPerDegree = MathF.PI / 180f;

        /// <summary>
        /// Returns roll/pitch/yaw in degrees for a normalized or unnormalized finite quaternion.
        /// A zero or non-finite quaternion yields zero, which matches the identity display.
        /// </summary>
        public static Vector3 ToEulerDegrees(Quaternion rotation)
        {
            var lengthSquared = rotation.LengthSquared();
            if (float.IsFinite(lengthSquared) == false || lengthSquared < 0.000001f)
            {
                return Vector3.Zero;
            }

            var inverseLength = 1f / MathF.Sqrt(lengthSquared);
            var x = rotation.X * inverseLength;
            var y = rotation.Y * inverseLength;
            var z = rotation.Z * inverseLength;
            var w = rotation.W * inverseLength;

            var sx = 2 * (x * w - y * z); // sine of roll
            var sy = 2 * (y * w + x * z); // sine of pitch
            var ys = w * w - y * y; // intermediate cosine 1
            var xz = x * x - z * z; // intermediate cosine 2
            var cx = ys - xz; // cosine of roll
            var cy = MathF.Sqrt(sx * sx + cx * cx); // cosine of pitch
            float roll;
            float pitch;
            float yaw;
            if (cy > GimbalThreshold)
            {
                roll = MathF.Atan2(sx, cx);
                pitch = MathF.Atan2(sy, cy);
                yaw = MathF.Atan2(2 * (z * w - x * y), ys + xz);
            }
            else if (sy > 0)
            {
                pitch = MathF.PI / 2;
                yaw = 2 * MathF.Atan2(z + x, w + y);
                roll = 0;
            }
            else
            {
                pitch = -MathF.PI / 2;
                yaw = 2 * MathF.Atan2(z - x, w - y);
                roll = 0;
            }

            return new Vector3(roll, pitch, yaw) * DegreesPerRadian;
        }

        /// <summary>
        /// The build floater display form: each extracted angle is rounded to 0.05 degrees and wrapped
        /// into 0-360 (llpanelobject.cpp getState: fmod(round(v, OBJECT_ROTATION_PRECISION)+360, 360)).
        /// </summary>
        public static Vector3 ToDisplayEulerDegrees(Quaternion rotation)
        {
            var euler = ToEulerDegrees(rotation);
            return new Vector3(WrapDegrees(euler.X), WrapDegrees(euler.Y), WrapDegrees(euler.Z));
        }

        private static float WrapDegrees(float degrees)
        {
            const float precision = 0.05f;
            var rounded = MathF.Round(degrees / precision) * precision;
            var wrapped = rounded % 360f;
            if (wrapped < 0)
            {
                wrapped += 360f;
            }

            // Avoid displaying "-0"; the official fmod(+360) result is positive zero.
            return wrapped == 0 ? 0f : wrapped;
        }

        /// <summary>
        /// Builds the quaternion for build-floater roll/pitch/yaw degrees. The matrix entries are
        /// LLMatrix3::setRot's rows in the same layout System.Numerics' quaternion conversion expects;
        /// the result is normalized and has the same rotation as the viewer's setEulerAngles.
        /// </summary>
        public static Quaternion FromEulerDegrees(Vector3 degrees)
        {
            if (float.IsFinite(degrees.X) == false
                || float.IsFinite(degrees.Y) == false
                || float.IsFinite(degrees.Z) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(degrees), "Euler angles must be finite.");
            }

            var roll = degrees.X * RadiansPerDegree;
            var pitch = degrees.Y * RadiansPerDegree;
            var yaw = degrees.Z * RadiansPerDegree;
            var cx = MathF.Cos(roll);
            var sx = MathF.Sin(roll);
            var cy = MathF.Cos(pitch);
            var sy = MathF.Sin(pitch);
            var cz = MathF.Cos(yaw);
            var sz = MathF.Sin(yaw);
            var cxsy = cx * sy;
            var sxsy = sx * sy;

            var matrix = new Matrix4x4
            {
                M11 = cy * cz,
                M12 = sxsy * cz + cx * sz,
                M13 = -cxsy * cz + sx * sz,
                M21 = -cy * sz,
                M22 = -sxsy * sz + cx * cz,
                M23 = cxsy * sz + sx * cz,
                M31 = sy,
                M32 = -sx * cy,
                M33 = cx * cy,
                M44 = 1,
            };
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(matrix));
        }
    }
}
