using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class LocalMapLayerTests
{
    private const ulong Region = 42;
    private const uint OtherAbove = 0xFF3D3D3D;
    private const uint OwnAbove = 0xFF00D9D9;
    private const uint OwnBelow = 0xFF00A1A1;

    private static WorldObjectSnapshot Box(uint localId, Vector3 position, float size, ObjectFlags flags = 0, uint parent = 0, byte pcode = 9) =>
        new(Guid.NewGuid(), Region, localId, parent, position, Quaternion.Identity, new Vector3(size), flags, null) { Pcode = pcode };

    private static uint[] Paint(params WorldObjectSnapshot[] objects) =>
        LocalMapLayer.Paint(objects, new Dictionary<ulong, float> { [Region] = 20f })[Region];

    private static uint At(uint[] image, int x, int y) => image[((255 - y) * LocalMapLayer.Size) + x];

    [Fact]
    public void LargeObjectsAreShownWhereTheyStand()
    {
        var image = Paint(Box(1, new Vector3(100, 50, 25), 10));

        Assert.Equal(OtherAbove, At(image, 100, 50));
        Assert.Equal(0u, At(image, 110, 50));
        Assert.Equal(0u, At(image, 100, 205));
    }

    [Fact]
    public void SmallObjectsAreShownOnlyWhenTheyAreYours()
    {
        Assert.All(Paint(Box(1, new Vector3(100, 50, 25), 1)), pixel => Assert.Equal(0u, pixel));
        Assert.Equal(OwnAbove, At(Paint(Box(1, new Vector3(100, 50, 25), 1, ObjectFlags.OwnedByYou)), 100, 50));
        Assert.Equal(OwnBelow, At(Paint(Box(1, new Vector3(100, 50, 5), 1, ObjectFlags.OwnedByYou)), 100, 50));
    }

    [Fact]
    public void NothingCoversYourOwnObjects()
    {
        var image = Paint(Box(1, new Vector3(100, 50, 25), 1, ObjectFlags.OwnedByYou), Box(2, new Vector3(100, 50, 25), 40));

        Assert.Equal(OwnAbove, At(image, 100, 50));
        Assert.Equal(OtherAbove, At(image, 110, 50));
    }

    [Fact]
    public void WhatMovesOrHasScriptsIsMarkedOnlyWhenAskedFor()
    {
        var ball = Box(1, new Vector3(100, 50, 25), 1, ObjectFlags.Physics | ObjectFlags.Scripted);
        var house = Box(2, new Vector3(100, 50, 25), 20, ObjectFlags.Scripted);
        var gadget = Box(3, new Vector3(200, 50, 25), 1, ObjectFlags.Scripted);
        var own = Box(4, new Vector3(108, 50, 25), 1, ObjectFlags.OwnedByYou);
        var water = new Dictionary<ulong, float> { [Region] = 20f };

        Assert.Equal(OtherAbove, At(Paint(ball, house, gadget), 100, 50));

        var both = LocalMapLayer.Paint([ball, house, gadget, own], water, marksPhysical: true, marksScripted: true)[Region];
        Assert.Equal(LocalMapLayer.WithScript, At(both, 108, 50));
        Assert.Contains(LocalMapLayer.WithScript, both);
        Assert.Equal(0u, At(both, 200, 50));

        var moving = LocalMapLayer.Paint([house, ball, own], water, marksPhysical: true)[Region];
        Assert.Equal(LocalMapLayer.Physical, At(moving, 100, 50));
        Assert.Equal(OwnAbove, At(moving, 108, 50));
        Assert.DoesNotContain(LocalMapLayer.WithScript, moving);
    }

    [Fact]
    public void PartsStandNextToTheirRootAndWornThingsAreLeftOut()
    {
        var root = Box(1, new Vector3(100, 50, 25), 1);
        var avatar = Box(3, new Vector3(200, 200, 25), 1, pcode: 47);
        var image = Paint(root, Box(2, new Vector3(20, 0, 0), 10, parent: 1), avatar, Box(4, Vector3.Zero, 10, parent: 3));

        Assert.Equal(OtherAbove, At(image, 120, 50));
        Assert.Equal(0u, At(image, 200, 200));
        Assert.Equal(0u, At(image, 0, 0));
    }

    [Fact]
    public void ObjectsOverTheEdgeAreCut()
    {
        var image = Paint(Box(1, new Vector3(0, 255, 25), 64), Box(2, new Vector3(-400, 900, 25), 64));

        Assert.Equal(OtherAbove, At(image, 0, 255));
    }

    [Fact]
    public void BordersAreJoinedAndTheFarEdgesAlwaysThere()
    {
        var cells = new byte[64 * 64];
        for (var row = 10; row < 20; row++)
        {
            cells[(row * 64) + 5] |= 0x40;
        }

        cells[(30 * 64) + 63] |= 0x80;

        var borders = LocalMapLayer.FindBorders(cells);

        Assert.Equal(4, borders.Count);
        Assert.Contains(new LocalMapLayer.Border(5, 10, 5, 20), borders);
        Assert.Contains(new LocalMapLayer.Border(63, 30, 64, 30), borders);
        Assert.Contains(new LocalMapLayer.Border(64, 0, 64, 64), borders);
        Assert.Contains(new LocalMapLayer.Border(0, 64, 64, 64), borders);
    }
}
