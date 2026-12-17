using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    public readonly record struct WorldFrustumPlane(Vector3 Normal, float Distance)
    {
        public float SignedDistance(Vector3 point)
        {
            return Vector3.Dot(Normal, point) + Distance;
        }
    }

    public sealed class WorldFrustum
    {
        // Each plane is (normal, distance) in one Vector4, so a sphere test is Dot((center, 1), plane): one
        // SIMD dot product per plane, with the planes held inline instead of in a per-frame array.
        private readonly Vector4 _left;
        private readonly Vector4 _right;
        private readonly Vector4 _bottom;
        private readonly Vector4 _top;
        private readonly Vector4 _near;
        private readonly Vector4 _far;

        private WorldFrustum(Vector4 left, Vector4 right, Vector4 bottom, Vector4 top, Vector4 near, Vector4 far)
        {
            _left = left;
            _right = right;
            _bottom = bottom;
            _top = top;
            _near = near;
            _far = far;
        }

        public static WorldFrustum FromViewProjection(Matrix4x4 viewProjection)
        {
            return new WorldFrustum(
                CreatePlane(viewProjection.M14 + viewProjection.M11, viewProjection.M24 + viewProjection.M21, viewProjection.M34 + viewProjection.M31, viewProjection.M44 + viewProjection.M41),
                CreatePlane(viewProjection.M14 - viewProjection.M11, viewProjection.M24 - viewProjection.M21, viewProjection.M34 - viewProjection.M31, viewProjection.M44 - viewProjection.M41),
                CreatePlane(viewProjection.M14 + viewProjection.M12, viewProjection.M24 + viewProjection.M22, viewProjection.M34 + viewProjection.M32, viewProjection.M44 + viewProjection.M42),
                CreatePlane(viewProjection.M14 - viewProjection.M12, viewProjection.M24 - viewProjection.M22, viewProjection.M34 - viewProjection.M32, viewProjection.M44 - viewProjection.M42),
                CreatePlane(viewProjection.M13, viewProjection.M23, viewProjection.M33, viewProjection.M43),
                CreatePlane(viewProjection.M14 - viewProjection.M13, viewProjection.M24 - viewProjection.M23, viewProjection.M34 - viewProjection.M33, viewProjection.M44 - viewProjection.M43));
        }

        public bool IntersectsSphere(Vector3 center, float radius)
        {
            if (float.IsFinite(center.X) == false
                || float.IsFinite(center.Y) == false
                || float.IsFinite(center.Z) == false
                || float.IsFinite(radius) == false
                || radius < 0)
            {
                return false;
            }

            // "!(d < limit)" rather than "d >= limit" keeps the old reject-only-when-below semantics for a NaN
            // distance (a non-finite view projection).
            var point = new Vector4(center, 1f);
            var limit = -radius;
            return (Vector4.Dot(_left, point) < limit) == false
                && (Vector4.Dot(_right, point) < limit) == false
                && (Vector4.Dot(_bottom, point) < limit) == false
                && (Vector4.Dot(_top, point) < limit) == false
                && (Vector4.Dot(_near, point) < limit) == false
                && (Vector4.Dot(_far, point) < limit) == false;
        }

        /// <summary>
        /// LLCamera::AABBInFrustumNoFarClip: true when the axis-aligned box centre ± halfExtent is not
        /// entirely outside any of the side or near planes (the far plane is ignored).
        /// </summary>
        public bool IntersectsBoxNoFarClip(Vector3 center, float halfExtent)
        {
            if (float.IsFinite(center.X) == false
                || float.IsFinite(center.Y) == false
                || float.IsFinite(center.Z) == false
                || float.IsFinite(halfExtent) == false
                || halfExtent < 0)
            {
                return false;
            }

            var point = new Vector4(center, 1f);
            return BoxOutside(_left, point, halfExtent) == false
                && BoxOutside(_right, point, halfExtent) == false
                && BoxOutside(_bottom, point, halfExtent) == false
                && BoxOutside(_top, point, halfExtent) == false
                && BoxOutside(_near, point, halfExtent) == false;
        }

        private static bool BoxOutside(Vector4 plane, Vector4 center, float halfExtent)
        {
            // The box corner furthest along the plane normal is halfExtent * (|nx| + |ny| + |nz|) away.
            var reach = halfExtent * (MathF.Abs(plane.X) + MathF.Abs(plane.Y) + MathF.Abs(plane.Z));
            return Vector4.Dot(plane, center) < -reach;
        }

        private static Vector4 CreatePlane(float x, float y, float z, float distance)
        {
            var normal = new Vector3(x, y, z);
            var length = normal.Length();
            if (length < 0.000001f)
            {
                // A degenerate plane never rejects: dot = 0·xyz + ∞ = +∞.
                return new Vector4(0, 0, 0, float.PositiveInfinity);
            }

            return new Vector4(normal / length, distance / length);
        }
    }
}
