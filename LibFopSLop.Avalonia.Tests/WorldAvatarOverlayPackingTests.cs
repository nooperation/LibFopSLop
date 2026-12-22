using System.Numerics;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>
/// Overlay-builder parity for worn attachment auto alpha-masks (LLFace::canRenderAsMask) and the index rebase
/// used when cached avatar fragments are replayed into a rebuild.
/// </summary>
[Collection(AvatarOverlayStaticsCollection.Name)]
public sealed class WorldAvatarOverlayPackingTests
{
    private const uint AvatarLocalId = 42;

    [Fact]
    public void NonRiggedWornFaceWithAOneBitAlphaTextureRendersAlphaTested()
    {
        var textureId = Guid.NewGuid();
        var overlay = BuildWithAttachment(textureId, MaskTexture(textureId), rigged: false, faceAlpha: 1f);

        var batches = overlay.Batches.Where(batch => batch.Material.TextureId == textureId).ToArray();
        Assert.NotEmpty(batches);
        Assert.All(batches, batch =>
        {
            Assert.Equal(WorldAlphaMode.Mask, batch.Material.AlphaMode);
            Assert.Equal(WorldSurfaceMaterial.AutoAlphaMaskCutoff, batch.Material.AlphaCutoff);
            // The viewport's in-place refresh uses this to mask textures that arrive after the build.
            Assert.True(batch.AllowAutoMask);
            // Non-rigged attachments are picked by their geometry.
            Assert.False(batch.AvatarVolumePicked);
        });
    }

    [Fact]
    public void RiggedWornFacesNeverAutoMask()
    {
        // "never auto alpha-mask rigged faces" (LLFace::canRenderAsMask).
        var textureId = Guid.NewGuid();
        var overlay = BuildWithAttachment(textureId, MaskTexture(textureId), rigged: true, faceAlpha: 1f);

        var batches = overlay.Batches.Where(batch => batch.Material.TextureId == textureId).ToArray();
        Assert.NotEmpty(batches);
        Assert.All(batches, batch =>
        {
            Assert.Equal(WorldAlphaMode.Blend, batch.Material.AlphaMode);
            Assert.False(batch.AllowAutoMask);
            // pick_rigged is false for clicks and hover: rigged meshes resolve to the avatar's volumes.
            Assert.True(batch.AvatarVolumePicked);
        });
    }

    [Fact]
    public void SoftAlphaOrTranslucentWornFacesStayBlended()
    {
        var softId = Guid.NewGuid();
        var soft = BuildWithAttachment(softId, SoftTexture(softId), rigged: false, faceAlpha: 1f);
        Assert.All(
            soft.Batches.Where(batch => batch.Material.TextureId == softId),
            batch => Assert.Equal(WorldAlphaMode.Blend, batch.Material.AlphaMode));

        // Face alpha below 1 cannot be treated as a mask even when the texture is 1-bit.
        var maskId = Guid.NewGuid();
        var translucent = BuildWithAttachment(maskId, MaskTexture(maskId), rigged: false, faceAlpha: 0.5f);
        var batches = translucent.Batches.Where(batch => batch.Material.TextureId == maskId).ToArray();
        Assert.NotEmpty(batches);
        Assert.All(batches, batch => Assert.Equal(WorldAlphaMode.Blend, batch.Material.AlphaMode));
    }

