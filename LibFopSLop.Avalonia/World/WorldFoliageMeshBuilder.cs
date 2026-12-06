using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    internal static class WorldFoliageMeshBuilder
    {
        public static void Add(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            Matrix4x4 objectTransform)
        {
            if (worldObject.Shape == WorldPrimitiveShape.Grass)
            {
                AddGrass(vertices, indices, worldObject, objectTransform);
                return;
            }

            AddTree(vertices, indices, worldObject, objectTransform);
        }

        private static void AddTree(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            Matrix4x4 transform)
        {
            var variation = worldObject.Variant % 5;
            var trunkColor = new Vector4(0.28f, 0.16f, 0.07f, 1);
            var leafColor = variation switch
            {
                1 => new Vector4(0.16f, 0.42f, 0.12f, 1),
                2 => new Vector4(0.28f, 0.48f, 0.12f, 1),
                3 => new Vector4(0.38f, 0.34f, 0.09f, 1),
                4 => new Vector4(0.12f, 0.34f, 0.18f, 1),
                _ => new Vector4(0.2f, 0.46f, 0.14f, 1),
            };
            AddBox(
                vertices,
                indices,
                new Vector3(-0.08f, -0.08f, -0.5f),
                new Vector3(0.08f, 0.08f, 0.2f),
                transform,
                trunkColor);
            AddCrossedPlanes(
                vertices,
                indices,
                new Vector3(0, 0, 0.18f),
                new Vector2(0.65f + variation * 0.04f, 0.82f),
                transform,
                leafColor);
        }

        private static void AddGrass(
            List<WorldVertex> vertices,
            List<uint> indices,
            WorldSceneObject worldObject,
            Matrix4x4 transform)
        {
            var variation = worldObject.Variant % 4;
            var color = variation switch
            {
                1 => new Vector4(0.28f, 0.52f, 0.12f, 1),
                2 => new Vector4(0.46f, 0.5f, 0.14f, 1),
                3 => new Vector4(0.18f, 0.4f, 0.16f, 1),
                _ => new Vector4(0.22f, 0.48f, 0.1f, 1),
            };
            AddCrossedPlanes(
                vertices,
                indices,
                new Vector3(0, 0, -0.5f),
                new Vector2(0.5f, 1),
                transform,
                color);
        }

        private static void AddCrossedPlanes(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 bottomCenter,
            Vector2 halfSize,
            Matrix4x4 transform,
            Vector4 color)
        {
            AddDoubleSidedQuad(
                vertices,
                indices,
                bottomCenter + new Vector3(-halfSize.X, 0, 0),
                bottomCenter + new Vector3(halfSize.X, 0, 0),
                bottomCenter + new Vector3(halfSize.X, 0, halfSize.Y * 2),
                bottomCenter + new Vector3(-halfSize.X, 0, halfSize.Y * 2),
                transform,
                color);
            AddDoubleSidedQuad(
                vertices,
                indices,
                bottomCenter + new Vector3(0, -halfSize.X, 0),
                bottomCenter + new Vector3(0, halfSize.X, 0),
                bottomCenter + new Vector3(0, halfSize.X, halfSize.Y * 2),
                bottomCenter + new Vector3(0, -halfSize.X, halfSize.Y * 2),
                transform,
                color);
        }

        private static void AddBox(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 minimum,
            Vector3 maximum,
            Matrix4x4 transform,
            Vector4 color)
        {
            var corners = new[]
            {
                new Vector3(minimum.X, minimum.Y, minimum.Z),
                new Vector3(maximum.X, minimum.Y, minimum.Z),
                new Vector3(maximum.X, maximum.Y, minimum.Z),
                new Vector3(minimum.X, maximum.Y, minimum.Z),
                new Vector3(minimum.X, minimum.Y, maximum.Z),
                new Vector3(maximum.X, minimum.Y, maximum.Z),
                new Vector3(maximum.X, maximum.Y, maximum.Z),
                new Vector3(minimum.X, maximum.Y, maximum.Z),
            };
            AddQuad(vertices, indices, corners[0], corners[3], corners[2], corners[1], transform, color);
            AddQuad(vertices, indices, corners[4], corners[5], corners[6], corners[7], transform, color);
            AddQuad(vertices, indices, corners[0], corners[1], corners[5], corners[4], transform, color);
            AddQuad(vertices, indices, corners[1], corners[2], corners[6], corners[5], transform, color);
            AddQuad(vertices, indices, corners[2], corners[3], corners[7], corners[6], transform, color);
            AddQuad(vertices, indices, corners[3], corners[0], corners[4], corners[7], transform, color);
        }

        private static void AddDoubleSidedQuad(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 a,
            Vector3 b,
            Vector3 c,
            Vector3 d,
            Matrix4x4 transform,
            Vector4 color)
        {
            AddQuad(vertices, indices, a, b, c, d, transform, color);
            AddQuad(vertices, indices, d, c, b, a, transform, color);
        }

        private static void AddQuad(
            List<WorldVertex> vertices,
            List<uint> indices,
            Vector3 a,
            Vector3 b,
            Vector3 c,
            Vector3 d,
            Matrix4x4 transform,
            Vector4 color)
        {
            var transformedA = Vector3.Transform(a, transform);
            var transformedB = Vector3.Transform(b, transform);
            var transformedC = Vector3.Transform(c, transform);
            var transformedD = Vector3.Transform(d, transform);
            var normal = Vector3.Normalize(Vector3.Cross(transformedB - transformedA, transformedC - transformedA));
            var first = checked((uint)vertices.Count);
            AddVertex(vertices, transformedA, normal, new Vector2(0, 1), color);
            AddVertex(vertices, transformedB, normal, new Vector2(1, 1), color);
            AddVertex(vertices, transformedC, normal, new Vector2(1, 0), color);
            AddVertex(vertices, transformedD, normal, new Vector2(0, 0), color);
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
            indices.Add(first);
            indices.Add(first + 2);
            indices.Add(first + 3);
        }

        private static void AddVertex(
            List<WorldVertex> vertices,
            Vector3 position,
            Vector3 normal,
            Vector2 textureCoordinate,
            Vector4 color)
        {
            vertices.Add(new WorldVertex(
                SecondLifeCoordinates.ToRenderPosition(position),
                Vector3.Normalize(SecondLifeCoordinates.ToRenderDirection(normal)),
                textureCoordinate,
                color));
        }
    }
}
