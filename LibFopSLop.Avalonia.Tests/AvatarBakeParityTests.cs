using System.Numerics;
using System.Reflection;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>Avatar bake, Bakes-on-Mesh and load-state rules ported from LLVOAvatar (parity items V1-V12).</summary>
public sealed class AvatarBakeParityTests
{
    [Fact]
    public void UniversalBakeSentinelsResolveToTheirTextureEntryFaces()
    {
        // IMG_USE_BAKED_LEFTARM .. AUX3 (indra_constants.cpp:86-90) map to TEX_LEFT_ARM_BAKED .. TEX_AUX3_BAKED.
        var expected = new (string Id, int Face)[]
        {
            ("ff62763f-d60a-9855-890b-0c96f8f8cd98", 40),
            ("8e915e25-31d1-cc95-ae08-d58a47488251", 41),
            ("9742065b-19b5-297c-858a-29711d539043", 42),
            ("03642e83-2bd1-4eb9-34b4-4c47ed586d2d", 43),
            ("edd51b77-fc10-ce7a-4b3d-011dfc349e4f", 44),
        };
        foreach (var (id, face) in expected)
        {
            Assert.True(SecondLifeAvatarTextureIds.TryGetBakedFaceIndex(new Guid(id), out var resolved));
            Assert.Equal(face, resolved);
            Assert.NotEqual(AvatarBakeMask.None, WorldAvatarBakeVisibility.BakeOf(new Guid(id)) & AvatarBakeMask.Universal);
        }
    }

    [Fact]
    public void UniversalBakesHideNoClassicPart()
    {
        var used = AvatarBakeMask.LeftArm | AvatarBakeMask.Aux2 | AvatarBakeMask.Eyes;

        var hidden = WorldAvatarBakeVisibility.HiddenFrom(used, AvatarBakeMask.None);

        Assert.Equal(AvatarBakeMask.Eyes, hidden);
        Assert.True(WorldAvatarBakeVisibility.IsBodySlotHidden(SecondLifeAvatarGeometryBuilder.EyesMaterialFace, hidden));
        Assert.False(WorldAvatarBakeVisibility.IsBodySlotHidden(SecondLifeAvatarGeometryBuilder.HeadMaterialFace, hidden));
    }

    [Fact]
    public void PendingMeshPiecesDeferOnlyTheirOwnBakes()
    {
        var used = AvatarBakeMask.None;
        var pending = AvatarBakeMask.None;
        WorldAvatarBakeVisibility.Accumulate(
            Attachment(SecondLifeAvatarTextureIds.BakedHead) with { Geometry = Triangle() },
            ref used,
            ref pending);
        WorldAvatarBakeVisibility.Accumulate(
            Attachment(SecondLifeAvatarTextureIds.BakedUpper) with { GeometryAssetId = Guid.NewGuid(), GeometryType = 5 },
            ref used,
            ref pending);

        Assert.Equal(AvatarBakeMask.Head, WorldAvatarBakeVisibility.HiddenFrom(used, pending));
    }

    [Fact]
    public void UsedBakesFollowAReplacedFaceList()
    {
        // The mask is cached per face list instance; a material change replaces the list, so the cache must
        // never return the previous object's bakes.
        var head = Attachment(SecondLifeAvatarTextureIds.BakedHead);
        Assert.Equal(AvatarBakeMask.Head, WorldAvatarBakeVisibility.CollectUsedBakes(head));
        Assert.Equal(AvatarBakeMask.Head, WorldAvatarBakeVisibility.CollectUsedBakes(head with { Geometry = Triangle() }));
        var upper = head with { FaceMaterials = Attachment(SecondLifeAvatarTextureIds.BakedUpper).FaceMaterials };
        Assert.Equal(AvatarBakeMask.Upper, WorldAvatarBakeVisibility.CollectUsedBakes(upper));
        Assert.Equal(AvatarBakeMask.None, WorldAvatarBakeVisibility.CollectUsedBakes(head with { FaceMaterials = [] }));
    }

    [Fact]
    public void BakesOnMeshFacesShowTheOwnersBakes()
    {
        var bake = Guid.NewGuid();
        var owner = Avatar(new Dictionary<int, WorldSurfaceMaterial>
        {
            [SecondLifeAvatarGeometryBuilder.UpperBodyMaterialFace] = new() { TextureId = bake },
            [SecondLifeAvatarTextureIds.Aux1BakedFace] = new() { TextureId = bake },
        });
        var faces = new WorldSurfaceMaterial[]
        {
            new() { TextureId = SecondLifeAvatarTextureIds.BakedUpper },
            new() { TextureId = SecondLifeAvatarTextureIds.BakedAux1 },
        };

        var resolved = WorldAvatarOverlayBuilder.ResolveBakedFaceMaterials(faces, owner);

        Assert.Equal(bake, resolved[0].TextureId);
        Assert.Equal(bake, resolved[1].TextureId);
    }

