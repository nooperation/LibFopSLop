using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class NearestSeatTests
{
    private const ulong Region = 7;
    private static readonly HashSet<Guid> s_nobody = [];

    [Fact]
    public void AFreeSeatGoesBeforeATakenOne()
    {
        var near = Thing(1, 0, new Vector3(1, 0, 0), ObjectClickAction.Sit);
        var far = Thing(2, 0, new Vector3(4, 0, 0), ObjectClickAction.Sit);
        Assert.Equal(near.Id, NearestSeat.Find([far, near], s_nobody, Region, Vector3.Zero)?.Id);

        var seat = NearestSeat.Find([far, near], new HashSet<Guid> { near.Id }, Region, Vector3.Zero);
        Assert.Equal(far.Id, seat?.Id);
        Assert.False(seat?.IsTaken);
        Assert.True(NearestSeat.Find([near], new HashSet<Guid> { near.Id }, Region, Vector3.Zero)?.IsTaken);
    }

    [Fact]
    public void APartIsMeasuredWhereItStands()
    {
        var root = Thing(1, 0, new Vector3(8, 0, 0), null) with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI) };
        var part = Thing(2, 1, new Vector3(5, 0, 0), ObjectClickAction.Sit);
        var seat = NearestSeat.Find([root, part], s_nobody, Region, Vector3.Zero);
        Assert.Equal(part.Id, seat?.Id);
        Assert.Equal(3, seat!.Distance, 3);
    }

    [Fact]
    public void LeavesOutWhatIsNoSeat()
    {
        Assert.Null(NearestSeat.Find(
            [
                // Its wearer is no object
                Thing(2, 1, Vector3.Zero, ObjectClickAction.Sit),
                Thing(3, 0, Vector3.One, ObjectClickAction.Touch),
                Thing(4, 0, new Vector3(11, 0, 0), ObjectClickAction.Sit),
                Thing(5, 0, Vector3.One, ObjectClickAction.Sit) with { RegionHandle = 8 },
            ],
            s_nobody,
            Region,
            Vector3.Zero));
    }

    private static WorldObjectSnapshot Thing(uint id, uint parent, Vector3 position, ObjectClickAction? click) =>
        new(Guid.NewGuid(), Region, id, parent, position, Quaternion.Identity, Vector3.One, default, null) { Pcode = 9, ClickAction = click };
}
