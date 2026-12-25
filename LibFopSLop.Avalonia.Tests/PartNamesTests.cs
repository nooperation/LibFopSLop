using System.Numerics;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class PartNamesTests
{
    [Theory]
    [InlineData("Leaf", 3, "Leaf")]
    [InlineData("Leaf #", 3, "Leaf 3")]
    [InlineData("L## of #", 7, "L07 of #")]
    [InlineData("#", 12, "12")]
    [InlineData("##", 123, "123")]
    public void CountsTheParts(string pattern, int number, string expected)
    {
        Assert.Equal(expected, PartNames.For(pattern, number));
    }

    [Fact]
    public void CopiesWithoutATurnStandInARow()
    {
        var (offset, turn) = CopySteps.At(3, new Vector3(1, 0, 0.5f), 0);
        Assert.Equal(new Vector3(3, 0, 1.5f), offset);
        Assert.Equal(Quaternion.Identity, turn);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(9)]
    public void TheTurnForARingComesBackToTheOriginal(int copies)
    {
        var step = new Vector3(2, 0, 0);
        var degrees = CopySteps.RingDegrees(copies);
        // One more than there are copies would stand on the original
        var (offset, turn) = CopySteps.At(copies + 1, step, degrees);
        Assert.True(offset.Length() < 0.0001f, offset.ToString());
        Assert.True(MathF.Abs(turn.W) > 0.9999f, turn.ToString());
        Assert.Equal(2f, CopySteps.At(1, step, degrees).Offset.Length(), 4);
    }

    [Fact]
    public void SeveralObjectsTurnAroundTheirMiddle()
    {
        static WorldObjectSnapshot At(int id, float x, float y) =>
            new(new Guid(id, 0, 0, new byte[8]), 1, (uint)id, 0, new Vector3(x, y, 20), Quaternion.Identity, Vector3.One, default, null);
        var quarter = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);

        // The copies arrive the other way round
        var moves = MainViewModel.TurnCopies(
            [At(1, 10, 10), At(2, 12, 10)], [At(12, 17, 10), At(11, 15, 10)], new Vector3(11, 10, 20), new Vector3(5, 0, 0), quarter);

        Assert.Equal([At(11, 0, 0).Id, At(12, 0, 0).Id], moves.Select(static move => move.ObjectId));
        Assert.True(Vector3.Distance(new Vector3(16, 9, 20), moves[0].Transform.Position!.Value) < 0.001f);
        Assert.True(Vector3.Distance(new Vector3(16, 11, 20), moves[1].Transform.Position!.Value) < 0.001f);
        Assert.True(MathF.Abs(Quaternion.Dot(quarter, moves[0].Transform.Rotation!.Value)) > 0.9999f);
    }
}
