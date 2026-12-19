using System.Numerics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AppearanceHintTests
{
    [Fact]
    public void SkeletonParamsIncludeDriversOfBoneDeltaParams()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;

        Assert.True(definition.AffectsSkeleton(33)); // Height: bone deltas.
        Assert.True(definition.AffectsSkeleton(1)); // Big_Brow: a driver whose driven params move joints.
        Assert.False(definition.AffectsSkeleton(5)); // Cleft_Chin: morph only.
    }

    [Fact]
    public void MorphParamsIncludeDriversOfMorphs()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;

        Assert.True(definition.AffectsMorph(5)); // Cleft_Chin: a morph.
        Assert.False(definition.AffectsMorph(33)); // Height: bone deltas only.
        Assert.True(definition.AffectsMorph(1)); // Big_Brow drives brow morphs as well as joints.
    }

    [Fact]
    public void HintBodyRangeMapsOverlayVerticesPastHiddenParts()
    {
        var avatar = Guid.NewGuid();
        var other = Guid.NewGuid();
        // Morphed body: slots 0,0,1,1,2 where the overlay left out slot 1 (a part hidden by Bakes-on-Mesh).
        var body = new WorldAvatarGeometry(new Vector3[5], new Vector3[5], new Vector2[5], [], [0, 0, 1, 1, 2]);
        var overlay = new WorldMesh(
            [
                Vertex(other, 0),
                Vertex(avatar, 0),
                Vertex(avatar, 0),
                Vertex(avatar, 2),
                Vertex(other, 1),
            ],
            [],
            [],
            new Dictionary<Guid, WorldTextureAsset>(),
            0);

        var range = Assert.NotNull(LibFopSLop.Avalonia.Controls.WorldViewport.FindHintBodyRange(overlay, avatar, body));
        Assert.Equal(1, range.Start);
        Assert.Equal(3, range.Count);
        Assert.Equal([0, 1, 4], range.Map[..3]);

        // A body whose slot order does not line up (another LOD) is refused rather than scrambled.
        var mismatched = body with { MaterialSlots = [0, 2, 2, 0, 1] };
        Assert.Null(LibFopSLop.Avalonia.Controls.WorldViewport.FindHintBodyRange(overlay, avatar, mismatched));

        static WorldVertex Vertex(Guid id, int slot) => new(Vector3.Zero, Vector3.UnitZ, Vector2.Zero, Vector4.One) { ObjectId = id, MaterialSlot = slot };
    }

    [Fact]
    public void HintComposeOverridesTheParamOnTheEditedWearableOnly()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;
        var skinItem = Guid.NewGuid();
        var skin = new SecondLifeWornWearable(
            Guid.NewGuid(),
            new LibFopSLop.Client.InventoryItem(skinItem, Guid.NewGuid(), "Skin", string.Empty, 13, 18, 1),
            SecondLifeWearableTypes.Skin,
            new SecondLifeWearable("Skin", string.Empty, 1, new Dictionary<int, float> { [111] = 0.5f }, new Dictionary<int, Guid>()));
        var service = new SecondLifeSelfWearableService(new WorldTextureAssetService());
        service.SeedForTests([skin], definition.ParametersById.Values.ToDictionary(parameter => parameter.Id, parameter => parameter.DefaultWeight), SecondLifeVisualParamSex.Female);
        var noEdits = new Dictionary<Guid, SecondLifeWearable>();

        // Pigment (a global colour the skin layers read): light at 0, dark at 1, in the three skin regions, 256² at most.
        var light = Assert.IsAssignableFrom<IReadOnlyList<SecondLifeComposedTexture>>(service.ComposeHint(noEdits, skinItem, 111, 0f, 256));
        var dark = service.ComposeHint(noEdits, skinItem, 111, 1f, 256)!;
        Assert.Equal(["head", "lower_body", "upper_body"], light.Select(region => region.BodyRegion).Order());
        Assert.All(light, region => Assert.True(region.Width <= 256 && region.Height <= 256));
        var head = light.Single(region => region.BodyRegion == "head");
        Assert.True(head.Rgba[0] > 200);
        Assert.True(dark.Single(region => region.BodyRegion == "head").Rgba[0] < 60);

        // A param no layer set reads composes nothing; an unknown wearable composes nothing.
        Assert.Null(service.ComposeHint(noEdits, skinItem, 33, 1f, 256));
        Assert.Null(service.ComposeHint(noEdits, Guid.NewGuid(), 111, 1f, 256));
    }

    [Fact]
    public void HintCameraUsesTheOfficialDefaultsAndAngleOffset()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;

        // Big_Brow: camera_distance .4, camera_angle 45, camera_elevation .1 (angle + 180, llviewervisualparam.cpp:96).
        var brow = definition.ParametersById[1].Editor!;
        Assert.Equal(0.4f, brow.CameraDistance, 4);
        Assert.Equal(225f, brow.CameraAngle, 4);
        Assert.Equal(0.1f, brow.CameraElevation, 4);
    }

    [Fact]
    public void QueueHandsOutOneJobAtATimeAndSkipsAbandonedOnes()
    {
        var queue = new WorldAppearanceHintQueue();
        var abandoned = new WorldAppearanceHintJob(33, 0, "mHead", 0.5f, 180, 0);
        var first = new WorldAppearanceHintJob(33, 1, "mHead", 0.5f, 180, 0);
        var second = new WorldAppearanceHintJob(34, 0, "mHead", 0.5f, 180, 0);
        queue.Enqueue(abandoned);
        queue.Enqueue(first);
        queue.Enqueue(second);
        abandoned.Completion.TrySetResult(null);

        Assert.True(queue.TryTakeForPose(out var posing));
        Assert.Same(first, posing);
        queue.PublishPosed(posing);
        // The next job waits until the renderer has taken the posed one.
        Assert.False(queue.TryTakeForPose(out _));
        Assert.Same(first, queue.TakePosed());
        Assert.Null(queue.TakePosed());
        Assert.True(queue.TryTakeForPose(out var next));
        Assert.Same(second, next);

        queue.Enqueue(new WorldAppearanceHintJob(35, 0, "mHead", 0.5f, 180, 0));
        queue.PublishPosed(next);
        queue.Clear();
        Assert.True(next.Completion.Task.IsCompletedSuccessfully);
        Assert.Null(next.Completion.Task.Result);
        Assert.Equal(0, queue.WaitingCount);
    }

    [Fact]
    public void PaletteVariantKeepsTheLiveRootsAndTakesTheHintSlots()
    {
        var avatar = Guid.NewGuid();
        var attachment = Guid.NewGuid();
        var layout = new WorldSkinLayout(
            [Guid.Empty, avatar],
            [WorldAvatarRoot.Identity, WorldAvatarRoot.Identity],
            [new WorldSkinSlot(WorldSkinSlotKind.Rigid, avatar, attachment, 0, Matrix4x4.Identity)]);
        var live = new WorldSkinPaletteState();
        live.Attach(layout);
        var liveRoot = Matrix4x4.CreateTranslation(10, 20, 30);
        var liveAttachment = Matrix4x4.CreateTranslation(1, 0, 0);
        live.Advance(
            new WorldAvatarSkinFrame(
                new Dictionary<Guid, WorldAvatarRoot> { [avatar] = WorldAvatarRoot.Identity with { Position = new Vector3(10, 20, 30), Parented = true } },
                new Dictionary<Guid, Matrix4x4[]>(),
                new Dictionary<Guid, Matrix4x4> { [attachment] = liveAttachment },
                new Dictionary<Guid, Matrix4x4[]>(),
                1),
            Guid.Empty,
            null,
            0,
            0);

        var hintAttachment = Matrix4x4.CreateTranslation(0, 2, 0);
        var variant = new WorldSkinPaletteState();
        variant.PresentVariant(live, new WorldAvatarSkinFrame(
            new Dictionary<Guid, WorldAvatarRoot>(),
            new Dictionary<Guid, Matrix4x4[]>(),
            new Dictionary<Guid, Matrix4x4> { [attachment] = hintAttachment },
            new Dictionary<Guid, Matrix4x4[]>(),
            0));

        Assert.Same(layout, variant.Layout);
        Assert.True(variant.SlotsDirty);
        Assert.Equal(liveRoot.Translation, variant.GetRootMatrix(1).Translation);
        Assert.Equal(hintAttachment.Translation, WorldSkinPalette.Read(variant.Data, layout.FirstSlot).Translation);
        // The live palette is untouched.
        Assert.Equal(liveAttachment.Translation, WorldSkinPalette.Read(live.Data, layout.FirstSlot).Translation);
    }
}
