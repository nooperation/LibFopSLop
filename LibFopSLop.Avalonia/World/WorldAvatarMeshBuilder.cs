using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    internal static class WorldAvatarMeshBuilder
    {
        public static void Add(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            Matrix4x4 transform,
            int firstMaterialSlot,
            int materialCount)
        {
            var skin = new Vector4(0.72f, 0.56f, 0.44f, 1);
            var clothing = new Vector4(0.18f, 0.32f, 0.52f, 1);
            var darkClothing = new Vector4(0.12f, 0.16f, 0.24f, 1);
            var headSlot = ResolveMaterialSlot(8, firstMaterialSlot, materialCount);
            var upperSlot = ResolveMaterialSlot(9, firstMaterialSlot, materialCount);
            var lowerSlot = ResolveMaterialSlot(10, firstMaterialSlot, materialCount);

            AddEllipsoid(vertices, indices, Vector3.Zero, new Vector3(0.13f, 0.11f, 0.16f), Quaternion.Identity, new Vector3(0, 0, 0.62f), transform, skin, headSlot);
            AddEllipsoid(vertices, indices, Vector3.Zero, new Vector3(0.065f, 0.065f, 0.09f), Quaternion.Identity, new Vector3(0, 0, 0.47f), transform, skin, upperSlot);
            AddEllipsoid(vertices, indices, Vector3.Zero, new Vector3(0.205f, 0.11f, 0.29f), Quaternion.Identity, new Vector3(0, 0, 0.22f), transform, clothing, upperSlot);
            AddEllipsoid(vertices, indices, Vector3.Zero, new Vector3(0.17f, 0.105f, 0.14f), Quaternion.Identity, new Vector3(0, 0, -0.035f), transform, darkClothing, lowerSlot);

            var leftArmRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2);
            var rightArmRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
            AddEllipsoid(vertices, indices, Vector3.Zero, new Vector3(0.07f, 0.07f, 0.2f), leftArmRotation, new Vector3(-0.22f, 0, 0.28f), transform, skin, upperSlot);
            AddEllipsoid(vertices, indices, Vector3.Zero, new Vector3(0.07f, 0.07f, 0.2f), rightArmRotation, new Vector3(0.22f, 0, 0.28f), transform, skin, upperSlot);
            AddEllipsoid(vertices, indices, Vector3.Zero, new Vector3(0.055f, 0.06f, 0.07f), Quaternion.Identity, new Vector3(-0.39f, 0, 0.12f), transform, skin, upperSlot);
            AddEllipsoid(vertices, indices, Vector3.Zero, new Vector3(0.055f, 0.06f, 0.07f), Quaternion.Identity, new Vector3(0.39f, 0, 0.12f), transform, skin, upperSlot);

            AddEllipsoid(vertices, indices, Vector3.Zero, new Vector3(0.095f, 0.09f, 0.22f), Quaternion.Identity, new Vector3(-0.1f, 0, -0.19f), transform, darkClothing, lowerSlot);
            AddEllipsoid(vertices, indices, Vector3.Zero, new Vector3(0.095f, 0.09f, 0.22f), Quaternion.Identity, new Vector3(0.1f, 0, -0.19f), transform, darkClothing, lowerSlot);
            AddEllipsoid(vertices, indices, Vector3.Zero, new Vector3(0.07f, 0.075f, 0.16f), Quaternion.Identity, new Vector3(-0.1f, 0, -0.38f), transform, darkClothing, lowerSlot);
            AddEllipsoid(vertices, indices, Vector3.Zero, new Vector3(0.07f, 0.075f, 0.16f), Quaternion.Identity, new Vector3(0.1f, 0, -0.38f), transform, darkClothing, lowerSlot);
            AddEllipsoid(vertices, indices, Vector3.Zero, new Vector3(0.13f, 0.065f, 0.055f), Quaternion.Identity, new Vector3(-0.1f, 0.035f, -0.49f), transform, darkClothing, lowerSlot);
            AddEllipsoid(vertices, indices, Vector3.Zero, new Vector3(0.13f, 0.065f, 0.055f), Quaternion.Identity, new Vector3(0.1f, 0.035f, -0.49f), transform, darkClothing, lowerSlot);
        }

        private static int ResolveMaterialSlot(int faceIndex, int firstMaterialSlot, int materialCount)
        {
            return faceIndex < materialCount ? firstMaterialSlot + faceIndex : firstMaterialSlot;
        }

        private static void AddEllipsoid(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 center,
            Vector3 radii,
            Quaternion rotation,
            Vector3 position,
            Matrix4x4 transform,
            Vector4 color,
            int materialSlot)
        {
            const int LatitudeSegments = 6;
            const int LongitudeSegments = 8;
            var partTransform = Matrix4x4.CreateScale(radii)
                * Matrix4x4.CreateFromQuaternion(rotation)
                * Matrix4x4.CreateTranslation(position + center)
                * transform;
            if (Matrix4x4.Invert(partTransform, out var inverseTransform) == false)
            {
                throw new InvalidOperationException("Avatar proxy transform is not invertible.");
            }

            var normalTransform = Matrix4x4.Transpose(inverseTransform);
            var first = checked((uint)vertices.Count);
            for (var latitude = 0; latitude <= LatitudeSegments; latitude++)
            {
                var polarAngle = MathF.PI * latitude / LatitudeSegments;
                var ringRadius = MathF.Sin(polarAngle);
                var vertical = MathF.Cos(polarAngle);
                for (var longitude = 0; longitude <= LongitudeSegments; longitude++)
                {
                    var azimuth = 2 * MathF.PI * longitude / LongitudeSegments;
                    var normal = new Vector3(ringRadius * MathF.Cos(azimuth), ringRadius * MathF.Sin(azimuth), vertical);
                    var transformedPosition = Vector3.Transform(normal, partTransform);
                    var transformedNormal = Vector3.TransformNormal(normal, normalTransform);
                    if (transformedNormal.LengthSquared() < 0.000001f)
                    {
                        transformedNormal = Vector3.UnitZ;
                    }
                    else
                    {
                        transformedNormal = Vector3.Normalize(transformedNormal);
                    }

                    var textureCoordinate = new Vector2(
                        longitude / (float)LongitudeSegments,
                        1 - latitude / (float)LatitudeSegments);
                    AddVertex(vertices, transformedPosition, transformedNormal, textureCoordinate, color, materialSlot);
                }
            }

            var verticesPerRing = LongitudeSegments + 1;
            for (var latitude = 0; latitude < LatitudeSegments; latitude++)
            {
                for (var longitude = 0; longitude < LongitudeSegments; longitude++)
                {
                    var top = first + checked((uint)(latitude * verticesPerRing + longitude));
                    var bottom = top + checked((uint)verticesPerRing);
                    indices.Add(top);
                    indices.Add(bottom);
                    indices.Add(bottom + 1);
                    indices.Add(top);
                    indices.Add(bottom + 1);
                    indices.Add(top + 1);
                }
            }
        }

        private static void AddVertex(List<WorldVertex> vertices, Vector3 position, Vector3 normal, Vector2 textureCoordinate, Vector4 color, int materialSlot)
        {
            vertices.Add(new WorldVertex(
                SecondLifeCoordinates.ToRenderPosition(position),
                Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(normal)),
                textureCoordinate,
                color)
            {
                MaterialSlot = materialSlot,
            });
        }
    }
}