    [Fact]
    public void WornFaceAlphaResolutionFollowsTheRiggedGate()
    {
        var textureId = Guid.NewGuid();
        var textures = new Dictionary<Guid, WorldTextureAsset> { [textureId] = MaskTexture(textureId) };
        var material = new WorldSurfaceMaterial { TextureId = textureId };

        Assert.Equal(WorldAlphaMode.Mask, WorldAvatarOverlayBuilder.ResolveWornFaceAlpha(material, textures, riggedMesh: false).AlphaMode);
        Assert.Equal(WorldAlphaMode.Blend, WorldAvatarOverlayBuilder.ResolveWornFaceAlpha(material, textures, riggedMesh: true).AlphaMode);

        // Explicit alpha modes and opaque textures are left alone.
        var explicitBlend = material with { AutoDetectAlpha = false };
        Assert.Same(explicitBlend, WorldAvatarOverlayBuilder.ResolveWornFaceAlpha(explicitBlend, textures, riggedMesh: false));
        Assert.Same(material, WorldAvatarOverlayBuilder.ResolveWornFaceAlpha(material, new Dictionary<Guid, WorldTextureAsset>(), riggedMesh: false));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(33)]
    [InlineData(1000)]
    public void OffsetIndicesMatchesTheScalarRebase(int length)
    {
        var source = Enumerable.Range(0, length).Select(index => (uint)((index * 7919) % 50_000)).ToArray();
        var destination = new uint[length + 3];
        destination[^1] = 0xDEADBEEF;

        WorldAvatarOverlayBuilder.OffsetIndices(source, destination, 123_456);

        for (var index = 0; index < length; index++)
        {
            Assert.Equal(source[index] + 123_456u, destination[index]);
        }

        // Nothing past the source length is touched.
        Assert.Equal(0xDEADBEEF, destination[^1]);
        Assert.Throws<ArgumentException>(() => WorldAvatarOverlayBuilder.OffsetIndices(new uint[4], new uint[3], 1));
    }

    [Fact]
    public void ReplayedCachedFragmentsProduceTheSameMeshAsTheFirstBuild()
    {
        var scene = new WorldScene();
        var avatarId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        scene.AddOrUpdate(Avatar(avatarId));
        scene.AddOrUpdate(Attachment(attachmentId) with
        {
            FaceMaterials = Enumerable.Range(0, 8).Select(_ => new WorldSurfaceMaterial()).ToArray(),
        });
        scene.SetAvatarAttachmentTransforms(new Dictionary<Guid, Matrix4x4>
        {
            [attachmentId] = Matrix4x4.CreateTranslation(10, 10, 21),
        });
        var cache = new WorldAvatarOverlayBuilder.AvatarFragmentCache();
        var snapshot = scene.Capture();
        var revisions = scene.CaptureAvatarRevisions();

        var first = WorldAvatarOverlayBuilder.Build(snapshot, scene.CaptureAvatarGeometry(), Vector3.Zero, 64, avatarRevisions: revisions, fragmentCache: cache);
        var replay = WorldAvatarOverlayBuilder.Build(snapshot, scene.CaptureAvatarGeometry(), Vector3.Zero, 64, avatarRevisions: revisions, fragmentCache: cache);

        // This test once failed intermittently when a parallel BumpDebugFilters cleared the cache between the two
        // builds (now one xUnit collection); report the cache and mesh state so a recurrence says which step diverged.
        var state = $"built={cache.FragmentsBuilt} reused={cache.FragmentsReused} "
            + $"indices={first.Indices.Length}/{replay.Indices.Length} vertices={first.Vertices.Length}/{replay.Vertices.Length} "
            + $"segments={first.AvatarSegments?.Count ?? -1}/{replay.AvatarSegments?.Count ?? -1}";
        Assert.True(cache.FragmentsReused == 1, state);
        Assert.True(first.Indices.Length > 0, state);
        Assert.True(first.Indices.AsSpan().SequenceEqual(replay.Indices), state);
        Assert.True(first.Vertices.Length == replay.Vertices.Length, state);

        // Both segments are keyed by the same cached fragment instance: the arena keeps it resident and the
        // remote build skips packing it.
        var firstSegment = first.AvatarSegments!.Single(segment => segment.AvatarId == avatarId);
        var replaySegment = replay.AvatarSegments!.Single(segment => segment.AvatarId == avatarId);
        Assert.NotNull(firstSegment.ContentKey);
        Assert.Same(firstSegment.ContentKey, replaySegment.ContentKey);
        Assert.Equal(firstSegment.VertexCount, replaySegment.VertexCount);

        // The fragment's packed bytes are made once and equal a per-vertex pack of the merged mesh slice, so the
        // remote upload can block-copy them into any later overlay.
        var fragment = Assert.IsType<WorldAvatarOverlayBuilder.AvatarFragment>(replaySegment.ContentKey);
        var packed = fragment.GetPackedSkinnedVertices();
        Assert.NotNull(packed);
        Assert.Same(packed, fragment.GetPackedSkinnedVertices());
        var expected = new byte[replaySegment.VertexCount * WorldSkinnedVertexPacking.Stride];
        WorldSkinnedVertexPacking.Pack(
            replay.Vertices.AsSpan(replaySegment.VertexStart, replaySegment.VertexCount),
            replay.Skinning!.AsSpan(replaySegment.VertexStart, replaySegment.VertexCount),
            expected);
        Assert.Equal(expected, packed);
    }