    [Fact]
    public void InvisibleBakeDropsTheFaceAndUndefinedBakeShowsTheDefaultImage()
    {
        // getBakedTextureForMagicId: IMG_INVISIBLE is used as is (a fully clear face); an undefined bake
        // (IMG_DEFAULT_AVATAR) shows IMG_DEFAULT. ToWorldMaterial turns IMG_INVISIBLE into an empty
        // water-exclusion texture, and both spellings must be recognised.
        var owner = Avatar(new Dictionary<int, WorldSurfaceMaterial>
        {
            [SecondLifeAvatarGeometryBuilder.HeadMaterialFace] = new() { TextureId = Guid.Empty, WaterExclusion = true },
            [SecondLifeAvatarGeometryBuilder.UpperBodyMaterialFace] = new() { TextureId = SecondLifeAvatarTextureIds.Invisible },
            [SecondLifeAvatarGeometryBuilder.LowerBodyMaterialFace] = new() { TextureId = SecondLifeAvatarTextureIds.DefaultAvatar },
        });
        var faces = new WorldSurfaceMaterial[]
        {
            new() { TextureId = SecondLifeAvatarTextureIds.BakedHead, Glow = 0.5f },
            new() { TextureId = SecondLifeAvatarTextureIds.BakedUpper },
            new() { TextureId = SecondLifeAvatarTextureIds.BakedLower },
        };

        var resolved = WorldAvatarOverlayBuilder.ResolveBakedFaceMaterials(faces, owner);

        Assert.True(resolved[0].IsFullyTransparent);
        Assert.True(resolved[1].IsFullyTransparent);
        Assert.Equal(SecondLifeAvatarTextureIds.ImageDefault, resolved[2].TextureId);
        Assert.False(resolved[2].IsFullyTransparent);
    }

    [Fact]
    public void PreviousBakeIsHeldUntilTheNewOneIsResident()
    {
        var oldBake = Guid.NewGuid();
        var newBake = Guid.NewGuid();
        var shown = Materials(oldBake);
        var target = Materials(newBake);
        var resident = new HashSet<Guid> { oldBake };

        var held = WorldAvatarBakeVisibility.HoldPreviousBakes(target, shown, resident.Contains, out var pending);

        Assert.True(pending);
        Assert.Equal(oldBake, held[SecondLifeAvatarGeometryBuilder.HeadMaterialFace].TextureId);

        resident.Add(newBake);
        var swapped = WorldAvatarBakeVisibility.HoldPreviousBakes(target, held, resident.Contains, out pending);

        Assert.False(pending);
        Assert.Same(target, swapped);
    }

    [Fact]
    public void ANonResidentPreviousBakeIsNotHeld()
    {
        var target = Materials(Guid.NewGuid());

        var result = WorldAvatarBakeVisibility.HoldPreviousBakes(target, Materials(Guid.NewGuid()), _ => false, out var pending);

        Assert.False(pending);
        Assert.Same(target, result);
    }

    [Fact]
    public void EyelashesFollowTheHeadAndJellyDollsUseTheRigidParts()
    {
        var invisible = Materials(Guid.Empty);
        var visible = Materials(Guid.NewGuid());

        var normal = MainViewModel.CreateAvatarGeometryOptions(visible);
        Assert.True(normal.IncludeHead);
        Assert.True(normal.IncludeEyelashes);

        var hiddenHead = MainViewModel.CreateAvatarGeometryOptions(invisible);
        Assert.False(hiddenHead.IncludeHead);
        Assert.False(hiddenHead.IncludeEyelashes);

        // Jelly dolls draw head, upper, lower and eyes even under invisible bakes, never hair.
        var jelly = MainViewModel.CreateAvatarGeometryOptions(invisible, jelly: true);
        Assert.True(jelly.IncludeHead && jelly.IncludeUpperBody && jelly.IncludeLowerBody && jelly.IncludeEyes);
        Assert.False(jelly.IncludeHair);
        Assert.False(jelly.IncludeSkirt);
        Assert.False(jelly.IncludeEyelashes);
    }

