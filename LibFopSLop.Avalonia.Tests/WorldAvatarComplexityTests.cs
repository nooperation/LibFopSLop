using System.Numerics;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldAvatarComplexityTests
    {
        private static readonly Guid TextureId = Guid.Parse("11111111-1111-1111-1111-111111111111");

        [Fact]
        public void EstimateAddsTheBodyPartCostAndTextureCost()
        {
            // One opaque triangle: base max(1*5, 2) = 5. A 512x512 texture costs
            // 256 + 16*(512/128 + 512/128) = 384 (LLVOVolume::getTextureCost).
            var material = new WorldSurfaceMaterial { TextureId = TextureId };
            var textures = new Dictionary<Guid, WorldTextureAsset>
            {
                [TextureId] = new(TextureId, 512, 512, [], false),
            };
            var attachment = CreateObject([material], TriangleMesh());

            var complexity = WorldAvatarComplexityEstimator.Estimate([attachment], textures);

            Assert.Equal(WorldAvatarComplexityEstimator.DefaultBodyPartsCost + 5u + 384u, complexity.Total);
            Assert.Equal(1, complexity.VisibleTriangles);
            var only = Assert.Single(complexity.Attachments);
            Assert.Equal(5u + 384u, only.Cost);
            Assert.Equal(1, only.TextureCount);
        }

        [Fact]
        public void BlendGlowAndFlexibleApplyTheOfficialMultipliers()
        {
            // 5 (base) * 4 (alpha) * 1.5 (glow) * 5 (flexi) = 150; the material has no texture.
            var material = new WorldSurfaceMaterial { AlphaMode = WorldAlphaMode.Blend, Glow = 0.5f };
            var flexible = CreateObject([material], TriangleMesh(), flexible: true);

            var complexity = WorldAvatarComplexityEstimator.Estimate([flexible], new Dictionary<Guid, WorldTextureAsset>());

            Assert.Equal(150f, complexity.Attachments[0].Cost, 1);
        }

        [Fact]
        public void SharedTexturesAreCountedOncePerAvatar()
        {
            var material = new WorldSurfaceMaterial { TextureId = TextureId };
            var textures = new Dictionary<Guid, WorldTextureAsset>
            {
                [TextureId] = new(TextureId, 256, 256, [], false), // 256 + 16*(2+2) = 320
            };
            var first = CreateObject([material], TriangleMesh(), id: 1);
            var second = CreateObject([material], TriangleMesh(), id: 2);

            var complexity = WorldAvatarComplexityEstimator.Estimate([first, second], textures);

            // The texture is counted only once across the avatar, so the second object pays its triangles only.
            Assert.Equal(1, complexity.Attachments.Sum(attachment => attachment.TextureCount));
            Assert.Equal(5u + 320u, complexity.Attachments.Single(attachment => attachment.LocalId == 1).Cost);
            Assert.Equal(5u, complexity.Attachments.Single(attachment => attachment.LocalId == 2).Cost);
        }

        [Fact]
        public void UnloadedGeometryUsesTheShapeEstimate()
        {
            var box = CreateObject([], geometry: null);
            Assert.Equal(384, WorldAvatarComplexityEstimator.TriangleCount(box));

            var sculpt = CreateObject(
                [],
                new WorldObjectMesh([], [], [], []) { SculptMap = new WorldSculptMap([], 32, 32, 0) });
            Assert.Equal(31 * 2 * 31, WorldAvatarComplexityEstimator.TriangleCount(sculpt));

            var tree = CreateObject([], geometry: null, shape: WorldPrimitiveShape.Tree);
            Assert.Equal(8, WorldAvatarComplexityEstimator.TriangleCount(tree));
        }

        [Fact]
        public void SurfaceAreaUsesTheScaledBounds()
        {
            var attachment = CreateObject([], TriangleMesh()) with { Scale = new Vector3(2, 3, 4) };

            // 2 * (2*3 + 3*4 + 4*2) = 52 square metres.
            Assert.Equal(52f, WorldAvatarComplexityEstimator.SurfaceArea(attachment), 2);
        }

        [Fact]
        public void AttachmentSurfaceAreaFollowsTheOfficialScaledVolumeSum()
        {
            // LLViewerObject::recursiveGetScaledSurfaceArea (llviewerobject.cpp:4235-4258): a prim's
            // unit volume area (1 unless it is a sculpt) times its largest scale axis, summed over the
            // worn linkset.
            var first = CreateObject([], TriangleMesh(), id: 1) with { Scale = new Vector3(2, 3, 4) };
            var second = CreateObject([], TriangleMesh(), id: 2) with { Scale = new Vector3(-0.5f, 0.25f, 0.1f) };

            Assert.Equal(4f + 0.5f, WorldAvatarComplexityEstimator.AttachmentSurfaceArea([first, second]), 4);
        }

        [Fact]
        public void SculptSurfaceAreaUsesTheGeneratedMapAreaScaledByTheLargestAxis()
        {
            // LLVolume::sculptGetSurfaceArea (llvolume.cpp:3360-3368) measures the unscaled sculpt
            // mesh; recursiveGetScaledSurfaceArea then multiplies by the largest scale axis.
            // A sculpt map is position data: a uniform map collapses to one point, so use a gradient
            // plane (R=x, G=y, B=mid) to get a real surface.
            var pixels = new byte[32 * 32 * 4];
            for (var y = 0; y < 32; y++)
            {
                for (var x = 0; x < 32; x++)
                {
                    var offset = (y * 32 + x) * 4;
                    pixels[offset] = (byte)(x * 255 / 31);
                    pixels[offset + 1] = (byte)(y * 255 / 31);
                    pixels[offset + 2] = 128;
                    pixels[offset + 3] = 255;
                }
            }

            var sculptMap = new WorldSculptMap(pixels, 32, 32, 3); // topology 3 = sculpted plane
            var sculpt = CreateObject([], new WorldObjectMesh([], [], [], []) { SculptMap = sculptMap }, id: 7)
                with { Scale = new Vector3(2, 4, 2) };

            var unscaled = WorldAvatarComplexityEstimator.SculptSurfaceArea(sculpt, sculptMap);
            Assert.True(unscaled > 0.01f, $"Sculpt surface area was {unscaled}.");
            // Largest axis is 4, so the scaled contribution is 4 x the unscaled map area.
            Assert.Equal(unscaled * 4f, WorldAvatarComplexityEstimator.AttachmentSurfaceArea([sculpt]), 3);
        }

        [Fact]
        public void MutedColorUsesTheOfficialSpectrumAndTone()
        {
            // llvoavatar.cpp:12147-12158: first UUID byte 0 is pure red, toned to 0.28.
            var red = WorldAvatarComplexityEstimator.MutedColor(Guid.Empty);
            Assert.Equal(0.28f, red.X, 4);
            Assert.Equal(0f, red.Y, 4);
            Assert.Equal(0f, red.Z, 4);
            Assert.Equal(1f, red.W, 4);

            // Byte 128 maps to the middle of the seven-colour spectrum: cyan (0,1,1), normalized
            // (length sqrt(2)) then toned to 0.28.
            var cyan = WorldAvatarComplexityEstimator.MutedColor(new Guid(new byte[16] { 128, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }));
            Assert.Equal(0f, cyan.X, 4);
            Assert.Equal(0.28f / MathF.Sqrt(2f), cyan.Y, 4);
            Assert.Equal(0.28f / MathF.Sqrt(2f), cyan.Z, 4);
        }

        [Fact]
        public void CollectWornByAvatarGroupsAttachmentsUnderTheirRoot()
        {
            var scene = new WorldScene();
            var avatar = new WorldSceneObject(
                Guid.NewGuid(), 42, 0, Vector3.Zero, Quaternion.Identity, Vector3.One,
                WorldPrimitiveShape.Avatar, Vector4.One);
            var attachment = new WorldSceneObject(
                Guid.NewGuid(), 43, 42, Vector3.Zero, Quaternion.Identity, Vector3.One,
                WorldPrimitiveShape.Box, Vector4.One) { AttachmentPoint = 2 };
            var child = new WorldSceneObject(
                Guid.NewGuid(), 44, 43, Vector3.Zero, Quaternion.Identity, Vector3.One,
                WorldPrimitiveShape.Box, Vector4.One);
            scene.AddOrUpdate(avatar);
            scene.AddOrUpdate(attachment);
            scene.AddOrUpdate(child);

            var worn = WorldAvatarComplexityEstimator.CollectWornByAvatar(scene.Capture());

            var list = Assert.Single(worn).Value;
            Assert.Equal(2, list.Count);
            Assert.Contains(list, worldObject => worldObject.LocalId == 43);
            Assert.Contains(list, worldObject => worldObject.LocalId == 44);
        }

        private static WorldObjectMesh TriangleMesh()
        {
            return new WorldObjectMesh(
                [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
                [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
                [Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
                [0u, 1u, 2u]);
        }

        private static WorldSceneObject CreateObject(
            IReadOnlyList<WorldSurfaceMaterial> materials,
            WorldObjectMesh? geometry,
            bool flexible = false,
            uint id = 1,
            WorldPrimitiveShape shape = WorldPrimitiveShape.Box)
        {
            return new WorldSceneObject(
                Guid.Parse($"00000000-0000-0000-0000-{id:D12}"),
                id,
                0,
                Vector3.Zero,
                Quaternion.Identity,
                Vector3.One,
                shape,
                Vector4.One)
            {
                Geometry = geometry,
                FaceMaterials = materials,
                Flexible = flexible ? WorldFlexibleParameters.Default : null,
            };
        }
    }
}