    [Fact]
    public void MaterialOnlyChangesRefreshTheCachedFragmentAndUnchangedBytesAreAdopted()
    {
        // AR9: face colour lives in the batch material, so a scripted colour change keeps the cached fragment's
        // geometry and only resolves its group materials again; a change that rebuilds the fragment without moving
        // a vertex keeps the old packed array; a change that moves vertices packs new bytes.
        var scene = new WorldScene();
        var avatarId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        scene.AddOrUpdate(Avatar(avatarId));
        var attachment = Attachment(attachmentId) with
        {
            FaceMaterials = Enumerable.Range(0, 8).Select(_ => new WorldSurfaceMaterial()).ToArray(),
        };
        scene.AddOrUpdate(attachment);
        scene.SetAvatarAttachmentTransforms(new Dictionary<Guid, Matrix4x4>
        {
            [attachmentId] = Matrix4x4.CreateTranslation(10, 10, 21),
        });
        var cache = new WorldAvatarOverlayBuilder.AvatarFragmentCache();
        WorldAvatarOverlayBuilder.AvatarFragment BuildFragment(out WorldMesh mesh)
        {
            mesh = WorldAvatarOverlayBuilder.Build(scene.Capture(), scene.CaptureAvatarGeometry(), Vector3.Zero, 64, avatarRevisions: scene.CaptureAvatarRevisions(), fragmentCache: cache);
            return Assert.IsType<WorldAvatarOverlayBuilder.AvatarFragment>(mesh.AvatarSegments!.Single(segment => segment.AvatarId == avatarId).ContentKey);
        }

        var first = BuildFragment(out var firstMesh);
        var firstBytes = first.GetPackedSkinnedVertices();
        Assert.NotNull(firstBytes);

        var red = new Vector4(1f, 0f, 0f, 1f);
        var recolouredObject = attachment with
        {
            FaceMaterials = Enumerable.Range(0, 8).Select(_ => new WorldSurfaceMaterial { Color = red }).ToArray(),
            HoverText = "changed",
        };
        scene.AddOrUpdate(recolouredObject);
        var recoloured = BuildFragment(out var recolouredMesh);
        Assert.NotSame(first, recoloured);
        Assert.Equal(1L, cache.Refresh.Refreshed);
        Assert.Equal(0L, cache.FragmentsBuilt - 1);
        Assert.Same(first.Vertices, recoloured.Vertices);
        Assert.Same(firstBytes, recoloured.GetPackedSkinnedVertices());
        Assert.All(recoloured.Groups.Take(recoloured.GroupCount), group => Assert.Equal(red, group.Material.Color));
        Assert.Contains(recolouredMesh.Batches, batch => batch.Material.Color == red);
        Assert.Equal(firstMesh.Indices, recolouredMesh.Indices);

        // The refreshed overlay matches a from-scratch build of the same scene.
        var fresh = WorldAvatarOverlayBuilder.Build(scene.Capture(), scene.CaptureAvatarGeometry(), Vector3.Zero, 64, avatarRevisions: scene.CaptureAvatarRevisions(), fragmentCache: new WorldAvatarOverlayBuilder.AvatarFragmentCache());
        Assert.Equal(fresh.Indices, recolouredMesh.Indices);
        Assert.Equal(fresh.Batches.Count, recolouredMesh.Batches.Count);
        for (var index = 0; index < fresh.Batches.Count; index++)
        {
            Assert.Equal(fresh.Batches[index].Material, recolouredMesh.Batches[index].Material);
            Assert.Equal(fresh.Batches[index].StartIndex, recolouredMesh.Batches[index].StartIndex);
            Assert.Equal(fresh.Batches[index].IndexCount, recolouredMesh.Batches[index].IndexCount);
        }

        // A variant change rebuilds the prim (it is compared), but a box's vertices do not depend on it.
        var variedObject = recolouredObject with { Variant = 3 };
        scene.AddOrUpdate(variedObject);
        var varied = BuildFragment(out _);
        Assert.True(cache.Refresh.Prim == 1, $"{cache.Refresh} built={cache.FragmentsBuilt}");
        Assert.Same(firstBytes, varied.GetPackedSkinnedVertices());
        Assert.Equal((1L, 0L, firstBytes!.LongLength), cache.PackedAdoption);

        // Scaling it moves every vertex: new bytes.
        scene.AddOrUpdate(variedObject with { Scale = variedObject.Scale * 2f });
        var scaled = BuildFragment(out _);
        Assert.NotSame(firstBytes, scaled.GetPackedSkinnedVertices());
        Assert.Equal(1L, cache.PackedAdoption.Differed);
    }