    [Fact]
    public void EyelashGeometryIsAddedOnTheHeadSlot()
    {
        var without = SecondLifeAvatarGeometryBuilder.BuildDefault([], new SecondLifeAvatarGeometryOptions { IncludeEyelashes = false });
        var with = SecondLifeAvatarGeometryBuilder.BuildDefault([], new SecondLifeAvatarGeometryOptions { IncludeEyelashes = true });

        Assert.True(with.VertexCount > without.VertexCount);
        Assert.All(with.MaterialSlots.Skip(without.VertexCount), slot => Assert.Equal(SecondLifeAvatarGeometryBuilder.HeadMaterialFace, slot));
    }

    [Fact]
    public void HairAndSkirtDiscardBelowTheAvatarMinimumAlpha()
    {
        var hair = MainViewModel.ApplyAvatarFaceAlpha(SecondLifeAvatarGeometryBuilder.HairMaterialFace, new WorldSurfaceMaterial());
        var head = MainViewModel.ApplyAvatarFaceAlpha(SecondLifeAvatarGeometryBuilder.HeadMaterialFace, new WorldSurfaceMaterial());

        Assert.Equal(WorldAlphaMode.Blend, hair.AlphaMode);
        Assert.True(hair.AvatarTransparent);
        Assert.Equal(0.2f, hair.AlphaCutoff, 4);
        Assert.Equal(WorldAlphaMode.Mask, head.AlphaMode);
        Assert.Equal(0.2f, head.AlphaCutoff, 4);

        // The world shader discards below uAlphaCutoff in blend mode too; the cutoff is 0 for every other
        // blended material, so only the avatar transparent sequence discards.
        var method = typeof(WorldViewport).GetMethod("GetShaderSources", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        var shaders = Assert.IsAssignableFrom<IReadOnlyList<(string Name, string VertexShader, string FragmentShader)>>(
            method.Invoke(null, [GlProfileType.OpenGL]));
        Assert.Contains("(uAlphaMode == 2 && baseColor.a < uAlphaCutoff)", shaders[0].FragmentShader, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, 0, -1, 0, false, 0, true)]   // bakes still downloading
    [InlineData(true, 4, 2, 10, false, 10, true)]   // attachments still arriving
    [InlineData(true, 4, 2, 61, false, 61, false)]  // attachment wait expired
    [InlineData(true, 4, 4, 1, false, 1, false)]    // all attachments present
    [InlineData(true, 4, -1, 1, false, 1, false)]   // not counted yet: the settle hold covers it
    [InlineData(true, 0, 0, 1, true, 5, true)]      // a worn mesh still downloading
    [InlineData(true, 0, 0, 1, true, 61, false)]    // mesh wait shares the 60 s cap
    public void FirstRevealWaitsForBakesAttachmentsAndMeshes(
        bool bakesReady,
        int simAttachments,
        int attached,
        double sinceAttachmentChange,
        bool meshesPending,
        double sinceFirstSeen,
        bool loading)
    {
        Assert.Equal(
            loading,
            MainViewModel.IsFirstRevealLoading(bakesReady, simAttachments, attached, sinceAttachmentChange, meshesPending, sinceFirstSeen));
    }

    private static WorldSceneObject Attachment(Guid textureId)
    {
        return new WorldSceneObject(Guid.NewGuid(), 43, 42, Vector3.Zero, Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Box, Vector4.One)
        {
            AttachmentPoint = 2,
            FaceMaterials = [new WorldSurfaceMaterial { TextureId = textureId }],
        };
    }

    private static WorldObjectMesh Triangle()
    {
        return new WorldObjectMesh(
            [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
            [0, 1, 2]);
    }

    private static WorldSceneObject Avatar(IReadOnlyDictionary<int, WorldSurfaceMaterial> faces)
    {
        var materials = new WorldSurfaceMaterial[45];
        for (var index = 0; index < materials.Length; index++)
        {
            materials[index] = faces.TryGetValue(index, out var face)
                ? face
                : new WorldSurfaceMaterial { TextureId = SecondLifeAvatarTextureIds.DefaultAvatar };
        }

        return new WorldSceneObject(Guid.NewGuid(), 42, 0, Vector3.Zero, Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Avatar, Vector4.One)
        {
            FaceMaterials = materials,
        };
    }

    /// <summary>Avatar face materials with every classic bake face set to <paramref name="bake"/>.</summary>
    private static WorldSurfaceMaterial[] Materials(Guid bake)
    {
        var materials = new WorldSurfaceMaterial[45];
        for (var index = 0; index < materials.Length; index++)
        {
            materials[index] = new WorldSurfaceMaterial();
        }

        foreach (var face in new[] { 8, 9, 10, 11, 19, 20 })
        {
            materials[face] = new WorldSurfaceMaterial { TextureId = bake };
        }

        return materials;
    }
}
