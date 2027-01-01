using Avalonia.Automation;
using Avalonia.Controls;
using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia.Tests;

public sealed class AssetIdsTests
{
    [Fact]
    public void AnIdThatMayNotBeCopiedIsNotShownButStaysInUse()
    {
        var box = new TextBox();
        var id = Guid.NewGuid();
        AssetIds.Show(box, id, mayCopy: false);

        Assert.Equal(string.Empty, box.Text);
        Assert.Equal(AssetIds.HiddenText, box.PlaceholderText);
        Assert.Equal(AssetIds.HiddenText, AutomationProperties.GetHelpText(box));
        Assert.True(AssetIds.TryRead(box, out var read));
        Assert.Equal(id, read);
    }

    [Fact]
    public void ATypedIdTakesThePlaceOfTheHiddenOne()
    {
        var box = new TextBox();
        AssetIds.Show(box, Guid.NewGuid(), mayCopy: false);
        var typed = Guid.NewGuid();
        box.Text = typed.ToString();
        Assert.True(AssetIds.TryRead(box, out var read));
        Assert.Equal(typed, read);

        box.Text = "no id";
        Assert.False(AssetIds.TryRead(box, out _));
    }

    [Fact]
    public void TheNextIdForgetsTheHiddenOne()
    {
        var box = new TextBox();
        AssetIds.Show(box, Guid.NewGuid(), mayCopy: false);
        AssetIds.Show(box, Guid.Empty, mayCopy: false);
        Assert.Equal(Guid.Empty.ToString(), box.Text);
        Assert.Null(box.PlaceholderText);

        AssetIds.Show(box, Guid.NewGuid(), mayCopy: false);
        AssetIds.Clear(box);
        Assert.False(AssetIds.TryRead(box, out _));
    }
}