    [Fact]
    public void TextureArrivalAfterARefreshResolvesUnchangedPrimsAgain()
    {
        // AR9: a refreshed fragment keeps the materials of prims that did not change, but a texture arriving (its
        // alpha decides the auto mask) must still re-resolve them; the result matches a from-scratch build.
        var scene = new WorldScene();
        var avatarId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var textureId = Guid.NewGuid();
        scene.AddOrUpdate(Avatar(avatarId));
        var textured = Attachment(attachmentId) with
        {
            FaceMaterials = Enumerable.Range(0, 8).Select(_ => new WorldSurfaceMaterial { TextureId = textureId }).ToArray(),
        };
        var other = Attachment(otherId) with
        {
            LocalId = textured.LocalId + 1,
            FaceMaterials = Enumerable.Range(0, 8).Select(_ => new WorldSurfaceMaterial()).ToArray(),
        };
        scene.AddOrUpdate(textured);
        scene.AddOrUpdate(other);
        scene.SetAvatarAttachmentTransforms(new Dictionary<Guid, Matrix4x4>
        {
            [attachmentId] = Matrix4x4.CreateTranslation(10, 10, 21),
            [otherId] = Matrix4x4.CreateTranslation(10, 10, 22),
        });
        var cache = new WorldAvatarOverlayBuilder.AvatarFragmentCache();
        WorldMesh Build(WorldAvatarOverlayBuilder.AvatarFragmentCache fragmentCache) =>
            WorldAvatarOverlayBuilder.Build(scene.Capture(), scene.CaptureAvatarGeometry(), Vector3.Zero, 64, avatarRevisions: scene.CaptureAvatarRevisions(), fragmentCache: fragmentCache);

        Build(cache);
        scene.ApplyTexture(MaskTexture(textureId));
        // Recolour the other prim so the avatar's revision moves and the cached fragment is refreshed.
        scene.AddOrUpdate(other with
        {
            FaceMaterials = Enumerable.Range(0, 8).Select(_ => new WorldSurfaceMaterial { Color = new Vector4(0f, 1f, 0f, 1f) }).ToArray(),
        });
        var refreshed = Build(cache);
        var fresh = Build(new WorldAvatarOverlayBuilder.AvatarFragmentCache());

        Assert.True(cache.Refresh.Refreshed >= 1, cache.Refresh.ToString());
        Assert.Equal(fresh.Indices, refreshed.Indices);
        Assert.Equal(fresh.Batches.Select(batch => batch.Material), refreshed.Batches.Select(batch => batch.Material));
        Assert.Contains(refreshed.Batches, batch => batch.Material.AlphaMode == WorldAlphaMode.Mask);
    }

