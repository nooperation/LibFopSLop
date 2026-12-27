using LibFopSLop.Avalonia.Controls;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class GraphicsLossesTests
{
    [Fact]
    public void ManyLossesInAShortTimeEndTheAttempts()
    {
        var losses = new GraphicsLosses();
        for (var count = 1; count <= GraphicsLosses.Most; count++)
        {
            Assert.True(losses.Note(count * 1000));
        }

        Assert.False(losses.Note(10_000));
        losses.Forgive();
        Assert.True(losses.Note(11_000));
        Assert.Equal(GraphicsLosses.Most + 2, losses.Total);
    }

    [Fact]
    public void LossesFarApartNeverDo()
    {
        var losses = new GraphicsLosses();
        for (var hour = 0; hour < 50; hour++)
        {
            Assert.True(losses.Note(hour * 3_600_000L));
        }
    }

    [Fact]
    public void ObjectsOfALostContextAreDeletedWithoutOne()
    {
        var api = new OpenGlApi(WorldViewport.CreateNothing());
        uint buffer = 7;
        api.DeleteBuffers(1, ref buffer);
        api.DeleteProgram(3);
        Assert.Null(api.GetExtensions());
        Assert.Equal(7u, buffer);
    }

    [Fact]
    public void AskingForAContextGoesOnForOverAMinute()
    {
        Assert.Equal(TimeSpan.FromSeconds(3), WorldViewport.ReturnDelay(0));
        Assert.Equal(TimeSpan.FromSeconds(48), WorldViewport.ReturnDelay(9));
    }
}
