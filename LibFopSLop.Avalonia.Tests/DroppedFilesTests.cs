using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class DroppedFilesTests
{
    [Theory]
    [InlineData(DroppedFileUse.Upload, "a.PNG")]
    [InlineData(DroppedFileUse.Upload, "a.ogg")]
    [InlineData(DroppedFileUse.Upload, "a.wav")]
    [InlineData(DroppedFileUse.Animation, "a.bvh")]
    [InlineData(DroppedFileUse.Animation, "a.anim")]
    [InlineData(DroppedFileUse.Model, "a.dae")]
    [InlineData(DroppedFileUse.ModelOrMaterials, "a.glb")]
    [InlineData(DroppedFileUse.Objects, "house.slobjects.json")]
    [InlineData(DroppedFileUse.None, "a.exe")]
    [InlineData(DroppedFileUse.None)]
    [InlineData(DroppedFileUse.Upload, "a.anim", "b.png", "c.txt")]
    [InlineData(DroppedFileUse.None, "a.dae", "b.dae")]
    public void EachKindGoesToItsWindow(DroppedFileUse expected, params string[] paths)
    {
        Assert.Equal(expected, DroppedFiles.UseOf(paths));
    }
}
