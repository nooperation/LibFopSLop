using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    public static class WorldSceneFixture
    {
        public static WorldScene Create()
        {
            var scene = new WorldScene();
            for (var patchY = 7; patchY <= 8; patchY++)
            {
                for (var patchX = 7; patchX <= 8; patchX++)
                {
                    scene.AddOrUpdate(new WorldTerrainPatch(patchX, patchY, 16, CreateHeights(patchX, patchY)));
                }
            }

            scene.AddOrUpdate(new WorldSceneObject(
                new Guid("11111111-1111-1111-1111-111111111111"),
                100,
                0,
                new Vector3(128, 128, 22),
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4),
                new Vector3(4, 2, 3),
                WorldPrimitiveShape.Box,
                new Vector4(0.75f, 0.35f, 0.18f, 1)));
            scene.AddOrUpdate(new WorldSceneObject(
                new Guid("22222222-2222-2222-2222-222222222222"),
                101,
                100,
                new Vector3(3, 0, 1),
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 6),
                new Vector3(1, 1, 2),
                WorldPrimitiveShape.Cylinder,
                new Vector4(0.2f, 0.55f, 0.85f, 1)));
            scene.AddOrUpdate(new WorldSceneObject(
                new Guid("55555555-5555-5555-5555-555555555555"),
                102,
                101,
                new Vector3(0, 2, 0.5f),
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2),
                new Vector3(0.75f),
                WorldPrimitiveShape.Sphere,
                new Vector4(0.65f, 0.25f, 0.75f, 1)));

            return scene;
        }

        private static float[] CreateHeights(int patchX, int patchY)
        {
            const int size = 16;
            var heights = new float[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var globalX = patchX * size + x;
                    var globalY = patchY * size + y;
                    heights[y * size + x] = 20f + MathF.Sin(globalX * 0.08f) * 0.8f + MathF.Cos(globalY * 0.07f) * 0.6f;
                }
            }

            return heights;
        }
    }
}
