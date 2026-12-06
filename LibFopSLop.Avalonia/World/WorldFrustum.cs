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
        private readonly WorldFrustumPlane[] _planes;

        private WorldFrustum(WorldFrustumPlane[] planes)
        {
            _planes = planes;
        }

        public static WorldFrustum FromViewProjection(Matrix4x4 viewProjection)
        {
            return new WorldFrustum(
            [
                CreatePlane(viewProjection.M14 + viewProjection.M11, viewProjection.M24 + viewProjection.M21, viewProjection.M34 + viewProjection.M31, viewProjection.M44 + viewProjection.M41),
                CreatePlane(viewProjection.M14 - viewProjection.M11, viewProjection.M24 - viewProjection.M21, viewProjection.M34 - viewProjection.M31, viewProjection.M44 - viewProjection.M41),
                CreatePlane(viewProjection.M14 + viewProjection.M12, viewProjection.M24 + viewProjection.M22, viewProjection.M34 + viewProjection.M32, viewProjection.M44 + viewProjection.M42),
                CreatePlane(viewProjection.M14 - viewProjection.M12, viewProjection.M24 - viewProjection.M22, viewProjection.M34 - viewProjection.M32, viewProjection.M44 - viewProjection.M42),
                CreatePlane(viewProjection.M13, viewProjection.M23, viewProjection.M33, viewProjection.M43),
                CreatePlane(viewProjection.M14 - viewProjection.M13, viewProjection.M24 - viewProjection.M23, viewProjection.M34 - viewProjection.M33, viewProjection.M44 - viewProjection.M43),
            ]);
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

            foreach (var plane in _planes)
            {
                if (plane.SignedDistance(center) < -radius)
                {
                    return false;
                }
            }

            return true;
        }

        private static WorldFrustumPlane CreatePlane(float x, float y, float z, float distance)
        {
            var normal = new Vector3(x, y, z);
            var length = normal.Length();
            if (length < 0.000001f)
            {
                return new WorldFrustumPlane(Vector3.Zero, float.PositiveInfinity);
            }

            return new WorldFrustumPlane(normal / length, distance / length);
        }
    }
}
