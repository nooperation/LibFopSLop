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
        public void FixtureHudMeshSitsSmallInTheTopLeftCorner()
        {
            var scene = WorldSceneFixture.Create();
            const float aspect = 1.457f;
            var mesh = WorldHudOverlayBuilder.Build(scene.Capture(), WorldSceneFixture.SelfAvatarId, aspect);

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
            // The fixture HUD is anchored at HUD Top Left and inset by 0.12 HUD units, so its centre
            // sits 0.12 from the left edge (aspect-scaled X) and 0.12 below the top (uniform Y). It
            // must not cover the scene centre the way the old HUD-Center panel did.
            Assert.InRange(center.X, (-aspect / 2f) + 0.05f, (-aspect / 2f) + 0.2f);
            Assert.InRange(center.Y, 0.3f, 0.45f);
            Assert.InRange(center.Z, -0.6f, -0.01f);
            Assert.True(min.X >= (-aspect / 2f) - 0.001f, $"HUD leaves the left edge: {min.X}");
            Assert.True(max.Y <= 0.5001f, $"HUD leaves the top edge: {max.Y}");
            Assert.InRange(max.Y - min.Y, 0.15f, 0.25f);
            Assert.True(max.Y - min.Y < 0.5f, "the fixture HUD must not cover half the viewport");
            // The HUD pass normalizes the linkset's depth range in front of the orthographic HUD
            // camera (negative view-space z, which looks down -Z).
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

        [Theory]
        [InlineData(WorldHudLayout.TopLeft, 16f / 9f)]
        [InlineData(WorldHudLayout.BottomRight, 16f / 9f)]
        [InlineData(WorldHudLayout.Center, 1.25f)]
        [InlineData(WorldHudLayout.Top, 2.4f)]
        public void ManipulatorHudFramePlacesARootWhereTheHudPassDrawsIt(byte point, float aspect)
        {
            // The build manipulator edits HUD roots in its own HUD space (BG5): the frame plus the root's offset must
            // land on the screen position the HUD pass draws the root at, or the gizmo would sit beside the HUD.
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var attachmentId = Guid.NewGuid();
            var offset = new Vector3(-0.3f, 0.07f, -0.11f);
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.AddOrUpdate(CreateAttachment(attachmentId, point) with { Position = offset });

            var mesh = WorldHudOverlayBuilder.Build(scene.Capture(), avatarId, aspect);

            Assert.NotNull(mesh);
            var drawn = mesh!.Vertices.Aggregate(Vector3.Zero, (sum, vertex) => sum + vertex.Position) / mesh.Vertices.Length;
            var frame = WorldHudLayout.ManipulatorFrame(point, aspect);
            var manipulator = SecondLifeCoordinates.ToRenderPosition(frame.Position + Vector3.Transform(offset, frame.Rotation));
            Assert.Equal(drawn.X, manipulator.X, 4);
            Assert.Equal(drawn.Y, manipulator.Y, 4);
            // Farther into the screen (HUD +x) is farther from the viewer in both spaces.
            Assert.Equal(-offset.X, manipulator.Z, 4);
        }

        [Fact]
        public void HudSilhouetteOutlinesOnlyTheSelectedHudObject()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var selectedId = Guid.NewGuid();
            var otherId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.AddOrUpdate(CreateAttachment(selectedId, WorldHudLayout.Center) with { Scale = new Vector3(0.02f, 0.2f, 0.1f) });
            scene.AddOrUpdate(CreateAttachment(otherId, WorldHudLayout.TopRight) with { LocalId = 44 });
            var mesh = WorldHudOverlayBuilder.Build(scene.Capture(), avatarId, 16f / 9f);
            Assert.NotNull(mesh);

            var output = new List<float>();
            var edges = new Dictionary<(uint A, uint B), int>();
            const float halfWidth = 0.002f;
            var added = WorldHudSilhouette.Append(mesh!, new HashSet<Guid> { selectedId }, halfWidth, Vector4.One, output, edges);

            Assert.True(added > 0);
            Assert.Equal(added * WorldHudSilhouette.FloatsPerVertex, output.Count);
            // Every ribbon hugs the selected 0.2 x 0.1 panel at the screen centre, never the top-right one.
            for (var index = 0; index < output.Count; index += WorldHudSilhouette.FloatsPerVertex)
            {
                Assert.InRange(output[index], -0.1f - halfWidth - 1e-4f, 0.1f + halfWidth + 1e-4f);
                Assert.InRange(output[index + 1], -0.05f - halfWidth - 1e-4f, 0.05f + halfWidth + 1e-4f);
            }

            output.Clear();
            Assert.Equal(0, WorldHudSilhouette.Append(mesh!, new HashSet<Guid>(), halfWidth, Vector4.One, output, edges));
        }

        [Fact]
        public void ManipulatorHudRotationMapsHudAxesToScreenAxes()
        {
            var rotation = WorldHudLayout.ManipulatorRotation;
            // HUD +y is screen left, HUD +z screen up, HUD +x into the screen.
            AssertClose(new Vector3(-1, 0, 0), SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(Vector3.UnitY, rotation)));
            AssertClose(new Vector3(0, 1, 0), SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(Vector3.UnitZ, rotation)));
            AssertClose(new Vector3(0, 0, -1), SecondLifeCoordinates.ToRenderDirection(Vector3.Transform(Vector3.UnitX, rotation)));
        }

        private static void AssertClose(Vector3 expected, Vector3 actual)
        {
            Assert.True(Vector3.Distance(expected, actual) < 1e-5f, $"expected {expected}, got {actual}");
        }

        [Fact]
        public void HudBatchVisibilityCullsOnlyBatchesOutsideTheOrthographicViewport()
        {
            const float aspect = 1.5f; // half width 0.75
            Assert.True(WorldHudLayout.IsBatchVisible(new Vector3(0, 0, -1), 0.1f, aspect));
            Assert.True(WorldHudLayout.IsBatchVisible(new Vector3(0.7f, 0.45f, -1), 0.1f, aspect));
            Assert.True(WorldHudLayout.IsBatchVisible(new Vector3(0.85f, 0, -1), 0.2f, aspect));
            Assert.False(WorldHudLayout.IsBatchVisible(new Vector3(-2, 0, -1), 0.1f, aspect));
            Assert.False(WorldHudLayout.IsBatchVisible(new Vector3(2, 0, -1), 0.1f, aspect));
            Assert.False(WorldHudLayout.IsBatchVisible(new Vector3(0, 1.5f, -1), 0.1f, aspect));
            Assert.False(WorldHudLayout.IsBatchVisible(new Vector3(0, -1.5f, -1), 0.1f, aspect));
            // An unknown viewport size must not cull anything.
            Assert.True(WorldHudLayout.IsBatchVisible(new Vector3(10, 10, -1), 0.1f, 0f));
            Assert.True(WorldHudLayout.IsBatchVisible(new Vector3(10, 10, -1), float.NaN, aspect));
        }

        [Theory]
        [InlineData(1f)]
        [InlineData(16f / 9f)]
        [InlineData(3f)]
        public void HudElementKeepsItsAspectRatioOnAnyViewport(float aspect)
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var attachmentId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.AddOrUpdate(CreateAttachment(attachmentId, WorldHudLayout.TopRight));

            var mesh = WorldHudOverlayBuilder.Build(scene.Capture(), avatarId, aspect);

            Assert.NotNull(mesh);
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var vertex in mesh!.Vertices)
            {
                min = Vector3.Min(min, vertex.Position);
                max = Vector3.Max(max, vertex.Position);
            }

            // The HUD pass divides the mesh X by the aspect, so uniform on-screen scaling requires
            // the builder's horizontal (X) extent to equal its vertical (Y) extent at every aspect.
            // Anchoring the point at the screen corner is checked by the test above.
            var width = max.X - min.X;
            var height = max.Y - min.Y;
            Assert.True(width > 0);
            Assert.Equal(height, width, 3);
        }

        [Fact]
        public void CaptureHudIncludesOnlyTheSelfAvatarAndItsHudSubtrees()
        {
            var scene = new WorldScene();
            var avatarId = Guid.NewGuid();
            var hudId = Guid.NewGuid();
            var hudChildId = Guid.NewGuid();
            var handId = Guid.NewGuid();
            var otherAvatarId = Guid.NewGuid();
            scene.AddOrUpdate(CreateAvatar(avatarId));
            scene.AddOrUpdate(CreateAvatar(otherAvatarId));
            scene.AddOrUpdate(CreateAttachment(hudId, WorldHudLayout.Center));
            scene.AddOrUpdate(CreateAttachment(hudChildId, 0) with { LocalId = 44, ParentLocalId = 43 });
            scene.AddOrUpdate(CreateAttachment(handId, 6) with { LocalId = 45 });

            var hudSnapshot = scene.CaptureHud(avatarId);

            Assert.NotNull(hudSnapshot);
            Assert.Contains(hudSnapshot.Objects, item => item.Id == avatarId);
            Assert.Contains(hudSnapshot.Objects, item => item.Id == hudId);
            Assert.Contains(hudSnapshot.Objects, item => item.Id == hudChildId);
            Assert.DoesNotContain(hudSnapshot.Objects, item => item.Id == handId);
            Assert.DoesNotContain(hudSnapshot.Objects, item => item.Id == otherAvatarId);
            var mesh = WorldHudOverlayBuilder.Build(hudSnapshot, avatarId, 16f / 9f);
            Assert.NotNull(mesh);
            Assert.NotEmpty(mesh!.Vertices);
            Assert.Null(scene.CaptureHud(Guid.NewGuid()));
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
