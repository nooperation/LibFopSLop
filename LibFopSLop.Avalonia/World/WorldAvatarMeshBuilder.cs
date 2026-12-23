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
            int materialCount,
            bool coarse = false)
        {
            if (worldObject.AvatarGeometry is { } geometry)
            {
                AddGeometry(vertices, indices, geometry, transform, firstMaterialSlot, materialCount);
                return;
            }

            // The coarse doll is lite mode's far stand-in (WorldAvatarProxyBuilder): no neck or hands, limbs as
            // 3 x 5 spindles and the head and trunk as 4 x 6 ellipsoids, 297 vertices and 384 triangles against
            // 882 and 1,344. At the distance a proxy is shown (beyond the nearest 24 avatars) it covers a few dozen
            // pixels.
            var trunkLatitudes = coarse ? 4 : DefaultLatitudeSegments;
            var trunkLongitudes = coarse ? 6 : DefaultLongitudeSegments;
            var limbLatitudes = coarse ? 3 : DefaultLatitudeSegments;
            var limbLongitudes = coarse ? 5 : DefaultLongitudeSegments;

            var skin = new Vector4(0.72f, 0.56f, 0.44f, 1);
            var clothing = new Vector4(0.18f, 0.32f, 0.52f, 1);
            var darkClothing = new Vector4(0.12f, 0.16f, 0.24f, 1);
            var headSlot = ResolveMaterialSlot(8, firstMaterialSlot, materialCount);
            var upperSlot = ResolveMaterialSlot(9, firstMaterialSlot, materialCount);
            var lowerSlot = ResolveMaterialSlot(10, firstMaterialSlot, materialCount);
            var proportions = worldObject.Avatar ?? WorldAvatarProportions.Neutral;
            var shoulders = proportions.ShoulderScale;
            var hips = proportions.HipWidthScale;
            var hipLength = proportions.HipLengthScale;
            var torso = proportions.TorsoScale;
            var legs = proportions.LegScale;
            var arms = proportions.ArmScale;
            var neckLength = proportions.NeckLengthScale;
            var neckThickness = proportions.NeckThicknessScale;
            var head = proportions.HeadScale;
            var headLength = proportions.HeadLengthScale;
            var hands = proportions.HandScale;
            var feet = proportions.FootScale;
            var belly = proportions.BellyScale;

            var neckRise = (neckLength - 1) * 0.03f;
            var torsoRise = (torso - 1) * 0.03f;
            var headCenter = 0.62f + neckRise + torsoRise;
            AddTrunk(new Vector3(0.13f * head, 0.11f * head, 0.16f * head * headLength), Quaternion.Identity, new Vector3(0, 0, headCenter), skin, headSlot);
            if (coarse == false)
            {
                AddPart(new Vector3(0.065f * neckThickness, 0.065f * neckThickness, 0.09f), Quaternion.Identity, new Vector3(0, 0, 0.47f + neckRise * 0.5f + torsoRise * 0.5f), skin, upperSlot);
            }

            AddTrunk(new Vector3(0.205f * shoulders, 0.11f * belly, 0.29f * torso), Quaternion.Identity, new Vector3(0, 0, 0.22f + torsoRise), clothing, upperSlot);
            AddTrunk(new Vector3(0.17f * hips, 0.105f, 0.14f * hipLength), Quaternion.Identity, new Vector3(0, 0, -0.035f - (hipLength - 1) * 0.02f), darkClothing, lowerSlot);

            var leftArmRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2);
            var rightArmRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
            var shoulderX = 0.22f * shoulders;
            var armCenter = 0.28f + torsoRise * 1.5f - (arms - 1) * 0.05f;
            var handCenter = 0.12f + torsoRise * 1.5f - (arms - 1) * 0.15f;
            AddPart(new Vector3(0.07f, 0.07f, 0.2f * arms), leftArmRotation, new Vector3(-shoulderX, 0, armCenter), skin, upperSlot);
            AddPart(new Vector3(0.07f, 0.07f, 0.2f * arms), rightArmRotation, new Vector3(shoulderX, 0, armCenter), skin, upperSlot);
            if (coarse == false)
            {
                AddPart(new Vector3(0.055f * hands, 0.06f * hands, 0.07f * hands), Quaternion.Identity, new Vector3(-shoulderX - 0.17f, 0, handCenter), skin, upperSlot);
                AddPart(new Vector3(0.055f * hands, 0.06f * hands, 0.07f * hands), Quaternion.Identity, new Vector3(shoulderX + 0.17f, 0, handCenter), skin, upperSlot);
            }

            var thighX = 0.1f * hips;
            var thighCenter = -0.19f - (legs - 1) * 0.03f;
            var calfCenter = -0.38f - (legs - 1) * 0.06f;
            var footCenter = -0.49f - (legs - 1) * 0.09f;
            AddPart(new Vector3(0.095f * hips, 0.09f, 0.22f * legs), Quaternion.Identity, new Vector3(-thighX, 0, thighCenter), darkClothing, lowerSlot);
            AddPart(new Vector3(0.095f * hips, 0.09f, 0.22f * legs), Quaternion.Identity, new Vector3(thighX, 0, thighCenter), darkClothing, lowerSlot);
            AddPart(new Vector3(0.07f, 0.075f, 0.16f * legs), Quaternion.Identity, new Vector3(-thighX, 0, calfCenter), darkClothing, lowerSlot);
            AddPart(new Vector3(0.07f, 0.075f, 0.16f * legs), Quaternion.Identity, new Vector3(thighX, 0, calfCenter), darkClothing, lowerSlot);
            AddPart(new Vector3(0.13f * feet, 0.065f * feet, 0.055f * feet), Quaternion.Identity, new Vector3(-thighX, 0.035f, footCenter), darkClothing, lowerSlot);
            AddPart(new Vector3(0.13f * feet, 0.065f * feet, 0.055f * feet), Quaternion.Identity, new Vector3(thighX, 0.035f, footCenter), darkClothing, lowerSlot);

            void AddPart(Vector3 radii, Quaternion rotation, Vector3 position, Vector4 color, int materialSlot)
            {
                AddEllipsoid(vertices, indices, Vector3.Zero, radii, rotation, position, transform, color, materialSlot, limbLatitudes, limbLongitudes);
            }

            void AddTrunk(Vector3 radii, Quaternion rotation, Vector3 position, Vector4 color, int materialSlot)
            {
                AddEllipsoid(vertices, indices, Vector3.Zero, radii, rotation, position, transform, color, materialSlot, trunkLatitudes, trunkLongitudes);
            }
        }

        private static void AddGeometry(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldAvatarGeometry geometry,
            Matrix4x4 transform,
            int firstMaterialSlot,
            int materialCount)
        {
            if (geometry.Normals.Length != geometry.Positions.Length
                || geometry.TextureCoordinates.Length != geometry.Positions.Length
                || geometry.MaterialSlots.Length != geometry.Positions.Length)
            {
                return;
            }

            Matrix4x4.Invert(transform, out var inverseTransform);
            var normalTransform = Matrix4x4.Transpose(inverseTransform);
            var first = checked((uint)vertices.Count);
            for (var index = 0; index < geometry.Positions.Length; index++)
            {
                var position = Vector3.Transform(geometry.Positions[index], transform);
                var normal = Vector3.TransformNormal(geometry.Normals[index], normalTransform);
                if (normal.LengthSquared() < 0.000001f)
                {
                    normal = Vector3.UnitZ;
                }

                vertices.Add(new WorldVertex(
                    SecondLifeCoordinates.ToRenderPosition(position),
                    Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(normal)),
                    geometry.TextureCoordinates[index],
                    Vector4.One)
                {
                    MaterialSlot = firstMaterialSlot + Math.Clamp(geometry.MaterialSlots[index], 0, Math.Max(0, materialCount - 1)),
                });
            }

            foreach (var index in geometry.Indices)
            {
                if (index < geometry.Positions.Length)
                {
                    indices.Add(first + index);
                }
            }
        }

        private static int ResolveMaterialSlot(int faceIndex, int firstMaterialSlot, int materialCount)
        {
            return faceIndex < materialCount ? firstMaterialSlot + faceIndex : firstMaterialSlot;
        }

        private const int DefaultLatitudeSegments = 6;
        private const int DefaultLongitudeSegments = 8;

        private static void AddEllipsoid(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 center,
            Vector3 radii,
            Quaternion rotation,
            Vector3 position,
            Matrix4x4 transform,
            Vector4 color,
            int materialSlot,
            int latitudeSegments,
            int longitudeSegments)
        {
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
            for (var latitude = 0; latitude <= latitudeSegments; latitude++)
            {
                var polarAngle = MathF.PI * latitude / latitudeSegments;
                var ringRadius = MathF.Sin(polarAngle);
                var vertical = MathF.Cos(polarAngle);
                for (var longitude = 0; longitude <= longitudeSegments; longitude++)
                {
                    var azimuth = 2 * MathF.PI * longitude / longitudeSegments;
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
                        longitude / (float)longitudeSegments,
                        1 - latitude / (float)latitudeSegments);
                    AddVertex(vertices, transformedPosition, transformedNormal, textureCoordinate, color, materialSlot);
                }
            }

            var verticesPerRing = longitudeSegments + 1;
            for (var latitude = 0; latitude < latitudeSegments; latitude++)
            {
                for (var longitude = 0; longitude < longitudeSegments; longitude++)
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
