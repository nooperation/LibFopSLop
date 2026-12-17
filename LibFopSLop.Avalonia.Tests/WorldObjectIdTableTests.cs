using System.Runtime.CompilerServices;
using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldObjectIdTableTests
{
    [Fact]
    public void VertexStoresInternedHandlesInsteadOfGuids()
    {
        // Two 16-byte Guids became two 4-byte handles: 112 → 84 bytes per vertex.
        Assert.Equal(84, Unsafe.SizeOf<WorldVertex>());
    }

    [Fact]
    public void ObjectIdsRoundTripAndCompareByHandle()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var a = new WorldVertex(default, default, default, default) { ObjectId = first, ModelObjectId = second };
        var b = new WorldVertex(default, default, default, default) { ObjectId = first };
        var c = new WorldVertex(default, default, default, default) { ObjectId = second };

        Assert.Equal(first, a.ObjectId);
        Assert.Equal(second, a.ModelObjectId);
        Assert.Equal(Guid.Empty, b.ModelObjectId);
        Assert.Equal(a.ObjectHandle, b.ObjectHandle);
        Assert.NotEqual(a.ObjectHandle, c.ObjectHandle);
        Assert.Equal(b, b with { ObjectId = first });
        Assert.NotEqual(b, c);
        Assert.Equal(Guid.Empty, new WorldVertex().ObjectId);
    }

    [Fact]
    public void InterningIsConsistentAcrossThreadsAndGrowth()
    {
        var ids = Enumerable.Range(0, 20_000).Select(_ => Guid.NewGuid()).ToArray();
        var handles = new int[ids.Length];
        Parallel.For(0, ids.Length, index => handles[index] = WorldObjectIdTable.Intern(ids[index]));
        Parallel.For(0, ids.Length, index =>
        {
            Assert.Equal(handles[index], WorldObjectIdTable.Intern(ids[index]));
            Assert.Equal(ids[index], WorldObjectIdTable.Get(handles[index]));
        });
        Assert.Equal(ids.Length, handles.Distinct().Count());
    }
}
