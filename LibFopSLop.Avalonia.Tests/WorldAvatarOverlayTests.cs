using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldAvatarOverlayTests
    {
        [Fact]
        public void AvatarGeometryStoreDoesNotAdvanceTheSceneRevision()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            var revision = scene.Capture().Revision;
            var version = scene.AvatarGeometryVersion;

            scene.SetAvatarGeometry(avatarId, CreateGeometry());

            Assert.Equal(revision, scene.Capture().Revision);
            Assert.Equal(version + 1, scene.AvatarGeometryVersion);
            Assert.Same(scene.CaptureAvatarGeometry()[avatarId], scene.CaptureAvatarGeometry()[avatarId]);
        }

        [Fact]
        public void StaticMeshCanExcludeAvatarsWhileTheOverlayRendersThem()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var avatar = CreateAvatar(avatarId) with
            {
                FaceMaterials = Enumerable.Range(0, 21)
                    .Select(_ => new WorldSurfaceMaterial { TextureId = Guid.NewGuid() })
                    .ToArray(),
            };
            scene.AddOrUpdate(avatar);
            scene.SetAvatarGeometry(avatarId, CreateGeometry());
            var snapshot = scene.Capture();
            Assert.Null(snapshot.WaterHeight);
            Assert.Empty(snapshot.Terrain);
            Assert.Single(snapshot.Objects);
            Assert.Equal(WorldPrimitiveShape.Avatar, snapshot.Objects[0].Shape);
            var emptySnapshot = new WorldScene().Capture();
            Assert.Null(emptySnapshot.WaterHeight);
            Assert.Empty(emptySnapshot.Objects);
            var emptyMesh = WorldMeshBuilder.Build(emptySnapshot, Vector3.Zero, 64, includeAvatars: false);
            Assert.All(emptyMesh.Vertices, vertex => Assert.NotEqual(avatarId, vertex.ObjectId));

            var staticMesh = WorldMeshBuilder.Build(snapshot, Vector3.Zero, 64, 0, false);
            var overlay = WorldAvatarOverlayBuilder.Build(snapshot, scene.CaptureAvatarGeometry(), Vector3.Zero, 64);

            Assert.DoesNotContain(staticMesh.Vertices, vertex => vertex.ObjectId == avatarId);
            Assert.NotEmpty(overlay.Vertices);
            Assert.Equal(6, overlay.Vertices.Length);
            Assert.Equal(6, overlay.Indices.Length);
            Assert.Equal(2, overlay.Batches.Count);
            Assert.All(overlay.Vertices, vertex => Assert.Equal(avatarId, vertex.ObjectId));
        }

        [Fact]
        public void EmptyAvatarGeometryDoesNotProduceAnOverlayBatch()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.SetAvatarGeometry(avatarId, WorldAvatarGeometry.Empty);

            var overlay = WorldAvatarOverlayBuilder.Build(scene.Capture(), scene.CaptureAvatarGeometry(), Vector3.Zero, 64);

            Assert.Empty(overlay.Vertices);
            Assert.Empty(overlay.Indices);
            Assert.Empty(overlay.Batches);
        }

        private static WorldSceneObject CreateAvatar(Guid avatarId)
        {
            return new WorldSceneObject(
                avatarId,
                42,
                0,
                new Vector3(10, 10, 20),
                Quaternion.Identity,
                Vector3.One,
                WorldPrimitiveShape.Avatar,
                Vector4.One);
        }

        private static WorldAvatarGeometry CreateGeometry()
        {
            // Two triangles: one head face and one upper-body face.
            var positions = new[]
            {
                new Vector3(-0.1f, 0, 1.7f),
                new Vector3(0.1f, 0, 1.7f),
                new Vector3(0, 0, 1.9f),
                new Vector3(-0.1f, 0, 1.2f),
                new Vector3(0.1f, 0, 1.2f),
                new Vector3(0, 0, 1.4f),
            };
            var normals = positions.Select(_ => Vector3.UnitZ).ToArray();
            var uvs = Enumerable.Repeat(Vector2.Zero, positions.Length).ToArray();
            var indices = new uint[] { 0, 1, 2, 3, 4, 5 };
            var slots = new[] { 8, 8, 8, 9, 9, 9 };
            return new WorldAvatarGeometry(positions, normals, uvs, indices, slots);
        }
    }
}