    private static WorldMesh BuildWithAttachment(Guid textureId, WorldTextureAsset texture, bool rigged, float faceAlpha)
    {
        var scene = new WorldScene();
        var avatarId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        scene.AddOrUpdate(Avatar(avatarId));
        var attachment = Attachment(attachmentId) with
        {
            FaceMaterials = Enumerable.Range(0, 8)
                .Select(_ => new WorldSurfaceMaterial
                {
                    TextureId = textureId,
                    Color = new Vector4(1, 1, 1, faceAlpha),
                })
                .ToArray(),
        };
        if (rigged == true)
        {
            attachment = attachment with { Geometry = SkinnedGeometry() };
        }

        scene.AddOrUpdate(attachment);
        scene.SetAvatarAttachmentTransforms(new Dictionary<Guid, Matrix4x4>
        {
            [attachmentId] = Matrix4x4.CreateTranslation(10, 10, 21),
        });
        scene.ApplyTexture(texture);
        return WorldAvatarOverlayBuilder.Build(scene.Capture(), scene.CaptureAvatarGeometry(), new Vector3(10, 10, 25), 64);
    }

    /// <summary>A 16x16 coherent cut-out (left half clear, right half opaque): a 1-bit mask.</summary>
    private static WorldTextureAsset MaskTexture(Guid id)
    {
        return new WorldTextureAsset(id, 16, 16, AlphaImage((x, _) => x < 8 ? 0 : 255), HasAlpha: true);
    }

    /// <summary>A 16x16 horizontal alpha ramp: intentional soft blending, not a mask.</summary>
    private static WorldTextureAsset SoftTexture(Guid id)
    {
        return new WorldTextureAsset(id, 16, 16, AlphaImage((x, _) => x * 16), HasAlpha: true);
    }

    private static byte[] AlphaImage(Func<int, int, int> alpha)
    {
        var rgba = new byte[16 * 16 * 4];
        for (var y = 0; y < 16; y++)
        {
            for (var x = 0; x < 16; x++)
            {
                var offset = ((y * 16) + x) * 4;
                rgba[offset] = 255;
                rgba[offset + 1] = 255;
                rgba[offset + 2] = 255;
                rgba[offset + 3] = (byte)alpha(x, y);
            }
        }

        return rgba;
    }

    private static WorldSceneObject Avatar(Guid avatarId)
    {
        return new WorldSceneObject(
            avatarId,
            AvatarLocalId,
            0,
            new Vector3(10, 10, 20),
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Avatar,
            Vector4.One);
    }

    private static WorldSceneObject Attachment(Guid attachmentId)
    {
        return new WorldSceneObject(
            attachmentId,
            43,
            AvatarLocalId,
            Vector3.Zero,
            Quaternion.Identity,
            new Vector3(0.5f),
            WorldPrimitiveShape.Box,
            Vector4.One)
        {
            AttachmentPoint = 2,
        };
    }

    private static WorldObjectMesh SkinnedGeometry()
    {
        return new WorldObjectMesh(
            [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
            [0, 1, 2])
        {
            Skin = new WorldMeshSkin(
                ["mPelvis"],
                [Matrix4x4.CreateTranslation(2, 0, 0)],
                Matrix4x4.CreateTranslation(1, 0, 0)),
            SkinWeights = new WorldMeshSkinWeights(
                [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
                [new Vector4(1, 0, 0, 0), new Vector4(1, 0, 0, 0), new Vector4(1, 0, 0, 0)]),
        };
    }
}
