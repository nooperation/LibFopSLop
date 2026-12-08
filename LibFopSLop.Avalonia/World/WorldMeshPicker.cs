using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    public readonly record struct WorldRay(Vector3 Origin, Vector3 Direction);

    public static class WorldMeshPicker
    {
        public static bool TryCreateRay(
            Vector2 pointerPosition,
            Vector2 viewportSize,
            Matrix4x4 viewProjection,
            out WorldRay ray)
        {
            ray = default;
            if (float.IsFinite(pointerPosition.X) == false
                || float.IsFinite(pointerPosition.Y) == false
                || float.IsFinite(viewportSize.X) == false
                || float.IsFinite(viewportSize.Y) == false
                || viewportSize.X <= 0
                || viewportSize.Y <= 0
                || Matrix4x4.Invert(viewProjection, out var inverse) == false)
            {
                return false;
            }

            var normalizedX = 2f * pointerPosition.X / viewportSize.X - 1f;
            var normalizedY = 1f - 2f * pointerPosition.Y / viewportSize.Y;
            var near = Vector4.Transform(new Vector4(normalizedX, normalizedY, 0, 1), inverse);
            var far = Vector4.Transform(new Vector4(normalizedX, normalizedY, 1, 1), inverse);
            if (MathF.Abs(near.W) < 0.000001f || MathF.Abs(far.W) < 0.000001f)
            {
                return false;
            }

            var nearPosition = new Vector3(near.X, near.Y, near.Z) / near.W;
            var farPosition = new Vector3(far.X, far.Y, far.Z) / far.W;
            var direction = farPosition - nearPosition;
            if (IsFinite(nearPosition) == false
                || IsFinite(farPosition) == false
                || direction.LengthSquared() < 0.000001f)
            {
                return false;
            }

            ray = new WorldRay(nearPosition, Vector3.Normalize(direction));
            return true;
        }

        public static bool TryPick(WorldMesh mesh, WorldRay ray, out Guid objectId)
        {
            return TryPick(mesh, ray, out objectId, out _);
        }

        /// <summary>
        /// Picks the nearest object and reports the ray distance so callers can compare hits from separate
        /// meshes, such as the static scene and the animated avatar overlay.
        /// </summary>
        public static bool TryPick(WorldMesh mesh, WorldRay ray, out Guid objectId, out float distance, bool includeTerrain = false)
        {
            ArgumentNullException.ThrowIfNull(mesh);
            objectId = Guid.Empty;
            distance = float.PositiveInfinity;
            if (IsFinite(ray.Origin) == false
                || IsFinite(ray.Direction) == false
                || ray.Direction.LengthSquared() < 0.000001f)
            {
                return false;
            }

            var nearestDistance = float.PositiveInfinity;
            var found = false;
            for (var index = 0; index + 2 < mesh.Indices.Length; index += 3)
            {
                var firstIndex = mesh.Indices[index];
                var secondIndex = mesh.Indices[index + 1];
                var thirdIndex = mesh.Indices[index + 2];
                if (firstIndex >= mesh.Vertices.Length
                    || secondIndex >= mesh.Vertices.Length
                    || thirdIndex >= mesh.Vertices.Length)
                {
                    continue;
                }

                var first = mesh.Vertices[firstIndex];
                if ((first.ObjectId == Guid.Empty && includeTerrain == false)
                    || first.ObjectId != mesh.Vertices[secondIndex].ObjectId
                    || first.ObjectId != mesh.Vertices[thirdIndex].ObjectId)
                {
                    continue;
                }

                if (TryIntersectTriangle(ray, first.Position, mesh.Vertices[secondIndex].Position, mesh.Vertices[thirdIndex].Position, out var hitDistance) == false
                    || hitDistance >= nearestDistance)
                {
                    continue;
                }

                nearestDistance = hitDistance;
                objectId = first.ObjectId;
                found = true;
            }

            if (found == false)
            {
                return false;
            }

            distance = nearestDistance;
            return true;
        }

        private static bool TryIntersectTriangle(WorldRay ray, Vector3 first, Vector3 second, Vector3 third, out float distance)
        {
            distance = 0;
            if (IsFinite(first) == false || IsFinite(second) == false || IsFinite(third) == false)
            {
                return false;
            }

            var edge1 = second - first;
            var edge2 = third - first;
            var cross = Vector3.Cross(ray.Direction, edge2);
            var determinant = Vector3.Dot(edge1, cross);
            if (MathF.Abs(determinant) < 0.000001f)
            {
                return false;
            }

            var inverseDeterminant = 1f / determinant;
            var fromFirst = ray.Origin - first;
            var barycentricU = Vector3.Dot(fromFirst, cross) * inverseDeterminant;
            if (barycentricU < 0 || barycentricU > 1)
            {
                return false;
            }

            var crossFromFirst = Vector3.Cross(fromFirst, edge1);
            var barycentricV = Vector3.Dot(ray.Direction, crossFromFirst) * inverseDeterminant;
            if (barycentricV < 0 || barycentricU + barycentricV > 1)
            {
                return false;
            }

            distance = Vector3.Dot(edge2, crossFromFirst) * inverseDeterminant;
            return float.IsFinite(distance) && distance >= 0;
        }

        private static bool IsFinite(Vector3 value)
        {
            return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
        }
    }
}
