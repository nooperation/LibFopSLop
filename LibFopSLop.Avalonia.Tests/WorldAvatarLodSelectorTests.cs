using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldAvatarLodSelectorTests
{
    [Fact]
    public void NearestPeersAreFullAndTheRestAreProxies()
    {
        var scene = new WorldScene();
        var self = AddAvatar(scene, 10, new Vector3(0, 0, 20));
        var near = AddAvatar(scene, 11, new Vector3(10, 0, 20));
        var middle = AddAvatar(scene, 12, new Vector3(30, 0, 20));
        var far = AddAvatar(scene, 13, new Vector3(60, 0, 20));
        var outside = AddAvatar(scene, 14, new Vector3(200, 0, 20));

        var selection = WorldAvatarLodSelector.Select(scene.Capture(), Vector3.Zero, 96, self, maximumFullRemoteAvatars: 2);

        Assert.True(selection.IsFull(near));
        Assert.True(selection.IsFull(middle));
        Assert.True(selection.IsProxy(far));
        Assert.False(selection.FullAvatars.Contains(self));
        Assert.False(selection.ProxyAvatars.Contains(self));
        // Beyond drawDistance + the 32 m margin.
        Assert.False(selection.IsFull(outside));
        Assert.False(selection.IsProxy(outside));
        Assert.Equal(2, selection.FullAvatars.Count);
        Assert.Single(selection.ProxyAvatars);
    }

    [Fact]
    public void ZeroFullCapMakesEveryPeerInRangeAProxy()
    {
        var scene = new WorldScene();
        var self = AddAvatar(scene, 20, new Vector3(0, 0, 20));
        var first = AddAvatar(scene, 21, new Vector3(10, 0, 20));
        var second = AddAvatar(scene, 22, new Vector3(20, 0, 20));

        var selection = WorldAvatarLodSelector.Select(scene.Capture(), Vector3.Zero, 96, self, maximumFullRemoteAvatars: 0);

        Assert.Empty(selection.FullAvatars);
        Assert.Equal(2, selection.ProxyAvatars.Count);
        Assert.True(selection.IsProxy(first));
        Assert.True(selection.IsProxy(second));
    }

    [Fact]
    public void LargeCapKeepsEveryPeerFullWithNoProxies()
    {
        var scene = new WorldScene();
        var self = AddAvatar(scene, 30, new Vector3(0, 0, 20));
        var first = AddAvatar(scene, 31, new Vector3(10, 0, 20));
        var second = AddAvatar(scene, 32, new Vector3(20, 0, 20));

        var selection = WorldAvatarLodSelector.Select(
            scene.Capture(), Vector3.Zero, 96, self, maximumFullRemoteAvatars: int.MaxValue);

        Assert.Equal(2, selection.FullAvatars.Count);
        Assert.Empty(selection.ProxyAvatars);
        Assert.True(selection.IsFull(first));
        Assert.True(selection.IsFull(second));
    }

    [Fact]
    public void TheSelectionIsStableForTheSameInputs()
    {
        var scene = new WorldScene();
        var self = AddAvatar(scene, 40, new Vector3(0, 0, 20));
        for (var index = 0; index < 6; index++)
        {
            AddAvatar(scene, (uint)(41 + index), new Vector3(10 + (index * 5), 0, 20));
        }

        var snapshot = scene.Capture();
        var first = WorldAvatarLodSelector.Select(snapshot, Vector3.Zero, 96, self, 3);
        var second = WorldAvatarLodSelector.Select(snapshot, Vector3.Zero, 96, self, 3);

        Assert.Equal(first.FullAvatars.OrderBy(id => id), second.FullAvatars.OrderBy(id => id));
        Assert.Equal(first.ProxyAvatars.OrderBy(id => id), second.ProxyAvatars.OrderBy(id => id));
    }

    private static Guid AddAvatar(WorldScene scene, uint localId, Vector3 position)
    {
        var id = Guid.NewGuid();
        scene.AddOrUpdate(new WorldSceneObject(
            id,
            localId,
            0,
            position,
            Quaternion.Identity,
            Vector3.One,
            WorldPrimitiveShape.Avatar,
            Vector4.One));
        return id;
    }
}
