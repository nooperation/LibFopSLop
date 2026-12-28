using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AvatarAttachmentFrameTests
{
    [Fact]
    public void ATableCopiesOnlyTheAvatarsWithANewFrame()
    {
        var (first, firstWorn) = CreateFrame(10, 1);
        var (second, _) = CreateFrame(20, 2);
        var frames = new List<(Guid, AvatarAttachmentFrame)> { (Guid.NewGuid(), first), (Guid.NewGuid(), second) };
        var table = new AvatarTransformTable(local: false);
        Assert.Equal(2, table.Update(frames));
        Assert.Equal(4, table.Transforms.Count);
        Assert.Equal(0, table.Update(frames));

        Pose(first, firstWorn, 5);
        Assert.Equal(1, table.Update(frames));
        AssertHolds(table, frames);
        Assert.Equal(new Vector3(5, 0, 1), table.Transforms[firstWorn[1].Id].Translation);
        // For a comparison everything can be copied again
        Assert.Equal(2, table.Update(frames, everything: true));
    }

    [Fact]
    public void WhatIsTakenOffOrLeavesIsNotInTheTableAnyMore()
    {
        var (first, firstWorn) = CreateFrame(10, 1);
        var (second, _) = CreateFrame(20, 2);
        var other = Guid.NewGuid();
        var frames = new List<(Guid AvatarId, AvatarAttachmentFrame Frame)> { (Guid.NewGuid(), first), (other, second) };
        var table = new AvatarTransformTable(local: true);
        table.Update(frames);

        // One thing exchanged for another: as many as before
        var replaced = new List<WorldSceneObject> { firstWorn[0], firstWorn[1] with { Id = Guid.NewGuid() } };
        Pose(first, replaced, 1, forest: 2);
        table.Update(frames);
        AssertHolds(table, frames);
        Assert.DoesNotContain(firstWorn[1].Id, table.Transforms.Keys);

        // An avatar replaced by another, then none
        frames[1] = (Guid.NewGuid(), CreateFrame(30, 3).Frame);
        table.Update(frames);
        AssertHolds(table, frames);
        frames.Clear();
        table.Update(frames);
        Assert.Empty(table.Transforms);
    }

    [Fact]
    public void ATableTheSceneTookSomethingOutOfIsFilledAgain()
    {
        var (frame, worn) = CreateFrame(10, 1);
        var frames = new List<(Guid, AvatarAttachmentFrame)> { (Guid.NewGuid(), frame) };
        var table = new AvatarTransformTable(local: false);
        table.Update(frames);
        var scene = new WorldScene();
        scene.AddOrUpdate(worn[0]);
        scene.PublishAvatarAttachmentTransforms(table.Transforms, [], changed: true);
        scene.Remove(worn[0].Id);
        Assert.Single(table.Transforms);

        table.Update(frames);
        AssertHolds(table, frames);
    }

    [Fact]
    public void AFrameKnowsTheRecordsItWasComposedFrom()
    {
        var (frame, worn) = CreateFrame(10, 1);
        Assert.True(frame.IsComposedFrom([.. worn], 7));
        Assert.Equal(7, frame.ForestCapture);
        var version = frame.Version;
        Assert.False(frame.IsComposedFrom([worn[0], worn[1] with { }], 8));
        Assert.False(frame.IsComposedFrom([worn[0]], 8));
        Assert.Equal(version, frame.Version);

        var roots = new Dictionary<Guid, Matrix4x4> { [worn[0].Id] = Matrix4x4.CreateTranslation(9, 0, 0) };
        var localRoots = new Dictionary<Guid, Matrix4x4>(roots);
        frame.ExchangeRoots(ref roots, ref localRoots);
        Assert.Equal(2, roots.Count);
        Assert.NotEqual(version, frame.Version);
        Assert.Single(frame.Transforms);
    }

    private static void AssertHolds(AvatarTransformTable table, List<(Guid, AvatarAttachmentFrame Frame)> frames)
    {
        var all = frames.SelectMany(static item => item.Frame.Transforms).ToDictionary();
        Assert.Equal(all, table.Transforms);
    }

    private static (AvatarAttachmentFrame Frame, List<WorldSceneObject> Worn) CreateFrame(uint localId, float x)
    {
        List<WorldSceneObject> worn = [Create(localId, 1), Create(localId + 1, localId)];
        var frame = new AvatarAttachmentFrame();
        Pose(frame, worn, x);
        return (frame, worn);
    }

    /// <summary>The root at x, its child 1 m above it; the same in the region and in the avatar.</summary>
    private static void Pose(AvatarAttachmentFrame frame, List<WorldSceneObject> worn, float x, long forest = 1)
    {
        frame.Restart();
        frame.Transforms[worn[0].Id] = Matrix4x4.CreateTranslation(x, 0, 0);
        frame.LocalTransforms[worn[0].Id] = Matrix4x4.CreateTranslation(x, 0, 0);
        frame.ComposeChildren(worn, worn.ToDictionary(static item => item.LocalId), forest);
    }

    private static WorldSceneObject Create(uint localId, uint parent) =>
        new(Guid.NewGuid(), localId, parent, Vector3.UnitZ, Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Box, Vector4.One);
}
