using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldHudOverlayTests
    {
        [Fact]
        public void CenterHudBuildsAroundTheScreenCenter()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var attachmentId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.AddOrUpdate(CreateAttachment(attachmentId, WorldHudLayout.Center));

            var mesh = WorldHudOverlayBuilder.Build(scene.Capture(), avatarId, 16f / 9f);

            Assert.NotNull(mesh);
            Assert.NotEmpty(mesh!.Vertices);
            Assert.All(mesh.Vertices, vertex => Assert.Equal(attachmentId, vertex.ObjectId));
            var center = mesh.Vertices.Aggregate(Vector3.Zero, (sum, vertex) => sum + vertex.Position) / mesh.Vertices.Length;
            Assert.InRange(center.X, -0.05f, 0.05f);
            Assert.InRange(center.Y, -0.05f, 0.05f);
        }

        [Fact]
        public void FixtureHudMeshIsCenteredInFrontOfTheHudCamera()
        {
            var scene = WorldSceneFixture.Create();
            var mesh = WorldHudOverlayBuilder.Build(scene.Capture(), WorldSceneFixture.SelfAvatarId, 1.457f);

            Assert.NotNull(mesh);
            Assert.NotEmpty(mesh!.Vertices);
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var vertex in mesh.Vertices)
            {
                min = Vector3.Min(min, vertex.Position);
                max = Vector3.Max(max, vertex.Position);
            }

            var center = (min + max) * 0.5f;
            // The panel and its offset child are centred on the HUD screen; the HUD pass normalizes
            // the linkset's depth range in front of the orthographic HUD camera (negative view-space
            // z, which looks down -Z), with its smallest HUD depth nearest the near plane.
            Assert.InRange(center.X, -0.15f, 0.15f);
            Assert.InRange(center.Y, -0.15f, 0.15f);
            Assert.InRange(center.Z, -0.6f, -0.01f);
            Assert.All(mesh.Vertices, vertex => Assert.True(vertex.Position.Z <= -0.015f, $"vertex behind the HUD near plane: {vertex.Position}"));
            Assert.Contains(mesh.Batches, batch => batch.Material.TextureId != Guid.Empty);
            // The red/green indicator spheres are untextured, so their batch materials must carry the
            // face colour through to the HUD draw (the toggle state is expressed purely as colour).
            Assert.Contains(mesh.Batches, batch => batch.Material.Color.X > 0.5f && batch.Material.Color.Y < 0.5f);
            Assert.Contains(mesh.Batches, batch => batch.Material.Color.Y > 0.5f && batch.Material.Color.X < 0.5f);
        }

        [Fact]
        public void TopRightHudLandsAtTheScreenCorner()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var attachmentId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.AddOrUpdate(CreateAttachment(attachmentId, WorldHudLayout.TopRight));

            const float aspect = 16f / 9f;
            var mesh = WorldHudOverlayBuilder.Build(scene.Capture(), avatarId, aspect);

            Assert.NotNull(mesh);
            var center = mesh!.Vertices.Aggregate(Vector3.Zero, (sum, vertex) => sum + vertex.Position) / mesh.Vertices.Length;
            Assert.InRange(center.X, (aspect / 2f) - 0.05f, (aspect / 2f) + 0.05f);
            Assert.InRange(center.Y, 0.45f, 0.55f);
        }

        private static WorldSceneObject CreateAttachment(Guid attachmentId, byte attachmentPoint)
        {
            return new WorldSceneObject(
                attachmentId,
                43,
                42,
                Vector3.Zero,
                Quaternion.Identity,
                new Vector3(0.05f),
                WorldPrimitiveShape.Box,
                Vector4.One)
            {
                AttachmentPoint = attachmentPoint,
            };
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
    }
}
